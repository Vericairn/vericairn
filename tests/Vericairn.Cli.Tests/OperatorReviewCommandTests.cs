// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Daemon;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class OperatorReviewCommandTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOrdinaryListingNamesTheCommandsItsLocalOperatorCanRun(bool daemon)
    {
        CliHarness.EnsureHome();
        if (daemon) CliHarness.RequireDaemonTransport(tls: false);
        using var stop = new StoppedChangeFixture(signedBuilder: true, extraPayloadBytes: 512 * 1024);
        string root = stop.Service.Root;
        string by = stop.Resume.By;
        string device = Assert.Single(stop.Service.Session.Load().Current("device"), item => EstateModel.BodyString(item, "principal") == by).Id;
        string home = stop.Service.Session.Home;
        stop.Service.Dispose();
        Func<IReadOnlyList<IDeviceKeyStore>>? stores = DeviceKeyStores.AllOverride;
        DeviceKeyStores.AllOverride = () => [new FileKeyStore(home)];
        try
        {
            await using DaemonHost? host = daemon
                ? await DaemonHost.StartAsync(root, loopback: false, cancellationToken: TestContext.Current.CancellationToken)
                : null;
            string[] target = daemon ? ["--estate", root] : ["--estate", root, "--embedded"];

            CliHarness.Outcome listed = CliHarness.Run([.. target, "--json", "operator", "act", "--ready"]);
            Assert.True(listed.Code == 0, listed.Err);
            JsonElement held = Assert.Single(listed.Json.GetProperty("held").EnumerateArray());
            Assert.Equal($"vericairn changes observe --operation {stop.Operation.Id} --by {by} --cancel <reason>",
                held.GetProperty("clears").GetString());
            Assert.Equal($"vericairn operator act --review-request {stop.Request.Id} --device {device} --by {by}",
                held.GetProperty("completeReviewCommand").GetString());

            if (daemon)
            {
                CliHarness.Outcome exported = CliHarness.Run([.. target, "--json", "operator", "act", "--review-request",
                    stop.Request.Id, "--device", device, "--by", by]);
                Assert.True(exported.Code == 0, exported.Err);
                Assert.Equal(stop.Operation.Id, exported.Json.GetProperty("effect").GetProperty("id").GetString());
            }

            CliHarness.Outcome canceled = CliHarness.Run([.. target, "--json", "changes", "observe", "--operation",
                stop.Operation.Id, "--by", by, "--cancel", "The test no longer needs this hold."]);
            Assert.True(canceled.Code == 0, canceled.Err + canceled.Out);
            Assert.Equal("canceled", canceled.Json.GetProperty("status").GetString());
            Assert.Equal(0, stop.Pushes);
        }
        finally { DeviceKeyStores.AllOverride = stores; }
    }

    [Fact]
    public void TheSignedLocalCommandExportsTheCompleteCanonicalRendering()
    {
        const int limit = 512 * 1024;
        using var stop = new StoppedChangeFixture(extraPayloadBytes: limit);
        using var signer = stop.DesktopSigner();
        string[] command = ["--estate", stop.Service.Root, "operator", "act", "--review-request", stop.Request.Id, "--device", signer.Device, "--by", stop.Resume.By];

        using IDisposable local = stop.Service.ForLocalSocketRequest();
        CliHarness.Outcome unsigned = CliHarness.RunWithApi(stop.Service, null, command);
        Assert.Equal(1, unsigned.Code);
        Assert.Empty(unsigned.Out);

        using IDisposable signed = stop.Service.ForDeviceRequest(signer.Device, signer.PublicKey);
        CliHarness.Outcome listed = CliHarness.RunWithApi(stop.Service, null,
            "--estate", stop.Service.Root, "operator", "act", "--ready", "--by", stop.Resume.By);
        Assert.True(listed.Code == 0, listed.Err);
        Assert.Contains($"vericairn operator act --review-request {stop.Request.Id} --device {signer.Device} --by {stop.Resume.By}",
            listed.Out, StringComparison.Ordinal);
        CliHarness.Outcome canonical = CliHarness.RunWithApi(stop.Service, null, command);
        Assert.True(canonical.Code == 0, canonical.Err);
        byte[] bytes = Encoding.UTF8.GetBytes(canonical.Out);
        Assert.True(bytes.Length > limit);
        string hash = ContentHash.Sha256(bytes);
        Assert.Contains(hash, canonical.Err, StringComparison.Ordinal);

        CliHarness.Outcome envelope = CliHarness.RunWithApi(stop.Service, null, [.. command, "--json"]);
        Assert.True(envelope.Code == 0, envelope.Err);
        JsonElement json = envelope.Json;
        Assert.Equal(stop.Request.ComputedHash, json.GetProperty("request").GetProperty("hash").GetString());
        Assert.Equal(stop.Operation.ComputedHash, json.GetProperty("effect").GetProperty("hash").GetString());
        Assert.Equal(hash, json.GetProperty("hash").GetString());
        Assert.Empty(stop.Service.Records("operator-request-close"));
        Assert.Equal(0, stop.Pushes);
    }
}
