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
    private const string CheckedPushDescription = "Complete Vericairn checked push.";
    internal const string CheckedPushQueueWorkflow = CheckedPushStatus.QueueWorkflow;
    private static readonly string[] QueueWorkflowPath = CheckedPushQueueWorkflow.Split('/');

    /// <inheritdoc />
    public void SetCheckedPushStatus(string destination, string head)
    {
        Destination(destination);
        Commit(head);
        Effect("api", $"repos/{destination}/statuses/{head}", "--method", "POST",
            "--raw-field", "state=success", "--raw-field", "context=" + CheckedPushStatus.Context,
            "--raw-field", "description=" + CheckedPushDescription);
    }

    /// <inheritdoc />
    public CheckedPushRulesObservation ObserveCheckedPushRules(string destination, string branch)
    {
        Destination(destination);
        try
        {
            var required = new HashSet<string>(StringComparer.Ordinal);
            using JsonDocument branchDocument = ReadBranch(destination, branch);
            JsonElement info = branchDocument.RootElement;
            if (info.TryGetProperty("protection", out JsonElement protection)
                && protection.ValueKind != JsonValueKind.Null
                && (!protection.TryGetProperty("enabled", out JsonElement enabled) || enabled.GetBoolean())
                && protection.TryGetProperty("required_status_checks", out JsonElement classic)
                && classic.ValueKind != JsonValueKind.Null)
            {
                bool hasContexts = classic.TryGetProperty("contexts", out JsonElement contexts);
                bool hasChecks = classic.TryGetProperty("checks", out JsonElement checks);
                if (!hasContexts && !hasChecks) return new(false, [], false);
                if (hasContexts)
                    foreach (JsonElement item in contexts.EnumerateArray()) AddContext(required, item.GetString());
                if (hasChecks)
                    foreach (JsonElement item in checks.EnumerateArray()) AddContext(required, Text(item, "context"));
            }

            using JsonDocument pages = Pages($"repos/{destination}/rules/branches/{Uri.EscapeDataString(branch)}?per_page=100");
            if (pages.RootElement.ValueKind != JsonValueKind.Array || pages.RootElement.GetArrayLength() == 0)
                return new(false, [], false);
            bool queue = false;
            foreach (JsonElement page in pages.RootElement.EnumerateArray())
                foreach (JsonElement rule in page.EnumerateArray())
                    switch (Text(rule, "type"))
                    {
                        case "merge_queue":
                            queue = true;
                            break;
                        case "required_status_checks":
                            foreach (JsonElement item in rule.GetProperty("parameters").GetProperty("required_status_checks").EnumerateArray())
                                AddContext(required, Text(item, "context"));
                            break;
                        case "":
                            return new(false, [], false);
                    }
            return new(true, required.Order(StringComparer.Ordinal).ToArray(), queue);
        }
        catch (Exception exception) when (IncompleteCheckedPushRead(exception))
        {
            return new(false, [], false);
        }
    }

    /// <inheritdoc />
    public bool? ObserveQueueWorkflowChange(string destination, string number, string head, string target, string? targetHead)
    {
        Destination(destination);
        Commit(head);
        long pullNumber = Number(number);
        if (targetHead is null || !Patterns.Commit.IsMatch(targetHead)) return null;
        try
        {
            PullRequestObservation pull = ObserveOutcome(destination, number);
            if (!pull.Complete || pull.Head != head || pull.Number != pullNumber.ToString(CultureInfo.InvariantCulture)
                || pull.Target != target || pull.TargetHead != targetHead) return null;
            using JsonDocument comparison = Read("api", $"repos/{destination}/compare/{targetHead}...{head}?per_page=1");
            if (Text(comparison.RootElement.GetProperty("base_commit"), "sha") != targetHead) return null;
            string basis = Text(comparison.RootElement.GetProperty("merge_base_commit"), "sha");
            Commit(basis);
            var entries = new Dictionary<(string Tree, string Path), TreeEntry?>();
            return WorkflowRevision(destination, ReadPinnedTree(destination, basis), entries)
                != WorkflowRevision(destination, ReadPinnedTree(destination, head), entries);
        }
        catch (Exception exception) when (IncompleteCheckedPushRead(exception))
        {
            return null;
        }
    }

    private static void AddContext(HashSet<string> required, string? context)
    {
        if (string.IsNullOrWhiteSpace(context) || context.Length > 200)
            throw new ProviderRefusedException("The host's required status context was unreadable.");
        required.Add(context);
    }

    private JsonDocument ReadBranch(string destination, string branch, CancellationToken cancellationToken = default)
    {
        JsonDocument document = Read(cancellationToken, "api", $"repos/{destination}/branches/{Uri.EscapeDataString(branch)}");
        if (document.RootElement.ValueKind == JsonValueKind.Object && Text(document.RootElement, "name") == branch)
            return document;
        document.Dispose();
        throw new ProviderRefusedException("The host returned a different branch.");
    }

    private sealed record TreeEntry(string Sha, string Mode, string Type);

    private string ReadPinnedTree(string destination, string sha, CancellationToken cancellationToken = default)
    {
        using JsonDocument document = ReadPinnedCommit(destination, sha, cancellationToken);
        return PinnedTree(document.RootElement);
    }

    private JsonDocument ReadPinnedCommit(string destination, string sha, CancellationToken cancellationToken = default)
    {
        JsonDocument document = Read(cancellationToken, "api", $"repos/{destination}/git/commits/{sha}");
        if (IsPinnedCommit(document.RootElement, sha))
            return document;
        document.Dispose();
        throw new ProviderRefusedException("The host returned a different commit.");
    }

    private static bool IsPinnedCommit(JsonElement commit, string sha) =>
        commit.ValueKind == JsonValueKind.Object && Text(commit, "sha") == sha;

    private static string PinnedTree(JsonElement commit)
    {
        string tree = Text(commit.GetProperty("tree"), "sha");
        Commit(tree);
        return tree;
    }

    private TreeEntry? WorkflowRevision(string destination, string tree, Dictionary<(string Tree, string Path), TreeEntry?> entries,
        CancellationToken cancellationToken = default) =>
        WorkflowRevision(tree, (sha, path) => LookupTreeEntry(destination, sha, path, entries, cancellationToken));

    private static TreeEntry? WorkflowRevision(string tree, Func<string, string, TreeEntry?> lookup)
    {
        TreeEntry? entry = lookup(tree, QueueWorkflowPath[0]);
        foreach (string path in QueueWorkflowPath.Skip(1))
        {
            if (entry is not { Type: "tree" }) return null;
            entry = lookup(entry.Sha, path);
        }
        return entry;
    }

    private TreeEntry? LookupTreeEntry(string destination, string tree, string path, Dictionary<(string Tree, string Path), TreeEntry?> entries,
        CancellationToken cancellationToken)
    {
        if (entries.TryGetValue((tree, path), out TreeEntry? entry)) return entry;
        using JsonDocument document = Read(cancellationToken, "api", $"repos/{destination}/git/trees/{tree}");
        entry = ReadTreeEntry(PinnedTreeEntries(document.RootElement, tree), path);
        entries.Add((tree, path), entry);
        return entry;
    }

    private static JsonElement PinnedTreeEntries(JsonElement root, string tree)
    {
        if (Text(root, "sha") != tree || root.GetProperty("truncated").GetBoolean())
            throw new ProviderRefusedException("The host did not return the complete pinned tree.");
        return root.GetProperty("tree");
    }

    private static TreeEntry? ReadTreeEntry(JsonElement items, string path)
    {
        TreeEntry? entry = null;
        foreach (JsonElement item in items.EnumerateArray())
        {
            string name = Text(item, "path");
            if (name.Length == 0 || name == path && entry is not null)
                throw new ProviderRefusedException("The host's tree entries were unreadable.");
            if (name != path) continue;
            string sha = Text(item, "sha"), mode = Text(item, "mode"), type = Text(item, "type");
            Commit(sha);
            if (mode.Length == 0 || type is not ("blob" or "tree" or "commit"))
                throw new ProviderRefusedException("The host's tree entry was unreadable.");
            entry = new(sha, mode, type);
        }
        return entry;
    }

    private static bool IncompleteCheckedPushRead(Exception exception) =>
        exception is ProviderRefusedException or InvalidOperationException or KeyNotFoundException or FormatException;
}
