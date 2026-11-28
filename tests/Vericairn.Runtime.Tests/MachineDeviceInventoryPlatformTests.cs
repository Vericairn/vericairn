// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class MachineDeviceInventoryPlatformTests
{
    [Fact]
    public void AClassifiedLockedSecretServiceKeyIsListedAtIntent()
    {
        using var run = new RunEstate(recordFormat: 3);
        string device = Ulid.NewUlid().Value;
        var previous = MachineDeviceInventory.NativeSource.Value;
        MachineDeviceInventory.NativeSource.Value = () => LinuxDeviceInventory.Inspect((path, method, arguments) =>
        {
            if (method == "org.freedesktop.Secret.Service.SearchItems")
            {
                Assert.Equal(["{'application': 'vericairn'}"], arguments);
                return (0, "(@ao [], [objectpath '/fixture/locked'])");
            }
            Assert.Equal("/fixture/locked", path);
            Assert.Equal("org.freedesktop.DBus.Properties.Get", method);
            Assert.Equal(["org.freedesktop.Secret.Item", "Attributes"], arguments);
            return (0, $"(<{{'application': 'vericairn', 'device': '{device}'}}>,)");
        }, knownBus: true);
        try
        {
            MachineDeviceInventory.Remember(device, person: false, presence: false, SecretServiceCustody.Kind);
            RunResponse response = run.Start("claude-code", "claude", run.Report("locked-secret-service"));
            Assert.True(response.Ok, response.Message);
            Assert.Equal("observed-success", run.Settled(response.Run).Status);
            JsonElement exposure = run.Estate.Load().ById[response.Run].Body.GetProperty("execution").GetProperty("exposure");
            Assert.Contains(exposure.GetProperty("listedDevices").EnumerateArray(), item => item.GetString() == device);
        }
        finally { MachineDeviceInventory.NativeSource.Value = previous; }
    }

    [Fact]
    public void ARegisteredCngAliasNamesTheRotatedDeviceAndItsPathInTheRefusal()
    {
        using var run = new RunEstate(recordFormat: 3);
        string registry = Path.Combine(run.Scratch, "platform-home");
        string otherHome = Path.Combine(run.Scratch, "rotated-custody");
        string device = Ulid.NewUlid().Value;
        string rotatedKey = Ulid.NewUlid().Value;
        string keys = OwnerOnlyState.CreateDirectory(Path.Combine(otherHome, "keys"), otherHome);
        string alias = Path.Combine(keys, device + ".cng");
        OwnerOnlyState.WriteAllBytes(alias, Encoding.ASCII.GetBytes(rotatedKey));
        var previous = MachineDeviceInventory.SourceOverride.Value;
        MachineDeviceInventory.SourceOverride.Value = new(registry, null, () => WindowsDeviceInventory.Inspect(["Fixture CNG"],
            _ => (true, [WindowsDeviceInventory.DeviceNamePrefix + rotatedKey])));
        try
        {
            using (EstateSession.Open(run.Estate.Root, readOnly: false, otherHome)) { }
            var inventory = MachineDeviceInventory.Read();
            Assert.Contains(device, inventory.Held);
            Assert.DoesNotContain(rotatedKey, inventory.Held);

            string report = run.Report("rotated-cng");
            RunResponse response = run.Start("claude-code", "claude", report);
            Assert.False(response.Ok);
            Assert.Contains("windows-cng", response.Message, StringComparison.Ordinal);
            Assert.Contains(alias, response.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(report));
        }
        finally { MachineDeviceInventory.SourceOverride.Value = previous; }
    }
}
