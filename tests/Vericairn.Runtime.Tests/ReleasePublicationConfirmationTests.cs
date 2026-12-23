// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.History;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public class ReleasePublicationConfirmationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecoveryHasItsOwnConfirmationTimeWhenTheOlderReleaseIsSlow(bool olderUnavailable)
    {
        using var fixture = new ConfirmationFixture();
        fixture.ConfirmOlder = (record, cancellation) =>
        {
            // Both provider outcomes arrive after the older release's confirmation deadline.
            if (!cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(12)))
                throw new TimeoutException("The older release's confirmation deadline was not applied.");
            return new EvidenceMatch(record.AtTime);
        };
        fixture.OlderUnavailable = olderUnavailable;

        ReleaseResponse recovered = fixture.Api.ReleaseObserve(fixture.Request);
        Assert.True(recovered.Ok, recovered.Message);
        Assert.Contains("observed published again", recovered.Message, StringComparison.Ordinal);
        EstateModel after = fixture.Estate.Load();
        RecordEnvelope replacement = Assert.Single(after.About(fixture.Published.Id, "observation"),
            record => record.By == fixture.Request.By);
        Assert.Equal(fixture.Published.Reference, replacement.Subject);
        Assert.True(after.IsCurrent(fixture.Published));

        fixture.ConfirmOlder = null;
        FlowPosition.StepInstance done = fixture.Step(fixture.Target, "publish", replacement.AtTime);
        Assert.Equal(("done", replacement.AtTime), (done.State, done.DoneAt));
        Assert.Contains(replacement.Reference, Assert.Single(done.Done).Verdict.Read);
    }

    [Fact]
    public void RecoveryReportsUnavailableConfirmationOfItsOwnDueTime()
    {
        using var fixture = new ConfirmationFixture();
        fixture.TargetUnavailable = true;
        RecordReference[] records = fixture.Estate.Load().Records.Select(record => record.Reference).ToArray();
        string[] objects = fixture.Api.Session.Objects.List().Order(StringComparer.Ordinal).ToArray();

        ReleaseResponse refused = fixture.Api.ReleaseObserve(fixture.Request);

        Assert.Equal(records, fixture.Estate.Load().Records.Select(record => record.Reference).ToArray());
        Assert.Equal(objects, fixture.Api.Session.Objects.List().Order(StringComparer.Ordinal).ToArray());
        Assert.False(refused.Ok, refused.Message);
        Assert.Contains("confirmation", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("unavailable", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ConfirmationFixture : IDisposable
    {
        private const string OlderVersion = "1.1.0";
        private const string Version = ReleaseFlowFixture.Version;
        private const string Repository = ReleaseFlowFixture.Repository;

        private readonly ReleaseCommitVerificationFixture fixture = new();
        private ReleaseFlowFixture Run => fixture.Run;

        internal TestEstate Estate => Run.Estate;
        internal EstateService Api { get; }
        internal ReleaseObserveRequest Request { get; }
        internal RecordEnvelope Published { get; }
        internal RecordEnvelope Target { get; }
        internal Func<RecordEnvelope, CancellationToken, EvidenceMatch>? ConfirmOlder { get; set; }
        internal bool OlderUnavailable { get; set; }
        internal bool TargetUnavailable { get; set; }

        internal ConfirmationFixture()
        {
            string olderCommit = new('b', 40);
            RecordEnvelope older = OlderGoal(olderCommit);
            RecordEnvelope olderVerification = fixture.VerifyCi(commit: olderCommit, configure: body =>
            {
                body["environment"]!["runId"] = "41";
                body["environment"]!["runUrl"] = "https://github.com/example/example/actions/runs/41";
                body["evidence"]![0]!["location"] = "https://github.com/example/example/actions/runs/41";
            });
            RecordEnvelope targetVerification = fixture.VerifyCi();
            Target = Run.Revise(Version, new JsonObject { ["when.publish"] = """{"delay":{"after":"PT2H","from":"release-commit"}}""" });
            Run.Activate();

            string op = Estate.OperatorId;
            Estate.AdmitFileSigner(issuer: Run.Records.OperatorSigner);
            var formerBody = new JsonObject { ["kind"] = "human", ["name"] = "Temporary operator", ["roles"] = new JsonArray("operator") };
            RecordEnvelope former = Run.Add("principal", formerBody);
            var formerSigner = Run.Records.AdmitSigner(former.Id);
            Run.Add("authority", new JsonObject
            {
                ["grantee"] = former.Id, ["scope"] = new JsonArray("local-engineering"), ["reserved"] = new JsonArray("publication"),
                ["conditions"] = new JsonArray(), ["basis"] = Run.Records.Decision.Id,
            });
            Checkpoint("adoption");

            var provider = new FakeReleaseProvider { Now = () => Estate.Clock, HeadSha = olderCommit };
            BuildObserved(provider, OlderVersion);
            Run.Candidate(OlderVersion);
            provider.HeadSha = ReleaseCommitVerificationFixture.Commit;
            BuildObserved(provider, Version);
            RecordEnvelope candidate = Run.Candidate();
            Run.Accept(candidate, Run.ReleaseReview(candidate).Id);
            string tag = "v" + Version;
            provider.Publish(Repository, tag);
            ReleaseObservation live = provider.ObserveRelease(Repository, tag, new Dictionary<string, string>())!;
            Published = Run.Add("release", ReleaseFlow.PublishedBody(candidate.Body, live), builder: true, subject: Run.Product.Reference, supersedes: candidate.Id);
            Estate.Add("observation", former.Id, new JsonObject
            {
                ["kind"] = "release", ["asOf"] = RecordParser.FormatTimestamp(Estate.Clock), ["summary"] = "Observed the existing publication.",
                ["facts"] = new JsonObject { ["event"] = "publication-reobserved", ["publishedAt"] = live.PublishedAt, ["url"] = live.Url },
                ["limitations"] = new JsonArray(),
            }.ToJsonString(), Published.Reference, signer: formerSigner);
            Checkpoint("manual");

            Request = new ReleaseObserveRequest(Version, Repository, op, Provider: provider.Provider);
            Api = EstateService.Open(Estate.Root);
            Api.Providers = new ProviderRegistry();
            Api.Providers.Register(provider);
            Api.Providers.RegisterEvidenceMatcher(SoftwareReleaseVerification.CiEvidenceMatcher, (record, _, reads) =>
            {
                bool isOlder = record.Id == olderVerification.Id;
                if (!isOlder) Assert.Equal(targetVerification.Reference, record.Reference);
                bool answered = reads.TryRead(record.Id, cancellation => isOlder
                    ? ConfirmOlder?.Invoke(record, cancellation) ?? new EvidenceMatch(record.AtTime)
                    : TargetUnavailable ? new EvidenceMatch(null, "The confirmation source is unavailable.") : new EvidenceMatch(record.AtTime),
                    out EvidenceMatch match);
                if (isOlder && OlderUnavailable)
                    return new EvidenceMatch(null, "The older release's confirmation source is unavailable.");
                return answered ? match : new EvidenceMatch(null, BudgetExpired: true);
            });

            Assert.Collection(Estate.Load().Current("goal").Where(FlowRuns.IsRun),
                goal => Assert.Equal(older.Reference, goal.Reference), goal => Assert.Equal(Target.Reference, goal.Reference));
            Assert.Equal("done", Step(older, "release-commit", Estate.Clock).State);
            Assert.Equal("done", Step(Target, "release-commit", Estate.Clock).State);
            FlowPosition.StepInstance armed = Step(Target, "publish", Estate.Clock);
            Assert.Equal("blocked", armed.State);
            Assert.StartsWith("armed:", armed.Reasons[0], StringComparison.Ordinal);
            DateTimeOffset due = armed.ReservedActDueAt!.Value;

            formerBody["roles"] = new JsonArray("contributor");
            Run.Add("principal", formerBody, supersedes: former.Id);
            Run.AssertValid();
            FlowPosition.StepInstance stopped = Step(Target, "publish", due);
            Assert.Equal(("stopped", due), (stopped.State, stopped.ReservedActDueAt));
        }

        internal FlowPosition.StepInstance Step(RecordEnvelope goal, string step, DateTimeOffset at) =>
            Assert.Single(FlowPosition.Derive(Api.Session.JudgeAfresh().Model, goal, at).Steps, instance => instance.Step.Key == step);

        public void Dispose()
        {
            Api.Dispose();
            fixture.Dispose();
        }

        private RecordEnvelope OlderGoal(string commit)
        {
            JsonObject carrierBody = Run.Order("REL-2", releasePlan: true);
            carrierBody["releasePlan"]!["version"] = OlderVersion;
            RecordEnvelope carrier = Run.Add("work-order", carrierBody);
            JsonObject goalBody = Run.GoalBody(OlderVersion);
            goalBody["completion"]![0]!["record"]!["subject"] = carrier.Id;
            goalBody["plan"]!["workOrders"] = new JsonArray(carrier.Id);
            goalBody["plan"]!["flow"]!["subject"]!["carrier"]!["id"] = carrier.Id;
            RecordEnvelope goal = Run.Add("goal", goalBody);
            Run.Add("goal-status", new JsonObject { ["status"] = "active", ["note"] = "Activated for the test." }, subject: goal.Reference);

            EstateModel model = Estate.Load();
            RecordEnvelope attempt = model.ById[fixture.Result.Subject!.Id];
            RecordEnvelope assignment = model.ById[attempt.Subject!.Id];
            RecordEnvelope olderAssignment = Run.Add("assignment", CopyBody(assignment), subject: carrier.Reference);
            JsonObject attemptBody = CopyBody(attempt);
            attemptBody["startedAt"] = RecordParser.FormatTimestamp(Estate.Clock);
            RecordEnvelope olderAttempt = Run.Add("attempt", attemptBody, builder: true, subject: olderAssignment.Reference);
            JsonObject resultBody = CopyBody(fixture.Result);
            resultBody["change"]!["head"] = commit;
            Run.Add("result", resultBody, builder: true, subject: olderAttempt.Reference);
            return goal;
        }

        private static JsonObject CopyBody(RecordEnvelope record) => JsonNode.Parse(record.Body.GetRawText())!.AsObject();

        private void BuildObserved(FakeReleaseProvider provider, string version)
        {
            var settings = new Dictionary<string, string>(StringComparer.Ordinal) { ["repository"] = Repository };
            RecordEnvelope intent = Run.Add("operation", ReleaseFlow.IntentBody(provider.Provider, Repository, settings, version, Run.Product.Id), subject: Run.Product.Reference);
            DispatchReceipt dispatched = provider.Dispatch(new(Repository, settings, new Dictionary<string, string> { ["version"] = version }));
            RecordEnvelope operation = Run.Add("operation", ReleaseFlow.AfterDispatch(intent.Body, dispatched), subject: Run.Product.Reference, supersedes: intent.Id);
            provider.CompleteRun(Repository, dispatched.RunId!, true, version);
            ReleaseObservation draft = provider.ObserveRelease(Repository, "v" + version, settings)!;
            Run.Add("operation", ReleaseFlow.AfterObservation(operation.Body, provider.ObserveRun(Repository, dispatched.RunId!), draft, version, ReleaseProfile.None, "SHA256SUMS"),
                subject: Run.Product.Reference, supersedes: operation.Id);
        }

        private void Checkpoint(string trigger)
        {
            EstateModel model = Estate.Load();
            CheckpointDraft draft = SignedHistory.Prepare(model, trigger, trigger == "adoption" ? model.Records.Where(record => record.Signatures.Count == 0) : null);
            var store = new Vericairn.Runtime.Objects.FileObjectStore(Path.Combine(Estate.Root, EstateLayout.ObjectsDirectory));
            foreach (byte[] bytes in draft.Objects) store.Put(bytes);
            Estate.Add("history-checkpoint", Estate.OperatorId, draft.Body.GetRawText(), signer: Run.Records.OperatorSigner);
        }
    }
}
