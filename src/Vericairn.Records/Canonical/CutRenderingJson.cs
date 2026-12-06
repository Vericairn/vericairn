// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Vericairn.Records.Canonical;

// A cut encodes invisible formatting and filler characters visibly before hashing and on both review surfaces.
// JSON escapes preserve the original text, including the bytes pinned by a file's hash.
internal static class CutRenderingJson
{
    internal static string Serialize(JsonElement document, bool pretty = false) =>
        EscapeInvisibleCharacters(pretty ? CanonicalJson.SerializePretty(document) : CanonicalJson.Serialize(document));

    internal static string EscapeInvisibleCharacters(string text)
    {
        StringBuilder? escaped = null;
        int index = 0;
        int copied = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            int length = rune.Utf16SequenceLength;
            if (!rune.IsAscii && NeedsVisibleEscape(rune))
            {
                escaped ??= new StringBuilder(text.Length);
                escaped.Append(text.AsSpan(copied, index - copied));
                foreach (char unit in text.AsSpan(index, length))
                    escaped.Append("\\u").Append(((int)unit).ToString("x4", CultureInfo.InvariantCulture));
                copied = index + length;
            }
            index += length;
        }
        return escaped is null ? text : escaped.Append(text.AsSpan(copied)).ToString();
    }

    internal static byte[] SerializeUtf8(JsonElement document) => Encoding.UTF8.GetBytes(Serialize(document));

    private static bool NeedsVisibleEscape(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format or UnicodeCategory.Control
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
        // Combining grapheme joiner, Hangul fillers, Khmer inherent vowels and braille blank.
        || rune.Value is 0x034F or 0x115F or 0x1160 or 0x17B4 or 0x17B5 or 0x2800 or 0x3164 or 0xFFA0
        // Mongolian, BMP and supplementary variation selectors.
        || rune.Value is (>= 0x180B and <= 0x180D) or 0x180F or (>= 0xFE00 and <= 0xFE0F)
            or (>= 0xE0100 and <= 0xE01EF);
}
