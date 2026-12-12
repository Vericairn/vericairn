// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Records.Templates;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed partial class StandingProposalJourneyTests
{
    private static readonly DateTimeOffset PreviewTime = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Journey", "D07-A")]
    public void AMonthlyResearcherProposalListsEveryRequiredGrantAndOperatorRequest(bool draft)
    {
        using var estate = new TestEstate(recordFormat: 3);
        string sponsor = estate.OperatorId;
        string researcher = estate.Add("principal", sponsor,
            """{"kind":"human","name":"Researcher","roles":["contributor"]}""").Id;
        MonthlyResearcherRoster(estate, researcher);
        RecordGrants(estate, researcher);

        JsonObject flow = StandingFlows.Researcher();
        flow["needs"] = JsonNode.Parse("""
            [
              {"effect":"Record research findings","grant":"local-engineering","operatorRequest":"Record the findings"},
              {"effect":"Open a findings pull request","grant":"repository-write","operatorRequest":"Open the findings pull request"},
              {"effect":"Update the shared research prompt","grant":"manage-prompts"},
              {"effect":"Publish approved findings","operatorRequest":"Approve publication of the findings"}
            ]
            """);
        TemplateDefinition version = FlowFixture.Install(estate, flow);
        JsonElement body = ProposalBody(estate, version);

        using var service = EstateService.Open(estate.Root);
        service.FlowClock = new WorkerClock(PreviewTime);
        string? goal = draft ? null : RunEstate.Ok(service.GoalPropose(new GoalProposeRequest(sponsor, body))).Id;
        int records = estate.Load().ById.Count;
        service.BeforeSigningRecord = () => Assert.Fail("Previewing needs cannot sign a record.");

        JsonElement preview;
        if (goal is null)
        {
            GoalProposeCheckResponse check = service.GoalProposeCheck(new GoalProposeCheckRequest(sponsor, body));
            Assert.True(check.Ok, check.Message);
            preview = JsonSerializer.SerializeToElement(check, ProtocolJson.Options);
        }
        else
        {
            // The occurrence can be inspected at an earlier time. Grant availability is read now.
            GoalDueResponse due = service.GoalDue(goal, "2026-11-02T00:00:00Z")!;
            preview = due.Json;
            JsonElement trigger = Assert.Single(preview.GetProperty("triggers").EnumerateArray());
            Assert.Equal("monthly", trigger.GetProperty("key").GetString());
            Assert.Equal("schedule", trigger.GetProperty("kind").GetString());
            JsonElement occurrence = Assert.Single(preview.GetProperty("occurrences").EnumerateArray());
            Assert.Equal("2026-11-01T00:00:00Z", occurrence.GetProperty("dueAt").GetString());
            Assert.Equal(2, preview.GetProperty("period").GetProperty("caps").GetProperty("runs").GetInt32());
        }

        Assert.True(preview.TryGetProperty("needs", out JsonElement needs), "The standing proposal omitted its needs.");
        Assert.Collection(needs.EnumerateArray(),
            need => AssertNeed(need, "Record research findings", "local-engineering", "in-force", null),
            need => AssertNeed(need, "Open a findings pull request", "repository-write", "missing", "Open the findings pull request"),
            need => AssertNeed(need, "Update the shared research prompt", "manage-prompts", "missing", null),
            need => AssertNeed(need, "Publish approved findings", null, null, "Approve publication of the findings"));
        Assert.Equal(records, estate.Load().ById.Count);
    }

    [Theory]
    [InlineData("unknown", false)]
    [InlineData("unknown", true)]
    [InlineData("duplicate", false)]
    [InlineData("duplicate", true)]
    [InlineData("earlier revision", false)]
    [Trait("Journey", "D07-A")]
    public void AnInvalidDueTimePreservesGoalLookupSemantics(string lookup, bool mcp)
    {
        using var fixture = new HistoryFixture();
        TestEstate estate = fixture.Estate;
        MonthlyResearcherRoster(estate, estate.OperatorId);
        TemplateDefinition flow = FlowFixture.Install(estate, StandingFlows.Researcher());
        JsonElement body = ProposalBody(estate, flow);
        RecordEnvelope goal = estate.Add("goal", estate.OperatorId, body.GetRawText(), signer: fixture.OperatorSigner);
        string id = goal.Id;
        JsonObject revisedBody = JsonNode.Parse(body.GetRawText())!.AsObject();
        revisedBody["title"] = "Revised researcher";
        RecordEnvelope? revision = null;
        if (lookup == "duplicate")
        {
            estate.SetClock(estate.Clock.AddMonths(1));
            estate.Add("goal", estate.OperatorId, revisedBody.ToJsonString(), id: id, signer: fixture.OperatorSigner);
        }
        else if (lookup == "earlier revision")
        {
            revision = estate.Add("goal", estate.OperatorId, revisedBody.ToJsonString(), supersedes: id, signer: fixture.OperatorSigner);
        }
        else
        {
            id = "01M7ASMJ43WMQ5VDASDYVZ7BGV";
        }

        using var service = EstateService.Open(estate.Root);
        using IDisposable? scope = mcp ? service.ForMcpRequest() : null;
        GoalDueResponse? malformed = service.GoalDue(id, "yesterday");

        if (lookup == "unknown")
        {
            Assert.Null(service.GoalDue(id));
            Assert.Null(malformed);
        }
        else if (lookup == "duplicate")
        {
            GoalDueResponse unreadable = Assert.IsType<GoalDueResponse>(service.GoalDue(id));
            Assert.Contains("record.duplicate-id", unreadable.Text, StringComparison.Ordinal);
            GoalDueResponse problem = Assert.IsType<GoalDueResponse>(malformed);
            Assert.Equal(unreadable.Text, problem.Text);
            Assert.True(JsonElement.DeepEquals(unreadable.Json, problem.Json));
        }
        else
        {
            GoalDueResponse problem = Assert.IsType<GoalDueResponse>(malformed);
            Assert.Contains("not a UTC timestamp", problem.Text, StringComparison.Ordinal);
            JsonElement subject = problem.Json.GetProperty("goal");
            Assert.Equal(revision!.Id, subject.GetProperty("id").GetString());
            Assert.Equal("Revised researcher", subject.GetProperty("title").GetString());
            Assert.False(problem.Json.TryGetProperty("needs", out _));
        }
    }

    [Fact]
    [Trait("Journey", "D07-A")]
    public void TheShippedResearcherPreviewsItsPublicationRequestAtItsExistingPin()
    {
        using var estate = new TestEstate(recordFormat: 3);
        MonthlyResearcherRoster(estate, estate.OperatorId);
        TemplateDefinition researcher = StandingRoleFlows.Definitions.Single(flow => flow.Id == StandingRoleFlows.Researcher);
        JsonElement body = ProposalBody(estate, researcher);
        using var service = EstateService.Open(estate.Root);
        service.FlowClock = new WorkerClock(PreviewTime);

        GoalProposeCheckResponse check = service.GoalProposeCheck(new GoalProposeCheckRequest(estate.OperatorId, body));

        Assert.True(check.Ok, check.Message);
        JsonElement preview = JsonSerializer.SerializeToElement(check, ProtocolJson.Options);
        Assert.True(preview.TryGetProperty("needs", out JsonElement needs), "The shipped researcher omitted its publication request.");
        AssertNeed(Assert.Single(needs.EnumerateArray()), "Publish words outside the estate", null, null,
            "Ask the operator to approve the exact words as a publication request.");
    }

    [Fact]
    [Trait("Journey", "D07-A")]
    public void TheShippedDutyCarrierPreviewsItsReservedActionRequestAtItsExistingPin()
    {
        using var estate = new TestEstate(recordFormat: 3);
        estate.Add("roster", estate.OperatorId, new JsonObject
        {
            ["roles"] = new JsonArray(FlowFixture.Role("duty-carrier", estate.OperatorId)),
        }.ToJsonString());
        TemplateDefinition carrier = StandingRoleFlows.Definitions.Single(flow => flow.Id == StandingRoleFlows.DutyCarrier);
        JsonElement body = ProposalBody(estate, carrier, duty: true);
        using var service = EstateService.Open(estate.Root);
        service.FlowClock = new WorkerClock(PreviewTime);
        string goal = RunEstate.Ok(service.GoalPropose(new GoalProposeRequest(estate.OperatorId, body))).Id;

        Check(ProposalCheck(service, estate, body));
        Check(service.GoalDue(goal)!.Json);

        static void Check(JsonElement preview) =>
            AssertNeed(Assert.Single(preview.GetProperty("needs").EnumerateArray()),
                "Carry out a reserved duty action", null, null, "Ask the operator to carry the reserved action.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Journey", "D07-A")]
    public void ThePreviewUsesTheGrantRevisionAtItsClockAndHonorsSignedClosures(bool close)
    {
        using var fixture = new HistoryFixture();
        TestEstate estate = fixture.Estate;
        MonthlyResearcherRoster(estate, estate.OperatorId);
        RecordEnvelope basis = fixture.Decision();
        RecordEnvelope grant = fixture.Grant(estate.OperatorId, basis, [Scopes.LocalEngineering, Scopes.ManagePrompts]);
        JsonElement body = ProposalBody(estate, FlowFixture.Install(estate, ResearcherWithNeed(Scopes.LocalEngineering)));
        string goal = estate.Add("goal", estate.OperatorId, body.GetRawText(), signer: fixture.OperatorSigner).Id;

        using var service = EstateService.Open(estate.Root);
        service.FlowClock = new WorkerClock(PreviewTime);
        AssertGrant(service.GoalDue(goal)!.Json, Scopes.LocalEngineering, "in-force", null);
        if (close)
        {
            fixture.Adopt();
            fixture.Close("grant", grant.Id);
            Assert.Single(estate.Load().Trust.Closings, closing => closing.Closes(grant));
        }
        else
        {
            estate.SetClock(PreviewTime.AddHours(1));
            fixture.Grant(estate.OperatorId, basis, [Scopes.ManagePrompts], supersedes: grant.Id);
            AssertGrant(service.GoalDue(goal)!.Json, Scopes.LocalEngineering, "in-force", null);
            service.FlowClock = new WorkerClock(PreviewTime.AddHours(2));
        }

        AssertGrant(service.GoalDue(goal)!.Json, Scopes.LocalEngineering, "missing", Request);
        AssertGrant(ProposalCheck(service, estate, body), Scopes.LocalEngineering, "missing", Request);
    }

    [Theory]
    [InlineData("bounded action")]
    [InlineData("bounded subject")]
    [InlineData("reserved")]
    [InlineData("conditional")]
    [InlineData("later roster member")]
    [InlineData("wrong holder kind")]
    [InlineData("unchecked scope")]
    [Trait("Journey", "D07-A")]
    public void AnInapplicableGrantLeavesTheOperatorRequestVisible(string reason)
    {
        using var fixture = new HistoryFixture();
        TestEstate estate = fixture.Estate;
        string first = estate.Add("principal", estate.OperatorId,
            """{"kind":"human","name":"First researcher","roles":["contributor"]}""").Id;
        string second = estate.Add("principal", estate.OperatorId,
            """{"kind":"human","name":"Second researcher","roles":["contributor"]}""").Id;
        MonthlyResearcherRoster(estate, first, second);

        string scope = reason switch
        {
            "bounded action" or "bounded subject" => Scopes.ManageWritingExceptions,
            "unchecked scope" => "fixture-only-scope",
            _ => Scopes.LocalEngineering,
        };
        var grant = new JsonObject
        {
            ["grantee"] = reason == "later roster member" ? second : first,
            ["scope"] = new JsonArray(scope),
            ["reserved"] = reason == "reserved" ? new JsonArray("remove") : new JsonArray(),
            ["conditions"] = reason == "conditional" ? new JsonArray("After the operator's separate approval.") : new JsonArray(),
            ["basis"] = fixture.Decision().Id,
        };
        if (scope == Scopes.ManageWritingExceptions)
        {
            grant["expires"] = RecordParser.FormatTimestamp(PreviewTime.AddDays(1));
            grant["bounds"] = new JsonArray(new JsonObject
            {
                ["scope"] = scope, ["actions"] = new JsonArray(reason == "bounded action" ? "add" : "remove"),
                ["tokens"] = new JsonArray(reason == "bounded action" ? "widget1" : "other1"),
            });
        }
        RecordEnvelope authority = estate.Add("authority", estate.OperatorId, grant.ToJsonString(), signer: fixture.OperatorSigner);
        Assert.DoesNotContain(estate.Load().Findings, finding => finding.Severity == Severity.Error
            && finding.Location.StartsWith(authority.ExpectedPath, StringComparison.Ordinal));

        string effect = scope == Scopes.ManageWritingExceptions ? WritingEffect : EngineeringEffect;
        JsonObject flow = ResearcherWithNeed(scope, effect);
        if (reason == "wrong holder kind")
        {
            flow["roles"]![0]!["holder"] = "agent";
        }
        JsonElement body = ProposalBody(estate, FlowFixture.Install(estate, flow));
        using var service = EstateService.Open(estate.Root);
        service.FlowClock = new WorkerClock(PreviewTime);
        string goal = RunEstate.Ok(service.GoalPropose(new GoalProposeRequest(estate.OperatorId, body))).Id;

        AssertGrant(ProposalCheck(service, estate, body), scope, "missing", Request, effect);
        AssertGrant(service.GoalDue(goal)!.Json, scope, "missing", Request, effect);
    }

    [Theory]
    [InlineData("conditions")]
    [InlineData("reserved")]
    [Trait("Journey", "D07-A")]
    public void AGrantWithMalformedRestrictionsLeavesItsOperatorRequestVisible(string field)
    {
        using var fixture = new HistoryFixture();
        TestEstate estate = fixture.Estate;
        MonthlyResearcherRoster(estate, estate.OperatorId);
        JsonElement body = ProposalBody(estate, FlowFixture.Install(estate, ResearcherWithNeed(Scopes.LocalEngineering)));
        string goal = estate.Add("goal", estate.OperatorId, body.GetRawText(), signer: fixture.OperatorSigner).Id;
        var grant = new JsonObject
        {
            ["grantee"] = estate.OperatorId, ["scope"] = new JsonArray(Scopes.LocalEngineering), ["basis"] = fixture.Decision().Id,
            ["conditions"] = new JsonArray(), ["reserved"] = new JsonArray(),
            [field] = new JsonArray(42),
        };
        RecordEnvelope malformed = estate.Add("authority", estate.OperatorId, grant.ToJsonString(), signer: fixture.OperatorSigner);
        Assert.Contains(estate.Load().Findings, finding => finding.Severity == Severity.Error
            && finding.Location.StartsWith(malformed.ExpectedPath, StringComparison.Ordinal));

        using var service = EstateService.Open(estate.Root);
        service.FlowClock = new WorkerClock(PreviewTime);
        AssertGrant(service.GoalDue(goal)!.Json, Scopes.LocalEngineering, "missing", Request);
    }

    [Fact]
    [Trait("Journey", "D07-A")]
    public void AWithheldGrantRevisionCannotRestoreItsEarlierScope()
    {
        using var fixture = new HistoryFixture();
        TestEstate estate = fixture.Estate;
        MonthlyResearcherRoster(estate, estate.OperatorId);
        RecordEnvelope basis = fixture.Decision();
        RecordEnvelope original = fixture.Grant(estate.OperatorId, basis, [Scopes.LocalEngineering, Scopes.ManagePrompts]);
        JsonElement body = ProposalBody(estate, FlowFixture.Install(estate, ResearcherWithNeed(Scopes.LocalEngineering)));
        string goal = estate.Add("goal", estate.OperatorId, body.GetRawText(), signer: fixture.OperatorSigner).Id;
        RecordEnvelope narrowed = fixture.Grant(estate.OperatorId, basis, [Scopes.ManagePrompts], supersedes: original.Id);

        using var service = EstateService.Open(estate.Root);
        service.FlowClock = new WorkerClock(PreviewTime);
        service.Session.Live.SetMeta(ExposureOrigins.SessionWriteKey(narrowed), "fixture");
        using IDisposable mcp = service.ForMcpRequest();
        Assert.Throws<McpExposureRefusal>(() => service.Record(narrowed.Id));

        AssertGrant(service.GoalDue(goal)!.Json, Scopes.LocalEngineering, "missing", Request);
    }

    [Fact]
    [Trait("Journey", "D07-A")]
    public void AWithheldRoutedHolderDoesNotLendTheNextCandidatesGrant()
    {
        using var fixture = new HistoryFixture();
        TestEstate estate = fixture.Estate;
        RecordEnvelope first = estate.Add("principal", estate.OperatorId,
            """{"kind":"human","name":"Withheld researcher","roles":["contributor"]}""");
        MonthlyResearcherRoster(estate, first.Id, estate.OperatorId);
        fixture.Grant(estate.OperatorId, fixture.Decision(), [Scopes.LocalEngineering]);
        JsonElement body = ProposalBody(estate, FlowFixture.Install(estate, ResearcherWithNeed(Scopes.LocalEngineering)));
        string goal = estate.Add("goal", estate.OperatorId, body.GetRawText(), signer: fixture.OperatorSigner).Id;

        using var service = EstateService.Open(estate.Root);
        service.FlowClock = new WorkerClock(PreviewTime);
        service.Session.Live.SetMeta(ExposureOrigins.SessionWriteKey(first), "fixture");
        using IDisposable mcp = service.ForMcpRequest();
        Assert.Throws<McpExposureRefusal>(() => service.Record(first.Id));

        AssertGrant(service.GoalDue(goal)!.Json, Scopes.LocalEngineering, "missing", Request);
    }

    [Fact]
    [Trait("Journey", "D07-A")]
    public void DispatchNeedsAGrantToASeparateServiceCoveringTheProposal()
    {
        using var fixture = new HistoryFixture();
        TestEstate estate = fixture.Estate;
        MonthlyResearcherRoster(estate, estate.BuilderId);
        string dispatcher = estate.Add("principal", estate.OperatorId,
            """{"kind":"service","name":"Standing dispatcher","roles":["service"]}""").Id;
        JsonObject flow = ResearcherWithNeed(Scopes.Dispatch, DispatchEffect);
        flow["needs"]![0]!["dispatchAction"] = "assign";
        JsonElement body = ProposalBody(estate, FlowFixture.Install(estate, flow));
        using var service = EstateService.Open(estate.Root);
        service.FlowClock = new WorkerClock(PreviewTime);
        string goal = estate.Add("goal", estate.OperatorId, body.GetRawText(), signer: fixture.OperatorSigner).Id;
        JsonObject otherBody = JsonNode.Parse(body.GetRawText())!.AsObject();
        otherBody["title"] = "A separate research goal";
        string other = estate.Add("goal", estate.OperatorId, otherBody.ToJsonString(), signer: fixture.OperatorSigner).Id;
        RecordEnvelope basis = fixture.Decision();

        RecordEnvelope otherGrant = DispatchGrant(other);
        AssertGrant(service.GoalDue(goal)!.Json, Scopes.Dispatch, "missing", Request, DispatchEffect);
        RecordEnvelope matching = DispatchGrant(goal);
        AssertGrant(service.GoalDue(goal)!.Json, Scopes.Dispatch, "missing", Request, DispatchEffect);

        fixture.Adopt();
        fixture.Close("grant", otherGrant.Id);
        AssertGrant(service.GoalDue(goal)!.Json, Scopes.Dispatch, "in-force", null, DispatchEffect);
        AssertGrant(ProposalCheck(service, estate, body), Scopes.Dispatch, "missing", Request, DispatchEffect);
        AssertGrant(ProposalCheck(service, estate, body, goal), Scopes.Dispatch, "in-force", null, DispatchEffect);

        fixture.Close("grant", matching.Id);
        AssertGrant(service.GoalDue(goal)!.Json, Scopes.Dispatch, "missing", Request, DispatchEffect);

        RecordEnvelope DispatchGrant(string named)
        {
            var grant = new JsonObject
            {
                ["grantee"] = dispatcher, ["scope"] = new JsonArray(Scopes.Dispatch), ["basis"] = basis.Id,
                ["reserved"] = new JsonArray(), ["conditions"] = new JsonArray(),
                ["expires"] = RecordParser.FormatTimestamp(PreviewTime.AddDays(1)),
                ["bounds"] = new JsonArray(new JsonObject
                {
                    ["scope"] = Scopes.Dispatch, ["goals"] = new JsonArray(named), ["maxAssignmentsPerDay"] = 2,
                }),
            };
            estate.SetClock(PreviewTime.AddMinutes(-1).AddSeconds(named == goal ? 2 : 0));
            return estate.Add("authority", estate.OperatorId, grant.ToJsonString(), signer: fixture.OperatorSigner);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Journey", "D07-A")]
    public void TheSpendingGrantMustBelongToTheGoalsDecider(bool grantToSponsor)
    {
        using var fixture = new HistoryFixture();
        TestEstate estate = fixture.Estate;
        string researcher = estate.Add("principal", estate.OperatorId,
            """{"kind":"human","name":"Researcher","roles":["contributor"]}""").Id;
        string sponsor = estate.Add("principal", estate.OperatorId,
            """{"kind":"human","name":"Research sponsor","roles":["contributor"]}""").Id;
        MonthlyResearcherRoster(estate, researcher);
        fixture.Grant(grantToSponsor ? sponsor : researcher, fixture.Decision(), [Scopes.Spending]);
        const string effect = "Activate the standing researcher and fund its budget";
        JsonObject body = JsonNode.Parse(ProposalBody(estate, FlowFixture.Install(estate,
            ResearcherWithNeed(Scopes.Spending, effect))).GetRawText())!.AsObject();
        body["sponsor"] = sponsor;
        RecordEnvelope goal = estate.Add("goal", estate.OperatorId, body.ToJsonString(), signer: fixture.OperatorSigner);
        EstateModel model = estate.Load();
        Assert.Contains(GoalRules.ActivationRefusals(model, goal, researcher, PreviewTime), refusal => refusal.Code == "goal-status.sponsor");

        using var service = EstateService.Open(estate.Root);
        service.FlowClock = new WorkerClock(PreviewTime);
        string availability = grantToSponsor ? "in-force" : "missing";
        string? request = grantToSponsor ? null : Request;
        AssertGrant(ProposalCheck(service, estate, JsonSerializer.SerializeToElement(body)), Scopes.Spending, availability, request, effect);
        AssertGrant(service.GoalDue(goal.Id)!.Json, Scopes.Spending, availability, request, effect);
    }

    [Theory]
    [InlineData("assign", false, "either", "agent", "in-force")]
    [InlineData("reassign", false, "either", "agent", "missing")]
    [InlineData("reassign", true, "either", "agent", "in-force")]
    [InlineData(null, false, "either", "agent", "missing")]
    [InlineData("assign", true, "person", "human", "missing")]
    [InlineData("assign", true, "either", "human", "missing")]
    [InlineData("assign", true, "either", "mixed", "in-force")]
    [InlineData("reassign", true, "either", "mixed", "missing")]
    [InlineData(null, true, "either", "mixed", "missing")]
    [Trait("Journey", "D07-A")]
    public void TheDispatchGrantMustCoverTheDeclaredActionAndRole(string? action, bool reassign, string holder, string roster, string expected)
    {
        using var fixture = new HistoryFixture();
        TestEstate estate = fixture.Estate;
        MonthlyResearcherRoster(estate, roster switch
        {
            "human" => [estate.OperatorId],
            "mixed" => [estate.BuilderId, estate.OperatorId],
            _ => [estate.BuilderId],
        });
        string dispatcher = estate.Add("principal", estate.OperatorId,
            """{"kind":"service","name":"Standing dispatcher","roles":["service"]}""").Id;
        string effect = action == "assign" ? DispatchEffect : "Reassign the standing occurrence after a lapse";
        JsonObject flow = ResearcherWithNeed(Scopes.Dispatch, effect);
        flow["roles"]![0]!["holder"] = holder;
        if (action is not null)
            flow["needs"]![0]!["dispatchAction"] = action;
        JsonElement body = ProposalBody(estate, FlowFixture.Install(estate, flow));
        string goal = estate.Add("goal", estate.OperatorId, body.GetRawText(), signer: fixture.OperatorSigner).Id;
        RecordEnvelope basis = fixture.Decision();
        var grant = new JsonObject
        {
            ["grantee"] = dispatcher, ["scope"] = new JsonArray(Scopes.Dispatch), ["basis"] = basis.Id,
            ["reserved"] = new JsonArray(), ["conditions"] = new JsonArray(),
            ["expires"] = RecordParser.FormatTimestamp(PreviewTime.AddDays(1)),
            ["bounds"] = new JsonArray(new JsonObject
            {
                ["scope"] = Scopes.Dispatch, ["goals"] = new JsonArray(goal), ["maxAssignmentsPerDay"] = 2,
                ["reassign"] = reassign ? JsonValue.Create(true) : null,
            }),
        };
        if (!reassign)
            grant["bounds"]![0]!.AsObject().Remove("reassign");
        RecordEnvelope authority = estate.Add("authority", estate.OperatorId, grant.ToJsonString(), signer: fixture.OperatorSigner);
        Assert.DoesNotContain(estate.Load().Findings, finding => finding.Severity == Severity.Error
            && finding.Location.StartsWith(authority.ExpectedPath, StringComparison.Ordinal));

        using var service = EstateService.Open(estate.Root);
        service.FlowClock = new WorkerClock(PreviewTime);
        string? request = expected == "missing" ? Request : null;
        AssertGrant(service.GoalDue(goal)!.Json, Scopes.Dispatch, expected, request, effect);
        AssertGrant(ProposalCheck(service, estate, body, goal), Scopes.Dispatch, expected, request, effect);
    }

    [Theory]
    [InlineData(false, null, false)]
    [InlineData(true, null, true)]
    [InlineData(true, "credentials", true)]
    [InlineData(true, Scopes.ManagePrompts, false)]
    [Trait("Journey", "D07-A")]
    public void ASharedPromptNeedsAnAuthenticOperatorGrant(bool sign, string? exclusion, bool canWrite)
    {
        using var fixture = new HistoryFixture();
        TestEstate estate = fixture.Estate;
        string researcher = estate.Add("principal", estate.OperatorId,
            """{"kind":"human","name":"Researcher","roles":["contributor"]}""").Id;
        MonthlyResearcherRoster(estate, researcher);
        var grant = new JsonObject
        {
            ["grantee"] = researcher, ["scope"] = new JsonArray(Scopes.ManagePrompts), ["basis"] = fixture.Decision().Id,
            ["conditions"] = new JsonArray(), ["reserved"] = exclusion is null ? new JsonArray() : new JsonArray(exclusion),
        };
        estate.Add("authority", estate.OperatorId, grant.ToJsonString(), signer: sign ? fixture.OperatorSigner : null);
        const string effect = "Update the shared research prompt";
        JsonElement body = ProposalBody(estate, FlowFixture.Install(estate, ResearcherWithNeed(Scopes.ManagePrompts, effect)));
        string goal = estate.Add("goal", estate.OperatorId, body.GetRawText(), signer: fixture.OperatorSigner).Id;
        using var service = EstateService.Open(estate.Root);
        service.FlowClock = new WorkerClock(PreviewTime);

        Assert.Equal(canWrite, SavedPrompts.MayWrite(estate.Load(), researcher, PreviewTime));
        string availability = canWrite ? "in-force" : "missing";
        string? request = canWrite ? null : Request;
        AssertGrant(ProposalCheck(service, estate, body), Scopes.ManagePrompts, availability, request, effect);
        AssertGrant(service.GoalDue(goal)!.Json, Scopes.ManagePrompts, availability, request, effect);
    }

    [Fact]
    [Trait("Journey", "D07-A")]
    public void AnAgentWithAQualifyGrantStillCannotQualifyAHarness()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        TestEstate estate = run.Estate;
        EstateService service = run.Service;
        estate.Add("principal", estate.OperatorId,
            """{"kind":"agent","name":"Researcher","roles":["builder"],"agent":{"vendor":"OpenAI","product":"Codex"}}""",
            supersedes: estate.BuilderId);
        MonthlyResearcherRoster(estate, estate.BuilderId);
        RecordGrants(estate, estate.BuilderId);
        RecordEnvelope basis = Assert.Single(estate.Load().Current("decision"));
        estate.Add("authority", estate.OperatorId, new JsonObject
        {
            ["grantee"] = estate.BuilderId, ["scope"] = new JsonArray(Scopes.Qualify),
            ["conditions"] = new JsonArray(), ["reserved"] = new JsonArray(), ["basis"] = basis.Id,
        }.ToJsonString());
        const string effect = "Qualify the harness version for research";
        JsonObject flow = ResearcherWithNeed(Scopes.Qualify, effect);
        flow["needs"]!.AsArray().Add(new JsonObject { ["effect"] = EngineeringEffect, ["grant"] = Scopes.LocalEngineering });
        JsonElement body = ProposalBody(estate, FlowFixture.Install(estate, flow));
        service.FlowClock = new WorkerClock(PreviewTime);
        string goal = RunEstate.Ok(service.GoalPropose(new GoalProposeRequest(estate.OperatorId, body))).Id;

        Check(service.GoalDue(goal)!.Json);
        GoalProposeCheckResponse check = service.GoalProposeCheck(new GoalProposeCheckRequest(estate.OperatorId, body));
        Check(JsonSerializer.SerializeToElement(check, ProtocolJson.Options));

        static void Check(JsonElement preview) => Assert.Collection(preview.GetProperty("needs").EnumerateArray(),
            need => AssertNeed(need, effect, Scopes.Qualify, "missing", Request),
            need => AssertNeed(need, EngineeringEffect, Scopes.LocalEngineering, "in-force", null));
    }

    [Theory]
    [InlineData(Scopes.Publication, null, "in-force")]
    [InlineData(Scopes.Publication, Scopes.Publication, "missing")]
    [InlineData(Scopes.LocalEngineering, Scopes.Publication, "in-force")]
    [InlineData(Scopes.LocalEngineering, Scopes.LocalEngineering, "missing")]
    [InlineData(Scopes.ManageWritingExceptions, null, "in-force")]
    [InlineData(Scopes.ManageWritingExceptions, "remove", "missing")]
    [Trait("Journey", "D07-A")]
    public void AGrantThatCoversTheEffectDoesNotRaiseTheFallback(string scope, string? exclusion, string expected)
    {
        using var fixture = new HistoryFixture();
        TestEstate estate = fixture.Estate;
        string researcher = estate.Add("principal", estate.OperatorId,
            """{"kind":"human","name":"Researcher","roles":["contributor"]}""").Id;
        MonthlyResearcherRoster(estate, researcher);
        var grant = new JsonObject
        {
            ["grantee"] = researcher, ["scope"] = new JsonArray(scope), ["basis"] = fixture.Decision().Id,
            ["reserved"] = exclusion is null ? new JsonArray() : new JsonArray(exclusion),
            ["conditions"] = new JsonArray(),
        };
        if (scope == Scopes.ManageWritingExceptions)
        {
            grant["expires"] = RecordParser.FormatTimestamp(PreviewTime.AddDays(1));
            grant["bounds"] = new JsonArray(new JsonObject
            {
                ["scope"] = scope, ["actions"] = new JsonArray("add", "remove", "reconcile"), ["allTokens"] = true,
            });
        }
        RecordEnvelope authority = estate.Add("authority", estate.OperatorId, grant.ToJsonString(), signer: fixture.OperatorSigner);
        EstateModel model = estate.Load();
        Assert.DoesNotContain(model.Findings, finding => finding.Severity == Severity.Error
            && finding.Location.StartsWith(authority.ExpectedPath, StringComparison.Ordinal));

        string effect = scope switch
        {
            Scopes.Publication => "Publish the approved research findings",
            Scopes.ManageWritingExceptions => WritingEffect,
            _ => EngineeringEffect,
        };
        if (scope == Scopes.Publication)
            Assert.True(Routing.Holds(model, researcher, Routing.ReservedAction("publisher")!, PreviewTime));
        JsonElement body = ProposalBody(estate, FlowFixture.Install(estate, ResearcherWithNeed(scope, effect)));
        string goal = estate.Add("goal", estate.OperatorId, body.GetRawText(), signer: fixture.OperatorSigner).Id;

        using var service = EstateService.Open(estate.Root);
        service.FlowClock = new WorkerClock(PreviewTime);
        string? request = expected == "missing" ? Request : null;
        AssertGrant(ProposalCheck(service, estate, body), scope, expected, request, effect);
        AssertGrant(service.GoalDue(goal)!.Json, scope, expected, request, effect);
    }

    [Fact]
    [Trait("Journey", "D07-A")]
    public void TheProposalReadsPendingPresenceWithoutWritingOrConsumingIt()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        TestEstate estate = run.Estate;
        EstateService service = run.Service;
        string builder = estate.BuilderId;
        service.EnableEvents(run.Scratch);
        Assert.True(service.PresenceRegister(new PresenceRegisterRequest(builder, "a builder session")).Ok);
        MonthlyResearcherRoster(estate, estate.OperatorId);
        JsonElement body = ProposalBody(estate, FlowFixture.Install(estate, ResearcherWithNeed(Scopes.LocalEngineering)));
        string goal = RunEstate.Ok(service.GoalPropose(new GoalProposeRequest(estate.OperatorId, body))).Id;

        string? leases = service.Session.Live.Meta("presence:leases");
        RunEstate.Ok(service.Attempt(new AttemptRequest(run.Assignment, builder, "the widget", "Build the widget.")));

        AssertGrant(service.GoalDue(goal)!.Json, Scopes.LocalEngineering, "missing", Request);
        Assert.Equal(leases, service.Session.Live.Meta("presence:leases"));
        AssertGrant(ProposalCheck(service, estate, body), Scopes.LocalEngineering, "missing", Request);
        Assert.Equal(leases, service.Session.Live.Meta("presence:leases"));

        service.SweepPresence();
        Assert.Equal([run.Assignment], Assert.Single(service.Presence().Sessions).Holds);
    }

    private const string WritingEffect = "Remove the widget1 writing exception";
    private const string EngineeringEffect = "Record research findings";
    private const string DispatchEffect = "Dispatch the standing occurrence";
    private const string Request = "Ask the operator to carry the effect";

    private static JsonObject ResearcherWithNeed(string scope, string effect = EngineeringEffect)
    {
        JsonObject flow = StandingFlows.Researcher();
        flow["needs"] = new JsonArray(new JsonObject { ["effect"] = effect, ["grant"] = scope, ["operatorRequest"] = Request });
        return flow;
    }

    private static JsonElement ProposalCheck(EstateService service, TestEstate estate, JsonElement body, string? supersedes = null)
    {
        GoalProposeCheckResponse check = service.GoalProposeCheck(new GoalProposeCheckRequest(estate.OperatorId, body, supersedes));
        Assert.True(check.Ok, check.Message);
        return JsonSerializer.SerializeToElement(check, ProtocolJson.Options);
    }

    private static void AssertGrant(JsonElement preview, string scope, string availability, string? request, string effect = EngineeringEffect) =>
        AssertNeed(Assert.Single(preview.GetProperty("needs").EnumerateArray()), effect, scope, availability, request);

    private static void AssertNeed(JsonElement row, string effect, string? grant, string? availability, string? operatorRequest)
    {
        Assert.Equal(effect, row.GetProperty("effect").GetString());
        Assert.Equal(grant, Text("grant"));
        Assert.Equal(availability, Text("availability"));
        Assert.Equal(operatorRequest, Text("operatorRequest"));

        string? Text(string name) => row.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
    }

    private static void MonthlyResearcherRoster(TestEstate estate, params string[] researchers) =>
        estate.Add("roster", estate.OperatorId, new JsonObject
        {
            ["roles"] = new JsonArray(FlowFixture.Role("researcher", researchers)),
        }.ToJsonString());

    private static void RecordGrants(TestEstate estate, string researcher)
    {
        string basis = estate.Add("decision", estate.OperatorId, $$"""
            {"title":"Research authority","statement":"Grant authority for the research fixture.",
             "summary":"Grant research authority.","synthesis":"Use the research grants.",
             "effects":["Grant research authority."],"affects":[],"decidedBy":"{{estate.OperatorId}}","decidedAt":"2026-10-13T12:00:00Z",
             "stake":"low","notAuthorized":[]}
            """).Id;

        Grant(researcher, "local-engineering");
        Grant(researcher, "repository-write", RecordParser.FormatTimestamp(PreviewTime));
        Grant(estate.BuilderId, "repository-write");

        void Grant(string grantee, string scope, string? expires = null)
        {
            var grant = new JsonObject
            {
                ["grantee"] = grantee, ["scope"] = new JsonArray(scope), ["reserved"] = new JsonArray(),
                ["conditions"] = new JsonArray(), ["basis"] = basis,
            };
            if (expires is not null) grant["expires"] = expires;
            estate.Add("authority", estate.OperatorId, grant.ToJsonString());
        }
    }

    private static JsonElement ProposalBody(TestEstate estate, TemplateDefinition flow, bool duty = false)
    {
        string work = estate.Add("work-order", estate.OperatorId, """
            {"key":"RES-1","kind":"ordinary","title":"Research the Widget product","intent":"Keep researching the Widget product.",
             "scope":["path:research/"],"exitQuestion":"Is each occurrence recorded?","inputs":[],"deliverables":["Cited findings"]}
            """).Id;
        return JsonSerializer.SerializeToElement(new JsonObject
        {
            ["title"] = "Research the Widget product", ["objective"] = "Keep researching the Widget product between releases.",
            ["completion"] = new JsonArray(new JsonObject { ["record"] = FlowFixture.Marker("RESEARCHED") }),
            ["constraints"] = new JsonArray("Keep research inside the brief."), ["kind"] = "stewardship", ["sponsor"] = estate.OperatorId,
            ["budget"] = new JsonObject { ["wallMinutes"] = 30, ["attemptsPerStep"] = 2 },
            ["plan"] = new JsonObject
            {
                ["policy"] = "given", ["approval"] = "sponsor-approves", ["workOrders"] = new JsonArray(work),
                ["standing"] = new JsonObject
                {
                    ["pin"] = FlowFixture.Pin(flow),
                    ["subject"] = new JsonObject { [duty ? "duties" : "topic"] = duty ? "Monthly maintenance" : "the Widget product" },
                    ["triggers"] = new JsonArray(duty
                        ? new JsonObject { ["key"] = "asked", ["kind"] = "request" }
                        : StandingFlows.Monthly(firstAt: "2026-11-01T00:00:00Z")),
                    ["period"] = new JsonObject { ["unit"] = "months", ["runs"] = 2, ["wallMinutes"] = 120 },
                    ["until"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow.AddMonths(3)),
                },
            },
            ["inputs"] = new JsonArray(),
        });
    }
}
