// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitHubProductReleaseProofTests
{
    private const string Repository = "example/widget";
    private const string Version = "1.0.0";
    private const string Tag = "v" + Version;
    private const string Workflow = "widget-draft.yml";
    private const string RefName = "reviewed-" + Version;
    private const string DispatchRef = "refs/tags/" + RefName;
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private const string OtherCommit = "1123456789abcdef0123456789abcdef01234567";
    private const string PublishCommand = "gh release edit " + Tag + " -R github.com/" + Repository + " --draft=false --latest";
    private const string Checksums = "widget-checksums.txt";
    private const string Artifact = "widget.zip";
    private const string OtherArtifact = "widget-manual.txt";
    private const string ReceiptRun = "100";
    private const string RepoPath = "repos/" + Repository;
    private const string RunPath = RepoPath + "/actions/runs/" + ReceiptRun;
    private const string RunUrl = "https://github.com/" + Repository + "/actions/runs/" + ReceiptRun;
    private const string DraftPath = RepoPath + "/releases/250";
    private const string DraftUrl = "https://github.com/" + Repository + "/releases/tag/untagged-x250";
    private const string ChecksumPath = RepoPath + "/releases/assets/500";
    private static readonly string ArtifactHash = ContentHash.Sha256("Widget archive"u8);
    private static readonly string OtherArtifactHash = ContentHash.Sha256("Widget manual"u8);
    private static readonly string Manifest = ArtifactHash[7..] + "  " + Artifact + "\n" + OtherArtifactHash[7..] + "  " + OtherArtifact + "\n";

    [Fact]
    public void ADraftAddressIsKeptInSignedEvidenceAndDisplayed()
    {
        using var fixture = new Fixture();
        fixture.Dispatch();

        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal(DraftUrl, observed.Url);
        Assert.Contains(DraftUrl, observed.Message, StringComparison.Ordinal);
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope operation = model.ById[Assert.IsType<RecordWritten>(observed.Operation).Id];
        Assert.True(operation.HasSignatures);
        Assert.Equal(DraftUrl, operation.Body.GetProperty("observed").GetProperty("url").GetString());
        RecordEnvelope candidate = model.ById[Assert.IsType<RecordWritten>(observed.Candidate).Id];
        Assert.True(candidate.HasSignatures);
        Assert.Equal("candidate", EstateModel.BodyString(candidate, "status"));
        Assert.Contains(candidate.Body.GetProperty("evidence").EnumerateArray(), item =>
            item.GetProperty("summary").GetString()?.Contains(DraftUrl, StringComparison.Ordinal) == true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnActiveBuildReportsItsRunAddressBeforeLookingForADraft(bool strictProof)
    {
        using var fixture = new Fixture(strictProof: strictProof) { ReleaseListed = false };
        fixture.Dispatch();
        fixture.Run["status"] = "in_progress";
        fixture.Run["conclusion"] = null;
        var before = fixture.RecordPins();
        int firstRead = fixture.Reads.Count;

        ReleaseResponse waiting = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.True(waiting.Ok, waiting.Message);
        Assert.Equal("held", waiting.Status);
        Assert.Equal($"The release build is in progress at {RunUrl}. Dispatch remains held.", waiting.Message);
        Assert.Equal(RunUrl, waiting.Url);
        Assert.Equal(ReceiptRun, waiting.Run);
        Assert.Null(waiting.Candidate);
        Assert.Null(waiting.Publish);
        Assert.NotEmpty(fixture.Reads.Skip(firstRead));
        Assert.All(fixture.Reads.Skip(firstRead), path => Assert.Equal(RunPath, path));
        Assert.Equal(before, fixture.RecordPins());
        Assert.Equal(1, fixture.Dispatches);
    }

    [Theory]
    [InlineData(1, Commit, true)]
    [InlineData(1, Commit, false)]
    [InlineData(2, RefName, true)]
    [InlineData(1, "main", false)]
    public void AProductsOwnWorkflowProvesItsDraftAndTheAcceptedCandidateIsPublished(int attempt, string target, bool tagExists)
    {
        using var fixture = new Fixture();
        fixture.Run["run_attempt"] = attempt;
        fixture.Draft["target_commitish"] = target;
        fixture.DraftTagExists = tagExists;
        ReleaseResponse check = fixture.Service.ReleaseCheck(fixture.Submit);
        Assert.True(check.Ok, check.Message);
        Assert.Contains("github-release-v1", check.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Reads);

        ReleaseResponse submitted = fixture.Dispatch();
        Assert.Equal(ReceiptRun, submitted.Run);
        // Reopen the estate so observation has to read the stored dispatch receipt.
        fixture.Reopen();
        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal(ReceiptRun, observed.Run);
        string command = target == "main" && !tagExists ? PublishCommand + " --target " + Commit : PublishCommand;
        Assert.Null(observed.Publish);
        Assert.Contains("at its exact hash as the operator", observed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(command, observed.Message, StringComparison.Ordinal);
        var candidate = fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(observed.Candidate).Id];
        Assert.Equal(Commit, candidate.Body.GetProperty("commit").GetString());
        JsonElement[] artifacts = candidate.Body.GetProperty("artifacts").EnumerateArray().ToArray();
        Assert.Equal(new[] { OtherArtifact, Artifact }, artifacts.Select(asset => asset.GetProperty("name").GetString()));
        Assert.Equal(new[] { OtherArtifactHash, ArtifactHash }, artifacts.Select(asset => asset.GetProperty("hash").GetString()));
        Assert.Contains(ChecksumPath, fixture.Reads);
        Assert.Equal([RunPath], fixture.Reads.Where(IsRunLookup).Distinct());
        Assert.DoesNotContain(fixture.Reads, path => path.Contains("/jobs", StringComparison.Ordinal) || path.Contains("/artifacts", StringComparison.Ordinal));

        fixture.Accept(candidate);
        var before = fixture.RecordPins();
        int firstRead = fixture.Reads.Count;
        ReleaseResponse rechecked = fixture.Service.ReleaseObserve(fixture.Observe);
        ReleaseResponse repeated = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.True(rechecked.Ok, rechecked.Message);
        Assert.True(repeated.Ok, repeated.Message);
        Assert.Equal(command, rechecked.Publish);
        Assert.Equal(command, repeated.Publish);
        Assert.Equal([RunPath, RunPath], fixture.Reads.Skip(firstRead).Where(IsRunLookup));
        Assert.Equal(before, fixture.RecordPins());

        // The branch moved after draft acceptance. Only an explicit target still creates the right tag in that row.
        fixture.PublishByHand(Assert.IsType<string>(repeated.Publish), OtherCommit);
        int firstPublishedRead = fixture.Reads.Count;
        ReleaseResponse published = fixture.Service.ReleaseObserve(fixture.Observe);

        string[] publishedReads = [RunPath, ChecksumPath, $"{RepoPath}/releases/tags/{Tag}", $"{RepoPath}/git/ref/tags/{Tag}"];
        Assert.Equal(publishedReads.Order(StringComparer.Ordinal), fixture.Reads.Skip(firstPublishedRead).Order(StringComparer.Ordinal));
        Assert.True(published.Ok, published.Message);
        Assert.Equal("published", published.Status);
        RecordEnvelope release = fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(published.Release).Id];
        Assert.True(ReleaseType.IsPublicationOf(candidate, release));
        Assert.Equal(1, fixture.Dispatches);
    }

    [Theory]
    [InlineData("wrong symbolic target", "tag", "release.publication-identity")]
    [InlineData("existing tag moved", "tag", "release.publication-identity")]
    [InlineData("another draft commit", "commit", "release.publication-identity")]
    [InlineData("another tag", "tag", "release.publication-identity")]
    [InlineData("added release asset", "added.txt", "release.publication-assets")]
    [InlineData("removed release asset", OtherArtifact, "release.publication-assets")]
    [InlineData("changed release asset", Artifact, "release.publication-assets")]
    [InlineData("changed asset size", Artifact, "release.publication-assets")]
    [InlineData("no reported digest", "lacks a readable GitHub digest", null)]
    [InlineData("unreadable checksum file", Checksums, null)]
    [InlineData("missing run", "run is missing or unreadable", null)]
    [InlineData("unfinished", "release build is in progress", null)]
    [InlineData("failed rerun", "finished with failure", null)]
    [InlineData("unreadable release listing", "listing", null)]
    [InlineData("no draft", "accepted draft", null)]
    public void ARecordedCandidateWithholdsPublicationWhenHostedEvidenceChanges(string difference, string detail, string? code)
    {
        using var fixture = new Fixture();
        fixture.Dispatch();
        ReleaseResponse admitted = fixture.Service.ReleaseObserve(fixture.Observe);
        RecordEnvelope candidate = fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(admitted.Candidate).Id];
        fixture.Accept(candidate);
        var before = fixture.RecordPins();
        fixture.ChangeEvidence(difference);

        ReleaseResponse refused = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.Null(refused.Publish);
        Assert.Null(refused.Candidate);
        Assert.Null(refused.Release);
        Assert.Contains(detail, refused.Message, StringComparison.OrdinalIgnoreCase);
        if (difference == "no draft")
            Assert.Contains("published by Vericairn", refused.Message, StringComparison.OrdinalIgnoreCase);
        else
            Assert.DoesNotContain("accepted draft is not there", refused.Message, StringComparison.OrdinalIgnoreCase);
        if (code is not null)
        {
            Assert.False(refused.Ok);
            Assert.Equal(code, refused.Problem?.Code);
        }
        Assert.Equal(before, fixture.RecordPins());
        Assert.Equal(1, fixture.Dispatches);
    }

    [Fact]
    public void RestoredDraftAndReorderedChecksumsProveTheRecordedCandidateAgain()
    {
        using var fixture = new Fixture();
        fixture.Dispatch();
        ReleaseResponse admitted = fixture.Service.ReleaseObserve(fixture.Observe);
        RecordEnvelope candidate = fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(admitted.Candidate).Id];
        fixture.Accept(candidate);
        var before = fixture.RecordPins();
        fixture.ChangeEvidence("changed release asset");
        Assert.Null(fixture.Service.ReleaseObserve(fixture.Observe).Publish);

        fixture.RestoreArtifactWithReorderedChecksums();
        ReleaseResponse restored = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.True(restored.Ok, restored.Message);
        Assert.Equal(PublishCommand, restored.Publish);
        Assert.Equal(before, fixture.RecordPins());
        Assert.Equal(1, fixture.Dispatches);
    }

    [Theory]
    [InlineData("another run number", "run")]
    [InlineData("another run URL", "run")]
    [InlineData("another repository", "repository")]
    [InlineData("another head repository", "repository")]
    [InlineData("another workflow", "workflow")]
    [InlineData("another ref", "ref")]
    [InlineData("another commit", "commit")]
    [InlineData("another event", "dispatch")]
    [InlineData("missing attempt", "attempt")]
    [InlineData("missing conclusion", "conclusion")]
    [InlineData("unfinished", "in progress")]
    [InlineData("no draft", "draft")]
    [InlineData("two drafts", "draft")]
    [InlineData("published", "draft")]
    [InlineData("another tag", "tag")]
    [InlineData("another draft ID", "release identity")]
    [InlineData("another draft commit", "commit")]
    [InlineData("wrong symbolic target", "commit")]
    [InlineData("missing checksum file", Checksums)]
    [InlineData("unreadable checksum file", Checksums)]
    [InlineData("bad checksum line", Checksums)]
    [InlineData("different checksum", Artifact)]
    [InlineData("no reported digest", "lacks a readable GitHub digest")]
    [InlineData("file absent from the list", OtherArtifact)]
    [InlineData("listed file not attached", OtherArtifact)]
    [InlineData("duplicate listed file", Artifact)]
    [InlineData("receipt has no run number", "receipt")]
    public void IncompleteOrMismatchedHostedEvidenceHoldsTheRelease(string difference, string expectedDetail)
    {
        using var fixture = new Fixture(receipt: difference != "receipt has no run number");
        ReleaseResponse submitted = fixture.Dispatch();
        fixture.ChangeEvidence(difference);
        int before = fixture.Reads.Count;
        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal("held", observed.Status);
        Assert.Null(observed.Candidate);
        Assert.Null(observed.Publish);
        Assert.Contains(expectedDetail, observed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(fixture.Service.Session.Load().Current("release"));
        Assert.Equal(1, fixture.Dispatches);
        if (submitted.Run is null)
        {
            Assert.Contains("finish the release by hand", observed.Message, StringComparison.Ordinal);
            Assert.Empty(fixture.Reads.Skip(before));
        }
        else
        {
            Assert.Equal([RunPath], fixture.Reads.Skip(before).Where(IsRunLookup).Distinct());
        }
    }

    [Fact]
    public void ARunInferredAfterDispatchIsNotARecordedDispatchReceipt()
    {
        using var fixture = new Fixture(receipt: false);
        ReleaseResponse dispatched = fixture.Dispatch();
        var original = fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(dispatched.Operation).Id];
        JsonObject inferred = ReleaseFlow.AfterUncertainty(original.Body, "Earlier reconciliation inferred a run number.");
        inferred["target"]!["run"] = ReceiptRun;
        RunEstate.Ok(fixture.Service.NewRecord(new("operation", fixture.Observe.By, JsonSerializer.SerializeToElement(inferred),
            $"product:{fixture.Submit.Product}", original.Id)));
        int before = fixture.Reads.Count;

        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal("held", observed.Status);
        Assert.Contains("no recorded dispatch receipt run number", observed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(observed.Candidate);
        Assert.Empty(fixture.Reads.Skip(before));
        Assert.Equal(1, fixture.Dispatches);
    }

    [Fact]
    public void TheLatestUnsuccessfulAttemptIsRecordedWithoutADraft()
    {
        using var fixture = new Fixture();
        ReleaseResponse dispatched = fixture.Dispatch();
        fixture.Run["run_attempt"] = 2;
        fixture.Run["conclusion"] = "failure";
        fixture.ReleaseListed = false;
        int before = fixture.Reads.Count;
        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.Equal("known-failure", observed.Status);
        Assert.Equal(ReceiptRun, observed.Run);
        Assert.Null(observed.Candidate);
        Assert.Contains("failure", observed.Message, StringComparison.Ordinal);
        var signed = fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(observed.Operation).Id];
        Assert.Equal(dispatched.Operation!.Id, signed.Supersedes);
        Assert.True(signed.HasSignatures);
        Assert.Equal([RunPath], fixture.Reads.Skip(before));
        Assert.Equal(1, fixture.Dispatches);
    }

    [Fact]
    public void ASuccessfulRerunAfterARecordedFailureProducesOneCandidate()
    {
        using var fixture = new Fixture();
        RecordEnvelope failure = fixture.RecordFailedRun();
        fixture.Reopen();
        fixture.Run["run_attempt"] = 2;
        fixture.Run["conclusion"] = "success";
        fixture.ReleaseListed = true;
        int firstRead = fixture.Reads.Count;

        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.True(observed.Ok, observed.Message + " " + string.Join(" ", observed.Problem?.Findings.Select(finding => finding.Message) ?? []));
        Assert.Equal("observed-success", observed.Status);
        Assert.Equal(ReceiptRun, observed.Run);
        Assert.Null(observed.Publish);
        var records = fixture.Service.Session.Load();
        RecordEnvelope success = records.Latest(failure);
        Assert.Equal(Assert.IsType<RecordWritten>(observed.Operation).Id, success.Id);
        Assert.Equal("observed-success", EstateModel.BodyString(success, "status"));
        RecordEnvelope uncertain = records.ById[Assert.IsType<string>(success.Supersedes)];
        Assert.Equal("uncertain", EstateModel.BodyString(uncertain, "status"));
        Assert.Equal(failure.Id, uncertain.Supersedes);
        RecordEnvelope candidate = Assert.Single(records.ById.Values, record => record.Type == "release");
        Assert.Equal(Assert.IsType<RecordWritten>(observed.Candidate).Id, candidate.Id);
        Assert.Equal("candidate", EstateModel.BodyString(candidate, "status"));
        Assert.Equal([RunPath], fixture.Reads.Skip(firstRead).Where(IsRunLookup));
        Assert.Contains(ChecksumPath, fixture.Reads.Skip(firstRead));
        Assert.Equal(1, fixture.Dispatches);

        fixture.Accept(candidate);
        Assert.Equal(PublishCommand, fixture.Service.ReleaseObserve(fixture.Observe).Publish);
    }

    [Fact]
    public void AnUnfinishedRerunAfterARecordedFailureHoldsWithoutWriting()
    {
        using var fixture = new Fixture();
        fixture.RecordFailedRun();
        fixture.Run["run_attempt"] = 2;
        fixture.Run["status"] = "in_progress";
        fixture.Run["conclusion"] = null;
        var before = fixture.RecordPins();
        int firstRead = fixture.Reads.Count;

        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.Equal("held", observed.Status);
        Assert.True(observed.Ok, observed.Message);
        Assert.Equal(ReceiptRun, observed.Run);
        Assert.StartsWith($"The release build is in progress at {RunUrl}.", observed.Message, StringComparison.Ordinal);
        Assert.Equal(RunUrl, observed.Url);
        Assert.Null(observed.Candidate);
        Assert.Null(observed.Publish);
        Assert.Equal(before, fixture.RecordPins());
        Assert.Equal([RunPath], fixture.Reads.Skip(firstRead));
        Assert.Equal(1, fixture.Dispatches);
    }

    [Fact]
    public void ARunThatStillFailsLeavesTheRecordedFailureAndFencesSubmission()
    {
        using var fixture = new Fixture();
        fixture.RecordFailedRun();
        var before = fixture.RecordPins();

        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);
        ReleaseResponse submitted = fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The run failed." });

        Assert.Equal("known-failure", observed.Status);
        Assert.Contains("Dispatch remains fenced", observed.Message, StringComparison.Ordinal);
        Assert.Null(observed.Candidate);
        Assert.Null(observed.Publish);
        Assert.False(submitted.Ok, submitted.Message);
        Assert.Equal(before, fixture.RecordPins());
        Assert.Equal(1, fixture.Dispatches);
    }

    [Fact]
    public void StrictProofKeepsTheRecordedFailureWithoutAnotherRequest()
    {
        using var fixture = new Fixture(strictProof: true);
        fixture.RecordFailedRun();
        fixture.Run["run_attempt"] = 2;
        fixture.Run["conclusion"] = "success";
        var before = fixture.RecordPins();
        int firstRead = fixture.Reads.Count;

        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.Equal("known-failure", observed.Status);
        Assert.Equal(ReceiptRun, observed.Run);
        Assert.Contains("Dispatch remains fenced", observed.Message, StringComparison.Ordinal);
        Assert.Null(observed.Candidate);
        Assert.Equal(before, fixture.RecordPins());
        Assert.Empty(fixture.Reads.Skip(firstRead));
        Assert.Equal(1, fixture.Dispatches);
    }

    [Fact]
    public void AFailedRerunHoldsACandidateWhenOnlyTheEarlierSuccessWasRecorded()
    {
        using var fixture = new Fixture();
        ReleaseResponse dispatched = fixture.Dispatch();
        var receipt = fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(dispatched.Operation).Id];
        ReleaseResponse incomplete = fixture.Service.ReleaseObserve(fixture.Observe with { Signing = new string('x', 201) });
        Assert.False(incomplete.Ok);
        Assert.Equal("observed-success", incomplete.Status);
        Assert.Contains(incomplete.Problem!.Findings, finding => finding.Code == "body.length");
        RecordEnvelope earlier = fixture.Service.Session.Load().Latest(receipt);
        fixture.Run["run_attempt"] = 2;
        fixture.Run["conclusion"] = "failure";

        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal("held", observed.Status);
        Assert.Equal(earlier.Id, observed.Operation?.Id);
        Assert.Contains("finished with failure", observed.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Service.Session.Load().Current("release"));
        Assert.Equal(1, fixture.Dispatches);
    }

    [Fact]
    public void AMissingWorkflowFileIsAConfirmedRefusalAndTheVersionCanBeSubmittedAgain()
    {
        using var fixture = new Fixture();
        fixture.DispatchRefusal = HttpStatusCode.NotFound;

        ReleaseResponse refused = fixture.Service.ReleaseSubmit(fixture.Submit);

        Assert.Equal("known-failure", refused.Status);
        Assert.Equal("Nothing was dispatched. GitHub refused the dispatch with HTTP 404, and its list of dispatched runs at commit "
            + $"{Commit[..12]} shows no run of {Workflow}. Fix the cause, then use release submit with --reconciliation to retry.", refused.Message);
        Assert.Equal(0, fixture.Dispatches);

        // The run list that cannot be read keeps the next attempt held, and the answer says so.
        fixture.RunListUnreadable = true;
        ReleaseResponse held = fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The workflow file is there now." });
        Assert.Equal("uncertain", held.Status);
        Assert.Contains($"its list of dispatched runs at commit {Commit[..12]} could not be read in full", held.Message, StringComparison.Ordinal);
        Assert.False(fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "It never left." }).Ok);
        Assert.False(fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "It never left." }).Ok);
        Assert.Equal(0, fixture.Dispatches);
    }

    [Fact]
    public void ARefusedSubmissionIsRepeatedOnceTheWorkflowIsThere()
    {
        using var fixture = new Fixture();
        fixture.DispatchRefusal = HttpStatusCode.NotFound;
        Assert.Equal("known-failure", fixture.Service.ReleaseSubmit(fixture.Submit).Status);
        fixture.DispatchRefusal = null;

        ReleaseResponse dispatched = fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The workflow file is there now." });

        Assert.True(dispatched.Ok, dispatched.Message);
        Assert.Equal(1, fixture.Dispatches);
    }

    // The dry check judges the record that a submission would sign by the same rule as the write, so it finds this before anything is signed.
    [Fact]
    public void TheDryCheckRefusesARetryThatWouldTakeAwayASignedDispatchFact()
    {
        using var fixture = new Fixture();
        fixture.DispatchRefusal = HttpStatusCode.NotFound;
        Assert.Equal("known-failure", fixture.Service.ReleaseSubmit(fixture.Submit).Status);
        ReleaseSubmitRequest retry = fixture.Submit with { Reconciliation = "The workflow file is there now." };
        Assert.True(fixture.Service.ReleaseCheck(retry).Ok);

        // Another provider of the same name, which does not sign the address list that the first record holds.
        var provider = new FakeReleaseProvider(GitHubReleaseProvider.ProviderId) { HeadSha = Commit };
        fixture.Service.Providers.Register(provider);
        var before = fixture.RecordPins();
        ReleaseResponse check = fixture.Service.ReleaseCheck(retry);
        ReleaseResponse submitted = fixture.Service.ReleaseSubmit(retry);

        const string reason = "This revision does not state release-authorities, which an earlier record of this release signed.";
        Assert.False(check.Ok);
        Assert.Contains(check.Check!.Objections, objection => objection.Code == "release.dispatch-facts"
            && objection.Message.Contains(reason, StringComparison.Ordinal));
        Assert.False(submitted.Ok);
        Assert.Contains(reason, submitted.Message, StringComparison.Ordinal);
        Assert.Empty(provider.Dispatches);
        Assert.Equal(before, fixture.RecordPins());
    }

    // The rule judges the record about to be signed. A dispatch that an earlier version stored without the facts holds no later write.
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void AStoredDispatchWithoutItsFactsHoldsNoOtherWrite(int format)
    {
        using var fixture = new Fixture(recordFormat: format);
        RecordEnvelope stored = fixture.StoreHistoricalIntent(format);
        fixture.Reopen();

        using JsonDocument order = JsonDocument.Parse("""
            {"key":"WRITE-1","kind":"ordinary","title":"Unrelated work","intent":"Record unrelated work.","scope":["fixture"],
             "exitQuestion":"Was the work recorded?","inputs":[],"deliverables":["work order"]}
            """);
        WriteOutcome written = fixture.Service.NewRecord(new("work-order", fixture.Observe.By, order.RootElement));

        Assert.True(written.Ok, JsonSerializer.Serialize(written.Problem, ProtocolJson.Options));
        Assert.Equal(0, fixture.Service.Validate().Errors);
        // The same body as a record of its own is a new first dispatch.
        JsonObject first = JsonNode.Parse(stored.Body.GetRawText())!.AsObject();
        first["identity"] = first["identity"]!.GetValue<string>() + ".1";
        WriteOutcome refused = fixture.Service.NewRecord(new("operation", fixture.Observe.By, JsonSerializer.SerializeToElement(first),
            "product:" + fixture.Submit.Product));
        Assert.Contains("needs its signed releaseCommit and release-authorities", refused.Problem?.Message, StringComparison.Ordinal);
    }

    private static bool IsRunLookup(string path) => path.Contains("/runs", StringComparison.Ordinal);

    public sealed partial class Fixture : IDisposable
    {
        private RunEstate Estate { get; }
        public EstateService Service => Estate.Service;
        public string Root => Estate.Estate.Root;
        public ReleaseSubmitRequest Submit { get; }
        public ReleaseObserveRequest Observe { get; }
        public List<string> Reads { get; } = [];
        public int Dispatches { get; private set; }
        public JsonObject Run { get; }
        public JsonObject Draft { get; }
        public bool ReleaseListed { get; set; } = true;
        public bool DraftTagExists { get; set; } = true;
        private bool anotherDraft;
        private bool unreadableReleaseListing;
        private bool runMissing;
        public bool RedirectChecksum { get; set; }
        public HttpStatusCode? DispatchRefusal { get; set; }
        public bool RunListUnreadable { get; set; }
        private string tagCommit = Commit;
        private string? manifest = Manifest;
        private JsonArray Assets => Draft["assets"]!.AsArray();

        public Fixture(bool receipt = true, bool strictProof = false, int recordFormat = 3)
        {
            Estate = new(recordFormat: recordFormat, keepOperatorKey: true);
            Run = JsonSerializer.SerializeToNode(new
            {
                id = 100, run_attempt = 1, @event = "workflow_dispatch", status = "completed", conclusion = "success",
                head_sha = Commit, head_branch = RefName, path = $".github/workflows/{Workflow}@{DispatchRef}",
                repository = new { full_name = Repository }, head_repository = new { full_name = Repository },
                html_url = $"https://github.com/{Repository}/actions/runs/{ReceiptRun}",
            })!.AsObject();
            Draft = JsonSerializer.SerializeToNode(new
            {
                id = 250, draft = true, tag_name = Tag, target_commitish = Commit,
                html_url = DraftUrl,
                body = "Widget now accepts a configuration file.",
                assets = new[]
                {
                    new { id = 500, state = "uploaded", name = Checksums, size = Manifest.Length, digest = ContentHash.Sha256(Encoding.UTF8.GetBytes(Manifest)) },
                    new { id = 501, state = "uploaded", name = Artifact, size = 40, digest = ArtifactHash },
                    new { id = 502, state = "uploaded", name = OtherArtifact, size = 20, digest = OtherArtifactHash },
                },
            })!.AsObject();
            Service.Providers.Register(new GitHubReleaseStandIn(http => Respond(http, receipt)).Provider());
            ReleaseGateSource.Prepare(Service, Repository, Commit);
            string by = Estate.Estate.OperatorId;
            string proofSetting = strictProof ? ",\"proof-profile\":\"vericairn-release-v1\"" : "";
            RecordWritten product = RunEstate.Ok(Service.NewRecord(new("product", by, RunEstate.Json($$"""
                {"name":"Widget","slug":"widget","summary":"A configuration tool.",
                 "editions":[{"name":"Community","slug":"community","summary":"Free."}],
                 "surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}],
                 "release":{"destination":{"provider":"github-releases",
                   "settings":{"repository":"{{Repository}}","workflow":"{{Workflow}}","checksums":"{{Checksums}}"{{proofSetting}}} } } }
                """))));
            Submit = new(product.Id, Version, Repository, by, DispatchRef, Commit: Commit, Expected: product.Hash)
                { ClientBuild = EstateService.Version };
            Observe = new(Version, Repository, by, Product: product.Id, Provider: GitHubReleaseProvider.ProviderId);
        }

        public ReleaseResponse Dispatch()
        {
            ReleaseResponse submitted = Service.ReleaseSubmit(Submit);
            Assert.True(submitted.Ok == (submitted.Run is not null), submitted.Message);
            Assert.Equal(submitted.Run is null ? "uncertain" : "dispatched", submitted.Status);
            Assert.Equal(1, Dispatches);
            return submitted;
        }

        public RecordEnvelope RecordFailedRun()
        {
            ReleaseResponse dispatched = Dispatch();
            Run["conclusion"] = "failure";
            ReleaseListed = false;
            ReleaseResponse observed = Service.ReleaseObserve(Observe);
            Assert.Equal("known-failure", observed.Status);
            Assert.Equal(ReceiptRun, observed.Run);
            Assert.Null(observed.Candidate);
            RecordEnvelope failure = Service.Session.Load().ById[Assert.IsType<RecordWritten>(observed.Operation).Id];
            Assert.Equal(dispatched.Operation!.Id, failure.Supersedes);
            Assert.True(failure.HasSignatures);
            return failure;
        }

        public void Accept(RecordEnvelope candidate)
        {
            WriteOutcome accepted = Service.NewRecord(new("acceptance", Observe.By,
                RunEstate.Json("""{"statement":"Accept the exact Widget draft.","basis":[],"self":true}"""),
                $"release:{candidate.Id}:{candidate.ComputedHash}"));
            Assert.True(accepted.Ok, accepted.Problem?.Message);
        }

        public (string Id, string Hash)[] RecordPins() =>
            [.. Service.Session.Load().ById.Values.OrderBy(record => record.Id, StringComparer.Ordinal)
                .Select(record => (record.Id, record.ComputedHash))];

        public void PublishByHand(string command, string branchCommit)
        {
            string[] words = command.Split(' ');
            Assert.Contains("--draft=false", words);
            int targetArgument = Array.IndexOf(words, "--target");
            string target = targetArgument < 0 ? Draft["target_commitish"]!.GetValue<string>() : words[targetArgument + 1];
            if (!DraftTagExists)
                tagCommit = target == "main" ? branchCommit : target;
            DraftTagExists = true;
            Draft["target_commitish"] = target;
            Draft["draft"] = false;
            Draft["html_url"] = $"https://github.com/{Repository}/releases/tag/{Tag}";
            Draft["published_at"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow);
        }

        public void RestoreArtifactWithReorderedChecksums()
        {
            Assets[1]!["digest"] = ArtifactHash;
            int firstLineEnd = Manifest.IndexOf('\n') + 1;
            ChangeManifest(Manifest[firstLineEnd..] + Manifest[..firstLineEnd]);
        }

        public void ChangeEvidence(string difference)
        {
            switch (difference)
            {
                case "another run number": Run["id"] = 101; break;
                case "another run URL": Run["html_url"] = $"https://github.com/{Repository}/actions/runs/101"; break;
                case "another repository": Run["repository"]!["full_name"] = "example/other"; break;
                case "another head repository": Run["head_repository"]!["full_name"] = "example/other"; break;
                case "another workflow": Run["path"] = $".github/workflows/other.yml@{DispatchRef}"; break;
                case "another ref": Run["path"] = $".github/workflows/{Workflow}@refs/heads/{RefName}"; break;
                case "another commit": Run["head_sha"] = new string('a', 40); break;
                case "another event": Run["event"] = "push"; break;
                case "missing attempt": Run.Remove("run_attempt"); break;
                case "missing conclusion": Run.Remove("conclusion"); break;
                // Keep the success-shaped conclusion to detect unchecked status independently.
                case "unfinished": Run["status"] = "in_progress"; break;
                case "no draft": ReleaseListed = false; break;
                case "two drafts": anotherDraft = true; break;
                case "published": Draft["draft"] = false; break;
                case "another tag": Draft["tag_name"] = "v1.0.1"; break;
                case "another draft ID": Draft["id"] = 251; break;
                case "another draft commit": Draft["target_commitish"] = new string('a', 40); break;
                case "wrong symbolic target": Draft["target_commitish"] = RefName; tagCommit = OtherCommit; break;
                case "existing tag moved": tagCommit = OtherCommit; break;
                case "added release asset":
                    string digest = ContentHash.Sha256("Another release asset"u8);
                    Assets.Add(JsonSerializer.SerializeToNode(new { id = 503, name = "added.txt", state = "uploaded", size = 80, digest }));
                    ChangeManifest(Manifest + digest[7..] + "  added.txt\n");
                    break;
                case "removed release asset":
                    Assets.RemoveAt(2);
                    ChangeManifest(Manifest[..(Manifest.IndexOf('\n') + 1)]);
                    break;
                case "changed release asset":
                    string changed = ContentHash.Sha256("Rebuilt Widget archive"u8);
                    Assets[1]!["digest"] = changed;
                    ChangeManifest(Manifest.Replace(ArtifactHash[7..], changed[7..], StringComparison.Ordinal));
                    break;
                case "changed asset size": Assets[1]!["size"] = 41; break;
                case "missing run": runMissing = true; break;
                case "failed rerun": Run["conclusion"] = "failure"; Run["run_attempt"] = 2; break;
                case "unreadable release listing": unreadableReleaseListing = true; break;
                case "missing checksum file": Assets.RemoveAt(0); break;
                case "unreadable checksum file": manifest = null; break;
                case "bad checksum line": ChangeManifest("checksum data missing\n"); break;
                case "different checksum": ChangeManifest(Manifest.Replace(ArtifactHash[7..], new string('a', 64), StringComparison.Ordinal)); break;
                case "no reported digest": Assets[1]!["digest"] = null; break;
                case "file absent from the list": ChangeManifest(Manifest[..(Manifest.IndexOf('\n') + 1)]); break;
                case "listed file not attached": Assets.RemoveAt(2); break;
                case "duplicate listed file": ChangeManifest(Manifest + Manifest[..(Manifest.IndexOf('\n') + 1)]); break;
                case "receipt has no run number": break;
                default: throw new ArgumentOutOfRangeException(nameof(difference));
            }
        }

        private void ChangeManifest(string changed)
        {
            manifest = changed;
            Assets[0]!["size"] = changed.Length;
            Assets[0]!["digest"] = ContentHash.Sha256(Encoding.UTF8.GetBytes(changed));
        }

        private string ReleaseListing()
        {
            var listed = Draft.DeepClone().AsObject();
            listed["tag_name"] = Tag;
            return new JsonArray(listed).ToJsonString();
        }

        private HttpResponseMessage Respond(HttpRequestMessage http, bool receipt)
        {
            string path = GitHubReleaseStandIn.Path(http);
            if (http.Method == HttpMethod.Post)
            {
                Assert.Equal($"{RepoPath}/actions/workflows/{Workflow}/dispatches", path);
                using JsonDocument payload = JsonDocument.Parse(http.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                Assert.Equal(DispatchRef, payload.RootElement.GetProperty("ref").GetString());
                Assert.Equal(Version, payload.RootElement.GetProperty("inputs").GetProperty("version").GetString());
                if (DispatchRefusal is { } refusal) return new(refusal);
                Dispatches++;
                return receipt
                    ? GitHubReleaseStandIn.Ok($$"""{"workflow_run_id":{{ReceiptRun}},"html_url":"https://github.com/{{Repository}}/actions/runs/{{ReceiptRun}}"}""")
                    : new(HttpStatusCode.NoContent);
            }

            Assert.Equal(HttpMethod.Get, http.Method);
            Reads.Add(path);
            if (path == $"{RepoPath}/git/ref/tags/{Tag}")
            {
                if (!DraftTagExists) return GitHubReleaseStandIn.Missing();
                return GitHubReleaseStandIn.Ok($$"""{"ref":"refs/tags/{{Tag}}","object":{"type":"commit","sha":"{{tagCommit}}"} }""");
            }
            if (path == $"{RepoPath}/git/ref/tags/{RefName}"
                || path.StartsWith($"{RepoPath}/commits/", StringComparison.Ordinal)
                || path.StartsWith($"{RepoPath}/rulesets", StringComparison.Ordinal))
                return GitHubReleaseTagTests.ApprovedTagRead(http);

            return path switch
            {
                RepoPath + "/actions/runs?event=workflow_dispatch&head_sha=" + Commit + "&per_page=100" when !RunListUnreadable =>
                    GitHubReleaseStandIn.Ok("""{"total_count":0,"workflow_runs":[]}"""),
                RepoPath => GitHubReleaseStandIn.Ok($$$"""{"full_name":"{{{Repository}}}","permissions":{"push":true}}"""),
                RunPath when runMissing => GitHubReleaseStandIn.Missing(),
                RunPath => GitHubReleaseStandIn.Ok(Run.ToJsonString()),
                RunPath + "/attempts/1/jobs?per_page=100" or RunPath + "/attempts/2/jobs?per_page=100" =>
                    GitHubReleaseStandIn.Ok("""{"total_count":1,"jobs":[{"name":"Build and upload Widget","conclusion":"success"}]}"""),
                RepoPath + "/releases?per_page=100" when unreadableReleaseListing => new(HttpStatusCode.ServiceUnavailable),
                RepoPath + "/releases?per_page=100" when !ReleaseListed => GitHubReleaseStandIn.Ok("[]"),
                RepoPath + "/releases?per_page=100" when anotherDraft => GitHubReleaseStandIn.Ok($$"""[{"id":250,"tag_name":"{{Tag}}"},{"id":251,"tag_name":"{{Tag}}"}]"""),
                RepoPath + "/releases?per_page=100" => GitHubReleaseStandIn.Ok(ReleaseListing()),
                RepoPath + "/releases/tags/" + Tag when Draft["draft"]!.GetValue<bool>() => GitHubReleaseStandIn.Missing(),
                RepoPath + "/releases/tags/" + Tag or DraftPath => GitHubReleaseStandIn.Ok(Draft.ToJsonString()),
                ChecksumPath when RedirectChecksum => GitHubReleaseStandIn.Redirect($"https://{GitHubReleaseProvider.AssetHost}/fixture-checksums"),
                ChecksumPath or "fixture-checksums" when manifest is not null => GitHubReleaseStandIn.Ok(manifest),
                _ => GitHubReleaseStandIn.Missing(),
            };
        }

        public void Reopen() => Estate.Reopen();

        public void Dispose() => Estate.Dispose();
    }
}
