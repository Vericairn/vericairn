// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private const string PublicUnscanned = "change.public-unscanned";

    private Problem? RepositoryPublicationProblem(EstateModel current, EstateModel proposed, RecordEnvelope record)
    {
        if (RepositoryPublication.IsRequest(record) && record.Supersedes is null
            && (!current.ById.TryGetValue(record.Subject!.Id, out RecordEnvelope? requested) || !current.IsCurrent(requested)
                || PublicationDestination(current, requested) is not { } intended
                || intended.Name != EstateModel.BodyString(record, "destination")))
            return new("operator-request.repository-publication", "Request publication of the current repository resource at its declared host destination.", []);

        if (record.Type == "resource" && EstateModel.BodyString(record, "kind") == "repository"
            && EstateModel.BodyString(record, "visibility") == "public"
            && record.Supersedes is { } supersedes && proposed.ById.GetValueOrDefault(supersedes) is { } previous
            && (EstateModel.BodyString(previous, "visibility") != "public" || EstateModel.BodyString(previous, "kind") != "repository"))
        {
            if (!current.ById.ContainsKey(previous.Id) || !current.IsCurrent(previous) || !RepositoryPublication.SameLocation(previous, record)
                || PublicationDestination(current, previous) is not { } destination
                || Providers.PushAdapter is not IRepositoryHistoryAdapter history)
                return Unscanned();

            IReadOnlyList<string> lineage = current.Chain(previous);
            var passing = new HashSet<string>(StringComparer.Ordinal);
            foreach (RecordEnvelope scan in current.Current("operation"))
            {
                if (EstateModel.BodyString(scan, "action") != ChangeOperationRules.HistoryScan
                    || EstateModel.BodyString(scan, "status") != "observed-success"
                    || EstateModel.BodyString(scan, "provider") != destination.Provider.Provider
                    || !scan.Body.TryGetProperty("target", out JsonElement target)
                    || ChangeText(target, "destination") != destination.Name
                    || ChangeText(target, "repository") is not string repository || !lineage.Contains(repository)
                    || !current.ById.TryGetValue(repository, out RecordEnvelope? observed)
                    || ChangeText(target, "repositoryHash") != observed.ComputedHash
                    || !RepositoryPublication.SameLocation(observed, previous)
                    || !scan.Body.TryGetProperty("scan", out JsonElement evidence) || evidence.ValueKind != JsonValueKind.Object
                    || ChangeText(evidence, "verdict") != "passed" || !evidence.TryGetProperty("findingCount", out JsonElement count)
                    || count.ValueKind != JsonValueKind.Number || !count.TryGetInt32(out int findings) || findings != 0
                    || ChangeText(evidence, "refsDigest") is not string digest || !ContentHash.IsValid(digest)
                    || !SignatureChecks.IsAuthentic(current, scan)) continue;
                passing.Add(digest);
            }

            if (passing.Count == 0) return Unscanned();
            try
            {
                string remote = destination.Provider.PushRemote(destination.Name);
                if (!passing.Contains(history.ObserveHistory(remote))) return Unscanned();
            }
            catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException
                or IOException or UnauthorizedAccessException)
            {
                return Unscanned();
            }
        }

        if (record.Type == "operator-request-close"
            && current.ById.GetValueOrDefault(record.Subject?.Id ?? "") is { } request && RepositoryPublication.IsRequest(request))
        {
            if (!SignatureChecks.IsAuthentic(proposed, record))
                return new("operator-request.repository-publication", "An admitted signing device must sign the repository publication outcome.", []);
            if (EstateModel.BodyString(record, "outcome") != "done") return null;
            RecordEnvelope? resource = RepositoryPublication.PublicResource(proposed, request);
            if (resource is null || !current.ById.ContainsKey(resource.Id) || !current.IsCurrent(resource)
                || !record.Body.TryGetProperty(RepositoryPublication.ProofField, out JsonElement proof)
                || ChangeText(proof, "repository") != resource.Id || ChangeText(proof, "repositoryHash") != resource.ComputedHash
                || PublicationDestination(current, resource) is not { } destination
                || destination.Name != EstateModel.BodyString(request, "destination")
                || ChangeVisibility.Observe(destination.Provider, destination.Name, recordedPublic: true).Host != RepositoryVisibility.Public)
            {
                return new("change.visibility-mismatch",
                    "Keep the request open until the repository is recorded public and its provider confirms public visibility at the requested destination.", []);
            }
        }

        return null;

        static Problem Unscanned() => new(PublicUnscanned,
            "The repository needs a passing signed history scan of its current advertised refs. Run changes scan --history for this repository before recording public visibility.", []);
    }

    private (IPullRequestProvider Provider, string Name)? PublicationDestination(EstateModel model, RecordEnvelope repository)
    {
        if (!repository.Body.TryGetProperty("location", out JsonElement location)) return null;
        IReadOnlyList<string> lineage = model.Chain(repository);
        ProductChangeDeclaration[] entries = [.. model.Current("product")
            .SelectMany(product => ProductChanges.Read(product.Body) ?? [])
            .Where(entry => lineage.Contains(entry.Repository))];
        if (entries.Length != 1 || Providers.PullRequests(entries[0].Provider) is not { } provider
            || !model.ById.TryGetValue(entries[0].Repository, out RecordEnvelope? declared)
            || !RepositoryPublication.SameLocation(declared, repository)) return null;
        string[] names = [.. provider.Descriptor.ServedLocations.Select(key => ChangeText(location, key))
            .OfType<string>().Distinct(StringComparer.Ordinal)];
        return names.Length == 1 ? (provider, names[0]) : null;
    }

    private static Problem? AddRepositoryPublicationProof(EstateModel model, RecordEnvelope request, JsonObject close)
    {
        if (!RepositoryPublication.IsRequest(request)) return null;
        if (RepositoryPublication.PublicResource(model, request) is not { } effective)
            return new("change.visibility-mismatch", "Record public visibility for the repository before completing this request.", []);
        close[RepositoryPublication.ProofField] = new JsonObject { ["repository"] = effective.Id, ["repositoryHash"] = effective.ComputedHash };
        return null;
    }
}
