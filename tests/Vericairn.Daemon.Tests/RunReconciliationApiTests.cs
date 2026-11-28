// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Workers;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

[Collection("daemon")]
public sealed class RunReconciliationApiTests
{
    [Fact]
    public async Task ThePairedPhonesVerifiedPresenceClosesTheExactBatch()
    {
        await using LocalNetworkHarness harness = await LocalNetworkHarness.StartAsync(recordFormat: 3);
        CancellationToken token = TestContext.Current.CancellationToken;
        var presence = harness.AndroidPresence();
        string by = harness.Estate.OperatorId;
        RuntimeConnection phone = harness.Connections.Add(harness.Address, harness.Issue(by).Code,
            new PairingOptions("Phone") { PresenceKeyStore = presence });
        using VericairnClient client = harness.Connections.Connect(phone);
        string run = AddSettledReadingRun(harness);

        RunReconcileResponse local = await harness.Socket.RunReconcileAsync(new(), token);
        RunReconcileItem item = Assert.Single(local.Runs);
        Assert.Equal(run, item.Run);
        Assert.Equal(by, item.ObservedBy);
        Assert.Equal("run.reconcile-device", (await harness.Socket.RunReconcileAsync(new(by, [item.Settlement]), token)).Problem?.Code);

        RunReconcileResponse preview = await client.RunReconcileAsync(new(), token);
        Assert.Equal(item, Assert.Single(preview.Runs));
        Assert.Null(preview.Prepared);
        await Assert.ThrowsAsync<ClientRefusedException>(() => client.RunReconcileAsync(new(by, [item.Settlement]), token));
        RunReconcileResponse unattended = await client.RunReconcileAsync(
            new RunReconcileRequest(by, [item.Settlement]) { PresenceDevice = phone.Device }, token);
        Assert.Equal("run.reconcile-device", unattended.Problem?.Code);

        int before = presence.Signatures;
        RunReconcileResponse signed = await DeviceSignedRecords.ReconcileRunsWithPresenceAsync(client, preview, presence, phone.PresenceDevice!,
            review: prepared =>
            {
                Assert.Equal(before, presence.Signatures);
                JsonElement record = prepared.Record;
                Assert.Equal(by, record.GetProperty("by").GetString());
                JsonElement body = record.GetProperty("body");
                Assert.Equal("run-reconciliation", body.GetProperty("kind").GetString());
                Assert.Equal(item.Settlement, Assert.Single(body.GetProperty("facts").GetProperty("settlements").EnumerateArray()).GetString());
                return true;
            }, cancellationToken: token);
        Assert.True(signed.Ok, signed.Problem?.Message);
        Assert.Equal(before + 1, presence.Signatures);
        RecordWritten written = Assert.IsType<RecordWritten>(signed.Written);
        EstateModel model = harness.Estate.Load();
        Assert.Equal(phone.PresenceDevice, Assert.Single(model.ById[written.Id].Signatures).Device);
        Assert.Empty((await harness.Socket.RunReconcileAsync(new(), token)).Runs);
        LocalNetworkWrite kept = Assert.Single(LocalNetworkLedger.Read(Path.GetDirectoryName(DaemonHost.EndpointFilePath(harness.Estate.Root))!),
            write => write.Record == written.Id);
        Assert.Equal((phone.Device, "POST /v1/records/signed"), (kept.Device, kept.Operation));
    }

    private static string AddSettledReadingRun(LocalNetworkHarness harness)
    {
        var estate = harness.Estate;
        var keys = new FileKeyStore(Path.Combine(harness.DeviceHome, "fixture-supervisor"));
        string worker = Ulid.NewUlid().Value;
        var signer = new StoreSigner(keys, worker);
        string publicKey = RecordSigning.EncodePublicKey(keys.Create(worker));
        string by = estate.OperatorId;
        string local = harness.OperatorDevice;
        estate.SetClock(DateTimeOffset.UtcNow.AddSeconds(-2));
        estate.Add("device", by, $$"""
            {"principal":"{{by}}","name":"Fixture supervisor","platform":"macos","custody":"file-owner-only",
             "algorithm":"ecdsa-p256-sha256","publicKey":"{{publicKey}}","profiles":["embedded"],"presence":"none","purpose":"signing"}
            """, id: worker, signer: signer);
        WriteOutcome admitted = harness.Socket.DeviceAdmit(new(worker, by, "The fixture supervisor."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);

        estate.SetClock(DateTimeOffset.UtcNow);
        string run = Ulid.NewUlid().Value;
        string hash = ContentHash.Sha256([1]);
        const string choices = """
            {"model":"fixture","effort":"standard","provider":"fixture","destination":"local","dataBoundary":"local"}
            """;
        using JsonDocument inventory = JsonDocument.Parse($$"""
            [{"id":"fixture","kind":"harness","version":"1.0.0","hash":"{{hash}}","configurationHash":"{{hash}}",
              "environment":[],"destinations":[],"dependencies":[]}]
            """);
        string inventoryHash = ContentHash.Sha256(CanonicalJson.SerializeUtf8(inventory.RootElement));
        RecordEnvelope intent = estate.Add("operation", by, $$$$"""
            {"provider":"fixture","action":"agent-run","identity":"{{{{run}}}}","intent":"Fixture reading run.",
             "target":{"assignment":"fixture","principal":"{{{{estate.BuilderId}}}}","workspace":"fixture"},"status":"not-started","evidence":[],
             "cap":{"wallMinutes":1},"execution":{
                "configuration":"fixture","configurationHash":"{{{{hash}}}}","resolvedRevision":"1","harnessVersion":"1.0.0","role":"agent",
                "adapter":"disabled","contextPackage":"unknown",
                "requested":{{{{choices}}}},
                "provenance":[{"scope":"launcher","source":"fixture","policy":{"choices":{{{{choices}}}} }}],
                "allocation":{"unknown":[]},
                "environment":{"policy":"fixture","inventoryHash":"{{{{inventoryHash}}}}","variables":[],"inventory":{{{{inventory.RootElement.GetRawText()}}}}},
                "exposure":{"listedDevices":["{{{{local}}}}"],"handoffs":[],"labels":[],"verdict":"pass",
                            "facts":[{"kind":"reads","name":"outside text","source":"fixture","state":"present","unprobed":false}]}}}
            """, id: run, signer: signer);
        JsonObject body = JsonNode.Parse(intent.Body.GetRawText())!.AsObject();
        body["status"] = "canceled";
        body["observed"] = new JsonObject
        {
            ["summary"] = "The supervising worker observed the stand-in exit.",
            ["at"] = RecordParser.FormatTimestamp(estate.Clock.AddSeconds(1)),
        };
        RecordEnvelope settlement = estate.Add("operation", by, body.ToJsonString(), supersedes: intent.Id, signer: signer);
        string home = harness.Host.Service.Session.Home;
        long stamp = ExposureWriteReceipts.NextStamp(home, estate.Estate.Id, DateTimeOffset.UtcNow.UtcTicks)!.Value;
        ExposureWriteReceipts.Remember(home, estate.Estate.Id, settlement, new(stamp, [], [], intent.Reference));
        return run;
    }
}
