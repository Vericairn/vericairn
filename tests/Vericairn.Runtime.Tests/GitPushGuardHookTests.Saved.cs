// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Adapters.Git;
using Vericairn.Runtime.Providers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitPushGuardHookTests
{
    [Fact]
    public void AReplacementAfterVerificationCannotChangeTheSavedHookInvocation()
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string launcher = Path.Combine(probe.Root, "command");
        Executable(launcher, "#!/bin/sh\nexit 0\n");
        string input = Path.Combine(probe.Root, "ref lines ' to replay");
        File.WriteAllText(input, "old ref new ref\n");
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string invocation = OperatingSystem.IsWindows() ? hook : Path.GetRelativePath(probe.Repository, hook);
        string saved = Path.Combine(clone.Hooks, GitPushGuardShim.Previous);
        string displaced = saved + ".displaced";
        const string environmentName = "VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT";
        const string remoteAddress = "/an/address with a space/$literal";
        string remoteName = "inspect";
        if (OperatingSystem.IsWindows())
        {
            remoteName = "quoted ' remote & name";
            Executable(hook, "#!/bin/sh\nprintf 'remote=<%s> address=<%s>\\n' \"$1\" \"$2\"; printf '%s\\n' \"$VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT\"; cat; exit 23\n");
        }
        else NativeSavedHookProbe.Write(hook);
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: true);

        bool verified = false;
        string? priorEnvironment = Environment.GetEnvironmentVariable(environmentName);
        Environment.SetEnvironmentVariable(environmentName, "inherited environment");
        try
        {
            ProcessResult result = GitPushGuardHooks.RunSavedHook(probe.Repository, invocation, input, probe.Root, "repository", remoteName,
                remoteAddress, cancellationToken: TestContext.Current.CancellationToken, afterVerification: () =>
                {
                    verified = true;
                    if (OperatingSystem.IsWindows())
                    {
                        Assert.ThrowsAny<IOException>(() => File.Move(saved, displaced));
                        Assert.ThrowsAny<IOException>(() =>
                        {
                            using var held = new FileStream(saved, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                        });
                    }
                    else
                    {
                        File.Move(saved, displaced);
                        Executable(saved, "#!/bin/sh\nprintf 'replacement ran\\n'\nexit 19\n");
                    }
                });
            Assert.True(verified);
            Assert.Equal(23, result.ExitCode);
            string prefix = OperatingSystem.IsWindows() ? string.Empty : $"argv0=<{invocation}>\n";
            Assert.Equal(prefix + $"remote=<{remoteName}> address=<{remoteAddress}>\ninherited environment\nold ref new ref\n",
                result.StandardOutput.Replace("\r\n", "\n", StringComparison.Ordinal));
            Assert.Equal(!OperatingSystem.IsWindows(), File.Exists(displaced));
        }
        finally
        {
            Environment.SetEnvironmentVariable(environmentName, priorEnvironment);
        }
    }

    [Fact]
    public void AnInterpretedUnixHookKeepsItsOriginalNameWhenRetentionWouldChangeItsInvocation()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows holds the original hook open against replacement while Git starts its interpreter.");
            return;
        }
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string launcher = Path.Combine(probe.Root, "command");
        Executable(launcher, "#!/bin/sh\nexit 0\n");
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        const string original = "#!/bin/sh\nprintf '%s\\n' \"$0\"\n";
        Executable(hook, original);

        ProviderRefusedException error = Assert.Throws<ProviderRefusedException>(() =>
            GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: true));
        Assert.Contains("cannot be chained with its original invocation", error.Message, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllText(hook));
        Assert.False(File.Exists(Path.Combine(clone.Hooks, GitPushGuardShim.Previous)));
    }
}
