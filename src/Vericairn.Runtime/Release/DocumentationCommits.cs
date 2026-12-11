// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.RegularExpressions;
using Vericairn.Protocol;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Release;

/// <summary>
/// From 0.9.6 (FIX-208): the forty-digit commit ids a release's documentation set names in any of its files, hand-kept ones such as
/// README.md included, judged against the published history of the repository that holds the set. A remote-tracking branch or a tag
/// must reach each, so that a set never depends on a commit only one machine holds, as 0.9.5's set did when it retained a build commit
/// a rebase had left behind. An id inside a link to another repository names that repository's commit and is left to it. A finding
/// names a commit only when the repository holds it as one; any other id is located by its file and line and never repeated, since it
/// may be a secret rather than a commit.
/// </summary>
internal static partial class DocumentationCommits
{
    // A link's text before the id is read back at most this far, to its whitespace; an id further into an unbroken run is not in a link.
    private const int LinkReach = 2048;

    /// <summary>One id in one file of a set.</summary>
    /// <param name="File">The file's path within the set, with '/' separators.</param>
    /// <param name="Line">The line the id is on, from 1.</param>
    /// <param name="Commit">The id.</param>
    /// <param name="Link">When the id is inside a link, the link's text from after its scheme's "://" up to the id, such as
    /// <c>github.com/owner/name/tree/</c>; otherwise null.</param>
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

    /// <summary>Every id in one file's text: forty lower-case hexadecimal digits with no letter or digit on either side.</summary>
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
            while (start > limit && !char.IsWhiteSpace(text[start - 1])) start--;
            string before = text[start..match.Index];
            int scheme = before.LastIndexOf("://", StringComparison.Ordinal);
            found.Add(new Occurrence(file, line, match.Value, scheme < 0 ? null : before[(scheme + 3)..]));
        }

        return found;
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
        string host = address[..slash];
        int port = host.IndexOf(':', StringComparison.Ordinal);
        if (port >= 0) host = host[..port];
        return host.Length == 0 ? null : (host + address[slash..]).ToLowerInvariant();
    }

    /// <summary>
    /// Whether an occurrence is judged against the repository: every id but one inside a link that names a repository other than the
    /// one the origin names. With no origin to compare, every id is judged.
    /// </summary>
    internal static bool Judged(Occurrence occurrence, string? origin)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        if (occurrence.Link is null || Repository(origin) is not string repository) return true;
        string link = WithoutUser(occurrence.Link);
        return link.StartsWith(repository + "/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The findings for the ids a set names: none for an id a remote-tracking branch or tag reaches, an error for one the repository
    /// holds and none reaches, naming it, an error for one that is no commit of a complete history, without repeating it, and a finding
    /// of <paramref name="unknownSeverity"/> for one a shallow clone lacks. Each names the file, as <paramref name="prefix"/> and the
    /// file's path, and its lines.
    /// </summary>
    internal static List<FindingDto> Judge(IReadOnlyList<Occurrence> occurrences, CommitPublications publications, string code, string repository, string prefix, string unknownSeverity)
    {
        ArgumentNullException.ThrowIfNull(occurrences);
        ArgumentNullException.ThrowIfNull(publications);
        var findings = new List<FindingDto>();
        foreach (IGrouping<(string File, string Commit), Occurrence> named in occurrences.Where(o => Judged(o, publications.Origin))
            .GroupBy(o => (o.File, o.Commit)).OrderBy(g => g.Key.File, StringComparer.Ordinal).ThenBy(g => g.Min(o => o.Line)))
        {
            (string lines, string verb) = Lines([.. named.Select(o => o.Line).Distinct().Order()]);
            string location = prefix + named.Key.File;
            CommitPublication publication = publications.Commits.TryGetValue(named.Key.Commit, out CommitPublication held) ? held : CommitPublication.Unknown;
            switch (publication)
            {
                case CommitPublication.Published:
                    break;
                case CommitPublication.Unpublished:
                    findings.Add(new("error", code, location, $"{lines} {verb} commit {named.Key.Commit}, which no remote-tracking branch or tag of {repository} reaches, such as a local commit or one a rebase left behind. A documentation set names only commits of the pushed history: build from a pushed commit, or name one."));
                    break;
                case CommitPublication.Absent:
                    findings.Add(new("error", code, location, $"{lines} {verb} a forty-digit id that is no commit of {repository}, so no branch or tag reaches it; the id is not repeated here, since it may not be a commit at all. Name a commit of the pushed history instead, or remove the id."));
                    break;
                default:
                    findings.Add(new(unknownSeverity, code, location, $"{lines} {verb} a forty-digit id that {repository}, a shallow clone, lacks, so whether a branch or tag reaches it cannot be judged here; fetch the full history and check again."));
                    break;
            }
        }

        return findings;
    }

    private static (string Text, string Verb) Lines(IReadOnlyList<int> lines) => lines.Count switch
    {
        1 => ("Line " + lines[0], "names"),
        2 => ($"Lines {lines[0]} and {lines[1]}", "name"),
        _ => ("Lines " + string.Join(", ", lines.Take(lines.Count - 1)) + " and " + lines[^1], "name"),
    };

    private static string WithoutUser(string address)
    {
        int at = address.IndexOf('@', StringComparison.Ordinal);
        int slash = address.IndexOf('/', StringComparison.Ordinal);
        return at >= 0 && (slash < 0 || at < slash) ? address[(at + 1)..] : address;
    }

    [GeneratedRegex("(?<![0-9A-Za-z])[0-9a-f]{40}(?![0-9A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex CommitId();

    [GeneratedRegex(@"^\d+\.\d+\.\d+(?:-[0-9A-Za-z][0-9A-Za-z.-]*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex SetVersion();
}
