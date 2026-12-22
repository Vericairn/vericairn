// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vericairn.Cli;
using Vericairn.Protocol;
using Vericairn.Packs.Software;
using Vericairn.Runtime.Providers;

namespace Vericairn.DocsTool;

/// <summary>
/// From 0.9.7 (FIX-208): a set's build commit is one of the repository's pushed history. 0.9.5's set retained a build commit that a
/// rebase had left on one machine: the comparison passed there, where the commit was a local object, and failed in the release
/// workflow, whose clone holds only what a branch or tag reaches. Preparation and version-matched comparison require a build
/// commit that a remote-tracking branch or tag of the build's repository reaches. An earlier frozen set receives a warning about an
/// unreachable pin. The set's overview, which a person writes, never names another build than its manifest does.
/// </summary>
internal static partial class ReferenceSet
{
    private static readonly AsyncLocal<Func<string, CommitPublication?>?> PublicationOverride = new();

    /// <summary>
    /// How tests answer, in this asynchronous flow, whether a remote-tracking branch or tag reaches a commit, in place of the build
    /// repository's history; an answer of null asks the history. Null in use.
    /// </summary>
    internal static Func<string, CommitPublication?>? PublicationForTests
    {
        get => PublicationOverride.Value;
        set => PublicationOverride.Value = value;
    }

    /// <summary>
    /// Whether a remote-tracking branch or tag of the build's repository reaches each commit, with its origin URL, read with plain git
    /// and without fetching, as the tooling reads its own repository for every other comparison, so that a linked worktree reads as its
    /// clone does; a test's answer takes the place of the history for the commits it answers. Null when the history cannot be read.
    /// </summary>
    internal static CommitPublications? BuildPublications(IReadOnlyCollection<string> commits)
    {
        try
        {
            string?[] normalized = [.. commits.Select(DocumentationCommits.NormalizeId)];
            if (normalized.Any(c => c is null)) return null;
            var publications = new Dictionary<string, CommitPublication>(StringComparer.Ordinal);
            bool? shallow = null;
            foreach (string commit in normalized.OfType<string>().Distinct(StringComparer.Ordinal))
            {
                if (PublicationOverride.Value?.Invoke(commit) is CommitPublication answered)
                {
                    publications[commit] = answered;
                    continue;
                }

                if (!GitSucceeds("cat-file", "-e", commit + "^{commit}"))
                {
                    shallow ??= Encoding.UTF8.GetString(GitRead("rev-parse", "--is-shallow-repository")).Trim() == "true";
                    publications[commit] = shallow.Value ? CommitPublication.Unknown : CommitPublication.Absent;
                    continue;
                }

                publications[commit] = GitRead("for-each-ref", "--count=1", "--format=%(refname)", "--contains", commit, "refs/remotes", "refs/tags").Length > 0
                    ? CommitPublication.Published : CommitPublication.Unpublished;
            }

            string? origin = GitSucceeds("config", "--get", "remote.origin.url") ? Encoding.UTF8.GetString(GitRead("config", "--get", "remote.origin.url")).Trim() : null;
            return new CommitPublications(string.IsNullOrEmpty(origin) ? null : origin, publications);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>
    /// Null when a remote-tracking branch or tag of the build's repository reaches the build commit; otherwise why the set cannot rest
    /// on it, naming the commit and the remedy. Read without fetching.
    /// </summary>
    internal static string? UnpublishedBuild(string commit)
    {
        if (DocumentationCommits.NormalizeId(commit) is not string id) return "The manifest does not name a full build commit.";
        commit = id;
        CommitPublication? publication = BuildPublications([commit]) is { } read ? DocumentationCommits.Publication(read, commit) : null;

        const string Remedy = "Build from a pushed commit: push the commit, or check out one a pushed branch or tag holds, fetch, build the tooling there and run the command again.";
        return publication switch
        {
            CommitPublication.Published => null,
            CommitPublication.Unpublished => $"The build commit {commit} is in this repository, but no remote-tracking branch or tag reaches it, as with a local commit or one a rebase left behind; a set that retains it fails where only the pushed history exists, as in the release workflow. {Remedy}",
            CommitPublication.Absent => $"The build commit {commit} is not in this repository's history, so no remote-tracking branch or tag reaches it. {Remedy}",
            CommitPublication.Unknown => $"The build commit {commit} is not in this shallow clone, so whether a remote-tracking branch or tag reaches it cannot be established; fetch the repository's full history. {Remedy}",
            _ => $"Whether a remote-tracking branch or tag reaches the build commit {commit} could not be read from this repository. {Remedy}",
        };
    }

    private static List<FindingDto> SetCommitFindings(string directory, IReadOnlyList<string>? also, bool earlierFrozen, bool publishedBuild,
        Func<string, byte[], DocumentationCommits.Occurrence, bool>? verifiedWorkflowAction = null)
    {
        // A published version-matched pin identifies the build repository as the primary history for a copy outside a checkout.
        Func<IReadOnlyCollection<string>, CommitPublications?>? history =
            (publishedBuild && !Docs.InRepository(directory)) || InBuildRepository(directory) ? BuildPublications : null;
        return Docs.Commits(directory, history, also, report: earlierFrozen, requireRepository: !earlierFrozen,
            verifiedReference: verifiedWorkflowAction);
    }

    private static List<FindingDto> VerifyReleaseWorkflowEvidence(string directory, JsonElement manifest,
        out Func<string, byte[], DocumentationCommits.Occurrence, bool>? verifiedWorkflowAction)
    {
        verifiedWorkflowAction = null;
        if (manifest.ValueKind != JsonValueKind.Object || Str(manifest, "version") != ReleaseVersion
            || !manifest.TryGetProperty("companions", out JsonElement companions) || companions.ValueKind != JsonValueKind.Object
            || Str(companions, "scope") != "release")
            return [];
        return CompareCompanions(directory, manifest, artifacts: null, out verifiedWorkflowAction);
    }

    /// <summary>
    /// The lines of a set's overview that name a forty-digit id, in a sentence about the build, other than the build commit the manifest
    /// records: the overview's build sentence contradicts the manifest. Empty when every such sentence names the build commit.
    /// </summary>
    internal static List<int> ContradictedBuild(string overview, string build)
    {
        string? normalized = DocumentationCommits.NormalizeId(build);
        var lines = new SortedSet<int>();
        int offset = 0;
        foreach (string sentence in SentenceEnd().Split(overview))
        {
            int at = overview.IndexOf(sentence, offset, StringComparison.Ordinal);
            if (at < 0) at = offset;
            offset = at + sentence.Length;
            if (!BuildWord().IsMatch(sentence)) continue;
            foreach (DocumentationCommits.Occurrence id in DocumentationCommits.Find("README.md", sentence))
                if (id.Commit != normalized)
                    lines.Add(1 + overview.AsSpan(0, at + (int)id.Offset).Count('\n'));
        }

        return [.. lines];
    }

    // Refuses an overview whose build sentence names another build than the one its references were, or will be, generated from;
    // the overview is a person's text and is never rewritten.
    private static void RefuseContradictedBuild(string overview, string where, string build, string action)
    {
        List<int> lines = ContradictedBuild(overview, build);
        if (lines.Count == 0) return;
        string at = lines.Count == 1 ? "line " + lines[0] : "lines " + string.Join(", ", lines);
        throw new InvalidOperationException($"{where} names, at {at}, a build other than {build}, the build commit of the set's references, so it contradicts the manifest. The overview is never rewritten: revise its build sentence to name {build}, then {action} again.");
    }

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"\bbuild\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BuildWord();

}
