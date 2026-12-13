// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text;
using System.Text.Json;
using Vericairn.Records.Model;

namespace Vericairn.Records.Estate;

public static partial class EstateChecks
{
    // Bump when record text scanning or the stored findings change, including the rules it calls.
    internal const int RecordContentScannerVersion = 2;
    private const string RecordContentPath = "records/content.json";

    internal readonly record struct RecordContentScan(Finding[] Findings, Finding[] Stored);

    // Store source coordinates for findings that quote keys or prose. Resolve them from the digest-matched record on replay.
    internal static RecordContentScan ScanRecordContent(byte[] bytes)
    {
        var findings = new FindingList();
        List<(int Index, Finding Finding)>? replacements = null;
        ScanText(bytes, RecordContentPath, findings, cacheFinding: (index, finding) => (replacements ??= []).Add((index, finding)));
        Finding[] content = findings.Select(finding => finding with { Location = finding.Location[RecordContentPath.Length..] }).ToArray();
        if (replacements is null) return new(content, content);

        var stored = (Finding[])content.Clone();
        foreach ((int index, Finding finding) in replacements)
            stored[index] = finding.Code == "secrets.key" ? finding : finding with { Location = content[index].Location };
        return new(content, stored);
    }

    internal static bool RestoreRecordContent(Finding[] findings, byte[] bytes)
    {
        if (!Array.Exists(findings, finding => finding.Code is "secrets.key" or "writing.spacing")) return true;
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            JsonElement record = document.RootElement;
            if (record.ValueKind != JsonValueKind.Object) return false;

            var keys = new Dictionary<int, int>();
            var fields = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            for (int index = 0; index < findings.Length; index++)
            {
                Finding finding = findings[index];
                if (finding.Code == "secrets.key")
                {
                    if (finding.Location.Length == 0 || finding.Location[0] != '#' || finding.Message != SecretKeyMessage
                        || !TryCoordinate(finding.Location.AsSpan(1), out int ordinal) || !keys.TryAdd(ordinal, index)) return false;
                }
                else if (finding.Code == "writing.spacing")
                {
                    string? message = RestoreSpacingMessage(finding, record, fields);
                    if (message is null) return false;
                    findings[index] = finding with { Message = message };
                }
            }

            if (keys.Count == 0) return true;
            int current = 0;
            VisitKeyPaths(record, "$", (property, _, path) =>
            {
                if (keys.TryGetValue(current++, out int index) && SecretShapes.SecretKeyName().IsMatch(property.Name))
                {
                    keys.Remove(current - 1);
                    findings[index] = findings[index] with { Location = "#" + path };
                }
            });
            return keys.Count == 0;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string? RestoreSpacingMessage(Finding finding, JsonElement record, Dictionary<string, byte[]> fields)
    {
        const string prefix = "#body.";
        int separator = finding.Location.LastIndexOf(':');
        if (!finding.Location.StartsWith(prefix, StringComparison.Ordinal) || separator <= prefix.Length
            || !IsLineSuffix(finding.Location.AsSpan(separator))) return null;
        string field = finding.Location[prefix.Length..separator];
        if (!fields.TryGetValue(field, out byte[]? prose))
        {
            if (!RecordProseFields.Contains(field, StringComparer.Ordinal) || !record.TryGetProperty("body", out JsonElement body)
                || body.ValueKind != JsonValueKind.Object || !body.TryGetProperty(field, out JsonElement value)
                || value.ValueKind != JsonValueKind.String) return null;
            prose = Encoding.UTF8.GetBytes(value.GetString()!);
            fields.Add(field, prose);
        }

        int colon = finding.Message.IndexOf(':');
        if (colon < 1 || !TryCoordinate(finding.Message.AsSpan(0, colon), out int offset)
            || !TryCoordinate(finding.Message.AsSpan(colon + 1), out int length) || length == 0 || offset > prose.Length - length) return null;
        return WritingScanner.SpacingMessage(Encoding.UTF8.GetString(prose, offset, length));
    }

    private static bool TryCoordinate(ReadOnlySpan<char> text, out int coordinate) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out coordinate);
}
