// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private const string PublicUnscanned = "change.public-unscanned";

    internal RecordEnvelope? MatchingPublicationHistoryReceipt(EstateModel model, RecordEnvelope repository,
        HistoryDestination destination)
    {
        IReadOnlyList<HistoryReceipt> passing = PassingHistoryReceipts(model, ChangeCloneResources(model, repository),
            destination.ProviderId, destination.Name);
        return ObserveMatchingHistoryReceipt(passing, () => destination.Remote);
    }

    internal RecordEnvelope? MatchingRepointHistoryReceipt(EstateModel model,
        IEnumerable<(RecordEnvelope Repository, HistoryDestination Destination)> sources, string remote)
    {
        HistoryReceipt[] passing = [.. sources.SelectMany(source => PassingHistoryReceipts(model,
            ChangeCloneResources(model, source.Repository), source.Destination.ProviderId, source.Destination.Name))];
        return ObserveMatchingHistoryReceipt(passing, () => remote);
    }

    private static Problem? PublicationWriteCustody(EstateModel proposed, RecordEnvelope record, bool hasHostJudgment)
    {
        if (RepositoryPublication.RequestForClose(proposed, record) is not null && !SignatureChecks.IsAuthentic(proposed, record))
            return new("operator-request.repository-publication", "An admitted signing device must sign the repository publication outcome.", []);
        if (hasHostJudgment || !RepositoryPublication.NeedsHostWriteJudgment(proposed, record)) return null;
        if (RepositoryPublication.IsPublicRegistration(record))
            return new(ChangeVisibility.UnavailableCode,
                "No installed policy can read the repository host's visibility. Register the repository as private until its host can be read.", []);

        string code = record.Type switch
        {
            "operator-request" => "operator-request.repository-publication",
            "operator-request-close" => "change.visibility-mismatch",
            _ => PublicUnscanned,
        };
        return new(code, "No installed policy can verify this repository publication.", []);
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
