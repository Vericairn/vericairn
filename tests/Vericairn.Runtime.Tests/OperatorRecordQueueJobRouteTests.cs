// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Runtime.Providers;
using static Vericairn.Runtime.Tests.OperatorRecordSettingsRoute;
using static Vericairn.Runtime.Tests.OperatorRecordSettingsRouteTests;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// FIX-273: the merge queue's job, whose workflow a person adds from the guide: what the workflow policy asks for beside it, and how a record
/// that met a missing job or a missing queue at its merge comes to its end.
/// </summary>
public sealed class OperatorRecordQueueJobRouteTests
{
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
}
