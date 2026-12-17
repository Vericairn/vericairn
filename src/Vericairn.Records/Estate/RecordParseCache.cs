// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;

namespace Vericairn.Records.Estate;

/// <summary>
/// Reuses envelope parsing, content hashes and view text findings for unchanged original bytes.
/// Semantic validation and its findings are computed afresh.
/// Owned by one serialized runtime session; source bytes are private snapshots, not buffers returned to callers.
/// </summary>
internal sealed class RecordParseCache
{
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);

    internal long ParsedFiles { get; private set; }

    internal long ScannedContents { get; private set; }

    internal RecordEnvelope? Parse(RecordFile file, FindingList findings) => Parse(file, findings, null);

    /// <summary>From 0.9.4 (FIX-148): parses as <see cref="Parse(RecordFile, FindingList)"/> does, counting a parse the cache could not spare in the context.</summary>
    internal RecordEnvelope? Parse(RecordFile file, FindingList findings, JudgmentContext? context)
    {
        if (!entries.TryGetValue(file.Path, out Entry? entry) || entry.Bytes is null || !SameBytes(entry.Bytes, file.Bytes))
        {
            var parsedFindings = new FindingList();
            RecordEnvelope? parsed = RecordParser.Parse(file.Bytes, file.Path, parsedFindings);
            // Cached envelopes may be returned by Session.Load. Their signature collection must not let a caller mutate a
            // later load's input. The body is already an independent, immutable JsonElement; every model/list stays fresh.
            RecordEnvelope? record = parsed is null ? null : new RecordEnvelope(parsed.Type, parsed.Id, parsed.At, parsed.By,
                parsed.Subject, parsed.Supersedes, parsed.Body, parsed.DeclaredHash, parsed.ComputedHash,
                Array.AsReadOnly(parsed.Signatures.ToArray()), parsed.Format);
            ContentMatch? content = entry?.Content;
            if (content is not null && !SameBytes(content.Bytes, file.Bytes)) content = null;
            entry = new Entry(file.Bytes, record, parsedFindings.ToArray(), content);
            entries[file.Path] = entry;
            ParsedFiles++;
            context?.Parsed();
        }
        else if (!ReferenceEquals(entry.Bytes, file.Bytes))
        {
            // A store snapshot changed, but these bytes did not. Retain the new private buffer so later loads need no scan.
            entry = entry with { Bytes = file.Bytes };
            entries[file.Path] = entry;
        }

        foreach (Finding finding in entry.Findings)
        {
            findings.Add(finding);
        }
        return entry.Record;
    }

    internal ContentMatch AddContentFindings(string path, byte[] bytes, FindingList findings,
        Func<string, string?>? readStored, bool trusted, Dictionary<string, EstateChecks.RecordContentScan> scanned, Dictionary<string, ContentMatch> matched)
    {
        entries.TryGetValue(path, out Entry? entry);
        ContentMatch? match = entry?.Content;
        if (match is null || !SameBytes(match.Bytes, bytes) || trusted && !match.Scanned)
        {
            // Use the bytes the walker actually opened, even when the store's parsed snapshot is older.
            string digest = ContentHash.Sha256(bytes);
            bool scannedHere = scanned.TryGetValue(digest, out EstateChecks.RecordContentScan scan);
            Finding[]? content = scannedHere ? scan.Findings : null;
            content ??= readStored?.Invoke(digest) is string json ? ReadContent(json, bytes) : null;
            if (content is null)
            {
                scan = EstateChecks.ScanRecordContent(bytes);
                content = scan.Findings;
                scanned.Add(digest, scan);
                ScannedContents++;
                scannedHere = true;
            }

            byte[] matchBytes = entry?.Bytes is byte[] parsed && SameBytes(parsed, bytes) ? parsed : bytes;
            match = new(matchBytes, content, scannedHere);
            matched.Add(path, match);
        }

        foreach (Finding finding in match.Findings)
            findings.Add(finding with { Location = path + finding.Location });
        return match;
    }

    internal void RememberContentFindings(Dictionary<string, ContentMatch> matched)
    {
        foreach ((string path, ContentMatch content) in matched)
        {
            // A record can arrive after judgment and before the walk. Save those exact findings for its eventual parse entry.
            if (!entries.TryGetValue(path, out Entry? entry)) entry = new(null, null, [], null);
            if (!content.Scanned && entry.Content is { Scanned: true } existing && SameBytes(existing.Bytes, content.Bytes)) continue;
            entries[path] = entry with { Content = content };
        }
    }

    internal sealed record ContentMatch(byte[] Bytes, Finding[] Findings, bool Scanned);

    private static Finding[]? ReadContent(string json, byte[] bytes)
    {
        try
        {
            Finding[]? content = JsonSerializer.Deserialize<Finding[]>(json);
            return content is not null && Array.TrueForAll(content, IsContentFinding) && EstateChecks.RestoreRecordContent(content, bytes) ? content : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static bool IsContentFindingCode(ReadOnlySpan<char> code) => code is
        "layout.binary" or "layout.encoding" or "layout.line-endings" or "portability.absolute-path"
        or "secrets.pattern" or "secrets.key" or "writing.spacing";

    private static bool IsContentFinding(Finding? finding) => finding is
    {
        Severity: Severity.Error or Severity.Warning,
        Location: not null,
        Message.Length: > 0,
    } && IsContentFindingCode(finding.Code) && (finding.Location.Length == 0 || finding.Location[0] == '#' || EstateChecks.IsLineSuffix(finding.Location));

    private static bool SameBytes(byte[] left, byte[] right) =>
        ReferenceEquals(left, right) || left.AsSpan().SequenceEqual(right);

    internal void Retain(IReadOnlyDictionary<string, RecordFile> files)
    {
        foreach (string path in entries.Keys.Where(path => !files.ContainsKey(path)).ToArray())
        {
            entries.Remove(path);
        }
    }

    internal void Forget(string path) => entries.Remove(path);

    private sealed record Entry(byte[]? Bytes, RecordEnvelope? Record, IReadOnlyList<Finding> Findings, ContentMatch? Content);
}
