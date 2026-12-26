// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Updates;
using Vericairn.Runtime.Events;
using Vericairn.Runtime.Search;
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Upgrade;

/// <summary>Whether the release an estate is pinned to before an upgrade can still read it after.</summary>
/// <param name="PreviousPin">The pin before, as the plan describes it.</param>
/// <param name="Readability">readable, one-way or unconfirmed.</param>
/// <param name="Reasons">What the previous release cannot read, or whose reading cannot be confirmed.</param>
public sealed record UpgradeReadability(string PreviousPin, string Readability, IReadOnlyList<string> Reasons)
{
    /// <summary>The previous release reads the manifest and every record after the upgrade.</summary>
    public const string Readable = "readable";

    /// <summary>The previous release cannot read the estate after the upgrade.</summary>
    public const string OneWay = "one-way";

    /// <summary>The previous pin is a source build whose release is unknown, and the upgrade adds something a release first reads.</summary>
    public const string Unconfirmed = "unconfirmed";
}

/// <summary>A restore point as an upgrade made it: where it is kept and what it holds.</summary>
public sealed record RestorePoint(string Id, string CreatedAt, string? Commit, bool Clean, string Directory, string StateDirectory, string StateHash, IReadOnlyList<string> Files)
{
    internal string? EstateFilesHash { get; init; }

    // What was seen of the working tree beside the commit. Null without a commit.
    internal string? WorkingTree { get; init; }

    internal static string? DescribeWorkingTree(string? commit, bool? clean) => commit is null ? null : clean switch
    {
        true => "clean",
        false => "uncommitted-changes",
        null => "not-checked",
    };
}

internal sealed record RestoreEstateFile(string Path, long? Bytes, string? Hash)
{
    internal bool WasPresent => Hash is not null;
}

internal sealed class UpgradeRestorePointException(string message, Exception? inner = null) : IOException(message, inner);

/// <summary>
/// The way back from an upgrade (FIX-145, decision 01M7H0P65X2QXTPCQC6JEY7MNG). Before applying, an upgrade checks whether the previous release
/// can still read the estate after it: a release refuses a record format, a manifest field or a kind of record it does not know, so an
/// upgrade that moves the record format, or adds to the manifest or the records something the previous release predates, is one-way, and
/// applying it needs explicit confirmation. Before writing anything, an applied upgrade records a restore point: the estate repository's
/// commit and an export of this machine's local state for the clone, from which the stated steps return to the previous release.
/// </summary>
public static class UpgradeReturns
{
    /// <summary>The format of a restore point's description file.</summary>
    public const string RestorePointFormat = "vericairn.restore-point/1";

    /// <summary>The directory, beside a clone's live store, that holds its restore points.</summary>
    public const string RestorePointsDirectory = "restore-points";

    internal const string EstateFilesDirectory = "estate-files";
    internal const string EstatePathsFileName = "estate-paths";
    internal const string EstateCopiesFileName = "estate-copies";
    internal const string StatePathsFileName = "state-paths";

    /// <summary>
    /// Of what an upgrade itself can add, each manifest field and each kind of record it writes, with the first published release that reads
    /// it: a release before that refuses the manifest or the record.
    /// </summary>
    internal static readonly (string Thing, string Release, string Description)[] Introduced =
    [
        ("manifest:vericairn.release", "0.8.3", "the manifest's pin of a verified dependency observation"),
        ("record:observation/vericairn-release", "0.8.3", "a vericairn-release observation of a published dependency"),
        ("manifest:vericairn.line", "0.9.0", "the manifest's followed release line"),
        ("manifest:vericairn.channel", "0.9.0", "the manifest's followed channel"),
        ("manifest:firstAuthority", "0.9.2", "the manifest's first authority"),
        ("record:history-checkpoint", "0.9.2", "a history checkpoint record"),
        ("record:operator-request/instruction-review", "0.9.5", "an upgrade instruction review request"),
        ("record:operator-request/checked-change-conversion", CheckedChangeUpgrade.Version, "a checked-change conversion request pinned to a verified dependency's migration"),
    ];

    /// <summary>
    /// Whether the release pinned before an upgrade reads the estate after it: the record format the manifest states after it, each manifest
    /// field and each kind of record the upgrade adds that the estate does not hold already. What the estate holds already, the previous
    /// release has been reading.
    /// </summary>
    public static UpgradeReadability Check(EstateModel model, UpgradePlan plan, byte[] manifestAfter, IReadOnlyList<string> writes)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(manifestAfter);
        ArgumentNullException.ThrowIfNull(writes);
        EstateManifest before = model.Manifest ?? throw new InvalidOperationException("The estate has no usable manifest.");
        string? version = before.Mode == "release" ? before.Version : null;
        var reasons = new List<string>();
        long reads = PreviousReads(model, version) ?? before.RecordFormat;
        bool oneWay = plan.ToFormat > reads;
        if (oneWay)
            reasons.Add($"the estate moves from record format {plan.FromFormat} to {plan.ToFormat}, and {plan.FromPin} reads record formats up to {reads}");

        var added = new List<string>();
        using FileStream? manifest = EstateFiles.TryOpen(model.Root, EstateLayout.ManifestPath);
        using (JsonDocument old = JsonDocument.Parse(manifest is not null ? EstateFiles.ReadAllBytes(manifest) : "{}"u8.ToArray()))
        using (JsonDocument next = JsonDocument.Parse(manifestAfter))
        {
            foreach ((string thing, _, _) in Introduced.Where(i => i.Thing.StartsWith("manifest:", StringComparison.Ordinal)))
            {
                string[] path = thing["manifest:".Length..].Split('.');
                if (Has(next.RootElement, path) && !Has(old.RootElement, path)) added.Add(thing);
            }
        }

        foreach (string written in writes.Distinct(StringComparer.Ordinal))
        {
            bool held = written switch
            {
                "record:observation/vericairn-release" => model.Current("observation").Any(VericairnReleaseObservation.Is),
                "record:history-checkpoint" => model.OfType("history-checkpoint").Any(),
                "record:operator-request/instruction-review" => model.OfType("operator-request").Any(InstructionReviewUpgrade.IsRequest),
                "record:operator-request/checked-change-conversion" => model.OfType("operator-request").Any(r => CheckedChangeUpgrade.IsRequest(r) && r.Subject?.Type == "migration"),
                _ => true,
            };
            if (!held) added.Add(written);
        }

        bool unconfirmed = false;
        foreach (string thing in added)
        {
            (_, string release, string description) = Introduced.First(i => i.Thing == thing);
            if (version is null)
            {
                unconfirmed = true;
                reasons.Add($"{plan.FromPin} is a source build whose release is unknown, so whether it reads {description}, which {release} first reads, cannot be confirmed");
            }
            else if (Compare(version, release) < 0)
            {
                oneWay = true;
                reasons.Add($"{plan.FromPin} predates {description}, which {release} first reads");
            }
        }

        string readability = oneWay ? UpgradeReadability.OneWay : unconfirmed ? UpgradeReadability.Unconfirmed : UpgradeReadability.Readable;
        return new(plan.FromPin, readability, reasons);
    }

    // The record formats the previous release reads, from its release record or dependency observation when the estate holds one.
    private static long? PreviousReads(EstateModel model, string? version)
    {
        if (version is null) return null;
        RecordEnvelope? release = EstateUpgrade.RecordedTargets(model, version).FirstOrDefault()
            ?? model.Current("observation").Where(VericairnReleaseObservation.Is).FirstOrDefault(r => r.Body.GetProperty("facts").TryGetProperty("version", out JsonElement v) && v.GetString() == version);
        if (release is null) return null;
        JsonElement data = VericairnReleaseObservation.ReleaseBody(release);
        if (!data.TryGetProperty("recordFormat", out JsonElement format) || format.ValueKind != JsonValueKind.Object) return null;
        if (format.TryGetProperty("reads", out JsonElement reads) && reads.ValueKind == JsonValueKind.Array)
        {
            long[] formats = [.. reads.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Number && r.TryGetInt64(out _)).Select(r => r.GetInt64())];
            if (formats.Length > 0) return formats.Max();
        }

        return format.TryGetProperty("writes", out JsonElement writes) && writes.TryGetInt64(out long written) ? written : null;
    }

    private static bool Has(JsonElement element, IReadOnlyList<string> path)
    {
        foreach (string name in path)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element)) return false;
        }

        return true;
    }

    // Major, minor and patch compared as numbers; a prerelease counts as before its release, so it is never assumed to read what it introduced.
    internal static int Compare(string version, string release)
    {
        static (long, long, long, bool) Parse(string text)
        {
            string core = text.Split('+')[0];
            bool prerelease = core.Contains('-', StringComparison.Ordinal);
            string[] parts = core.Split('-')[0].Split('.');
            long Part(int i) => i < parts.Length && long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out long n) ? n : 0;
            return (Part(0), Part(1), Part(2), prerelease);
        }

        (long a1, long a2, long a3, bool ap) = Parse(version);
        (long b1, long b2, long b3, bool bp) = Parse(release);
        int order = (a1, a2, a3).CompareTo((b1, b2, b3));
        return order != 0 ? order : ap == bp ? 0 : ap ? -1 : 1;
    }

    /// <summary>
    /// Test seam (FIX-174): called with the path of each database a restore point exported, once it is written and before it is checked.
    /// </summary>
    internal static Action<string>? ExportWritten { get; set; }

    /// <summary>
    /// Records a restore point before an upgrade writes anything: a consistent copy of the clone's live store and every other file of its
    /// local state beside it (the daemon's endpoint, locks and temporary files excepted), with an inventory of their hashes, in a new
    /// directory beside the live store under the user's Vericairn home. It also keeps and verifies the manifest and any other estate
    /// files the upgrade will replace. Nothing is written to the estate.
    /// </summary>
    /// <remarks>
    /// From 0.9.5 (FIX-174), the live store and every other SQLite database beside it are exported from their files on disk, whatever
    /// session the upgrade opened, through <see cref="SqliteExport"/>, each with its <c>-wal</c>, <c>-shm</c> and <c>-journal</c> left
    /// out, and each copy is checked before the upgrade goes on: a copy that is missing, fails SQLite's integrity check or holds other row
    /// counts than its database throws a <see cref="SqliteExportException"/>, and the restore point is removed, so nothing is applied.
    /// The command line's upgrade with no daemon opens the estate read-only, and a repository-synced estate's read-only session holds its
    /// records in a transient store in memory, not in the live store's file; an export through that session's connection wrote no file.
    /// A repository-synced clone with no live store on disk, which only read-only sessions have opened, has none to keep, and its restore
    /// point holds none. The restore point is recorded while the upgrade holds the clone's writer lock alone, as a cache rebuild does, so
    /// no other runtime on this machine that honours the lock writes the live store or a database beside it during the copies; while
    /// another runtime holds the lock, the upgrade is refused before anything is made. Each copy's own check of a change during the copy
    /// stays as a second line, for a process that writes without the lock.
    /// </remarks>
    internal static RestorePoint Record(EstateSession session, string fromPin, string toPin, string? commit, bool? clean, DateTimeOffset now,
        IEnumerable<string>? replacedEstateFiles = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        string clone = Path.GetDirectoryName(session.Live.Path)!;
        // Every writable session holds the lock shared for its lifetime, so holding it alone means no other is open, and none opens, until
        // the restore point is recorded. A writable session applying the upgrade, as the daemon's, gives up its own share for the hold.
        EstateSession.WritersHeldAlone writers;
        try
        {
            writers = session.HoldWritersAlone() ?? throw new SqliteExportException(session.IsReadOnly
                ? "a runtime has this estate open on this machine and holds its writer lock: a daemon, an MCP server ('vericairn mcp serve', as an AI client or a run starts it) or another command in flight, so the clone's local state could change while the restore point copies it. Run the upgrade through the daemon serving the estate, or after stopping the daemon ('vericairn runtime stop'), closing any MCP server and letting other commands finish"
                : "another runtime on this machine has this estate open beside the one applying the upgrade: an MCP server ('vericairn mcp serve', as an AI client or a run starts it) or a command in flight, and holds its writer lock, so the clone's local state could change while the restore point copies it. Let it finish or close it, then run the upgrade again through this runtime");
        }
        catch (IOException exception) when (exception.Message == LiveStoreRecovery.ShareNotRetaken)
        {
            throw new SqliteExportException(exception.Message, exception);
        }

        string id = Ulid.NewUlid().Value;
        string directory = Path.Combine(clone, RestorePointsDirectory, id);
        string state = Path.Combine(directory, "state");
        try
        {
            RestorePoint recorded;
            try
            {
                recorded = RecordHeld(session, fromPin, toPin, commit, clean, now, clone, id, directory, state, replacedEstateFiles ?? []);
            }
            finally
            {
                // The hold ends here, inside the try, so that a writable session that cannot take its share of the lock back discards the
                // restore point and refuses the upgrade: no upgrade applies while that runtime holds no share.
                writers.Dispose();
            }

            return recorded;
        }
        catch (IOException exception) when (exception.Message == LiveStoreRecovery.ShareNotRetaken)
        {
            Discard(directory);
            throw new SqliteExportException(exception.Message, exception);
        }
        catch
        {
            Discard(directory);
            throw;
        }
    }

    private static RestorePoint RecordHeld(EstateSession session, string fromPin, string toPin, string? commit, bool? clean, DateTimeOffset now,
        string clone, string id, string directory, string state, IEnumerable<string> replacedEstateFiles)
    {
        OwnerOnlyState.CreateDirectory(Path.Combine(clone, RestorePointsDirectory));
        OwnerOnlyState.CreateDirectory(directory);
        OwnerOnlyState.CreateDirectory(state);
        string[] estatePaths = [.. replacedEstateFiles.Append(EstateLayout.ManifestPath).Distinct(StringComparer.Ordinal)];
        IReadOnlyList<RestoreEstateFile> estateFiles = CaptureEstateFiles(session.Root, directory, estatePaths);
        string live = Path.GetFileName(session.Live.Path);
        bool synced = session.Profile == "repository-synced";
        if (File.Exists(session.Live.Path))
            ExportDatabase(session.Live.Path, state, live, synced);
        else if (!synced)
            throw new SqliteExportException($"{live}, the live store that holds this local-only estate's records, is not on this machine's disk. {Recovery(live, live, synced)}");

        // The live store, the daemon's endpoint, temporary files and locks are left out before any file is opened: the writer lock this
        // upgrade holds alone refuses even a reader's handle.
        string[] files = [.. Directory.EnumerateFiles(clone).Select(Path.GetFileName).OfType<string>()
            .Where(name => !name.StartsWith(live, StringComparison.Ordinal) && name is not "daemon.json" && !name.EndsWith(".tmp", StringComparison.Ordinal) && !name.EndsWith(".lock", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)];
        var databases = new HashSet<string>(files.Where(name =>
            name is EventJournal.FileName or KeywordIndex.FileName or "objects.db" || SqliteExport.IsDatabase(Path.Combine(clone, name))), StringComparer.Ordinal);
        foreach (string name in files)
        {
            string file = Path.Combine(clone, name);
            // A database's -wal, -shm and -journal are in its export, never copied as files a runtime may be writing.
            if (SqliteExport.Sidecars.Any(sidecar => name.EndsWith(sidecar, StringComparison.Ordinal) && databases.Contains(name[..^sidecar.Length]))) continue;
            if (new FileInfo(file).LinkTarget is not null) continue;
            if (databases.Contains(name))
                ExportDatabase(file, state, live, synced);
            else
                File.Copy(file, Path.Combine(state, name));
        }

        var inventory = new JsonArray();
        var names = new List<string>();
        foreach (string file in Directory.EnumerateFiles(state).Order(StringComparer.Ordinal))
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            using FileStream stream = File.OpenRead(file);
            inventory.Add(new JsonObject { ["name"] = Path.GetFileName(file), ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(stream)), ["bytes"] = stream.Length });
            names.Add(Path.GetFileName(file));
        }

        ValidateEstatePaths(names);
        OwnerOnlyState.WriteAllBytes(Path.Combine(directory, StatePathsFileName), ReturnPaths(names));
        using JsonDocument listed = JsonDocument.Parse(inventory.ToJsonString());
        string stateHash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(CanonicalJson.SerializeUtf8(listed.RootElement)));
        string createdAt = RecordParser.FormatTimestamp(now);
        string? workingTree = RestorePoint.DescribeWorkingTree(commit, clean);
        var description = new JsonObject
        {
            ["format"] = RestorePointFormat, ["id"] = id, ["createdAt"] = createdAt, ["estate"] = session.Manifest.Estate,
            ["fromPin"] = fromPin, ["toPin"] = toPin, ["commit"] = commit, ["clean"] = clean == true, ["workingTree"] = workingTree,
            ["state"] = inventory.DeepClone(), ["stateHash"] = stateHash,
        };
        string estateFilesHash = WriteEstateInventory(directory, description, estateFiles);
        var restore = new RestorePoint(id, createdAt, commit, clean == true, directory, state, stateHash, names)
            { EstateFilesHash = estateFilesHash, WorkingTree = workingTree };
        VerifyEstateFiles(restore, session.Root, verifyOriginal: true);
        return restore;
    }

    /// <summary>Keeps earlier bytes for generated outputs identified after the upgrade's proposed records have been prepared.</summary>
    internal static RestorePoint ExtendEstateFiles(EstateSession session, RestorePoint restore, IEnumerable<string> paths)
    {
        (JsonObject description, IReadOnlyList<RestoreEstateFile>? files) = ReadEstateFiles(restore, session.Root, verifyOriginal: true);
        if (files is null)
            throw new UpgradeRestorePointException("The restore point has no estate file inventory to extend.");
        string[] additional = [.. paths.Except(files.Select(file => file.Path), StringComparer.Ordinal)];
        if (additional.Length == 0) return restore;

        ValidateEstatePaths(files.Select(file => file.Path).Concat(additional));
        IReadOnlyList<RestoreEstateFile> copies = CaptureEstateFiles(session.Root, restore.Directory, additional);
        string hash = WriteEstateInventory(restore.Directory, description, files.Concat(copies));
        RestorePoint extended = restore with { EstateFilesHash = hash };
        VerifyEstateFiles(extended, session.Root, verifyOriginal: true);
        return extended;
    }

    /// <summary>Verifies the inventory and its copies before a return step names them. Older restore points have no estate file inventory.</summary>
    internal static IReadOnlyList<RestoreEstateFile>? VerifyEstateFiles(RestorePoint restore, string estateRoot, bool verifyOriginal = false) =>
        ReadEstateFiles(restore, estateRoot, verifyOriginal).Files;

    private static List<RestoreEstateFile> CaptureEstateFiles(string estateRoot, string directory, IReadOnlyList<string> paths)
    {
        ValidateEstatePaths(paths);
        string copies = Path.Combine(directory, EstateFilesDirectory);
        OwnerOnlyState.CreateDirectory(copies);
        using IDisposable pin = EstateFiles.Pin(estateRoot);
        var files = new List<RestoreEstateFile>();
        foreach (string relative in paths)
        {
            try
            {
                byte[]? bytes = EstateFiles.TryReadAllBytes(estateRoot, relative, exactCase: true);
                if (bytes is null)
                {
                    files.Add(new(relative, null, null));
                    continue;
                }

                string destination = Path.Combine(copies, relative.Replace('/', Path.DirectorySeparatorChar));
                OwnerOnlyState.CreateDirectory(Path.GetDirectoryName(destination)!, copies);
                OwnerOnlyState.WriteAllBytes(destination, bytes);
                files.Add(new(relative, bytes.LongLength, ContentHash.Sha256(bytes)));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                throw new UpgradeRestorePointException($"The restore point could not copy '{relative}' from the estate.", exception);
            }
        }

        return files;
    }

    private static string WriteEstateInventory(string directory, JsonObject description, IEnumerable<RestoreEstateFile> files)
    {
        RestoreEstateFile[] ordered = [.. files.OrderBy(file => file.Path, StringComparer.Ordinal)];
        var inventory = new JsonArray();
        foreach (RestoreEstateFile file in ordered)
            inventory.Add(new JsonObject { ["path"] = file.Path, ["bytes"] = file.Bytes, ["sha256"] = file.Hash });
        string hash = InventoryHash(inventory);
        description["estateFiles"] = inventory;
        description["estateFilesHash"] = hash;
        OwnerOnlyState.WriteAllBytes(Path.Combine(directory, EstatePathsFileName), ReturnPaths(ordered.Select(file => file.Path)));
        OwnerOnlyState.WriteAllBytes(Path.Combine(directory, EstateCopiesFileName), ReturnPaths(ordered.Where(file => file.WasPresent).Select(file => file.Path)));
        WriteDescription(directory, description);
        return hash;
    }

    // The return steps read these exact UTF-8 lines with the platform shell.
    private static byte[] ReturnPaths(IEnumerable<string> paths) =>
        Encoding.UTF8.GetBytes(string.Concat(paths.Select(path => path + "\n")));

    private static string InventoryHash(JsonArray inventory)
    {
        using JsonDocument entries = JsonDocument.Parse(inventory.ToJsonString());
        return ContentHash.Sha256(CanonicalJson.SerializeUtf8(entries.RootElement));
    }

    private static void WriteDescription(string directory, JsonObject description)
    {
        using JsonDocument written = JsonDocument.Parse(description.ToJsonString());
        OwnerOnlyState.WriteAllBytes(Path.Combine(directory, "restore-point.json"), CanonicalJson.SerializePrettyUtf8(written.RootElement));
    }

    private static (JsonObject Description, IReadOnlyList<RestoreEstateFile>? Files) ReadEstateFiles(
        RestorePoint restore, string estateRoot, bool verifyOriginal)
    {
        try
        {
            string clone = Path.GetDirectoryName(Path.GetDirectoryName(restore.Directory))!;
            string point = $"{RestorePointsDirectory}/{restore.Id}";
            using IDisposable restorePin = EstateFiles.Pin(clone);
            using IDisposable estatePin = EstateFiles.Pin(estateRoot);
            using FileStream input = EstateFiles.TryOpen(clone, $"{point}/restore-point.json", exactCase: true, singleLink: true)
                ?? throw new UpgradeRestorePointException("The restore point description is missing.");
            if (JsonNode.Parse(input) is not JsonObject description || description["format"]?.GetValue<string>() != RestorePointFormat
                || description["id"]?.GetValue<string>() != restore.Id)
                throw new UpgradeRestorePointException("The restore point description does not identify this restore point.");

            if (restore.EstateFilesHash is null && !description.ContainsKey("estateFiles") && !description.ContainsKey("estateFilesHash"))
                return (description, null);
            if (description["estateFiles"] is not JsonArray inventory || description["estateFilesHash"]?.GetValue<string>() is not { } declaredHash)
                throw new UpgradeRestorePointException("The restore point's estate file inventory is missing.");

            RestoreEstateFile[] files = [.. inventory.Select(ReadEstateFile)];
            ValidateEstatePaths(files.Select(file => file.Path));
            if (!files.Any(file => file.Path == EstateLayout.ManifestPath && file.WasPresent))
                throw new UpgradeRestorePointException($"The restore point has no copy of '{EstateLayout.ManifestPath}'.");
            if (InventoryHash(inventory) != declaredHash || restore.EstateFilesHash is { } expectedHash && expectedHash != declaredHash)
                throw new UpgradeRestorePointException("The restore point's estate file inventory hash does not match.");

            byte[] expectedPaths = ReturnPaths(files.Select(file => file.Path));
            using FileStream? paths = EstateFiles.TryOpen(clone, $"{point}/{EstatePathsFileName}", exactCase: true, singleLink: true);
            if (paths is null || paths.Length != expectedPaths.Length || !EstateFiles.ReadAllBytes(paths).AsSpan().SequenceEqual(expectedPaths))
                throw new UpgradeRestorePointException("The restore point's estate path list does not match its inventory.");

            byte[] expectedCopies = ReturnPaths(files.Where(file => file.WasPresent).Select(file => file.Path));
            using FileStream? copyPaths = EstateFiles.TryOpen(clone, $"{point}/{EstateCopiesFileName}", exactCase: true, singleLink: true);
            if (copyPaths is null || copyPaths.Length != expectedCopies.Length || !EstateFiles.ReadAllBytes(copyPaths).AsSpan().SequenceEqual(expectedCopies))
                throw new UpgradeRestorePointException("The restore point's estate copy list does not match its inventory.");

            string copies = $"{point}/{EstateFilesDirectory}";
            string[] expected = [.. files.Where(file => file.WasPresent).Select(file => $"{copies}/{file.Path}").Order(StringComparer.Ordinal)];
            if (!EstateFiles.EnumerateFiles(clone, copies, exactCase: true).SequenceEqual(expected, StringComparer.Ordinal))
                throw new UpgradeRestorePointException("The restore point's estate file directory does not match its inventory.");

            foreach (RestoreEstateFile file in files)
            {
                using FileStream? copy = EstateFiles.TryOpen(clone, $"{copies}/{file.Path}", exactCase: true, singleLink: true);
                if (!Matches(copy, file))
                    throw new UpgradeRestorePointException($"The restore point's copy of '{file.Path}' does not match its hash and size.");
                // The destination must also be safe, even when the upgrade has already changed its contents.
                using FileStream? original = EstateFiles.TryOpen(estateRoot, file.Path, exactCase: true);
                if (verifyOriginal && !Matches(original, file))
                    throw new UpgradeRestorePointException($"'{file.Path}' changed while the restore point was being prepared.");
            }

            return (description, files);
        }
        catch (Exception exception) when (exception is not UpgradeRestorePointException
            && exception is IOException or UnauthorizedAccessException or JsonException or CanonicalJsonException or InvalidOperationException or FormatException)
        {
            throw new UpgradeRestorePointException("The restore point's estate files could not be verified.", exception);
        }
    }

    private static RestoreEstateFile ReadEstateFile(JsonNode? entry)
    {
        if (entry is not JsonObject file || file["path"] is not JsonValue pathValue || !pathValue.TryGetValue(out string? path) || path is null
            || !file.ContainsKey("sha256") || !file.ContainsKey("bytes"))
            throw new UpgradeRestorePointException("The restore point's estate file inventory has an invalid entry.");
        if (file["sha256"] is null && file["bytes"] is null) return new(path, null, null);
        if (file["sha256"] is not JsonValue hashValue || !hashValue.TryGetValue(out string? hash) || !ContentHash.IsValid(hash)
            || file["bytes"] is not JsonValue bytesValue || !bytesValue.TryGetValue(out long bytes) || bytes < 0)
            throw new UpgradeRestorePointException("The restore point's estate file inventory has an invalid hash or size.");
        return new(path, bytes, hash);
    }

    private static bool Matches(FileStream? stream, RestoreEstateFile file) => stream is null
        ? !file.WasPresent : stream.Length == file.Bytes && ContentHash.Sha256Stream(stream) == file.Hash;

    private static void ValidateEstatePaths(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            if (!EstateFiles.IsSafeRelativePath(path) || path.Contains('\\', StringComparison.Ordinal)
                || path.Contains(':', StringComparison.Ordinal) || path.Any(char.IsControl) || !seen.Add(path))
                throw new UpgradeRestorePointException("The restore point's estate file inventory has an unsafe or repeated path.");
        }
    }

    private static void ExportDatabase(string file, string state, string live, bool synced)
    {
        string name = Path.GetFileName(file);
        try
        {
            SqliteExport.Export(file, Path.Combine(state, name), ExportWritten);
        }
        catch (SqliteExportException exception) when (!exception.SourceChanged)
        {
            throw new SqliteExportException($"{exception.Message}. {Recovery(name, live, synced)}", exception);
        }
    }

    private static string Recovery(string name, string live, bool synced)
    {
        string remedy = name switch
        {
            _ when name == live && synced => "run 'vericairn estate cache rebuild' to rebuild this clone's live store from the repository's records",
            _ when name == live => "recover the live store and its sidecars from a known-good backup",
            KeywordIndex.FileName => "move the search index and its sidecars aside and run 'vericairn search index --rebuild'",
            EventJournal.FileName => "move the event journal and its sidecars aside so the daemon can start a new journal",
            "objects.db" => "recover the object store and its sidecars from a known-good backup",
            _ => "move the database and its sidecars aside if it can be rebuilt, or recover them from a known-good backup",
        };
        return $"Stop any daemon and let other commands using the estate finish. If the database is damaged or missing, {remedy}. Then retry the upgrade";
    }

    /// <summary>
    /// Removes a restore point an upgrade that did not apply had made, and from 0.9.5 (FIX-174) the directory of restore points with it
    /// when no other is kept there, so a refused upgrade leaves this machine's state as it was.
    /// </summary>
    internal static void Discard(string directory)
    {
        try
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            string? points = Path.GetDirectoryName(Path.GetFullPath(directory));
            if (points is not null && Path.GetFileName(points) == RestorePointsDirectory && Directory.Exists(points) && !Directory.EnumerateFileSystemEntries(points).Any())
                Directory.Delete(points);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A restore point left behind holds only this machine's own state, beside its live store.
        }
    }
}
