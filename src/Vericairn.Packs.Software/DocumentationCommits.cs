// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vericairn.Protocol;
using Vericairn.Runtime.Providers;

namespace Vericairn.Packs.Software;

/// <summary>
/// From 0.9.7 (FIX-208): the forty-digit commit ids a release's documentation set names in any of its files, hand-kept ones such as
/// README.md included, judged against the published history of the repository that holds the set. A remote-tracking branch or a tag
/// must reach each, so that a set never depends on a commit only one machine holds, as 0.9.5's set did when it retained a build commit
/// a rebase had left behind. An id inside a link that names another repository on a forge host is that repository's and is left to it;
/// an id in a link to this repository, in any of its forms, or in a link that names no repository is judged. An id written in plain
/// text that the set's repository does not hold passes when another hosted repository the caller names, such as the estate's,
/// publishes it; a commit the set's repository holds is judged by that repository alone. A finding names a commit only when a
/// repository holds it as one; any other id is located by its file and line and never repeated, since it may be a secret rather than
/// a commit.
/// </summary>
internal static partial class DocumentationCommits
{
    // A link's text before the id is read back at most this far, to its whitespace; an id further into an unbroken run is not in a link.
    private const int LinkReach = 2048;

    // UTF-32 must be tested before UTF-16, whose little-endian mark is a prefix of it.
    private static readonly Encoding[] MarkedEncodings =
    [
        new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true),
        new UTF32Encoding(bigEndian: true, byteOrderMark: true, throwOnInvalidCharacters: true),
        new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
        new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true),
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true),
    ];
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // Offset identifies the occurrence in the decoded text, or inside its string token in a JSON file.
    internal sealed record Occurrence(string File, int Line, string Commit, string? Link, long Offset = 0);

    internal sealed record ReferenceScan(IReadOnlyList<Occurrence> References, IReadOnlyList<Occurrence> BuildPins,
        IReadOnlyList<string> UnreadableFiles)
    {
        internal string[] Ids => [.. References.Concat(BuildPins).Select(o => o.Commit).Distinct(StringComparer.Ordinal)];
    }

    internal static bool IsSetVersion(string version) => SetVersion().IsMatch(version);

    internal static string? NormalizeId(string? id) =>
        id is { Length: 40 } && id.All(char.IsAsciiHexDigit) ? id.ToLowerInvariant() : null;

    internal static string Decode(ReadOnlySpan<byte> bytes)
    {
        foreach (Encoding encoding in MarkedEncodings)
            if (bytes.StartsWith(encoding.Preamble)) return encoding.GetString(bytes[encoding.Preamble.Length..]);
        return Utf8.GetString(bytes);
    }

    /// <summary>
    /// The text whose references are judged, decoded as <see cref="Decode"/> decodes it. Text in a supported encoding holds no NUL
    /// character: UTF-16 or UTF-32 written without a byte-order mark reads as valid UTF-8 with a NUL between its letters, which
    /// would hide every ID in it, so such a file is refused as undecodable rather than judged clean.
    /// </summary>
    internal static string DecodeText(ReadOnlySpan<byte> bytes)
    {
        string text = Decode(bytes);
        return text.Contains('\0', StringComparison.Ordinal)
            ? throw new DecoderFallbackException("The file holds a NUL character, so it is not text in a supported encoding.")
            : text;
    }

    internal static JsonDocument ReadManifest(byte[] bytes) => JsonDocument.Parse(Decode(bytes));

    internal static string? BuildPin(JsonElement manifest) => manifest.ValueKind == JsonValueKind.Object
        && manifest.TryGetProperty("commit", out JsonElement commit) && commit.ValueKind == JsonValueKind.String
        ? NormalizeId(commit.GetString()) : null;

    internal static string RelativePath(string directory, string path) =>
        Path.GetRelativePath(directory, path).Replace(Path.DirectorySeparatorChar, '/');

    internal static ReferenceScan Scan(IEnumerable<(string Path, byte[] Bytes)> files,
        Func<string, byte[], Occurrence, bool>? verifiedReference = null)
    {
        var references = new List<Occurrence>();
        var buildPins = new List<Occurrence>();
        var unreadable = new List<string>();
        foreach ((string path, byte[] bytes) in files)
        {
            var fileReferences = new List<Occurrence>();
            var filePins = new List<Occurrence>();
            try
            {
                string decoded = DecodeText(bytes);
                if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    ScanJson(path, decoded, fileReferences, filePins);
                else
                    fileReferences.AddRange(Find(path, decoded));
            }
            catch (Exception error) when (error is DecoderFallbackException or JsonException or InvalidOperationException)
            {
                unreadable.Add(path);
                continue;
            }

            references.AddRange(verifiedReference is null ? fileReferences : fileReferences.Where(o => !verifiedReference(path, bytes, o)));
            buildPins.AddRange(filePins);
        }

        return new ReferenceScan(references, buildPins, unreadable);
    }

    private static void ScanJson(string path, string decoded, List<Occurrence> references, List<Occurrence> buildPins)
    {
        byte[] utf8 = Utf8.GetBytes(decoded);
        var reader = new Utf8JsonReader(utf8);
        int line = 1, counted = 0;
        bool buildPin = false;
        while (reader.Read())
        {
            if (reader.TokenType is not (JsonTokenType.String or JsonTokenType.PropertyName))
            {
                buildPin = false;
                continue;
            }

            int start = (int)reader.TokenStartIndex;
            line += CountNewlines(utf8.AsSpan(counted, start - counted));
            counted = start;
            string token = reader.GetString()!;
            if (buildPin && NormalizeId(token) is string pin)
                buildPins.Add(new Occurrence(path, line, pin, null, start + 1));
            else
                references.AddRange(Find(path, token).Select(o => o with { Line = line, Offset = start + 1 + o.Offset }));

            buildPin = path == "manifest.json" && reader.CurrentDepth == 1
                && reader.TokenType == JsonTokenType.PropertyName && token == "commit";
        }
    }

    /// <summary>Every full ID in one file's decoded text, including the byte-independent offset and source line.</summary>
    internal static IReadOnlyList<Occurrence> Find(string file, string text)
    {
        var found = new List<Occurrence>();
        MatchCollection matches = CommitId().Matches(text);
        if (matches.Count == 0) return found;
        using IEnumerator<MarkdownLink> links = MarkdownLinks(text).GetEnumerator();
        bool hasLink = links.MoveNext();
        int line = 1, counted = 0, afterLink = 0;
        foreach (Match match in matches)
        {
            for (int i = counted; i < match.Index; i++)
                if (text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n'))) line++;
            counted = match.Index;
            while (hasLink && match.Index >= links.Current.End)
            {
                afterLink = links.Current.End;
                hasLink = links.MoveNext();
            }

            int start = match.Index;
            string? link;
            if (hasLink && start >= links.Current.DestinationStart)
            {
                link = start + match.Length <= links.Current.DestinationEnd
                    ? MarkdownLinkPrefix(text[links.Current.DestinationStart..start])
                    : null;
            }
            else
            {
                int limit = Math.Max(afterLink, start - LinkReach);
                while (start > limit && UrlCharacter(text[start - 1])) start--;
                bool angleEnclosed = start > 0 && text[start - 1] == '<' && ClosesAutolink(text.AsSpan(match.Index + match.Length));
                ReadOnlySpan<char> before = text.AsSpan(start, match.Index - start);
                if (!angleEnclosed) before = before[(before.LastIndexOfAny("*~[]") + 1)..];
                link = BareLinkPrefix(before, angleEnclosed);
            }
            found.Add(new Occurrence(file, line, match.Value.ToLowerInvariant(), link, match.Index));
        }

        return found;
    }

    private static int CountNewlines(ReadOnlySpan<byte> text)
    {
        int lines = 0;
        for (int i = 0; i < text.Length; i++)
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n'))) lines++;
        return lines;
    }

    private static string? BareLinkPrefix(ReadOnlySpan<char> before, bool angleEnclosed)
    {
        int scheme = before.LastIndexOf("://", StringComparison.Ordinal);
        if (scheme < 0) return null;
        ReadOnlySpan<char> address = before[(scheme + 3)..];
        // Angle delimiters give autolinks an explicit boundary. In a bare URL run, an unmatched closing
        // parenthesis ends attribution even when surrounding markup obscures the Markdown link label.
        if (!angleEnclosed)
        {
            int depth = 0;
            foreach (char c in address)
            {
                if (c == '(') depth++;
                else if (c == ')' && depth-- == 0) return null;
            }
        }
        return address.ToString();
    }

    private static bool ClosesAutolink(ReadOnlySpan<char> after)
    {
        foreach (char c in after)
        {
            if (c == '>') return true;
            if (c <= ' ' || c is '\u007f' or '<') return false;
        }
        return false;
    }

    internal static List<FindingDto> Unjudgeable(ReferenceScan scan, string code, string prefix, string severity, string? suffix = null) =>
        [.. scan.UnreadableFiles.Select(file => new FindingDto(severity, code, prefix + file,
            "The file could not be decoded as text in a supported encoding (UTF-8, or UTF-16 or UTF-32 with a byte-order mark, holding no NUL character) or, for a .json file, parsed as JSON. Its commit references cannot be judged."
            + (suffix is null ? string.Empty : " " + suffix)))];

    /// <summary>
    /// The repository an origin URL names, as host and path in lower case without a user, port or ".git", such as
    /// <c>github.com/owner/name</c>; null for a local path or an address that names no repository on a host.
    /// </summary>
    internal static string? Repository(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)) return null;
        string address = origin.Trim();
        int scheme = address.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) address = address[(scheme + 3)..];
        else
        {
            // The short form [user@]host:path; a path with no host, or with a drive letter, is local.
            int colon = address.IndexOf(':', StringComparison.Ordinal);
            int separator = address.IndexOfAny(['/', '\\']);
            if (colon <= 0 || (separator >= 0 && separator < colon) || (colon == 1 && char.IsAsciiLetter(address[0]))) return null;
            address = address[..colon] + "/" + address[(colon + 1)..];
        }

        address = WithoutUser(address).TrimEnd('/');
        if (address.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) address = address[..^4];
        int slash = address.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0 || slash == address.Length - 1) return null;
        string host = Host(address[..slash]);
        return host.Length == 0 ? null : (host + address[slash..]).ToLowerInvariant();
    }

    // The hosts whose paths name a repository as owner and name (or GitLab's group path before /-/); on any other host but the
    // origin's own, a link's path names no repository, and an id in it is judged.
    private static readonly HashSet<string> ForgeHosts = new(StringComparer.Ordinal) { "github.com", "gitlab.com", "bitbucket.org", "codeberg.org" };

    /// <summary>
    /// The repository a link names, as <see cref="Repository"/> writes one, from the link's text after its scheme up to the id: on a
    /// known forge host, or on <paramref name="originHost"/>, the host without <c>www.</c> and the owner and name that follow, or the
    /// group path before GitLab's <c>/-/</c>, without <c>.git</c> and before any query or fragment. GitHub's raw-content host names the
    /// github.com repository of its owner and name. Null for a link that names no repository: one on another host (a forge's API host
    /// included, so that its links are judged), one whose path holds fewer than two segments before the id, and one whose path holds a
    /// dot segment or a percent-encoded character, or one whose owner or name uses characters outside ASCII letters, digits,
    /// periods, underscores and hyphens.
    /// </summary>
    internal static string? LinkRepository(string link, string? originHost = null)
    {
        ArgumentNullException.ThrowIfNull(link);
        string address = WithoutUser(link);
        int end = address.IndexOfAny(['?', '#']);
        if (end >= 0) address = address[..end];
        int slash = address.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0) return null;
        string host = Host(address[..slash]);
        string[] segments = address[(slash + 1)..].Split('/');
        if (host == "raw.githubusercontent.com") host = "github.com";
        if (host.Length == 0 || (!ForgeHosts.Contains(host) && host != originHost)) return null;
        // A dot segment or a percent-encoded character can make a path resolve elsewhere than it reads; such a link names no
        // repository, and its id is judged.
        if (segments.Any(s => s is "." or ".." || s.Contains('%', StringComparison.Ordinal))) return null;
        // GitLab routes can name nested groups. Keep that convention for self-hosted origins as well.
        int dash = host == "gitlab.com" || !ForgeHosts.Contains(host) ? Array.IndexOf(segments, "-") : -1;
        string[] repository = dash >= 2 ? segments[..dash] : segments.Length >= 2 ? segments[..2] : [];
        // With no path segment or query/fragment after the repository name, the ID is part of the name itself.
        if (repository.Length == 0 || (end < 0 && repository.Length == segments.Length)) return null;
        if (repository[^1].EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repository[^1] = repository[^1][..^4];
        return repository.All(IsForgeName) ? (host + "/" + string.Join('/', repository)).ToLowerInvariant() : null;
    }

    private static bool IsForgeName(string segment) => segment.Length > 0 && segment is not ("." or "..")
        && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    /// <summary>
    /// Whether an occurrence is judged: every id but one inside a link that names, on a known forge host or the origin's own host, a
    /// repository other than the one the origin names. A link to this repository in any of its forms (with <c>www.</c>, with
    /// <c>.git</c>, raw content), a link that names no repository and a link on any other host, a forge's API host included, are judged;
    /// with no origin to compare, every id is judged.
    /// </summary>
    internal static bool Judged(Occurrence occurrence, string? origin)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        if (occurrence.Link is null || Repository(origin) is not string repository) return true;
        string originHost = repository[..repository.IndexOf('/', StringComparison.Ordinal)];
        if (LinkRepository(occurrence.Link, originHost) is not string named) return true;
        string address = WithoutUser(occurrence.Link);
        int slash = address.IndexOf('/', StringComparison.Ordinal);
        string link = (Host(address[..slash]) + address[slash..]).ToLowerInvariant();
        return named == repository || link.StartsWith(repository + "/", StringComparison.Ordinal);
    }

    internal static CommitPublication Publication(CommitPublications publications, string id)
    {
        if (publications.Commits.TryGetValue(id, out CommitPublication held)) return held;
        foreach ((string known, CommitPublication publication) in publications.Commits)
            if (known.Equals(id, StringComparison.OrdinalIgnoreCase)) return publication;
        return CommitPublication.Unknown;
    }

    /// <summary>
    /// The ids of judged occurrences that the set's repository does not hold as commits, absent from it or beyond a shallow clone's
    /// boundary: the only ones another repository may publish. A commit the set's repository holds is its own, and only its own
    /// remote-tracking branches and tags say whether it was pushed.
    /// </summary>
    internal static string[] Unresolved(IReadOnlyList<Occurrence> occurrences, CommitPublications publications)
    {
        ArgumentNullException.ThrowIfNull(occurrences);
        ArgumentNullException.ThrowIfNull(publications);
        return [.. occurrences.Where(o => Judged(o, publications.Origin)).Select(o => o.Commit).Distinct(StringComparer.Ordinal)
            .Where(c => Publication(publications, c) is CommitPublication.Absent or CommitPublication.Unknown)];
    }

    /// <summary>
    /// Whether another repository's answer may speak for an id the set's repository does not hold: its origin names a hosted
    /// repository, and a different one from the set's. A clone of the set's own repository, or one whose origin is a local path or
    /// unknown, never does.
    /// </summary>
    internal static bool Speaks(CommitPublications other, CommitPublications publications)
    {
        ArgumentNullException.ThrowIfNull(other);
        ArgumentNullException.ThrowIfNull(publications);
        return Repository(other.Origin) is string theirs && Repository(publications.Origin) is string ours && theirs != ours;
    }

    internal static List<FindingDto> Judge(ReferenceScan scan, CommitPublications publications, string code, string repository, string prefix,
        string unknownSeverity, IReadOnlyList<CommitPublications>? others = null, string severity = "error", string? suffix = null,
        string othersName = "the other repositories named with --also", string hint = "another repository's commit passes when a link names that repository, or when its clone is named with --also")
    {
        List<FindingDto> findings = Judge(scan.References, publications, code, repository, prefix, unknownSeverity, others, severity, suffix, othersName, hint);
        findings.AddRange(Judge(scan.BuildPins, publications, code, "the primary repository", prefix, unknownSeverity, severity: severity,
            suffix: suffix, hint: "the manifest must name a published build commit of the primary repository"));
        return findings;
    }

    /// <summary>
    /// The findings for the ids a set names, judged against the repository and the <paramref name="others"/> the caller names, such as
    /// the estate's. An id the set's repository holds is judged by that repository alone: none for one its remote-tracking branches or
    /// tags reach, and a finding of <paramref name="severity"/> naming one they do not. For an id it does not hold, another repository
    /// whose origin names a different hosted repository may speak: none when one publishes it, a finding naming it when one holds it
    /// and does not, and otherwise a finding of <paramref name="severity"/> without repeating the id, or of
    /// <paramref name="unknownSeverity"/> when the set's repository is a shallow clone that lacks it. Another clone's shallowness never
    /// counts. Each finding names the file, as <paramref name="prefix"/> and the file's path, and its lines, and ends with
    /// <paramref name="suffix"/> when one is given.
    /// </summary>
    private static List<FindingDto> Judge(IReadOnlyList<Occurrence> occurrences, CommitPublications publications, string code, string repository, string prefix,
        string unknownSeverity, IReadOnlyList<CommitPublications>? others = null, string severity = "error", string? suffix = null,
        string othersName = "the other repositories named with --also", string hint = "another repository's commit passes when a link names that repository, or when its clone is named with --also")
    {
        ArgumentNullException.ThrowIfNull(occurrences);
        ArgumentNullException.ThrowIfNull(publications);
        CommitPublications[] speaking = [.. (others ?? []).Where(o => Speaks(o, publications))];
        string tail = suffix is null ? string.Empty : " " + suffix;
        string elsewhere = speaking.Length == 0 ? string.Empty : " or of " + othersName;
        string attributionHint = Repository(publications.Origin) is null
            ? " The clone's origin has no hosted repository identity, so the check cannot distinguish links to other repositories' commits " +
                "from links to this repository's commits. Set the clone's origin to the repository's hosted URL so the check can attribute those links."
            : string.Empty;
        var findings = new List<FindingDto>();
        foreach (IGrouping<(string File, string Commit), Occurrence> named in occurrences.Where(o => Judged(o, publications.Origin))
            .GroupBy(o => (o.File, o.Commit)).OrderBy(g => g.Key.File, StringComparer.Ordinal).ThenBy(g => g.Min(o => o.Line)))
        {
            (string lines, string verb) = Lines([.. named.Select(o => o.Line).Distinct().Order()]);
            string location = prefix + named.Key.File, id = named.Key.Commit;
            CommitPublication own = Publication(publications, id);
            if (own == CommitPublication.Published) continue;
            if (own == CommitPublication.Unpublished)
            {
                findings.Add(new(severity, code, location, $"{lines} {verb} commit {id}, which no remote-tracking branch or tag of {repository} reaches, such as a local commit or one a rebase left behind. A documentation set names only commits of the pushed history: build from a pushed commit, or name one.{tail}"));
                continue;
            }

            CommitPublication[] theirs = [.. speaking.Select(o => Publication(o, id))];
            if (theirs.Contains(CommitPublication.Published)) continue;
            if (theirs.Contains(CommitPublication.Unpublished))
                findings.Add(new(severity, code, location, $"{lines} {verb} commit {id}, a commit that one of {othersName} holds and no remote-tracking branch or tag of it reaches, such as a local commit or one a rebase left behind. Name a commit of its pushed history instead.{tail}"));
            else if (own == CommitPublication.Unknown)
                findings.Add(new(unknownSeverity, code, location, $"{lines} {verb} a forty-digit id that {repository}, a shallow clone, lacks, so whether a branch or tag reaches it cannot be judged here; fetch the full history and check again.{tail}"));
            else
                findings.Add(new(severity, code, location, $"{lines} {verb} a forty-digit id that is no commit of {repository}{elsewhere}, so no branch or tag reaches it; the id is not repeated here, since it may not be a commit at all. Name a commit of the pushed history instead, or remove the id; {hint}.{attributionHint}{tail}"));
        }

        return findings;
    }

    private static (string Text, string Verb) Lines(IReadOnlyList<int> lines) => lines.Count switch
    {
        1 => ("Line " + lines[0], "names"),
        2 => ($"Lines {lines[0]} and {lines[1]}", "name"),
        _ => ("Lines " + string.Join(", ", lines.Take(lines.Count - 1)) + " and " + lines[^1], "name"),
    };

    // A host in lower case, without a port or a leading www.
    private static string Host(string host)
    {
        int port = host.IndexOf(':', StringComparison.Ordinal);
        if (port >= 0) host = host[..port];
        host = host.ToLowerInvariant();
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    // The characters an angle-bracket autolink can hold. Bare runs also stop at emphasis, strikethrough and bracket markup.
    private static bool UrlCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~' or ':' or '/' or '?' or '#' or '[' or ']'
        or '@' or '!' or '$' or '&' or '(' or ')' or '*' or '+' or ',' or ';' or '=' or '%';

    private static string WithoutUser(string address)
    {
        int at = address.IndexOf('@', StringComparison.Ordinal);
        int slash = address.IndexOf('/', StringComparison.Ordinal);
        return at >= 0 && (slash < 0 || at < slash) ? address[(at + 1)..] : address;
    }

    [GeneratedRegex("(?<![0-9A-Za-z])[0-9A-Fa-f]{40}(?![0-9A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex CommitId();

    [GeneratedRegex(@"^\d+\.\d+\.\d+(?:-[0-9A-Za-z][0-9A-Za-z.-]*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex SetVersion();
}
