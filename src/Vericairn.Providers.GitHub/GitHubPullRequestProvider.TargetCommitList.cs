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
    /// <remarks>
    /// The baseline's own list shows where a rewritten branch left it. Its pages are read after every four of the branch's until the branch
    /// comes to the baseline, so a long branch need not be listed to its first commit. A page with few rows, or with none, is no end: a
    /// history was read whole when every parent of its commits is listed. Only then can the baseline be called absent from it.
    /// </remarks>
    private (TargetComparison Comparison, TargetWalk Walk, bool Stopped) ReadCommitList(string destination, string baseline, string tip,
        string endpoint, PinnedHistoryCommit? branchCommit, TargetComparison unanswered, TargetWalk placed, CancellationToken cancellationToken)
    {
        var listed = new Dictionary<string, PinnedHistoryCommit>(StringComparer.Ordinal);
        bool unrelated = unanswered.BaselineAbsent;
        HashSet<string> prior = unrelated ? new(StringComparer.Ordinal) : new(StringComparer.Ordinal) { baseline };
        // Without a common commit everything on the branch is new, also its tip, which the branch's own answer already gave.
        if (unrelated && branchCommit is not null) listed.Add(tip, branchCommit);
        bool reached = false, branchWhole = false, baselineEnded = unrelated, stopped = false;
        int branchPages = 0, baselinePages = 0;
        TargetComparison range = NewlyListed(listed, prior, tip);
        while (!range.Complete && branchPages + baselinePages < CommitListPages)
        {
            bool ofBaseline = !baselineEnded && (branchWhole || !reached && baselinePages < branchPages / 4);
            if (branchWhole && !ofBaseline) break;
            List<PinnedHistoryCommit> rows;
            try
            {
                rows = ReadCommitPage(destination, ofBaseline ? baseline : tip, ofBaseline ? ++baselinePages : ++branchPages, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                stopped = true;
                break;
            }
            catch (Exception exception) when (IncompleteCheckedPushRead(exception))
            {
                if (!ofBaseline) break;
                baselineEnded = true;
                continue;
            }

            if (branchCommit is not null && rows.Find(row => row.Sha == tip) is { } row && !SameCommit(branchCommit, row)) break;
            foreach (PinnedHistoryCommit commit in rows) listed.TryAdd(commit.Sha, commit);
            if (ofBaseline)
            {
                prior.UnionWith(rows.Select(commit => commit.Sha));
                baselineEnded = rows.Count == 0 || WholeHistory(listed, baseline) is not null;
            }
            else
            {
                branchWhole = WholeHistory(listed, tip) is not null;
                if (rows.Count == 0 && !branchWhole) break;
                reached |= rows.Exists(commit => commit.Sha == baseline || commit.Parents.Contains(baseline, StringComparer.Ordinal));
                if (reached && unrelated)
                {
                    // The branch holds the baseline, whatever the host said about a common commit.
                    unrelated = false;
                    prior.Add(baseline);
                }
            }
            range = NewlyListed(listed, prior, tip);
        }

        bool absent = unrelated || WholeHistory(listed, tip) is { } history && !history.Contains(baseline);
        if (listed.Count == 0) return (unanswered with { BaselineAbsent = absent }, placed, stopped);

        range = range with { Count = unanswered.Count, BaselineAbsent = absent };
        TargetWalk walk = WalkTargetHistory(range, baseline, tip, endpoint);
        // Both ways keep only what they can prove. Prefer the one that placed more when neither finished.
        bool finished = range.Complete && walk.ReachedEveryCommit;
        return finished || walk.NewestFirst.Count + walk.Additions.Count >= placed.NewestFirst.Count + placed.Additions.Count
            ? (range, walk, stopped) : (unanswered with { BaselineAbsent = absent }, placed, stopped);
    }

    // The commit and all its ancestors, or null when one of them is not listed.
    private static HashSet<string>? WholeHistory(Dictionary<string, PinnedHistoryCommit> listed, string from)
    {
        var history = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>([from]);
        while (pending.TryPop(out string? sha))
        {
            if (!history.Add(sha)) continue;
            if (!listed.TryGetValue(sha, out PinnedHistoryCommit? commit)) return null;
            foreach (string parent in commit.Parents) pending.Push(parent);
        }
        return history;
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

    // The branch's list says nothing about what the baseline holds. The branch's own line is kept down to the first commit that the
    // baseline holds. A commit beside it counts as new only when it is certain that the baseline does not hold it: the baseline's
    // ancestry, as far as it is listed, does not meet the commit, and each end of that ancestry lies in the commit's own past.
    private static TargetComparison NewlyListed(Dictionary<string, PinnedHistoryCommit> listed, HashSet<string> prior, string tip)
    {
        var held = new HashSet<string>(StringComparer.Ordinal);
        var ends = new List<string>();
        var pending = new Stack<string>(prior);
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
