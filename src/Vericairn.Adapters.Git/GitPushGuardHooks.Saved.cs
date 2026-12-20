// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Adapters.Git.GitPushGuardShim;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Adapters.Git;

internal static partial class GitPushGuardHooks
{
    internal static ProcessResult RunSavedHook(string directory, GitPushGuardInput input, string estate, string repository,
        Action? afterVerification = null, CancellationToken cancellationToken = default)
    {
        try
        {
            string path = Path.GetFullPath(input.Shim, directory);
            string administration = Path.GetDirectoryName(Path.GetDirectoryName(path))!;
            if (Path.GetDirectoryName(administration) is not string root) throw ChangedCheckout();
            Location parent = Locate(root);
            return Manage(parent, () =>
            {
                VerifyCheckout(directory, parent);
                using OpenedDirectory? hooks = OpenHooks(parent);
                RequirePrivateClone(parent, hooks);
                if (!EffectiveHooks(directory, parent, hooks)) throw new ProviderRefusedException(Shadowed);
                if (hooks is null || !SamePointer(hooks, Hook, path) || ReadHook(hooks, Hook) is not { Executable: true, Binding: { } binding } active
                    || !Matches(binding, parent, estate, repository) || PreviousHook(hooks, binding) is not { } previous)
                    throw new ProviderRefusedException(RecoverOriginal);
                if (OlderContract(active.Bytes))
                    throw new ProviderRefusedException("guard.unavailable: the saved hook needs the current launcher. Run vericairn doctor --repair-guard.");

                using var saved = new FileStream(hooks.OpenPinnedRead(Previous), FileAccess.Read);
                if (Identity(saved.SafeFileHandle) != previous.Identity || !hooks.CanExecute(Previous))
                    throw new ProviderRefusedException(RecoverOriginal);
                RequireEntry(hooks, Previous, previous.Identity);

                if (OperatingSystem.IsWindows())
                {
                    // The anchored directory handles and the saved file's share-read handle deny renames,
                    // deletion, and writes to the verified entry while Git for Windows opens it.
                    if (input.Native is not GitPushGuardInput.WindowsInput windows || !Path.IsPathFullyQualified(windows.Shell))
                        throw new ProviderRefusedException("guard.unavailable: the saved hook needs Git for Windows' shell. Run vericairn doctor --repair-guard.");
                    return RunWindowsSavedHook(saved, directory, Path.Combine(parent.Hooks, Previous), input,
                        windows, afterVerification, cancellationToken);
                }

                return RunUnixSavedHook(saved, directory, parent, hooks, input.Refs, (GitPushGuardInput.UnixInput)input.Native,
                    afterVerification, cancellationToken);
            });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new ProviderRefusedException("guard.unavailable: the saved pre-push hook's identity or location could not be verified.", exception);
        }
    }

    private static ProcessResult RunWindowsSavedHook(FileStream saved, string directory, string path,
        GitPushGuardInput input, GitPushGuardInput.WindowsInput windows,
        Action? afterVerification, CancellationToken cancellationToken)
    {
        // Keep native arguments away from the MSYS shell's path conversion. For scripts, let Git's shell
        // dispatch the saved interpreter and retain its normal conversion when the script calls native tools.
        bool native = saved.ReadByte() == 'M' && saved.ReadByte() == 'Z';
        ProcessStartInfo start = SavedHookStart(native ? path : windows.Shell, directory);
        byte[]? header = null;
        if (native)
        {
            start.ArgumentList.Add(windows.RemoteName);
            start.ArgumentList.Add(input.RemoteAddress);
        }
        else
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(WindowsSavedScriptDispatch);
            header = WindowsSavedScriptHeader(windows.UnderscoreEntry, path.Replace('\\', '/'),
                windows.RemoteName, input.RemoteAddress);
        }
        afterVerification?.Invoke();
        return RunSavedHookWithPipe(start, input.Refs,
            (info, stdin) => ContainedProcess.StartVerifiedWindows(info, stdin, windows.EnvironmentBlock),
            cancellationToken, header);
    }

    // Git for Windows' sh is Bash. On an unseekable pipe, read with a NUL delimiter
    // consumes only the field, so the verified script then inherits the remaining ref bytes.
    // Preserve a captured REPLY, since it may have been exported by the caller.
    // Bash uses _ for its own command tracking. A temporary assignment on exec
    // supplies the captured entry to the next interpreter without exporting dispatch state.
    private const string WindowsSavedScript = """
        set -- "${REPLY+x}" "${REPLY-}"
        unset REPLY
        while [ "$#" -lt 6 ]; do
            IFS= read -r -d '' REPLY || exit 1
            set -- "$@" "$REPLY"
        done
        if [ "$1" = x ]; then export REPLY="$2"; else unset REPLY; fi
        shift 2
        if [ -n "$1" ]; then
            _="${1#_=}" exec -- "${@:2}"
        else
            exec -- "${@:2}"
        fi
        """;

    // Only fixed program text crosses MSYS command-line parsing. Encode its inner quotes
    // so both glob modes see one short -c word with no embedded Windows quotes.
    internal static readonly string WindowsSavedScriptDispatch = "eval $'" + WindowsSavedScript
        .Replace("\\", "\\134", StringComparison.Ordinal)
        .Replace("'", "\\047", StringComparison.Ordinal)
        .Replace("\"", "\\042", StringComparison.Ordinal)
        .ReplaceLineEndings("\\012") + "'";

    internal static byte[] WindowsSavedScriptHeader(string? underscoreEntry, string path, string remoteName, string remoteAddress) =>
        Encoding.UTF8.GetBytes(underscoreEntry + '\0' + path + '\0' + remoteName + '\0' + remoteAddress + '\0');

    [UnsupportedOSPlatform("windows")]
    private static ProcessResult RunUnixSavedHook(FileStream saved, string directory, Location location, OpenedDirectory hooks,
        Stream input, GitPushGuardInput.UnixInput unix,
        Action? afterVerification, CancellationToken cancellationToken)
    {
        using UnixSnapshot snapshot = OpenUnixSnapshot(location, hooks, out bool cleanupPending);
        ProcessResult result;
        try
        {
            byte[] expected = SHA256.HashData(saved);
            saved.Position = 0;
            using (var output = new FileStream(snapshot.Directory.CreateFile(Previous,
                UnixFileMode.UserRead | UnixFileMode.UserExecute, exactMode: true), FileAccess.Write))
            {
                snapshot.SavedIdentity = Identity(output.SafeFileHandle);
                saved.CopyTo(output);
                output.Flush(flushToDisk: true);
            }
            using var verified = new FileStream(snapshot.Directory.OpenPinnedRead(Previous), FileAccess.Read);
            ProcessStartInfo start = SavedHookStart(Path.Combine(snapshot.Path, Previous), directory);
            afterVerification?.Invoke();
            // posix_spawn opens a path. Check the name of the verified directory along its entire ancestry.
            if (!HasProtectedUnixSnapshotPath(snapshot.Directory, snapshot.Path))
                throw new ProviderRefusedException(SnapshotUnavailable + " The selected snapshot path " + SnapshotAncestryProblem + ".");
            if (!snapshot.Directory.IsPrivateUnixDirectory()
                || Identity(verified.SafeFileHandle) != snapshot.SavedIdentity || !SHA256.HashData(verified).AsSpan().SequenceEqual(expected))
                throw new ProviderRefusedException(RecoverOriginal);
            RequireEntry(snapshot.Directory, Previous, snapshot.SavedIdentity!);
            result = RunSavedHookWithPipe(start, input,
                (info, stdin) => ContainedProcess.StartVerifiedUnix(info, stdin, unix.Environment, unix.Arguments,
                    snapshot.Directory.UnixSnapshotLease), cancellationToken);
        }
        finally { cleanupPending |= !snapshot.Remove(); }
        if (!cleanupPending) return result;
        string separator = result.StandardError.Length != 0 && !result.StandardError.EndsWith('\n') ? "\n" : string.Empty;
        return result with { StandardError = result.StandardError + separator + CleanupWarning + "\n" };
    }

    private static ProcessResult RunSavedHookWithPipe(ProcessStartInfo start, Stream input,
        Func<ProcessStartInfo, SafeFileHandle, ContainedProcess> launch, CancellationToken cancellationToken,
        byte[]? header = null)
    {
        using var pipe = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.None);
        return BoundedProcess.Run(start, TimeSpan.FromMinutes(5), cancellationToken: cancellationToken,
            start: info =>
            {
                using var client = new SafeFileHandle(pipe.ClientSafePipeHandle.DangerousGetHandle(), ownsHandle: false);
                return launch(info, client);
            },
            feedInput: () =>
            {
                pipe.DisposeLocalCopyOfClientHandle();
                return Task.Factory.StartNew(() => Feed(input, pipe, header), CancellationToken.None,
                    TaskCreationOptions.LongRunning, TaskScheduler.Default);
            });
    }

    private static void Feed(Stream source, Stream destination, byte[]? header)
    {
        using (destination)
        {
            try
            {
                if (header is not null) destination.Write(header);
                source.CopyTo(destination);
            }
            catch (IOException)
            {
                // A hook can finish without reading every ref. A closed read end is normal.
            }
        }
    }

    private static ProcessStartInfo SavedHookStart(string executable, string directory) => new(executable)
    {
        WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true,
        RedirectStandardError = true, CreateNoWindow = true,
    };

    private static void RequireChainable(OpenedDirectory hooks, string leaf, string expectedIdentity)
    {
        using var file = hooks.OpenPinnedRead(leaf);
        if (Identity(file) != expectedIdentity) throw new ProviderRefusedException(RecoverOriginal);
    }
}
