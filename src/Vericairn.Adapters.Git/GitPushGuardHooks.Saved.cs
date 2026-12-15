// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Adapters.Git.GitPushGuardShim;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Adapters.Git;

internal static partial class GitPushGuardHooks
{
    internal static ProcessResult RunSavedHook(string directory, string shim, string input, string estate, string repository,
        string remoteName, string remoteAddress, Action? afterVerification = null, CancellationToken cancellationToken = default)
    {
        try
        {
            string path = Path.GetFullPath(shim, directory);
            string administration = Path.GetDirectoryName(Path.GetDirectoryName(path))!;
            if (Path.GetDirectoryName(administration) is not string root) throw ChangedCheckout();
            Location parent = Locate(root);
            if (!SamePath(path, Path.Combine(parent.Hooks, Hook))) throw ChangedCheckout();
            return Manage(parent, () =>
            {
                VerifyCheckout(directory, parent);
                if (!EffectiveHooks(directory, parent.Hooks)) throw new ProviderRefusedException(Shadowed);
                using OpenedDirectory? hooks = OpenHooks(parent);
                if (hooks is null || ReadHook(hooks, Hook) is not { Executable: true, Binding: { } binding } active
                    || !Matches(binding, parent, estate, repository) || PreviousHook(hooks, binding) is not { } previous)
                    throw new ProviderRefusedException(RecoverOriginal);
                if (LegacyUnixLauncherEnvironment(active.Bytes))
                    throw new ProviderRefusedException("guard.unavailable: the saved hook needs the current launcher. Run vericairn doctor --repair-guard.");

                using var saved = new FileStream(hooks.OpenPinnedRead(Previous), FileAccess.Read);
                if (Identity(saved.SafeFileHandle) != previous.Identity || !hooks.CanExecute(Previous))
                    throw new ProviderRefusedException(RecoverOriginal);
                RequireEntry(hooks, Previous, previous.Identity);

                string original = Path.Combine(parent.Hooks, Previous);
                string replay = Path.GetFullPath(input, directory);
                if (OperatingSystem.IsWindows())
                {
                    // The anchored directory handles and the saved file's share-read handle deny renames,
                    // deletion, and writes to the verified entry while Git for Windows opens it.
                    afterVerification?.Invoke();
                    return RunWindowsSavedHook(directory, original, replay, remoteName, remoteAddress, cancellationToken);
                }

                RequireNativeImage(saved);
                return RunUnixSavedHook(saved, directory, shim, replay, remoteName, remoteAddress, afterVerification, cancellationToken);
            });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new ProviderRefusedException("guard.unavailable: the saved pre-push hook's identity or location could not be verified.", exception);
        }
    }

    private static ProcessResult RunWindowsSavedHook(string directory, string original, string input, string remoteName,
        string remoteAddress, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        // Git for Windows supplies its shell. Pass paths and remote arguments as separate arguments.
        const string alias = "alias.vericairn-saved-hook=!f() { input=$1; shift; exec \"$@\" < \"$input\"; }; f";
        foreach (string argument in new[] { "--no-pager", "-c", alias, "vericairn-saved-hook",
            input.Replace('\\', '/'), original.Replace('\\', '/'), remoteName, remoteAddress })
            start.ArgumentList.Add(argument);
        return BoundedProcess.Run(start, TimeSpan.FromMinutes(5), cancellationToken: cancellationToken);
    }

    private static ProcessResult RunUnixSavedHook(FileStream saved, string directory, string argumentZero, string input, string remoteName,
        string remoteAddress, Action? afterVerification, CancellationToken cancellationToken)
    {
        // The private directory is outside the checkout. A replacement at the saved hook path cannot
        // redirect either the verified read or the execution pathname.
        DirectoryInfo scratch = Directory.CreateTempSubdirectory("vericairn-saved-hook-");
        try
        {
            using OpenedDirectory temporary = OpenUnredirectedRoot(scratch.FullName);
            byte[] expected = SHA256.HashData(saved);
            saved.Position = 0;
            string identity;
            using (var snapshot = new FileStream(temporary.CreateFile(Previous,
                UnixFileMode.UserRead | UnixFileMode.UserExecute, exactMode: true), FileAccess.Write))
            {
                saved.CopyTo(snapshot);
                snapshot.Flush(flushToDisk: true);
                identity = Identity(snapshot.SafeFileHandle);
            }
            using var verified = new FileStream(temporary.OpenPinnedRead(Previous), FileAccess.Read);
            if (Identity(verified.SafeFileHandle) != identity || !SHA256.HashData(verified).AsSpan().SequenceEqual(expected))
                throw new ProviderRefusedException(RecoverOriginal);
            RequireNativeImage(verified);
            using var replay = Open(input);
            var start = new ProcessStartInfo(Path.Combine(scratch.FullName, Previous)) { WorkingDirectory = directory,
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            start.ArgumentList.Add(remoteName);
            start.ArgumentList.Add(remoteAddress);
            afterVerification?.Invoke();
            return BoundedProcess.Run(start, TimeSpan.FromMinutes(5), cancellationToken: cancellationToken,
                start: info => ContainedProcess.StartVerifiedUnix(info, argumentZero, replay));
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private static void RequireChainable(OpenedDirectory hooks, string leaf, string expectedIdentity)
    {
        if (OperatingSystem.IsWindows()) return;
        using var file = new FileStream(hooks.OpenPinnedRead(leaf), FileAccess.Read);
        if (Identity(file.SafeFileHandle) != expectedIdentity) throw new ProviderRefusedException(RecoverOriginal);
        RequireNativeImage(file);
    }

    private static void RequireNativeImage(FileStream executable)
    {
        // The kernel passes the execution pathname to a shebang interpreter in place of argv[0]. A
        // protected snapshot preserves argv[0] for native images, while a script would see its staging path.
        executable.Position = 0;
        Span<byte> header = stackalloc byte[4];
        int length = executable.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        executable.Position = 0;
        if (length == header.Length)
        {
            uint magic = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (OperatingSystem.IsLinux() && magic == 0x7f454c46
                || OperatingSystem.IsMacOS() && magic is 0xfeedface or 0xfeedfacf or 0xcefaedfe or 0xcffaedfe
                    or 0xcafebabe or 0xbebafeca or 0xcafebabf or 0xbfbafeca) return;
        }
        throw new ProviderRefusedException("guard.unavailable: this Unix pre-push hook cannot be chained with its original invocation. Run it separately or restore the saved hook with changes guard --remove.");
    }
}
