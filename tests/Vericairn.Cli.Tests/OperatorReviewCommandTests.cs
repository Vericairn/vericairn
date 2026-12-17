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
    public async Task ALocalListingDistinguishesRequestRepairFromPreparationThatNeedsTheOriginalProvider(bool daemon)
    {
        CliHarness.EnsureHome();
        if (daemon) CliHarness.RequireDaemonTransport(tls: false);
        using var stop = new StoppedChangeFixture(signedBuilder: true, requestPending: !daemon);
        if (daemon) stop.InterruptReplacement(afterSignedInvalidation: false);
        string root = stop.Service.Root;
        string by = stop.Resume.By;
        string home = stop.Service.Session.Home;
        stop.Service.Dispose();
        Func<IReadOnlyList<IDeviceKeyStore>>? stores = DeviceKeyStores.AllOverride;
        DeviceKeyStores.AllOverride = () => [new FileKeyStore(home)];
        try
        {
            await using DaemonHost? host = daemon
                ? await DaemonHost.StartAsync(root, loopback: false, cancellationToken: TestContext.Current.CancellationToken)
                : null;
            string[] target = ["--estate", root, "--json"];
            CliHarness.Outcome listed = CliHarness.Run([.. target, "operator", "act", "--ready"]);
            Assert.True(listed.Code == 0, listed.Err);
            JsonElement item = Assert.Single(listed.Json.GetProperty("held").EnumerateArray());
            CliHarness.Outcome recovered = CliHarness.Run([.. target, "changes", "push", "--recover", stop.Operation.Id, "--by", by]);
            if (daemon)
            {
                Assert.False(item.TryGetProperty("recoveryCommand", out _));
                Assert.Contains("provider is unavailable", item.GetProperty("reason").GetString(), StringComparison.Ordinal);
                Assert.Contains("provider is unavailable", recovered.Json.GetProperty("message").GetString(), StringComparison.Ordinal);
                Assert.Equal(0, stop.Pushes);
                return;
            }

            Assert.Equal($"vericairn changes push --recover {stop.Operation.Id} --by {by}",
                item.GetProperty("recoveryCommand").GetString());
            Assert.Equal("not-started", recovered.Json.GetProperty("status").GetString());
            Assert.Equal(stop.Operation.Id, recovered.Json.GetProperty("operation").GetProperty("id").GetString());
            CliHarness.Outcome repaired = CliHarness.Run([.. target, "operator", "act", "--ready"]);
            Assert.True(repaired.Code == 0, repaired.Err);
            Assert.False(Assert.Single(repaired.Json.GetProperty("held").EnumerateArray()).TryGetProperty("recoveryCommand", out _));
            Assert.Equal(0, stop.Pushes);
        }
        finally { DeviceKeyStores.AllOverride = stores; }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AnOrdinaryListingNamesTheCommandsItsLocalOperatorCanRun(bool daemon, bool oversized)
    {
        CliHarness.EnsureHome();
        if (daemon) CliHarness.RequireDaemonTransport(tls: false);
        using var stop = new StoppedChangeFixture(signedBuilder: true, extraPayloadBytes: oversized ? 512 * 1024 : 1024);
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
            string[] target = ["--estate", root];
            string[] export = ["--json", "operator", "act", "--review-request", stop.Request.Id, "--device", device, "--by", by];

            JsonElement held = ListHeld(target);
            Assert.Equal(!oversized, held.GetProperty("localPreviewAvailable").GetBoolean());

            if (daemon)
            {
                Assert.Equal($"vericairn operator act --review-request {stop.Request.Id} --device {device} --by {by}",
                    held.GetProperty("completeReviewCommand").GetString());
                CliHarness.Outcome exported = CliHarness.Run([.. target, .. export]);
                Assert.True(exported.Code == 0, exported.Err);
                Assert.Equal(stop.Operation.Id, exported.Json.GetProperty("effect").GetProperty("id").GetString());
                Assert.Equal(stop.Request.ComputedHash, exported.Json.GetProperty("request").GetProperty("hash").GetString());
            }
            else
            {
                AssertNeedsDaemon(held);
                CliHarness.Outcome unavailable = CliHarness.Run([.. target, .. export]);
                Assert.NotEqual(0, unavailable.Code);
                Assert.Contains("No local daemon", unavailable.Err, StringComparison.Ordinal);
            }

            // Explicit embedded execution cannot use a daemon even when ordinary discovery just found one.
            AssertNeedsDaemon(ListHeld([.. target, "--embedded"]));
            CliHarness.Outcome explicitEmbedded = CliHarness.Run([.. target, "--embedded", .. export]);
            Assert.NotEqual(0, explicitEmbedded.Code);
            Assert.Contains("Leave embedded mode", explicitEmbedded.Err, StringComparison.Ordinal);

            CliHarness.Outcome canceled = CliHarness.Run([.. target, "--json", "changes", "observe", "--operation",
                stop.Operation.Id, "--by", by, "--cancel", "The test no longer needs this hold."]);
            Assert.True(canceled.Code == 0, canceled.Err + canceled.Out);
            Assert.Equal("canceled", canceled.Json.GetProperty("status").GetString());
            Assert.Equal(0, stop.Pushes);

            JsonElement ListHeld(string[] options)
            {
                CliHarness.Outcome listed = CliHarness.Run([.. options, "--json", "operator", "act", "--ready"]);
                Assert.True(listed.Code == 0, listed.Err);
                JsonElement item = Assert.Single(listed.Json.GetProperty("held").EnumerateArray());
                Assert.Equal($"vericairn changes observe --operation {stop.Operation.Id} --by {by} --cancel <reason>",
                    item.GetProperty("clears").GetString());
                return item;
            }
        }
        finally { DeviceKeyStores.AllOverride = stores; }

        static void AssertNeedsDaemon(JsonElement held)
        {
            Assert.False(held.TryGetProperty("completeReviewCommand", out _));
            Assert.Contains("requires a signed local daemon connection", held.GetProperty("reason").GetString(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSignedLocalCommandExportsTheCompleteCanonicalRendering(bool oversized)
    {
        const int limit = 512 * 1024;
        using var stop = new StoppedChangeFixture(extraPayloadBytes: oversized ? limit : 1024);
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
        Assert.Equal(oversized, bytes.Length > limit);
        string hash = ContentHash.Sha256(bytes);
        Assert.Contains(hash, canonical.Err, StringComparison.Ordinal);

        CliHarness.Outcome envelope = CliHarness.RunWithApi(stop.Service, null, [.. command, "--json"]);
        Assert.True(envelope.Code == 0, envelope.Err);
        JsonElement json = envelope.Json;
        Assert.Equal(stop.Request.ComputedHash, json.GetProperty("request").GetProperty("hash").GetString());
        Assert.Equal(stop.Operation.ComputedHash, json.GetProperty("effect").GetProperty("hash").GetString());
        Assert.Equal(hash, json.GetProperty("hash").GetString());

        // An authenticated caller can have signed through custody that the CLI cannot access for a new request.
        stop.Service.KeyStores = [];
        CliHarness.Outcome unavailable = CliHarness.RunWithApi(stop.Service, null,
            "--estate", stop.Service.Root, "--json", "operator", "act", "--ready", "--by", stop.Resume.By);
        Assert.True(unavailable.Code == 0, unavailable.Err);
        JsonElement held = Assert.Single(unavailable.Json.GetProperty("held").EnumerateArray());
        Assert.False(held.TryGetProperty("completeReviewCommand", out _));
        Assert.Equal(stop.Request.Id, held.GetProperty("subject").GetProperty("id").GetString());
        Assert.Empty(stop.Service.Records("operator-request-close"));
        Assert.Equal(0, stop.Pushes);
    }
}
