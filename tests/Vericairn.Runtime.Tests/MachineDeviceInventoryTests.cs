// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Service;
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

    [Fact]
    public void KeychainMetadataMatchesOnlyVericairnDeviceNames()
    {
        string device = Ulid.NewUlid().Value;
        Assert.Equal(device, MacDeviceInventory.DeviceFromAttributes("vericairn", device, null, null));
        Assert.Equal(device, MacDeviceInventory.DeviceFromAttributes(null, null, null, "com.vericairn.remote.presence." + device));
        Assert.Null(MacDeviceInventory.DeviceFromAttributes("example", device, "Example device " + device, null));
    }

    private static RunStartRequest Request(RunEstate run) =>
        new(run.Assignment, "generic", run.Estate.BuilderId, run.Estate.OperatorId, run.Resource,
            Settings: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["command"] = FakeHarness.Setting("generic", run.Report("machine-custody")),
            });
}
