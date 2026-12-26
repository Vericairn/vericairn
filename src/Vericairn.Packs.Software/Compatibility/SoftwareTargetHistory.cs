// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Runtime.CompilerServices;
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

internal sealed partial class SoftwareTargetHistory : ChangeAuditProfile
{
    private const int InlineParents = 9;
    private const int ParentsPerPiece = 11;
    private const int LegacyMaxSideParents = 1024 * ParentsPerPiece;
    private const string LegacyCompactVersion = "4";
    private const string CurrentVersion = "5";

    private static readonly string[] MergePins = ["product", "productHash", "repository", "repositoryHash", "destination", "target", "head"];
    internal override string Kind => PresenceSessionProtocol.TargetHistoryObservation;
    internal override string Recommendation => "Review the pinned target-history observation and reconcile the target branch and host settings.";

    internal static bool Commit(string? value) => value is { Length: 40 } && Patterns.Commit.IsMatch(value);

    private static bool Within(EstateModel model, ChangeAuditScope scope, RecordEnvelope record) => ScopeOf(record) is var own
        && own.Provider == scope.Provider && own.Target == scope.Target && own.Destination == scope.Destination
        && model.ById.TryGetValue(own.Repository, out RecordEnvelope? recorded) && model.ById.TryGetValue(scope.Repository, out RecordEnvelope? current)
        && (recorded == current || model.Chain(recorded)[0] == model.Chain(current)[0]);

    // Every model judges all records again. What a record says is in its own bytes and never changes, so it is read once and kept only as
    // long as the record itself is in memory. Nothing here rests on another record.
    private static readonly ConditionalWeakTable<RecordEnvelope, Statement> Statements = new();
    private static Statement StatementOf(RecordEnvelope record) => Statements.GetValue(record, static record => new(record));
    private static ChangeAuditScope ScopeOf(RecordEnvelope record) => StatementOf(record).Scope;
    private static Reading? ReadingOf(RecordEnvelope receipt) => StatementOf(receipt).Reading.Value;
    private static new string? Fact(RecordEnvelope record, string name) =>
        StatementOf(record).Facts is { } facts ? facts.GetValueOrDefault(name) : ChangeAuditProfile.Fact(record, name);

    /// <summary>What a record says about a target: whether it is a confirmed merge or the receipt of an audit, its facts, and what it read.</summary>
    private sealed class Statement
    {
        internal Statement(RecordEnvelope record)
        {
            Scope = new(ChangeAuditProfile.Fact(record, "repository") ?? "", EstateModel.BodyString(record, "provider") ?? "",
                ChangeAuditProfile.Fact(record, "destination") ?? "", ChangeAuditProfile.Fact(record, "target") ?? "");
            Reading = new(() => ReadForm(record));
            IsReceipt = Shipped.IsReceipt(record);
            IsLanded = EstateModel.BodyString(record, "action") == "change-merge" && EstateModel.BodyString(record, "status") == "observed-success"
                && Commit(ChangeAuditProfile.Fact(record, "mergeCommit"));
            if (!IsLanded && !Shipped.IsAudit(record)) return;
            Facts = new(StringComparer.Ordinal);
            foreach (JsonProperty fact in record.Body.GetProperty("target").EnumerateObject())
                if (fact.Value.ValueKind == JsonValueKind.String) Facts[fact.Name] = fact.Value.GetString()!;
        }

        internal ChangeAuditScope Scope { get; }
        internal bool IsLanded { get; }
        internal bool IsReceipt { get; }
        internal Dictionary<string, string>? Facts { get; }
        internal Lazy<Reading?> Reading { get; }
    }

    internal override bool MatchesTarget(EstateModel model, ChangeAuditScope scope, RecordEnvelope receipt) =>
        Within(model, scope, receipt);

    internal override ChangeAuditRange? Range(EstateModel model, ChangeAuditScope scope, RecordEnvelope? merge, RecordEnvelope? endpointReceipt)
    {
        string? through = null;
        if (merge is not null && !Commit(through = Endpoint(model, merge, endpointReceipt))) return null;
        return AuditsOf(model, scope).Start(merge, through) is not { } start ? null
            : new(start, through, through == (merge is null ? null : Fact(merge, "mergeCommit")) ? null : endpointReceipt);
    }

    // An audit of a merge ends at the merge, or at the queue group that a pinned run proves to have brought it in.
    private static string? Endpoint(EstateModel model, RecordEnvelope merge, RecordEnvelope? run) =>
        (run is null ? null : QueueGroup(model, merge, run)) ?? Fact(merge, "mergeCommit");

    private static bool ProvenCoverage(EstateModel model, Audits audits, ChangeAuditScope scope, RecordEnvelope receipt)
    {
        string? operation = Fact(receipt, "operation");
        if (operation is null || !model.ById.TryGetValue(operation, out RecordEnvelope? merge)
            || receipt.Subject != merge.Reference || !KeepsMergePins(receipt, merge) || !audits.Lands(merge, receipt)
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
        return SettledFactsAgree(receipt) && VisibilityPinMatches(model, receipt, scope) && audits.Credits(receipt);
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

    internal sealed record Addition(string Commit, string Landing, IReadOnlyList<string> Parents, int OmittedParents = 0);

    private static HashSet<string> CoveredAdditions(Func<string, IEnumerable<string?>> checkedMerges, IReadOnlyDictionary<string, Addition> additions,
        bool excludeFirstParent = true, HashSet<string>? knownLandings = null)
    {
        var covered = new HashSet<string>(StringComparer.Ordinal);
        foreach (Addition addition in additions.Values)
        {
            // A first-parent landing owns only its newly reachable side commits.
            if (checkedMerges(addition.Landing).Contains(addition.Commit, StringComparer.Ordinal))
                covered.UnionWith(SideAncestry(addition));

            // A checked merge reached as a side commit may share its introducing landing with
            // commits behind its first parent. Only the head's contribution is covered.
            foreach (string? head in checkedMerges(addition.Commit))
            {
                if (head is null || !additions.TryGetValue(head, out Addition? source)
                    || !SideAncestry(addition).Contains(head, StringComparer.Ordinal)) continue;

                if (!excludeFirstParent)
                    covered.UnionWith(SideAncestry(source));
                else if (FirstParentAncestry(addition) is { } excluded)
                    covered.UnionWith(SideAncestry(source).Except(excluded, StringComparer.Ordinal));
            }
        }
        covered.UnionWith(additions.Keys.Where(commit => checkedMerges(commit).Any()));
        return covered;

        HashSet<string>? FirstParentAncestry(Addition merge)
        {
            if (merge.Parents.Count == 0)
                return merge.OmittedParents == 0 ? new(StringComparer.Ordinal) : null;

            string first = merge.Parents[0];
            if (!additions.TryGetValue(first, out Addition? parent))
                return KnownBoundary(first) ? new(StringComparer.Ordinal) : null;
            if (parent.Landing != merge.Landing) return new(StringComparer.Ordinal);

            HashSet<string> ancestry = SideAncestry(parent).ToHashSet(StringComparer.Ordinal);
            // Missing exclusion evidence must never restore credit after retention drops links.
            return ancestry.All(sha => additions[sha].OmittedParents == 0 && additions[sha].Parents.All(KnownBoundary))
                ? ancestry : null;
        }

        bool KnownBoundary(string commit) =>
            knownLandings is null || additions.ContainsKey(commit) || knownLandings.Contains(commit);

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

    internal static string Unmatched(string commit) => $"Target commit `{commit}`{Unchecked}";
    internal static string Workflow(string commit) => $"Target commit `{commit}` changed the checked-push queue workflow.";
    internal static string Visibility(string host, string? recorded) =>
        $"{VisibilityStart}{host} visibility. The repository resource records {recorded ?? "no visibility"}.";

    // Before the visibility revision was pinned every difference was a finding, and those receipts keep theirs.
    private static bool RaisesVisibilityFinding(string host, string? recorded, bool historical = false) =>
        host != recorded && (host == "public" || historical);

    internal override ILookup<string, string?> CoveredLandings(EstateModel model, ChangeAuditScope scope) =>
        AuditsOf(model, scope).Merges.ToLookup(merge => Fact(merge, "mergeCommit")!, merge => Fact(merge, "head"), StringComparer.Ordinal);

    internal override bool AllowsBaseline(EstateModel model, string by, string baseline) =>
        Commit(baseline) && model.HasRole(by, Roles.Operator);

    internal override ChangeAuditRead Unavailable(ChangeAuditRange range, RecordEnvelope resource) =>
        Receipt(range, null, [], [], Array.Empty<string>().ToLookup(commit => commit, _ => (string?)null), null,
            resource, [], false, NoCapability);

    internal static ChangeAuditRead Receipt(ChangeAuditRange range, string? head,
        IReadOnlyList<(string Commit, string? Parent, bool Workflow, bool Prior)> rows,
        IReadOnlyList<Addition> additions,
        ILookup<string, string?> covered, string? host, RecordEnvelope visibilityRepository, IReadOnlyList<string> drift, bool rewrite, string? gap,
        bool historyComplete = false, long availableBytes = EstateLayout.MaxFileBytes, bool historyAttention = false,
        Func<ChangeAuditRead, long>? measureReceipt = null)
    {
        string? recorded = EstateModel.BodyString(visibilityRepository, "visibility");
        HashSet<string> originallyCovered = CoveredAdditions(commit => covered[commit], additions.ToDictionary(addition => addition.Commit, StringComparer.Ordinal));
        IReadOnlyList<Addition> eligible = additions;
        long parentCount = additions.Sum(addition => (long)addition.Parents.Count);
        ChangeAuditRead complete = Build(rows.Count, additions.Count, parentCount);
        if (measureReceipt is null || measureReceipt(complete) <= availableBytes) return complete;

        // Keep the latest landings, then their side commits, then their ordered parent links.
        // Find the largest prefix that can possibly fit, then measure each candidate from there.
        // The lower bound has all retained rows, pieces and definitive findings. It excludes only
        // the retention explanation and the new credit counts. Each additional link adds at
        // least one 40-character ID and a separator to its parent pieces. A shorter count
        // token can save only the separator and digits of one 32-bit count.
        if (FitParents(rows.Count, additions.Count, parentCount - 1) is { } parentFit) return parentFit;
        if (FitAdditions(rows.Count, additions.Count - 1) is { } additionFit) return additionFit;
        if (Fit(rows.Count - 1, count => Build((int)count, 0, 0, lower: true),
            count => Build((int)count, 0, 0)) is { } landingFit)
        {
            int retainedRows = (int)landingFit.Count;
            var retainedLandings = rows.Skip(rows.Count - retainedRows).Select(row => row.Commit).ToHashSet(StringComparer.Ordinal);
            eligible = additions.Where(addition => retainedLandings.Contains(addition.Landing)).ToArray();
            return FitAdditions(retainedRows, eligible.Count) ?? landingFit.Read;
        }
        return Build(0, 0, 0);

        ChangeAuditRead? FitAdditions(int retainedRows, int last)
        {
            // Restoring a parent link can restore checked credit and make the receipt smaller.
            // Try the parent prefixes for each side count before dropping another commit.
            return Fit(last, count => Build(retainedRows, (int)count, 0, lower: true), count =>
            {
                long links = eligible.Take((int)count).Sum(addition => (long)addition.Parents.Count);
                return FitParents(retainedRows, (int)count, links);
            })?.Read;
        }

        ChangeAuditRead? FitParents(int retainedRows, int retainedAdditions, long last) =>
            Fit(last, count => Build(retainedRows, retainedAdditions, count, lower: true),
                count => Build(retainedRows, retainedAdditions, count))?.Read;

        (long Count, ChangeAuditRead Read)? Fit(long last, Func<long, ChangeAuditRead> lowerBound,
            Func<long, ChangeAuditRead?> candidate)
        {
            if (last < 0 || measureReceipt(lowerBound(0)) > availableBytes) return null;
            long low = 0;
            long high = last;
            while (low < high)
            {
                long middle = low + (high - low + 1) / 2;
                if (measureReceipt(lowerBound(middle)) <= availableBytes) low = middle;
                else high = middle - 1;
            }
            for (long count = low; count >= 0; count--)
            {
                if (candidate(count) is { } result && measureReceipt(result) <= availableBytes) return (count, result);
            }
            return null;
        }

        ChangeAuditRead Build(int rowCount, int additionCount, long parentLimit, bool lower = false)
        {
            var facts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["historyVersion"] = CurrentVersion,
                ["showEvidenceInAsk"] = "true",
                ["rulesDrift"] = drift.Count > 0 ? "true" : "false",
                ["rewrite"] = rewrite ? "true" : "false",
                ["visibilityRepository"] = visibilityRepository.Id,
                ["visibilityRepositoryHash"] = visibilityRepository.ComputedHash,
            };
            if (head is not null) facts["observedHead"] = head;
            if (host is not null) facts["hostVisibility"] = host;
            if (recorded is not null) facts["recordedVisibility"] = recorded;
            if (gap is not null) facts["gap"] = gap;
            if (historyAttention) facts["historyAttention"] = "true";
            var unmatched = new List<string>();
            var workflows = new List<string>();
            int priorCount = 0;
            for (int index = 0; index < rowCount; index++)
            {
                (string commit, string? parent, bool workflow, bool prior) = rows[rows.Count - rowCount + index];
                bool matched = covered.Contains(commit);
                facts[$"history-{index.ToString(CultureInfo.InvariantCulture)}"] =
                    $"{commit} {parent ?? "-"} {(prior ? "prior" : matched ? "checked" : "unmatched")} {(workflow ? "changed" : "same")}";
                if (prior) priorCount++;
                else if (!matched) unmatched.Add(Unmatched(commit));
                if (workflow) workflows.Add(Workflow(commit));
            }

            var retained = new Dictionary<string, Addition>(additionCount, StringComparer.Ordinal);
            long remaining = parentLimit;
            long omittedParents = 0;
            for (int index = 0; index < additionCount; index++)
            {
                Addition addition = eligible[index];
                int count = (int)Math.Min(remaining, addition.Parents.Count);
                int omitted = addition.Parents.Count - count;
                remaining -= count;
                omittedParents += omitted;
                IReadOnlyList<string> parents = omitted == 0 ? addition.Parents : addition.Parents.Take(count).ToArray();
                retained.Add(addition.Commit, addition with { Parents = parents, OmittedParents = omitted });
            }
            bool omittedEvidence = rowCount != rows.Count || additionCount != additions.Count || omittedParents != 0;
            HashSet<string>? knownLandings = (historyAttention || additionCount != additions.Count) && !lower
                ? rows.Skip(rows.Count - rowCount).Select(row => row.Commit).Append(range.Baseline).ToHashSet(StringComparer.Ordinal) : null;
            HashSet<string> stillCovered = (omittedEvidence || historyAttention) && !lower
                ? CoveredAdditions(commit => covered[commit], retained, knownLandings: knownLandings) : originallyCovered;
            int notEstablished = 0;
            for (int index = 0; index < additionCount; index++)
            {
                Addition original = eligible[index];
                Addition addition = retained[original.Commit];
                IReadOnlyList<string> parents = addition.Parents;
                int omitted = original.Parents.Count - parents.Count;
                string count = omitted == 0 ? parents.Count.ToString(CultureInfo.InvariantCulture)
                    : FormattableString.Invariant($"{parents.Count}/{omitted}");
                string credit;
                if (stillCovered.Contains(addition.Commit)) credit = "checked";
                else if (originallyCovered.Contains(addition.Commit))
                {
                    credit = "unknown";
                    notEstablished++;
                }
                else
                {
                    credit = "unmatched";
                    unmatched.Add(Unmatched(addition.Commit));
                }
                string key = $"addition-{index.ToString(CultureInfo.InvariantCulture)}";
                string header = $"{addition.Commit} {addition.Landing} {credit}";
                if (original.Parents.Count <= InlineParents)
                {
                    // The earlier inline form fits up to nine parents in one fact. Keep that density
                    // for short lists so those ranges still fit in a signed receipt.
                    if (parents.Count > 0) header += " " + string.Join(' ', parents);
                    if (omitted > 0) header += FormattableString.Invariant($" /{omitted}");
                    facts[key] = header;
                    continue;
                }
                facts[key] = $"{header} {count} {ParentDigest(parents)}";
                int piece = 0;
                foreach (string[] part in parents.Chunk(ParentsPerPiece))
                    facts[ParentKey(index, piece++)] = $"{addition.Commit} {string.Join(' ', part)}";
            }

            string? retentionGap = lower ? null : RetentionGap(rows.Count - rowCount, additions.Count - additionCount, omittedParents, CurrentVersion);
            if (retentionGap is not null)
            {
                facts["retentionGap"] = retentionGap;
                facts["omittedHistory"] = (rows.Count - rowCount).ToString(CultureInfo.InvariantCulture);
                facts["omittedAdditions"] = (additions.Count - additionCount).ToString(CultureInfo.InvariantCulture);
            }
            facts["complete"] = gap is null && !omittedEvidence ? "true" : "false";
            facts["historyComplete"] = historyComplete && !omittedEvidence ? "true" : "false";
            int newlyReachable = rowCount - priorCount + additionCount;
            facts["commits"] = newlyReachable.ToString(CultureInfo.InvariantCulture);
            if (notEstablished > 0) facts["notEstablished"] = notEstablished.ToString(CultureInfo.InvariantCulture);
            facts["matched"] = (newlyReachable - unmatched.Count - notEstablished).ToString(CultureInfo.InvariantCulture);
            facts["unmatched"] = unmatched.Count.ToString(CultureInfo.InvariantCulture);
            facts["queueWorkflowChanges"] = workflows.Count.ToString(CultureInfo.InvariantCulture);
            var findings = new List<string>(unmatched);
            if (notEstablished > 0) findings.Add(NotEstablished(notEstablished));
            findings.AddRange(workflows);
            if (host is not null && RaisesVisibilityFinding(host, recorded)) findings.Add(Visibility(host, recorded));
            findings.AddRange(drift);
            facts["attention"] = findings.Count > 0 || rewrite || omittedEvidence || historyAttention ? "true" : "false";
            if (gap is not null) findings.Add(gap);
            if (retentionGap is not null) findings.Add(retentionGap);
            string target = range.Through is null ? "" : $" at {range.Through}";
            string summary = $"Target audit{target} recorded {newlyReachable} commits, {unmatched.Count} without a recorded checked merge, and {workflows.Count} queue workflow changes.";
            if (notEstablished > 0) summary += " " + NotEstablished(notEstablished);
            if (gap is not null || retentionGap is not null) summary += " Coverage is incomplete.";
            if (gap is not null) summary += " " + gap;
            if (omittedParents > 0 && retentionGap is not null) summary += " " + retentionGap;
            return new(facts, findings, summary);
        }
    }

    private static string ParentKey(int addition, int piece) => FormattableString.Invariant($"parents-{addition}-{piece}");
    private static int Pieces(int count) => (count + ParentsPerPiece - 1) / ParentsPerPiece;
    private static string ParentDigest(IReadOnlyList<string> parents) => parents.Count == 0 ? "-"
        : ContentHash.Sha256(Encoding.ASCII.GetBytes(string.Join(' ', parents)));

    private const string CreditStart = "Checked merge credit was not established for ";
    private static string NotEstablished(int count) =>
        FormattableString.Invariant($"{CreditStart}{count} retained side commits. The pinned observation identifies them.");

    private static string? RetentionGap(int history, int additions, long parents, string? version)
    {
        if (history == 0 && additions == 0 && parents == 0) return null;
        if (!Compact(version))
            return FormattableString.Invariant($"The audit evidence limit left {history} first-parent links, {additions} side commits, and {parents} parent links of retained side commits out of the receipt.");
        var omitted = new List<string>();
        if (history > 0) omitted.Add(FormattableString.Invariant($"{history} first-parent links"));
        if (additions > 0) omitted.Add(FormattableString.Invariant($"{additions} side commits"));
        if (parents > 0) omitted.Add(FormattableString.Invariant($"{parents} parent links of retained side commits"));
        return $"Evidence omitted: {string.Join(", ", omitted)}.";
    }

    private static bool Compact(string? version) => version is LegacyCompactVersion or CurrentVersion;

    private static string[] Findings(RecordEnvelope receipt) =>
        receipt.Body.TryGetProperty("evidence", out JsonElement evidence) && evidence.ValueKind == JsonValueKind.Array
        ? [.. evidence.EnumerateArray().Where(item => Text(item, "location") is null).Select(item => Text(item, "summary")).OfType<string>()] : [];

    // How every revision of the question says that its pinned observation names findings that it does not.
    private const string LeavesOut = " The question leaves out ";
    private const string EarlierLeavesOut = " The pinned observation shows the remaining findings.";
    private const string Unchecked = " has no recorded checked merge.";

    // The order of the question, for every kind of finding. First what is wrong: the gap, which says when the target may have been
    // rewritten, and each finding about the host. Then the counts. Then the commits, as many as fit, and how many more the record names.
    // A long list of commits then pushes out neither a kind of finding nor what tells one ask from another.
    internal override string Question(RecordEnvelope receipt, IReadOnlyList<string> findings)
    {
        const int limit = 4000;
        var asked = findings.ToHashSet(StringComparer.Ordinal);
        string[] shown = Findings(receipt);
        string[] gap = Sentences(Fact(receipt, "gap"));
        // The host's count stays beside the gap that it belongs to.
        bool counted = gap.Any(sentence => asked.Contains(sentence) && sentence is not (VisibilityUnread or RulesUnread));
        string[] leading = [.. gap.Where(sentence => asked.Contains(sentence) || counted && HostCount().IsMatch(sentence)),
            .. new[] { VisibilityFinding(shown) }.Concat(Drifts(shown)).Append(Fact(receipt, "retentionGap")).OfType<string>().Where(asked.Contains),
            .. asked.Where(finding => finding.StartsWith(CreditStart, StringComparison.Ordinal))];
        string question = string.Join(' ', leading.Prepend("How should the target audit findings be resolved?"));
        string[] rest = [.. shown.Where(asked.Contains).Except(leading, StringComparer.Ordinal)];
        int unmatched = rest.Count(finding => finding.EndsWith(Unchecked, StringComparison.Ordinal));
        int included = 0;
        int length = question.Length;
        while (included < rest.Length)
        {
            int next = length + 1 + rest[included].Length;
            if (next + Omission(included + 1).Length > limit) break;
            length = next;
            included++;
        }
        return string.Join(' ', rest.Take(included).Prepend(question)) + Omission(included);

        string Omission(int count)
        {
            if (count == rest.Length) return "";
            int commits = Math.Max(0, unmatched - count);
            int others = rest.Length - count - commits;
            return LeavesOut + (commits > 0 ? FormattableString.Invariant($"{commits} unmatched commits") : "") + (commits > 0 && others > 0 ? " and " : "")
                + (others > 0 ? FormattableString.Invariant($"{others} queue workflow changes") : "")
                + $". The pinned observation names {(Fact(receipt, "retentionGap") is null ? "them all" : "the retained commits")}.";
        }
    }

    internal override void Validate(ValidationContext context, JsonElement target)
    {
        const string code = "operation.target-history";
        RecordEnvelope receipt = context.Record;
        string? operation = Fact(receipt, "operation");
        string? baseline = Fact(receipt, "baseline");
        string? status = EstateModel.BodyString(receipt, "status");
        string? through = Fact(receipt, "through");
        ChangeAuditScope scope = ScopeOf(receipt);
        if (EstateModel.BodyString(receipt, "action") != "change-observe" || (baseline is not null && !Commit(baseline)))
            context.BodyError(code, "A target-history observation uses an exact starting commit.");
        if (operation is null)
        {
            if (receipt.Subject is not { Type: "product" } product || product.Id != Fact(receipt, "product")
                || product.Hash != Fact(receipt, "productHash") || !Commit(baseline) || baseline != Fact(receipt, "head"))
                context.BodyError(code, "An on-demand target audit pins the declared product and its exact baseline.");
            if (!context.CheckingBody && !context.HasRole(receipt.By, Roles.Operator)
                && !AuditsOf(context.Model, scope).MayStart(receipt, baseline, afterAudit: false))
                context.Error(code, "Only the operator can choose a different audit baseline.");
        }
        else if (context.Find(operation) is not { } merge || receipt.Subject != merge.Reference || !GoalRules.Before(merge, receipt)
            || !AuditsOf(context.Model, scope).Lands(merge, receipt)
            || !KeepsMergePins(receipt, merge))
            context.BodyError(code, "An automatic target audit names its confirmed checked merge and keeps its pins.");
        else if (Fact(receipt, "complete") is not null && !context.CheckingBody)
        {
            string? runId = Fact(receipt, "targetRun");
            string? runHash = Fact(receipt, "targetRunHash");
            RecordEnvelope? run = context.Find(runId);
            string? end = Endpoint(context.Model, merge, run);
            RecordEnvelope? proof = end == Fact(merge, "mergeCommit") ? null : run;
            // Where the next audit starts depends on all that is on record. This one rests on what was there when it was made, so it keeps
            // its start whatever comes later, also from another clone. What it covers is judged where the next audit starts.
            if (!AuditsOf(context.Model, scope).MayStart(receipt, baseline, afterAudit: true) || end != through
                || proof?.Id != runId || proof?.ComputedHash != runHash || run is not null && !GoalRules.Before(run, receipt))
                context.Error(code, "An automatic target audit continues eligible coverage and ends at its exact merge or pinned queue group.");
        }

        if (Fact(receipt, "complete") is not { } complete)
        {
            if (status == "observed-success") context.BodyError(code, "A finished target audit records its coverage and findings.");
            return;
        }

        if (!SettledFactsAgree(receipt))
            context.BodyError(code, "The audit's coverage and observation facts must agree.");

        if (!VisibilityPinMatches(context.Model, receipt, scope))
            context.BodyError(code, "The audit must pin the exact repository revision used for the visibility comparison.");

        if (ReadingOf(receipt) is null || !context.CheckingBody && !AuditsOf(context.Model, scope).Credits(receipt))
            context.Error(code, "The target audit must preserve ordered first-parent links, exact counts, and attention consistent with its findings.");
    }

    internal static bool SettledFactsAgree(RecordEnvelope receipt)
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
            && host is null or "private" or "public" or "internal";
    }

    internal static bool VisibilityPinMatches(EstateModel model, RecordEnvelope receipt, ChangeAuditScope scope)
    {
        JsonElement target = receipt.Body.GetProperty("target");
        RecordEnvelope? declared = model.ById.GetValueOrDefault(scope.Repository);
        string? recorded = Fact(receipt, "recordedVisibility");
        if (!target.TryGetProperty("visibilityRepository", out _) && !target.TryGetProperty("visibilityRepositoryHash", out _))
            return recorded == (declared is null ? null : EstateModel.BodyString(declared, "visibility"));

        return declared is { Type: "resource" }
            && Fact(receipt, "visibilityRepository") is { } id
            && model.ById.GetValueOrDefault(id) is { Type: "resource" } resource
            && resource.ComputedHash == Fact(receipt, "visibilityRepositoryHash")
            && model.Counts(resource) && model.Chain(resource).Contains(declared.Id)
            && RepositoryPublication.SameLocation(declared, resource)
            && EstateModel.BodyString(resource, "kind") == "repository"
            && EstateModel.BodyString(resource, "visibility") == recorded;
    }

    /// <summary>Whether a receipt has a valid form, and checked merges stand behind each commit that it credits.</summary>
    internal static bool ValidFindings(RecordEnvelope receipt, Func<string, IEnumerable<string?>> checkedMerges, Func<string, bool> isQueueGroup) =>
        ReadingOf(receipt)?.Credits(checkedMerges, isQueueGroup) == true;

    // The receipt's own form and links, judged without the merges that were known when it was written.
    private static Reading? ReadForm(RecordEnvelope receipt)
    {
        if (!receipt.Body.TryGetProperty("target", out JsonElement target)) return null;
        string? head = Fact(receipt, "observedHead");
        if (Fact(receipt, "baseline") is not { } baseline) return null;
        string? host = Fact(receipt, "hostVisibility");
        string? recorded = Fact(receipt, "recordedVisibility");
        string? gap = Fact(receipt, "gap");
        bool drift = Fact(receipt, "rulesDrift") == "true";
        bool linked = Fact(receipt, "historyComplete") == "true";
        bool rewrite = Fact(receipt, "rewrite") == "true";
        string? version = Fact(receipt, "historyVersion");
        var facts = new Dictionary<string, string>(StringComparer.Ordinal);
        int rowCount = 0, additionCount = 0, parentPieces = 0;
        foreach (JsonProperty property in target.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String || !facts.TryAdd(property.Name, property.Value.GetString()!)) return null;
            if (property.Name.StartsWith("history-", StringComparison.Ordinal)) rowCount++;
            if (property.Name.StartsWith("addition-", StringComparison.Ordinal)) additionCount++;
            if (property.Name.StartsWith("parents-", StringComparison.Ordinal)) parentPieces++;
        }
        bool compact = Compact(version);
        bool pieces = version == "3" || compact;
        int notEstablished = 0;
        if (!Count("commits", out int total) || !Count("matched", out int matched) || !Count("unmatched", out int unmatched)
            || !Count("queueWorkflowChanges", out int workflowCount) || !pieces && version is not (null or "2")
            || facts.ContainsKey("notEstablished") && (!compact || !Count("notEstablished", out notEstablished) || notEstablished == 0)
            || total - matched - (long)notEstablished != unmatched) return null;

        string? retentionGap = facts.GetValueOrDefault("retentionGap");
        bool historyAttention = facts.ContainsKey("historyAttention");
        int omittedHistory = 0, omittedAdditions = 0;
        if (workflowCount > rowCount || version is null && additionCount != 0
            || !pieces && (parentPieces != 0 || retentionGap is not null)
            || historyAttention && (!compact || linked || gap is null || facts["historyAttention"] != "true")
            || retentionGap is not null && (linked || !Count("omittedHistory", out omittedHistory)
                || !Count("omittedAdditions", out omittedAdditions))
            || retentionGap is null && (facts.ContainsKey("omittedHistory") || facts.ContainsKey("omittedAdditions")))
            return null;
        var uncheckedCommits = new List<string>();
        var workflows = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int priorCount = 0;
        string? prior = linked ? baseline : null;
        for (int i = 0; i < rowCount; i++)
        {
            string? row = facts.GetValueOrDefault($"history-{i.ToString(CultureInfo.InvariantCulture)}");
            string[] parts = row?.Split(' ') ?? [];
            if (parts.Length != 4 || !Commit(parts[0]) || parts[0] == baseline || !seen.Add(parts[0])
                || parts[1] != "-" && !Commit(parts[1]) || (prior is not null && prior != parts[1])
                || parts[3] is not ("changed" or "same")) return null;
            if (parts[2] == "prior" && version is not null && rewrite) priorCount++;
            else if (parts[2] is not ("checked" or "unmatched")) return null;
            if (parts[2] == "unmatched") uncheckedCommits.Add(Unmatched(parts[0]));
            if (parts[3] == "changed") workflows.Add(Workflow(parts[0]));
            prior = parts[0];
        }
        if ((rowCount > 0 || linked) && (head is null || head != prior) || total != rowCount - priorCount + additionCount
            || workflows.Count != workflowCount)
            return null;
        var landings = new HashSet<string>(seen, StringComparer.Ordinal);
        var additions = new Dictionary<string, Addition>(StringComparer.Ordinal);
        int unknown = 0;
        long omittedParents = 0;
        int usedPieces = 0;
        for (int i = 0; i < additionCount; i++)
        {
            string? row = facts.GetValueOrDefault($"addition-{i.ToString(CultureInfo.InvariantCulture)}");
            string[] parts = row?.Split(' ') ?? [];
            if (parts.Length < 3 || !Commit(parts[0]) || parts[0] == baseline || !seen.Add(parts[0]) || !landings.Contains(parts[1])
                || parts[2] is not ("checked" or "unmatched") && (!compact || parts[2] != "unknown")) return null;
            string[]? parents;
            int omitted = 0;
            if (compact && (parts.Length == 3 || Commit(parts[3]) || parts[3].StartsWith('/')))
            {
                int end = parts.Length;
                if (end > 3 && parts[^1].StartsWith('/'))
                {
                    if (!CanonicalCount(parts[--end][1..], out omitted) || omitted == 0) return null;
                    omittedParents += omitted;
                }
                parents = parts[3..end];
                if (parents.Length + (long)omitted > InlineParents) return null;
            }
            else if (pieces)
            {
                if (parts.Length != 5 || !ReadParentCounts(parts[3], compact, out int kept, out omitted)
                    || kept > parentPieces * (long)ParentsPerPiece) return null;
                omittedParents += omitted;
                parents = ReadParents(facts, i, parts[0], kept);
                if (parents is null || parts[4] != ParentDigest(parents)) return null;
                usedPieces += Pieces(parents.Length);
            }
            else parents = parts[3..];
            if (parents.Any(parent => parent == parts[0] || !Commit(parent)) || parents.Distinct(StringComparer.Ordinal).Count() != parents.Length)
                return null;
            additions.Add(parts[0], new(parts[0], parts[1], parents, omitted));
            if (parts[2] == "unmatched") uncheckedCommits.Add(Unmatched(parts[0]));
            else if (parts[2] == "unknown") unknown++;
        }
        if (usedPieces != parentPieces || retentionGap != RetentionGap(omittedHistory, omittedAdditions, omittedParents, version)
            || unknown != notEstablished || unknown > 0 && omittedParents == 0 && omittedAdditions == 0 && !(version == CurrentVersion && historyAttention)
            || uncheckedCommits.Count != unmatched) return null;
        var findings = new List<string>(uncheckedCommits);
        if (unknown > 0) findings.Add(NotEstablished(unknown));
        findings.AddRange(workflows);
        bool visible = host is not null && RaisesVisibilityFinding(host, recorded, historical: Fact(receipt, "visibilityRepository") is null);
        if (visible) findings.Add(Visibility(host!, recorded));
        string[] mismatches = Drifts(Findings(receipt));
        if (drift != mismatches.Length > 0 || mismatches.Length > 1 && mismatches.Contains(UnnamedDrift, StringComparer.Ordinal)) return null;
        findings.AddRange(mismatches);
        if (gap is not null) findings.Add(gap);
        if (retentionGap is not null) findings.Add(retentionGap);
        bool attention = uncheckedCommits.Count != 0 || workflows.Count != 0 || visible || drift
            || rewrite || retentionGap is not null || historyAttention;
        return Fact(receipt, "attention") == (attention ? "true" : "false") && findings.SequenceEqual(Findings(receipt), StringComparer.Ordinal)
            ? new(receipt, facts, findings, additions) : null;

        bool Count(string name, out int value) => int.TryParse(facts.GetValueOrDefault(name), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool ReadParentCounts(string token, bool compact, out int kept, out int omitted)
    {
        omitted = 0;
        int split = token.IndexOf('/');
        if (compact && split >= 0)
            return CanonicalCount(token[..split], out kept) && CanonicalCount(token[(split + 1)..], out omitted)
                && omitted > 0 && kept + (long)omitted <= int.MaxValue;
        if (compact) return CanonicalCount(token, out kept);
        if (!int.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out kept)
            || kept == int.MinValue || kept > LegacyMaxSideParents || token != kept.ToString(CultureInfo.InvariantCulture)) return false;
        omitted = -Math.Min(0, kept);
        kept = Math.Max(0, kept);
        return true;
    }

    private static bool CanonicalCount(string value, out int count) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out count)
        && value == count.ToString(CultureInfo.InvariantCulture);

    private static string[]? ReadParents(IReadOnlyDictionary<string, string> facts, int addition, string commit, int count)
    {
        var parents = new string[count];
        for (int piece = 0, start = 0; start < count; piece++, start += ParentsPerPiece)
        {
            string[] parts = facts.GetValueOrDefault(ParentKey(addition, piece))?.Split(' ') ?? [];
            int length = Math.Min(ParentsPerPiece, count - start);
            if (parts.Length != length + 1 || parts[0] != commit) return null;
            Array.Copy(parts, 1, parents, start, length);
        }
        return parents;
    }
}
