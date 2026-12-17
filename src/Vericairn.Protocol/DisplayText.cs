// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text;

namespace Vericairn.Protocol;

internal static class DisplayText
{
    /// <summary>Escapes controls and line breaks and collapses runs of spaces in an untrusted display field.</summary>
    internal static string SingleLine(string? text) => SingleLine(text, collapseSpaces: true);

    /// <summary>Escapes controls and line breaks without changing printable spaces in the displayed text.</summary>
    internal static string SingleLinePreservingSpaces(string? text) => SingleLine(text, collapseSpaces: false);

    private static string SingleLine(string? text, bool collapseSpaces)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var shown = new StringBuilder(text.Length);
        bool spaced = false;
        foreach (Rune rune in text.EnumerateRunes())
        {
            switch (rune.Value)
            {
                case '\n': shown.Append("\\n"); spaced = false; continue;
                case '\r': shown.Append("\\r"); spaced = false; continue;
                case '\t': shown.Append("\\t"); spaced = false; continue;
            }

            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (collapseSpaces && category == UnicodeCategory.SpaceSeparator)
            {
                if (!spaced) shown.Append(' ');
                spaced = true;
                continue;
            }

            spaced = false;
            if (Rune.IsControl(rune) || category is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)
                shown.Append(CultureInfo.InvariantCulture, $"\\u{{{rune.Value:X4}}}");
            else
                shown.Append(rune.ToString());
        }

        return shown.ToString();
    }
}
