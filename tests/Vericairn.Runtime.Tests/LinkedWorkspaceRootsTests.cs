// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Processes;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[CollectionDefinition("linked workspace roots", DisableParallelization = true)]
public sealed class LinkedWorkspaceRootsTestGroup;

[Collection("linked workspace roots")]
public sealed class LinkedWorkspaceRootsTests
{
    [Theory]
    [InlineData("HOME")]
    [InlineData(VericairnHome.EnvironmentVariable)]
    [InlineData("TMPDIR")]
    public void WorkspacePreparationAdmissionAndSettlementAcceptLinkedConfiguredRoots(string variable)
    {
        using var root = new LinkedRoot(variable);
        Assert.StartsWith(root.Configured, variable == "TMPDIR" ? Path.GetTempPath() : VericairnHome.Path(), StringComparison.Ordinal);
        using var run = new RunEstate();
        string report = run.Report("linked-root");

        RunResponse prepared = run.Service.RunPrepare(PrepareOnlyWorkspaceTests.Request(run, report));
        Assert.True(prepared.Ok, prepared.Message);
        RunResponse started = run.Start("claude-code", "claude", report);
        Assert.True(started.Ok, started.Message);
        RunRow settled = run.Settled(started.Run);

        Assert.Equal("observed-success", settled.Status);
        Assert.Null(settled.Scope!.Problem);
        string launched = FakeHarness.Reports(report)[^1]["directory"]!.GetValue<string>();
        Assert.Equal(HarnessWorkspace.Canonical(prepared.Workspace!), HarnessWorkspace.Canonical(launched));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WorkspacePreparationRefusesLinksInTheCatalogueBelowTheResolvedHome(bool linkDirectory)
    {
        using var root = new LinkedRoot(VericairnHome.EnvironmentVariable);
        using var run = new RunEstate();
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        string workspace = Path.Combine(run.Scratch, "workspace");
        provider.Prepare(run.Clone, "work/linked-catalogue", null, workspace);
        string catalogue = Path.Combine(VericairnHome.Path(), "workspaces");
        string entry = Assert.Single(Directory.GetFiles(catalogue));
        string moved = Path.Combine(run.Scratch, "outside-catalogue");
        if (linkDirectory)
        {
            Directory.Move(catalogue, moved);
            Directory.CreateSymbolicLink(catalogue, moved);
        }
        else
        {
            File.Move(entry, moved);
            File.CreateSymbolicLink(entry, moved);
        }

        Assert.Throws<RegularFileHandle.LinkRefusedException>(() => provider.Prepare(run.Clone, "work/linked-catalogue", null, workspace));
    }

    [Fact]
    public async Task DelayedRunEstateDisposalRemovesTheKeyFromItsOriginalHome()
    {
        using var run = new RunEstate();
        var originalKeys = new FileKeyStore(VericairnHome.Path());
        Assert.True(originalKeys.Has(run.BuilderDevice));

        string otherHome = Directory.CreateTempSubdirectory("cleanup-home-").FullName;
        var otherKeys = new FileKeyStore(otherHome);
        Func<string?>? originalScope = VericairnHome.Scope;
        string? originalHome = Environment.GetEnvironmentVariable(VericairnHome.EnvironmentVariable);
        try
        {
            otherKeys.Create(run.BuilderDevice);
            var clock = new ClientClock();
            CancellationToken cancel = TestContext.Current.CancellationToken;
            TaskCompletionSource holdingStore = TestTiming.Signal();
            using var release = new ManualResetEventSlim();
            Task holding = Task.Run(() => run.Service.Session.Live.UpdateMeta("test-disposal", previous =>
            {
                holdingStore.TrySetResult();
                release.Wait(cancel);
                return previous ?? "observed";
            }), cancel);

            try
            {
                await holdingStore.Task.WaitAsync(TestTiming.HangTimeout, cancel);
                Task disposing = run.DisposeAsync(clock);
                clock.Elapse(TestTiming.HangTimeout);
                Assert.True(disposing.IsCompleted, "Fixture disposal waited for the held store.");
                await Assert.ThrowsAsync<TimeoutException>(() => disposing);

                // Switch the process home while the store still prevents the background cleanup from proceeding.
                VericairnHome.Scope = null;
                Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, otherHome);
            }
            finally
            {
                release.Set();
                try { await holding.WaitAsync(TestTiming.HangTimeout, cancel); }
                finally { await run.DisposeAsync(); }
            }

            Assert.False(originalKeys.Has(run.BuilderDevice), "Delayed disposal left the fixture key in its original home.");
            Assert.True(otherKeys.Has(run.BuilderDevice), "Delayed disposal removed a key from the other home.");
        }
        finally
        {
            Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, originalHome);
            VericairnHome.Scope = originalScope;
            originalKeys.Remove(run.BuilderDevice);
            WorkspaceCleanup.Delete(otherHome);
        }
    }

    private sealed class LinkedRoot : IDisposable
    {
        private readonly string scratch;
        private readonly Dictionary<string, string?> previous = new(StringComparer.Ordinal);
        private readonly Func<string?>? scope = VericairnHome.Scope;
        private readonly MachineDeviceInventory.Source? inventory = MachineDeviceInventory.SourceOverride.Value;

        internal LinkedRoot(string variable)
        {
            Assert.SkipWhen(OperatingSystem.IsWindows(), "HOME and TMPDIR are Unix settings and creating links requires Windows privilege.");
            scratch = Directory.CreateTempSubdirectory("linked-workspace-").FullName;
            string target = Directory.CreateDirectory(Path.Combine(scratch, "target")).FullName;
            string link = Path.Combine(scratch, "link");
            Directory.CreateSymbolicLink(link, target);
            Configured = Path.Combine(link, "configured");
            Directory.CreateDirectory(Configured);
            // Exercise the configured path while keeping machine custody confined to the fixture.
            MachineDeviceInventory.SourceOverride.Value = new(null, null, () => new([], []));
            VericairnHome.Scope = null;
            Set(VericairnHome.EnvironmentVariable, Path.Combine(scratch, "state"));
            if (variable == "HOME")
            {
                Set(VericairnHome.EnvironmentVariable, null);
                Set("XDG_CONFIG_HOME", null);
            }
            Set(variable, Configured);
        }

        internal string Configured { get; }

        private void Set(string name, string? value)
        {
            previous.TryAdd(name, Environment.GetEnvironmentVariable(name));
            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose()
        {
            foreach ((string name, string? value) in previous)
                Environment.SetEnvironmentVariable(name, value);
            VericairnHome.Scope = scope;
            MachineDeviceInventory.SourceOverride.Value = inventory;
            WorkspaceCleanup.Delete(scratch);
        }
    }
}
