// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using static Vericairn.Runtime.Tests.OperatorRecordSettingsRoute;
using static Vericairn.Runtime.Tests.OperatorRecordSettingsRouteTests;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// FIX-273: a revision of the product that holds the settings, what the upgrade's request says of a second revision, and an action that began
/// before the refusals existed.
/// </summary>
public sealed class OperatorRecordProductRouteTests
{
    private const string MissingAtTheMerge = "The repository requires the checked-push status. Add vericairn/checked-push to the declaration's requiredChecks.";

    // "convert" is the conversion itself. "name" changes nothing but the product's name, still under 0.9.6 and the single form; "early" does
    // the same after the upgrade, when the conversion has to come first. "status on a queue" adds the status alone, as many would.
    [Theory]
    [InlineData("convert")]
    [InlineData("name")]
    [InlineData("early")]
    [InlineData("early, by a second operator")]
    [InlineData("status")]
    [InlineData("status on a queue")]
    [InlineData("relax")]
    public void ARevisionOfTheProductThatHoldsTheSettingsIsRefusedAndItsWordsLandIt(string way)
    {
        using var e = new Env(queue: way == "status on a queue");
        bool early = way.StartsWith("early", StringComparison.Ordinal);
        string by = way.EndsWith("second operator", StringComparison.Ordinal) ? e.SecondOperator() : e.By;
        if (way != "name") e.Upgrade();
        if (way is "status" or "status on a queue" or "relax") e.Convert();
        if (way == "relax")
        {
            e.RelaxationDecision();
            Assert.True(e.LandByHand("work/decision"));
        }
        JsonObject body = way switch
        {
            "convert" => e.Conversion(), _ when early || way == "name" => e.Renamed(), _ => e.Revision(way == "relax" ? "relax" : "status"),
        };
        if (way == "status on a queue")
        {
            JsonObject entry = body["changes"]!["repositories"]![0]!.AsObject();
            Assert.True(entry.Remove("mergeQueue") && entry.Remove("queueChecks"));
        }
        string product = e.Product;

        OperatorRecordResponse refused = RefusedWithoutATrace(e, () => e.RecordProduct(body, product, by));
        e.Follow(refused, relax: way == "relax", own: early ? e.Conversion() : body);

        Assert.NotEqual(product, e.Product);
        OperatorRecordResponse next = e.Record("The next decision");
        if (early || way == "convert") Assert.Equal("refused", next.Status);
        else AssertCompleted(next);
        if (way != "status") return;

        // The host now blocks a later revision, and this operator has no verified presence for its review.
        e.UpdateMain();
        body = e.Renamed();
        e.Follow(RefusedWithoutATrace(e, () => e.RecordProduct(body, e.Product)), own: body);
        AssertCompleted(e.Record("A decision after it"));
    }

    // An estate that works with the status on a queue relaxes it later. Its entry names the queue's job, which then has to go.
    [Fact]
    public void ALaterRelaxationOnAQueueIsToldToTakeTheJobOut()
    {
        using var e = new Env(queue: true, presence: true);
        e.Upgrade();
        e.Convert();
        e.Follow(RefusedWithoutATrace(e, () => e.Record("First decision")));
        AssertCompleted(e.Record("First decision"));
        e.UpdateMain();
        e.RelaxationDecision();
        e.Host.Rules = ["check"];
        Assert.True(e.LandByHand("work/decision"));
        JsonObject body = e.Revision("relax");
        body["changes"]!["repositories"]![0]!["requiredChecks"] = new JsonArray("check");

        OperatorRecordResponse refused = RefusedWithoutATrace(e, () => e.RecordProduct(body, e.Product));
        OperatorRecordRefusals.AssertProduct(refused, e.Product, e.By, change: OperatorRecordRefusals.QueueNeedsRelaxed + "\n" + OperatorRecordRefusals.WithoutQueue, host: false);
        e.Follow(refused, relax: true, own: body);

        AssertCompleted(e.Record("Second decision"));
    }

    // What began before the early refusal goes on as it did: the same answers at its merge, also after its settings are corrected, and the
    // same end. A policy that is not asked before a merge's intent stands for the earlier runtime.
    [Fact]
    public void AnActionThatStoppedAtItsMergeKeepsItsAnswersAndItsEndAfterItsSettingsAreCorrected()
    {
        using var e = new Env();
        e.Upgrade();
        e.Convert();
        e.AskOnlyAtTheMerge(true);
        OperatorRecordResponse stopped = e.Record("The stopped decision");
        Assert.Equal(("stopped", MissingAtTheMerge), (stopped.Status, stopped.Message));
        e.AskOnlyAtTheMerge(false);

        string resume = $"vericairn operator record decision --by {e.By} --body - --reconciliation <explanation>";
        OperatorRecordResponse again = e.Record("The stopped decision");
        Assert.Equal(("stopped", "The earlier failure needs an explicit reconciliation before retrying.", "Resolve the known failure, then " + resume),
            (again.Status, again.Message, again.NextStep));
        AssertStillStops("Try the merge again.");
        OperatorUnfinishedAction shown = Assert.IsType<OperatorUnfinishedAction>(e.Service.OperatorUnfinished().Action);
        Assert.Equal(("merge-failed", $"decision {stopped.Record!.Id}, open as pull request {stopped.Change!.PullRequest}, whose merge failed"), (shown.Stage, shown.Summary));
        Assert.StartsWith("Resolve the merge failure, then rerun vericairn operator record decision ", shown.NextStep, StringComparison.Ordinal);
        OperatorRecordResponse another = e.Record("Another decision");
        Assert.Equal(("refused", $"An earlier operator action is unfinished: {shown.Summary}.", shown.NextStep), (another.Status, another.Message, another.NextStep));

        // The settings are corrected on the target branch. The action keeps those that it began with, on its own branch.
        e.Git("checkout", "main");
        e.NewProduct(e.Revision("status"));
        Assert.True(e.LandByHand("work/settings"));
        e.RequireStatus();
        OperatorRecordResponse fromMain = e.Record("The stopped decision");
        Assert.Equal(("refused", $"An earlier operator action is unfinished: {shown.Summary}; its signed record is missing from this clone."), (fromMain.Status, fromMain.Message));
        e.Git("checkout", stopped.Branch!);
        AssertStillStops("The declaration now names the status.");

        OperatorRecordResponse ended = e.Service.OperatorAbandon(new(e.By, shown.Identity, "Its settings changed."));
        Assert.Equal("abandoned", ended.Status);
        e.Git("checkout", "main");
        AssertCompleted(e.Record("A new decision"));

        void AssertStillStops(string reconciliation)
        {
            OperatorRecordResponse retried = e.Record("The stopped decision", reconciliation);
            Assert.Equal(("stopped", MissingAtTheMerge, "Resolve the known failure, then " + resume, stopped.Record!.Id),
                (retried.Status, retried.Message, retried.NextStep, retried.Record?.Id));
        }
    }

    [Theory]
    [InlineData("status", false)]
    [InlineData("relax", false)]
    [InlineData("status", true)]
    public void TheUpgradesRequestNamesTheSecondRevisionAndOneBranchLandsBoth(string way, bool hostRequiresTheStatus)
    {
        using var e = new Env(presence: hostRequiresTheStatus);
        if (hostRequiresTheStatus) e.RequireStatus();
        RecordEnvelope request = e.Upgrade(land: false);
        Assert.Equal("Copy the pinned product revision's body and replace its changes value with the draft here. Name the repository key and choose its role. "
            + "Review the resulting body and sign it with the command below. A list entry has stricter defaults: where the converted entry does not meet them, sign one more "
            + "product revision in the same pull request, after every conversion, that meets or relaxes them (docs/changes.md#revise-the-product-that-holds-the-settings-097). "
            + "Close this request after the conversion is recorded.", EstateModel.BodyString(request, "recommendation"));
        e.SignRequested(request);
        e.NewProduct(e.Revision(way));
        WriteOutcome closed = e.Service.OperatorRequestDone(request.Id, new(e.By));
        Assert.True(closed.Ok, closed.Problem?.Message);
        string main = e.Git("rev-parse", "main");
        string head = e.CommitNew("work/upgrade");
        Assert.Equal(!hostRequiresTheStatus, e.LandHead("work/upgrade"));
        if (hostRequiresTheStatus)
        {
            // The guide's route for such a host carries the upgrade, the conversion and the revision with their review.
            AssertCompleted(e.RecordRangeReview(main, head));
            e.UpdateMain();
        }
        else if (way == "status")
        {
            e.RequireStatus();
        }

        AssertCompleted(e.Record("First decision"));
        Assert.Equal(0, e.Service.Validate().Errors);
    }
}
