// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Packs.Software;

internal static class SoftwareRepositoryPublication
{
    private static readonly RepositoryHistoryPolicy History = new(
        "The scan excludes objects unreachable from advertised refs, pull-request, issue and discussion text, release assets, Actions logs and artifacts, and the wiki. Review those on the host before changing its visibility.",
        HistoryMessageFindings);

    private static readonly RecordWriteRequirement HistoryScanWrite = new(
        EstateService.IsHistoryScanWrite,
        new("change.history-scan", "Record a repository history scan with vericairn changes scan --history.", []),
        new("change.history-scan", "A history scan requires an admitted signing device held by this runtime.", []));

    private static readonly RecordWriteRequirement CheckedPushReceiptWrite = new(
        EstateService.IsCheckedPushReceiptWrite,
        new("change.history-scan", "Only checked dispatch can record the first push's whole-history receipt.", []),
        new("change.history-scan", "The first checked push requires an admitted signing device held by this runtime.", []));

    private static readonly RecordWriteJudgment PublicationWrite = new(RepositoryPublication.HostWriteContract,
        record => record.Type is "resource" or "operator-request" or "operator-request-close", JudgePublication);

    internal static void Register(ProviderRegistry registry) =>
        registry.RegisterRepositoryHistory(History, HistoryScanWrite, CheckedPushReceiptWrite, PublicationWrite);

    private static Problem? JudgePublication(EstateService runtime, EstateModel current, EstateModel proposed, RecordEnvelope record)
    {
        if (RepositoryPublication.IsRequest(record) && record.Supersedes is null
            && (!current.ById.TryGetValue(record.Subject!.Id, out RecordEnvelope? requested) || !current.IsCurrent(requested)
                || PublicationDestination(runtime, current, requested) is not { } intended
                || intended.Name != EstateModel.BodyString(record, "destination")))
            return new("operator-request.repository-publication", "Request publication of the current repository resource at its declared host destination.", []);

        if (RepositoryPublication.PreviousToPublic(proposed, record) is { } previous)
        {
            if (!current.ById.ContainsKey(previous.Id) || !current.IsCurrent(previous) || !RepositoryPublication.SameLocation(previous, record)
                || PublicationDestination(runtime, current, previous) is not { } destination)
                return Unscanned();

            if (runtime.MatchingPublicationHistoryReceipt(current, previous, destination) is null)
                return Unscanned();
        }

        if (EstateModel.BodyString(record, "outcome") == "done" && RepositoryPublication.RequestForClose(current, record) is { } request)
        {
            RecordEnvelope? resource = RepositoryPublication.PublicResource(proposed, request);
            if (resource is null || !current.ById.ContainsKey(resource.Id) || !current.IsCurrent(resource)
                || !record.Body.TryGetProperty(RepositoryPublication.ProofField, out JsonElement proof)
                || Text(proof, "repository") != resource.Id || Text(proof, "repositoryHash") != resource.ComputedHash
                || PublicationDestination(runtime, current, resource) is not { } destination
                || destination.Name != EstateModel.BodyString(request, "destination")
                || destination.Provider is not { } provider
                || ChangeVisibility.Observe(provider, destination.Name, recordedPublic: true).Host != RepositoryVisibility.Public)
            {
                return new("change.visibility-mismatch",
                    "Keep the request open until the repository is recorded public and its provider confirms public visibility at the requested destination.", []);
            }
        }

        return null;

        static Problem Unscanned() => new("change.public-unscanned",
            "The repository needs a passing signed history scan of its current advertised refs. Run changes scan --history for this repository before recording public visibility.", []);
    }

    private static EstateService.HistoryDestination? PublicationDestination(EstateService runtime, EstateModel model,
        RecordEnvelope repository)
    {
        try { return runtime.RepositoryHistoryDestination(model, repository); }
        catch (ProviderRefusedException) { return null; }
    }

    private static int HistoryMessageFindings(EstateModel model, IReadOnlyList<PushedCommit> commits)
    {
        // A publication scan checks all blocked terms, with no warnings or required-trailer exemptions, and the active holds' keys.
        CommitMessages.Settings settings = CommitMessages.In(model, DateTimeOffset.UtcNow) with { Level = CommitMessages.Warn, Trailers = [] };
        IReadOnlyList<DisclosureHolds.Hold> holds = [.. DisclosureHolds.Active(model).Select(hold => hold with { Phrases = [] })];
        return commits.Count(commit => DisclosureHolds.Disclosed(holds, commit.Message) is not null
            || CommitMessages.Check(settings, [(commit.Commit, commit.Message)], trailers: false).Warnings.Count > 0);
    }

    private static string? Text(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement text)
        && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
}
