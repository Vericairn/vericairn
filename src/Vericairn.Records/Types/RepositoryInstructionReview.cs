// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

/// <summary>A human review's pin to the exact bytes of a repository instruction file at a commit.</summary>
public sealed record RepositoryInstructionReview(string Path, string Hash, string Commit)
{
    private static readonly string[] Names = ["AGENTS.md", "AGENTS.override.md", "CLAUDE.md", "CLAUDE.local.md", "GEMINI.md"];

    /// <summary>Maximum number of instruction files inspected in a repository or supplied by one review.</summary>
    public const int MaximumFiles = 128;

    /// <summary>Uses the same case-independent name check before checkout and at launch.</summary>
    public static bool IsInstruction(string path) => Names.Contains(path[(path.LastIndexOf('/') + 1)..].TrimEnd('.', ' '), StringComparer.OrdinalIgnoreCase);

    /// <summary>Requires a normalized repository path naming an instruction file.</summary>
    public static bool ValidPath(string path) => path.Length <= 400 && PathPatterns.Valid(path) && IsInstruction(path)
        && !path.Contains('\ufffd', StringComparison.Ordinal)
        && path.Split('/').All(part => part.TrimEnd('.', ' ') == part && !part.Equals(".git", StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads exact pins from a passing instruction review of the repository revision current at the check.</summary>
    public static IEnumerable<(RecordEnvelope Review, RepositoryInstructionReview File)> Passing(EstateModel model, RecordEnvelope repository,
        RecordEnvelope? before = null) => Passing(model, repository, before, null);

    internal static IEnumerable<(RecordEnvelope Review, RepositoryInstructionReview File)> Passing(EstateModel model, RecordEnvelope repository,
        Func<RecordEnvelope, bool> canCut) => Passing(model, repository, null, canCut);

    private static IEnumerable<(RecordEnvelope Review, RepositoryInstructionReview File)> Passing(EstateModel model, RecordEnvelope repository,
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
                || label == "independent-person" && review.Body.TryGetProperty("range", out _)
            if (!SignatureChecks.IsAuthentic(model, review)) continue;

            foreach (RepositoryInstructionReview pin in Of(review)) yield return (review, pin);
        }
    }

    private static bool CurrentAt(EstateModel model, RecordEnvelope record, RecordEnvelope? before) => model.Counts(record)
        && (before is null ? model.IsCurrent(record) : GoalRules.Before(record, before)
            && (!model.SupersededBy.TryGetValue(record.Id, out string? next) || !GoalRules.Before(model.ById[next], before)));

    private static List<RepositoryInstructionReview> Of(RecordEnvelope review)
    {
        if (!review.Body.TryGetProperty("files", out JsonElement files) || files.ValueKind != JsonValueKind.Array
            || files.GetArrayLength() is 0 or > MaximumFiles) return [];
        var pins = new List<RepositoryInstructionReview>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement file in files.EnumerateArray())
        {
            if (file.ValueKind != JsonValueKind.Object || file.EnumerateObject().Count() != 3
                || String(file, "path") is not string path || !ValidPath(path) || !seen.Add(path)
                || String(file, "hash") is not string hash || !ContentHash.IsValid(hash)
                || String(file, "commit") is not string commit || !Patterns.GitObjectId.IsMatch(commit)) return [];
            pins.Add(new(path, hash, commit));
        }
        return pins;
    }

    private static string? String(JsonElement element, string key) => element.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String
        ? value.GetString() : null;

    private static string? Label(EstateModel model, RecordEnvelope review, RecordEnvelope repository)
    {
        if (!GoalRules.IsPerson(model, review.By)) return null;
        bool isOperator = model.HasRoleAt(review.By, Roles.Operator, review);
        if (repository.By == review.By) return isOperator ? "self" : null;
        return isOperator ? "operator" : "independent-person";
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
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (BodyReader file in files ?? [])
        {
            string? path = file.Text("path", true, 400);
            if (path is not null && (!ValidPath(path) || !paths.Add(path)))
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
