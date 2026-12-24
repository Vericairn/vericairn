// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Text;

namespace Vericairn.Records.Types;

/// <summary>A human review's pin to the exact bytes of a repository instruction file at a commit.</summary>
public sealed record RepositoryInstructionReview(string Path, string Hash, string Commit)
{
    private static readonly string[] Names = ["AGENTS.md", "AGENTS.override.md", "CLAUDE.md", "CLAUDE.local.md", "GEMINI.md"];

    /// <summary>Maximum number of instruction files inspected in a repository or supplied by one review.</summary>
    public const int MaximumFiles = 128;

    /// <summary>Recognizes instruction names under portable Unicode filename folding.</summary>
    public static bool IsInstruction(string path) => CanonicalName(path[(path.LastIndexOf('/') + 1)..]) is not null;

    internal static ReadOnlySpan<string> CanonicalNames => Names;

    internal static string? CanonicalName(string leaf)
    {
        string folded = FoldComponent(leaf);
        return Names.FirstOrDefault(name => name.Equals(folded, StringComparison.OrdinalIgnoreCase));
    }

    // Use a separator a Git path component cannot contain, even after compatibility decomposition.
    internal static string FoldedPath(string path) => string.Join('\0', path.Split('/').Select(FoldComponent));

    private static string FoldComponent(string name)
    {
        string folded = UnicodeFolding.NfkcCaseFold(name);
        if (Ascii.IsValid(folded)) return folded.TrimEnd('.', ' ');

        // Include filename equivalences outside default Unicode case folding. Some volumes
        // ignore format characters, and an uppercase table can map dotless i to I.
        var significant = new StringBuilder(folded.Length);
        foreach (Rune rune in folded.EnumerateRunes())
        {
            if (IgnoredInFolding(rune.Value)) continue;
            significant.Append(rune.Value == 0x0131 ? "i" : rune.ToString());
        }
        return UnicodeFolding.Nfc(significant.ToString()).TrimEnd('.', ' ');
    }

    // Default-ignorable code points omitted by compatibility case folding. Filesystems that
    // preserve some of these characters still receive the conservative committed-tree check.
    private static bool IgnoredInFolding(int value) => value is
        0x00ad or 0x034f or 0x061c or >= 0x115f and <= 0x1160 or >= 0x17b4 and <= 0x17b5
        or >= 0x180b and <= 0x180f or >= 0x200b and <= 0x200f or >= 0x202a and <= 0x202e
        or >= 0x2060 and <= 0x206f or 0x3164 or >= 0xfe00 and <= 0xfe0f or 0xfeff or 0xffa0
        or >= 0xfff0 and <= 0xfff8 or >= 0x1bca0 and <= 0x1bca3 or >= 0x1d173 and <= 0x1d17a
        or >= 0xe0000 and <= 0xe0fff;

    /// <summary>Requires a normalized repository path naming an instruction file.</summary>
    public static bool ValidPath(string path) => path.Length <= 400 && PathPatterns.Valid(path) && IsInstruction(path)
        && !path.Contains('\ufffd', StringComparison.Ordinal)
        && path.Split('/').All(part => part.TrimEnd('.', ' ') == part && FoldComponent(part) != ".git");

    /// <summary>Reads exact pins from a passing instruction review of the repository revision current at the check.</summary>
    public static IEnumerable<(RecordEnvelope Review, RepositoryInstructionReview File)> Passing(EstateModel model, RecordEnvelope repository,
        RecordEnvelope? before = null) => Passing(model, repository, before, null);

    internal static IEnumerable<(RecordEnvelope Review, RepositoryInstructionReview File)> Passing(EstateModel model, RecordEnvelope repository,
        RecordEnvelope? before, Func<RecordEnvelope, bool>? canCut)
    {
        if (!CurrentAt(model, repository, before)) yield break;

        foreach (RecordEnvelope review in model.About(repository.Id, "review"))
        {
            if (review.Format != 3 || !review.Body.TryGetProperty("files", out _) || review.Subject != repository.Reference
                || !CurrentAt(model, review, before) || EstateModel.BodyString(review, "outcome") != "pass"
                || Label(model, review, repository) is not string label || label != EstateModel.BodyString(review, "independence")
                || label == "independent-person" && review.Body.TryGetProperty("range", out _)
                || !SignatureChecks.IsAuthentic(model, review)) continue;
            if (!(canCut?.Invoke(review) ?? PortableCut(model, review))) continue;

            foreach (RepositoryInstructionReview pin in Of(review)) yield return (review, pin);
        }
    }

    internal static bool HasRecordedPresence(EstateModel model, RecordEnvelope review) =>
        SignatureChecks.SignedWithHumanPresence(model, review, device => DevicePresence.Historical(model, device));

    internal static bool HasReviewForCheck(EstateModel model, RecordEnvelope review) =>
        HasRecordedPresence(model, review) && ReadReceipt(model.Manifest?.Estate, review) is not { Evidence.Count: > 0 };

    private sealed record Receipt(long Stamp, IReadOnlyList<RecordReference>? Settlements, IReadOnlyList<JsonElement>? Evidence);

    private static Receipt? ReadReceipt(string? estate, RecordEnvelope record) => estate is null ? null :
        ExposureReceiptFiles.Read<Receipt>(VericairnHome.Path(), estate, record)
        is { Stamp: > 0, Settlements: not null, Evidence: not null } receipt ? receipt : null;

    internal static bool HasWriteReceipt(EstateModel model, RecordEnvelope review) => ReadReceipt(model.Manifest?.Estate, review) is not null;

    internal static bool PortableCut(EstateModel model, RecordEnvelope review)
    {
        if (!HasRecordedPresence(model, review)) return false;
        if (model.VerifyRecordedCut is not null)
            return EstateModel.BodyString(review, "renderedHash") is not null && model.RecordedCutCounts(review, null);

        string? estate = model.Manifest?.Estate;
        Receipt? receipt = ReadReceipt(estate, review);
        if (receipt is { Evidence.Count: > 0 }) return false;
        var signers = review.Signatures.Select(signature => SignatureChecks.IdentityOf(model, signature.Device) ?? signature.Device)
            .ToHashSet(StringComparer.Ordinal);
        return !model.OfType("operation").Any(intent => intent.Supersedes is null
            && EstateModel.BodyString(intent, "action") == OperationType.AgentRun && CouldHaveRead(model, review, intent, signers)
            && !ClearedLocally(intent));

        bool ClearedLocally(RecordEnvelope intent)
        {
            if (receipt is not { Evidence.Count: 0 }) return false;
            if (receipt.Settlements!.Any(settlement => BoundsRun(settlement, intent))) return true;
            if (ReadReceipt(estate, intent) is not { } start) return false;
            if (start.Stamp > receipt.Stamp) return true;
            // When the intent and a terminal revision were both observed locally, the write receipt also
            // proves the runtime found no exposure from the run. Terminal status by itself cannot close it.
            RecordEnvelope end = model.Latest(intent);
            return EstateModel.BodyString(end, "status") is "observed-success" or "known-failure" or "canceled"
                && ReadReceipt(estate, end) is { } stop && start.Stamp < stop.Stamp && stop.Stamp < receipt.Stamp;
        }

        bool BoundsRun(RecordReference pin, RecordEnvelope intent)
        {
            if (!model.ById.TryGetValue(pin.Id, out RecordEnvelope? closed) || pin != closed.Reference) return false;
            if (closed.Type == "operation") return model.Chain(closed)[0] == intent.Id;
            return closed.Type == "observation" && EstateModel.BodyString(closed, "kind") == ObservationType.RunReconciliation
                && Child(Child(closed.Body, "facts"), "settlements") is { ValueKind: JsonValueKind.Array } settlements
                && settlements.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.GetString() is string settlement
                    && settlement.StartsWith("operation:", StringComparison.Ordinal) && settlement.IndexOf('@', StringComparison.Ordinal) is > 10 and int separator
                    && model.ById.TryGetValue(settlement[10..separator], out RecordEnvelope? terminal)
                    && terminal.Reference.ToString() == settlement && model.Chain(terminal)[0] == intent.Id);
        }
    }

    // A portable check has no runtime receipt to establish when a listed key signed. An exact handoff in
    // the intent proves the review already existed. A claimed time or terminal run status does not prove that.
    private static bool CouldHaveRead(EstateModel model, RecordEnvelope review, RecordEnvelope intent, HashSet<string> signers)
    {
        JsonElement exposure = Child(Child(intent.Body, "execution"), "exposure");
        if (exposure.ValueKind != JsonValueKind.Object) return true;
        if (Items(Child(exposure, "handoffs")).Any(pin => String(pin, "type") == review.Type
            && String(pin, "id") == review.Id && String(pin, "hash") == review.ComputedHash)
            && model.Counts(intent)) return false;

        return Items(Child(exposure, "listedDevices")).Concat(Items(Child(exposure, "machineDevices")))
            .Any(device => device.ValueKind == JsonValueKind.String && device.GetString() is string id
                && signers.Contains(SignatureChecks.IdentityOf(model, id) ?? id));

        static IEnumerable<JsonElement> Items(JsonElement value) => value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
    }

    private static JsonElement Child(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(key, out JsonElement child) ? child : default;

    internal static bool CurrentAt(EstateModel model, RecordEnvelope record, RecordEnvelope? before) => model.Counts(record)
        && (before is null ? model.IsCurrent(record) : GoalRules.Before(record, before)
            && (!model.SupersededBy.TryGetValue(record.Id, out string? next) || !GoalRules.Before(model.ById[next], before)));

    private static List<RepositoryInstructionReview> Of(RecordEnvelope review)
    {
        if (!review.Body.TryGetProperty("files", out JsonElement files) || files.ValueKind != JsonValueKind.Array
            || files.GetArrayLength() is 0 or > MaximumFiles) return [];
        var pins = new List<RepositoryInstructionReview>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement file in files.EnumerateArray())
        {
            if (file.ValueKind != JsonValueKind.Object || file.EnumerateObject().Count() != 3
                || String(file, "path") is not string path || !ValidPath(path) || !seen.Add(FoldedPath(path))
                || String(file, "hash") is not string hash || !ContentHash.IsValid(hash)
                || String(file, "commit") is not string commit || !Patterns.GitObjectId.IsMatch(commit)) return [];
            pins.Add(new(path, hash, commit));
        }
        return pins;
    }

    private static string? String(JsonElement element, string key) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String
        ? value.GetString() : null;

    private static string? Label(EstateModel model, RecordEnvelope review, RecordEnvelope repository)
    {
        if (!GoalRules.IsPerson(model, review.By)) return null;
        // A later revision cannot erase authorship of this resource.
        bool author = model.Chain(repository).Any(id => model.ById[id].By == review.By);
        if (model.HasRoleAt(review.By, Roles.Operator, review))
            return author ? "self" : "operator";
        return author ? null : "independent-person";
    }

    internal static bool Validate(ValidationContext context, RecordEnvelope? subject, string? independence)
    {
        BodyReader body = context.Body;
        bool hasFiles = body.Element.TryGetProperty("files", out _);
        if (independence == "independent-person" && (!hasFiles || context.Format < 3 || body.Element.TryGetProperty("range", out _)))
            context.Error("review.independence", "Independent-person is reserved for format-3 repository instruction-file reviews without a commit range.");
        if (!body.Since(3, "files") || !hasFiles) return false;
        IReadOnlyList<BodyReader>? files = body.NestedArray("files", false, allowEmpty: false);
        if (files?.Count > MaximumFiles) context.Error("review.files", "Review at most 128 instruction files together.");
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (BodyReader file in files ?? [])
        {
            string? path = file.Text("path", true, 400);
            if (path is not null && (!ValidPath(path) || !paths.Add(FoldedPath(path))))
                file.Error("review.files", "path", "Give each normalized repository instruction path once.");
            file.Hash("hash", true);
            file.Text("commit", true, 64, Patterns.GitObjectId, "a lower-case Git commit id");
            file.NoOtherKeys();
        }
        if (subject is not { Type: "resource" } || EstateModel.BodyString(subject, "kind") != "repository")
            context.Error("review.files", "An instruction-file review pins a repository resource.");
        else if (independence is null || Label(context.Model, context.Record, subject) != independence)
            context.Error("review.independence", "An instruction-file reviewer is an operator, self for their own resource, or an independent person who did not author the resource.");
        if (context.Record.Signatures.Count == 0)
            context.Error("signature.required", "An instruction-file review requires a signature from the reviewer's admitted device.");
        return true;
    }
}
