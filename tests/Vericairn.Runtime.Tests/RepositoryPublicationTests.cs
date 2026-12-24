// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using RequestData = Vericairn.Records.Tests.OperatorRequestTests;

namespace Vericairn.Runtime.Tests;

public sealed class RepositoryPublicationTests
{
    private const string Destination = "Example/widget";
    private const string BlockedTerm = "privatecitrus";
    private const string HeldKey = "FIX-90";
    private const string Marker = "unpublished message text";
    private const string FirstPushReceiptSummary =
        "Passing whole-history scan of the advertised repository refs before the first public checked push.";
    private static readonly string Refs = ContentHash.Sha256("advertised refs"u8);
    private static readonly string MovedRefs = ContentHash.Sha256("changed advertised refs"u8);
    private static readonly string[] AggregateFields = ["findingCount", "refsDigest", "tool", "verdict", "version"];
    private static readonly string[] ScanGaps =
    [
        "unreachable from advertised refs", "pull-request", "issue", "discussion", "release assets", "Actions logs",
        "artifacts", "wiki",
    ];

    [Theory]
    [InlineData("passed", 0, false, false, 0)]
    [InlineData("findings", 2, false, false, 2)]
    [InlineData("passed", 0, true, false, 1)]
    [InlineData("passed", 0, false, true, 1)]
    [InlineData("findings", 2, true, true, 4)]
    public void AHistoryScanSignsOnlyAggregateEvidence(
        string scannerVerdict, int scannerCount, bool blocked, bool held, int total)
    {
        using var f = new ChangesFlowTests.Fixture();
        var signer = f.Estate.AdmitFileSigner();
        CommitMessageTests.Declare(f.Estate, signer, "fixture-terms",
            CommitMessageTests.Rule("terms", BlockedTerms.Kind, new() { ["terms"] = new JsonArray(BlockedTerm) }));
        AddHold(f);
        f.Adapter.HistorySnapshot = new(Refs, new("fixture-scanner", "1.2.3", Refs, scannerVerdict, scannerCount),
        [
            new(ChangesFlowTests.Head, (blocked ? BlockedTerm + " " : "") + Marker),
            new(ChangesFlowTests.Basis, held ? "Implements " + HeldKey + "." : "Add a note."),
        ])
        {
            Findings = Enumerable.Range(0, scannerCount).Select(_ =>
                new HistoryScanFinding(ChangesFlowTests.Head, "content", "scanner-rule")).ToArray(),
        };

        ChangeResponse response = Scan(f);

        Assert.Equal(total == 0, response.Ok);
        Assert.Equal(total == 0 ? "observed-success" : "known-failure", response.Status);
        Assert.Equal(total, response.HistoryFindings?.Count ?? 0);
        if (blocked) Assert.Contains(new(ChangesFlowTests.Head, "message", "blocked-term"), response.HistoryFindings!);
        if (held) Assert.Contains(new(ChangesFlowTests.Basis, "message", "disclosure-hold"), response.HistoryFindings!);
        string answer = JsonSerializer.Serialize(response, ProtocolJson.Options);
        foreach (string source in new[] { BlockedTerm, HeldKey, Marker })
            Assert.False(answer.Contains(source, StringComparison.Ordinal), "The response contained source text.");
        Assert.All(ScanGaps, gap => Assert.Contains(gap, response.Message, StringComparison.Ordinal));
        Assert.Equal("https://example.invalid/" + Destination, Assert.Single(f.Adapter.HistoryScans));
        Assert.Equal(0, f.Adapter.Pushes);
        EstateModel model = f.Estate.Load();
        RecordEnvelope operation = Assert.Single(model.Current("operation"));
        Assert.Equal(operation.Id, response.Operation?.Id);
        Assert.Equal(model.ById[f.Product].Reference, operation.Subject);
        Assert.Equal("change-scan", EstateModel.BodyString(operation, "action"));
        Assert.True(SignatureChecks.IsAuthentic(model, operation));
        Assert.False(operation.Body.TryGetProperty("dispatchedAt", out _));
        Assert.Empty(operation.Body.GetProperty("evidence").EnumerateArray());
        JsonElement aggregate = operation.Body.GetProperty("scan");
        Assert.Equal(AggregateFields, aggregate.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal));
        Assert.Equal("fixture-scanner", aggregate.GetProperty("tool").GetString());
        Assert.Equal("1.2.3", aggregate.GetProperty("version").GetString());
        Assert.Equal(Refs, aggregate.GetProperty("refsDigest").GetString());
        Assert.Equal(total == 0 ? "passed" : "findings", aggregate.GetProperty("verdict").GetString());
        Assert.Equal(total, aggregate.GetProperty("findingCount").GetInt32());
        string recorded = operation.Body.GetRawText();
        Assert.DoesNotContain(BlockedTerm, recorded, StringComparison.Ordinal);
        Assert.DoesNotContain(HeldKey, recorded, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, recorded, StringComparison.Ordinal);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("refs/heads/series/", "ref name", true)]
    [InlineData("refs/heads/series/", "ref name", false)]
    [InlineData("refs/tags/series/", "ref name", true)]
    [InlineData("refs/tags/series/", "ref name", false)]
    [InlineData("Notes for ", "message", true)]
    [InlineData("Notes for ", "message", false)]
    public void HistoryScanAppliesTheMessagePolicyToBranchAndTagNamesAndTagMessages(string prefix, string kind, bool held)
    {
        using var f = new ChangesFlowTests.Fixture();
        var signer = f.Estate.AdmitFileSigner();
        CommitMessageTests.Declare(f.Estate, signer, "fixture-terms",
            CommitMessageTests.Rule("terms", BlockedTerms.Kind, new() { ["terms"] = new JsonArray(BlockedTerm) }));
        AddHold(f);
        string matched = held ? HeldKey : BlockedTerm;
        f.Adapter.HistorySnapshot = new(Refs, new("fixture-scanner", "1.2.3", Refs, "passed", 0), [])
        {
            PolicyText = [new(ChangesFlowTests.Head, kind, prefix + matched)],
        };

        ChangeResponse response = Scan(f);

        Assert.False(response.Ok);
        Assert.Null(response.Problem);
        Assert.Equal(new HistoryScanFinding(ChangesFlowTests.Head, kind, held ? "disclosure-hold" : "blocked-term"),
            Assert.Single(response.HistoryFindings!));
        RecordEnvelope observation = f.Estate.Load().ById[response.Operation!.Id];
        Assert.Equal(1, observation.Body.GetProperty("scan").GetProperty("findingCount").GetInt32());
        Assert.False(observation.Body.GetRawText().Contains(matched, StringComparison.Ordinal), "The receipt contained source text.");
        Assert.False(JsonSerializer.Serialize(response, ProtocolJson.Options).Contains(matched, StringComparison.Ordinal), "The response contained source text.");
    }

    [Fact]
    public void HistoryScanRefusesScannerResultsMissingFindingLocations()
    {
        using var f = new ChangesFlowTests.Fixture();
        f.Estate.AdmitFileSigner();
        f.Adapter.HistorySnapshot = new(Refs, new("fixture-scanner", "1.2.3", Refs, "findings", 1), []);

        ChangeResponse response = Scan(f);

        Assert.Equal("change.history-scan", response.Problem?.Code);
        Assert.Null(response.Operation);
        Assert.Null(response.HistoryFindings);
    }

    [Theory]
    [InlineData("missing", false, 0)]
    [InlineData("findings", false, 0)]
    [InlineData("unsigned", false, 0)]
    [InlineData("different repository", false, 0)]
    [InlineData("moved", false, 1)]
    [InlineData("unavailable", false, 1)]
    [InlineData("current", true, 1)]
    public void PublishingRequiresSignedPassingEvidenceOfTheCurrentRepositoryRefs(string evidence, bool publishes, int refReads)
    {
        using var f = new ChangesFlowTests.Fixture();
        f.Estate.AdmitFileSigner();
        RecordEnvelope repository = Repository(f);
        f.Adapter.HistorySnapshot = new(Refs, new("fixture-scanner", "1.2.3", Refs, "passed", 0), []);
        f.Adapter.ObservedHistory = Refs;

        switch (evidence)
        {
            case "missing":
                break;
            case "unsigned":
                RecordEnvelope product = f.Estate.Load().ById[f.Product];
                JsonObject fake = PassingReceipt(f, product, repository);
                RecordEnvelope unsigned = f.Estate.Add("operation", f.Estate.OperatorId, fake.ToJsonString(), product.Reference);
                Assert.Empty(unsigned.Signatures);
                break;
            case "different repository":
                string withTools = f.Declare(f.Product, f.Entry("code"), f.OtherEntry());
                ChangeResponse other = f.Service.ChangesScan(new(withTools, f.Estate.OperatorId, "tools"));
                Assert.True(other.Ok, other.Message);
                Assert.Equal("https://example.invalid/Example/tools", Assert.Single(f.Adapter.HistoryScans));
                break;
            case "findings":
                f.Adapter.HistorySnapshot = new(Refs, new("fixture-scanner", "1.2.3", Refs, "findings", 1), [])
                {
                    Findings = [new(ChangesFlowTests.Head, "content", "scanner-rule")],
                };
                ChangeResponse failed = Scan(f);
                Assert.False(failed.Ok);
                Assert.Equal("known-failure", failed.Status);
                Assert.NotNull(failed.Operation);
                break;
            default:
                ChangeResponse passed = Scan(f);
                Assert.True(passed.Ok, passed.Message);
                if (evidence == "moved") f.Adapter.ObservedHistory = MovedRefs;
                if (evidence == "unavailable") f.Adapter.ObservedHistory = null;
                break;
        }

        WriteOutcome revision = Publish(f, repository);

        Assert.Equal(publishes, revision.Ok);
        Assert.Equal(refReads, f.Adapter.HistoryObservations.Count);
        Assert.All(f.Adapter.HistoryObservations, remote => Assert.Equal("https://example.invalid/" + Destination, remote));
        EstateModel model = f.Estate.Load();
        if (publishes)
        {
            RecordEnvelope current = model.Latest(repository);
            Assert.Equal(revision.Written!.Id, current.Id);
            Assert.Equal("public", EstateModel.BodyString(current, "visibility"));
        }
        else
        {
            Assert.Equal("change.public-unscanned", revision.Problem?.Code);
            Assert.Equal(repository.Reference, model.Latest(repository).Reference);
        }
    }

    [Fact]
    public void AGenericWriteCannotSupplyAScanReceipt()
    {
        using var f = new ChangesFlowTests.Fixture();
        f.Estate.AdmitFileSigner();
        RecordEnvelope product = f.Estate.Load().ById[f.Product];
        JsonObject fake = PassingReceipt(f, product, Repository(f));

        WriteOutcome supplied = f.Service.NewRecord(new("operation", f.Estate.OperatorId,
            JsonSerializer.SerializeToElement(fake), OperatorRequestTests.Subject(product)));

        Assert.False(supplied.Ok);
        Assert.Equal("change.history-scan", supplied.Problem?.Code);
        Assert.Empty(f.Estate.Load().OfType("operation"));
    }

    [Fact]
    public void AHistoryScanCannotProduceAnUnsignedReceipt()
    {
        using var f = new ChangesFlowTests.Fixture();
        f.Adapter.HistorySnapshot = new(Refs, new("fixture-scanner", "1.2.3", Refs, "passed", 0), []);

        ChangeResponse result = Scan(f);

        Assert.False(result.Ok);
        Assert.Equal("change.history-scan", result.Problem?.Code);
        Assert.All(ScanGaps, gap => Assert.Contains(gap, result.Message, StringComparison.Ordinal));
        Assert.Empty(f.Estate.Load().OfType("operation"));
    }

    [Fact]
    public void RegistrationReadsPublicVisibilityAndTheFirstPushStillRequiresAHistoryScan()
    {
        using var f = new ChangesFlowTests.Fixture();
        List<string[]> reads = [];
        RepositoryPublicationPolicyTests.RegisterGitHubHost(f.Service.Providers, "Example/already-public", "PUBLIC", reads);
        JsonElement body = JsonSerializer.SerializeToElement(new
        {
            kind = "repository", name = "Already public", role = "Public source",
            location = new { github = "Example/already-public" }, visibility = "public",
        });

        WriteOutcome registration = f.Service.NewRecord(new("resource", f.Estate.OperatorId, body));

        Assert.True(registration.Ok, registration.Problem?.Message);
        Assert.Single(reads);
        Assert.Equal("public", EstateModel.BodyString(f.Estate.Load().ById[registration.Written!.Id], "visibility"));
        Assert.Empty(f.Adapter.HistoryObservations);
        Assert.Empty(f.Estate.Load().OfType("operation"));

        JsonObject entry = f.Entry("public-source");
        entry["repository"] = registration.Written.Id;
        string product = f.Declare(f.Product, entry);
        RepositoryClones.Register(f.Estate.Estate.Id, registration.Written.Id, f.Estate.Root);
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;

        ChangeResponse push = f.Service.ExerciseCheckedPush(f.Push with { Product = product, Repository = "public-source" });

        Assert.False(push.Ok);
        Assert.Equal("change.public-unscanned", push.Problem?.Code);
        Assert.Contains("vericairn changes scan --history --repository public-source", push.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("stale")]
    [InlineData("matching")]
    public void TheFirstPublicCheckedPushRequiresTheAdvertisedHistoryReceipt(string evidence)
    {
        using var f = new ChangesFlowTests.Fixture(visibility: "public");
        f.Estate.AdmitFileSigner();
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        Assert.Empty(f.Estate.Load().OfType("operation"));
        RecordWritten? receipt = evidence == "missing" ? null : PassingScan(f);
        if (evidence == "stale") f.Adapter.ObservedHistory = MovedRefs;

        ChangeResponse push = f.Service.ExerciseCheckedPush(f.Push);

        if (evidence != "matching")
        {
            Assert.Equal("change.public-unscanned", push.Problem?.Code);
            Assert.Contains("vericairn changes scan --history --repository", push.Message, StringComparison.Ordinal);
            Assert.Equal(0, f.Adapter.Pushes);
            return;
        }

        Assert.True(push.Ok, push.Message);
        Assert.Equal(1, f.Adapter.Pushes);
        Assert.Equal("https://example.invalid/" + Destination, Assert.Single(f.Adapter.HistoryObservations));
        EstateModel model = f.Estate.Load();
        RecordEnvelope dispatched = model.ById[model.ById[push.Operation!.Id].Supersedes!];
        Assert.Equal("dispatched", EstateModel.BodyString(dispatched, "status"));
        JsonElement pin = Assert.Single(dispatched.Body.GetProperty("evidence").EnumerateArray(),
            item => item.GetProperty("summary").GetString() == FirstPushReceiptSummary);
        Assert.Equal(receipt!.Id, pin.GetProperty("location").GetString());
        Assert.Equal(receipt.Hash, pin.GetProperty("hash").GetString());
    }

    [Fact]
    public void TheFirstPublicCheckedPushRequiresWorkflowPolicyBeforeTheHistoryReceipt()
    {
        using var f = new ChangesFlowTests.Fixture(visibility: "public");
        f.Estate.AdmitFileSigner();
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        PassingScan(f);
        f.Adapter.ObservedHistory = MovedRefs;
        f.Adapter.WorkflowCheck = () => "The workflow declares write-all permissions.";

        ChangeResponse policyRefusal = f.Service.ExerciseCheckedPush(f.Push);

        Assert.Equal("change.workflow-policy", policyRefusal.Problem?.Code);
        Assert.Empty(f.Adapter.HistoryObservations);
        Assert.Equal(0, f.Adapter.Pushes);

        f.Adapter.WorkflowCheck = null;
        ChangeResponse historyRefusal = f.Service.ExerciseCheckedPush(f.Push with
        {
            Reconciliation = "The workflow judgment refused before transport. Retry after it passes.",
        });

        Assert.Equal("change.public-unscanned", historyRefusal.Problem?.Code);
        Assert.Single(f.Adapter.HistoryObservations);
        Assert.Equal(0, f.Adapter.Pushes);

        f.Adapter.ObservedHistory = Refs;
        ChangeResponse pushed = f.Service.ExerciseCheckedPush(f.Push with
        {
            Reconciliation = "The history judgment refused before transport. Retry with the matching receipt.",
        });

        Assert.True(pushed.Ok, pushed.Message);
        Assert.Equal(3, f.Adapter.WorkflowChecks.Count);
        Assert.Equal(2, f.Adapter.HistoryObservations.Count);
        Assert.Equal(1, f.Adapter.Pushes);
    }

    [Fact]
    public void ScanGatedPublicationNeedsOnlyAnOutgoingRangeScanAfterTheAdvertisementMoves()
    {
        using var f = new ChangesFlowTests.Fixture();
        f.Estate.AdmitFileSigner();
        RecordEnvelope repository = Repository(f);
        Assert.Equal("change.public-unscanned", Publish(f, repository).Problem?.Code);
        PassingScan(f);
        WriteOutcome revised = Publish(f, repository);
        Assert.True(revised.Ok, revised.Problem?.Message);
        Assert.Single(f.Adapter.HistoryObservations);

        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        f.Adapter.ObservedHistory = MovedRefs;
        int rangeScans = 0;
        f.Scanner.BeforeScan = () => rangeScans++;
        f.Reopen();

        ChangeResponse push = f.Service.ExerciseCheckedPush(f.Push);

        Assert.True(push.Ok, push.Message);
        Assert.Equal(1, f.Adapter.Pushes);
        Assert.Equal(1, rangeScans);
        Assert.Single(f.Adapter.HistoryObservations);
    }

    [Fact]
    public void ARecordedFirstPublicCheckedPushAllowsLaterRangeScansAfterTheAdvertisementMoves()
    {
        using var f = new ChangesFlowTests.Fixture(visibility: "public");
        f.Estate.AdmitFileSigner();
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        PassingScan(f);
        int rangeScans = 0;
        f.Scanner.BeforeScan = () => rangeScans++;
        ChangeResponse first = f.Service.ExerciseCheckedPush(f.Push);
        Assert.True(first.Ok, first.Message);
        Assert.NotNull(first.Observation);
        f.Adapter.ObservedHistory = MovedRefs;
        f.Reopen();

        ChangeResponse later = f.Service.ExerciseCheckedPush(f.Push with { Head = ChangesFlowTests.Merged });

        Assert.True(later.Ok, later.Message);
        Assert.Equal(2, f.Adapter.Pushes);
        Assert.Equal(2, rangeScans);
        Assert.Single(f.Adapter.HistoryObservations);
    }

    [Fact]
    public void APreUpgradeCheckedOutcomeDoesNotEstablishTheFirstPublicCheckedPush()
    {
        using var f = new ChangesFlowTests.Fixture();
        var signer = f.Estate.AdmitFileSigner();
        ChangeResponse prior = f.Service.ExerciseCheckedPush(f.Push);
        Assert.True(prior.Ok, prior.Message);
        Assert.NotNull(prior.Observation);
        Assert.DoesNotContain(f.Estate.Load().ById[prior.Operation!.Id].Body.GetProperty("evidence").EnumerateArray(),
            item => item.GetProperty("summary").GetString() == FirstPushReceiptSummary);
        RecordEnvelope privateRepository = Repository(f);
        JsonObject previousRuntimeRevision = JsonNode.Parse(privateRepository.Body.GetRawText())!.AsObject();
        previousRuntimeRevision["visibility"] = "public";
        RecordEnvelope publicRepository = f.Estate.Add("resource", f.Estate.OperatorId, previousRuntimeRevision.ToJsonString(),
            supersedes: privateRepository.Id, signer: signer);
        Assert.True(publicRepository.AtTime <= f.Estate.Load().ById[prior.Operation.Id].AtTime);
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        f.Reopen();

        ChangeResponse current = f.Service.ExerciseCheckedPush(f.Push with { Head = ChangesFlowTests.Merged });

        Assert.Equal("change.public-unscanned", current.Problem?.Code);
        Assert.Equal(1, f.Adapter.Pushes);
    }

    [Fact]
    public void TheOperatorClosesPublicationOnlyAfterThePublicRecordAndAHostObservation()
    {
        using var f = new ChangesFlowTests.Fixture();
        f.Estate.AdmitFileSigner();
        RecordEnvelope repository = Repository(f);
        JsonObject body = RequestData.Body(f.Estate);
        body["askedBy"] = f.Estate.OperatorId;
        body["kind"] = "publication";
        body["destination"] = Destination;
        body["action"] = "Scan the advertised history, record public visibility, and then publish the repository.";
        WriteOutcome written = f.Service.OperatorRequestWrite(new(f.Estate.OperatorId, JsonSerializer.SerializeToElement(body),
            OperatorRequestTests.Subject(repository)));
        Assert.True(written.Ok, written.Problem?.Message);
        RecordEnvelope request = f.Estate.Load().ById[written.Written!.Id];
        Assert.Equal(repository.Reference, request.Subject);
        var close = new OperatorRequestCloseRequest(f.Estate.OperatorId, request.ComputedHash);

        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        Assert.Equal("change.visibility-mismatch", f.Service.OperatorRequestDone(request.Id, close).Problem?.Code);
        Assert.Empty(f.Provider.VisibilityReads);
        Assert.Equal("change.public-unscanned", Publish(f, repository).Problem?.Code);

        f.Provider.Memory.HostVisibility = RepositoryVisibility.Private;
        f.Adapter.HistorySnapshot = new(Refs, new("fixture-scanner", "1.2.3", Refs, "passed", 0), []);
        f.Adapter.ObservedHistory = Refs;
        ChangeResponse scanned = Scan(f);
        Assert.True(scanned.Ok, scanned.Message);
        WriteOutcome revised = Publish(f, repository);
        Assert.True(revised.Ok, revised.Problem?.Message);
        Assert.Equal("change.visibility-mismatch", f.Service.OperatorRequestDone(request.Id, close).Problem?.Code);
        f.Provider.VisibilityReadFails = true;
        Assert.Equal("change.visibility-mismatch", f.Service.OperatorRequestDone(request.Id, close).Problem?.Code);
        Assert.Equal(1, f.Service.OperatorRequests().Json.GetProperty("waiting").GetInt32());
        Assert.Empty(f.Estate.Load().OfType("operator-request-close"));

        f.Provider.VisibilityReadFails = false;
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        JsonObject observation = RequestData.Observation(f.Estate);
        observation["asOf"] = request.At;
        observation["facts"]!["destination"] = Destination;
        WriteOutcome alternate = f.Service.NewRecord(new("observation", f.Estate.OperatorId,
            JsonSerializer.SerializeToElement(observation), OperatorRequestTests.Subject(request)));
        Assert.False(alternate.Ok);
        Assert.Contains(alternate.Problem!.Findings, item => item.Code == "operator-request.repository-publication");

        WriteOutcome closed = f.Service.OperatorRequestDone(request.Id, close);

        Assert.True(closed.Ok, closed.Problem?.Message);
        EstateModel model = f.Estate.Load();
        RecordEnvelope receipt = Assert.Single(model.OfType("operator-request-close"));
        RecordEnvelope publicRepository = model.ById[revised.Written!.Id];
        Assert.Equal(request.Reference, receipt.Subject);
        Assert.True(SignatureChecks.IsAuthentic(model, receipt));
        JsonElement proof = receipt.Body.GetProperty(RepositoryPublication.ProofField);
        Assert.Equal(publicRepository.Id, proof.GetProperty("repository").GetString());
        Assert.Equal(publicRepository.ComputedHash, proof.GetProperty("repositoryHash").GetString());
        Assert.Equal(0, f.Service.OperatorRequests().Json.GetProperty("waiting").GetInt32());
        Assert.Equal([Destination, Destination, Destination, Destination], f.Provider.VisibilityReads);

        ChangeResponse push = f.Service.ExerciseCheckedPush(f.Push);

        Assert.True(push.Ok, push.Message);
        Assert.Equal(1, f.Adapter.Pushes);
        Assert.Equal(Destination, f.Provider.VisibilityReads[^1]);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(RepositoryVisibility.Public, false, "change.visibility-mismatch")]
    [InlineData(RepositoryVisibility.Unavailable, false, "change.visibility-unavailable")]
    [InlineData(RepositoryVisibility.Private, true, "change.visibility-unavailable")]
    public void ACheckedPushOfCleanContentStopsWhenHostVisibilityDisagreesOrCannotBeRead(
        RepositoryVisibility host, bool readFails, string refusal)
    {
        using var f = new ChangesFlowTests.Fixture();
        f.Provider.Memory.HostVisibility = host;
        f.Provider.VisibilityReadFails = readFails;

        ChangeResponse response = f.Service.ExerciseCheckedPush(f.Push);

        Assert.False(response.Ok);
        Assert.Equal(refusal, response.Problem?.Code);
        Assert.Equal(Destination, Assert.Single(f.Provider.VisibilityReads));
        Assert.Equal("known-failure", response.Status);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Theory]
    [InlineData("public", RepositoryVisibility.Public, false)]
    [InlineData("public", RepositoryVisibility.Private, false)]
    [InlineData("private", RepositoryVisibility.Private, true)]
    public void ThePublicDisclosureHoldAppliesWhileTheHostChangesVisibility(
        string recordedVisibility, RepositoryVisibility host, bool pushes)
    {
        using var f = new ChangesFlowTests.Fixture(visibility: recordedVisibility);
        AddHold(f);
        f.Provider.Memory.HostVisibility = host;
        f.Adapter.Text = "Implements " + HeldKey + ".";

        ChangeResponse response = f.Service.ExerciseCheckedPush(f.Push);

        Assert.Equal(pushes, response.Ok);
        Assert.Equal(pushes ? 1 : 0, f.Adapter.Pushes);
        Assert.Equal(Destination, Assert.Single(f.Provider.VisibilityReads));
        if (!pushes) Assert.Contains("disclose held work order", response.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(RepositoryVisibility.Public, true, "change.visibility-mismatch")]
    [InlineData(RepositoryVisibility.Unavailable, true, null)]
    [InlineData(RepositoryVisibility.Private, false, null)]
    [InlineData(RepositoryVisibility.Internal, false, null)]
    public void VisibilityAssessmentProvidesTheHoldAndMismatchForOtherCheckedSurfaces(
        RepositoryVisibility host, bool appliesHold, string? mismatch)
    {
        var provider = new MemoryPullRequestProvider { HostVisibility = host };

        ChangeVisibility visibility = ChangeVisibility.Observe(provider, Destination, recordedPublic: false,
            TestContext.Current.CancellationToken);

        Assert.Equal(appliesHold, visibility.ApplyPublicHold);
        Assert.Equal(mismatch, visibility.Mismatch?.Code);
    }

    private static void AddHold(ChangesFlowTests.Fixture f) => f.Estate.Add("work-order", f.Estate.OperatorId, $$"""
        {"key":"{{HeldKey}}","kind":"ordinary","title":"Widget cache","intent":"Review a private widget cache change.",
         "scope":["Widget cache release"],"exitQuestion":"Is the release ready?","inputs":[],"deliverables":["The change"],"disclosure":"held"}
        """);

    private static RecordEnvelope Repository(ChangesFlowTests.Fixture f) => Assert.Single(f.Estate.Load().Current("resource"));

    private static ChangeResponse Scan(ChangesFlowTests.Fixture f) => f.Service.ChangesScan(new(f.Product, f.Estate.OperatorId));

    private static RecordWritten PassingScan(ChangesFlowTests.Fixture f)
    {
        f.Adapter.HistorySnapshot = new(Refs, new("fixture-scanner", "1.2.3", Refs, "passed", 0), []);
        f.Adapter.ObservedHistory = Refs;
        ChangeResponse result = Scan(f);
        Assert.True(result.Ok, result.Message);
        return Assert.IsType<RecordWritten>(result.Operation);
    }

    private static WriteOutcome Publish(ChangesFlowTests.Fixture f, RecordEnvelope repository)
    {
        JsonObject revised = JsonNode.Parse(repository.Body.GetRawText())!.AsObject();
        revised["visibility"] = "public";
        return f.Service.NewRecord(new("resource", f.Estate.OperatorId, JsonSerializer.SerializeToElement(revised), Supersedes: repository.Id));
    }

    private static JsonObject PassingReceipt(ChangesFlowTests.Fixture f, RecordEnvelope product, RecordEnvelope repository)
    {
        ProductChangeDeclaration entry = Assert.Single(ProductChanges.Read(product.Body)!);
        return new()
        {
            ["provider"] = entry.Provider, ["action"] = "change-scan",
            ["identity"] = "change-scan:" + repository.Id + ":" + Ulid.NewUlid().Value,
            ["intent"] = "Scan advertised repository history.", ["status"] = "observed-success",
            ["target"] = new JsonObject
            {
                ["product"] = product.Id, ["productHash"] = product.ComputedHash,
                ["repository"] = repository.Id, ["repositoryHash"] = repository.ComputedHash,
                ["declaration"] = entry.Key, ["declarationHash"] = entry.Hash,
                ["target"] = entry.Target, ["destination"] = Destination,
            },
            ["requiredChecks"] = JsonSerializer.SerializeToNode(entry.RequiredChecks), ["evidence"] = new JsonArray(),
            ["scan"] = new JsonObject
            {
                ["tool"] = "fixture-scanner", ["version"] = "1.2.3", ["refsDigest"] = Refs,
                ["verdict"] = "passed", ["findingCount"] = 0,
            },
            ["observed"] = new JsonObject
            {
                ["summary"] = "The scan passed.", ["at"] = RecordParser.FormatTimestamp(f.Estate.Clock),
            },
        };
    }
}
