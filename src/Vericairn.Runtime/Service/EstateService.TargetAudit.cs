// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private const string TargetHistory = "target-history";
    private const string AuditQuestion = "How should the target audit findings be resolved? The pinned audit lists every finding.";

    private bool AuditsCheckedMerges(ChangeConfiguration configuration) => !configuration.Declaration.IsLegacy
        || configuration.Provider.Descriptor.Operations.Contains("observe-target-history", StringComparer.Ordinal)
        || CheckedChangeFacade.ResolvePushObservation(Providers, configuration) is not null;

    private sealed record TargetAuditResult(bool Complete, string? Head, int Commits, IReadOnlyList<string> Unmatched,
        IReadOnlyList<string> WorkflowChanges, string? HostVisibility, string? RecordedVisibility, bool RulesDrift)
    {
        internal bool VisibilityDrift => HostVisibility is not null && HostVisibility != RecordedVisibility;
        internal bool NeedsAsk => Unmatched.Count != 0 || WorkflowChanges.Count != 0 || VisibilityDrift || RulesDrift;
    }

    /// <summary>Audit a declared branch's first-parent history against recorded checked merges and record any discrepancies.</summary>
    public ChangeResponse ChangesAudit(ChangesAuditRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        using IDisposable counted = SessionAction("changes audit", PresencePlan(request.By, () => ChangesAuditSigningPlan(request)), TargetAuditSession(request));
        ChangeClaim? audit = null;
        try
        {
            if (ClientOperationActivity.StopRequested)
                return ChangeProblem(DeadlineStopCode, "The command's deadline passed before the audit recorded its intent.");
            lock (gate)
            {
                RequireChangeAuthority(request.By);
                EstateModel model = session.Load();
                if (request.From is not null && (!Patterns.Commit.IsMatch(request.From) || !model.HasRole(request.By, Roles.Operator)))
                    return ChangeProblem("change.audit-baseline", "Only the operator can name an exact starting commit with --from.");
                ChangeConfiguration configuration = ChangeConfigurationFor(model, request.Product, request.Repository, currentDeclaration: true);
                string? baseline = request.From ?? TargetAuditBaseline(model, configuration);
                if (baseline is null)
                    return ChangeProblem("change.audit-baseline", "No checked merge is recorded for this target. The operator can name an exact starting commit with --from.");

                JsonObject body = ChangeIntent(configuration, "change-observe", "change-target-audit:" + Ulid.NewUlid().Value, baseline);
                body["target"]!["observation"] = TargetHistory;
                body["target"]!["baseline"] = baseline;
                WriteOutcome intent = NewRecord(new("operation", request.By, EstateServiceValues.Element(body), $"product:{configuration.Product.Id}"));
                if (!intent.Ok) throw new ChangeWriteException(intent.Problem!);
                audit = new(configuration, request.By, body, intent.Written!);
                DispatchChange(audit, checkDeclaration: false);
            }

            ClientOperationActivity.Report("observing the target branch's first-parent history");
            TargetAuditResult result = ReadTargetAudit(audit, audit.Head, through: null);
            FinishChange(audit, result.Complete ? "observed-success" : "uncertain", AuditMessage(result));
            RecordWritten? ask = result.NeedsAsk ? RaiseTargetAuditAsk(audit.By, audit.Written) : null;
            return ChangeAnswer(audit, result.Complete, AuditMessage(result)) with { Operation = null, Observation = audit.Written, Ask = ask };
        }
        catch (ProviderRefusedException exception) { return ChangeProblem(exception.SharedSummary ?? exception.Message); }
        catch (Exception exception) when (exception is ChangeWriteException or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            const string message = "The target audit could not be recorded completely. Run changes audit again.";
            if (audit is null) return ChangeProblem(message);
            ChangeResponse response = audit.Status == "observed-success" ? ChangeAnswer(audit, false, message) : TryFinishChange(audit, "uncertain", message);
            return response with { Operation = null, Observation = audit.Written };
        }
        finally { audit?.InFlight?.Dispose(); }
    }

    private ChangeResponse WithTargetAudit(ChangeClaim merge, string commit, TargetObservation? targetRun, ChangeResponse response)
    {
        if (!AuditsCheckedMerges(merge.Configuration)) return response;
        string through = commit;
        RecordWritten? groupRun = null;
        if (QueuedMerge(merge.Body) && targetRun is { Complete: true, Group: { } group } && group != commit
            && targetRun.Head == commit && targetRun.Branch == merge.Configuration.Target && Patterns.Commit.IsMatch(group)
            && response.Observation is { } receipt)
        {
            through = group;
            groupRun = receipt;
        }
        try
        {
            string baseline;
            RecordEnvelope? existing;
            lock (gate)
            {
                EstateModel model = session.Load();
                RecordEnvelope[] observations = CompletedMergeAudits(model, merge.Configuration).ToArray();
                existing = observations.FirstOrDefault(audit => ChangeText(audit.Body.GetProperty("target"), "operation") == merge.Written.Id);
                baseline = observations.FirstOrDefault(audit => !AuditNeedsAsk(audit) || FindAuditAsk(model, audit.Reference) is not null) is { } previous
                    ? ChangeText(previous.Body.GetProperty("target"), "observedHead") ?? through
                    : TargetAuditBaseline(model, merge.Configuration) ?? through;
            }
            if (existing is not null)
            {
                RecordWritten recorded = new(existing.ExpectedPath, existing.Id, existing.ComputedHash);
                RecordWritten? recovered = AuditNeedsAsk(existing) ? RaiseTargetAuditAsk(merge.By, recorded) : null;
                return response with { Audit = recorded, AuditAsk = recovered };
            }

            ExpectPresence(merge.By, ObservationPresence(OperationKey(EstateServiceValues.Element(merge.Body)), TargetHistory),
                "the target branch's first-parent history is audited at the checked merge");
            TargetAuditResult result = ObserveChange(merge, TargetHistory, observation =>
            {
                if (groupRun is not null)
                {
                    observation.Body["target"]!["targetRun"] = groupRun.Id;
                    observation.Body["target"]!["targetRunHash"] = groupRun.Hash;
                }
                return ReadTargetAudit(observation, baseline, through);
            }, out RecordWritten audit);
            RecordWritten? ask = result.NeedsAsk ? RaiseTargetAuditAsk(merge.By, audit) : null;
            return response with { Audit = audit, AuditAsk = ask, Message = response.Message + " " + AuditMessage(result) };
        }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException or ChangeWriteException
            or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return response with { Message = response.Message + " The target audit could not be recorded completely. Run changes audit or observe this merge again." };
        }
    }

    private static string? TargetAuditBaseline(EstateModel model, ChangeConfiguration configuration)
    {
        RecordEnvelope? first = RecordedTargetMerges(model, configuration).MinBy(record => record.AtTime);
        if (first is null) return null;
        JsonElement target = first.Body.GetProperty("target");
        return ChangeText(target, "targetHead") is { } head && Patterns.Commit.IsMatch(head) ? head : ChangeText(target, "mergeCommit");
    }

    private static IEnumerable<RecordEnvelope> RecordedTargetMerges(EstateModel model, ChangeConfiguration configuration) => model.Current("operation")
        .Where(record => EstateModel.BodyString(record, "action") == "change-merge" && WithinAuditTarget(model, configuration, record)
            && ChangeText(record.Body.GetProperty("target"), "mergeCommit") is string commit && Patterns.Commit.IsMatch(commit)
            && ChangeOperationRules.LastMergeDispatch(model, record) is not null);

    // An on-demand audit can start after an unchecked commit. Only a merge's audit advances automatic coverage.
    private static IEnumerable<RecordEnvelope> CompletedMergeAudits(EstateModel model, ChangeConfiguration configuration) => model.Current("operation")
        .Where(record => EstateModel.BodyString(record, "action") == "change-observe" && WithinAuditTarget(model, configuration, record)
            && record.Body.GetProperty("target") is { } target && ChangeText(target, "observation") == TargetHistory
            && ChangeText(target, "complete") == "true" && ChangeText(target, "operation") is not null)
        .OrderByDescending(record => record.AtTime);

    private static bool WithinAuditTarget(EstateModel model, ChangeConfiguration configuration, RecordEnvelope record) =>
        EstateModel.BodyString(record, "status") == "observed-success" && EstateModel.BodyString(record, "provider") == configuration.Provider.Provider
        && record.Body.TryGetProperty("target", out JsonElement target) && ChangeText(target, "target") == configuration.Target
        && ChangeText(target, "destination") == configuration.Destination && ChangeText(target, "repository") is { } repository
        && model.ById.TryGetValue(repository, out RecordEnvelope? recordedRepository)
        && model.Chain(recordedRepository)[0] == model.Chain(configuration.Repository)[0];

    private static HashSet<string> CheckedLandings(EstateModel model, ChangeConfiguration configuration)
    {
        Dictionary<string, RecordEnvelope> merges = RecordedTargetMerges(model, configuration).ToDictionary(record => record.Id, StringComparer.Ordinal);
        var landings = new HashSet<string>(merges.Values.Select(merge => ChangeText(merge.Body.GetProperty("target"), "mergeCommit")!), StringComparer.Ordinal);
        foreach (RecordEnvelope record in model.Current("operation"))
        {
            if (EstateModel.BodyString(record, "action") != "change-observe" || !WithinAuditTarget(model, configuration, record)) continue;
            JsonElement target = record.Body.GetProperty("target");
            if (ChangeText(target, "operation") is { } observed && merges.TryGetValue(observed, out RecordEnvelope? merge)
                && ChangeOperationRules.ObservedQueueGroup(model, merge, record) is { } group)
                landings.Add(group);
        }
        return landings;
    }

    private TargetAuditResult ReadTargetAudit(ChangeClaim audit, string baseline, string? through)
    {
        ChangeConfiguration configuration = audit.Configuration;
        using CancellationTokenSource cooperating = ClientOperationActivity.Cooperating(CancellationToken.None);
        TargetHistoryObservation? history = TryObserveChangeFact(() => configuration.Provider.ObserveTargetHistory(configuration.Destination, configuration.Target, baseline, through, cooperating.Token));
        string? visibility = TryObserveChangeFact(() => configuration.Provider.ObserveRepositoryVisibility(configuration.Destination, cooperating.Token)) switch
        {
            RepositoryVisibility.Public => "public",
            RepositoryVisibility.Private => "private",
            RepositoryVisibility.Internal => "internal",
            _ => null,
        };
        RecordEnvelope visibilityRepository = configuration.EffectiveRepository;
        string? recordedVisibility = EstateModel.BodyString(visibilityRepository, "visibility");
        ICheckedChangeCheckPolicy? policy = CheckedChangeFacade.ResolveCheckPolicy(Providers, configuration.Declaration, configuration.Provider);
        (bool wholeRules, bool rulesDrift) = policy is null ? (false, false) : TryObserveChangeFact(() => policy.AuditTargetRules(configuration));

        bool wholeHistory = history is { Complete: true } && WholeTargetHistory(history, baseline, through);
        IReadOnlyList<TargetHistoryCommit> commits = wholeHistory ? history!.Commits : [];
        HashSet<string> checkedLandings;
        lock (gate) checkedLandings = CheckedLandings(session.Load(), configuration);
        // Without a policy the target rules cannot be read. An on-demand audit does not need them when the declaration's approval
        // waives them and no checked merge has landed on the target.
        if (policy is null) wholeRules = through is null && checkedLandings.Count == 0 && CheckedChangeFacade.WaivesTargetRules(configuration.Declaration);
        string[] unmatched = commits.Where(commit => !checkedLandings.Contains(commit.Commit)).Select(commit => commit.Commit).ToArray();
        string[] workflowChanges = commits.Where(commit => commit.QueueWorkflowChanged).Select(commit => commit.Commit).ToArray();
        var result = new TargetAuditResult(wholeHistory && visibility is not null && wholeRules, wholeHistory ? history!.Head : null,
            commits.Count, unmatched, workflowChanges, visibility, recordedVisibility, rulesDrift);
        StoreTargetAudit(audit, baseline, through, visibilityRepository.Reference, result);
        return result;
    }

    private static T TryObserveChangeFact<T>(Func<T> observe)
    {
        try { return observe(); }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException
            or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or OperationCanceledException) { return default!; }
    }

    private static bool WholeTargetHistory(TargetHistoryObservation history, string baseline, string? through) =>
        Patterns.Commit.IsMatch(history.Head) && (through is null || history.Head == through)
        && history.Commits.All(commit => Patterns.Commit.IsMatch(commit.Commit) && commit.Commit != baseline)
        && history.Commits.Select(commit => commit.Commit).Distinct(StringComparer.Ordinal).Count() == history.Commits.Count
        && (history.Commits.Count == 0 ? baseline : history.Commits[^1].Commit) == history.Head;

    private static void StoreTargetAudit(ChangeClaim audit, string baseline, string? through, RecordReference visibilityRepository,
        TargetAuditResult result)
    {
        JsonObject target = audit.Body["target"]!.AsObject();
        target["baseline"] = baseline;
        if (through is not null) target["through"] = through;
        if (result.Head is not null) target["observedHead"] = result.Head;
        if (result.HostVisibility is not null) target["hostVisibility"] = result.HostVisibility;
        target["visibilityRepository"] = visibilityRepository.Id;
        target["visibilityRepositoryHash"] = visibilityRepository.Hash;
        if (result.RecordedVisibility is not null) target["recordedVisibility"] = result.RecordedVisibility;
        target["complete"] = result.Complete ? "true" : "false";
        target["attention"] = result.NeedsAsk ? "true" : "false";
        target["commits"] = result.Commits.ToString(CultureInfo.InvariantCulture);
        target["matched"] = (result.Commits - result.Unmatched.Count).ToString(CultureInfo.InvariantCulture);
        target["unmatched"] = result.Unmatched.Count.ToString(CultureInfo.InvariantCulture);
        target["queueWorkflowChanges"] = result.WorkflowChanges.Count.ToString(CultureInfo.InvariantCulture);
        JsonArray evidence = audit.Body["evidence"]!.AsArray();
        foreach (string commit in result.Unmatched) evidence.Add(new JsonObject { ["summary"] = $"Target commit `{commit}` has no recorded checked merge." });
        foreach (string commit in result.WorkflowChanges) evidence.Add(new JsonObject { ["summary"] = $"Target commit `{commit}` changed the checked-push queue workflow." });
        if (result.VisibilityDrift)
            evidence.Add(new JsonObject { ["summary"] = $"The host reports {result.HostVisibility} visibility. The repository resource records {result.RecordedVisibility}." });
        if (result.RulesDrift)
            evidence.Add(new JsonObject { ["summary"] = "The host target rules differ from the declaration on the merge route or required checked-push check." });
        if (!result.Complete) evidence.Add(new JsonObject { ["summary"] = "Target history, visibility or required host rules could not be observed completely." });
    }

    private static string AuditMessage(TargetAuditResult result) => result.Complete
        ? $"Target audit recorded {result.Commits} commits, {result.Unmatched.Count} without a recorded checked merge, and {result.WorkflowChanges.Count} queue workflow changes."
        : "The target audit recorded an incomplete observation. Run changes audit again after the host can be read.";

    private static bool AuditNeedsAsk(RecordEnvelope audit) => ChangeText(audit.Body.GetProperty("target"), "attention") == "true";

    private static RecordEnvelope? FindAuditAsk(EstateModel model, RecordReference audit) =>
        model.Current("ask").FirstOrDefault(ask => ask.Subject == audit && EstateModel.BodyString(ask, "to") == model.RootOperator
            && EstateModel.BodyString(ask, "question") is { } question && question.StartsWith(AuditQuestion, StringComparison.Ordinal));

    private RecordWritten RaiseTargetAuditAsk(string by, RecordWritten audit)
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope recorded = model.ById[audit.Id];
            if (FindAuditAsk(model, recorded.Reference) is { } existing) return new(existing.ExpectedPath, existing.Id, existing.ComputedHash);
            string[] findings = recorded.Body.GetProperty("evidence").EnumerateArray().Select(item => ChangeText(item, "summary"))
                .OfType<string>().Where(summary => !summary.StartsWith("Target history, visibility", StringComparison.Ordinal)).ToArray();
            // The ask has a text limit. Its exact audit pin retains the complete set of commit identities and findings.
            const int questionLimit = 4000;
            var question = new StringBuilder(AuditQuestion);
            foreach (string finding in findings)
            {
                if (question.Length + 1 + finding.Length > questionLimit) break;
                question.Append(' ').Append(finding);
            }
            ExpectPresence(by, [new("ask", "operation " + audit.Id, "records a question that waits on its principal")],
                "the target audit found discrepancies and asks you how to resolve them");
            JsonObject body = new()
            {
                ["to"] = model.RootOperator!, ["state"] = "open", ["question"] = question.ToString(),
                ["recommendation"] = "Review the pinned target-history observation and reconcile the target branch and host settings.",
                ["consequence"] = "The target audit findings remain unresolved.",
            };
            WriteOutcome result = NewRecord(new("ask", by, EstateServiceValues.Element(body), $"operation:{audit.Id}:{audit.Hash}"));
            if (!result.Ok) throw new ChangeWriteException(result.Problem!);
            return result.Written!;
        }
    }
}
