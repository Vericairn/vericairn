// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private const string FirstPushReceiptSummary =
        "Passing whole-history scan of the advertised repository refs before the first public checked push.";
    private const string FirstPushObservationSummary = "Post-dispatch observation of this public push's exact head.";

    private sealed record HistoryReceipt(RecordEnvelope Operation, string Digest);

    private Problem? FirstPublicPushProblem(EstateModel model, RecordEnvelope repository, string provider, string destination,
        string selection, string remote, out RecordEnvelope? receipt, bool guarded = false, bool hostPublic = false, bool onlyDeletes = false)
    {
        receipt = null;
        if (!hostPublic && EstateModel.BodyString(repository, "visibility") != "public") return null;

        IReadOnlyList<string> lineage = ChangeCloneResources(model, repository);
        IReadOnlyList<HistoryReceipt> passing = PassingHistoryReceipts(model, lineage, provider, destination);
        if (WasScannedBeforeFirstPublication(model, lineage, passing)
            || HasObservedFirstPublicPush(model, lineage, provider, destination, passing)) return null;
        receipt = ObserveMatchingHistoryReceipt(passing, () => remote, guarded);
        if (receipt is not null) return null;
        string next = runAdmission.IsEstateRepository(model, repository)
            ? "A checked push through operator record with a recorded observed success establishes the first push."
            : "In 0.9.7 each guarded push needs a new scan for this repository until it can record a checked push.";
        // The scan reads the refs that exist. A finding on a ref that this push would delete could otherwise never be cleared.
        string scan = $"vericairn changes scan --history {selection} --by {model.RootOperator ?? "<principal-id>"}";
        string way = onlyDeletes
            ? $"The scan reads every ref that exists, including each branch or tag that this push would delete. Delete it at the host, then run {scan}."
            : $"Run {scan}.";
        return new(PublicUnscanned,
            $"A passing whole-history scan receipt matching the repository's current advertised refs is required. {way} {next}", []);
    }

    // Only the protected scan operation pins a revision it observed while nonpublic. Once that lineage first
    // became public through the write gate, ref movement does not bring it into the already-public cohort.
    private static bool WasScannedBeforeFirstPublication(EstateModel model, IReadOnlyList<string> lineage, IReadOnlyList<HistoryReceipt> passing)
    {
        if (passing.Count == 0) return false;
        HashSet<string> nonpublic = lineage.Reverse().TakeWhile(id => EstateModel.BodyString(model.ById[id], "visibility") != "public")
            .ToHashSet(StringComparer.Ordinal);
        return passing.Any(receipt =>
        {
            JsonElement target = receipt.Operation.Body.GetProperty("target");
            return ChangeText(target, ChangeOperationRules.ScanRepository) is { } id && nonpublic.Contains(id)
                && model.ById[id].ComputedHash == ChangeText(target, ChangeOperationRules.ScanRepositoryHash);
        });
    }

    private static List<HistoryReceipt> PassingHistoryReceipts(EstateModel model, IReadOnlyList<string> lineage,
        string provider, string destination)
    {
        var passing = new List<HistoryReceipt>();
        foreach (RecordEnvelope scan in model.Current("operation"))
        {
            if (EstateModel.BodyString(scan, "action") != ChangeOperationRules.HistoryScan
                || EstateModel.BodyString(scan, "status") != "observed-success"
                || !MatchesRepository(model, scan, lineage, provider, destination)
                || !scan.Body.TryGetProperty("scan", out JsonElement evidence) || evidence.ValueKind != JsonValueKind.Object
                || ChangeText(evidence, "verdict") != "passed" || !evidence.TryGetProperty("findingCount", out JsonElement count)
                || count.ValueKind != JsonValueKind.Number || !count.TryGetInt32(out int findings) || findings != 0
                || ChangeText(evidence, "refsDigest") is not string digest || !ContentHash.IsValid(digest)
                || !SignatureChecks.IsAuthentic(model, scan))
                continue;
            passing.Add(new(scan, digest));
        }
        return passing;
    }

    private RecordEnvelope? ObserveMatchingHistoryReceipt(IReadOnlyList<HistoryReceipt> passing, Func<string> remote, bool guarded = false)
    {
        if (passing.Count == 0 || Providers.PushAdapter is not IRepositoryHistoryAdapter history) return null;
        try
        {
            string address = remote();
            string digest = guarded ? history.ObserveGuardHistory(address) : history.ObserveHistory(address);
            return passing.LastOrDefault(receipt => receipt.Digest == digest)?.Operation;
        }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException
            or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // A checked dispatch pins the scan it compared before transport, and its outcome pins the observation linked to that attempt.
    // Older runtimes did not make those pins. Local clone state and the current advertised refs cannot establish an observed push.
    private static bool HasObservedFirstPublicPush(EstateModel model, IReadOnlyList<string> lineage, string provider, string destination,
        IReadOnlyList<HistoryReceipt> passing)
    {
        if (passing.Count == 0) return false;
        foreach (RecordEnvelope push in model.Current("operation"))
        {
            if (EstateModel.BodyString(push, "action") != "change-push"
                || EstateModel.BodyString(push, "status") != "observed-success"
                || EvidencePin(push.Body, FirstPushReceiptSummary) is not { } scan
                || !passing.Any(receipt => receipt.Operation.Id == scan.Id && receipt.Operation.ComputedHash == scan.Hash)
                || !MatchesRepository(model, push, lineage, provider, destination)
                || EvidencePin(push.Body, FirstPushObservationSummary) is not { } observed
                || model.ById.GetValueOrDefault(observed.Id) is not { } observation || observation.ComputedHash != observed.Hash
                || EstateModel.BodyString(observation, "action") != "change-observe"
                || EstateModel.BodyString(observation, "status") != "observed-success"
                || !MatchesRepository(model, observation, lineage, provider, destination)
                || !SignatureChecks.IsAuthentic(model, push) || !SignatureChecks.IsAuthentic(model, observation))
                continue;

            JsonElement facts = observation.Body.GetProperty("target");
            JsonElement target = push.Body.GetProperty("target");
            string? head = ChangeText(target, "head");
            if (ChangeText(facts, "observation") != "push-head" || ChangeText(facts, "state") != "present"
                || head is null || ChangeText(facts, "head") != head || ChangeText(facts, "remoteObserved") != head
                || ChangeText(facts, "operation") is not { } attemptId
                || observation.Subject is not { Type: "operation" } subject || subject.Id != attemptId)
                continue;

            IReadOnlyList<string> chain = model.Chain(push);
            if (attemptId == push.Id || !chain.Contains(attemptId)
                || subject.Hash is { } hash && model.ById[attemptId].ComputedHash != hash)
                continue;
            RecordEnvelope? dispatch = chain.Select(id => model.ById[id])
                .LastOrDefault(revision => EstateModel.BodyString(revision, "status") == "dispatched");
            if (dispatch is not null && model.Chain(model.ById[attemptId]).Contains(dispatch.Id)
                && EvidencePin(dispatch.Body, FirstPushReceiptSummary) == scan
                && SignatureChecks.IsAuthentic(model, dispatch))
                return true;
        }
        return false;
    }

    private static bool MatchesRepository(EstateModel model, RecordEnvelope operation, IReadOnlyList<string> lineage,
        string provider, string destination) => EstateModel.BodyString(operation, "provider") == provider
        && operation.Body.TryGetProperty("target", out JsonElement target) && ChangeText(target, "destination") == destination
        && ChangeText(target, "repository") is { } id && lineage.Contains(id)
        && model.ById[id].ComputedHash == ChangeText(target, "repositoryHash");

    private static bool HasFirstPushReceiptEvidence(JsonElement body) =>
        body.TryGetProperty("evidence", out JsonElement evidence) && evidence.ValueKind == JsonValueKind.Array
        && evidence.EnumerateArray().Any(item => ChangeText(item, "summary") is FirstPushReceiptSummary or FirstPushObservationSummary);

    private static (string Id, string Hash)? EvidencePin(JsonElement body, string summary)
    {
        if (!body.TryGetProperty("evidence", out JsonElement evidence) || evidence.ValueKind != JsonValueKind.Array) return null;
        foreach (JsonElement item in evidence.EnumerateArray())
            if (ChangeText(item, "summary") == summary && ChangeText(item, "location") is { } id && ChangeText(item, "hash") is { } hash)
                return (id, hash);
        return null;
    }

    private static void AddPublicPushEvidence(ChangeClaim claim, string summary, string id, string hash) =>
        claim.Body["evidence"]!.AsArray().Add(new JsonObject { ["summary"] = summary, ["location"] = id, ["hash"] = hash });

    private static void RecordFirstPublicPushObservation(ChangeClaim claim, RecordWritten observation)
    {
        if (HasFirstPushReceiptEvidence(EstateServiceValues.Element(claim.Body)))
            AddPublicPushEvidence(claim, FirstPushObservationSummary, observation.Id, observation.Hash);
    }
}
