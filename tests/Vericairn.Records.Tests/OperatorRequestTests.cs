// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Tests;

public sealed class OperatorRequestTests
{
    public static JsonObject Body(TestEstate estate, int number = 1) => new()
    {
        ["to"] = estate.OperatorId, ["askedBy"] = estate.BuilderId, ["action"] = "Perform action " + number,
        ["why"] = "Finish the requested work.", ["recommendation"] = "Recommended action " + number,
        ["consequence"] = "The work waits.", ["kind"] = "action", ["destination"] = "The work's destination",
        ["content"] = new JsonArray(new JsonObject { ["kind"] = "text", ["text"] = "Exact draft.", ["hash"] = ContentHash.Sha256(Encoding.UTF8.GetBytes("Exact draft.")) }),
    };

    public static RecordEnvelope Work(TestEstate estate) => estate.Add("work-order", estate.OperatorId,
        """{"key":"REQUEST-1","kind":"ordinary","title":"Operator actions","intent":"Finish the work.","scope":["operator action"],"exitQuestion":"Done?","inputs":[],"deliverables":["result"]}""");

    public static JsonObject Words(TestEstate estate) => new()
    {
        ["by"] = estate.OperatorId, ["statement"] = "I have done it.", ["source"] = "Operator conversation, message 4",
        ["at"] = RecordParser.FormatTimestamp(estate.Clock),
    };

    public static JsonObject Observation(TestEstate estate) => new()
    {
        ["kind"] = "operator-request", ["asOf"] = RecordParser.FormatTimestamp(estate.Clock), ["summary"] = "The requested effect is present.",
        ["facts"] = new JsonObject { ["outcome"] = "done", ["destination"] = "The work's destination", ["location"] = "https://example.test/announcement", ["evidenceHash"] = ContentHash.Sha256(Encoding.UTF8.GetBytes("Observed effect.")) },
        ["limitations"] = new JsonArray(),
    };

    // Additive coverage of every format-3 request field, leaving the existing signed policy golden bytes intact.
    public static PolicyFixture RecordedFixture()
    {
        var f = new PolicyFixture();
        RecordEnvelope work = Work(f.Estate);
        RecordEnvelope ask = f.Add("ask", new JsonObject
        {
            ["to"] = f.Estate.OperatorId, ["question"] = "Perform the action?", ["recommendation"] = "Perform it.", ["consequence"] = "Work waits.", ["state"] = "open",
        }, builder: true, subject: work.Reference);
        JsonObject body = Body(f.Estate);
        body["sourceAsk"] = ask.Id;
        body["sourceAskHash"] = ask.ComputedHash;
        body["content"]!.AsArray().Add(new JsonObject { ["kind"] = "file", ["name"] = "announcement.md", ["hash"] = ContentHash.Sha256(Encoding.UTF8.GetBytes("File bytes.")) });
        RecordEnvelope request = f.Add("operator-request", body, builder: true, subject: work.Reference);
        f.Add("operator-request-close", new JsonObject
        {
            ["outcome"] = "done", ["reason"] = "The operator reported completion.", ["link"] = "https://example.test/announcement",
            ["evidence"] = new JsonArray(new JsonObject { ["summary"] = "Observed announcement", ["hash"] = ContentHash.Sha256(Encoding.UTF8.GetBytes("Observed effect.")), ["location"] = "https://example.test/announcement" }),
            ["operatorWords"] = Words(f.Estate),
        }, builder: true, subject: request.Reference);
        RecordEnvelope observed = f.Add("operator-request", Body(f.Estate, 2), builder: true, subject: work.Reference);
        f.Add("observation", Observation(f.Estate), builder: true, subject: observed.Reference);
        // From 0.9.4 (OPS-22) a request may be marked optional: a possible todo that holds nothing.
        JsonObject optional = Body(f.Estate, 3);
        optional["optional"] = true;
        f.Add("operator-request", optional, builder: true, subject: work.Reference);
        return f;
    }

    // A counterexample beyond review 4's: a close excluded because its witnessed bytes were altered. The diagnostic comes from history
    // judgment, not from the close's own validation, and still names the close it is about.
    [Fact]
    public void AnAlteredWitnessedCloseNeitherCountsNorBlocksAPersonsClose()
    {
        using var f = new HistoryFixture();
        f.Require();
        f.Adopt();
        RecordEnvelope order = f.Estate.Add("work-order", f.Estate.OperatorId, HistoryFixture.Order("REQ-9"), signer: f.OperatorSigner);
        RecordEnvelope request = f.Estate.Add("operator-request", f.Estate.BuilderId, Body(f.Estate).ToJsonString(), order.Reference, signer: f.BuilderSigner);
        RecordEnvelope close = f.Estate.Add("operator-request-close", f.Estate.OperatorId, """{"outcome":"dismissed","reason":"Not needed."}""",
            request.Reference, signer: f.OperatorSigner);
        f.Checkpoint();
        EstateModel witnessed = f.Estate.LoadWithVerifiedCuts();
        Assert.False(witnessed.Findings.HasErrors, string.Join('\n', witnessed.Findings));
        Assert.Equal(close.Reference, Assert.Single(OperatorRequests.Closures(witnessed, request)).Reference);

        // The same close, rewritten with another reason and signed again, is present with bytes its checkpoint never witnessed.
        File.Delete(f.PathOf(close));
        RecordAuthor.Write(f.Root, RecordAuthor.Create(new RecordDraft("operator-request-close", close.By,
            PolicyFixture.Element(new JsonObject { ["outcome"] = "dismissed", ["reason"] = "Rewritten after witness." }), request.Reference, null,
            close.AtTime, close.Id, 3), [f.OperatorSigner]));
        EstateModel model = f.Estate.LoadWithVerifiedCuts();
        Assert.False(model.Counts(model.ById[close.Id]));
        Finding altered = Assert.Single(model.Findings, x => x.Code == "history.altered" && x.Location == close.ExpectedPath);
        Assert.Empty(OperatorRequests.Closures(model, request));
        Assert.Equal(request.Reference, Assert.Single(OperatorRequests.Open(model)).Reference);
        Assert.Contains(altered, model.ExcludedClosureFindings);
        Assert.False(model.HasCloseBlockingErrors, string.Join('\n', model.Findings.Where(x => !model.ExcludedClosureFindings.Contains(x))));
        Assert.True(model.Findings.HasErrors);
    }

    [Fact]
    public void CompleteSignedRequestsAndTheirCompanionsStayInFormatThree()
    {
        using PolicyFixture f = RecordedFixture();
        EstateModel portable = f.Estate.Load();
        Assert.Equal(2, OperatorRequests.Open(portable).Count);
        Assert.Equal(2, portable.Findings.Count(finding => finding.Code == "operator-request.cut-unavailable"));

        EstateModel model = f.Estate.LoadWithVerifiedCuts();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        Assert.Empty(OperatorRequests.Open(model));
        Assert.Equal("open", Asks.State(model, Assert.Single(model.Current("ask"))).State);
        Assert.Empty(Asks.Deliveries(model));
        Assert.All(model.OfType("operator-request-close"), r => Assert.True(SignatureChecks.IsAuthentic(model, r)));
        Assert.Contains("operator-request", RecordCompanions.Types);
        Assert.Contains("operator-request-close", RecordCompanions.Types);
        Assert.All(model.OfType("operator-request"), r => Assert.Equal(3, r.Format));
    }

    [Fact]
    public void EveryRequestIsListedInOriginalOrderWithThreeDeliveredAndTheRecommendationFirst()
    {
        using var f = new PolicyFixture();
        RecordEnvelope work = Work(f.Estate);
        List<RecordEnvelope> requests = Enumerable.Range(1, 5).Select(i => f.Add("operator-request", Body(f.Estate, i), builder: true, subject: work.Reference)).ToList();
        JsonObject revision = Body(f.Estate);
        revision["why"] = "The draft was clarified.";
        RecordEnvelope revised = f.Add("operator-request", revision, builder: true, subject: work.Reference, supersedes: requests[0].Id);
        EstateModel model = f.Estate.Load();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        JsonObject queue = OperatorRequests.Derive(model);
        Assert.Equal(3, queue["delivered"]!.AsArray().Count);
        Assert.Equal(2, queue["queued"]!.AsArray().Count);
        Assert.Equal(revised.Id, queue["delivered"]![0]!["revision"]!.GetValue<string>());
        string text = OperatorRequests.RenderText(model);
        Assert.True(text.IndexOf("Recommendation:", StringComparison.Ordinal) < text.IndexOf("Action:", StringComparison.Ordinal));
        Assert.DoesNotContain("Recommended action 4", text, StringComparison.Ordinal);
        Assert.All(requests.Skip(1), r => Assert.Contains(r.Id, text, StringComparison.Ordinal));
        JsonObject actions = OperatorActions.Derive(model);
        Assert.Equal(5, actions["items"]!.AsArray().Count);
        Assert.DoesNotContain("Recommended action 4", OperatorActions.RenderText(actions), StringComparison.Ordinal);
        f.Add("operator-request-close", new JsonObject { ["outcome"] = "dismissed", ["reason"] = "No longer needed." }, subject: revised.Reference);
        model = f.Estate.LoadWithVerifiedCuts();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        Assert.Contains("Recommended action 4", OperatorRequests.RenderText(model), StringComparison.Ordinal);
        Assert.Equal(4, OperatorRequests.Open(model).Count);
        Assert.Equal(requests[0].Body.GetRawText(), model.ById[requests[0].Id].Body.GetRawText());
    }

    [Theory]
    [InlineData("content", "operator-request.content")]
    [InlineData("to", "operator-request.to")]
    [InlineData("askedBy", "operator-request.requester")]
    [InlineData("unknown", "body.unknown-key")]
    public void InvalidDraftsAreRefused(string change, string code)
    {
        using var f = new PolicyFixture();
        JsonObject body = Body(f.Estate);
        if (change == "content") body["content"]![0]!["text"] = "Changed without rehashing.";
        else if (change == "to") body["to"] = f.Estate.BuilderId;
        else if (change == "askedBy") body["askedBy"] = f.Estate.OperatorId;
        else body["unknown"] = "Unrecognized";
        f.Add("operator-request", body, builder: true, subject: Work(f.Estate).Reference);
        Assert.Contains(f.Estate.Load().Findings, finding => finding.Code == code);
    }

    [Theory]
    [InlineData("unsigned", "signature.required")]
    [InlineData("missing-words", "body.missing")]
    [InlineData("blank-words", "operator-request.words")]
    [InlineData("wrong-operator", "operator-request.words")]
    [InlineData("future-words", "operator-request.words")]
    [InlineData("dismissal-reason", "body.missing")]
    [InlineData("publication-link", "body.missing")]
    [InlineData("duplicate", "operator-request.cut-unavailable")]
    [InlineData("revision-after-close", "operator-request.closed")]
    public void InvalidClosesCannotEstablishTheRequiredOutcome(string change, string code)
    {
        using var f = new PolicyFixture();
        RecordEnvelope work = Work(f.Estate);
        JsonObject draft = Body(f.Estate);
        if (change == "publication-link") draft["kind"] = "publication";
        RecordEnvelope request = f.Add("operator-request", draft, builder: true, subject: work.Reference);
        if (change == "publication-link")
        {
            EstateModel model = f.Estate.Load();
            Assert.Contains("--link <observed-destination>", OperatorRequests.RenderText(model), StringComparison.Ordinal);
            Assert.Contains("--link <observed-destination>", OperatorActions.RenderText(OperatorActions.Derive(model)), StringComparison.Ordinal);
        }
        JsonObject close = new() { ["outcome"] = change == "dismissal-reason" ? "dismissed" : "done" };
        bool agent = change is "missing-words" or "blank-words" or "wrong-operator" or "future-words";
        if (agent && change != "missing-words")
        {
            close["operatorWords"] = Words(f.Estate);
            if (change == "blank-words") close["operatorWords"]!["statement"] = "   ";
            else close["operatorWords"]![change == "wrong-operator" ? "by" : "at"] = change == "wrong-operator" ? f.Estate.BuilderId : "2099-01-01T00:00:00Z";
        }
        f.Add("operator-request-close", close, builder: agent, subject: request.Reference, sign: change != "unsigned");
        if (change == "duplicate") f.Add("operator-request-close", close, subject: request.Reference);
        EstateModel judged;
        if (change == "revision-after-close")
        {
            // Admission must still reject a revision when its predecessor's outcome counts now.
            AuthoredRecord revision = RecordAuthor.Create(new RecordDraft("operator-request", f.Estate.BuilderId,
                PolicyFixture.Element(draft), work.Reference, request.Id, f.Estate.Clock.AddSeconds(1), Format: 3), f.BuilderSigner);
            judged = EstateLoader.Load(f.Estate.Root, [.. EstateLoader.EnumerateRecordFiles(f.Estate.Root), new RecordFile(revision.RelativePath, revision.Bytes)],
                cache: null, verifyRecordedCut: (_, _, _) => true, proposedRecords: new HashSet<RecordReference> { revision.Envelope.Reference });
        }
        else
        {
            judged = f.Estate.Load();
        }
        Assert.Contains(judged.Findings, finding => finding.Code == code);
    }

    [Theory]
    [InlineData("operator-request-close", "operator-request.author")]
    [InlineData("observation", "operator-request.observation")]
    public void ACloseOrObservationThatFailsItsRecordRulesLeavesTheRequestOpen(string type, string code)
    {
        using var fixture = new PolicyFixture();
        RecordEnvelope work = Work(fixture.Estate);
        RecordEnvelope request = fixture.Add("operator-request", Body(fixture.Estate), builder: true, subject: work.Reference);

        RecordEnvelope retained;
        if (type == "operator-request-close")
        {
            RecordEnvelope other = fixture.Add("principal", new JsonObject
            {
                ["kind"] = "human", ["name"] = "Another operator", ["roles"] = new JsonArray("operator"),
            });
            var signer = fixture.AdmitSigner(other.Id);
            retained = fixture.Estate.Add(type, other.Id, """{"outcome":"done"}""", request.Reference, signer: signer);
        }
        else
        {
            JsonObject observation = Observation(fixture.Estate);
            observation["facts"]!["destination"] = "Another destination";
            retained = fixture.Add(type, observation, subject: request.Reference);
        }

        EstateModel before = Judge();
        Assert.True(SignatureChecks.IsAuthentic(before, retained));
        Assert.Equal(request.Reference, retained.Subject);
        Assert.Contains(before.Findings, finding => finding.Severity == Severity.Error && finding.Code == code && finding.Location == retained.ExpectedPath);
        Assert.Empty(OperatorRequests.Closures(before, request));
        Assert.Equal(request.Reference, Assert.Single(OperatorRequests.Open(before)).Reference);

        var draft = new RecordDraft("operator-request-close", fixture.Estate.OperatorId,
            PolicyFixture.Element(new JsonObject { ["outcome"] = "done" }), request.Reference,
            At: fixture.Estate.Clock.AddSeconds(1), Format: 3);
        AuthoredRecord close = RecordAuthor.Create(draft, fixture.OperatorSigner);
        EstateModel proposed = Judge(close);
        Assert.False(proposed.HasCloseBlockingErrors, string.Join('\n', proposed.Findings));
        Assert.Contains(proposed.Findings, finding => finding.Code == code && finding.Location == retained.ExpectedPath);

        RecordAuthor.Write(fixture.Estate.Root, close);
        EstateModel after = Judge();
        Assert.Empty(OperatorRequests.Open(after));
        Assert.Equal(close.Envelope.Reference, Assert.Single(OperatorRequests.Closures(after, request)).Reference);
        Assert.Contains(after.Findings, finding => finding.Severity == Severity.Error && finding.Code == code && finding.Location == retained.ExpectedPath);

        AuthoredRecord second = RecordAuthor.Create(draft with { At = close.Envelope.AtTime.AddSeconds(1) }, fixture.OperatorSigner);
        Assert.Contains(Judge(second).Findings, finding => finding.Code == "operator-request.closed" && finding.Location == second.RelativePath);

        EstateModel Judge(AuthoredRecord? proposal = null)
        {
            IReadOnlyList<RecordFile> files = EstateLoader.EnumerateRecordFiles(fixture.Estate.Root);
            return EstateLoader.Load(fixture.Estate.Root,
                proposal is null ? files : [.. files, new RecordFile(proposal.RelativePath, proposal.Bytes)],
                cache: null, verifyRecordedCut: (_, _, _) => true,
                proposedRecords: proposal is null ? null : new HashSet<RecordReference> { proposal.Envelope.Reference });
        }
    }

    [Fact]
    public void OnlyTheAddressedOperatorClosesAnInstructionReviewUpgradeRequest()
    {
        using var f = new PolicyFixture();
        string commit = new('c', 40);
        RecordEnvelope repository = f.Estate.Add("resource", f.Estate.OperatorId,
            $$"""{"kind":"repository","name":"Widget","role":"Local source.","location":{"rootCommit":"{{commit}}"},"visibility":"private"}""",
            signer: f.OperatorSigner);
        RecordEnvelope migration = f.Add("migration", new JsonObject
        {
            ["fromPin"] = f.Estate.Load().Manifest!.Describe(), ["toPin"] = "release 0.9.5",
            ["fromFormat"] = 3, ["toFormat"] = 3, ["migrations"] = new JsonArray(), ["changes"] = new JsonArray(),
        });
        string instruction = InstructionReviewUpgrade.Text(new(repository.Reference,
            new RepositoryInstructionReview("AGENTS.md", ContentHash.Sha256("Local instructions."u8), commit)));
        JsonObject body = Body(f.Estate);
        body["askedBy"] = f.Estate.OperatorId;
        body["destination"] = InstructionReviewUpgrade.Destination;
        body["content"] = new JsonArray(new JsonObject
        {
            ["kind"] = "text", ["text"] = instruction, ["hash"] = ContentHash.Sha256(Encoding.UTF8.GetBytes(instruction)),
        });
        RecordEnvelope request = f.Add("operator-request", body, subject: migration.Reference);

        RecordEnvelope other = f.Estate.Add("principal", f.Estate.OperatorId,
            """{"kind":"human","name":"Another operator","roles":["operator"]}""", signer: f.OperatorSigner);
        var signer = f.AdmitSigner(other.Id);
        JsonObject dismissal = new() { ["outcome"] = "dismissed", ["reason"] = "The migration request was reviewed." };
        dismissal["operatorWords"] = Words(f.Estate);
        RecordEnvelope unauthorized = f.Estate.Add("operator-request-close", other.Id, dismissal.ToJsonString(),
            subject: request.Reference, signer: signer);
        EstateModel model = f.Estate.Load();

        Assert.True(model.Counts(unauthorized));
        Assert.True(model.HasRoleAt(other.Id, Roles.Operator, unauthorized));
        Assert.True(SignatureChecks.IsAuthentic(model, unauthorized));
        Assert.Contains(model.Findings, finding => finding.Code == "operator-request.instructions" && finding.Location == unauthorized.ExpectedPath);
        Assert.Empty(OperatorRequests.Closures(model, request));
        Assert.Equal(request.Id, Assert.Single(OperatorRequests.Open(model)).Id);

        dismissal.Remove("operatorWords");
        RecordEnvelope authorized = f.Add("operator-request-close", dismissal, subject: request.Reference);
        model = f.Estate.LoadWithVerifiedCuts();
        Assert.Equal(authorized.Id, Assert.Single(OperatorRequests.Closures(model, request)).Id);
        Assert.Empty(OperatorRequests.Open(model));
    }

    [Theory]
    [InlineData("matching")]
    [InlineData("revised-request")]
    [InlineData("wrong-hash")]
    [InlineData("unrelated-resource")]
    [InlineData("generic-observation")]
    public void RepositoryPublicationClosesWithAnExactPublicResourceProof(string proof)
    {
        using var f = new PolicyFixture();
        var resourceBody = JsonNode.Parse("""
            {"kind":"repository","name":"Widget","role":"Source","location":{"github":"Example/widget"},"visibility":"private"}
            """)!.AsObject();
        RecordEnvelope repository = f.Add("resource", resourceBody);
        JsonObject body = Body(f.Estate);
        body["kind"] = "publication";
        body["destination"] = "Example/widget";
        RecordEnvelope request = f.Add("operator-request", body, builder: true, subject: repository.Reference);
        EstateModel model = f.Estate.Load();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        Assert.DoesNotContain("--link", OperatorRequests.RenderText(model), StringComparison.Ordinal);
        Assert.DoesNotContain("--link", OperatorActions.RenderText(OperatorActions.Derive(model)), StringComparison.Ordinal);

        resourceBody["visibility"] = "public";
        RecordEnvelope published = f.Add("resource", resourceBody, supersedes: proof == "unrelated-resource" ? null : repository.Id);
        if (proof == "revised-request")
        {
            body["why"] = "Clarify the publication request after recording the public resource.";
            request = f.Add("operator-request", body, builder: true, subject: repository.Reference, supersedes: request.Id);
            Assert.True(request.AtTime > published.AtTime);
        }
        if (proof == "generic-observation")
        {
            JsonObject observation = Observation(f.Estate);
            observation["facts"]!["destination"] = "Example/widget";
            f.Add("observation", observation, subject: request.Reference);
        }
        else
        {
            var close = new JsonObject
            {
                ["outcome"] = "done",
                ["repositoryVisibility"] = new JsonObject
                {
                    ["repository"] = published.Id,
                    ["repositoryHash"] = proof == "wrong-hash" ? repository.ComputedHash : published.ComputedHash,
                },
            };
            f.Add("operator-request-close", close, subject: request.Reference);
        }

        model = f.Estate.LoadWithVerifiedCuts();
        if (proof is "matching" or "revised-request")
        {
            Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
            Assert.Single(OperatorRequests.Closures(model, request));
        }
        else
        {
            Assert.Contains(model.Findings, finding => finding.Code == "operator-request.repository-publication");
            Assert.Empty(OperatorRequests.Closures(model, request));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CarryPinsTheAskThatWasCurrentWhenTheRequestWasRecorded(bool revisedBeforeCarry)
    {
        using var f = new PolicyFixture();
        RecordEnvelope work = Work(f.Estate);
        JsonObject askBody = new()
        {
            ["to"] = f.Estate.OperatorId, ["question"] = "Perform the action?", ["recommendation"] = "Perform it.",
            ["consequence"] = "Work waits.", ["state"] = "open",
        };
        RecordEnvelope ask = f.Add("ask", askBody, builder: true, subject: work.Reference);
        if (revisedBeforeCarry) f.Add("ask", askBody, builder: true, subject: work.Reference, supersedes: ask.Id);
        JsonObject body = Body(f.Estate);
        body["sourceAsk"] = ask.Id;
        body["sourceAskHash"] = ask.ComputedHash;
        f.Add("operator-request", body, builder: true, subject: work.Reference);
        if (!revisedBeforeCarry) f.Add("ask", askBody, builder: true, subject: work.Reference, supersedes: ask.Id);
        EstateModel model = f.Estate.Load();
        if (revisedBeforeCarry) Assert.Contains(model.Findings, finding => finding.Code == "operator-request.source");
        else Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
    }

    [Theory]
    [InlineData("destination", "operator-request.observation")]
    [InlineData("before-intent", "operator-request.observation")]
    [InlineData("future", "observation.future")]
    [InlineData("missing-proof", "body.missing")]
    [InlineData("stale-draft", "operator-request.target")]
    public void AnObservationMustProveTheExactRequestedEffectAfterItsIntent(string change, string code)
    {
        using var f = new PolicyFixture();
        RecordEnvelope work = Work(f.Estate);
        RecordEnvelope request = f.Add("operator-request", Body(f.Estate), builder: true, subject: work.Reference);
        JsonObject observation = Observation(f.Estate);
        if (change == "destination") observation["facts"]!["destination"] = "Another destination";
        if (change == "before-intent") observation["asOf"] = "2020-01-01T00:00:00Z";
        if (change == "future") observation["asOf"] = "2099-01-01T00:00:00Z";
        if (change == "missing-proof") observation["facts"]!.AsObject().Remove("evidenceHash");
        if (change == "stale-draft") f.Add("operator-request", Body(f.Estate), builder: true, subject: work.Reference, supersedes: request.Id);
        f.Add("observation", observation, builder: true, subject: request.Reference);
        Assert.Contains(f.Estate.Load().Findings, finding => finding.Code == code);
    }
}
