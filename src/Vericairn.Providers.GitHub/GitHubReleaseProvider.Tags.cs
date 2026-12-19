// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Providers.GitHub;

public sealed partial class GitHubReleaseProvider
{
    private const string TagPrefix = "refs/tags/";

    private void RequireProtectedTag(string repository, string reference, string expected)
    {
        if (!RepositoryName(repository))
            throw new ProviderRefusedException("Use the reviewed GitHub owner/name as the release destination.");

        try
        {
            RequireTagCommit(repository, reference, expected);
            if (!HasTagProtection(repository, reference))
                throw new ProviderRefusedException($"GitHub does not show {reference} protected against updates and deletion with no bypass. Verify its tag protection and ruleset readback access under PROC-25.");
            // Re-read the exact tag after checking the rules. If it changed before protection applied,
            // dispatch must still use the commit the operator reviewed.
            RequireTagCommit(repository, reference, expected);
        }
        catch (JsonException)
        {
            throw new ProviderRefusedException($"GitHub returned unreadable tag or protection evidence for {reference}. Verify the tag and its ruleset under PROC-25.");
        }
    }

    private void RequireTagCommit(string repository, string reference, string expected)
    {
        if (GitHubValue($"repos/{repository}/git/ref/{reference[5..]}") is not { } tag ||
            Text(tag, "ref") != reference)
            throw new ProviderRefusedException($"The reviewed release tag {reference} is missing or unreadable on GitHub. Verify the protected tag under PROC-25.");

        JsonElement target = Field(tag, "object");
        for (int depth = 0; depth < 8 && Text(target, "type") == "tag"; depth++)
        {
            if (Text(target, "sha") is not { } id || !Patterns.Commit.IsMatch(id) ||
                GitHubValue($"repos/{repository}/git/tags/{id}") is not { } annotated || Text(annotated, "sha") != id)
                break;
            target = Field(annotated, "object");
        }

        if (Text(target, "type") != "commit" || Text(target, "sha") != expected)
            throw new ProviderRefusedException($"The GitHub tag {reference} does not resolve to the reviewed commit {expected}. Reconcile the exact tag and release flow under PROC-25.");
    }

    private bool HasTagProtection(string repository, string reference)
    {
        string path = $"repos/{repository}/rulesets?includes_parents=false&targets=tag&per_page=100";
        if (Gh(out string output, "api", path, "--paginate", "--slurp") != 0)
            return false;

        JsonElement pages = Parse(output);
        if (pages.ValueKind != JsonValueKind.Array) return false;
        foreach (JsonElement page in pages.EnumerateArray())
        {
            if (page.ValueKind != JsonValueKind.Array) return false;
            foreach (JsonElement entry in page.EnumerateArray())
            {
                if (Text(entry, "target") == "tag" && Text(entry, "enforcement") == "active" &&
                    Number(entry, "id") is > 0 and { } id &&
                    GitHubValue($"repos/{repository}/rulesets/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}") is { } ruleset &&
                    ProtectsTag(ruleset, id, repository, reference))
                    return true;
            }
        }

        return false;
    }

    private static bool ProtectsTag(JsonElement ruleset, long id, string repository, string reference)
    {
        JsonElement refs = Field(Field(ruleset, "conditions"), "ref_name");
        JsonElement bypass = Field(ruleset, "bypass_actors");
        JsonElement excludes = Field(refs, "exclude");
        // An omitted bypass list is not evidence of an empty list. Use an exact include and
        // no exclusions so the runtime does not have to approximate GitHub's pattern matching.
        return Number(ruleset, "id") == id &&
            Text(ruleset, "target") == "tag" && Text(ruleset, "enforcement") == "active" &&
            Text(ruleset, "source_type") == "Repository" &&
            string.Equals(Text(ruleset, "source"), repository, StringComparison.OrdinalIgnoreCase) &&
            bypass.ValueKind == JsonValueKind.Array && bypass.GetArrayLength() == 0 &&
            excludes.ValueKind == JsonValueKind.Array && excludes.GetArrayLength() == 0 &&
            Items(refs, "include").Any(value => value.ValueKind == JsonValueKind.String && value.ValueEquals(reference)) &&
            Items(ruleset, "rules").Any(rule => Text(rule, "type") == "update" &&
                Field(Field(rule, "parameters"), "update_allows_fetch_and_merge").ValueKind is JsonValueKind.Undefined or JsonValueKind.False) &&
            Items(ruleset, "rules").Any(rule => Text(rule, "type") == "deletion");
    }
}
