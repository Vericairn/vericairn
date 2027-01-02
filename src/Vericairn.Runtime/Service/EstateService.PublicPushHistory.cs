// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private sealed record HistoryReceipt(RecordEnvelope Operation, string Digest, bool Passed);

    // A push to a public repository needs one completed scan of its whole history on record. Neither that scan's findings nor refs that the
    // host shows later hold a push here. The scan of the push itself covers every commit that the target does not hold, each time.
    private static Problem? UnscannedPublicPush(EstateModel model, RecordEnvelope repository, string provider, string destination,
        string selection, string again = "push again")
    {
        if (EstateModel.BodyString(repository, "visibility") != "public"
            || CompletedHistoryScans(model, ChangeCloneResources(model, repository), provider, destination).Count > 0) return null;
        return new(PublicUnscanned, "This repository is public, and no completed scan of its whole history is on record. "
            + $"Run {HistoryScanCommand(model, selection)}, then {again}. One completed scan is enough, whatever it finds.", []);
    }

    // The same judgment of the declared repository, for a push or for the operator record that would make it.
    private static Problem? UnscannedPublicPush(EstateModel model, ChangeConfiguration configuration, bool operatorRecord) =>
        UnscannedPublicPush(model, configuration.EffectiveRepository, configuration.Provider.Provider, configuration.Destination,
            $"--repository {configuration.Declaration.Key} --product {configuration.Product.Id}", operatorRecord ? "run the same operator record command again" : "push again");

    private static string HistoryScanCommand(EstateModel model, string selection) =>
        $"vericairn changes scan --history {selection} --by {model.RootOperator ?? "<principal-id>"}";

    // The signed scans that read this exact repository whole, at the location it is recorded at. An incomplete scan read only a part.
    private static List<HistoryReceipt> CompletedHistoryScans(EstateModel model, IReadOnlyList<string> lineage,
        string provider, string destination)
    {
        var completed = new List<HistoryReceipt>();
        foreach (RecordEnvelope scan in model.Current("operation"))
        {
            if (EstateModel.BodyString(scan, "action") != ChangeOperationRules.HistoryScan
                || !MatchesRepository(model, scan, lineage, provider, destination)
                || !scan.Body.TryGetProperty("scan", out JsonElement evidence) || evidence.ValueKind != JsonValueKind.Object
                || !evidence.TryGetProperty("findingCount", out JsonElement count)
                || count.ValueKind != JsonValueKind.Number || !count.TryGetInt32(out int findings)
                || ChangeText(evidence, "refsDigest") is not string digest || !ContentHash.IsValid(digest)
                || !SignatureChecks.IsAuthentic(model, scan))
                continue;
            bool? passed = (EstateModel.BodyString(scan, "status"), ChangeText(evidence, "verdict"), findings) switch
            {
                ("observed-success", "passed", 0) => true,
                ("known-failure", "findings", > 0) => false,
                _ => null,
            };
            if (passed is { } outcome) completed.Add(new(scan, digest, outcome));
        }
        return completed;
    }

    // Publication alone compares the refs that the host shows now, and only with scans that passed.
    private RecordEnvelope? ObserveMatchingHistoryReceipt(IEnumerable<HistoryReceipt> completed, string remote)
    {
        HistoryReceipt[] passing = [.. completed.Where(receipt => receipt.Passed)];
        if (passing.Length == 0 || Providers.PushAdapter is not IRepositoryHistoryAdapter history) return null;
        try
        {
            string digest = history.ObserveHistory(remote);
            return passing.LastOrDefault(receipt => receipt.Digest == digest)?.Operation;
        }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException
            or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool MatchesRepository(EstateModel model, RecordEnvelope operation, IReadOnlyList<string> lineage,
        string provider, string destination) => EstateModel.BodyString(operation, "provider") == provider
        && operation.Body.TryGetProperty("target", out JsonElement target) && ChangeText(target, "destination") == destination
        && ChangeText(target, "repository") is { } id && lineage.Contains(id)
        && model.ById[id].ComputedHash == ChangeText(target, "repositoryHash");
}
