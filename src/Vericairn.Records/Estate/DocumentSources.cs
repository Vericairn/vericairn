// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Model;

namespace Vericairn.Records.Estate;

/// <summary>
/// How a living document of another repository is read at a revision (the estate's design/living-documents.md § 8): a pack's
/// source, such as the software pack's git-file, reading from a clone of that repository registered on this machine.
/// </summary>
public interface IDocumentSource
{
    /// <summary>The source's name, namespace/name, as declarations name it.</summary>
    string Id { get; }

    /// <summary>The supported immutable snapshot interface version; legacy sources supply no snapshot interface.</summary>
    int SnapshotVersion => 0;

    /// <summary>Obtains a complete authorized input selection at the exact requested commit before rendering.</summary>
    DocumentSourceSelection ReadSelection(EstateModel model, RecordEnvelope declaration, string commit, DocumentGeneratorDescriptor generator) =>
        new(DocumentGenerationStatus.Unavailable, [], commit, "This source does not provide the versioned snapshot contract.");

    /// <summary>Reads the complete owned output inventory at that same exact commit, including unexpected files.</summary>
    DocumentFileInventory ReadInventory(EstateModel model, RecordEnvelope declaration, string commit) =>
        new(DocumentGenerationStatus.Unavailable, [], commit, "This source does not provide complete member inventories.");

    /// <summary>The commit at the head of the repository's clone here, or null when no clone is registered or it cannot be read.</summary>
    string? Head(EstateModel model, RecordEnvelope declaration);

    /// <summary>The commit a reference names in the clone, or null.</summary>
    string? Resolve(EstateModel model, RecordEnvelope declaration, string reference);

    /// <summary>True when the source can establish that one commit is an ancestor of another; false when unknown.</summary>
    bool IsAncestor(EstateModel model, RecordEnvelope declaration, string ancestor, string descendant) => false;

    /// <summary>The document's bytes at a commit, or null when that commit has no such file or no clone is registered here.</summary>
    byte[]? Read(EstateModel model, RecordEnvelope declaration, string commit);

    /// <summary>The content identity of covered paths at a commit, or null when it cannot be evaluated here.</summary>
    string? Covered(EstateModel model, RecordEnvelope declaration, IReadOnlyList<string> paths, string commit);

    /// <summary>True when a repository-relative path exists at a commit.</summary>
    bool Exists(EstateModel model, RecordEnvelope declaration, string commit, string path);

    /// <summary>Complete repository file changes between exact local publication commits; null before means the complete first publication.</summary>
    DocumentSourceChanges Changes(EstateModel model, RecordEnvelope declaration, string? before, string commit) =>
        new([], "This document source cannot compare publication commits.");
}

/// <summary>A repository-relative changed file and its added, modified or deleted status.</summary>
public sealed record DocumentSourceChange(string Path, string Kind);

/// <summary>A complete local comparison, or an explicit gap; an empty successful comparison means no changed files.</summary>
public sealed record DocumentSourceChanges(IReadOnlyList<DocumentSourceChange> Files, string? Problem = null);

/// <summary>The document sources installed here; registering one makes its name available to declarations.</summary>
public static class DocumentSources
{
    private static readonly Dictionary<string, IDocumentSource> Installed = new(StringComparer.Ordinal);

    /// <summary>Installs a source unless one of that name is installed; true when it was installed.</summary>
    public static bool Register(IDocumentSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (Installed)
        {
            if (!Installed.TryAdd(source.Id, source))
            {
                return false;
            }
        }

        LivingDocuments.Register(source.Id);
        return true;
    }

    /// <summary>The installed source of that name, or null.</summary>
    public static IDocumentSource? Find(string? id)
    {
        lock (Installed)
        {
            return id is null ? null : Installed.GetValueOrDefault(id);
        }
    }
}

/// <summary>Which clones of an estate's repositories this machine knows, in local configuration.</summary>
public static class RepositoryClones
{
    private const string GuardedKey = "guarded";
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>One clone to inspect for a pre-push guard.</summary>
    internal sealed record KnownClone(string Repository, string Path, bool Registered);

    /// <summary>The registered clone of a repository resource, or null.</summary>
    public static string? Find(string estateId, string resourceId) => All(estateId).GetValueOrDefault(resourceId);

    /// <summary>Every registered clone of the estate's repositories, by resource id.</summary>
    public static IReadOnlyDictionary<string, string> All(string estateId) => Registered(Read(EstateLocations.ClonesPath(estateId)));

    /// <summary>Every registered or additionally guarded clone this machine knows.</summary>
    internal static IReadOnlyList<KnownClone> Known(string estateId)
    {
        JsonObject state = Read(EstateLocations.ClonesPath(estateId));
        Dictionary<string, string> registered = Registered(state);
        return registered.Select(p => new KnownClone(p.Key, p.Value, true))
            .Concat(Guarded(state).Where(clone => !registered.TryGetValue(clone.Repository, out string? path) || !Paths.Equals(path, clone.Path)))
            .OrderBy(clone => clone.Repository, StringComparer.Ordinal).ThenBy(clone => clone.Path, Paths).ToArray();
    }

    /// <summary>Registers a clone and retains the previous one in the guarded inventory.</summary>
    public static void Register(string estateId, string resourceId, string clone) => Register(estateId, resourceId, clone, resourceId);

    internal static void Register(string estateId, string resourceId, string clone, string guardRepository)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(clone);
        string full = Path.GetFullPath(clone);
        Update(estateId, state =>
        {
            if (state[resourceId] is JsonValue previous && previous.TryGetValue(out string? path) && !Paths.Equals(path, full))
                AddGuard(state, guardRepository, path!);
            state[resourceId] = full;
        });
    }

    /// <summary>Remembers an additional guarded clone after its hook is installed.</summary>
    internal static void TrackGuard(string estateId, string resourceId, string clone)
        => Update(estateId, state => AddGuard(state, resourceId, Path.GetFullPath(clone)));

    /// <summary>Forgets an additional guarded clone, leaving its source registration in place if present.</summary>
    internal static void ForgetGuard(string estateId, string resourceId, string clone)
        => Update(estateId, state =>
        {
            if (state[GuardedKey] is not JsonArray entries) return;
            string full = Path.GetFullPath(clone);
            for (int index = entries.Count - 1; index >= 0; index--)
                if (Clone(entries[index]) is { } known && known.Repository == resourceId && Paths.Equals(known.Path, full))
                    entries.RemoveAt(index);
        });

    private static void AddGuard(JsonObject state, string resource, string path)
    {
        if (Guarded(state).Any(clone => clone.Repository == resource && Paths.Equals(clone.Path, path))) return;
        if (state[GuardedKey] is not JsonArray entries) state[GuardedKey] = entries = [];
        entries.Add(new JsonObject { ["repository"] = resource, ["path"] = path });
    }

    private static KnownClone? Clone(JsonNode? node) => node is JsonObject row
        && Text(row["repository"]) is string repository && Text(row["path"]) is string path
        ? new(repository, path, false) : null;

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static IEnumerable<KnownClone> Guarded(JsonObject state)
        => state[GuardedKey] is JsonArray entries ? entries.Select(Clone).OfType<KnownClone>() : [];

    private static Dictionary<string, string> Registered(JsonObject state)
        => state.Where(p => p.Key != GuardedKey && Text(p.Value) is not null)
            .ToDictionary(p => p.Key, p => Text(p.Value)!, StringComparer.Ordinal);

    private static JsonObject Read(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonNode.Parse(stream)?.AsObject() ?? throw new JsonException("The machine's clone inventory is not an object.");
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new();
        }
    }

    private static void Update(string estateId, Action<JsonObject> edit)
    {
        string file = EstateLocations.ClonesPath(estateId);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var held = File.Open(file + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        JsonObject state = Read(file);
        edit(state);
        string staging = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(staging, state.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(staging, file, overwrite: true);
        }
        finally { File.Delete(staging); }
    }
}
