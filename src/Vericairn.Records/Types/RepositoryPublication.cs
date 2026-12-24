// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

/// <summary>The exact repository and resource revision held by a request to publish a repository.</summary>
public static class RepositoryPublication
{
    /// <summary>The close's pin to the public resource revision.</summary>
    public const string ProofField = "repositoryVisibility";

    internal const string HostWriteContract = "repository-publication";

    /// <summary>Whether the request asks the operator to publish a repository.</summary>
    public static bool IsRequest(RecordEnvelope request) => request is { Type: "operator-request", Subject.Type: "resource" };

    internal static bool IsPublicRegistration(RecordEnvelope record) => record.Supersedes is null
        && record.Type == "resource" && EstateModel.BodyString(record, "kind") == "repository"
        && EstateModel.BodyString(record, "visibility") == "public";

    /// <summary>Whether both revisions carry the same repository location.</summary>
    public static bool SameLocation(RecordEnvelope previous, RecordEnvelope next) =>
        previous.Body.TryGetProperty("location", out JsonElement before) && before.ValueKind == JsonValueKind.Object
        && next.Body.TryGetProperty("location", out JsonElement after) && JsonElement.DeepEquals(before, after);

    /// <summary>Resolves the current public revision of the repository the request pins, at the same destination.</summary>
    public static RecordEnvelope? PublicResource(EstateModel model, RecordEnvelope request)
    {
        if (!IsRequest(request) || !model.ById.TryGetValue(request.Subject!.Id, out RecordEnvelope? before)
            || before.Reference != request.Subject) return null;
        RecordEnvelope current = model.Latest(before);
        return IsPublicationOf(model, before, current) ? current : null;
    }

    internal static void ValidateRequest(ValidationContext context)
    {
        RecordEnvelope request = context.Record;
        RecordEnvelope? resource = context.Find(request.Subject?.Id);
        string? destination = EstateModel.BodyString(request, "destination");
        if (resource is null || resource.Reference != request.Subject || EstateModel.BodyString(resource, "kind") != "repository"
            || EstateModel.BodyString(resource, "visibility") == "public" || EstateModel.BodyString(request, "kind") != "publication"
            || !resource.Body.TryGetProperty("location", out JsonElement location) || location.ValueKind != JsonValueKind.Object
            || destination is null || !location.EnumerateObject().Any(field =>
                field.Value.ValueKind == JsonValueKind.String && field.Value.GetString() == destination))
            context.Error("operator-request.repository-publication", "Pin the exact repository revision before it is public and name its host destination in the publication request.");
    }

    internal static RecordEnvelope? PreviousToPublic(EstateModel model, RecordEnvelope record) =>
        record.Type == "resource" && EstateModel.BodyString(record, "kind") == "repository"
        && EstateModel.BodyString(record, "visibility") == "public"
        && record.Supersedes is { } supersedes && model.ById.GetValueOrDefault(supersedes) is { } previous
        && (EstateModel.BodyString(previous, "visibility") != "public" || EstateModel.BodyString(previous, "kind") != "repository"
            || !SameLocation(previous, record))
            ? previous : null;

    internal static RecordEnvelope? RequestForClose(EstateModel model, RecordEnvelope record) =>
        record.Type == "operator-request-close" && model.ById.GetValueOrDefault(record.Subject?.Id ?? "") is { } request
        && IsRequest(request) ? request : null;

    internal static bool NeedsHostWriteJudgment(EstateModel model, RecordEnvelope record)
    {
        if (IsPublicRegistration(record) || IsRequest(record) && record.Supersedes is null
            || EstateModel.BodyString(record, "outcome") == "done" && RequestForClose(model, record) is not null)
            return true;

        return PreviousToPublic(model, record) is not null;
    }

    internal static void ValidateProof(ValidationContext context, BodyReader? proof, RecordEnvelope? request, string? outcome)
    {
        if (proof is null) return;
        string? id = proof.Ulid("repository", true);
        string? hash = proof.Hash("repositoryHash", true);
        proof.NoOtherKeys();
        RecordEnvelope? before = context.Find(request?.Subject?.Id);
        RecordEnvelope? recorded = context.RequireReference(ProofField + ".repository", id, "resource");
        if (request is null || !IsRequest(request) || outcome != "done" || before is null || recorded is null
            || !MatchesProof(context.Model, before, recorded, hash, request, context.Record))
            context.Error("operator-request.repository-publication", "A completed repository publication pins the public resource revision between the exact request and its close.");
    }

    internal static bool Closes(EstateModel model, RecordEnvelope request, RecordEnvelope close)
    {
        if (close.Subject != request.Reference) return false;
        string? outcome = EstateModel.BodyString(close, "outcome");
        if (outcome == "dismissed") return true;
        return outcome == "done" && model.ById.TryGetValue(request.Subject!.Id, out RecordEnvelope? before)
            && close.Body.TryGetProperty(ProofField, out JsonElement proof) && proof.ValueKind == JsonValueKind.Object
            && proof.TryGetProperty("repository", out JsonElement id) && id.ValueKind == JsonValueKind.String
            && model.ById.TryGetValue(id.GetString()!, out RecordEnvelope? recorded)
            && proof.TryGetProperty("repositoryHash", out JsonElement hash) && hash.ValueKind == JsonValueKind.String
            && MatchesProof(model, before, recorded, hash.GetString(), request, close);
    }

    private static bool MatchesProof(EstateModel model, RecordEnvelope before, RecordEnvelope recorded, string? hash,
        RecordEnvelope request, RecordEnvelope close) =>
        request.Subject == before.Reference && hash == recorded.ComputedHash && model.Counts(recorded) && IsPublicationOf(model, before, recorded)
        && recorded.AtTime >= StandingOutputs.FirstOf(model, request).AtTime && recorded.AtTime <= close.AtTime;

    private static bool IsPublicationOf(EstateModel model, RecordEnvelope before, RecordEnvelope recorded) =>
        recorded.Type == "resource" && EstateModel.BodyString(recorded, "kind") == "repository"
        && EstateModel.BodyString(recorded, "visibility") == "public" && before.Id != recorded.Id
        && model.Chain(recorded).Contains(before.Id) && SameLocation(before, recorded);
}
