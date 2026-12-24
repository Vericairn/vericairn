// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Vericairn.Runtime.Providers;

namespace Vericairn.Providers.GitHub;

public sealed partial class GitHubPullRequestProvider
{
    // One request lists 100 commits. The bound of 10,000 commits is about four times the first-party estate's first range of 2,520.
    private const int CommitListPageSize = 100;
    private const int CommitListPages = 100;
    private const string CommitListFilter =
        "map(try [.sha, .commit.tree.sha, (.parents | if type == \"array\" then map(.sha) else null end)] catch null)";

    /// <summary>
    /// Reads the range from the host's list of the branch's own commits, newest first, when the comparison was not answered. The list
    /// carries the same facts. It ends when everything after the baseline is placed, at the end of the history, or at the bound.
    /// </summary>
    private (TargetComparison Comparison, TargetWalk Walk, bool Stopped) ReadCommitList(string destination, string baseline, string tip,
        string endpoint, PinnedHistoryCommit? branchCommit, TargetComparison unanswered, TargetWalk placed, CancellationToken cancellationToken)
    {
        var listed = new Dictionary<string, PinnedHistoryCommit>(StringComparer.Ordinal);
        bool unrelated = unanswered.BaselineAbsent;
        bool absent = unrelated;
        bool stopped = false;
        int pages = 0;
        TargetComparison range = unanswered;
        if (ReadPages(tip) && !unrelated && !listed.ContainsKey(baseline))
        {
            // The whole branch was listed without the baseline. The baseline's own list shows where the two lines part.
            absent = true;
            ReadPages(baseline);
        }
        if (listed.Count == 0) return (unanswered with { BaselineAbsent = absent }, placed, stopped);

        range = NewlyListed(listed, baseline, tip, unrelated) with { Count = unanswered.Count, BaselineAbsent = absent };
        TargetWalk walk = WalkTargetHistory(range, baseline, tip, endpoint);
        // Both ways keep only what they can prove. Prefer the one that placed more when neither finished.
        bool finished = range.Complete && walk.ReachedEveryCommit;
        return finished || walk.NewestFirst.Count + walk.Additions.Count >= placed.NewestFirst.Count + placed.Additions.Count
            ? (range, walk, stopped) : (unanswered with { BaselineAbsent = absent }, placed, stopped);

        // Whether the list came to the end of the history of the commit that it starts from.
        bool ReadPages(string from)
        {
            for (int page = 1; pages < CommitListPages; page++)
            {
                pages++;
                List<PinnedHistoryCommit> rows;
                try { rows = ReadCommitPage(destination, from, page, cancellationToken); }
                catch (OperationCanceledException)
                {
                    stopped = true;
                    return false;
                }
                catch (Exception exception) when (IncompleteCheckedPushRead(exception)) { return false; }

                if (branchCommit is not null && rows.Find(row => row.Sha == tip) is { } row && !SameCommit(branchCommit, row)) return false;
                foreach (PinnedHistoryCommit commit in rows) listed.TryAdd(commit.Sha, commit);
                if (rows.Count < CommitListPageSize) return true;
                if (NewlyListed(listed, baseline, tip, unrelated).Complete) return false;
            }
            return false;
        }
    }

    private List<PinnedHistoryCommit> ReadCommitPage(string destination, string from, int page, CancellationToken cancellationToken)
    {
        using JsonDocument document = ReadTargetHistoryJson(cancellationToken, "api",
            string.Create(CultureInfo.InvariantCulture, $"repos/{destination}/commits?sha={from}&per_page={CommitListPageSize}&page={page}"),
            "--jq", CommitListFilter);
        var rows = new List<PinnedHistoryCommit>(CommitListPageSize);
        foreach (JsonElement row in document.RootElement.EnumerateArray())
            rows.Add(ParseComparisonCommit(row, row.ValueKind == JsonValueKind.Array && row.GetArrayLength() != 0 ? ExactComparisonId(row[0]) : null)
                ?? throw new ProviderRefusedException("The host listed an unreadable commit."));
        return rows;
    }

    // The list says nothing about the baseline. The branch's own line is kept down to the first commit that the baseline holds. A commit
    // beside it counts as new only when it is certain that the baseline does not hold it: the baseline's ancestry, as far as it is
    // listed, does not meet the commit, and each end of that ancestry lies in the commit's own past.
    private static TargetComparison NewlyListed(Dictionary<string, PinnedHistoryCommit> listed, string baseline, string tip, bool unrelated)
    {
        var held = new HashSet<string>(StringComparer.Ordinal);
        var ends = new List<string>();
        var pending = new Stack<string>();
        if (!unrelated) pending.Push(baseline);
        while (pending.TryPop(out string? sha))
        {
            if (!held.Add(sha)) continue;
            if (!listed.TryGetValue(sha, out PinnedHistoryCommit? commit)) ends.Add(sha);
            else foreach (string parent in commit.Parents) pending.Push(parent);
        }

        var fresh = listed.Keys.Where(sha => !held.Contains(sha)).ToHashSet(StringComparer.Ordinal);
        if (ends.Count > 0)
        {
            ILookup<string, string> children = listed.Values.SelectMany(commit => commit.Parents.Select(parent => (parent, commit.Sha)))
                .ToLookup(link => link.parent, link => link.Sha, StringComparer.Ordinal);
            foreach (string end in ends)
            {
                var later = new HashSet<string>(StringComparer.Ordinal);
                pending.Push(end);
                while (pending.TryPop(out string? sha))
                    foreach (string child in children[sha])
                        if (later.Add(child)) pending.Push(child);
                fresh.IntersectWith(later);
            }
        }

        Dictionary<string, PinnedHistoryCommit> commits = fresh.ToDictionary(sha => sha, sha => listed[sha], StringComparer.Ordinal);
        bool complete = (fresh.Contains(tip) || held.Contains(tip))
            && commits.Values.All(commit => commit.Parents.All(parent => fresh.Contains(parent) || held.Contains(parent)));
        var line = new HashSet<string>(StringComparer.Ordinal);
        for (string? cursor = tip; cursor is not null && !held.Contains(cursor) && listed.TryGetValue(cursor, out PinnedHistoryCommit? commit)
            && line.Add(cursor); cursor = commit.FirstParent) commits.TryAdd(cursor, commit);
        return new(commits, null, null, complete, false) { Prior = held };
    }
}
