// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Model;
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
