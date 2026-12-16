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
    private static readonly JsonSerializerOptions IndentedInventory = new() { WriteIndented = true };
    private const string IdentitiesKey = "checkout-identities";
    private const string RemovalsKey = "guard-removals";
    private const string EnrollmentKey = "enrollment-pending";
    private const string DisplacedRegistrationKey = "displaced-registration";
    // Management resolves safe spelling aliases before writing. Windows folders can distinguish case.
    private static readonly StringComparer Paths = StringComparer.Ordinal;

    internal sealed record GuardEnrollment(string? Registration, bool KeepExisting);

    /// <summary>One clone to inspect for a pre-push guard, with its observed local identity when available.</summary>
    internal sealed record KnownClone(string Repository, string Path, bool Registered, string? Identity)
    {
        internal bool RemovalPending { get; init; }
        internal bool DisplacedRegistration { get; init; }
        internal GuardEnrollment? PendingEnrollment { get; init; }
        internal bool EnrollmentPending => PendingEnrollment is not null;
    }

    /// <summary>The registered clone of a repository resource, or null.</summary>
    public static string? Find(string estateId, string resourceId) => All(estateId).GetValueOrDefault(resourceId);

    /// <summary>Every registered clone of the estate's repositories, by resource id.</summary>
    public static IReadOnlyDictionary<string, string> All(string estateId) => Registered(Read(EstateLocations.ClonesPath(estateId)))
        .ToDictionary(clone => clone.Repository, clone => clone.Path, StringComparer.Ordinal);

    /// <summary>Every registered or additionally guarded clone this machine knows.</summary>
    internal static IReadOnlyList<KnownClone> Known(string estateId) => Known(Read(EstateLocations.ClonesPath(estateId)));

    /// <summary>Registers a clone and retains the previous one in the guarded inventory.</summary>
    public static void Register(string estateId, string resourceId, string clone)
    {
        using Inventory inventory = OpenInventory(estateId);
        inventory.Register(resourceId, clone, resourceId, identity: null);
    }

    internal static Inventory OpenInventory(string estateId) => new(EstateLocations.ClonesPath(estateId));

    /// <summary>Serializes guard mutations and their inventory updates for this estate.</summary>
    internal sealed class Inventory : IDisposable
    {
        private readonly string file;
        private readonly FileStream held;
        private JsonObject state;

        internal Inventory(string file)
        {
            this.file = file;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            held = File.Open(file + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            try { state = Read(file); }
            catch { held.Dispose(); throw; }
        }

        internal IReadOnlyList<KnownClone> Known() => RepositoryClones.Known(state);

        // A guard reservation can supply the checkout identity reported by Known without binding
        // an older registration. Enrollment must still verify that registration's provenance.
        internal string? RegistrationIdentity(string resourceId) => RegisteredClone(state, resourceId)?.Identity;

        internal IReadOnlyList<KnownClone> RemovalRows() => Registered(state).Concat(Guarded(state)).ToArray();

        internal void Register(string resourceId, string clone, string guardRepository, string? identity,
            IReadOnlyList<KnownClone>? verifiedRows = null, bool retainPendingEnrollment = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);
            ArgumentException.ThrowIfNullOrWhiteSpace(clone);
            string full = Path.GetFullPath(clone);
            RequireNoRemoval(full, identity, resourceId);
            KnownClone[] verifiedRegistrations = (verifiedRows ?? []).Where(row => row.Registered).ToArray();
            foreach (KnownClone row in verifiedRegistrations)
                RequireNoRemoval(row.Path, identity, row.Repository);
            Update(next =>
            {
                if (RegisteredClone(next, resourceId) is { } previous)
                {
                    if (Paths.Equals(previous.Path, full)) identity ??= previous.Identity;
                    else if (!verifiedRegistrations.Any(row => row.Repository == resourceId && Paths.Equals(row.Path, previous.Path)))
                    {
                        // The old row still needs the exact revision's provenance and may point inside the checkout.
                        if (previous.Identity is null)
                            AddGuard(next, previous.Repository, previous.Path, identity: null, displacedRegistration: true);
                        else
                            AddGuard(next, guardRepository, previous.Path, previous.Identity);
                    }
                }
                identity ??= Guarded(next).FirstOrDefault(guard => !guard.DisplacedRegistration
                    && guard.Repository == guardRepository && Paths.Equals(guard.Path, full))?.Identity;
                // The caller verified every selected registration. Upgrade its identity and replace
                // any legacy inside-tree path with the containing root in the same inventory write.
                foreach (KnownClone row in verifiedRegistrations)
                {
                    next[row.Repository] = full;
                    SetRegisteredIdentity(next, row.Repository, full, identity);
                }
                next[resourceId] = full;
                SetRegisteredIdentity(next, resourceId, full, identity);
                if (!retainPendingEnrollment) RemoveGuard(next, guardRepository, full);
            });
        }

        // Keep a first enrollment discoverable across interruption, without claiming that its guard is active.
        internal void TrackGuard(string resourceId, string clone, string identity,
            bool enrollmentPending = false, string? registration = null, bool keepExisting = false)
            => Update(next => AddGuard(next, resourceId, Path.GetFullPath(clone), identity,
                enrollmentPending ? new GuardEnrollment(registration, keepExisting) : null));

        internal bool MatchesPendingGuardEnrollment(string resourceId, string path, string identity, string? registration, bool keepExisting)
        {
            var proposed = new GuardEnrollment(registration, keepExisting);
            return !Guarded(state).Any(guard => guard.PendingEnrollment is { } pending
                && (Paths.Equals(guard.Path, path) || guard.Identity == identity)
                && (!Paths.Equals(guard.Path, path) || guard.Identity != identity || guard.Repository != resourceId || pending != proposed));
        }

        internal void CompleteGuardEnrollment(string resourceId, string clone, string identity, bool registered,
            IReadOnlyList<KnownClone> recovered)
            => Update(next =>
            {
                if (next[GuardedKey] is not JsonArray guards) return;
                for (int index = guards.Count - 1; index >= 0; index--)
                {
                    if (guards[index] is not JsonObject row || GuardedClone(row) is not { } guard)
                        continue;
                    if (guard.DisplacedRegistration && recovered.Contains(guard))
                    {
                        guards.RemoveAt(index);
                        continue;
                    }
                    if (!guard.EnrollmentPending
                        || guard.Repository != resourceId || !Paths.Equals(guard.Path, clone) || guard.Identity != identity)
                        continue;
                    if (registered) guards.RemoveAt(index);
                    else row.Remove(EnrollmentKey);
                }
            });

        internal void RequireNoRemoval(string path, string? identity, string? registration = null)
        {
            if (state[RemovalsKey] is not JsonObject removals) return;
            string? registeredPath = registration is null ? null : RegisteredClone(state, registration)?.Path;
            if (removals.ContainsKey(path) || registeredPath is not null && removals.ContainsKey(registeredPath)
                || identity is not null && removals.Any(pair => pair.Value is JsonObject row && Text(row["checkout"]) == identity))
                throw new InvalidOperationException("Finish the pending guard removal before enrolling this checkout.");
        }

        internal string? RemovalEvidence(string path, IReadOnlyList<KnownClone> selected)
        {
            if ((state[RemovalsKey] as JsonObject)?[path] is not { } pending) return null;
            if (pending is not JsonObject row || Text(row["rows"]) != RowSnapshot(selected) || Text(row["evidence"]) is not { } evidence)
                throw new InvalidOperationException("The pending guard removal names different inventory rows.");
            return evidence;
        }

        internal void BeginRemoval(string path, IReadOnlyList<KnownClone> selected, string checkout, string evidence)
        {
            if (RemovalEvidence(path, selected) is not null) throw new InvalidOperationException("A guard removal is already pending.");
            Update(next =>
            {
                if (next[RemovalsKey] is not JsonObject removals) next[RemovalsKey] = removals = new JsonObject();
                removals[path] = new JsonObject { ["checkout"] = checkout, ["rows"] = RowSnapshot(selected), ["evidence"] = evidence };
            });
        }

        internal void FinishRemoval(string path, IReadOnlyList<KnownClone> selected)
        {
            _ = RemovalEvidence(path, selected);
            Update(next =>
            {
                if (next[GuardedKey] is JsonArray guards)
                    for (int index = guards.Count - 1; index >= 0; index--)
                        if (GuardedClone(guards[index]) is { } guard && selected.Contains(guard))
                            guards.RemoveAt(index);
                if (next[RemovalsKey] is JsonObject removals)
                {
                    removals.Remove(path);
                    if (removals.Count == 0) next.Remove(RemovalsKey);
                }
            });
        }

        private static string RowSnapshot(IReadOnlyList<KnownClone> rows)
            => JsonSerializer.Serialize(rows.OrderBy(row => row.Repository, StringComparer.Ordinal)
                .ThenBy(row => row.Registered).ThenBy(row => row.Path, Paths).ThenBy(row => row.Identity, StringComparer.Ordinal));

        private void Update(Action<JsonObject> edit)
        {
            var next = (JsonObject)state.DeepClone();
            edit(next);
            if (JsonNode.DeepEquals(state, next)) return;
            string staging = file + "." + Guid.NewGuid().ToString("N");
            try
            {
                using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write))
                {
                    JsonSerializer.Serialize(stream, next, IndentedInventory);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(staging, file, overwrite: true);
            }
            catch
            {
                try { File.Delete(staging); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
                throw;
            }
            state = next;
        }

        public void Dispose() => held.Dispose();
    }

    private static KnownClone[] Known(JsonObject state)
    {
        KnownClone[] registered = Registered(state).ToArray();
        KnownClone[] guarded = Guarded(state).ToArray();
        var registeredPaths = registered.ToDictionary(clone => clone.Repository, clone => clone.Path, StringComparer.Ordinal);
        // An in-progress installation can verify a legacy registered path before its registration row is upgraded.
        return registered.Select(clone =>
            {
                KnownClone? guard = guarded.FirstOrDefault(guard => !guard.DisplacedRegistration
                    && guard.Repository == clone.Repository && Paths.Equals(guard.Path, clone.Path));
                return clone with
                {
                    Identity = clone.Identity ?? guard?.Identity,
                    PendingEnrollment = guard?.PendingEnrollment,
                };
            })
            .Concat(guarded.Where(clone => clone.DisplacedRegistration
                || !registeredPaths.TryGetValue(clone.Repository, out string? path) || !Paths.Equals(path, clone.Path)))
            .Select(clone => clone with { RemovalPending = (state[RemovalsKey] as JsonObject)?.ContainsKey(clone.Path) == true })
            .OrderBy(clone => clone.Repository, StringComparer.Ordinal).ThenBy(clone => clone.Path, Paths).ToArray();
    }

    private static void AddGuard(JsonObject state, string resource, string path, string? identity,
        GuardEnrollment? enrollment = null, bool displacedRegistration = false)
    {
        KnownClone? existing = Guarded(state).FirstOrDefault(clone => clone.Repository == resource
            && Paths.Equals(clone.Path, path) && clone.DisplacedRegistration == displacedRegistration);
        if (existing is not null && (identity is null || existing.Identity == identity)
            && (enrollment is null || existing.PendingEnrollment == enrollment)) return;
        RemoveGuard(state, resource, path, displacedRegistration);
        if (state[GuardedKey] is not JsonArray entries) state[GuardedKey] = entries = [];
        var row = new JsonObject { ["repository"] = resource, ["path"] = path, ["identity"] = identity };
        if (displacedRegistration)
            row[DisplacedRegistrationKey] = true;
        if (enrollment is { } pending)
            row[EnrollmentKey] = new JsonObject { ["registration"] = pending.Registration, ["keep-existing"] = pending.KeepExisting };
        entries.Add(row);
    }

    private static void RemoveGuard(JsonObject state, string resource, string path, bool displacedRegistration = false)
    {
        if (state[GuardedKey] is not JsonArray entries) return;
        for (int index = entries.Count - 1; index >= 0; index--)
            if (GuardedClone(entries[index]) is { } known && known.Repository == resource && Paths.Equals(known.Path, path)
                && known.DisplacedRegistration == displacedRegistration)
                entries.RemoveAt(index);
    }

    private static KnownClone? GuardedClone(JsonNode? node) => node is JsonObject row
        && Text(row["repository"]) is string repository && Text(row["path"]) is string path
        ? new(repository, path, false, Text(row["identity"]))
        {
            DisplacedRegistration = row[DisplacedRegistrationKey] is JsonValue value
                && value.TryGetValue(out bool displaced) && displaced,
            PendingEnrollment = ReadGuardEnrollment(row[EnrollmentKey]),
        }
        : null;

    private static GuardEnrollment? ReadGuardEnrollment(JsonNode? node) => node switch
    {
        null => null,
        JsonObject pending when pending["keep-existing"] is JsonValue option && option.TryGetValue(out bool keepExisting)
            && (pending["registration"] is null || Text(pending["registration"]) is not null)
            => new(Text(pending["registration"]), keepExisting),
        _ => throw new JsonException("The pending guard enrollment could not be read."),
    };

    private static KnownClone? RegisteredClone(JsonObject state, string repository)
    {
        if (Text(state[repository]) is not string path) return null;
        string? identity = state[IdentitiesKey] is JsonObject identities && identities[repository] is JsonObject entry
            && Paths.Equals(Text(entry["path"]), path) ? Text(entry["identity"]) : null;
        return new(repository, path, true, identity);
    }

    private static void SetRegisteredIdentity(JsonObject state, string resource, string path, string? identity)
    {
        if (identity is null)
        {
            if (state[IdentitiesKey] is JsonObject old) old.Remove(resource);
            return;
        }
        // Keep source paths readable by earlier clients and tie each identity to the path that supplied it.
        if (state[IdentitiesKey] is not JsonObject identities) state[IdentitiesKey] = identities = new JsonObject();
        identities[resource] = new JsonObject { ["path"] = path, ["identity"] = identity };
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static IEnumerable<KnownClone> Guarded(JsonObject state)
        => state[GuardedKey] is JsonArray entries ? entries.Select(GuardedClone).OfType<KnownClone>() : [];

    private static IEnumerable<KnownClone> Registered(JsonObject state)
        => state.Select(p => RegisteredClone(state, p.Key)).OfType<KnownClone>();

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
}
