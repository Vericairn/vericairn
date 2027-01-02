// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private static readonly JsonSerializerOptions ChangeJson = new(ProtocolJson.Options) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private readonly HashSet<string> changeEffects = new(StringComparer.Ordinal);
    private readonly HashSet<(string Repository, string Action, string Name)> preparingHeldChanges = [];
    internal Action<string>? ChangeLog { get; set; }

    internal sealed record ChangeConfiguration(RecordEnvelope Product, RecordEnvelope Repository, RecordEnvelope EffectiveRepository,
        IPullRequestProvider Provider, string Destination, ProductChangeDeclaration Declaration, IReadOnlyList<string> ProviderLocations,
        IReadOnlyList<string> CloneResources)
    {
        internal string Target => Declaration.Target;
        internal IReadOnlyList<string> Required => Declaration.RequiredChecks;
    }

    private sealed class ChangeClaim(ChangeConfiguration configuration, string by, JsonObject body, RecordWritten written)
    {
        internal ChangeConfiguration Configuration { get; } = configuration;
        internal string By { get; } = by;
        internal JsonObject Body { get; set; } = body;
        internal RecordWritten Written { get; set; } = written;
        internal string Identity => Body["identity"]!.GetValue<string>();
        internal string Head => Body["target"]!["head"]!.GetValue<string>();
        internal string Action => Body["action"]!.GetValue<string>();
        internal string Status => Body["status"]!.GetValue<string>();
        internal bool EffectMayHaveStarted { get; set; }
        internal OutwardEffectInputs? ExposureInputs { get; set; }
        internal string? MergeTargetHead { get; set; }
        internal OperatorCommit? OperatorCommit { get; set; }
        internal byte[]? OpeningPayload { get; set; }
        internal string? PreparedMessageJudgment { get; set; }
        internal RecordEnvelope? PriorAttempt { get; init; }
        internal RecordEnvelope? StoppedIntent { get; init; }
        internal RecordEnvelope? StopApproval { get; init; }
        internal string? StopBaseIdentity { get; init; }
        // From 0.9.6 (FIX-204): the dispatched effect or observation its client waits for, from its dispatch until the command answers.
        internal IDisposable? InFlight { get; set; }
    }

    // From 0.9.6 (FIX-204): the command's deadline passed at a safe point before dispatch, while the change was at this stage.
    private sealed class ChangeDeadlineException(string stage) : Exception("The command's deadline passed before dispatch.")
    {
        internal string Stage { get; } = stage;
    }

    private sealed class ChangeWriteException(Problem problem) : Exception("The operation record could not be stored.")
    {
        internal Problem Problem { get; } = problem;
    }

    private sealed class ChangeExposureStopException(ChangeResponse response) : Exception(response.Message)
    {
        internal ChangeResponse Response { get; } = response;
    }

    private sealed class ChangeSafetyException(Problem problem) : Exception(problem.Message)
    {
        internal Problem Problem { get; } = problem;
    }

    /// <summary>Records and renders an exact standalone push intent, which remains held.</summary>
    public ChangeResponse ChangesPush(ChangesPushRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        const string action = "change-push";
        RecordReference? recoveryPin = null;
        if (request.Recover is { } recover)
        {
            EstateModel model = session.Load();
            if (!model.ById.TryGetValue(recover, out RecordEnvelope? stop) || !OutwardExposure.IsStop(stop)
                || EstateModel.BodyString(stop, "action") != action || !EffectStopIdentity.Verified(model, stop))
                return ChangeProblem("Name the exact held operation to recover.");
            JsonElement target = RunExposure.Child(stop.Body, "target");
            if (ChangeText(target, "product") is not { } product || ChangeText(target, "branch") is not { } branch
                || ChangeText(target, "head") is not { } head)
                return ChangeProblem("The held operation's product, branch and head pins are unavailable.");
            if ((!string.IsNullOrEmpty(request.Product) && request.Product != product)
                || (!string.IsNullOrEmpty(request.Branch) && request.Branch != branch)
                || (!string.IsNullOrEmpty(request.Head) && request.Head != head)
                || (request.Repository is not null && request.Repository != ChangeText(target, "declaration")))
                return ChangeProblem("Recovery must keep the held operation's product, repository, branch and head.");

            recoveryPin = stop.Reference;
            request = request with { Product = product, Branch = branch, Head = head, Repository = ChangeText(target, "declaration") };
        }

        using IDisposable counted = SessionAction("changes push", PresencePlan(request.By, () => PushPresence("branch " + request.Branch)),
            ChangeSession("changes push", request.Product, request.Repository, request.Head, null, new(action, request.Branch, null, null, 2, [])));
        return HoldCheckedChange(request.Product, request.Repository, request.By, action, request.Branch, request.Head,
            request.Reconciliation, (configuration, checkedSource) => (this, configuration, request with { Worktree = checkedSource }),
            recoveryPin, request.Worktree);
    }

    // The operator-record workflow calls this only after proving the exact authored commit.
    private ChangeResponse ChangesPushChecked(ChangesPushRequest request, string? stoppedOperation, OperatorCommit? operatorCommit)
    {
        using IDisposable counted = SessionAction("changes push", PresencePlan(request.By, () => PushPresence("branch " + request.Branch)),
            ChangeSession("changes push", request.Product, request.Repository, request.Head, stoppedOperation, new("change-push", request.Branch, null, null, 3, [("push-head", 3, true)])));
        return ChangeEffect(request.Product, request.Repository, request.By, "change-push", request.Branch, request.Head, request.Reconciliation, claim =>
        {
            IPushAdapter adapter = Providers.PushAdapter ?? throw new ProviderRefusedException("No push adapter is registered.");
            ISecretScanner scanner = Providers.SecretScanner ?? throw new ProviderRefusedException("No secret scanner is registered.");
            BeforeDispatch(claim, "observing the remote heads and computing the push range");
            string directory = ChangeClone(claim.Configuration);
            string? worktree = request.Worktree;
            if (worktree is null && operatorCommit is not null && !SameAbsoluteDirectory(Root, directory))
                worktree = Root;
            string remote = ResolveEffectEndpoint(adapter, claim.Configuration.Provider.PushRemote(claim.Configuration.Destination));
            // A regular retry keeps the scan basis FIX-154 requires.
            JsonObject target = claim.Body["target"]!.AsObject();
            string? kept = target["basis"]?.GetValue<string>();
            IReadOnlyList<PushCoverage.Covered> covered = PushBases(claim.Configuration, request.Branch, kept);
            string[] recorded = [.. covered.Select(candidate => candidate.Head)];
            PushPlan plan = adapter.Prepare(directory, remote, request.Branch, claim.Configuration.Target,
                request.Head, recorded, worktree);
            string? guardedRepository = null;
            string? guardedIdentity = null;
            IPushGuardAdapter? checkoutGuard = null;
            if (worktree is not null)
            {
                checkoutGuard = adapter as IPushGuardAdapter
                    ?? throw ProviderRefusedException.WorktreeCheckout("The push adapter cannot verify the worktree's pre-push guard.");
                lock (gate) guardedRepository = session.Load().Chain(claim.Configuration.Repository)[0];
                guardedIdentity = RegisteredGuardIdentity(claim.Configuration, directory);
                checkoutGuard.RequireWorktreeGuard(worktree, directory, guardedIdentity, session.Root, guardedRepository);
            }
            if (plan.Head != request.Head || plan.Branch != request.Branch || plan.Target != claim.Configuration.Target
                || !Patterns.Commit.IsMatch(plan.Base) || !Patterns.Commit.IsMatch(plan.TargetHead)
                || plan.RemoteHead is { } remoteHead && !Patterns.Commit.IsMatch(remoteHead))
                throw new ProviderRefusedException("The adapter's push plan does not match the requested head and branches.");
            string basis = covered.FirstOrDefault(candidate => candidate.Head == plan.Base)?.Operation ?? PushCoverage.MergeBase;
            if (kept is not null && basis != kept)
                throw new ProviderRefusedException("This retry continues the basis its earlier attempt recorded, which no longer applies: the remote branch no longer holds the push it continued. Nothing was pushed; push a new head of the branch, which scans from the merge base.");
            target["base"] = plan.Base;
            target["remoteHead"] = plan.RemoteHead ?? string.Empty;
            target["targetHead"] = plan.TargetHead;
            BeforeDispatch(claim, "scanning exactly the push's commits");
            SecretScan scan = scanner.Scan(directory, plan);
            claim.Body["scan"] = JsonSerializer.SerializeToNode(scan, ChangeJson);
            RequirePassingScan(scan, plan);
            BeforeDispatch(claim, "checking the push's commit messages and disclosures");
            var judgment = PrepareMessageJudgment(claim);
            bool hasMessageRules = judgment.Effective.Checks
                || judgment.Relaxations.Any(r => r.Setting == CheckedChangeSettings.TrailerSetting);
            string? warned = hasMessageRules ? CheckPushedMessages(claim, adapter, directory, plan, judgment) : null;
            BeforeDispatch(claim, "observing the repository's visibility");
            ChangeVisibility visibility = ChangeVisibility.Observe(claim.Configuration.Provider, claim.Configuration.Destination,
                EstateModel.BodyString(claim.Configuration.EffectiveRepository, "visibility") == "public");
            if (visibility.Host == RepositoryVisibility.Unavailable)
                throw new ChangeSafetyException(new(ChangeVisibility.UnavailableCode,
                    "The repository's visibility could not be observed completely. Nothing was pushed.", []));
            if (visibility.Mismatch is { } mismatch) throw new ChangeSafetyException(mismatch);
            EstateModel disclosures;
            lock (gate) disclosures = session.Load();
            RefuseHeldDisclosure(disclosures, claim.Configuration.EffectiveRepository, claim.Configuration.Product.Id, adapter, directory,
                plan, treatAsPublic: visibility.ApplyPublicHold);
            RefusePublicOutsideRecords(claim.Configuration.EffectiveRepository, adapter, directory, plan,
                treatAsPublic: visibility.ApplyPublicHold);
            // With no message rules, preserve the disclosure judgment's specific refusal before the mandatory message read.
            if (!hasMessageRules) CheckPushMessages(judgment.Effective, adapter, directory, plan, guarded: false);
            if (adapter is IPushPolicySource source)
            {
                PushPolicyCheck? policy = source.PolicyForPush(remote, claim.Configuration.Declaration, out string? appliedRelaxation);
                if (appliedRelaxation is not null)
                {
                    CheckedChangeRelaxation approval = judgment.Relaxations.FirstOrDefault(item => item.Setting == appliedRelaxation)
                        ?? throw new ProviderRefusedException("The push policy reported an unapproved relaxation. Review the repository settings.");
                    RecordChangeRelaxation(claim.Body, approval.Setting, approval.Reason, approval.Decision);
                }
                if (policy is not null)
                {
                    BeforeDispatch(claim, policy.Stage);
                    if (PushPolicy.Check(policy, directory, plan) is string policyFailure)
                    {
                        ChangeResponse refused = TryFinishChange(claim, "known-failure", policy.RefusalSummary, $"{policyFailure} Nothing was pushed.");
                        return refused.Status == "known-failure"
                            ? refused with { Problem = new(policy.CheckedRefusalCode, refused.Message, []) }
                            : refused;
                    }
                }
            }
            // The basis is recorded from the dispatch on, where the scan passed: a push refused before it records none, so its retry may
            // choose one (FIX-154).
            target["basis"] = basis;
            RecordCheckRelaxation(claim.Configuration, claim.Body);
            claim.ExposureInputs = ChangeCommitInputs(claim, plan.Branch, plan.TargetHead, plan.RemoteHead, operatorCommit);

            if (worktree is not null)
                checkoutGuard!.PushWithGuardHandoff(directory, remote, plan, scan, recorded, worktree, Dispatch);
            else
            {
                IPushAdapter transport = adapter;
                if (adapter is IEffectHandoffProvider<IPushAdapter> boundary) transport = boundary.WithHandoff(Dispatch);
                else Dispatch();
                transport.Push(directory, remote, plan, scan, recorded, null);
            }
            if (!claim.EffectMayHaveStarted)
                throw new ProviderRefusedException("The push adapter returned before the checked handoff.");

            // The transport's success is not the observed effect. This read also has its own intent and outcome.
            string? observed = ObserveChange(claim, "push-head", observation =>
            {
                string? head = adapter.Observe(directory, remote, request.Branch);
                if (head is not null) observation.Body["target"]!["remoteObserved"] = head;
                observation.Body["target"]!["state"] = head is null ? "absent" : "present";
                return head;
            }, out RecordWritten receipt);
            if (observed != request.Head) throw new ProviderUncertainException("The pushed head was not confirmed at the remote branch.");
            RecordPushObservationRequest(claim);
            FinishChange(claim, "observed-success", "The scanned commit was observed at the remote branch.");
            string? statusWarning = SendObservedPushEffect(claim);
            return ChangeAnswer(claim, true, "The exact scanned head was pushed and observed." + (warned is null ? string.Empty : " " + warned) + statusWarning)
                with { Observation = receipt };

            void Dispatch()
            {
                PresenceEffectAhead();
                DispatchChange(claim, verifyHandoff: () =>
                {
                    if (!ReferenceEquals(Providers.PushAdapter, adapter)
                        || ResolveEffectEndpoint(adapter, claim.Configuration.Provider.PushRemote(claim.Configuration.Destination)) != remote)
                        throw new ProviderRefusedException("The repository destination or its adapter changed before the checked push.");
                    if (ChangeClone(claim.Configuration) != directory
                        || worktree is not null && RegisteredGuardIdentity(claim.Configuration, directory) != guardedIdentity)
                        throw ProviderRefusedException.WorktreeCheckout("The registered clone changed before the checked push.");
                    if (worktree is not null)
                        checkoutGuard!.RequireWorktreeGuard(worktree, directory, guardedIdentity, session.Root, guardedRepository!);
                    if (UnscannedPublicPush(session.Load(), claim.Configuration.EffectiveRepository, claim.Configuration.Provider.Provider,
                        claim.Configuration.Destination, $"--repository {claim.Configuration.Declaration.Key} --product {claim.Configuration.Product.Id}") is { } problem)
                        throw new ChangeSafetyException(problem);
                }, recordHandoff: PushHandoffRequired(claim.Configuration));
                claim.EffectMayHaveStarted = true;
                ClientOperationActivity.Report("pushing the scanned head, within git's own bound");
            }
        }, stoppedOperation: stoppedOperation, operatorCommit: operatorCommit);
    }

    private static bool SameAbsoluteDirectory(string left, string right) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static void RequirePassingScan(SecretScan? scan, PushPlan plan)
    {
        if (scan?.Passed(plan) != true) throw new ProviderRefusedException("The scan of exactly the push's commits did not pass.");
    }

    // Read the estate and repository message settings together because an override's approval is relative to the estate's defaults.
    private static (CommitMessages.Settings Estate, CommitMessages.Settings Effective, IReadOnlyList<CheckedChangeRelaxation> Relaxations)
        ChangeMessageSettings(EstateModel model, ChangeConfiguration configuration, DateTimeOffset at)
    {
        CommitMessages.Settings estate = CommitMessages.In(model, at);
        return (estate, configuration.Declaration.Settings.Messages(estate, configuration.Declaration.Key),
            configuration.Declaration.Settings.EffectiveRelaxations(estate));
    }

    private (CommitMessages.Settings Estate, CommitMessages.Settings Effective, IReadOnlyList<CheckedChangeRelaxation> Relaxations)
        PrepareMessageJudgment(ChangeClaim claim)
    {
        lock (gate)
        {
            var settings = ChangeMessageSettings(session.Load(), claim.Configuration, PolicyClock.GetUtcNow());
            claim.PreparedMessageJudgment = MessagePolicyJudgment(settings, pushed: claim.Action == "change-push");
            return settings;
        }
    }

    private static string? CheckPushedMessages(ChangeClaim claim, IPushAdapter adapter, string directory, PushPlan plan,
        (CommitMessages.Settings Estate, CommitMessages.Settings Effective, IReadOnlyList<CheckedChangeRelaxation> Relaxations) judgment)
    {
        var (estate, settings, relaxations) = judgment;
        CheckedChangeRelaxation? trailer = relaxations.FirstOrDefault(r => r.Setting == CheckedChangeSettings.TrailerSetting);
        var (messages, warnings) = CheckPushMessages(settings, adapter, directory, plan, guarded: false);
        string? trailerNotice = null;
        if (trailer is not null && RequiresWaivedTrailer(estate, messages))
            trailerNotice = RecordChangeRelaxation(claim.Body, trailer.Setting, trailer.Reason, trailer.Decision,
                location: claim.Configuration.Declaration.Settings.HasExactTrailer ? TrailerReplacementEvidence : null);
        string? warned = MessageWarning(claim.Configuration.Declaration.Key, settings, relaxations, warnings);
        if (settings.Checks)
        {
            string checkedWhat = (settings.Lists.IsEmpty ? string.Empty : "the estate's blocked terms")
                + (settings.Lists.IsEmpty || !settings.RequiresTrailers ? string.Empty : " and ")
                + (settings.RequiresTrailers ? "the applicable trailer requirements" : string.Empty);
            claim.Body["evidence"]!.AsArray().Add(new JsonObject
            {
                ["summary"] = $"The messages of the {messages.Length} {(messages.Length == 1 ? "commit" : "commits")} the push carries that the target branch does not hold were checked against {checkedWhat}"
                    + (warned is null ? "; none was refused." : ". " + warned),
            });
        }
        warned = RecordWarningRelaxations(claim, settings, relaxations, warned);
        return warned is null ? trailerNotice : trailerNotice is null ? warned : warned + " " + trailerNotice;
    }

    private static ((string Commit, string Message)[] Messages, IReadOnlyList<CommitMessages.Finding> Warnings)
        CheckPushMessages(CommitMessages.Settings settings, IPushAdapter adapter, string directory, PushPlan plan, bool guarded)
    {
        IReadOnlyList<PushedCommit> commits = adapter.CommitMessages(directory, plan)
            ?? throw new ProviderRefusedException("The push's commit messages could not be read; nothing was pushed.");
        if (commits.Any(c => c is null || c.Commit is null || !Patterns.Commit.IsMatch(c.Commit) || c.Message is null))
            throw new ProviderRefusedException("The push's commit messages could not be read completely; nothing was pushed.");

        (string Commit, string Message)[] messages = [.. commits.Select(c => ("Commit `" + c.Commit + "`", c.Message))];
        var (refusal, warnings) = CommitMessages.Check(settings, messages);
        if (refusal is not null)
        {
            string remedy = guarded
                ? plan.RemoteHead is null ? " Correct the unpushed commit and try again."
                    : " Review the commit with the repository maintainer before retrying."
                : " Nothing was pushed; reword the commit and push again.";
            throw new ProviderRefusedException(CommitMessages.Describe(refusal) + remedy);
        }
        return (messages, warnings);
    }

    private static bool RequiresWaivedTrailer(CommitMessages.Settings estate, (string Commit, string Message)[] messages) =>
        CommitMessages.Check(estate with { Lists = [] }, messages).Refusal is not null;

    // The warning names the relevant approval and never repeats the text that matched a list.
    private static string? MessageWarning(string? declaration, CommitMessages.Settings settings,
        IReadOnlyList<CheckedChangeRelaxation> relaxations, IReadOnlyList<CommitMessages.Finding> warnings)
    {
        if (warnings.Count == 0) return null;
        CheckedChangeRelaxation? repositoryLevel = relaxations.FirstOrDefault(r => r.Setting == CheckedChangeSettings.BlockedTermsSetting);
        string level = repositoryLevel is null
            ? "estate policy " + string.Join(" and ", settings.LevelPolicies)
            : "the checked-change declaration " + declaration;
        return "Warned, not refused, as " + level + " sets blocked terms in commit messages to warn: "
            + string.Join(" ", warnings.Take(5).Select(CommitMessages.Describe))
            + (warnings.Count > 5 ? $" {warnings.Count - 5} more commits carry one too." : string.Empty);
    }

    private const string TrailerReplacementEvidence = "settings.messages.trailer";

    private static string RecordChangeRelaxation(JsonObject body, string setting, string? reason, string? decision,
        string? policy = null, string? location = null)
    {
        reason = SafeChangeRelaxationReason(reason);
        string summary = ChangeRelaxationSummary(setting, decision, policy);
        JsonArray evidence = body["evidence"]!.AsArray();
        // The reason can be as long as an evidence summary by itself.
        Add(summary);
        if (reason is not null) Add(reason);
        return reason is null ? summary : summary + " " + reason;

        void Add(string text)
        {
            var row = new JsonObject { ["summary"] = text };
            if (location is not null) row["location"] = location;
            evidence.Add(row);
        }
    }

    private static void CarryTrailerReplacements(JsonArray evidence, JsonObject body)
    {
        foreach (JsonNode? item in evidence)
            if (item?["location"]?.GetValue<string>() == TrailerReplacementEvidence && item["summary"]?.GetValue<string>() is { } summary)
                AddChangeEvidence(body, summary, TrailerReplacementEvidence);
    }

    private static void CarryCoveringTrailerReplacements(EstateModel model, RecordEnvelope push, JsonObject body)
    {
        // Coverage was already verified. Carry the approvals used over that range, including from an earlier declaration.
        while (true)
        {
            var evidence = JsonNode.Parse(push.Body.GetProperty("evidence").GetRawText())!.AsArray();
            CarryTrailerReplacements(evidence, body);
            if (ChangeText(push.Body.GetProperty("target"), "basis") is not { } basis
                || !model.ById.TryGetValue(basis, out RecordEnvelope? continued)) return;
            push = model.Latest(continued);
        }
    }

    private void RecordCheckRelaxation(ChangeConfiguration configuration, JsonObject evidence)
    {
        ICheckedChangeCheckPolicy? policy = CheckedChangeFacade.ResolveCheckPolicy(Providers, configuration.Declaration, configuration.Provider);
        if (policy?.CheckRelaxation(configuration.Declaration) is { } relaxation)
            RecordChangeRelaxation(evidence, relaxation.Setting, relaxation.Reason, relaxation.Decision);
    }

    private static string ChangeRelaxationSummary(string setting, string? decision, string? policy = null) =>
        "Checked-change relaxation " + setting + " applied"
        + (policy is null ? string.Empty : " under estate policy " + policy)
        + (decision is null ? " (legacy policy without a recorded decision)." : " under decision " + decision + ".");

    private static IEnumerable<(string? Reason, string? Decision, string? Policy)> WarningApprovals(CommitMessages.Settings settings,
        IReadOnlyList<CheckedChangeRelaxation> relaxations)
    {
        if (relaxations.FirstOrDefault(r => r.Setting == CheckedChangeSettings.BlockedTermsSetting) is { } repository)
            return [(repository.Reason, repository.Decision, null)];
        return settings.WarningRelaxations.Select(approval => (approval.Reason, approval.Decision, (string?)approval.Policy));
    }

    private static string? RecordWarningRelaxations(ChangeClaim claim, CommitMessages.Settings settings,
        IReadOnlyList<CheckedChangeRelaxation> relaxations, string? warning)
    {
        if (warning is null) return null;
        foreach (var (reason, decision, policy) in WarningApprovals(settings, relaxations))
            warning += " " + RecordChangeRelaxation(claim.Body, CheckedChangeSettings.BlockedTermsSetting, reason, decision, policy);
        return warning;
    }

    // Merges use exact trailer lines only when matching blocked terms. Pushes also check trailer presence and record waivers.
    private static string MessagePolicyJudgment(
        (CommitMessages.Settings Estate, CommitMessages.Settings Effective, IReadOnlyList<CheckedChangeRelaxation> Relaxations) judgment,
        bool pushed)
    {
        var (estate, effective, relaxations) = judgment;
        bool useTrailers = pushed || !effective.Lists.IsEmpty;
        bool waivedTrailer = pushed && relaxations.Any(r => r.Setting == CheckedChangeSettings.TrailerSetting);
        return JsonSerializer.Serialize(new
        {
            effective.Level, effective.LevelPolicies, effective.Lists, effective.WarningRelaxations,
            Trailers = useTrailers ? effective.Trailers : [],
            Alternatives = useTrailers ? effective.Alternatives : [],
            Relaxations = relaxations.Where(r => r.Setting == CheckedChangeSettings.BlockedTermsSetting
                || pushed && r.Setting == CheckedChangeSettings.TrailerSetting),
            WaivedTrailers = waivedTrailer ? estate.Trailers : [],
            WaivedAlternatives = waivedTrailer ? estate.Alternatives : [],
        }, ChangeJson);
    }

    private void RefusePublicOutsideRecords(RecordEnvelope repository, IPushAdapter adapter, string directory, PushPlan plan,
        (EstateModel Model, IReadOnlyList<RecordFile> Files)? snapshot = null, bool treatAsPublic = false)
    {
        if (!treatAsPublic && EstateModel.BodyString(repository, "visibility") != "public") return;
        lock (gate)
        {
            (EstateModel model, IReadOnlyList<RecordFile> files) = snapshot ?? session.LoadWithFiles();
            bool localEstateClone = (Directory.Exists(Path.Combine(session.Root, ".git")) || File.Exists(Path.Combine(session.Root, ".git")))
                && string.Equals(Path.GetFullPath(directory), Path.GetFullPath(session.Root),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            if (!localEstateClone && !runAdmission.IsEstateRepository(model, repository)) return;
            var filesByPath = files.ToDictionary(file => file.Path, StringComparer.Ordinal);
            var records = model.CountingRecords.ToDictionary(record => record.ExpectedPath, StringComparer.Ordinal);
            var origins = runAdmission.Origins(model);
            IReadOnlyDictionary<string, IReadOnlyList<string>>? changes = adapter.ChangedPaths(directory, plan);
            if (changes is null)
                throw new ProviderRefusedException("The commits' record paths could not be checked before pushing the public estate. Review the exact commits in person.");

            foreach ((string commit, IReadOnlyList<string> paths) in changes)
            {
                foreach (string path in paths.Where(path => path.Equals("records", StringComparison.OrdinalIgnoreCase) || path.StartsWith("records/", StringComparison.OrdinalIgnoreCase)))
                {
                    string? text = adapter.ChangedFileText(directory, plan, commit, path);
                    if (text is null) continue;
                    if (!records.TryGetValue(path, out RecordEnvelope? record) || !filesByPath.TryGetValue(path, out RecordFile? file)
                        || !file.Bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(text)) || OutsideRecord(origins, record))
                        throw new ProviderRefusedException("The public estate push carries an outside-derived or unverified record. It stops for a person to review the exact commits; outside text needs custody before publication.");
                }
            }
        }
    }

    // A held work order's key and distinctive text stay out of a public repository until the release carrying it is published,
    // whoever wrote the commits. Either the host or the record can make the push public. Before then, one
    // push may carry them (FIX-137): the carrying release's documentation set, with the held fixes it carries, once the operator has
    // approved that release's Security section (DisclosureHolds.DocumentationSetRelease); the push must carry that set and nothing else
    // but the release's held fixes.
    private static void RefuseHeldDisclosure(EstateModel model, RecordEnvelope repository, string? product, IPushAdapter adapter,
        string directory, PushPlan plan, string? publishedName = null, bool treatAsPublic = false)
    {
        if (!treatAsPublic && EstateModel.BodyString(repository, "visibility") != "public") return;
        IReadOnlyList<DisclosureHolds.Hold> active = DisclosureHolds.Active(model);
        if (active.Count == 0) return;
        if (publishedName is not null && DisclosureHolds.Disclosed(active, publishedName) is string namedHold)
            throw new ProviderRefusedException($"The published destination name would disclose held work order {namedHold} before its release is published; nothing was pushed.");
        List<(DisclosureHolds.Hold Hold, string? Release)> holds = [.. active
            .Select(h => (h, product is null ? null : DisclosureHolds.DocumentationSetRelease(model, h, product)))];
        // The repository is read outside the gate, once for each release whose documentation set could let a hold pass.
        Dictionary<string, string?> refusedSet = holds.Select(h => h.Release).OfType<string>().Distinct(StringComparer.Ordinal)
            .ToDictionary(version => version, version => NotTheDocumentationSet(adapter, directory, plan, version,
                [.. holds.Where(h => h.Release == version).Select(h => h.Hold)]), StringComparer.Ordinal);
        List<DisclosureHolds.Hold> held = [.. holds.Where(h => h.Release is null || refusedSet[h.Release] is not null).Select(h => h.Hold)];
        if (held.Count == 0) return;
        string text = adapter.PublishedText(directory, plan)
            ?? throw new ProviderRefusedException("A disclosure hold is in force, and the push's text could not be read to check it; nothing was pushed.");
        if (DisclosureHolds.Disclosed(held, text) is string key)
            throw new ProviderRefusedException($"The push would disclose held work order {key} in a public repository before the release that carries it is published; nothing was pushed."
                + (holds.FirstOrDefault(h => h.Hold.Key == key && h.Release is not null).Release is string release
                    ? " Only the push that carries that release's documentation set, with nothing but documentation and the release's held fixes, may carry it now; " + refusedSet[release] : string.Empty));
    }

    // Why the push is not the release's documentation set, unmerged, and nothing else, or null when it is: its head holds the set's
    // manifest for that version and the target branch's head holds none, as while the set's pull request is open; and every commit it
    // carries that the target does not hold is one of the release's held fixes, whose subject begins with its held work order's key and
    // a colon, or changes documentation only (DocumentationPath), Directory.Build.props only in its version. A manifest of another format
    // or version is not the set, and a push carrying the manifest beside any other change is not the set. The reason names commits and
    // paths, never held text.
    private static string? NotTheDocumentationSet(IPushAdapter adapter, string directory, PushPlan plan, string version, IReadOnlyList<DisclosureHolds.Hold> held)
    {
        string path = DocumentationSetDirectory + version + "/manifest.json";
        string? manifest = adapter.FileText(directory, plan, plan.Head, path);
        if (manifest is null) return "the push's head holds no documentation set of that release.";
        if (adapter.FileText(directory, plan, plan.TargetHead, path) is not null) return "the target branch already holds that release's documentation set.";
        try
        {
            using JsonDocument document = JsonDocument.Parse(manifest);
            if (document.RootElement.ValueKind != JsonValueKind.Object || ChangeText(document.RootElement, "format") != Vericairn.Runtime.Release.ReleaseFlow.DocumentationManifest
                || ChangeText(document.RootElement, "version") != version) return "the push's manifest is not that release's documentation set.";
        }
        catch (JsonException)
        {
            return "the push's manifest is not that release's documentation set.";
        }
        // The messages and the paths are read separately, each within its own bound, so either one's failure is named for what it is.
        IReadOnlyList<PushedCommit>? commits = adapter.CommitMessages(directory, plan);
        if (commits is null || commits.Any(c => c is null || c.Message is null || !Patterns.Commit.IsMatch(c.Commit)))
            return "the messages of the commits it carries could not be read.";
        IReadOnlyDictionary<string, IReadOnlyList<string>>? paths = adapter.ChangedPaths(directory, plan);
        if (paths is null || paths.Count != commits.Count || commits.Any(c => !paths.ContainsKey(c.Commit) || paths[c.Commit] is null))
            return "the paths its commits change could not be read.";
        bool versioned = false;
        foreach (PushedCommit commit in commits)
        {
            if (held.Any(h => DisclosureHolds.IsHeldFix(h, commit.Message))) continue;
            if (paths[commit.Commit].Any(p => !DocumentationPath(p) && p != BuildProperties))
                return $"commit `{commit.Commit}` changes a path outside the documentation set and is not a held fix of that release.";
            versioned |= paths[commit.Commit].Contains(BuildProperties, StringComparer.Ordinal);
        }
        if (versioned && !VersionOnly(adapter.FileText(directory, plan, plan.Head, BuildProperties), adapter.FileText(directory, plan, plan.TargetHead, BuildProperties)))
            return $"its {BuildProperties} differs from the target branch's in more than the version.";
        return null;
    }

    // Where a software product's release keeps its documentation sets, one directory per version (the release flow's docs-set step).
    private const string DocumentationSetDirectory = "docs/releases/";

    // The MSBuild file every project imports, where the release flow sets the new version (VersionPrefix).
    private const string BuildProperties = "Directory.Build.props";

    // A path a documentation set's pull request changes that cannot carry code into the build: a Markdown, JSON or plain-text file
    // under docs/, outside any hidden directory and other than a global.json, and the root's README.md and llms.txt.
    private static bool DocumentationPath(string path)
    {
        if (path is "README.md" or "llms.txt") return true;
        if (!path.StartsWith("docs/", StringComparison.Ordinal) || !Patterns.RelativePath.IsMatch(path)) return false;
        string[] segments = path.Split('/');
        string name = segments[^1];
        return !segments.Any(s => s.StartsWith('.')) && !name.Equals("global.json", StringComparison.OrdinalIgnoreCase)
            && (name.EndsWith(".md", StringComparison.Ordinal) || name.EndsWith(".json", StringComparison.Ordinal) || name.EndsWith(".txt", StringComparison.Ordinal));
    }

    // Whether Directory.Build.props at the push's head differs from the target branch's only in the VersionPrefix element's value: the
    // same lines in the same order, but for one line each that holds that element alone. A file missing on either side differs.
    private static bool VersionOnly(string? head, string? target)
    {
        if (head is null || target is null) return false;
        string[] next = head.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'), prior = target.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (next.Length != prior.Length) return false;
        int changed = 0;
        for (int i = 0; i < next.Length; i++)
        {
            if (next[i] == prior[i]) continue;
            if (!VersionLine().IsMatch(next[i]) || !VersionLine().IsMatch(prior[i]) || ++changed > 1
                || next[i][..next[i].IndexOf('<', StringComparison.Ordinal)] != prior[i][..prior[i].IndexOf('<', StringComparison.Ordinal)]) return false;
        }
        return true;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[ \t]*<VersionPrefix>(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)</VersionPrefix>$")]
    private static partial System.Text.RegularExpressions.Regex VersionLine();

    /// <summary>Opens only from a recorded successful push of the same repository, branch and exact head.</summary>
    public ChangeResponse ChangesOpen(ChangesOpenRequest request) => ChangesOpen(request, stoppedOperation: null);

    private ChangeResponse ChangesOpen(ChangesOpenRequest request, string? stoppedOperation, OperatorCommit? operatorCommit = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        using IDisposable counted = SessionAction("changes open", PresencePlan(request.By, () => OpenPresence("branch " + request.Branch)),
            ChangeSession("changes open", request.Product, request.Repository, request.Head, stoppedOperation, new("change-open", request.Branch, null, null, 3, [])));
        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 200 || request.Body is not { Length: <= 20000 })
            return ChangeProblem("An opening needs a title of at most 200 characters and a body of at most 20000.");
        byte[] openingPayload = JsonSerializer.SerializeToUtf8Bytes(new { request.Title, request.Body });
        return ChangeEffect(request.Product, request.Repository, request.By, "change-open", request.Branch, request.Head, request.Reconciliation, claim =>
        {
            BeforeDispatch(claim, "finding the scanned push of the head to open");
            lock (gate)
            {
                RecordEnvelope? push = ScannedPush(claim, request.Branch, request.Head);
                if (push is null)
                    throw new ProviderRefusedException("No successful scanned push is recorded for this repository, branch and exact head.");
                OperatorCommit? authored = operatorCommit is not null && request.Title == operatorCommit.Title && request.Body == operatorCommit.Body
                    ? operatorCommit : null;
                claim.ExposureInputs = ChangeCommitInputs(claim, request.Branch, ChangeText(push.Body.GetProperty("target"), "targetHead"), operatorCommit: authored);
            }
            claim.Body["target"]!["contentHash"] = ContentHash.Sha256(openingPayload);
            PresenceEffectAhead();
            DispatchChange(claim);
            claim.EffectMayHaveStarted = true;
            ClientOperationActivity.Report("opening the pull request, within the host's own bound");
            ChangeReceipt receipt = claim.Configuration.Provider.Open(claim.Configuration.Destination, request.Branch,
                claim.Configuration.Target, request.Head, request.Title, request.Body);
            if (receipt.PullRequest is null) throw new ProviderUncertainException("The opening has no confirmed pull-request identity.");
            claim.Body["target"]!["pullRequest"] = receipt.PullRequest;
            FinishChange(claim, "observed-success", "The host confirmed the opened pull request at the requested head.");
            return ChangeAnswer(claim, true, "The opening and its receipt are recorded.");
        }, openingPayload: openingPayload, stoppedOperation: stoppedOperation, operatorCommit: operatorCommit);
    }

    /// <summary>Records an exact-head observation, refuses every unmet check, merges with a head pin, then records the target run.</summary>
    public ChangeResponse ChangesMerge(ChangesMergeRequest request) => ChangesMerge(request, stoppedOperation: null);

    private ChangeResponse ChangesMerge(ChangesMergeRequest request, string? stoppedOperation, OperatorCommit? operatorCommit = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        bool callerAudits = operatorCommit is not null;
        using IDisposable counted = SessionAction("changes merge", PresencePlan(request.By, () => MergePresence("pull request " + request.PullRequest)),
            ChangeSession("changes merge", request.Product, request.Repository, request.Head, stoppedOperation, new("change-merge", null, request.PullRequest, null, 3, [("pull-request", 3, true), ("target-run", 3, true)])));
        return ChangeEffect(request.Product, request.Repository, request.By, "change-merge", request.PullRequest, request.Head, request.Reconciliation, claim =>
        {
            if (claim.Configuration.Required.Count == 0) throw new ProviderRefusedException("No required checks are declared on the product.");
            ICheckedChangeCheckPolicy checkPolicy = CheckedChangeFacade.ResolveCheckPolicy(Providers, claim.Configuration.Declaration, claim.Configuration.Provider)
                ?? throw new ProviderRefusedException("The installed Domain Pack does not supply the checked merge policy.");
            checkPolicy.RequireDeclaration(claim.Configuration.Declaration);
            RecordCheckRelaxation(claim.Configuration, claim.Body);
            BeforeDispatch(claim, "observing the pull request and its checks before the merge");
            // A retry keeps the route its earlier attempt recorded: a merge pinned to the merge queue goes through it again.
            bool pinnedToQueue = QueuedMerge(claim.Body);
            MergeQueueObservation? queue = null;
            IReadOnlyList<string> refused = [];
            string? confirmedMergeCommit = null;
            PullRequestObservation? pull = ObserveChange(claim, "pull-request", observation =>
            {
                PullRequestObservation? value = claim.Configuration.Provider.Observe(claim.Configuration.Destination, request.PullRequest);
                if (value is null)
                {
                    claim.Body["checks"] = new JsonArray();
                    return null;
                }
                StorePullObservation(observation, value);
                // The same observation records whether the target branch requires a merge queue, and the pull request's place in it.
                queue = claim.Configuration.Provider.ObserveQueue(claim.Configuration.Destination, value.Number);
                StoreQueueObservation(observation, queue);
                IReadOnlyList<ChangeCheck> headChecks = checkPolicy.FilterHeadChecks(claim.Configuration.Declaration,
                    request.Head, value.Checks, queue is { Required: true });
                claim.Body["checks"] = JsonSerializer.SerializeToNode(headChecks, ChangeJson);
                refused = checkPolicy.RefuseHead(claim.Configuration.Declaration, request.Head, headChecks, value.Complete);
                // A retry can confirm the queue's earlier landing at the pinned head. Carry the dispatch approval before signing that observation.
                if (pinnedToQueue && value is { Complete: true, State: "merged" } && value.Number == request.PullRequest
                    && value.Head == request.Head && value.Target == claim.Configuration.Target
                    && value.MergeCommit is not null && Patterns.Commit.IsMatch(value.MergeCommit) && refused.Count == 0)
                {
                    RestorePriorMergeEvidence(claim);
                    CarryTrailerReplacements(claim.Body["evidence"]!.AsArray(), observation.Body);
                    confirmedMergeCommit = value.MergeCommit;
                }
                return value;
            }, out RecordWritten observed);
            if (confirmedMergeCommit is not null) return RecordQueuedMerge(claim, confirmedMergeCommit, callerAudits);
            if (pull is null || pull.Number != request.PullRequest || pull.Head != request.Head || pull.Target != claim.Configuration.Target || pull.State != "open")
                throw new ProviderRefusedException(pinnedToQueue && pull?.State == "merged"
                    ? "The pull request is already merged; observe the original merge with vericairn changes observe --operation " + claim.Written.Id + ", which records the queue's outcome."
                    : "The pull request is absent, closed, targets another branch or its head moved.");
            if (refused.Count > 0) throw new ProviderRefusedException(string.Join(" ", refused));
            BeforeDispatch(claim, "checking the merge's scanned push and message");
            if (!WholeQueue(queue))
                throw new ProviderRefusedException("Whether the target branch requires a merge queue could not be observed completely; nothing was merged.");
            if (queue.Required && claim.Body["target"]!["mergeQueue"]?.GetValue<string>() == "none")
                throw new ProviderRefusedException("The target now requires a merge queue, and the stopped intent pins a direct merge.");
            if (checkPolicy.ValidateTarget(claim.Configuration, queue.Required) is { } rulesEvidence)
                AddChangeEvidence(claim.Body, rulesEvidence);
            // Every merged head rests on a complete checked push of exactly that head, which scanned and checked every commit it carries
            // that the target does not hold, even when its pull request was opened elsewhere (FIX-154).
            lock (gate)
            {
                if (operatorCommit is not null && (pull.Branch != operatorCommit.Branch
                    || pull.Title != operatorCommit.Title || pull.Body != operatorCommit.Body)
                    && LatestOperatorReview(session.Load(), claim.Configuration, claim.By, new(operatorCommit)) is not null)
                    throw new ProviderRefusedException("The pull request no longer matches the reviewed operator action's opening. Nothing was merged.");

                RecordEnvelope? push = ScannedPush(claim, pull.Branch, request.Head, complete: true);
                if (push is null)
                {
                    const string coverage = "No complete checked push of this exact head to the pull request's branch is recorded. "
                        + "Checked merge requires recorded scan coverage for every incoming commit the target does not hold.";
                    string route = operatorCommit is not null
                        ? " Rerun the original checked operator record command to establish that coverage."
                        : " If this head belongs to a checked operator record action, rerun its original operator record command. "
                            + "Other standalone pushes remain held in 0.9.7.";
                    throw new ProviderRefusedException(coverage + route);
                }
                CarryCoveringTrailerReplacements(session.Load(), push, claim.Body);
                claim.MergeTargetHead = pull.TargetHead is { } observedHead && Patterns.Commit.IsMatch(observedHead) ? observedHead : null;
                if (claim.MergeTargetHead != claim.Head)
                {
                    string? targetHead = claim.MergeTargetHead ?? ChangeText(push.Body.GetProperty("target"), "targetHead");
                    // The host can use the PR title and body in its merge commit. Only the runtime's own
                    // opening text can accompany an operator-commit proof through this path.
                    OperatorCommit? authored = operatorCommit is not null && pull.Title == operatorCommit.Title && pull.Body == operatorCommit.Body
                        ? operatorCommit : null;
                    claim.ExposureInputs = ChangeCommitInputs(claim, pull.Branch, targetHead, operatorCommit: authored);
                    if (claim.MergeTargetHead is not null)
                        claim.ExposureInputs ??= new OutwardEffectInputs { Repository = claim.Configuration.Repository, Commits = [claim.Head] };
                }
            }
            (string? message, string? warned) = CheckMergeMessage(claim, pull, queue.Required || pinnedToQueue);
            claim.Body["target"]!["pullRequest"] = pull.Number;
            claim.Body["target"]!["branch"] = pull.Branch;
            claim.Body["evidence"]!.AsArray().Add(new JsonObject { ["summary"] = "Checks observed before merge.", ["hash"] = observed.Hash, ["location"] = observed.Path });
            if ((queue.Required || pinnedToQueue) && checkPolicy.QueueEvidence(claim.Configuration, pull, claim.MergeTargetHead) is { } workflowEvidence)
                AddChangeEvidence(claim.Body, workflowEvidence);
            if (queue.Required || pinnedToQueue)
            {
                if (!queue.Required)
                    throw new ProviderRefusedException("This merge was recorded through the target branch's merge queue, which the branch no longer requires; nothing was merged. Push a new head to merge it directly.");
                if (queue.State is "queued" or "unmergeable")
                    throw new ProviderRefusedException("The pull request is already in the merge queue, enqueued outside this operation; nothing was requested.");
                ChangeResponse enqueued = EnqueueChange(claim, pull.Number, callerAudits);
                return warned is null ? enqueued : enqueued with { Message = enqueued.Message + " " + warned };
            }
            PresenceEffectAhead();
            DispatchChange(claim);
            claim.EffectMayHaveStarted = true;
            ClientOperationActivity.Report("merging the pinned head, within the host's own bound");
            // Where the estate checks commit messages, the merge commit is created with exactly the message checked (CODE-81).
            ChangeReceipt receipt = message is null ? claim.Configuration.Provider.Merge(claim.Configuration.Destination, pull.Number, request.Head)
                : claim.Configuration.Provider.Merge(claim.Configuration.Destination, pull.Number, request.Head, message);
            if (receipt.PullRequest != pull.Number || receipt.MergeCommit is null || !Patterns.Commit.IsMatch(receipt.MergeCommit)
                || !MergeReceiptMatchesTarget(claim, pull.Number, receipt))
                throw new ProviderUncertainException("The merge was requested but its exact merge commit on the requested target was not confirmed.");
            claim.Body["target"]!["mergeCommit"] = receipt.MergeCommit;
            FinishChange(claim, "observed-success", "The host confirmed the merge of the pinned head.");
            ChangeResponse merged = ObserveChangeTarget(claim, receipt.MergeCommit, callerAudits);
            return warned is null ? merged : merged with { Message = merged.Message + " " + warned };
        }, stoppedOperation: stoppedOperation, operatorCommit: operatorCommit);
    }

    private static bool MergeReceiptMatchesTarget(ChangeClaim claim, string number, ChangeReceipt receipt)
    {
        ChangeConfiguration configuration = claim.Configuration;
        if (receipt.Target is not null) return receipt.Target == configuration.Target;
        // An older provider can return the commit alone. Reconcile it against the exact landing before signing success.
        try
        {
            PullRequestObservation? observed = configuration.Provider.ObserveOutcome(configuration.Destination, number);
            return MergeLanding(observed, number, claim.Head, configuration.Target) == receipt.MergeCommit;
        }
        catch (ProviderRefusedException exception)
        {
            throw new ProviderUncertainException("The merge was requested but its target could not be confirmed.", exception);
        }
    }

    // CODE-81: the message of the merge commit this merge would create is matched against the estate's blocked terms at the estate's
    // level before anything is merged. The trailer lines the estate requires apply to the commits a push carries, not to the merge commit
    // the host creates. Returns the message to merge with, null where the estate checks no commit message, and the warning, if any.
    private (string? Message, string? Warned) CheckMergeMessage(ChangeClaim claim, PullRequestObservation pull, bool queued)
    {
        var (_, settings, relaxations) = PrepareMessageJudgment(claim);
        if (settings.Lists.IsEmpty) return (null, null);
        if (queued && (pull.Title is null || pull.Body is null))
            throw new ProviderRefusedException("The estate checks commit messages, and the pull request's title and description, which the merge queue's merge commit may carry, could not be observed; nothing was merged.");
        // As the host composes a merge commit's message: a title naming the pull request and its branch, then the pull request's title.
        string message = $"Merge pull request #{pull.Number} from {claim.Configuration.Destination.Split('/')[0]}/{pull.Branch}"
            + (string.IsNullOrEmpty(pull.Title) ? string.Empty : "\n\n" + pull.Title);
        // A merge queue cannot be given the message: where the repository's setting adds the pull request's description, its merge commit
        // carries that too, so the description is checked with the message before the change is enqueued.
        string checkedText = queued && pull.Body!.Length > 0 ? message + "\n\n" + pull.Body : message;
        (CommitMessages.Finding? refusal, IReadOnlyList<CommitMessages.Finding> warnings) =
            CommitMessages.Check(settings, [("The merge commit of pull request " + pull.Number, checkedText)], trailers: false);
        if (refusal is not null)
            throw new ProviderRefusedException(CommitMessages.Describe(refusal) + (queued ? " Nothing was merged; reword the pull request's title or description and merge again." : " Nothing was merged; retitle the pull request and merge again."));
        string? warned = MessageWarning(claim.Configuration.Declaration.Key, settings, relaxations, warnings);
        claim.Body["evidence"]!.AsArray().Add(new JsonObject
        {
            ["summary"] = (queued ? "The message the merge queue composes for this change's merge commit, with the pull request's description it may add, was checked" : "The proposed merge commit's exact message was checked")
                + " against the estate's blocked terms" + (warned is null ? "; none was refused." : ". " + warned),
        });
        return (message, RecordWarningRelaxations(claim, settings, relaxations, warned));
    }

    /// <summary>
    /// Enqueues a checked pull request into its target branch's required merge queue (CODE-71), under the same authority, checks and
    /// scanned push a direct merge needs: the merge records the queue as its route, its dispatch is the enqueue request at the pinned
    /// head, and an observation confirms the pull request's place in the queue before the merge waits there. The queue merges it later;
    /// <see cref="ChangesObserve"/> records the outcome against the same merge.
    /// </summary>
    private ChangeResponse EnqueueChange(ChangeClaim claim, string number, bool callerAudits)
    {
        claim.Body["target"]!["mergeQueue"] = "required";
        string key = OperationKey(EstateServiceValues.Element(claim.Body));
        RevisePresence(claim.By, [OperationSignature("change-merge", "dispatched", key), .. ObservationPresence(key, "pull-request")],
            "the target branch requires its merge queue, so the change is enqueued and its place in the queue observed");
        PresenceEffectAhead();
        DispatchChange(claim);
        claim.EffectMayHaveStarted = true;
        ClientOperationActivity.Report("enqueuing the pinned head, within the host's own bound");
        ChangeReceipt receipt = claim.Configuration.Provider.Enqueue(claim.Configuration.Destination, number, claim.Head);
        if (receipt.PullRequest != number) throw new ProviderUncertainException("The enqueue was requested but its pull request was not confirmed.");
        return ObserveQueuedMerge(claim, callerAudits);
    }

    /// <summary>Whether a merge operation's body records the target branch's merge queue as its route (CODE-71).</summary>
    private static bool QueuedMerge(JsonObject body) => body["target"]?["mergeQueue"]?.GetValue<string>() == "required";

    /// <summary>Whether a recorded merge operation went through the target branch's merge queue (CODE-71).</summary>
    private static bool QueuedMerge(RecordEnvelope merge) =>
        merge.Body.TryGetProperty("target", out JsonElement target) && ChangeText(target, "mergeQueue") == "required";

    /// <summary>
    /// Observes a queued merge's place in the merge queue and then its pull request, in one recorded observation, and records the outcome
    /// against the merge (CODE-71): merged at a commit, then that commit's target run; still queued at the pinned head, waiting; a known
    /// failure only on the host's positive evidence about this attempt (still listed as unmergeable at the pinned head, a removal the host
    /// dates after this attempt's dispatch, the pull request closed or its head moved); anything else, such as an entry gone with no such
    /// removal while the pull request does not yet read merged, stays uncertain and is never retried before it is reconciled.
    /// </summary>
    private ChangeResponse ObserveQueuedMerge(ChangeClaim claim, bool callerAudits = false)
    {
        string number = claim.Body["target"]!["pullRequest"]!.GetValue<string>();
        MergeQueueObservation? queue = null;
        string? mergeCommit = null;
        PullRequestObservation? pull = ObserveChange(claim, "pull-request", observation =>
        {
            // The queue is read first: a merge between the two reads then shows as merged, never as an open change out of the queue.
            try { queue = claim.Configuration.Provider.ObserveQueue(claim.Configuration.Destination, number); }
            catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException or IOException or UnauthorizedAccessException)
            {
                // Even if the queue position is unavailable, the pull request can establish a completed merge.
            }
            PullRequestObservation? value = claim.Configuration.Provider.ObserveOutcome(claim.Configuration.Destination, number);
            if (value is not null) StorePullObservation(observation, value);
            StoreQueueObservation(observation, queue);
            mergeCommit = MergeLanding(value, number, claim.Head, claim.Configuration.Target);
            if (mergeCommit is not null)
            {
                RestorePriorMergeEvidence(claim);
                CarryTrailerReplacements(claim.Body["evidence"]!.AsArray(), observation.Body);
            }
            return value;
        }, out RecordWritten observation);
        string key = OperationKey(EstateServiceValues.Element(claim.Body));
        if (mergeCommit is not null) return RecordQueuedMerge(claim, mergeCommit, callerAudits);
        bool complete = pull is { Complete: true } && pull.Number == number && pull.Target == claim.Configuration.Target && WholeQueue(queue);
        bool open = complete && pull!.State == "open";
        bool atHead = open && pull!.Head == claim.Head && queue!.Head == claim.Head;
        if (atHead && queue!.State == "queued")
        {
            // An enqueue whose receipt was lost is confirmed by its place in the queue, under its original identity.
            if (claim.Status is "not-started" or "uncertain")
            {
                ExpectPresence(claim.By, [OperationSignature("change-merge", "dispatched", key)], "the change was observed in the merge queue, so its enqueue is recorded as dispatched");
                claim.Body["dispatchedAt"] ??= Now();
                claim.Body["reconciliation"] = "The change was observed in the merge queue at its pinned head under its original identity.";
                SaveChange(claim, "dispatched");
            }
            return ChangeAnswer(claim, false, "The change waits in the target branch's merge queue at the pinned head; observe this operation again for the queue's outcome.")
                with { Observation = observation, CheckStatus = "queued" };
        }
        // Only the host's positive evidence about this attempt settles it unmerged.
        string? evidence = !complete ? null
            : pull!.State == "closed" ? "The pull request was closed without its merge; nothing was merged."
            : open && pull!.Head != claim.Head ? "The pull request's head moved from the pinned head, so the queue cannot merge it; nothing was merged."
            : atHead && queue!.State == "unmergeable" ? "The merge queue found the change could not merge" + Because(queue.Reason)
            : open && queue!.State is "failed" or "removed" && queue.RemovedAt is { } removedAt && DispatchedBefore(claim, removedAt)
                ? (queue.State == "failed" ? "The merge queue took the change out unmerged for a failure" : "The change was removed from the merge queue unmerged") + Because(queue.Reason)
            : null;
        if (evidence is not null && claim.Status is "dispatched" or "uncertain")
        {
            ExpectPresence(claim.By, [OperationSignature("change-merge", "known-failure", key)], "the host shows the change was not merged, so its known failure is recorded");
            FinishChange(claim, "known-failure", evidence);
            return ChangeAnswer(claim, false, evidence + " Resolve the cause, then retry the merge with --reconciliation; if the change may still have merged, observe this operation first.")
                with { Observation = observation };
        }
        if (claim.Status == "dispatched")
        {
            ExpectPresence(claim.By, [OperationSignature("change-merge", "uncertain", key)], "the change's merge is not confirmed in the queue or on the pull request, so the merge is recorded as uncertain");
            FinishChange(claim, "uncertain", "The change is not confirmed in the merge queue and its pull request is not seen merged; observe it again before any retry.");
        }
        return ChangeAnswer(claim, false, "The queued merge remains unconfirmed; observe this operation again and do not retry.") with { Observation = observation, CheckStatus = "uncertain" };

        static string Because(string? reason) => QueueReason(reason) is string token ? " (" + token + ")." : ".";
    }

    private static string? MergeLanding(PullRequestObservation? pull, string number, string head, string target) =>
        pull is { Complete: true, State: "merged", MergeCommit: { } commit } && pull.Number == number
        && pull.Head == head && pull.Target == target && Patterns.Commit.IsMatch(commit) ? commit : null;

    // Records the merge queue's merge of the pinned head at its merge commit, then observes that commit's target run (CODE-71).
    private ChangeResponse RecordQueuedMerge(ChangeClaim claim, string mergeCommit, bool callerAudits)
    {
        string key = OperationKey(EstateServiceValues.Element(claim.Body));
        ExpectPresence(claim.By, claim.Status is "not-started" or "known-failure" or "canceled"
            ? [OperationSignature("change-merge", "uncertain", key), OperationSignature("change-merge", "observed-success", key)] : [OperationSignature("change-merge", "observed-success", key)],
            "the merge queue merged the change, so its outcome is recorded");
        if (claim.Status is "not-started" or "known-failure" or "canceled")
        {
            claim.Body["dispatchedAt"] ??= Now();
            claim.Body["reconciliation"] = "The queued merge was subsequently observed under its original identity.";
            FinishChange(claim, "uncertain", "Reconciliation of the earlier unconfirmed effect.");
        }
        claim.Body["target"]!["mergeCommit"] = mergeCommit;
        FinishChange(claim, "observed-success", "The merge queue merged the pinned head; the target branch moved to the commit its group's run tested.");
        ExpectPresence(claim.By, ObservationPresence(key, "target-run"), "the merge queue merged the change, so the target branch's run at the merge commit is observed");
        return ObserveChangeTarget(claim, mergeCommit, callerAudits);
    }

    // A confirmed landing carries the trailer approvals of its dispatch. An interrupted retry can also recover the
    // dispatch's check inventory if its own is unusable. Retry admission itself must check the head again.
    private void RestorePriorMergeEvidence(ChangeClaim claim)
    {
        bool keepChecks = claim.Status is not ("known-failure" or "canceled") && claim.Body["checks"] is JsonArray inventory
            && ChangeOperationRules.PassingMergeChecks(claim.Head, claim.Configuration.Required, JsonSerializer.SerializeToElement(inventory));
        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope current = model.ById[claim.Written.Id];
            RecordEnvelope? dispatch = ChangeOperationRules.LastMergeDispatch(model, current);
            if (dispatch is null || !dispatch.Body.TryGetProperty("checks", out JsonElement dispatched)
                || !ChangeOperationRules.PassingMergeChecks(claim.Head, claim.Configuration.Required, dispatched)) return;
            JsonArray dispatchEvidence = JsonNode.Parse(dispatch.Body.GetProperty("evidence").GetRawText())!.AsArray();
            if (keepChecks)
            {
                CarryTrailerReplacements(dispatchEvidence, claim.Body);
                return;
            }
            claim.Body["checks"] = JsonNode.Parse(dispatched.GetRawText());
            JsonArray evidence = claim.Body["evidence"]!.AsArray();
            foreach (JsonNode? item in dispatchEvidence)
                if (!evidence.Any(recorded => JsonNode.DeepEquals(recorded, item))) evidence.Add(item?.DeepClone());
        }
    }

    // Whether the host dates a removal after this attempt's dispatch, recorded before the enqueue was requested.
    private static bool DispatchedBefore(ChangeClaim claim, DateTimeOffset removedAt) =>
        claim.Body["dispatchedAt"]?.GetValue<string>() is string dispatched
        && DateTimeOffset.TryParse(dispatched, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out DateTimeOffset at)
        && removedAt > at;

    /// <summary>
    /// Whether this attempt of a queued merge was seen in the merge queue at its pinned head: a recorded observation of its pull request,
    /// since the attempt began after the merge chain's latest known failure or cancellation, that found it queued there. Caller holds the gate.
    /// </summary>
    private static bool QueuedConfirmed(EstateModel model, ChangeClaim claim) =>
        model.ById.TryGetValue(claim.Written.Id, out RecordEnvelope? current) && QueuedConfirmed(model, current, claim.Head);

    /// <summary>As <see cref="QueuedConfirmed(EstateModel, ChangeClaim)"/>, for a recorded merge revision and its pinned head.</summary>
    private static bool QueuedConfirmed(EstateModel model, RecordEnvelope merge, string head)
    {
        IReadOnlyList<string> chain = model.Chain(merge);
        int start = 0;
        for (int i = 0; i < chain.Count; i++)
            if (model.ById.TryGetValue(chain[i], out RecordEnvelope? revision) && EstateModel.BodyString(revision, "status") is "known-failure" or "canceled") start = i + 1;
        HashSet<string> attempt = [.. chain.Skip(start)];
        return model.Current("operation").Any(o => EstateModel.BodyString(o, "action") == "change-observe" && EstateModel.BodyString(o, "status") == "observed-success"
            && o.Body.TryGetProperty("target", out JsonElement t) && ChangeText(t, "observation") == "pull-request"
            && attempt.Contains(ChangeText(t, "operation") ?? string.Empty) && ChangeText(t, "queue") == "queued" && ChangeText(t, "queueHead") == head
            && ChangeText(t, "observedHead") == head && ChangeText(t, "state") == "open");
    }

    // The merge queue's facts beside a pull-request observation (CODE-71): whether the target branch requires it, the pull request's
    // place in it, the pull request's own head read with that place, the queue's group commit, and the host's latest removal, each a
    // target fact of that observation.
    private static void StoreQueueObservation(ChangeClaim claim, MergeQueueObservation? queue)
    {
        JsonObject target = claim.Body["target"]!.AsObject();
        if (queue is null)
        {
            target["complete"] = "false";
            return;
        }
        target["mergeQueue"] = queue.Required ? "required" : "none";
        target["queue"] = MergeQueueObservation.States.Contains(queue.State) ? queue.State : "unknown";
        if (queue.Head is not null && Patterns.Commit.IsMatch(queue.Head)) target["queueHead"] = queue.Head;
        if (queue.Group is not null && Patterns.Commit.IsMatch(queue.Group)) target["queueGroup"] = queue.Group;
        if (QueueReason(queue.Reason) is string reason) target["queueReason"] = reason;
        if (queue.RemovedAt is { } removedAt) target["queueRemovedAt"] = RecordParser.FormatTimestamp(removedAt);
        if (!WholeQueue(queue)) target["complete"] = "false";
    }

    // A complete queue observation in a known state, whose commits, when it names them, are exact.
    private static bool WholeQueue([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] MergeQueueObservation? queue) => queue is { Complete: true }
        && MergeQueueObservation.States.Contains(queue.State) && (queue.Head is null || Patterns.Commit.IsMatch(queue.Head))
        && (queue.Group is null || Patterns.Commit.IsMatch(queue.Group));

    // A host's removal reason enters a record only as a short upper-case token, never as free text.
    private static string? QueueReason(string? reason) => reason is { Length: > 0 and <= 64 } && reason.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_') && char.IsAsciiLetterUpper(reason[0]) ? reason : null;

    // A recorded push, observed at the remote after its scan of exactly the pushed commits passed, and, where asked, complete against the
    // declaration's current target: its scan began at the merge base or at an earlier complete push of the branch (FIX-154). Caller holds the gate.
    private RecordEnvelope? ScannedPush(ChangeClaim claim, string? branch, string head, bool complete = false)
    {
        EstateModel model = session.Load();
        return model.Current("operation").LastOrDefault(o => EstateModel.BodyString(o, "action") == "change-push"
            && EstateModel.BodyString(o, "status") == "observed-success" && o.Body.TryGetProperty("target", out JsonElement t)
            && ChangeText(t, "repository") == claim.Configuration.Repository.Id && ChangeText(t, "branch") == branch
            && ChangeText(t, "head") == head && ChangeText(t, "destination") == claim.Configuration.Destination
            && (!complete || PushCoverage.Complete(model, o, claim.Configuration.Target)));
    }

    internal IReadOnlyList<PushCoverage.Covered> PushBases(ChangeConfiguration configuration, string branch, string? kept)
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            // An existing retry keeps its recorded scan basis independently of eligibility for an outward observation.
            Func<RecordEnvelope, bool>? verifyHandoff = kept is null && PushHandoffRequired(configuration) ? VerifyChangeHandoffs(model) : null;
            IReadOnlyList<PushCoverage.Covered> covered = PushCoverage.Covering(model, configuration.Repository.Id,
                configuration.Destination, branch, configuration.Target, verifyHandoff);
            return kept is null ? covered : [.. covered.Where(candidate => candidate.Operation == kept)];
        }
    }

    private bool PushHandoffRequired(ChangeConfiguration configuration) =>
        CheckedChangeFacade.ResolveCheckPolicy(Providers, configuration.Declaration, configuration.Provider)
            ?.RequiresPushHandoff(configuration.Declaration) == true;

    private Func<RecordEnvelope, bool> VerifyChangeHandoffs(EstateModel model)
    {
        var journal = new EffectDispatchJournal(session);
        return push => PushCoverage.HandedOffRange(model, push, journal.HasHandoff);
    }

    private static string ResolveEffectEndpoint<TAdapter>(TAdapter adapter, string endpoint) =>
        adapter is IEffectHandoffProvider<TAdapter> boundary ? boundary.ResolveEndpoint(endpoint) : endpoint;

    private OutwardEffectInputs? ChangeCommitInputs(ChangeClaim claim, string branch, string? targetHead, string? remoteHead = null,
        OperatorCommit? operatorCommit = null)
    {
        if (operatorCommit is not null && operatorCommit.Head == claim.Head && operatorCommit.Branch == branch
            && operatorCommit.RepositoryHash == claim.Configuration.Repository.ComputedHash)
        {
            claim.OperatorCommit = operatorCommit;
            // An exact parent already on the target proves the entire incoming series without a history adapter.
            if (operatorCommit.RuntimeMetadata && targetHead == operatorCommit.Parent)
                return new() { Repository = claim.Configuration.Repository, Commits = [claim.Head], ExactOperatorCommitDelta = true };
        }

        if (Providers.CheckedChanges is { } collector)
            return collector.CollectInputs(this, claim.Configuration.Repository, () => ChangeClone(claim.Configuration),
                JsonSerializer.SerializeToElement(new { head = claim.Head, branch, target = claim.Configuration.Target, targetHead, remoteHead }));

        // An embedded host with a history adapter but no pack cannot prove that the effect carries no uncovered material.
        return Providers.Workspaces.Count != 0
            ? new() { Repository = claim.Configuration.Repository, Commits = [claim.Head] } : null;
    }

    // The identity a change's effect is reconciled under. A head whose recorded push of the branch was not complete, as a push before
    // 0.9.4 whose scan began at a remote head no checked push left, is pushed again under an identity of its own beside that push, so
    // its scan covers every commit the target does not hold and the merge gate can accept it (FIX-154). Caller holds the gate.
    private static string ChangeIdentity(EstateModel model, ChangeConfiguration configuration, string action, string name, string head, bool legacyOnly = false)
    {
        string identity = BaseChangeIdentity(configuration, action, name, head, legacyOnly);
        if (!legacyOnly && configuration.Declaration.IsLegacy && !model.Current("operation").Any(o => EstateModel.BodyString(o, "identity") == identity))
        {
            string legacy = BaseChangeIdentity(configuration, action, name, head, legacy: true);
            if (model.Current("operation").Any(o => EstateModel.BodyString(o, "identity") == legacy)) identity = legacy;
        }
        if (action != "change-push") return identity;
        RecordEnvelope? prior = model.Current("operation").FirstOrDefault(o => EstateModel.BodyString(o, "identity") == identity);
        return prior is not null && EstateModel.BodyString(prior, "status") == "observed-success" && !PushCoverage.Complete(model, prior, configuration.Target)
            ? identity + ":after:" + prior.Id : identity;
    }

    private static string BaseChangeIdentity(ChangeConfiguration configuration, string action, string name, string head, bool legacy = false)
    {
        string hash = legacy ? configuration.Product.ComputedHash : configuration.Declaration.Hash;
        return $"{configuration.Provider.Provider}:{configuration.Repository.Id}:{action}:{name}:{head}:{hash[7..]}";
    }

    /// <summary>Observes an original change or acts on its stopped intent under its recorded pins.</summary>
    public ChangeResponse ChangesObserve(ChangesObserveRequest request) => ObserveChangeOperation(request);

    private ChangeResponse ObserveChangeOperation(ChangesObserveRequest request, Action<IReadOnlyList<ChangeCheck>>? judgeOpeningChecks = null,
        bool callerAudits = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Resume) return ResumeStoppedChange(request);
        using IDisposable counted = SessionAction("changes observe", PresencePlan(request.By, () =>
        {
            EstateModel model = session.Load();
            RecordEnvelope? named = Ulid.IsValid(request.Operation) && model.ById.TryGetValue(request.Operation, out RecordEnvelope? found) ? model.Latest(found) : null;
            if (named is null || !ChangeOperationRulesForRuntime(named)) return [];
            RecordEnvelope root = model.ById[model.Chain(named)[0]];
            bool observeFirst = OutwardExposure.IsStop(root) && DispositionOf(model, root).State == EffectState.PossibleDispatch;
            return request.Cancel is null || observeFirst ? ObservePresence(named)
                : [OperationSignature(EstateModel.BodyString(named, "action"), "canceled", OperationKey(named.Body))];
        }), Ulid.IsValid(request.Operation) && request.Cancel is null ? ObserveSession(request.Operation) : null);
        ChangeClaim? claim = null;
        bool observeBeforeCancel = false;
        CheckedChangeObservation? statusRetry = null;
        try
        {
            if (ObserveRecordedAudit(request) is { } audit) return audit;
            lock (gate)
            {
                EstateModel model = session.Load();
                if (request.Cancel is not null && (!model.HasRole(request.By, Roles.Operator)
                    || string.IsNullOrWhiteSpace(request.Cancel) || request.Cancel.Length > 4000))
                    throw new ProviderRefusedException("Only the operator can cancel an intent, with a reason of at most 4000 characters.");
                if (!Ulid.IsValid(request.Operation) || !model.ById.TryGetValue(request.Operation, out RecordEnvelope? named) || !ChangeOperationRulesForRuntime(named))
                {
                    RequireChangeAuthority(model, request.By);
                    throw new ProviderRefusedException("Name a recorded push, opening or merge operation.");
                }
                RecordEnvelope current = model.Latest(named);
                RecordEnvelope first = model.ById[model.Chain(current)[0]];
                if (changeEffects.Contains(EstateModel.BodyString(current, "identity")!))
                    return ChangePriorRefusal(current, "The original effect is still in progress; observe it after it returns.");
                bool stopped = OutwardExposure.IsStop(first);
                bool reviewed = WantsExactEffectReview(first);
                EffectDisposition? disposition = stopped ? DispositionOf(model, first) : null;
                if (disposition is { Holds: true } && UnclassifiedEffectStop(first))
                    return ExactHeldChangeResponse(model, disposition);
                if (disposition is { Holds: true } && reviewed && request.Cancel is null
                    && (disposition.State != EffectState.PossibleDispatch || CheckedResumeFor(first) is null))
                    return HeldChangeResponse(model, first);
                RequireChangeAuthority(model, request.By);
                if (disposition?.State == EffectState.Superseded)
                {
                    if (request.Cancel is null) return HeldChangeResponse(model, disposition.Stop);
                    throw new ProviderRefusedException($"The stop was replaced. Name the current stop {disposition.Stop.Id} to cancel it.");
                }
                if (disposition is { Reconciliation: true } && (disposition.State != EffectState.PossibleDispatch
                    || reviewed && CheckedResumeFor(first) is null))
                    return reviewed ? ExactHeldChangeResponse(model, disposition) : ChangeDispositionResponse(disposition);
                observeBeforeCancel = request.Cancel is not null && disposition?.State == EffectState.PossibleDispatch;
                if (disposition is { } held && (held.Cancellable || held.State == EffectState.Canceled))
                {
                    if (request.Cancel is null) return HeldChangeResponse(model, first);
                    RequireChangeStopOperator(model, request.By);
                    return CancelStoppedChange(held, request.By, request.Cancel);
                }
                ChangeConfiguration configuration = ChangeConfigurationForOperation(model, current);
                claim = new(configuration, request.By, JsonNode.Parse(current.Body.GetRawText())!.AsObject(),
                    new(current.ExpectedPath, current.Id, current.ComputedHash));
                changeEffects.Add(claim.Identity);
            }

            // From 0.9.6 (FIX-204) an observation stopped by its deadline stops only before it observes the host, saying what it recorded;
            // the same command observes it again.
            ClientOperationActivity.Wrote(claim.Written.Id, ChangeStopStep(claim));
            if (ClientOperationActivity.StopRequested && request.Cancel is null) return ObservationDeadlineStop(claim, bridged: false);

            // A queued merge whose place in the merge queue was confirmed waits there as dispatched; the queue's outcome settles it (CODE-71).
            bool waiting = claim.Status == "dispatched" && claim.Action == "change-merge" && QueuedMerge(claim.Body) && request.Cancel is null;
            if (waiting) lock (gate) waiting = QueuedConfirmed(session.Load(), claim);
            bool bridged = claim.Status is "not-started" or "dispatched" && !waiting;
            if (bridged)
            {
                ExpectPresence(request.By, [OperationSignature(claim.Action, "uncertain", OperationKey(EstateServiceValues.Element(claim.Body)))], "the original intent has no confirmed outcome, so it is recorded as uncertain first");
                FinishChange(claim, "uncertain", "The original intent has no confirmed outcome; reconcile it by observation before any retry.");
            }
            if (request.Cancel is not null && !observeBeforeCancel)
            {
                if (claim.Status is "observed-success" or "canceled")
                    return ChangeAnswer(claim, false, "A confirmed effect or an already canceled intent cannot be canceled again.");
                claim.Body["reconciliation"] = request.Cancel;
                FinishChange(claim, "canceled", "The operator explicitly reconciled the original intent as having had no effect.");
                return ChangeAnswer(claim, true, "The operator's no-effect reconciliation is recorded. A retry still requires fresh checks or a fresh scan.");
            }
            string action = claim.Action;
            if (action == "change-merge" && claim.Status == "observed-success" && claim.Body["target"]!["mergeCommit"] is JsonNode merged)
                return ObserveChangeTarget(claim, merged.GetValue<string>(), callerAudits);
            if (action == "change-merge" && QueuedMerge(claim.Body)) return ObserveQueuedMerge(claim, callerAudits);
            bool confirmed;
            Func<bool>? confirmRemoteHead = null;
            RecordWritten observation;
            if (ClientOperationActivity.StopRequested) return ObservationDeadlineStop(claim, bridged);
            if (action == "change-push")
            {
                if (claim.Status == "observed-success" && request.Cancel is null) statusRetry = PushObservation(claim);
                IPushAdapter adapter = Providers.PushAdapter ?? throw new ProviderRefusedException("No push adapter is registered.");
                string directory = ChangeClone(claim.Configuration);
                string branch = claim.Body["target"]!["branch"]!.GetValue<string>();
                string remote = ResolveEffectEndpoint(adapter, claim.Configuration.Provider.PushRemote(claim.Configuration.Destination));
                string? head = ObserveChange(claim, "push-head", observed =>
                {
                    JsonObject facts = observed.Body["target"]!.AsObject();
                    string? value = adapter.Observe(directory, remote, branch);
                    if (value is not null) facts["remoteObserved"] = value;
                    facts["state"] = value is null ? "absent" : "present";
                    return value;
                }, out observation);
                confirmed = head == claim.Head;
                if (confirmed) confirmRemoteHead = () => adapter.Observe(directory, remote, branch) == claim.Head;
            }
            else
            {
                string identity = claim.Body["target"]!["pullRequest"]?.GetValue<string>() ?? claim.Body["target"]!["branch"]!.GetValue<string>();
                string? landing = null;
                PullRequestObservation? pull = ObserveChange(claim, "pull-request", observed =>
                {
                    PullRequestObservation? value = action == "change-merge"
                        ? claim.Configuration.Provider.ObserveOutcome(claim.Configuration.Destination, identity)
                        : claim.Configuration.Provider.Observe(claim.Configuration.Destination, identity);
                    if (value is not null)
                    {
                        // Operator record polls an opening before it calls the checked merge.
                        ChangeConfiguration configuration = claim.Configuration;
                        IReadOnlyList<ChangeCheck> checks = action == "change-open"
                            ? CheckedChangeFacade.ResolveCheckPolicy(Providers, configuration.Declaration, configuration.Provider)
                                ?.FilterHeadChecks(configuration.Declaration, claim.Head, value.Checks, queued: false) ?? value.Checks
                            : value.Checks;
                        if (action == "change-open") judgeOpeningChecks?.Invoke(checks);
                        StorePullObservation(observed, value with { Checks = checks });
                    }
                    if (action == "change-merge")
                    {
                        landing = MergeLanding(value, identity, claim.Head, claim.Configuration.Target);
                        if (landing is not null)
                        {
                            RestorePriorMergeEvidence(claim);
                            CarryTrailerReplacements(claim.Body["evidence"]!.AsArray(), observed.Body);
                        }
                    }
                    return value;
                }, out observation);
                if (action == "change-merge")
                {
                    confirmed = landing is not null;
                    if (confirmed) claim.Body["target"]!["mergeCommit"] = landing;
                }
                else
                {
                    confirmed = pull is { Complete: true } && pull.Head == claim.Head && pull.Target == claim.Configuration.Target;
                    if (confirmed) claim.Body["target"]!["pullRequest"] = pull!.Number;
                }
            }
            if (confirmed && claim.Status != "observed-success")
            {
                if (action == "change-push") RecordPushObservationRequest(claim);
                string key = OperationKey(EstateServiceValues.Element(claim.Body));
                ExpectPresence(request.By, claim.Status is "not-started" or "known-failure" or "canceled"
                    ? [OperationSignature(action, "uncertain", key), OperationSignature(action, "observed-success", key)] : [OperationSignature(action, "observed-success", key)],
                    "the observation confirmed the original effect, so its outcome is recorded");
                // A crash may have left the initial intent current. Preserve uncertainty as the bridge to the observation.
                if (claim.Status is "not-started" or "known-failure" or "canceled")
                {
                    claim.Body["dispatchedAt"] ??= Now();
                    claim.Body["reconciliation"] = "The effect was subsequently observed under its original identity.";
                    FinishChange(claim, "uncertain", "Reconciliation of the earlier unconfirmed effect.");
                }
                FinishChange(claim, "observed-success", "The original effect was confirmed by a new recorded observation.");
            }
            if (confirmed && action == "change-merge")
            {
                ExpectPresence(request.By, ObservationPresence(OperationKey(EstateServiceValues.Element(claim.Body)), "target-run"), "the merge is confirmed, so the target branch's run at the merge commit is observed");
                return ObserveChangeTarget(claim, claim.Body["target"]!["mergeCommit"]!.GetValue<string>(), callerAudits);
            }
            if (observeBeforeCancel)
                return ChangeAnswer(claim, false, confirmed ? "The original effect was confirmed and cannot be canceled."
                    : "The observation did not establish that the original dispatch had no effect. The branch stays reserved for reconciliation.")
                    with { Observation = observation, CheckStatus = confirmed ? null : "uncertain" };
            string? statusWarning = confirmRemoteHead is null ? null : SendObservedPushEffect(claim, confirmRemoteHead);
            string message = confirmed ? "The original effect is confirmed." + statusWarning
                : statusRetry is not null ? "The remote branch is not at the head recorded for the push." + statusRetry.Warning
                : "The original effect remains unconfirmed; do not retry.";
            return ChangeAnswer(claim, confirmed, message)
                with { Observation = observation, CheckStatus = confirmed ? null : "uncertain" };
        }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException or ChangeWriteException or IOException or UnauthorizedAccessException)
        {
            if (claim is null) return ChangeProblem(exception is ProviderRefusedException ? exception.Message : "Observation could not be recorded.");
            string message = exception is ProviderRefusedException refusal ? refusal.SharedSummary ?? refusal.Message
                : "The observation is incomplete; the original outcome has not been changed.";
            if (statusRetry is not null) message += " The remote branch head could not be confirmed." + statusRetry.Warning;
            return ChangeAnswer(claim, false, message) with { CheckStatus = "uncertain" };
        }
        finally
        {
            if (claim is not null)
            {
                claim.InFlight?.Dispose();
                lock (gate) changeEffects.Remove(claim.Identity);
            }
        }
    }

    private ChangeResponse ChangeEffect(string product, string? repository, string by, string action, string name, string head, string? reconciliation,
        Func<ChangeClaim, ChangeResponse> effect, byte[]? openingPayload = null, string? stoppedOperation = null, OperatorCommit? operatorCommit = null)
    {
        ChangeClaim? claim = null;
        try
        {
            // From 0.9.6 (FIX-204): once the command's deadline has passed, as when an operator action reaches its next step late, no new
            // intent is recorded.
            if (ClientOperationActivity.StopRequested)
                return ChangeProblem(DeadlineStopCode, "The command's deadline passed before this change recorded its intent; nothing was recorded or dispatched. Run the same command again.");
            lock (gate)
            {
                RequireChangeAuthority(by);
                if (string.IsNullOrEmpty(head) || !Patterns.Commit.IsMatch(head) || string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.StartsWith('-'))
                    throw new ProviderRefusedException("An exact commit and an explicit branch or pull-request number are required.");
                EstateModel model = session.Load();
                RecordEnvelope? stopped = stoppedOperation is null ? null : FindStoppedChange(model, stoppedOperation);
                ChangeConfiguration configuration = stopped is null
                    ? ChangeConfigurationFor(model, product, repository, currentDeclaration: true)
                    : ChangeConfigurationForOperation(model, stopped);
                if (stopped is not null) RequireCurrentChangeDeclaration(model, configuration);
                // A push to the declared target would land commits with no merge gate; nothing relaxes this (FIX-154).
                if (action == "change-push" && string.Equals(name, configuration.Target, StringComparison.Ordinal))
                    return ChangeProblem(TargetPush, $"A checked push never goes to the declared target branch {configuration.Target} ({TargetPush}); push another branch, open its pull request and merge it with vericairn changes merge. Nothing was recorded or pushed.");
                if (preparingHeldChanges.Contains((configuration.Repository.Id, action, name)))
                    throw new ProviderRefusedException("The runtime is preparing a held effect. Wait for its recorded stop.");
                bool legacyStop = stopped is not null && !stopped.Body.GetProperty("target").TryGetProperty("declaration", out _);
                string identity = ChangeIdentity(model, configuration, action, name, head, legacyOnly: legacyStop);
                if (stopped is not null)
                {
                    if (OperatorReviewStop(stopped) && operatorCommit is null)
                        throw new ProviderRefusedException("Resume the original operator record command for this action review.");
                    claim = ClaimStoppedChange(model, configuration, by, identity, action, name, head, stopped.Id, openingPayload, reconciliation);
                }
                else
                {
                    RecordEnvelope? prior = model.Current("operation").FirstOrDefault(o => EstateModel.BodyString(o, "identity") == identity);
                    RecordEnvelope? first = prior is null ? null : model.ById[model.Chain(prior)[0]];
                    string? exposureIdentity = first is null ? null : identity + ":exposure:" + first.Id;
                    RecordEnvelope? held = first is not null && OutwardExposure.IsStop(first) ? first
                        : exposureIdentity is null ? null : model.OfType("operation").FirstOrDefault(o => OutwardExposure.IsStop(o)
                            && EstateModel.BodyString(o, "identity") == exposureIdentity);
                    if (held is not null)
                    {
                        RecordEnvelope latest = LatestChangeStop(model, identity, held);
                        return HeldChangeResponse(model, latest);
                    }
                    else
                    {
                        if (changeEffects.Contains(identity) && prior is not null)
                            return ChangePriorRefusal(prior, "This effect is already in progress; observe it after it returns.");
                        if (prior is not null && EstateModel.BodyString(prior, "status") == "known-failure" && string.IsNullOrWhiteSpace(reconciliation)
                            && model.OfType("operation").LastOrDefault(operation =>
                                MergeRangeStop(operation) && EstateModel.BodyString(operation, "identity")?.StartsWith(identity + ":range:", StringComparison.Ordinal) == true) is { } waiting)
                            return ChangeExposureStop(waiting);
                        if (prior is not null && (EstateModel.BodyString(prior, "status") is not ("known-failure" or "canceled") || string.IsNullOrWhiteSpace(reconciliation)))
                            return ChangePriorRefusal(prior, "This identity has an earlier intent; observe any unresolved effect, and supply reconciliation before retrying a known failure.");
                        // A changed head must not bypass an unresolved request for the same branch or pull request.
                        RecordEnvelope? unresolved = UnresolvedChange(model, configuration, action, name, identity);
                        if (unresolved is not null)
                        {
                            RecordEnvelope root = model.ById[model.Chain(unresolved)[0]];
                            return OutwardExposure.IsStop(root) ? HeldChangeResponse(model, root)
                                : ChangePriorRefusal(unresolved, "An earlier head of this change has an unresolved effect; reconcile that original identity first.");
                        }
                        if (prior is not null) configuration = ChangeConfigurationForOperation(model, prior);
                        JsonObject body = ChangeIntent(configuration, action, identity, head);
                        if (prior is not null && !prior.Body.GetProperty("target").TryGetProperty("declaration", out _))
                        {
                            body["target"]!.AsObject().Remove("declaration");
                            body["target"]!.AsObject().Remove("declarationHash");
                        }
                        body["target"]![action == "change-merge" ? "pullRequest" : "branch"] = name;
                        Problem? exposure = SetOutwardExposure(model, by, body, configuration.Product.Reference, prior);
                        if (exposure is not null && !ChangeExposureProblem(exposure))
                            return ChangeProblem(exposure.Code, exposure.Message);
                        // The operator action reviews the facts of the checked commit at dispatch preparation.
                        if (exposure is not null && operatorCommit is not null)
                        {
                            if (prior is null) body.Remove("exposure");
                        }
                        else if (exposure is not null)
                        {
                            if (exposureIdentity is not null)
                            {
                                body["identity"] = exposureIdentity;
                                SetOutwardExposure(model, by, body, configuration.Product.Reference);
                            }
                            return RecordChangeExposureStop(configuration, by, body, openingPayload);
                        }

                        if (prior is not null)
                        {
                            // What the push observed is found again by the retry; a basis its earlier attempt recorded is kept (FIX-154).
                            foreach (JsonProperty fact in prior.Body.GetProperty("target").EnumerateObject())
                                if (fact.Name is not ("base" or "remoteHead" or "targetHead") && body["target"]![fact.Name] is null)
                                    body["target"]![fact.Name] = JsonNode.Parse(fact.Value.GetRawText());
                            body["status"] = "uncertain";
                            body["dispatchedAt"] = Now();
                            body["reconciliation"] = reconciliation;
                        }
                        WriteOutcome written = NewRecord(new("operation", by, EstateServiceValues.Element(body), $"product:{configuration.Product.Id}", prior?.Id));
                        if (!written.Ok) throw new ChangeWriteException(written.Problem!);
                        claim = new(configuration, by, body, written.Written!) { OpeningPayload = openingPayload, PriorAttempt = prior };
                    }
                }
                if (claim is not null) changeEffects.Add(claim.Identity);
            }
            ClientOperationActivity.Wrote(claim!.Written.Id, ChangeStopStep(claim));
            return effect(claim);
        }
        catch (ChangeExposureStopException stopped) { return stopped.Response; }
        catch (ChangeDeadlineException stop) { return DeadlineStop(claim!, stop.Stage); }
        catch (ChangeSafetyException exception)
        {
            if (claim is null) return ChangeProblem(exception.Problem.Code, exception.Message);
            ChangeResponse refusal = TryFinishChange(claim, "known-failure", exception.Message);
            return refusal.Status == "known-failure" ? refusal with { Problem = exception.Problem } : refusal;
        }
        catch (ProviderRefusedException exception)
        {
            // The detailed checkout refusal belongs to this machine. The operation receipt can be read by a remote caller too.
            string summary = exception.SharedSummary ?? exception.Message;
            string? detail = null;
            if (exception.SharedSummary is not null)
            {
                ChangeLog?.Invoke(exception.Message);
                if (PresenceProfile is EmbeddedProfile or LocalSocketProfile) detail = exception.Message;
            }
            return claim is null ? ChangeProblem(detail ?? summary) : TryFinishChange(claim, "known-failure", summary, detail);
        }
        catch (ProviderUncertainException)
        {
            return claim is null ? ChangeProblem("The provider outcome is uncertain.")
                : claim.EffectMayHaveStarted
                    ? TryFinishChange(claim, "uncertain", "The request may have taken effect; observe its original identity before any retry.")
                    : TryFinishChange(claim, "known-failure", "The prerequisite observation is incomplete; no repository effect was requested.");
        }
        catch (Exception exception) when (exception is ChangeWriteException or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // Once a claim exists, a lost receipt must never become permission for another effect.
            return claim is null ? ChangeProblem("The operation intent could not be recorded.")
                : TryFinishChange(claim, claim.EffectMayHaveStarted ? "uncertain" : "known-failure",
                    claim.EffectMayHaveStarted ? "The outcome could not be recorded completely; observe the original identity before any retry."
                        : "The prerequisites could not be completed; no repository effect was requested.");
        }
        finally
        {
            if (claim is not null)
            {
                claim.InFlight?.Dispose();
                lock (gate) changeEffects.Remove(claim.Identity);
            }
        }
    }

    /// <summary>The problem code of a change that stopped at a safe point before dispatch, its command's deadline having passed (FIX-204).</summary>
    internal const string DeadlineStopCode = "operation.deadline";

    /// <summary>The reconciliation a retry of a change stopped at its deadline before dispatch gives, which its answer names (FIX-204).</summary>
    internal const string DeadlineReconciliation = "The earlier attempt stopped at its command's deadline before dispatch; no repository effect was requested.";

    // From 0.9.6 (FIX-204): a safe point before dispatch. The client is told the stage; once the command's deadline has passed, the change
    // stops here, where nothing has been dispatched, and records that no repository effect was requested (DeadlineStop).
    private static void BeforeDispatch(ChangeClaim claim, string stage)
    {
        ClientOperationActivity.Report(stage);
        if (!claim.EffectMayHaveStarted && ClientOperationActivity.StopRequested) throw new ChangeDeadlineException(stage);
    }

    // From 0.9.6 (FIX-204): the intent stopped at its deadline before dispatch is settled as a known failure that requested no effect, and
    // the answer carries its operation and how the same command runs again.
    private ChangeResponse DeadlineStop(ChangeClaim claim, string stage)
    {
        string summary = $"Stopped before dispatch: the command's deadline passed while {stage}; no repository effect was requested.";
        ChangeResponse stopped = TryFinishChange(claim, "known-failure", summary);
        if (stopped.Status != "known-failure") return stopped;
        string message = summary + $" Nothing was dispatched, so the same command can run again with --reconciliation \"{DeadlineReconciliation}\", as every retry of a known failure gives one.";
        return stopped with { Message = message, Problem = new(DeadlineStopCode, message, []) };
    }

    // From 0.9.6 (FIX-204): an observation that stopped at its deadline before it observed the host, saying exactly what it recorded: nothing,
    // or, for an intent with no confirmed outcome, the uncertain revision every observation records first, with its dispatch time.
    private static ChangeResponse ObservationDeadlineStop(ChangeClaim claim, bool bridged)
    {
        string recorded = bridged
            ? $"after it recorded the original operation as uncertain (revision {claim.Written.Id}), as observation records first for an intent with no confirmed outcome, and before it observed the host"
            : "before it recorded or observed anything; the original operation is unchanged";
        string message = $"The command's deadline passed {recorded}. Observe it again with the same command: {ObserveStep(claim)}.";
        return ChangeAnswer(claim, false, message) with { CheckStatus = "uncertain", Problem = new(DeadlineStopCode, message, []) };
    }

    // From 0.9.6 (FIX-204): what a change's latest record needs if its client stops waiting all the same, by the status it records.
    private static string ChangeStopStep(ChangeClaim claim)
    {
        string status = $"Operation {claim.Written.Id} is recorded {claim.Status}";
        if (claim.Body["target"]![EffectReviewPolicy.RequiredField]?.GetValue<string>() == "required")
        {
            if (claim.Status == "canceled" && claim.Body["dispatchedAt"] is null)
                return status + ". The exact intent is closed.";
            return claim.Status == "observed-success" ? status : status + $". Check its current disposition with {ObserveStep(claim)}.";
        }

        return claim.Status switch
        {
            "not-started" => status + $". Its rerun is refused until it is settled: observe it with {ObserveStep(claim)}, "
                + $"and if the host shows no effect, the operator cancels it with vericairn changes observe --operation {claim.Written.Id} --by <operator-id> --cancel \"No effect: the command stopped before dispatch.\"; "
                + "the same command then runs again with --reconciliation",
            "dispatched" or "uncertain" => status + $"; observe it with {ObserveStep(claim)}",
            "known-failure" or "canceled" => status + "; the same command runs again with --reconciliation",
            _ => status,
        };
    }

    // The command that observes a recorded change, named to the client in case it stops waiting (FIX-204).
    private static string ObserveStep(ChangeClaim claim) => $"vericairn changes observe --operation {claim.Written.Id} --by {claim.By}";

    private ChangeConfiguration ChangeConfigurationFor(EstateModel model, string product, string? key, bool currentDeclaration,
        ChangeConfiguration? admitted = null)
    {
        if (!Ulid.IsValid(product) || !model.ById.TryGetValue(product, out RecordEnvelope? record) || record.Type != "product"
            || currentDeclaration && !model.IsCurrent(record))
            throw new ProviderRefusedException("Name a current product with a repository changes declaration.");
        if (ProductChanges.Read(record.Body) is not { Count: > 0 } declarations)
            throw new ProviderRefusedException("The product has no readable repository changes declaration.");
        if (key is null && declarations.Count != 1)
            throw new ProviderRefusedException("The product declares multiple repositories. Select a declaration key with --repository.");
        ProductChangeDeclaration declaration = key is null ? declarations[0] : declarations.SingleOrDefault(entry => entry.Key == key)
            ?? throw new ProviderRefusedException("The selected repository declaration key is unavailable.");
        if (!model.ById.TryGetValue(declaration.Repository, out RecordEnvelope? resource) || resource.Type != "resource"
            || EstateModel.BodyString(resource, "kind") != "repository")
            throw new ProviderRefusedException("The declared repository resource is unavailable.");
        RecordEnvelope? current = CurrentChangeResource(model, resource);
        if (currentDeclaration && current is null)
            throw new ProviderRefusedException("The declared repository changed its kind or location. Update the declaration before requesting an effect.");
        RecordEnvelope effective = current ?? resource;
        IPullRequestProvider provider = Providers.PullRequests(declaration.Provider) ?? throw new ProviderRefusedException(UnavailableDeclaration(record, declaration));
        if (admitted is not null && !ReferenceEquals(provider, admitted.Provider))
            throw new ProviderRefusedException("The declared provider changed before the effect.");
        IReadOnlyList<string> locations = admitted?.ProviderLocations ?? provider.Descriptor.ServedLocations.ToArray();
        JsonElement location = resource.Body.GetProperty("location");
        string[] destinations = locations.Select(k => ChangeText(location, k)).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        if (destinations.Length != 1) throw new ProviderRefusedException(UnidentifiedDeclaration(record, declaration, locations));
        return new(record, resource, effective, provider, destinations[0], declaration, locations, ChangeCloneResources(model, effective));
    }

    // The scan, a checked change and the guard give these two answers alike: for a declared repository recorded where its provider does not
    // read, and for a declared provider that is not installed. Neither leads out where no installed provider serves the repository's host.
    private static string UnidentifiedDeclaration(RecordEnvelope product, ProductChangeDeclaration entry, IReadOnlyList<string> fields) =>
        "The declared provider cannot identify exactly one destination from this repository resource. "
        + $"Record the repository in exactly one field that this provider reads: {string.Join(" or ", fields.Select(field => "location." + field))}. "
        + "Then point the product declaration to the revised resource, register its clone and try again." + WithoutDeclaration(product, entry);

    private static string UnavailableDeclaration(RecordEnvelope product, ProductChangeDeclaration entry) =>
        "The declared pull-request provider is unavailable. Correct the provider that the product declares, then try again."
        + WithoutDeclaration(product, entry);

    // A list of declarations is never empty, so the last one goes with the whole field.
    private static string WithoutDeclaration(RecordEnvelope product, ProductChangeDeclaration entry) =>
        " If no installed provider serves the repository's host, it needs no declaration: remove "
        + (ProductChanges.Read(product.Body) is { Count: > 1 } ? $"the entry {entry.Key} of changes.repositories" : "changes")
        + $" from product {product.Id}.";

    // A visibility revision keeps the declaration's original pin and identity. A moved repository needs its own declaration.
    private static RecordEnvelope? CurrentChangeResource(EstateModel model, RecordEnvelope resource)
    {
        RecordEnvelope current = model.Latest(resource);
        return model.IsCurrent(current) && SameChangeRepositoryLocation(resource, current) ? current : null;
    }

    private static bool SameChangeRepositoryLocation(RecordEnvelope pinned, RecordEnvelope candidate) => candidate.Type == "resource"
        && EstateModel.BodyString(candidate, "kind") == "repository"
        && RepositoryPublication.SameLocation(pinned, candidate);

    private static string[] ChangeCloneResources(EstateModel model, RecordEnvelope resource) =>
        [.. model.Chain(resource).Reverse().TakeWhile(id => SameChangeRepositoryLocation(resource, model.ById[id]))];

    private ChangeConfiguration ChangeConfigurationForOperation(EstateModel model, RecordEnvelope operation, ChangeConfiguration? admitted = null)
    {
        JsonElement target = operation.Body.GetProperty("target");
        string? key = ChangeText(target, "declaration");
        ChangeConfiguration configuration = ChangeConfigurationFor(model, ChangeText(target, "product")!, key ?? ProductChanges.DefaultKey,
            currentDeclaration: false, admitted);
        if (configuration.Product.ComputedHash != ChangeText(target, "productHash")
            || configuration.Repository.ComputedHash != ChangeText(target, "repositoryHash")
            || configuration.Destination != ChangeText(target, "destination")
            || (key is null ? !configuration.Declaration.IsLegacy : configuration.Declaration.Hash != ChangeText(target, "declarationHash")))
            throw new ProviderRefusedException("The operation's pinned repository declaration is unavailable.");
        return configuration;
    }

    private void RequireCurrentChangeDeclaration(EstateModel model, ChangeConfiguration original, bool keepAdmittedProvider = false)
    {
        RecordEnvelope currentProduct = model.Latest(original.Product);
        ChangeConfiguration current = ChangeConfigurationFor(model, currentProduct.Id, original.Declaration.Key, currentDeclaration: true,
            keepAdmittedProvider ? original : null);
        if (current.Declaration.Hash != original.Declaration.Hash || current.Repository.Reference != original.Repository.Reference
            || current.EffectiveRepository.Reference != original.EffectiveRepository.Reference
            || current.Destination != original.Destination)
            throw new ProviderRefusedException("The repository declaration changed before the effect.");
    }

    private void RequireChangeAuthority(string by) => RequireChangeAuthority(session.Load(), by);

    private void RequireChangeAuthority(EstateModel model, string by)
    {
        if (session.Manifest.RecordFormat < 2) throw new ProviderRefusedException("Repository changes require record format 2 so target failures can raise an operator ask.");
        if (CheckedChangeUpgrade.CheckedWriteProblem(model) is { } recovery)
            throw new ProviderRefusedException(recovery);
        // From 0.9.4 (FIX-159): no repository operation is admitted while the estate reports an error, and the refusal names the finding.
        if (ActingRefusal.BeforeActing(model, "the repository operation") is Problem invalid) throw new ProviderRefusedException(invalid.Message);
        DateTimeOffset at = DateTimeOffset.UtcNow;
        // Grants are read only from records their authors may write (EstateModel.Authority).
        bool granted = model.Authority.GrantLines.Select(model.Authority.Current).OfType<RecordEnvelope>().Any(a => a.AtTime <= at && !EstateModel.Expired(a, at)
            && EstateModel.BodyString(a, "grantee") == by && a.Body.GetProperty("scope").EnumerateArray().Any(s => s.GetString() == Scopes.RepositoryWrite));
        if (!Ulid.IsValid(by) || model.CurrentPrincipal(by) is null || !model.HasRole(by, Roles.Operator) && !granted)
            throw new ProviderRefusedException("The acting principal needs repository-write authority in force.");
    }

    internal string ChangeClone(ChangeConfiguration configuration) =>
        RegisteredChangeClone(configuration.CloneResources)
        ?? throw ProviderRefusedException.WithSharedReason("No local clone is registered for the declared repository. "
            + "Register the clone, then prepare this held change again.");

    private string? RegisteredGuardIdentity(ChangeConfiguration configuration, string directory)
    {
        IReadOnlyList<RepositoryClones.KnownClone> clones = RepositoryClones.Known(session.Manifest.Estate);
        RepositoryClones.KnownClone? registered = configuration.CloneResources
            .Select(id => clones.FirstOrDefault(clone => clone.Registered && clone.Repository == id))
            .FirstOrDefault(clone => clone is not null);
        if (registered is null || registered.Path != directory)
            throw ProviderRefusedException.WorktreeCheckout("The registered clone changed before the worktree push.");
        return registered.Identity;
    }

    private string? RegisteredChangeClone(IReadOnlyList<string> resources)
    {
        IReadOnlyDictionary<string, string> clones = RepositoryClones.All(session.Manifest.Estate);
        return resources.Select(id => clones.GetValueOrDefault(id)).FirstOrDefault(path => path is not null);
    }

    private static JsonObject ChangeIntent(ChangeConfiguration configuration, string action, string identity, string head) => new()
    {
        ["provider"] = configuration.Provider.Provider, ["action"] = action, ["identity"] = identity,
        ["intent"] = $"{action} at the pinned head, with the declared repository and checks.", ["status"] = "not-started",
        ["target"] = ChangeTarget(configuration, head),
        ["requiredChecks"] = new JsonArray(configuration.Required.Select(n => (JsonNode)n).ToArray()), ["evidence"] = new JsonArray(),
    };

    private void DispatchChange(ChangeClaim claim, bool checkDeclaration = true, Action? verifyHandoff = null, bool recordHandoff = false)
    {
        // From 0.9.6 (FIX-204) the last safe point of an effect: after its dispatch record the effect and its observation run to their own
        // bounds, and the client waits for them however long the command has run.
        if (claim.Action != "change-observe") BeforeDispatch(claim, "recording the dispatch");
        lock (gate)
        {
            UnderWriteLock(() =>
            {
                EstateModel model = session.Load();
                RequireChangeAuthority(model, claim.By);
                if (!model.ById.TryGetValue(claim.Written.Id, out RecordEnvelope? current)
                    || current.ComputedHash != claim.Written.Hash || model.Latest(current).Reference != current.Reference)
                    throw new ProviderRefusedException("The exact attempt changed before dispatch. Refresh the original operation.");
                if (checkDeclaration)
                {
                    RequireCurrentChangeDeclaration(model, claim.Configuration);
                    if ((claim.Action is "change-push" or "change-merge")
                        && claim.PreparedMessageJudgment != MessagePolicyJudgment(ChangeMessageSettings(model, claim.Configuration, PolicyClock.GetUtcNow()),
                            pushed: claim.Action == "change-push"))
                        throw new ProviderRefusedException("The estate's commit-message policy changed before dispatch. Review its current settings and prepare the change again.");
                    CheckChangeDispatchExposure(claim);
                }
                verifyHandoff?.Invoke();
                claim.Body["dispatchedAt"] = Now();
                SaveChange(claim, "dispatched");
                if (claim.Action != "change-observe")
                {
                    var journal = new EffectDispatchJournal(session);
                    if (!journal.RecordClaim(model.ById[model.Chain(current)[0]]))
                        throw new ProviderRefusedException("The dispatch journal could not record the exact claim. Reconcile the operation.");
                    if (recordHandoff && !journal.RecordHandoff(session.Load().ById[claim.Written.Id]))
                        throw new ProviderRefusedException("The dispatch journal could not record the exact handoff. Reconcile the operation.");
                }
                claim.InFlight ??= ClientOperationActivity.Dispatched();
                return true;
            }, problem => throw new ChangeWriteException(problem));
        }
    }

    private void CheckChangeDispatchExposure(ChangeClaim claim)
    {
        EstateModel model = session.Load();
        JsonObject intent = ChangeIntent(claim.Configuration, claim.Action,
            claim.Identity + ":exposure:" + model.Chain(model.ById[claim.Written.Id])[0], claim.Head);
        foreach (string field in new[] { "branch", "pullRequest", "contentHash", "mergeQueue", "base", "remoteHead", "targetHead", "basis" })
            if (claim.Body["target"]![field] is JsonNode value) intent["target"]![field] = value.DeepClone();
        if (claim.Action == "change-merge") intent["target"]!["mergeQueue"] ??= "none";
        if (claim.MergeTargetHead is { } observedTarget) intent["target"]!["targetHead"] = observedTarget;

        OutwardEffectInputs? inputs = claim.ExposureInputs;
        OperatorReview? review = null;
        if (claim.OperatorCommit is { } commit)
        {
            ExposureOrigins origins = runAdmission.Origins(model);
            bool Clean(RecordReference pin, bool requireReceipt) =>
                OutwardEffectInputs.Exact(model, pin) is { } record
                && (origins.Cut(record) is not null || (!requireReceipt || ExposureWriteReceipts.Read(session.Home, session.Manifest.Estate, record) is not null)
                    && !RunExposure.OutsideOriginal(record) && !origins.Of(record).Any(origin => origin.Reads));
            bool verified = commit.RuntimeMetadata && commit.Records.All(entry => OutwardEffectInputs.Exact(model, entry.Key) is not null
                && session.LoadedFile(entry.Value.Path) is { } file && ContentHash.Sha256(file.Bytes) == entry.Value.Hash);
            bool dependenciesClean = verified && commit.Records.Keys.Where(pin => pin != commit.Record).All(pin => Clean(pin, requireReceipt: true))
                && commit.RegisterSources.Concat(commit.TrailerSources).All(pin => Clean(pin, requireReceipt: false));
            inputs = (inputs ?? new()) with
            {
                Records = [.. commit.Records.Keys, .. commit.RegisterSources, .. commit.TrailerSources],
                RuntimeAuthoredCommit = dependenciesClean && Clean(commit.Record, requireReceipt: true) ? commit.Head : null,
            };
            if (inputs.ExactOperatorCommitDelta && dependenciesClean
                && (claim.Action != "change-merge" || claim.MergeTargetHead == commit.Parent))
            {
                review = new(commit);
                inputs = inputs with { Sends = ["change-push", "change-open", "change-merge"] };
            }
        }
        if (claim.StoppedIntent is { } held && OperatorReviewStop(held)
            && (review is null || !review.Matches(held, claim.Configuration)))
        {
            claim.Body["target"] = JsonNode.Parse(model.ById[claim.Written.Id].Body.GetProperty("target").GetRawText());
            throw new ProviderRefusedException("The reviewed operator action or its exact commit changed. Nothing was dispatched.");
        }

        Problem? problem = SetOutwardExposure(model, claim.By, intent, claim.Configuration.Product.Reference, inputs: inputs);
        RecordEnvelope? operatorApproval = review is null || claim.StoppedIntent is not null
            ? null : ReviewedOperatorAction(model, claim, review, intent);

        // The action review can cover its verified single commit when the observed target is its parent.
        // Other incoming commits or an unverified target still take the repository range review.
        bool reviewsExactDelta = review is not null && (ChangeExposureProblem(problem)
            || operatorApproval is not null || claim.StoppedIntent is { } actionStop && OperatorReviewStop(actionStop));
        if (claim.Action == "change-merge" && !reviewsExactDelta && MergeRangeReview(model, claim, inputs) is { } range)
        {
            string rangeIdentity = claim.Identity + ":range:" + (claim.MergeTargetHead ?? "unknown");
            if (claim.MergeTargetHead is { } targetHead) intent["target"]!["targetHead"] = targetHead;
            if (range.Base is { } mergeBase) intent["target"]!["base"] = mergeBase;
            intent["identity"] = rangeIdentity;
            review = null;
            inputs = (inputs ?? new()) with
            {
                RequiredReview = new("merge needs a range review", range.Source, "operation.range-review",
                    "The incoming commits need a range review before merging."),
                Sends = null,
            };
            problem = SetOutwardExposure(model, claim.By, intent, claim.Configuration.Product.Reference, inputs: inputs);
        }
        review?.Pin(intent);
        if (claim.StoppedIntent is { } stopped)
        {
            RecordEnvelope approval = RequireChangeStopApproval(model, stopped, claim.By);
            if (approval.Reference != claim.StopApproval?.Reference
                || !KeepsStoppedTarget(stopped, EstateServiceValues.Element(intent["target"]!.AsObject())))
            {
                claim.Body["target"] = JsonNode.Parse(model.ById[claim.Written.Id].Body.GetProperty("target").GetRawText());
                throw new ProviderRefusedException("The stopped change's approval or pinned target changed. Nothing was dispatched.");
            }
            if ((problem is null || problem.Code is "operation.exposure" or "operation.exposure-unknown")
                && WidenedOutwardExposure(stopped, intent))
            {
                intent["identity"] = ReplacementStopIdentity(claim.StopBaseIdentity!, stopped.Id);
                intent["evidence"]!.AsArray().Add(new JsonObject
                {
                    ["summary"] = "This exposure finding adds facts to the stop the operator reviewed.",
                    ["hash"] = stopped.ComputedHash, ["location"] = stopped.ExpectedPath,
                });
                FinishChange(claim, "known-failure", "The exposure changed after review. Review the new stop before dispatch.");
                throw new ChangeExposureStopException(RecordChangeExposureStop(claim.Configuration, claim.By, intent, claim.OpeningPayload));
            }
            if (problem?.Code is "operation.exposure" or "operation.exposure-unknown") problem = null;
            if (problem is null && OperatorReviewStop(stopped))
                RecordOperatorApproval(claim, approval);
            else if (problem is null)
                claim.Body["evidence"]!.AsArray().Add(new JsonObject
                {
                    ["summary"] = "The operator approved the exact stopped intent after rendering it.",
                    ["hash"] = approval.ComputedHash, ["location"] = approval.ExpectedPath,
                });
        }
        if (operatorApproval is not null && (problem is null || ChangeExposureProblem(problem)))
        {
            RecordOperatorApproval(claim, operatorApproval);
            problem = null;
        }
        if (problem is null)
        {
            if (claim.MergeTargetHead is { } targetHead)
                claim.Body["target"]!["targetHead"] = targetHead;
            // The preparation can first resolve the checked target and the commits the effect actually carries.
            // Keep the signed initial verdict and retain any newly resolved facts before dispatch.
            if (claim.ExposureInputs is not null && intent["exposure"]?["facts"] is JsonArray facts)
            {
                JsonArray? initial = claim.Body["exposure"]?["facts"]?.AsArray();
                foreach (JsonNode fact in facts.OfType<JsonNode>())
                    if (initial is null || !initial.Any(existing => JsonNode.DeepEquals(existing, fact)))
                        claim.Body["evidence"]!.AsArray().Add(new JsonObject
                        {
                            ["summary"] = $"Exposure {fact["kind"]} {fact["name"]} is {fact["state"]} from {fact["source"]}.",
                        });
            }
            return;
        }
        if (problem.Code is not ("operation.exposure" or "operation.exposure-unknown" or "operation.range-review"))
            throw new ProviderRefusedException(problem.Message);

        // The original verdict is immutable. Settle this attempt without an effect. The separate stop
        // records the detailed facts, which may exceed the settlement summary's length limit.
        FinishChange(claim, "known-failure", problem.Code == "operation.range-review"
            ? Providers.CheckedChanges?.RangeHoldReason ?? "Review the incoming range before retrying the held effect." : OutwardStopMessage);
        RecordEnvelope? existing = problem.Code == "operation.range-review"
            ? model.OfType("operation").FirstOrDefault(operation => MergeRangeStop(operation)
                && EstateModel.BodyString(operation, "identity") == intent["identity"]!.GetValue<string>()) : null;
        throw new ChangeExposureStopException(existing is null
            ? RecordChangeExposureStop(claim.Configuration, claim.By, intent, claim.OpeningPayload) : ChangeExposureStop(existing));
    }

    private static bool ChangeExposureProblem(Problem? problem) =>
        problem?.Code is "operation.exposure" or "operation.exposure-unknown";

    internal static bool WidenedOutwardExposure(RecordEnvelope stopped, JsonObject intent, bool retainEarlierFacts = true)
    {
        JsonElement reviewed = stopped.Body.GetProperty("exposure");
        JsonObject current = intent["exposure"]!.AsObject();
        JsonArray facts = current["facts"]!.AsArray();
        JsonNode[] reviewedFacts = reviewed.GetProperty("facts").EnumerateArray()
            .Where(fact => !fact.GetProperty("state").ValueEquals("absent"))
            .Select(fact => JsonNode.Parse(fact.GetRawText())!).ToArray();
        if (!facts.OfType<JsonNode>().Any(fact => fact["state"]!.GetValue<string>() != "absent"
            && !reviewedFacts.Any(earlier => JsonNode.DeepEquals(earlier, fact))))
            return false;

        if (!retainEarlierFacts) return true;

        RetainOutwardExposure(reviewed, current);
        return true;
    }

    private sealed record MergeRangeHold(string Source, string? Base = null);

    private MergeRangeHold? MergeRangeReview(EstateModel model, ChangeClaim claim, OutwardEffectInputs? inputs)
    {
        string repository = claim.Configuration.Repository.Reference.ToString();
        if (claim.MergeTargetHead is not { } targetHead)
            return new(repository + " has no observed target head for " + claim.Head);
        // The observed target already holds this exact commit and every ancestor it carries.
        if (targetHead == claim.Head) return null;
        string? authored = inputs?.RuntimeAuthoredCommit;
        if (authored == claim.Head && targetHead == claim.OperatorCommit?.Parent) return null;
        string range = repository + " at " + targetHead + ".." + claim.Head;
        if (inputs?.History is not { Problem: null } history || history.Head != claim.Head
            || !RepositoryCommitCoverage.MatchesRepository(claim.Configuration.Repository, history))
            return new(range);
        WorkspaceHistory? target = history.Parents.ContainsKey(targetHead) ? history : inputs.HistoryOf?.Invoke(targetHead);
        if (target is not { Problem: null } || !target.Parents.ContainsKey(targetHead)
            || !RepositoryCommitCoverage.MatchesRepository(claim.Configuration.Repository, target))
            return new(range);

        HashSet<string> targetCommits = RepositoryCommitCoverage.Ancestry(targetHead, target);
        var introduced = history.Commits.ToHashSet(StringComparer.Ordinal);
        introduced.ExceptWith(targetCommits);
        if (authored is not null) introduced.Remove(authored);
        if (introduced.Count == 0) return null;
        ExposureOrigins origins = runAdmission.Origins(model);
        RepositoryCommitCoverage.Coverage coverage = RepositoryCommitCoverage.Check(model, claim.Configuration.Repository,
            history, review => origins.CanCut(review, history));
        if (coverage.Problem is null && !coverage.Uncovered.Any(introduced.Contains)) return null;

        // The target may have advanced on a different line. Views that render a review need an ancestor of
        // the pull request head, while the operation keeps the exact observed target tip as a separate fact.
        var common = history.Commits.Where(targetCommits.Contains).ToHashSet(StringComparer.Ordinal);
        string[] bases = common.Except(common.SelectMany(commit => history.Parents[commit]), StringComparer.Ordinal).Take(2).ToArray();
        return new(range, bases.Length == 1 ? bases[0] : null);
    }

    private static bool MergeRangeStop(RecordEnvelope operation) => OutwardExposure.IsStop(operation)
        && operation.Body.TryGetProperty("exposure", out JsonElement exposure) && StopCode(exposure) == "operation.range-review";

    private ChangeResponse RecordChangeExposureStop(ChangeConfiguration configuration, string by, JsonObject body, byte[]? openingPayload)
    {
        if (openingPayload is not null)
        {
            JsonNode target = body["target"]!;
            if (Providers.CheckedChanges is { } support)
                target["contentHash"] = support.RetainPayload(session.Home, session.Manifest.Estate, openingPayload);
            else
            {
                target[EffectReviewPolicy.RequiredField] = "required";
                target[EffectReviewPolicy.PreparationProblemField] = "The installed host cannot retain the exact opening payload.";
            }
        }
        WriteOutcome stopped = Write(new("operation", by, EstateServiceValues.Element(body),
            new("product", configuration.Product.Id, null)), fenceHeldIntent: true);
        if (!stopped.Ok) throw new ChangeWriteException(stopped.Problem!);
        return ChangeExposureStop(session.Load().ById[stopped.Written!.Id]);
    }

    private static JsonObject ChangeObservationIntent(ChangeClaim original, string kind)
    {
        JsonObject body = ChangeIntent(original.Configuration, "change-observe", original.Identity + ":observe:" + Ulid.NewUlid().Value, original.Head);
        body["target"]!["operation"] = original.Written.Id;
        body["target"]!["observation"] = kind;
        CarryTrailerReplacements(original.Body["evidence"]!.AsArray(), body);
        return body;
    }

    private T ObserveChange<T>(ChangeClaim original, string kind, Func<ChangeClaim, T> observe, out RecordWritten written)
    {
        JsonObject body = ChangeObservationIntent(original, kind);
        RecordCheckRelaxation(original.Configuration, body);
        ChangeClaim observation;
        lock (gate)
        {
            RequireChangeAuthority(original.By);
            WriteOutcome intent = NewRecord(new("operation", original.By, EstateServiceValues.Element(body), $"operation:{original.Written.Id}"));
            if (!intent.Ok) throw new ChangeWriteException(intent.Problem!);
            observation = new(original.Configuration, original.By, body, intent.Written!);
            DispatchChange(observation, checkDeclaration: false);
        }
        try
        {
            ClientOperationActivity.Report("observing the host (" + kind + "), within its own bound");
            T result = observe(observation);
            FinishChange(observation, result is null || observation.Body["target"]!["complete"]?.GetValue<string>() == "false" ? "uncertain" : "observed-success",
                "The host observation was recorded; missing facts and incomplete inventories remain uncertain.");
            written = observation.Written;
            return result;
        }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException or ChangeWriteException or JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            TryFinishChange(observation, "uncertain", "The host could not be observed completely; no successful checks are inferred.");
            throw new ProviderUncertainException("The observation is incomplete.");
        }
        finally { observation.InFlight?.Dispose(); }
    }

    private ChangeResponse ObserveChangeTarget(ChangeClaim claim, string commit, bool callerAudits)
    {
        // A queued merge's commit is the one its group's run tested: that run and the branch's push runs of the commit both count; a
        // commit the queue landed inside a group is judged by the runs of the group's head that landed it (CODE-71).
        bool queued = QueuedMerge(claim.Body);
        ICheckedChangeCheckPolicy? checkPolicy = CheckedChangeFacade.ResolveCheckPolicy(Providers, claim.Configuration.Declaration, claim.Configuration.Provider);
        RecordWritten recorded;
        CheckedChangeTargetObservation targetEvidence;
        try { targetEvidence = ObserveChange(claim, "target-run", ReadTarget, out recorded); }
        catch (Exception exception) when (AuditWriteInterrupted(exception) || exception is ProviderRefusedException)
        {
            ChangeResponse unobserved = ChangeAnswer(claim, false,
                "The merge is recorded; its target checks could not be observed. Observe this operation again.") with { CheckStatus = "uncertain" };
            return callerAudits ? WithRecordedMergeAudit(claim, unobserved).Response : WithMergeAudit(claim, unobserved);
        }

        CheckedChangeTargetObservation ReadTarget(ChangeClaim observation)
        {
            observation.Body["target"]!["mergeCommit"] = commit;
            if (queued) observation.Body["target"]!["mergeQueue"] = "required";
            CheckedChangeTargetObservation evidence = checkPolicy?.ObserveTarget(claim.Configuration, queued, commit)
                ?? new(queued ? claim.Configuration.Provider.ObserveQueuedTarget(claim.Configuration.Destination, claim.Configuration.Target, commit)
                    : claim.Configuration.Provider.ObserveTarget(claim.Configuration.Destination, claim.Configuration.Target, commit));
            TargetObservation value = evidence.Observation;
            observation.Body["checks"] = JsonSerializer.SerializeToNode(value.Checks, ChangeJson);
            observation.Body["target"]!["observedHead"] = value.Head;
            observation.Body["target"]!["observedTarget"] = value.Branch;
            if (queued && value.Group is not null) observation.Body["target"]!["queueGroup"] = value.Group;
            if (queued) observation.Body["target"]!["qualifiedCheck"] = evidence.QualifiedCheck ?? string.Empty;
            observation.Body["target"]!["complete"] = value.Complete && (value.Group is null || queued && Patterns.Commit.IsMatch(value.Group)) ? "true" : "false";
            return evidence;
        }

        TargetObservation target = targetEvidence.Observation;
        string gate = queued && target.Group is string group && Patterns.Commit.IsMatch(group) ? group : commit;
        bool exact = target.Head == commit && target.Branch == claim.Configuration.Target && target.Complete && (target.Group is null || gate == target.Group);
        bool passed = exact && checkPolicy?.RefuseTarget(claim.Configuration.Declaration, queued, gate, target.Checks, targetEvidence.QualifiedCheck).Count == 0;
        bool failed = exact && target.Checks.Any(c => c.Head == gate && c.Status == "completed"
            && c.Conclusion is "failure" or "cancelled" or "timed_out" or "action_required" or "stale" or "startup_failure");
        bool unknown = !exact || target.Checks.Any(c => c.Head != gate || c.Status == "unknown" || c.Conclusion == "unknown");
        ChangeResponse response = ChangeAnswer(claim, passed, passed ? "The pinned merge and its target checks are recorded as successful."
            : failed ? "The merge is recorded; its target run failed and an operator ask was recorded."
            : "The merge is recorded; its target checks are incomplete or pending. Observe this operation again.")
            with { Observation = recorded, CheckStatus = passed ? "passed" : failed ? "failed" : unknown ? "uncertain" : "pending" };
        // An operator action audits its target itself, once after the merge and once when its wait is over. Its other looks show what is recorded.
        response = callerAudits ? WithRecordedMergeAudit(claim, response).Response : WithMergeAudit(claim, response);
        RecordWritten? ask = null;
        if (failed)
        {
            lock (gate)
            {
                EstateModel model = session.Load();
                RecordEnvelope? existing = model.Current("ask").FirstOrDefault(a => a.Subject?.Id == claim.Written.Id);
                if (existing is not null) ask = new(existing.ExpectedPath, existing.Id, existing.ComputedHash);
                else
                {
                    string op = model.RootOperator!;
                    ExpectPresence(claim.By, [new("ask", "operation " + claim.Written.Id, "records a question that waits on its principal")], "the target branch's run failed, so you are asked how to correct it");
                    JsonObject body = new() { ["to"] = op, ["state"] = "open", ["question"] = "The target branch's run failed at the recorded merge commit. How should it be corrected?",
                        ["recommendation"] = "Inspect the recorded failing checks and prepare a corrective change.", ["consequence"] = "The failed target run remains unresolved." };
                    WriteOutcome result = NewRecord(new("ask", claim.By, EstateServiceValues.Element(body), $"operation:{claim.Written.Id}:{claim.Written.Hash}"));
                    if (!result.Ok) throw new ChangeWriteException(result.Problem!);
                    ask = result.Written;
                }
            }
        }
        return response with { Ask = ask };
    }

    private static void StorePullObservation(ChangeClaim claim, PullRequestObservation pull)
    {
        JsonObject target = claim.Body["target"]!.AsObject();
        target["observedHead"] = pull.Head; target["pullRequest"] = pull.Number; target["state"] = pull.State;
        target["branch"] = pull.Branch; target["observedTarget"] = pull.Target; target["complete"] = pull.Complete ? "true" : "false";
        if (pull.TargetHead is { } basis && Patterns.Commit.IsMatch(basis)) target["targetHead"] = basis;
        if (pull.MergeCommit is not null) target["mergeCommit"] = pull.MergeCommit;
        claim.Body["checks"] = JsonSerializer.SerializeToNode(pull.Checks, ChangeJson);
    }

    // The claim takes a settled body only once it is written, so a refused write leaves the recorded status in the answer.
    private void SaveChange(ChangeClaim claim, string status, JsonObject? settled = null)
    {
        JsonObject next = settled ?? claim.Body.DeepClone().AsObject();
        next["status"] = status;
        JsonNode target = claim.Body["target"]!;
        string subject;
        if (claim.Action == "change-observe" && target["observation"]?.GetValue<string>() == AuditProfile.Kind)
        {
            RecordReference pin = session.Load().ById[claim.Written.Id].Subject!;
            subject = $"{pin.Type}:{pin.Id}:{pin.Hash}";
        }
        else subject = claim.Action == "change-observe"
            ? $"operation:{target["operation"]!.GetValue<string>()}" : $"product:{claim.Configuration.Product.Id}";
        WriteOutcome saved = NewRecord(new("operation", claim.By, EstateServiceValues.Element(next), subject, claim.Written.Id));
        if (!saved.Ok) throw new ChangeWriteException(saved.Problem!);
        claim.Body = next;
        claim.Written = saved.Written!;
        if (claim.Action != "change-observe") ClientOperationActivity.Wrote(claim.Written.Id, ChangeStopStep(claim));
    }

    private void FinishChange(ChangeClaim claim, string status, string summary)
    {
        claim.Body["observed"] = new JsonObject { ["summary"] = summary, ["at"] = Now() };
        if (status == "uncertain") claim.Body["dispatchedAt"] ??= Now();
        bool stoppedBeforeHandoff = status == "known-failure" && claim.Status == "not-started" && !claim.EffectMayHaveStarted;
        bool observed = status == "observed-success" && claim.Action != "change-observe";
        if (!stoppedBeforeHandoff && !observed)
        {
            SaveChange(claim, status);
            return;
        }

        // A general write of a terminal record cannot issue the checked route's journal evidence.
        lock (gate)
        {
            UnderWriteLock(() =>
            {
                EstateModel model = session.Load();
                var journal = new EffectDispatchJournal(session);
                if (stoppedBeforeHandoff && model.ById.TryGetValue(claim.Written.Id, out RecordEnvelope? attempt)
                    && attempt.Supersedes is null && attempt.ComputedHash == claim.Written.Hash
                    && model.Latest(attempt).Reference == attempt.Reference)
                    _ = journal.RecordNeverDispatched(attempt);
                SaveChange(claim, status);
                if (observed)
                    _ = journal.RecordObservedSuccess(session.Load().ById[claim.Written.Id]);
                return true;
            }, problem => throw new ChangeWriteException(problem));
        }
    }

    private ChangeResponse TryFinishChange(ChangeClaim claim, string status, string summary, string? detail = null)
    {
        // A later observation failure cannot turn an already confirmed effect into a failed effect.
        if (claim.Status == "observed-success") return ChangeAnswer(claim, false, "The effect succeeded; its follow-up observation is incomplete.") with { CheckStatus = "uncertain" };
        if (status == "known-failure" && !claim.EffectMayHaveStarted && claim.PriorAttempt is { } earlier && QueuedMerge(earlier))
        {
            // A retry refused before dispatch keeps the evidence of the earlier enqueue needed to observe its outcome.
            foreach (string field in new[] { "checks", "evidence" })
                if (earlier.Body.TryGetProperty(field, out JsonElement priorValue))
                    claim.Body[field] = JsonNode.Parse(priorValue.GetRawText());
        }
        try { FinishChange(claim, status, summary); return ChangeAnswer(claim, false, detail ?? summary); }
        catch (Exception exception) when (exception is ChangeWriteException or IOException or UnauthorizedAccessException)
        { return ChangeAnswer(claim, false, "The receipt could not be recorded; reconcile the original identity before any retry.") with { Status = "uncertain" }; }
    }

    private static ChangeResponse ChangeAnswer(ChangeClaim claim, bool ok, string message) => new(claim.Identity, claim.Status, message, ok,
        claim.Written, PullRequest: claim.Body["target"]!["pullRequest"]?.GetValue<string>(), Head: claim.Head,
        MergeCommit: claim.Body["target"]!["mergeCommit"]?.GetValue<string>());

    private ChangeResponse HeldChangeResponse(EstateModel model, RecordEnvelope stopped)
    {
        EffectDisposition state = DispositionOf(model, stopped);
        while (state.State == EffectState.Superseded) state = DispositionOf(model, state.Stop);
        if (WantsExactEffectReview(state.Stop) && state.Holds)
            return ExactHeldChangeResponse(model, state);
        return state.State == EffectState.Active ? ChangeExposureStop(state.Stop) : ChangeDispositionResponse(state);
    }

    private static ChangeResponse ChangeDispositionResponse(EffectDisposition disposition)
    {
        RecordEnvelope pinned = disposition.State == EffectState.UnverifiedLineage ? disposition.Stop : disposition.Current;
        ChangeResponse response = ChangePriorRefusal(pinned, disposition.Reason) with
        {
            PullRequest = ChangeText(RunExposure.Child(pinned.Body, "target"), "pullRequest"),
        };
        return disposition.Holds ? response with { Status = "uncertain" } : response;
    }

    private ChangeResponse ExactHeldChangeResponse(EstateModel model, EffectDisposition state)
    {
        RecordEnvelope stopped = state.Stop;
        JsonElement exposure = RunExposure.Child(stopped.Body, "exposure");
        OperatorHeldItem held;
        string? nextAfterApproval = null;
        string? addressed = OutwardRequestOperator(model);
        if (CurrentOutwardStopRequest(model, stopped, addressed) is { } request && addressed is not null
            && CanSeeEffectRequest(model, request) && HeldEffectFor(model, request) is { } effect
            && DescribeHeldEffect(model, addressed, effect, state) is { } route)
        {
            held = InspectHeldEffect(model, addressed, effect, route, state: state).Item;
            if (held.Hold == OperatorHeldItem.EffectReview && held.NextStepKind == "command") nextAfterApproval = route.Resume;
        }
        else
            held = OperationOnlyHeldEffect(model, addressed, stopped, state);

        string next = held.Clears.Length == 0 ? ""
            : held.NextStepKind == "command" ? $"\nRun {held.Clears}." : "\n" + held.Clears;
        if (held.RecoveryCommand is { } recover) next += $"\nRecover the exact hold with {recover}.";
        if (nextAfterApproval is not null) next += $" To continue after approval, run {nextAfterApproval}.";
        Problem problem = OutwardStopProblem(exposure, StopCode(exposure) ?? "operation.exposure") with { Message = held.Reason + next };
        return ChangeDispositionResponse(state) with
        {
            Status = state.State == EffectState.Active ? "not-started" : "uncertain",
            Message = problem.Message,
            Problem = problem,
        };
    }

    private ChangeResponse ChangeExposureStop(RecordEnvelope stopped)
    {
        JsonElement target = stopped.Body.GetProperty("target");
        Problem problem = EnsureOutwardExposureRequest(stopped, ChangeText(target, "destination")!);
        EstateModel model = session.Load();
        if (WantsExactEffectReview(stopped) || DispositionOf(model, stopped).State != EffectState.Active)
            return HeldChangeResponse(model, stopped);
        if (EffectReviewPolicy.PreparationRefusal(stopped) is { } preparation)
            problem = problem with { Message = problem.Message + " " + EffectReviewText.Bounded(preparation) };
        else if (OperatorReviewStop(stopped))
            problem = problem with { Message = problem.Message + " The review covers the exact operator action's push, opening and merge. "
                + "After the addressed operator signs the rendered request as done, rerun the original operator record command." };
        else if (!MergeRangeStop(stopped))
            problem = problem with { Message = problem.Message + $" After the operator signs the rendered request as done, run vericairn changes observe --operation {stopped.Id} --by <operator-id> --resume. To cancel, use --cancel with a reason." };
        return new(EstateModel.BodyString(stopped, "identity")!, "not-started", problem.Message, false,
            new(stopped.ExpectedPath, stopped.Id, stopped.ComputedHash), Head: ChangeText(target, "head"),
            PullRequest: ChangeText(target, "pullRequest"), Problem: problem);
    }

    private static ChangeResponse ChangeProblem(string message) => ChangeProblem("refused", message);
    private static ChangeResponse ChangeProblem(string code, string message) => new("changes", "not-started", message, false, Problem: new(code, message, []));

    /// <summary>The refusal of a checked push to the declared target branch (FIX-154), never relaxed.</summary>
    internal const string TargetPush = "change.target-push";
    private static ChangeResponse ChangePriorRefusal(RecordEnvelope prior, string message) => new(EstateModel.BodyString(prior, "identity")!,
        EstateModel.BodyString(prior, "status") is "not-started" or "dispatched" ? "uncertain" : EstateModel.BodyString(prior, "status")!, message, false,
        new(prior.ExpectedPath, prior.Id, prior.ComputedHash), Head: ChangeText(prior.Body.GetProperty("target"), "head"), Problem: new("refused", message, []));
    private static bool ChangeOperationRulesForRuntime(RecordEnvelope record) => CheckedChangeFacade.IsOperation(record);
    private static string? ChangeText(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
    private static string Now() => RecordParser.FormatTimestamp(DateTimeOffset.UtcNow);

    private RecordEnvelope? CurrentOperation(string identity)
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            return model.Current("operation").FirstOrDefault(o => EstateModel.BodyString(o, "identity") == identity);
        }
    }
}
