// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Providers.GitHub;

public sealed partial class GitHubReleaseProvider
{
    private const string TagPrefix = "refs/tags/";

    private static void RequireProtectedTag(Requests requests, string repository, string reference, string expected)
    {
        try
        {
            RequireTagCommit(requests, repository, reference, expected);
            if (!HasTagProtection(requests, repository, reference))
                throw new ProviderRefusedException($"GitHub does not show {reference} protected against updates and deletion with no bypass. "
                    + $"The repository needs an active tag ruleset that includes exactly {reference}, forbids updates and deletion, and has no exclusions and no bypass actors. The login must be able to read it with its bypass list.");
            // Re-read the exact tag after checking the rules. If it changed before protection applied,
            // dispatch must still use the commit the operator reviewed.
            RequireTagCommit(requests, repository, reference, expected);
        }
        catch (JsonException)
        {
            throw new ProviderRefusedException($"GitHub returned unreadable tag or protection evidence for {reference}. Check on GitHub that the tag and its ruleset exist and that the login can read both, then try again.");
        }
    }

    private static void RequireTagCommit(Requests requests, string repository, string reference, string expected)
    {
        string? commit = ResolveTagCommit(requests, repository, reference);
        if (commit is null)
            throw new ProviderRefusedException($"The reviewed release tag {reference} is missing or unreadable on GitHub. Create it at commit {expected} and protect it against updates and deletion, or use a login that can read it.");
        if (commit != expected)
            throw new ProviderRefusedException($"The GitHub tag {reference} does not resolve to the reviewed commit {expected}. Dispatch needs a protected tag at exactly this commit.");
    }

    private static string? ResolveTagCommit(Requests requests, string repository, string reference) =>
        ResolveTagCommit(requests, repository, reference, out _);

    private static string? ResolveTagCommit(Requests requests, string repository, string reference, out bool missing)
    {
        string path = string.Join("/", reference[5..].Split('/').Select(Uri.EscapeDataString));
        JsonElement? response = requests.GetJson($"repos/{repository}/git/ref/{path}", out int status);
        missing = status == 404;
        if (response is not { } tag || Text(tag, "ref") != reference)
            return null;

        JsonElement target = Field(tag, "object");
        for (int depth = 0; depth < 8 && Text(target, "type") == "tag"; depth++)
        {
            if (Text(target, "sha") is not { } id || !Patterns.Commit.IsMatch(id) ||
                requests.GetJson($"repos/{repository}/git/tags/{id}") is not { } annotated || Text(annotated, "sha") != id)
                break;
            target = Field(annotated, "object");
        }

        return Text(target, "type") == "commit" && Text(target, "sha") is { } commit && Patterns.Commit.IsMatch(commit)
            ? commit : null;
    }

    private static bool HasTagProtection(Requests requests, string repository, string reference)
    {
        string path = $"repos/{repository}/rulesets?includes_parents=false&targets=tag&per_page=100";
        if (requests.Pages(path) is not { } pages || pages.Any(page => page.ValueKind != JsonValueKind.Array))
            return false;
        foreach (JsonElement entry in pages.SelectMany(page => page.EnumerateArray()))
        {
            if (Text(entry, "target") == "tag" && Text(entry, "enforcement") == "active" &&
                Number(entry, "id") is > 0 and { } id &&
                requests.GetJson($"repos/{repository}/rulesets/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}") is { } ruleset &&
                ProtectsTag(ruleset, id, repository, reference))
                return true;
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
