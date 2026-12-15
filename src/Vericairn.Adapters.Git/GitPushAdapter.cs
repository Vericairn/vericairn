// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Records.Processes;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Adapters.Git;

/// <summary>Explicit, single-ref pushes through git, pinned to a scanned commit and the observed remote head, never to the target branch.</summary>
/// <remarks>
/// Every git process runs without the system and global configuration, and every local read of the clone starts with the hardening
/// shared by every git process on a repository Vericairn did not create (GitHardening). Remote access runs from a private bare
/// repository that reads the clone's objects but never its configuration, so the clone's address rewrites, transport settings and
/// hooks cannot change where or how a checked push goes. Only the declared remote's protocol is allowed, and the user's own
/// configuration contributes only its credential helpers and the installation's TLS trust settings.
/// </remarks>
public sealed class GitPushAdapter : IPushAdapter
{
    // Canonical names, as git config --get-regexp matches them: section and variable names in lower case.
    private const string Carried = @"^credential\.|^http\.(sslbackend|sslcainfo|sslcapath|schannelcheckrevoke|schannelusesslcainfo)$";

    // Derived object data a clone can write for itself: the commit-graph, reachability bitmaps and the multi-pack-index. A checked
    // push establishes its range and fast-forward check from the real objects alone, so every git process the adapter runs ignores
    // these caches; a clone that misreports ancestry in them cannot change where a push goes or what it carries.
    private static readonly string[] IgnoreDerived = ["-c", "core.commitGraph=false", "-c", "pack.useBitmaps=false", "-c", "core.multiPackIndex=false"];

    // A clone's info/grafts rewrites parents as replace objects do, and turning replace objects off does not disable it: every git
    // process the adapter runs reads grafts from a file that never exists instead, so its range, fast-forward check and message read
    // follow the real objects alone.
    private static readonly string NoGrafts = Path.Combine(Path.GetTempPath(), "vericairn-no-grafts-" + Guid.NewGuid().ToString("N"), "grafts");

    // The disclosure hold reads every commit's patch, which for a release's documentation set runs to several MiB (0.9.3's set added
    // about 4 MiB in one commit): those reads, and the text they add up to, have a bound of their own, 64 MiB; every other read keeps
    // the default bound.
    internal const int DefaultTextLimit = 64 * 1024 * 1024;

    private readonly Func<ProcessStartInfo, ProcessResult> run;
    private readonly Func<ProcessStartInfo, ProcessResult> textRun;
    private readonly int textLimit;

    /// <summary>Each git process has bounded output and a two-minute deadline.</summary>
    public GitPushAdapter() : this(info => BoundedProcess.Run(info, TimeSpan.FromMinutes(2)),
        info => BoundedProcess.Run(info, TimeSpan.FromMinutes(2), DefaultTextLimit), DefaultTextLimit) { }

    internal GitPushAdapter(Func<ProcessStartInfo, ProcessResult> run) : this(run, run, DefaultTextLimit) { }

    internal GitPushAdapter(Func<ProcessStartInfo, ProcessResult> run, Func<ProcessStartInfo, ProcessResult> textRun, int textLimit)
    {
        this.run = run;
        this.textRun = textRun;
        this.textLimit = textLimit;
    }

    // How many of the records' heads a preparation tries, newest first, before it takes the merge base (FIX-154).
    internal const int RecordedLimit = 16;

    /// <inheritdoc />
    /// <remarks>From 0.9.4 (FIX-154) the scan starts at the merge base with the target's observed head, whatever the remote branch holds.</remarks>
    public PushPlan Prepare(string directory, string remote, string branch, string target, string head) => Prepare(directory, remote, branch, target, head, []);

    /// <inheritdoc />
    /// <remarks>
    /// The remote branch's and the target's heads are observed at the remote, never read from the clone's remote-tracking refs. A
    /// recorded head counts only when <c>merge-base --is-ancestor</c> shows, from the real objects, that the remote branch's head and the
    /// new head both descend from it; a recorded head missing from the clone, or any other answer, falls back to the merge base.
    /// </remarks>
    public PushPlan Prepare(string directory, string remote, string branch, string target, string head, IReadOnlyList<string> recorded) =>
        Prepare(directory, remote, branch, target, head, recorded, null);

    /// <inheritdoc />
    public PushPlan Prepare(string directory, string remote, string branch, string target, string head, IReadOnlyList<string> recorded, string? worktree)
        => Prepare(directory, remote, branch, target, head, recorded, worktree, reviewed: false);

    /// <inheritdoc />
    public PushPlan Prepare(string directory, string remote, string branch, string target, string head, IReadOnlyList<string> recorded, string? worktree,
        bool reviewed)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        if (!Patterns.Commit.IsMatch(head)) throw new ProviderRefusedException("A push needs an exact head.");
        if (Read(directory, "rev-parse", "--is-shallow-repository").Trim() != "false")
            throw new ProviderRefusedException("A checked push requires complete local history; a shallow clone cannot establish every commit in its scan range.");
        Branch(directory, branch);
        Branch(directory, target);
        if (string.Equals(branch, target, StringComparison.Ordinal))
            throw new ProviderRefusedException("A checked push never updates its target branch; push another branch and merge it through its pull request.");
        string? remoteHead;
        string targetHead;
        try
        {
            string reference = "refs/heads/" + branch;
            if (worktree is not null) RequireWorktreeCheckout(directory, worktree, reference, head);
            string local = Read(directory, "rev-parse", "--verify", reference + "^{commit}").Trim();
            if (local != head || worktree is null && Read(directory, "rev-parse", "--verify", "HEAD").Trim() != head)
                throw new ProviderRefusedException("The local branch or checked-out head moved.");
            remoteHead = Observe(directory, remote, branch);
            targetHead = Observe(directory, remote, target) ?? throw new ProviderRefusedException("The remote target branch does not exist.");
            // Use the live target head. The clone must hold that commit before it can establish the exact range.
            if (!HasCommit(directory, targetHead)) throw FetchFirst(directory, remote, target);
            if (remoteHead is not null && !Ancestor(directory, remoteHead, head))
                throw new ProviderRefusedException("The remote branch is not a known ancestor of this head; fetch and reconcile outside this operation.");
        }
        catch (ProviderRefusedException error) when (reviewed)
        {
            throw new PushPreparationChangedException("The approved checkout or receiving refs could not be confirmed. " + (error.SharedSummary ?? error.Message), error);
        }
        try
        {
            // A still-covered prior push supplies the scan base, otherwise use the observed target's merge base.
            string? basis = remoteHead is null ? null : recorded.Take(RecordedLimit)
                .FirstOrDefault(r => r is not null && Patterns.Commit.IsMatch(r) && Ancestor(directory, r, remoteHead) && Ancestor(directory, r, head));
            basis ??= Read(directory, "merge-base", targetHead, head).Trim();
            if (!Patterns.Commit.IsMatch(basis)) throw new ProviderRefusedException("The exact scan base could not be established.");
            return new(branch, target, head, basis, remoteHead, targetHead);
        }
        catch (ProviderRefusedException error) when (reviewed)
        {
            throw new PushPreparationChangedException("The approved scan range could not be prepared.", error);
        }
    }

    // Whether the clone holds the commit, by the real objects.
    private bool HasCommit(string directory, string commit) =>
        Invoke(directory, ["cat-file", "-e", commit + "^{commit}"]) is { Outcome: ProcessOutcome.Exited, ExitCode: 0 };

    // From 0.9.6 (FIX-204): the refusal of a push whose clone lacks the target's remote head: "fetch first"; from 0.9.7 with the exact
    // command for this machine, through the clone's own remote for the declared address when it has one, or else from the address itself.
    private ProviderRefusedException FetchFirst(string directory, string remote, string target)
    {
        // A remote's name is checked to be letters, digits and . _ - / alone; an address is quoted.
        string source = RemoteName(directory, remote) ?? Quoted(remote);
        string summary = $"Fetch first: the remote's head of the target branch {target} is a commit the registered clone does not hold, so the clone's "
            + $"remote-tracking ref of {target} is behind and the exact push range cannot be computed. Nothing was pushed; fetch {target} into the registered clone, then push again.";
        return ProviderRefusedException.FetchFirst(summary + $" Run: git -C {Quoted(directory)} fetch {source} {target}", summary);
    }

    // A path or address in double quotes, so that the command pastes as given in this platform's shell (Quoted(string, bool)).
    private static string Quoted(string value) => Quoted(value, OperatingSystem.IsWindows());

    /// <summary>
    /// From 0.9.7 (FIX-204): a path or address in double quotes as the platform's shell reads it back exactly. A POSIX shell takes backslash,
    /// double quote, dollar and backquote escaped; on Windows, where a backslash is the path separator and cmd and PowerShell take it as it
    /// is, the value is quoted as it is (a Windows path cannot hold a double quote), and a double quote, were there one, is doubled.
    /// </summary>
    internal static string Quoted(string value, bool windows) => windows
        ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
        : "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("$", "\\$", StringComparison.Ordinal).Replace("`", "\\`", StringComparison.Ordinal) + "\"";

    // The name of the clone's remote whose address is the declared one, read from the clone's own configuration alone; null when none is.
    private string? RemoteName(string directory, string remote)
    {
        ProcessResult result = Invoke(directory, ["config", "--get-regexp", @"^remote\..*\.url$"]);
        if (result is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 }) return null;
        string wanted = Address(remote);
        foreach (string line in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            int split = line.IndexOf(' ', StringComparison.Ordinal);
            if (split < 0) continue;
            string key = line[..split];
            string name = key["remote.".Length..^".url".Length];
            if (name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '/')
                && string.Equals(Address(line[(split + 1)..].Trim()), wanted, StringComparison.OrdinalIgnoreCase))
                return name;
        }
        return null;
    }

    // An address as two spellings of it compare: a local repository by its full path, either without a trailing separator or .git.
    private static string Address(string address)
    {
        string trimmed = address.Trim();
        if (Path.IsPathFullyQualified(trimmed) && !trimmed.Contains("://", StringComparison.Ordinal)) trimmed = Path.GetFullPath(trimmed);
        trimmed = trimmed.TrimEnd('/', '\\');
        return trimmed.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? trimmed[..^4] : trimmed;
    }

    // Whether the commit descends from the ancestor, by the real objects; a missing object or an unreadable answer is not ancestry.
    private bool Ancestor(string directory, string ancestor, string commit) =>
        Invoke(directory, ["merge-base", "--is-ancestor", ancestor, commit]) is { Outcome: ProcessOutcome.Exited, ExitCode: 0 };

    /// <inheritdoc />
    public void Push(string directory, string remote, PushPlan plan, SecretScan scan) => Push(directory, remote, plan, scan, []);

    /// <inheritdoc />
    public void Push(string directory, string remote, PushPlan plan, SecretScan scan, IReadOnlyList<string> recorded) =>
        Push(directory, remote, plan, scan, recorded, null);

    /// <inheritdoc />
    public void Push(string directory, string remote, PushPlan plan, SecretScan scan, IReadOnlyList<string> recorded, string? worktree)
        => Push(directory, remote, plan, scan, recorded, worktree, requireTargetFence: false, static () => { });

    /// <inheritdoc />
    public void Push(string directory, string remote, PushPlan plan, SecretScan scan, IReadOnlyList<string> recorded, string? worktree,
        bool requireTargetFence, Action dispatch)
    {
        if (requireTargetFence)
        {
            if (Protocol(remote) != "file")
                throw new ProviderRefusedException("This transport cannot hold the target ref throughout the receiving update.");
            PushReviewed(directory, remote, plan, scan, recorded, worktree, IdentifyDestination(directory, remote), dispatch);
        }
        else
            PushCore(directory, remote, plan, scan, recorded, worktree, destinationIdentity: null, dispatch);
    }

    /// <inheritdoc />
    public void PushReviewed(string directory, string remote, PushPlan plan, SecretScan scan, IReadOnlyList<string> recorded, string? worktree,
        string destinationIdentity, Action dispatch) =>
        PushCore(directory, remote, plan, scan, recorded, worktree, destinationIdentity, dispatch);

    private void PushCore(string directory, string remote, PushPlan plan, SecretScan scan, IReadOnlyList<string> recorded, string? worktree,
        string? destinationIdentity, Action dispatch)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(scan);
        ArgumentNullException.ThrowIfNull(recorded);
        ArgumentNullException.ThrowIfNull(dispatch);
        if (!scan.Passed(plan)) throw new ProviderRefusedException("A push requires a successful scan of exactly its commits.");
        bool reviewed = destinationIdentity is not null;
        if (reviewed && Protocol(remote) == "https" && ResolveDestination(remote) != destinationIdentity)
            throw new PushPreparationChangedException("The reviewed receiving repository changed.");
        if (Prepare(directory, remote, plan.Branch, plan.Target, plan.Head, recorded, worktree, reviewed) != plan)
        {
            const string moved = "The push's remote expectation or scan range moved; prepare and scan again.";
            if (reviewed) throw new PushPreparationChangedException(moved);
            throw new ProviderRefusedException(moved);
        }
        string objects = Objects(directory);
        if (!reviewed)
        {
            ProcessResult result = Remote(remote, objects, PushArguments(remote, plan, atomic: false), info =>
            {
                dispatch();
                return run(info);
            });
            RequireTransportResult(result);
            return;
        }
        if (Protocol(remote) == "https")
            PushHosted(directory, remote, objects, plan, dispatch);
        else
            PushLocal(directory, remote, plan, destinationIdentity!, dispatch);
    }

    private void PushHosted(string directory, string remote, string objects, PushPlan plan, Action dispatch)
    {
        ProcessResult result = Remote(remote, objects, PushArguments(remote, plan, atomic: true), info =>
        {
            // The topic lease reaches the receiving server. A lease for an unchanged target never reaches it.
            ConfirmRefExpectations(directory, remote, plan);
            dispatch();
            info.Environment["LC_ALL"] = "C";
            return run(info);
        });
        if (AtomicUnavailable(result, remote))
        {
            // Git refuses this capability while negotiating, before writing a ref. A single expected-old update
            // still has compare-and-set semantics on a server with no multi-ref atomic capability.
            result = Remote(remote, objects, PushArguments(remote, plan, atomic: false), info =>
            {
                ConfirmAfterHandoff(directory, remote, plan, plan.RemoteHead);
                return run(info);
            });
        }

        if (result.Started)
            ConfirmAfterHandoff(directory, remote, plan, result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 } ? plan.Head : null,
                compareTopic: result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 });
        RequireTransportResult(result);
        string topicRef = ":refs/heads/" + plan.Branch;
        string[] confirmations = [.. result.StandardOutput.Split('\n').Where(line =>
            line.Split('\t') is [_, string reference, ..] && reference.EndsWith(topicRef, StringComparison.Ordinal))];
        if (confirmations is not [string confirmation] || confirmation[0] is not ('*' or ' ')
            && !(confirmation[0] == '=' && plan.RemoteHead == plan.Head))
            throw new PushOutcomeUncertainException("The hosted provider did not confirm the checked topic update. Observe the original receiver.");
    }

    private static bool AtomicUnavailable(ProcessResult result, string remote)
    {
        if (result is not { Outcome: ProcessOutcome.Exited, ExitCode: 1 or 128, StandardOutput.Length: 0 }) return false;
        string[] lines = result.StandardError.TrimEnd('\r', '\n').Split('\n');
        return lines[0].TrimEnd('\r') == "fatal: the receiving end does not support --atomic push"
            && lines.Skip(1).All(line => line.TrimEnd('\r') == "fatal: the remote end hung up unexpectedly"
                || line.TrimEnd('\r') == $"error: failed to push some refs to '{remote}'");
    }

    private void ConfirmRefExpectations(string directory, string remote, PushPlan plan)
    {
        try
        {
            if (Observe(directory, remote, plan.Branch) != plan.RemoteHead || Observe(directory, remote, plan.Target) != plan.TargetHead)
                throw new PushPreparationChangedException("The reviewed target or topic moved before the provider handoff. Nothing was pushed.");
        }
        catch (ProviderRefusedException error)
        {
            throw new PushPreparationChangedException("The reviewed target or topic could not be confirmed at handoff. Nothing was pushed.", error);
        }
    }

    private void ConfirmAfterHandoff(string directory, string remote, PushPlan plan, string? topic, bool compareTopic = true)
    {
        try
        {
            if (Observe(directory, remote, plan.Target) == plan.TargetHead && (!compareTopic || Observe(directory, remote, plan.Branch) == topic))
                return;
        }
        catch (ProviderRefusedException)
        {
            throw new PushOutcomeUncertainException("The hosted receiving refs could not be confirmed after handoff. Observe the original receiver.");
        }
        throw new PushOutcomeUncertainException("The hosted receiving refs changed at handoff. Observe the original receiver.");
    }

    private static string[] PushArguments(string remote, PushPlan plan, bool atomic) =>
        ["-c", "push.followTags=false", "push", "--porcelain", "--no-follow-tags", "--recurse-submodules=no", .. (atomic ? new[] { "--atomic" } : []),
            "--force-with-lease=refs/heads/" + plan.Branch + ":" + (plan.RemoteHead ?? string.Empty), "--", remote, plan.Head + ":refs/heads/" + plan.Branch];

    private static void RequireTransportResult(ProcessResult result)
    {
        if (!result.Started) throw new ProviderRefusedException("git could not be started; nothing was pushed.");
        if (result.Outcome != ProcessOutcome.Exited || result.ExitCode != 0)
            throw new ProviderUncertainException("The push may have taken effect; observe its remote head before any retry.");
    }

    private void PushLocal(string directory, string remote, PushPlan plan, string destinationIdentity, Action dispatch)
    {
        using GitHardening hardening = Harden();
        using GitLocalPushReceiver receiver = OpenReceiverForDispatch(remote, destinationIdentity);
        if (!receiver.SupportsTransaction(hardening, run))
            throw new PushPreparationChangedException("The local receiving repository no longer supports a reviewed transaction. Nothing was pushed.");

        string staged = Path.Combine(hardening.Control, "objects");
        string stagedPack = Directory.CreateDirectory(Path.Combine(staged, "pack")).FullName;
        string? pack = GitOutgoingPack.StagePack(Local(directory, hardening,
            ["pack-objects", "--revs", "--quiet", Path.Combine(stagedPack, "pack")]), plan);
        if (pack is null) throw new ProviderRefusedException("The reviewed outgoing objects could not be staged. Nothing was pushed.");

        using GitLocalPushReceiver.RefLocation target = OpenReviewedRef(receiver, plan.Target);
        using GitLocalPushReceiver.RefLocation topic = OpenReviewedRef(receiver, plan.Branch);
        using GitLocalRefLock targetLock = AcquireRefLock(target.Parent!, target.Leaf);
        using GitLocalRefLock topicLock = AcquireRefLock(topic.Parent!, topic.Leaf);
        using GitLocalRefLock packedLock = AcquireRefLock(receiver.Root, "packed-refs");
        if (ReadReviewedRef(receiver, target) != plan.TargetHead || ReadReviewedRef(receiver, topic, checkNamespace: true) != plan.RemoteHead)
            throw new PushPreparationChangedException("The reviewed target or topic changed at the local receiver. Nothing was pushed.");
        bool replaceLooseTopic = topic.Parent!.HasEntry(topic.Leaf);
        ProcessStartInfo connected = receiver.Command(hardening, "rev-list", "--objects", "--quiet", plan.Head, "--not", "--all");
        connected.Environment["GIT_ALTERNATE_OBJECT_DIRECTORIES"] = staged;
        if (run(connected) is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 })
            throw new ProviderRefusedException("The local receiver could not verify the outgoing objects' connectivity. Nothing was pushed.");
        receiver.ConfirmAddress();
        if (!LocksHeld() || !receiver.SupportsTransaction(hardening, run))
            throw new PushPreparationChangedException("The local receiver no longer proves the reviewed ref locks and receiving rules. Nothing was pushed.");
        dispatch();
        try
        {
            receiver.ConfirmAddress();
            if (!LocksHeld() || !receiver.SupportsTransaction(hardening, run))
                throw new IOException("The receiving repository's locks or rules changed.");
            using IDisposable keep = receiver.PublishPack(stagedPack, pack);
            topicLock.Place(plan.Head, replaceLooseTopic, () => targetLock.Held && packedLock.Held
                && receiver.SupportsTransaction(hardening, run)
                && ReadReviewedRef(receiver, target) == plan.TargetHead && ReadReviewedRef(receiver, topic, checkNamespace: true) == plan.RemoteHead);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PushPreparationChangedException)
        {
            throw new ProviderUncertainException("The local receiver could not confirm the checked topic update. Observe the original receiver.", error);
        }

        bool LocksHeld() => targetLock.Held && topicLock.Held && packedLock.Held;
    }

    private static GitLocalPushReceiver OpenReceiverForDispatch(string remote, string destinationIdentity)
    {
        GitLocalPushReceiver receiver;
        try { receiver = GitLocalPushReceiver.Open(remote); }
        catch (ProviderRefusedException error)
        {
            throw new PushPreparationChangedException("The reviewed receiving repository is unavailable.", error);
        }
        if (receiver.Identity == destinationIdentity) return receiver;
        receiver.Dispose();
        throw new PushPreparationChangedException("The reviewed receiving repository changed.");
    }

    private static GitLocalPushReceiver.RefLocation OpenReviewedRef(GitLocalPushReceiver receiver, string branch)
    {
        try
        {
            GitLocalPushReceiver.RefLocation reference = receiver.OpenRef(branch, create: true);
            if (reference.Parent is not null) return reference;
            reference.Dispose();
            throw new IOException("The receiving ref directory is unavailable.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new PushPreparationChangedException("The reviewed receiving ref directory could not be confirmed.", error);
        }
    }

    private static GitLocalRefLock AcquireRefLock(RegularFileHandle.OpenedDirectory parent, string leaf)
    {
        try { return new(parent, leaf); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new ProviderRefusedException("The local receiver could not lock its reviewed refs. Nothing was pushed.", error);
        }
    }

    private static string? ReadReviewedRef(GitLocalPushReceiver receiver, GitLocalPushReceiver.RefLocation reference, bool checkNamespace = false)
    {
        try { return receiver.ReadRef(reference, checkNamespace); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new PushPreparationChangedException("The reviewed receiving ref could not be confirmed.", error);
        }
    }

    /// <inheritdoc />
    public string IdentifyDestination(string directory, string remote)
    {
        if (Protocol(remote) == "https") return ResolveDestination(remote);
        using GitLocalPushReceiver receiver = GitLocalPushReceiver.Open(remote);
        return receiver.Identity;
    }

    /// <inheritdoc />
    public bool SupportsReviewedPush(string directory, string remote)
    {
        if (Protocol(remote) == "https") return true;
        try
        {
            using GitLocalPushReceiver receiver = GitLocalPushReceiver.Open(remote);
            using GitHardening hardening = Harden();
            return receiver.SupportsTransaction(hardening, run);
        }
        catch (ProviderRefusedException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public bool SupportsReviewedPush(string directory, string remote, PushPlan plan)
    {
        if (!SupportsReviewedPush(directory, remote)) return false;
        if (Protocol(remote) == "https") return true;
        try
        {
            using GitLocalPushReceiver receiver = GitLocalPushReceiver.Open(remote);
            using GitLocalPushReceiver.RefLocation target = receiver.OpenRef(plan.Target, create: false);
            using GitLocalPushReceiver.RefLocation topic = receiver.OpenRef(plan.Branch, create: false);
            return receiver.ReadRef(target) == plan.TargetHead && receiver.ReadRef(topic, checkNamespace: true) == plan.RemoteHead;
        }
        catch (Exception error) when (error is ProviderRefusedException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public string? Observe(string directory, string remote, string branch, string destinationIdentity)
    {
        Branch(directory, branch);
        if (Protocol(remote) == "https")
        {
            if (ResolveDestination(remote) != destinationIdentity)
                throw new ProviderRefusedException("The original receiving repository could not be verified.");
            return Observe(directory, remote, branch);
        }
        using GitLocalPushReceiver receiver = GitLocalPushReceiver.Open(remote);
        if (receiver.Identity != destinationIdentity)
            throw new ProviderRefusedException("The original receiving repository could not be verified.");
        try
        {
            using GitLocalPushReceiver.RefLocation reference = receiver.OpenRef(branch, create: false);
            return receiver.ReadRef(reference);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new ProviderRefusedException("The original receiving repository did not supply the branch ref.", error);
        }
    }

    /// <inheritdoc />
    public string ResolveDestination(string remote)
    {
        if (Protocol(remote) == "file")
        {
            try { return WorkspacePaths.Canonical(remote); }
            catch (ProviderRefusedException error) { throw new ProviderRefusedException("The local push destination could not be resolved.", error); }
        }
        if (!Uri.TryCreate(remote, UriKind.Absolute, out Uri? endpoint) || endpoint.Host.Length == 0 || endpoint.UserInfo.Length != 0
            || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 || remote.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '\\'))
            throw new ProviderRefusedException("The checked push needs a fixed HTTPS repository address without credentials, a query or a fragment.");
        return endpoint.AbsoluteUri;
    }

    /// <inheritdoc />
    public string? RenderOutgoing(string directory, PushPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!Patterns.Commit.IsMatch(plan.Base) || !Patterns.Commit.IsMatch(plan.Head) || !Patterns.Commit.IsMatch(plan.TargetHead)
            || plan.RemoteHead is not null && !Patterns.Commit.IsMatch(plan.RemoteHead)) return null;

        string control = Path.Combine(Path.GetTempPath(), "vericairn-push-review-" + Guid.NewGuid().ToString("N"));
        try
        {
            string objects = Objects(directory);
            PreparePrivateRepository(control);
            string[] range = plan.RemoteHead is { } topicTip
                ? [plan.Head, "^" + plan.Base, "^" + plan.TargetHead, "^" + topicTip, "--"]
                : [plan.Head, "^" + plan.Base, "^" + plan.TargetHead, "--"];

            // The scanner's base can precede the remote topic or the target tip. Review exactly the commits that neither
            // observed ref holds. Read the same objects as the transport through a bare repository with its own configuration.
            ProcessResult inventory = ReadPayload(run, ["rev-list", "--topo-order", "--reverse", .. range]);
            if (!Complete(inventory)) return null;
            string[] expected = inventory.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (expected.Any(commit => !Patterns.Commit.IsMatch(commit))) return null;
            if (expected.Length == 0) return "No outgoing commits.\n";

            ProcessResult log = ReadPayload(textRun, ["-c", "core.quotePath=true", "log", "--format=raw", "--encoding=none", "--topo-order", "--reverse",
                "--always", "--root", "--no-notes", "--no-decorate", "--no-show-signature", "--patch", "--full-index", "--binary", "--no-renames",
                "--no-color", "--no-ext-diff", "--no-textconv", "--ignore-submodules=none", "--diff-merges=separate", "--unified=3",
                "--src-prefix=a/", "--dst-prefix=b/", .. range]);
            // Reader replacement characters and controls can represent material the reviewer couldn't see faithfully.
            if (!Complete(log) || log.StandardOutput.Length > WorkspaceGitScope.OutputLimit || log.StandardOutput.Any(character => character == '\uFFFD'
                || char.IsControl(character) && character is not ('\n' or '\r' or '\t'))) return null;
            // Separate merge diffs can repeat a commit's header. Every commit must appear in inventory order.
            IEnumerable<string> rendered = log.StandardOutput.Split('\n').Where(line => line.StartsWith("commit ", StringComparison.Ordinal))
                .Select(line => line.Split(' ', 3)[1]).Distinct(StringComparer.Ordinal);
            return expected.SequenceEqual(rendered, StringComparer.Ordinal) ? log.StandardOutput : null;

            ProcessResult ReadPayload(Func<ProcessStartInfo, ProcessResult> read, string[] arguments)
            {
                ProcessStartInfo info = Start(control, ["--git-dir=" + control, .. arguments]);
                Isolate(info, []);
                info.Environment["GIT_OBJECT_DIRECTORY"] = objects;
                return read(info);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ProviderRefusedException)
        {
            return null;
        }
        finally
        {
            if (Directory.Exists(control)) WorkspaceCleanup.Delete(control);
        }

        static bool Complete(ProcessResult result) => result is { Outcome: ProcessOutcome.Exited, ExitCode: 0, StandardError.Length: 0 };
    }

    /// <inheritdoc />
    /// <remarks>
    /// Every added line and every message of every commit the push carries that its target branch does not already hold is read,
    /// whatever the clone's settings and attributes, or the read returns null (FIX-137):
    /// <list type="bullet">
    /// <item>the messages in UTF-8 whatever the clone's output encoding, NUL-separated, with no signature verification, notes or mailmap;</item>
    /// <item>each commit's own patch by plumbing (<c>diff-tree</c>), which reads none of the log or diff display settings, a root commit's
    /// against the empty tree; for a merge, its dense combined diff, whose lines added against every parent are the merge's own text,
    /// while a line one parent already holds was added by a commit of that parent, read on its own or already in the repository;</item>
    /// <item>every file as text, so neither a NUL byte, a <c>-diff</c> or binary attribute, committed or the clone's own, nor a low
    /// <c>core.bigFileThreshold</c> turns its added lines into "Binary files differ", with no rename or copy detection, external diff,
    /// text conversion or ignored submodule;</item>
    /// <item>a diff line is a file header only before the first hunk of its file, so an added line whose own text begins with "++" is read;</item>
    /// <item>each added line holding NUL characters, as a UTF-16 or UTF-32 file's lines do, read a second time with them removed, after the
    /// rest, so that held text stored in such a file reads as its letters;</item>
    /// <item>and a patch is complete: a commit other than a merge whose tree differs from its parent's, or a root commit whose tree is not
    /// empty, must show at least one file, judged from the trees, not from the output; the patches and the text they add up to stay
    /// within the hold's own bound.</item>
    /// </list>
    /// </remarks>
    public string? PublishedText(string directory, PushPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!Patterns.Commit.IsMatch(plan.Base) || !Patterns.Commit.IsMatch(plan.Head) || !Patterns.Commit.IsMatch(plan.TargetHead)) return null;
        ProcessResult messages = Invoke(directory, ["-c", "i18n.logOutputEncoding=UTF-8", "log", "--no-show-signature", "--no-mailmap", "--no-notes", "-z",
            "--format=%H%n%B", plan.Head, "^" + plan.Base, "^" + plan.TargetHead]);
        IReadOnlyList<RangeCommit>? commits = RangeCommits(directory, plan);
        if (messages is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 } || commits is null) return null;
        var text = new System.Text.StringBuilder();
        var read = new HashSet<string>(StringComparer.Ordinal);
        foreach (string entry in messages.StandardOutput.Split('\0'))
        {
            if (entry.Length == 0) continue;
            int split = entry.IndexOf('\n', StringComparison.Ordinal);
            string id = split < 0 ? entry : entry[..split];
            if (!Patterns.Commit.IsMatch(id) || !read.Add(id)) return null;
            text.Append(split < 0 ? string.Empty : entry[(split + 1)..]).Append('\n');
        }
        if (!read.SetEquals(commits.Select(c => c.Id))) return null;
        var stripped = new System.Text.StringBuilder();
        long total = 0;
        foreach (RangeCommit commit in commits)
        {
            ProcessResult patch = Invoke(directory, ["-c", "core.bigFileThreshold=" + TextThreshold, "diff-tree", "--no-commit-id", "-p", "--root", "--cc", "--text",
                "--no-renames", "--no-ext-diff", "--no-textconv", "--ignore-submodules=none", "--unified=0", "--no-color", commit.Id], textRun);
            if (patch is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 } || (total += patch.StandardOutput.Length) > textLimit) return null;
            // Outside a hunk the columns are zero: a file's header runs from its diff line to its first hunk. A hunk header's at signs give
            // the columns, one for each parent: a line is added when every column is a plus, and its text follows them.
            int columns = 0, files = 0;
            foreach (string line in patch.StandardOutput.Split('\n'))
            {
                if (line.StartsWith("diff --git ", StringComparison.Ordinal) || line.StartsWith("diff --cc ", StringComparison.Ordinal)
                    || line.StartsWith("diff --combined ", StringComparison.Ordinal))
                {
                    columns = 0;
                    files++;
                }
                else if (line.StartsWith("@@", StringComparison.Ordinal))
                {
                    columns = line.TakeWhile(c => c == '@').Count() - 1;
                    if (columns < 1 || files == 0) return null;
                }
                else if (columns == 0)
                {
                    if (line.StartsWith("Binary files ", StringComparison.Ordinal)) return null;
                }
                else if (line.Length >= columns && line.Take(columns).All(c => c == '+'))
                {
                    string added = line[columns..];
                    text.Append('\n').Append(added);
                    if (added.Contains('\0', StringComparison.Ordinal)) stripped.Append('\n').Append(added.Replace("\0", string.Empty, StringComparison.Ordinal));
                }
            }
            if (commit.Changed && files == 0) return null;
        }
        return text.Append('\n').Append(stripped).ToString();
    }

    // One commit of a push's range, the commits its target branch does not already hold: whether it changes anything, judged from the
    // trees. A merge's dense combined diff may rightly show nothing, so only a commit with at most one parent is judged: it changes
    // something when its tree differs from its parent's tree, or, for a root commit, from the empty tree.
    private sealed record RangeCommit(string Id, bool Changed);

    private const string EmptyTree = "4b825dc642cb6eb9a060e54bf8d69288fbee4904";

    // The range's commits, newest first, by plumbing: their trees and parents from rev-list, and the trees of parents outside the range
    // from rev-parse. Null when any of it cannot be read.
    private List<RangeCommit>? RangeCommits(string directory, PushPlan plan)
    {
        // A pretty format is written in the clone's log output encoding, so it is pinned to UTF-8, as for the messages.
        ProcessResult listed = Invoke(directory, ["-c", "i18n.logOutputEncoding=UTF-8", "rev-list", "--format=%T %P", plan.Head, "^" + plan.Base, "^" + plan.TargetHead]);
        if (listed is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 }) return null;
        string[] lines = listed.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length % 2 != 0) return null;
        var commits = new List<(string Id, string Tree, string[] Parents)>();
        for (int i = 0; i < lines.Length; i += 2)
        {
            string[] fields = lines[i + 1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (!lines[i].StartsWith("commit ", StringComparison.Ordinal) || !Patterns.Commit.IsMatch(lines[i][7..]) || fields.Length < 1
                || fields.Any(f => !Patterns.Commit.IsMatch(f))) return null;
            commits.Add((lines[i][7..], fields[0], fields[1..]));
        }
        Dictionary<string, string> trees = commits.ToDictionary(c => c.Id, c => c.Tree, StringComparer.Ordinal);
        string[] outside = [.. commits.Where(c => c.Parents.Length == 1 && !trees.ContainsKey(c.Parents[0])).Select(c => c.Parents[0]).Distinct(StringComparer.Ordinal)];
        if (outside.Length > 0)
        {
            ProcessResult parsed = Invoke(directory, ["rev-parse", .. outside.Select(p => p + "^{tree}")]);
            string[] found = parsed.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (parsed is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 } || found.Length != outside.Length || found.Any(t => !Patterns.Commit.IsMatch(t))) return null;
            for (int i = 0; i < outside.Length; i++) trees[outside[i]] = found[i];
        }
        return [.. commits.Select(c => new RangeCommit(c.Id, c.Parents.Length switch
        {
            0 => c.Tree != EmptyTree,
            1 => c.Tree != trees[c.Parents[0]],
            _ => false,
        }))];
    }

    // The size up to which a diff reads a file as text, git's default; a larger file's diff exceeds the bounded output and is unreadable.
    private const string TextThreshold = "512m";

    /// <inheritdoc />
    public IReadOnlyList<PushedCommit>? CommitMessages(string directory, PushPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!Patterns.Commit.IsMatch(plan.Base) || !Patterns.Commit.IsMatch(plan.Head) || !Patterns.Commit.IsMatch(plan.TargetHead)) return null;
        // Every commit of the range the target's head does not hold, merges included, NUL-separated: its id, a line break and its raw
        // message, in UTF-8 whatever the clone's own output encoding, with no signature verification, mailmap or notes.
        ProcessResult log = Invoke(directory, ["-c", "i18n.logOutputEncoding=UTF-8", "log", "--no-show-signature", "--no-mailmap", "--no-notes", "-z",
            "--format=%H%n%B", plan.Head, "^" + plan.Base, "^" + plan.TargetHead]);
        if (log is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 }) return null;
        var commits = new List<PushedCommit>();
        foreach (string entry in log.StandardOutput.Split('\0'))
        {
            if (entry.Length == 0) continue;
            int split = entry.IndexOf('\n', StringComparison.Ordinal);
            string id = split < 0 ? entry : entry[..split];
            if (!Patterns.Commit.IsMatch(id)) return null;
            commits.Add(new(id, split < 0 ? string.Empty : entry[(split + 1)..]));
        }
        return commits;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? ChangedPaths(string directory, PushPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!Patterns.Commit.IsMatch(plan.Base) || !Patterns.Commit.IsMatch(plan.Head) || !Patterns.Commit.IsMatch(plan.TargetHead)) return null;
        IReadOnlyList<RangeCommit>? commits = RangeCommits(directory, plan);
        if (commits is null) return null;
        // Each commit's paths by plumbing, NUL-separated and unquoted, exactly as git names them: a root commit's against the empty tree,
        // a merge's those that differ from every one of its parents, as a combined diff does, without renames or ignored submodules. A
        // commit other than a merge that changes its tree must name at least one path, judged from the trees.
        var paths = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (RangeCommit commit in commits)
        {
            ProcessResult names = Invoke(directory, ["diff-tree", "--no-commit-id", "-r", "--root", "--cc", "--name-only", "-z", "--no-renames",
                "--ignore-submodules=none", commit.Id]);
            if (names is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 }) return null;
            string[] changed = names.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (commit.Changed && changed.Length == 0) return null;
            paths[commit.Id] = changed;
        }
        return paths;
    }

    /// <inheritdoc />
    public string? FileText(string directory, PushPlan plan, string commit, string path)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(path);
        if (!Patterns.Commit.IsMatch(commit) || commit != plan.Head && commit != plan.TargetHead)
            throw new ProviderRefusedException("A push reads files only at its head or its target branch's head.");
        return ReadPushedFile(directory, commit, path);
    }

    /// <inheritdoc />
    public string? ChangedFileText(string directory, PushPlan plan, string commit, string path)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!Patterns.Commit.IsMatch(commit)) throw new ProviderRefusedException("A changed record must name an exact commit.");
        return ReadPushedFile(directory, commit, path);
    }

    private string? ReadPushedFile(string directory, string commit, string path)
    {
        if (!Patterns.RelativePath.IsMatch(path)) throw new ProviderRefusedException("A push reads a file by its normalized repository-relative path.");
        // The tree entry first, so that a missing path reads as absent and a failed read refuses. Only the object's own bytes are read:
        // no filter, text conversion or attribute of the clone applies.
        ProcessResult listed = Invoke(directory, ["ls-tree", "-z", "--full-tree", commit, "--", path]);
        if (listed is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 }) throw new ProviderRefusedException("git could not read the push's files.");
        string entry = listed.StandardOutput.TrimEnd('\0');
        if (entry.Length == 0) return null;
        int tab = entry.IndexOf('\t', StringComparison.Ordinal);
        string[] fields = tab < 0 ? [] : entry[..tab].Split(' ');
        if (fields.Length != 3 || entry[(tab + 1)..] != path || entry.Contains('\0', StringComparison.Ordinal))
            throw new ProviderRefusedException("git could not read the push's files.");
        if (fields[1] != "blob") return null;
        ProcessResult blob = Invoke(directory, ["cat-file", "blob", fields[2]]);
        if (blob is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 }) throw new ProviderRefusedException("git could not read the push's files.");
        return blob.StandardOutput;
    }

    /// <inheritdoc />
    public string? Observe(string directory, string remote, string branch)
    {
        Branch(directory, branch);
        ProcessResult result = Remote(remote, null, ["ls-remote", "--heads", "--", remote, "refs/heads/" + branch]);
        if (result.Outcome != ProcessOutcome.Exited || result.ExitCode != 0)
            throw new ProviderRefusedException("git could not establish the exact push range or remote head.");
        string text = result.StandardOutput.Trim();
        if (text.Length == 0) return null;
        string[] fields = text.Split(['\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 2 || fields[1] != "refs/heads/" + branch || !Patterns.Commit.IsMatch(fields[0]))
            throw new ProviderRefusedException("The remote branch observation was incomplete.");
        return fields[0];
    }

    private void Branch(string directory, string branch)
    {
        if (string.IsNullOrWhiteSpace(branch) || branch.StartsWith('-') || branch.Length > 200
            || Invoke(directory, ["check-ref-format", "refs/heads/" + branch]) is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 })
            throw new ProviderRefusedException("A valid explicit branch name is required.");
    }

    private string Read(string directory, params string[] arguments)
    {
        ProcessResult result = Invoke(directory, arguments);
        if (result.Outcome != ProcessOutcome.Exited || result.ExitCode != 0)
            throw new ProviderRefusedException("git could not establish the exact push range or remote head.");
        return result.StandardOutput;
    }

    private void RequireWorktreeCheckout(string directory, string worktree, string reference, string head)
    {
        if (!Path.IsPathFullyQualified(worktree) || !Directory.Exists(worktree))
            throw ProviderRefusedException.WorktreeCheckout("The worktree path must name a readable, absolute directory.");
        string checkout = WorktreePath(worktree);
        string top = ReadWorktreePath(checkout, "--show-toplevel", "The worktree root could not be read.");
        if (top != checkout)
            throw ProviderRefusedException.WorktreeCheckout("The worktree path must name the root of the checkout.");
        const string CommonError = "The registered clone's or worktree's Git common directory could not be read.";
        if (ReadWorktreePath(directory, "--git-common-dir", CommonError) != ReadWorktreePath(checkout, "--git-common-dir", CommonError))
            throw ProviderRefusedException.WorktreeCheckout("The worktree's Git common directory differs from the registered clone's.");

        // A copied .git pointer can resolve to the same common dir and HEAD as a linked worktree. Check the registered clone's
        // own list for this root before trusting the checkout. NUL delimiting keeps spaces and quoted paths unambiguous.
        ProcessResult list = Invoke(directory, ["worktree", "list", "--porcelain", "-z"]);
        string listedRoot = "worktree " + (OperatingSystem.IsWindows() ? checkout.Replace('\\', '/') : checkout);
        if (list is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 }
            || list.StandardOutput.Split('\0').Count(field => field == listedRoot) != 1)
            throw ProviderRefusedException.WorktreeCheckout("The registered clone does not identify this path as a unique Git worktree.");

        ProcessResult branch = Invoke(checkout, ["symbolic-ref", "--no-recurse", "--quiet", "HEAD"]);
        if (branch is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 } || branch.StandardOutput.TrimEnd('\r', '\n') != reference)
            throw ProviderRefusedException.WorktreeCheckout("The requested branch is not checked out in the worktree.");
        ProcessResult current = Invoke(checkout, ["rev-parse", "--verify", "HEAD"]);
        if (current is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 } || current.StandardOutput.TrimEnd('\r', '\n') != head)
            throw ProviderRefusedException.WorktreeCheckout("The checked-out worktree branch is not at the requested head.");
    }

    private string ReadWorktreePath(string directory, string argument, string failure)
    {
        ProcessResult result = Invoke(directory, ["rev-parse", "--path-format=absolute", argument]);
        string path = PathLine(result.StandardOutput);
        if (result is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 } || !Path.IsPathFullyQualified(path) || !Directory.Exists(path))
            throw ProviderRefusedException.WorktreeCheckout(failure);
        return WorktreePath(path);
    }

    private static string WorktreePath(string directory)
    {
        try { return WorkspacePaths.Canonical(directory); }
        catch (ProviderRefusedException exception) { throw ProviderRefusedException.WorktreeCheckout("The worktree or registered clone path could not be resolved.", exception); }
    }

    // The clone's shared object store, which the private repository reads for a push. Reading it writes nothing to the clone.
    private string Objects(string directory)
    {
        string common = PathLine(Read(directory, "rev-parse", "--path-format=absolute", "--git-common-dir"));
        if (!Path.IsPathFullyQualified(common)) throw new ProviderRefusedException("git could not establish the clone's object store.");
        return Path.Combine(common, "objects");
    }

    // Git writes a line terminator after the path. The path itself can end in whitespace.
    private static string PathLine(string output) => OperatingSystem.IsWindows() && output.EndsWith("\r\n", StringComparison.Ordinal) ? output[..^2]
        : output.EndsWith('\n') ? output[..^1] : output;

    // Local reads in the clone, each with a hardening of its own that is removed when the read ends (Local).
    private ProcessResult Invoke(string directory, string[] arguments, Func<ProcessStartInfo, ProcessResult>? runner = null)
    {
        using GitHardening hardening = Harden();
        return (runner ?? run)(Local(directory, hardening, arguments));
    }

    /// <summary>
    /// The arguments and environment of a local read in the clone being pushed: the hardening of every git process on a repository
    /// Vericairn did not create (<see cref="GitHardening"/>: no system or global configuration, a hooks directory with no hooks, and the
    /// clone's own fsmonitor, pager and program settings overridden), then the adapter's own: no inherited routing, no transport for
    /// lazily fetched objects, and replace objects, derived caches and grafts ignored. <paramref name="hardening"/> must outlive the process.
    /// </summary>
    internal static ProcessStartInfo Local(string directory, GitHardening hardening, IEnumerable<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(hardening);
        ArgumentNullException.ThrowIfNull(arguments);
        var info = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        GitRouting.Remove(info);
        hardening.Apply(info, ["--no-replace-objects", .. IgnoreDerived, "-c", "protocol.allow=never", .. arguments]);
        info.Environment["GIT_GRAFT_FILE"] = NoGrafts;
        return info;
    }

    private static GitHardening Harden()
    {
        try
        {
            return GitHardening.Create();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new ProviderRefusedException("git cannot run isolated: a temporary directory could not be created; the clone was not read.", error);
        }
    }

    // Remote access from a private bare repository with only the declared remote's protocol. It loads none of the clone's
    // configuration, attributes or hooks; a push reads the clone's objects through the object directory alone.
    private ProcessResult Remote(string remote, string? objects, string[] arguments, Func<ProcessStartInfo, ProcessResult>? runner = null)
    {
        string protocol = Protocol(remote);
        string control = Path.Combine(Path.GetTempPath(), "vericairn-push-" + Guid.NewGuid().ToString("N"));
        try
        {
            PreparePrivateRepository(control);
            List<KeyValuePair<string, string>> settings = Settings(control);
            ProcessStartInfo info = Start(control, ["--git-dir=" + control, "-c", "core.hooksPath=" + Path.Combine(control, "hooks"),
                "-c", "protocol.allow=never", "-c", "protocol." + protocol + ".allow=always", "-c", "http.followRedirects=false", .. arguments]);
            Isolate(info, settings);
            if (objects is not null) info.Environment["GIT_OBJECT_DIRECTORY"] = objects;
            return (runner ?? run)(info);
        }
        finally
        {
            if (Directory.Exists(control)) WorkspaceCleanup.Delete(control);
        }
    }

    private static void PreparePrivateRepository(string control)
    {
        Directory.CreateDirectory(Path.Combine(control, "objects"));
        Directory.CreateDirectory(Path.Combine(control, "refs"));
        File.WriteAllText(Path.Combine(control, "HEAD"), "ref: refs/heads/unused\n");
        File.WriteAllText(Path.Combine(control, "config"), "[core]\nrepositoryformatversion = 0\nbare = true\n");
    }

    // A checked push goes to GitHub over https or, for local work and tests, to a repository on this machine.
    private static string Protocol(string remote)
    {
        if (remote.StartsWith("https://", StringComparison.Ordinal)) return "https";
        if (Path.IsPathFullyQualified(remote) && !remote.Contains("://", StringComparison.Ordinal)) return "file";
        throw new ProviderRefusedException("A checked push goes only to an https remote or a repository on this machine.");
    }

    // The user's credential helpers and TLS trust settings from the system and global levels (including a platform's own level,
    // which git reports as unknown), in git's reading order so that an empty helper still resets the list before it.
    private List<KeyValuePair<string, string>> Settings(string control)
    {
        ProcessStartInfo info = Start(control, ["--git-dir=" + control, "config", "--show-scope", "-z", "--get-regexp", Carried]);
        GitRouting.Remove(info);
        ProcessResult result = run(info);
        if (result is { Outcome: ProcessOutcome.Exited, ExitCode: 1 } && result.StandardOutput.Length == 0) return [];
        if (result.Outcome != ProcessOutcome.Exited || result.ExitCode != 0)
            throw new ProviderRefusedException("git could not read the user's credential settings; nothing was pushed.");
        var settings = new List<KeyValuePair<string, string>>();
        string[] fields = result.StandardOutput.Split('\0');
        for (int i = 0; i + 1 < fields.Length; i += 2)
        {
            if (fields[i] is not ("system" or "global" or "unknown")) continue;
            // A name without a value is git's implicit true, which an environment setting can only state explicitly.
            int split = fields[i + 1].IndexOf('\n', StringComparison.Ordinal);
            settings.Add(split < 0 ? new(fields[i + 1], "true") : new(fields[i + 1][..split], fields[i + 1][(split + 1)..]));
        }
        return settings;
    }

    private static ProcessStartInfo Start(string directory, string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        info.ArgumentList.Add("--no-replace-objects");
        foreach (string setting in IgnoreDerived) info.ArgumentList.Add(setting);
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        return info;
    }

    // Inherited routing must not redirect a read or a push to another repository, object store, history or configuration: the names come
    // from the list the secret scan's processes drop too (GitRouting), so the scan reads the history the push carries.
    internal static void Isolate(ProcessStartInfo info, List<KeyValuePair<string, string>> settings)
    {
        GitRouting.Remove(info);
        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_CONFIG_GLOBAL"] = string.Empty;
        info.Environment["GIT_GRAFT_FILE"] = NoGrafts;
        info.Environment["GIT_ATTR_NOSYSTEM"] = "1";
        info.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        info.Environment["GIT_NO_LAZY_FETCH"] = "1";
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        if (settings.Count == 0) return;
        info.Environment["GIT_CONFIG_COUNT"] = settings.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        for (int i = 0; i < settings.Count; i++)
        {
            info.Environment["GIT_CONFIG_KEY_" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)] = settings[i].Key;
            info.Environment["GIT_CONFIG_VALUE_" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)] = settings[i].Value;
        }
    }
}
