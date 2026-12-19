// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// FIX-124: every presence prompt an operator action asks for says which signature of how many it is and what it signs, announced
/// before the first. The keys are file keys in a recording stand-in for custody, so no test asks anyone for presence; the stand-in
/// keeps the reason each prompt would show.
/// </summary>
public sealed class PresencePromptTests
{
    [Fact]
    public void OperatorCloseAnnouncesEveryAcceptanceBeforeItsFirstPromptAndNamesEachPromptAndItsReason()
    {
        using var f = new OperatorCloseFixture();
        var first = f.Add("STEP-1");
        var second = f.Add("STEP-2");
        RecordingCustody custody = Presence(f);
        long start = f.Api.PresencePrompts(new()).Cursor;
        var seen = new List<string[]>();
        custody.BeforeSigning = _ => seen.Add([.. Since(f.Api, start).Select(n => n.Kind)]);

        OperatorCloseResponse closed = f.Api.OperatorClose(f.Request(), TestContext.Current.CancellationToken);

        Assert.True(closed.Ok, closed.Problem?.Message);
        Assert.Equal(2, closed.Written.Count);
        // When custody asked for the first signature, every acceptance had been announced and the prompt named; at the second, its own.
        Assert.Equal(["announced", "prompt"], seen[0]);
        Assert.Equal(["announced", "prompt", "prompt"], seen[1]);
        IReadOnlyList<PresenceNotice> notices = Since(f.Api, start);
        Assert.Equal(["announced", "prompt", "prompt", "finished"], notices.Select(n => n.Kind));
        Assert.All(notices, n => Assert.Equal("operator close", n.Action));
        PresenceNotice announced = notices[0];
        Assert.Equal(2, announced.Count);
        Assert.Equal(["STEP-1", "STEP-2"], announced.Signatures.Select(s => s.Key));
        Assert.Equal($"""
            operator close asks for your presence twice, once for each record it signs:
              1. acceptance STEP-1: accepts result {first.Result.Id} at its exact hash
              2. acceptance STEP-2: accepts result {second.Result.Id} at its exact hash
            """.ReplaceLineEndings("\n"), announced.Text);
        Assert.Equal($"Signature 1 of 2: acceptance STEP-1: accepts result {first.Result.Id} at its exact hash", notices[1].Text);
        Assert.Equal($"Signature 2 of 2: acceptance STEP-2: accepts result {second.Result.Id} at its exact hash", notices[2].Text);
        Assert.Equal([1, 2], notices.Where(n => n.Kind == "prompt").Select(n => n.Index!.Value));
        Assert.Equal("Signed 2 of 2.", notices[3].Text);
        Assert.Equal(2, notices[3].Made);

        // The custody's own prompt carries the same count and the record's type, key and purpose, bounded and with no machine path.
        Assert.Equal(
        [
            $"sign Vericairn signature 1 of 2: acceptance STEP-1, accepts result {first.Result.Id} at its exact hash",
            $"sign Vericairn signature 2 of 2: acceptance STEP-2, accepts result {second.Result.Id} at its exact hash",
        ], custody.Reasons);
        Assert.All(custody.Reasons, r => Assert.True(r!.Length <= PresenceReason.MaxLength && !r.Contains('/', StringComparison.Ordinal), r));
    }

    [Fact]
    public void AnActionThatStopsPartWayKeepsTheCountItAnnouncedTrueForWhatItSigned()
    {
        using var f = new OperatorCloseFixture();
        f.Add("STEP-1");
        f.Add("STEP-2");
        f.Add("STEP-3");
        RecordingCustody custody = Presence(f);
        custody.DeclineAt = 2;
        long start = f.Api.PresencePrompts(new()).Cursor;

        OperatorCloseResponse refused = f.Api.OperatorClose(f.Request(), TestContext.Current.CancellationToken);

        Assert.False(refused.Ok);
        Assert.Empty(refused.Written);
        Assert.Empty(f.Estate.Load().OfType("acceptance"));
        IReadOnlyList<PresenceNotice> notices = Since(f.Api, start);
        Assert.Equal(["announced", "prompt", "prompt", "finished"], notices.Select(n => n.Kind));
        Assert.Equal(3, notices[0].Count);
        Assert.StartsWith("Signature 1 of 3: acceptance STEP-1:", notices[1].Text, StringComparison.Ordinal);
        Assert.StartsWith("Signature 2 of 3: acceptance STEP-2:", notices[2].Text, StringComparison.Ordinal);
        // The third was never asked for; the second was asked and not made, and one signature was made.
        Assert.Equal("Stopped at signature 2 of 3, which was not made; 1 was signed.", notices[3].Text);
        Assert.Equal(1, notices[3].Made);
        Assert.Equal(2, custody.Reasons.Count);
    }

    [Fact]
    public void ACommandThatSignsNothingWithPresenceRaisesNoNotice()
    {
        using var f = new OperatorCloseFixture();
        f.Add("STEP-1");
        var custody = new RecordingCustody(VericairnHome.Path());
        f.Api.KeyStores = [custody];
        long start = f.Api.PresencePrompts(new()).Cursor;

        // The operator's file device states presence none, so its signature asks nobody and says nothing.
        OperatorCloseResponse closed = f.Api.OperatorClose(f.Request(), TestContext.Current.CancellationToken);

        Assert.True(closed.Ok, closed.Problem?.Message);
        Assert.Empty(Since(f.Api, start));
        Assert.Equal([null], custody.Reasons);
    }

    [Fact]
    public void ASingleWriteAnnouncesItsOwnPromptBeforeAskingForIt()
    {
        using var f = new OperatorCloseFixture();
        var step = f.Add("STEP-1");
        RecordingCustody custody = Presence(f);
        long start = f.Api.PresencePrompts(new()).Cursor;

        WriteOutcome accepted = f.Api.NewRecord(new NewRecordRequest("acceptance", f.Estate.OperatorId,
            JsonSerializer.SerializeToElement(new { statement = "Accepted.", basis = new[] { step.Review.Id }, self = false }),
            $"result:{step.Result.Id}:{step.Result.ComputedHash}"));

        Assert.True(accepted.Ok, accepted.Problem?.Message);
        IReadOnlyList<PresenceNotice> notices = Since(f.Api, start);
        Assert.Equal(["announced", "prompt", "finished"], notices.Select(n => n.Kind));
        Assert.Equal($"Writing the acceptance record asks for your presence once, for the one record it signs:\n  1. acceptance STEP-1: accepts result {step.Result.Id} at its exact hash", notices[0].Text);
        Assert.Equal($"Signature 1 of 1: acceptance STEP-1: accepts result {step.Result.Id} at its exact hash", notices[1].Text);
        Assert.Equal("Signed 1 of 1.", notices[2].Text);
        Assert.Equal($"sign Vericairn signature 1 of 1: acceptance STEP-1, accepts result {step.Result.Id} at its exact hash", Assert.Single(custody.Reasons));
    }

    [Theory]
    [InlineData("resource", "{}", "body.missing")]
    [InlineData("resource", """{"kind":"service","name":15,"role":"Documentation","location":{"url":"https://example.invalid"},"visibility":"public"}""", "body.type")]
    [InlineData("resource", """{"kind":"service","name":"","role":"Documentation","location":{"url":"https://example.invalid"},"visibility":"public"}""", "body.length")]
    [InlineData("resource", """{"kind":"service","name":"Site","role":"Documentation","location":{"url":"http://example.invalid"},"visibility":"public"}""", "body.pattern")]
    [InlineData("qualification", """{"profile":"Test profile","outcome":"qualified","evidence":[],"summary":"Qualified.","limitations":[]}""", "qualification.evidence")]
    [InlineData("assignment", """{"outcome":"Assign a step."}""", "body.missing")]
    public void AnInvalidSingleRecordBodyDoesNotAskForASignature(string type, string body, string code)
    {
        using var f = new OperatorCloseFixture();
        var step = f.Add("STEP-1");
        RecordingCustody custody = Presence(f);
        custody.BeforeSigning = _ => Assert.Fail("An invalid body must never reach the signing device.");
        long start = f.Api.PresencePrompts(new()).Cursor;
        using JsonDocument parsed = JsonDocument.Parse(body);

        WriteOutcome refused = type == "assignment"
            ? f.Api.Assign(new(step.Order.Id, f.Estate.BuilderId, f.Estate.OperatorId, parsed.RootElement))
            : f.Api.NewRecord(new(type, f.Estate.OperatorId, parsed.RootElement));

        Assert.False(refused.Ok);
        Assert.Contains(refused.Problem!.Findings, finding => finding.Code == code && finding.Severity == "error");
        Assert.Empty(custody.Reasons);
        Assert.Empty(Since(f.Api, start));
    }

    [Theory]
    [InlineData(40)]
    [InlineData(41)]
    public void TheWorkOrderKeyLengthIsCheckedBeforeSigning(int length)
    {
        using var f = new OperatorCloseFixture();
        RecordingCustody custody = Presence(f);
        long start = f.Api.PresencePrompts(new()).Cursor;
        int records = f.Estate.Load().Records.Count;
        string key = "WORK-" + new string('A', length - 5);
        var body = new JsonObject
        {
            ["key"] = key, ["kind"] = "ordinary", ["title"] = "Build a widget", ["intent"] = "Build a widget.",
            ["scope"] = new JsonArray("widget"), ["exitQuestion"] = "Is the widget built?", ["inputs"] = new JsonArray(),
            ["deliverables"] = new JsonArray("the widget"),
        };

        WriteOutcome outcome = f.Api.NewRecord(new("work-order", f.Estate.OperatorId, JsonSerializer.SerializeToElement(body)));
        EstateModel written = f.Estate.Load();

        if (length == 40)
        {
            Assert.True(outcome.Ok, outcome.Problem?.Message);
            Assert.Contains("work-order " + key, Assert.Single(custody.Reasons), StringComparison.Ordinal);
            Assert.Contains(Since(f.Api, start), notice => notice.Kind == "prompt");
            Assert.Single(written.ById[outcome.Written!.Id].Signatures);
            Assert.Equal(records + 1, written.Records.Count);
        }
        else
        {
            Assert.False(outcome.Ok);
            Assert.Null(outcome.Written);
            FindingDto finding = Assert.Single(outcome.Problem!.Findings);
            Assert.Equal(("error", "body.length"), (finding.Severity, finding.Code));
            Assert.EndsWith("#body.key", finding.Location, StringComparison.Ordinal);
            Assert.Empty(custody.Reasons);
            Assert.Empty(Since(f.Api, start));
            Assert.Equal(records, written.Records.Count);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASubjectTheRecordAloneGetsWrongDoesNotAskForASignature(bool wrongType)
    {
        using var f = new OperatorCloseFixture();
        var step = f.Add("STEP-1");
        RecordingCustody custody = Presence(f);
        custody.BeforeSigning = _ => Assert.Fail("A record without its subject must never reach the signing device.");
        long start = f.Api.PresencePrompts(new()).Cursor;
        using JsonDocument body = JsonDocument.Parse("""{"status":"active","note":"Started."}""");

        WriteOutcome refused = f.Api.NewRecord(new("work-status", f.Estate.OperatorId, body.RootElement, Subject: wrongType ? "assignment:" + step.Assignment.Id : null));

        Assert.False(refused.Ok);
        Assert.Contains(refused.Problem!.Findings, finding => finding.Code == "record.subject" && finding.Severity == "error");
        Assert.Empty(custody.Reasons);
        Assert.Empty(Since(f.Api, start));
    }

    [Fact]
    public void ACredentialInTheRecordsOwnBytesDoesNotAskForASignature()
    {
        using var f = new OperatorCloseFixture();
        f.Add("STEP-1");
        RecordingCustody custody = Presence(f);
        custody.BeforeSigning = _ => Assert.Fail("A record carrying a credential must never reach the signing device.");
        long start = f.Api.PresencePrompts(new()).Cursor;
        // Built at run time, so this file carries no credential-shaped text of its own.
        var body = new JsonObject
        {
            ["kind"] = "service", ["name"] = "Site " + "sk" + "-" + new string('A', 40), ["role"] = "Documentation",
            ["location"] = new JsonObject { ["url"] = "https://example.invalid" }, ["visibility"] = "public",
        };

        WriteOutcome refused = f.Api.NewRecord(new("resource", f.Estate.OperatorId, JsonSerializer.SerializeToElement(body)));

        Assert.False(refused.Ok);
        Assert.Contains(refused.Problem!.Findings, finding => finding.Code == "secrets.pattern" && finding.Severity == "error");
        Assert.Empty(custody.Reasons);
        Assert.Empty(Since(f.Api, start));
    }

    [Fact]
    public void ASignedSingleWriteStillChecksBodyReferencesUnderTheWriteLock()
    {
        using var f = new OperatorCloseFixture();
        var step = f.Add("STEP-1");
        RecordingCustody custody = Presence(f);
        string missing = Ulid.NewUlid().Value;
        JsonElement original = step.Assignment.Body.GetProperty("brief");
        JsonObject brief = JsonNode.Parse(original.GetRawText())!.AsObject();
        brief["sources"] = JsonSerializer.SerializeToNode(new[] { new { type = "resource", id = missing } });
        bool judged = false;
        f.Api.BeforeValidatingRecords = _ => judged = f.Api.Session.WriteLock?.Entered == true;

        WriteOutcome refused = f.Api.Assign(new(step.Order.Id, f.Estate.BuilderId, f.Estate.OperatorId, JsonSerializer.SerializeToElement(brief)));

        Assert.False(refused.Ok);
        Assert.Single(custody.Reasons);
        Assert.True(judged);
        Assert.Contains(refused.Problem!.Findings, finding => finding.Code == "body.reference");
    }

    [Fact]
    public void AProductChecksItsRepositoryResourceUnderTheWriteLock()
    {
        using var f = new OperatorCloseFixture();
        var service = f.Estate.Add("resource", f.Estate.OperatorId,
            """{"kind":"service","name":"Site","role":"Documentation","location":{"url":"https://example.invalid"},"visibility":"public"}""");
        RecordingCustody custody = Presence(f);
        var body = new JsonObject
        {
            ["name"] = "Sample product", ["slug"] = "sample", ["summary"] = "The product under test.",
            ["editions"] = new JsonArray(new JsonObject { ["name"] = "Sample", ["slug"] = "sample", ["summary"] = "The base edition." }),
            ["surfaces"] = new JsonArray(new JsonObject { ["name"] = "CLI", ["slug"] = "cli", ["summary"] = "The command line." }),
            ["changes"] = new JsonObject { ["provider"] = "github", ["repository"] = service.Id, ["target"] = "main", ["requiredChecks"] = new JsonArray() },
        };
        bool judged = false;
        f.Api.BeforeValidatingRecords = _ => judged = f.Api.Session.WriteLock?.Entered == true;

        WriteOutcome refused = f.Api.NewRecord(new("product", f.Estate.OperatorId, JsonSerializer.SerializeToElement(body)));

        Assert.False(refused.Ok);
        Assert.Contains(refused.Problem!.Findings, finding => finding.Code == "product.changes" && finding.Severity == "error");
        Assert.Single(custody.Reasons);
        Assert.True(judged);
        Assert.Empty(f.Estate.Load().OfType("product"));
    }

    [Fact]
    public async Task ASignatureBeyondThePlanIsAnnouncedBeforeItsPromptAndARevisedPathIsAnnouncedBeforeTheNext()
    {
        var counter = new PresenceCounter();
        PresenceSignature a = new("operation", "branch b", "records the intent");
        PresenceSignature b = new("operation", "branch b", "records the outcome");
        PresenceSignature c = new("ask", "M-1", "records a question that waits on its principal");
        using (counter.Action("example action", [a]))
        {
            Assert.Contains("signature 1 of 1", counter.Prompt(a, out PresenceTally? own), StringComparison.Ordinal);
            Assert.Null(own);
            counter.Signed(null);
            counter.Expect([b], "the effect was observed");
            counter.Prompt(b, out _);
            counter.Signed(null);
            // A record the action did not plan is announced as an addition before it is asked for, so the count stays true.
            counter.Prompt(c, out _);
            counter.Signed(null);
            counter.Revise([], "nothing more is needed");
        }

        IReadOnlyList<PresenceNotice> notices = (await counter.Notices.ReadAsync(new(0), TestContext.Current.CancellationToken)).Notices;
        Assert.Equal(["announced", "prompt", "added", "prompt", "added", "prompt", "revised", "finished"], notices.Select(n => n.Kind));
        Assert.Equal("example action needs 1 more signature than it announced, 2 in all, because the effect was observed:\n  2. operation branch b: records the outcome", notices[2].Text);
        Assert.Equal("Signature 2 of 2: operation branch b: records the outcome", notices[3].Text);
        Assert.Equal("example action needs 1 more signature than it announced, 3 in all, because it has one more record to sign than it announced:\n  3. ask M-1: records a question that waits on its principal", notices[4].Text);
        Assert.Equal("Signature 3 of 3: ask M-1: records a question that waits on its principal", notices[5].Text);
        Assert.Equal("example action now needs 3 signatures in all, because nothing more is needed; it asks for no more.", notices[6].Text);
        Assert.Equal("Signed 3 of 3.", notices[7].Text);
    }

    [Fact]
    public async Task AnActionThatNeededFewerThanItAnnouncedSaysSoAndOneThatAskedNothingSaysNothing()
    {
        var counter = new PresenceCounter();
        PresenceSignature a = new("operation", "release 1.0.0", "records the intent");
        PresenceSignature b = new("release", "1.0.0", "records the release candidate for your acceptance");
        using (counter.Action("release observe 1.0.0", [a, b]))
        {
            counter.Prompt(a, out _);
            counter.Signed(null);
        }

        using (counter.Action("an action that signs nothing", [a]))
        {
        }

        IReadOnlyList<PresenceNotice> notices = (await counter.Notices.ReadAsync(new(0), TestContext.Current.CancellationToken)).Notices;
        Assert.Equal(["announced", "prompt", "finished"], notices.Select(n => n.Kind));
        Assert.Equal("Signed 1 of the 2 announced; the action needed no more this time.", notices[2].Text);
    }

    [Fact]
    public async Task AReadWaitsForTheNextNoticeAndAPositionBeyondTheRuntimesReadsEveryNoticeKept()
    {
        var notices = new PresenceNotices();
        PresencePromptsResponse head = await notices.ReadAsync(new(), TestContext.Current.CancellationToken);
        Assert.Empty(head.Notices);
        Task<PresencePromptsResponse> waiting = notices.ReadAsync(new(head.Cursor, PresenceNoticeVocabulary.MaxWaitSeconds), TestContext.Current.CancellationToken);
        Assert.False(waiting.IsCompleted);
        notices.Publish("prompt", "example", 1, 0, [], "Signature 1 of 1: example");
        PresencePromptsResponse woken = await waiting.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        Assert.Equal("Signature 1 of 1: example", Assert.Single(woken.Notices).Text);
        Assert.Equal(woken.Notices[0].Sequence, woken.Cursor);

        // A runtime started again counts from the beginning: a reader holding a later position reads what it keeps.
        Assert.Single((await notices.ReadAsync(new(woken.Cursor + 50), TestContext.Current.CancellationToken)).Notices);
        Assert.Equal("invalid", (await notices.ReadAsync(new(null, PresenceNoticeVocabulary.MaxWaitSeconds + 1), TestContext.Current.CancellationToken)).Problem?.Code);
    }

    [Fact]
    public void AReleaseSubmissionAndItsObservationsAskOnlyForSignaturesTheyStoreAndCountThemAsTheySign()
    {
        using var f = new HistoryTriggerTests.Fixture();
        RecordEnvelope product = f.Records.Add("product", ReleaseLineFixture.ProductBody());
        (FakeReleaseProvider provider, RecordingCustody custody, string device) = PresenceRelease(f);
        // The fixture stamps its records with its own clock, which can run a second ahead of the wall clock. The runtime reads a
        // controlled clock past every record instead (FIX-133), and the clock turns between the admission and the dispatch, as on a
        // loaded machine: the submission-time basis is complete at both and the same, so the path announced is the path signed.
        HeldClock clock = MinuteAhead();
        Hold(f, provider, clock);
        Assert.All(f.Api.Session.Load().Records, r => Assert.True(r.AtTime < clock.Now, $"{r.Type} {r.Id} is stamped {r.At}, past the runtime's clock."));
        f.Api.ReleaseBoundary = stage => { if (stage == "before-dispatch") clock.Now = clock.Now.AddSeconds(1); };
        List<PresenceNotice> asked = NewestAtEachSignature(custody, f.Api);
        long start = f.Api.PresencePrompts(new()).Cursor;
        HashSet<string> before = [.. f.Api.Session.Load().Records.Select(r => r.Id)];

        ReleaseResponse submitted = f.Api.ReleaseSubmit(new(product.Id, "1.1.0", "Example/widget", f.Records.Estate.OperatorId,
            Provider: provider.Provider, Commit: provider.HeadSha, Expected: product.ComputedHash) { ClientBuild = EstateService.Version });

        // FIX-130: the submission signs no trial signature. The intent, signed before the dispatch, proves the device can sign, and the
        // receipt is signed once, as it is stored: 3 prompts where 0.9.3's first build asked for 5.
        Assert.True(submitted.Ok, submitted.Message);
        Assert.Single(provider.Dispatches);
        IReadOnlyList<PresenceNotice> notices = Since(f.Api, start);
        AssertAnnouncedBeforeAsked(notices, asked);
        Assert.Equal(["announced", "prompt", "prompt", "prompt", "finished"], notices.Select(n => n.Kind));
        Assert.All(notices, n => Assert.Equal("release submit 1.1.0", n.Action));
        Assert.Equal(
        [
            "history-checkpoint trigger release: witnesses the estate's history before the release check, as the release gate requires",
            "operation release 1.1.0: records the release intent before the build is dispatched",
            "operation release 1.1.0: records the release build's dispatch receipt",
        ], notices[0].Signatures.Select(s => s.Describe()));
        Assert.Equal(Enumerable.Range(1, 3).Select(k => $"Signature {k} of 3: " + notices[0].Signatures[k - 1].Describe()), notices.Where(n => n.Kind == "prompt").Select(n => n.Text));
        Assert.Equal("Signed 3 of 3.", notices[^1].Text);
        Assert.Equal(3, custody.Reasons.Count);
        Assert.All(custody.Reasons.Select((r, i) => (r, i)), x => Assert.StartsWith($"sign Vericairn signature {x.i + 1} of 3: ", x.r, StringComparison.Ordinal));
        Assert.Equal(3, SignedSince(f, before, device));

        // Observing the finished build signs the operation's revision and the candidate, each once, as it is stored: 2 where it was 4.
        provider.CompleteRun("Example/widget", submitted.Run!, success: true, "1.1.0");
        asked.Clear();
        before = [.. f.Api.Session.Load().Records.Select(r => r.Id)];
        long observed = f.Api.PresencePrompts(new()).Cursor;
        ReleaseResponse candidate = f.Api.ReleaseObserve(new("1.1.0", "Example/widget", f.Records.Estate.OperatorId, [], [], "unsigned developer build", Product: product.Id));
        IReadOnlyList<PresenceNotice> observation = Since(f.Api, observed);
        Assert.True(candidate.Candidate is not null, candidate.Message);
        AssertAnnouncedBeforeAsked(observation, asked);
        Assert.Equal(["announced", "prompt", "prompt", "finished"], observation.Select(n => n.Kind));
        Assert.Equal(
        [
            "operation release 1.1.0: records the release build as observed finished",
            "release 1.1.0: records the release candidate for your acceptance",
        ], observation[0].Signatures.Select(s => s.Describe()));
        Assert.Equal("Signed 2 of 2.", observation[^1].Text);
        Assert.Equal(2, SignedSince(f, before, device));

        // Once the operator accepts the candidate and publishes it, observing the publication signs the published revision once: 1 where
        // it was 2.
        RecordEnvelope recorded = f.Api.Session.Load().ById[candidate.Candidate!.Id];
        WriteOutcome accepted = f.Api.NewRecord(new("acceptance", f.Records.Estate.OperatorId,
            PolicyFixture.Element(new JsonObject { ["statement"] = "Accept the presence fixture's candidate.", ["basis"] = new JsonArray(), ["self"] = true }),
            $"release:{recorded.Id}:{recorded.ComputedHash}"));
        Assert.True(accepted.Ok, accepted.Problem?.Message);
        provider.Publish("Example/widget", "v1.1.0");
        asked.Clear();
        before = [.. f.Api.Session.Load().Records.Select(r => r.Id)];
        long publishing = f.Api.PresencePrompts(new()).Cursor;
        ReleaseResponse published = f.Api.ReleaseObserve(new("1.1.0", "Example/widget", f.Records.Estate.OperatorId, Product: product.Id));
        IReadOnlyList<PresenceNotice> publication = Since(f.Api, publishing);
        Assert.True(published.Release is not null, published.Message);
        AssertAnnouncedBeforeAsked(publication, asked);
        Assert.Equal(["announced", "prompt", "finished"], publication.Select(n => n.Kind));
        Assert.Equal("release 1.1.0: records the release's observed publication", Assert.Single(publication[0].Signatures).Describe());
        Assert.Equal("Signed 1 of 1.", publication[^1].Text);
        Assert.Equal(1, SignedSince(f, before, device));
        Assert.DoesNotContain(custody.Reasons, r => r!.Contains("never stored", StringComparison.Ordinal));
    }

    [Fact]
    public void WithPresenceSessionsASubmissionAndItsObservationAskOneCheckEachAndAPublicationKeepsItsOwn()
    {
        // ID-16: the release gate's checkpoint and the release build's records by kind share the submission's one check; the build's
        // revision and the candidate share the observation's; the publication, a single signature, keeps its own check.
        using var f = new HistoryTriggerTests.Fixture();
        RecordEnvelope product = f.Records.Add("product", ReleaseLineFixture.ProductBody());
        (FakeReleaseProvider provider, RecordingCustody custody, string device) = PresenceRelease(f);
        HeldClock clock = MinuteAhead();
        Hold(f, provider, clock);
        var helpers = new List<PresenceHelperStandIn>();
        f.Api.HostsEmbedded = true;
        f.Api.PresenceHost = StandInSessions.Host(helpers, clock: clock);
        HashSet<string> before = [.. f.Api.Session.Load().Records.Select(r => r.Id)];

        // The ref is the commit, so the release build's records state the commit the entry fixes.
        ReleaseResponse submitted = f.Api.ReleaseSubmit(new(product.Id, "1.1.0", "Example/widget", f.Records.Estate.OperatorId, Ref: provider.HeadSha,
            Provider: provider.Provider, Commit: provider.HeadSha, Expected: product.ComputedHash) { ClientBuild = EstateService.Version });

        Assert.True(submitted.Ok, submitted.Message);
        Assert.Single(provider.Dispatches);
        PresenceHelperStandIn submission = Assert.Single(helpers);
        Assert.Equal(3, submission.SignedHashes.Count);
        Assert.Empty(custody.Reasons);
        Assert.Equal(3, SignedSince(f, before, device));
        Assert.Equal(1, submission.Statuses);
        PresenceSessionRules terms = PresenceSessionRules.ReadTerms(submission.Terms[0]);
        Assert.Equal("release submit", terms.Action);
        Assert.Equal(["history-checkpoint", "operation"], terms.Entries.Select(e => e.Type));
        Assert.Equal(provider.HeadSha, terms.Entries[1].Fixed["commit"]);
        // The entry fixes the workflow the dispatch names, the provider's default here, and the intent states it (decision 01M7J7J6MRZPDMYDRGK0MDEZR7).
        Assert.Equal("release.yml", terms.Entries[1].Fixed["workflow"]);
        RecordEnvelope intent = f.Api.Session.Load().Current("operation").Single(r => EstateModel.BodyString(r, "action") == "dispatch-release-workflow");
        Assert.Equal("release.yml", intent.Body.GetProperty("target").GetProperty("workflow").GetString());
        Assert.Equal("release.yml", Assert.Single(provider.Dispatches).Settings["workflow"]);

        provider.CompleteRun("Example/widget", submitted.Run!, success: true, "1.1.0");
        ReleaseResponse candidate = f.Api.ReleaseObserve(new("1.1.0", "Example/widget", f.Records.Estate.OperatorId, [], [], "unsigned developer build", Product: product.Id));
        Assert.True(candidate.Candidate is not null, candidate.Message);
        Assert.Equal(2, helpers.Count);
        Assert.Equal(2, helpers[1].SignedHashes.Count);
        Assert.Empty(custody.Reasons);
        // The observation's build entry fixes the workflow the observed build's dispatch names.
        PresenceSessionRules observed = PresenceSessionRules.ReadTerms(helpers[1].Terms[0]);
        Assert.Equal("release.yml", observed.Entries.Single(e => e.Action == "dispatch-release-workflow").Fixed["workflow"]);

        RecordEnvelope recorded = f.Api.Session.Load().ById[candidate.Candidate!.Id];
        WriteOutcome accepted = f.Api.NewRecord(new("acceptance", f.Records.Estate.OperatorId,
            PolicyFixture.Element(new JsonObject { ["statement"] = "Accept the presence fixture's candidate.", ["basis"] = new JsonArray(), ["self"] = true }),
            $"release:{recorded.Id}:{recorded.ComputedHash}"));
        Assert.True(accepted.Ok, accepted.Problem?.Message);
        provider.Publish("Example/widget", "v1.1.0");
        ReleaseResponse published = f.Api.ReleaseObserve(new("1.1.0", "Example/widget", f.Records.Estate.OperatorId, Product: product.Id));
        Assert.True(published.Release is not null, published.Message);
        Assert.Equal(2, helpers.Count);
        // The acceptance, a single write, and the publication each kept their own check.
        Assert.Equal(2, custody.Reasons.Count);
    }

    [Fact]
    public void WithPresenceSessionsAWithdrawalListsTheWithdrawnReleaseAndTheDraftsDeletionByExactHash()
    {
        using var f = new HistoryTriggerTests.Fixture();
        RecordEnvelope product = f.Records.Add("product", ReleaseLineFixture.ProductBody());
        (FakeReleaseProvider provider, RecordingCustody custody, string _) = PresenceRelease(f);
        HeldClock clock = MinuteAhead();
        Hold(f, provider, clock);
        var helpers = new List<PresenceHelperStandIn>();
        f.Api.HostsEmbedded = true;
        f.Api.PresenceHost = StandInSessions.Host(helpers, clock: clock);
        ReleaseResponse submitted = f.Api.ReleaseSubmit(new(product.Id, "1.1.0", "Example/widget", f.Records.Estate.OperatorId, Ref: provider.HeadSha,
            Provider: provider.Provider, Commit: provider.HeadSha, Expected: product.ComputedHash) { ClientBuild = EstateService.Version });
        Assert.True(submitted.Ok, submitted.Message);
        provider.CompleteRun("Example/widget", submitted.Run!, success: true, "1.1.0");
        ReleaseResponse candidate = f.Api.ReleaseObserve(new("1.1.0", "Example/widget", f.Records.Estate.OperatorId, [], [], "unsigned developer build", Product: product.Id));
        Assert.True(candidate.Candidate is not null, candidate.Message);
        RecordEnvelope recorded = f.Api.Session.Load().ById[candidate.Candidate!.Id];

        ReleaseResponse withdrawn = f.Api.ReleaseWithdraw(new(recorded.Id, f.Records.Estate.OperatorId, recorded.ComputedHash, provider.Provider, "The candidate is replaced."));

        Assert.True(withdrawn.Ok, withdrawn.Message);
        Assert.Equal(3, helpers.Count);
        Assert.Empty(custody.Reasons);
        PresenceSessionRules terms = PresenceSessionRules.ReadTerms(helpers[2].Terms[0]);
        Assert.Equal("release withdraw", terms.Action);
        Assert.Equal(["release", "operation"], terms.Entries.Select(e => e.Type));
        Assert.All(terms.Entries, e => Assert.True(e.Exact));
        EstateModel model = f.Api.Session.Load();
        Assert.Equal([model.ById[withdrawn.ReleaseId!].ComputedHash, model.ById[withdrawn.Operation!.Id].ComputedHash], terms.Entries.Select(e => e.Hash));
    }

    [Fact]
    public void ASubmissionWhoseRefIsNoCommitListsNoReleaseBuildAndKeepsOneCheckPerSignature()
    {
        using var f = new HistoryTriggerTests.Fixture();
        RecordEnvelope product = f.Records.Add("product", ReleaseLineFixture.ProductBody());
        (FakeReleaseProvider provider, RecordingCustody custody, string _) = PresenceRelease(f);
        HeldClock clock = MinuteAhead();
        Hold(f, provider, clock);
        var helpers = new List<PresenceHelperStandIn>();
        f.Api.HostsEmbedded = true;
        f.Api.PresenceHost = StandInSessions.Host(helpers, clock: clock);

        ReleaseResponse submitted = f.Api.ReleaseSubmit(new(product.Id, "1.1.0", "Example/widget", f.Records.Estate.OperatorId,
            Provider: provider.Provider, Commit: provider.HeadSha, Expected: product.ComputedHash) { ClientBuild = EstateService.Version });

        Assert.True(submitted.Ok, submitted.Message);
        Assert.Empty(helpers);
        Assert.Equal(3, custody.Reasons.Count);
    }

    [Fact]
    public void ASubmissionNamingAnotherWorkflowFixesThatWorkflowAndOneOutsideTheBranchsCharactersKeepsOneCheckPerSignature()
    {
        // Decision 01M7J7J6MRZPDMYDRGK0MDEZR7: the release build entry fixes the workflow the submission's dispatch names, whichever it is.
        using (var f = new HistoryTriggerTests.Fixture())
        {
            RecordEnvelope product = f.Records.Add("product", ReleaseLineFixture.ProductBody());
            (FakeReleaseProvider provider, RecordingCustody custody, string _) = PresenceRelease(f);
            HeldClock clock = MinuteAhead();
            Hold(f, provider, clock);
            var helpers = new List<PresenceHelperStandIn>();
            f.Api.HostsEmbedded = true;
            f.Api.PresenceHost = StandInSessions.Host(helpers, clock: clock);

            ReleaseResponse submitted = f.Api.ReleaseSubmit(new(product.Id, "1.1.0", "Example/widget", f.Records.Estate.OperatorId, Ref: provider.HeadSha, Workflow: "ship.yml",
                Provider: provider.Provider, Commit: provider.HeadSha, Expected: product.ComputedHash) { ClientBuild = EstateService.Version });

            Assert.True(submitted.Ok, submitted.Message);
            Assert.Equal("ship.yml", Assert.Single(provider.Dispatches).Settings["workflow"]);
            PresenceHelperStandIn submission = Assert.Single(helpers);
            Assert.Equal(3, submission.SignedHashes.Count);
            Assert.Empty(custody.Reasons);
            Assert.Equal("ship.yml", PresenceSessionRules.ReadTerms(submission.Terms[0]).Entries.Single(e => e.Action == "dispatch-release-workflow").Fixed["workflow"]);
        }

        // A workflow the helper's character set does not hold is never a release build entry: the checkpoint alone is one signature, so
        // no session opens and each of the three records keeps its own check, as a ref that is no commit does.
        using (var f = new HistoryTriggerTests.Fixture())
        {
            RecordEnvelope product = f.Records.Add("product", ReleaseLineFixture.ProductBody());
            (FakeReleaseProvider provider, RecordingCustody custody, string _) = PresenceRelease(f);
            HeldClock clock = MinuteAhead();
            Hold(f, provider, clock);
            var helpers = new List<PresenceHelperStandIn>();
            f.Api.HostsEmbedded = true;
            f.Api.PresenceHost = StandInSessions.Host(helpers, clock: clock);

            ReleaseResponse submitted = f.Api.ReleaseSubmit(new(product.Id, "1.1.0", "Example/widget", f.Records.Estate.OperatorId, Ref: provider.HeadSha, Workflow: "Release build",
                Provider: provider.Provider, Commit: provider.HeadSha, Expected: product.ComputedHash) { ClientBuild = EstateService.Version });

            Assert.True(submitted.Ok, submitted.Message);
            Assert.Empty(helpers);
            Assert.Equal(3, custody.Reasons.Count);
        }
    }

    [Fact]
    public void ASubmissionWhoseBasisChangesBeforeDispatchAnnouncesItsRevisedPathBeforeItsNextPrompt()
    {
        using var f = new HistoryTriggerTests.Fixture();
        HeldClock clock = MinuteAhead();
        // The product is stamped a second past the runtime's controlled clock, so the submission-time basis is incomplete at admission.
        // The clock reaches the product's second before the dispatch: the basis is then complete, so it changed, and the reserved
        // intent is recorded again first (FIX-133). That revision is announced before the next prompt, and every prompt still counts.
        f.Records.Estate.SetClock(clock.Now);
        RecordEnvelope product = f.Records.Add("product", ReleaseLineFixture.ProductBody());
        Assert.Equal(clock.Now.AddSeconds(1), product.AtTime);
        (FakeReleaseProvider provider, RecordingCustody custody, string device) = PresenceRelease(f);
        Hold(f, provider, clock);
        Assert.All(f.Api.Session.Load().Records.Where(r => r.Id != product.Id), r => Assert.True(r.AtTime < clock.Now, $"{r.Type} {r.Id} is stamped {r.At}, past the runtime's clock."));
        f.Api.ReleaseBoundary = stage => { if (stage == "before-dispatch") clock.Now = product.AtTime; };
        List<PresenceNotice> asked = NewestAtEachSignature(custody, f.Api);
        long start = f.Api.PresencePrompts(new()).Cursor;
        HashSet<string> before = [.. f.Api.Session.Load().Records.Select(r => r.Id)];

        ReleaseResponse submitted = f.Api.ReleaseSubmit(new(product.Id, "1.1.0", "Example/widget", f.Records.Estate.OperatorId,
            Provider: provider.Provider, Commit: provider.HeadSha, Expected: product.ComputedHash) { ClientBuild = EstateService.Version });

        Assert.True(submitted.Ok, submitted.Message);
        Assert.Equal(2, submitted.BasisEvidence!.Count);
        IReadOnlyList<PresenceNotice> notices = Since(f.Api, start);
        AssertAnnouncedBeforeAsked(notices, asked);
        Assert.Equal(["announced", "prompt", "prompt", "revised", "prompt", "prompt", "finished"], notices.Select(n => n.Kind));
        Assert.Equal("""
            release submit 1.1.0 now needs 4 signatures in all, because the admission basis changed before dispatch, so the reserved intent is recorded again first. The rest are:
              3. operation release 1.1.0: records the release build as uncertain, to be observed before any retry
              4. operation release 1.1.0: records the release build's dispatch receipt
            """.ReplaceLineEndings("\n"), notices[3].Text);
        Assert.Equal("Signed 4 of 4.", notices[^1].Text);
        Assert.Equal(["1 of 3", "2 of 3", "3 of 4", "4 of 4"], custody.Reasons.Select(r => r!["sign Vericairn signature ".Length..r!.IndexOf(':', StringComparison.Ordinal)]));
        Assert.Equal(4, SignedSince(f, before, device));
    }

    [Fact]
    public void ADeviceWhoseKeyIsNoLongerHeldAfterTheIntentDispatchesNothingAndIsAskedNothingMore()
    {
        using var f = new HistoryTriggerTests.Fixture();
        RecordEnvelope product = f.Records.Add("product", ReleaseLineFixture.ProductBody());
        (FakeReleaseProvider provider, RecordingCustody custody, string device) = PresenceRelease(f);
        HeldClock clock = MinuteAhead();
        Hold(f, provider, clock);
        // FIX-130 keeps the guarantee the trial signature gave: no build is dispatched by a device that cannot sign. Here the device's
        // key leaves this machine after the intent is signed; before the dispatch the runtime finds, without signing, that no admitted
        // device of the operator is held here any more.
        f.Api.ReleaseBoundary = stage => { if (stage == "before-dispatch") custody.Remove(device); };
        long start = f.Api.PresencePrompts(new()).Cursor;

        ReleaseResponse submitted = Submit(f, product, provider);

        Assert.False(submitted.Ok);
        Assert.Empty(provider.Dispatches);
        Assert.Contains(submitted.Problem!.Findings, finding => finding.Code == "release.signature");
        Assert.Equal("not-started", EstateModel.BodyString(Assert.Single(f.Api.Session.Load().Current("operation")), "status"));
        // The release gate's checkpoint and the intent were asked for and stored. No cancellation is announced that no device here
        // may sign: the revised path asks for nothing more, and the count stays true.
        AssertNothingMoreAsked(Since(f.Api, start), custody);
    }

    [Fact]
    public void AnotherDeviceOfThePrincipalDispatchesNothingItDidNotSign()
    {
        using var f = new HistoryTriggerTests.Fixture();
        RecordEnvelope product = f.Records.Add("product", ReleaseLineFixture.ProductBody());
        (FakeReleaseProvider provider, RecordingCustody custody, string device) = PresenceRelease(f);
        HeldClock clock = MinuteAhead();
        Hold(f, provider, clock);
        // Between the intent and the dispatch, the device that signed the intent is revoked while another admitted device of the
        // operator is held here. That device signed nothing in this submission, so it dispatches nothing (FIX-130).
        string? other = null;
        f.Api.ReleaseBoundary = stage =>
        {
            if (stage != "before-dispatch") return;
            other = f.PresenceDevice(f.Records.Estate.OperatorId);
            EstateModel model = f.Api.Session.Load();
            RecordEnvelope intent = Assert.Single(model.Current("operation"));
            RecordEnvelope signed = model.ById[device];
            f.Records.Estate.SetClock(intent.AtTime);
            f.Records.Add("admission", new JsonObject
            {
                ["principal"] = f.Records.Estate.OperatorId, ["status"] = "revoked", ["note"] = "Withdraw the device that signed the intent.",
                ["revokedAt"] = RecordParser.FormatTimestamp(intent.AtTime.AddSeconds(1)),
            }, subject: signed.Reference, supersedes: SignatureChecks.AdmissionOf(model, signed)!.Id);
            clock.Now = intent.AtTime.AddSeconds(2);
        };
        long start = f.Api.PresencePrompts(new()).Cursor;

        ReleaseResponse submitted = Submit(f, product, provider);

        Assert.False(submitted.Ok);
        Assert.Empty(provider.Dispatches);
        // The estate stays valid: the refusal is the signer's alone.
        FindingDto refused = Assert.Single(submitted.Problem!.Findings);
        Assert.Equal("release.signature", refused.Code);
        Assert.Contains("another device does not dispatch what it did not sign", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Api.Validate().Errors);
        Assert.Equal("not-started", EstateModel.BodyString(Assert.Single(f.Api.Session.Load().Current("operation")), "status"));
        Assert.NotNull(other);
        Assert.DoesNotContain(f.Api.Session.Load().Records, r => r.Type != "device" && r.Signatures.Any(s => s.Device == other));
        AssertNothingMoreAsked(Since(f.Api, start), custody);
    }

    [Fact]
    public void ASubmissionCanceledBeforeDispatchAsksForTheCheckpointTheIntentAndTheCancellation()
    {
        using var f = new HistoryTriggerTests.Fixture();
        RecordEnvelope product = f.Records.Add("product", ReleaseLineFixture.ProductBody());
        (FakeReleaseProvider provider, RecordingCustody custody, string device) = PresenceRelease(f);
        HeldClock clock = MinuteAhead();
        Hold(f, provider, clock);
        // The product is revised between the intent and the dispatch, so the admission changes and the intent is canceled.
        f.Api.ReleaseBoundary = stage =>
        {
            if (stage != "before-dispatch") return;
            JsonObject revised = PolicyFixture.Body(product);
            revised["summary"] = "A product, revised while its release waits.";
            f.Records.Estate.SetClock(clock.Now.AddSeconds(-30));
            f.Records.Add("product", revised, supersedes: product.Id);
        };
        List<PresenceNotice> asked = NewestAtEachSignature(custody, f.Api);
        HashSet<string> before = [.. f.Api.Session.Load().Records.Select(r => r.Id)];
        long start = f.Api.PresencePrompts(new()).Cursor;

        ReleaseResponse submitted = Submit(f, product, provider);

        Assert.False(submitted.Ok);
        Assert.Equal("canceled", submitted.Status);
        Assert.Empty(provider.Dispatches);
        IReadOnlyList<PresenceNotice> notices = Since(f.Api, start);
        AssertAnnouncedBeforeAsked(notices, asked);
        Assert.Equal(["announced", "prompt", "prompt", "revised", "prompt", "finished"], notices.Select(n => n.Kind));
        Assert.Equal("""
            release submit 1.1.0 now needs 3 signatures in all, because the admission changed before dispatch, so the intent is canceled instead. The rest are:
              3. operation release 1.1.0: records the release build as canceled
            """.ReplaceLineEndings("\n"), notices[3].Text);
        Assert.Equal("Signed 3 of 3.", notices[^1].Text);
        Assert.Equal(3, custody.Reasons.Count);
        Assert.Equal(3, SignedSince(f, before, device));
    }

    [Fact]
    public void AnOutcomeCanceledByObservationAsksOnceForTheCancellation()
    {
        using var f = new HistoryTriggerTests.Fixture();
        RecordEnvelope product = f.Records.Add("product", ReleaseLineFixture.ProductBody());
        (FakeReleaseProvider provider, RecordingCustody custody, string device) = PresenceRelease(f);
        HeldClock clock = MinuteAhead();
        Hold(f, provider, clock);
        // The provider refuses before any effect, and the refusal is recorded in the receipt's place.
        provider.NextDispatch = FakeReleaseProvider.DispatchBehavior.RefuseAuthentication;
        Assert.Equal("known-failure", Submit(f, product, provider).Status);
        List<PresenceNotice> asked = NewestAtEachSignature(custody, f.Api);
        HashSet<string> before = [.. f.Api.Session.Load().Records.Select(r => r.Id)];
        long start = f.Api.PresencePrompts(new()).Cursor;

        ReleaseResponse canceled = f.Api.ReleaseObserve(new("1.1.0", "Example/widget", f.Records.Estate.OperatorId, Cancel: "The refused dispatch had no effect.", Product: product.Id));

        Assert.True(canceled.Ok, canceled.Message);
        Assert.Equal("canceled", canceled.Status);
        IReadOnlyList<PresenceNotice> notices = Since(f.Api, start);
        AssertAnnouncedBeforeAsked(notices, asked);
        Assert.Equal(["announced", "prompt", "finished"], notices.Select(n => n.Kind));
        Assert.Equal("operation release 1.1.0: records the release build as canceled", Assert.Single(notices[0].Signatures).Describe());
        Assert.Equal("Signed 1 of 1.", notices[^1].Text);
        Assert.Equal(1, SignedSince(f, before, device));
    }

    [Fact]
    public void AnIntentWithoutAReceiptIsObservedWithThreePromptsAndAWithdrawnDraftsAbsenceWithOne()
    {
        using var f = new HistoryTriggerTests.Fixture();
        // The release flow stamps an uncertainty and an observation from the wall clock, so this runtime keeps it. The fixture stamps
        // its own records in the past instead, so the wall clock is past every record and the admission basis holds (FIX-133).
        f.Records.Estate.SetClock(DateTimeOffset.UtcNow.AddMinutes(-10));
        RecordEnvelope product = f.Records.Add("product", ReleaseLineFixture.ProductBody());
        (FakeReleaseProvider provider, RecordingCustody custody, string device) = PresenceRelease(f);
        Assert.All(f.Api.Session.Load().Records, r => Assert.True(r.AtTime <= DateTimeOffset.UtcNow, $"{r.Type} {r.Id} is stamped {r.At}, past the wall clock."));
        // The person declines the receipt's prompt after the dispatch: the build runs, and the intent has no receipt.
        custody.DeclineAt = 3;
        ReleaseResponse submitted = Submit(f, product, provider);
        Assert.False(submitted.Ok);
        DispatchRequest dispatchedBuild = Assert.Single(provider.Dispatches);
        Assert.Equal("not-started", EstateModel.BodyString(Assert.Single(f.Api.Session.Load().Current("operation")), "status"));
        const string runId = "1000";
        provider.CompleteRun(dispatchedBuild.Destination, runId, success: true, dispatchedBuild.Inputs["version"]);
        f.Api.Providers.Register(new ReconciledPresenceRelease(provider, dispatchedBuild, runId));
        List<PresenceNotice> asked = NewestAtEachSignature(custody, f.Api);
        HashSet<string> before = [.. f.Api.Session.Load().Records.Select(r => r.Id)];
        long start = f.Api.PresencePrompts(new()).Cursor;

        // The observation records the uncertainty first, then the build observed finished and the candidate: 3 prompts, announced together.
        ReleaseResponse candidate = f.Api.ReleaseObserve(new("1.1.0", "Example/widget", f.Records.Estate.OperatorId, [], [], "unsigned developer build", Product: product.Id));

        Assert.True(candidate.Candidate is not null, candidate.Message);
        Assert.Single(provider.Dispatches);
        IReadOnlyList<PresenceNotice> notices = Since(f.Api, start);
        AssertAnnouncedBeforeAsked(notices, asked);
        Assert.Equal(["announced", "prompt", "prompt", "prompt", "finished"], notices.Select(n => n.Kind));
        Assert.Equal(
        [
            "operation release 1.1.0: records the release build as uncertain, to be observed before any retry",
            "operation release 1.1.0: records the release build as observed finished",
            "release 1.1.0: records the release candidate for your acceptance",
        ], notices[0].Signatures.Select(s => s.Describe()));
        Assert.Equal("Signed 3 of 3.", notices[^1].Text);
        Assert.Equal(3, SignedSince(f, before, device));

        // The operator withdraws the candidate, deletes its draft and records the deletion's dispatch; observing the draft's absence
        // then signs one record.
        RecordEnvelope recorded = f.Api.Session.Load().ById[candidate.Candidate!.Id];
        ReleaseResponse withdrawn = f.Api.ReleaseWithdraw(new(recorded.Id, f.Records.Estate.OperatorId, recorded.ComputedHash, provider.Provider, "The candidate is replaced."));
        Assert.True(withdrawn.Ok, withdrawn.Message);
        RecordEnvelope deletion = f.Api.Session.Load().ById[withdrawn.Operation!.Id];
        JsonObject dispatched = PolicyFixture.Body(deletion);
        dispatched["status"] = "dispatched";
        f.Records.Estate.SetClock(deletion.AtTime.AddSeconds(-1));
        dispatched["dispatchedAt"] = RecordParser.FormatTimestamp(deletion.AtTime);
        f.Records.Add("operation", dispatched, subject: deletion.Subject, supersedes: deletion.Id);
        provider.DeleteDraft("Example/widget", "v1.1.0");
        asked.Clear();
        before = [.. f.Api.Session.Load().Records.Select(r => r.Id)];
        start = f.Api.PresencePrompts(new()).Cursor;

        ReleaseResponse absent = f.Api.ReleaseObserve(new ReleaseObserveRequest("1.1.0", null, f.Records.Estate.OperatorId) { Withdrawal = withdrawn.Operation.Id });

        Assert.True(absent.Ok, absent.Message);
        Assert.Equal("observed-success", absent.Status);
        IReadOnlyList<PresenceNotice> observed = Since(f.Api, start);
        AssertAnnouncedBeforeAsked(observed, asked);
        Assert.Equal(["announced", "prompt", "finished"], observed.Select(n => n.Kind));
        Assert.Equal("Signed 1 of 1.", observed[^1].Text);
        Assert.Equal(1, SignedSince(f, before, device));
    }

    private sealed class ReconciledPresenceRelease(FakeReleaseProvider provider, DispatchRequest dispatched, string runId) : IReleaseProvider
    {
        public string Provider => provider.Provider;
        public ProviderDescriptor Descriptor => provider.Descriptor;

        public DispatchReceipt Dispatch(DispatchRequest request) => provider.Dispatch(request);

        public RunObservation? ObserveRun(string destination, string id) => provider.ObserveRun(destination, id);

        public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings) =>
            provider.ObserveRelease(destination, tag, settings);

        public ReleaseDispatchObservation? ObserveDispatch(DispatchRequest request)
        {
            if (request.Destination != dispatched.Destination || request.ExpectedCommit != dispatched.ExpectedCommit
                || !SameValues(request.Settings, dispatched.Settings) || !SameValues(request.Inputs, dispatched.Inputs))
                return null;

            return provider.ObserveRun(dispatched.Destination, runId) is { } run
                && provider.ObserveRelease(dispatched.Destination, "v" + dispatched.Inputs["version"], dispatched.Settings) is { } draft
                ? new(run, draft) : null;
        }

        public string ManualPublicationCommand(string destination, string tag, string channel) =>
            provider.ManualPublicationCommand(destination, tag, channel);

        public string ManualPublicationCommand(string destination, string tag) => provider.ManualPublicationCommand(destination, tag);

        public byte[]? ReadAsset(string destination, string tag, string name) => provider.ReadAsset(destination, tag, name);

        private static bool SameValues(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right) =>
            left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out string? value) && pair.Value == value);
    }

    private static ReleaseResponse Submit(HistoryTriggerTests.Fixture f, RecordEnvelope product, FakeReleaseProvider provider) =>
        f.Api.ReleaseSubmit(new(product.Id, "1.1.0", "Example/widget", f.Records.Estate.OperatorId,
            Provider: provider.Provider, Commit: provider.HeadSha, Expected: product.ComputedHash) { ClientBuild = EstateService.Version });

    // A submission stopped before its dispatch because no device that signed its intent may sign now: the checkpoint and the intent
    // were asked for, the revised path asks for nothing more, and the action says it signed all it finally announced.
    private static void AssertNothingMoreAsked(IReadOnlyList<PresenceNotice> notices, RecordingCustody custody)
    {
        Assert.Equal(["announced", "prompt", "prompt", "revised", "finished"], notices.Select(n => n.Kind));
        Assert.Equal("release submit 1.1.0 now needs 2 signatures in all, because the admission changed before dispatch and no device here may sign the intent's cancellation; it asks for no more.", notices[3].Text);
        Assert.Equal("Signed 2 of 2.", notices[^1].Text);
        Assert.Equal(2, custody.Reasons.Count);
    }

    // The records written since a set of identities that the device signed.
    private static int SignedSince(HistoryTriggerTests.Fixture f, HashSet<string> before, string device) =>
        f.Api.Session.Load().Records.Count(r => !before.Contains(r.Id) && r.Signatures.Any(s => s.Device == device));

    // A release source and provider for Example/widget, and the operator signing here only with a device recorded as needing presence,
    // held by the recording stand-in for its custody.
    private static (FakeReleaseProvider Provider, RecordingCustody Custody, string Device) PresenceRelease(HistoryTriggerTests.Fixture f)
    {
        var provider = new FakeReleaseProvider();
        f.Api.Providers = new ProviderRegistry();
        f.Api.Providers.Register(provider);
        ReleaseGateSource.Prepare(f.Api, "Example/widget", provider.HeadSha);
        string device = f.PresenceDevice(f.Records.Estate.OperatorId);
        f.ForgetOperatorDevice();
        var custody = new RecordingCustody(VericairnHome.Path());
        f.Api.KeyStores = [custody];
        return (provider, custody, device);
    }

    // A controlled clock at a whole second a minute past the wall clock, and so past every record the fixture has written, whose own
    // clock runs at most a second ahead of the wall clock.
    private static HeldClock MinuteAhead() => new(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeSeconds()));

    // The runtime reads its policy time, and the provider stamps its receipts and observations, from the one controlled clock.
    private static void Hold(HistoryTriggerTests.Fixture f, FakeReleaseProvider provider, HeldClock clock)
    {
        f.Api.PolicyClock = clock;
        provider.Now = () => clock.Now;
    }

    // The newest notice the runtime had published as custody was asked for each signature.
    private static List<PresenceNotice> NewestAtEachSignature(RecordingCustody custody, EstateService api)
    {
        var newest = new List<PresenceNotice>();
        custody.BeforeSigning = _ => newest.Add(Since(api, 0)[^1]);
        return newest;
    }

    // Read in order, the notices hold every prompt to what was announced before it: each names the signature announced at its place,
    // by the announcement or by a later addition or revision, and states the count announced by then. Custody was asked for each
    // signature only once its prompt was the newest notice.
    private static void AssertAnnouncedBeforeAsked(IReadOnlyList<PresenceNotice> notices, IReadOnlyList<PresenceNotice> newestAtSignature)
    {
        List<PresenceSignature> plan = [];
        int prompts = 0;
        foreach (PresenceNotice notice in notices)
        {
            switch (notice.Kind)
            {
                case "announced":
                    Assert.Equal(0, prompts);
                    plan = [.. notice.Signatures];
                    break;
                case "added":
                    plan.InsertRange(prompts, notice.Signatures);
                    break;
                case "revised":
                    plan.RemoveRange(prompts, plan.Count - prompts);
                    plan.AddRange(notice.Signatures);
                    break;
                case "prompt":
                    prompts++;
                    Assert.Equal(prompts, notice.Index);
                    Assert.True(prompts <= plan.Count, "Asked before it was announced: " + notice.Text);
                    Assert.Equal(plan[prompts - 1], Assert.Single(notice.Signatures));
                    break;
            }

            Assert.Equal(plan.Count, notice.Count);
        }

        Assert.Equal(notices.Where(n => n.Kind == "prompt").Select(n => n.Sequence), newestAtSignature.Select(n => n.Sequence));
    }

    // The operator's file device stated as needing presence, its key held by a recording stand-in for the custody that would ask.
    private static RecordingCustody Presence(OperatorCloseFixture f)
    {
        var custody = new RecordingCustody(VericairnHome.Path());
        f.Api.KeyStores = [custody];
        f.Api.PresenceRequired = device => device == f.Device;
        return custody;
    }

    private static IReadOnlyList<PresenceNotice> Since(EstateService api, long start) => api.PresencePrompts(new(start)).Notices;
}
