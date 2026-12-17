// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Text.Json;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

/// <summary>A product's declaration for one checked repository.</summary>
/// <param name="Key">The declaration's key within the product.</param>
/// <param name="Role">The repository's declared role, absent in the single form.</param>
/// <param name="Repository">The repository resource record id.</param>
/// <param name="Provider">The pull-request provider.</param>
/// <param name="Target">The target branch.</param>
/// <param name="RequiredChecks">The exact checks required at the pull request's head.</param>
/// <param name="Entry">The declared entry, or the single form with its implicit key added.</param>
public sealed record ProductChangeDeclaration(string Key, string? Role, string Repository, string Provider, string Target,
    IReadOnlyList<string> RequiredChecks, JsonElement Entry)
{
    /// <summary>Whether the entry came from the single form.</summary>
    public bool IsLegacy => Role is null;

    /// <summary>The hash of the canonical entry, independent of the product revision carrying it.</summary>
    public string Hash => ContentHash.Sha256(CanonicalJson.SerializeUtf8(Entry));
}

/// <summary>Reads and validates both record forms of a product's checked repository declarations.</summary>
public static class ProductChanges
{
    /// <summary>The implicit key of a single-form declaration.</summary>
    public const string DefaultKey = "default";

    /// <summary>The repository roles a list entry can name.</summary>
    internal static readonly ImmutableArray<string> Roles = ["code", "estate", "profile", "site", "tools", "docs", "other"];

    internal const int KeyLength = 24;
    private const int MaximumRepositories = 16;
    internal const string RepositoryCode = "product.changes-repository";
    private const string RelaxationCode = "product.changes-relaxation";

    /// <summary>Returns all entries, empty when absent, or null when the declaration is malformed or ambiguous.</summary>
    public static IReadOnlyList<ProductChangeDeclaration>? Read(JsonElement productBody)
    {
        if (productBody.ValueKind != JsonValueKind.Object) return null;
        if (!productBody.TryGetProperty("changes", out JsonElement changes)) return [];
        var findings = new FindingList();
        IReadOnlyList<ProductChangeDeclaration> entries = Read(new BodyReader(productBody, "product", findings, 3), null);
        if (findings.HasErrors || productBody.EnumerateObject().Count(p => p.NameEquals("changes")) != 1) return null;
        try
        {
            // Record readers already enforce canonical JSON. Independent callers must also refuse duplicate object keys.
            _ = CanonicalJson.Serialize(changes);
            return entries;
        }
        catch (CanonicalJsonException)
        {
            return null;
        }
    }

    internal static void Validate(ValidationContext context) => Read(context.Body, context);

    internal readonly record struct RepositoryKey(string Kind, string Provider, string Location);

    internal static IEnumerable<RepositoryKey> RepositoryKeys(EstateModel model, RecordEnvelope resource, string provider)
    {
        yield return new("resource", "", model.Latest(resource).Id);
        if (!resource.Body.TryGetProperty("location", out JsonElement location) || location.ValueKind != JsonValueKind.Object) yield break;

        // These keys only validate the exact record-format location that a declaration pins. Routing a guard or a checked operation
        // goes through its installed Domain Pack capability.
        foreach ((string kind, string identity) in HistoricalLocationKeys(location))
            yield return new(kind, provider, identity);
    }

    // Preserve the version 3 record format's duplicate checks independently of the installed providers.
    private static IEnumerable<(string Kind, string Identity)> HistoricalLocationKeys(JsonElement location)
    {
        bool hasRemote = location.TryGetProperty("github", out _) || location.TryGetProperty("url", out _);
        foreach (JsonProperty item in location.EnumerateObject())
        {
            if (item.Value.ValueKind != JsonValueKind.String
                || item.Name is not ("github" or "url") && (hasRemote || !item.NameEquals("rootCommit"))) continue;
            string value = item.Value.GetString()!;
            string identity = item.Name switch
            {
                "github" => value.ToLowerInvariant(),
                "url" when Uri.TryCreate(value, UriKind.Absolute, out Uri? url) => url.AbsoluteUri,
                _ => value,
            };
            yield return (item.Name, identity);
        }
    }

    private static List<ProductChangeDeclaration> Read(BodyReader body, ValidationContext? context)
    {
        BodyReader? changes = body.Nested("changes", false);
        if (changes is null) return [];
        if (!changes.Has("repositories")) return Entry(changes, context, null, legacy: true) is { } single ? [single] : [];

        IReadOnlyList<BodyReader>? repositories = changes.NestedArray("repositories", true, allowEmpty: false);
        changes.NoOtherKeys();
        if (repositories is null) return [];
        if (changes.Element.GetProperty("repositories").GetArrayLength() > MaximumRepositories)
            changes.Error("body.length", "repositories", $"Declare at most {MaximumRepositories} checked repositories per product.");

        var entries = new List<ProductChangeDeclaration>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var resources = new HashSet<string>(StringComparer.Ordinal);
        foreach (BodyReader repository in repositories)
            if (Entry(repository, context, (keys, resources), legacy: false) is { } entry) entries.Add(entry);
        if (context is not null)
        {
            var destinations = new HashSet<RepositoryKey>();
            foreach (ProductChangeDeclaration entry in entries)
                if (context.Find(entry.Repository) is { Type: "resource" } resource
                    && RepositoryKeys(context.Model, resource, entry.Provider).Any(key => !destinations.Add(key)))
                {
                    changes.RelationshipError(RepositoryCode, "repositories", "A product can declare checked changes for a repository only once, including across resource revisions or resources at the same destination.");
                    break;
                }
        }
        return entries;
    }

    private static ProductChangeDeclaration? Entry(BodyReader reader, ValidationContext? context,
        (HashSet<string> Keys, HashSet<string> Repositories)? seen, bool legacy)
    {
        string? key = legacy ? DefaultKey : reader.Text("key", true, KeyLength, Patterns.Slug, "a lower-case kebab-case slug");
        string? role = legacy ? null : reader.Enum("role", true, Roles);
        string? provider = reader.Text("provider", true, 100, Patterns.Slug, "a provider id");
        string? repository = reader.Ulid("repository", true);
        string? target = reader.Text("target", true, 200);
        IReadOnlyList<string>? checks = reader.StringArray("requiredChecks", true, allowEmpty: true, maxItemLength: 200);
        if (seen is { } declarations)
        {
            if (key is not null && !declarations.Keys.Add(key))
                reader.Error("product.changes-key", "key", "A declaration key is unique within its product.");
            if (repository is not null && !declarations.Repositories.Add(repository))
                reader.Error(RepositoryCode, "repository", "A product can declare checked changes for a repository only once.");
        }

        if (context is not null && context.RequireReference(Field(context, reader, "repository"), repository, "resource") is { } resource)
        {
            if (EstateModel.BodyString(resource, "kind") != "repository")
                reader.RelationshipError("product.changes", "repository", "Changes require a repository resource.");
            else if (provider is not null && context.Model.IsCurrent(context.Record)
                && context.Model.AnotherCurrentProductDeclaresRepository(resource, provider, context.Record, legacy))
                reader.RelationshipError(RepositoryCode, "repository", "Only one current product can declare checked changes for a repository.");
        }

        if (!legacy)
        {
            string? mergeQueue = reader.Enum("mergeQueue", false, "required", "none");
            reader.StringArray("queueChecks", false, allowEmpty: true, maxItemLength: 200);
            if (reader.Has("queueChecks") && mergeQueue != "required")
                reader.Error("product.changes-queue", "queueChecks", "Queue checks require mergeQueue: required.");
            Settings(reader, target, context);
        }
        reader.NoOtherKeys();
        if (key is null || !legacy && role is null || repository is null || provider is null || target is null || checks is null) return null;
        JsonElement value = legacy ? JsonSerializer.SerializeToElement(new { key, repository, provider, target, requiredChecks = checks }) : reader.Element;
        return new(key, role, repository, provider, target, checks, value);
    }

    private static void Settings(BodyReader entry, string? target, ValidationContext? context)
    {
        // These are structural checks. The settings become effective under later work orders.
        var looser = new HashSet<string>(StringComparer.Ordinal);
        if (entry.Nested("settings", false) is { } settings)
        {
            if (settings.Nested("messages", false) is { } messages)
            {
                if (messages.Enum("blockedTerms", false, CommitMessages.Refuse, CommitMessages.Warn) == CommitMessages.Warn) looser.Add("messages.blockedTerms");
                if (messages.Text("trailer", false, CommitMessages.MaximumTrailer) is string trailer)
                {
                    if (trailer == "none") looser.Add("messages.trailer");
                    else if (!CommitMessages.IsTrailerLine(trailer)) messages.Error("body.value", "trailer", "Use one exact trailer line or none.");
                }
                messages.NoOtherKeys();
            }
            if (settings.Nested("guard", false) is { } guard)
            {
                if (guard.Enum("state", false, "on", "off") == "off") looser.Add("guard.state");
                if (guard.Enum("tags", false, "refused", "allowed") == "allowed") looser.Add("guard.tags");
                if (guard.StringArray("exemptBranches", false, maxItemLength: 200) is { Count: > 0 } patterns)
                {
                    looser.Add("guard.exemptBranches");
                    if (patterns.Count > 8 || patterns.Any(p => !PathPatterns.Valid(p) || p.Any(char.IsWhiteSpace)
                        || p.IndexOfAny(['?', '[', ']', '~', '^']) >= 0 || p.Contains("***", StringComparison.Ordinal)))
                        guard.Error("body.value", "exemptBranches", "Declare at most eight branch patterns, with * within a segment or ** across segments.");
                    if (target is not null && patterns.Any(p => p.Contains('*', StringComparison.Ordinal) ? PathPatterns.Matches(target, p) : p == target))
                        guard.Error(RelaxationCode, "exemptBranches", "A guard exemption must not match the declared target.");
                }
                guard.NoOtherKeys();
            }
            if (settings.Has("workflows"))
            {
                if (settings.Element.GetProperty("workflows").ValueKind == JsonValueKind.String)
                {
                    if (settings.Enum("workflows", true, "none") == "none") looser.Add("workflows");
                }
                else if (settings.Nested("workflows", true) is { } workflows)
                {
                    workflows.Text("allowList", true, 500, Patterns.RelativePath, "a normalized repository-relative allow-list path");
                    workflows.NoOtherKeys();
                }
            }
            if (settings.Enum("hostStatus", false, "required", "none") == "none") looser.Add("hostStatus");
            settings.NoOtherKeys();
        }

        foreach (BodyReader relaxation in entry.NestedArray("relaxations", false) ?? [])
        {
            string? setting = relaxation.Text("setting", true, 100);
            string? reason = relaxation.Text("reason", true, 2000);
            string? decision = relaxation.Ulid("decision", true);
            if (setting is null || !looser.Remove(setting))
                relaxation.Error(RelaxationCode, "setting", "Name one looser setting once. A default or stricter value takes no relaxation.");
            if (string.IsNullOrWhiteSpace(reason) || decision is null)
                relaxation.Error(RelaxationCode, "reason", "A relaxation needs a reason and the id of the operator's decision.");
            if (decision is not null && context is not null
                && (context.RequireReference(Field(context, relaxation, "decision"), decision, "decision") is not { } recorded
                    || recorded.AtTime > context.Record.AtTime))
                relaxation.RelationshipError(RelaxationCode, "decision", "A relaxation needs an operator decision already recorded in this estate.");
            relaxation.NoOtherKeys();
        }
        foreach (string setting in looser.Order(StringComparer.Ordinal))
            entry.Error(RelaxationCode, "relaxations", $"'{setting}' needs a reason and the operator's decision.");
    }

    private static string Field(ValidationContext context, BodyReader reader, string name) =>
        reader.Location[(context.Body.Location.Length + 1)..] + "." + name;
}
