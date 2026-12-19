// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

/// <summary>Signed recovery of counted unsigned holds in a signatures-optional estate after the producer's authority ends.</summary>
public sealed class HeldUnsignedRecoveryTests
{
    private static readonly string[] ContributorRoles = ["contributor"];

    [Theory]
    [InlineData("first-request")]
    [InlineData("replacement-request")]
    [InlineData("former-audience")]
    [InlineData("fence-missing")]
    public void ACurrentOperatorRecoversACountedUnsignedHoldAfterTheProducersAuthorityEnds(string boundary)
    {
        using var fixture = new Fixture(renderAndHold: true);
        fixture.Grant();
        string producer = fixture.Estate.BuilderId;
        string current = fixture.Estate.OperatorId;
        ChangesPushRequest push = fixture.Push with { By = producer };
        RecordEnvelope stop = boundary == "replacement-request" ? InterruptReplacementRequest(fixture, push) : InterruptFirstRequest(fixture, push);
        RecordEnvelope? former = boundary == "former-audience" ? AddressFormerDelegate(fixture, stop) : null;
        if (boundary == "fence-missing") DeleteFence(fixture, stop);
        EndAuthority(fixture, producer);
        Assert.Contains("repository-write authority", fixture.Service.ChangesPush(push).Message, StringComparison.Ordinal);
        int inspections = fixture.Adapter.Inspections;
        Assert.True(fixture.Service.Session.Load().Counts(stop));

        using var runtime = EstateService.Open(fixture.Service.Root);
        runtime.Providers = fixture.Service.Providers;
        using var signer = new WritePresenceSigner(fixture.Estate, runtime, "desktop", charterPresence: null);
        using var local = runtime.ForLocalSocketRequest();
        using var device = runtime.ForDeviceRequest(signer.Device, signer.PublicKey);
        OperatorHeldItem held = Assert.Single(runtime.OperatorActItems(current, heldCommands: true).Held);
        var recover = new ChangesPushRequest("", "", "", current) { Recover = stop.Id };
        ChangeResponse recovered = runtime.ChangesPush(recover);
        EstateModel after = runtime.Session.Load();
        Assert.False(after.Findings.HasErrors, string.Join('\n', after.Findings));
        Assert.False(after.ById[stop.Id].HasSignatures);
        Assert.Equal(stop.Reference, after.Latest(stop).Reference);
        Assert.Equal(inspections, fixture.Adapter.Inspections);
        Assert.Equal(0, fixture.Adapter.Pushes);

        if (boundary == "fence-missing")
        {
            // Without the runtime's independent evidence for the exact unsigned record, nobody can attach a request to it.
            Assert.Null(held.RecoveryCommand);
            Assert.Equal("reconciliation", held.Availability);
            Assert.False(recovered.Ok);
            Assert.Empty(after.About(stop.Id, "operator-request"));
            return;
        }

        Assert.Equal(stop.Id, recovered.Operation?.Id);
        RecordEnvelope request = Assert.Single(after.About(stop.Id, "operator-request"), item => item.Id != former?.Id);
        Assert.Equal($"vericairn changes push --recover {stop.Id} --by {current}", held.RecoveryCommand);
        Assert.Null(Assert.Single(runtime.OperatorActItems(current).Held).RecoveryCommand);
        Assert.Equal(stop.Reference, request.Subject);
        Assert.Equal(producer, EstateModel.BodyString(request, "askedBy"));
        Assert.Equal(current, request.By);
        Assert.Equal(current, EstateModel.BodyString(request, "to"));
        Assert.Equal(signer.Device, Assert.Single(request.Signatures).Device);
        Assert.True(SignatureChecks.IsAuthentic(after, request));
        if (former is not null)
        {
            Assert.Equal(former.Id, EstateModel.BodyString(request, "readdresses"));
            Assert.Equal(former.ComputedHash, EstateModel.BodyString(request, "readdressesHash"));
            Assert.Equal(former.Reference, after.Latest(former).Reference);
        }
        Assert.Equal(request.Id, Assert.Single(runtime.OperatorActItems(current, heldCommands: true).Held).Subject.Id);
        Assert.Equal(stop.Id, runtime.ChangesPush(recover).Operation?.Id);
        Assert.Equal(former is null ? 1 : 2, runtime.Session.Load().About(stop.Id, "operator-request").Count());
    }

    [Fact]
    public void ACurrentOperatorRePreparesAnUnsignedMarkerOnlyHoldForItsOriginalRequester()
    {
        using var fixture = new Fixture(renderAndHold: true);
        fixture.Grant();
        string producer = fixture.Estate.BuilderId;
        string current = fixture.Estate.OperatorId;
        ChangesPushRequest push = fixture.Push with { By = producer };
        RecordWritten written = Assert.IsType<RecordWritten>(fixture.Service.ChangesPush(push).Operation);
        RecordEnvelope stop = fixture.Service.Session.Load().ById[written.Id];
        Assert.False(stop.HasSignatures);
        RecordEnvelope original = Assert.Single(fixture.Service.Session.Load().About(stop.Id, "operator-request"));
        fixture.Adapter.Outgoing = $"commit {Head}\nThe replacement rendering has a new patch.\n";
        fixture.Service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Supersedes == stop.Id))
                throw new IOException("The invalidation of the unsigned hold could not be stored.");
        };
        try { Assert.False(fixture.Service.ChangesPush(push).Ok); }
        finally { fixture.Service.BeforeValidatingRecords = null; }
        Assert.Equal(stop.Reference, fixture.Service.Session.Load().Latest(stop).Reference);
        EndAuthority(fixture, producer);
        Assert.Contains("repository-write authority", fixture.Service.ChangesPush(push).Message, StringComparison.Ordinal);

        using var runtime = EstateService.Open(fixture.Service.Root);
        runtime.Providers = fixture.Service.Providers;
        using var signer = new WritePresenceSigner(fixture.Estate, runtime, "desktop", charterPresence: null);
        using var local = runtime.ForLocalSocketRequest();
        using var device = runtime.ForDeviceRequest(signer.Device, signer.PublicKey);
        OperatorHeldItem held = Assert.Single(runtime.OperatorActItems(current, heldCommands: true).Held);
        ChangeResponse recovered = runtime.ChangesPush(new("", "", "", current) { Recover = stop.Id });

        RecordWritten replaced = Assert.IsType<RecordWritten>(recovered.Operation);
        Assert.NotEqual(stop.Id, replaced.Id);
        EstateModel after = runtime.Session.Load();
        Assert.False(after.Findings.HasErrors, string.Join('\n', after.Findings));
        RecordEnvelope replacement = after.ById[replaced.Id];
        Assert.Equal(current, replacement.By);
        Assert.Equal(signer.Device, Assert.Single(replacement.Signatures).Device);
        Assert.Equal(stop.Id, RunExposure.Text(replacement.Body.GetProperty("target"), EffectReviewPolicy.PredecessorField));
        Assert.False(after.ById[stop.Id].HasSignatures);
        RecordEnvelope request = Assert.Single(after.About(replacement.Id, "operator-request"));
        Assert.Equal(producer, EstateModel.BodyString(request, "askedBy"));
        Assert.Equal(current, request.By);
        Assert.Equal(current, EstateModel.BodyString(request, "to"));
        Assert.Equal(signer.Device, Assert.Single(request.Signatures).Device);
        Assert.Equal(original.Reference, after.Latest(original).Reference);
        Assert.Equal($"vericairn changes push --recover {stop.Id} --by {current}", held.RecoveryCommand);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACurrentOperatorCancelsACountedUnsignedHoldAfterTheProducersAuthorityEnds(bool requestInterrupted)
    {
        using var fixture = new Fixture(renderAndHold: true);
        fixture.Grant();
        string producer = fixture.Estate.BuilderId;
        string current = fixture.Estate.OperatorId;
        ChangesPushRequest push = fixture.Push with { By = producer };
        RecordEnvelope stop = requestInterrupted ? InterruptFirstRequest(fixture, push) : Held(fixture, push);
        Assert.False(stop.HasSignatures);
        EndAuthority(fixture, producer);
        Assert.Contains("repository-write authority", fixture.Service.ChangesPush(push).Message, StringComparison.Ordinal);

        using var runtime = EstateService.Open(fixture.Service.Root);
        runtime.Providers = fixture.Service.Providers;
        using var signer = new WritePresenceSigner(fixture.Estate, runtime, "desktop", charterPresence: null);
        using var local = runtime.ForLocalSocketRequest();
        using var device = runtime.ForDeviceRequest(signer.Device, signer.PublicKey);
        OperatorHeldItem held = Assert.Single(runtime.OperatorActItems(current, heldCommands: true).Held);
        Assert.Equal($"vericairn changes observe --operation {stop.Id} --by {current} --cancel <reason>", held.Clears);

        ChangeResponse canceled = runtime.ChangesObserve(new(stop.Id, current, "The producer no longer has authority."));
        Assert.True(canceled.Ok, canceled.Message);
        Assert.Equal("canceled", canceled.Status);
        EstateModel after = runtime.Session.Load();
        Assert.False(after.Findings.HasErrors, string.Join('\n', after.Findings));
        RecordEnvelope cancellation = after.Latest(stop);
        Assert.Equal(current, cancellation.By);
        Assert.Equal(signer.Device, Assert.Single(cancellation.Signatures).Device);
        Assert.False(after.ById[stop.Id].HasSignatures);
        Assert.Empty(runtime.OperatorActItems(current, heldCommands: true).Held);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    private static RecordEnvelope Held(Fixture fixture, ChangesPushRequest push)
    {
        RecordWritten written = Assert.IsType<RecordWritten>(fixture.Service.ChangesPush(push).Operation);
        EstateModel model = fixture.Service.Session.Load();
        Assert.Single(model.About(written.Id, "operator-request"));
        return model.ById[written.Id];
    }

    internal static RecordEnvelope InterruptFirstRequest(Fixture fixture, ChangesPushRequest push)
    {
        fixture.Service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Type == "operator-request"))
                throw new IOException("The operator request could not be stored.");
        };
        RecordWritten written;
        try { written = Assert.IsType<RecordWritten>(fixture.Service.ChangesPush(push).Operation); }
        finally { fixture.Service.BeforeValidatingRecords = null; }
        EstateModel interrupted = fixture.Service.Session.Load();
        RecordEnvelope stop = interrupted.ById[written.Id];
        Assert.True(interrupted.Counts(stop));
        Assert.False(stop.HasSignatures);
        Assert.Empty(interrupted.About(stop.Id, "operator-request"));
        return stop;
    }

    // The first hold's request is stored; the replacement's own request write is interrupted.
    private static RecordEnvelope InterruptReplacementRequest(Fixture fixture, ChangesPushRequest push)
    {
        RecordWritten first = Assert.IsType<RecordWritten>(fixture.Service.ChangesPush(push).Operation);
        Assert.Single(fixture.Service.Session.Load().About(first.Id, "operator-request"));
        fixture.Adapter.Outgoing = $"commit {Head}\nThe replacement rendering has a new patch.\n";
        RecordEnvelope replacement = InterruptFirstRequest(fixture, push);
        Assert.NotEqual(first.Id, replacement.Id);
        Assert.Equal(first.Id, RunExposure.Text(replacement.Body.GetProperty("target"), EffectReviewPolicy.PredecessorField));
        return replacement;
    }

    // A counted unsigned request to a delegated operator whose role later ends.
    private static RecordEnvelope AddressFormerDelegate(Fixture fixture, RecordEnvelope stop)
    {
        // Roles are judged at each record's place once the estate adopts history checkpoints, which the operator signs.
        fixture.Estate.AdmitFileSigner();
        fixture.Service.KeyStores = [new FileKeyStore(fixture.Service.Session.Home)];
        (HistoryCheckpointResponse? plan, Problem? previewProblem) = fixture.Service.HistoryCheckpoint(new(null, Adopt: true, Check: true));
        Assert.True(plan is not null, previewProblem?.Message);
        (HistoryCheckpointResponse? adopted, Problem? adoptionProblem) = fixture.Service.HistoryCheckpoint(
            new(fixture.Estate.OperatorId, Adopt: true, ExpectPlan: plan.PlanHash));
        Assert.True(adopted?.Applied == true, adoptionProblem?.Message);
        RecordEnvelope adoption = Assert.Single(fixture.Service.Session.Load().OfType("history-checkpoint"));
        stop = fixture.Service.Session.Load().ById[stop.Id];
        DateTimeOffset start = adoption.AtTime > stop.AtTime ? adoption.AtTime : stop.AtTime;
        fixture.Estate.SetClock(start.AddSeconds(1));
        RecordEnvelope delegated = fixture.Estate.Add("principal", fixture.Estate.OperatorId,
            """{"kind":"human","name":"Delegated Operator","roles":["operator"]}""");
        fixture.Estate.SetClock(start.AddSeconds(2));
        const string text = "Inspect the held operation assigned to you.";
        RecordEnvelope request = fixture.Estate.Add("operator-request", stop.By, JsonSerializer.Serialize(new
        {
            to = delegated.Id, askedBy = stop.By, action = "Review delegated effect", why = "The exact preparation is held.",
            recommendation = "Read the recorded effect.", consequence = "The effect stays held.", kind = "action",
            destination = "Example/widget", content = new[] { new { kind = "text", text, hash = ContentHash.Sha256(Encoding.UTF8.GetBytes(text)) } },
        }), stop.Reference);
        fixture.Estate.SetClock(start.AddSeconds(3));
        fixture.Estate.Add("principal", fixture.Estate.OperatorId,
            JsonSerializer.Serialize(new { kind = "human", name = "Delegated Operator", roles = ContributorRoles }), supersedes: delegated.Id);
        TimeSpan untilPresent = start.AddSeconds(4) - DateTimeOffset.UtcNow;
        if (untilPresent > TimeSpan.Zero) Thread.Sleep(untilPresent);
        EstateModel model = fixture.Service.Session.Load();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        Assert.True(model.Counts(model.ById[request.Id]));
        Assert.False(model.HasRole(delegated.Id, Roles.Operator));
        return model.ById[request.Id];
    }

    internal static void DeleteFence(Fixture fixture, RecordEnvelope stop)
    {
        EstateService service = fixture.Service;
        string live = EstateLocations.LiveStorePath(service.Root, service.Session.Manifest.Estate, service.Session.Manifest.Profile,
            service.Session.Home);
        string evidence = Path.Combine(Path.GetDirectoryName(live)!, "effect-dispatch", "held-" + stop.Id);
        Assert.True(File.Exists(evidence));
        File.Delete(evidence);
    }

    internal static void EndAuthority(Fixture fixture, string grantee)
    {
        RecordEnvelope grant = Assert.Single(fixture.Service.Session.Load().Current("authority"),
            record => EstateModel.BodyString(record, "grantee") == grantee);
        JsonObject body = JsonNode.Parse(grant.Body.GetRawText())!.AsObject();
        body["scope"] = new JsonArray("local-engineering");
        WriteOutcome ended = fixture.Service.NewRecord(new("authority", fixture.Estate.OperatorId, JsonSerializer.SerializeToElement(body),
            Supersedes: grant.Id));
        Assert.True(ended.Ok, ended.Problem?.Message);
    }
}
