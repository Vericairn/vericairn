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

    internal CheckedChangeSettings Settings { get; init; } = CheckedChangeSettings.Default;

    /// <summary>The hash of the canonical entry, independent of the product revision carrying it.</summary>
    public string Hash => ContentHash.Sha256(CanonicalJson.SerializeUtf8(Entry));
}

/// <summary>Reads and validates both record forms of a product's checked repository declarations.</summary>
public static partial class ProductChanges
{
    /// <summary>The implicit key of a single-form declaration.</summary>
    public const string DefaultKey = "default";

    /// <summary>The repository roles a list entry can name.</summary>
    internal static readonly ImmutableArray<string> RepositoryRoles = ["code", "estate", "profile", "site", "tools", "docs", "other"];

    internal const int KeyLength = 24;
    private const int MaximumRepositories = 16;
    internal const string RepositoryCode = "product.changes-repository";
    private const string ReaderMarker = "requiresReader";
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

    // The body-only reader establishes the entry's shape. Judge the exact replacement against its signed revision before
    // a view compares the approved value with the live estate policy.
    internal static bool HasApprovedTrailerReplacement(EstateModel model, RecordEnvelope product, ProductChangeDeclaration declaration)
    {
        var findings = new FindingList();
        var context = new ValidationContext(model, product, findings);
        var entry = new BodyReader(declaration.Entry, context.Body.Location + ".changes.repositories", findings, context.Format);
        CheckedChangeSettings settings = ReadSettings(entry, declaration.Target, context, new(() => MessagesAt(context)));
        return !findings.HasErrors && settings.Relaxations.Any(item => item.Setting == CheckedChangeSettings.TrailerSetting);
    }

    internal static bool HasRequiredReader(JsonElement productBody)
    {
        JsonElement entries = PolicyRecords.Property(PolicyRecords.Property(productBody, "changes"), "repositories");
        return entries.ValueKind == JsonValueKind.Array && entries.EnumerateArray().Any(entry =>
            PolicyRecords.Property(PolicyRecords.Property(entry, "settings"), ReaderMarker).ValueKind == JsonValueKind.True);
    }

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
        if (!changes.Has("repositories")) return Entry(changes, context, null, legacy: true, null) is { } single ? [single] : [];

        IReadOnlyList<BodyReader>? repositories = changes.NestedArray("repositories", true, allowEmpty: false);
        changes.NoOtherKeys();
        if (repositories is null) return [];
        if (changes.Element.GetProperty("repositories").GetArrayLength() > MaximumRepositories)
            changes.Error("body.length", "repositories", $"Declare at most {MaximumRepositories} checked repositories per product.");

        var entries = new List<ProductChangeDeclaration>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var resources = new HashSet<string>(StringComparer.Ordinal);
        Lazy<CommitMessages.Settings>? estate = context is null ? null : new(() => MessagesAt(context));
        foreach (BodyReader repository in repositories)
            if (Entry(repository, context, (keys, resources), legacy: false, estate) is { } entry) entries.Add(entry);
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
        (HashSet<string> Keys, HashSet<string> Repositories)? seen, bool legacy, Lazy<CommitMessages.Settings>? estate)
    {
        string? key = legacy ? DefaultKey : reader.Text("key", true, KeyLength, Patterns.Slug, "a lower-case kebab-case slug");
        string? role = legacy ? null : reader.Enum("role", true, RepositoryRoles);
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

        CheckedChangeSettings settings = CheckedChangeSettings.Default;
        if (!legacy)
        {
            string? mergeQueue = reader.Enum("mergeQueue", false, "required", "none");
            reader.StringArray("queueChecks", false, allowEmpty: true, maxItemLength: 200);
            if (reader.Has("queueChecks") && mergeQueue != "required")
                reader.Error("product.changes-queue", "queueChecks", "Queue checks require mergeQueue: required.");
            settings = ReadSettings(reader, target, context, estate);
            if (checks is not null) ValidateDomainChecks(reader, settings, checks);
        }
        reader.NoOtherKeys();
        if (key is null || !legacy && role is null || repository is null || provider is null || target is null || checks is null) return null;
        JsonElement value = legacy ? JsonSerializer.SerializeToElement(new { key, repository, provider, target, requiredChecks = checks }) : reader.Element;
        return new(key, role, repository, provider, target, checks, value) { Settings = settings };
    }

    private static partial void ValidateDomainChecks(BodyReader reader, CheckedChangeSettings settings, IReadOnlyList<string> checks);

    private static CheckedChangeSettings ReadSettings(BodyReader entry, string? target, ValidationContext? context,
        Lazy<CommitMessages.Settings>? estate)
    {
        var values = CheckedChangeSettings.Default;
        CommitMessages.Settings? messageDefaults = null;
        BodyReader? settings = entry.Nested("settings", false);
        bool marked = settings?.Flag(ReaderMarker, false) == true;
        if (settings is not null)
        {
            if (settings.Nested("messages", false) is { } messages)
            {
                string? level = messages.Enum("blockedTerms", false, CommitMessages.Refuse, CommitMessages.Warn);
                string? trailer = messages.Text("trailer", false, CommitMessages.MaximumTrailer);
                if (level == CommitMessages.Warn || trailer is not null) messageDefaults = estate?.Value;
                if (trailer is not null and not "none")
                {
                    if (!CommitMessages.IsTrailerLine(trailer))
                        messages.Error("body.value", "trailer", "Use one exact trailer line or none.");
                    else if (marked && messageDefaults is not null && CommitMessages.HoldsBlockedTerm(trailer, messageDefaults.Lists.SelectMany(list => list.Terms)))
                        messages.RelationshipError("product.changes-trailer", "trailer", "A required trailer cannot contain a blocked term.");
                }
                values = values with { BlockedTerms = level, Trailer = trailer };
                messages.NoOtherKeys();
            }
            values = values with { Domain = CheckedChangeSettingProfile.Read(settings, target, RelaxationCode) };
            settings.NoOtherKeys();
        }

        ImmutableArray<CheckedChangeRelaxation> relaxations = ReadRelaxations(entry, context, values, messageDefaults, marked);
        if (settings is not null)
        {
            bool requiresMessages = values.BlockedTerms == CommitMessages.Refuse || values.HasExactTrailer;
            if (settings.Has(ReaderMarker) && (!marked || !requiresMessages && relaxations.IsEmpty))
                settings.Error("product.changes-reader", ReaderMarker, "Set requiresReader to true when requiring an exact trailer, refusing blocked terms or recording a relaxation.");
        }

        // The first list reader validated these fields but did not use them. A signed, marked revision opts in
        // to the new judgment and is refused by readers whose closed settings shape does not know the marker.
        if (!marked) return CheckedChangeSettings.Default with { Domain = values.Domain };
        if (!relaxations.IsEmpty && context is not null && !context.HasRole(context.Record.By, Roles.Operator))
            entry.RelationshipError(RelaxationCode, "relaxations", "Have the operator sign this revision to apply its checked-change relaxations.");
        return values with { Relaxations = relaxations };
    }

    private static ImmutableArray<CheckedChangeRelaxation> ReadRelaxations(BodyReader entry, ValidationContext? context,
        CheckedChangeSettings values, CommitMessages.Settings? estate, bool marked)
    {
        string[] settings = [CheckedChangeSettings.BlockedTermsSetting, CheckedChangeSettings.TrailerSetting, .. values.Domain.LooserSettings];
        // Older readers allowed these rows even when an explicit warn or none equaled the estate default.
        var remaining = new HashSet<string>(settings.Where(setting =>
            (!IsReplacement(setting) || marked) && values.IsLooser(setting, marked ? estate : null)), StringComparer.Ordinal);
        var relaxations = ImmutableArray.CreateBuilder<CheckedChangeRelaxation>();
        foreach (BodyReader relaxation in entry.NestedArray("relaxations", false) ?? [])
        {
            string? setting = relaxation.Text("setting", true, 100);
            string? reason = relaxation.Text("reason", true, 2000);
            string? decision = relaxation.Ulid("decision", true);
            if (setting is null || !remaining.Remove(setting))
            {
                const string problem = "Name one looser setting once. A default or stricter value takes no relaxation.";
                if (setting is not null && values.IsLooser(setting, null) && !values.IsLooser(setting, estate) && (!IsReplacement(setting) || marked))
                    relaxation.RelationshipError(RelaxationCode, "setting", problem);
                else relaxation.Error(RelaxationCode, "setting", problem);
            }
            if (string.IsNullOrWhiteSpace(reason) || decision is null)
                relaxation.Error(RelaxationCode, "reason", "A relaxation needs a reason and the id of the operator's decision.");
            else if (setting is not null)
                relaxations.Add(new(setting, reason, decision));
            if (decision is not null && context is not null
                && (context.RequireReference(Field(context, relaxation, "decision"), decision, "decision") is not { } recorded
                    || (marked ? !DecisionType.OperatorRecordedBefore(context.Model, recorded, context.Record)
                        : recorded.AtTime > context.Record.AtTime)))
                relaxation.RelationshipError(RelaxationCode, "decision", marked
                    ? "A relaxation needs a decision the operator recorded before this product revision."
                    : "A historical relaxation needs a decision recorded no later than this product revision.");
            relaxation.NoOtherKeys();
        }
        foreach (string setting in remaining.Where(setting => values.IsLooser(setting, estate)).Order(StringComparer.Ordinal))
        {
            if (IsReplacement(setting)) continue;
            bool message = setting is CheckedChangeSettings.BlockedTermsSetting or CheckedChangeSettings.TrailerSetting;
            if (message && context is null) continue; // Reading a pinned entry alone has no estate defaults to compare.
            if (message) entry.RelationshipError(RelaxationCode, "relaxations", $"'{setting}' needs a reason and the operator's decision.");
            else entry.Error(RelaxationCode, "relaxations", $"'{setting}' needs a reason and the operator's decision.");
        }
        // A stored exact line could replace the estate's requirements before this rule. Keep that record valid.
        // Messages keeps the estate's live requirements whenever the exact line lacks the approval.
        if (values.HasExactTrailer && estate is not null && context is not null
            && (context.CheckingBody || context.Model.IsProposed(context.Record))
            && values.IsLooser(CheckedChangeSettings.TrailerSetting, estate)
            && !relaxations.Any(item => IsReplacement(item.Setting)))
            entry.Error(RelaxationCode, "relaxations", "'messages.trailer' needs a reason and the operator's decision.");

        return relaxations.ToImmutable();

        bool IsReplacement(string setting) => setting == CheckedChangeSettings.TrailerSetting && values.HasExactTrailer;
    }

    private static CommitMessages.Settings MessagesAt(ValidationContext context)
    {
        // Validate against the policies already recorded at this revision. Later policy amendments do not rewrite signed history.
        EstateModel model = context.Model;
        RecordEnvelope[] policies = model.OfType("estate-policy").Where(policy => GoalRules.Before(policy, context.Record) && model.Counts(policy)
            && (!model.SupersededBy.TryGetValue(policy.Id, out string? next) || !GoalRules.Before(model.ById[next], context.Record))).ToArray();
        return CommitMessages.In(model, context.Record.AtTime, policies);
    }

    private static string Field(ValidationContext context, BodyReader reader, string name) =>
        reader.Location[(context.Body.Location.Length + 1)..] + "." + name;
}
