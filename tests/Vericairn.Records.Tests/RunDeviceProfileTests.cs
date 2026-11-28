// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;

namespace Vericairn.Records.Tests;

public sealed class RunDeviceProfileTests
{
    [Theory]
    [InlineData("embedded", false)]
    [InlineData("local-socket", false)]
    [InlineData("loopback", true)]
    [InlineData("local-network", true)]
    [InlineData("relay", true)]
    public void TheReaderOnlyAcceptsLocalProfilesForARunDevice(string profile, bool refused)
    {
        using var estate = new TestEstate(recordFormat: 3);
        string id = Ulid.NewUlid(estate.Clock.AddSeconds(1)).Value;
        var store = new FileKeyStore(Path.Combine(estate.Root, "fixture-home"));
        string publicKey = RecordSigning.EncodePublicKey(store.Create(id));
        var device = estate.Add("device", estate.BuilderId, JsonSerializer.Serialize(new
        {
            principal = estate.BuilderId, name = "Run device", platform = "linux", custody = "file-owner-only",
            algorithm = RecordSigning.Algorithm, publicKey, profiles = new[] { profile }, presence = "none", purpose = "run",
        }), id: id, signer: new StoreSigner(store, id));

        Assert.Equal(refused, estate.Load().Findings.Any(finding => finding.Code == "device.purpose"
            && finding.Location.StartsWith(device.ExpectedPath, StringComparison.Ordinal)));
    }
}
