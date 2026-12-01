// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed partial class DeviceSigningTests
{
    [Theory]
    [InlineData("decision", "required")]
    [InlineData("decision", "declared")]
    [InlineData("decision", "none")]
    [InlineData("acceptance", "required")]
    [InlineData("acceptance", "declared")]
    [InlineData("acceptance", "none")]
    [InlineData("goal-status", "required")]
    [InlineData("goal-status", "declared")]
    [InlineData("goal-status", "none")]
    public void SignedRecordPreparationChecksTheSameDevice(string type, string presence)
    {
        if (presence == "required") SyntheticAndroidAttestation.RequireNativeTrust();
        using var estate = new TestEstate(3);
        NewRecordRequest request = PresenceDraft(estate, type);
        RequirePerSignature(estate);
        using EstateService service = EstateService.Open(estate.Root);
        PairingAuthority authority = Authority(estate, service);
        using var evidence = new SyntheticAndroidAttestation();
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string device = PairSigningDevice(estate, service, authority, evidence, key, presence);
        using var scope = service.ForDeviceRequest(device, EncodedKey(key));

        RecordPrepareResponse prepared = service.PrepareRecord(request);
        if (presence != "required")
        {
            Assert.Null(prepared.Prepared);
            AssertPresenceRefusal(prepared.Problem, device);
            return;
        }

        RecordPrepared plan = Assert.IsType<RecordPrepared>(prepared.Prepared);
        Assert.Equal(type is "decision" or "acceptance", plan.CutRendering is not null);
        WriteOutcome written = service.NewSignedRecord(RenderedSignature(key, plan));
        Assert.True(written.Ok, written.Problem?.Message);
        Assert.Equal(device, Assert.Single(estate.Load().ById[written.Written!.Id].Signatures).Device);
    }

    [Theory]
    [InlineData("decision", "required")]
    [InlineData("decision", "declared")]
    [InlineData("decision", "none")]
    [InlineData("acceptance", "required")]
    [InlineData("acceptance", "declared")]
    [InlineData("acceptance", "none")]
    [InlineData("goal-status", "required")]
    [InlineData("goal-status", "declared")]
    [InlineData("goal-status", "none")]
    public void SignedRecordPreparationChecksANamedSignerWhileTheRequestKeyAuthenticates(string type, string presence)
    {
        if (presence == "required") SyntheticAndroidAttestation.RequireNativeTrust();
        using var estate = new TestEstate(3);
        NewRecordRequest request = PresenceDraft(estate, type);
        using EstateService service = EstateService.Open(estate.Root);
        PairingAuthority authority = Authority(estate, service);
        using var evidence = new SyntheticAndroidAttestation();
        using ECDsa requestKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string requester = PairSigningDevice(estate, service, authority, evidence, requestKey, "none");
        string signer = PairSigningDevice(estate, service, authority, evidence, signingKey, presence);
        using var scope = service.ForDeviceRequest(requester, EncodedKey(requestKey));

        RecordPrepareResponse prepared = service.PrepareRecord(request with { SigningDevice = signer });
        if (presence != "required")
        {
            Assert.Null(prepared.Prepared);
            AssertPresenceRefusal(prepared.Problem, signer);
            return;
        }

        RecordPrepared plan = Assert.IsType<RecordPrepared>(prepared.Prepared);
        Assert.Equal(type is "decision" or "acceptance", plan.CutRendering is not null);
        WriteOutcome written = service.NewSignedRecord(RenderedSignature(signingKey, plan, signer));
        Assert.True(written.Ok, written.Problem?.Message);
        Assert.Equal(signer, Assert.Single(estate.Load().ById[written.Written!.Id].Signatures).Device);
    }

    [Theory]
    [InlineData("decision")]
    [InlineData("acceptance")]
    [InlineData("goal-status")]
    public void APlanPreparedWithoutANamedSignerCanOnlyBeWrittenByTheVerifiedAlternate(string type)
    {
        using var estate = new TestEstate(3);
        NewRecordRequest request = PresenceDraft(estate, type);
        using EstateService service = EstateService.Open(estate.Root);
        PairingAuthority authority = Authority(estate, service);
        using var evidence = new SyntheticAndroidAttestation();
        using ECDsa requestKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string requester = PairSigningDevice(estate, service, authority, evidence, requestKey, "none");
        string signer = AdmitDesktopSigner(estate, service, signingKey);
        string requestPublicKey = EncodedKey(requestKey);

        DeviceSigning ownDevice = DeviceSigning.Prepare();
        using (service.ForDeviceRequest(requester, requestPublicKey, "local-network", ownDevice))
        {
            AssertPresenceRefusal(service.NewRecord(request).Problem, requester);
            Assert.Null(ownDevice.Prepared);
        }

        using var scope = service.ForDeviceRequest(requester, requestPublicKey, "local-network");
        RecordPrepareResponse explicitlyUnverified = service.PrepareRecord(request with { SigningDevice = requester });
        AssertPresenceRefusal(explicitlyUnverified.Problem, requester);
        Assert.Null(explicitlyUnverified.Prepared);

        RecordPrepareResponse prepared = service.PrepareRecord(request);
        Assert.True(prepared.Ok, prepared.Problem?.Message);
        RecordPrepared plan = Assert.IsType<RecordPrepared>(prepared.Prepared);
        Assert.False(plan.Record.TryGetProperty("signatures", out _));
        Assert.False(estate.Load().ById.ContainsKey(plan.Id));

        WriteOutcome refused = service.NewSignedRecord(new(plan.Plan, SignRecord(requestKey, plan)));
        AssertPresenceRefusal(refused.Problem, requester);
        Assert.Null(refused.Written);
        Assert.False(estate.Load().ById.ContainsKey(plan.Id));

        RecordPrepared retry = Assert.IsType<RecordPrepared>(service.PrepareRecord(request).Prepared);
        WriteOutcome written = service.NewSignedRecord(new(retry.Plan, SignRecord(signingKey, retry)) { Device = signer });
        Assert.True(written.Ok, written.Problem?.Message);
        RecordEnvelope stored = estate.Load().ById[written.Written!.Id];
        Assert.Equal(retry.Hash, stored.ComputedHash);
        Assert.Equal(signer, Assert.Single(stored.Signatures).Device);
    }

    [Theory]
    [InlineData("decision", "declared")]
    [InlineData("decision", "none")]
    [InlineData("acceptance", "declared")]
    [InlineData("acceptance", "none")]
    [InlineData("goal-status", "declared")]
    [InlineData("goal-status", "none")]
    public void SignedRecordChecksTheActualSignerWhenAPlanNamedAPresenceDevice(string type, string presence)
    {
        using var estate = new TestEstate(3);
        NewRecordRequest request = PresenceDraft(estate, type);
        using EstateService service = EstateService.Open(estate.Root);
        using var evidence = new SyntheticAndroidAttestation();
        PairingAuthority authority = Authority(estate, service);
        using ECDsa requestKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string requester = PairSigningDevice(estate, service, authority, evidence, requestKey, presence);
        string signer = AdmitDesktopSigner(estate, service, signingKey);
        using var scope = service.ForDeviceRequest(requester, EncodedKey(requestKey));
        RecordPrepareResponse prepared = service.PrepareRecord(request with { SigningDevice = signer });
        RecordPrepared plan = Assert.IsType<RecordPrepared>(prepared.Prepared);

        WriteOutcome refused = service.NewSignedRecord(new(plan.Plan, SignRecord(requestKey, plan)));

        Assert.Null(refused.Written);
        AssertPresenceRefusal(refused.Problem, requester);
        Assert.False(estate.Load().ById.ContainsKey(plan.Id));
    }

    [Theory]
    [InlineData("required", false)]
    [InlineData("declared", false)]
    [InlineData("none", false)]
    [InlineData("desktop", false)]
    [InlineData("required", true)]
    [InlineData("declared", true)]
    [InlineData("none", true)]
    [InlineData("desktop", true)]
    public void ReviewedRunStopRequiresPresenceBeforePreparationAndPublishesOnlyWithTheVerifiedSignature(string presence, bool contain)
    {
        if (presence == "required") SyntheticAndroidAttestation.RequireNativeTrust();
        using var fixture = new RunAttentionFixture(3);
        TestEstate estate = fixture.Estate;
        using EstateService service = EstateService.Open(estate.Root);
        var (request, directory) = ReviewedStop(fixture, service, contain);
        PairingAuthority authority = Authority(estate, service);
        using var evidence = new SyntheticAndroidAttestation();
        using ECDsa requestKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string requester = PairSigningDevice(estate, service, authority, evidence, requestKey, "none");
        string signer = presence == "desktop"
            ? AdmitDesktopSigner(estate, service, signingKey)
            : PairSigningDevice(estate, service, authority, evidence, signingKey, presence);
        using var scope = service.ForDeviceRequest(requester, EncodedKey(requestKey));

        RecordPrepareResponse prepared = service.PrepareRecord(request with { SigningDevice = signer });
        Assert.Null(directory.ReadStop());
        if (presence is "declared" or "none")
        {
            Assert.Null(prepared.Prepared);
            AssertPresenceRefusal(prepared.Problem, signer);
            Assert.Empty(estate.Load().OfType(request.Type));
            return;
        }

        RecordPrepared plan = Assert.IsType<RecordPrepared>(prepared.Prepared);
        WriteOutcome written = service.NewSignedRecord(new(plan.Plan, SignRecord(signingKey, plan)) { Device = signer });
        Assert.True(written.Ok, written.Problem?.Message);
        Assert.Null(written.Problem);
        RecordEnvelope recorded = Assert.Single(estate.Load().OfType(request.Type));
        Assert.Equal(plan.Id, recorded.Id);
        Assert.Equal(signer, Assert.Single(recorded.Signatures).Device);
        StopRequest published = Assert.IsType<StopRequest>(directory.ReadStop());
        Assert.Equal(request.Body.GetProperty("reason").GetString(), published.Reason);
        Assert.Equal(contain ? 0 : null, published.GraceSeconds);
    }

    [Theory]
    [InlineData("declared", false)]
    [InlineData("none", false)]
    [InlineData("declared", true)]
    [InlineData("none", true)]
    public void ReviewedRunStopChecksTheActualSignerBeforeRecordingOrPublishing(string presence, bool contain)
    {
        using var fixture = new RunAttentionFixture(3);
        TestEstate estate = fixture.Estate;
        using EstateService service = EstateService.Open(estate.Root);
        var (request, directory) = ReviewedStop(fixture, service, contain);
        PairingAuthority authority = Authority(estate, service);
        using var evidence = new SyntheticAndroidAttestation();
        using ECDsa requestKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string requester = PairSigningDevice(estate, service, authority, evidence, requestKey, presence);
        string signer = AdmitDesktopSigner(estate, service, signingKey);
        using var scope = service.ForDeviceRequest(requester, EncodedKey(requestKey));
        RecordPrepared plan = Assert.IsType<RecordPrepared>(service.PrepareRecord(request with { SigningDevice = signer }).Prepared);

        WriteOutcome refused = service.NewSignedRecord(new(plan.Plan, SignRecord(requestKey, plan)));

        Assert.Null(refused.Written);
        AssertPresenceRefusal(refused.Problem, requester);
        Assert.Empty(estate.Load().OfType(request.Type));
        Assert.Null(directory.ReadStop());
    }

    [Fact]
    public void AnExplicitlyPreparedSignerCannotBeReplacedByAnotherVerifiedSigner()
    {
        using var estate = new TestEstate(3);
        NewRecordRequest request = PresenceDraft(estate, "decision");
        using EstateService service = EstateService.Open(estate.Root);
        _ = Authority(estate, service);
        using ECDsa requestKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string requester = AdmitDesktopSigner(estate, service, requestKey);
        string signer = AdmitDesktopSigner(estate, service, signingKey);
        using var scope = service.ForDeviceRequest(requester, EncodedKey(requestKey));
        request = request with { SigningDevice = signer };
        RecordPrepared plan = Assert.IsType<RecordPrepared>(service.PrepareRecord(request).Prepared);

        WriteOutcome refused = service.NewSignedRecord(new(plan.Plan, SignRecord(requestKey, plan)));

        Assert.Null(refused.Written);
        Assert.Equal("denied", refused.Problem?.Code);
        Assert.Contains(signer, refused.Problem!.Message, StringComparison.Ordinal);
        Assert.False(estate.Load().ById.ContainsKey(plan.Id));

        RecordPrepared retry = Assert.IsType<RecordPrepared>(service.PrepareRecord(request).Prepared);
        WriteOutcome written = service.NewSignedRecord(new(retry.Plan, SignRecord(signingKey, retry)) { Device = signer });
        Assert.True(written.Ok, written.Problem?.Message);
        Assert.Equal(signer, Assert.Single(estate.Load().ById[written.Written!.Id].Signatures).Device);
    }

    [Fact]
    public void SignedRecordRechecksAttestationAfterSameDevicePreparation()
    {
        SyntheticAndroidAttestation.RequireNativeTrust();
        using var estate = new TestEstate(3);
        NewRecordRequest request = PresenceDraft(estate, "decision");
        using EstateService service = EstateService.Open(estate.Root);
        PairingAuthority authority = Authority(estate, service);
        using var evidence = new SyntheticAndroidAttestation();
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var revoked = new HashSet<string>();
        string device = PairSigningDevice(estate, service, authority, evidence, key, "required", revoked);
        using var scope = service.ForDeviceRequest(device, EncodedKey(key));
        RecordPrepared plan = Assert.IsType<RecordPrepared>(service.PrepareRecord(request).Prepared);

        revoked.Add("2");
        WriteOutcome refused = service.NewSignedRecord(RenderedSignature(key, plan));

        Assert.Null(refused.Written);
        AssertPresenceRefusal(refused.Problem, device);
        Assert.False(estate.Load().ById.ContainsKey(plan.Id));
    }

    [Fact]
    public void HistoricalDeclaredSignaturesStillCountAndRemainReadable()
    {
        using var estate = new TestEstate(3);
        RecordEnvelope ask = estate.Add("ask", estate.BuilderId, $$"""
            {"to":"{{estate.OperatorId}}","question":"Proceed?","recommendation":"Proceed.","consequence":"Work waits.","state":"open"}
            """);
        NewRecordRequest decision = PresenceDraft(estate, "decision");
        JsonObject answer = JsonNode.Parse(decision.Body.GetRawText())!.AsObject();
        answer["answers"] = new JsonArray(ask.Id);
        NewRecordRequest acceptance = PresenceDraft(estate, "acceptance");
        using EstateService service = EstateService.Open(estate.Root);
        PairingAuthority authority = Authority(estate, service);
        using var evidence = new SyntheticAndroidAttestation();
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string device = PairSigningDevice(estate, service, authority, evidence, key, "declared");
        var signer = new FixtureSigner(device, key);
        estate.SetClock(DateTimeOffset.UtcNow.AddSeconds(1));
        RecordEnvelope subject = Assert.Single(estate.Load().OfType("work-order"));
        RecordEnvelope decided = estate.Add(decision.Type, decision.By, answer.ToJsonString(), signer: signer);
        RecordEnvelope accepted = estate.Add(acceptance.Type, acceptance.By, acceptance.Body.GetRawText(), subject.Reference, signer: signer);
        RequirePerSignature(estate);

        EstateModel model = estate.Load();
        Assert.False(model.Findings.HasErrors, string.Join("\n", model.Findings));
        Assert.True(SignatureChecks.Counts(model, decided));
        Assert.True(SignatureChecks.Counts(model, accepted));
        Assert.NotNull(service.Decision(decided.Id));
        var (state, answers) = Asks.State(model, ask);
        Assert.Equal("answered", state);
        Assert.Equal(decided.Id, Assert.Single(answers).Id);
        Assert.Equal("accepted", Assert.Single(EstateStatus.WorkItems(model)).Status);
        Assert.Equal(accepted.Id, EstateStatus.StatusRecord(model, subject)?.Id);
    }

    private static void RequirePerSignature(TestEstate estate)
    {
        var charter = JsonNode.Parse(estate.Estate.Body.GetRawText())!.AsObject();
        charter["policies"]!["presence"] = "per-signature";
        estate.Add("estate", estate.OperatorId, charter.ToJsonString(), supersedes: estate.Estate.Id);
    }

    private static NewRecordRequest PresenceDraft(TestEstate estate, string type)
    {
        string person = estate.OperatorId;
        if (type == "decision")
            return new(type, person, DecisionTimestampHistoryTests.Body(person, RecordParser.FormatTimestamp(estate.Clock)));
        if (type == "acceptance")
        {
            (RecordEnvelope order, RecordEnvelope review) = AcceptanceBasisOutcomeTests.OrdinaryWorkWithReview(estate, "pass");
            using JsonDocument body = JsonDocument.Parse(AcceptanceBasisOutcomeTests.Body(review.Id, self: false));
            return new(type, person, body.RootElement.Clone(), $"work-order:{order.Id}:{order.ComputedHash}");
        }

        RecordEnvelope goal = estate.Add("goal", person,
            $$"""{"title":"Inspect the run","objective":"Review the progress","completion":[{"evidence":"review","check":"Inspect"}],"constraints":[],"kind":"finite","sponsor":"{{person}}","budget":{"wallMinutes":60,"attemptsPerStep":2},"plan":{"policy":"proposed-by-planner","approval":"sponsor-approves"},"inputs":[]}""");
        RecordEnvelope active = estate.Add("goal-status", person, """{"status":"active","note":"Activated for review."}""", goal.Reference);
        return InterventionRecords.Pause(person, goal.Id, goal.ComputedHash, active.ComputedHash, "Pause from the phone.");
    }

    private static (NewRecordRequest Request, RunDirectory Directory) ReviewedStop(RunAttentionFixture fixture, EstateService service, bool contain)
    {
        RecordEnvelope run = fixture.Run();
        RecordEnvelope operation = fixture.End(run, "dispatched");
        string reason = contain ? "Contain the reviewed run." : "Cancel the reviewed run.";
        var request = InterventionRecords.Stop(fixture.Estate.OperatorId, run.Id, operation.Id, operation.ComputedHash,
            Guid.NewGuid().ToString("N"), contain, reason);
        return (request, new RunDirectory(service.Session.Manifest.Estate, run.Id));
    }

    private static string PairSigningDevice(TestEstate estate, EstateService service, PairingAuthority authority,
        SyntheticAndroidAttestation evidence, ECDsa key, string presence, HashSet<string>? revoked = null)
    {
        PairingPlan plan = service.PairingPlan(estate.OperatorId);
        var device = presence == "declared"
            ? Device(key, "ios", DeviceKeyStores.IosSecureEnclaveKind, presence)
            : Device(key, "android", DeviceKeyStores.AndroidKeystoreKind, presence);
        if (presence == "required")
        {
            service.PairingAttestation = evidence.Verifier(revoked is null ? null : () => revoked);
            device = device with { AndroidAttestation = evidence.Issue(key.ExportSubjectPublicKeyInfo(), Base64Url.DecodeFromChars(plan.RuntimeNonce)) };
        }

        (WriteOutcome paired, WriteOutcome? admitted) = service.PairDevice(plan, Profiles, device, Sign(plan, plan.Record, device, key), authority, "Test pairing.");
        Assert.True(paired.Ok, paired.Problem?.Message);
        Assert.True(admitted?.Ok, admitted?.Problem?.Message);
        Assert.Equal(presence, Assert.Single(service.Devices(), row => row.Id == plan.Record).Presence);
        return plan.Record;
    }

    private static string AdmitDesktopSigner(TestEstate estate, EstateService service, ECDsa key)
    {
        string id = Ulid.NewUlid().Value;
        JsonObject body = DeviceRecords.Body(estate.OperatorId, "Desktop presence fixture", "macos", SecureEnclaveCustody.Kind,
            EncodedKey(key), Profiles, 3, "required");
        estate.SetClock(DateTimeOffset.UtcNow.AddSeconds(-1));
        _ = estate.Add("device", estate.OperatorId, body.ToJsonString(), id: id, signer: new FixtureSigner(id, key));
        WriteOutcome admitted = service.DeviceAdmit(new(id, estate.OperatorId, "Admit the test desktop."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);
        return id;
    }

    private static void AssertPresenceRefusal(Problem? problem, string device)
    {
        Assert.Equal("presence-required", problem?.Code);
        Assert.Contains(device, problem!.Message, StringComparison.Ordinal);
        Assert.Contains("admitted device that requires presence", problem.Message, StringComparison.Ordinal);
    }

    private static string EncodedKey(ECDsa key) => RecordSigning.EncodePublicKey(key.ExportSubjectPublicKeyInfo());

    private static SignedRecordRequest RenderedSignature(ECDsa key, RecordPrepared plan, string? device = null)
    {
        string? renderedHash = plan.CutRendering is { } rendering
            ? ContentHash.Sha256(CanonicalJson.SerializeUtf8(rendering))
            : null;
        if (renderedHash is not null)
            Assert.Equal(renderedHash, plan.Record.GetProperty("body").GetProperty("renderedHash").GetString());
        return new(plan.Plan, SignRecord(key, plan)) { Device = device, RenderedHash = renderedHash };
    }

    private static string SignRecord(ECDsa key, RecordPrepared plan) =>
        Base64Url.EncodeToString(key.SignHash(RecordSigning.Digest(plan.Hash), DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
}
