// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Records.Types;

internal sealed partial class SoftwareTargetHistory
{
    internal const string VisibilityUnread = "The host's visibility could not be read.";
    internal const string RulesUnread = "The required host rules could not be read.";
    private const string VisibilityStart = "The host reports ";
    private const string NoCapability = "The provider has no target history and visibility capability.";

    // Each unmet requirement has its own finding, so the ask says which one it is. Earlier receipts did not say which.
    private const string UnnamedDrift = "The host target rules differ from the declaration on the merge route or required checked-push check.";
    private const string DriftStart = "The host target rules differ from the declaration: ";
    private const string QueueNotRequired = DriftStart + "the declaration requires a merge queue, and the host does not.";
    private const string QueueNotDeclared = DriftStart + "the declaration has no merge queue, and the host requires one.";
    private const string PushStatusOnQueue = DriftStart
        + "the host requires `vericairn/checked-push` in its merge queue, where no push reports it.";
    private const string QueueCheckNotRequired = DriftStart + "the host does not require the merge queue's check `vericairn-checked-push`.";
    private const string PushStatusNotRequired = DriftStart + "the host does not require `vericairn/checked-push`.";
    private static readonly string[] KnownDrifts =
        [UnnamedDrift, QueueNotRequired, QueueNotDeclared, PushStatusOnQueue, QueueCheckNotRequired, PushStatusNotRequired];

    // The host's total is for the person who reads a gap. It can be known at one look and unknown at the next.
    internal static string WithHostCount(string gap, int? count) => count is int total
        ? FormattableString.Invariant($"{gap} The host reported {total} commits for the comparison.")
        : $"{gap} The host's commit count is not known.";

    /// <summary>The declared requirements of the host that its observed target rules do not meet, each as its own finding.</summary>
    internal static IReadOnlyList<string> RulesDrift(string? declaredQueue, bool queueRequired, bool pushStatusRequired, bool queueCheckRequired)
    {
        var unmet = new List<string>();
        if (declaredQueue == "required" && !queueRequired) unmet.Add(QueueNotRequired);
        if (declaredQueue == "none" && queueRequired) unmet.Add(QueueNotDeclared);
        if (queueRequired && pushStatusRequired) unmet.Add(PushStatusOnQueue);
        if (queueRequired && !queueCheckRequired) unmet.Add(QueueCheckNotRequired);
        if (!queueRequired && !pushStatusRequired) unmet.Add(PushStatusNotRequired);
        return unmet;
    }

    private static string? VisibilityFinding(IEnumerable<string> findings) =>
        findings.FirstOrDefault(finding => finding.StartsWith(VisibilityStart, StringComparison.Ordinal));

    private static string[] Drifts(IEnumerable<string> findings)
    {
        var named = findings.ToHashSet(StringComparer.Ordinal);
        return [.. KnownDrifts.Where(named.Contains)];
    }
}
