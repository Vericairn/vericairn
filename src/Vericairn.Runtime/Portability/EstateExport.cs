// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Runtime.Store;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Runtime.Portability;

/// <summary>What an export contains, as written into its manifest entry.</summary>
/// <param name="Id">Export id.</param>
/// <param name="Estate">Estate id (the charter's first record).</param>
/// <param name="CreatedAt">Creation time.</param>
/// <param name="Profile">Profile of the source.</param>
/// <param name="Records">Record files included.</param>
/// <param name="Objects">Objects included.</param>
/// <param name="Documents">Documents and other repository files included.</param>
/// <param name="InventoryHash">Hash of the inventory entry.</param>
public sealed record ExportSummary(string Id, string Estate, string CreatedAt, string Profile, int Records, int Objects, int Documents, string InventoryHash);

/// <summary>
/// Portability: an export is a zip holding the estate's records, objects, manifest and documents with a verified
/// inventory; a restore verifies every byte against that inventory before anything is used. An export carries
/// records and bytes, never keys, sessions or authority.
/// </summary>
public static class EstateExport
{
    /// <summary>Entry name of the inventory.</summary>
    public const string InventoryEntry = "export/inventory.json";

    /// <summary>Entry name of the export description.</summary>
    public const string SummaryEntry = "export/export.json";

    // Inventory modes, as Git records them: an executable member and every other member.
    internal const string ExecutableMode = "100755";
    internal const string RegularMode = "100644";

    private static readonly string[] CopiedTopLevel = ["estate", "design", "docs", "README.md", "LICENSE", "bootstrap", "bootstrap.ps1", ".gitattributes", ".gitignore", ".mailmap", ".github"];

    // Group and other execute follow the umask when a restore creates an executable file, as Git does on checkout.
    private const UnixFileMode ExecutableCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
    private const UnixFileMode RegularCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite;

    /// <summary>Writes an export of an opened estate to a zip file.</summary>
    public static ExportSummary Write(EstateSession session, string zipPath, string? by = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        if (File.Exists(zipPath))
        {
            throw new IOException($"{zipPath} already exists; exports are never overwritten.");
        }

        string root = session.Root;
        using IDisposable pin = EstateFiles.Pin(root);
        EstateFiles.ValidateTree(root);
        IReadOnlyList<string> instructions = OwnerInstructionFiles(root);
        IReadOnlyList<RecordFile> records = session.Files();
        IReadOnlyList<string> hashes = session.Objects.List();
        string[] files = [.. CopiedTopLevel.SelectMany(entry => EstateFiles.EnumerateFiles(root, entry).Order(StringComparer.Ordinal)), .. instructions];

        // Publish only a complete archive. A path can be replaced after the preflight, before its bytes are opened.
        zipPath = Path.GetFullPath(zipPath);
        string directory = Path.GetDirectoryName(zipPath)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, Path.GetRandomFileName());
        var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            ExportSummary summary;
            using (output)
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
            {
                summary = WriteArchive(zip, session, records, hashes, files, by);
            }
            File.Move(temporary, zipPath, overwrite: false);
            return summary;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static ExportSummary WriteArchive(ZipArchive zip, EstateSession session, IReadOnlyList<RecordFile> records,
        IReadOnlyList<string> hashes, string[] files, string? by)
    {
        var inventory = new JsonArray();
        string createdAt = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow);
        string id = Ulid.NewUlid().Value;
        int objects = 0;
        foreach (RecordFile record in records)
        {
            Add(zip, inventory, record.Path, record.Bytes, executable: false);
        }

        foreach (string hash in hashes)
        {
            byte[]? bytes = session.Objects.Read(hash);
            if (bytes is not null)
            {
                Add(zip, inventory, EstateLayout.ObjectsDirectory + "/" + hash[ContentHash.Prefix.Length..], bytes, executable: false);
                objects++;
            }
        }

        foreach (string path in files)
        {
            byte[] bytes = EstateFiles.ReadAllBytes(session.Root, path, out int unixMode);
            // Windows has no execute bit. Estate initialization always makes the POSIX bootstrap executable.
            bool executable = OperatingSystem.IsWindows() ? path == "bootstrap" : (unixMode & (int)UnixFileMode.UserExecute) != 0;
            Add(zip, inventory, path, bytes, executable);
        }

        byte[] inventoryBytes = Canonical(inventory);
        string inventoryHash = ContentHash.Sha256(inventoryBytes);
        WriteEntry(zip, InventoryEntry, inventoryBytes);
        var summary = new JsonObject
        {
            ["format"] = "vericairn.export/1",
            ["id"] = id,
            ["estate"] = session.Manifest.Estate,
            ["createdAt"] = createdAt,
            ["by"] = by,
            ["profile"] = session.Profile,
            ["vericairn"] = session.Manifest.Describe(),
            ["records"] = records.Count,
            ["objects"] = objects,
            ["documents"] = files.Length,
            ["inventoryHash"] = inventoryHash,
            ["carries"] = "records and bytes; no keys, sessions, credentials or authority",
        };
        WriteEntry(zip, SummaryEntry, Canonical(summary));
        return new ExportSummary(id, session.Manifest.Estate, createdAt, session.Profile, records.Count, objects, files.Length, inventoryHash);
    }

    /// <summary>Verifies an export against its inventory without extracting anything. Returns the summary and the problems found.</summary>
    public static (ExportSummary? Summary, FindingList Findings) Verify(string zipPath) =>
        ReadArchive(zipPath, ZipFile.OpenRead, destination: null);

    private static VerifiedExport Verify(IReadOnlyList<ZipArchiveEntry> entries, string zipPath)
    {
        var findings = new FindingList();
        var verified = new VerifiedExport(findings);
        // ZIP stores Unix file type in the high word and DOS/Windows attributes in the low word.
        const int unixFileType = 0xf000, unixSymbolicLink = 0xa000;
        if (entries.FirstOrDefault(entry => ((entry.ExternalAttributes >>> 16) & unixFileType) == unixSymbolicLink
            || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0) is { } link)
        {
            findings.Error("export.entry-link", link.FullName, "Symbolic links and reparse points are refused.");
            return verified;
        }

        var members = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        var paths = new ExportPaths(findings);
        foreach (ZipArchiveEntry entry in entries)
        {
            if (!members.TryAdd(entry.FullName, entry))
            {
                findings.Error("export.entry-duplicate", entry.FullName, $"Duplicate archive member '{entry.FullName}'; each name must identify exactly one member, including export metadata.");
            }

            paths.Add(entry.FullName, entry.FullName.EndsWith('/'));
        }

        if (!members.TryGetValue(InventoryEntry, out ZipArchiveEntry? inventoryEntry)
            || !members.TryGetValue(SummaryEntry, out ZipArchiveEntry? summaryEntry))
        {
            findings.Error("export.format", zipPath, "Not a Vericairn export: the inventory or the summary entry is missing.");
            return verified;
        }

        // There must be one unambiguous identity for every name before even metadata is consumed.
        if (findings.HasErrors)
        {
            return verified;
        }

        ExportSummary? summary = ReadMetadata(summaryEntry, ParseSummary);
        if (summary is null || ReadMetadata(inventoryEntry, bytes => ParseInventory(bytes, summary.InventoryHash)) is not { } inventory)
        {
            return verified;
        }

        if (!inventory.HashMatches)
        {
            findings.Error("export.inventory", InventoryEntry, "The inventory does not match the hash in the export summary.");
            return verified;
        }

        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (InventoryMember item in inventory.Members)
        {
            string path = item.Path;
            if (!listed.Add(path))
            {
                findings.Error("export.inventory-duplicate", path, $"Duplicate inventory path '{path}'; each member must be listed exactly once.");
                continue;
            }

            paths.Add(path, directory: false);
            if (path is InventoryEntry or SummaryEntry || path.EndsWith('/'))
            {
                findings.Error("export.inventory-path", path, "The inventory may list only payload files, not export metadata or directories.");
                continue;
            }

            if (!members.TryGetValue(path, out ZipArchiveEntry? entry))
            {
                findings.Error("export.entry-missing", path, "Listed in the inventory but absent from the export.");
                continue;
            }

            // An export written before 0.9.3 records no mode; its members restore as they always did.
            if (item.Mode is not (null or ExecutableMode or RegularMode))
            {
                findings.Error("export.entry-mode", path, $"Refusing the mode {JsonSerializer.Serialize(item.Mode)} of '{path}': a member is a regular file, {ExecutableMode} when executable and {RegularMode} otherwise; a restore never creates a link, a directory or any other kind of file.");
                continue;
            }

            if (ReadMember(entry) is not { } bytes)
            {
                continue;
            }

            if (bytes.LongLength != item.Size || ContentHash.Sha256(bytes) != item.Hash)
            {
                findings.Error("export.entry-hash", path, "The entry's bytes do not match the inventory.");
                continue;
            }

            verified.Members.Add(new VerifiedMember(entry, item.Size, item.Hash, item.Mode == ExecutableMode));
        }

        foreach (ZipArchiveEntry entry in members.Values)
        {
            if (entry.FullName is InventoryEntry or SummaryEntry) continue;
            if (entry.FullName.EndsWith('/'))
            {
                _ = ReadMember(entry);
            }
            else if (!listed.Contains(entry.FullName))
            {
                findings.Error("export.entry-unlisted", entry.FullName, "Present in the export but not in the inventory.");
            }
        }

        verified.Summary = summary;
        return verified;

        T? ReadMetadata<T>(ZipArchiveEntry entry, Func<byte[], T> parse) where T : class
        {
            if (ReadMember(entry, metadata: true) is not { } bytes)
            {
                return null;
            }

            try
            {
                return parse(bytes);
            }
            catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                findings.Error("export.format", entry.FullName, "The export metadata has invalid JSON or missing or invalid fields.");
                return null;
            }
        }

        byte[]? ReadMember(ZipArchiveEntry entry, bool metadata = false)
        {
            byte[]? bytes = ExportZip.ReadEntry(entry, out bool truncated);
            if (bytes is null)
            {
                if (metadata && truncated)
                {
                    findings.Error("export.format", entry.FullName, "The export metadata entry is shorter than its declared ZIP length.");
                }
                else
                {
                    findings.Error("export.entry-data", entry.FullName, "The archive entry is encrypted, damaged or has an invalid ZIP checksum.");
                }
            }

            return bytes;
        }
    }

    private static ExportSummary ParseSummary(byte[] bytes)
    {
        using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
        JsonElement summary = document.RootElement;
        if (MetadataString(summary.GetProperty("format")) != "vericairn.export/1")
        {
            throw new FormatException();
        }

        if (summary.TryGetProperty("by", out JsonElement by) && by.ValueKind != JsonValueKind.Null) _ = MetadataString(by);
        if (summary.TryGetProperty("vericairn", out JsonElement version)) _ = MetadataString(version);
        if (summary.TryGetProperty("carries", out JsonElement carries)) _ = MetadataString(carries);

        string createdAt = MetadataString(summary.GetProperty("createdAt"));
        string profile = MetadataString(summary.GetProperty("profile"));
        if (!RecordParser.IsTimestamp(createdAt) || profile is not ("repository-synced" or "local-only"))
        {
            throw new FormatException();
        }

        return new ExportSummary(
            MetadataText(summary.GetProperty("id")),
            MetadataText(summary.GetProperty("estate")),
            createdAt,
            profile,
            MetadataCount(summary.GetProperty("records")),
            MetadataCount(summary.GetProperty("objects")),
            MetadataCount(summary.GetProperty("documents")),
            MetadataHash(summary.GetProperty("inventoryHash")));
    }

    private static ParsedInventory ParseInventory(byte[] bytes, string expectedHash)
    {
        using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var members = new List<InventoryMember>();
        foreach (JsonElement item in document.RootElement.EnumerateArray())
        {
            long size = item.GetProperty("bytes").GetInt64();
            if (size < 0) throw new FormatException();
            members.Add(new InventoryMember(
                MetadataText(item.GetProperty("path")),
                size,
                MetadataHash(item.GetProperty("hash")),
                item.TryGetProperty("mode", out JsonElement mode) ? MetadataString(mode) : null));
        }

        return new ParsedInventory(members, ContentHash.Sha256(bytes) == expectedHash);
    }

    private static string MetadataString(JsonElement value) => value.GetString() ?? throw new FormatException();

    private static string MetadataText(JsonElement value)
    {
        string text = MetadataString(value);
        return string.IsNullOrWhiteSpace(text) ? throw new FormatException() : text;
    }

    private static string MetadataHash(JsonElement value)
    {
        string hash = MetadataString(value);
        return ContentHash.IsValid(hash) ? hash : throw new FormatException();
    }

    private static int MetadataCount(JsonElement value)
    {
        int count = value.GetInt32();
        return count < 0 ? throw new FormatException() : count;
    }

    /// <summary>
    /// Restores a verified export into an empty directory as a repository-synced estate (its records as files),
    /// whatever the source profile was. All entries must verify before extraction starts. Returns the summary.
    /// </summary>
    public static ExportSummary Restore(string zipPath, string destination) => Restore(zipPath, destination, ZipFile.OpenRead);

    internal static ExportSummary Restore(string zipPath, string destination, Func<string, ZipArchive> openArchive)
    {
        (ExportSummary? summary, FindingList findings) = TryRestore(zipPath, destination, openArchive);
        if (summary is null || findings.HasErrors)
        {
            throw new InvalidOperationException("The export does not verify: " + string.Join("; ", findings.Select(f => $"{f.Location}: {f.Message}")));
        }

        return summary;
    }

    // The CLI needs structured verification findings without opening a separate preview archive.
    internal static (ExportSummary? Summary, FindingList Findings) TryRestore(string zipPath, string destination) =>
        TryRestore(zipPath, destination, ZipFile.OpenRead);

    private static (ExportSummary? Summary, FindingList Findings) TryRestore(string zipPath, string destination, Func<string, ZipArchive> openArchive)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        return ReadArchive(zipPath, openArchive, destination);
    }

    private static (ExportSummary? Summary, FindingList Findings) ReadArchive(string zipPath, Func<string, ZipArchive> openArchive, string? destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        if (!File.Exists(zipPath))
        {
            var findings = new FindingList();
            findings.Error("export.missing", zipPath, "The export file does not exist.");
            return (null, findings);
        }

        // Keep this archive open through extraction. Never resolve a name again or reopen the source path.
        ZipArchive? zip = null;
        try
        {
            IReadOnlyList<ZipArchiveEntry> entries;
            try
            {
                zip = openArchive(zipPath);
                entries = zip.Entries;
            }
            catch (InvalidDataException)
            {
                var findings = new FindingList();
                findings.Error("export.format", zipPath, "The export is not a readable ZIP archive.");
                return (null, findings);
            }

            VerifiedExport verified = Verify(entries, zipPath);
            if (destination is not null && verified.Summary is not null && !verified.Findings.HasErrors)
            {
                Extract(verified.Members, Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)));
            }

            return (verified.Summary, verified.Findings);
        }
        finally
        {
            zip?.Dispose();
        }
    }

    private static void Extract(List<VerifiedMember> members, string destination)
    {
        // An absent destination can have absent parents. Find an existing boundary, then pin it before creating anything.
        string ancestor = Path.GetDirectoryName(destination) ?? destination;
        while (!Directory.Exists(ancestor) && Path.GetDirectoryName(ancestor) is string parent) ancestor = parent;
        string relativeDestination = EstateLayout.Relative(ancestor, destination);
        string[] destinationParts = relativeDestination == "." ? [] : relativeDestination.Split('/');
        try
        {
            using OpenedDirectory anchor = OpenRoot(ancestor);
            ThroughDirectories(anchor, destinationParts, destinationParts.Length, ExtractMembers);
        }
        catch (LinkRefusedException link) { throw new EstatePathRefusedException(Path.GetFileName(link.Path)); }

        void ExtractMembers(OpenedDirectory root)
        {
            if (root.Names().Any())
            {
                throw new InvalidOperationException("The destination must be empty; a restore never merges into existing material.");
            }

            foreach (VerifiedMember member in members)
            {
                string relative = member.Entry.FullName;
                // The open archive fixes its identity, but a writer holding that same file can still change its bytes.
                if (ExportZip.ReadEntry(member.Entry) is not { } bytes || bytes.LongLength != member.Size || ContentHash.Sha256(bytes) != member.Hash)
                {
                    throw new InvalidOperationException($"The export changed after verification: '{relative}' no longer matches the inventory. "
                        + "The destination, any directories created for this restore, and any files already restored remain. "
                        + "Retry with a fresh export into an empty directory.");
                }

                if (relative == EstateLayout.ManifestPath) bytes = AsRepositorySynced(bytes);
                string[] names = relative.Split('/');
                ThroughDirectories(root, names, names.Length - 1, directory =>
                {
                    try
                    {
                        using var file = directory.CreateFile(names[^1], member.Executable ? ExecutableCreateMode : RegularCreateMode);
                        using var output = new FileStream(file, FileAccess.Write);
                        output.Write(bytes);
                    }
                    catch (LinkRefusedException) { throw new EstatePathRefusedException(relative); }
                });
            }
        }
    }

    private static void ThroughDirectories(OpenedDirectory root, string[] names, int count, Action<OpenedDirectory> action)
    {
        var held = new Stack<OpenedDirectory>();
        OpenedDirectory directory = root;
        try
        {
            for (int index = 0; index < count; index++)
            {
                try { directory = directory.OpenOrCreateDirectory(names[index]); }
                catch (LinkRefusedException) { throw new EstatePathRefusedException(string.Join("/", names, 0, index + 1)); }
                held.Push(directory);
            }
            action(directory);
        }
        finally
        {
            while (held.TryPop(out OpenedDirectory? child)) child.Dispose();
        }
    }

    private sealed record VerifiedMember(ZipArchiveEntry Entry, long Size, string Hash, bool Executable);
    private sealed record InventoryMember(string Path, long Size, string Hash, string? Mode);
    private sealed record ParsedInventory(List<InventoryMember> Members, bool HashMatches);

    private sealed class VerifiedExport(FindingList findings)
    {
        public ExportSummary? Summary { get; set; }

        public FindingList Findings { get; } = findings;

        public List<VerifiedMember> Members { get; } = [];
    }

    private static byte[] AsRepositorySynced(byte[] manifestBytes)
    {
        JsonNode? node = JsonNode.Parse(manifestBytes);
        if (node is JsonObject manifest)
        {
            manifest["profile"] = "repository-synced";
            return Canonical(manifest);
        }

        return manifestBytes;
    }

    // From 0.9.4 (FIX-135), the owner's agent instruction files at the root travel with the export, each named exactly as
    // EstateLayout.OwnerInstructionFiles names it: the root is listed rather than probed by name, so a differently cased file on a
    // case-insensitive volume is never exported under the owner's name. An entry of that name that is a directory is no instruction
    // file, and estate check reports it. Anything else that is not a regular file is refused, judged from its status without opening
    // it: following a link would export bytes from outside the estate under the owner's name, a restore never makes a link, and opening
    // a FIFO, a device or a socket would wait or read without end.
    private static IReadOnlyList<string> OwnerInstructionFiles(string root)
    {
        var files = new List<string>();
        foreach (string name in EstateFiles.RootNames(root))
        {
            if (!EstateLayout.OwnerInstructionFiles.Contains(name))
            {
                continue;
            }

            try
            {
                if (EstateFiles.EntryType(root, name) != Records.Processes.RegularFileHandle.RegularMode) continue;
            }
            catch (EstatePathRefusedException refused)
            {
                string remedy = refused.IsLink
                    ? "a link, not a file. The owner's agent instruction files travel in an export only as files, and a restore never makes a link; replace the link with the file's own content"
                    : "not a regular file. The owner's agent instruction files travel in an export only as regular files; replace it with a file holding its content";
                throw new InvalidOperationException($"{name} at the estate root is {remedy} and export again. Nothing was written.", refused);
            }

            files.Add(name);
        }

        return [.. files.Order(StringComparer.Ordinal)];
    }

    private static void Add(ZipArchive zip, JsonArray inventory, string path, byte[] bytes, bool executable)
    {
        string mode = executable ? ExecutableMode : RegularMode;
        WriteEntry(zip, path, bytes, mode);
        inventory.Add(new JsonObject { ["path"] = path, ["bytes"] = bytes.LongLength, ["hash"] = ContentHash.Sha256(bytes), ["mode"] = mode });
    }

    private static void WriteEntry(ZipArchive zip, string path, byte[] bytes, string? mode = null)
    {
        ZipArchiveEntry entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        if (mode is not null)
        {
            // The Unix file type and permissions sit in the high 16 bits, where unzip and other archive tools read them.
            entry.ExternalAttributes = unchecked((int)(Convert.ToUInt32(mode, 8) << 16));
        }

        using Stream stream = entry.Open();
        stream.Write(bytes);
    }

    private static byte[] Canonical(JsonNode node)
    {
        using JsonDocument document = JsonDocument.Parse(node.ToJsonString());
        return Encoding.UTF8.GetBytes(CanonicalJson.SerializePretty(document.RootElement));
    }
}
