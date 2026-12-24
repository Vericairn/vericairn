// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Providers.GitHub;

public sealed partial class GitHubPullRequestProvider
{
    private const int WorkflowTreeBatchSize = 100;

    // Keep the tree identity and the entries that can affect the workflow. Keep malformed names
    // too, so the same validation that protects the REST lookup can refuse an ambiguous tree.
    private static readonly string WorkflowTreeFilter =
        "if (.data.repository | type) == \"object\" then .data.repository |= with_entries("
        + "if (.value.entries | type) == \"array\" then .value.entries |= map(.name as $name | select("
        + "($name | type) != \"string\" or $name == \"\" or ("
        + JsonSerializer.Serialize(CheckedPushQueueWorkflow.Split('/'))
        + " | index($name)) != null)) else . end) else . end";

    private List<TargetHistoryCommit> CompareTargetWorkflows(string destination, List<PinnedHistoryCommit> newestFirst,
        CancellationToken cancellationToken, out bool complete)
    {
        var commits = new List<TargetHistoryCommit>(newestFirst.Count);
        complete = true;
        if (newestFirst.Count == 0) return commits;

        var graphTrees = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var restTrees = new Dictionary<string, Dictionary<string, TreeEntry?>>(StringComparer.Ordinal);
        var revisions = new Dictionary<string, TreeEntry?>(StringComparer.Ordinal);
        string? parentTree = null;
        bool parentKnown = true;
        bool stopped = false;
        try
        {
            if (newestFirst[^1].FirstParent is string parent)
            {
                try
                {
                    using JsonDocument document = ReadTargetHistoryJson(cancellationToken, "api", $"repos/{destination}/git/commits/{parent}");
                    if (!IsPinnedCommit(document.RootElement, parent))
                        throw new ProviderRefusedException("The host returned a different commit.");
                    parentTree = PinnedTree(document.RootElement);
                }
                catch (Exception exception) when (IncompleteCheckedPushRead(exception))
                {
                    parentKnown = complete = false;
                }
            }

            IEnumerable<string> rootTrees = newestFirst.Select(commit => commit.Tree);
            if (parentTree is not null) rootTrees = rootTrees.Append(parentTree);
            PrefetchWorkflowTrees(destination, rootTrees, graphTrees, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            stopped = true;
            complete = false;
        }

        for (int index = newestFirst.Count - 1; index >= 0; index--)
        {
            PinnedHistoryCommit commit = newestFirst[index];
            bool changed = false;
            if (!stopped && (index + 1 < newestFirst.Count || parentKnown))
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string? beforeTree = index + 1 < newestFirst.Count ? newestFirst[index + 1].Tree : parentTree;
                    TreeEntry? before = beforeTree is null ? null : Revision(beforeTree);
                    changed = Revision(commit.Tree) != before;
                }
                catch (OperationCanceledException)
                {
                    stopped = true;
                    complete = false;
                }
                catch (Exception exception) when (IncompleteCheckedPushRead(exception))
                {
                    complete = false;
                }
            }
            commits.Add(new(commit.Sha, changed, commit.FirstParent));
        }
        return commits;

        TreeEntry? Revision(string tree)
        {
            if (revisions.TryGetValue(tree, out TreeEntry? entry)) return entry;
            entry = WorkflowRevision(tree, (sha, name) => TargetWorkflowTreeEntry(destination, sha, name, graphTrees, restTrees, cancellationToken));
            revisions.Add(tree, entry);
            return entry;
        }
    }

    private void PrefetchWorkflowTrees(string destination, IEnumerable<string> rootTrees, Dictionary<string, JsonElement> graphTrees,
        CancellationToken cancellationToken)
    {
        string[] trees = rootTrees.Distinct(StringComparer.Ordinal).ToArray();
        foreach (string pathPart in QueueWorkflowPath)
        {
            // A query that reaches the limit of one call would do so again. The single trees take its place.
            foreach (string[] batch in trees.Where(tree => !graphTrees.ContainsKey(tree)).Chunk(WorkflowTreeBatchSize))
                if (!ReadWorkflowTreeBatch(destination, batch, graphTrees, cancellationToken)) return;

            // Missing or mistyped directories end the path, as they do in the REST walk.
            // An unresolved tree and its descendants remain eligible for that walk.
            trees = [.. trees.Select(tree => GraphTreeEntry(graphTrees, tree, pathPart, out TreeEntry? entry)
                && entry is { Type: "tree" } ? entry.Sha : null).OfType<string>().Distinct(StringComparer.Ordinal)];
        }
    }

    private bool ReadWorkflowTreeBatch(string destination, string[] trees, Dictionary<string, JsonElement> graphTrees,
        CancellationToken cancellationToken)
    {
        foreach (string tree in trees) graphTrees.Add(tree, default);
        string[] parts = destination.Split('/');
        string fields = string.Concat(trees.Select((tree, index) =>
            FormattableString.Invariant($"t{index}:object(expression:\"{tree}\"){{__typename oid ... on Tree{{entries{{name oid mode type}}}}}} ")));
        string query = "query($owner:String!,$name:String!){repository(owner:$owner,name:$name){" + fields + "}}";
        try
        {
            ProcessResult result = InvokeTargetHistory(cancellationToken,
                "api", "graphql", "-f", "query=" + query, "-f", "owner=" + parts[0], "-f", "name=" + parts[1],
                "--jq", WorkflowTreeFilter);
            if (result.Outcome == ProcessOutcome.TimedOut) return false;
            using JsonDocument document = TargetHistoryJson(result);
            JsonElement response = document.RootElement;
            if (response.TryGetProperty("errors", out JsonElement errors) && errors.ValueKind != JsonValueKind.Null
                && (errors.ValueKind != JsonValueKind.Array || errors.GetArrayLength() != 0))
                return true;

            JsonElement repository = response.GetProperty("data").GetProperty("repository");
            if (repository.ValueKind != JsonValueKind.Object) return true;
            for (int index = 0; index < trees.Length; index++)
            {
                string tree = trees[index];
                if (repository.TryGetProperty("t" + index.ToString(CultureInfo.InvariantCulture), out JsonElement node)
                    && node.ValueKind == JsonValueKind.Object && Text(node, "__typename") == "Tree" && Text(node, "oid") == tree
                    && node.TryGetProperty("entries", out JsonElement entries) && entries.ValueKind == JsonValueKind.Array)
                    graphTrees[tree] = entries.Clone();
            }
        }
        catch (Exception exception) when (IncompleteCheckedPushRead(exception))
        {
            // The pinned REST reads below can still establish the workflow even if GraphQL could not.
        }
        return true;
    }

    private static bool GraphTreeEntry(Dictionary<string, JsonElement> graphTrees, string tree, string path, out TreeEntry? entry)
    {
        entry = null;
        if (!graphTrees.TryGetValue(tree, out JsonElement entries) || entries.ValueKind != JsonValueKind.Array) return false;
        foreach (JsonElement item in entries.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) return false;
            string name = Text(item, "name");
            if (name.Length == 0 || name == path && entry is not null) return false;
            if (name != path) continue;

            string sha = Text(item, "oid"), type = Text(item, "type");
            if (!Patterns.Commit.IsMatch(sha) || type is not ("blob" or "tree" or "commit")
                || !item.TryGetProperty("mode", out JsonElement mode) || mode.ValueKind != JsonValueKind.Number
                || !mode.TryGetInt32(out int number) || number is <= 0 or > 0xffff)
                return false;

            entry = new(sha, Convert.ToString(number, 8).PadLeft(6, '0'), type);
        }
        return true;
    }

    private TreeEntry? TargetWorkflowTreeEntry(string destination, string tree, string path,
        Dictionary<string, JsonElement> graphTrees, Dictionary<string, Dictionary<string, TreeEntry?>> restTrees,
        CancellationToken cancellationToken)
    {
        if (GraphTreeEntry(graphTrees, tree, path, out TreeEntry? entry)) return entry;
        if (!restTrees.TryGetValue(tree, out Dictionary<string, TreeEntry?>? byName))
        {
            // Retain only relevant entries, and remember failed trees without repeating the request.
            byName = new(StringComparer.Ordinal);
            restTrees.Add(tree, byName);
            using JsonDocument document = ReadTargetHistoryJson(cancellationToken, "api", $"repos/{destination}/git/trees/{tree}");
            JsonElement entries = PinnedTreeEntries(document.RootElement, tree);
            foreach (string name in QueueWorkflowPath)
            {
                try { byName.Add(name, ReadTreeEntry(entries, name)); }
                catch (Exception exception) when (IncompleteCheckedPushRead(exception))
                {
                    // An unreadable entry does not establish absence.
                }
            }
        }
        if (!byName.TryGetValue(path, out entry))
            throw new ProviderRefusedException("The host did not return the complete pinned tree.");
        return entry;
    }
}
