// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;
using Vericairn.Sdk;
using Vericairn.TestSupport;
using RequestData = Vericairn.Records.Tests.OperatorRequestTests;

namespace Vericairn.Daemon.Tests;

[Collection("daemon")]
public sealed partial class WritePresenceApiTests
{
    private static readonly string[] DecisionEffects = ["The work continues."];
    private static readonly string[] JudgmentWrites = ["record-decision", "record-acceptance", "work-review", "document-review", "act", "act-dismiss", "answer", "close",
        "request-done", "request-dismiss", "prompt-answer", "goal-accept", "goal-pause", "goal-evaluate"];

    public WritePresenceApiTests() => DaemonTestHome.Ensure();

    public static TheoryData<string, string> Writes
    {
        get
        {
            var writes = new TheoryData<string, string>();
            foreach (string operation in JudgmentWrites)
            {
                foreach (string presence in new[] { "required", "declared", "none", "desktop" })
                    writes.Add(operation, presence);
            }
            return writes;
        }
    }

    public static TheoryData<string> DeviceRequestedWrites => new(JudgmentWrites.Where(operation => operation != "goal-pause"));

    [Theory]
    [MemberData(nameof(DeviceRequestedWrites))]
    public async Task ThePairedRequestTriggersPresenceWithoutACharterRule(string operation)
    {
        using var fixture = new OperatorCloseFixture();
        OperatorCloseFixture.StepRecords step = fixture.Add("READY-1");
        RecordEnvelope ask = OperatorAnswerTests.Ask(fixture, "Continue?", "Continue with the reviewed work.");
        (string path, object request, string[] recordTypes, HttpStatusCode failureStatus) = Draft(fixture, step, ask, operation);
        using var phone = new WritePresenceSigner(fixture.Estate, fixture.Api, "none", charterPresence: null, holdKey: false);
        Assert.Null(EstateType.PresencePolicy(fixture.Estate.Load()));
        Assert.False(Assert.Single(fixture.Api.Devices(), row => row.Id == phone.Device).HeldHere);
        string signer = Assert.IsType<string>(fixture.Device);
        Assert.NotEqual(signer, phone.Device);
        var requesting = new AuthenticatedDevice(phone.Device, fixture.Estate.OperatorId, phone.PublicKey, LocalNetwork: false);
        using HttpClient device = Client(fixture.Estate, fixture.Api, requesting);
        HashSet<string> before = fixture.Estate.Load().Records.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);

        using JsonDocument refused = await Post(device, path, request, failureStatus);

        AssertOutcome(refused.RootElement, "none", signer);
        Assert.All(fixture.Estate.Load().Records, record => Assert.Contains(record.Id, before));
        Assert.Equal(0, phone.Signatures);

        using HttpClient local = Client(fixture.Estate, fixture.Api);
        using JsonDocument accepted = await Post(local, path, request, HttpStatusCode.OK);
        RecordEnvelope[] written = fixture.Estate.Load().Records.Where(record => !before.Contains(record.Id)).ToArray();
        Assert.Equal(recordTypes.Order(), written.Select(record => record.Type).Order());
        Assert.All(written, record => Assert.Equal(signer, Assert.Single(record.Signatures).Device));
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task MappedWritesRequirePresenceFromTheDeviceThatSigns(string operation, string presence)
    {
        using var fixture = new OperatorCloseFixture(device: false);
        OperatorCloseFixture.StepRecords step = fixture.Add("READY-1");
        RecordEnvelope ask = OperatorAnswerTests.Ask(fixture, "Continue?", "Continue with the reviewed work.");
        (string path, object request, string[] recordTypes, HttpStatusCode failureStatus) = Draft(fixture, step, ask, operation);

        using var signer = new WritePresenceSigner(fixture.Estate, fixture.Api, presence);
        using HttpClient http = Client(fixture.Estate, fixture.Api);
        HashSet<string> before = fixture.Estate.Load().Records.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        using JsonDocument reply = await Post(http, path, request, Verified(presence) ? HttpStatusCode.OK : failureStatus);

        AssertOutcome(reply.RootElement, presence, signer.Device);
        RecordEnvelope[] written = fixture.Estate.Load().Records.Where(r => !before.Contains(r.Id)).ToArray();
        if (Verified(presence))
        {
            Assert.Equal(recordTypes.Order(), written.Select(r => r.Type).Order());
            Assert.All(written, record => AssertSignedBy(record, signer));
        }
        else
        {
            Assert.Empty(written);
            Assert.Equal(0, signer.Signatures);
        }
    }

    [Theory]
    [InlineData("required")]
    [InlineData("declared")]
    [InlineData("none")]
    [InlineData("desktop")]
    public async Task TheGuidedDecisionRouteRequiresPresenceBeforeSigningItsPins(string presence)
    {
        using var fixture = new DecisionFixture();
        using var signer = new WritePresenceSigner(fixture.Estate, fixture.Service, presence);
        // The extra fixture records belong to the working estate and are valid sources. The guide itself is still the only changed document.
        using HttpClient http = Client(fixture.Estate, fixture.Service);
        var before = fixture.Records();
        using JsonDocument reply = await Post(http, "/v1/decisions/new", fixture.Request, Verified(presence) ? HttpStatusCode.OK : HttpStatusCode.UnprocessableEntity);

        AssertOutcome(reply.RootElement, presence, signer.Device);
        if (Verified(presence))
        {
            RecordEnvelope decision = Assert.Single(fixture.Estate.Load().OfType("decision"));
            AssertSignedBy(decision, signer);
            Assert.Single(reply.RootElement.GetProperty("pins").EnumerateArray());
        }
        else
        {
            Assert.Equal(before, fixture.Records());
            Assert.Empty(reply.RootElement.GetProperty("pins").EnumerateArray());
            Assert.Equal(0, signer.Signatures);
        }
    }

    [Theory]
    [InlineData("required")]
    [InlineData("declared")]
    [InlineData("none")]
    [InlineData("desktop")]
    public async Task PreparingADecisionChecksTheIntendedDevice(string presence)
    {
        using var estate = new TestEstate(3);
        using EstateService api = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, api, presence);
        var device = new AuthenticatedDevice(signer.Device, estate.OperatorId, signer.PublicKey, LocalNetwork: false);
        using HttpClient http = Client(estate, api, device);
        var draft = new NewRecordRequest("decision", estate.OperatorId, DecisionBody(estate.OperatorId));

        using JsonDocument reply = await Post(http, "/v1/records/prepare", draft,
            Verified(presence) ? HttpStatusCode.OK : HttpStatusCode.UnprocessableEntity);

        AssertOutcome(reply.RootElement, presence, signer.Device);
        RecordPrepared? prepared = reply.RootElement.Deserialize<RecordPrepareResponse>(ProtocolJson.Options)!.Prepared;
        Assert.Equal(Verified(presence), prepared is not null);
        Assert.Equal(0, signer.Signatures);
        Assert.Empty(estate.Load().OfType("decision"));
    }

    [Theory]
    [InlineData("required")]
    [InlineData("declared")]
    [InlineData("none")]
    [InlineData("desktop")]
    public async Task WritingADecisionChecksTheDeviceThatActuallySigned(string presence)
    {
        using var estate = new TestEstate(3);
        using EstateService api = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, api, presence);
        var device = new AuthenticatedDevice(signer.Device, estate.OperatorId, signer.PublicKey, LocalNetwork: false);
        using HttpClient http = Client(estate, api, device);
        // A request key can prepare for a verified alternate. Submitting its own signature must not bypass that requirement.
        var draft = new NewRecordRequest("decision", estate.OperatorId, DecisionBody(estate.OperatorId))
        {
            SigningDevice = Verified(presence) ? null : AlternateSigner(estate, api),
        };
        using JsonDocument preparation = await Post(http, "/v1/records/prepare", draft, HttpStatusCode.OK);
        RecordPrepared prepared = Assert.IsType<RecordPrepared>(preparation.RootElement.Deserialize<RecordPrepareResponse>(ProtocolJson.Options)!.Prepared);
        // The verified phone reviews the exact cut prepared for its key before signing.
        string? renderedHash = presence == "required" ? Assert.IsType<string>(DeviceSignedRecords.ReviewedCutHash(prepared, signer.Device)) : null;

        using JsonDocument reply = await Post(http, "/v1/records/signed",
            new SignedRecordRequest(prepared.Plan, signer.Sign(RecordSigning.Digest(prepared.Hash))) { RenderedHash = renderedHash },
            Verified(presence) ? HttpStatusCode.OK : HttpStatusCode.UnprocessableEntity);

        AssertOutcome(reply.RootElement, presence, signer.Device);
        if (Verified(presence)) AssertSignedBy(Assert.Single(estate.Load().OfType("decision")), signer);
        else Assert.Empty(estate.Load().OfType("decision"));
    }

    [Theory]
    [InlineData("required")]
    [InlineData("declared")]
    [InlineData("none")]
    [InlineData("desktop")]
    public Task OperatorRecordRequiresPresenceBeforeRecordingTheAcceptance(string presence) =>
        OperatorRecordTests.AcceptanceFixture.RunAsync(async (estate, api, request) =>
        {
            using var signer = new WritePresenceSigner(estate, api, presence);
            using HttpClient http = Client(estate, api);

            using JsonDocument reply = await Post(http, "/v1/operator/record", request, HttpStatusCode.OK);

            AssertOutcome(reply.RootElement, presence, signer.Device);
            if (Verified(presence)) AssertSignedBy(Assert.Single(estate.Load().OfType("acceptance")), signer);
            else
            {
                Assert.Empty(estate.Load().OfType("acceptance"));
                Assert.Empty(estate.Load().OfType("operation"));
                Assert.Equal(0, signer.Signatures);
            }
        });

    [Theory]
    [InlineData("required", false)]
    [InlineData("declared", false)]
    [InlineData("none", false)]
    [InlineData("desktop", false)]
    [InlineData("required", true)]
    [InlineData("declared", true)]
    [InlineData("none", true)]
    [InlineData("desktop", true)]
    public async Task GoalDecideChecksPresenceBeforeSigningAFlowDecision(string presence, bool withOpenAttempt)
    {
        using var fixture = new GoalDecisionPresenceFixture(withOpenAttempt);
        using var signer = new WritePresenceSigner(fixture.Estate, fixture.Api, presence);
        using HttpClient http = Client(fixture.Estate, fixture.Api);
        string by = fixture.Estate.OperatorId;
        var request = new GoalDecideRequest(by, "gate", ["ship"], "The lyrics are ready.", [fixture.Evidence.Id]);
        HashSet<string> before = fixture.Estate.Load().Records.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);

        using JsonDocument reply = await Post(http, $"/v1/goals/{fixture.Goal.Id}/decide", request,
            Verified(presence) ? HttpStatusCode.OK : HttpStatusCode.UnprocessableEntity);

        AssertOutcome(reply.RootElement, presence, signer.Device);
        RecordEnvelope[] written = fixture.Estate.Load().Records.Where(r => !before.Contains(r.Id)).ToArray();
        if (Verified(presence))
        {
            string[] expected = withOpenAttempt ? ["result"] : ["attempt", "result"];
            Assert.Equal(expected, written.Select(r => r.Type).Order());
            Assert.All(written, record => AssertSignedBy(record, signer));
        }
        else
        {
            Assert.Empty(written);
            Assert.Equal(0, signer.Signatures);
        }
    }

    [Theory]
    [InlineData("required")]
    [InlineData("declared")]
    [InlineData("none")]
    [InlineData("desktop")]
    public async Task WorkResultChecksPresenceWhenItRecordsAFlowDecision(string presence)
    {
        using var fixture = new GoalDecisionPresenceFixture(withOpenAttempt: true);
        RecordEnvelope attempt = Assert.IsType<RecordEnvelope>(fixture.Attempt);
        string by = fixture.Estate.OperatorId;
        FlowDecisions.Plan decision = FlowDecisions.Prepare(fixture.Estate.Load(), fixture.Goal, by, "gate", ["ship"], "The lyrics are ready.",
            [fixture.Evidence.Id], DateTimeOffset.UtcNow);
        Assert.Empty(decision.Refusals);
        var request = new ResultRequest(attempt.Id, by, PolicyFixture.Element(decision.ResultBody()));
        using var signer = new WritePresenceSigner(fixture.Estate, fixture.Api, presence);
        using HttpClient http = Client(fixture.Estate, fixture.Api);
        var before = fixture.Estate.Load().OfType("result").Select(r => r.Id).ToHashSet(StringComparer.Ordinal);

        using JsonDocument reply = await Post(http, "/v1/work/result", request, Verified(presence) ? HttpStatusCode.OK : HttpStatusCode.UnprocessableEntity);

        AssertOutcome(reply.RootElement, presence, signer.Device);
        RecordEnvelope[] written = fixture.Estate.Load().OfType("result").Where(r => !before.Contains(r.Id)).ToArray();
        if (Verified(presence)) AssertSignedBy(Assert.Single(written), signer);
        else
        {
            Assert.Empty(written);
            Assert.Equal(0, signer.Signatures);
        }
    }

    private static string AlternateSigner(TestEstate estate, EstateService api)
    {
        string id = Ulid.NewUlid(estate.Clock.AddSeconds(1)).Value;
        var store = new PresenceKeyStandIn(Path.Combine(estate.Root, "alternate-key"), SecureEnclaveCustody.Kind);
        var body = DeviceRecords.Body(estate.OperatorId, "Desktop presence stand-in", "macos", store.Kind,
            RecordSigning.EncodePublicKey(store.Create(id)), ["embedded"], 3, "required");
        estate.Add("device", estate.OperatorId, body.ToJsonString(), id: id, signer: new StoreSigner(store, id));
        WriteOutcome admitted = api.DeviceAdmit(new(id, estate.OperatorId, "Admit the alternate presence signer."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);
        return id;
    }

    private static (string, object, string[], HttpStatusCode) Draft(OperatorCloseFixture fixture,
        OperatorCloseFixture.StepRecords step, RecordEnvelope ask, string operation)
    {
        string by = fixture.Estate.OperatorId;
        const HttpStatusCode refused = HttpStatusCode.UnprocessableEntity;
        return operation switch
        {
            "record-decision" => ("/v1/records", new NewRecordRequest("decision", by, DecisionBody(by)), ["decision"], refused),
            "record-acceptance" => ("/v1/records", new NewRecordRequest("acceptance", by,
                JsonSerializer.SerializeToElement(new { statement = "I accept the reviewed result.", basis = new[] { step.Review.Id }, self = false }),
                $"result:{step.Result.Id}:{step.Result.ComputedHash}"), ["acceptance"], refused),
            "work-review" => ("/v1/work/review", new ResultReviewRequest(step.Result.Id, by,
                JsonSerializer.SerializeToElement(new { independence = "operator", outcome = "pass", summary = "The named evidence is sound.", findings = Array.Empty<string>() }),
                step.Result.ComputedHash),
                ["review"], refused),
            "document-review" => ReviewDocument(fixture),
            "act" => ("/v1/operator/act", new OperatorActRequest(by, [.. fixture.Api.OperatorActItems(by).Items.Select(i => i.Choose())], All: true),
                ["acceptance", "decision"], HttpStatusCode.OK),
            "act-dismiss" or "request-done" or "request-dismiss" => CloseRequest(fixture, step.Order, operation),
            "answer" => ("/v1/operator/answers", new OperatorAnswerRequest(by, [Assert.Single(fixture.Api.OperatorAnswerCandidates(by).Items).ToSelection()]),
                ["decision"], HttpStatusCode.OK),
            "close" => ("/v1/operator/close", fixture.Request(), ["acceptance"], HttpStatusCode.OK),
            "prompt-answer" => ("/v1/prompts/use", PromptAnswer(fixture, ask), ["decision"], HttpStatusCode.OK),
            "goal-accept" or "goal-pause" or "goal-evaluate" => GoalWrite(fixture, step.Result, operation),
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
    }

    private static (string, object, string[], HttpStatusCode) ReviewDocument(OperatorCloseFixture fixture)
    {
        const string path = "docs/guide.md";
        fixture.Estate.WriteFile(path, "# Guide\n");
        RecordEnvelope declaration = fixture.Estate.Add("living-document", fixture.Estate.OperatorId, JsonSerializer.Serialize(new
        {
            path, title = "Guide", kind = "authored", source = "estate-file", triggers = new[] { new { on = "decision", level = "warn" } },
            summary = "A living guide.",
        }));
        return ($"/v1/documents/{declaration.Id}/reviews", new DocumentReviewRequest(fixture.Estate.OperatorId, "current", "Reviewed the guide."),
            ["document-review"], HttpStatusCode.UnprocessableEntity);
    }

    private static (string, object, string[], HttpStatusCode) CloseRequest(OperatorCloseFixture fixture, RecordEnvelope order, string operation)
    {
        string by = fixture.Estate.OperatorId;
        RecordEnvelope request = fixture.Estate.Add("operator-request", fixture.Estate.BuilderId, RequestData.Body(fixture.Estate).ToJsonString(), order.Reference);
        const string reason = "The request is no longer needed.";
        if (operation == "act-dismiss")
        {
            OperatorActChoice choice = Assert.Single(fixture.Api.OperatorActItems(by).Items, i => i.Subject.Id == request.Id).Choose("dismiss", reason);
            return ("/v1/operator/act", new OperatorActRequest(by, [choice]), ["operator-request-close"], HttpStatusCode.OK);
        }

        bool done = operation == "request-done";
        string path = $"/v1/operator/requests/{request.Id}/" + (done ? "done" : "dismiss");
        return (path, new OperatorRequestCloseRequest(by, request.ComputedHash, Reason: done ? null : reason),
            ["operator-request-close"], HttpStatusCode.UnprocessableEntity);
    }

    private static PromptUseRequest PromptAnswer(OperatorCloseFixture fixture, RecordEnvelope ask)
    {
        var definition = PromptRecordsTests.Definition("reviewed-answer");
        definition.Remove("state");
        PromptRow prompt = PromptCatalog.BuiltIn("test", "1.0.0", PolicyFixture.Element(definition), draft: false);
        fixture.Api.Providers = new ProviderRegistry();
        fixture.Api.Providers.Prompts.Register([prompt]);
        return new(fixture.Estate.OperatorId, new(prompt.Identity, prompt.Hash, new Dictionary<string, string> { ["topic"] = "the exact evidence" }), Ask: ask.Id);
    }

    private static (string, object, string[], HttpStatusCode) GoalWrite(OperatorCloseFixture fixture, RecordEnvelope evidence, string operation)
    {
        string by = fixture.Estate.OperatorId;
        string proposer = operation == "goal-evaluate" ? fixture.Estate.BuilderId : by;
        RecordEnvelope goal = fixture.Estate.Add("goal", proposer, JsonSerializer.Serialize(new
        {
            title = "Verify the route", objective = "Check the reviewed goal write.",
            completion = new[] { new { evidence = "The test results.", check = "Read the results." } },
            constraints = Array.Empty<string>(), kind = "finite", sponsor = by, budget = new { wallMinutes = 60, attemptsPerStep = 3 },
            plan = new { policy = "proposed-by-planner", approval = "sponsor-approves" }, inputs = Array.Empty<string>(),
        }));
        WriteOutcome active = fixture.Api.GoalActivate(goal.Id, new(by));
        Assert.True(active.Ok, active.Problem?.Message);
        if (operation == "goal-pause")
        {
            string pin = Assert.IsType<string>(fixture.Api.Goal(goal.Id)!.ActiveStatusHash);
            return ($"/v1/goals/{goal.Id}/pause", new GoalActionRequest(by, "Pause the reviewed goal.") { ExpectedActiveStatusHash = pin },
                ["goal-status"], HttpStatusCode.UnprocessableEntity);
        }

        var evaluation = new GoalEvaluateRequest(by, "Reviewed the result.", [new GoalVerdict(1, "met", "Passed.", [evidence.Id])]);
        if (operation == "goal-evaluate")
        {
            return ($"/v1/goals/{goal.Id}/evaluate", evaluation, ["review"], HttpStatusCode.UnprocessableEntity);
        }

        WriteOutcome evaluated = fixture.Api.GoalEvaluate(goal.Id, evaluation with { By = fixture.Estate.BuilderId });
        Assert.True(evaluated.Ok, evaluated.Problem?.Message);
        return ($"/v1/goals/{goal.Id}/accept", new GoalAcceptRequest(by, "Accepted after evaluation."), ["acceptance"], HttpStatusCode.UnprocessableEntity);
    }

    private static JsonElement DecisionBody(string by) => JsonSerializer.SerializeToElement(new
    {
        title = "Continue the reviewed work", statement = "Continue.", summary = "The work continues.",
        synthesis = "The operator reviewed the current work and decided to continue.", effects = DecisionEffects,
        affects = Array.Empty<string>(), decidedBy = by, decidedAt = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow),
        stake = "low", notAuthorized = Array.Empty<string>(),
    });

    private static HttpClient Client(TestEstate estate, EstateService api, AuthenticatedDevice? device = null) =>
        new(new PolicyAdoptionApiTests.RouteHandler(api, new RequestScope(api, new LocalNetworkLedger(estate.Root)), device))
        {
            BaseAddress = new Uri("http://fixture.invalid"),
        };

    private static async Task<JsonDocument> Post<TRequest>(HttpClient http, string path, TRequest request, HttpStatusCode status)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using HttpResponseMessage reply = await http.PostAsJsonAsync(new Uri(path, UriKind.Relative), request, ProtocolJson.Options, token);
        string json = await reply.Content.ReadAsStringAsync(token);
        Assert.True(status == reply.StatusCode, $"{path}: expected {status}, got {reply.StatusCode}: {json}");
        return JsonDocument.Parse(json);
    }

    private static bool Verified(string presence) => presence is "required" or "desktop";

    private static void AssertOutcome(JsonElement reply, string presence, string device)
    {
        bool expected = Verified(presence);
        if (reply.TryGetProperty("ok", out JsonElement ok))
            Assert.True(expected == ok.GetBoolean(), reply.GetRawText());
        if (expected)
        {
            Assert.True(!reply.TryGetProperty("problem", out JsonElement successProblem) || successProblem.ValueKind == JsonValueKind.Null, reply.GetRawText());
            return;
        }
        Problem problem = Assert.IsType<Problem>(reply.GetProperty("problem").Deserialize<Problem>(ProtocolJson.Options));
        Assert.Equal("presence-required", problem.Code);
        Assert.Contains(device, problem.Message, StringComparison.Ordinal);
        Assert.Contains("Review and sign with an admitted device", problem.Message, StringComparison.Ordinal);
    }

    private static void AssertSignedBy(RecordEnvelope record, WritePresenceSigner signer)
    {
        RecordSignature signature = Assert.Single(record.Signatures);
        Assert.Equal(signer.Device, signature.Device);
        Assert.True(RecordSigning.Verify(signer.PublicKey, RecordSigning.Digest(record.ComputedHash), signature.Signature));
    }
}
