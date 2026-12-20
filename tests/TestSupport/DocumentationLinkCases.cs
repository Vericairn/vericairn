// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.TestSupport;

internal static class DocumentationLinkCases
{
    internal static IEnumerable<(string Name, string Text, int Line)> ReviewCases(string commit)
    {
        const string address = "https://github.com/other/repo";
        yield return ("paragraph break", $"See the list [\n\n](<{address} built from {commit}>)", 3);
        yield return ("spaced destination", $"[x](<{address} built from {commit}>)", 1);
        yield return ("bare emphasis", $"*{address}*{commit}", 1);
        yield return ("bare strikethrough", $"~~{address}~~{commit}", 1);
        yield return ("bare brackets", $"[{address}]{commit}", 1);
        yield return ("emphasis after valid path", $"*{address}/tree/*{commit}", 1);
        yield return ("strikethrough after valid path", $"~~{address}/tree/~~{commit}", 1);
        yield return ("brackets after valid path", $"[{address}/tree/]{commit}", 1);

        // These destinations have valid repository names. Only the block boundary makes the ID plain text.
        string close = $"](<{address}/commit built from {commit}>)";
        yield return ("whitespace-only paragraph break", $"See the list [\r\n \t\r\n{close}", 3);
        yield return ("heading boundary", $"See the list [\r# Heading {close}", 2);
        yield return ("list item boundary", $"- See the list [\n- {close}", 2);
        yield return ("quote boundary", $"See the list [\n> {close}", 2);
        yield return ("fenced code boundary", $"See the list [\n~~~\n{close}\n~~~", 3);
        yield return ("HTML block boundary", $"See the list [\n<!-- {close} -->", 2);
        yield return ("heading inside a quoted list item", $"- > # Heading [\n  {close}", 2);
        yield return ("link reference definition boundary", $"[ref]: /example \"Title [\"\n{close}", 2);
        yield return ("reference definition with title on next line", $"[ref]: /example\n\"Title [\"\n{close}", 3);
        yield return ("standalone HTML block", $"<span>\nSee the list [\n{close}", 3);

        yield return ("invalid owner", $"[x](<https://github.com/other owner/repo/commit/{commit}>)", 1);
        yield return ("invalid repository punctuation", $"[x](<{address}~/commit/{commit}>)", 1);
        yield return ("ID in repository name", $"[x](<{address}-{commit} invalid>)", 1);
    }
}
