// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Templates;

/// <summary>A template's exact content identity, never a permission or a mutable latest-version alias.</summary>
public sealed record TemplatePin(string Id, string Version, string Hash);

/// <summary>Template content contributed by the host or retained under docs/templates in the estate.</summary>
public static class TemplateCatalog
{
    private static readonly Dictionary<(string Id, string Version), TemplateDefinition> Installed = [];
    private static readonly HashSet<(string Id, string Version)> Retired = [];

    static TemplateCatalog()
    {
        foreach (TemplateDefinition definition in PresentationTemplates.Definitions) Register(definition);
        foreach (TemplateDefinition definition in FirstPartyTemplates.Definitions) Register(definition);
        foreach (TemplateDefinition definition in SoftwareFlows.Definitions) Register(definition);
        foreach (TemplateDefinition definition in StandingRoleFlows.Definitions) Register(definition);
        foreach (TemplateDefinition definition in StarterFlows.Definitions) Register(definition);
    }

    /// <summary>Registers immutable content. Retirement hides a version from new-instance selection but keeps it readable.</summary>
    public static void Register(TemplateDefinition definition, bool retired = false)
    {
        ArgumentNullException.ThrowIfNull(definition);
        lock (Installed)
        {
            var key = (definition.Id, definition.Version);
            if (Installed.TryGetValue(key, out TemplateDefinition? previous) && previous.Hash != definition.Hash)
                throw new InvalidOperationException("A template version cannot be replaced with different content.");
            Installed[key] = definition;
            if (retired) Retired.Add(key);
        }
    }

    /// <summary>Available versions, in identity and version order. Reading never upgrades an instance.</summary>
    public static IReadOnlyList<TemplateDefinition> All(EstateModel model, bool includeRetired = false) =>
        All(model, includeRetired, new FindingList());

    internal static TemplateDefinition[] All(EstateModel model, bool includeRetired, FindingList linkFindings)
    {
        ArgumentNullException.ThrowIfNull(model);
        return All(model.Root, includeRetired, linkFindings);
    }

    internal static TemplateDefinition[] All(string root, bool includeRetired, FindingList linkFindings)
    {
        Dictionary<(string Id, string Version), TemplateDefinition> definitions;
        lock (Installed) definitions = new(Installed);
        // A records-only snapshot, such as a policy basis, has no root: its retained content is read from the snapshot, never from the
        // process's working directory.
        if (!string.IsNullOrEmpty(root))
        {
            using IDisposable pin = EstateFiles.Pin(root);
            StringComparison extensionComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (string relative in EstateFiles.EnumerateFiles(root, "docs/templates", exactCase: true, reportLink: ReportLink))
            {
                if (!relative.StartsWith("docs/templates/", StringComparison.Ordinal) || !relative.EndsWith(".json", extensionComparison)) continue;
                if (!DocumentPatterns.IsSafePath(relative)) throw new InvalidOperationException("An output path is not a safe document destination.");
                byte[]? bytes;
                try { bytes = EstateFiles.TryReadAllBytes(root, relative, exactCase: true); }
                catch (EstatePathRefusedException refused) when (ReportLink(refused)) { continue; }
                if (bytes is null) continue;
                TemplateDefinition definition;
                try
                {
                    using JsonDocument json = CanonicalJson.Parse(bytes);
                    definition = TemplateDefinition.Read(json.RootElement);
                }
                catch (CanonicalJsonException error) { throw new InvalidOperationException("Template content must be valid canonical JSON.", error); }
                var key = (definition.Id, definition.Version);
                if (definitions.TryGetValue(key, out TemplateDefinition? other) && other.Hash != definition.Hash)
                    throw new InvalidOperationException("Two different contracts claim the same template version.");
                definitions[key] = definition;
            }
        }
        lock (Installed)
            return definitions.Values.Where(d => includeRetired || !Retired.Contains((d.Id, d.Version)))
                .OrderBy(d => d.Id, StringComparer.Ordinal).ThenBy(d => d.Version, StringComparer.Ordinal).ToArray();

        bool ReportLink(EstatePathRefusedException refused) =>
            EstateFiles.ReportInCloneLoadLink(root, refused, linkFindings);
    }

    /// <summary>Resolves an exact retained pin, including a retired version, or refuses a missing or changed contract.</summary>
    public static TemplateDefinition Resolve(EstateModel model, TemplatePin pin) => Resolve(model, pin, new FindingList());

    internal static TemplateDefinition Resolve(EstateModel model, TemplatePin pin, FindingList linkFindings)
    {
        ArgumentNullException.ThrowIfNull(pin);
        var links = new FindingList();
        try
        {
            return ResolveRetained(pin, All(model, includeRetired: true, links), links);
        }
        finally
        {
            ReportLinks(links, linkFindings);
        }
    }

    internal static TemplateDefinition ResolveRetained(TemplatePin pin, IReadOnlyList<TemplateDefinition> definitions, FindingList links)
    {
        ArgumentNullException.ThrowIfNull(pin);
        TemplateDefinition? definition = definitions.SingleOrDefault(d => d.Id == pin.Id && d.Version == pin.Version && d.Hash == pin.Hash);
        if (definition is not null) return definition;

        const string missing = "The exact pinned template content is unavailable or has changed.";
        if (links.Count == 0) throw new InvalidOperationException(missing);

        // Pins have no file path. Report the skipped entries without attributing a particular pin to unread bytes.
        string paths = string.Join(", ", links.Sorted().Select(link => JsonSerializer.Serialize(link.Location)));
        throw new TemplateLinksUnavailableException($"{missing} Skipped template links: {paths}.");
    }

    internal static void ReportLinks(FindingList links, FindingList findings)
    {
        foreach (Finding link in links)
        {
            if (!findings.Contains(link)) findings.Add(link);
        }
    }

    /// <summary>
    /// Resolves an exact pin from the installed contracts, including a retired version, or from retained content read elsewhere, such
    /// as a policy basis's inventory; refuses a missing or changed contract.
    /// </summary>
    public static TemplateDefinition Resolve(TemplatePin pin, IEnumerable<TemplateDefinition> retained)
    {
        ArgumentNullException.ThrowIfNull(pin);
        ArgumentNullException.ThrowIfNull(retained);
        TemplateDefinition? definition;
        lock (Installed) definition = Installed.GetValueOrDefault((pin.Id, pin.Version));
        definition ??= retained.FirstOrDefault(d => d.Id == pin.Id && d.Version == pin.Version && d.Hash == pin.Hash);
        if (definition is null || definition.Hash != pin.Hash)
            throw new InvalidOperationException("The exact pinned template content is unavailable or has changed.");
        return definition;
    }

    /// <summary>Reads the optional template pin of a living-document declaration.</summary>
    public static TemplatePin? Pin(RecordEnvelope declaration)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        JsonElement template = TJson.Object(declaration.Body, "template");
        return TJson.Text(template, "id") is { } id && TJson.Text(template, "version") is { } version && TJson.Text(template, "hash") is { } hash
            ? new(id, version, hash) : null;
    }
}

// An exact pin was unavailable in a catalog with unread links. A load can show the goal as unavailable, but its
// dependent records cannot be admitted without their rules.
internal sealed class TemplateLinksUnavailableException(string message) : InvalidOperationException(message);
