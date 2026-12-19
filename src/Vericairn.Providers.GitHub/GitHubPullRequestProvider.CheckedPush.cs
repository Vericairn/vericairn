// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Providers.GitHub;

public sealed partial class GitHubPullRequestProvider
{
    private const string CheckedPushDescription = "Complete Vericairn checked push.";
    internal const string CheckedPushQueueWorkflow = ".github/workflows/vericairn-checked-push.yml";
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
    public bool? ObserveQueueWorkflowChange(string destination, string number, string head)
    {
        Destination(destination);
        Commit(head);
        long pullNumber = Number(number);
        try
        {
            PullRequestObservation pull = ObserveOutcome(destination, number);
            if (!pull.Complete || pull.Head != head || pull.Number != pullNumber.ToString(CultureInfo.InvariantCulture)
                || pull.TargetHead is not string targetHead) return null;
            using JsonDocument comparison = Read("api", $"repos/{destination}/compare/{targetHead}...{head}?per_page=1");
            if (Text(comparison.RootElement.GetProperty("base_commit"), "sha") != targetHead) return null;
            string basis = Text(comparison.RootElement.GetProperty("merge_base_commit"), "sha");
            Commit(basis);
            var entries = new Dictionary<(string Tree, string Path), TreeEntry?>();
            return WorkflowRevision(destination, ReadPinnedCommit(destination, basis).Tree, entries)
                != WorkflowRevision(destination, ReadPinnedCommit(destination, head).Tree, entries);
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
        string head = through ?? baseline;
        try
        {
            using JsonDocument document = ReadBranch(destination, branch, cancellationToken);
            string tip = Text(document.RootElement.GetProperty("commit"), "sha");
            Commit(tip);
            head = through ?? tip;
            List<PinnedCommit> newestFirst = [];
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string cursor = tip;
            bool inRange = through is null;
            while (seen.Add(cursor))
            {
                inRange |= cursor == head;
                if (cursor == baseline)
                {
                    if (!inRange) return new(head, [], false);
                    if (newestFirst.Count == 0) return new(head, []);
                    return new(head, WorkflowChanges(destination, baseline, newestFirst, cancellationToken));
                }

                PinnedCommit commit = ReadPinnedCommit(destination, cursor, cancellationToken);
                if (inRange) newestFirst.Add(commit);
                if (commit.Parent is not string parent) break;
                cursor = parent;
            }
            return new(head, [], false);
        }
        catch (Exception exception) when (IncompleteCheckedPushRead(exception) || exception is OperationCanceledException)
        {
            return new(head, [], false);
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

    private sealed record PinnedCommit(string Sha, string Tree, string? Parent);
    private sealed record TreeEntry(string Sha, string Mode, string Type);

    private PinnedCommit ReadPinnedCommit(string destination, string sha, CancellationToken cancellationToken = default)
    {
        using JsonDocument document = Read(cancellationToken, "api", $"repos/{destination}/git/commits/{sha}");
        JsonElement root = document.RootElement;
        if (Text(root, "sha") != sha) throw new ProviderRefusedException("The host returned a different commit.");
        string tree = Text(root.GetProperty("tree"), "sha");
        Commit(tree);
        JsonElement parents = root.GetProperty("parents");
        string? parent = parents.GetArrayLength() > 0 ? Text(parents[0], "sha") : null;
        if (parent is not null) Commit(parent);
        return new(sha, tree, parent);
    }

    private List<TargetHistoryCommit> WorkflowChanges(string destination, string baseline, List<PinnedCommit> newestFirst,
        CancellationToken cancellationToken)
    {
        var entries = new Dictionary<(string Tree, string Path), TreeEntry?>();
        TreeEntry? previous = WorkflowRevision(destination, ReadPinnedCommit(destination, baseline, cancellationToken).Tree, entries, cancellationToken);
        var commits = new List<TargetHistoryCommit>(newestFirst.Count);
        for (int index = newestFirst.Count - 1; index >= 0; index--)
        {
            PinnedCommit commit = newestFirst[index];
            cancellationToken.ThrowIfCancellationRequested();
            TreeEntry? workflow = WorkflowRevision(destination, commit.Tree, entries, cancellationToken);
            commits.Add(new(commit.Sha, workflow != previous));
            previous = workflow;
        }
        return commits;
    }

    private TreeEntry? WorkflowRevision(string destination, string tree, Dictionary<(string Tree, string Path), TreeEntry?> entries,
        CancellationToken cancellationToken = default)
    {
        TreeEntry? entry = LookupTreeEntry(destination, tree, QueueWorkflowPath[0], entries, cancellationToken);
        foreach (string path in QueueWorkflowPath.Skip(1))
        {
            if (entry is not { Type: "tree" }) return null;
            entry = LookupTreeEntry(destination, entry.Sha, path, entries, cancellationToken);
        }
        return entry;
    }

    private TreeEntry? LookupTreeEntry(string destination, string tree, string path, Dictionary<(string Tree, string Path), TreeEntry?> entries,
        CancellationToken cancellationToken)
    {
        if (entries.TryGetValue((tree, path), out TreeEntry? entry)) return entry;
        using JsonDocument document = Read(cancellationToken, "api", $"repos/{destination}/git/trees/{tree}");
        JsonElement root = document.RootElement;
        if (Text(root, "sha") != tree || root.GetProperty("truncated").GetBoolean())
            throw new ProviderRefusedException("The host did not return the complete pinned tree.");
        foreach (JsonElement item in root.GetProperty("tree").EnumerateArray())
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
        entries.Add((tree, path), entry);
        return entry;
    }

    private static bool IncompleteCheckedPushRead(Exception exception) =>
        exception is ProviderRefusedException or InvalidOperationException or KeyNotFoundException or FormatException;
}
