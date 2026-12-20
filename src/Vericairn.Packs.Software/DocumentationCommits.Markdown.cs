// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Text.RegularExpressions;
using Vericairn.Records.Estate;

namespace Vericairn.Packs.Software;

internal static partial class DocumentationCommits
{
    private readonly record struct MarkdownLink(int DestinationStart, int DestinationEnd, int End);

    // CommonMark 0.31.2 § 6.3, link destination and inline link (including example 510).
    // https://spec.commonmark.org/0.31.2/#link-destination
    // Keep source offsets. Only the destination can attribute an ID, and its closing link delimiter ends any bare URL run.
    private static IEnumerable<MarkdownLink> MarkdownLinks(string text)
    {
        if (!text.Contains("](", StringComparison.Ordinal)) yield break;
        bool[] barriers = MarkdownCode.InlineBlockBarriers(text, out bool[] literal);
        var brackets = new Stack<bool>();
        int blockEnd = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (i == blockEnd)
            {
                brackets.Clear();
                int barrier = Array.IndexOf(barriers, true, i);
                blockEnd = barrier < 0 ? text.Length : barrier + 1;
            }

            if (literal[i]) continue;
            if (EscapesPunctuation(text.AsSpan(0, blockEnd), i)) i++;
            else if (text[i] == '`') i = CodeSpanEnd(text, i, blockEnd);
            else if (text[i] == '[') brackets.Push(i > 0 && text[i - 1] == '!');
            else if (text[i] == ']' && brackets.TryPop(out bool image))
            {
                if (i + 1 < blockEnd && text[i + 1] == '(' && ReadInlineLink(text.AsSpan(0, blockEnd), i + 2) is MarkdownLink link)
                {
                    yield return link;
                    i = link.End - 1;
                    if (!image) brackets.Clear();
                }
            }
        }
    }

    private static int CodeSpanEnd(string text, int start, int blockEnd)
    {
        int openEnd = BacktickRunEnd(text.AsSpan(0, blockEnd), start);
        for (int close = text.IndexOf('`', openEnd, blockEnd - openEnd); close >= 0;)
        {
            int end = BacktickRunEnd(text.AsSpan(0, blockEnd), close);
            if (end - close == openEnd - start) return end - 1;
            close = text.IndexOf('`', end, blockEnd - end);
        }
        return openEnd - 1;
    }

    private static int BacktickRunEnd(ReadOnlySpan<char> text, int start)
    {
        while (start < text.Length && text[start] == '`') start++;
        return start;
    }

    private static MarkdownLink? ReadInlineLink(ReadOnlySpan<char> text, int index)
    {
        int start = SkipLinkSpace(text, index);
        if (start == text.Length) return null;
        if (text[start] == ')') return new(start, start, start + 1);
        int end = DestinationEnd(text, start);
        if (end < 0) return null;
        bool angled = text[start] == '<';
        int afterDestination = angled ? end + 1 : end;
        int close = SkipLinkSpace(text, afterDestination);
        if (close < text.Length && close > afterDestination && text[close] != ')')
        {
            int afterTitle = TitleEnd(text, close);
            if (afterTitle < 0) return null;
            close = SkipLinkSpace(text, afterTitle);
        }
        return close < text.Length && text[close] == ')' ? new(angled ? start + 1 : start, end, close + 1) : null;
    }

    private static int DestinationEnd(ReadOnlySpan<char> text, int start)
    {
        if (text[start] == '<')
        {
            for (int i = start + 1; i < text.Length; i++)
            {
                if (EscapesPunctuation(text, i)) i++;
                else if (text[i] == '>') return i;
                else if (text[i] is '<' or '\r' or '\n') break;
            }
            return -1;
        }

        int depth = 0;
        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];
            if (c <= ' ' || c == '\u007f') return depth == 0 && i > start ? i : -1;
            if (EscapesPunctuation(text, i)) i++;
            else if (c == '(') depth++;
            else if (c == ')' && depth-- == 0) return i;
        }
        return -1;
    }

    private static int TitleEnd(ReadOnlySpan<char> text, int start)
    {
        char opening = text[start];
        if (opening is not ('\'' or '"' or '(')) return -1;
        char closing = opening == '(' ? ')' : opening;
        bool emptyLine = false;
        for (int i = start + 1; i < text.Length; i++)
        {
            char c = text[i];
            if (EscapesPunctuation(text, i)) { i++; emptyLine = false; }
            else if (c == closing) return i + 1;
            else if (opening == '(' && c == '(') return -1;
            else if (c is '\r' or '\n')
            {
                if (emptyLine) return -1;
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                emptyLine = true;
            }
            else if (c is not (' ' or '\t')) emptyLine = false;
        }
        return -1;
    }

    private static int SkipLinkSpace(ReadOnlySpan<char> text, int index)
    {
        while (index < text.Length && text[index] is ' ' or '\t') index++;
        if (index < text.Length && text[index] is '\r' or '\n')
        {
            if (text[index++] == '\r' && index < text.Length && text[index] == '\n') index++;
            while (index < text.Length && text[index] is ' ' or '\t') index++;
        }
        return index;
    }

    private static bool EscapesPunctuation(ReadOnlySpan<char> text, int index) => text[index] == '\\' && index + 1 < text.Length
        && char.IsAscii(text[index + 1]) && !char.IsAsciiLetterOrDigit(text[index + 1]) && text[index + 1] is >= '!' and <= '~';

    private static string? MarkdownLinkPrefix(string before)
    {
        // Decode punctuation escapes and entities together so an escaped ampersand never starts an entity.
        string decoded = DestinationEscape().Replace(before, match =>
            match.Value[0] == '\\' ? match.Value[1..] : WebUtility.HtmlDecode(match.Value));
        int scheme = decoded.IndexOf("://", StringComparison.Ordinal);
        if (scheme <= 0 || !char.IsAsciiLetter(decoded[0])
            || !ContainsOnlySchemeCharacters(decoded.AsSpan(0, scheme))) return null;
        return decoded[(scheme + 3)..];
    }

    private static bool ContainsOnlySchemeCharacters(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.')) return false;
        return true;
    }

    [GeneratedRegex("""\\([!-/:-@\[-`{-~])|&(?:#[0-9]{1,7}|#[xX][0-9A-Fa-f]{1,6}|[A-Za-z][A-Za-z0-9]+);""", RegexOptions.CultureInvariant)]
    private static partial Regex DestinationEscape();
}
