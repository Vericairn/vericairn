// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using static Vericairn.Runtime.Tests.OperatorRecordSettingsRoute;
using static Vericairn.Runtime.Tests.OperatorRecordSettingsRouteTests;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// FIX-273: the entry declares a merge queue, with or without its job, and the target has one or none. Each way that the refusal names says what
/// becomes of the queue. <see cref="OperatorRecordSettingsRouteTests"/> has the ways of an entry that declares none.
/// </summary>
public sealed class OperatorRecordDeclaredQueueRouteTests
{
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
}
