// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using static Vericairn.Runtime.Tests.OperatorRecordSettingsRoute;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// FIX-273: a record that its merge could not pass is refused before its first signature, and whoever does only what the refusal says, on
/// their own kind of host, comes to a completed record. <see cref="Env.Follow"/> reads the words and adds nothing to them. What supplies
/// the queue's job is a workflow that the reader adds, since the host has none.
/// </summary>
public sealed class OperatorRecordSettingsRouteTests
{
    [Theory]
    [InlineData("status", "plain")]
    [InlineData("relax", "plain")]
    [InlineData("relax", "plain, and merges squash")]
    [InlineData("status", "queue")]
    [InlineData("relax", "queue")]
    [InlineData("status", "queue that an earlier record met")]
    [InlineData("relax", "queue whose job reports")]
    [InlineData("relax", "plain, and requires the status")]
    [InlineData("status", "plain, without the queue that an earlier record met")]
    public void TheRefusalsWordsAloneLeadToACompletedRecord(string way, string host)
    {
        bool met = host.EndsWith("met", StringComparison.Ordinal), queue = host.StartsWith("queue", StringComparison.Ordinal);
        using var e = new Env(queue: met || queue, presence: true);
        if (met)
        {
            AssertCompleted(e.Record("A record on 0.9.6"));
            e.UpdateMain();
            e.Host.Queue = queue;
        }
        e.Upgrade();
        e.Convert();
        if (host.EndsWith("requires the status", StringComparison.Ordinal)) e.RequireStatus();
        if (host.EndsWith("job reports", StringComparison.Ordinal)) e.AddQueueWorkflow(require: false);
        e.Host.Squashes = host.EndsWith("squash", StringComparison.Ordinal);

        OperatorRecordResponse refused = RefusedWithoutATrace(e, () => e.Record("First decision"));
        e.Follow(refused, relax: way == "relax");

        AssertCompleted(e.Record("First decision"));
        Assert.Equal(0, e.Service.Validate().Errors);
    }

    // An entry that relaxes the status with its reason and decision, and only lacks the marker, is told of the marker and of nothing else.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARelaxationThatLacksOnlyItsMarkerIsToldExactlyThat(bool replaces)
    {
        using var e = new Env(presence: true);
        e.Upgrade();
        e.Convert();
        JsonObject body = e.Revision("relax");
        Assert.True(body["changes"]!["repositories"]![0]!["settings"]!.AsObject().Remove("requiresReader"));
        if (replaces) Assert.True(e.LandByHand("work/decision"));
        else
        {
            e.NewProduct(body);
            Assert.True(e.LandByHand("work/settings"));
        }

        OperatorRecordResponse refused = RefusedWithoutATrace(e, () => replaces ? e.RecordProduct(body, e.Product) : e.Record("First decision"));

        Assert.EndsWith(" lack requiresReader: true, without which hostStatus: none does not count.", refused.Message, StringComparison.Ordinal);
        Assert.Contains("change the changes.repositories entry with key estate:\n- Add requiresReader: true to settings.\n" + OperatorRecordRefusals.QueueNeedsRelaxed + "\n2. ",
            refused.NextStep, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("requiredChecks", refused.NextStep, StringComparison.Ordinal);
        e.Follow(refused, relax: true, own: replaces ? body : null);
        AssertCompleted(e.Record("First decision"));
    }

    // A public repository takes no push before one completed scan of its history (CODE-100). The settings are refused first, before a signature.
    // The push of their revision is then held with the command of the scan. With the scan's record on the same branch, the next record completes.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InAnUnscannedPublicRepositoryTheSettingsComeFirstAndThePushOfTheirRevisionNamesTheScan(bool lacksTheMarker)
    {
        using var e = new Env(presence: true, isPublic: true) { Guarded = false };
        e.Upgrade();
        e.Convert();
        if (lacksTheMarker)
        {
            JsonObject body = e.Revision("relax");
            Assert.True(body["changes"]!["repositories"]![0]!["settings"]!.AsObject().Remove("requiresReader"));
            e.NewProduct(body);
            Assert.True(e.LandByHand("work/settings"));
        }
        e.Guarded = true;

        OperatorRecordResponse refused = RefusedWithoutATrace(e, () => e.Record("First decision"));
        Assert.StartsWith("Nothing was signed. The settings of this repository allow no merge yet. ", refused.Message, StringComparison.Ordinal);
        Assert.Null(e.HeldForAScan);
        e.Follow(refused, relax: lacksTheMarker);
        Assert.StartsWith("This repository is public, and no completed scan of its whole history is on record. ", e.HeldForAScan, StringComparison.Ordinal);

        AssertCompleted(e.Record("First decision"));
    }

    // The entry declares a queue, and the person relaxes the status, or has relaxed it without the marker. A host without a queue needs the
    // queue taken out. On one with a queue the job reports itself as skipped on a pull request, which only the queue without its job allows.
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void ARelaxationOfAnEntryThatDeclaresAQueueSaysWhatBecomesOfTheQueue(bool lacksTheMarker, bool job, bool queue)
    {
        using var e = new Env(queue: queue, presence: true);
        e.Upgrade();
        e.Convert();
        if (queue) e.AddQueueWorkflow(require: false);
        JsonObject body = lacksTheMarker ? e.Revision("relax") : e.Renamed();
        JsonObject entry = body["changes"]!["repositories"]![0]!.AsObject();
        if (lacksTheMarker) Assert.True(entry["settings"]!.AsObject().Remove("requiresReader"));
        entry["mergeQueue"] = "required";
        if (job) entry["queueChecks"] = new JsonArray(QueueJob);
        e.NewProduct(body);
        Assert.True(e.LandByHand("work/settings"));

        e.Follow(RefusedWithoutATrace(e, () => e.Record("First decision")), relax: true);

        AssertCompleted(e.Record("First decision"));
    }

    // Nothing in the product supplies the queue's job. Whoever requires it before a workflow reports it gets a signed record that waits. Once the
    // workflow is there, the same command completes it. Where the host's answer was lost, the guide's step cancels the uncertain merge first.
    [Theory]
    [InlineData(true, "The host expects the required check 'vericairn-checked-push', and nothing has reported it.", "Observe the queued merge with vericairn changes observe ")]
    [InlineData(false, "The request may have taken effect; observe its original identity before any retry.", "vericairn changes observe ")]
    public void WithoutAWorkflowThatReportsTheQueuesJobTheRecordStopsAtItsMergeAndGoesOnOnceOneDoes(bool hostSaysWhy, string message, string next)
    {
        using var e = new Env(queue: true, presence: true);
        e.Host.SaysWhy = hostSaysWhy;
        e.Upgrade();
        e.Convert();
        e.Follow(RefusedWithoutATrace(e, () => e.Record("First decision")), workflow: false);

        OperatorRecordResponse stopped = e.Record("First decision");
        Assert.Equal(("stopped", message), (stopped.Status, stopped.Message));
        Assert.StartsWith(next, stopped.NextStep, StringComparison.Ordinal);

        // Required without a report, the job holds every other change too. The rule goes, the workflow lands, and the rule comes back.
        e.AddQueueWorkflow(stopped.Branch!);
        if (!hostSaysWhy)
        {
            Assert.Equal("The queued merge remains unconfirmed; observe this operation again and do not retry.", e.Record("First decision", "A workflow now reports the job.").Message);
            ChangeResponse canceled = e.Service.ChangesObserve(new(stopped.Change!.Operation!.Id, e.By, "The change is not in the queue."));
            Assert.Equal("canceled", canceled.Status);
        }
        OperatorRecordResponse completed = e.Record("First decision", "A workflow now reports the job.");
        AssertCompleted(completed);
        Assert.Equal(stopped.Record!.Id, completed.Record!.Id);
    }

    // The settings name a queue, and the host has none. The answer's first way helps the action that has begun; the other one does not.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMergeThatMissesItsQueueNamesFirstTheWayThatHelpsTheActionThatHasBegun(bool firstWay)
    {
        using var e = new Env(presence: true);
        e.Upgrade();
        e.Convert();
        JsonObject body = e.Revision("status");
        JsonObject entry = body["changes"]!["repositories"]![0]!.AsObject();
        (entry["mergeQueue"], entry["queueChecks"]) = ("required", new JsonArray(QueueJob));
        e.NewProduct(body);
        Assert.True(e.LandByHand("work/settings"));
        e.RequireStatus();
        OperatorRecordResponse stopped = e.Record("First decision");

        if (firstWay) e.FollowFirstWay(stopped);
        else e.LandWithoutTheQueue(stopped.Branch!);
        OperatorRecordResponse again = e.Record("First decision", "The answer's way is taken.");

        if (firstWay) AssertCompleted(again);
        else Assert.Equal((stopped.Status, stopped.Message), (again.Status, again.Message));
        Assert.Equal(("stopped", "The declaration requires a merge queue with the checked-push job, but the target rules do not require a queue. "
            + "Require the queue on the host, which also helps an action that has begun. For a later action you can instead take mergeQueue and queueChecks out of the declaration."),
            (stopped.Status, stopped.Message));
    }

    // The workflow policy (CODE-101) judges every workflow of the repository once a push brings the queue's. The guide leads through it from each
    // state that a repository can be in: with a list, with a workflow and none, and with a list that its entry puts elsewhere.
    [Theory]
    [InlineData("a workflow and a list")]
    [InlineData("a workflow and no list")]
    [InlineData("a list elsewhere")]
    public void TheGuidesWorkflowPassesTheWorkflowPolicyInEachStateOfTheRepository(string state)
    {
        using var e = new Env(queue: true, presence: true);
        e.Upgrade();
        e.Convert();
        if (state == "a list elsewhere")
        {
            JsonObject body = e.Renamed();
            body["changes"]!["repositories"]![0]!["settings"] = new JsonObject { ["workflows"] = new JsonObject { ["allowList"] = "ci/actions.allow" } };
            e.NewProduct(body);
            Assert.True(e.LandByHand("work/settings"));
        }
        else e.AddOwnWorkflow(list: state == "a workflow and a list");
        string? before = File.Exists(e.AllowList()) ? File.ReadAllText(e.AllowList()) : null;

        e.Follow(RefusedWithoutATrace(e, () => e.Record("First decision")));

        AssertCompleted(e.Record("First decision"));
        if (before is not null) Assert.Equal(before, File.ReadAllText(e.AllowList()));
    }

    // An empty list is enough for the queue's workflow alone. Beside one that uses an action the guard still holds the push.
    [Fact]
    public void AnEmptyListDoesNotCarryTheQueuesWorkflowBesideOneThatUsesAnAction()
    {
        using var e = new Env(queue: true, presence: true);
        e.Upgrade();
        e.Convert();
        e.AddOwnWorkflow(list: false);

        GuardRefusedException refused = Assert.Throws<GuardRefusedException>(() => e.AddQueueWorkflow(listed: false));

        Assert.Equal("guard.workflow", refused.Code);
        Assert.EndsWith("An external action or container pin is absent from the workflow action allow list.", refused.Message, StringComparison.Ordinal);
    }

    // A host that requires the status, or the queue's job, blocks what a person pushes. The words send them to the guide's review route, for the
    // settings and for every later revision of the same product.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhereTheHostBlocksTheMergeTheWordsLeadToTheReviewRoute(bool queue)
    {
        using var e = new Env(queue: queue, presence: true);
        e.Upgrade();
        e.Convert();
        if (queue) e.AddQueueWorkflow();
        else e.RequireStatus();

        e.Follow(RefusedWithoutATrace(e, () => e.Record("First decision")));
        AssertCompleted(e.Record("First decision"));

        e.UpdateMain();
        JsonObject renamed = e.Renamed();
        e.Follow(RefusedWithoutATrace(e, () => e.RecordProduct(renamed, e.Product)), own: renamed);
        AssertCompleted(e.Record("Second decision"));
    }

    // The entry declares a queue and not its job. Where the target has none, the way is to take the queue out.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADeclaredQueueWithoutItsJobIsLedOutOnEitherKindOfHost(bool queue)
    {
        using var e = new Env(queue: queue, presence: true);
        e.Upgrade();
        e.Convert();
        JsonObject body = e.Revision("status");
        JsonObject entry = body["changes"]!["repositories"]![0]!.AsObject();
        entry["mergeQueue"] = "required";
        entry.Remove("queueChecks");
        e.NewProduct(body);
        Assert.True(e.LandByHand("work/settings"));

        e.Follow(RefusedWithoutATrace(e, () => e.Record("First decision")));

        AssertCompleted(e.Record("First decision"));
    }

    // Another product's conversion waits, and no other product revision can be written before it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWaitingConversionOfAnotherProductComesFirst(bool replaces)
    {
        using var e = new Env(presence: true, anotherProduct: true);
        e.Upgrade();
        e.Convert();
        JsonObject? own = replaces ? e.Revision("status") : null;

        e.Follow(RefusedWithoutATrace(e, () => own is null ? e.Record("First decision") : e.RecordProduct(own, e.Product)), own: own);

        AssertCompleted(e.Record("First decision"));
        Assert.Equal(0, e.Service.Validate().Errors);
    }

    internal static OperatorRecordResponse RefusedWithoutATrace(Env e, Func<OperatorRecordResponse> record)
    {
        string before = e.Snapshot();
        OperatorRecordResponse refused = record();
        Assert.Equal(("refused", false), (refused.Status, refused.Ok));
        Assert.Equal((null, null, null, null), (refused.Record, refused.Branch, refused.Head, refused.Change));
        Assert.Equal(before, e.Snapshot());
        return refused;
    }

    internal static void AssertCompleted(OperatorRecordResponse response) =>
        Assert.True(response is { Ok: true, Status: "completed" }, response.Status + ": " + response.Message + " " + response.NextStep);
}
