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
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Tests;

public class ReleasePublicationTimingTests
{
    private const string Version = "1.0.0";
    private const string Repository = "Example/example";

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, "estate")]
    [InlineData(false, "authorization")]
    [InlineData(false, "holder")]
    [InlineData(false, "release")]
    [InlineData(false, "provider")]
    public void ACurrentHolderCanObserveAgainWhenTheEarlyPublishActLapses(bool originalAct, string? changeDuringSigning)
    {
        using var run = new FlowFixture(PublicationFlow(), run: false, roster: false);
        RecordEnvelope? actingHolder = changeDuringSigning == "holder" ? run.Add("principal", new JsonObject
        {
            ["kind"] = "human", ["name"] = "Current publisher", ["roles"] = new JsonArray("operator"),
        }) : null;
        // The current operator observes. The flow can put its publication to another person with the operator role.
        string op = run.Estate.OperatorId;
        var signer = run.Estate.AdmitFileSigner(op, issuer: run.Policies.OperatorSigner);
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
            roles: new JsonArray(FlowFixture.Role("publisher", actingHolder?.Id ?? op)),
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
        bool authorized = true;
        bool checkedAuthorizationUnderLock = false;
        using var request = changeDuringSigning == "authorization"
            ? api.ForDeviceRequest(signer.DeviceId, EstateModel.BodyString(before.ById[signer.DeviceId], "publicKey")!, null, null, () =>
            {
                if (!authorized && api.Session.WriteLock!.Held) checkedAuthorizationUnderLock = true;
                return authorized;
            })
            : null;
        (ReleaseResponse recovered, Inventory beforeStore) = ObserveDuringSigning(api, run.Estate, observe, () =>
        {
            switch (changeDuringSigning)
            {
                case "estate":
                    run.Add("decision", run.Policies.DecisionBody());
                    break;
                case "authorization":
                    authorized = false;
                    break;
                case "holder":
                    run.Add("principal", new JsonObject
                    {
                        ["kind"] = "human", ["name"] = "Current publisher", ["roles"] = new JsonArray("contributor"),
                    }, supersedes: actingHolder!.Id);
                    Assert.False(FlowPosition.HoldsReservedAct(run.Estate.Load(), actingHolder.Id));
                    break;
                case "release":
                    JsonObject withdrawn = PolicyFixture.Body(release);
                    withdrawn["status"] = "withdrawn";
                    run.Add("release", withdrawn, subject: product.Reference, supersedes: release.Id);
                    Assert.False(run.Estate.Load().IsCurrent(release));
                    break;
                case "provider":
                    provider.Now = () => run.Estate.Clock.AddMinutes(1);
                    provider.Publish(Repository, "v" + Version);
                    break;
            }
        });
        if (changeDuringSigning is not null)
        {
            string reason = changeDuringSigning switch
            {
                "authorization" => "access token is no longer valid",
                "provider" => "publication",
                _ => changeDuringSigning,
            };
            AssertRefusedWithoutStorage(api, run.Estate, recovered, beforeStore, reason);
            if (changeDuringSigning == "authorization") Assert.True(checkedAuthorizationUnderLock);
            return;
        }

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
    [InlineData("stable")]
    [InlineData("estate-during-confirmation")]
    [InlineData("lock-during-signing")]
    [InlineData("confirmation-during-signing")]
    public void ACurrentHolderCanRecoverAfterALiveConfirmedStepSetsTheDueTime(string scenario)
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
        // With only the builder's observation, revision 2 reaches signing even though it cannot derive the live due time.
        RecordEnvelope? earlyAct = scenario == "lock-during-signing" ? null : estate.Add("observation", former.Id, new JsonObject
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
        bool confirmationAvailable = true;
        api.Providers.RegisterEvidenceMatcher(SoftwareReleaseVerification.CiEvidenceMatcher, (record, _, _) =>
        {
            Assert.Equal(verification.Reference, record.Reference);
            duringConfirmation?.Invoke();
            return confirmationAvailable ? new EvidenceMatch(verification.AtTime) : new EvidenceMatch(null, "The test confirmation is unavailable.");
        });

        FlowPosition.Position Position(DateTimeOffset at) => FlowPosition.Derive(api.Session.JudgeAfresh().Model, goal, at);
        var observe = new ReleaseObserveRequest(version, Repository, op, Provider: provider.Provider);
        api.PolicyClock = new WorkerClock(estate.Clock);
        FlowPosition.Position beforeDue = Position(estate.Clock);
        FlowPosition.StepInstance commit = Assert.Single(beforeDue.Steps, step => step.Step.Key == "release-commit");
        Assert.Equal("done", commit.State);
        DateTimeOffset dueAt = commit.DoneAt!.Value.AddHours(2);
        if (earlyAct is not null)
        {
            FlowPosition.StepInstance armed = Assert.Single(beforeDue.Steps, step => step.Step.Key == "publish");
            Assert.Equal(("blocked", dueAt), (armed.State, armed.Due!.At));
            Assert.StartsWith("armed:", armed.Reasons[0], StringComparison.Ordinal);
            Assert.Contains("nothing to observe", api.ReleaseObserve(observe).Message, StringComparison.Ordinal);
        }

        formerBody["roles"] = new JsonArray("contributor");
        run.Add("principal", formerBody, supersedes: former.Id);
        run.AssertValid();
        FlowPosition.StepInstance stopped = Assert.Single(Position(dueAt).Steps, step => step.Step.Key == "publish");
        Assert.Equal(("stopped", dueAt), (stopped.State, stopped.ReservedActDueAt));
        if (earlyAct is not null) Assert.True(FlowPosition.IsReservedAct(estate.Load(), earlyAct));
        Assert.False(FlowPosition.HoldsReservedAct(estate.Load(), former.Id));
        api.PolicyClock = TimeProvider.System;
        if (scenario == "estate-during-confirmation")
        {
            Inventory? beforeStore = null;
            duringConfirmation = () =>
            {
                Assert.False(api.Session.WriteLock!.Entered);
                duringConfirmation = null;
                run.Add("decision", run.Records.DecisionBody());
                beforeStore = ReadInventory(api, estate);
            };
            ReleaseResponse changed = api.ReleaseObserve(observe);
            Assert.Equal("conflict", changed.Problem?.Code);
            AssertRefusedWithoutStorage(api, estate, changed, Assert.IsType<Inventory>(beforeStore), "estate");
            Assert.Single(estate.Load().About(release.Id, "observation"));
        }

        bool changesDuringSigning = scenario == "confirmation-during-signing";
        (ReleaseResponse recovered, Inventory? beforeWrite) = scenario is "lock-during-signing" or "confirmation-during-signing"
            ? ObserveDuringSigning(api, estate, observe, changesDuringSigning ? () => confirmationAvailable = false : null)
            : (api.ReleaseObserve(observe), null);
        if (changesDuringSigning)
        {
            AssertRefusedWithoutStorage(api, estate, recovered, Assert.IsType<Inventory>(beforeWrite), "confirmation");
            return;
        }

        Assert.True(recovered.Ok, recovered.Message);
        Assert.Contains("observed published again", recovered.Message, StringComparison.Ordinal);
        RecordEnvelope replacement = Assert.Single(estate.Load().About(release.Id, "observation"), record => record.By == op);
        Assert.Equal(release.Reference, replacement.Subject);
        FlowPosition.StepInstance done = Assert.Single(Position(replacement.AtTime).Steps, step => step.Step.Key == "publish");
        Assert.Equal(("done", replacement.AtTime), (done.State, done.DoneAt));
        IReadOnlyList<RecordReference> read = Assert.Single(done.Done).Verdict.Read;
        Assert.Contains(replacement.Reference, read);
        if (earlyAct is not null) Assert.DoesNotContain(earlyAct.Reference, read);
        Assert.Contains("nothing to observe", api.ReleaseObserve(observe).Message, StringComparison.Ordinal);
        Assert.Equal(earlyAct is null ? 1 : 2, estate.Load().About(release.Id, "observation").Count());
        run.AssertValid();
    }

    private static (ReleaseResponse Response, Inventory BeforeStore) ObserveDuringSigning(
        EstateService api, TestEstate estate, ReleaseObserveRequest request, Action? change = null)
    {
        string home = Directory.CreateTempSubdirectory("vc-observe-").FullName;
        try
        {
            using EstateService writer = EstateService.Open(estate.Root, null, home);
            Assert.NotEqual(api.Session.Live.Path, writer.Session.Live.Path);
            writer.Session.WriteLock!.Wait = TimeSpan.FromMilliseconds(300);
            Inventory? beforeStore = null;
            api.BeforeSigningRecord = () =>
            {
                // The observation signs first. An ordinary interval checkpoint may sign during storage.
                api.BeforeSigningRecord = null;
                WorkingTreeLock.Hold? hold = null;
                Assert.Null(Record.Exception(() => { hold = writer.Session.HoldWriteLock(); }));
                using var writerHold = hold;
                change?.Invoke();
                beforeStore = ReadInventory(writer, estate);
            };
            ReleaseResponse response = api.ReleaseObserve(request);
            return (response, Assert.IsType<Inventory>(beforeStore));
        }
        finally
        {
            api.BeforeSigningRecord = null;
            TestDirectoryCleanup.Delete(home);
        }
    }

    private sealed record Inventory(string[] Objects, RecordReference[] Records);

    private static Inventory ReadInventory(EstateService api, TestEstate estate) =>
        new(api.Objects().Select(row => row.Hash).Order(StringComparer.Ordinal).ToArray(),
            estate.Load().Records.OrderBy(record => record.Id, StringComparer.Ordinal).Select(record => record.Reference).ToArray());

    private static void AssertRefusedWithoutStorage(EstateService api, TestEstate estate, ReleaseResponse response,
        Inventory beforeStore, string reason)
    {
        Assert.False(response.Ok, response.Message);
        Assert.NotNull(response.Problem);
        Assert.Contains(reason, response.Problem.Message, StringComparison.OrdinalIgnoreCase);
        Inventory afterRefusal = ReadInventory(api, estate);
        Assert.Equal(beforeStore.Objects, afterRefusal.Objects);
        Assert.Equal(beforeStore.Records, afterRefusal.Records);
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
