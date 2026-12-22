// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.History;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Objects;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public class ReleasePublicationTimingTests
{
    private const string Version = "1.0.0";
    private const string Repository = "Example/example";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACurrentHolderCanObserveAgainWhenTheEarlyPublishActLapses(bool originalAct)
    {
        using var run = new FlowFixture(PublicationFlow(), run: false, roster: false);
        string op = run.Estate.OperatorId;
        run.Estate.AdmitFileSigner(issuer: run.Policies.OperatorSigner);
        var operatorBody = new JsonObject { ["kind"] = "human", ["name"] = "Temporary operator", ["roles"] = new JsonArray("operator") };
        RecordEnvelope formerHolder = run.Add("principal", operatorBody);
        var formerSigner = run.Policies.AdmitSigner(formerHolder.Id);
        foreach (string publisher in new[] { run.Estate.BuilderId, formerHolder.Id })
        {
            run.Add("authority", new JsonObject
            {
                ["grantee"] = publisher, ["scope"] = new JsonArray("local-engineering"), ["reserved"] = new JsonArray("publication"),
                ["conditions"] = new JsonArray(), ["basis"] = run.Policies.Decision.Id,
            });
        }

        RecordEnvelope product = run.Add("product", ReleaseLineFixture.ProductBody());
        DateTimeOffset dueAt = run.Estate.Clock.AddHours(1);
        var options = new JsonObject { ["when.publish"] = $$$"""{"at":{"time":"{{{RecordParser.FormatTimestamp(dueAt)}}}"}}""" };
        RecordEnvelope goal = run.Add("goal", run.GoalBody(options,
            roles: new JsonArray(FlowFixture.Role("publisher", op)),
            subject: new JsonObject { ["product"] = new JsonObject { ["type"] = "product", ["id"] = product.Id } }));
        run.Add("goal-status", new JsonObject { ["status"] = "active", ["note"] = "Activated for the test." }, subject: goal.Reference);
        Checkpoint(run.Policies, "adoption");

        var provider = new FakeReleaseProvider { Now = () => run.Estate.Clock };
        BuildObserved(run.Policies, product, provider, Version);
        RecordEnvelope candidate = run.Add("release", ReleaseLineFixture.Body(Version), subject: product.Reference);
        run.Add("acceptance", new JsonObject { ["statement"] = "Accept the exact candidate.", ["basis"] = new JsonArray(), ["self"] = true }, subject: candidate.Reference);
        provider.Publish(Repository, "v" + Version);
        ReleaseObservation live = provider.ObserveRelease(Repository, "v" + Version, new Dictionary<string, string>())!;
        JsonObject published = ReleaseFlow.PublishedBody(candidate.Body, live);
        RecordEnvelope release = originalAct
            ? run.Estate.Add("release", formerHolder.Id, published.ToJsonString(), product.Reference, candidate.Id, signer: formerSigner)
            : run.Add("release", published, builder: true, subject: product.Reference, supersedes: candidate.Id);
        RecordEnvelope earlyAct = originalAct ? release : run.Estate.Add("observation", formerHolder.Id, new JsonObject
        {
            ["kind"] = "release", ["asOf"] = RecordParser.FormatTimestamp(run.Estate.Clock), ["summary"] = "Observed the existing publication.",
            ["facts"] = new JsonObject { ["event"] = "publication-reobserved", ["publishedAt"] = live.PublishedAt, ["url"] = live.Url },
            ["limitations"] = new JsonArray(),
        }.ToJsonString(), release.Reference, signer: formerSigner);
        Checkpoint(run.Policies, "manual");
        run.Policies.AssertValid();

        var observe = new ReleaseObserveRequest(Version, Repository, op, Provider: provider.Provider);
        using EstateService api = EstateService.Open(run.Estate.Root);
        api.Providers = new ProviderRegistry();
        api.Providers.Register(provider);
        api.PolicyClock = new WorkerClock(run.Estate.Clock);
        FlowPosition.StepInstance armed = Step(run.Estate.Load(), goal, run.Estate.Clock);
        Assert.Equal(("blocked", dueAt), (armed.State, armed.Due!.At));
        Assert.StartsWith("armed:", armed.Reasons[0], StringComparison.Ordinal);
        Assert.Contains("nothing to observe", api.ReleaseObserve(observe).Message, StringComparison.Ordinal);

        // Signed history retains the early act. Its author loses the role before the due instant.
        operatorBody["roles"] = new JsonArray("contributor");
        run.Add("principal", operatorBody, supersedes: formerHolder.Id);
        run.Policies.AssertValid();
        EstateModel before = run.Estate.Load();
        Assert.True(FlowPosition.IsReservedAct(before, earlyAct));
        Assert.False(FlowPosition.HoldsReservedAct(before, formerHolder.Id));
        Assert.Equal("stopped", Step(before, goal, dueAt).State);

        api.PolicyClock = TimeProvider.System;
        ReleaseResponse recovered = api.ReleaseObserve(observe);
        Assert.True(recovered.Ok, recovered.Message);
        Assert.Contains("observed published again", recovered.Message, StringComparison.Ordinal);
        EstateModel after = run.Estate.Load();
        Assert.Equal(release.Reference, Assert.Single(after.Current("release")).Reference);
        RecordEnvelope replacement = Assert.Single(after.About(release.Id, "observation"), record => record.By == op);
        Assert.Equal(release.Reference, replacement.Subject);
        FlowPosition.StepInstance done = Step(after, goal, replacement.AtTime);
        Assert.Equal(("done", replacement.AtTime), (done.State, done.DoneAt));
        IReadOnlyList<RecordReference> read = Assert.Single(done.Done).Verdict.Read;
        Assert.Contains(replacement.Reference, read);
        if (!originalAct) Assert.DoesNotContain(earlyAct.Reference, read);
        Assert.Contains("nothing to observe", api.ReleaseObserve(observe).Message, StringComparison.Ordinal);
        Assert.Equal(originalAct ? 1 : 2, run.Estate.Load().About(release.Id, "observation").Count());
        run.Policies.AssertValid();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACurrentHolderCanRecoverAfterALiveConfirmedStepSetsTheDueTime(bool estateChanges)
    {
        using var fixture = new ReleaseCommitVerificationFixture();
        ReleaseFlowFixture run = fixture.Run;
        TestEstate estate = run.Estate;
        string version = ReleaseFlowFixture.Version;
        string op = estate.OperatorId;
        estate.AdmitFileSigner(issuer: run.Records.OperatorSigner);
        var formerBody = new JsonObject { ["kind"] = "human", ["name"] = "Temporary operator", ["roles"] = new JsonArray("operator") };
        RecordEnvelope former = run.Add("principal", formerBody);
        var formerSigner = run.Records.AdmitSigner(former.Id);
        run.Add("authority", new JsonObject
        {
            ["grantee"] = former.Id, ["scope"] = new JsonArray("local-engineering"), ["reserved"] = new JsonArray("publication"),
            ["conditions"] = new JsonArray(), ["basis"] = run.Records.Decision.Id,
        });
        RecordEnvelope goal = run.Revise(version, new JsonObject { ["when.publish"] = """{"delay":{"after":"PT2H","from":"release-commit"}}""" });
        run.Activate();
        Checkpoint(run.Records, "adoption");

        RecordEnvelope verification = fixture.VerifyCi();
        var provider = new FakeReleaseProvider { Now = () => estate.Clock, HeadSha = ReleaseCommitVerificationFixture.Commit };
        BuildObserved(run.Records, run.Product, provider, version);
        RecordEnvelope candidate = run.Candidate();
        run.Accept(candidate, run.ReleaseReview(candidate).Id);
        string tag = "v" + version;
        provider.Publish(Repository, tag);
        ReleaseObservation live = provider.ObserveRelease(Repository, tag, new Dictionary<string, string>())!;
        RecordEnvelope release = run.Add("release", ReleaseFlow.PublishedBody(candidate.Body, live), builder: true, subject: run.Product.Reference, supersedes: candidate.Id);
        RecordEnvelope earlyAct = estate.Add("observation", former.Id, new JsonObject
        {
            ["kind"] = "release", ["asOf"] = RecordParser.FormatTimestamp(estate.Clock), ["summary"] = "Observed the existing publication.",
            ["facts"] = new JsonObject { ["event"] = "publication-reobserved", ["publishedAt"] = live.PublishedAt, ["url"] = live.Url },
            ["limitations"] = new JsonArray(),
        }.ToJsonString(), release.Reference, signer: formerSigner);
        Checkpoint(run.Records, "manual");
        run.AssertValid();

        using EstateService api = EstateService.Open(estate.Root);
        api.Providers = new ProviderRegistry();
        api.Providers.Register(provider);
        Action? duringConfirmation = null;
        api.Providers.RegisterEvidenceMatcher(SoftwareReleaseVerification.CiEvidenceMatcher, (record, _, _) =>
        {
            Assert.Equal(verification.Reference, record.Reference);
            duringConfirmation?.Invoke();
            return new EvidenceMatch(verification.AtTime);
        });

        FlowPosition.Position Position(DateTimeOffset at) => FlowPosition.Derive(api.Session.JudgeAfresh().Model, goal, at);
        var observe = new ReleaseObserveRequest(version, Repository, op, Provider: provider.Provider);
        api.PolicyClock = new WorkerClock(estate.Clock);
        FlowPosition.Position beforeDue = Position(estate.Clock);
        FlowPosition.StepInstance commit = Assert.Single(beforeDue.Steps, step => step.Step.Key == "release-commit");
        Assert.Equal("done", commit.State);
        DateTimeOffset dueAt = commit.DoneAt!.Value.AddHours(2);
        FlowPosition.StepInstance armed = Assert.Single(beforeDue.Steps, step => step.Step.Key == "publish");
        Assert.Equal(("blocked", dueAt), (armed.State, armed.Due!.At));
        Assert.StartsWith("armed:", armed.Reasons[0], StringComparison.Ordinal);
        Assert.Contains("nothing to observe", api.ReleaseObserve(observe).Message, StringComparison.Ordinal);

        formerBody["roles"] = new JsonArray("contributor");
        run.Add("principal", formerBody, supersedes: former.Id);
        run.AssertValid();
        FlowPosition.StepInstance stopped = Assert.Single(Position(dueAt).Steps, step => step.Step.Key == "publish");
        Assert.Equal(("stopped", dueAt), (stopped.State, stopped.ReservedActDueAt));
        Assert.True(FlowPosition.IsReservedAct(estate.Load(), earlyAct));
        Assert.False(FlowPosition.HoldsReservedAct(estate.Load(), former.Id));
        api.PolicyClock = TimeProvider.System;
        if (estateChanges)
        {
            duringConfirmation = () =>
            {
                Assert.False(api.Session.WriteLock!.Entered);
                duringConfirmation = null;
                run.Add("decision", run.Records.DecisionBody());
            };
            ReleaseResponse changed = api.ReleaseObserve(observe);
            Assert.Equal("conflict", changed.Problem?.Code);
            Assert.Single(estate.Load().About(release.Id, "observation"));
        }

        ReleaseResponse recovered = api.ReleaseObserve(observe);
        Assert.True(recovered.Ok, recovered.Message);
        Assert.Contains("observed published again", recovered.Message, StringComparison.Ordinal);
        RecordEnvelope replacement = Assert.Single(estate.Load().About(release.Id, "observation"), record => record.By == op);
        Assert.Equal(release.Reference, replacement.Subject);
        FlowPosition.StepInstance done = Assert.Single(Position(replacement.AtTime).Steps, step => step.Step.Key == "publish");
        Assert.Equal(("done", replacement.AtTime), (done.State, done.DoneAt));
        IReadOnlyList<RecordReference> read = Assert.Single(done.Done).Verdict.Read;
        Assert.Contains(replacement.Reference, read);
        Assert.DoesNotContain(earlyAct.Reference, read);
        Assert.Contains("nothing to observe", api.ReleaseObserve(observe).Message, StringComparison.Ordinal);
        Assert.Equal(2, estate.Load().About(release.Id, "observation").Count());
        run.AssertValid();
    }

    private static void BuildObserved(PolicyFixture run, RecordEnvelope product, FakeReleaseProvider provider, string version)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal) { ["repository"] = Repository };
        RecordEnvelope intent = run.Add("operation", ReleaseFlow.IntentBody(provider.Provider, Repository, settings, version, product.Id), subject: product.Reference);
        DispatchReceipt dispatched = provider.Dispatch(new(Repository, settings, new Dictionary<string, string> { ["version"] = version }));
        RecordEnvelope operation = run.Add("operation", ReleaseFlow.AfterDispatch(intent.Body, dispatched), subject: product.Reference, supersedes: intent.Id);
        provider.CompleteRun(Repository, dispatched.RunId!, true, version);
        ReleaseObservation draft = provider.ObserveRelease(Repository, "v" + version, settings)!;
        run.Add("operation", ReleaseFlow.AfterObservation(operation.Body, provider.ObserveRun(Repository, dispatched.RunId!), draft, version, ReleaseProfile.None, "SHA256SUMS"),
            subject: product.Reference, supersedes: operation.Id);
    }

    private static FlowPosition.StepInstance Step(EstateModel model, RecordEnvelope goal, DateTimeOffset at) =>
        Assert.Single(FlowPosition.Derive(model, goal, at).Steps, step => step.Step.Key == "publish");

    private static void Checkpoint(PolicyFixture run, string trigger)
    {
        EstateModel model = run.Estate.Load();
        CheckpointDraft draft = SignedHistory.Prepare(model, trigger, trigger == "adoption" ? model.Records.Where(record => record.Signatures.Count == 0) : null);
        var store = new FileObjectStore(Path.Combine(run.Estate.Root, EstateLayout.ObjectsDirectory));
        foreach (byte[] bytes in draft.Objects) store.Put(bytes);
        run.Estate.Add("history-checkpoint", run.Estate.OperatorId, draft.Body.GetRawText(), signer: run.OperatorSigner);
    }

    private static JsonObject PublicationFlow() => JsonNode.Parse("""
        {
          "format": "vericairn.template/1", "kind": "flow", "id": "example/timed-publication", "version": "1.0.0",
          "purpose": "Observe a publication with a configurable due time.",
          "subject": { "summary": "a product", "fields": [{ "name": "product", "type": "record", "recordType": "product" }] },
          "roles": [{ "id": "publisher", "holder": "person", "brief": "Publish the release." }],
          "never": ["Publish without an operator."],
          "steps": [{
            "key": "publish", "title": "Observe publication", "kind": "operation", "role": "publisher", "required": true, "reserved": "publish",
            "action": "example-provider publish --product {subject.product}",
            "done": [{ "type": "release", "subject": "{subject.product}", "fields": { "version": "1.0.0", "status": "published" } }],
            "recovery": "Observe the same publication again."
          }]
        }
        """)!.AsObject();
}
