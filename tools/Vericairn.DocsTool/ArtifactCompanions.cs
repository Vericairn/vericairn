// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vericairn.Packs.Software;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Types;

namespace Vericairn.DocsTool;

internal static partial class ReferenceSet
{
    private const string ArtifactInventory = "inputs/artifacts/inventory.json";
    private const string PayloadChecksums = "inputs/artifacts/SHA256SUMS";
    private const string FrozenIndex = "inputs/frozen-sha256.json";
    private const string ProductDocuments = "inputs/product-documents.json";
    private const string SetManifest = "inputs/documentation-manifest.json";
    private const string WorkflowRoot = "inputs/workflows/";
    private const string WorkflowInput = WorkflowRoot + "workflow-inputs.json";
    private const string WorkflowAllowList = WorkflowRoot + ".github/workflows/actions.allow";
    private const string WorkflowRendition = "workflow-actions.md";
    private static string SbomPath => "inputs/artifacts/vericairn-" + ReleaseVersion + "-sbom.cdx.json";
    private static string FrozenManifestPath => "docs/releases/" + ReleaseVersion + "/manifest.json";
    private static string DocumentationArchive => "vericairn-" + ReleaseVersion + "-docs.zip";
    private static string CompanionArchive => "vericairn-" + ReleaseVersion + "-companions.zip";

    private static void WriteArtifactCompanions(string directory, string artifacts, JsonObject companions)
    {
        Dictionary<string, byte[]> retained = CaptureArtifacts(artifacts, Commit!, out string manifestSource);
        foreach ((string path, byte[] bytes) in retained) WriteBytes(directory, path, bytes);
        companions["scope"] = "release";
        companions["documentationManifestSource"] = manifestSource;
        companions["artifactInputs"] = Inputs(retained);
        foreach ((string name, string source, string[] paths) in ArtifactReaders(retained.Keys))
        {
            var selected = paths.ToDictionary(p => p, p => retained[p], StringComparer.Ordinal);
            DocumentRendition rendition = Render(name, source, selected);
            WriteBytes(directory, name + ".md", rendition.Bytes.ToArray());
            companions["outputs"]!.AsArray().Add(Output(name, source, rendition, paths));
        }
    }

    private static Dictionary<string, byte[]> CaptureArtifacts(string artifacts, string commit, out string manifestSource)
    {
        var retained = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var observations = new JsonArray();
        var checksums = new StringBuilder();
        foreach (string full in Directory.EnumerateFiles(artifacts).OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            string name = Path.GetFileName(full);
            if (name == CompanionArchive || name is "SHA256SUMS" or "NOTES.md") continue;
            SafeDestination(artifacts, name);
            string hash = ContentHash.Sha256File(full);
            observations.Add(new JsonObject { ["path"] = name, ["bytes"] = new FileInfo(full).Length, ["hash"] = hash });
            checksums.Append(hash[7..]).Append("  ").Append(name).Append('\n');
        }
        retained[ArtifactInventory] = JsonBytes(new { format = "vericairn.artifact-inputs/1", commit, artifacts = observations });
        retained[PayloadChecksums] = Encoding.UTF8.GetBytes(checksums.ToString());
        retained[SbomPath] = ReadBytes(artifacts, Path.GetFileName(SbomPath));
        retained[FrozenIndex] = GitBytes(commit, "docs/releases/frozen-sha256.json");
        retained[ProductDocuments] = GitBytes(commit, "docs/releases/documents.json");
        byte[]? frozenManifest = FrozenDocumentationManifest(commit, retained[FrozenIndex]);
        manifestSource = frozenManifest is null ? DocumentationArchive : FrozenManifestPath;
        retained[SetManifest] = frozenManifest ?? PackagedDocumentationManifest(artifacts);
        foreach (string path in GitPaths(commit).Where(p => (p.StartsWith("src/", StringComparison.Ordinal) || p.StartsWith("tools/", StringComparison.Ordinal)) && p.EndsWith("packages.lock.json", StringComparison.Ordinal)))
            retained["inputs/locks/" + path] = GitBytes(commit, path);
        foreach (string path in WorkflowPaths(commit)) retained[WorkflowRoot + path] = GitBytes(commit, path);
        retained[WorkflowInput] = CaptureWorkflow(retained, commit).Capture;
        return retained;
    }

    private static byte[]? FrozenDocumentationManifest(string commit, byte[] frozenIndex)
    {
        using JsonDocument index = JsonDocument.Parse(frozenIndex, new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (index.RootElement.ValueKind != JsonValueKind.Object || !index.RootElement.TryGetProperty("sets", out JsonElement sets)
            || sets.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("The frozen index does not declare its documentation sets.");
        if (!sets.TryGetProperty(ReleaseVersion, out JsonElement set)) return null;

        byte[] manifest = GitBytes(commit, FrozenManifestPath);
        if (Str(set, "manifest.json") != ContentHash.Sha256(manifest))
            throw new InvalidOperationException("The documentation manifest differs from the frozen index: " + FrozenManifestPath + ".");
        return manifest;
    }

    private static byte[] PackagedDocumentationManifest(string artifacts)
    {
        SafeDestination(artifacts, DocumentationArchive);
        try
        {
            using ZipArchive archive = ZipFile.OpenRead(Path.Combine(artifacts, DocumentationArchive));
            string member = ReleaseVersion + "/manifest.json";
            ZipArchiveEntry[] matches = archive.Entries.Where(entry => entry.FullName == member).Take(2).ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException("The documentation archive must contain exactly one " + member + ".");
            using Stream source = matches[0].Open();
            using var bytes = new MemoryStream();
            CopyBounded(source, bytes, 64L * 1024 * 1024).GetAwaiter().GetResult();
            byte[] manifest = bytes.ToArray();
            CheckPackagedDocumentationManifest(manifest);
            return manifest;
        }
        catch (InvalidDataException)
        {
            throw new InvalidOperationException("The packaged documentation manifest could not be read from " + DocumentationArchive + ".");
        }
    }

    private static void CheckPackagedDocumentationManifest(byte[] manifest)
    {
        using JsonDocument document = JsonDocument.Parse(DocumentationCommits.Decode(manifest),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (Str(document.RootElement, "format") != ManifestFormat || Str(document.RootElement, "version") != ReleaseVersion)
            throw new InvalidOperationException("The packaged documentation manifest does not document this version.");
    }

    private static IEnumerable<(string Name, string Source, string[] Paths)> ArtifactReaders(IEnumerable<string> inputs)
    {
        string[] paths = inputs.ToArray();
        yield return ("frozen-index", FrozenIndex, [FrozenIndex]);
        yield return ("workflow-actions", WorkflowInput, paths.Where(p => p.StartsWith(WorkflowRoot, StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray());
        yield return ("components", SbomPath, [SbomPath, .. paths.Where(p => p.StartsWith("inputs/locks/", StringComparison.Ordinal)).Order(StringComparer.Ordinal)]);
        yield return ("checksums", PayloadChecksums, [PayloadChecksums, ArtifactInventory]);
        yield return ("documentation-contents", SetManifest, [SetManifest, ProductDocuments]);
    }

    private static string[] CompareArtifactCompanions(string directory, JsonElement declaration, JsonArray outputs, string commit, string? artifacts,
        out Func<string, byte[], DocumentationCommits.Occurrence, bool> workflowAction)
    {
        var retained = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (JsonElement item in declaration.GetProperty("artifactInputs").EnumerateArray())
        {
            string path = Str(item, "path") ?? "";
            if (!path.StartsWith("inputs/", StringComparison.Ordinal) || !retained.TryAdd(path, ReadBytes(directory, path)))
                throw new InvalidOperationException("The retained artifact input inventory is unsafe or duplicated.");
        }
        CheckInputInventory(retained, declaration.GetProperty("artifactInputs"));
        var expectedPaths = new HashSet<string>(StringComparer.Ordinal) { ArtifactInventory, PayloadChecksums, SbomPath, FrozenIndex, ProductDocuments, SetManifest, WorkflowInput };
        foreach (string path in GitPaths(commit).Where(p => (p.StartsWith("src/", StringComparison.Ordinal) || p.StartsWith("tools/", StringComparison.Ordinal)) && p.EndsWith("packages.lock.json", StringComparison.Ordinal)))
        {
            string retainedPath = "inputs/locks/" + path;
            expectedPaths.Add(retainedPath);
            Exact(retainedPath, path);
        }
        foreach (string path in WorkflowPaths(commit)) { expectedPaths.Add(WorkflowRoot + path); Exact(WorkflowRoot + path, path); }
        if (!expectedPaths.SetEquals(retained.Keys)) throw new InvalidOperationException("The complete retained artifact input inventory differs from the selected build.");
        Exact(FrozenIndex, "docs/releases/frozen-sha256.json");
        Exact(ProductDocuments, "docs/releases/documents.json");
        byte[]? frozenManifest = FrozenDocumentationManifest(commit, retained[FrozenIndex]);
        if (Str(declaration, "documentationManifestSource") != (frozenManifest is null ? DocumentationArchive : FrozenManifestPath))
            throw new InvalidOperationException("The documentation manifest source differs from the selected build.");
        if (frozenManifest is null)
            CheckPackagedDocumentationManifest(retained[SetManifest]);
        else if (!retained[SetManifest].AsSpan().SequenceEqual(frozenManifest))
            throw new InvalidOperationException("A retained source differs from the exact build commit: " + FrozenManifestPath + ".");
        // Establish the exact originals before invoking the build's pinned parser.
        (byte[] capture, byte[] locations) = CaptureWorkflow(retained, commit);
        if (!retained[WorkflowInput].AsSpan().SequenceEqual(capture))
            throw new InvalidOperationException("The workflow capture differs from the actual retained parser and sources.");
        if (artifacts is not null)
        {
            Dictionary<string, byte[]> fresh = CaptureArtifacts(artifacts, commit, out _);
            if (!fresh.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(retained.Keys) || fresh.Any(f => !f.Value.AsSpan().SequenceEqual(retained[f.Key])))
                throw new InvalidOperationException("The local payload bytes differ from the retained artifact observations.");
            if (!ReadBytes(artifacts, CompanionArchive).AsSpan().SequenceEqual(PackageBytes(directory)))
                throw new InvalidOperationException("The retained companion archive differs from its exact input and output inventory.");
        }
        byte[] workflowBytes = [];
        foreach ((string name, string source, string[] paths) in ArtifactReaders(retained.Keys))
        {
            DocumentRendition rendition = Render(name, source, paths.ToDictionary(p => p, p => retained[p], StringComparer.Ordinal), commit);
            if (!ReadBytes(directory, name + ".md").AsSpan().SequenceEqual(rendition.Bytes.AsSpan()))
                throw new InvalidOperationException("The retained artifact companion bytes differ: " + name + ".");
            if (name + ".md" == WorkflowRendition) workflowBytes = rendition.Bytes.ToArray();
            outputs.Add(Output(name, source, rendition, paths, commit));
        }
        workflowAction = VerifiedWorkflowActions(retained, workflowBytes, locations);
        return retained.Keys.ToArray();

        void Exact(string retainedPath, string original)
        {
            if (!retained[retainedPath].AsSpan().SequenceEqual(GitBytes(commit, original)))
                throw new InvalidOperationException("A retained source differs from the exact build commit: " + original + ".");
        }
    }

    // The verified parser and rendition name external GitHub Actions. A proof binds the parser's observation to an
    // occurrence in the same bytes and the same relative path that comparison verified.
    internal static Func<string, byte[], DocumentationCommits.Occurrence, bool> VerifiedWorkflowActions(
        IReadOnlyDictionary<string, byte[]> retained, byte[] rendition, byte[]? sourceLocations = null)
    {
        byte[] captureBytes = retained[WorkflowInput];
        string captureText = DocumentationCommits.Decode(captureBytes);
        using JsonDocument capture = JsonDocument.Parse(captureText);
        var allowed = Strings(capture.RootElement, "allowed").Where(ExternalPin).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rendered = allowed.Select(DocumentMarkdown.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var bindings = new Dictionary<string, (byte[] Bytes, HashSet<DocumentationCommits.Occurrence> Occurrences)>(StringComparer.Ordinal);

        HashSet<long> captureOffsets = WorkflowCaptureOffsets(Encoding.UTF8.GetBytes(captureText), allowed);
        Keep(WorkflowInput, captureBytes, o => captureOffsets.Contains(o.Offset));
        if (retained.TryGetValue(WorkflowAllowList, out byte[]? entries))
        {
            string text = DocumentationCommits.Decode(entries);
            Keep(WorkflowAllowList, entries, o => InAllowList(text, o, allowed));
        }
        string output = DocumentationCommits.Decode(rendition);
        Keep(WorkflowRendition, rendition, o => InRendition(output, o, rendered));

        if (sourceLocations is not null)
        {
            using JsonDocument locations = JsonDocument.Parse(sourceLocations);
            var uses = locations.RootElement.EnumerateArray().GroupBy(item => WorkflowRoot + Str(item, "path"), StringComparer.Ordinal);
            foreach (IGrouping<string, JsonElement> source in uses)
            {
                if (!retained.TryGetValue(source.Key, out byte[]? bytes)) continue;
                var observed = source
                    .Where(item => Str(item, "action") is string action && allowed.Contains(action))
                    .Select(item => (item.GetProperty("offset").GetInt64(), DocumentationCommits.NormalizeId(Str(item, "action")![^40..])))
                    .ToHashSet();
                Keep(source.Key, bytes, o => observed.Contains((o.Offset, o.Commit)));
            }
        }

        return (path, bytes, occurrence) => bindings.TryGetValue(path, out var binding) &&
            binding.Occurrences.Contains(occurrence) && bytes.AsSpan().SequenceEqual(binding.Bytes);

        void Keep(string path, byte[] bytes, Func<DocumentationCommits.Occurrence, bool> observed)
        {
            var occurrences = DocumentationCommits.Scan([(path, bytes)]).References.Where(observed).ToHashSet();
            if (occurrences.Count != 0) bindings.Add(path, (bytes.ToArray(), occurrences));
        }

        static bool ExternalPin(string action)
        {
            int at = action.LastIndexOf('@');
            if (at <= 0 || DocumentationCommits.NormalizeId(action[(at + 1)..]) is null) return false;
            string repository = action[..at];
            return !repository.Equals("Vericairn/vericairn", StringComparison.OrdinalIgnoreCase)
                && !repository.StartsWith("Vericairn/vericairn/", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static HashSet<long> WorkflowCaptureOffsets(byte[] bytes, HashSet<string> allowed)
    {
        var offsets = new HashSet<long>();
        var reader = new Utf8JsonReader(bytes);
        string? member = null;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1)
                member = reader.GetString();
            else if (member == "allowed" && reader.CurrentDepth == 2)
                AddAction(ref reader);
            else if (member == "uses" && reader.CurrentDepth == 3 && reader.TokenType == JsonTokenType.PropertyName &&
                reader.ValueTextEquals("action"u8) && reader.Read())
                AddAction(ref reader);
        }
        return offsets;

        // Offsets in a JSON file name the position inside its decoded token, as in DocumentationCommits.Scan.
        void AddAction(ref Utf8JsonReader token)
        {
            if (token.TokenType == JsonTokenType.String && token.GetString() is string action && allowed.Contains(action))
                offsets.Add(token.TokenStartIndex + 1 + action.Length - 40);
        }
    }

    private static bool InAllowList(string text, DocumentationCommits.Occurrence occurrence, HashSet<string> allowed)
    {
        int start = text.AsSpan(0, (int)occurrence.Offset).LastIndexOfAny('\r', '\n') + 1;
        int end = (int)occurrence.Offset + 40;
        string entry = text[start..end];
        if (start == 0) entry = entry.TrimStart('\uFEFF');
        return (end == text.Length || char.IsWhiteSpace(text[end]) || text[end] == '#') &&
            allowed.Contains(entry.TrimStart());
    }

    private static bool InRendition(string text, DocumentationCommits.Occurrence occurrence, HashSet<string> rendered)
    {
        ReadOnlySpan<char> before = text.AsSpan(0, (int)occurrence.Offset);
        int row = before.LastIndexOf('\n') + 1;
        int cell = before.LastIndexOf('|');
        int end = (int)occurrence.Offset + 40;
        return cell >= row && text.AsSpan(row).StartsWith("| ", StringComparison.Ordinal) &&
            text.AsSpan(end).StartsWith(" |\n", StringComparison.Ordinal) &&
            rendered.Contains(text[(cell + 1)..end].TrimStart());
    }

    private static IEnumerable<string> WorkflowPaths(string commit) => GitPaths(commit).Where(p =>
        p is ".github/scripts/check-workflow-actions.rb" or ".github/workflows/actions.allow" ||
        p.StartsWith(".github/workflows/", StringComparison.Ordinal) && p.Count(c => c == '/') == 2 && (p.EndsWith(".yml", StringComparison.Ordinal) || p.EndsWith(".yaml", StringComparison.Ordinal)));

    private static (byte[] Capture, byte[] Locations) CaptureWorkflow(Dictionary<string, byte[]> retained, string commit)
    {
        string scratch = Path.Combine(Path.GetTempPath(), "vericairn-workflow-inputs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            if (!retained[WorkflowRoot + ".github/scripts/check-workflow-actions.rb"].AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "check-workflow-actions.rb"))))
                throw new InvalidOperationException("The exact retained workflow parser differs from this build's parser.");
            foreach ((string path, byte[] bytes) in retained.Where(f => f.Key.StartsWith(WorkflowRoot + ".github/", StringComparison.Ordinal)))
                WriteBytes(scratch, path[WorkflowRoot.Length..], bytes);
            string adapter = Path.Combine(AppContext.BaseDirectory, "workflow-inputs.rb");
            // The build runs its own adapter and FIX-13's exact retained implementation; no source-supplied command is accepted.
            var start = new ProcessStartInfo("ruby")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8,
            };
            const string Locations = "action-locations.json";
            string locations = Path.Combine(scratch, Locations);
            start.ArgumentList.Add("-EUTF-8");
            start.ArgumentList.Add(adapter); start.ArgumentList.Add(scratch); start.ArgumentList.Add(commit); start.ArgumentList.Add(locations);
            start.Environment.Clear();
            foreach (string name in new[] { "PATH", "HOME", "TMPDIR", "TEMP", "TMP", "SystemRoot", "WINDIR" })
                if (Environment.GetEnvironmentVariable(name) is string value) start.Environment[name] = value;
            start.Environment["VERICAIRN_WORKFLOW_READ"] = "1";
            using Process process = Process.Start(start) ?? throw new InvalidOperationException("The workflow source adapter is unavailable.");
            using var output = new MemoryStream();
            Task copy = CopyBounded(process.StandardOutput.BaseStream, output, 1048576);
            Task<string> error = ReadWorkflowError(process.StandardError);
            if (!process.WaitForExit(30_000)) { process.Kill(true); throw new InvalidOperationException("The workflow source adapter did not complete."); }
            copy.GetAwaiter().GetResult();
            string diagnostic = error.GetAwaiter().GetResult();
            if (process.ExitCode != 0 || output.Length > 1048576)
                throw new InvalidOperationException("The actual workflow parser refused the retained inputs." + (diagnostic.Length == 0 ? "" : "\n" + diagnostic));
            if (new FileInfo(locations).Length > 1048576) throw new InvalidOperationException("The workflow source locations exceed their bound.");
            return (output.ToArray(), File.ReadAllBytes(locations));
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    private static async Task<string> ReadWorkflowError(StreamReader reader)
    {
        const int limit = 4096;
        var text = new StringBuilder();
        char[] buffer = new char[1024];
        bool truncated = false;
        int count;
        // Drain beyond the retained prefix so a verbose failure cannot block the child on a full pipe.
        while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) != 0)
        {
            int keep = Math.Min(count, limit - text.Length);
            text.Append(buffer, 0, keep);
            truncated |= keep < count;
        }
        string diagnostic = WorkflowMachinePath().Replace(text.ToString().Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'), "[path]").Trim();
        if (diagnostic.Length > limit) { diagnostic = diagnostic[..limit]; truncated = true; }
        return diagnostic + (truncated ? "\n[standard error truncated]" : "");
    }

    // Ruby errors can include script, temporary and runtime paths. Include drive, UNC and Unix forms,
    // with spaces or quotes; keep the following line number and cause, never an absolute location.
    [GeneratedRegex("""(?<![\w./\\])(?:[A-Za-z]:[\\/]|[\\/])[^\r\n:]*""", RegexOptions.CultureInvariant)]
    private static partial Regex WorkflowMachinePath();

    private static string[] GitPaths(string commit)
    {
        byte[] bytes = GitRead("ls-tree", "-r", "-z", "--name-only", commit);
        string[] paths = new UTF8Encoding(false, true).GetString(bytes).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (paths.Length > 100000) throw new InvalidOperationException("The build source inventory exceeds its bound.");
        return paths;
    }
    private static byte[] GitBytes(string commit, string path)
    {
        if (!DocumentPatterns.IsSafeSourcePath(path)) throw new InvalidOperationException("A retained source path is unsafe.");
        string entry = Encoding.UTF8.GetString(GitRead("ls-tree", "-z", commit, "--", path));
        if (!entry.StartsWith("100644 blob ", StringComparison.Ordinal) && !entry.StartsWith("100755 blob ", StringComparison.Ordinal))
            throw new InvalidOperationException("An exact build input is not a regular file: " + path + ".");
        return GitRead("cat-file", "blob", commit + ":" + path);
    }
    private static byte[] GitRead(params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = BuildRoot };
        start.ArgumentList.Add("--no-replace-objects");
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("The exact build input is unavailable.");
        using var output = new MemoryStream();
        Task copy = CopyBounded(process.StandardOutput.BaseStream, output, 64L * 1024 * 1024);
        Task<string> error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30_000)) { process.Kill(true); throw new InvalidOperationException("The exact build input could not be read."); }
        copy.GetAwaiter().GetResult(); _ = error.Result;
        if (process.ExitCode != 0 || output.Length > 64L * 1024 * 1024) throw new InvalidOperationException("An exact build commit or input is unavailable.");
        return output.ToArray();
    }

    private static async Task CopyBounded(Stream source, MemoryStream destination, long limit)
    {
        byte[] buffer = new byte[81920];
        int count;
        while ((count = await source.ReadAsync(buffer).ConfigureAwait(false)) != 0)
        {
            if (destination.Length + count > limit) throw new InvalidOperationException("A retained input exceeds its byte bound.");
            destination.Write(buffer, 0, count);
        }
    }

    private static void PackageCompanions(string directory, string artifacts)
    {
        SafeDestination(artifacts, CompanionArchive);
        string destination = Path.Combine(artifacts, CompanionArchive);
        File.WriteAllBytes(destination, PackageBytes(directory));
    }

    private static byte[] PackageBytes(string directory)
    {
        using JsonDocument manifest = DocumentationCommits.ReadManifest(ReadBytes(directory, "manifest.json"));
        JsonElement companions = manifest.RootElement.GetProperty("companions");
        var expected = new HashSet<string>(StringComparer.Ordinal) { "manifest.json" };
        foreach (string field in new[] { "inputs", "referenceInputs", "artifactInputs", "outputs" })
            foreach (JsonElement item in companions.GetProperty(field).EnumerateArray()) expected.Add(Str(item, "path") ?? "");
        string[] actual = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Select(p => DocumentationCommits.RelativePath(directory, p)).ToArray();
        if (expected.Count > 10000 || !expected.SetEquals(actual)) throw new InvalidOperationException("The serialized companion directory contains missing or unowned files.");
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: Encoding.UTF8))
        {
            foreach (string path in expected.Order(StringComparer.Ordinal))
            {
                ZipArchiveEntry entry = zip.CreateEntry(path, CompressionLevel.NoCompression);
                entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                entry.ExternalAttributes = 0;
                using Stream stream = entry.Open();
                stream.Write(ReadBytes(directory, path));
                if (bytes.Length > 64L * 1024 * 1024) throw new InvalidOperationException("The serialized companion archive exceeds its byte bound.");
            }
        }
        byte[] result = bytes.ToArray();
        // ZIP's creator-platform byte otherwise differs even for stored entries with identical metadata.
        int end = result.Length - 22;
        int offset = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(end + 16, 4)));
        foreach (string unused in expected)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(offset, 4)) != 0x02014b50) throw new InvalidOperationException("The companion archive directory is invalid.");
            result[offset + 5] = 0;
            int name = BinaryPrimitives.ReadUInt16LittleEndian(result.AsSpan(offset + 28, 2));
            int extra = BinaryPrimitives.ReadUInt16LittleEndian(result.AsSpan(offset + 30, 2));
            int comment = BinaryPrimitives.ReadUInt16LittleEndian(result.AsSpan(offset + 32, 2));
            offset += 46 + name + extra + comment;
        }
        return result;
    }
}
