// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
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

                return RunUnixSavedHook(saved, directory, input.Refs, (GitPushGuardInput.UnixInput)input.Native,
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
        if (native)
        {
            start.ArgumentList.Add(windows.RemoteName);
            start.ArgumentList.Add(input.RemoteAddress);
        }
        else
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(WindowsSavedScriptCommand(path.Replace('\\', '/'), windows.RemoteName, input.RemoteAddress));
        }
        afterVerification?.Invoke();
        return RunSavedHookWithPipe(start, input.Refs,
            (info, stdin) => ContainedProcess.StartVerifiedWindows(info, stdin, windows.EnvironmentBlock,
                native ? null : argument => $"\"{argument}\""), cancellationToken);
    }

    // Git for Windows' MSYS startup removes a pair of outer quotes in either glob mode.
    // Encode inner quotes and backslashes as octal escapes. Each backslash then starts
    // an escape for the shell, never for the MSYS command-line parser.
    internal static string WindowsSavedScriptCommand(string path, string remoteName, string remoteAddress) =>
        $"exec {Word(path)} {Word(remoteName)} {Word(remoteAddress)}";

    private static string Word(string argument) => "$'" + argument
        .Replace("\\", "\\134", StringComparison.Ordinal)
        .Replace("'", "\\047", StringComparison.Ordinal)
        .Replace("\"", "\\042", StringComparison.Ordinal) + "'";

    private static ProcessResult RunUnixSavedHook(FileStream saved, string directory,
        Stream input, GitPushGuardInput.UnixInput unix,
        Action? afterVerification, CancellationToken cancellationToken)
    {
        // The private directory is outside the checkout. A replacement at the saved hook path cannot
        // redirect either the verified read or the execution pathname.
        string scratchPath = CreateSavedHookDirectory();
        try
        {
            using OpenedDirectory temporary = OpenUnredirectedRoot(scratchPath);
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
            ProcessStartInfo start = SavedHookStart(Path.Combine(scratchPath, Previous), directory);
            afterVerification?.Invoke();
            return RunSavedHookWithPipe(start, input,
                (info, stdin) => ContainedProcess.StartVerifiedUnix(info, stdin, unix.Environment, unix.Arguments), cancellationToken);
        }
        finally
        {
            Directory.Delete(scratchPath, recursive: true);
        }
    }

    private static string CreateSavedHookDirectory()
    {
        // Select the physical temporary root before creating the private directory so an
        // alias cannot send creation and cleanup to different locations.
        string root = WorkspacePaths.Canonical(Path.GetTempPath());
        byte[] template = Encoding.UTF8.GetBytes(Path.Combine(root, "vericairn-saved-hook-XXXXXX") + "\0");
        if (mkdtemp(template) == 0)
            throw new IOException("The saved hook's private directory could not be created.");
        return Encoding.UTF8.GetString(template.AsSpan(0, template.Length - 1));
    }

#pragma warning disable SYSLIB1054
    [DllImport("libc", SetLastError = true)]
    private static extern nint mkdtemp([In, Out] byte[] pathTemplate);
#pragma warning restore SYSLIB1054

    private static ProcessResult RunSavedHookWithPipe(ProcessStartInfo start, Stream input,
        Func<ProcessStartInfo, SafeFileHandle, ContainedProcess> launch, CancellationToken cancellationToken)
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
                return Task.Factory.StartNew(() => Feed(input, pipe), CancellationToken.None,
                    TaskCreationOptions.LongRunning, TaskScheduler.Default);
            });
    }

    private static void Feed(Stream source, Stream destination)
    {
        using (destination)
        {
            byte[] buffer = new byte[8192];
            int count;
            while ((count = source.Read(buffer)) != 0)
            {
                try { destination.Write(buffer.AsSpan(0, count)); }
                catch (IOException)
                {
                    // A hook can finish without reading every ref. A closed read end is normal.
                    break;
                }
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
