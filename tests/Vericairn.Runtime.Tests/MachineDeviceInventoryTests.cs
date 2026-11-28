// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class MachineDeviceInventoryTests
{
    [Fact]
    public void AKeyWithNoDeviceRecordRefusesAdmission()
    {
        using var run = new RunEstate(recordFormat: 3);
        var keys = new FileKeyStore(VericairnHome.Path());
        string unrecorded = Ulid.NewUlid().Value;
        keys.Create(unrecorded);
        try
        {
            RunResponse? refused = RunAdmissionServiceTests.Admission(run, new object())
                .Prepare(Request(run), null, out var admitted, out _);

            Assert.Null(admitted);
            Assert.Contains(unrecorded, refused?.Problem?.Message, StringComparison.Ordinal);
            Assert.Empty(run.Service.Runs().Runs);
        }
        finally
        {
            keys.Remove(unrecorded);
        }
    }

    [Fact]
    public void AFileKeyInAnotherVisibleHomeRefusesAdmission()
    {
        using var run = new RunEstate(recordFormat: 3);
        string profile = Path.Combine(run.Scratch, "profile");
        var keys = new FileKeyStore(Path.Combine(profile, "alternate", "state"));
        string unrecorded = Ulid.NewUlid().Value;
        keys.Create(unrecorded);
        MachineDeviceInventory.Profile.Value = profile;
        try
        {
            RunResponse? refused = RunAdmissionServiceTests.Admission(run, new object())
                .Prepare(Request(run), null, out var admitted, out _);

            Assert.Null(admitted);
            Assert.Contains(unrecorded, refused?.Problem?.Message, StringComparison.Ordinal);
        }
        finally
        {
            MachineDeviceInventory.Profile.Value = null;
        }
    }

    [Fact]
    public void CustodyDiscoveryFindsLinkedHomesAndRegistersExternalHomesAtFirstUse()
    {
        using var run = new RunEstate(recordFormat: 3);
        string profile = Path.Combine(run.Scratch, "profile");
        string registry = Path.Combine(run.Scratch, "registry");
        string outside = Path.Combine(run.Scratch, "other-volume", "vericairn-home");
        string linked = Path.Combine(run.Scratch, "elsewhere", "linked-home");
        string inside = Path.Combine(profile, "work", "old-home");
        Directory.CreateDirectory(profile);
        string external = Ulid.NewUlid().Value, link = Ulid.NewUlid().Value, visible = Ulid.NewUlid().Value;
        new FileKeyStore(outside).Create(external);
        new FileKeyStore(linked).Create(link);
        new FileKeyStore(inside).Create(visible);
        WorkspaceCleanupTests.DirectoryLink(Path.Combine(profile, "vericairn"), linked);
        var previous = MachineDeviceInventory.SourceOverride.Value;
        MachineDeviceInventory.SourceOverride.Value = new(profile, registry, null, () => new([], []));
        try
        {
            var inventory = MachineDeviceInventory.Read();
            Assert.DoesNotContain(external, inventory.Held);
            Assert.Contains(link, inventory.Held);
            Assert.Contains(visible, inventory.Held);

            // The external home already has a key. Merely opening an estate for use there remembers
            // the home on this machine without creating or rotating a device.
            using (EstateSession.Open(run.Estate.Root, readOnly: false, outside)) { }
            inventory.Refresh();
            Assert.Contains(external, inventory.Held);

            var refusals = inventory.Refusals(run.Estate.Load(), run.Estate.BuilderId);
            Assert.Contains(refusals, refusal => refusal.Device == external && refusal.Reason.Contains(outside, StringComparison.Ordinal));
            Assert.Contains(refusals, refusal => refusal.Device == link && refusal.Reason.Contains(linked, StringComparison.Ordinal));
            Assert.DoesNotContain(refusals, refusal => refusal.Device == "unknown");
        }
        finally { MachineDeviceInventory.SourceOverride.Value = previous; }
    }

    [Fact]
    public void AProfileWalkStopsAtItsBoundAndExplainsTheRefusal()
    {
        using var run = new RunEstate(recordFormat: 3);
        string profile = Path.Combine(run.Scratch, "big-profile");
        for (int i = 0; i < 200; i++)
            for (int j = 0; j < 100; j++)
                Directory.CreateDirectory(Path.Combine(profile, "directory-" + i, "child-" + j));

        var previous = MachineDeviceInventory.Profile.Value;
        MachineDeviceInventory.Profile.Value = profile;
        try
        {
            MachineDeviceInventory inventory = MachineDeviceInventory.Read();
            Assert.Contains(inventory.Refusals(run.Estate.Load(), run.Estate.BuilderId),
                refusal => refusal.Device == "unknown" && refusal.Reason.Contains(profile, StringComparison.Ordinal)
                    && refusal.Reason.Contains("discovery exceeded", StringComparison.Ordinal));
        }
        finally { MachineDeviceInventory.Profile.Value = previous; }
    }

    [Fact]
    public void ALaunchUsesOneNativeSnapshotUntilItsFinalCustodyCheck()
    {
        using var run = new RunEstate(recordFormat: 3);
        var previous = MachineDeviceInventory.NativeSource.Value;
        int reads = 0;
        MachineDeviceInventory.NativeSource.Value = () => { reads++; return new([], []); };
        int readsAtDispatch = 0;
        HookedLauncher.Install(run, command: () => readsAtDispatch = reads);
        try
        {
            RunResponse response = run.Start("claude-code", "claude", run.Report("one-custody-snapshot"));
            Assert.True(response.Ok, response.Message);
            run.Settled(response.Run);
            Assert.Equal(1, readsAtDispatch);
            Assert.Equal(2, reads);
        }
        finally { MachineDeviceInventory.NativeSource.Value = previous; }
    }

    [Theory]
    [InlineData("windows-cng")]
    [InlineData("macos-keychain")]
    [InlineData("linux-secret-service")]
    public void NativeKeysAreListedWhenClassifiedAndRefusedWhenUnclassified(string kind)
    {
        using var run = new RunEstate(recordFormat: 3);
        string foreign = Ulid.NewUlid().Value;
        MachineDeviceInventory.NativeSource.Value = () => new([new(foreign, kind)], []);
        var admission = RunAdmissionServiceTests.Admission(run, new object());
        try
        {
            RunResponse? refused = admission.Prepare(Request(run), null, out var stopped, out _);
            Assert.Null(stopped);
            Assert.Contains(foreign, refused?.Problem?.Message, StringComparison.Ordinal);

            MachineDeviceInventory.Remember(foreign, person: false, presence: false, kind);
            Assert.Null(admission.Prepare(Request(run), null, out var admitted, out _));
            JsonElement exposure = run.Estate.Load().ById[admitted!.Intent.Id].Body.GetProperty("execution").GetProperty("exposure");
            Assert.Contains(exposure.GetProperty("listedDevices").EnumerateArray(), item => item.GetString() == foreign);
            Assert.Contains(exposure.GetProperty("machineDevices").EnumerateArray(), item => item.GetString() == foreign);
        }
        finally
        {
            MachineDeviceInventory.NativeSource.Value = null;
        }
    }

    [Fact]
    public void AnUnreadableNativeInventoryRefusesAdmission()
    {
        using var run = new RunEstate(recordFormat: 3);
        MachineDeviceInventory.NativeSource.Value = () => new([], ["linux-secret-service"]);
        try
        {
            RunResponse? refused = RunAdmissionServiceTests.Admission(run, new object())
                .Prepare(Request(run), null, out var admitted, out _);
            Assert.Null(admitted);
            Assert.Contains("could not inventory linux-secret-service", refused?.Problem?.Message, StringComparison.Ordinal);
        }
        finally
        {
            MachineDeviceInventory.NativeSource.Value = null;
        }
    }

    [Fact]
    public void AFileKeyArrivingAfterIntentStopsDispatch()
    {
        using var run = new RunEstate(recordFormat: 3);
        var keys = new FileKeyStore(VericairnHome.Path());
        string arrived = Ulid.NewUlid().Value;
        HookedLauncher.Install(run, command: () => { if (!keys.Has(arrived)) keys.Create(arrived); });
        string report = run.Report("key-arriving-after-intent");
        try
        {
            RunResponse refused = run.Start("claude-code", "claude", report);

            Assert.False(refused.Ok);
            Assert.Contains(arrived, refused.Problem?.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(report));
        }
        finally
        {
            keys.Remove(arrived);
        }
    }

    [Fact]
    public void AFileKeyArrivingDuringTheFinalWorkspaceCheckStopsDispatch()
    {
        using var run = new RunEstate(recordFormat: 3);
        var keys = new FileKeyStore(VericairnHome.Path());
        string arrived = Ulid.NewUlid().Value;
        bool dispatching = false;
        HookedLauncher.Install(run, command: () => dispatching = true);
        var workspace = run.Service.Providers.Workspace("git")!;
        run.Service.Providers.Register(new WorkspaceHistoryHook(workspace, () =>
        {
            if (dispatching && !keys.Has(arrived)) keys.Create(arrived);
        }));
        string report = run.Report("key-arriving-during-final-workspace-check");
        try
        {
            RunResponse refused = run.Start("claude-code", "claude", report);

            Assert.True(keys.Has(arrived));
            Assert.False(refused.Ok);
            Assert.Contains(arrived, refused.Problem?.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(report));
        }
        finally
        {
            keys.Remove(arrived);
        }
    }

    [Fact]
    public void SecretServiceMetadataReportsLockedItemsWithoutGettingTheirValues()
    {
        string unlocked = Ulid.NewUlid().Value, locked = Ulid.NewUlid().Value;
        NativeDeviceInventory inventory = LinuxDeviceInventory.Inspect((path, method, args) =>
        {
            if (method == "org.freedesktop.Secret.Service.SearchItems")
            {
                Assert.Equal(["{'application': 'vericairn'}"], args);
                return (0, "([objectpath '/fixture/unlocked'], [objectpath '/fixture/locked'])");
            }
            Assert.Equal("org.freedesktop.DBus.Properties.Get", method);
            Assert.Equal(["org.freedesktop.Secret.Item", "Attributes"], args);
            string device = path == "/fixture/unlocked" ? unlocked : locked;
            return (0, $"(<{{'application': 'vericairn', 'device': '{device}'}}>,)");
        }, knownBus: true);
        Assert.Equal(new[] { unlocked, locked }.Order(StringComparer.Ordinal), inventory.Keys.Select(key => key.Device).Order(StringComparer.Ordinal));
        Assert.Empty(inventory.Unavailable);
    }

    [Theory]
    [InlineData(0, "([unexpected], [unexpected])")]
    [InlineData(1, "org.freedesktop.DBus.Error.AccessDenied")]
    public void BrokenOrInaccessibleSecretServiceMetadataRefusesLaunch(int code, string response)
    {
        using var run = new RunEstate(recordFormat: 3);
        var previous = MachineDeviceInventory.NativeSource.Value;
        MachineDeviceInventory.NativeSource.Value = () => LinuxDeviceInventory.Inspect((_, _, _) => (code, response), knownBus: true);
        try
        {
            RunResponse? refused = RunAdmissionServiceTests.Admission(run, new object())
                .Prepare(Request(run), null, out var admitted, out _);
            Assert.Null(admitted);
            Assert.Contains("linux-secret-service", refused?.Problem?.Message, StringComparison.Ordinal);
            Assert.Contains("gdbus", refused?.Problem?.Message, StringComparison.Ordinal);
        }
        finally { MachineDeviceInventory.NativeSource.Value = previous; }
    }

    [Fact]
    public void CngReadsOnlyDeviceNamesAndRefusesAnUnreadableProvider()
    {
        string software = Ulid.NewUlid().Value, hardware = Ulid.NewUlid().Value;
        NativeDeviceInventory Probe(bool readable) => WindowsDeviceInventory.Inspect(["Software", "Hardware"], provider => provider == "Software"
            ? (true, [WindowsDeviceInventory.DeviceNamePrefix + software, "unrelated-" + hardware, WindowsDeviceInventory.DeviceNamePrefix + "malformed"])
            : (readable, [WindowsDeviceInventory.DeviceNamePrefix + hardware, WindowsDeviceInventory.DeviceNamePrefix + software]));
        Assert.Equal(new[] { software, hardware }.Order(StringComparer.Ordinal), Probe(true).Keys.Select(key => key.Device).Order(StringComparer.Ordinal));
        Assert.Empty(Probe(true).Unavailable);

        using var run = new RunEstate(recordFormat: 3);
        var previous = MachineDeviceInventory.NativeSource.Value;
        MachineDeviceInventory.NativeSource.Value = () => Probe(false);
        try
        {
            MachineDeviceInventory.Remember(software, person: false, presence: false, "windows-cng");
            MachineDeviceInventory.Remember(hardware, person: false, presence: false, "windows-cng");
            RunResponse? refused = RunAdmissionServiceTests.Admission(run, new object())
                .Prepare(Request(run), null, out var admitted, out _);
            Assert.Null(admitted);
            Assert.Contains("windows-cng provider 'Hardware'", refused?.Problem?.Message, StringComparison.Ordinal);
            Assert.Contains("Restore read access", refused?.Problem?.Message, StringComparison.Ordinal);
        }
        finally { MachineDeviceInventory.NativeSource.Value = previous; }
    }

    [Fact]
    public void KeychainMetadataMatchesOnlyVericairnDeviceNames()
    {
        string device = Ulid.NewUlid().Value;
        Assert.Equal(device, MacDeviceInventory.DeviceFromAttributes("vericairn", device, null, null));
        Assert.Equal(device, MacDeviceInventory.DeviceFromAttributes(null, null, null, "com.vericairn.remote.presence." + device));
        Assert.Null(MacDeviceInventory.DeviceFromAttributes("example", device, "Example device " + device, null));
    }

    private sealed class WorkspaceHistoryHook(IWorkspaceProvider inner, Action checkedHistory) : IWorkspaceProvider
    {
        public ProviderDescriptor Descriptor => inner.Descriptor;

        public PreparedWorkspace Prepare(string clone, string branch, string? baseReference, string directory) =>
            inner.Prepare(clone, branch, baseReference, directory);

        public PreparedWorkspace PrepareClean(string clone, string branch, string? baseReference, string directory, string workspaceRoot) =>
            inner.PrepareClean(clone, branch, baseReference, directory, workspaceRoot);

        public WorkspaceHistory CheckHistory(string clone, string branch, string? baseReference, string directory, string workspaceRoot) =>
            inner.CheckHistory(clone, branch, baseReference, directory, workspaceRoot);

        public void CheckPreparedHistory(PreparedWorkspace workspace)
        {
            inner.CheckPreparedHistory(workspace);
            checkedHistory();
        }

        // The test repository has no instruction files. This hook also runs on the branches with the instruction-review gate.
        public string? CheckPreparedInstructions(PreparedWorkspace workspace, IReadOnlyDictionary<string, string> instructions) =>
            inner.Kind == "git" && instructions.Count == 0 ? null : "The custody fixture expects a Git workspace with no instruction files.";

        public WorkspaceSnapshot Capture(PreparedWorkspace workspace) => inner.Capture(workspace);

        public string? DiscardUnused(PreparedWorkspace workspace, WorkspaceSnapshot? exported, string brief) =>
            inner.DiscardUnused(workspace, exported, brief);
    }

    private static RunStartRequest Request(RunEstate run) =>
        new(run.Assignment, "generic", run.Estate.BuilderId, run.Estate.OperatorId, run.Resource,
            Settings: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["command"] = FakeHarness.Setting("generic", run.Report("machine-custody")),
            });
}
