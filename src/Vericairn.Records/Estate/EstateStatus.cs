// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Canonical;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Estate;

/// <summary>Renders the current state of an estate from its records: the only status surface.</summary>
public static class EstateStatus
{
    /// <summary>One work order with its derived status.</summary>
    /// <param name="Key">Work-order key.</param>
    /// <param name="Kind">milestone or ordinary.</param>
    /// <param name="Title">Title.</param>
    /// <param name="Status">Derived status.</param>
    /// <param name="Id">Record id.</param>
    public sealed record WorkItem(string Key, string Kind, string Title, string Status, string Id);

    /// <summary>Derives the status of every current work order.</summary>
    public static IReadOnlyList<WorkItem> WorkItems(EstateModel model) => WorkItems(model, legacyCutoff: false);

    internal static IReadOnlyList<WorkItem> WorkItems(EstateModel model, bool legacyCutoff)
    {
        ArgumentNullException.ThrowIfNull(model);
        var items = new List<WorkItem>();
        foreach (RecordEnvelope order in model.Current("work-order"))
        {
            (string status, _) = Reading(model, order, legacyCutoff);
            items.Add(new WorkItem(EstateModel.BodyString(order, "key") ?? "?", EstateModel.BodyString(order, "kind") ?? "?", EstateModel.BodyString(order, "title") ?? "?", status, order.Id));
        }

        return items.OrderBy(i => i.Key, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The record a work order's derived status rests on: the acceptance that makes it accepted, else the acceptance that leaves it
    /// accepted at an earlier revision, else its latest work-status, else none, and the work order is planned (<see cref="WorkItems(EstateModel)"/>).
    /// </summary>
    public static RecordEnvelope? StatusRecord(EstateModel model, RecordEnvelope order)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(order);
        return Reading(model, order).Basis;
    }

    /// <summary>A work order's derived status, as <see cref="WorkItems(EstateModel)"/> gives it, for one work order's current revision.</summary>
    internal static string StatusOf(EstateModel model, RecordEnvelope order) => Reading(model, order).Status;

    /// <summary>The acceptance that settles the current work order, including an accepted current result or a placement-only move.</summary>
    internal static RecordEnvelope? CurrentAcceptance(EstateModel model, RecordEnvelope order) =>
        Reading(model, order) is ("accepted", { Type: "acceptance" } acceptance) ? acceptance : null;

    /// <summary>
    /// A work order's derived status and the record it rests on. It is accepted when the latest acceptance of its revisions names its
    /// current revision, or one that differs from it only in placement, or, for ordinary work, when an acceptance names its current
    /// result at its exact hash (as operator close records it) and was recorded while such a revision stood. It is accepted (earlier
    /// revision) when an acceptance names an earlier revision or, for ordinary work, an earlier result or an earlier revision of a result,
    /// or was recorded before the work order changed. Otherwise its latest work-status gives the status, and without one it is planned.
    /// A work order's current result is the one operator close reads: the newest current result of an attempt on an assignment of any
    /// of its revisions. A milestone is accepted only by an acceptance of the milestone itself, the operator's own judgment of it. From
    /// 0.9.4 (FIX-141) only current acceptances count: one superseded by another, which may name another subject, accepts nothing.
    /// </summary>
    private static (string Status, RecordEnvelope? Basis) Reading(EstateModel model, RecordEnvelope order, bool legacyCutoff = false)
    {
        IReadOnlyList<string> chain = model.Chain(order);
        RecordEnvelope? direct = Newest(chain.SelectMany(id => model.About(id, "acceptance")).Where(model.IsCurrent));
        if (direct is not null && WorkOrderRevisions.IsCurrentSubject(model, direct.Subject, order))
        {
            return ("accepted", direct);
        }

        var (results, current) = ResultAcceptanceSubjects(model, order, chain);
        RecordEnvelope? closing = current is null ? null
            : Newest(model.About(current.Id, "acceptance").Where(a => model.IsCurrent(a) && IsCurrentResultSubject(a.Subject, current)
                && (legacyCutoff
                    ? chain.Select(id => model.ById[id]).LastOrDefault(r => string.CompareOrdinal(r.At, a.At) <= 0)
                    : StandingAt(model, chain, a)) is { } standing
                && WorkOrderRevisions.IsCurrentSubject(model, standing.Reference, order)));
        if (closing is not null)
        {
            return ("accepted", closing);
        }

        RecordEnvelope? earlier = direct ?? Newest(results.SelectMany(r => model.About(r.Id, "acceptance")).Where(model.IsCurrent));
        if (earlier is not null)
        {
            return ("accepted (earlier revision)", earlier);
        }

        RecordEnvelope? status = Newest(chain.SelectMany(id => model.About(id, "work-status")));
        return (status is null ? "planned" : EstateModel.BodyString(status, "status") ?? "planned", status);
    }

    /// <summary>An exact subject whose acceptance while this order stands would read as accepted at an earlier revision.</summary>
    internal static RecordReference? EarlierAcceptanceSubject(EstateModel model, RecordEnvelope order)
    {
        if (WorkOrderRevisions.EarlierAcceptanceSubject(model, order) is { } earlier)
        {
            return earlier;
        }

        var (results, current) = ResultAcceptanceSubjects(model, order, model.Chain(order));
        return Newest(results.Where(result => !IsCurrentResultSubject(result.Reference, current) && model.Counts(result)))?.Reference;
    }

    private static (List<RecordEnvelope> All, RecordEnvelope? Current) ResultAcceptanceSubjects(EstateModel model, RecordEnvelope order, IReadOnlyList<string> chain)
    {
        // A milestone's acceptance is the operator's own judgment of it, apart from any acceptance of a result toward it.
        List<RecordEnvelope> results = EstateModel.BodyString(order, "kind") == "ordinary" ? Results(model, chain) : [];
        return (results, Newest(results.Where(model.IsCurrent)));
    }

    private static bool IsCurrentResultSubject(RecordReference? subject, RecordEnvelope? current) =>
        current is not null && subject?.Id == current.Id && subject?.Hash == current.ComputedHash;

    /// <summary>Every result of an attempt on an assignment of one of a work order's revisions, current or not, each once.</summary>
    internal static List<RecordEnvelope> Results(EstateModel model, IReadOnlyList<string> chain) =>
        [.. chain.SelectMany(id => model.About(id, "assignment"))
            .SelectMany(assignment => model.About(assignment.Id, "attempt"))
            .SelectMany(attempt => model.About(attempt.Id, "result"))
            .DistinctBy(result => result.Id)];

    /// <summary>
    /// The acceptance of a work order's current revision that accepts its current result (from 0.9.4, FIX-141), or null. Decision
    /// 01M7ETM7BC7KE97EE8ETYJM1E6 makes "an acceptance of a work order's current revision, recorded before acceptances named a result's
    /// exact hash, count as accepting that work order's current result", "when that result predates the acceptance"; "a result recorded
    /// after the acceptance still needs its own acceptance". So it is the newest current acceptance of the work order's revisions when:
    /// it names the current revision, or one that differs from it only in placement; the result is the work order's current result, the
    /// one operator close reads, and was recorded before it; it was recorded before acceptances named a result's exact hash, which the
    /// records date at the estate's first acceptance of a result by an operator (<see cref="ResultAcceptancesBegan"/>), so no acceptance
    /// of a work order made after that, a milestone's among them, counts for its result; and the principal who gave it could, at its
    /// time, have accepted that result directly, by the rule acceptances of results are judged by (<see cref="AcceptanceType"/>).
    /// </summary>
    internal static RecordEnvelope? RevisionAcceptance(EstateModel model, RecordEnvelope result)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(result);
        if (WorkView.OrderOfResult(model, result) is not { } pinned) return null;
        RecordEnvelope order = model.Latest(pinned);
        IReadOnlyList<string> chain = model.Chain(order);
        if (Newest(Results(model, chain).Where(model.IsCurrent))?.Id != result.Id) return null;
        RecordEnvelope? direct = Newest(chain.SelectMany(id => model.About(id, "acceptance")).Where(model.IsCurrent));
        if (direct is null || !WorkOrderRevisions.IsCurrentSubject(model, direct.Subject, order) || !GoalRules.Before(result, direct)) return null;
        if (ResultAcceptancesBegan(model) is { } began && !GoalRules.Before(direct, began)) return null;
        return AcceptanceType.WorkAuthorityRefusal(model, direct.By, pinned, result: true, sameAuthor: result.By == direct.By, direct) is null ? direct : null;
    }

    /// <summary>
    /// When acceptances began to name a result's exact hash, as the records give it: the estate's first acceptance of a result, by time
    /// and identifier, whose author held the operator role at its place; null when an operator never accepted a result. From 0.8.4
    /// operator close records the operator's acceptances so. An agent's acceptances of its own results, which began earlier in
    /// Vericairn's own estate, do not mark it: the work-order acceptances decision 01M7ETM7BC7KE97EE8ETYJM1E6 names were given after
    /// them. Read once for a judged estate.
    /// </summary>
    internal static RecordEnvelope? ResultAcceptancesBegan(EstateModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return model.ResultAcceptancesBegan(m => m.OfType("acceptance").Where(a => a.Subject?.Type == "result")
            .OrderBy(a => a.At, StringComparer.Ordinal).ThenBy(a => a.Id, StringComparer.Ordinal)
            .FirstOrDefault(a => m.HasRoleAt(a.By, Roles.Operator, a)));
    }

    /// <summary>The work-order revision in the given chain that immediately preceded a record in the declared order.</summary>
    internal static RecordEnvelope? StandingAt(EstateModel model, IReadOnlyList<string> chain, RecordEnvelope record) =>
        Newest(chain.Select(id => model.ById.GetValueOrDefault(id)).OfType<RecordEnvelope>().Where(r => GoalRules.Before(r, record)));

    private static RecordEnvelope? Newest(IEnumerable<RecordEnvelope> records) =>
        records.OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).LastOrDefault();

    /// <summary>A work order proposed for a goal whose plan says sponsor-approves, waiting for who decides for the goal to approve it.</summary>
    /// <param name="Goal">The goal's current revision.</param>
    /// <param name="Order">The proposed work order's latest revision.</param>
    /// <param name="Sponsor">Who approves it: the goal's sponsor when a person; null when an operator does, for a goal an agent or a service sponsors.</param>
    public sealed record WaitingProposal(RecordEnvelope Goal, RecordEnvelope Order, string? Sponsor);

    /// <summary>
    /// The work orders proposed for open goals whose plan says sponsor-approves that wait for the sponsor's approval before they join
    /// the goal (the estate's design/goals.md §§ 4 and 6), by goal and then by key. An achieved, impossible or abandoned goal waits for
    /// nothing, and nothing waits on the sponsor for a work order already accepted or retired.
    /// </summary>
    public static IReadOnlyList<WaitingProposal> WaitingProposals(EstateModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var waiting = new List<WaitingProposal>();
        foreach (RecordEnvelope goal in model.Current("goal").Where(GoalRules.SponsorApproves).OrderBy(g => g.Id, StringComparer.Ordinal))
        {
            IReadOnlyList<RecordEnvelope> proposed = Waiting(model, goal);
            if (proposed.Count == 0 || GoalRules.Status(model, goal) is "achieved" or "impossible" or "abandoned")
            {
                continue;
            }

            string? sponsor = GoalRules.AccepterOf(model, goal).Principal;
            waiting.AddRange(proposed.Select(o => new WaitingProposal(goal, o, sponsor)));
        }

        return waiting;
    }

    /// <summary>
    /// The work orders proposed for a goal that still wait for its sponsor (<see cref="GoalRules.Proposed"/>): neither accepted, at any
    /// revision, nor retired, since nothing waits on the sponsor for finished or withdrawn work.
    /// </summary>
    internal static IReadOnlyList<RecordEnvelope> Waiting(EstateModel model, RecordEnvelope goal) =>
        [.. GoalRules.Proposed(model, goal).Where(o => StatusRecord(model, o) is not { } basis || basis.Type != "acceptance" && EstateModel.BodyString(basis, "status") != "retired")];

    /// <summary>Human-readable status, a run's position and its requests read now.</summary>
    public static string Render(EstateModel model, FindingList checks) => Render(model, checks, DateTimeOffset.UtcNow);

    /// <summary>Human-readable status, a run's position and the delivery of its operator requests derived at a time, as a live read does.</summary>
    public static string Render(EstateModel model, FindingList checks, DateTimeOffset at) => Render(model, checks, at, null);

    internal static string Render(EstateModel model, FindingList checks, DateTimeOffset at, IReadOnlyList<FlowPosition.Position>? runs)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(checks);
        var text = new StringBuilder();
        RecordEnvelope? estate = model.CurrentEstate;
        text.Append("Estate: ").Append(estate is null ? "(no charter)" : $"{EstateModel.BodyString(estate, "name")} ({EstateModel.BodyString(estate, "slug")})")
            .Append(" · record format ").Append((model.Manifest?.RecordFormat ?? RecordFormats.Current).ToString(CultureInfo.InvariantCulture)).Append(" · ").Append(model.Records.Count.ToString(CultureInfo.InvariantCulture)).Append(" records\n");
        text.Append("Vericairn: ").Append(model.Manifest?.Describe() ?? "(no manifest)").Append('\n');
        if (model.Manifest?.RecordFormat >= 3)
            text.Append(HarnessConfinementRecord.DiagnosticLimitation).Append('\n');
        // The history line (design/signed-history.md § 9), the same words Workbench and Remote show; a removed, altered or missing
        // witnessed record leads the status while it stands (§ 7).
        List<Finding> history = HistoryProblems(model);
        History.HistoryState state = History.SignedHistory.Of(model);
        text.Append(History.HistoryLine.Render(state.Adopted, state.Heads.Select(h => h.Hash), state.Witnessed, state.Tail, history.Count));
        text.Append(history.Count > 0 ? " with what history checkpoints witness; release submission waits until each is settled\n" : "\n");
        foreach (Finding finding in history)
        {
            text.Append("  ").Append(finding).Append('\n');
        }

        RecordEnvelope? observation = LastObservationByPerson(model);
        text.Append("Last observed by a person: ");
        if (observation is null)
        {
            text.Append("unknown (no estate observation recorded).\n");
        }
        else
        {
            text.Append(EstateModel.BodyString(observation, "asOf")).Append(" · ")
                .Append(model.CurrentPrincipal(observation.By) is { } person ? EstateModel.BodyString(person, "name") : observation.By)
                .Append(" (").Append(observation.By).Append(") · observation ").Append(observation.Id).Append(" at ").Append(observation.ComputedHash).Append('\n');
        }

        text.Append("Principals:\n");
        foreach (RecordEnvelope principal in model.OfType("principal").Where(p => !model.SupersededBy.ContainsKey(p.Id) || true).Where(p => model.Records.All(r => r.Supersedes != p.Id)).OrderBy(p => p.Id, StringComparer.Ordinal))
        {
            RecordEnvelope first = model.OfType("principal").First(p => model.Latest(p).Id == principal.Id);
            text.Append("  ").Append(EstateModel.BodyString(principal, "name")).Append(" [").Append(string.Join(", ", model.RolesOf(first.Id))).Append("] ")
                .Append(EstateModel.BodyString(principal, "kind")).Append(' ').Append(first.Id).Append('\n');
        }

        text.Append("Work orders:\n");
        IReadOnlyList<WorkItem> items = WorkItems(model);
        int keyWidth = items.Count == 0 ? 0 : items.Max(i => i.Key.Length) + 2;
        int statusWidth = items.Count == 0 ? 0 : items.Max(i => i.Status.Length) + 2;
        foreach (WorkItem item in items)
        {
            text.Append("  ").Append(item.Key.PadRight(keyWidth)).Append(item.Status.PadRight(statusWidth)).Append(item.Kind.PadRight(11)).Append(item.Title).Append('\n');
        }

        IReadOnlyList<WaitingProposal> proposals = WaitingProposals(model);
        if (proposals.Count > 0)
        {
            text.Append("Waiting for a goal's sponsor to approve them:\n");
            foreach (WaitingProposal proposal in proposals)
            {
                text.Append("  ").Append(EstateModel.BodyString(proposal.Order, "key")).Append("  ").Append(EstateModel.BodyString(proposal.Order, "title"))
                    .Append("  proposed for goal ").Append(proposal.Goal.Id).Append(" (").Append(EstateModel.BodyString(proposal.Goal, "title")).Append(") by ").Append(proposal.Order.By)
                    .Append("; approved by ").Append(proposal.Sponsor is string sponsor ? $"{(model.CurrentPrincipal(sponsor) is { } person ? EstateModel.BodyString(person, "name") : sponsor)} ({sponsor})" : "an operator").Append('\n');
            }
        }

        List<RecordEnvelope> releases = model.Current("release").OrderBy(r => EstateModel.BodyString(r, "version"), StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();
        if (releases.Count > 0)
        {
            text.Append("Releases:\n");
            foreach (RecordEnvelope release in releases)
            {
                text.Append("  ").Append(EstateModel.BodyString(release, "version")).Append("  ").Append(EstateModel.BodyString(release, "status")).Append("  ").Append(EstateModel.BodyString(release, "commit")?[..12]).Append("  ").Append(release.Id).Append('\n');
            }
        }

        IReadOnlyList<WorkView.AssignmentItem> assignments = WorkView.AssignmentItems(model);
        if (assignments.Count > 0)
        {
            text.Append("Assignments:\n");
            int assignmentKeyWidth = assignments.Max(a => a.Key.Length) + 2;
            foreach (WorkView.AssignmentItem assignment in assignments)
            {
                text.Append("  ").Append(assignment.Key.PadRight(assignmentKeyWidth)).Append(assignment.AssignmentId).Append("  ").Append(assignment.ContributorName)
                    .Append("  attempts ").Append(assignment.Attempts.ToString(CultureInfo.InvariantCulture)).Append("  ").Append(assignment.Outcome).Append(", ").Append(assignment.State).Append('\n');
            }
        }

        // From 0.9.4 (CODE-73), the open overlaps of active assignments' effective permitted paths, from the records alone.
        text.Append(AssignmentOverlaps.StatusText(model, AssignmentOverlaps.Overlaps(model)));
        IReadOnlyList<OperationItem> operations = OperationItems(model);
        if (operations.Count > 0)
        {
            text.Append("Operations:\n");
            int identityWidth = operations.Max(o => o.Identity.Length) + 2;
            foreach (OperationItem operation in operations)
            {
                text.Append("  ").Append(operation.Identity.PadRight(identityWidth)).Append(operation.Status).Append("  ").Append(operation.Provider).Append('/').Append(operation.Action).Append("  ").Append(operation.Id).Append('\n');
            }
        }

        IReadOnlyList<LivingDocuments.State> documents = LivingDocuments.Derive(model);
        if (documents.Count > 0)
        {
            text.Append("Living documents: ").Append(documents.Count(d => d.Due).ToString(CultureInfo.InvariantCulture)).Append(" due of ").Append(documents.Count.ToString(CultureInfo.InvariantCulture)).Append(" declared\n");
            foreach (LivingDocuments.State document in documents.Where(d => d.Due || d.Unavailable.Count > 0))
            {
                text.Append("  ").Append(document.Describe()).Append('\n');
            }
        }

        OperatorRequests.Waiting queue = OperatorRequests.WaitingForDisplay(model, null, at);
        if (queue.Open.Count > 0 || queue.Withdrawn.Count > 0 || queue.Optional.Count > 0 || queue.PendingEffects.Count > 0)
            text.Append(OperatorRequests.RenderText(model, queue));

        // A run's position and its stops (design/flow.md § 8), as a live read shows them.
        text.Append(FlowStops.RunsText(model, runs ?? FlowStops.Runs(model, at)));
        // From 0.9.4 (GOAL-07; design/standing-agents.md § 11), each standing agent's state, next occurrence, deferrals and period spend.
        IReadOnlyList<StandingAgents.Agent> standing = Standing(model, at);
        if (standing.Count > 0)
        {
            text.Append("Standing agents: ").Append(standing.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
            foreach (StandingAgents.Agent agent in standing)
            {
                text.Append("  ").Append(StandingView.Line(model, agent)).Append('\n');
            }
        }

        text.Append("Decisions: ").Append(model.Current("decision").Count().ToString(CultureInfo.InvariantCulture))
            .Append(" · Documents: ").Append(model.Current("document-revision").Count().ToString(CultureInfo.InvariantCulture))
            .Append(" · Resources: ").Append(model.Current("resource").Count().ToString(CultureInfo.InvariantCulture))
            .Append(" · Verifications: ").Append(model.Current("verification").Count().ToString(CultureInfo.InvariantCulture)).Append('\n');
        var all = new FindingList();
        foreach (Finding finding in model.Findings)
        {
            all.Add(finding);
        }

        foreach (Finding finding in checks)
        {
            all.Add(finding);
        }

        IReadOnlyList<Finding> reconcile = ReconcileTasks(all);
        if (reconcile.Count > 0)
        {
            text.Append("Reconcile:\n");
            foreach (Finding task in reconcile)
            {
                text.Append("  ").Append(task.Location).Append(": ").Append(task.Message).Append('\n');
            }
        }

        text.Append("Findings: ").Append(all.Errors.ToString(CultureInfo.InvariantCulture)).Append(" errors, ").Append(all.Warnings.ToString(CultureInfo.InvariantCulture)).Append(" warnings\n");
        foreach (Finding finding in all.Sorted().Where(f => f.Severity != Severity.Info))
        {
            text.Append("  ").Append(finding).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>
    /// The history errors that stand: removed, altered or missing witnessed records and checkpoints, invalid checkpoints, unanchored
    /// records, a first charter that witnessed history disputes and, once the estate has adopted checkpoints, unsigned records the
    /// signature policy refuses.
    /// </summary>
    public static List<Finding> HistoryProblems(EstateModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        // Once the estate has adopted checkpoints, an unsigned record refused by the signature policy is a history problem too.
        bool adopted = History.SignedHistory.Adopted(model);
        return [.. model.Findings.Where(f => f.Severity == Severity.Error && (History.SignedHistory.ProblemCodes.Contains(f.Code) || adopted && f.Code == "signature.required"))
            .OrderBy(f => f.Location, StringComparer.Ordinal).ThenBy(f => f.Code, StringComparer.Ordinal).ThenBy(f => f.Message, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The history the records establish, identical on every machine for the same records (design/signed-history.md § 9): whether the
    /// estate has adopted checkpoints, the heads, how many records they witness, the unwitnessed tail and the standing problems.
    /// </summary>
    public static JsonObject HistoryJson(EstateModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        History.HistoryState state = History.SignedHistory.Of(model);
        return new JsonObject
        {
            ["adopted"] = state.Adopted,
            ["heads"] = new JsonArray([.. state.Heads.Select(h => (JsonNode)new JsonObject { ["id"] = h.Id, ["hash"] = h.Hash })]),
            ["witnessed"] = state.Witnessed,
            ["tail"] = state.Tail,
            ["problems"] = new JsonArray([.. HistoryProblems(model).Select(f => (JsonNode)new JsonObject { ["code"] = f.Code, ["location"] = f.Location, ["message"] = f.Message })]),
        };
    }

    /// <summary>One current external operation.</summary>
    /// <param name="Identity">Original identity.</param>
    /// <param name="Provider">Provider id.</param>
    /// <param name="Action">Action.</param>
    /// <param name="Status">Current status.</param>
    /// <param name="Id">Record id of the current revision.</param>
    public sealed record OperationItem(string Identity, string Provider, string Action, string Status, string Id);

    /// <summary>Every current external operation, ordered by identity; a status other than observed-success or canceled needs attention.</summary>
    public static IReadOnlyList<OperationItem> OperationItems(EstateModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return model.Current("operation")
            .Select(o => new OperationItem(EstateModel.BodyString(o, "identity") ?? "?", EstateModel.BodyString(o, "provider") ?? "?", EstateModel.BodyString(o, "action") ?? "?", EstateModel.BodyString(o, "status") ?? "?", o.Id))
            .OrderBy(o => o.Identity, StringComparer.Ordinal).ThenBy(o => o.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Codes that mean two clones diverged and a person or an authorized agent must settle it, never merged silently; and, from 0.6.0,
    /// batch.incomplete, a batch of records this machine stopped storing part-way, which the runtime reports from its journal;
    /// and batch.unreadable, a local recovery journal the runtime cannot safely judge; and, from 0.9.2, operation.duplicate-identity, which
    /// a reconciliation now settles; and, from 0.9.4, standing.duplicate, one occurrence of a standing agent held by two assignments, as
    /// two clones' merge leaves it, which a reconciliation keeping one of them settles.
    /// </summary>
    public static readonly ImmutableArray<string> ReconcileCodes = ["reconcile.successors", "work.duplicate-key", "result.duplicate", "estate.multiple", "record.duplicate-id", "batch.incomplete", "batch.unreadable", "communication.conflict", "operation.duplicate-identity", "standing.duplicate"];

    /// <summary>The findings that are reconcile tasks, sorted.</summary>
    public static IReadOnlyList<Finding> ReconcileTasks(FindingList findings)
    {
        ArgumentNullException.ThrowIfNull(findings);
        return findings.Sorted().Where(f => ReconcileCodes.IndexOf(f.Code) >= 0).ToList();
    }

    /// <summary>The latest explicit estate observation by a person, ordered by observed time then recorded time and id. Ordinary reads and automation do not count.</summary>
    public static RecordEnvelope? LastObservationByPerson(EstateModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        IReadOnlyList<string> estate = model.CurrentEstate is { } charter ? model.Chain(charter) : [];
        return model.Current("observation").Where(r => EstateModel.BodyString(r, "kind") == "estate" &&
                r.Subject?.Type == "estate" && estate.Contains(r.Subject.Id, StringComparer.Ordinal) &&
                model.CurrentPrincipal(r.By) is { } person && EstateModel.BodyString(person, "kind") == "human" &&
                !model.Findings.Any(f => f.Severity == Severity.Error && f.Location.StartsWith(r.ExpectedPath, StringComparison.Ordinal)))
            .OrderBy(r => EstateModel.BodyString(r, "asOf"), StringComparer.Ordinal).ThenBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).LastOrDefault();
    }

    /// <summary>Every current standing agent as of a time, by goal id.</summary>
    internal static IReadOnlyList<StandingAgents.Agent> Standing(EstateModel model, DateTimeOffset at) => Standing(model, () => at);

    /// <summary>Every current standing agent as of a time read only when there is one, by goal id.</summary>
    internal static IReadOnlyList<StandingAgents.Agent> Standing(EstateModel model, Func<DateTimeOffset> at)
    {
        List<RecordEnvelope> goals = [.. model.Current("goal").Where(StandingAgents.IsStanding).OrderBy(g => g.Id, StringComparer.Ordinal)];
        if (goals.Count == 0)
        {
            return [];
        }

        DateTimeOffset time = at();
        return [.. goals.Select(g => StandingAgents.Derive(model, g, time))];
    }

    /// <summary>
    /// Machine-readable status in canonical pretty JSON. The portable record projection is byte-identical for the same estate and
    /// does not read the clock. A run's position, its stops and the delivery of its operator requests are derived at
    /// the records' own time (<see cref="FlowStops.RecordedTime"/>), and an estate without runs has no runs member. The runtime can supply
    /// its current disposition of a held operator request.
    /// </summary>
    public static string RenderJson(EstateModel model, FindingList checks)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(checks);
        RecordEnvelope? estate = model.CurrentEstate;
        RecordEnvelope? observed = LastObservationByPerson(model);
        DateTimeOffset recorded = FlowStops.RecordedTime(model);
        IReadOnlyList<FlowPosition.Position> runs = FlowStops.Runs(model, recorded);
        var status = new JsonObject
        {
            ["operatorRequests"] = OperatorRequests.Derive(model, null, recorded),
            ["lastObservedByPerson"] = observed is null ? null : new JsonObject
            {
                ["at"] = EstateModel.BodyString(observed, "asOf"),
                ["by"] = observed.By,
                ["name"] = model.CurrentPrincipal(observed.By) is { } person ? EstateModel.BodyString(person, "name") : null,
                ["record"] = observed.Id,
                ["hash"] = observed.ComputedHash,
                ["subject"] = observed.Subject?.Id,
                ["subjectHash"] = observed.Subject?.Hash,
                ["facts"] = JsonNode.Parse(observed.Body.GetProperty("facts").GetRawText()),
            },
            ["estate"] = estate is null ? null : new JsonObject { ["id"] = estate.Id, ["name"] = EstateModel.BodyString(estate, "name"), ["slug"] = EstateModel.BodyString(estate, "slug") },
            ["records"] = model.Records.Count,
            ["history"] = HistoryJson(model),
            ["vericairn"] = model.Manifest is null ? null : new JsonObject { ["mode"] = model.Manifest.Mode, ["repository"] = model.Manifest.Repository, ["commit"] = model.Manifest.Commit, ["version"] = model.Manifest.Version, ["line"] = model.Manifest.Line, ["channel"] = model.Manifest.Channel },
            ["workOrders"] = new JsonArray(WorkItems(model).Select(i => (JsonNode)new JsonObject { ["key"] = i.Key, ["kind"] = i.Kind, ["title"] = i.Title, ["status"] = i.Status, ["id"] = i.Id }).ToArray()),
            ["releases"] = new JsonArray(model.Current("release").OrderBy(r => EstateModel.BodyString(r, "version"), StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal)
                .Select(r => (JsonNode)new JsonObject { ["version"] = EstateModel.BodyString(r, "version"), ["status"] = EstateModel.BodyString(r, "status"), ["commit"] = EstateModel.BodyString(r, "commit"), ["id"] = r.Id }).ToArray()),
            ["assignments"] = new JsonArray(WorkView.AssignmentItems(model).Select(a => (JsonNode)new JsonObject
            {
                ["key"] = a.Key,
                ["id"] = a.AssignmentId,
                ["contributor"] = a.ContributorId,
                ["contributorName"] = a.ContributorName,
                ["attempts"] = a.Attempts,
                ["latestResult"] = a.LatestResultId,
                ["outcome"] = a.Outcome,
                ["state"] = a.State,
            }).ToArray()),
            ["operations"] = new JsonArray(OperationItems(model).Select(o => (JsonNode)new JsonObject { ["identity"] = o.Identity, ["provider"] = o.Provider, ["action"] = o.Action, ["status"] = o.Status, ["id"] = o.Id }).ToArray()),
            ["documents"] = new JsonArray(LivingDocuments.Derive(model).Select(d => (JsonNode)new JsonObject
            {
                ["path"] = d.Path,
                ["repository"] = d.Repository,
                ["declaration"] = d.Declaration.Id,
                ["state"] = d.Unavailable.Count > 0 ? "unavailable" : d.Due ? "due" : "current",
                ["level"] = d.Level,
                ["reasons"] = new JsonArray(d.Reasons.Select(r => (JsonNode)new JsonObject { ["on"] = r.On, ["level"] = r.Level, ["summary"] = r.Summary, ["record"] = r.Record }).ToArray()),
                ["clearance"] = d.Clearance?.Id,
                ["unavailable"] = new JsonArray(d.Unavailable.Select(u => (JsonNode)u).ToArray()),
            }).ToArray()),
            ["findings"] = new JsonArray(model.Findings.Concat(checks).OrderBy(f => f.Location, StringComparer.Ordinal).ThenBy(f => f.Code, StringComparer.Ordinal).ThenBy(f => f.Message, StringComparer.Ordinal)
                .Select(f => (JsonNode)new JsonObject { ["severity"] = f.Severity.ToString().ToLowerInvariant(), ["code"] = f.Code, ["location"] = f.Location, ["message"] = f.Message }).ToArray()),
            ["reconcile"] = new JsonArray(model.Findings.Concat(checks).Where(f => ReconcileCodes.IndexOf(f.Code) >= 0).OrderBy(f => f.Location, StringComparer.Ordinal).ThenBy(f => f.Code, StringComparer.Ordinal)
                .Select(f => (JsonNode)new JsonObject { ["code"] = f.Code, ["location"] = f.Location, ["message"] = f.Message }).ToArray()),
        };
        if (runs.Count > 0)
        {
            status["runs"] = FlowStops.RunsJson(model, runs);
        }

        var paths = new JsonArray();
        IEnumerable<FlowPosition.Position> proposedRuns = model.Current("goal").Where(goal => FlowRuns.IsRun(goal) && GoalRules.Status(model, goal) == "proposed")
            .Select(goal => FlowPosition.Derive(model, goal, recorded));
        foreach (FlowPosition.Position position in runs.Concat(proposedRuns).OrderBy(position => position.Goal.Id, StringComparer.Ordinal))
        {
            JsonArray refusals = FlowPosition.PathRefusalsJson(model, position);
            if (refusals.Count > 0)
            {
                paths.Add(new JsonObject
                {
                    ["goal"] = position.Goal.Id,
                    ["title"] = EstateModel.BodyString(position.Goal, "title"),
                    ["refusals"] = refusals,
                });
            }
        }

        if (paths.Count > 0)
        {
            status["flowPathRefusals"] = paths;
        }

        // From 0.9.4 (GOAL-07): each standing agent as of the estate's newest record, so canonical status never depends on when it is read;
        // absent when there is none. A duty trigger's occurrences are the runtime's to evaluate, in goal due.
        IReadOnlyList<StandingAgents.Agent> standing = Standing(model, recorded);
        if (standing.Count > 0)
        {
            status["standingAgents"] = new JsonArray([.. standing.Select(a => (JsonNode)StandingView.Summary(model, a))]);
        }

        // From 0.9.4 (CODE-73), the open overlaps of active assignments, from the records alone; absent when there is none.
        IReadOnlyList<AssignmentOverlaps.Overlap> overlaps = AssignmentOverlaps.Overlaps(model);
        if (overlaps.Any(o => o.Open))
        {
            status["overlaps"] = AssignmentOverlaps.StatusJson(model, overlaps);
        }

        // Work proposed for goals whose plan says sponsor-approves, waiting for the sponsor's approval (FIX-117); absent when there is none.
        IReadOnlyList<WaitingProposal> proposals = WaitingProposals(model);
        if (proposals.Count > 0)
        {
            status["proposals"] = new JsonArray([.. proposals.Select(p => (JsonNode)new JsonObject
            {
                ["goal"] = p.Goal.Id,
                ["goalTitle"] = EstateModel.BodyString(p.Goal, "title"),
                ["sponsor"] = p.Sponsor,
                ["key"] = EstateModel.BodyString(p.Order, "key"),
                ["title"] = EstateModel.BodyString(p.Order, "title"),
                ["id"] = p.Order.Id,
                ["hash"] = p.Order.ComputedHash,
                ["by"] = p.Order.By,
            })]);
        }

        using JsonDocument document = JsonDocument.Parse(status.ToJsonString());
        return CanonicalJson.SerializePretty(document.RootElement);
    }
}
