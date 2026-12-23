// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text;
using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;

namespace Vericairn.Records.Types;

internal abstract partial class ChangeAuditProfile
{
    private static partial ChangeAuditProfile ShippedProfile() => new SoftwareTargetHistory();
}

internal sealed class SoftwareTargetHistory : ChangeAuditProfile
{
    private const int ParentsPerPiece = 11;
    private const int MaxSideParents = 1024 * ParentsPerPiece;
    // Upper bounds on canonical file bytes, including each row's possible findings.
    private const int HistoryRowBytes = 448;
    private const int AdditionRowBytes = 352;
    private const int ParentPieceBytes = 544;
    // Room for the signed envelope, fixed facts, the summary, and findings that can repeat provider text.
    private const int ReceiptOverheadBytes = 8192;

    private static readonly string[] MergePins = ["product", "productHash", "repository", "repositoryHash", "destination", "target", "head"];
    internal override string Kind => PresenceSessionProtocol.TargetHistoryObservation;
    internal override string Recommendation => "Review the pinned target-history observation and reconcile the target branch and host settings.";

    internal static bool Commit(string? value) => value is { Length: 40 } && Patterns.Commit.IsMatch(value);

    private static bool Within(EstateModel model, ChangeAuditScope scope, RecordEnvelope record) =>
        EstateModel.BodyString(record, "provider") == scope.Provider && Fact(record, "target") == scope.Target
        && Fact(record, "destination") == scope.Destination && Fact(record, "repository") is { } repository
        && model.ById.TryGetValue(repository, out RecordEnvelope? recorded) && model.ById.TryGetValue(scope.Repository, out RecordEnvelope? current)
        && model.Chain(recorded)[0] == model.Chain(current)[0];

    private static IEnumerable<RecordEnvelope> Merges(EstateModel model, ChangeAuditScope scope, RecordEnvelope? before) =>
        model.OfType("operation").Where(record => EstateModel.BodyString(record, "action") == "change-merge"
            && EstateModel.BodyString(record, "status") == "observed-success" && Commit(Fact(record, "mergeCommit"))
            && (before is null || GoalRules.Before(record, before)) && Within(model, scope, record) && model.Counts(record)
            && ChangeOperationRules.LastMergeDispatch(model, record) is not null);

    internal override ChangeAuditRange? Range(EstateModel model, ChangeAuditScope scope, RecordEnvelope? merge,
        RecordEnvelope? endpointReceipt, RecordEnvelope? before)
    {
        RecordEnvelope? first = Merges(model, scope, before).OrderBy(record => record.AtTime).ThenBy(record => record.Id, StringComparer.Ordinal).FirstOrDefault();
        string? baseline = first is null ? null : Commit(Fact(first, "targetHead")) ? Fact(first, "targetHead") : Fact(first, "mergeCommit");
        if (merge is null) return baseline is null ? null : new(baseline);
        string? landing = Fact(merge, "mergeCommit");
        if (baseline is null || !Commit(landing)) return null;
        string? group = endpointReceipt is null ? null : QueueGroup(model, merge, endpointReceipt);
        string through = group ?? landing!;
        // Ad hoc observations never advance automatic coverage. A discrepancy advances only once its exact ask exists.
        foreach (RecordEnvelope receipt in model.OfType("operation").Where(receipt => IsReceipt(receipt)
            && Fact(receipt, "complete") == "true" && Fact(receipt, "operation") is { } operation
            && (operation != merge.Id || Fact(receipt, "through") != through)
            && Within(model, scope, receipt) && model.Counts(receipt) && (before is null || GoalRules.Before(receipt, before)))
            .OrderBy(receipt => receipt.AtTime).ThenBy(receipt => receipt.Id, StringComparer.Ordinal))
        {
            if (Fact(receipt, "baseline") == baseline && ProvenCoverage(model, scope, receipt)
                && (!NeedsAsk(receipt) || Ask(model, receipt) is { } ask && (before is null || GoalRules.Before(ask, before))))
                baseline = Fact(receipt, "observedHead");
        }
        return new(baseline!, through, through == landing ? null : endpointReceipt);
    }

    private static bool ProvenCoverage(EstateModel model, ChangeAuditScope scope, RecordEnvelope receipt)
    {
        string? operation = Fact(receipt, "operation");
        if (operation is null || !model.ById.TryGetValue(operation, out RecordEnvelope? merge)
            || receipt.Subject != merge.Reference || !KeepsMergePins(receipt, merge)
            || !Merges(model, scope, receipt).Any(candidate => candidate.Id == merge.Id)
            || EstateModel.BodyString(receipt, "action") != "change-observe"
            || EstateModel.BodyString(receipt, "status") != "observed-success"
            || !model.Chain(receipt).Any(id => EstateModel.BodyString(model.ById[id], "status") == "dispatched")) return false;

        string? through = Fact(receipt, "through");
        string? runId = Fact(receipt, "targetRun");
        string? runHash = Fact(receipt, "targetRunHash");
        if (through == Fact(merge, "mergeCommit"))
        {
            if (runId is not null || runHash is not null) return false;
        }
        else if (runId is null || !model.ById.TryGetValue(runId, out RecordEnvelope? run) || run.ComputedHash != runHash
            || !GoalRules.Before(run, receipt) || QueueGroup(model, merge, run) != through) return false;
        return SettledFactsAgree(model, receipt, scope)
            && ValidFindings(model, false, scope, receipt, receipt.Body.GetProperty("target"));
    }

    private static bool KeepsMergePins(RecordEnvelope receipt, RecordEnvelope merge) =>
        MergePins.All(name => Fact(receipt, name) == Fact(merge, name))
        && (Fact(merge, "declaration") is not { } key || Fact(receipt, "declaration") == key
            && Fact(receipt, "declarationHash") == Fact(merge, "declarationHash"));

    internal static string? QueueGroup(EstateModel model, RecordEnvelope merge, RecordEnvelope run)
    {
        if (run.Type != "operation" || EstateModel.BodyString(run, "action") != "change-observe"
            || EstateModel.BodyString(run, "status") != "observed-success"
            || EstateModel.BodyString(run, "provider") != EstateModel.BodyString(merge, "provider")
            || run.Subject is not { Type: "operation" } subject || subject.Id != merge.Id
            || (subject.Hash is not null && subject.Hash != merge.ComputedHash)
            || Fact(merge, "mergeQueue") != "required" || !Commit(Fact(merge, "mergeCommit"))
            || Fact(run, "operation") != merge.Id || Fact(run, "observation") != "target-run"
            || Fact(run, "mergeQueue") != "required" || Fact(run, "complete") != "true"
            || Fact(run, "mergeCommit") != Fact(merge, "mergeCommit") || Fact(run, "observedHead") != Fact(merge, "mergeCommit")
            || Fact(run, "observedTarget") != Fact(merge, "target") || !MergePins.All(name => Fact(merge, name) == Fact(run, name))
            || !Commit(Fact(run, "queueGroup")) || !model.Counts(run)
            || !model.Chain(run).Any(id => EstateModel.BodyString(model.ById[id], "status") == "dispatched")) return null;
        return Fact(run, "queueGroup");
    }

    private static ILookup<string, string?> CheckedLandings(EstateModel model, ChangeAuditScope scope, RecordEnvelope? before = null) =>
        Merges(model, scope, before).ToLookup(merge => Fact(merge, "mergeCommit")!, merge => Fact(merge, "head"), StringComparer.Ordinal);

    private static HashSet<string> LegacyQueueLandings(EstateModel model, ChangeAuditScope scope, RecordEnvelope before)
    {
        var merges = Merges(model, scope, before).ToDictionary(merge => merge.Id, StringComparer.Ordinal);
        var landings = new HashSet<string>(StringComparer.Ordinal);
        foreach (RecordEnvelope run in model.OfType("operation"))
            if (GoalRules.Before(run, before) && Fact(run, "operation") is { } id
                && merges.TryGetValue(id, out RecordEnvelope? merge) && QueueGroup(model, merge, run) is { } group) landings.Add(group);
        return landings;
    }

    internal sealed record Addition(string Commit, string Landing, IReadOnlyList<string> Parents);

    private static HashSet<string> CoveredAdditions(ILookup<string, string?> checkedMerges, IReadOnlyDictionary<string, Addition> additions)
    {
        var covered = new HashSet<string>(StringComparer.Ordinal);
        foreach (Addition addition in additions.Values)
        {
            if (checkedMerges[addition.Landing].Contains(addition.Commit, StringComparer.Ordinal))
                covered.UnionWith(SideAncestry(addition));

            // A checked landing can itself be reached through the side of a later unchecked merge.
            foreach (string? head in checkedMerges[addition.Commit])
                if (head is not null && additions.TryGetValue(head, out Addition? source)
                    && SideAncestry(addition).Contains(head, StringComparer.Ordinal))
                    covered.UnionWith(SideAncestry(source));
        }
        covered.UnionWith(additions.Keys.Where(checkedMerges.Contains));
        return covered;

        IEnumerable<string> SideAncestry(Addition start)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>();
            pending.Push(start.Commit);
            while (pending.TryPop(out string? sha))
            {
                if (!additions.TryGetValue(sha, out Addition? parent) || parent.Landing != start.Landing || !seen.Add(sha)) continue;
                yield return sha;
                foreach (string ancestor in parent.Parents) pending.Push(ancestor);
            }
        }
    }

    internal static string Unmatched(string commit) => $"Target commit `{commit}` has no recorded checked merge.";
    internal static string Workflow(string commit) => $"Target commit `{commit}` changed the checked-push queue workflow.";
    internal static string Visibility(string host, string? recorded) =>
        $"The host reports {host} visibility. The repository resource records {recorded ?? "no visibility"}.";
    internal const string Drift = "The host target rules differ from the declaration on the merge route or required checked-push check.";

    internal override ILookup<string, string?> CoveredLandings(EstateModel model, ChangeAuditScope scope) =>
        CheckedLandings(model, scope);

    internal override bool AllowsBaseline(EstateModel model, string by, string baseline) =>
        Commit(baseline) && model.HasRole(by, Roles.Operator);

    internal override ChangeAuditRead Unavailable(ChangeAuditRange range, RecordEnvelope resource) =>
        Receipt(range, null, [], [], Array.Empty<string>().ToLookup(commit => commit, _ => (string?)null), null,
            EstateModel.BodyString(resource, "visibility"), false, false,
            "The provider has no target history and visibility capability.");

    internal static ChangeAuditRead Receipt(ChangeAuditRange range, string? head,
        IReadOnlyList<(string Commit, string? Parent, bool Workflow, bool Prior)> rows,
        IReadOnlyList<Addition> additions,
        ILookup<string, string?> covered, string? host, string? recorded, bool drift, bool rewrite, string? gap,
        bool historyComplete = false, long availableBytes = EstateLayout.MaxFileBytes)
    {
        long budget = Math.Max(0, availableBytes - ReceiptOverheadBytes);
        int omittedHistory = rows.Count - (int)Math.Min(rows.Count, budget / HistoryRowBytes);
        if (omittedHistory != 0) rows = rows.Skip(omittedHistory).ToArray();
        budget -= rows.Count * (long)HistoryRowBytes;
        var landings = rows.Select(row => row.Commit).ToHashSet(StringComparer.Ordinal);
        Addition[] retained = additions.Where(addition => landings.Contains(addition.Landing))
            .Take((int)(budget / AdditionRowBytes)).ToArray();
        int omittedAdditions = additions.Count - retained.Length;
        budget -= retained.Length * (long)AdditionRowBytes;

        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["historyVersion"] = "3",
            ["showEvidenceInAsk"] = "true",
            ["rulesDrift"] = drift ? "true" : "false",
            ["rewrite"] = rewrite ? "true" : "false",
        };
        if (head is not null) facts["observedHead"] = head;
        if (host is not null) facts["hostVisibility"] = host;
        if (recorded is not null) facts["recordedVisibility"] = recorded;
        if (gap is not null) facts["gap"] = gap;
        var unmatched = new List<string>();
        var workflows = new List<string>();
        for (int index = 0; index < rows.Count; index++)
        {
            (string commit, string? parent, bool workflow, bool prior) = rows[index];
            bool matched = covered.Contains(commit);
            facts[$"history-{index.ToString(CultureInfo.InvariantCulture)}"] =
                $"{commit} {parent ?? "-"} {(prior ? "prior" : matched ? "checked" : "unmatched")} {(workflow ? "changed" : "same")}";
            if (!prior && !matched) unmatched.Add(Unmatched(commit));
            if (workflow) workflows.Add(Workflow(commit));
        }
        var parentCounts = new int[retained.Length];
        long omittedParents = 0;
        for (int index = 0; index < retained.Length; index++)
        {
            Addition addition = retained[index];
            int count = addition.Parents.Count;
            if (count > MaxSideParents || Pieces(count) * ParentPieceBytes > budget)
            {
                parentCounts[index] = -count;
                omittedParents += count;
                retained[index] = addition with { Parents = [] };
                continue;
            }
            parentCounts[index] = count;
            budget -= Pieces(count) * ParentPieceBytes;
            int piece = 0;
            foreach (string[] parents in addition.Parents.Chunk(ParentsPerPiece))
                facts[ParentKey(index, piece++)] = $"{addition.Commit} {string.Join(' ', parents)}";
        }

        HashSet<string> coveredAdditions = CoveredAdditions(covered, retained.ToDictionary(addition => addition.Commit, StringComparer.Ordinal));
        for (int index = 0; index < retained.Length; index++)
        {
            (string commit, string landing, IReadOnlyList<string> parents) = retained[index];
            bool matched = coveredAdditions.Contains(commit);
            facts[$"addition-{index.ToString(CultureInfo.InvariantCulture)}"] =
                FormattableString.Invariant($"{commit} {landing} {(matched ? "checked" : "unmatched")} {parentCounts[index]} {ParentDigest(parents)}");
            if (!matched) unmatched.Add(Unmatched(commit));
        }
        string? retentionGap = RetentionGap(omittedHistory, omittedAdditions, omittedParents);
        if (retentionGap is not null)
        {
            facts["retentionGap"] = retentionGap;
            facts["omittedHistory"] = omittedHistory.ToString(CultureInfo.InvariantCulture);
            facts["omittedAdditions"] = omittedAdditions.ToString(CultureInfo.InvariantCulture);
        }
        facts["complete"] = gap is null && retentionGap is null ? "true" : "false";
        facts["historyComplete"] = historyComplete && retentionGap is null ? "true" : "false";
        int newlyReachable = rows.Count(row => !row.Prior) + retained.Length;
        facts["commits"] = newlyReachable.ToString(CultureInfo.InvariantCulture);
        facts["matched"] = (newlyReachable - unmatched.Count).ToString(CultureInfo.InvariantCulture);
        facts["unmatched"] = unmatched.Count.ToString(CultureInfo.InvariantCulture);
        facts["queueWorkflowChanges"] = workflows.Count.ToString(CultureInfo.InvariantCulture);
        var findings = new List<string>(unmatched);
        findings.AddRange(workflows);
        if (host is not null && host != recorded) findings.Add(Visibility(host, recorded));
        if (drift) findings.Add(Drift);
        facts["attention"] = findings.Count > 0 || rewrite || retentionGap is not null ? "true" : "false";
        if (gap is not null) findings.Add(gap);
        if (retentionGap is not null) findings.Add(retentionGap);
        string target = range.Through is null ? "" : $" at {range.Through}";
        string summary = $"Target audit{target} recorded {newlyReachable} commits, {unmatched.Count} without a recorded checked merge, and {workflows.Count} queue workflow changes.";
        if (gap is not null || retentionGap is not null)
            summary += " Coverage is incomplete. " + string.Join(' ', new[] { gap, retentionGap }.OfType<string>());
        return new(facts, findings, summary);
    }

    private static string ParentKey(int addition, int piece) => FormattableString.Invariant($"parents-{addition}-{piece}");
    private static int Pieces(int count) => (count + ParentsPerPiece - 1) / ParentsPerPiece;
    private static string ParentDigest(IReadOnlyList<string> parents) => parents.Count == 0 ? "-"
        : ContentHash.Sha256(Encoding.ASCII.GetBytes(string.Join(' ', parents)));

    private static string? RetentionGap(int history, int additions, long parents) => history == 0 && additions == 0 && parents == 0
        ? null
        : FormattableString.Invariant($"The audit evidence limit left {history} first-parent links, {additions} side commits, and {parents} parent links of retained side commits out of the receipt.");

    private static string[] Findings(RecordEnvelope receipt) =>
        receipt.Body.TryGetProperty("evidence", out JsonElement evidence) && evidence.ValueKind == JsonValueKind.Array
        ? [.. evidence.EnumerateArray().Where(item => Text(item, "location") is null).Select(item => Text(item, "summary")).OfType<string>()] : [];

    internal override string Question(RecordEnvelope receipt)
    {
        string introduction = "How should the target audit findings be resolved?";
        const int limit = 4000;
        string[] findings = Findings(receipt);
        string? retentionGap = Fact(receipt, "historyVersion") == "3" ? Fact(receipt, "retentionGap") : null;
        if (retentionGap is not null)
        {
            introduction += " " + retentionGap;
            if (findings.LastOrDefault() == retentionGap) findings = findings[..^1];
        }
        int unmatched = int.Parse(Fact(receipt, "unmatched") ?? "0", CultureInfo.InvariantCulture);
        int included = 0;
        int length = introduction.Length;
        while (included < findings.Length)
        {
            int next = length + 1 + findings[included].Length;
            if (next + Omission(Math.Max(0, unmatched - included - 1), included + 1 < findings.Length, retentionGap is not null).Length > limit) break;
            length = next;
            included++;
        }
        return introduction + (included == 0 ? "" : " " + string.Join(' ', findings.Take(included)))
            + Omission(Math.Max(0, unmatched - included), included < findings.Length, retentionGap is not null);
    }

    private static string Omission(int omitted, bool more, bool limited) => omitted > 0
        ? $" The question leaves out {omitted} unmatched commits. The pinned observation names {(limited ? "the retained commits" : "them all")}."
        : more ? " The pinned observation shows the remaining findings." : "";

    internal override void Validate(ValidationContext context, JsonElement target)
    {
        const string code = "operation.target-history";
        RecordEnvelope receipt = context.Record;
        string? operation = Fact(receipt, "operation");
        string? baseline = Fact(receipt, "baseline");
        string? status = EstateModel.BodyString(receipt, "status");
        string? provider = EstateModel.BodyString(receipt, "provider");
        string? through = Fact(receipt, "through");
        var scope = new ChangeAuditScope(Fact(receipt, "repository") ?? "", provider ?? "",
            Fact(receipt, "destination") ?? "", Fact(receipt, "target") ?? "");
        if (EstateModel.BodyString(receipt, "action") != "change-observe" || (baseline is not null && !Commit(baseline)))
            context.BodyError(code, "A target-history observation uses an exact starting commit.");
        if (operation is null)
        {
            if (receipt.Subject is not { Type: "product" } product || product.Id != Fact(receipt, "product")
                || product.Hash != Fact(receipt, "productHash") || !Commit(baseline) || baseline != Fact(receipt, "head"))
                context.BodyError(code, "An on-demand target audit pins the declared product and its exact baseline.");
            if (!context.CheckingBody && !context.HasRole(receipt.By, Roles.Operator)
                && Range(context.Model, scope, null, null, receipt)?.Baseline != baseline)
                context.Error(code, "Only the operator can choose a different audit baseline.");
        }
        else if (context.Find(operation) is not { } merge || receipt.Subject != merge.Reference || !GoalRules.Before(merge, receipt)
            || !Merges(context.Model, scope, receipt).Any(candidate => candidate.Id == merge.Id)
            || !KeepsMergePins(receipt, merge))
            context.BodyError(code, "An automatic target audit names its confirmed checked merge and keeps its pins.");
        else if (Fact(receipt, "complete") is not null && !context.CheckingBody)
        {
            string? runId = Fact(receipt, "targetRun");
            string? runHash = Fact(receipt, "targetRunHash");
            RecordEnvelope? run = context.Find(runId);
            ChangeAuditRange? expected = Range(context.Model, scope, merge, run, receipt);
            if (expected is null || expected.Baseline != baseline || expected.Through != through
                || expected.EndpointReceipt?.Id != runId || expected.EndpointReceipt?.ComputedHash != runHash
                || run is not null && !GoalRules.Before(run, receipt))
                context.Error(code, "An automatic target audit continues eligible coverage and ends at its exact merge or pinned queue group.");
        }

        if (Fact(receipt, "complete") is not { } complete)
        {
            if (status == "observed-success") context.BodyError(code, "A finished target audit records its coverage and findings.");
            return;
        }

        if (!SettledFactsAgree(context.Model, receipt, scope))
            context.BodyError(code, "The audit's coverage and observation facts must agree.");

        if (!ValidFindings(context.Model, context.CheckingBody, scope, receipt, target))
            context.Error(code, "The target audit must preserve ordered first-parent links, exact counts, and attention consistent with its findings.");
    }

    private static bool SettledFactsAgree(EstateModel model, RecordEnvelope receipt, ChangeAuditScope scope)
    {
        string? status = EstateModel.BodyString(receipt, "status");
        string? head = Fact(receipt, "observedHead");
        string? through = Fact(receipt, "through");
        string? host = Fact(receipt, "hostVisibility");
        string? gap = Fact(receipt, "gap");
        string? linked = Fact(receipt, "historyComplete");
        string? rewrite = Fact(receipt, "rewrite");
        string? complete = Fact(receipt, "complete");
        return complete is "true" or "false" && status == (complete == "true" ? "observed-success" : "uncertain")
            && (complete == "true") == (gap is null && Fact(receipt, "retentionGap") is null)
            && (complete != "true" || linked == "true" && host is not null && rewrite == "false")
            && linked is "true" or "false" && rewrite is "true" or "false"
            && Fact(receipt, "rulesDrift") is "true" or "false"
            && Fact(receipt, "showEvidenceInAsk") == "true" && Commit(Fact(receipt, "baseline"))
            && (head is null || Commit(head)) && (through is null || head is null || through == head)
            && host is null or "private" or "public" or "internal"
            && Fact(receipt, "recordedVisibility") == (model.ById.TryGetValue(scope.Repository, out RecordEnvelope? repository)
                ? EstateModel.BodyString(repository, "visibility") : null);
    }

    private static bool ValidFindings(EstateModel model, bool checkingBody, ChangeAuditScope scope, RecordEnvelope receipt, JsonElement target)
    {
        string? head = Fact(receipt, "observedHead");
        string? baseline = Fact(receipt, "baseline");
        string? host = Fact(receipt, "hostVisibility");
        string? recorded = Fact(receipt, "recordedVisibility");
        string? gap = Fact(receipt, "gap");
        bool drift = Fact(receipt, "rulesDrift") == "true";
        bool linked = Fact(receipt, "historyComplete") == "true";
        bool rewrite = Fact(receipt, "rewrite") == "true";
        string? version = Fact(receipt, "historyVersion");
        if (!Count("commits", out int total) || !Count("matched", out int matched) || !Count("unmatched", out int unmatched)
            || !Count("queueWorkflowChanges", out int workflowCount) || total - matched != unmatched
            || version is not (null or "2" or "3")) return false;
        int rowCount = target.EnumerateObject().Count(fact => fact.Name.StartsWith("history-", StringComparison.Ordinal));
        int additionCount = target.EnumerateObject().Count(fact => fact.Name.StartsWith("addition-", StringComparison.Ordinal));
        int parentPieces = target.EnumerateObject().Count(fact => fact.Name.StartsWith("parents-", StringComparison.Ordinal));
        string? retentionGap = Fact(receipt, "retentionGap");
        int omittedHistory = 0, omittedAdditions = 0;
        if (workflowCount > rowCount || version is null && additionCount != 0
            || version != "3" && (parentPieces != 0 || retentionGap is not null)
            || retentionGap is not null && (linked || !Count("omittedHistory", out omittedHistory)
                || !Count("omittedAdditions", out omittedAdditions))
            || retentionGap is null && (target.TryGetProperty("omittedHistory", out _) || target.TryGetProperty("omittedAdditions", out _)))
            return false;
        var uncheckedCommits = new List<string>();
        var workflows = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        ILookup<string, string?>? checkedCommits = checkingBody ? null : CheckedLandings(model, scope, receipt);
        // Older receipts retain their exact attribution so their signed asks remain recoverable.
        HashSet<string>? legacyGroups = !checkingBody && version is null ? LegacyQueueLandings(model, scope, receipt) : null;
        int priorCount = 0;
        string? prior = linked ? baseline : null;
        for (int i = 0; i < rowCount; i++)
        {
            string? row = Text(target, $"history-{i.ToString(CultureInfo.InvariantCulture)}");
            string[] parts = row?.Split(' ') ?? [];
            if (parts.Length != 4 || !Commit(parts[0]) || parts[0] == baseline || !seen.Add(parts[0])
                || parts[1] != "-" && !Commit(parts[1]) || (prior is not null && prior != parts[1])
                || parts[3] is not ("changed" or "same")) return false;
            if (parts[2] == "prior" && version is not null && rewrite) priorCount++;
            else if (parts[2] is not ("checked" or "unmatched")
                || checkedCommits is not null && (parts[2] == "checked") != (checkedCommits.Contains(parts[0])
                    || legacyGroups?.Contains(parts[0]) == true)) return false;
            if (parts[2] == "unmatched") uncheckedCommits.Add(Unmatched(parts[0]));
            if (parts[3] == "changed") workflows.Add(Workflow(parts[0]));
            prior = parts[0];
        }
        if ((rowCount > 0 || linked) && (head is null || head != prior) || total != rowCount - priorCount + additionCount
            || workflows.Count != workflowCount)
            return false;
        var landings = new HashSet<string>(seen, StringComparer.Ordinal);
        var additions = new Dictionary<string, Addition>(StringComparer.Ordinal);
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        long omittedParents = 0;
        int usedPieces = 0;
        for (int i = 0; i < additionCount; i++)
        {
            string? row = Text(target, $"addition-{i.ToString(CultureInfo.InvariantCulture)}");
            string[] parts = row?.Split(' ') ?? [];
            if (parts.Length < 3 || !Commit(parts[0]) || parts[0] == baseline || !seen.Add(parts[0]) || !landings.Contains(parts[1])
                || parts[2] is not ("checked" or "unmatched")) return false;
            string[]? parents;
            if (version == "3")
            {
                if (parts.Length != 5 || !int.TryParse(parts[3], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int count)
                    || count == int.MinValue || parts[3] != count.ToString(CultureInfo.InvariantCulture)
                    || count > MaxSideParents) return false;
                omittedParents -= Math.Min(0, count);
                parents = ReadParents(target, i, parts[0], Math.Max(0, count));
                if (parents is null || parts[4] != ParentDigest(parents)) return false;
                usedPieces += Pieces(parents.Length);
            }
            else parents = parts[3..];
            if (parents.Any(parent => parent == parts[0] || !Commit(parent)) || parents.Distinct(StringComparer.Ordinal).Count() != parents.Length)
                return false;
            additions.Add(parts[0], new(parts[0], parts[1], parents));
            if (parts[2] == "unmatched") uncheckedCommits.Add(Unmatched(parts[0]));
            else claimed.Add(parts[0]);
        }
        if (usedPieces != parentPieces || retentionGap != RetentionGap(omittedHistory, omittedAdditions, omittedParents)
            || uncheckedCommits.Count != unmatched || checkedCommits is not null && !CoveredAdditions(checkedCommits, additions).SetEquals(claimed)) return false;
        var findings = new List<string>(uncheckedCommits);
        findings.AddRange(workflows);
        if (host is not null && host != recorded) findings.Add(Visibility(host, recorded));
        if (drift) findings.Add(Drift);
        if (gap is not null) findings.Add(gap);
        if (retentionGap is not null) findings.Add(retentionGap);
        bool attention = uncheckedCommits.Count != 0 || workflows.Count != 0 || host is not null && host != recorded || drift
            || rewrite || retentionGap is not null;
        return Fact(receipt, "attention") == (attention ? "true" : "false") && findings.SequenceEqual(Findings(receipt), StringComparer.Ordinal);

        bool Count(string name, out int value) => int.TryParse(Text(target, name), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static string[]? ReadParents(JsonElement target, int addition, string commit, int count)
    {
        var parents = new string[count];
        for (int piece = 0, start = 0; start < count; piece++, start += ParentsPerPiece)
        {
            string[] parts = Text(target, ParentKey(addition, piece))?.Split(' ') ?? [];
            int length = Math.Min(ParentsPerPiece, count - start);
            if (parts.Length != length + 1 || parts[0] != commit) return null;
            Array.Copy(parts, 1, parents, start, length);
        }
        return parents;
    }
}
