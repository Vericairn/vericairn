// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Packs.Software;

namespace Vericairn.Providers.GitHub;

public sealed partial class GitHubPullRequestProvider
{
    /// <inheritdoc />
    public string? ObserveVisibility(string destination)
    {
        Destination(destination);
        try
        {
            using JsonDocument document = Read("api", $"repos/{destination}");
            JsonElement repository = document.RootElement;
            string visibility = Text(repository, "visibility");
            return string.Equals(Text(repository, "full_name"), destination, StringComparison.OrdinalIgnoreCase)
                && visibility is "public" or "private" or "internal" ? visibility : null;
        }
        catch (Exception exception) when (IncompleteCheckedPushRead(exception))
        {
            return null;
        }
    }

    /// <inheritdoc />
    public TargetHistoryObservation ObserveTargetHistory(string destination, string branch, string baseline, string? through = null,
        CancellationToken cancellationToken = default)
    {
        Destination(destination);
        Commit(baseline);
        if (through is not null) Commit(through);
        string? head = null;
        string? reason = null;
        bool baselineMissing = false;
        List<PinnedHistoryCommit> newestFirst = [];
        try
        {
            using JsonDocument document = ReadBranch(destination, branch, cancellationToken);
            string tip = Text(document.RootElement.GetProperty("commit"), "sha");
            Commit(tip);
            string endpoint = through ?? tip;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? cursor = tip;
            while (cursor is not null && seen.Add(cursor))
            {
                if (cursor == endpoint) head = endpoint;
                if (cursor == baseline) break;

                PinnedHistoryCommit commit = ReadHistoryCommit(destination, cursor, cancellationToken);
                if (head is not null) newestFirst.Add(commit);
                cursor = commit.FirstParent;
            }

            if (head is null)
                reason = "The selected landing was not found between the live target head and the audit baseline.";
            else if (cursor is null)
            {
                baselineMissing = true;
                reason = "The audit baseline is absent from the target's first-parent history.";
                bool reachedCommonParent;
                try { reachedCommonParent = TrimToCommonFirstParent(destination, baseline, newestFirst, cancellationToken); }
                catch (Exception exception) when (IncompleteCheckedPushRead(exception) || exception is OperationCanceledException)
                {
                    reachedCommonParent = false;
                }
                if (!reachedCommonParent) reason += " A common first parent with the baseline could not be established.";
            }
            else if (cursor != baseline)
            {
                reason = "The host reported a cycle in the target's first-parent history.";
                newestFirst.Clear();
            }
        }
        catch (OperationCanceledException)
        {
            reason ??= "The target history read was canceled.";
        }
        catch (Exception exception) when (IncompleteCheckedPushRead(exception))
        {
            reason ??= head is null ? "The exact target history endpoint could not be read."
                : "The target's pinned first-parent history could not be read completely.";
        }

        List<TargetHistoryCommit> commits = CompareTargetWorkflows(destination, newestFirst, cancellationToken, out bool workflowsComplete);
        if (!workflowsComplete) reason ??= "The queue workflow could not be read at every pinned target commit.";
        return new(head, commits, Complete: reason is null, Reason: reason, BaselineMissing: baselineMissing);
    }

    private sealed record PinnedHistoryCommit(string Sha, string Tree, string? FirstParent);

    private PinnedHistoryCommit ReadHistoryCommit(string destination, string sha, CancellationToken cancellationToken)
    {
        using JsonDocument document = ReadPinnedCommit(destination, sha, cancellationToken);
        JsonElement commit = document.RootElement;
        JsonElement parents = commit.GetProperty("parents");
        string? firstParent = parents.GetArrayLength() > 0 ? Text(parents[0], "sha") : null;
        if (firstParent is not null) Commit(firstParent);
        return new(sha, PinnedTree(commit), firstParent);
    }

    private bool TrimToCommonFirstParent(string destination, string baseline, List<PinnedHistoryCommit> newestFirst,
        CancellationToken cancellationToken)
    {
        var newPath = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int index = 0; index < newestFirst.Count; index++) newPath.Add(newestFirst[index].Sha, index);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (string? cursor = baseline; cursor is not null && seen.Add(cursor);)
        {
            if (newPath.TryGetValue(cursor, out int shared))
            {
                newestFirst.RemoveRange(shared, newestFirst.Count - shared);
                return true;
            }
            cursor = ReadHistoryCommit(destination, cursor, cancellationToken).FirstParent;
        }
        return false;
    }

    private List<TargetHistoryCommit> CompareTargetWorkflows(string destination, List<PinnedHistoryCommit> newestFirst,
        CancellationToken cancellationToken, out bool complete)
    {
        var entries = new Dictionary<(string Tree, string Path), TreeEntry?>();
        var commits = new List<TargetHistoryCommit>(newestFirst.Count);
        complete = true;
        for (int index = newestFirst.Count - 1; index >= 0; index--)
        {
            PinnedHistoryCommit commit = newestFirst[index];
            bool changed = false;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                TreeEntry? before = commit.FirstParent is string parent
                    ? WorkflowRevision(destination, index + 1 < newestFirst.Count ? newestFirst[index + 1].Tree
                        : ReadPinnedTree(destination, parent, cancellationToken), entries, cancellationToken)
                    : null;
                changed = WorkflowRevision(destination, commit.Tree, entries, cancellationToken) != before;
            }
            catch (Exception exception) when (exception is OperationCanceledException || IncompleteCheckedPushRead(exception))
            {
                complete = false;
            }
            commits.Add(new(commit.Sha, changed, commit.FirstParent));
        }
        return commits;
    }
}
