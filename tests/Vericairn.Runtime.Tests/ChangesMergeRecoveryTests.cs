// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using static Vericairn.Runtime.Tests.CheckedChangeMessageSettingsTests;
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
    [InlineData("direct-refused")]
    [InlineData("direct-older-empty-inventory")]
    public void ObservingARetryRecoversTheEarlierDispatchEvidence(string scenario)
    {
        bool trailerApproved = scenario is "queued-interrupted" or "direct-interrupted" or "direct-refused";
        using var f = new Fixture(provider: trailerApproved ? new TargetAuditTests.AuditProvider() : null);
        bool queued = scenario.StartsWith("queued", StringComparison.Ordinal);
        string product = f.Product;
        string? decision = null;
        if (trailerApproved)
        {
            using var signing = new CommitMessageTests.Signing(f.Estate);
            (product, decision) = PushWithTrailerApproval(f, signing, queued);
        }
        else
        {
            f.SeedPull();
            f.Provider.Memory.QueueRequired = queued;
        }
        if (!queued) f.Provider.AfterEffect = () => throw new IOException("The merge receipt was lost.");
        var request = f.Merge with { Product = product };
        ChangeResponse original = f.Service.ChangesMerge(request);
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

        string earlierId = earlier.Operation!.Id;
        var retry = request with { Reconciliation = "The earlier attempt was reconciled." };
        bool retryRefused = scenario == "direct-refused";
        if (retryRefused)
        {
            Assert.Equal("merged", f.Provider.Memory.Observe("Example/widget", "1")?.State);
            ChangeResponse refused = f.Service.ChangesMerge(retry);
            Assert.False(refused.Ok, refused.Message);
            Assert.Equal("known-failure", refused.Status);
        }
        else
        {
            var stop = new OperationCanceledException("The process was interrupted before its retry could read the host.");
            f.Provider.BeforeRead = () => throw stop;
            Assert.Same(stop, Assert.Throws<OperationCanceledException>(() => f.Service.ChangesMerge(retry)));
        }
        RecordEnvelope attempt = f.Current("change-merge");
        Assert.Equal(retryRefused ? "known-failure" : "uncertain", EstateModel.BodyString(attempt, "status"));
        if (!retryRefused) Assert.Equal(earlierId, attempt.Supersedes);
        if (scenario == "queued-older-receipt")
        {
            // An older runtime could settle a pre-dispatch refusal without retaining the original dispatch's checks.
            JsonObject legacy = JsonNode.Parse(attempt.Body.GetRawText())!.AsObject();
            legacy["status"] = "known-failure";
            legacy["checks"] = new JsonArray();
            legacy["evidence"] = new JsonArray();
            legacy["observed"] = new JsonObject { ["summary"] = "No retry was sent.", ["at"] = attempt.At };
            WriteOutcome saved = f.Service.NewRecord(new("operation", f.Estate.OperatorId, JsonSerializer.SerializeToElement(legacy),
                "product:" + f.Product, attempt.Id));
            Assert.True(saved.Ok, saved.Problem?.Message);
        }
        if (scenario.EndsWith("-inventory", StringComparison.Ordinal))
        {
            // An older retry could write an uncertain settlement with the old head's freshly read, incomplete checks.
            JsonObject legacy = JsonNode.Parse(attempt.Body.GetRawText())!.AsObject();
            legacy["checks"] = new JsonArray();
            if (scenario == "queued-older-incomplete-inventory")
            {
                legacy["checks"]!.AsArray().Add(new JsonObject
                {
                    ["name"] = Required[0], ["head"] = Head, ["status"] = "in_progress",
                });
            }
            WriteOutcome saved = f.Service.NewRecord(new("operation", f.Estate.OperatorId, JsonSerializer.SerializeToElement(legacy),
                "product:" + f.Product, attempt.Id));
            Assert.True(saved.Ok, saved.Problem?.Message);
        }

        f.Reopen();
        f.Provider.BeforeRead = null;
        f.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", Head, "merged", Merged, []));
        if (queued && decision is not null)
            f.Provider.Memory.SetQueuedTarget("Example/widget", new("main", Merged,
                [.. Checks(Merged), new ChangeCheck(CheckedPushStatus.QueueCheck, Merged, "completed", "success")]));
        ChangeResponse found = f.Service.ChangesObserve(observe with { Operation = earlierId });

        Assert.True(found.Ok, found.Message);
        Assert.Equal((original.Identity, "observed-success", "passed", Merged), (found.Identity, found.Status, found.CheckStatus, found.MergeCommit));
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope settled = model.ById[found.Operation!.Id];
        if (retryRefused) Assert.Contains(earlierId, model.Chain(attempt));
        RecordEnvelope dispatch = Assert.Single(model.Chain(settled).Select(id => model.ById[id]),
            revision => EstateModel.BodyString(revision, "status") == "dispatched");
        Assert.True(JsonElement.DeepEquals(dispatch.Body.GetProperty("checks"), settled.Body.GetProperty("checks")));
        Assert.True(JsonElement.DeepEquals(dispatch.Body.GetProperty("evidence"), settled.Body.GetProperty("evidence")));
        Assert.Equal(Merged, f.Provider.ObservedTarget);
        Assert.Equal(1, f.Provider.Memory.Effects);
        Assert.Equal(0, f.Service.Validate().Errors);
        if (decision is not null)
        {
            AssertTrailerApproval(dispatch, decision);
            AssertTrailerApproval(settled, decision);
            AssertTrailerApproval(model.ById[found.Observation!.Id], decision);
            AssertTrailerApprovalOnLanding(model, decision, attempt.Id);
            RecordEnvelope audit = model.ById[Assert.IsType<RecordWritten>(found.Audit).Id];
            Assert.Equal(settled.Reference, audit.Subject);
            Assert.Equal("target-history", audit.Body.GetProperty("target").GetProperty("observation").GetString());
            Assert.Equal(Merged, audit.Body.GetProperty("target").GetProperty("through").GetString());
            Assert.Equal("observed-success", EstateModel.BodyString(audit, "status"));
            Assert.Null(found.AuditAsk);
            AssertTrailerApproval(audit, decision);
            string[] dispatchTrailer = TrailerEvidence(dispatch);
            Assert.Equal(2, dispatchTrailer.Length);
            Assert.Equal(dispatchTrailer, TrailerEvidence(model.ById[found.Observation.Id]));
            Assert.Equal(dispatchTrailer, TrailerEvidence(audit));
        }

        static string[] TrailerEvidence(RecordEnvelope operation) =>
            [.. operation.Body.GetProperty("evidence").EnumerateArray()
                .Where(row => row.TryGetProperty("location", out JsonElement location) && location.ValueEquals("settings.messages.trailer"))
                .Select(row => row.GetProperty("summary").GetString()!)];
    }
}
