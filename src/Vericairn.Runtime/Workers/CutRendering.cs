// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Objects;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Workers;

internal enum CutAvailability { Verified, PreparationUnavailable, CustodyUnavailable, CustodyTooLarge, ExportTooLarge, Unavailable }

internal sealed record CutRead(CutRendering? Rendering, CutAvailability Availability, string? Problem = null)
{
    internal string Code => Availability switch
    {
        CutAvailability.Verified => "verified",
        CutAvailability.PreparationUnavailable => "preparation-unavailable",
        CutAvailability.CustodyUnavailable => "custody-unavailable",
        CutAvailability.CustodyTooLarge => "custody-too-large",
        CutAvailability.ExportTooLarge => "export-too-large",
        _ => "unavailable",
    };
}

/// <summary>The exact judgment and material the runtime shows to the signer, independent of record id, time and signature.</summary>
internal sealed record CutRendering(JsonElement Document, string Hash)
{
    internal const string Field = "renderedHash";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static bool IsCut(string type, JsonElement body, string? supersedes) =>
        type is "review" or "acceptance" or "decision" or "operator-request-close"
        || type == "possibility" && supersedes is not null && Text(body, "disposition") == "adopted";

    internal static bool IsCut(RecordEnvelope record) => record.Format >= 3 && IsCut(record.Type, record.Body, record.Supersedes);

    internal static bool NeedsDesktopRepositoryReview(RecordDraft draft) =>
        draft.Type == "review" && Property(draft.Body, "range").ValueKind != JsonValueKind.Undefined
        || draft.Type == "decision" && Items(draft.Body, "changeSet", "pins").Any();

    internal static RecordDraft DraftOf(RecordEnvelope record) =>
        new(record.Type, record.By, record.Body, record.Subject, record.Supersedes, Format: record.Format);

    internal static CutRendering? Render(EstateModel model, RecordDraft draft, IWorkspaceProvider? workspace,
        Func<string, byte[]?> readObject, Func<string, byte[]> readDocument, WorkspaceHistory? history = null,
        EffectReviewContext? effectReviews = null) =>
        Read(model, draft, workspace, readObject, readDocument, history, effectReviews).Rendering;

    internal static CutRead Read(EstateModel model, RecordDraft draft, IWorkspaceProvider? workspace,
        Func<string, byte[]?> readObject, Func<string, byte[]> readDocument, WorkspaceHistory? history = null,
        EffectReviewContext? effectReviews = null)
    {
        var unavailable = new CutRead(null, CutAvailability.Unavailable,
            "The complete rendering could not be verified from its pinned records and custody material.");
        if (draft.Body.ValueKind != JsonValueKind.Object) return unavailable;
        try
        {
            CutRendering? rendering = RenderCore(model, draft, workspace, readObject, readDocument, history, effectReviews,
                result => unavailable = result);
            return rendering is null ? unavailable : new(rendering, CutAvailability.Verified);
        }
        catch (Exception error) when (ReadFailure(error))
        {
            return unavailable;
        }
    }

    private static bool ReadFailure(Exception error) => error is IOException or UnauthorizedAccessException or InvalidOperationException
        or ArgumentException or JsonException or CanonicalJsonException or ProviderRefusedException or ObjectCorruptedException
        or KeyNotFoundException or FormatException;

    private static CutRendering? RenderCore(EstateModel model, RecordDraft draft, IWorkspaceProvider? workspace,
        Func<string, byte[]?> readObject, Func<string, byte[]> readDocument, WorkspaceHistory? history,
        EffectReviewContext? effectReviews, Action<CutRead> unavailable)
    {
        var records = new SortedDictionary<string, object>(StringComparer.Ordinal);
        var files = new List<RenderedFile>();

        RecordEnvelope? Add(string? id, string? hash = null, string? type = null)
        {
            if (id is null || !model.ById.TryGetValue(id, out RecordEnvelope? record)
                || hash is not null && hash != record.ComputedHash || type is not null && type != record.Type)
                return null;

            records.TryAdd(id, new
            {
                record.Id, record.Type, record.Format, record.At, record.By, record.Subject,
                record.Supersedes, hash = record.ComputedHash, record.Body,
            });
            return record;
        }

        bool AddObject(string? name, string? hash) =>
            name is not null && ContentHash.IsValid(hash) && readObject(hash!) is { } bytes && AddFile(new(name, hash!, bytes));

        bool AddFile(EffectReviewFile file)
        {
            if (file.VerifiedText() is not { } text) return false;
            files.Add(new(file.Name, file.Hash, text));
            return true;
        }

        RecordEnvelope? subject = null;
        if (draft.Subject is { } subjectPin && (subject = Add(subjectPin.Id, subjectPin.Hash, subjectPin.Type)) is null) return null;
        if (draft.Supersedes is string previous && Add(previous, type: draft.Type) is null) return null;
        if (subject is { Type: "result" or "release" } && !AddEvidence(subject.Body)) return null;

        JsonElement? repository = null;
        switch (draft.Type)
        {
            case "review":
                JsonElement rangeValue = Property(draft.Body, "range");
                if (rangeValue.ValueKind == JsonValueKind.Object)
                {
                    string? head = Text(rangeValue, "head");
                    if (subject is null || head is null) return null;
                    var range = new RepositoryReviewRange(Text(rangeValue, "base"), head, Text(rangeValue, "remote"), Text(rangeValue, "root"));
                    WorkspaceHistory? ranged = History(subject, range.Head);
                    if (ranged is null || RepositoryCommitCoverage.Render(subject, range, ranged) is not string rendered) return null;
                    using JsonDocument parsed = CanonicalJson.Parse(Encoding.UTF8.GetBytes(rendered));
                    repository = parsed.RootElement.Clone();
                }

                foreach (JsonElement item in Items(draft.Body, "files"))
                {
                    string? name = Text(item, "path");
                    string? hash = Text(item, "hash");
                    string? commit = Text(item, "commit");
                    WorkspaceHistory? at = subject is not null && commit is not null ? History(subject, commit) : null;
                    if (name is null || at?.ReadInstructionFiles?.Invoke(commit!) is not { Problem: null } instructions
                        || !instructions.Files.TryGetValue(name, out byte[]? bytes) || ContentHash.Sha256(bytes) != hash) return null;
                    files.Add(new(name, hash!, StrictUtf8.GetString(bytes)));
                }

                // A review of a request shows the same held payload as its closure.
                if (subject is { Type: "operator-request" } && !AddRequest(subject)) return null;
                break;
            case "acceptance":
                foreach (JsonElement reference in Items(draft.Body, "basis"))
                {
                    if (reference.ValueKind != JsonValueKind.String || Add(reference.GetString(), type: "review") is not { } review
                        || !AddEvidence(review.Body)) return null;
                }
                break;
            case "decision":
                JsonElement answer = Property(draft.Body, "answer");
                string? answered = Text(answer, "ask");
                if (answered is not null && Add(answered, Text(answer, "hash"), "ask") is null) return null;
                foreach (JsonElement ask in Items(draft.Body, "answers"))
                {
                    if (ask.ValueKind != JsonValueKind.String || Add(ask.GetString(), type: "ask") is not { } request) return null;
                    // A recorded answer must bind the specific ask and the version its author actually saw.
                    if (answered != request.Id && Text(Property(draft.Body, "act"), "ask") != request.Id && !model.IsCurrent(request))
                        return null;
                }

                foreach (JsonElement pin in Items(draft.Body, "changeSet", "pins"))
                {
                    if (Text(pin, "path") is not string name
                        || Add(Text(pin, "id"), Text(pin, "hash"), "document-revision") is not { } revision) return null;
                    byte[] bytes = readDocument(name);
                    if (RevisionLines.IsAuthored(revision)) bytes = RevisionLines.AuthoredContent(bytes);
                    string hash = ContentHash.Sha256(bytes);
                    if (hash != Text(revision.Body, "hash")) return null;
                    files.Add(new(name, hash, StrictUtf8.GetString(bytes)));
                }

                foreach (JsonElement requirement in Items(draft.Body, "policies"))
                    if (Text(requirement, "definitionHash") is string definition && !AddObject(Text(requirement, "key"), definition))
                        return null;
                break;
            case "possibility":
                JsonElement adopted = Property(draft.Body, "adoptedAs");
                if (Add(Text(adopted, "id"), Text(adopted, "hash"), Text(adopted, "type")) is null) return null;
                break;
            case "operator-request-close":
                if (subject is not { Type: "operator-request" } || !AddRequest(subject)) return null;
                break;
        }

        bool AddEvidence(JsonElement body)
        {
            foreach (string key in new[] { "sbom", "notices" })
                if (Text(body, key) is string hash && !AddObject(key, hash)) return false;
            foreach (string collection in new[] { "outputs", "evidence" })
            {
                foreach (JsonElement evidence in Items(body, collection))
                {
                    if (Text(evidence, "hash") is string hash && !AddObject(Text(evidence, "name") ?? collection, hash)) return false;
                }
            }
            return true;
        }

        bool AddRequest(RecordEnvelope request)
        {
            if (request.Subject is { } target)
            {
                if (Add(target.Id, target.Hash, target.Type) is not { } requested) return false;
                if (requested.Type == "operation")
                {
                    JsonElement pins = Property(requested.Body, "target");
                    IEffectReviewProvider? provider = effectReviews?.Providers.EffectReview(requested);
                    bool judging = JudgesEffect(draft);
                    if (judging && EffectReviewPolicy.PreparationRefusal(requested) is { } preparation)
                    {
                        unavailable(new(null, CutAvailability.PreparationUnavailable, EffectReviewText.Bounded(preparation)));
                        return false;
                    }
                    if (judging && effectReviews?.Providers.HasEffectReviewConflict(requested) == true)
                    {
                        unavailable(new(null, CutAvailability.CustodyUnavailable, EffectReviewPolicy.ConflictingDeclarationsMessage));
                        return false;
                    }
                    if (judging && (effectReviews?.Providers.UnclassifiedEffectStop(requested) == true
                        || effectReviews?.MissingHistoricalDeclaration?.Invoke(requested) == true))
                    {
                        unavailable(new(null, CutAvailability.CustodyUnavailable, EffectReviewPolicy.CommandLineWithPack));
                        return false;
                    }
                    if (judging && (EffectReviewPolicy.IsRequired(requested) || provider?.Policy(requested) is not null
                        || effectReviews?.Providers.RequiresEffectHold(requested) == true)
                        && (provider is null || draft.By != Text(request.Body, "to"))) return false;
                    if (effectReviews is { } context && !AddEffectMaterial(context, provider, requested, pins, judging))
                        return false;
                    if (Text(requested.Body, "action") == Release.ReleaseFlow.DispatchAction && Text(pins, "releaseProductHash") is { } productHash)
                    {
                        if (Add(Text(pins, "product"), productHash, "product") is null) return false;
                        foreach (JsonElement evidence in Items(requested.Body, "evidence"))
                        {
                            if (Text(evidence, "hash") is not { } reference) continue;
                            if (effectReviews?.ReadEvidence?.Invoke(reference) is not { Content: { } bytes, Problems.Count: 0 }
                                || !AddFile(new("Release evidence at " + reference, ContentHash.Sha256(bytes), bytes))) return false;
                        }
                    }
                }
            }
            if (Text(request.Body, "sourceAsk") is string ask && Add(ask, Text(request.Body, "sourceAskHash"), "ask") is null) return false;
            return Items(request.Body, "content").All(item => Text(item, "kind") != "file" || AddObject(Text(item, "name"), Text(item, "hash")));
        }

        bool AddEffectMaterial(EffectReviewContext context, IEffectReviewProvider? provider, RecordEnvelope operation,
            JsonElement pins, bool judging)
        {
            const string unreadable = "The exact effect custody material could not be verified.";
            const string tooLarge = "The exact effect custody material exceeds this reader's size limit.";
            if (!EffectReviewMaterialPins.TryRead(pins, out string? inventory, out long? bytes))
                return Unavailable(CutAvailability.CustodyUnavailable, unreadable);
            if (judging && bytes > EffectReviewPolicy.MaximumCustodyBytes)
                return Unavailable(CutAvailability.ExportTooLarge, EffectReviewPolicy.ExportCustodyLimitMessage);
            if (judging && bytes > context.MaximumBytes)
                return Unavailable(CutAvailability.CustodyTooLarge, tooLarge);

            int maximumBytes = judging && bytes is { } count ? (int)count : context.MaximumBytes;
            try
            {
                if (provider is null) return true;
                EffectReviewMaterial material = provider.Read(model, context.Home, context.Estate, operation, judging, maximumBytes);
                if (material.Problem is { } problem)
                    return Unavailable(CutAvailability.CustodyUnavailable, EffectReviewText.Bounded(problem));
                long actualBytes = material.Files.Sum(file => (long)file.Bytes.Length);
                if (judging && inventory is not null && !EffectReviewMaterialPins.Matches(inventory, material)
                    || judging && bytes is { } declared && actualBytes != declared
                    || actualBytes > maximumBytes
                    || material.Records.Any(pin => !ContentHash.IsValid(pin.Hash) || Add(pin.Id, pin.Hash, pin.Type) is null)
                    || !material.Files.All(AddFile))
                    return Unavailable(CutAvailability.CustodyUnavailable, unreadable);
                return true;
            }
            catch (ObjectReadLimitException)
            {
                if (judging && bytes is not null) return Unavailable(CutAvailability.CustodyUnavailable, unreadable);
                return context.MaximumBytes >= EffectReviewPolicy.MaximumCustodyBytes
                    ? Unavailable(CutAvailability.ExportTooLarge, EffectReviewPolicy.ExportCustodyLimitMessage)
                    : Unavailable(CutAvailability.CustodyTooLarge, tooLarge);
            }
            catch (Exception error) when (ReadFailure(error))
            {
                return Unavailable(CutAvailability.CustodyUnavailable, unreadable);
            }

            bool Unavailable(CutAvailability availability, string reason)
            {
                unavailable(new(null, availability, reason));
                return false;
            }
        }

        WorkspaceHistory? History(RecordEnvelope resource, string head)
        {
            if (history is { Problem: null } && history.Parents.ContainsKey(head) && RepositoryCommitCoverage.MatchesRepository(resource, history))
                return history;
            if (model.Manifest is not { } manifest) return null;
            IEnumerable<IWorkspaceProvider> available = workspace is null
                ? effectReviews?.Providers.Workspaces ?? [] : [workspace];
            IReadOnlyDictionary<string, string> clones = RepositoryClones.All(manifest.Estate);
            string? clone = model.Chain(resource).Reverse().Select(id => clones.GetValueOrDefault(id)).FirstOrDefault(Directory.Exists);
            if (clone is null) return null;
            WorkspaceHistory? match = null;
            foreach (IWorkspaceProvider provider in available)
            {
                WorkspaceHistory local = provider.CheckCommitHistory(clone, head);
                if (local.Problem is not null || !local.Parents.ContainsKey(head) || !RepositoryCommitCoverage.MatchesRepository(resource, local))
                    continue;
                if (match is not null) return null;
                match = local;
            }
            return match;
        }

        JsonObject body = JsonNode.Parse(draft.Body.GetRawText())!.AsObject();
        body.Remove(Field);
        JsonElement document = JsonSerializer.SerializeToElement(new
        {
            format = "vericairn.cut-rendering/1",
            cut = new { draft.Type, draft.By, draft.Subject, draft.Supersedes, body },
            records = records.Values,
            files = files.OrderBy(file => file.Name, StringComparer.Ordinal).ThenBy(file => file.Hash, StringComparer.Ordinal),
            repository,
        }, Protocol.ProtocolJson.Options);
        return new(document, ContentHash.Sha256(CutRenderingJson.SerializeUtf8(document)));
    }

    private static bool JudgesEffect(RecordDraft draft) =>
        draft.Type == "review" || draft.Type == "operator-request-close" && Text(draft.Body, "outcome") == "done";

    internal static (RecordEnvelope Request, RecordEnvelope Operation)? JudgedEffect(EstateModel model, RecordDraft draft)
    {
        if (!JudgesEffect(draft) || draft.Subject is not { Type: "operator-request" } requestPin
            || !model.ById.TryGetValue(requestPin.Id, out RecordEnvelope? request) || request.Reference != requestPin
            || request.Subject is not { Type: "operation" } operationPin
            || !model.ById.TryGetValue(operationPin.Id, out RecordEnvelope? operation) || operation.Reference != operationPin)
            return null;
        return (request, operation);
    }

    private sealed record RenderedFile(string Name, string Hash, string Text);

    internal static JsonElement Property(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out JsonElement value) ? value : default;

    private static string? Text(JsonElement body, string name) => Property(body, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static JsonElement.ArrayEnumerator Items(JsonElement body, string name, string? child = null)
    {
        JsonElement value = Property(body, name);
        if (child is not null) value = Property(value, child);
        return value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : default;
    }
}
