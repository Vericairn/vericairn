// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Adapters.Git;

public sealed partial class GitPushAdapter
{
    /// <inheritdoc />
    string IPushGuardAdapter.ObserveDefaultTarget(string directory, string remote) => ObserveDefaultBranch(directory, remote);

    internal string ObserveDefaultBranch(string directory, string remote)
    {
        ProcessResult result = Remote(remote, null, ["ls-remote", "--symref", "--", remote, "HEAD"], allowSsh: true);
        string[] lines = result.StandardOutput.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
        const string prefix = "ref: refs/heads/";
        const string suffix = "\tHEAD";
        if (result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 } && lines.Length == 2
            && lines[0].StartsWith(prefix, StringComparison.Ordinal) && lines[0].EndsWith(suffix, StringComparison.Ordinal)
            && lines[0].Length > prefix.Length + suffix.Length && lines[1].EndsWith(suffix, StringComparison.Ordinal)
            && Patterns.Commit.IsMatch(lines[1][..^suffix.Length]))
        {
            string branch = lines[0][prefix.Length..^suffix.Length];
            if (CheckBranch(directory, branch) == true) return branch;
        }
        throw new GuardRefusedException("guard.unavailable", "The remote's default branch could not be observed. Check the remote and try again.");
    }

    /// <inheritdoc />
    void IPushGuardAdapter.RequireSupportedUpdates(IReadOnlyList<GuardUpdate> updates, GuardRules rules)
    {
        if (updates.Any(update => update is not GitGuardUpdate))
            throw new GuardRefusedException("guard.ref", "Git did not supply a verified ref update.");
        if (rules.AllowUpdateKind?.Invoke(GitPrePushUpdates.TagPrefix) is null && updates.OfType<GitGuardUpdate>().Any(update => update.IsTag))
            throw new GuardRefusedException("guard.tag", "Tag updates are refused by the push guard.");
    }

    /// <inheritdoc />
    void IPushGuardAdapter.RequireTargetUntouched(IReadOnlyList<GuardUpdate> updates, string target)
    {
        foreach (GitGuardUpdate update in updates.OfType<GitGuardUpdate>()) RequireTargetUntouched(update, target);
    }

    private static void RequireTargetUntouched(GitGuardUpdate update, string target)
    {
        if (!update.IsTag && update.Destination == target)
            throw new GuardRefusedException("guard.target", "The push guard protects the target branch. Push a topic branch and use checked merge.");
    }

    /// <inheritdoc />
    GuardPreparation IPushGuardAdapter.PrepareGuard(string directory, string remote, GuardUpdate update, string target,
        Func<IReadOnlyList<string>> recorded, GuardRules rules)
    {
        if (update is not GitGuardUpdate reference)
            throw new GuardRefusedException("guard.ref", "Git did not supply a verified ref update.");
        string? tagApproval = reference.IsTag
            ? rules.AllowUpdateKind?.Invoke(GitPrePushUpdates.TagPrefix)
                ?? throw new GuardRefusedException("guard.tag", "Tag updates are refused by the push guard.")
            : null;
        string? exemption = reference.IsTag ? null : rules.ExemptDestination?.Invoke(reference.Destination, target);
        bool off = rules.OptionalChecksExemption is not null;
        var (plan, exemptionUsed) = PrepareGuard(directory, remote, reference, target,
            reference.IsTag ? [] : recorded(), off || exemption is not null);
        if (tagApproval is not null) return new(plan, [tagApproval], reference.Reference);
        return new(plan, exemptionUsed && !off && exemption is not null ? [exemption] : []);
    }

    internal PushPlan? PrepareGuard(string directory, string remote, GitGuardUpdate update, string target, IReadOnlyList<string> recorded) =>
        PrepareGuard(directory, remote, update, target, recorded, allowNonFastForward: false).Plan;

    internal (PushPlan? Plan, bool ExemptionUsed) PrepareGuard(string directory, string remote,
        GitGuardUpdate update, string target, IReadOnlyList<string> recorded, bool allowNonFastForward)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(recorded);
        RequireTargetUntouched(update, target);
        try
        {
            string reference = update.Reference;
            bool? valid = CheckReference(directory, reference, update.Destination);
            if (valid is null) throw new ProviderRefusedException("Git could not verify the destination ref.");
            if (valid == false)
                throw new GuardRefusedException("guard.ref", update.IsTag
                    ? "The destination is not a valid tag. Specify a tag under refs/tags/."
                    : "The destination is not a valid branch. Specify a branch under refs/heads/.");
            string? remoteHead = ObserveReference(remote, reference, allowSsh: true, isTag: update.IsTag);
            string targetHead = ObserveBranch(directory, remote, target, allowSsh: true)
                ?? throw new ProviderRefusedException("The remote target branch does not exist.");
            if (remoteHead != update.RemoteHead)
                throw new GuardRefusedException("guard.unavailable", "The remote ref moved after Git advertised its head. Fetch and try again.");
            if (update.Head is not { } head) return (null, false);

            RequireCompleteHistory(directory);
            if (update.IsTag && Read(directory, "cat-file", "-t", head).Trim() != "commit")
                throw new GuardRefusedException("guard.tag", $"The guard.tags setting cannot scan tag object `{head}`. Use a lightweight tag pointing to a commit.");
            if (Read(directory, "rev-parse", "--verify", head + "^{commit}").Trim() != head)
                throw new ProviderRefusedException("The proposed branch head is not an exact commit in this clone.");
            RequireLocalTarget(directory, remote, target, targetHead);
            bool exempt = !update.IsTag && remoteHead is not null
                && RequireGuardAncestry(directory, remoteHead, head, allowNonFastForward);
            // A tag never inherits a branch's recorded basis, even when both refs have the same name.
            return (PrepareRange(directory, update.Destination, target, head, update.IsTag ? [] : recorded, remoteHead, targetHead), exempt);
        }
        catch (ProviderRefusedException error)
        {
            throw new GuardRefusedException("guard.unavailable", error.Message, error);
        }
    }

    private bool RequireGuardAncestry(string directory, string remoteHead, string head, bool allowNonFastForward)
    {
        bool? ancestor = ReadAncestry(directory, remoteHead, head);
        if (ancestor == true) return false;
        if (allowNonFastForward && ancestor is null)
            throw new ProviderRefusedException("The remote branch ancestry could not be established. Fetch its head and try again.");
        if (allowNonFastForward) return true;
        throw new GuardRefusedException("guard.non-fast-forward",
            $"The remote branch is not a known ancestor of {head}. Fetch and reconcile with its current head, or push a new branch.");
    }

    /// <inheritdoc />
    void IPushGuardAdapter.RequireWorktreeGuard(string directory, string registeredDirectory, string? registeredIdentity, string estateRoot, string repository)
    {
        try
        {
            IReadOnlyList<string> command = GuardCommandLine?.Invoke()
                ?? throw new ProviderRefusedException("The installed guard command line could not be verified. Run vericairn doctor.");
            GitPushGuardHooks.RequirePresent(directory, registeredDirectory, registeredIdentity, estateRoot, repository, command);
        }
        catch (ProviderRefusedException error) { throw ProviderRefusedException.WorktreeCheckout(error.Message, error); }
    }
}
