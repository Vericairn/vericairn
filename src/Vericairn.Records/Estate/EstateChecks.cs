// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;

namespace Vericairn.Records.Estate;

/// <summary>Repository-level cleanliness and portability checks that go beyond individual records.</summary>
public static partial class EstateChecks
{
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json", ".md", ".txt", ".yml", ".yaml", ".sh", ".ps1", ".toml", ".csv", ".xml", ".html", ".css", ".js", ".ts", ".cs", ".py", ".gitignore", ".gitattributes", ".mailmap",
    };
    // A differently cased estate path must still be checked on case-insensitive filesystems and refused as unexpected.
    private static readonly HashSet<string> ProtectedTopLevel = new(EstateLayout.AllowedTopLevel, StringComparer.OrdinalIgnoreCase);

    /// <summary>Runs every check against a loaded estate.</summary>
    public static FindingList Run(EstateModel model) => Run(model, null);

    /// <summary>
    /// Runs every check, excluding unexpected top-level entries observed by a source adapter to be ignored and untracked.
    /// Allowed estate paths are always checked, regardless of the supplied exclusions.
    /// </summary>
    public static FindingList Run(EstateModel model, IReadOnlySet<string>? ignoredTopLevel) => Run(model, ignoredTopLevel, null);

    // Tests can change a selected file after classification and before VisitFiles opens it.
    internal static FindingList Run(EstateModel model, IReadOnlySet<string>? ignoredTopLevel, Action<string>? beforeContentOpen) =>
        Run(model, ignoredTopLevel, beforeContentOpen, null);

    // Views can reuse only the record text findings. The walker still opens and reads the files it selects.
    internal static FindingList RunView(EstateModel model, IReadOnlySet<string>? ignoredTopLevel, Action<string, byte[], FindingList> recordContent) =>
        Run(model, ignoredTopLevel, null, recordContent);

    private static FindingList Run(EstateModel model, IReadOnlySet<string>? ignoredTopLevel, Action<string>? beforeContentOpen,
        Action<string, byte[], FindingList>? recordContent)
    {
        ArgumentNullException.ThrowIfNull(model);
        var findings = new FindingList();
        string root = model.Root;
        Func<string, long, bool> select = beforeContentOpen is null ? SelectContent : SelectContentWithHook;
        using IDisposable pin = EstateFiles.Pin(root);
        foreach (string name in EstateFiles.RootNames(root))
        {
            if (!ProtectedTopLevel.Contains(name) && ignoredTopLevel?.Contains(name) == true) continue;

            try
            {
                if (!EstateLayout.AllowedTopLevel.Contains(name) && !(EstateLayout.OwnerInstructionFiles.Contains(name) && EstateFiles.Exists(root, name)))
                    findings.Error("layout.unexpected", name, "Not an allowed top-level entry of an estate repository. Scratch, builds and tooling live outside the repository.");
            }
            catch (EstatePathRefusedException refused) when (refused.IsLink && ReportLink(refused)) { continue; }

            if (!EstateLayout.IgnoredTopLevel.Contains(name)) EstateFiles.VisitFiles(root, name, CheckFile, select, reportLink: ReportLink);
        }

        InstructionFileChecks.CheckRepositories(model, findings);
        CheckRetirements(model, findings);
        CheckDocuments(model, findings);
        CheckLivingDocuments(model, findings);
        return findings;

        bool ReportLink(EstatePathRefusedException refused)
        {
            findings.Error("layout.symlink", refused.Path, "Symbolic links and junctions are not portable; store the content itself.");
            return true;
        }

        bool SelectContent(string relative, long length)
        {
            if (Path.GetFileName(relative) == ".DS_Store")
            {
                findings.Warning("layout.residue", relative, "Operating-system residue; delete it and keep it ignored.");
                return false;
            }

            // Layout checks also see runtime and other unexpected files whose contents the scan does not need.
            if (ExceedsSizeLimit(relative, length)) return false;
            if (!IsObject(relative)) return IsTextFile(relative) || EstateLayout.OwnerInstructionFiles.Contains(relative);
            if (ContentHash.IsValid(ContentHash.Prefix + Path.GetFileName(relative))) return true;
            findings.Error("objects.name", relative, "Objects are named by their 64-hex-digit SHA-256.");
            return false;
        }

        bool SelectContentWithHook(string relative, long length)
        {
            if (!SelectContent(relative, length)) return false;
            beforeContentOpen!(relative);
            return true;
        }

        bool ExceedsSizeLimit(string relative, long length)
        {
            long limit = IsObject(relative) ? EstateLayout.MaxObjectBytes : EstateLayout.MaxFileBytes;
            if (length <= limit) return false;
            findings.Error("layout.size", relative, $"{length:N0} bytes exceeds the {limit:N0}-byte limit; large artifacts go to releases and are referenced by hash.");
            return true;
        }

        void CheckFile(string relative, FileStream file)
        {
            // The file may have grown or been replaced after classification.
            if (ExceedsSizeLimit(relative, file.Length)) return;
            if (IsObject(relative))
            {
                CheckObject(root, file, relative, findings);
                return;
            }

            byte[] bytes = EstateFiles.ReadAllBytes(file);
            if (recordContent is not null && IsRecordText(relative)) recordContent(relative, bytes, findings);
            else if (IsTextFile(relative)) ScanText(bytes, relative, findings, model);
            // From 0.9.4 (FIX-139), scan the owner's root instruction files for hooks, approvals and secret-like values.
            if (EstateLayout.OwnerInstructionFiles.Contains(relative))
                ScanInstructions(bytes, relative, findings, InstructionFileChecks.Scan);
        }
    }

    /// <summary>
    /// The checks a file of the estate gets once it is stored, run on its bytes before it is: its size, then for a text file its
    /// encoding, line endings, machine paths, credential-shaped text and keys, and its prose. For records judged together before any
    /// of them is stored, which the checks of stored files cannot see yet.
    /// </summary>
    public static FindingList Content(string relativePath, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        ArgumentNullException.ThrowIfNull(bytes);
        var findings = new FindingList();
        if (bytes.Length > EstateLayout.MaxFileBytes)
        {
            findings.Error("layout.size", relativePath, $"{bytes.Length:N0} bytes exceeds the {EstateLayout.MaxFileBytes:N0}-byte limit; large artifacts go to releases and are referenced by hash.");
        }
        else if (IsTextFile(relativePath))
        {
            ScanText(bytes, relativePath, findings);
        }

        return findings;
    }

    private static bool IsTextFile(string file)
    {
        string name = Path.GetFileName(file);
        return name is "bootstrap" or "LICENSE" or "README" || TextExtensions.Contains(Path.GetExtension(name)) || TextExtensions.Contains(name);
    }

    private static bool IsObject(string relative) => relative.StartsWith(EstateLayout.ObjectsDirectory + "/", StringComparison.Ordinal);

    private static bool IsRecordText(string relative) =>
        relative.StartsWith(EstateLayout.RecordsDirectory + "/", StringComparison.Ordinal) && relative.EndsWith(".json", StringComparison.Ordinal);

    internal static bool IsLineSuffix(ReadOnlySpan<char> suffix) =>
        suffix.Length > 1 && suffix[0] == ':' && suffix[1..].IndexOfAnyExceptInRange('0', '9') < 0;

    private static void CheckObject(string root, FileStream file, string relative, FindingList findings)
    {
        string actual = ContentHash.Prefix + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(file));
        if (actual != ContentHash.Prefix + Path.GetFileName(relative))
        {
            findings.Error("objects.hash", relative, "The object's content does not match its name.");
            return;
        }

        CheckSplitObject(root, file, relative, findings);
    }

    // From 0.9.4 (FIX-163): a split object's canonical root is committed with every part it names, each of the length its place holds.
    // The work is bounded by the bytes stored, not the length a root states: only an object small enough to be a root is read, and each
    // distinct part it names is measured once and never read. Each part's bytes are judged by objects.hash, once per object, as every
    // object's are; the whole digest is a reader's to check. A root-shaped object that is no canonical root is not judged here, and a
    // reader refuses it as an invalid root. Stored wrapped content that is itself a canonical root is judged like any root: a reader
    // that reads it by its own hash takes it for one, and nothing in the object says it was wrapped.
    private static void CheckSplitObject(string root, FileStream file, string relative, FindingList findings)
    {
        if (file.Length > SplitObject.MaxRootBytes(Array.MaxLength)) return;
        file.Position = 0;
        byte[] bytes = EstateFiles.ReadAllBytes(file);
        if (!SplitObject.IsRoot(bytes) || SplitObject.Verify(bytes, new ObjectFiles(root)) is not { Count: > 0 } problems) return;
        foreach (SplitObjectProblem problem in problems)
        {
            findings.Error("objects.split", relative, problem.Part > 0
                ? $"Part {problem.Part} of this split object, {problem.Reference}: {problem.Message} Commit every part beside its root."
                : $"This split object cannot be read: {problem.Message}");
        }
    }

    /// <summary>
    /// Reads one owner's instruction file with the given scan. A failure of the scan itself never fails the whole check: the file gets
    /// one finding, instructions.unreadable, naming the file and the kind of failure and never its content, and none of the scan's
    /// partial findings.
    /// </summary>
    internal static void ScanInstructions(string file, string relative, FindingList findings, Action<string, string, FindingList> scan) =>
        ScanInstructions(File.ReadAllBytes(file), relative, findings, scan);

    // A binary or non-UTF-8 file is already reported by the text scan.
    private static void ScanInstructions(byte[] bytes, string relative, FindingList findings, Action<string, string, FindingList> scan)
    {
        if (Array.IndexOf(bytes, (byte)0) >= 0)
        {
            return;
        }

        string text;
        try
        {
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // layout.encoding already names the file.
            return;
        }

        var scanned = new FindingList();
        try
        {
            scan(text, relative, scanned);
        }
        catch (Exception exception)
        {
            // Any failure of one file's heuristic scan becomes that file's finding; the rest of the check goes on.
            findings.Warning(InstructionFileChecks.UnreadableCode, relative, $"The check could not read this file for hooks, approvals and secret-like values ({exception.GetType().Name}), so nothing in it was checked for them. Review it by hand, and report the failure.");
            return;
        }

        foreach (Finding finding in scanned)
        {
            findings.Add(finding);
        }
    }

    private static void ScanText(byte[] bytes, string relative, FindingList findings, EstateModel? model = null,
        Action<int, Finding>? cacheFinding = null)
    {
        if (Array.IndexOf(bytes, (byte)0) >= 0)
        {
            findings.Warning("layout.binary", relative, "Looks binary despite its name; binary content belongs under objects/ or in a release.");
            return;
        }

        string text;
        try
        {
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            findings.Error("layout.encoding", relative, "Text files are UTF-8.");
            return;
        }

        if (text.Contains('\r', StringComparison.Ordinal))
        {
            findings.Warning("layout.line-endings", relative, "Use LF line endings so files are byte-identical on every platform.");
        }

        bool record = IsRecordText(relative);
        string[] credentialLines = (record ? WithoutSigningValues(bytes, text) : text).Split('\n');
        int lineNumber = 0;
        foreach (string line in text.Split('\n'))
        {
            lineNumber++;
            if (SecretShapes.AbsolutePath().IsMatch(line))
            {
                findings.Error("portability.absolute-path", $"{relative}:{lineNumber}", "Machine-specific absolute path. Use repository-relative paths or placeholders.");
            }

            // From 0.9.5 (FIX-172), each match is its own finding, placed on its line by its columns and, on a line holding inline data,
            // by the element it lies in, so that a reviewer finds it on a long line without the finding carrying anything of the line.
            string credentialLine = credentialLines[lineNumber - 1];
            foreach (Match credential in SecretShapes.Secret().Matches(credentialLine))
            {
                findings.Error("secrets.pattern", $"{relative}:{lineNumber}", CredentialMessage(credentialLine, credential));
            }
        }

        if (record)
        {
            ScanRecordKeys(bytes, relative, findings, cacheFinding);
            ScanRecordProse(bytes, relative, findings, cacheFinding);
        }
        else if (relative.EndsWith(".md", StringComparison.Ordinal) && (relative.StartsWith(EstateLayout.DocsDirectory + "/", StringComparison.Ordinal) || relative.StartsWith(EstateLayout.DesignDirectory + "/", StringComparison.Ordinal)))
        {
            if (model is null) ScanProse(text, relative, findings);
            else
                foreach (SpacingOccurrence occurrence in WritingScanner.ScanFile(model, model.Manifest?.Estate, text, relative)) findings.Add(occurrence.Diagnostic);
        }
    }

    /// <summary>
    /// The message of a secrets.pattern finding (FIX-172): where on its line the credential-shaped match lies, by its first and last
    /// columns, counted in characters from 1, and, where the line holds inline data such as data: URIs, by the ordinal of the element it
    /// lies in, counted from the line's start, or that it lies outside them. It never carries the match, the inline data or any other text
    /// of the line.
    /// </summary>
    internal static string CredentialMessage(string line, Match credential)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(credential);
        var where = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"at columns {credential.Index + 1}-{credential.Index + credential.Length}"));
        MatchCollection elements = SecretShapes.InlineData().Matches(line);
        int ordinal = 0;
        for (int i = 0; i < elements.Count && ordinal == 0; i++)
        {
            if (credential.Index >= elements[i].Index && credential.Index < elements[i].Index + elements[i].Length) ordinal = i + 1;
        }

        string kind = elements.Count == 1 ? "a data: URI" : "data: URIs";
        if (ordinal > 0) where.Append(CultureInfo.InvariantCulture, $", in inline data element {ordinal} of {elements.Count} on this line ({kind}). Decode that element to check it: its file type alone does not show that its content is safe");
        else if (elements.Count > 0) where.Append(CultureInfo.InvariantCulture, $", outside the {(elements.Count == 1 ? "one inline data element" : elements.Count + " inline data elements")} on this line ({kind})");
        return "Looks like a credential " + where + ". Credentials never enter the estate; reference them by purpose instead.";
    }

    // Mask only exact, format-validated encoding values, preserving every other byte and every line number.
    // A property with the same name elsewhere, or an invalid encoding in the right place, is still scanned.
    private static string WithoutSigningValues(byte[] bytes, string original)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return original;
            bool device = root.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String && type.GetString() == "device";
            bool signatures = root.TryGetProperty("signatures", out JsonElement entries) && entries.ValueKind == JsonValueKind.Array;
            byte[]? masked = null;
            string? top = null;
            var reader = new Utf8JsonReader(bytes);
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName) continue;
                if (reader.CurrentDepth == 1)
                {
                    top = reader.GetString();
                    continue;
                }

                bool key = device && top == "body" && reader.CurrentDepth == 2 && reader.ValueTextEquals("publicKey");
                bool signature = signatures && top == "signatures" && reader.CurrentDepth == 3 && reader.ValueTextEquals("signature");
                if ((!key && !signature) || !reader.Read() || reader.TokenType != JsonTokenType.String) continue;
                string? value = reader.GetString();
                if (!(key ? RecordSigning.IsPublicKey(value) : RecordSigning.IsSignature(value))) continue;
                masked ??= (byte[])bytes.Clone();
                masked.AsSpan((int)reader.TokenStartIndex, (int)(reader.BytesConsumed - reader.TokenStartIndex)).Fill((byte)' ');
            }
            return masked is null ? original : Encoding.UTF8.GetString(masked);
        }
        catch (JsonException)
        {
            // The loader reports malformed records; their complete raw text still gets the credential scan.
            return original;
        }
    }

    /// <summary>Flags a word run into a number ("October13", "checkpoint2693") outside code spans, identifiers and paths.</summary>
    private static void ScanProse(string text, string location, FindingList findings)
    {
        foreach (SpacingOccurrence occurrence in WritingScanner.Scan(text, location)) findings.Add(occurrence.Diagnostic);
    }

    private static readonly string[] RecordProseFields = ["title", "summary", "synthesis", "note", "intent", "exitQuestion", "rationale", "nextStep"];

    private static void ScanRecordProse(byte[] bytes, string relative, FindingList findings, Action<int, Finding>? cacheFinding)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            if (!document.RootElement.TryGetProperty("body", out JsonElement body) || body.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (string field in RecordProseFields)
            {
                if (body.TryGetProperty(field, out JsonElement value) && value.ValueKind == JsonValueKind.String)
                {
                    foreach (SpacingOccurrence occurrence in WritingScanner.Scan(value.GetString() ?? string.Empty, $"{relative}#body.{field}"))
                    {
                        cacheFinding?.Invoke(findings.Count, occurrence.Diagnostic with
                        {
                            Message = string.Create(CultureInfo.InvariantCulture, $"{occurrence.ByteOffset}:{occurrence.ByteLength}"),
                        });
                        findings.Add(occurrence.Diagnostic);
                    }
                }
            }
        }
        catch (JsonException)
        {
            // The loader already reported the parse error.
        }
    }

    private const string SecretKeyMessage = "Records never hold secret values; reference a credential by id and purpose.";

    private static void ScanRecordKeys(byte[] bytes, string relative, FindingList findings, Action<int, Finding>? cacheFinding)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            JsonElement record = document.RootElement;
            bool writingToken = record.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String && type.GetString() == "writing-exception" &&
                record.TryGetProperty("format", out JsonElement format) && format.ValueKind == JsonValueKind.String && format.GetString() == RecordEnvelope.Format3 &&
                record.TryGetProperty("body", out JsonElement body) && body.ValueKind == JsonValueKind.Object &&
                body.TryGetProperty("code", out JsonElement code) && code.ValueKind == JsonValueKind.String && code.GetString() == "writing.spacing" &&
                body.TryGetProperty("token", out JsonElement token) && token.ValueKind == JsonValueKind.String && Types.WritingExceptionType.IsToken(token.GetString()!);
            int ordinal = 0;
            VisitKeyPaths(record, "$", (property, parent, path) =>
            {
                int propertyOrdinal = ordinal++;
                if (!SecretShapes.SecretKeyName().IsMatch(property.Name) || writingToken && parent == "$.body" && property.Name == "token") return;
                var finding = new Finding(Severity.Error, "secrets.key", $"{relative}#{path}", SecretKeyMessage);
                cacheFinding?.Invoke(findings.Count, finding with { Location = string.Create(CultureInfo.InvariantCulture, $"#{propertyOrdinal}") });
                findings.Add(finding);
            });
        }
        catch (JsonException)
        {
            // The loader already reported the parse error.
        }
    }

    private static void VisitKeyPaths(JsonElement element, string path, Action<JsonProperty, string, string> visit)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    string child = path + "." + property.Name;
                    visit(property, path, child);
                    VisitKeyPaths(property.Value, child, visit);
                }

                break;
            case JsonValueKind.Array:
                int index = 0;
                foreach (JsonElement item in element.EnumerateArray())
                {
                    VisitKeyPaths(item, $"{path}[{index++}]", visit);
                }

                break;
            default:
                break;
        }
    }

    /// <summary>A living document due at level warn or refuse is a warning naming its triggers; one that names a contribution no installed pack provides is never skipped in silence.</summary>
    private static void CheckLivingDocuments(EstateModel model, FindingList findings)
    {
        foreach (LivingDocuments.State state in LivingDocuments.Derive(model))
        {
            string location = state.Repository is null ? state.Path : state.Declaration.ExpectedPath;
            if (state.Repository is null && state.Declaration.Format >= 3)
            {
                foreach (RecordEnvelope previous in model.Chain(state.Declaration).Select(id => model.ById[id]).Where(d => d.Id != state.Declaration.Id
                    && DocumentPatterns.Destination(d) != DocumentPatterns.Destination(state.Declaration)))
                {
                    try
                    {
                        DocumentFileInventory former = GeneratedDocumentVerification.ReadInventory(model.Root, previous);
                        if (former.Status != DocumentGenerationStatus.Success) findings.Error("document.former-unavailable", location, "Former generated ownership could not be inspected.");
                        foreach (DocumentFile formerFile in former.Files.Where(f => !GeneratedDocumentContract.Owns(state.Declaration, f.Path)
                            && !model.Current("living-document").Any(d => d.Id != state.Declaration.Id && EstateModel.BodyString(d, "repository") is null
                                && GeneratedDocumentContract.Owns(d, f.Path) && (GeneratedDocumentContract.IsStrict(model, d)
                                    || model.Current("document-revision").Any(p => EstateModel.BodyString(p, "path") == f.Path && EstateModel.BodyString(p, "hash") == f.Hash)))))
                            findings.Error("document.former-output", formerFile.Path, "A former owned output remains without a checked successor or retirement.");
                    }
                    catch (Exception exception) when (exception is not EstatePathRefusedException && exception is IOException or UnauthorizedAccessException or InvalidOperationException)
                    { findings.Error("document.former-unavailable", location, "Former generated ownership could not be inspected safely."); }
                }
            }
            if (GeneratedDocumentContract.IsStrict(model, state.Declaration))
            {
                GeneratedDocumentPlan plan = state.Generation!;
                foreach (string problem in plan.Problems)
                    findings.Error(plan.Status == DocumentGenerationStatus.Unavailable ? "document.generated-unavailable" : "document.generated-edited", location, problem);
                continue;
            }
            if (state.Level is "warn" or "refuse")
            {
                findings.Warning("document.due", location, $"Due at {state.Level}: {string.Join("; ", state.Reasons.Where(r => r.Level != "remind").Select(r => r.Summary))}. Revise it or record a document review.");
            }

            if (state.Unavailable.Count > 0)
            {
                findings.Warning("document.unavailable", location, $"Its declaration names {string.Join(", ", state.Unavailable)}, which no installed pack provides, so it cannot be evaluated{(state.DeclaresRefuse ? " and closes its product's release gate" : string.Empty)}. Install the pack or revise the declaration.");
            }

            if (state.Repository is not null)
            {
                continue;
            }

            // The estate's own generated content is held to its generator: a hand edit inside a region, or to a generated file, is refused.
            using FileStream? file = EstateFiles.IsSafeRelativePath(state.Path)
                ? EstateFiles.TryOpen(model.Root, state.Path, missingForDirectory: true) : null;
            if (file is null)
            {
                if (GeneratedDocumentContract.UsesStrictRegions(model, state.Declaration))
                    findings.Error("document.generated-unavailable", state.Path, "The declared generated regions are absent.");
                else findings.Warning("document.absent", state.Path, $"Declared living by {state.Declaration.Id}, and no such file is in the estate.");
                continue;
            }

            using var reader = new StreamReader(file);
            string text = reader.ReadToEnd();
            foreach (string problem in DocumentChecks.Generated(model, state.Declaration, text))
            {
                findings.Error("document.generated-edited", state.Path, $"Generated content was edited by hand: {problem}. Run vericairn docs regenerate {state.Path}; author outside the markers.");
            }
        }
    }

    private static void CheckRetirements(EstateModel model, FindingList findings)
    {
        foreach (RecordEnvelope retirement in model.Current("retirement"))
        {
            string? path = EstateModel.BodyString(retirement, "path");
            if (path is null)
            {
                continue;
            }

            // A retirement may name an entry in a directory the layout walk intentionally skips.
            bool exists = EstateFiles.IsSafeRelativePath(path) && EstateFiles.EntryExists(model.Root, path);
            string? retiredAt = EstateModel.BodyString(retirement, "retiredAt");
            if (retiredAt is not null && exists)
            {
                findings.Error("retirement.present", path, $"Retired at {retiredAt} according to {retirement.Id}, yet it still exists. Remove it.");
            }
            else if (retiredAt is null && !exists)
            {
                findings.Warning("retirement.absent", path, $"The artifact registered by {retirement.Id} is gone; record its retirement with a superseding record that sets retiredAt.");
            }
            else if (retiredAt is null)
            {
                findings.Info("retirement.pending", path, $"Temporary artifact; condition for removal: {EstateModel.BodyString(retirement, "condition")}");
            }
        }
    }

    /// <summary>
    /// The findings with each one about a record that a later revision supersedes marked as historical, naming that revision. Every
    /// finding stays, with its code, severity and location: a correction never rewrites what was found in the record it corrects.
    /// </summary>
    internal static FindingList MarkHistorical(EstateModel model, IEnumerable<Finding> findings)
    {
        var marked = new FindingList();
        foreach (Finding finding in findings)
        {
            if (SupersededRecord(model, finding.Location) is (RecordEnvelope record, string successor))
            {
                string by = model.ById.TryGetValue(successor, out RecordEnvelope? next) ? next.Type + " " + successor : successor;
                marked.Add(finding with { Message = finding.Message + $" Historical: {record.Type} {record.Id} is superseded by {by}; this finding stays as evidence about the superseded revision." });
            }
            else
            {
                marked.Add(finding);
            }
        }

        return marked;
    }

    // A finding located in a record file, at the file or within it ("#body.field" or ":line"), whose record a later revision supersedes.
    private static (RecordEnvelope Record, string Successor)? SupersededRecord(EstateModel model, string location)
    {
        if (!location.StartsWith(EstateLayout.RecordsDirectory + "/", StringComparison.Ordinal)) return null;
        int end = location.IndexOf(".json", StringComparison.Ordinal);
        if (end < 0) return null;
        string path = location[..(end + ".json".Length)];
        string id = Path.GetFileNameWithoutExtension(path);
        return model.ById.TryGetValue(id, out RecordEnvelope? record) && record.ExpectedPath == path && model.SupersededBy.TryGetValue(id, out string? successor)
            ? (record, successor) : null;
    }

    private static void CheckDocuments(EstateModel model, FindingList findings)
    {
        var retired = new HashSet<string>(model.Current("retirement").Where(r => EstateModel.BodyString(r, "retiredAt") is not null).Select(r => EstateModel.BodyString(r, "path") ?? string.Empty), StringComparer.Ordinal);
        HashSet<string> generated = model.Current("living-document").Where(d => EstateModel.BodyString(d, "repository") is null && GeneratedDocumentContract.IsStrict(model, d))
            .SelectMany(d => GeneratedDocumentVerification.Plan(model, d).Expected).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        foreach (RecordEnvelope revision in model.Current("document-revision"))
        {
            string? path = EstateModel.BodyString(revision, "path");
            string? hash = EstateModel.BodyString(revision, "hash");
            if (path is null || hash is null || generated.Contains(path))
            {
                continue;
            }

            byte[]? bytes = EstateFiles.IsSafeRelativePath(path)
                ? EstateFiles.TryReadAllBytes(model.Root, path, missingForDirectory: true) : null;
            if (bytes is null)
            {
                bool historicalGenerated = model.Current("living-document").Any(d => EstateModel.BodyString(d, "repository") is null
                    && GeneratedDocumentContract.IsStrict(model, d) && GeneratedDocumentContract.IsHistoricalPin(model, d, revision));
                if (retired.Contains(path) || historicalGenerated)
                {
                    findings.Info("document.retired", path, $"Pinned by {revision.Id} and deliberately retired; its last revision remains in history.");
                    continue;
                }

                findings.Error("document.missing", path, $"Pinned by {revision.Id} but the file does not exist.");
                continue;
            }

            string actual;
            try
            {
                actual = ContentHash.Sha256(RevisionLines.PinnedContent(bytes, revision));
                if (RevisionLines.IsAuthored(revision) && !bytes.AsSpan().SequenceEqual(RevisionLines.Refresh(model, path, bytes)))
                    findings.Error("document.revisions", path, "The revision region differs from its records. Refresh it with docs pin --render-template.");
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                findings.Error("document.revisions", path, "The authored-content pin requires one valid revision region after the title.");
                continue;
            }
            if (actual != hash)
            {
                // Both values are labeled: the one the revision pinned and the one the file has now. An authored-content pin hashes
                // the file without its generated revision history, so its message says what the two digests cover.
                string covers = RevisionLines.IsAuthored(revision) ? " Both digests cover the authored content, not the generated revision history." : "";
                findings.Error("document.drift", path, $"The file changed after revision record {revision.Id} pinned it. The revision pinned {hash}; the file now has {actual}.{covers} Record a new document-revision that supersedes it.");
            }
        }
    }
}
