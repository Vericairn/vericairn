// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Vericairn.Records.Canonical;

// A cut encodes format characters visibly before hashing and on both review surfaces.
// JSON escapes preserve the original text, including the bytes pinned by a file's hash.
internal static class CutRenderingJson
{
    internal static string Serialize(JsonElement document, bool pretty = false)
    {
        string json = pretty ? CanonicalJson.SerializePretty(document) : CanonicalJson.Serialize(document);
        StringBuilder? escaped = null;
        int index = 0;
        int copied = 0;
        foreach (Rune rune in json.EnumerateRunes())
        {
            int length = rune.Utf16SequenceLength;
            if (!rune.IsAscii && Rune.GetUnicodeCategory(rune) is
                UnicodeCategory.Format or UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                escaped ??= new StringBuilder(json.Length);
                escaped.Append(json.AsSpan(copied, index - copied));
                foreach (char unit in json.AsSpan(index, length))
                    escaped.Append("\\u").Append(((int)unit).ToString("x4", CultureInfo.InvariantCulture));
                copied = index + length;
            }
            index += length;
        }
        return escaped is null ? json : escaped.Append(json.AsSpan(copied)).ToString();
    }

    internal static byte[] SerializeUtf8(JsonElement document) => Encoding.UTF8.GetBytes(Serialize(document));
}
