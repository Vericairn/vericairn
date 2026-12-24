// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using static Vericairn.Runtime.Tests.OperatorRecordSettingsRoute;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// FIX-273: a record that its merge could not pass is refused before its first signature, and whoever does only what the refusal says, on
/// their own kind of host, comes to a completed record. <see cref="Env.Follow"/> reads the words and adds nothing to them.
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
    [InlineData("relax", "plain, and requires the status")]
    public void TheRefusalsWordsAloneLeadToACompletedRecord(string way, string host)
    {
        using var e = new Env(queue: host.StartsWith("queue", StringComparison.Ordinal), presence: true);
        if (host.EndsWith("met", StringComparison.Ordinal))
        {
            AssertCompleted(e.Record("A record on 0.9.6"));
            e.UpdateMain();
        }
        e.Upgrade();
        e.Convert();
        if (host.EndsWith("requires the status", StringComparison.Ordinal)) e.RequireStatus();
        e.Host.Squashes = host.EndsWith("squash", StringComparison.Ordinal);

        OperatorRecordResponse refused = RefusedWithoutATrace(e, () => e.Record("First decision"));
        e.Follow(refused, relax: way == "relax");

        AssertCompleted(e.Record("First decision"));
        Assert.Equal(0, e.Service.Validate().Errors);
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
        e.RequireStatus();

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
