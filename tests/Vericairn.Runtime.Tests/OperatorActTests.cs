// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// OPS-24 (0.9.4): vericairn operator act --ready. Every operator item whose command is ready is listed with what its signature records;
/// the operator leaves any waiting or dismisses a request with a reason, and the rest sign in one act whose presence session's announced
/// list names each record. An item changing between listing and signing refuses the act; an unselected item is not signed; an agent
/// cannot perform it; the announced list equals what is signed.
/// </summary>
public sealed class OperatorActTests
{
    private static readonly string[] RequestScope = ["request"];
    private static readonly string[] RequestDeliverables = ["result"];

    [Fact]
    public void TheListingShowsEveryReadyItemWithWhatItsSignatureRecords()
    {
        using var f = new OperatorCloseFixture();
        var step = f.Add("STEP-1");
        RecordEnvelope ask = OperatorAnswerTests.Ask(f, "Ship it?", "Ship it now.");
        RecordEnvelope request = Request(f, "action");
        RecordEnvelope publication = Request(f, "publication");
        // A milestone result whose only review failed is not ready: operator close leaves it out, and so does the act.
        f.Add("MS-1", kind: "milestone", reviewOutcome: "fail");

        OperatorActListResponse listed = f.Api.OperatorActItems(f.Estate.OperatorId);

        Assert.True(listed.Ok, listed.Problem?.Message);
        Assert.Equal(f.Estate.OperatorId, listed.By);
        Assert.Equal(["close:STEP-1", "answer:" + ask.Id, "request:" + request.Id, "request:" + publication.Id], listed.Items.Select(i => i.Id));
        OperatorActItem close = listed.Items[0];
        Assert.Equal(("acceptance", "result", step.Result.Id, step.Result.ComputedHash), (close.RecordType, close.SubjectType, close.Subject.Id, close.Subject.Hash));
        Assert.Equal([step.Review.Id], close.Basis.Select(b => b.Id));
        Assert.True(close.IsAcceptance);
        Assert.StartsWith($"an acceptance of result {step.Result.Id} of STEP-1 at its exact hash", close.Records, StringComparison.Ordinal);
        // Each acceptance shows the reviews it rests on: who reviewed, the outcome, the independence and the exact hash reviewed.
        OperatorActReview review = Assert.Single(close.Reviews!);
        Assert.Equal((step.Review.Id, step.Review.ComputedHash, step.Review.By, "pass", "operator", step.Result.ComputedHash), (review.Id, review.Hash, review.By, review.Outcome, review.Independence, review.SubjectHash));
        OperatorActItem answer = listed.Items[1];
        Assert.Equal(("decision", "Ship it now.", OperatorAnswers.RecommendationHash(ask)), (answer.RecordType, answer.Recommendation, answer.RecommendationHash));
        Assert.Contains("with its recommendation", answer.Records, StringComparison.Ordinal);
        Assert.False(answer.IsAcceptance);
        OperatorActItem close2 = listed.Items[2];
        Assert.True(close2.Dismissable);
        Assert.Equal("operator-request-close", close2.RecordType);
        Assert.Null(close2.PublicationDestination);
        Assert.Equal(EstateModel.BodyString(publication, "destination"), listed.Items[3].PublicationDestination);
        Assert.All(listed.Items.Take(2), i => Assert.False(i.Dismissable));
        // The root operator's when none is named; an agent has no act.
        Assert.Equal(listed.Items.Select(i => i.Id), f.Api.OperatorActItems().Items.Select(i => i.Id));
        Assert.Equal("denied", f.Api.OperatorActItems(f.Estate.BuilderId).Problem?.Code);
    }

    [Fact]
    public void TheChosenItemsSignTheUnselectedWaitAndADismissedRequestCarriesItsReason()
    {
        using var f = new OperatorCloseFixture();
        var step = f.Add("STEP-1");
        RecordEnvelope ask = OperatorAnswerTests.Ask(f, "Ship it?", "Ship it now.");
        RecordEnvelope waiting = OperatorAnswerTests.Ask(f, "Wait on it?", "Wait.");
        RecordEnvelope request = Request(f, "action");
        OperatorActListResponse listed = f.Api.OperatorActItems(f.Estate.OperatorId);
        OperatorActChoice[] choices = [.. listed.Items.Select(i => i.Id == "answer:" + waiting.Id ? i.Choose("wait") : i.Kind == "request" ? i.Choose("dismiss", "No longer needed.") : i.Choose())];

        OperatorActResponse acted = f.Api.OperatorAct(new(f.Estate.OperatorId, choices, All: true), TestContext.Current.CancellationToken);

        Assert.True(acted.Ok, acted.Problem?.Message);
        Assert.NotNull(acted.Act);
        Assert.Equal(["close:STEP-1", "answer:" + ask.Id, "request:" + request.Id], acted.Written.Select(s => s.Item));
        EstateModel model = f.Estate.Load();
        Assert.False(model.Findings.HasErrors, string.Join("\n", model.Findings.Select(x => x.Message)));
        RecordEnvelope acceptance = model.ById[acted.Written[0].Record.Id];
        Assert.Equal(step.Result.Reference, acceptance.Subject);
        Assert.Equal(OperatorActs.AcceptanceStatement("close"), EstateModel.BodyString(acceptance, "statement"));
        RecordEnvelope decision = model.ById[acted.Written[1].Record.Id];
        Assert.Equal(acted.Act, OperatorAnswers.Of(decision)!.Id);
        Assert.Equal(1, OperatorAnswers.Of(decision)!.Count);
        RecordEnvelope dismissed = model.ById[acted.Written[2].Record.Id];
        Assert.Equal(("dismissed", "No longer needed."), (EstateModel.BodyString(dismissed, "outcome"), EstateModel.BodyString(dismissed, "reason")));
        Assert.All(acted.Written, s => Assert.Equal(f.Device, Assert.Single(model.ById[s.Record.Id].Signatures).Device));
        // The item left waiting signed nothing and still waits.
        Assert.Equal("open", Asks.State(model, waiting).State);
        Assert.Equal(["answer:" + waiting.Id], f.Api.OperatorActItems(f.Estate.OperatorId).Items.Select(i => i.Id));
    }

    [Fact]
    public void TheActCanAcceptAResultAgainAfterItsAcceptanceIsReplaced()
    {
        using var f = new OperatorCloseFixture();
        var first = f.Add("STEP-1");
        var second = f.Add("STEP-2");
        const string acceptance = """{"statement":"Result accepted.","basis":[],"self":false}""";
        RecordEnvelope replaced = f.Estate.Add("acceptance", f.Estate.OperatorId, acceptance, first.Result.Reference);
        f.Estate.Add("acceptance", f.Estate.OperatorId, acceptance, second.Result.Reference, supersedes: replaced.Id);

        OperatorActItem offered = Assert.Single(f.Api.OperatorActItems(f.Estate.OperatorId).Items);
        Assert.Equal("close:STEP-1", offered.Id);
        Assert.Equal(first.Result.ComputedHash, offered.Subject.Hash);
        OperatorActResponse acted = f.Api.OperatorAct(new(f.Estate.OperatorId, [offered.Choose()], All: true),
            TestContext.Current.CancellationToken);

        Assert.True(acted.Ok, acted.Problem?.Message);
        EstateModel model = f.Estate.Load();
        Assert.False(model.Findings.HasErrors, string.Join("\n", model.Findings));
        Assert.Equal(first.Result.Reference, model.ById[Assert.Single(acted.Written).Record.Id].Subject);
        Assert.Empty(f.Api.OperatorActItems(f.Estate.OperatorId).Items);
    }

    [Theory]
    [InlineData("review")]
    [InlineData("ask")]
    [InlineData("request")]
    [InlineData("arrived")]
    public void AnItemChangedBetweenListingAndSigningRefusesTheWholeAct(string change)
    {
        using var f = new OperatorCloseFixture();
        var step = f.Add("STEP-1");
        RecordEnvelope ask = OperatorAnswerTests.Ask(f, "Ship it?", "Ship it now.");
        RecordEnvelope request = Request(f, "action");
        OperatorActChoice[] choices = [.. f.Api.OperatorActItems(f.Estate.OperatorId).Items.Select(i => i.Choose())];
        switch (change)
        {
            case "review": f.Review(step.Result, supersedes: step.Review.Id); break;
            case "ask": f.Estate.Add("ask", ask.By, ask.Body.GetRawText().Replace("\"open\"", "\"notified\"", StringComparison.Ordinal), supersedes: ask.Id); break;
            case "request":
                JsonObject body = JsonNode.Parse(request.Body.GetRawText())!.AsObject();
                body["why"] = "A changed reason.";
                f.Estate.Add("operator-request", request.By, body.ToJsonString(), request.Subject, request.Id);
                break;
            default: OperatorAnswerTests.Ask(f, "Another?", "Another."); break;
        }

        int before = f.Estate.Load().Records.Count;

        OperatorActResponse refused = f.Api.OperatorAct(new(f.Estate.OperatorId, choices, All: change == "arrived"), TestContext.Current.CancellationToken);

        Assert.Equal("conflict", refused.Problem?.Code);
        Assert.Empty(refused.Written);
        Assert.Null(refused.Act);
        Assert.Equal(before, f.Estate.Load().Records.Count);
    }

    [Fact]
    public void AnItemChangedWhileTheActSignsRefusesItBeforeAnyRecordIsStored()
    {
        using var f = new OperatorCloseFixture();
        f.Add("STEP-1");
        RecordEnvelope ask = OperatorAnswerTests.Ask(f, "Ship it?", "Ship it now.");
        OperatorActChoice[] choices = [.. f.Api.OperatorActItems(f.Estate.OperatorId).Items.Select(i => i.Choose())];
        bool changed = false;
        f.Api.BeforeSigningRecord = () =>
        {
            if (changed) return;
            changed = true;
            f.Estate.Add("ask", ask.By, ask.Body.GetRawText().Replace("\"open\"", "\"notified\"", StringComparison.Ordinal), supersedes: ask.Id);
        };
        int before = f.Estate.Load().Records.Count;

        OperatorActResponse refused = f.Api.OperatorAct(new(f.Estate.OperatorId, choices), TestContext.Current.CancellationToken);

        Assert.True(changed);
        Assert.False(refused.Ok);
        Assert.Empty(refused.Written);
        Assert.Equal(before + 1, f.Estate.Load().Records.Count);
    }

    [Fact]
    public void AnAgentCannotPerformTheActAndOnlyARequestIsDismissed()
    {
        using var f = new OperatorCloseFixture();
        f.Add("STEP-1");
        OperatorActItem item = Assert.Single(f.Api.OperatorActItems(f.Estate.OperatorId).Items);

        OperatorActResponse agent = f.Api.OperatorAct(new(f.Estate.BuilderId, [item.Choose()]), TestContext.Current.CancellationToken);
        OperatorActResponse dismissal = f.Api.OperatorAct(new(f.Estate.OperatorId, [item.Choose("dismiss", "Not this one.")]), TestContext.Current.CancellationToken);
        OperatorActResponse reasonless = f.Api.OperatorAct(new(f.Estate.OperatorId, [item.Choose("dismiss")]), TestContext.Current.CancellationToken);

        Assert.Equal("denied", agent.Problem?.Code);
        Assert.Contains("only a request is dismissed", dismissal.Problem!.Message, StringComparison.Ordinal);
        Assert.Equal("refused", reasonless.Problem?.Code);
        Assert.Empty(f.Estate.Load().OfType("acceptance"));
    }

    [Fact]
    public void WithPresenceTheAnnouncedListNamesEachRecordSignedAndNothingElse()
    {
        using var f = new OperatorCloseFixture();
        f.Add("STEP-1");
        OperatorAnswerTests.Ask(f, "Ship it?", "Ship it now.");
        RecordEnvelope waiting = OperatorAnswerTests.Ask(f, "Wait on it?", "Wait.");
        Request(f, "action");
        (List<PresenceHelperStandIn> helpers, RecordingCustody custody) = Presence(f);
        OperatorActChoice[] choices = [.. f.Api.OperatorActItems(f.Estate.OperatorId).Items.Select(i => i.Id == "answer:" + waiting.Id ? i.Choose("wait") : i.Choose())];

        OperatorActResponse acted = f.Api.OperatorAct(new(f.Estate.OperatorId, choices, All: true), TestContext.Current.CancellationToken);

        Assert.True(acted.Ok, acted.Problem?.Message);
        PresenceHelperStandIn helper = Assert.Single(helpers);
        Assert.Empty(custody.Reasons);
        PresenceSessionRules terms = PresenceSessionRules.ReadTerms(Assert.Single(helper.Terms));
        // From decision 01M8001M0T9XRGF7SKHW3B45KF the act's list opens under its own name in the vocabulary.
        Assert.Equal("operator act", terms.Action);
        EstateModel model = f.Estate.Load();
        // The announced list names exactly the records signed and stored, by exact hash; the item left waiting is not among them.
        Assert.Equal(acted.Written.Select(s => model.ById[s.Record.Id].ComputedHash).Order(StringComparer.Ordinal), terms.Entries.Select(e => e.Hash!).Order(StringComparer.Ordinal));
        Assert.Equal(acted.Written.Select(s => s.Record.Hash).Order(StringComparer.Ordinal), helper.SignedHashes.Order(StringComparer.Ordinal));
        Assert.Equal(["acceptance", "decision", "operator-request-close"], terms.Entries.Select(e => e.Type));
        Assert.DoesNotContain(model.Current("decision"), d => OperatorAnswers.Of(d)?.Ask == waiting.Id);
    }

    [Fact]
    public void OneActSignsTheExactAuditAnswerAndPublicationClose()
    {
        string uncheckedCommit = ChangesFlowTests.Head;
        var provider = new TargetAuditTests.AuditProvider
        {
            TargetHistory = (baseline, _) => new(uncheckedCommit, [new(uncheckedCommit, false, baseline)]) { CommitHistoryRead = true },
        };
        using var f = new ChangesFlowTests.Fixture(provider: provider);
        string by = f.Estate.OperatorId;
        string signer = f.Estate.AdmitFileSigner().DeviceId;
        ChangeResponse audited = f.Service.ChangesAudit(new(f.Product, by) { From = ChangesFlowTests.Basis });
        Assert.True(audited.Ok, audited.Message);
        RecordEnvelope ask = f.Estate.Load().ById[Assert.IsType<RecordWritten>(audited.Ask).Id];
        Assert.Equal(new RecordReference("operation", audited.Observation!.Id, audited.Observation.Hash), ask.Subject);
        RecordEnvelope work = Records.Tests.OperatorRequestTests.Work(f.Estate);
        JsonObject body = Records.Tests.OperatorRequestTests.Body(f.Estate);
        body["kind"] = "publication";
        RecordEnvelope publication = f.Estate.Add("operator-request", f.Estate.BuilderId, body.ToJsonString(), work.Reference);
        const string link = "https://example.test/observed?edition=final";

        var custody = new RecordingCustody(VericairnHome.Path());
        var helpers = new List<PresenceHelperStandIn>();
        f.Service.KeyStores = [custody];
        f.Service.PresenceRequired = device => device == signer;
        f.Service.HostsEmbedded = true;
        f.Service.PresenceHost = StandInSessions.Host(helpers);

        OperatorActListResponse listed = f.Service.OperatorActItems(by);
        Assert.True(listed.Ok, listed.Problem?.Message);
        Assert.Equal(["answer:" + ask.Id, "request:" + publication.Id], listed.Items.Select(item => item.Id));
        OperatorActItem answer = listed.Items[0], close = listed.Items[1];
        Assert.Equal(new(ask.Id, ask.ComputedHash), answer.Subject);
        Assert.Equal(new(publication.Id, publication.ComputedHash), close.Subject);
        Assert.Equal(OperatorAnswers.RecommendationHash(ask), answer.RecommendationHash);
        JsonElement items = JsonSerializer.SerializeToElement(listed, ProtocolJson.Options).GetProperty("items");
        Assert.Contains(uncheckedCommit, Assert.Single(items[0].GetProperty("subjectEvidence").EnumerateArray()).GetString(), StringComparison.Ordinal);
        Assert.False(items[0].TryGetProperty("publicationDestination", out _));
        Assert.Equal(EstateModel.BodyString(publication, "destination"), items[1].GetProperty("publicationDestination").GetString());
        Assert.False(items[1].TryGetProperty("subjectEvidence", out _));

        CancellationToken cancellation = TestContext.Current.CancellationToken;
        OperatorActResponse missing = f.Service.OperatorAct(new(by, [answer.Choose(), close.Choose()], All: true), cancellation);
        Assert.Equal("refused", missing.Problem?.Code);
        Assert.Contains("needs its observed link", missing.Problem!.Message, StringComparison.Ordinal);
        OperatorActResponse misplaced = f.Service.OperatorAct(new(by, [answer.Choose() with { Link = link }, close.Choose() with { Link = link }], All: true), cancellation);
        Assert.Equal("refused", misplaced.Problem?.Code);
        Assert.Contains("does not take an observed link", misplaced.Problem!.Message, StringComparison.Ordinal);
        Assert.Empty(missing.Written);
        Assert.Empty(misplaced.Written);
        Assert.Empty(helpers);

        OperatorActResponse acted = f.Service.OperatorAct(new(by, [answer.Choose(), close.Choose() with { Link = link }], All: true), cancellation);

        Assert.True(acted.Ok, acted.Problem?.Message);
        Assert.Equal(listed.Items.Select(item => (item.Id, "sign")), acted.Written.Select(receipt => (receipt.Item, receipt.Choice)));
        PresenceHelperStandIn helper = Assert.Single(helpers);
        PresenceSessionRules terms = PresenceSessionRules.ReadTerms(Assert.Single(helper.Terms));
        Assert.Equal(["decision", "operator-request-close"], terms.Entries.Select(entry => entry.Type));
        Assert.Equal(acted.Written.Select(receipt => receipt.Record.Hash), terms.Entries.Select(entry => entry.Hash));
        Assert.Equal(acted.Written.Select(receipt => receipt.Record.Hash), helper.SignedHashes);
        EstateModel model = f.Estate.Load();
        Assert.False(model.Findings.HasErrors, string.Join("\n", model.Findings.Select(finding => finding.Message)));
        RecordEnvelope decision = model.ById[acted.Written[0].Record.Id];
        RecordEnvelope closed = model.ById[acted.Written[1].Record.Id];
        Assert.Equal(new OperatorAnswers.Act(acted.Act!, ask.Id, ask.ComputedHash, answer.RecommendationHash!, 1), OperatorAnswers.Of(decision));
        AssertCanonicalRecord(decision, JsonSerializer.SerializeToElement(OperatorAnswers.DecisionBody(ask, by, acted.Act!, decision.At, 1, "low")), subject: null);
        AssertCanonicalRecord(closed, JsonSerializer.SerializeToElement(new { outcome = "done", link }), publication.Reference);

        void AssertCanonicalRecord(RecordEnvelope record, JsonElement expectedBody, RecordReference? subject)
        {
            byte[] expected = RecordAuthor.Create(new(record.Type, by, expectedBody, subject, At: record.AtTime, Id: record.Id, Format: record.Format)).Bytes;
            byte[] stored = File.ReadAllBytes(Path.Combine(f.Estate.Root, record.ExpectedPath));
            Assert.Equal(RecordAuthor.ContentBytes(expected), RecordAuthor.ContentBytes(stored));
            Assert.Equal(signer, Assert.Single(record.Signatures).Device);
        }
    }

    [Fact]
    public void OneActClosesFiftyPublicationsWithTheirObservedLinksInFourExactLists()
    {
        using var f = new OperatorCloseFixture(verifiedPresence: true);
        Dictionary<string, (RecordEnvelope Request, string Link)> requests = Enumerable.Range(1, 50)
            .Select(i => (Request: Request(f, "publication"), Link: $"https://example.test/observed/{i}?part=final"))
            .ToDictionary(pair => "request:" + pair.Request.Id, StringComparer.Ordinal);
        (List<PresenceHelperStandIn> helpers, RecordingCustody custody) = Presence(f);
        long start = f.Api.PresencePrompts(new()).Cursor;

        OperatorActListResponse listed = f.Api.OperatorActItems(f.Estate.OperatorId);
        Assert.True(listed.Ok, listed.Problem?.Message);
        Assert.Equal(requests.Keys.Order(StringComparer.Ordinal), listed.Items.Select(item => item.Id).Order(StringComparer.Ordinal));
        Assert.All(listed.Items, item =>
        {
            RecordEnvelope request = requests[item.Id].Request;
            Assert.Equal(new OperatorClosePin(request.Id, request.ComputedHash), item.Subject);
            Assert.Contains("observed link", item.Records, StringComparison.Ordinal);
        });
        OperatorActChoice[] choices = [.. listed.Items.Select(item => PublicationChoice(item.Choose(), requests[item.Id].Link))];

        OperatorActResponse acted = f.Api.OperatorAct(new(f.Estate.OperatorId, choices, All: true), TestContext.Current.CancellationToken);

        Assert.True(acted.Ok, acted.Problem?.Message);
        Assert.NotNull(acted.Act);
        Assert.Equal(50, acted.Written.Count);
        Assert.Equal([16, 16, 16, 2], helpers.Select(helper => PresenceSessionRules.ReadTerms(Assert.Single(helper.Terms)).ExactCount));
        Assert.Empty(custody.Reasons);
        IReadOnlyList<PresenceNotice> notices = f.Api.PresencePrompts(new(start)).Notices;
        PresenceNotice[] listsAndChecks = [.. notices.Where(notice => notice.Kind is "announced" or "renewed" or "session")];
        Assert.Equal(8, listsAndChecks.Length);
        for (int i = 0; i < helpers.Count; i++)
        {
            PresenceNotice announced = listsAndChecks[2 * i], check = listsAndChecks[2 * i + 1];
            Assert.Equal((i == 0 ? "announced" : "renewed", "session"), (announced.Kind, check.Kind));
            Assert.Equal(announced.Session!.Id, check.Session!.Id);
            PresenceSessionRules terms = PresenceSessionRules.ReadTerms(Assert.Single(helpers[i].Terms));
            Assert.Equal(terms.Session, announced.Session.Id);
            Assert.Equal(terms.Entries.Select(entry => entry.Hash), acted.Written.Skip(i * 16).Take(16).Select(receipt => receipt.Record.Hash));
            Assert.Equal(terms.Entries.Select(entry => entry.Hash), helpers[i].SignedHashes);
        }
        Assert.Equal("Signed 50 of 50 with 4 presence checks.", notices[^1].Text);
        EstateModel model = f.Estate.Load();
        Assert.All(acted.Written, receipt =>
        {
            (RecordEnvelope request, string link) = requests[receipt.Item];
            RecordEnvelope close = model.ById[receipt.Record.Id];
            Assert.Equal(request.Reference, close.Subject);
            Assert.Equal(("done", link), (EstateModel.BodyString(close, "outcome"), EstateModel.BodyString(close, "link")));
            Assert.Equal(f.Device, Assert.Single(close.Signatures).Device);
        });
        Assert.Empty(f.Api.OperatorActItems(f.Estate.OperatorId).Items);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void ASelectedPublicationWithoutAnObservedLinkRefusesTheWholeAct(string? link)
    {
        using var f = new OperatorCloseFixture();
        RecordEnvelope action = Request(f, "action");
        RecordEnvelope publication = Request(f, "publication");
        (List<PresenceHelperStandIn> helpers, RecordingCustody custody) = Presence(f);
        OperatorActChoice[] choices = [RequestChoice(action), PublicationChoice(RequestChoice(publication), link)];

        OperatorActResponse refused = f.Api.OperatorAct(new(f.Estate.OperatorId, choices, All: true), TestContext.Current.CancellationToken);

        Assert.Equal("refused", refused.Problem?.Code);
        Assert.Contains("observed link", refused.Problem!.Message, StringComparison.Ordinal);
        Assert.Contains(publication.Id, refused.Problem.Message, StringComparison.Ordinal);
        Assert.Empty(refused.Written);
        Assert.Empty(f.Estate.Load().OfType("operator-request-close"));
        Assert.Empty(helpers);
        Assert.Empty(custody.Reasons);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChangedPublicationRefusesTheWholeAct(bool whileSigning)
    {
        using var f = new OperatorCloseFixture();
        RecordEnvelope first = Request(f, "publication"), second = Request(f, "publication");
        OperatorActChoice[] choices = [.. f.Api.OperatorActItems(f.Estate.OperatorId).Items
            .Select(item => PublicationChoice(item.Choose(), $"https://example.test/observed/{item.Subject.Id}"))];
        Assert.Equal(2, choices.Length);
        bool changed = false;
        void Revise()
        {
            if (changed) return;
            changed = true;
            JsonObject body = JsonNode.Parse(second.Body.GetRawText())!.AsObject();
            body["destination"] = "A changed destination.";
            f.Estate.Add("operator-request", second.By, body.ToJsonString(), second.Subject, second.Id);
        }
        if (whileSigning) f.Api.BeforeSigningRecord = Revise;
        else Revise();

        OperatorActResponse refused = f.Api.OperatorAct(new(f.Estate.OperatorId, choices), TestContext.Current.CancellationToken);

        Assert.True(changed);
        Assert.Equal(whileSigning ? "rejected" : "conflict", refused.Problem?.Code);
        if (whileSigning)
            Assert.Contains(refused.Problem!.Findings, finding => finding.Code == "operator-request.target");
        Assert.Empty(refused.Written);
        Assert.Empty(f.Estate.Load().OfType("operator-request-close"));
        Assert.Contains(f.Api.OperatorActItems(f.Estate.OperatorId).Items, item => item.Subject.Id == first.Id);
    }

    [Fact]
    public void RenderedPublicationClosesKeepTheirIndividualPresenceChecks()
    {
        using var f = new OperatorCloseFixture(verifiedPresence: true);
        Request(f, "publication");
        Request(f, "publication");
        (List<PresenceHelperStandIn> helpers, RecordingCustody custody) = Presence(f);
        int approvals = 0;
        f.Api.RenderedCutReview = (device, rendering) =>
        {
            Assert.Equal(f.Device, device);
            Assert.Contains("https://example.test/observed", rendering, StringComparison.Ordinal);
            approvals++;
            return true;
        };
        OperatorActChoice[] choices = [.. f.Api.OperatorActItems(f.Estate.OperatorId).Items
            .Select(item => PublicationChoice(item.Choose(), "https://example.test/observed"))];

        OperatorActResponse acted = f.Api.OperatorAct(new(f.Estate.OperatorId, choices, All: true), TestContext.Current.CancellationToken);

        Assert.True(acted.Ok, acted.Problem?.Message);
        Assert.Equal(2, acted.Written.Count);
        Assert.Equal(2, approvals);
        Assert.Empty(helpers);
        Assert.Equal(2, custody.Reasons.Count);
        Assert.All(f.Estate.Load().OfType("operator-request-close"), close => Assert.NotNull(EstateModel.BodyString(close, "renderedHash")));
    }

    private static OperatorActChoice RequestChoice(RecordEnvelope request) =>
        new("request:" + request.Id, "sign", new(request.Id, request.ComputedHash), []);

    // Supply the observed link through the public wire contract, including against the pinned baseline.
    private static OperatorActChoice PublicationChoice(OperatorActChoice choice, string? link)
    {
        JsonObject body = JsonSerializer.SerializeToNode(choice, ProtocolJson.Options)!.AsObject();
        body["link"] = link;
        return body.Deserialize<OperatorActChoice>(ProtocolJson.Options)!;
    }

    [Fact]
    public void AnActOfMoreThanSixteenItemsAnnouncesAListForEachSixteenEachBeforeItsOwnCheck()
    {
        using var f = new OperatorCloseFixture();
        for (int i = 1; i <= 10; i++) f.Add($"STEP-{i:00}");
        for (int i = 1; i <= 8; i++) OperatorAnswerTests.Ask(f, $"Question {i}?", $"Take {i}.");
        (List<PresenceHelperStandIn> helpers, RecordingCustody custody) = Presence(f);

        OperatorActResponse acted = f.Api.OperatorAct(new(f.Estate.OperatorId, [.. f.Api.OperatorActItems(f.Estate.OperatorId).Items.Select(i => i.Choose())], All: true),
            TestContext.Current.CancellationToken);

        Assert.True(acted.Ok, acted.Problem?.Message);
        Assert.Equal(18, acted.Written.Count);
        Assert.Equal(2, helpers.Count);
        Assert.Equal(16, PresenceSessionRules.ReadTerms(helpers[0].Terms[0]).ExactCount);
        Assert.Equal(2, PresenceSessionRules.ReadTerms(helpers[1].Terms[0]).ExactCount);
        Assert.Empty(custody.Reasons);
        Assert.Equal(18, helpers.Sum(h => h.SignedHashes.Count));
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("blocked")]
    [InlineData("findings")]
    [InlineData("unreviewed")]
    public void AMilestoneResultOrReleaseCandidateWithoutOnlyPassingReviewsIsNeitherListedNorSigned(string state)
    {
        using var f = new OperatorCloseFixture();
        RecordEnvelope result = MilestoneResult(f, state);
        RecordEnvelope candidate = Candidate(f, state);
        Assert.False(f.Estate.Load().Findings.HasErrors, string.Join("\n", f.Estate.Load().Findings.Where(x => x.Severity == Records.Model.Severity.Error).Select(x => x.Message)));
        // Both wait in operator list for the operator's own acceptance command.
        JsonArray queue = Records.Estate.OperatorActions.Derive(f.Estate.Load())["items"]!.AsArray();
        Assert.Contains(queue, i => i!["kind"]!.GetValue<string>() == "release-acceptance");

        OperatorActListResponse listed = f.Api.OperatorActItems(f.Estate.OperatorId);

        Assert.True(listed.Ok, listed.Problem?.Message);
        Assert.Empty(listed.Items);
        // A choice crafted for either refuses the whole act, and nothing is accepted.
        foreach ((string item, RecordEnvelope subject) in new[] { ("milestone-result-acceptance:" + result.Id, result), ("release-acceptance:" + candidate.Id, candidate) })
        {
            OperatorActResponse refused = f.Api.OperatorAct(new(f.Estate.OperatorId, [new OperatorActChoice(item, "sign", new(subject.Id, subject.ComputedHash), [])]),
                TestContext.Current.CancellationToken);
            Assert.Equal("conflict", refused.Problem?.Code);
        }

        Assert.Empty(f.Estate.Load().OfType("acceptance"));
    }

    [Fact]
    public void AReleaseCandidateWhoseReviewsAllPassIsListedWithThemAndSignsOnThatBasis()
    {
        using var f = new OperatorCloseFixture();
        RecordEnvelope candidate = Candidate(f, "pass");
        RecordEnvelope review = f.Estate.Load().About(candidate.Id, "review").Single();

        OperatorActItem item = Assert.Single(f.Api.OperatorActItems(f.Estate.OperatorId).Items);

        Assert.Equal(("release-acceptance:" + candidate.Id, "release", candidate.ComputedHash), (item.Id, item.SubjectType, item.Subject.Hash));
        Assert.True(item.IsAcceptance);
        Assert.Equal([review.Id], item.Basis.Select(b => b.Id));
        Assert.Equal(("pass", candidate.ComputedHash), (Assert.Single(item.Reviews!).Outcome, item.Reviews![0].SubjectHash));
        Assert.Contains("on the basis of 1 passing review; it publishes nothing", item.Records, StringComparison.Ordinal);
        OperatorActResponse acted = f.Api.OperatorAct(new(f.Estate.OperatorId, [item.Choose()]), TestContext.Current.CancellationToken);
        Assert.True(acted.Ok, acted.Problem?.Message);
        RecordEnvelope acceptance = f.Estate.Load().ById[Assert.Single(acted.Written).Record.Id];
        Assert.Equal(candidate.Reference, acceptance.Subject);
        Assert.Equal([review.Id], acceptance.Body.GetProperty("basis").EnumerateArray().Select(b => b.GetString()));
        Assert.Equal(0, f.Api.Validate().Errors);
    }

    [Fact]
    public void AReviewArrivingAfterTheListingRefusesAnActOnTheBasisShown()
    {
        using var f = new OperatorCloseFixture();
        RecordEnvelope candidate = Candidate(f, "pass");
        OperatorActItem item = Assert.Single(f.Api.OperatorActItems(f.Estate.OperatorId).Items);
        f.Estate.Add("review", f.Estate.BuilderId, JsonSerializer.Serialize(new { independence = "independent-agent", outcome = "fail", summary = "A later look failed it.", findings = Array.Empty<string>() }), candidate.Reference);

        OperatorActResponse refused = f.Api.OperatorAct(new(f.Estate.OperatorId, [item.Choose()]), TestContext.Current.CancellationToken);

        Assert.Equal("conflict", refused.Problem?.Code);
        Assert.Empty(f.Estate.Load().OfType("acceptance"));
        Assert.Empty(f.Api.OperatorActItems(f.Estate.OperatorId).Items);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AResultWithAFailedCurrentReviewBesideAPassingOneIsNeitherListedNorSigned(bool selfPass)
    {
        // The Reviewer's re-check probe: one current passing review and one current failed review of the same exact result; and a passing
        // self-review beside a failed independent review. Neither the act nor operator close offers or signs the step.
        using var f = new OperatorCloseFixture();
        var step = selfPass ? f.Add("STEP-1", reviewOutcome: "fail") : f.Add("STEP-1");
        RecordEnvelope other = selfPass ? f.Review(step.Result, self: true) : f.Review(step.Result, "fail");
        RecordEnvelope passing = selfPass ? other : step.Review;

        Assert.Empty(f.Api.OperatorActItems(f.Estate.OperatorId).Items);
        OperatorActResponse refused = f.Api.OperatorAct(new(f.Estate.OperatorId,
            [new OperatorActChoice("close:STEP-1", "sign", new(step.Result.Id, step.Result.ComputedHash), [new(passing.Id, passing.ComputedHash)])]), TestContext.Current.CancellationToken);
        Assert.Equal("conflict", refused.Problem?.Code);
        Assert.Empty(f.Api.OperatorCloseCandidates().Items);
        Assert.Empty(f.Estate.Load().OfType("acceptance"));
    }

    [Fact]
    public void ACloseItemShowsEveryCurrentReviewOfItsResult()
    {
        using var f = new OperatorCloseFixture();
        var step = f.Add("STEP-1");
        RecordEnvelope self = f.Review(step.Result, self: true);

        OperatorActItem item = Assert.Single(f.Api.OperatorActItems(f.Estate.OperatorId).Items);

        Assert.Equal(new[] { step.Review.Id, self.Id }.Order(StringComparer.Ordinal), item.Reviews!.Select(r => r.Id).Order(StringComparer.Ordinal));
        Assert.Equal(["operator", "self"], item.Reviews!.Select(r => r.Independence).Order(StringComparer.Ordinal));
        Assert.Contains("on the basis of 2 passing reviews", item.Records, StringComparison.Ordinal);
    }

    // A milestone's result in the state named: its only review failed or found problems, the result blocked with a failed review, or none.
    private static RecordEnvelope MilestoneResult(OperatorCloseFixture f, string state)
    {
        if (state == "unreviewed")
        {
            RecordEnvelope order = f.Estate.Add("work-order", f.Estate.OperatorId, JsonSerializer.Serialize(new
            {
                key = "MS-1", kind = "milestone", title = "Finish MS-1", intent = "Produce the milestone.", scope = RequestScope,
                exitQuestion = "Is MS-1 complete?", inputs = Array.Empty<string>(), deliverables = RequestDeliverables,
            }));
            RecordEnvelope assignment = f.Estate.Add("assignment", f.Estate.OperatorId, JsonSerializer.Serialize(new
            {
                contributor = f.Estate.BuilderId,
                brief = new
                {
                    outcome = "Finish the milestone.", sources = Array.Empty<string>(), permittedChanges = RequestScope, prohibitedEffects = Array.Empty<string>(),
                    workspace = RequestScope, limits = Array.Empty<string>(), expectedOutputs = RequestDeliverables, reviewCriteria = RequestScope, recovery = "Read the result.",
                },
            }), order.Reference);
            return f.Result(f.Attempt(assignment));
        }

        return f.Add("MS-1", kind: "milestone", outcome: state == "blocked" ? "blocked" : "completed", reviewOutcome: state == "findings" ? "findings" : "fail").Result;
    }

    // A release candidate of a product, reviewed by an agent with the outcome named, or not reviewed.
    private static RecordEnvelope Candidate(OperatorCloseFixture f, string state)
    {
        RecordEnvelope product = f.Estate.Add("product", f.Estate.OperatorId, """{"name":"Example","slug":"example","summary":"A product.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}]}""");
        RecordEnvelope candidate = f.Estate.Add("release", f.Estate.OperatorId, $$"""{"version":"1.0.0","status":"candidate","repository":"Example/example","commit":"{{new string('1', 40)}}","artifacts":[{"name":"example.zip","hash":"sha256:{{new string('1', 64)}}","bytes":10,"platform":"linux-x64"}],"recordFormat":{"reads":[1,2,3],"writes":3},"evidence":[],"qualified":[],"signing":"unsigned developer build","limitations":[]}""", product.Reference);
        if (state is not ("unreviewed" or "blocked"))
            f.Estate.Add("review", f.Estate.BuilderId, JsonSerializer.Serialize(new { independence = "independent-agent", outcome = state == "failed" ? "fail" : state, summary = "Inspected the exact candidate.", findings = Array.Empty<string>() }), candidate.Reference);
        if (state == "blocked")
            f.Estate.Add("review", f.Estate.BuilderId, JsonSerializer.Serialize(new { independence = "independent-agent", outcome = "fail", summary = "The candidate is blocked.", findings = Array.Empty<string>() }), candidate.Reference);
        return candidate;
    }

    private static (List<PresenceHelperStandIn> Helpers, RecordingCustody Custody) Presence(OperatorCloseFixture f)
    {
        var custody = new RecordingCustody(VericairnHome.Path());
        var helpers = new List<PresenceHelperStandIn>();
        f.Api.KeyStores = [custody];
        f.Api.PresenceRequired = device => device == f.Device;
        f.Api.HostsEmbedded = true;
        f.Api.PresenceHost = StandInSessions.Host(helpers);
        return (helpers, custody);
    }

    /// <summary>An open request put to the operator about a fresh work order.</summary>
    public static RecordEnvelope Request(OperatorCloseFixture f, string kind)
    {
        RecordEnvelope order = f.Estate.Add("work-order", f.Estate.OperatorId, JsonSerializer.Serialize(new
        {
            key = "REQ-" + Records.Identity.Ulid.NewUlid().Value[^6..], kind = "ordinary", title = "Requested work", intent = "Serve a request.", scope = RequestScope,
            exitQuestion = "Done?", inputs = Array.Empty<string>(), deliverables = RequestDeliverables,
        }));
        JsonObject body = Records.Tests.OperatorRequestTests.Body(f.Estate);
        body["kind"] = kind;
        return f.Estate.Add("operator-request", f.Estate.BuilderId, body.ToJsonString(), order.Reference);
    }
}
