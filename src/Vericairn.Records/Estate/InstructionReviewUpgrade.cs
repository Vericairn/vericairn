// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Estate;

/// <summary>The one post-upgrade operator request to review the committed instruction files of an existing estate.</summary>
public static class InstructionReviewUpgrade
{
    /// <summary>The request's destination, fixed to distinguish this migration request from other operator requests.</summary>
    public const string Destination = "registered repository instruction files";

    internal const string IncompleteMessage = "The upgrade instruction inventory must be complete and every listed file needs its exact review before marking the request done.";

    internal const string WaitingForReceiptMessage = "Waiting on a local write receipt for an instruction-file review. Close on the machine that stored the review, or sign the review again here.";
    internal const string WaitingForReceiptCode = "instructions.upgrade-receipt";

    internal const string RevisionPresenceCode = "operator-request.inventory-presence";
    internal const string RevisionPresenceMessage = "The migration author signs an inventory revision with an admitted device that requires their presence.";

    private const string Empty = "No repository instruction files were found.";
    private const string Unavailable = "Instruction inventory unavailable for resource ";

    /// <summary>Whether a request has this migration-specific meaning.</summary>
    public static bool IsRequest(RecordEnvelope request) => request.Type == "operator-request" && request.Subject?.Type == "migration"
        && EstateModel.BodyString(request, "destination") == Destination;

    /// <summary>The first release upgrade crossing the instruction review requirement.</summary>
    public static bool Applies(string? fromPin, string? toPin)
    {
        System.Version introduced = new(0, 9, 5);
        return ReleaseVersion(toPin) is { } target && target >= introduced
            && (ReleaseVersion(fromPin) is not { } previous || previous < introduced);

        static System.Version? ReleaseVersion(string? pin)
        {
            if (pin?.StartsWith("release ", StringComparison.Ordinal) != true) return null;
            string version = pin[8..].Split([' ', '-'], 2)[0];
            return System.Version.TryParse(version, out System.Version? parsed) ? parsed : null;
        }
    }

    /// <summary>An exact repository revision, path, commit and content digest for which upgrade asks for a review.</summary>
    public sealed record File(RecordReference Repository, RepositoryInstructionReview Pin);

    /// <summary>Formats an exact pin with the repository path quoted as a JSON string.</summary>
    public static string Text(File file) => $"resource:{file.Repository.Id}:{file.Repository.Hash} {file.Pin.Commit} {file.Pin.Hash} {JsonSerializer.Serialize(file.Pin.Path)}";

    /// <summary>The plain-text item used when the inventory finds no files.</summary>
    public static string EmptyText => Empty;

    /// <summary>Names a repository for which this machine cannot establish the instruction inventory.</summary>
    public static string UnavailableText(string repository, string problem) => $"{Unavailable}{repository}. {problem}";

    /// <summary>Whether every inventory item has a passing review that can be used to close this request on this machine.</summary>
    public static bool Settled(EstateModel model, RecordEnvelope request, RecordEnvelope? before = null) =>
        LocalClosureProblem(model, request, before) is null;

    internal static bool Settled(EstateModel model, RecordEnvelope request, RecordEnvelope? before, Func<RecordEnvelope, bool> canCut) =>
        ClosureProblem(model, request, before, review => canCut(review) ? null : IncompleteMessage) is null;

    internal static string? LocalClosureProblem(EstateModel model, RecordEnvelope request, RecordEnvelope? before = null) =>
        ClosureProblem(model, request, before, review =>
        {
            if (!RepositoryInstructionReview.HasRecordedPresence(model, review)) return IncompleteMessage;
            if (!RepositoryInstructionReview.HasWriteReceipt(model, review)) return WaitingForReceiptMessage;
            return RepositoryInstructionReview.PortableCut(model, review) ? null : IncompleteMessage;
        });

    internal static string? ClosureProblem(EstateModel model, RecordEnvelope request, RecordEnvelope? before,
        Func<RecordEnvelope, string?> reviewProblem)
    {
        if (!IsRequest(request)) return IncompleteMessage;
        var reviews = new Dictionary<RecordReference, ILookup<RepositoryInstructionReview, string?>>();
        string? problem = null;
        foreach (string text in Content(request))
        {
            if (text == Empty) continue;
            if (Parse(text) is not { } item || RepositoryAt(model, item.Repository, before) is not { } repository)
            {
                problem ??= IncompleteMessage;
                continue;
            }

            if (!reviews.TryGetValue(repository.Reference, out ILookup<RepositoryInstructionReview, string?>? pins))
            {
                pins = RepositoryInstructionReview.Passing(model, repository, before, _ => true)
                    .ToLookup(review => review.File, review => reviewProblem(review.Review));
                reviews.Add(repository.Reference, pins);
            }

            IEnumerable<string?> candidates = pins[item.Pin];
            if (candidates.Contains(null)) continue;
            string? detail = candidates.FirstOrDefault(reason => reason != IncompleteMessage);
            if (problem is null or IncompleteMessage) problem = detail ?? IncompleteMessage;
        }
        return problem;
    }

    internal static IEnumerable<string> ContentAtCurrentResources(EstateModel model, RecordEnvelope request) =>
        Content(request).Select(text => Parse(text) is { } item && RepositoryAt(model, item.Repository, null) is { } repository
            ? Text(item with { Repository = repository.Reference }) : text);

    private static RecordEnvelope? RepositoryAt(EstateModel model, RecordReference reference, RecordEnvelope? before)
    {
        if (!model.ById.TryGetValue(reference.Id, out RecordEnvelope? pinned) || reference != pinned.Reference) return null;

        // The request pins the reviewed bytes, while a review pins the resource revision.
        // Follow a re-saved resource only within the same repository identity.
        RecordEnvelope? repository = model.Chain(model.Latest(pinned)).Reverse().Select(id => model.ById[id])
            .FirstOrDefault(revision => RepositoryInstructionReview.CurrentAt(model, revision, before));
        return repository is not null && EstateModel.BodyString(repository, "kind") == "repository" && SameRepository(pinned, repository)
            ? repository : null;
    }

    private static bool SameRepository(RecordEnvelope first, RecordEnvelope current) =>
        RepositoryReviewRange.RemoteOf(first) == RepositoryReviewRange.RemoteOf(current)
        && RepositoryReviewRange.RootOf(first) == RepositoryReviewRange.RootOf(current);

    // An inventory revision can remove review work. An unattended migration key cannot make that decision.
    internal static bool UnauthorizedRevision(EstateModel model, RecordEnvelope request) =>
        request.Supersedes is not null && IsRequest(request)
        && (!model.ById.TryGetValue(request.Subject!.Id, out RecordEnvelope? migration)
            || migration.Type != "migration" || migration.Reference != request.Subject || migration.By != request.By
            || !SignatureChecks.SignedWithHumanPresence(model, request, device => DevicePresence.Historical(model, device)));

    internal static void Validate(ValidationContext context, string? to)
    {
        RecordEnvelope request = context.Record;
        RecordEnvelope? migration = context.Find(request.Subject?.Id);
        if (!IsRequest(request) || migration is not { Type: "migration" } || request.Subject != migration.Reference
            || !Applies(EstateModel.BodyString(migration, "fromPin"), EstateModel.BodyString(migration, "toPin"))
            || request.By != migration.By || to != context.Model.RootOperator || EstateModel.BodyString(request, "kind") != "action"
            || request.Body.TryGetProperty("flowStep", out _) || request.Body.TryGetProperty("sourceAsk", out _)
            || request.Body.TryGetProperty("raisedBy", out _) || OperatorRequestType.Optional(request))
        {
            context.Error("operator-request.instructions", "This request pins the upgrade that introduced instruction-file reviews and addresses the root operator.");
            return;
        }

        // An unsigned draft is validated before signature or device selection. The estate trust layer
        // separately rejects unsigned records when they are proposed for storage or read from disk.
        if (request.Signatures.Count > 0 && UnauthorizedRevision(context.Model, request))
            context.Error(RevisionPresenceCode, RevisionPresenceMessage);

        string root = context.Model.Chain(request)[0];
        if (context.Model.OfType("operator-request").Any(other => IsRequest(other) && context.Model.Chain(other)[0] != root))
            context.Error("operator-request.instructions", "An estate has one upgrade instruction review request.");
        foreach (string text in Content(request))
        {
            if (text == Empty || UnavailableResource(text) is string id && context.Find(id) is { Type: "resource" } unavailable
                && EstateModel.BodyString(unavailable, "kind") == "repository") continue;
            if (Parse(text) is not { } item || context.Find(item.Repository.Id) is not { Type: "resource" } repository
                || repository.Reference != item.Repository || EstateModel.BodyString(repository, "kind") != "repository")
                context.Error("operator-request.instructions", "Each inventory line gives an exact repository resource, commit, and instruction path and hash.");
        }
    }

    internal static IEnumerable<string> Content(RecordEnvelope request) =>
        request.Body.TryGetProperty("content", out JsonElement entries) && entries.ValueKind == JsonValueKind.Array
            ? entries.EnumerateArray().Select(entry => entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("text", out JsonElement text)
                && text.ValueKind == JsonValueKind.String ? text.GetString()! : "") : [""];

    private static string? UnavailableResource(string text)
    {
        if (!text.StartsWith(Unavailable, StringComparison.Ordinal)) return null;
        string detail = text[Unavailable.Length..];
        int end = detail.IndexOf(". ", StringComparison.Ordinal);
        string id = end < 0 ? detail : detail[..end];
        return Ulid.IsValid(id) ? id : null;
    }

    internal static File? Parse(string text)
    {
        string[] parts = text.Split(' ', 4);
        if (parts.Length != 4) return null;
        string[] resource = parts[0].Split(':', 3);
        if (resource.Length != 3 || resource[0] != "resource" || !Ulid.IsValid(resource[1]) || !Hashing.ContentHash.IsValid(resource[2])
            || !Patterns.GitObjectId.IsMatch(parts[1]) || !Hashing.ContentHash.IsValid(parts[2])) return null;
        string? path = parts[3];
        // Existing request records may have unquoted paths. A valid unquoted path ends in the instruction file name.
        if (path.EndsWith('"'))
        {
            try { path = JsonSerializer.Deserialize<string>(path); }
            catch (JsonException) { return null; }
        }
        return path is not null && RepositoryInstructionReview.ValidPath(path)
            ? new(new RecordReference("resource", resource[1], resource[2]), new(path, parts[2], parts[1])) : null;
    }
}
