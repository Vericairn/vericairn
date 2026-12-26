// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Packs.Software;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// A branch and all commits that were ever on it. The branch moves, and a commit stays what it is. A read of it gives what a host gives that
/// shows everything, or that hides one thing.
/// </summary>
internal sealed class TargetBranch
{
    internal const string Missing = "The selected landing was not found between the live target head and the audit baseline.";
    internal const string Absent = "The audit baseline is absent from the target's first-parent history.";

    /// <summary>A commit with its parents, the first one first.</summary>
    internal sealed record Commit(string Id, string[] Parents, bool ChangesWorkflow = false);

    /// <summary>
    /// What the host cannot read now: the link of a landing to its parent, its side commits, its workflow, the whole list that has the landing,
    /// or the end of the branch.
    /// </summary>
    internal sealed record Fault(string Kind, string Landing, string Reason);

    private readonly Dictionary<string, Commit> commits = new(StringComparer.Ordinal);

    internal string Tip { get; set; } = "";

    internal string Add(string id, params string[] parents) => Add(new Commit(id, parents));

    internal string Add(Commit commit)
    {
        commits.Add(commit.Id, commit);
        return commit.Id;
    }

    internal Commit this[string id] => commits[id];
    internal string? Parent(string id) => commits[id].Parents.FirstOrDefault();

    /// <summary>The commit and each one that its first parents lead to, newest first.</summary>
    internal IEnumerable<string> Line(string from)
    {
        for (string? commit = from; commit is not null; commit = Parent(commit)) yield return commit;
    }

    /// <summary>The commit and each one that its parents lead to.</summary>
    internal HashSet<string> Reach(string from)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>([from]);
        while (pending.TryPop(out string? commit))
            if (reached.Add(commit))
                foreach (string parent in commits[commit].Parents) pending.Push(parent);
        return reached;
    }

    internal TargetHistoryObservation Read(string baseline, string? through, Fault? fault = null)
    {
        if (fault?.Kind == "end") return Unread(fault.Reason);
        string end = through ?? Tip;
        HashSet<string> known = Reach(baseline);
        var landings = new List<string>();
        int last = -1;
        string? cursor = Tip;
        for (; cursor is not null; cursor = Parent(cursor))
        {
            if (cursor == end) last = landings.Count;
            if (known.Contains(cursor)) break;
            landings.Add(cursor);
        }
        if (last < 0) return Unread(Missing);

        // A side commit belongs to the oldest landing that reaches it.
        var placed = new HashSet<string>(landings, StringComparer.Ordinal);
        var sides = new List<TargetHistoryAddition>();
        for (int index = landings.Count - 1; index >= last; index--)
        {
            var pending = new Stack<string>(commits[landings[index]].Parents.Skip(1));
            while (pending.TryPop(out string? side))
            {
                if (known.Contains(side) || !placed.Add(side)) continue;
                sides.Add(new(side, landings[index], commits[side].Parents));
                foreach (string parent in commits[side].Parents) pending.Push(parent);
            }
        }
        landings.RemoveRange(0, last);

        bool rewritten = cursor != baseline;
        if (fault is not null && (!landings.Contains(fault.Landing) || fault.Kind == "workflow" && rewritten)) fault = null;
        bool cut = fault?.Kind == "link";
        if (cut) landings.RemoveRange(landings.IndexOf(fault!.Landing) + 1, landings.Count - landings.IndexOf(fault.Landing) - 1);
        if (fault?.Kind == "list") return new(end, [], Complete: false, Reason: fault.Reason) { CommitHistoryRead = false };
        landings.Reverse();
        return new(end, [.. landings.Select(landing => new TargetHistoryCommit(landing, commits[landing].ChangesWorkflow && landing != fault?.Landing,
                cut && landing == fault!.Landing ? null : Parent(landing)))],
            Complete: fault is null && !rewritten, Reason: fault?.Reason ?? (rewritten ? Absent : null), BaselineMissing: rewritten && !cut)
        {
            CommitHistoryRead = fault is null or { Kind: "workflow" },
            AdditionalCommits = [.. sides.Where(side => landings.Contains(side.Landing) && (fault?.Kind is null or "workflow" || side.Landing != fault.Landing))],
        };

        static TargetHistoryObservation Unread(string reason) => new(null, [], Complete: false, Reason: reason) { CommitHistoryRead = false };
    }
}
