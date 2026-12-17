// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.RegularExpressions;
using Vericairn.Protocol;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Release;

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

    /// <summary>One id in one file of a set.</summary>
    /// <param name="File">The file's path within the set, with '/' separators.</param>
    /// <param name="Line">The line the id is on, from 1.</param>
    /// <param name="Commit">The id in lowercase.</param>
    /// <param name="Link">When the id is inside a link, the link's text from after its scheme's "://" up to the id, such as
    /// <c>github.com/owner/name/tree/</c>, read back over the characters a URL holds; otherwise null.</param>
    internal sealed record Occurrence(string File, int Line, string Commit, string? Link);

    /// <summary>Whether a directory name is a set's version, such as 0.9.6 or 1.0.0-rc.1, as the sets beside each other are named.</summary>
    internal static bool IsSetVersion(string version) => SetVersion().IsMatch(version);

    /// <summary>Every id in the given files, in the files' order and then by position; a file that is not UTF-8 is read with replacements.</summary>
    internal static IReadOnlyList<Occurrence> Find(IEnumerable<(string Path, byte[] Bytes)> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var found = new List<Occurrence>();
        foreach ((string path, byte[] bytes) in files) found.AddRange(Find(path, Encoding.UTF8.GetString(bytes)));
        return found;
    }

    /// <summary>Every id in one file's text: forty hexadecimal digits in any letter case with no letter or digit on either side.</summary>
    internal static IReadOnlyList<Occurrence> Find(string file, string text)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(text);
        var found = new List<Occurrence>();
        int line = 1, counted = 0;
        foreach (Match match in CommitId().Matches(text))
        {
            for (int i = counted; i < match.Index; i++)
                if (text[i] == '\n') line++;
            counted = match.Index;
            int start = match.Index, limit = Math.Max(0, match.Index - LinkReach);
            while (start > limit && UrlCharacter(text[start - 1])) start--;
            ReadOnlySpan<char> before = AfterClosedMarkdownLinks(text.AsSpan(start, match.Index - start));
            int scheme = before.LastIndexOf("://", StringComparison.Ordinal);
            found.Add(new Occurrence(file, line, match.Value.ToLowerInvariant(), scheme < 0 ? null : before[(scheme + 3)..].ToString()));
        }

        return found;
    }

    // A closing Markdown destination delimiter ends its URL even when ordinary text follows with no space.
    // Balanced parentheses inside a destination remain part of the URL.
    private static ReadOnlySpan<char> AfterClosedMarkdownLinks(ReadOnlySpan<char> before)
    {
        int depth = 0, start = 0;
        for (int i = 1; i < before.Length; i++)
        {
            if (before[i] == '(' && (depth > 0 || before[i - 1] == ']'))
                depth++;
            else if (before[i] == ')' && depth > 0 && --depth == 0)
                start = i + 1;
        }

        return before[start..];
    }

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
    /// dot segment or a percent-encoded character.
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
        string[] segments = address[(slash + 1)..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (host == "raw.githubusercontent.com") host = "github.com";
        if (host.Length == 0 || (!ForgeHosts.Contains(host) && host != originHost)) return null;
        // A dot segment or a percent-encoded character can make a path resolve elsewhere than it reads; such a link names no
        // repository, and its id is judged.
        if (segments.Any(s => s is "." or ".." || s.Contains('%', StringComparison.Ordinal))) return null;
        int dash = Array.IndexOf(segments, "-");
        string[] repository = dash >= 2 ? segments[..dash] : segments.Length >= 2 ? segments[..2] : [];
        if (repository.Length == 0) return null;
        if (repository[^1].EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repository[^1] = repository[^1][..^4];
        return repository[^1].Length == 0 ? null : (host + "/" + string.Join('/', repository)).ToLowerInvariant();
    }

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
            .Where(c => !publications.Commits.TryGetValue(c, out CommitPublication held) || held is CommitPublication.Absent or CommitPublication.Unknown)];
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
    internal static List<FindingDto> Judge(IReadOnlyList<Occurrence> occurrences, CommitPublications publications, string code, string repository, string prefix,
        string unknownSeverity, IReadOnlyList<CommitPublications>? others = null, string severity = "error", string? suffix = null,
        string othersName = "the other repositories named with --also", string hint = "another repository's commit passes when a link names that repository, or when its clone is named with --also")
    {
        ArgumentNullException.ThrowIfNull(occurrences);
        ArgumentNullException.ThrowIfNull(publications);
        CommitPublications[] speaking = [.. (others ?? []).Where(o => Speaks(o, publications))];
        string tail = suffix is null ? string.Empty : " " + suffix;
        string elsewhere = speaking.Length == 0 ? string.Empty : " or of " + othersName;
        var findings = new List<FindingDto>();
        foreach (IGrouping<(string File, string Commit), Occurrence> named in occurrences.Where(o => Judged(o, publications.Origin))
            .GroupBy(o => (o.File, o.Commit)).OrderBy(g => g.Key.File, StringComparer.Ordinal).ThenBy(g => g.Min(o => o.Line)))
        {
            (string lines, string verb) = Lines([.. named.Select(o => o.Line).Distinct().Order()]);
            string location = prefix + named.Key.File, id = named.Key.Commit;
            CommitPublication own = publications.Commits.TryGetValue(id, out CommitPublication held) ? held : CommitPublication.Unknown;
            if (own == CommitPublication.Published) continue;
            if (own == CommitPublication.Unpublished)
            {
                findings.Add(new(severity, code, location, $"{lines} {verb} commit {id}, which no remote-tracking branch or tag of {repository} reaches, such as a local commit or one a rebase left behind. A documentation set names only commits of the pushed history: build from a pushed commit, or name one.{tail}"));
                continue;
            }

            CommitPublication[] theirs = [.. speaking.Select(o => o.Commits.TryGetValue(id, out CommitPublication their) ? their : CommitPublication.Unknown)];
            if (theirs.Contains(CommitPublication.Published)) continue;
            if (theirs.Contains(CommitPublication.Unpublished))
                findings.Add(new(severity, code, location, $"{lines} {verb} commit {id}, a commit that one of {othersName} holds and no remote-tracking branch or tag of it reaches, such as a local commit or one a rebase left behind. Name a commit of its pushed history instead.{tail}"));
            else if (own == CommitPublication.Unknown)
                findings.Add(new(unknownSeverity, code, location, $"{lines} {verb} a forty-digit id that {repository}, a shallow clone, lacks, so whether a branch or tag reaches it cannot be judged here; fetch the full history and check again.{tail}"));
            else
                findings.Add(new(severity, code, location, $"{lines} {verb} a forty-digit id that is no commit of {repository}{elsewhere}, so no branch or tag reaches it; the id is not repeated here, since it may not be a commit at all. Name a commit of the pushed history instead, or remove the id; {hint}.{tail}"));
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

    // The characters a URL holds, unreserved, reserved and percent-encoded; whitespace, quotes, angle brackets and backticks end one.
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
