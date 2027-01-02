// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitHubProductReleaseProofTests
{
    [Theory]
    [InlineData(2, "running")]
    [InlineData(2, "finished")]
    [InlineData(2, "candidate")]
    [InlineData(2, "accepted")]
    [InlineData(2, "public")]
    [InlineData(3, "finished")]
    public void AReleaseBegunBeforeTheUpgradeUsesItsExactRunAndTheProvidersAddresses(int format, string state)
    {
        using var fixture = new Fixture(recordFormat: format);
        RecordEnvelope receipt = fixture.StoreHistoricalReceipt();
        fixture.RedirectChecksum = true;
        if (state == "running") fixture.Run["status"] = "in_progress";
        RecordEnvelope? candidate = null;
        if (state is "candidate" or "accepted" or "public") candidate = fixture.StoreHistoricalCandidate(receipt);
        if (state is "accepted" or "public") fixture.Accept(candidate!);
        if (state == "public") fixture.PublishByHand(PublishCommand, Commit);
        var before = fixture.RecordPins();
        fixture.Reopen();

        ReleaseResponse result = fixture.Service.ReleaseObserve(fixture.Observe);

        // The signed candidate of a public release has the commit already.
        Assert.Equal(state == "public" ? [] : [RunPath], fixture.Reads.Where(IsRunLookup).Distinct());
        Assert.Equal(0, fixture.Dispatches);
        if (state == "running")
        {
            Assert.Contains("in progress", result.Message, StringComparison.Ordinal);
            Assert.Equal($"https://github.com/{Repository}/actions/runs/{ReceiptRun}", result.Url);
            Assert.DoesNotContain(ChecksumPath, fixture.Reads);
            Assert.Equal(before, fixture.RecordPins());
            return;
        }

        Assert.True(result.Ok, result.Message);
        Assert.Contains("fixture-checksums", fixture.Reads);
        if (state == "public")
        {
            Assert.Equal("published", result.Status);
            Assert.NotNull(result.Release);
        }
        else if (state == "finished")
        {
            RecordEnvelope written = fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(result.Candidate).Id];
            Assert.Equal(Commit, written.Body.GetProperty("commit").GetString());
            // The 0.9.7 observation is a revision of the legacy chain. Its missing dispatch pins remain permitted.
            RecordEnvelope latest = fixture.Service.Session.Load().Latest(receipt);
            Assert.Equal("observed-success", EstateModel.BodyString(latest, "status"));
            Assert.False(latest.Body.GetProperty("target").TryGetProperty("releaseCommit", out _));
        }
        else
        {
            Assert.Equal(candidate!.Id, result.ReleaseId);
            Assert.Equal(state == "accepted" ? PublishCommand : null, result.Publish);
            Assert.Equal(before, fixture.RecordPins());
        }
    }

    [Theory]
    [InlineData(2, "failed rerun")]
    [InlineData(2, "unfinished")]
    [InlineData(2, "missing run")]
    [InlineData(2, "no recorded run")]
    [InlineData(3, "failed rerun")]
    [InlineData(3, "unfinished")]
    [InlineData(3, "missing run")]
    [InlineData(3, "no recorded run")]
    public void APublicReleaseFromBeforeTheUpgradeIsRecordedFromItsSignedCandidateWhateverItsRunShows(int format, string run)
    {
        using var fixture = new Fixture(recordFormat: format);
        bool recordedRun = run != "no recorded run";
        RecordEnvelope candidate = fixture.StoreHistoricalCandidate(recordedRun ? fixture.StoreHistoricalReceipt() : fixture.StoreHistoricalLostReceipt(), recordedRun);
        fixture.Accept(candidate);
        fixture.PublishByHand(PublishCommand, Commit);
        if (recordedRun) fixture.ChangeEvidence(run);
        fixture.Reopen();

        ReleaseResponse published = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.True(published.Ok, published.Message);
        Assert.Equal("published", published.Status);
        RecordEnvelope record = fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(published.Release).Id];
        Assert.Equal(candidate.Id, record.Supersedes);
        Assert.Equal(Commit, EstateModel.BodyString(record, "commit"));
        Assert.DoesNotContain(fixture.Reads, IsRunLookup);
        Assert.Equal(0, fixture.Dispatches);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("existing tag moved", "release.publication-identity")]
    [InlineData("added release asset", "release.publication-assets")]
    [InlineData("removed release asset", "release.publication-assets")]
    [InlineData("changed release asset", "release.publication-assets")]
    [InlineData("changed asset size", "release.publication-assets")]
    public void APublicReleaseFromBeforeTheUpgradeIsStillComparedWithItsSignedCandidate(string difference, string code)
    {
        using var fixture = new Fixture(recordFormat: 2);
        RecordEnvelope candidate = fixture.StoreHistoricalCandidate(fixture.StoreHistoricalReceipt());
        fixture.Accept(candidate);
        fixture.PublishByHand(PublishCommand, Commit);
        // Without an exact target the published tag alone gives the commit.
        if (code == "release.publication-identity") fixture.Draft["target_commitish"] = "main";
        fixture.ChangeEvidence(difference);
        fixture.Reopen();
        var before = fixture.RecordPins();

        ReleaseResponse refused = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.False(refused.Ok);
        Assert.Equal(code, refused.Problem?.Code);
        Assert.Equal(before, fixture.RecordPins());
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void AnEarlierCandidateWithoutABuildNumberIsPublishedByHand(int format, bool accepted)
    {
        using var fixture = new Fixture(recordFormat: format);
        RecordEnvelope candidate = fixture.StoreHistoricalCandidate(fixture.StoreHistoricalLostReceipt(), recordedRun: false);
        if (accepted) fixture.Accept(candidate);
        fixture.Reopen();
        var before = fixture.RecordPins();

        ReleaseResponse draft = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.False(draft.Ok);
        Assert.Null(draft.Publish);
        Assert.Equal($"Vericairn 0.9.6 recorded candidate {candidate.Id} without a build number. Vericairn 0.9.7 and later cannot prove which build made its draft, so they give no publish "
            + "command for it. The draft is there and is not the cause. Nothing was published by Vericairn. Next: "
            + (accepted ? "compare" : $"accept candidate {candidate.Id} at its exact hash as the operator, compare")
            + $" the draft's files with the candidate, publish the draft by hand at {Repository}, and observe again. "
            + "That observation compares the published files with the candidate and records the publication.", draft.Message);
        Assert.Equal(before, fixture.RecordPins());

        // The way that the answer names ends in the recorded publication.
        if (!accepted) fixture.Accept(candidate);
        fixture.PublishByHand(PublishCommand, Commit);
        ReleaseResponse published = fixture.Service.ReleaseObserve(fixture.Observe);
        Assert.True(published is { Ok: true, Status: "published", Release: not null }, published.Message);
        Assert.Equal(0, fixture.Dispatches);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void ACandidateFromBeforeTheUpgradeThatNamesARunItsOperationLacksIsNotMatched(int format, bool published)
    {
        using var fixture = new Fixture(recordFormat: format);
        // The operation was observed without a run. Another operation's candidate names one.
        RecordEnvelope candidate = fixture.StoreHistoricalCandidate(fixture.StoreHistoricalLostReceipt(), recordedRun: false, namesRun: true);
        fixture.Accept(candidate);
        if (published) fixture.PublishByHand(PublishCommand, Commit);
        fixture.Reopen();
        var before = fixture.RecordPins();

        ReleaseResponse refused = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.False(refused.Ok);
        Assert.Equal("release.publication-identity", refused.Problem?.Code);
        Assert.Null(refused.Publish);
        Assert.Equal(before, fixture.RecordPins());
        Assert.Equal(0, fixture.Dispatches);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADraftFromBeforeTheUpgradeStillNeedsItsSuccessfulRun(bool recordedRun)
    {
        using var fixture = new Fixture(recordFormat: 2);
        RecordEnvelope candidate = fixture.StoreHistoricalCandidate(recordedRun ? fixture.StoreHistoricalReceipt() : fixture.StoreHistoricalLostReceipt(), recordedRun);
        fixture.Accept(candidate);
        if (recordedRun) fixture.ChangeEvidence("failed rerun");
        fixture.Reopen();
        var before = fixture.RecordPins();

        ReleaseResponse refused = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.False(refused.Ok);
        Assert.Null(refused.Publish);
        Assert.Equal("release.draft-proof", refused.Problem?.Code);
        if (recordedRun) Assert.Contains("finished with failure", refused.Message, StringComparison.Ordinal);
        Assert.Equal(before, fixture.RecordPins());
    }

    [Theory]
    [InlineData(2, true, true)]
    [InlineData(2, true, false)]
    [InlineData(2, false, true)]
    [InlineData(3, true, true)]
    [InlineData(3, true, false)]
    [InlineData(3, false, true)]
    public void GenericRecordWritingRejectsAnInitialDispatchWithoutItsSignedFacts(int format, bool omitCommit, bool omitAddresses)
    {
        using var fixture = new Fixture(recordFormat: format);
        JsonObject body = fixture.DispatchIntent();
        if (omitCommit) body["target"]!.AsObject().Remove("releaseCommit");
        if (omitAddresses) body["target"]!.AsObject().Remove(GitHubReleaseProvider.AuthoritiesSetting);
        var before = fixture.RecordPins();

        WriteOutcome written = fixture.Service.NewRecord(new("operation", fixture.Observe.By, JsonSerializer.SerializeToElement(body), fixture.ReleaseSubject));

        Assert.False(written.Ok);
        Assert.Contains("release submit", written.Problem!.Message, StringComparison.Ordinal);
        Assert.Equal(before, fixture.RecordPins());
        Assert.Empty(fixture.Reads);
        Assert.Equal(0, fixture.Dispatches);
    }

    [Theory]
    [InlineData(2, "releaseCommit")]
    [InlineData(3, GitHubReleaseProvider.AuthoritiesSetting)]
    public void ADeviceWriteWithNoDispatchFactIsRefusedBeforeOfferingASignature(int format, string removed)
    {
        using var fixture = new Fixture(recordFormat: format);
        JsonObject body = fixture.DispatchIntent();
        body["target"]!.AsObject().Remove(removed);
        var request = new NewRecordRequest("operation", fixture.Observe.By, JsonSerializer.SerializeToElement(body), fixture.ReleaseSubject);
        string publicKey = EstateModel.BodyString(fixture.Service.Session.Load().ById[fixture.OperatorDevice], "publicKey")!;
        var before = fixture.RecordPins();

        using EstateService.RequestDeviceScope scope = fixture.Service.ForDeviceRequest(fixture.OperatorDevice, publicKey);
        RecordPrepareResponse prepared = fixture.Service.PrepareRecord(request);

        Assert.False(prepared.Ok);
        Assert.Null(prepared.Prepared);
        Assert.Contains("release submit", prepared.Problem!.Message, StringComparison.Ordinal);
        Assert.Equal(before, fixture.RecordPins());
        Assert.Empty(fixture.Reads);
        Assert.Equal(0, fixture.Dispatches);
    }

    [Theory]
    [InlineData(2, "releaseCommit", "declared")]
    [InlineData(2, GitHubReleaseProvider.AuthoritiesSetting, "declared")]
    [InlineData(3, "releaseCommit", "declared")]
    [InlineData(3, GitHubReleaseProvider.AuthoritiesSetting, "declared")]
    [InlineData(3, "releaseCommit", "unavailable")]
    [InlineData(3, GitHubReleaseProvider.AuthoritiesSetting, "unavailable")]
    [InlineData(3, GitHubReleaseProvider.AuthoritiesSetting, "substituted")]
    public void ARevisionKeepsTheDispatchFactsEvenWhenRetrying(int format, string removed, string provider)
    {
        using var fixture = new Fixture(recordFormat: format);
        RecordWritten initial = RunEstate.Ok(fixture.Service.NewRecord(new("operation", fixture.Observe.By,
            JsonSerializer.SerializeToElement(fixture.DispatchIntent()), fixture.ReleaseSubject)));
        RecordEnvelope intent = fixture.Service.Session.Load().ById[initial.Id];
        RecordWritten refusal = RunEstate.Ok(fixture.Service.NewRecord(new("operation", fixture.Observe.By,
            JsonSerializer.SerializeToElement(ReleaseFlow.AfterRefusal(intent.Body, "Fixture refused before handoff.")), fixture.ReleaseSubject, intent.Id)));
        RecordEnvelope prior = fixture.Service.Session.Load().ById[refusal.Id];
        JsonObject retry = ReleaseFlow.RetryIntent(prior.Body, fixture.DispatchIntent(), "The fixture confirmed no run began.");
        retry["target"]!.AsObject().Remove(removed);
        if (provider == "unavailable") fixture.Service.Providers = new ProviderRegistry();
        if (provider == "substituted") fixture.Service.Providers.Register(new FakeReleaseProvider());
        var before = fixture.RecordPins();

        WriteOutcome revised = fixture.Service.NewRecord(new("operation", fixture.Observe.By,
            JsonSerializer.SerializeToElement(retry), fixture.ReleaseSubject, prior.Id));

        Assert.False(revised.Ok);
        Assert.Contains($"does not state {removed}, which an earlier record of this release signed", revised.Problem!.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("release submit", revised.Problem.Message, StringComparison.Ordinal);
        Assert.Equal(before, fixture.RecordPins());
        Assert.Equal(0, fixture.Dispatches);

        // Every other setting can change, with whichever provider is installed.
        retry = ReleaseFlow.RetryIntent(prior.Body, fixture.DispatchIntent(), "The fixture confirmed no run began.");
        retry["target"]!.AsObject().Remove("checksums");
        WriteOutcome changed = fixture.Service.NewRecord(new("operation", fixture.Observe.By,
            JsonSerializer.SerializeToElement(retry), fixture.ReleaseSubject, prior.Id));
        Assert.True(changed.Ok, changed.Problem?.Message);
    }

    [Fact]
    public void ARevisionWithoutEitherFactIsToldBoth()
    {
        using var fixture = new Fixture();
        RecordWritten initial = RunEstate.Ok(fixture.Service.NewRecord(new("operation", fixture.Observe.By,
            JsonSerializer.SerializeToElement(fixture.DispatchIntent()), fixture.ReleaseSubject)));
        RecordEnvelope intent = fixture.Service.Session.Load().ById[initial.Id];

        WriteOutcome revised = fixture.Service.NewRecord(new("operation", fixture.Observe.By,
            JsonSerializer.SerializeToElement(ReleaseFlow.AfterUncertainty(JsonSerializer.SerializeToElement(fixture.DispatchIntent(historical: true)), "The outcome is not known.")),
            fixture.ReleaseSubject, intent.Id));

        Assert.Equal("This revision does not state releaseCommit and release-authorities, which an earlier record of this release signed. "
            + "Keep every signed fact in the revision's target.", revised.Problem?.Message);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void AReleaseOfAProviderThatIsNotInstalledIsRecordedByHandAndNeverTakenForAnOlderRelease(int format)
    {
        using var fixture = new Fixture(recordFormat: format);
        ProviderRegistry installed = fixture.Service.Providers;
        fixture.Service.Providers = new ProviderRegistry();
        RecordEnvelope first = fixture.RecordByHand(fixture.ByHandIntent());
        RecordEnvelope receipt = fixture.RecordByHand(ReleaseFlow.AfterDispatch(first.Body,
            new DispatchReceipt(ReceiptRun, RunUrl, "Started at the provider's own page.", first.At)), first.Id);

        // A provider of that name is installed later. Its facts are missing, and the record is no release of 0.9.6.
        fixture.Service.Providers = installed;
        fixture.Reopen();
        var before = fixture.RecordPins();
        ReleaseResponse[] answers =
        [
            fixture.Service.ReleaseObserve(fixture.Observe),
            fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "It never left." }),
            fixture.Service.ReleaseSubmit(fixture.Submit),
            fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "It never left." }),
        ];

        const string answer = "Release 1.0.0 was recorded by hand, without the signed releaseCommit and release-authorities that 'github-releases' needs, "
            + "so this provider neither submits nor observes it. Next: record the outcome by hand in the same operation, or use the next version number.";
        Assert.All(answers, given =>
        {
            Assert.False(given.Ok);
            Assert.Contains(answer, given.Message, StringComparison.Ordinal);
        });
        Assert.Equal(before, fixture.RecordPins());
        Assert.Empty(fixture.Reads);
        Assert.Equal(0, fixture.Dispatches);

        // Its outcome is still recorded by hand.
        fixture.RecordByHand(ReleaseFlow.AfterObservation(receipt.Body, new RunObservation(ReceiptRun, "completed", "failure", Commit, RunUrl, receipt.At),
            null, Version, ReleaseProfile.None, Checksums), receipt.Id);
    }

    [Theory]
    [InlineData(2, "not installed", "whole body")]
    [InlineData(3, "not installed", "whole body")]
    [InlineData(3, "not installed", "evidence")]
    [InlineData(3, "not installed", "one fact")]
    [InlineData(3, "without declared facts", "evidence")]
    [InlineData(3, "installed", "evidence")]
    public void AFirstRecordByHandCannotCarryTheAdmissionLineOfAnOlderRelease(int format, string provider, string copied)
    {
        using var fixture = new Fixture(recordFormat: format);
        // The operator takes an older release's record as the template of a new version.
        RecordEnvelope older = fixture.StoreHistoricalIntent();
        JsonObject body = copied == "whole body" ? JsonNode.Parse(older.Body.GetRawText())!.AsObject() : fixture.ByHandIntent();
        body["evidence"] = JsonNode.Parse(older.Body.GetProperty("evidence").GetRawText());
        body["identity"] = ReleaseFlow.Identity(GitHubReleaseProvider.ProviderId, Repository, "2.0.0");
        body["target"]!["version"] = "2.0.0";
        if (copied == "one fact") body["target"]!["releaseCommit"] = Commit;
        if (provider == "not installed") fixture.Service.Providers = new ProviderRegistry();
        if (provider == "without declared facts") fixture.Service.Providers.Register(new FakeReleaseProvider());
        var before = fixture.RecordPins();
        int signatures = 0;
        fixture.Service.BeforeSigningRecord = () => signatures++;
        var request = new NewRecordRequest("operation", fixture.Observe.By, JsonSerializer.SerializeToElement(body), fixture.ReleaseSubject);

        WriteOutcome written = fixture.Service.NewRecord(request);
        // The same answer comes before a device is asked to sign.
        string publicKey = EstateModel.BodyString(fixture.Service.Session.Load().ById[fixture.OperatorDevice], "publicKey")!;
        RecordPrepareResponse prepared;
        using (fixture.Service.ForDeviceRequest(fixture.OperatorDevice, publicKey)) prepared = fixture.Service.PrepareRecord(request);

        const string answer = "This first record of a release carries the evidence line \"Release admission basis ...\", which only release submit writes. Without the signed releaseCommit and "
            + "release-authorities it would be read as a release that an earlier version of Vericairn submitted. Leave that line out of the record's evidence.";
        Assert.All([written.Problem?.Message, prepared.Problem?.Message], message => Assert.EndsWith(answer, message, StringComparison.Ordinal));
        Assert.Null(prepared.Prepared);
        Assert.Equal(before, fixture.RecordPins());
        Assert.Equal(0, signatures);

        // Without the line the record is written, and read as what it is.
        if (provider != "not installed") return;
        body["evidence"] = new JsonArray(new JsonObject { ["summary"] = "Started by the operator at the provider." });
        RunEstate.Ok(fixture.Service.NewRecord(request with { Body = JsonSerializer.SerializeToElement(body) }));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void ASubmissionThroughAProviderWithoutDeclaredFactsStillSignsItsAdmissionLine(int format)
    {
        using var fixture = new Fixture(recordFormat: format);
        fixture.Service.Providers.Register(new FakeReleaseProvider());

        ReleaseResponse submitted = fixture.Service.ReleaseSubmit(fixture.Submit);

        Assert.True(submitted.Ok, submitted.Message);
        EstateModel model = fixture.Service.Session.Load();
        Assert.Contains("Release admission basis ", model.ById[model.Chain(model.ById[submitted.Operation!.Id])[0]].Body.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public void ARecordByHandThatStatesItsFactsIsObservedByItsProvider()
    {
        using var fixture = new Fixture();
        RecordEnvelope first = fixture.RecordByHand(fixture.DispatchIntent());
        fixture.RecordByHand(ReleaseFlow.AfterDispatch(first.Body, new DispatchReceipt(ReceiptRun, RunUrl, "Started at the provider's own page.", first.At)), first.Id);

        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.True(observed.Ok, observed.Message);
        Assert.NotNull(observed.Candidate);
    }

    [Theory]
    [InlineData(2, "refused", "refused")]
    [InlineData(3, "refused", "refused")]
    [InlineData(2, "lost answer", "without a build number")]
    [InlineData(3, "lost answer", "without a build number")]
    [InlineData(2, "no answer", "without a build number")]
    [InlineData(2, "canceled", "without a build number")]
    public void AVersionThatTheEarlierRuntimeLeftWithoutABuildEndsWithTheUpgrade(int format, string state, string left)
    {
        using var fixture = new Fixture(recordFormat: format);
        RecordEnvelope intent = fixture.StoreHistoricalIntent();
        if (state == "refused") fixture.Store("operation", ReleaseFlow.AfterRefusal(intent.Body, "HTTP 403"), intent.Id);
        if (state == "lost answer") fixture.Store("operation", ReleaseFlow.AfterUncertainty(intent.Body, "The answer was lost."), intent.Id);
        if (state == "canceled") fixture.Store("operation", ReleaseFlow.Canceled(intent.Body, "The operator canceled it."), intent.Id);
        fixture.Reopen();
        var before = fixture.RecordPins();

        ReleaseResponse[] answers =
        [
            fixture.Service.ReleaseObserve(fixture.Observe),
            fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "It never left." }),
            fixture.Service.ReleaseSubmit(fixture.Submit),
            fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The cause is removed." }),
        ];

        string answer = $"Vericairn 0.9.6 left release 1.0.0 {left}. Vericairn 0.9.7 and later cannot submit this version again, because nothing here "
            + "proves that no build was started. Next: use the next version number. Such a release can only be finished in 0.9.6, before the upgrade.";
        Assert.All(answers, given =>
        {
            Assert.False(given.Ok);
            Assert.Contains(answer, given.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("reconcil", given.Message, StringComparison.OrdinalIgnoreCase);
        });
        Assert.Equal(before, fixture.RecordPins());
        Assert.Empty(fixture.Reads);
        Assert.Equal(0, fixture.Dispatches);
    }

    // 0.9.6 stored a stop only in record format 3. In format 2 it refused the submission and wrote nothing, or canceled the intent that
    // its last check held, which is the last row.
    public static TheoryData<int, string, string> EarlierHolds() => new()
    {
        { 3, "open", HeldAndUnsent }, { 3, "answered", HeldAndUnsent }, { 3, "canceled", HeldAndUnsent }, { 3, "answered and canceled", HeldAndUnsent },
        { 3, "at the last check", HeldAndUnsent },
        { 3, "after a refusal", "Vericairn 0.9.6 left release 1.0.0 refused and held its next submission for review. " + NotProven },
        { 3, "after a lost answer", "Vericairn 0.9.6 left release 1.0.0 without a build number and held its next submission for review. " + NotProven },
        { 2, "at the last check", "Vericairn 0.9.6 left release 1.0.0 without a build number. " + NotProven + " Such a release can only be finished in 0.9.6, before the upgrade." },
    };

    private const string HeldAndUnsent = "Vericairn 0.9.6 held release 1.0.0 for review and sent nothing. Vericairn 0.9.7 and later cannot submit this version. Next: use the next version number.";
    private const string NotProven = "Vericairn 0.9.7 and later cannot submit this version again, because nothing here proves that no build was started. Next: use the next version number.";

    [Theory]
    [MemberData(nameof(EarlierHolds))]
    public void AReleaseThatTheEarlierRuntimeHeldForReviewEndsWithTheUpgrade(int format, string state, string answer)
    {
        using var fixture = new Fixture(recordFormat: format);
        RecordEnvelope held = fixture.StoreHistoricalHold(state);
        fixture.Reopen();
        var before = fixture.RecordPins();

        ReleaseResponse[] answers =
        [
            fixture.Service.ReleaseSubmit(fixture.Submit),
            fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The notes are reviewed." }),
            fixture.Service.ReleaseCheck(fixture.Submit),
            fixture.Service.ReleaseObserve(fixture.Observe),
            fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "It never left." }),
            .. format < 3 ? [] : new[]
            {
                fixture.Service.ReleaseObserve(fixture.Observe with { PreviewRecovery = true }),
                fixture.Service.ReleaseObserve(fixture.Observe with { Resume = held.Id }),
                fixture.Service.ReleaseObserve(fixture.Observe with { Reconcile = true }),
            },
        ];

        Assert.All(answers, given =>
        {
            Assert.False(given.Ok);
            Assert.Contains(answer, given.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("reconcil", given.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Null(given.Recovery);
        });
        Assert.Equal(before, fixture.RecordPins());
        Assert.Empty(fixture.Reads);
        Assert.Equal(0, fixture.Dispatches);
    }

    [Fact]
    public void AnEarlierHoldAtAProviderWithoutDeclaredFactsGetsTheSameAnswer()
    {
        using var fixture = new Fixture();
        RecordEnvelope held = fixture.StoreHistoricalHold("answered");
        fixture.Service.Providers.Register(new FakeReleaseProvider());
        fixture.Reopen();
        var before = fixture.RecordPins();

        ReleaseResponse[] answers =
        [
            fixture.Service.ReleaseSubmit(fixture.Submit),
            fixture.Service.ReleaseObserve(fixture.Observe),
            fixture.Service.ReleaseObserve(fixture.Observe with { Resume = held.Id }),
            fixture.Service.ReleaseObserve(fixture.Observe with { PreviewRecovery = true }),
            fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "It never left." }),
            // The operator can still have the provider asked for a build that somebody started by hand. It shows none here.
            fixture.Service.ReleaseObserve(fixture.Observe with { Reconcile = true }),
        ];

        Assert.All(answers, given => Assert.Equal((false, HeldAndUnsent, (ReleaseRecovery?)null), (given.Ok, given.Message, given.Recovery)));
        Assert.Equal(before, fixture.RecordPins());
    }

    [Fact]
    public void AStopOfThisRuntimeKeepsItsAnswers()
    {
        using var fixture = new ReleaseExposureExitTests.Fixture();
        RecordEnvelope stop = fixture.Stop();

        ReleaseResponse submitted = fixture.Service.ReleaseSubmit(fixture.Submit);
        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);
        ReleaseResponse canceled = fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "The release waits." });

        Assert.All([submitted, observed], held => Assert.Equal((stop.Id, "verified-non-dispatch", "review"),
            (held.Recovery?.StopOperation, held.Recovery?.Evidence, held.Recovery?.NextAction)));
        Assert.True(canceled.Ok, canceled.Message);
        Assert.Equal("The stopped release was canceled. Its disposition supplies no dispatch authority. Next: use the next version number, for example 1.0.1.", fixture.Service.ReleaseSubmit(fixture.Submit).Message);
    }

    [Theory]
    [InlineData(2, "Vericairn 0.9.6, or a runtime on another computer, left release 1.0.0 refused.")]
    [InlineData(3, "Vericairn 0.9.6 left release 1.0.0 refused.")]
    public void AnOldRefusalThroughAProviderWithoutDeclaredFactsEndsWithTheUpgradeToo(int format, string answer)
    {
        using var fixture = new Fixture(recordFormat: 3);
        RecordEnvelope intent = fixture.StoreHistoricalIntent(format);
        fixture.Store("operation", ReleaseFlow.AfterRefusal(intent.Body, "The login is missing."), intent.Id, format);
        fixture.Service.Providers.Register(new FakeReleaseProvider());
        fixture.Reopen();
        var before = fixture.RecordPins();

        ReleaseResponse[] answers =
        [
            fixture.Service.ReleaseObserve(fixture.Observe),
            fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "It never left." }),
            fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The cause is removed." }),
        ];

        Assert.All(answers, given => Assert.Contains(answer, given.Message, StringComparison.Ordinal));
        Assert.Equal(before, fixture.RecordPins());
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void APublishedReleaseWhoseBuildEvidenceDisagreesIsRefused(int format, bool earlierUpgrade)
    {
        using var fixture = new Fixture(recordFormat: format);
        RecordEnvelope receipt = earlierUpgrade ? fixture.StoreHistoricalReceipt() : fixture.StoreReceipt();
        RecordEnvelope candidate = fixture.StoreHistoricalCandidate(receipt);
        RecordEnvelope build = fixture.Service.Session.Load().Latest(receipt);
        JsonObject body = JsonNode.Parse(candidate.Body.GetRawText())!.AsObject();
        body["status"] = "published";
        body["publishedAt"] = candidate.At;
        body["url"] = $"https://github.com/{Repository}/releases/tag/{Tag}";
        body["evidence"]!.AsArray().Add(new JsonObject { ["summary"] = "The build.", ["location"] = "release-build-operation:" + build.Id, ["hash"] = build.ComputedHash });
        body["evidence"]!.AsArray().Add(new JsonObject { ["summary"] = "Another build.", ["location"] = "operation:" + receipt.Id, ["hash"] = receipt.ComputedHash });
        fixture.Store("release", body, candidate.Id);
        fixture.PublishByHand(PublishCommand, Commit);
        fixture.Reopen();
        var before = fixture.RecordPins();

        ReleaseResponse refused = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.False(refused.Ok);
        Assert.Equal("release.build-operation", refused.Problem?.Code);
        Assert.Equal("The release's build evidence names different operations.", refused.Message);
        Assert.Equal(before, fixture.RecordPins());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void SubmissionSignsTheDispatchFactsInBothFormats(int format)
    {
        using var fixture = new Fixture(recordFormat: format);
        ReleaseResponse submitted = fixture.Dispatch();
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope receipt = model.ById[Assert.IsType<RecordWritten>(submitted.Operation).Id];
        RecordEnvelope first = model.ById[model.Chain(receipt)[0]];
        JsonElement target = first.Body.GetProperty("target");
        Assert.Equal(format, first.Format);
        Assert.Equal(Commit, target.GetProperty("releaseCommit").GetString());
        Assert.Equal(GitHubReleaseProvider.DefaultAuthorities, target.GetProperty(GitHubReleaseProvider.AuthoritiesSetting).GetString());
        Assert.True(first.HasSignatures);
    }

    [Fact]
    public void ADispatchKnownToThisJournalDoesNotGetTheLegacyException()
    {
        using var fixture = new Fixture();
        RecordEnvelope receipt = fixture.StoreHistoricalReceipt();
        var journal = new ReleaseDispatchJournal(fixture.Service.Session);
        string identity = EstateModel.BodyString(receipt, "identity")!;
        Assert.True(journal.ClaimOrdinary(identity, null, receipt));
        fixture.RedirectChecksum = true;
        var before = fixture.RecordPins();

        ReleaseResponse result = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.Null(result.Candidate);
        Assert.Null(result.Publish);
        Assert.Contains("release commit", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fixture-checksums", fixture.Reads);
        Assert.Equal(before, fixture.RecordPins());
    }

    public sealed partial class Fixture
    {
        public string OperatorDevice => Estate.OperatorDevice;

        public string ReleaseSubject => $"product:{Submit.Product}";

        public JsonObject DispatchIntent(bool historical = false)
        {
            var settings = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["repository"] = Repository, ["workflow"] = Workflow, ["ref"] = historical ? "main" : DispatchRef, ["checksums"] = Checksums,
            };
            if (!historical) settings[GitHubReleaseProvider.AuthoritiesSetting] = GitHubReleaseProvider.DefaultAuthorities;
            JsonObject body = ReleaseFlow.IntentBody(GitHubReleaseProvider.ProviderId, Repository, settings, Version, Submit.Product);
            if (!historical) body["target"]!["releaseCommit"] = Commit;
            return body;
        }

        public JsonObject ByHandIntent()
        {
            JsonObject body = DispatchIntent(historical: true);
            body["evidence"] = new JsonArray(new JsonObject { ["summary"] = "Started by the operator at the provider." });
            return body;
        }

        public RecordEnvelope RecordByHand(JsonObject body, string? supersedes = null)
        {
            RecordWritten written = RunEstate.Ok(Service.NewRecord(new("operation", Observe.By, JsonSerializer.SerializeToElement(body), ReleaseSubject, supersedes)));
            return Service.Session.Load().ById[written.Id];
        }

        // `release submit` of every version since 0.8.0 signed the basis of its admission in the first record.
        public RecordEnvelope StoreHistoricalIntent(int format = 2) => Store("operation", HistoricalIntent(format), format: format);

        private JsonObject HistoricalIntent(int format)
        {
            JsonObject body = DispatchIntent(historical: true);
            var exposure = new RunExposure();
            exposure.Send("outward effect", ReleaseFlow.DispatchAction);
            if (format >= 3) body["exposure"] = exposure.OutwardEffect().Document;
            byte[] basis = Encoding.UTF8.GetBytes("The admission basis of the fixture release.");
            string hash = ContentHash.Sha256(basis), objects = Path.Combine(Root, EstateLayout.ObjectsDirectory);
            Directory.CreateDirectory(objects);
            File.WriteAllBytes(Path.Combine(objects, hash[ContentHash.Prefix.Length..]), basis);
            body["evidence"]!.AsArray().Add(new JsonObject
            {
                ["summary"] = $"Release admission basis {hash}, at 2026-12-10T09:00:00Z (submission time); exact policy, duty and source evidence.",
                ["hash"] = hash,
            });
            return body;
        }

        // What 0.9.6 stored when a submission carried outside text or private material. It never called the provider for a stop.
        public RecordEnvelope StoreHistoricalHold(string state)
        {
            const string lastCheck = "Admission changed before dispatch; no provider was called. The outward effect holds private material and reads outside text. "
                + "It waits for a person to review the exact operation.";
            RecordEnvelope? earlier = null;
            if (state.StartsWith("at ", StringComparison.Ordinal) || state.StartsWith("after ", StringComparison.Ordinal))
            {
                earlier = StoreHistoricalIntent(Estate.Estate.RecordFormat >= 3 ? 3 : 2);
                JsonObject outcome = state switch
                {
                    "at the last check" => ReleaseFlow.Canceled(earlier.Body, lastCheck),
                    "after a refusal" => ReleaseFlow.AfterRefusal(earlier.Body, "HTTP 403"),
                    _ => ReleaseFlow.Canceled(earlier.Body, "The answer was lost."),
                };
                RecordEnvelope settled = Store("operation", outcome, earlier.Id, Estate.Estate.RecordFormat >= 3 ? 3 : 2);
                if (Estate.Estate.RecordFormat < 3) return settled;
            }

            JsonObject body = HistoricalIntent(3);
            var exposure = new RunExposure();
            exposure.Hold("carried record", "ask:fixture");
            exposure.Read("carried record", "ask:fixture");
            exposure.Send("outward effect", ReleaseFlow.DispatchAction);
            body["exposure"] = exposure.OutwardEffect().Document;
            Assert.Equal("stop", body["exposure"]!["verdict"]!.GetValue<string>());
            if (earlier is not null)
            {
                body["identity"] = $"{body["identity"]!.GetValue<string>()}:exposure:{earlier.Id}";
                body["target"]!["priorReleaseIntent"] = earlier.Id;
                body["target"]!["commit"] = Commit;
                body["evidence"] = new JsonArray();
            }

            RecordEnvelope stop = Store("operation", body, format: 3);
            string text = $"Review {ReleaseFlow.DispatchAction} at {stop.Reference}.";
            RecordEnvelope request = Store("operator-request", JsonSerializer.SerializeToNode(new
            {
                to = Observe.By, askedBy = Observe.By, action = $"Review the stopped {ReleaseFlow.DispatchAction} effect",
                why = "The outward effect holds private material and reads outside text. It waits for a person to review the exact operation.",
                recommendation = "Inspect the exact operation and its exposure facts before deciding how to proceed.",
                consequence = "The outward effect waits for a person.", kind = "action", destination = Repository,
                content = new[] { new { kind = "text", hash = ContentHash.Sha256(Encoding.UTF8.GetBytes(text)), text } },
            })!.AsObject(), format: 3, subject: stop.Reference);
            if (state.StartsWith("answered", StringComparison.Ordinal))
                Store("operator-request-close", new JsonObject { ["outcome"] = "done" }, format: 3, subject: request.Reference);
            if (state.EndsWith("canceled", StringComparison.Ordinal))
                Store("operation", ReleaseFlow.Canceled(stop.Body, "The operator canceled the held release."), stop.Id, 3);
            return stop;
        }

        public RecordEnvelope StoreReceipt()
        {
            RecordEnvelope intent = Store("operation", DispatchIntent());
            return Store("operation", ReleaseFlow.AfterDispatch(intent.Body,
                new DispatchReceipt(ReceiptRun, RunUrl, $"Workflow {Workflow} dispatched on {DispatchRef}; run {ReceiptRun} started.", intent.At)), intent.Id);
        }

        // These fixtures carry the signed facts 0.9.6 wrote. The current runtime's writer is deliberately not used for the imported records.
        public RecordEnvelope StoreHistoricalReceipt()
        {
            Run["head_branch"] = "main";
            Run["path"] = $".github/workflows/{Workflow}@main";
            RecordEnvelope intent = StoreHistoricalIntent();
            var receipt = new DispatchReceipt(ReceiptRun, Run["html_url"]!.GetValue<string>(),
                $"Workflow {Workflow} dispatched on main; run {ReceiptRun} started.", intent.At);
            return Store("operation", ReleaseFlow.AfterDispatch(intent.Body, receipt), intent.Id);
        }

        // 0.9.6 lost the answer to this submission, and later found its finished draft.
        public RecordEnvelope StoreHistoricalLostReceipt()
        {
            RecordEnvelope intent = StoreHistoricalIntent();
            return Store("operation", ReleaseFlow.AfterUncertainty(intent.Body, "The answer was lost."), intent.Id);
        }

        public RecordEnvelope StoreHistoricalCandidate(RecordEnvelope receipt, bool recordedRun = true, bool? namesRun = null)
        {
            string runUrl = Run["html_url"]!.GetValue<string>();
            string draftUrl = Draft["html_url"]!.GetValue<string>();
            RunObservation? run = recordedRun ? new(ReceiptRun, "completed", "success", Commit, runUrl, receipt.At) : null;
            var draft = new ReleaseObservation(Tag, true, draftUrl, Commit, null,
                [new(Checksums, Manifest.Length, null), new(Artifact, 40, ArtifactHash), new(OtherArtifact, 20, OtherArtifactHash)], receipt.At);
            Store("operation", ReleaseFlow.AfterObservation(receipt.Body, run, draft, Version, ReleaseProfile.None, Checksums), receipt.Id);
            JsonObject body = ReleaseFlow.CandidateBody(Version, Repository, Commit, draft,
                [.. namesRun ?? recordedRun ? new[] { $"Release build run {ReceiptRun} on commit {Commit} succeeded: {runUrl}" } : [],
                    $"Draft release {Tag} observed at {draftUrl} with 3 assets and checksums for every asset."],
                [], "The provider built the fixture release.", [], ReleaseProfile.None, Checksums, new([1, 2], 2));
            return Store("release", body);
        }

        public RecordEnvelope Store(string type, JsonObject body, string? supersedes = null, int format = 2, RecordReference? subject = null)
        {
            var draft = new RecordDraft(type, Observe.By, JsonSerializer.SerializeToElement(body), subject ?? new("product", Submit.Product, null), supersedes,
                Format: type == "operation" ? format : Estate.Estate.RecordFormat);
            var signer = new StoreSigner(new FileKeyStore(VericairnHome.Path()), Estate.OperatorDevice);
            AuthoredRecord authored = RecordAuthor.Create(draft, [signer]);
            RecordAuthor.Write(Root, authored);
            return authored.Envelope;
        }
    }
}
