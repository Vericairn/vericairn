// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Adapters.Git;

public sealed partial class GitPushAdapter
{
    private const string WorkflowReadFailure = "The committed workflow policy files could not be read completely.";
    private const int MaximumPolicyFileBytes = 1024 * 1024;
    private const int MaximumPolicyBytes = 16 * MaximumPolicyFileBytes;
    private static readonly UTF8Encoding WorkflowEncoding = new(false, true);

    PushPolicyCheck? IPushPolicySource.PolicyForPush(
        string destination, ProductChangeDeclaration? declaration, out string? appliedRelaxation) =>
        WorkflowPolicy.AllowList(declaration, out appliedRelaxation) is string allowList
            ? new("checking the push's workflow policy", "change.workflow-policy", "guard.workflow",
                "The workflow policy did not pass. Nothing was pushed.",
                "The push policy could not read the exact push range and committed head.",
                (directory, plan) => CheckWorkflowPolicy(directory, plan, allowList, destination))
            : null;

    // A tree that passes can hold no refusal, whatever the range. Only for another one is the target read at the remote, as the push reads it.
    PushPlan? IPushPolicyBasis.PlanFromHead(string directory, string remote, string target, ProductChangeDeclaration declaration)
    {
        if (WorkflowPolicy.AllowList(declaration, out _) is not string allowList) return null;
        try
        {
            string head = Read(directory, "rev-parse", "--verify", "HEAD").Trim();
            if (!Patterns.Commit.IsMatch(head) || CheckWorkflowTree(directory, head, allowList, remote) is null
                || Observe(directory, remote, target) is not { } targetHead || !HasCommit(directory, targetHead)) return null;
            return PrepareRange(directory, "operator/new", target, head, [], null, targetHead);
        }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException) { return null; }
    }

    internal string? CheckWorkflowPolicy(string directory, PushPlan plan, string allowList, string? destination = null)
    {
        if (!Patterns.Commit.IsMatch(plan.Head) || !Patterns.Commit.IsMatch(plan.Base) || !Patterns.Commit.IsMatch(plan.TargetHead)
            || !Patterns.RelativePath.IsMatch(allowList))
            return WorkflowReadFailure;

        // A change and its later revert still count. Compare a merge against each parent so that the policy also checks
        // combinations of files from separate parents, even when a combined diff has no entry for either file.
        ProcessResult changed = Invoke(directory, ["--literal-pathspecs", "log", "--full-history", "--diff-merges=separate",
            "--no-show-signature", "--format=", "--name-only", "-z", "--no-renames", "--root", "--ignore-submodules=none",
            plan.Head, "^" + plan.Base, "^" + plan.TargetHead, "--", WorkflowPolicy.Workflows, WorkflowPolicy.Actions, allowList]);
        if (changed is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 })
            return "The push's workflow policy path changes could not be read completely.";
        return changed.StandardOutput.Length == 0 ? null : CheckWorkflowTree(directory, plan.Head, allowList, destination);
    }

    // CI uses the same exact-commit reader and offline rules, unconditionally at its checkout's head.
    internal string? CheckWorkflowTree(string directory, string head, string allowList, string? destination = null)
    {
        if (!Patterns.Commit.IsMatch(head) || !Patterns.RelativePath.IsMatch(allowList)) return WorkflowReadFailure;
        ProcessResult tree = Invoke(directory, ["--literal-pathspecs", "ls-tree", "-r", "-t", "-z", "--full-tree", head,
            "--", WorkflowPolicy.Workflows, WorkflowPolicy.Actions, allowList]);
        if (tree is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 }
            || tree.StandardOutput.Length > 0 && !tree.StandardOutput.EndsWith('\0'))
            return WorkflowReadFailure;

        var blobs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string entry in tree.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            int tab = entry.IndexOf('\t', StringComparison.Ordinal);
            if (tab < 0) return WorkflowReadFailure;
            string path = entry[(tab + 1)..];
            string[] fields = entry[..tab].Split(' ');
            if (fields.Length != 3 || !GitBlobBatch.IsObjectId(fields[2])) return WorkflowReadFailure;
            if (path is WorkflowPolicy.Workflows or WorkflowPolicy.Actions && fields[1] != "tree") return WorkflowReadFailure;
            if (path != allowList && !WorkflowPolicy.IsWorkflow(path) && !WorkflowPolicy.IsAction(path)) continue;
            if (fields[0] is not ("100644" or "100755") || fields[1] != "blob" || !blobs.TryAdd(path, fields[2]))
                return WorkflowReadFailure;
        }

        if (blobs.Count == 0) return null;
        using GitBlobBatch? reader = GitBlobBatch.Start(directory, forPush: true);
        if (reader is null) return WorkflowReadFailure;
        var documents = new Dictionary<string, string>(StringComparer.Ordinal);
        string? allowed = null;
        int remaining = MaximumPolicyBytes;
        foreach ((string path, string blob) in blobs)
        {
            PushGuardCancellation.Token.ThrowIfCancellationRequested();
            if (reader.Read(blob, Math.Min(remaining, MaximumPolicyFileBytes)) is not { } bytes) return WorkflowReadFailure;
            remaining -= bytes.Length;
            try
            {
                string text = WorkflowEncoding.GetString(bytes);
                if (path == allowList) allowed = text.TrimStart('\uFEFF');
                if (WorkflowPolicy.IsWorkflow(path) || WorkflowPolicy.IsAction(path)) documents.Add(path, text);
            }
            catch (DecoderFallbackException)
            {
                return WorkflowReadFailure;
            }
        }
        return WorkflowPolicy.Check(allowed, documents, WorkflowPolicy.IsProductDestination(destination));
    }
}
