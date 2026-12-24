// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    // Every step compares the same signed record, opening text, repository declaration, branch,
    // head and parent. The merge's pull request comes from the action's recorded opening.
    private sealed record OperatorReview(OperatorCommit Commit)
    {
        private string OpeningHash { get; } = ContentHash.Sha256(
            JsonSerializer.SerializeToUtf8Bytes(new { Commit.Title, Commit.Body }));

        private string Description => $"Push the pinned operator action, open its pull request with title \"{Commit.Title}\" "
            + $"and body \"{Commit.Body}\", and merge that pull request after its required checks pass.";

        internal void Pin(JsonObject intent)
        {
            intent["intent"] = Description;
            JsonNode target = intent["target"]!;
            target["operatorRecord"] = Commit.Record.Id;
            target["operatorRecordHash"] = Commit.Record.Hash;
            target["operatorOpeningHash"] = OpeningHash;
            target["branch"] = Commit.Branch;
            target["targetHead"] = Commit.Parent;
        }

        internal bool Matches(RecordEnvelope stop, ChangeConfiguration configuration)
        {
            JsonElement target = stop.Body.GetProperty("target");
            return EstateModel.BodyString(stop, "intent") == Description
                && ChangeText(target, "operatorRecord") == Commit.Record.Id
                && ChangeText(target, "operatorRecordHash") == Commit.Record.Hash
                && ChangeText(target, "operatorOpeningHash") == OpeningHash
                && ChangeText(target, "branch") == Commit.Branch
                && ChangeText(target, "targetHead") == Commit.Parent
                && ChangeText(target, "head") == Commit.Head
                && ChangeText(target, "productHash") == configuration.Product.ComputedHash
                && ChangeText(target, "repositoryHash") == configuration.Repository.ComputedHash
                && ChangeText(target, "declarationHash") == configuration.Declaration.Hash;
        }
    }

    private static bool OperatorReviewStop(RecordEnvelope record) => ChangeOperationRulesForRuntime(record)
        && OutwardExposure.IsStop(record) && ChangeText(RunExposure.Child(record.Body, "target"), "operatorRecord") is not null;

    private static bool WaitingForOperatorReview(RecordEnvelope current) =>
        current.Body.TryGetProperty("target", out JsonElement target) && ChangeText(target, "operatorRecord") is not null
        && EstateModel.BodyString(current, "status") is "not-started" or "known-failure"
        && EstateModel.BodyString(current, "dispatchedAt") is null;

    private static RecordEnvelope? OperatorChangePrior(EstateModel model, ChangeConfiguration configuration, string action, string name, string head)
    {
        string identity = ChangeIdentity(model, configuration, action, name, head);
        RecordEnvelope? current = model.Current("operation").FirstOrDefault(o => EstateModel.BodyString(o, "identity") == identity);
        if (current is null) return null;
        string replacement = ReplacementStopIdentity(identity, model.Chain(current)[0]);
        RecordEnvelope? stop = model.OfType("operation").FirstOrDefault(o => OperatorReviewStop(o)
            && EstateModel.BodyString(o, "identity") == replacement);
        return stop is null ? current : model.Latest(LatestChangeStop(model, identity, stop));
    }

    private RecordEnvelope? OperatorStopApproval(EstateModel model, RecordEnvelope stop, string by)
    {
        if (EstateModel.BodyString(model.Latest(stop), "status") == "canceled") return null;
        try { return RequireChangeStopApproval(model, stop, by); }
        catch (ProviderRefusedException) { return null; }
    }

    private RecordEnvelope? ReviewedOperatorAction(EstateModel model, ChangeClaim claim, OperatorReview review, JsonObject intent)
    {
        RecordEnvelope? stop = LatestOperatorReview(model, claim.Configuration, claim.By, review);
        if (stop is null || OperatorStopApproval(model, stop, claim.By) is not { } approval
            || WidenedOutwardExposure(stop, intent, retainEarlierFacts: false))
            return null;
        return approval;
    }

    private static RecordEnvelope? LatestOperatorReview(EstateModel model, ChangeConfiguration configuration, string by, OperatorReview review) =>
        model.OfType("operation").Where(o => OperatorReviewStop(o) && o.By == by && review.Matches(o, configuration))
            .OrderBy(o => o.At, StringComparer.Ordinal).ThenBy(o => o.Id, StringComparer.Ordinal).LastOrDefault();

    private static void RecordOperatorApproval(ChangeClaim claim, RecordEnvelope approval) =>
        claim.Body["evidence"]!.AsArray().Add(new JsonObject
        {
            ["summary"] = "The operator approved the exact push, opening and merge of the rendered action.",
            ["hash"] = approval.ComputedHash, ["location"] = approval.ExpectedPath,
        });
}
