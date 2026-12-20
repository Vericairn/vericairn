// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.AccessControl;
using System.Security.Principal;
using Vericairn.Adapters.Git;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitPushGuardHookTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DoctorAndCheckedWorktreeRefuseAWindowsLauncherWithDeniedFileAccess(bool hosted, bool denyAssembly)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("This test exercises Windows file access control.");
            return;
        }

        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string host = Path.Combine(probe.Root, "command.exe");
        File.Copy(Environment.ProcessPath!, host);
        string[] command = [host];
        if (hosted)
        {
            string assembly = Path.Combine(probe.Root, "command.dll");
            File.Copy(typeof(GitPushGuardHookTests).Assembly.Location, assembly);
            command = [host, assembly];
        }
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        GitPushGuardHooks.Install(clone, probe.Root, "repository", command, keepExisting: false);
        string worktree = Path.Combine(probe.Root, "linked");
        probe.Git("worktree", "add", "--detach", worktree, "HEAD");
        GitPushGuardHooks.Finding baseline = GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", command, repair: false);
        Assert.Equal("present", baseline.State);
        GitPushGuardHooks.RequirePresent(worktree, probe.Repository, clone.Identity, probe.Root, "repository", command);

        var entry = new FileInfo(denyAssembly ? command[1] : host);
        FileSecurity denied = entry.GetAccessControl(AccessControlSections.Access);
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        FileSystemRights right = denyAssembly ? FileSystemRights.ReadData : FileSystemRights.ExecuteFile;
        var rule = new FileSystemAccessRule(identity.User!, right, AccessControlType.Deny);
        denied.AddAccessRule(rule);
        entry.SetAccessControl(denied);
        try
        {
            Assert.True(File.Exists(entry.FullName), $"The file denying {right} must still be visible.");
            GitPushGuardHooks.Finding refused = GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", command, repair: true);
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"Hosted={hosted}, denied={right}, visible=True, doctor before={baseline.State}, doctor after={refused.State}.");
            Assert.True(refused.State == "missing" && refused.Detail.Contains("current command line cannot run", StringComparison.Ordinal),
                $"Doctor reported {refused.State} for hosted={hosted}, denied={right}.");
            Assert.Throws<ProviderRefusedException>(() =>
                GitPushGuardHooks.RequirePresent(worktree, probe.Repository, clone.Identity, probe.Root, "repository", command));
        }
        finally
        {
            denied.RemoveAccessRuleSpecific(rule);
            entry.SetAccessControl(denied);
        }
    }
}
