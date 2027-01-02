// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using static Vericairn.Runtime.Tests.OperatorRecordSettingsRoute;
using static Vericairn.Runtime.Tests.OperatorRecordSettingsRouteTests;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// FIX-273: something comes before the revision that the refusal asks for, or holds it on its way: another product's conversion, the scan of a
/// public repository, or a host that already requires the status or the queue's job. The words lead through each to a completed record.
/// </summary>
public sealed class OperatorRecordHeldRevisionRouteTests
{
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
}
