// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

public sealed class ChangesMergeRecoveryTests
{
    [Theory]
    [InlineData("queued-interrupted")]
    [InlineData("queued-older-receipt")]
    [InlineData("queued-older-empty-inventory")]
    [InlineData("queued-older-incomplete-inventory")]
    [InlineData("direct-interrupted")]
    [InlineData("direct-older-empty-inventory")]
    public void ObservingARetryRecoversTheEarlierDispatchEvidence(string scenario)
    {
        using var f = new Fixture();
        f.SeedPull();
        bool queued = scenario.StartsWith("queued", StringComparison.Ordinal);
        f.Provider.Memory.QueueRequired = queued;
        if (!queued) f.Provider.AfterEffect = () => throw new IOException("The merge receipt was lost.");
        ChangeResponse original = f.Service.ChangesMerge(f.Merge);
        var observe = new ChangesObserveRequest(original.Operation!.Id, f.Estate.OperatorId);
        ChangeResponse earlier;
        if (queued)
        {
            Assert.Equal(("dispatched", "queued"), (original.Status, original.CheckStatus));
            f.Provider.Memory.SettleQueue("Example/widget", "1", "removed", "MANUAL");
            earlier = f.Service.ChangesObserve(observe);
            Assert.Equal("known-failure", earlier.Status);
        }
        else
        {
            Assert.Equal("uncertain", original.Status);
            earlier = f.Service.ChangesObserve(observe with { Cancel = "The host had yet to report a merge." });
            Assert.Equal("canceled", earlier.Status);
        }

        var stop = new OperationCanceledException("The process was interrupted before its retry could read the host.");
        f.Provider.BeforeRead = () => throw stop;
        Assert.Same(stop, Assert.Throws<OperationCanceledException>(() =>
            f.Service.ChangesMerge(f.Merge with { Reconciliation = "The earlier attempt was reconciled." })));
        RecordEnvelope interrupted = f.Current("change-merge");
        Assert.Equal("uncertain", EstateModel.BodyString(interrupted, "status"));
        Assert.Equal(earlier.Operation!.Id, interrupted.Supersedes);
        if (scenario == "queued-older-receipt")
        {
            // An older runtime could settle a pre-dispatch refusal without retaining the original dispatch's checks.
            JsonObject legacy = JsonNode.Parse(interrupted.Body.GetRawText())!.AsObject();
            legacy["status"] = "known-failure";
            legacy["checks"] = new JsonArray();
            legacy["evidence"] = new JsonArray();
            legacy["observed"] = new JsonObject { ["summary"] = "No retry was sent.", ["at"] = interrupted.At };
            WriteOutcome saved = f.Service.NewRecord(new("operation", f.Estate.OperatorId, JsonSerializer.SerializeToElement(legacy),
                "product:" + f.Product, interrupted.Id));
            Assert.True(saved.Ok, saved.Problem?.Message);
        }
        if (scenario.EndsWith("-inventory", StringComparison.Ordinal))
        {
            // An older retry could write an uncertain settlement with the old head's freshly read, incomplete checks.
            JsonObject legacy = JsonNode.Parse(interrupted.Body.GetRawText())!.AsObject();
            legacy["checks"] = new JsonArray();
            if (scenario == "queued-older-incomplete-inventory")
            {
                legacy["checks"]!.AsArray().Add(new JsonObject
                {
                    ["name"] = Required[0], ["head"] = Head, ["status"] = "in_progress",
                });
            }
            WriteOutcome saved = f.Service.NewRecord(new("operation", f.Estate.OperatorId, JsonSerializer.SerializeToElement(legacy),
                "product:" + f.Product, interrupted.Id));
            Assert.True(saved.Ok, saved.Problem?.Message);
        }

        f.Reopen();
        f.Provider.BeforeRead = null;
        f.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", Head, "merged", Merged, []));
        ChangeResponse found = f.Service.ChangesObserve(observe with { Operation = earlier.Operation.Id });

        Assert.True(found.Ok, found.Message);
        Assert.Equal((original.Identity, "observed-success", "passed", Merged), (found.Identity, found.Status, found.CheckStatus, found.MergeCommit));
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope settled = model.ById[found.Operation!.Id];
        RecordEnvelope dispatch = Assert.Single(model.Chain(settled).Select(id => model.ById[id]),
            revision => EstateModel.BodyString(revision, "status") == "dispatched");
        Assert.True(JsonElement.DeepEquals(dispatch.Body.GetProperty("checks"), settled.Body.GetProperty("checks")));
        Assert.True(JsonElement.DeepEquals(dispatch.Body.GetProperty("evidence"), settled.Body.GetProperty("evidence")));
        Assert.Equal(Merged, f.Provider.ObservedTarget);
        Assert.Equal(1, f.Provider.Memory.Effects);
        Assert.Equal(0, f.Service.Validate().Errors);
    }
}
