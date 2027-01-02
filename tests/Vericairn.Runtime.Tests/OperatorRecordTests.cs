// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class OperatorRecordTests
{
    private static readonly string Head = new('a', 40);
    private static readonly string Merged = new('b', 40);
    private static readonly string Basis = new('c', 40);
    private static readonly string Next = new('d', 40);
    private static readonly string[] Required = ["tests (linux)", "tests (macos)", "tests (windows)"];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheOperatorsPinnedAcceptanceTraversesRecordedOperationsAndIdenticalInputNeverRepeatsIt(bool release)
    {
        using var f = new Fixture(release: release);
        OperatorRecordResponse result = f.Run();
        Assert.True(result.Ok, result.Message + " " + result.NextStep);
        Assert.Equal("completed", result.Status);
        RecordEnvelope record = Assert.Single(f.Service.Session.Load().OfType("acceptance"));
        Assert.Equal(f.Subject.Reference, record.Subject);
        Assert.Equal(f.Estate.OperatorId, record.By);
        Assert.Equal(f.Device, Assert.Single(record.Signatures).Device);
        Assert.Equal(record.ComputedHash, result.Record!.Hash);
        Assert.Equal(Head, result.Head);
        Assert.Equal(record.ExpectedPath, f.Local.CommittedPath);
        Assert.Equal(["branch", "commit", "scan", "push", "open", "pull", "pull", "merge", "target"], f.Events);
        Assert.All(f.Service.Session.Load().OfType("operation"), o => Assert.Equal(f.Estate.OperatorId, o.By));
        Assert.Equal(0, f.Service.Validate().Errors);
        f.Reopen();
        OperatorRecordResponse repeated = f.Run();
        Assert.True(repeated.Ok, repeated.Message);
        Assert.Equal(result.Record, repeated.Record);
        Assert.Equal(1, f.Local.Commits);
        Assert.Equal(1, f.Remote.Pushes);
        Assert.Equal(2, f.Remote.Memory.Effects);
    }

    [Theory]
    [InlineData("original operator")]
    [InlineData("other operator")]
    [InlineData("reconciled push")]
    public void OneReviewedOperatorActionResumesItsPushOpeningAndMergeAfterReopen(string scenario)
    {
        using var f = new Fixture();
        if (scenario == "other operator")
        {
            f.Actor = f.Estate.Add("principal", f.Estate.OperatorId,
                """{"kind":"human","name":"Fixture Additional Operator","roles":["operator"]}""").Id;
            WriteOutcome device = f.Service.DeviceCreate(new(f.Actor, "Additional operator device", "file"));
            Assert.True(device.Ok, device.Problem?.Message);
            WriteOutcome admission = f.Service.DeviceAdmit(new(device.Written!.Id, f.Estate.OperatorId, "Admit the additional operator's device."));
            Assert.True(admission.Ok, admission.Problem?.Message);
            f.Reopen();
        }
        (OperatorRecordResponse stopped, RecordEnvelope request) = HoldOperatorPush(f);
        Assert.Contains(f.Service.AttentionGet(f.Estate.OperatorId).Items, item => item.SubjectId == request.Id);
        Assert.Contains("opening", request.Body.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("merge", request.Body.GetRawText(), StringComparison.OrdinalIgnoreCase);

        OperatorRecordResponse unreviewed = f.Run();
        Assert.False(unreviewed.Ok);
        Assert.Equal(stopped.Change!.Operation, unreviewed.Change!.Operation);
        Assert.Equal(0, f.Remote.Pushes);
        Assert.Equal(0, f.Remote.Memory.Effects);

        ApproveOperatorAction(f, request, verifyRendering: true);
        f.Reopen();
        ChangeResponse independent = f.Service.ChangesObserve(new(stopped.Change.Operation!.Id, f.Estate.OperatorId) { Resume = true });
        Assert.False(independent.Ok);
        Assert.Equal(0, f.Remote.Pushes);

        string? reconciliation = null;
        if (scenario == "reconciled push")
        {
            f.Fail = "push";
            OperatorRecordResponse refused = f.Run();
            Assert.Equal("known-failure", refused.Change?.Status);
            Assert.Equal(0, f.Remote.Pushes);
            Assert.Equal(0, f.Remote.Memory.Effects);
            f.Events.Remove("push");
            f.Fail = null;
            reconciliation = "The provider refused the earlier push before changing the branch.";
        }
        OperatorRecordResponse resumed = f.Run(reconciliation);

        Assert.True(resumed.Ok, resumed.Message + " " + resumed.NextStep);
        Assert.Equal("completed", resumed.Status);
        Assert.Equal((stopped.Identity, stopped.Record, stopped.Branch, stopped.Head),
            (resumed.Identity, resumed.Record, resumed.Branch, resumed.Head));
        Assert.Equal(["push", "open", "merge"], f.Events.Where(step => step is "push" or "open" or "merge"));
        Assert.Equal(1, f.Local.Commits);
        Assert.Equal(1, f.Remote.Pushes);
        Assert.Equal(2, f.Remote.Memory.Effects);
        Assert.Single(f.Service.Session.Load().OfType("operator-request"));
        Assert.Single(f.Service.Session.Load().OfType("operator-request-close"));
        Assert.DoesNotContain(f.Service.AttentionGet(f.Estate.OperatorId).Items, item => item.SubjectId == request.Id);
        Assert.Equal(0, f.Service.Validate().Errors);

        f.Reopen();
        OperatorRecordResponse repeated = f.Run();
        Assert.True(repeated.Ok, repeated.Message);
        Assert.Equal(resumed.Record, repeated.Record);
        Assert.Equal((1, 1, 2), (f.Local.Commits, f.Remote.Pushes, f.Remote.Memory.Effects));
    }

    [Theory]
    [InlineData("head")]
    [InlineData("opening")]
    [InlineData("unobserved target")]
    public void ReviewedOperatorActionStopsBeforeMergingAChangedPullRequest(string change)
    {
        using var f = new Fixture();
        (OperatorRecordResponse held, RecordEnvelope request) = HoldOperatorPush(f);
        ApproveOperatorAction(f, request);
        f.Reopen();
        int reads = 0;
        f.Remote.Read = pull => ++reads == 1 ? pull : change switch
        {
            "head" => pull with { Head = Next },
            "opening" => pull with { Body = "A different pull request message." },
            _ => pull with { TargetHead = null },
        };

        OperatorRecordResponse stopped = f.Run();

        Assert.False(stopped.Ok);
        Assert.Equal(held.Head, stopped.Head);
        Assert.Equal(held.Record, stopped.Record);
        Assert.True(reads >= 2);
        if (change == "unobserved target") Assert.Equal("operation.range-review", stopped.Change?.Problem?.Code);
        Assert.Equal(["push", "open"], f.Events.Where(step => step is "push" or "open" or "merge"));
        Assert.Equal(1, f.Remote.Pushes);
        Assert.Equal(1, f.Remote.Memory.Effects);
        Assert.Single(f.Service.Session.Load().OfType("operator-request-close"));
    }

    [Theory]
    [InlineData("local head")]
    [InlineData("action body")]
    public void AnOperatorReviewCannotAuthorizeChangedLocalActionInput(string change)
    {
        using var f = new Fixture();
        (OperatorRecordResponse held, RecordEnvelope request) = HoldOperatorPush(f);
        ApproveOperatorAction(f, request);
        f.Reopen();
        if (change == "local head") f.Local.Switch(held.Branch!, Next);
        OperatorRecordRequest changed = change == "action body" ? f.Request with
        {
            Body = JsonSerializer.SerializeToElement(new { statement = "I changed the acceptance.", basis = Array.Empty<string>(), self = true }),
        } : f.Request;

        OperatorRecordResponse stopped = f.Service.OperatorRecord(changed, TestContext.Current.CancellationToken);

        Assert.False(stopped.Ok);
        Assert.Equal(0, f.Remote.Pushes);
        Assert.Equal(0, f.Remote.Memory.Effects);
        Assert.Equal(held.Record!.Id, Assert.Single(f.Service.Session.Load().OfType("acceptance")).Id);
        Assert.Equal(held.Record.Id, f.Service.OperatorUnfinished().Action!.Record!.Id);

        f.Local.Switch(held.Branch!, held.Head!);
        OperatorRecordResponse resumed = f.Run();
        Assert.True(resumed.Ok, resumed.Message + " " + resumed.NextStep);
        Assert.Equal(held.Record, resumed.Record);
        Assert.Equal((1, 1, 2), (f.Local.Commits, f.Remote.Pushes, f.Remote.Memory.Effects));
        Assert.Single(f.Service.Session.Load().OfType("operator-request-close"));
    }

    [Fact]
    public void NewExposureAtOpeningNeedsItsOwnReviewBeforeTheSameActionContinues()
    {
        using var f = new Fixture();
        (OperatorRecordResponse held, RecordEnvelope request) = HoldOperatorPush(f);
        ApproveOperatorAction(f, request);
        f.OnStep = step =>
        {
            if (step != "push") return;
            f.OnStep = null;
            AddOperatorExposure(f, "A newly observed source for the acceptance");
        };

        OperatorRecordResponse stopped = f.Run();

        Assert.False(stopped.Ok);
        Assert.Equal("operation.exposure", stopped.Change?.Problem?.Code);
        Assert.Equal(held.Head, stopped.Head);
        Assert.Equal(["push"], f.Events.Where(step => step is "push" or "open" or "merge"));
        RecordEnvelope next = Assert.Single(f.Service.Session.Load().OfType("operator-request"),
            candidate => candidate.Id != request.Id);
        Assert.Equal(stopped.Change!.Operation!.Id, next.Subject!.Id);
        ApproveOperatorAction(f, next);
        f.Reopen();

        OperatorRecordResponse resumed = f.Run();

        Assert.True(resumed.Ok, resumed.Message + " " + resumed.NextStep);
        Assert.Equal(held.Record, resumed.Record);
        Assert.Equal(["push", "open", "merge"], f.Events.Where(step => step is "push" or "open" or "merge"));
        Assert.Equal(2, f.Service.Session.Load().OfType("operator-request-close").Count());
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    private static (OperatorRecordResponse Response, RecordEnvelope Request) HoldOperatorPush(Fixture f)
    {
        // Discover the outside provenance of the exact committed acceptance during preparation, before any dispatch.
        f.OnStep = step =>
        {
            if (step != "scan") return;
            f.OnStep = null;
            AddOperatorExposure(f, "Fixture acceptance provenance");
        };
        OperatorRecordResponse stopped = f.Run();
        Assert.False(stopped.Ok);
        Assert.True(stopped.Change?.Problem?.Code == "operation.exposure", stopped.Message + " " + stopped.NextStep);
        RecordWritten operation = Assert.IsType<RecordWritten>(stopped.Change!.Operation);
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope request = Assert.Single(model.OfType("operator-request"));
        Assert.Equal(model.ById[operation.Id].Reference, request.Subject);
        Assert.Equal(Head, stopped.Head);
        Assert.Equal(0, f.Remote.Pushes);
        Assert.Equal(0, f.Remote.Memory.Effects);
        return (stopped, request);
    }

    private static void AddOperatorExposure(Fixture f, string source)
    {
        RecordEnvelope record = Assert.Single(f.Service.Session.Load().OfType("acceptance"));
        string home = f.Service.Session.Home;
        string estate = f.Service.Session.Manifest.Estate;
        ExposureWriteReceipts.Receipt receipt = Assert.IsType<ExposureWriteReceipts.Receipt>(ExposureWriteReceipts.Read(home, estate, record));
        var evidence = new ExposureOrigins.Evidence(source, Holds: true, Reads: true, Unknown: false);
        string path = ExposureReceiptFiles.PathFor(home, estate, record)!;
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(receipt with { Evidence = [.. receipt.Evidence, evidence] }, ProtocolJson.Options));
    }

    private static void ApproveOperatorAction(Fixture f, RecordEnvelope request, bool verifyRendering = false)
    {
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        f.Service.RenderedCutReview = (device, rendering) =>
        {
            if (!verifyRendering) return device == signer.Device;
            using JsonDocument cut = JsonDocument.Parse(rendering);
            JsonElement.ArrayEnumerator records = cut.RootElement.GetProperty("records").EnumerateArray();
            Assert.Contains(records, record => record.GetProperty("type").ValueEquals("acceptance")
                && record.GetProperty("body").GetProperty("statement").ValueEquals("I accept the pinned evidence."));
            Assert.Contains(records, record => record.GetProperty("type").ValueEquals("operation")
                && record.GetProperty("body").GetProperty("target").GetProperty("head").ValueEquals(Head)
                && record.GetProperty("body").GetProperty("intent").GetString()!.Contains("Record operator acceptance", StringComparison.Ordinal));
            return device == signer.Device;
        };
        WriteOutcome closed = f.Service.OperatorRequestDone(request.Id, new(f.Estate.OperatorId, Expected: request.ComputedHash));
        Assert.True(closed.Ok, closed.Problem?.Message);
        RecordEnvelope approval = f.Service.Session.Load().ById[closed.Written!.Id];
        Assert.Equal(request.Reference, approval.Subject);
        Assert.NotNull(EstateModel.BodyString(approval, "renderedHash"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AVerifiedOperatorCommitDoesNotCoverAnUnobservedOrUnverifiedParent(bool queued, bool missingTarget)
    {
        using var f = new Fixture();
        f.Remote.Memory.QueueRequired = queued;
        f.Remote.Read = pull => pull with { TargetHead = missingTarget ? null : Next };

        OperatorRecordResponse result = f.Run();

        Assert.False(result.Ok);
        Assert.Equal("operation.range-review", result.Change!.Problem!.Code);
        Assert.Equal(["open"], f.Events.Where(e => e is "open" or "merge" or "enqueue"));
        Assert.Equal(1, f.Remote.Memory.Effects);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AVerifiedOperatorCommitDoesNotCoverItsUnreviewedAncestor(bool queued)
    {
        using var f = new Fixture();
        f.Service.Providers.Register(new RewoundHistory());
        f.Remote.Memory.QueueRequired = queued;
        f.Remote.Read = pull => pull with { TargetHead = Next };

        OperatorRecordResponse result = f.Run();

        Assert.False(result.Ok);
        Assert.Equal("operation.range-review", result.Change!.Problem!.Code);
        Assert.DoesNotContain(f.Events, e => e is "merge" or "enqueue");
        Assert.Equal(1, f.Remote.Memory.Effects);
    }

    [Theory]
    [InlineData("change-push", 0)]
    [InlineData("change-open", 1)]
    public void AVerifiedOperatorCommitDoesNotCoverAnExtraCommitInThePushedRange(string action, int pushes)
    {
        using var f = new Fixture();
        // The target is Next. The push carries the verified commit (Head) and its uncovered parent (Basis).
        f.Remote.PushTargetHead = Next;
        string? reconciliation = null;
        if (action == "change-open")
        {
            // Preserve a scanned push recorded before commit history was available, then retry only the opening.
            f.Fail = "open";
            OperatorRecordResponse first = f.Run();
            Assert.Equal("known-failure", first.Change!.Status);
            Assert.Equal(1, f.Remote.Pushes);
            Assert.Contains("open", f.Events);
            f.Fail = null;
            f.Events.Clear();
            f.Reopen();
            reconciliation = "The earlier opening did not reach the provider. Commit history is now available.";
        }
        f.Service.Providers.Register(new RewoundHistory());

        OperatorRecordResponse result = f.Run(reconciliation);

        Assert.Equal(pushes, f.Remote.Pushes);
        Assert.Equal(0, f.Remote.Memory.Effects);
        Assert.DoesNotContain("open", f.Events);
        Assert.False(result.Ok);
        Assert.Equal("operation.exposure", result.Change?.Problem?.Code);
        RecordEnvelope stopped = f.Service.Session.Load().ById[result.Change!.Operation!.Id];
        Assert.Equal(action, EstateModel.BodyString(stopped, "action"));
        Assert.Contains(stopped.Body.GetProperty("exposure").GetProperty("facts").EnumerateArray(),
            fact => fact.GetProperty("kind").ValueEquals("reads")
                && fact.GetProperty("source").GetString()!.EndsWith(Basis, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OperatorRecordSelectsTheEntryWhoseCloneIsTheEstate(bool explicitProduct)
    {
        using var fixture = new Fixture(multipleRepositories: true);
        OperatorRecordRequest request = explicitProduct ? fixture.Request with { Product = fixture.Product } : fixture.Request;

        OperatorRecordResponse result = fixture.Service.OperatorRecord(request, TestContext.Current.CancellationToken);

        Assert.True(result.Ok, result.Message);
        RecordEnvelope[] operations = fixture.Service.Session.Load().OfType("operation").ToArray();
        Assert.NotEmpty(operations);
        Assert.All(operations, operation =>
        {
            JsonElement target = operation.Body.GetProperty("target");
            Assert.Equal("estate", target.GetProperty("declaration").GetString());
            Assert.Equal(fixture.Repository, target.GetProperty("repository").GetString());
        });
    }

    [Fact]
    public void EditedPullRequestTextCannotUseTheOperatorCommitProof()
    {
        using var f = new Fixture();
        f.Remote.Read = pull => pull with { Body = "This text did not come from the operator action." };

        OperatorRecordResponse result = f.Run();

        Assert.False(result.Ok);
        Assert.Equal("operation.range-review", result.Change!.Problem!.Code);
        Assert.DoesNotContain("merge", f.Events);
        Assert.Equal(1, f.Remote.Memory.Effects);
    }

    [Fact]
    public void AnEstateReportingAnErrorRefusesTheActionNamingTheFindingBeforeAnyEffect()
    {
        using var f = new Fixture();
        // An invalid record in the estate: from 0.9.4 (FIX-159) the shared acting refusal names it before anything is signed or pushed.
        f.Estate.Add("work-order", f.Estate.OperatorId, "{}");
        int before = f.Service.Session.Load().Records.Count;

        OperatorRecordResponse result = f.Service.OperatorRecord(f.Request, TestContext.Current.CancellationToken);

        Assert.False(result.Ok);
        Assert.Contains("Refused before recording and merging the operator's record: the estate reports", result.Message, StringComparison.Ordinal);
        Assert.Equal(before, f.Service.Session.Load().Records.Count);
        Assert.Empty(f.Events);
        Assert.Null(result.Record);
    }

    [Theory]
    [InlineData("dirty")]
    [InlineData("checks")]
    [InlineData("device")]
    [InlineData("principal")]
    [InlineData("body")]
    [InlineData("clone")]
    [InlineData("wait")]
    public void PreflightRefusalsWriteNothingAndReachNoRepositoryEffect(string refusal)
    {
        using var f = new Fixture(required: refusal == "checks" ? [] : null, device: refusal != "device");
        OperatorRecordRequest request = f.Request;
        if (refusal == "dirty") f.Local.Dirty = true;
        if (refusal == "principal") request = request with { By = f.Estate.BuilderId };
        if (refusal == "body") request = request with { Body = JsonSerializer.SerializeToElement(new { statement = (string?)null, basis = Array.Empty<string>(), self = true }) };
        if (refusal == "clone") RepositoryClones.Register(f.Estate.Estate.Id, f.Repository, Path.Combine(f.Estate.Root, "different-clone"));
        if (refusal == "wait") request = request with { WaitSeconds = -1 };
        int before = f.Service.Session.Load().Records.Count;
        OperatorRecordResponse result = f.Service.OperatorRecord(request, TestContext.Current.CancellationToken);
        Assert.False(result.Ok);
        Assert.Equal(before, f.Service.Session.Load().Records.Count);
        Assert.Empty(f.Events);
        Assert.Null(result.Record);
    }

    [Theory]
    [InlineData("branch")]
    [InlineData("commit")]
    [InlineData("scan")]
    [InlineData("push")]
    [InlineData("open")]
    [InlineData("pull")]
    [InlineData("merge")]
    [InlineData("target")]
    public void EachFailedStepStopsAndResumesWithoutRepeatingEarlierEffects(string step)
    {
        using var f = new Fixture();
        f.Fail = step;
        OperatorRecordResponse first = f.Run();
        Assert.False(first.Ok);
        Assert.NotNull(first.Branch);
        Assert.Contains("vericairn", first.NextStep, StringComparison.Ordinal);
        int effects = f.Remote.Memory.Effects;
        int pushes = f.Remote.Pushes;
        if (step == "scan") Assert.Equal(0, pushes);
        if (step == "push") Assert.Equal(0, effects);
        if (step == "open") Assert.Equal(0, effects);
        if (step == "pull") Assert.Equal(1, effects);
        if (step == "merge") Assert.Equal(1, effects);
        if (step == "target") Assert.Equal(2, effects);
        f.Fail = null;
        f.Reopen();
        OperatorRecordResponse resumed = f.Run("The failed prerequisite is repaired and no unconfirmed effect is retried.");
        Assert.True(resumed.Ok, resumed.Message + " " + resumed.NextStep);
        Assert.Single(f.Service.Session.Load().OfType("acceptance"));
        Assert.Equal(1, f.Local.Commits);
        Assert.Equal(1, f.Remote.Pushes);
        Assert.Equal(2, f.Remote.Memory.Effects);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    // FIX-204 (decision 01M9JRWET1HRMXKNP3FBAGZBDE): an operator action past its deadline stops its push at the next safe point before
    // dispatch, recording that no effect was requested, and says the action resumes with the same command, which then pushes.
    [Fact]
    public async Task AnOperatorRecordPastItsDeadlineStopsBeforeDispatchAndResumesWithTheSameCommand()
    {
        using var f = new Fixture();
        var clock = new ClientClock();
        f.Service.OperationClock = clock;
        f.OnStep = step =>
        {
            if (step != "scan") return;
            clock.Elapse(ClientOperation.Deadline(nameof(EstateService.OperatorRecord), mayHaveEffect: true) + ClientOperation.StallLimit + TimeSpan.FromMinutes(1));
            Assert.True(SpinWait.SpinUntil(() => ClientOperationActivity.StopRequested, TestTiming.HangTimeout));
        };

        OperatorRecordResponse stopped = await f.Service.OperatorRecordAsync(f.Request, TestContext.Current.CancellationToken)
            .WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);

        Assert.False(stopped.Ok);
        Assert.Equal("stopped", stopped.Status);
        Assert.Equal(EstateService.DeadlineStopCode, stopped.Change?.Problem?.Code);
        Assert.Equal("known-failure", stopped.Change?.Status);
        Assert.StartsWith("The action resumes with the same command: vericairn operator record acceptance --by " + f.Estate.OperatorId, stopped.NextStep, StringComparison.Ordinal);
        Assert.EndsWith(" --reconciliation \"" + EstateService.DeadlineReconciliation + "\"", stopped.NextStep, StringComparison.Ordinal);
        Assert.Equal(0, f.Remote.Pushes);

        f.OnStep = null;
        f.Reopen();
        OperatorRecordResponse resumed = f.Run(EstateService.DeadlineReconciliation);
        Assert.True(resumed.Ok, resumed.Message + " " + resumed.NextStep);
        Assert.Equal(1, f.Remote.Pushes);
        Assert.Single(f.Service.Session.Load().OfType("acceptance"));
    }

    // FIX-154: operator record pushes through the same step as changes push, first and when resumed: the base chosen from the records
    // is passed to the adapter and recorded as the push's basis, a retry finds it again, and the merge takes only that complete push.
    [Fact]
    public void AResumedPushTakesItsBaseFromTheRecordsAndItsMergeTakesOnlyACompletePush()
    {
        using var f = new Fixture();
        f.Fail = "scan";
        OperatorRecordResponse first = f.Run();
        Assert.False(first.Ok);
        RecordEnvelope failed = LatestPush(f);
        Assert.Equal("known-failure", EstateModel.BodyString(failed, "status"));
        // Refused before its dispatch, the push records no basis; its retry records the one it finds.
        Assert.False(failed.Body.GetProperty("target").TryGetProperty("basis", out _));
        f.Fail = null;
        f.Reopen();
        OperatorRecordResponse resumed = f.Run("The scanner is repaired; nothing was pushed.");
        Assert.True(resumed.Ok, resumed.Message + " " + resumed.NextStep);
        RecordEnvelope pushed = LatestPush(f);
        Assert.Equal("observed-success", EstateModel.BodyString(pushed, "status"));
        Assert.Equal(EstateModel.BodyString(failed, "identity"), EstateModel.BodyString(pushed, "identity"));
        Assert.Equal("merge-base", pushed.Body.GetProperty("target").GetProperty("basis").GetString());
        Assert.Equal(2, f.Remote.Recorded.Count);
        Assert.All(f.Remote.Recorded, Assert.Empty);
        Assert.Equal(1, f.Remote.Pushes);
        Assert.Equal(0, f.Service.Validate().Errors);

        static RecordEnvelope LatestPush(Fixture f)
        {
            EstateModel model = f.Service.Session.Load();
            return model.Current("operation").Single(o => EstateModel.BodyString(o, "action") == "change-push");
        }
    }

    [Fact]
    public void ACommitWhoseReceiptWasLostIsVerifiedAfterRestartWithoutSigningOrCommittingAgain()
    {
        using var f = new Fixture();
        f.Local.LoseReceipt = true;
        OperatorRecordResponse first = f.Run();
        Assert.False(first.Ok);
        RecordEnvelope acceptance = Assert.Single(f.Service.Session.Load().OfType("acceptance"));
        string original = File.ReadAllText(Path.Combine(f.Estate.Root, acceptance.ExpectedPath));
        f.Local.LoseReceipt = false;
        f.Reopen();
        OperatorRecordResponse resumed = f.Run();
        Assert.True(resumed.Ok, resumed.Message);
        Assert.Equal(1, f.Local.Commits);
        Assert.Equal(original, File.ReadAllText(Path.Combine(f.Estate.Root, acceptance.ExpectedPath)));
    }

    [Theory]
    [InlineData("push")]
    [InlineData("open")]
    [InlineData("merge")]
    public void UncertainRemoteReceiptsAreObservedUnderTheirOriginalIdentity(string step)
    {
        using var f = new Fixture();
        f.Remote.LoseReceipt = step;
        OperatorRecordResponse first = f.Run();
        Assert.False(first.Ok);
        Assert.Equal("uncertain", first.Change!.Status);
        Assert.Contains("changes observe --operation " + first.Change.Operation!.Id, first.NextStep, StringComparison.Ordinal);
        f.Remote.LoseReceipt = null;
        f.Reopen();
        OperatorRecordResponse resumed = f.Run();
        Assert.True(resumed.Ok, resumed.Message + " " + resumed.NextStep);
        Assert.Single(f.Service.Session.Load().OfType("acceptance"));
        Assert.Equal(1, f.Remote.Pushes);
        Assert.Equal(2, f.Remote.Memory.Effects);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void InAnEstateThatAdoptedAnActAClosingPrecedesIsRefusedWithTheCommandThatWritesItsClosing()
    {
        using var f = new Fixture();
        string op = f.Estate.OperatorId;
        string plan = f.Service.HistoryCheckpoint(new HistoryCheckpointRequest(null, Adopt: true, Check: true)).Checkpoint!.PlanHash!;
        (HistoryCheckpointResponse? adopted, Problem? problem) = f.Service.HistoryCheckpoint(new HistoryCheckpointRequest(op, Adopt: true, ExpectPlan: plan));
        Assert.True(adopted?.Applied == true, JsonSerializer.Serialize(problem, ProtocolJson.Options));
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope device = model.ById[f.Device!];
        RecordEnvelope admission = SignatureChecks.AdmissionOf(model, device)!;
        int records = model.Records.Count;

        // A revocation is written with its closing, which one signed record carried through a checked merge cannot carry.
        var request = new OperatorRecordRequest("admission", op, JsonSerializer.SerializeToElement(new
        { principal = op, status = "revoked", note = "Lost.", revokedAt = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow) }),
            $"device:{device.Id}:{device.ComputedHash}", Supersedes: admission.Id, WaitSeconds: 0);
        OperatorRecordResponse result = f.Service.OperatorRecord(request, TestContext.Current.CancellationToken);
        Assert.False(result.Ok);
        Assert.Equal("refused", result.Status);
        Assert.Contains("cannot carry the closing", result.Message, StringComparison.Ordinal);
        Assert.Contains($"vericairn devices revoke {device.Id} --by <operator id>", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("did not pass validation", result.Message, StringComparison.Ordinal);
        Assert.Equal($"vericairn devices revoke {device.Id} --by {op} --reason \"<why>\"", result.NextStep);
        Assert.Null(result.Record);
        Assert.Empty(f.Events);
        Assert.Equal(records, f.Service.Session.Load().Records.Count);
    }

    /// <summary>
    /// In an estate that has adopted history checkpoints, a revision that takes an operator's role away is written after a checkpoint, in
    /// the same batch, which one signed record carried through a checked merge cannot carry: operator record refuses it, naming records
    /// new, and writes nothing; the command it names writes the checkpoint and then the revision. From 0.9.4 (ID-14) that checkpoint is the
    /// person's role closing.
    /// </summary>
    [Fact]
    public void InAnEstateThatAdoptedARemovalIsRefusedWithTheCommandThatWritesItsCheckpointFirst()
    {
        using var f = new Fixture();
        string op = f.Estate.OperatorId;
        WriteOutcome appointed = f.Service.NewRecord(new NewRecordRequest("principal", op, Person("O", "operator")));
        Assert.True(appointed.Ok, appointed.Problem?.Message);
        string o = appointed.Written!.Id;
        string plan = f.Service.HistoryCheckpoint(new HistoryCheckpointRequest(null, Adopt: true, Check: true)).Checkpoint!.PlanHash!;
        (HistoryCheckpointResponse? adopted, Problem? problem) = f.Service.HistoryCheckpoint(new HistoryCheckpointRequest(op, Adopt: true, ExpectPlan: plan));
        Assert.True(adopted?.Applied == true, JsonSerializer.Serialize(problem, ProtocolJson.Options));
        int records = f.Service.Session.Load().Records.Count;
        int signings = 0;
        f.Service.BeforeSigningRecord = () => signings++;

        var request = new OperatorRecordRequest("principal", op, Person("O", "contributor"), null, Supersedes: o, WaitSeconds: 0);
        OperatorRecordResponse result = f.Service.OperatorRecord(request, TestContext.Current.CancellationToken);
        Assert.False(result.Ok);
        Assert.Equal("refused", result.Status);
        Assert.Equal(0, signings);
        f.Service.BeforeSigningRecord = null;
        Assert.Contains("cannot carry the closing", result.Message, StringComparison.Ordinal);
        Assert.Contains($"vericairn records new principal --by <operator id> --supersedes {o} --body <file>", result.Message, StringComparison.Ordinal);
        Assert.Equal($"vericairn records new principal --by {op} --supersedes {o} --body <file>", result.NextStep);
        Assert.Null(result.Record);
        Assert.Empty(f.Events);
        EstateModel unchanged = f.Service.Session.Load();
        Assert.Equal(records, unchanged.Records.Count);
        Assert.True(unchanged.HasRole(o, Vericairn.Records.Types.Roles.Operator));

        WriteOutcome written = f.Service.NewRecord(new NewRecordRequest("principal", op, Person("O", "contributor"), Supersedes: o));
        Assert.True(written.Ok, written.Problem?.Message);
        Assert.NotNull(written.Checkpoint?.Written);
        // From 0.9.4 (ID-14) the checkpoint before the removal is the person's role closing.
        Assert.Equal("closing", written.Checkpoint!.Trigger);
        EstateModel after = f.Service.Session.Load();
        Assert.Equal(("role", o), Vericairn.Records.History.CheckpointBody.ReadCloses(after.ById[written.Checkpoint.Written!.Id].Body));
        Assert.False(after.HasRole(o, Vericairn.Records.Types.Roles.Operator));
    }

    /// <summary>
    /// In an estate that has not adopted history checkpoints, nothing places what an operator wrote before a removal: operator record
    /// refuses a revision taking the role away when a record the operator wrote would count for nothing with it, though only warnings
    /// say so, naming that record and the step that keeps it, and writes nothing.
    /// </summary>
    [Fact]
    public void WithoutHistoryCheckpointsARemovalThatWouldEndWhatTheOperatorWroteIsRefused()
    {
        using var f = new Fixture();
        string op = f.Estate.OperatorId;
        WriteOutcome appointed = f.Service.NewRecord(new NewRecordRequest("principal", op, Person("O", "operator")));
        Assert.True(appointed.Ok, appointed.Problem?.Message);
        string o = appointed.Written!.Id;
        WriteOutcome device = f.Service.DeviceCreate(new(o, "O's device", "file"));
        Assert.True(device.Ok, device.Problem?.Message);
        WriteOutcome admitted = f.Service.DeviceAdmit(new(device.Written!.Id, op, "Admit O's device."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);
        WriteOutcome preference = f.Service.NewRecord(new NewRecordRequest("prompt-preference", o,
            JsonSerializer.SerializeToElement(new { prompt = "estate:review", scope = "estate", disabled = true })));
        Assert.True(preference.Ok, preference.Problem?.Message);
        Assert.Equal(0, f.Service.Validate().Errors);
        int records = f.Service.Session.Load().Records.Count;
        // The removal is dated at the runtime's clock, in whole seconds: a later second than the preference, which it would otherwise share.
        Thread.Sleep(1100);

        var request = new OperatorRecordRequest("principal", op, Person("O", "contributor"), null, Supersedes: o, WaitSeconds: 0);
        OperatorRecordResponse result = f.Service.OperatorRecord(request, TestContext.Current.CancellationToken);
        Assert.False(result.Ok, result.Message);
        Assert.Equal("refused", result.Status);
        Assert.Contains("has not adopted history checkpoints", result.Message, StringComparison.Ordinal);
        Assert.Contains(preference.Written!.Id, result.Message, StringComparison.Ordinal);
        Assert.Contains(result.Problem!.Findings, x => x.Code == "policy.operator-removed" && x.Location == preference.Written.Path);
        Assert.Contains($"vericairn records new principal --by {op} --supersedes {o} --body <file>", result.NextStep, StringComparison.Ordinal);
        Assert.Null(result.Record);
        Assert.Empty(f.Events);
        EstateModel unchanged = f.Service.Session.Load();
        Assert.Equal(records, unchanged.Records.Count);
        Assert.True(unchanged.HasRole(o, Vericairn.Records.Types.Roles.Operator));
        Assert.True(unchanged.Counts(unchanged.ById[preference.Written.Id]));
    }

    /// <summary>
    /// An action that stopped at the record stage is judged again when it resumes: a record the operator wrote before the action's
    /// time that arrived meanwhile, as from another clone, makes the removal refused, the record keeps counting, and the refused action
    /// no longer holds the clone, so the next operator action completes.
    /// </summary>
    [Fact]
    public void AResumedRemovalIsJudgedAgainAgainstWhatArrivedMeanwhile()
    {
        using var f = new Fixture();
        string op = f.Estate.OperatorId;
        WriteOutcome appointed = f.Service.NewRecord(new NewRecordRequest("principal", op, Person("O", "operator")));
        Assert.True(appointed.Ok, appointed.Problem?.Message);
        string o = appointed.Written!.Id;
        WriteOutcome device = f.Service.DeviceCreate(new(o, "O's device", "file"));
        Assert.True(device.Ok, device.Problem?.Message);
        WriteOutcome admitted = f.Service.DeviceAdmit(new(device.Written!.Id, op, "Admit O's device."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);
        // Whole seconds: the preference is dated after the admission and before the removal's prepare step.
        Thread.Sleep(1100);
        string earlier = Vericairn.Records.Model.RecordParser.FormatTimestamp(DateTimeOffset.UtcNow);
        Thread.Sleep(1100);
        var request = new OperatorRecordRequest("principal", op, Person("O", "contributor"), null, Supersedes: o, WaitSeconds: 0);
        f.Service.BeforeValidatingRecords = _ => f.Local.Dirty = true;
        OperatorRecordResponse first = f.Service.OperatorRecord(request, TestContext.Current.CancellationToken);
        Assert.False(first.Ok, first.Message);
        Assert.Null(first.Record);
        f.Service.BeforeValidatingRecords = null;
        f.Local.Dirty = false;
        WriteOutcome preference = f.Service.NewRecord(new NewRecordRequest("prompt-preference", o,
            JsonSerializer.SerializeToElement(new { prompt = "estate:review", scope = "estate", disabled = true }), At: earlier));
        Assert.True(preference.Ok, preference.Problem?.Message);
        Assert.Equal(0, f.Service.Validate().Errors);

        OperatorRecordResponse resumed = f.Service.OperatorRecord(request, TestContext.Current.CancellationToken);
        Assert.False(resumed.Ok, resumed.Message);
        Assert.Equal("refused", resumed.Status);
        Assert.Null(resumed.Record);
        Assert.Contains(preference.Written!.Id, resumed.Message, StringComparison.Ordinal);
        EstateModel after = f.Service.Session.Load();
        Assert.True(after.HasRole(o, Vericairn.Records.Types.Roles.Operator));
        Assert.True(after.Counts(after.ById[preference.Written.Id]));
        Assert.Null(f.Service.OperatorUnfinished().Action);
        OperatorRecordResponse other = f.Run();
        Assert.True(other.Ok, other.Message);
    }

    /// <summary>
    /// An action that stopped at the record stage before the estate adopted history checkpoints is refused when it resumes after
    /// adoption, before anything is signed again, so the removal never lands without a checkpoint before it, and the clone is free.
    /// </summary>
    [Fact]
    public void AResumedRemovalAfterAdoptionIsRefusedBeforeSigning()
    {
        using var f = new Fixture();
        string op = f.Estate.OperatorId;
        WriteOutcome appointed = f.Service.NewRecord(new NewRecordRequest("principal", op, Person("O", "operator")));
        Assert.True(appointed.Ok, appointed.Problem?.Message);
        string o = appointed.Written!.Id;
        Thread.Sleep(1100);
        var request = new OperatorRecordRequest("principal", op, Person("O", "contributor"), null, Supersedes: o, WaitSeconds: 0);
        f.Service.BeforeValidatingRecords = _ => f.Local.Dirty = true;
        OperatorRecordResponse first = f.Service.OperatorRecord(request, TestContext.Current.CancellationToken);
        Assert.False(first.Ok, first.Message);
        f.Service.BeforeValidatingRecords = null;
        f.Local.Dirty = false;
        Thread.Sleep(1100);
        string plan = f.Service.HistoryCheckpoint(new HistoryCheckpointRequest(null, Adopt: true, Check: true)).Checkpoint!.PlanHash!;
        (HistoryCheckpointResponse? adopted, Problem? problem) = f.Service.HistoryCheckpoint(new HistoryCheckpointRequest(op, Adopt: true, ExpectPlan: plan));
        Assert.True(adopted?.Applied == true, JsonSerializer.Serialize(problem, ProtocolJson.Options));
        int records = f.Service.Session.Load().Records.Count;
        int signings = 0;
        f.Service.BeforeSigningRecord = () => signings++;

        OperatorRecordResponse resumed = f.Service.OperatorRecord(request, TestContext.Current.CancellationToken);
        f.Service.BeforeSigningRecord = null;
        Assert.False(resumed.Ok, resumed.Message);
        Assert.Equal("refused", resumed.Status);
        Assert.Contains("cannot carry the closing", resumed.Message, StringComparison.Ordinal);
        Assert.Null(resumed.Record);
        Assert.Equal(0, signings);
        EstateModel after = f.Service.Session.Load();
        Assert.Equal(records, after.Records.Count);
        Assert.True(after.HasRole(o, Vericairn.Records.Types.Roles.Operator));
        Assert.Null(f.Service.OperatorUnfinished().Action);
        OperatorRecordResponse other = f.Run();
        Assert.True(other.Ok, other.Message);
    }

    private static JsonElement Person(string name, string role) => JsonSerializer.SerializeToElement(new { kind = "human", name, roles = new[] { role } });

    [Fact]
    public void AnUnconfirmedPushCannotBeRetriedEvenWithReconciliationText()
    {
        using var f = new Fixture();
        f.Remote.LoseReceipt = "push";
        OperatorRecordResponse first = f.Run();
        f.Remote.RemoteHead = null;
        f.Remote.LoseReceipt = null;
        OperatorRecordResponse again = f.Run("A retry was requested without observing the original effect.");
        Assert.False(again.Ok);
        Assert.Equal(first.Change!.Identity, again.Change!.Identity);
        Assert.Equal(1, f.Remote.Pushes);
        Assert.Equal(0, f.Remote.Memory.Effects);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("pending")]
    [InlineData("failure")]
    [InlineData("skipped")]
    [InlineData("unknown")]
    [InlineData("stale")]
    [InlineData("incomplete")]
    [InlineData("moved")]
    public void NoUnmetOrUncertainCheckAllowsAMerge(string state)
    {
        using var f = new Fixture();
        f.Remote.Read = p => state switch
        {
            "missing" => p with { Checks = p.Checks.Take(2).ToArray() },
            "pending" => p with { Checks = [new(Required[0], Head, "in_progress", null)] },
            "stale" => p with { Checks = Checks(Basis) },
            "incomplete" => p with { Complete = false },
            "moved" => p with { Head = Basis },
            "unknown" => p with { Checks = [new(Required[0], Head, "unknown", "unknown")] },
            _ => p with { Checks = [new(Required[0], Head, "completed", state)] },
        };
        OperatorRecordResponse result = f.Run();
        Assert.False(result.Ok);
        Assert.Equal(1, f.Remote.Memory.Effects);
        Assert.DoesNotContain("merge", f.Events);
        Assert.NotNull(result.Change!.Observation);
        f.Remote.Read = null;
        Assert.True(f.Run().Ok);
        Assert.Equal(2, f.Remote.Memory.Effects);
    }

    // The exact acceptance, the branch's operations, and the target audit share one presence check.
    [Trait("Journey", "J132")]
    [Theory]
    [InlineData(false, 25)]
    [InlineData(true, 28)]
    public void OneCheckCoversAWholeOperatorRecordThatFinishesWithinTheSessionsLimit(bool includesHostStatus, int signatureCount)
    {
        // ID-16 (J132): the record by exact hash, then its branch's push, opening, observations and merge by kind, in one list.
        using var f = new Fixture(multipleRepositories: includesHostStatus);
        var custody = new RecordingCustody(VericairnHome.Path());
        f.Service.KeyStores = [custody];
        f.Service.PresenceRequired = device => device == f.Device;
        var helpers = new List<PresenceHelperStandIn>();
        f.Service.HostsEmbedded = true;
        f.Service.PresenceHost = StandInSessions.Host(helpers);
        HashSet<string> before = [.. f.Service.Session.Load().Records.Select(r => r.Id)];
        long start = f.Service.PresencePrompts(new()).Cursor;

        OperatorRecordResponse result = f.Service.OperatorRecord(f.Request with { WaitSeconds = 120 }, TestContext.Current.CancellationToken);

        Assert.True(result.Ok, result.Message);
        PresenceHelperStandIn helper = Assert.Single(helpers);
        Assert.Empty(custody.Reasons);
        Assert.Equal(signatureCount, helper.SignedHashes.Count);
        Assert.Equal(signatureCount, f.Service.Session.Load().Records.Count(r => !before.Contains(r.Id) && r.Signatures.Any(s => s.Device == f.Device)));
        PresenceSessionRules terms = PresenceSessionRules.ReadTerms(helper.Terms[0]);
        Assert.Equal("operator record", terms.Action);
        Assert.Equal(1, terms.ExactCount);
        Assert.Equal("acceptance", terms.Entries[0].Type);
        Assert.All(terms.Entries.Skip(1), e => Assert.Equal("operation", e.Type));
        // The head is unknown at the announcement; the merge takes its pull request from the session's own opening.
        Assert.DoesNotContain(terms.Entries, e => e.Fixed.ContainsKey("head"));
        Assert.Contains(terms.Entries, e => e.Action == "change-merge" && e.PullRequestFrom is not null);
        Assert.Contains(terms.Entries, e => e.Observation == "target-history" && e.Observes is not null);
        Assert.Equal("operator/" + result.Record!.Id, terms.Entries.First(e => e.Action == "change-push").Fixed["branch"]);
        IReadOnlyList<PresenceNotice> notices = f.Service.PresencePrompts(new(start)).Notices;
        Assert.Equal($"Signed {signatureCount} of {signatureCount} with one presence check.", notices[^1].Text);
        Assert.DoesNotContain(notices, n => n.Kind is "revised" or "renewed");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOperatorPlanIncludesTheStatusObservationForACheckedProvider(bool packInstalled)
    {
        using var fixture = new Fixture(multipleRepositories: true);
        if (!packInstalled) fixture.Service.Providers.CheckedChanges = null;
        var helpers = new List<PresenceHelperStandIn>();
        fixture.Service.KeyStores = [new RecordingCustody(VericairnHome.Path())];
        fixture.Service.PresenceRequired = device => device == fixture.Device;
        fixture.Service.HostsEmbedded = true;
        fixture.Service.PresenceHost = StandInSessions.Host(helpers);

        fixture.Run();

        Assert.NotEmpty(helpers);
        PresenceSessionRules terms = PresenceSessionRules.ReadTerms(Assert.Single(helpers[0].Terms));
        PresenceTermsEntry binding = Assert.Single(terms.Entries, entry => entry.Observation == "push-status");
        Assert.Equal("change-push", terms.Entries[binding.Observes!.Value].Action);
        Assert.Equal(3, binding.Count);
        Assert.True(binding.AtMost);
    }

    [Fact]
    [Trait("Journey", "J132")]
    public void TheDefaultWaitInEachCheckPhaseRenewsWithTheRemainingSignatures()
    {
        using var f = new Fixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var clock = new WorkerClock();
        var helpers = new List<PresenceHelperStandIn>();
        var custody = new RecordingCustody(VericairnHome.Path());
        f.Service.KeyStores = [custody];
        f.Service.PresenceRequired = device => device == f.Device;
        f.Service.HostsEmbedded = true;
        f.Service.PresenceHost = StandInSessions.Host(helpers, clock: clock);
        f.Remote.Memory.QueueRequired = true;
        var request = new OperatorRecordRequest(f.Request.Type, f.Request.By, f.Request.Body, f.Request.Subject);
        Assert.Equal(120, request.WaitSeconds);

        // The provider resolves each check synchronously after advancing elapsed time by the full default wait.
        // The runtime's polling loop never sleeps. UTC still follows the fixture's authored record timestamps.
        var phases = new List<string>();
        f.Remote.Read = pull =>
        {
            if (phases.Count == 0) Wait("pull request checks");
            return pull;
        };
        f.Remote.AfterEnqueue = (destination, number) =>
        {
            Wait("merge queue");
            f.Remote.Memory.SettleQueue(destination, number, "merged");
        };
        f.Remote.BeforeQueuedTarget = () => Wait("target checks");

        long start = f.Service.PresencePrompts(new()).Cursor;
        OperatorRecordResponse result = f.Service.OperatorRecord(request, cancellation.Token);

        Assert.True(result.Ok, result.Message + " " + result.NextStep);
        Assert.Equal(["pull request checks", "merge queue", "target checks"], phases);
        Assert.Equal(TimeSpan.FromSeconds(360), clock.GetElapsedTime(0));
        Assert.Empty(custody.Reasons);
        Assert.InRange(helpers.Count, 2, 3);
        Assert.Equal(1, PresenceSessionRules.ReadTerms(Assert.Single(helpers[0].Terms)).ExactCount);
        IReadOnlyList<PresenceNotice> notices = f.Service.PresencePrompts(new(start)).Notices;
        PresenceNotice[] renewals = [.. notices.Where(n => n.Kind == "renewed" && n.Text.Contains("renews its presence session", StringComparison.Ordinal))];
        Assert.Equal(helpers.Count - 1, renewals.Length);
        foreach ((PresenceNotice renewal, PresenceHelperStandIn helper) in renewals.Zip(helpers.Skip(1)))
        {
            byte[] announced = Assert.Single(helper.Terms);
            Assert.Equal(System.Text.Encoding.UTF8.GetString(announced), renewal.Session!.Terms);
            Assert.NotEmpty(renewal.Session.Reason!);
            PresenceSessionRules remainder = PresenceSessionRules.ReadTerms(announced);
            Assert.Equal(0, remainder.ExactCount);
            Assert.NotEmpty(remainder.References);
            Assert.NotEmpty(helper.SignedHashes);
        }

        void Wait(string phase)
        {
            phases.Add(phase);
            clock.Advance(TimeSpan.FromSeconds(request.WaitSeconds));
        }
    }

    [Theory]
    [InlineData("open")]
    [InlineData("merge")]
    [InlineData("target")]
    public void AResumedActionListsItsRecordedOperationsAsReferencesAndSignsItsRemainderUnderOneCheck(string step)
    {
        // ID-16 (§ 5): a resumed operator record lists the operations its earlier run recorded, which its records supersede and observe.
        using var f = new Fixture();
        var helpers = new List<PresenceHelperStandIn>();
        RecordingCustody custody = Sessions(f, helpers);
        f.Fail = step;
        Assert.False(f.Run().Ok);
        int first = helpers.Count;
        Assert.Equal(1, first);
        f.Fail = null;
        f.Reopen();
        custody = Sessions(f, helpers);

        OperatorRecordResponse resumed = f.Run("The failed prerequisite is repaired and no unconfirmed effect is retried.");

        Assert.True(resumed.Ok, resumed.Message + " " + resumed.NextStep);
        Assert.Empty(custody.Reasons);
        PresenceSessionRules terms = PresenceSessionRules.ReadTerms(helpers[first].Terms[0]);
        // The record is stored: it is no exact entry of the resumed list, and the operation the first run stopped at is a reference.
        Assert.Equal(0, terms.ExactCount);
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope stopped = model.Current("operation").Single(o => EstateModel.BodyString(o, "action") == (step == "open" ? "change-open" : "change-merge"));
        Assert.Contains(terms.References, r => model.Chain(stopped).Contains(r.Id));
        Assert.Equal(0, f.Service.Validate().Errors);

        static RecordingCustody Sessions(Fixture f, List<PresenceHelperStandIn> helpers)
        {
            var custody = new RecordingCustody(VericairnHome.Path());
            f.Service.KeyStores = [custody];
            f.Service.PresenceRequired = device => device == f.Device;
            f.Service.HostsEmbedded = true;
            f.Service.PresenceHost = StandInSessions.Host(helpers);
            return custody;
        }
    }

    [Theory]
    [Trait("Journey", "J133")]
    [InlineData("accept2")]
    [InlineData("pushOtherBranch")]
    [InlineData("unlist")]
    public void AnExactOutsideListInputEndsTheHelperAndRaisesRuntimeAttention(string vector)
    {
        using var f = new Fixture();
        var helpers = new List<PresenceHelperStandIn>();
        OutsideRecordChannel? channel = null;
        f.Service.KeyStores = [new RecordingCustody(VericairnHome.Path())];
        f.Service.PresenceRequired = device => device == f.Device;
        f.Service.HostsEmbedded = true;
        f.Service.PresenceHost = StandInSessions.Host(helpers, channel: helper => channel = new OutsideRecordChannel(helper, vector));

        OperatorRecordResponse result = f.Run();

        Assert.False(result.Ok);
        Assert.Single(helpers);
        Assert.NotNull(channel);
        Assert.NotNull(channel.Outside);
        Assert.Equal(("record.outside", "refusal"), (channel.Code, channel.EndReason));
        Assert.DoesNotContain(channel.Outside, helpers[0].SignedHashes);
        Assert.DoesNotContain(channel.Original, helpers[0].SignedHashes);
        Assert.Equal(vector == "accept2" ? 0 : 1, helpers[0].SignedHashes.Count);
        Assert.DoesNotContain("push", f.Events);
        Assert.DoesNotContain("merge", f.Events);

        // The runtime reports its own attempted record's digest. The substituted bytes are visible to the helper alone.
        PresenceOutsideList refusal = Assert.Single(f.Service.PresenceOutside);
        Assert.Equal((channel.Original, "record.outside"), (refusal.Hash, refusal.Code));
        AttentionNotice attention = Assert.Single(f.Service.AttentionGet(f.Request.By).Items, item => item.SubjectType == "presence.outside-list");
        Assert.Equal(refusal.Hash, attention.SubjectId);
        Assert.Contains($"refused to sign {refusal.Type}", attention.Why, StringComparison.Ordinal);
    }

    /// <summary>A stand-in peer sends one outside-list record after the runtime has finished its own independent check.</summary>
    private sealed class OutsideRecordChannel(PresenceHelperStandIn helper, string vector) : IPresenceHelperChannel
    {
        internal string? Original { get; private set; }
        internal string? Outside { get; private set; }
        internal string? Code { get; private set; }
        internal string? EndReason { get; private set; }
        public bool Ended => helper.Ended;

        public void Send(byte[] message)
        {
            JsonObject command = JsonNode.Parse(message)!.AsObject();
            if (Outside is null && command["type"]!.GetValue<string>() == "sign")
            {
                byte[] bytes = PresenceText.Base64Url(command["record"]!.GetValue<string>())!;
                JsonObject record = JsonNode.Parse(bytes)!.AsObject();
                bool target = vector == "accept2" ? record["type"]!.GetValue<string>() == "acceptance"
                    : record["body"]!["action"]?.GetValue<string>() == "change-push";
                if (target)
                {
                    JsonObject outside = JsonNode.Parse(Vectors.Root.GetProperty("records").GetProperty(vector).GetRawText())!.AsObject();
                    if (vector == "pushOtherBranch")
                    {
                        string other = outside["body"]!["target"]!["branch"]!.GetValue<string>();
                        outside = (JsonObject)record.DeepClone();
                        JsonNode body = outside["body"]!;
                        string branch = body["target"]!["branch"]!.GetValue<string>();
                        body["target"]!["branch"] = other;
                        body["identity"] = body["identity"]!.GetValue<string>().Replace(branch, other, StringComparison.Ordinal);
                    }

                    outside["at"] = record["at"]!.DeepClone();
                    outside["by"] = record["by"]!.DeepClone();
                    byte[] substituted = CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(outside));
                    Original = PresenceText.Hash(bytes);
                    Outside = PresenceText.Hash(substituted);
                    command["record"] = PresenceText.Base64UrlText(substituted);
                    message = CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(command));
                }
            }

            helper.Send(message);
        }

        public JsonElement? Receive(TimeSpan wait)
        {
            JsonElement? reply = helper.Receive(wait);
            if (reply is { } received)
            {
                string? type = received.GetProperty("type").GetString();
                if (type == "refused") Code = received.GetProperty("code").GetString();
                if (type == "ended") EndReason = received.GetProperty("reason").GetString();
            }

            return reply;
        }

        public void Kill() => helper.Kill();
        public void Dispose() => helper.Dispose();
    }

    [Fact]
    [Trait("Journey", "J134")]
    public void AnUnansweredRenewalInChecksLeavesTheMergeForAResumedAction()
    {
        using var f = new Fixture();
        var helpers = new List<PresenceHelperStandIn>();
        UseSessions();
        int reads = 0;
        f.Remote.Read = pull =>
        {
            if (++reads == 1) return pull with { Checks = [new(Required[0], Head, "queued", null)] };
            if (reads == 2) Assert.Single(helpers).EndSession("limit");
            return pull;
        };

        long start = f.Service.PresencePrompts(new()).Cursor;
        OperatorRecordResponse stopped = f.Service.OperatorRecord(f.Request with { WaitSeconds = 120 }, TestContext.Current.CancellationToken);
        Assert.False(stopped.Ok, stopped.Message);
        Assert.Equal(2, helpers.Count);
        Assert.Empty(helpers[1].SignedHashes);
        Assert.DoesNotContain("merge", f.Events);
        Assert.DoesNotContain(f.Service.Session.Load().OfType("operation"), operation => EstateModel.BodyString(operation, "action") == "change-merge");
        Assert.Contains(f.Service.PresencePrompts(new(start)).Notices, notice => notice.Kind == "renewed");

        OperatorUnfinishedAction unfinished = f.Service.OperatorUnfinished().Action!;
        Assert.Equal(stopped.Record!.Id, unfinished.RecordId);
        Assert.Equal(stopped.Branch, unfinished.Branch);
        Assert.NotNull(unfinished.PullRequest);
        Assert.Null(unfinished.Merge);
        string opening = f.Service.Session.Load().Current("operation").Single(operation => EstateModel.BodyString(operation, "action") == "change-open").Id;

        f.Remote.Read = null;
        f.Reopen();
        UseSessions();
        OperatorRecordResponse resumed = f.Run();
        Assert.True(resumed.Ok, resumed.Message + " " + resumed.NextStep);
        Assert.Equal(stopped.Record.Id, resumed.Record!.Id);
        Assert.Equal(3, helpers.Count);
        Assert.NotEmpty(helpers[2].SignedHashes);
        PresenceSessionRules terms = PresenceSessionRules.ReadTerms(Assert.Single(helpers[2].Terms));
        Assert.Contains(terms.References, reference => reference.Id == opening);
        Assert.Single(f.Events, effect => effect == "merge");
        Assert.Null(f.Service.OperatorUnfinished().Action);

        void UseSessions()
        {
            f.Service.KeyStores = [new RecordingCustody(VericairnHome.Path())];
            f.Service.PresenceRequired = device => device == f.Device;
            f.Service.HostsEmbedded = true;
            f.Service.PresenceHost = StandInSessions.Host(helpers, checkForSession: index => index == 1 ? "unanswered" : "passed");
        }
    }

    [Fact]
    public void AChangedHeadBetweenWaitingAndMergeStopsAtMergeAdmission()
    {
        using var f = new Fixture();
        int reads = 0;
        f.Remote.Read = p => ++reads == 1 ? p : p with { Head = Basis };
        OperatorRecordResponse result = f.Run();
        Assert.False(result.Ok);
        Assert.Equal("known-failure", result.Change!.Status);
        Assert.Equal(1, f.Remote.Memory.Effects);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PendingOrFailedTargetChecksNeverRepeatTheMerge(bool failed)
    {
        using var f = new Fixture();
        f.Remote.Memory.SetTarget("Example/widget", new("main", Merged, [new(Required[0], Merged, failed ? "completed" : "queued", failed ? "failure" : null)]));
        OperatorRecordResponse first = f.Run();
        Assert.False(first.Ok);
        Assert.Equal("observed-success", first.Change!.Status);
        Assert.Equal(failed ? "failed" : "pending", first.Change.CheckStatus);
        Assert.Equal(failed ? 1 : 0, f.Service.Session.Load().Current("ask").Count());
        f.Remote.Memory.SetTarget("Example/widget", new("main", Merged, Checks(Merged)));
        f.Reopen();
        Assert.True(f.Run().Ok);
        Assert.Equal(2, f.Remote.Memory.Effects);
        Assert.Equal(1, f.Remote.Pushes);
    }

    [Fact]
    public void DirtyOrMovedLocalStateAndAnotherRequestCannotBypassAnUnfinishedAction()
    {
        using var f = new Fixture();
        f.Fail = "scan";
        OperatorRecordResponse first = f.Run();
        f.Fail = null;
        f.Local.Dirty = true;
        Assert.False(f.Run("The scan was repaired.").Ok);
        f.Local.Dirty = false;
        f.Local.Head = Merged;
        Assert.False(f.Run("The scan was repaired.").Ok);
        f.Local.Head = Head;
        OperatorRecordRequest other = f.Request with { Body = JsonSerializer.SerializeToElement(new { statement = "A different judgment.", basis = Array.Empty<string>(), self = true }) };
        Assert.False(f.Service.OperatorRecord(other, TestContext.Current.CancellationToken).Ok);
        Assert.Equal(0, f.Remote.Pushes);
        Assert.Single(f.Service.Session.Load().OfType("acceptance"));
        Assert.True(f.Run("The scan was repaired.").Ok);
        Assert.Equal(first.Record, f.Run().Record);
    }

    [Fact]
    public void EndingAnActionRequiresItsIdentityAnOperatorAndAReasonAndWaitsForTheRunningCommand()
    {
        const string reason = "The operator will handle this action separately.";
        using var f = new Fixture();
        f.Fail = "scan";
        OperatorRecordResponse? busy = null;
        f.OnStep = step =>
        {
            if (step != "scan") return;
            OperatorUnfinishedAction running = Assert.IsType<OperatorUnfinishedAction>(f.Service.OperatorUnfinished().Action);
            var cancellation = new OperatorAbandonRequest(f.Estate.OperatorId, running.Identity, reason);
            busy = f.Service.OperatorAbandon(cancellation);
            using EstateService otherRuntime = EstateService.Open(f.Estate.Root);
            Assert.Equal("busy", otherRuntime.OperatorAbandon(cancellation).Status);
            Assert.Equal(running.Identity, otherRuntime.OperatorUnfinished().Action?.Identity);
        };
        Assert.False(f.Run().Ok);
        Assert.False(Assert.IsType<OperatorRecordResponse>(busy).Ok);
        OperatorUnfinishedAction stopped = Assert.IsType<OperatorUnfinishedAction>(f.Service.OperatorUnfinished().Action);
        var request = new OperatorAbandonRequest(f.Estate.OperatorId, stopped.Identity, reason);
        int events = f.Events.Count;

        Assert.False(f.Service.OperatorAbandon(request with { Reason = " \t " }).Ok);
        Assert.False(f.Service.OperatorAbandon(request with { Expected = "operator-record:" + new string('0', 64) }).Ok);
        Assert.False(f.Service.OperatorAbandon(request with { By = f.Estate.BuilderId }).Ok);
        using (f.Service.ForMcpRequest(principal: f.Estate.OperatorId))
            Assert.False(f.Service.OperatorAbandon(request).Ok);
        Assert.Equal(stopped, f.Service.OperatorUnfinished().Action);

        OperatorRecordResponse canceled = f.Service.OperatorAbandon(request);
        Assert.True(canceled.Ok, canceled.Message);
        Assert.Equal("canceled", canceled.Status);
        Assert.Equal(new OperatorUnfinishedResponse(null), f.Service.OperatorUnfinished());
        Assert.Empty(f.Events.Skip(events));
    }

    [Fact]
    public void AReconciledRetryStoppedBeforeDispatchCanStillBeCanceled()
    {
        using var f = new Fixture();
        f.Fail = "scan";
        Assert.Equal("known-failure", f.Run().Change?.Status);
        Assert.Equal("known-failure", f.Run("The first scan failure was inspected.").Change?.Status);
        RecordEnvelope[] revisions = f.Service.Session.Load().OfType("operation").ToArray();
        Assert.Contains(revisions, operation => EstateModel.BodyString(operation, "status") == "uncertain"
            && operation.Body.TryGetProperty("dispatchedAt", out _));
        Assert.DoesNotContain(revisions, operation => EstateModel.BodyString(operation, "status") == "dispatched");
        OperatorUnfinishedAction stopped = Assert.IsType<OperatorUnfinishedAction>(f.Service.OperatorUnfinished().Action);

        OperatorRecordResponse ended = f.Service.OperatorAbandon(new(f.Estate.OperatorId, stopped.Identity, "The second scan failed too."));

        Assert.True(ended.Ok, ended.Message);
        Assert.Equal("canceled", ended.Status);
        Assert.Equal(new OperatorUnfinishedResponse(null), f.Service.OperatorUnfinished());
        Assert.Equal(0, f.Remote.Pushes);
    }

    [Fact]
    public void AnUnconfirmedDispatchedPushIsAbandonedWithoutRewritingItsEvidenceOrSendingItAgain()
    {
        const string reason = "The push outcome needs a separate investigation.";
        using var f = new Fixture();
        f.Remote.LoseReceipt = "push";
        OperatorRecordResponse stopped = f.Run();
        Assert.False(stopped.Ok);
        Assert.Equal("uncertain", stopped.Change?.Status);
        Assert.Equal(1, f.Remote.Pushes);
        OperatorUnfinishedAction unfinished = Assert.IsType<OperatorUnfinishedAction>(f.Service.OperatorUnfinished().Action);
        Assert.Equal("committed", unfinished.Stage);
        int events = f.Events.Count;
        RecordWritten receipt = Assert.IsType<RecordWritten>(stopped.Change?.Operation);
        byte[] receiptBytes = File.ReadAllBytes(Path.Combine(f.Estate.Root, receipt.Path));

        OperatorRecordResponse abandoned = f.Service.OperatorAbandon(new(f.Estate.OperatorId, unfinished.Identity, reason));

        Assert.True(abandoned.Ok, abandoned.Message);
        Assert.Equal("abandoned", abandoned.Status);
        Assert.Equal(new OperatorUnfinishedResponse(null), f.Service.OperatorUnfinished());
        Assert.Equal(receiptBytes, File.ReadAllBytes(Path.Combine(f.Estate.Root, receipt.Path)));
        Assert.Equal("uncertain", EstateModel.BodyString(f.Service.Session.Load().Current("operation").Single(), "status"));
        Assert.False(f.Run().Ok);
        Assert.Empty(f.Events.Skip(events));
        Assert.Equal((1, 0), (f.Remote.Pushes, f.Remote.Memory.Effects));
    }

    [Fact]
    public void ADeviceRequestCannotNameAnotherPrincipalEvenInsideTheRuntime()
    {
        using var f = new Fixture();
        string device = f.Service.DeviceCreate(new(f.Estate.BuilderId, "Contributor device", "file")).Written!.Id;
        Assert.True(f.Service.DeviceAdmit(new(device, f.Estate.OperatorId, "Admit the contributor.")).Ok);
        string publicKey = EstateModel.BodyString(f.Service.Session.Load().ById[device], "publicKey")!;
        using EstateService.RequestDeviceScope scope = f.Service.ForDeviceRequest(device, publicKey);
        Assert.False(f.Run().Ok);
        Assert.Empty(f.Service.Session.Load().OfType("acceptance"));
        Assert.Empty(f.Events);
    }

    [Fact]
    public void MalformedApiInputNeverBecomesAnExecutableRecoveryCommand()
    {
        using var f = new Fixture();
        Assert.False(f.Service.OperatorRecord(f.Request with { Type = null! }, TestContext.Current.CancellationToken).Ok);
        Assert.False(f.Service.OperatorRecord(f.Request with { By = null! }, TestContext.Current.CancellationToken).Ok);
        OperatorRecordResponse result = f.Service.OperatorRecord(f.Request with { Subject = "release;unexpected:" + f.Subject.Id }, TestContext.Current.CancellationToken);
        Assert.False(result.Ok);
        Assert.DoesNotContain("unexpected", result.NextStep, StringComparison.Ordinal);
        Assert.Empty(f.Events);
        Assert.Empty(f.Service.Session.Load().OfType("acceptance"));
    }

    [Fact]
    public void ALocalCheckpointCannotTurnPendingRecordedTargetChecksIntoSuccess()
    {
        using var f = new Fixture();
        f.Remote.Memory.SetTarget("Example/widget", new("main", Merged, []));
        OperatorRecordResponse waiting = f.Run();
        Assert.False(waiting.Ok);
        JsonObject saved = JsonNode.Parse(f.Service.Session.Live.Meta(waiting.Identity)!)!.AsObject();
        saved["completed"] = JsonSerializer.SerializeToNode(waiting.Change! with { Ok = true, CheckStatus = "passed" }, ProtocolJson.Options);
        f.Service.Session.Live.SetMeta(waiting.Identity, saved.ToJsonString());
        OperatorRecordResponse repeated = f.Run();
        Assert.False(repeated.Ok);
        Assert.Contains("recorded evidence", repeated.Message, StringComparison.Ordinal);
        Assert.Equal(2, f.Remote.Memory.Effects);
    }

    [Fact]
    public void ACompletedCheckpointStillRequiresTheOriginalRecordCommit()
    {
        using var f = new Fixture();
        Assert.True(f.Run().Ok);
        f.Local.CommitAvailable = false;
        OperatorRecordResponse repeated = f.Run();
        Assert.False(repeated.Ok);
        Assert.Contains("original commit", repeated.Message, StringComparison.Ordinal);
        Assert.Equal(1, f.Local.Commits);
        Assert.Equal(2, f.Remote.Memory.Effects);
    }

    [Fact]
    public void CancellationDuringCheckObservationStopsBeforeMergeAndTheSameInputCanResume()
    {
        using var f = new Fixture();
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        f.Remote.Read = pull => { canceled.Cancel(); return pull; };
        OperatorRecordResponse stopped = f.Service.OperatorRecord(f.Request, canceled.Token);
        Assert.False(stopped.Ok);
        Assert.Contains("interrupted", stopped.Message, StringComparison.Ordinal);
        Assert.Equal(1, f.Remote.Memory.Effects);
        Assert.DoesNotContain("merge", f.Events);
        f.Remote.Read = null;
        Assert.True(f.Run().Ok);
        Assert.Equal(2, f.Remote.Memory.Effects);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnActionStoppedAtTargetChecksIsFinishedFromItsRecordsAfterTheyPassLeavingTheCloneOnMain(bool command)
    {
        using var f = new Fixture();
        f.Remote.Memory.SetTarget("Example/widget", new("main", Merged, [new(Required[0], Merged, "in_progress", null)]));
        OperatorRecordResponse stopped = f.Run();
        Assert.False(stopped.Ok);
        Assert.Equal("pending", stopped.Change!.CheckStatus);
        OperatorUnfinishedAction shown = Assert.IsType<OperatorUnfinishedAction>(f.Service.OperatorUnfinished().Action);
        Assert.Equal(stopped.Record!.Id, shown.RecordId);
        Assert.Equal(stopped.Record, shown.Record);
        Assert.Equal("acceptance", shown.Type);
        Assert.Equal(f.Request.Subject, shown.Subject);
        Assert.Equal(("merged", "1", "pending", Merged, true), (shown.Stage, shown.PullRequest, shown.CheckStatus, shown.MergeCommit, shown.Finishable));
        Assert.Contains("operator unfinished --finish --by " + f.Estate.OperatorId, shown.NextStep, StringComparison.Ordinal);

        // The pull request's branch is gone and the operator moved the clone to main before main's run passed.
        f.Local.Switch("main", Merged);
        f.Remote.Memory.SetTarget("Example/widget", new("main", Merged, Checks(Merged)));
        f.Reopen();
        int events = f.Events.Count;
        OperatorRecordResponse finished = command
            ? f.Service.OperatorFinish(new(f.Estate.OperatorId, 0), TestContext.Current.CancellationToken)
            : f.Run();
        Assert.True(finished.Ok, finished.Message + " " + finished.NextStep);
        Assert.Equal("completed", finished.Status);
        Assert.Equal(stopped.Record, finished.Record);
        Assert.Equal(["target"], f.Events.Skip(events));
        Assert.Equal("main", f.Local.Current);
        Assert.Equal(Merged, f.Local.Head);
        Assert.Equal((1, 1, 2), (f.Local.Commits, f.Remote.Pushes, f.Remote.Memory.Effects));
        Assert.Null(f.Service.OperatorUnfinished().Action);
        Assert.Equal("none", f.Service.OperatorFinish(new(f.Estate.OperatorId, 0), TestContext.Current.CancellationToken).Status);
        Assert.Equal(0, f.Service.Validate().Errors);
        // The original input now reads its completed, recorded outcome.
        OperatorRecordResponse repeated = f.Run();
        Assert.True(repeated.Ok, repeated.Message);
        Assert.Equal(["target"], f.Events.Skip(events));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void FinishingAnActionRecoversItsAuditAndAskAfterPassingTargetChecks(bool interruptAsk, bool olderCheckpoint)
    {
        using var f = new Fixture();
        int auditReads = 0;
        f.Remote.ReadTargetHistory = (baseline, through) =>
        {
            auditReads++;
            Assert.Equal(Merged, through);
            return new(Merged, [new(Next, false, baseline), new(Merged, false, Next)]) { CommitHistoryRead = true };
        };
        f.Service.BeforeSigningRecord = Interrupt;
        var finish = new OperatorFinishRequest(f.Estate.OperatorId, 0);

        OperatorRecordResponse interrupted = f.Run();
        Assert.False(interrupted.Ok);
        OperatorUnfinishedAction pending = Assert.IsType<OperatorUnfinishedAction>(f.Service.OperatorUnfinished().Action);
        Assert.Equal("passed", pending.CheckStatus);
        Assert.NotNull(pending.Merge);
        Assert.NotNull(pending.TargetObservation);
        RecordEnvelope[] before = Audits();
        Assert.Equal(interruptAsk ? 1 : 0, before.Length);
        Assert.Empty(f.Service.Session.Load().Current("ask"));

        if (olderCheckpoint)
        {
            // Earlier versions could save a checks-only completion before clearing the active-action mark.
            JsonObject local = JsonNode.Parse(f.Service.Session.Live.Meta(pending.Identity)!)!.AsObject();
            local["completed"] = JsonSerializer.SerializeToNode(interrupted.Change! with { Ok = true, Audit = null, AuditAsk = null }, ProtocolJson.Options);
            f.Service.Session.Live.SetMeta(pending.Identity, local.ToJsonString());
        }
        f.Reopen();
        f.Service.BeforeSigningRecord = Interrupt;
        int events = f.Events.Count;
        OperatorRecordResponse held = olderCheckpoint ? f.Run() : f.Service.OperatorFinish(finish, TestContext.Current.CancellationToken);
        Assert.False(held.Ok);
        Assert.Equal("stopped", held.Status);
        Assert.Equal(pending.Merge, held.Change?.Operation);
        Assert.Equal("observed-success", held.Change?.Status);
        Assert.Contains("operator unfinished --finish", held.NextStep, StringComparison.Ordinal);
        Assert.Contains(pending.Merge.Id, held.NextStep, StringComparison.Ordinal);
        Assert.Equal(pending.Identity, f.Service.OperatorUnfinished().Action?.Identity);

        f.Service.BeforeSigningRecord = null;
        OperatorRecordResponse recovered = f.Service.OperatorFinish(finish, TestContext.Current.CancellationToken);
        Assert.True(recovered.Ok, recovered.Message + " " + recovered.NextStep);
        Assert.Equal(pending.Merge, recovered.Change?.Operation);
        Assert.Equal(pending.TargetObservation, recovered.Change?.Observation);
        // A receipt whose ask was lost gets that ask first. Then the action makes its own look, with its own receipt and ask.
        RecordEnvelope[] audits = Audits();
        Assert.Equal(before.Length + 1, audits.Length);
        Assert.Equal(before.Select(audit => audit.Reference), audits[..^1].Select(audit => audit.Reference));
        Assert.Equal(audits[^1].Id, recovered.Change?.Audit?.Id);
        RecordEnvelope[] asks = [.. f.Service.Session.Load().Current("ask").OrderBy(ask => ask.Id, StringComparer.Ordinal)];
        Assert.Equal(audits.Select(audit => audit.Reference), asks.Select(ask => ask.Subject!));
        Assert.Equal(asks[^1].Id, recovered.Change?.AuditAsk?.Id);
        Assert.All(asks, ask => Assert.Contains(Next, EstateModel.BodyString(ask, "question")!, StringComparison.Ordinal));
        // Each attempt reads the history once before it requests signatures for a receipt. The attempt that could not record a lost ask
        // stopped before its read, and the one that did record it reads too, because a stored receipt does not say when it read.
        Assert.Equal(interruptAsk ? 2 : 3, auditReads);
        Assert.Empty(f.Events.Skip(events));
        Assert.Equal((1, 1, 2), (f.Local.Commits, f.Remote.Pushes, f.Remote.Memory.Effects));
        Assert.Null(f.Service.OperatorUnfinished().Action);
        Assert.True(f.Run().Ok);
        Assert.Equal(asks.Length, f.Service.Session.Load().Current("ask").Count());
        Assert.Equal(0, f.Service.Validate().Errors);

        RecordEnvelope[] Audits() => [.. f.Service.Session.Load().Current("operation").Where(record =>
            EstateModel.BodyString(record, "status") == "observed-success" && record.Body.TryGetProperty("target", out JsonElement target)
            && target.TryGetProperty("observation", out JsonElement kind) && kind.GetString() == "target-history").OrderBy(record => record.Id, StringComparer.Ordinal)];

        void Interrupt()
        {
            if (f.Service.OperatorUnfinished().Action?.CheckStatus == "passed" && Audits().Length > 0 == interruptAsk)
                throw new IOException("The controlled audit signature was interrupted.");
        }
    }

    [Fact]
    public void FinishingAnActionAsksAboutTheGapThatAnOnDemandAuditFoundToo()
    {
        using var f = new Fixture();
        f.Remote.ReadTargetHistory = (baseline, _) => new(Merged, [new(Merged, false, baseline)],
            Complete: false, Reason: "The target history read was interrupted.") { CommitHistoryRead = false };
        f.Service.BeforeSigningRecord = () =>
        {
            if (f.Service.OperatorUnfinished().Action?.CheckStatus == "passed")
                throw new IOException("The automatic audit write was interrupted.");
        };
        OperatorRecordResponse interrupted = f.Run();
        Assert.False(interrupted.Ok);
        Assert.Equal("passed", interrupted.Change?.CheckStatus);
        Assert.Null(interrupted.Change?.Audit);
        f.Service.BeforeSigningRecord = null;

        ChangeResponse audit = f.Service.ChangesAudit(new(f.Product, f.Estate.OperatorId));
        Assert.Equal("uncertain", audit.Status);
        Assert.NotNull(audit.Observation);
        Assert.NotNull(audit.Ask);
        f.Reopen();
        var custody = new RecordingCustody(VericairnHome.Path());
        f.Service.KeyStores = [custody];
        f.Service.PresenceRequired = device => device == f.Device;

        OperatorRecordResponse finished = f.Service.OperatorFinish(new(f.Estate.OperatorId, 0), TestContext.Current.CancellationToken);

        Assert.True(finished.Ok, finished.Message);
        Assert.Equal(interrupted.Change!.Observation, finished.Change?.Observation);
        Assert.NotNull(finished.Change?.AuditAsk);
        Assert.NotEqual(audit.Observation, finished.Change.Audit);
        Assert.NotEqual(audit.Ask, finished.Change.AuditAsk);
        Assert.Equal(4, custody.Reasons.Count);
        Assert.Equal(2, f.Service.Session.Load().Current("ask").Count());
        Assert.Null(f.Service.OperatorUnfinished().Action);
        Assert.True(f.Run().Ok);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void AnActionsOwnAuditUsesCoverageEstablishedAfterItsPassingTargetRun()
    {
        using var f = new Fixture();
        const string destination = "Example/widget";
        string laterMerge = new('e', 40);
        bool earlierComplete = false;
        f.Remote.ReadTargetHistory = (baseline, through) =>
        {
            string endpoint = through ?? laterMerge;
            if (endpoint == Merged && earlierComplete)
                return new(Merged, [new(Merged, false, baseline)]) { CommitHistoryRead = true };
            return new(endpoint, [new(endpoint, false, baseline)], Complete: false, Reason: "The target history read was interrupted.")
                { CommitHistoryRead = false };
        };
        f.Remote.Memory.SetTarget(destination, new("main", Merged, []));
        OperatorRecordResponse waiting = f.Run();
        Assert.Equal("pending", waiting.Change?.CheckStatus);
        f.Remote.Memory.SetTarget(destination, new("main", Merged, Checks(Merged)));
        OperatorRecordResponse first = f.Service.OperatorFinish(new(f.Estate.OperatorId, 0), TestContext.Current.CancellationToken);
        Assert.True(first.Ok, first.Message);
        Assert.NotNull(first.Change?.AuditAsk);

        RecordEnvelope order = f.Estate.Add("work-order", f.Estate.OperatorId,
            """{"key":"M-2","kind":"milestone","title":"The next milestone","intent":"Finish.","scope":["work"],"exitQuestion":"Done?","inputs":[],"deliverables":["result"]}""");
        f.Estate.Add("work-status", f.Estate.OperatorId, """{"status":"submitted","note":"Ready."}""", order.Reference);
        f.Local.Switch("main", Merged);
        f.Local.NextHead = Next;
        f.Remote.Memory.MergeCommit = laterMerge;
        f.Remote.Memory.Checks = Checks(Next);
        f.Remote.AlternateTargetCommit = laterMerge;
        f.Remote.Memory.SetTarget(destination, new("main", laterMerge, Checks(laterMerge)));
        f.Reopen();
        f.Service.BeforeSigningRecord = () =>
        {
            if (f.Service.OperatorUnfinished().Action?.CheckStatus == "passed")
                throw new IOException("The automatic audit write was interrupted.");
        };
        OperatorRecordRequest next = f.Request with { Subject = $"work-order:{order.Id}:{order.ComputedHash}" };
        OperatorRecordResponse interrupted = f.Service.OperatorRecord(next, TestContext.Current.CancellationToken);
        Assert.False(interrupted.Ok);
        Assert.True(interrupted.Change?.CheckStatus == "passed", interrupted.Message + " " + interrupted.NextStep);
        Assert.Null(interrupted.Change?.Audit);
        f.Service.BeforeSigningRecord = null;

        earlierComplete = true;
        ChangeResponse covered = f.Service.ChangesObserve(new(first.Change!.Operation!.Id, f.Estate.OperatorId));
        Assert.True(covered.Ok, covered.Message);
        Assert.Null(covered.AuditAsk);

        ChangeResponse gap = f.Service.ChangesAudit(new(f.Product, f.Estate.OperatorId) { From = Merged });
        Assert.Equal("uncertain", gap.Status);
        Assert.NotNull(gap.Ask);
        OperatorRecordResponse finished = f.Service.OperatorFinish(new(f.Estate.OperatorId, 0), TestContext.Current.CancellationToken);
        Assert.True(finished.Ok, finished.Message);
        Assert.NotNull(finished.Change?.AuditAsk);
        Assert.NotEqual(gap.Ask, finished.Change.AuditAsk);
        Assert.Equal(Merged, f.Service.Session.Load().ById[finished.Change.Audit!.Id].Body.GetProperty("target").GetProperty("baseline").GetString());
        Assert.Equal(interrupted.Change!.Observation, finished.Change?.Observation);
        Assert.Null(f.Service.OperatorUnfinished().Action);
        Assert.True(f.Service.OperatorRecord(next, TestContext.Current.CancellationToken).Ok);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void TheNextActionFinishesAMergedActionWhoseTargetRunLaterPassedAndThenProceeds()
    {
        using var f = new Fixture();
        f.Remote.Memory.SetTarget("Example/widget", new("main", Merged, [new(Required[0], Merged, "completed", "failure")]));
        OperatorRecordResponse first = f.Run();
        Assert.False(first.Ok);
        Assert.Equal("failed", first.Change!.CheckStatus);
        RecordEnvelope order = f.Estate.Add("work-order", f.Estate.OperatorId, """{"key":"M-2","kind":"milestone","title":"The next milestone","intent":"Finish.","scope":["work"],"exitQuestion":"Done?","inputs":[],"deliverables":["result"]}""");
        f.Estate.Add("work-status", f.Estate.OperatorId, """{"status":"submitted","note":"Ready."}""", order.Reference);
        f.Local.Switch("main", Merged);
        f.Reopen();
        OperatorRecordRequest next = f.Request with { Subject = $"work-order:{order.Id}:{order.ComputedHash}" };

        // While main's run at the merge commit still fails, the earlier action stays unfinished and the next one is refused by name.
        OperatorRecordResponse refused = f.Service.OperatorRecord(next, TestContext.Current.CancellationToken);
        Assert.False(refused.Ok);
        Assert.Equal("refused", refused.Status);
        Assert.Contains("An earlier operator action is unfinished: acceptance " + first.Record!.Id + " of " + f.Request.Subject, refused.Message, StringComparison.Ordinal);
        Assert.Contains("failed", refused.NextStep, StringComparison.Ordinal);
        Assert.Single(f.Service.Session.Load().Current("ask"));
        Assert.Single(f.Service.Session.Load().OfType("acceptance"));

        // The failed run is rerun on the host and passes; starting the next action finishes the earlier one first and then proceeds.
        f.Remote.Memory.SetTarget("Example/widget", new("main", Merged, Checks(Merged)));
        f.Remote.Memory.Checks = Checks(Next);
        f.Local.NextHead = Next;
        int events = f.Events.Count;
        OperatorRecordResponse proceeded = f.Service.OperatorRecord(next, TestContext.Current.CancellationToken);
        Assert.True(proceeded.Ok, proceeded.Message + " " + proceeded.NextStep);
        Assert.Equal(["target", "branch", "commit", "scan", "push", "open", "pull", "pull", "merge", "target"], f.Events.Skip(events));
        Assert.Equal(2, f.Service.Session.Load().OfType("acceptance").Count());
        Assert.Equal((2, 2, 4), (f.Local.Commits, f.Remote.Pushes, f.Remote.Memory.Effects));
        // The new action started from main and tolerated only the earlier action's own, still uncommitted receipts.
        JsonObject saved = JsonNode.Parse(f.Service.Session.Live.Meta(proceeded.Identity)!)!.AsObject();
        Assert.Equal(("main", Merged, first.Identity), (saved["basis"]!["branch"]!.GetValue<string>(), saved["basis"]!["head"]!.GetValue<string>(), saved["follows"]!.GetValue<string>()));
        Assert.NotNull(f.Local.Tolerated);
        Assert.NotEmpty(f.Local.Tolerated);
        Assert.All(f.Local.Tolerated, path => Assert.StartsWith("records/", path, StringComparison.Ordinal));
        Assert.Null(f.Service.OperatorUnfinished().Action);
        Assert.True(f.Run().Ok);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void AnActionWhoseMergeFailedStaysUnfinishedAndRefusesAnotherByItsRecordTypeAndSubject()
    {
        using var f = new Fixture();
        f.Fail = "merge";
        OperatorRecordResponse first = f.Run();
        Assert.False(first.Ok);
        Assert.Equal("known-failure", first.Change!.Status);
        f.Fail = null;
        OperatorUnfinishedAction shown = Assert.IsType<OperatorUnfinishedAction>(f.Service.OperatorUnfinished().Action);
        Assert.Equal(("merge-failed", "1", false), (shown.Stage, shown.PullRequest, shown.Finishable));
        Assert.Equal(first.Record!.Id, shown.RecordId);
        Assert.Contains("--reconciliation", shown.NextStep, StringComparison.Ordinal);
        Assert.Contains("vericairn operator record acceptance --by " + f.Estate.OperatorId, shown.NextStep, StringComparison.Ordinal);
        Assert.Contains("records show " + first.Record.Id, shown.NextStep, StringComparison.Ordinal);
        int effects = f.Remote.Memory.Effects;
        int events = f.Events.Count;

        OperatorRecordResponse finish = f.Service.OperatorFinish(new(f.Estate.OperatorId, 0), TestContext.Current.CancellationToken);
        Assert.False(finish.Ok);
        Assert.Equal("refused", finish.Status);
        OperatorRecordRequest other = f.Request with { Body = JsonSerializer.SerializeToElement(new { statement = "A different judgment.", basis = Array.Empty<string>(), self = true }) };
        OperatorRecordResponse refused = f.Service.OperatorRecord(other, TestContext.Current.CancellationToken);
        Assert.False(refused.Ok);
        Assert.Contains($"acceptance {first.Record.Id} of {f.Request.Subject}", refused.Message, StringComparison.Ordinal);
        Assert.Contains("whose merge failed", refused.Message, StringComparison.Ordinal);
        Assert.Equal(effects, f.Remote.Memory.Effects);
        Assert.Empty(f.Events.Skip(events));
        Assert.Single(f.Service.Session.Load().OfType("acceptance"));

        OperatorRecordResponse resumed = f.Run("The merge refusal was resolved; nothing was merged.");
        Assert.True(resumed.Ok, resumed.Message + " " + resumed.NextStep);
        Assert.Equal((1, 1, 2), (f.Local.Commits, f.Remote.Pushes, f.Remote.Memory.Effects));
    }

    [Fact]
    public void AnActionWhoseTargetRequiresAMergeQueueWaitsThereAndCompletesOnceTheQueueMergesIt()
    {
        using var f = new Fixture();
        f.Remote.Memory.QueueRequired = true;
        OperatorRecordResponse queued = f.Run();
        Assert.False(queued.Ok);
        Assert.Equal("waiting", queued.Status);
        Assert.Equal(("dispatched", "queued"), (queued.Change!.Status, queued.Change.CheckStatus));
        Assert.Equal(["branch", "commit", "scan", "push", "open", "pull", "pull", "enqueue", "pull"], f.Events);
        OperatorUnfinishedAction shown = Assert.IsType<OperatorUnfinishedAction>(f.Service.OperatorUnfinished().Action);
        Assert.Equal(("merge-queued", false), (shown.Stage, shown.Finishable));
        Assert.Contains("waiting in the target branch's merge queue", shown.Summary, StringComparison.Ordinal);
        Assert.Contains("vericairn changes observe --operation " + shown.Merge!.Id, shown.NextStep, StringComparison.Ordinal);

        // The queue merges the change at the commit its group tested; the same input resumes, observes that and completes.
        f.Remote.Memory.SettleQueue("Example/widget", "1", "merged");
        f.Reopen();
        int events = f.Events.Count;
        OperatorRecordResponse completed = f.Run();
        Assert.True(completed.Ok, completed.Message + " " + completed.NextStep);
        Assert.Equal(["pull", "target"], f.Events.Skip(events));
        Assert.Equal((1, 1, 2), (f.Local.Commits, f.Remote.Pushes, f.Remote.Memory.Effects));
        Assert.Null(f.Service.OperatorUnfinished().Action);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void RelaxedQueueWaitsAfterAnOpeningPollWithTheSkippedStatusVerifier()
    {
        using var f = new Fixture(multipleRepositories: true, queuedStatus: true);
        RelaxQueueHostStatus(f);
        SetQueueReport(f, CheckedPushStatus.QueueWorkflow, "skipped");

        AssertWaitsInQueue(f, f.Run());
    }

    [Theory]
    [InlineData(".github/workflows/ordinary.yml", "skipped")]
    [InlineData(".github/workflows/ordinary.yml", "failure")]
    [InlineData(null, "skipped")]
    public void RelaxedQueueStopsAtTheOpeningPollForUnsuccessfulOrdinaryOrUnknownReports(string? source, string conclusion)
    {
        using var f = new Fixture(multipleRepositories: true, queuedStatus: true);
        RelaxQueueHostStatus(f);
        SetQueueReport(f, source, conclusion);

        AssertStopsAtOpeningPoll(f, f.Run());
    }

    [Theory]
    [InlineData(CheckedPushStatus.QueueWorkflow)]
    [InlineData(".github/workflows/ordinary.yml")]
    [InlineData(null)]
    public void DefaultQueueStillWaitsWhenItsQueueJobNameIsReportedSkipped(string? source)
    {
        using var f = new Fixture(multipleRepositories: true, queuedStatus: true);
        SetQueueReport(f, source, "skipped");

        AssertWaitsInQueue(f, f.Run());
    }

    [Fact]
    public void DefaultQueueStillStopsAtTheOpeningPollWhenItsQueueJobNameIsReportedFailed()
    {
        using var f = new Fixture(multipleRepositories: true, queuedStatus: true);
        SetQueueReport(f, ".github/workflows/ordinary.yml", "failure");

        AssertStopsAtOpeningPoll(f, f.Run());
    }

    [Fact]
    public void RelaxedQueueWritesTheSameSignedOpeningPollBytesForTheSkippedStatusVerifier()
    {
        using var f = new Fixture(multipleRepositories: true, queuedStatus: true);
        RelaxQueueHostStatus(f);
        SetQueueReport(f, CheckedPushStatus.QueueWorkflow, "skipped");

        OperatorRecordResponse result = f.Run();

        EstateModel model = f.Service.Session.Load();
        RecordEnvelope opening = Assert.Single(model.Current("operation"), record =>
            EstateModel.BodyString(record, "action") == "change-open");
        RecordEnvelope poll = Assert.Single(model.Current("operation"), record =>
            EstateModel.BodyString(record, "action") == "change-observe" && record.Subject?.Id == opening.Id);
        Assert.Equal("observed-success", EstateModel.BodyString(poll, "status"));
        Assert.Single(poll.Signatures);

        // Reconstruct the fifth commit's receipt from the dispatch, preserving the generated envelope and observation time.
        JsonObject expectedBody = JsonNode.Parse(model.ById[poll.Supersedes!].Body.GetRawText())!.AsObject();
        expectedBody["status"] = "observed-success";
        expectedBody["observed"] = new JsonObject
        {
            ["at"] = poll.Body.GetProperty("observed").GetProperty("at").GetString(),
            ["summary"] = "The host observation was recorded; missing facts and incomplete inventories remain uncertain.",
        };
        JsonObject target = expectedBody["target"]!.AsObject();
        target["observedHead"] = Head;
        target["pullRequest"] = "1";
        target["state"] = "open";
        target["branch"] = result.Branch;
        target["observedTarget"] = "main";
        target["complete"] = "true";
        target["targetHead"] = Basis;
        expectedBody["checks"] = JsonSerializer.SerializeToNode(
            Required.Select(name => new { name, head = Head, status = "completed", conclusion = "success" })
                .Append(new { name = CheckedPushStatus.QueueCheck, head = Head, status = "completed", conclusion = "skipped" }));

        byte[] actual = File.ReadAllBytes(Path.Combine(f.Estate.Root, poll.ExpectedPath));
        JsonObject expected = JsonNode.Parse(actual)!.AsObject();
        expected["body"] = expectedBody;
        Assert.Equal(CanonicalJson.SerializePrettyUtf8(JsonSerializer.SerializeToElement(expected)), actual);
    }

    private static void RelaxQueueHostStatus(Fixture f)
    {
        var signer = new StoreSigner(new FileKeyStore(VericairnHome.Path()), f.Device!);
        f.Estate.SetClock(DateTimeOffset.UtcNow);
        RecordEnvelope decision = f.Estate.Add("decision", f.Estate.OperatorId, $$"""
            {"title":"Relax the checked-push status","statement":"Approve this repository's host-status relaxation.",
             "summary":"Use the checked merge gate.","synthesis":"This test host lacks commit status.",
             "effects":["Allow the named relaxation."],"affects":[],
             "decidedBy":"{{f.Estate.OperatorId}}","decidedAt":"{{RecordParser.FormatTimestamp(f.Estate.Clock)}}",
             "stake":"low","notAuthorized":["publication"]}
            """, signer: signer);
        JsonObject product = JsonNode.Parse(f.Estate.Load().ById[f.Product].Body.GetRawText())!.AsObject();
        JsonObject declaration = product["changes"]!["repositories"]![1]!.AsObject();
        declaration["requiredChecks"] = JsonSerializer.SerializeToNode(Required);
        declaration.Remove("queueChecks");
        declaration["settings"] = new JsonObject { ["hostStatus"] = "none", ["requiresReader"] = true };
        declaration["relaxations"] = new JsonArray(new JsonObject
        {
            ["setting"] = "hostStatus", ["reason"] = CheckedPushStatusTests.HostStatusReason, ["decision"] = decision.Id,
        });
        f.Estate.Add("product", f.Estate.OperatorId, product.ToJsonString(), supersedes: f.Product, signer: signer);
    }

    private static void SetQueueReport(Fixture f, string? source, string conclusion) =>
        f.Remote.Memory.Checks = [.. Checks(Head),
            new(CheckedPushStatus.QueueCheck, Head, "completed", conclusion) { SourceIdentity = source }];

    private static void AssertWaitsInQueue(Fixture f, OperatorRecordResponse result)
    {
        Assert.False(result.Ok);
        Assert.True(result.Status == "waiting", result.Message);
        Assert.Equal(("dispatched", "queued"), (result.Change!.Status, result.Change.CheckStatus));
        Assert.Equal(["branch", "commit", "scan", "push", "open", "pull", "pull", "enqueue", "pull"], f.Events);
    }

    private static void AssertStopsAtOpeningPoll(Fixture f, OperatorRecordResponse result)
    {
        Assert.False(result.Ok);
        Assert.Equal("stopped", result.Status);
        Assert.Contains($"Check '{CheckedPushStatus.QueueCheck}' has not completed successfully.", result.Message, StringComparison.Ordinal);
        Assert.Equal(["branch", "commit", "scan", "push", "open", "pull"], f.Events);
        Assert.DoesNotContain(f.Service.Session.Load().OfType("operation"), record =>
            EstateModel.BodyString(record, "action") == "change-merge");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FinishingAQueuedActionRequiresFreshEvidenceOnlyForAnOlderPassingReceipt(bool historical)
    {
        const string destination = "Example/widget";
        using var f = new Fixture(multipleRepositories: true, queuedStatus: true);
        OperatorRecordResponse queued = f.Run();
        Assert.Equal("queued", queued.Change?.CheckStatus);
        f.Remote.Memory.SettleQueue(destination, "1", "merged");
        var target = new TargetObservation("main", Merged,
            [.. Checks(Next), new("Queue workflow", Next, "completed", "success"),
                new(CheckedPushStatus.QueueCheck, Next, "completed", "success")]) { Group = Next };
        f.Remote.Memory.SetQueuedTarget(destination, target);
        var request = new ChangesObserveRequest(queued.Change!.Operation!.Id, f.Estate.OperatorId);
        var finish = new OperatorFinishRequest(f.Estate.OperatorId, 0);

        if (historical)
        {
            // Stop after the target-run dispatch, then sign the receipt using revision 2's writer fields.
            f.Remote.BeforeQueuedTarget = () => throw new NotSupportedException("The controlled target observation stopped.");
            Assert.Throws<NotSupportedException>(() => f.Service.ChangesObserve(request));
            f.Remote.BeforeQueuedTarget = null;
            RecordEnvelope dispatched = Assert.Single(f.Service.Session.Load().Current("operation"), record =>
                EstateModel.BodyString(record, "action") == "change-observe"
                && record.Body.GetProperty("target").GetProperty("observation").ValueEquals("target-run"));
            Assert.Equal("dispatched", EstateModel.BodyString(dispatched, "status"));
            JsonObject body = JsonNode.Parse(dispatched.Body.GetRawText())!.AsObject();
            JsonObject facts = body["target"]!.AsObject();
            facts["mergeCommit"] = Merged;
            facts["mergeQueue"] = "required";
            facts["observedHead"] = target.Head;
            facts["observedTarget"] = target.Branch;
            facts["queueGroup"] = target.Group;
            facts["complete"] = "true";
            body["checks"] = JsonSerializer.SerializeToNode(target.Checks, ProtocolJson.Options);
            body["status"] = "observed-success";
            body["observed"] = new JsonObject
            {
                ["summary"] = "The host observation was recorded; missing facts and incomplete inventories remain uncertain.",
                ["at"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow),
            };
            WriteOutcome saved = f.Service.NewRecord(new("operation", f.Estate.OperatorId, JsonSerializer.SerializeToElement(body),
                $"operation:{dispatched.Subject!.Id}", dispatched.Id));
            Assert.True(saved.Ok, saved.Problem?.Message);
            RecordEnvelope receipt = f.Service.Session.Load().ById[saved.Written!.Id];
            Assert.Single(receipt.Signatures);
            Assert.False(receipt.Body.GetProperty("target").TryGetProperty("qualifiedCheck", out _));

            OperatorUnfinishedAction unfinished = Assert.IsType<OperatorUnfinishedAction>(f.Service.OperatorUnfinished().Action);
            Assert.Equal(receipt.Id, unfinished.TargetObservation!.Id);
            Assert.Contains("fresh exact host observation", unfinished.NextStep, StringComparison.Ordinal);

            f.Remote.QualifyQueueJob = true;
            f.Remote.Memory.SetQueuedTarget(destination, target with { Group = Basis });
            var wrongGroup = f.Service.OperatorFinish(finish, TestContext.Current.CancellationToken);
            Assert.False(wrongGroup.Ok);
            Assert.Equal("uncertain", wrongGroup.Change?.CheckStatus);
            f.Remote.Memory.SetQueuedTarget(destination, target);
        }
        else
        {
            ChangeResponse unqualified = f.Service.ChangesObserve(request);
            Assert.Equal("pending", unqualified.CheckStatus);
            JsonElement facts = f.Service.Session.Load().ById[unqualified.Observation!.Id].Body.GetProperty("target");
            Assert.True(facts.TryGetProperty("qualifiedCheck", out JsonElement qualification));
            Assert.False(qualification.ValueEquals(CheckedPushStatus.QueueCheck));

            f.Remote.QualifyQueueJob = true;
            ChangeResponse observed = f.Service.ChangesObserve(request);
            Assert.Equal("passed", observed.CheckStatus);
        }

        f.Reopen();
        int events = f.Events.Count;
        OperatorRecordResponse completed = f.Service.OperatorFinish(finish, TestContext.Current.CancellationToken);
        Assert.True(completed.Ok, completed.Message);
        Assert.Equal(historical ? ["target"] : Array.Empty<string>(), f.Events.Skip(events));
        JsonElement completedFacts = f.Service.Session.Load().ById[completed.Change!.Observation!.Id].Body.GetProperty("target");
        Assert.Equal(Next, completedFacts.GetProperty("queueGroup").GetString());
        Assert.Equal(CheckedPushStatus.QueueCheck, completedFacts.GetProperty("qualifiedCheck").GetString());
        events = f.Events.Count;
        Assert.True(f.Run().Ok);
        Assert.Empty(f.Events.Skip(events));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AQueuedChangeOutOfTheQueueBeforeItsPullRequestReadsMergedIsObservedAgainAndCompletesWithoutAnotherMerge(bool reconciliation)
    {
        using var f = new Fixture();
        f.Remote.Memory.QueueRequired = true;
        Assert.Equal("waiting", f.Run().Status);
        PullRequestObservation open = f.Remote.Memory.Observe("Example/widget", "1")!;
        // The queue merged it: out of the queue, no removal reported, the pull request not yet read as merged.
        f.Remote.Memory.SettleQueue("Example/widget", "1", "absent");
        OperatorRecordResponse unsettled = f.Run();
        Assert.False(unsettled.Ok);
        Assert.Equal("uncertain", unsettled.Change!.Status);
        Assert.Contains("vericairn changes observe --operation " + unsettled.Change.Operation!.Id, unsettled.NextStep, StringComparison.Ordinal);
        OperatorUnfinishedAction shown = Assert.IsType<OperatorUnfinishedAction>(f.Service.OperatorUnfinished().Action);
        Assert.Equal("merge-uncertain", shown.Stage);
        Assert.Contains("vericairn changes observe --operation", shown.NextStep, StringComparison.Ordinal);
        f.Remote.Memory.Set("Example/widget", open with { State = "merged", MergeCommit = Merged });
        OperatorRecordResponse completed = f.Run(reconciliation ? "The change merged in the queue." : null);
        Assert.True(completed.Ok, completed.Message + " " + completed.NextStep);
        Assert.Equal((1, 1, 2), (f.Local.Commits, f.Remote.Pushes, f.Remote.Memory.Effects));
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void AQueuedMergeSettledUnmergedNamesItsObservationAndIsObservedAgainBeforeAnyRetry()
    {
        using var f = new Fixture();
        f.Remote.Memory.QueueRequired = true;
        Assert.Equal("waiting", f.Run().Status);
        PullRequestObservation open = f.Remote.Memory.Observe("Example/widget", "1")!;
        f.Remote.Memory.SettleQueue("Example/widget", "1", "removed", "MANUAL");
        OperatorRecordResponse failed = f.Run();
        Assert.Equal("known-failure", failed.Change!.Status);
        Assert.Contains("vericairn changes observe --operation " + failed.Change.Operation!.Id, failed.NextStep, StringComparison.Ordinal);
        OperatorUnfinishedAction shown = Assert.IsType<OperatorUnfinishedAction>(f.Service.OperatorUnfinished().Action);
        Assert.Equal("merge-failed", shown.Stage);
        Assert.Contains("vericairn changes observe --operation", shown.NextStep, StringComparison.Ordinal);
        // The change was enqueued again at the host and merged there: the retry observes that first and sends nothing again.
        f.Remote.Memory.Set("Example/widget", open with { State = "merged", MergeCommit = Merged });
        OperatorRecordResponse completed = f.Run("The removal was resolved at the host.");
        Assert.True(completed.Ok, completed.Message + " " + completed.NextStep);
        Assert.Equal((1, 1, 2), (f.Local.Commits, f.Remote.Pushes, f.Remote.Memory.Effects));
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void ARerunOfAQueuedMergeSettledUnmergedAnnouncesItsObservationBeforeTheChecksAndSignsNoMore()
    {
        using var f = new Fixture();
        var custody = new RecordingCustody(VericairnHome.Path());
        f.Service.KeyStores = [custody];
        f.Service.PresenceRequired = device => device == f.Device;
        f.Remote.Memory.QueueRequired = true;
        Assert.Equal("waiting", f.Run().Status);
        f.Remote.Memory.SettleQueue("Example/widget", "1", "removed", "MANUAL");
        Assert.Equal("known-failure", f.Run().Change!.Status);
        Assert.Equal("merge-failed", f.Service.OperatorUnfinished().Action!.Stage);
        long start = f.Service.PresencePrompts(new()).Cursor;
        int signed = custody.Reasons.Count;

        // A plain rerun observes the queued merge again, then the pull request's checks, and stops before any retry.
        OperatorRecordResponse rerun = f.Run();
        Assert.False(rerun.Ok);
        IReadOnlyList<PresenceNotice> notices = f.Service.PresencePrompts(new(start)).Notices;
        PresenceNotice announced = Assert.Single(notices, n => n.Kind == "announced");
        Assert.Equal(6, announced.Count);
        Assert.Equal(6, custody.Reasons.Count - signed);
        Assert.Equal(6, notices.Count(n => n.Kind == "prompt"));
        Assert.DoesNotContain(notices, n => n.Kind is "added" or "revised" or "renewed");
        Assert.Equal("Signed 6 of 6.", notices[^1].Text);
        Assert.Equal(2, f.Remote.Memory.Effects);
    }

    [Fact]
    public void AQueuedMergeShowsItsQueueStageOnlyOnceItsPlaceIsConfirmed()
    {
        using var f = new Fixture();
        f.Remote.Memory.QueueRequired = true;
        f.Remote.StopAfterEnqueue = true;
        Assert.Throws<NotSupportedException>(() => f.Run());
        f.Remote.StopAfterEnqueue = false;
        f.Reopen();
        // The enqueue was dispatched, and nothing yet confirms its place in the queue.
        OperatorUnfinishedAction dispatched = Assert.IsType<OperatorUnfinishedAction>(f.Service.OperatorUnfinished().Action);
        Assert.Equal("merge-uncertain", dispatched.Stage);
        Assert.Equal("dispatched", EstateModel.BodyString(f.Service.Session.Load().ById[dispatched.Merge!.Id], "status"));
        OperatorRecordResponse waiting = f.Run();
        Assert.Equal("waiting", waiting.Status);
        Assert.Equal("merge-queued", f.Service.OperatorUnfinished().Action!.Stage);
        Assert.Equal(2, f.Remote.Memory.Effects);
    }

    /// <summary>Exposes the checked operator-record workflow to transport tests using only test adapters.</summary>
    public static class AcceptanceFixture
    {
        public static async Task RunAsync(Func<TestEstate, EstateService, OperatorRecordRequest, Task> action)
        {
            using var fixture = new Fixture(device: false);
            await action(fixture.Estate, fixture.Service, fixture.Request);
        }

        /// <summary>
        /// The same under settings that no merge can meet (FIX-273), with the product revision that holds them and a body that meets them.
        /// </summary>
        public static async Task RunUnmergeableAsync(Func<EstateService, OperatorRecordRequest, string, JsonElement, Task> action)
        {
            using var fixture = new Fixture(multipleRepositories: true);
            JsonElement met = fixture.Service.Session.Load().ById[fixture.Product].Body.Clone();
            await action(fixture.Service, fixture.Request, Revise(fixture, entry => entry["requiredChecks"]!.AsArray().RemoveAt(Required.Length)), met);
        }
    }

    /// <summary>Signs a revision of the fixture's product whose estate entry is changed, and returns its id.</summary>
    internal static string Revise(Fixture f, Action<JsonObject> change)
    {
        f.Estate.SetClock(DateTimeOffset.UtcNow);
        JsonObject product = JsonNode.Parse(f.Estate.Load().ById[f.Product].Body.GetRawText())!.AsObject();
        change(product["changes"]!["repositories"]![1]!.AsObject());
        return f.Estate.Add("product", f.Estate.OperatorId, product.ToJsonString(), supersedes: f.Product,
            signer: new StoreSigner(new FileKeyStore(VericairnHome.Path()), f.Device!)).Id;
    }

    private static ChangeCheck[] Checks(string head) => Required.Select(n => new ChangeCheck(n, head, "completed", "success")).ToArray();

    internal sealed class Fixture : IDisposable
    {
        internal TestEstate Estate { get; } = new(3);
        internal EstateService Service { get; private set; }
        internal LocalAdapter Local { get; }
        internal RemoteAdapter Remote { get; }
        internal List<string> Events { get; } = [];
        internal string? Fail { get; set; }
        internal string Repository { get; }
        internal string Product { get; }
        internal string? Device { get; }
        internal RecordEnvelope Subject { get; }
        internal string Actor { get; set; }
        internal OperatorRecordRequest Request => new("acceptance", Actor, JsonSerializer.SerializeToElement(new
        { statement = "I accept the pinned evidence.", basis = Array.Empty<string>(), self = Actor == Subject.By }), $"{Subject.Type}:{Subject.Id}:{Subject.ComputedHash}", WaitSeconds: 0);

        internal Fixture(IReadOnlyList<string>? required = null, bool device = true, bool release = false, bool multipleRepositories = false,
            bool queuedStatus = false)
        {
            Actor = Estate.OperatorId;
            Repository = Estate.Add("resource", Estate.OperatorId, """{"kind":"repository","name":"Widget","role":"Estate","location":{"github":"Example/widget"},"visibility":"private"}""").Id;
            IReadOnlyList<string> checks = required ?? Required;
            if (multipleRepositories) checks = [.. checks, CheckedPushStatus.Context];
            string declaration = $$"""{"provider":"memory-pull-requests","repository":"{{Repository}}","target":"main","requiredChecks":{{JsonSerializer.Serialize(checks)}} }""";
            if (multipleRepositories)
            {
                string other = Estate.Add("resource", Estate.OperatorId,
                    """{"kind":"repository","name":"Widget tools","role":"Source","location":{"github":"Example/tools"},"visibility":"private"}""").Id;
                if (queuedStatus)
                    declaration = declaration[..^1] + $$""","mergeQueue":"required","queueChecks":["{{CheckedPushStatus.QueueCheck}}"]}""";
                declaration = $$"""
                    {"repositories":[
                      {"key":"tools","role":"tools","provider":"memory-pull-requests","repository":"{{other}}","target":"main","requiredChecks":[]},
                      {"key":"estate","role":"estate",{{declaration[1..]}}
                    ]}
                    """;
            }
            RecordEnvelope product = Estate.Add("product", Estate.OperatorId, $$"""
                {"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
                 "changes":{{declaration}} }
                """);
            Product = product.Id;
            Subject = release
                ? Estate.Add("release", Estate.OperatorId, $$"""{"version":"1.0.0","status":"candidate","repository":"Example/widget","commit":"{{Basis}}","artifacts":[{"name":"widget.zip","hash":"sha256:{{new string('1', 64)}}","bytes":10,"platform":"linux-x64"}],"recordFormat":{"reads":[1,2,3],"writes":3},"evidence":[],"qualified":[],"signing":"unsigned developer build","limitations":[]} """, product.Reference)
                : Estate.Add("work-order", Estate.OperatorId, """{"key":"M-1","kind":"milestone","title":"The milestone","intent":"Finish.","scope":["work"],"exitQuestion":"Done?","inputs":[],"deliverables":["result"]}""");
            if (!release) Estate.Add("work-status", Estate.OperatorId, """{"status":"submitted","note":"Ready."}""", Subject.Reference);
            RepositoryClones.Register(Estate.Estate.Id, Repository, Estate.Root);
            Local = new(this);
            Remote = new(this);
            if (multipleRepositories) Remote.CheckedPushRules = new(true, [CheckedPushStatus.Context], false);
            if (queuedStatus)
            {
                Remote.Memory.QueueRequired = true;
                Remote.CheckedPushRules = new(true, [CheckedPushStatus.QueueCheck], true);
            }
            Service = Open();
            if (device)
            {
                WriteOutcome created = Service.DeviceCreate(new(Estate.OperatorId, "Operator device", "file"));
                Assert.True(created.Ok, created.Problem?.Message);
                Device = created.Written!.Id;
                WriteOutcome admitted = Service.DeviceAdmit(new(Device, Estate.OperatorId, "Admit the operator's own device."));
                Assert.True(admitted.Ok, admitted.Problem?.Message);
            }
        }

        internal OperatorRecordResponse Run(string? reconciliation = null) => Service.OperatorRecord(Request with { Reconciliation = reconciliation }, TestContext.Current.CancellationToken);
        internal void Reopen() { Service.Dispose(); Service = Open(); }
        // A second process on the same records and host. The caller disposes it.
        internal EstateService OpenAnother() => Open();
        private EstateService Open()
        {
            EstateService service = EstateService.Open(Estate.Root);
            service.Providers = new() { RecordCommitAdapter = Local, PushAdapter = Remote, SecretScanner = Remote };
            service.Providers.Register(Remote);
            SoftwareEffectReviews.Register(service.Providers);
            return service;
        }
        // From 0.9.6 (FIX-204): told each step as it begins, as a slow step is.
        internal Action<string>? OnStep { get; set; }
        internal void Step(string step)
        {
            Events.Add(step);
            OnStep?.Invoke(step);
            if (Fail == step) throw new ProviderRefusedException("The controlled " + step + " step refused.");
        }
        public void Dispose() { Service.Dispose(); Estate.Dispose(); }
    }

    private sealed class RewoundHistory : IWorkspaceProvider
    {
        public ProviderDescriptor Descriptor { get; } = new("git", IWorkspaceProvider.Contract, "implemented", [], []);

        public PreparedWorkspace Prepare(string clone, string branch, string? baseReference, string directory) =>
            throw new NotSupportedException();

        public WorkspaceHistory CheckCommitHistory(string clone, string head)
        {
            Assert.Equal(Head, head);
            return new(head, [Head, Basis, Next], [Next], null)
            {
                Remote = "https://github.com/Example/widget",
                Parents = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
                {
                    [Head] = [Basis],
                    [Basis] = [Next],
                    [Next] = [],
                },
            };
        }
    }

    internal sealed class LocalAdapter(Fixture fixture) : IRecordCommitAdapter
    {
        internal bool Dirty { get; set; }
        internal bool LoseReceipt { get; set; }
        internal bool CommitAvailable { get; set; } = true;
        internal int Commits { get; private set; }
        internal string Head { get; set; } = Basis;
        internal string NextHead { get; set; } = OperatorRecordTests.Head;
        internal string? CommittedPath { get; private set; }
        internal string Current => branch;
        internal IReadOnlySet<string>? Tolerated { get; private set; }
        private string branch = "main";
        private readonly Dictionary<string, (string Head, string Basis, string Path)> committed = new(StringComparer.Ordinal);
        public RecordCommitBasis Prepare(string directory) => Prepare(directory, new HashSet<string>(StringComparer.Ordinal));
        public RecordCommitBasis Prepare(string directory, IReadOnlySet<string> receipts)
        {
            Clean();
            // Like the repository adapter, a new action starts only with no receipts present except those it was told to tolerate.
            Tolerated = receipts;
            if (Receipts().Any(path => !receipts.Contains(path))) throw new ProviderRefusedException("Other changes remain.");
            return new(branch, Head);
        }
        public void Branch(string directory, RecordCommitBasis basis, string next, IReadOnlyDictionary<string, string> files) =>
            Branch(directory, basis, next, files, new HashSet<string>(StringComparer.Ordinal));
        public void Branch(string directory, RecordCommitBasis basis, string next, IReadOnlyDictionary<string, string> files, IReadOnlySet<string> receipts)
        {
            if (branch == next) return;
            if (Receipts().Any(path => !receipts.Contains(path))) throw new ProviderRefusedException("Other changes remain.");
            fixture.Step("branch");
            branch = next;
        }
        public string Commit(string directory, string name, string basis, IReadOnlyDictionary<string, string> files, IReadOnlySet<string> receipts)
        {
            Clean();
            Assert.Equal(branch, name);
            KeyValuePair<string, string> file = Assert.Single(files);
            string path = file.Key;
            Assert.Equal(file.Value, ContentHash.Sha256(File.ReadAllBytes(Path.Combine(directory, path))));
            if (committed.TryGetValue(name, out (string Head, string Basis, string Path) done))
            {
                if (Head != done.Head) throw new ProviderRefusedException("The commit moved.");
                Assert.Equal(done.Path, path);
                return Head;
            }
            fixture.Step("commit");
            Head = NextHead;
            CommittedPath = path;
            committed[name] = (Head, basis, path);
            Commits++;
            if (LoseReceipt) throw new IOException("The local receipt was lost.");
            return Head;
        }
        public void Check(string directory, string name, string head, IReadOnlySet<string> receipts)
        {
            Clean();
            if (branch != name || Head != head) throw new ProviderRefusedException("The branch moved.");
            // Every generated receipt is accounted for on recovery, including failed merge intents and target asks.
            Assert.All(Receipts(), path => Assert.Contains(path, receipts));
        }
        public void Verify(string directory, string head, string basis, IReadOnlyDictionary<string, string> files)
        {
            if (!CommitAvailable) throw new ProviderRefusedException("The original commit is unavailable.");
            (string Head, string Basis, string Path) done = Assert.Single(committed.Values, c => c.Head == head);
            Assert.Equal(done.Basis, basis);
            KeyValuePair<string, string> file = Assert.Single(files);
            Assert.Equal(done.Path, file.Key);
            string path = file.Key;
            Assert.Equal(file.Value, ContentHash.Sha256(File.ReadAllBytes(Path.Combine(directory, path))));
        }
        public bool HasRuntimeCommitMetadata(string directory, string head, string recordPath, int carriedCount, IReadOnlyList<string> trailers) =>
            committed.Values.Any(commit => commit.Head == head && commit.Path == recordPath);

        internal string ParentOf(string head) => committed.Values.Single(c => c.Head == head).Basis;
        // The operator returns the clone to another branch, for example main after the pull request merged.
        internal void Switch(string name, string head) { branch = name; Head = head; }
        private IEnumerable<string> Receipts() => fixture.Service.Session.Load().Records
            .Where(r => r.Type is "operation" or "ask" or "operator-request" or "operator-request-close").Select(r => r.ExpectedPath);
        private void Clean() { if (Dirty) throw new ProviderRefusedException("Other changes remain."); }
    }

    internal sealed class RemoteAdapter : IPushAdapter, ISecretScanner, ICheckedPushProvider, ITargetHistoryProvider
    {
        private readonly Fixture fixture;
        internal MemoryPullRequestProvider Memory { get; } = new() { Checks = Checks(Head) };
        internal string? LoseReceipt { get; set; }
        internal string? RemoteHead { get; set; }
        internal string? PushTargetHead { get; set; }
        internal string? AlternateTargetCommit { get; set; }
        internal int Pushes { get; private set; }
        internal string CommitMessage { get; set; } = "Record the operator action.";
        internal Func<PullRequestObservation, PullRequestObservation>? Read { get; set; }
        internal RemoteAdapter(Fixture fixture)
        { this.fixture = fixture; Memory.SetTarget("Example/widget", new("main", Merged, Checks(Merged))); }
        public string Provider => Memory.Provider;
        internal Changes.ICheckedChangeCheckPolicy? Policy { get; set; } = CheckedPushPolicy.Instance;
        Changes.ICheckedChangeCheckPolicy? IPullRequestProvider.CheckedChangePolicy => Policy;
        public ProviderDescriptor Descriptor => ReadTargetHistory is null ? Memory.Descriptor : Memory.Descriptor with
        {
            Operations = [.. Memory.Descriptor.Operations, "observe-target-history"],
        };
        internal Func<string, string?, TargetHistoryObservation>? ReadTargetHistory { get; set; }
        ChangeAuditRead? IPullRequestProvider.ReadCheckedAudit(CheckedAuditInput input, CancellationToken cancellationToken) =>
            ReadTargetHistory is null ? null : SoftwareTargetAudit.Read(this, input, cancellationToken);
        public string? ObserveVisibility(string destination) => "private";
        public TargetHistoryObservation ObserveTargetHistory(string destination, string branch, string baseline, string? through,
            CancellationToken cancellationToken) => ReadTargetHistory!(baseline, through);
        public string PushRemote(string destination) => Memory.PushRemote(destination);
        internal CheckedPushRulesObservation? CheckedPushRules { get; set; }
        public void SetCheckedPushStatus(string destination, string head) => Memory.SetCommitStatus(destination, head, CheckedPushStatus.Context);
        public CheckedPushRulesObservation ObserveCheckedPushRules(string destination, string branch) => CheckedPushRules ?? new(false, [], false);
        public RepositoryVisibility ObserveRepositoryVisibility(string destination, CancellationToken cancellationToken = default) =>
            Memory.ObserveRepositoryVisibility(destination, cancellationToken);
        public PushPlan Prepare(string directory, string remote, string branch, string target, string head) =>
            throw new InvalidOperationException("The runtime prepares a push with the records' heads.");
        // The records' heads each preparation was given (FIX-154).
        internal List<IReadOnlyList<string>> Recorded { get; } = [];
        public PushPlan Prepare(string directory, string remote, string branch, string target, string head, IReadOnlyList<string> recorded)
        {
            Recorded.Add(recorded);
            string basis = PushTargetHead ?? fixture.Local.ParentOf(head);
            Memory.TargetHead = basis;
            return new(branch, target, head, basis, null, basis);
        }
        public SecretScan Scan(string directory, PushPlan plan)
        {
            fixture.Step("scan");
            Assert.Contains(fixture.Service.Session.Load().OfType("operation"), o => EstateModel.BodyString(o, "action") == "change-push" && EstateModel.BodyString(o, "status") == "not-started");
            return new("scanner", "1.0.0", plan.Range, "passed", 0);
        }
        public void Push(string directory, string remote, PushPlan plan, SecretScan scan) =>
            throw new InvalidOperationException("The runtime pushes with the records' heads.");
        public void Push(string directory, string remote, PushPlan plan, SecretScan scan, IReadOnlyList<string> recorded)
        { fixture.Step("push"); Assert.True(scan.Passed(plan)); Pushes++; RemoteHead = plan.Head; Receipt("push"); }
        public string? Observe(string directory, string remote, string branch) => RemoteHead;

        public IReadOnlyList<PushedCommit> CommitMessages(string directory, PushPlan plan) => [new(plan.Head, CommitMessage)];
        public ChangeReceipt Open(string destination, string branch, string target, string head, string title, string body)
        { fixture.Step("open"); ChangeReceipt receipt = Memory.Open(destination, branch, target, head, title, body); Receipt("open"); return receipt; }
        public PullRequestObservation? Observe(string destination, string numberOrBranch)
        { fixture.Step("pull"); PullRequestObservation? pull = Memory.Observe(destination, numberOrBranch); return pull is null ? null : Read?.Invoke(pull) ?? pull; }
        public ChangeReceipt Merge(string destination, string number, string head)
        { fixture.Step("merge"); Assert.Equal(fixture.Local.Head, head); ChangeReceipt receipt = Memory.Merge(destination, number, head); Receipt("merge"); return receipt; }
        public TargetObservation ObserveTarget(string destination, string branch, string commit)
        {
            fixture.Step("target");
            if (commit != AlternateTargetCommit) Assert.Equal(Merged, commit);
            return Memory.ObserveTarget(destination, branch, commit);
        }
        public MergeQueueObservation ObserveQueue(string destination, string number) => Memory.ObserveQueue(destination, number);
        // The process stops right after the enqueue was sent, before anything records its outcome.
        internal bool StopAfterEnqueue { get; set; }
        internal Action<string, string>? AfterEnqueue { get; set; }
        internal Action? BeforeQueuedTarget { get; set; }
        public ChangeReceipt Enqueue(string destination, string number, string head)
        {
            fixture.Step("enqueue");
            Assert.Equal(fixture.Local.Head, head);
            ChangeReceipt receipt = Memory.Enqueue(destination, number, head);
            if (StopAfterEnqueue) throw new NotSupportedException("The controlled process stopped.");
            AfterEnqueue?.Invoke(destination, number);
            Receipt("enqueue");
            return receipt;
        }
        public TargetObservation ObserveQueuedTarget(string destination, string branch, string commit)
        {
            fixture.Step("target");
            Assert.Equal(Merged, commit);
            BeforeQueuedTarget?.Invoke();
            return Memory.ObserveQueuedTarget(destination, branch, commit);
        }
        internal bool QualifyQueueJob { get; set; }
        public CheckedPushQueueObservation ObserveCheckedPushQueueTarget(string destination, string branch, string commit)
        {
            TargetObservation target = ObserveQueuedTarget(destination, branch, commit);
            return new(target, QualifyQueueJob ? target.Checks : []);
        }

        private void Receipt(string step) { if (LoseReceipt == step) throw new ProviderUncertainException("The receipt was lost."); }
    }
}

// The first signed observation must finish within one second for the action to poll again. For the presence
// session case, that wait leaves the repeated observation outside the list. Keep the polling cases exclusive
// so other runtime tests do not compete for that window.
[Collection(TestHome.SerialCollection)]
public sealed class OperatorRecordPollingTests
{
    [Fact]
    public void CheckPollingRunsInAnExclusiveCollection()
    {
        var collection = Assert.IsAssignableFrom<Xunit.v3.ICoreTestCollection>(TestContext.Current.TestCollection);
        Assert.True(collection.DisableParallelization);
    }

    [Fact]
    public void WaitingPollsRecordedObservationsAndTheMergeStillRechecksTheHead()
    {
        using var f = new OperatorRecordTests.Fixture();
        int reads = 0;
        f.Remote.Read = p => ++reads == 1 ? WithPendingFirstCheck(p) : p;
        OperatorRecordResponse result = f.Service.OperatorRecord(f.Request with { WaitSeconds = 1 }, TestContext.Current.CancellationToken);
        Assert.True(result.Ok, result.Message);
        Assert.Equal(3, reads);
        Assert.Equal(3, f.Service.Session.Load().Current("operation").Count(o => EstateModel.BodyString(o, "action") == "change-observe"
            && o.Body.GetProperty("target").GetProperty("observation").GetString() == "pull-request"));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public void ATargetWaitReadsHistoryAfterTheMergeAndAtTheEnd(bool finish, bool startsComplete, bool timesOut)
    {
        using var f = new OperatorRecordTests.Fixture();
        const string destination = "Example/widget";
        string merged = f.Remote.Memory.MergeCommit;
        TargetObservation passing = f.Remote.Memory.ObserveTarget(destination, "main", merged);
        f.Remote.Memory.SetTarget(destination, passing with { Checks = [] });
        int looks = 0;
        var historyLooks = new List<int>();
        f.Remote.ReadTargetHistory = (baseline, through) =>
        {
            Assert.Equal(merged, through);
            historyLooks.Add(looks);
            return startsComplete && looks == 1
                ? new(merged, [new(merged, false, baseline)]) { CommitHistoryRead = true }
                : new(null, [], Complete: false, Reason: "The target history read was interrupted.") { CommitHistoryRead = false };
        };
        int passingLook = finish ? 5 : 4;
        f.OnStep = step =>
        {
            if (step == "target" && ++looks == passingLook && !timesOut)
                f.Remote.Memory.SetTarget(destination, passing);
        };

        OperatorRecordResponse? first = finish ? f.Run() : null;
        if (first is not null)
        {
            Assert.Equal("pending", first.Change?.CheckStatus);
            Assert.NotNull(first.Change?.Audit);
            Assert.NotNull(first.Change?.AuditAsk);
        }
        var custody = new RecordingCustody(VericairnHome.Path());
        f.Service.KeyStores = [custody];
        f.Service.PresenceRequired = device => device == f.Device;
        HashSet<string> before = [.. f.Service.Session.Load().Records.Select(r => r.Id)];
        long cursor = f.Service.PresencePrompts(new()).Cursor;
        int waitSeconds = timesOut ? 5 : 9;

        OperatorRecordResponse result = finish
            ? f.Service.OperatorFinish(new(f.Estate.OperatorId, waitSeconds), TestContext.Current.CancellationToken)
            : f.Service.OperatorRecord(f.Request with { WaitSeconds = waitSeconds }, TestContext.Current.CancellationToken);

        Assert.Equal(!timesOut, result.Ok);
        Assert.True(looks >= 3);
        if (!timesOut) Assert.Equal(passingLook, looks);
        Assert.Equal([1, looks], historyLooks);
        ChangeResponse change = Assert.IsType<ChangeResponse>(result.Change);
        Assert.Equal(timesOut ? "pending" : "passed", change.CheckStatus);
        EstateModel model = f.Service.Session.Load();
        // Each of the two looks has its own ask about its gap, and the polls between them have none.
        RecordEnvelope[] asks = [.. model.Current("ask").OrderBy(ask => ask.Id, StringComparer.Ordinal)];
        Assert.Equal(startsComplete ? 1 : 2, asks.Length);
        Assert.Equal(asks[^1].Id, change.AuditAsk?.Id);
        Assert.Equal(asks[^1].Subject!.Id, change.Audit?.Id);
        if (first is not null)
        {
            Assert.Equal(first.Change!.Operation, change.Operation);
            Assert.Equal(asks[0].Id, first.Change.AuditAsk?.Id);
        }
        Assert.Equal(2, f.Remote.Memory.Effects);
        int signed = model.Records.Count(r => !before.Contains(r.Id) && r.Signatures.Any(s => s.Device == f.Device));
        IReadOnlyList<PresenceNotice> notices = f.Service.PresencePrompts(new(cursor)).Notices;
        Assert.Equal(signed, custody.Reasons.Count);
        Assert.Equal(signed, notices.Count(n => n.Kind == "prompt"));
        Assert.Equal($"Signed {signed} of {signed}.", notices[^1].Text);
    }

    [Theory]
    [InlineData(false, "read")]
    [InlineData(false, "not-started")]
    [InlineData(false, "dispatched")]
    [InlineData(false, "uncertain")]
    [InlineData(false, "ask")]
    [InlineData(true, "read")]
    [InlineData(true, "not-started")]
    [InlineData(true, "dispatched")]
    [InlineData(true, "uncertain")]
    [InlineData(true, "ask")]
    public void AnActionCompletesOnlyOnASettledAuditMadeAfterItsPassingTargetRun(bool finish, string interrupted)
    {
        using var f = new OperatorRecordTests.Fixture();
        var target = new TargetWait(f);
        OperatorRecordResponse? first = finish ? f.Run() : null;
        if (first is not null) Assert.Equal("pending", first.Change?.CheckStatus);
        target.PassAtNextLook = true;
        target.Interrupt = interrupted;
        OperatorRecordResponse Start() => finish
            ? f.Service.OperatorFinish(new(f.Estate.OperatorId, 5), TestContext.Current.CancellationToken)
            : f.Service.OperatorRecord(f.Request with { WaitSeconds = 5 }, TestContext.Current.CancellationToken);

        OperatorRecordResponse? stopped = null;
        if (interrupted == "read") Assert.Throws<NotSupportedException>(Start);
        else stopped = Start();

        RecordEnvelope earlier = Assert.Single(target.Audits("observed-success"));
        RecordEnvelope earlierAsk = Assert.Single(f.Service.Session.Load().Current("ask"));
        Assert.Equal(earlier.Reference, earlierAsk.Subject);
        Assert.Equal("passed", f.Service.OperatorUnfinished().Action?.CheckStatus);
        AssertPending(stopped);
        int reads = target.Reads;

        // Another process finds the last look unfinished and is interrupted at the same step.
        f.Reopen();
        target.Watch();
        if (interrupted == "read") Assert.Throws<NotSupportedException>(Finish);
        else AssertPending(Finish());
        Assert.Equal(interrupted == "ask" ? reads : ++reads, target.Reads);

        target.Interrupt = null;
        OperatorRecordResponse finished = target.Signed(Finish);
        Assert.True(finished.Ok, finished.Message + " " + finished.NextStep);
        // A stored receipt whose ask was lost gets it first, and the action still makes its own look.
        Assert.Equal(reads + 1, target.Reads);
        RecordEnvelope[] last = target.Audits("uncertain");
        Assert.Equal(interrupted == "ask" ? 2 : 1, last.Length);
        Assert.Equal(last[^1].Id, finished.Change?.Audit?.Id);
        RecordEnvelope[] asks = [.. f.Service.Session.Load().Current("ask").Where(ask => ask.Id != earlierAsk.Id).OrderBy(ask => ask.Id, StringComparer.Ordinal)];
        Assert.Equal(last.Select(audit => audit.Reference), asks.Select(ask => ask.Subject!));
        Assert.Equal(asks[^1].Id, finished.Change?.AuditAsk?.Id);
        Assert.All(asks, ask => Assert.Contains(TargetWait.Unread, EstateModel.BodyString(ask, "question"), StringComparison.Ordinal));
        Assert.Null(f.Service.OperatorUnfinished().Action);
        Assert.True(f.Run().Ok);
        Assert.Equal(0, f.Service.Validate().Errors);

        OperatorRecordResponse Finish() => f.Service.OperatorFinish(new(f.Estate.OperatorId, 0), TestContext.Current.CancellationToken);

        void AssertPending(OperatorRecordResponse? answer)
        {
            Assert.NotNull(f.Service.OperatorUnfinished().Action);
            if (answer is null) return;
            Assert.False(answer.Ok);
            Assert.Equal("stopped", answer.Status);
            Assert.Contains("operator unfinished --finish", answer.NextStep, StringComparison.Ordinal);
            ChangeResponse change = Assert.IsType<ChangeResponse>(answer.Change);
            Assert.Equal("passed", change.CheckStatus);
            if (interrupted == "ask")
            {
                Assert.Equal(Assert.Single(target.Audits("uncertain")).Id, change.Audit?.Id);
                Assert.Null(change.AuditAsk);
                Assert.Contains("The ask is pending", answer.Message, StringComparison.Ordinal);
                return;
            }
            // The audit before the interrupted one and its ask stay readable, and the answer says what it waits for.
            Assert.Equal(earlier.Id, change.Audit?.Id);
            Assert.Equal(earlierAsk.Id, change.AuditAsk?.Id);
            Assert.Contains("The target audit is pending", answer.Message, StringComparison.Ordinal);
            Assert.Contains("Earlier audit", answer.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void FinishingWithoutAWaitAuditsTheTargetAfterTheRunThatPassed(bool gap, bool interrupted)
    {
        using var f = new OperatorRecordTests.Fixture();
        var target = new TargetWait(f);
        OperatorRecordResponse waiting = f.Run();
        Assert.Equal("pending", waiting.Change?.CheckStatus);
        Assert.Equal(1, target.Reads);
        target.PassAtNextLook = true;
        if (interrupted)
        {
            target.Interrupt = "uncertain";
            Assert.False(Finish().Ok);
            target.Interrupt = null;
        }
        if (!gap) target.KeepReadable = true;

        OperatorRecordResponse finished = target.Signed(Finish);

        Assert.True(finished.Ok, finished.Message + " " + finished.NextStep);
        Assert.Equal(interrupted ? 3 : 2, target.Reads);
        // The look after the run has its own audit and ask, also where nothing changed.
        Assert.Equal(2, f.Service.Session.Load().Current("ask").Count());
        Assert.NotEqual(waiting.Change!.Audit, finished.Change?.Audit);
        Assert.NotEqual(waiting.Change.AuditAsk, finished.Change?.AuditAsk);
        Assert.Equal(0, f.Service.Validate().Errors);

        OperatorRecordResponse Finish() => f.Service.OperatorFinish(new(f.Estate.OperatorId, 0), TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnObservationAfterAnInterruptedLastLookReadsTheHistoryAgain(bool readable)
    {
        using var f = new OperatorRecordTests.Fixture();
        var target = new TargetWait(f);
        OperatorRecordResponse waiting = f.Run();
        target.PassAtNextLook = true;
        target.Interrupt = "uncertain";
        OperatorRecordResponse stopped = f.Service.OperatorFinish(new(f.Estate.OperatorId, 0), TestContext.Current.CancellationToken);
        Assert.False(stopped.Ok);
        Assert.Equal(2, target.Reads);
        target.Interrupt = null;
        target.KeepReadable = readable;

        ChangeResponse observed = f.Service.ChangesObserve(new(waiting.Change!.Operation!.Id, f.Estate.OperatorId));

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal(3, target.Reads);
        Assert.NotNull(observed.AuditAsk);
        Assert.NotEqual(waiting.Change.Audit, observed.Audit);
        Assert.NotEqual(waiting.Change.AuditAsk, observed.AuditAsk);
        OperatorRecordResponse finished = f.Service.OperatorFinish(new(f.Estate.OperatorId, 0), TestContext.Current.CancellationToken);
        Assert.True(finished.Ok, finished.Message + " " + finished.NextStep);
        Assert.NotEqual(observed.Audit, finished.Change?.Audit);
        Assert.Equal(4, target.Reads);
        Assert.Equal(3, f.Service.Session.Load().Current("ask").Count());
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void AQueuedActionCompletesOnAnAuditOfItsGroupMadeAfterTheRunThatPassed()
    {
        using var f = new OperatorRecordTests.Fixture();
        const string destination = "Example/widget";
        string merged = f.Remote.Memory.MergeCommit;
        string group = new('e', 40);
        ChangeCheck[] passing = [.. f.Remote.Memory.ObserveTarget(destination, "main", merged).Checks.Select(check => check with { Head = group })];
        bool readable = true;
        List<string?> endpoints = [];
        f.Remote.ReadTargetHistory = (baseline, through) =>
        {
            endpoints.Add(through);
            return readable ? new(group, [new(merged, false, baseline), new(group, false, merged)]) { CommitHistoryRead = true }
                : new(group, [new(group, false)], Complete: false, Reason: TargetWait.Unread) { CommitHistoryRead = false };
        };
        f.Remote.Memory.QueueRequired = true;
        Assert.Equal("waiting", f.Run().Status);
        f.Remote.Memory.SettleQueue(destination, "1", "merged");
        f.Remote.Memory.SetQueuedTarget(destination, new("main", merged, []) { Group = group });
        OperatorRecordResponse pending = f.Run();
        Assert.Equal("pending", pending.Change?.CheckStatus);
        Assert.NotNull(pending.Change?.AuditAsk);

        readable = false;
        f.Remote.Memory.SetQueuedTarget(destination, new("main", merged, passing) { Group = group });
        OperatorRecordResponse finished = f.Service.OperatorFinish(new(f.Estate.OperatorId, 0), TestContext.Current.CancellationToken);

        Assert.True(finished.Ok, finished.Message + " " + finished.NextStep);
        Assert.Equal([group, group], endpoints);
        RecordEnvelope audit = f.Service.Session.Load().ById[Assert.IsType<RecordWritten>(finished.Change?.Audit).Id];
        JsonElement target = audit.Body.GetProperty("target");
        Assert.Equal("false", target.GetProperty("complete").GetString());
        Assert.Equal(finished.Change!.Observation!.Id, target.GetProperty("targetRun").GetString());
        Assert.NotEqual(pending.Change!.AuditAsk, finished.Change.AuditAsk);
        Assert.Equal(2, f.Service.Session.Load().Current("ask").Count());
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    /// <summary>A target whose checks pass at a chosen look, and whose history can no longer be read from that look on.</summary>
    private sealed class TargetWait
    {
        internal const string Unread = "The target history read was interrupted.";
        private const string Destination = "Example/widget";
        private static readonly string Unchecked = new('d', 40);
        private readonly OperatorRecordTests.Fixture fixture;
        private readonly TargetObservation passing;
        private bool passed;

        internal TargetWait(OperatorRecordTests.Fixture fixture)
        {
            this.fixture = fixture;
            string merged = fixture.Remote.Memory.MergeCommit;
            passing = fixture.Remote.Memory.ObserveTarget(Destination, "main", merged);
            fixture.Remote.Memory.SetTarget(Destination, passing with { Checks = [] });
            int looks = 0;
            fixture.OnStep = step =>
            {
                // The first look follows the merge. A command that waits passes at its second one.
                if (step != "target" || ++looks == 1 || !PassAtNextLook) return;
                fixture.Remote.Memory.SetTarget(Destination, passing);
                passed = true;
            };
            fixture.Remote.ReadTargetHistory = (baseline, through) =>
            {
                Assert.Equal(merged, through);
                Reads++;
                if (passed && Interrupt == "read") throw new NotSupportedException("The controlled process stopped.");
                return passed && !KeepReadable
                    ? new(merged, [new(merged, false)], Complete: false, Reason: Unread) { CommitHistoryRead = false }
                    : new(merged, [new(Unchecked, false, baseline), new(merged, false, Unchecked)]) { CommitHistoryRead = true };
            };
            Watch();
        }

        internal int Reads { get; private set; }
        internal bool PassAtNextLook { get; set; }
        internal bool KeepReadable { get; set; }
        /// <summary>The step of the last look's audit that stops: its read, the status of the record it writes, or its ask.</summary>
        internal string? Interrupt { get; set; }

        internal void Watch() => fixture.Service.BeforeValidatingRecords = records =>
        {
            if (passed && Interrupt is { } step && records.Any(record => step == "ask" ? record.Envelope.Type == "ask"
                : IsAudit(record.Envelope) && EstateModel.BodyString(record.Envelope, "status") == step))
                throw new IOException("The controlled audit write was interrupted.");
        };

        internal RecordEnvelope[] Audits(string status) => [.. fixture.Service.Session.Load().Current("operation")
            .Where(record => IsAudit(record) && EstateModel.BodyString(record, "status") == status).OrderBy(record => record.Id, StringComparer.Ordinal)];

        private static bool IsAudit(RecordEnvelope record) => record.Type == "operation" && record.Body.TryGetProperty("target", out JsonElement target)
            && target.TryGetProperty("observation", out JsonElement kind) && kind.ValueEquals("target-history");

        // Runs with presence, and requires that each announced signature is asked for and made.
        internal OperatorRecordResponse Signed(Func<OperatorRecordResponse> action)
        {
            var custody = new RecordingCustody(VericairnHome.Path());
            fixture.Service.KeyStores = [custody];
            fixture.Service.PresenceRequired = device => device == fixture.Device;
            HashSet<string> before = [.. fixture.Service.Session.Load().Records.Select(record => record.Id)];
            long cursor = fixture.Service.PresencePrompts(new()).Cursor;
            OperatorRecordResponse result = action();
            int signed = fixture.Service.Session.Load().Records.Count(record => !before.Contains(record.Id) && record.Signatures.Count > 0);
            IReadOnlyList<PresenceNotice> notices = fixture.Service.PresencePrompts(new(cursor)).Notices;
            Assert.Equal(signed, custody.Reasons.Count);
            Assert.Equal(signed, notices.Count(notice => notice.Kind == "prompt"));
            if (signed > 0) Assert.Equal($"Signed {signed} of {signed}.", notices[^1].Text);
            return result;
        }
    }

    // The acceptance action announces and asks for each per-signature check.
    [Trait("Journey", "J135")]
    [Fact]
    public void EveryPresencePromptOfTheActionIsAnnouncedAndARepeatedObservationIsAnnouncedBeforeItAsks()
    {
        // FIX-124: the operator's device is stated as needing presence, its file key held by a recording stand-in for that custody.
        using var f = new OperatorRecordTests.Fixture();
        var custody = new RecordingCustody(VericairnHome.Path());
        f.Service.KeyStores = [custody];
        f.Service.PresenceRequired = device => device == f.Device;
        int reads = 0;
        f.Remote.Read = p => ++reads == 1 ? WithPendingFirstCheck(p) : p;
        HashSet<string> before = [.. f.Service.Session.Load().Records.Select(r => r.Id)];
        long start = f.Service.PresencePrompts(new()).Cursor;

        OperatorRecordResponse result = f.Service.OperatorRecord(f.Request with { WaitSeconds = 1 }, TestContext.Current.CancellationToken);

        Assert.True(result.Ok, result.Message);
        IReadOnlyList<PresenceNotice> notices = f.Service.PresencePrompts(new(start)).Notices;
        // Announced before the first prompt: the record, the push (6), the opening (3), the first observation of the checks (3) and the
        // merge with the first observation of the target run (9).
        PresenceNotice announced = notices[0];
        Assert.Equal("announced", announced.Kind);
        Assert.Equal("operator record acceptance", announced.Action);
        Assert.Equal(22, announced.Count);
        Assert.Equal("acceptance", announced.Signatures[0].Type);
        Assert.Equal("operation the action's new branch: records the intent to push the exact head, before its scan", announced.Signatures[1].Describe());
        // The repeated checks and the audit are each announced before their first prompt.
        PresenceNotice[] added = [.. notices.Where(n => n.Kind == "added")];
        Assert.Collection(added,
            check =>
            {
                Assert.Equal(3, check.Signatures.Count);
                Assert.Equal(25, check.Count);
                Assert.Contains("needs 3 more signatures than it announced, 25 in all, because the pull request's checks are still running, so it is observed again", check.Text, StringComparison.Ordinal);
            },
            audit =>
            {
                Assert.Equal(3, audit.Signatures.Count);
                Assert.Equal(28, audit.Count);
            });
        PresenceNotice[] prompts = [.. notices.Where(n => n.Kind == "prompt")];
        Assert.Equal(Enumerable.Range(1, 28), prompts.Select(p => p.Index!.Value));
        Assert.True(prompts[12].Sequence < added[0].Sequence && added[0].Sequence < prompts[13].Sequence);
        Assert.True(prompts[24].Sequence < added[1].Sequence && added[1].Sequence < prompts[25].Sequence);
        Assert.All(prompts, p => Assert.Equal(p.Index <= 13 ? 22 : p.Index <= 25 ? 25 : 28, p.Count));
        // CODE-80: each prompt of a record names the record's short hash, which the helper's own label shows.
        Assert.All(prompts, p => Assert.Matches("^[0-9a-f]{12}$", p.ShortHash));
        Assert.DoesNotContain(notices, n => n.Kind == "revised");
        Assert.Equal("Signed 28 of 28.", notices[^1].Text);
        // The count is exactly what the action signed with the operator's device, each with its reason in custody's prompt.
        Assert.Equal(28, f.Service.Session.Load().Records.Count(r => !before.Contains(r.Id) && r.Signatures.Any(s => s.Device == f.Device)));
        Assert.Equal(28, custody.Reasons.Count);
        Assert.StartsWith("sign Vericairn signature 28 of 28: operation ", custody.Reasons[^1], StringComparison.Ordinal);
    }

    // An extra observation renews the list with the action's remainder and another check.
    [Trait("Journey", "J133")]
    [Fact]
    public void ChecksStillRunningBeyondTheAnnouncedRepetitionsRenewWithTheRemainderAndOneMoreCheck()
    {
        // ID-16 (J133) budgets no repeats for this one-second wait, so the second check observation renews the session.
        using var f = new OperatorRecordTests.Fixture();
        var custody = new RecordingCustody(VericairnHome.Path());
        f.Service.KeyStores = [custody];
        f.Service.PresenceRequired = device => device == f.Device;
        var helpers = new List<PresenceHelperStandIn>();
        f.Service.HostsEmbedded = true;
        f.Service.PresenceHost = StandInSessions.Host(helpers);
        int reads = 0;
        f.Remote.Read = p => ++reads == 1 ? WithPendingFirstCheck(p) : p;
        long start = f.Service.PresencePrompts(new()).Cursor;

        OperatorRecordResponse result = f.Service.OperatorRecord(f.Request with { WaitSeconds = 1 }, TestContext.Current.CancellationToken);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(2, helpers.Count);
        Assert.Empty(custody.Reasons);
        Assert.Equal(28, helpers.Sum(h => h.SignedHashes.Count));
        IReadOnlyList<PresenceNotice> notices = f.Service.PresencePrompts(new(start)).Notices;
        PresenceNotice renewal = Assert.Single(notices, n => n.Kind == "renewed" && n.Text.Contains("renews its presence session", StringComparison.Ordinal));
        Assert.Equal("the action needs a signature its list does not cover", renewal.Session!.Reason);
        Assert.Equal(System.Text.Encoding.UTF8.GetString(helpers[1].Terms[0]), renewal.Session.Terms);
        Assert.Contains("because the action needs a signature its list does not cover", renewal.Text, StringComparison.Ordinal);
        Assert.Equal("Signed 28 of 28 with 2 presence checks.", notices[^1].Text);
        // The renewal lists the action's recorded operations as references, which the rest supersede and observe.
        Assert.NotEmpty(PresenceSessionRules.ReadTerms(helpers[1].Terms[0]).References);
    }

    private static PullRequestObservation WithPendingFirstCheck(PullRequestObservation pull) =>
        pull with { Checks = [pull.Checks[0] with { Status = "queued", Conclusion = null }] };
}
