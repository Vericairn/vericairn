// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Estate;

/// <summary>
/// The agent-run ledger (the estate's design/goals.md § 9, decision 01M4YBR5PGCPQD94BVNC547EBA). Every coding agent's run is an
/// operation of action agent-run that records its cap before it starts and its observed usage once it settles, charged to the goal it
/// names. A settled run is charged what its usage reports, and its cap in every unit its usage does not report: unknown usage is
/// never zero. A run not yet settled is charged its whole cap, so a run in flight reserves its allowance and two runs never spend the
/// same allowance twice; only a run that ended before anything was dispatched is charged nothing. A run starts only while its goal is
/// active, within its goal's concurrency (one at a time when the budget states none) and its step's attempts, with a cap in the units
/// the budget grants and no larger than what remains of them. The record type validates with these rules and the worker refuses with
/// them before it writes; a rule judged for a record already written reads only the records before it.
/// </summary>
public static class AgentRuns
{
    /// <summary>The worker contract agent runs are recorded under.</summary>
    public const string WorkerContract = "vericairn.worker/1";

    /// <summary>The units a run spends and is charged in: wall-clock minutes, tokens and currency.</summary>
    public static readonly ImmutableArray<string> ChargedUnits = ["wallMinutes", "tokens", "currency"];

    /// <summary>How many of a goal's runs may be in flight at once when its budget states no concurrency: an absent cap is not unlimited.</summary>
    public const int DefaultConcurrency = 1;

    /// <summary>The statuses of a run that settled with an observed outcome.</summary>
    public static readonly ImmutableArray<string> Settled = ["observed-success", "known-failure"];

    /// <summary>One run: its intent, the first record of its operation, and its revisions in order, the latest last.</summary>
    /// <param name="Intent">The first record: the operation recorded as not-started, with its cap, before anything started.</param>
    /// <param name="Revisions">Every revision from the intent on, in order.</param>
    public sealed record Run(RecordEnvelope Intent, IReadOnlyList<RecordEnvelope> Revisions)
    {
        /// <summary>The run's id: its intent's.</summary>
        public string Id => Intent.Id;

        /// <summary>The latest revision.</summary>
        public RecordEnvelope Latest => Revisions[^1];

        /// <summary>The latest status.</summary>
        public string Status => EstateModel.BodyString(Latest, "status") ?? "?";

        /// <summary>True once it settled with an observed outcome, success or failure.</summary>
        public bool IsSettled => Settled.IndexOf(Status) >= 0;

        /// <summary>True while nothing settled it: not started, dispatched or uncertain.</summary>
        public bool InFlight => !IsSettled && Status != "canceled";

        /// <summary>True when a revision records a dispatch: the harness was started.</summary>
        public bool Dispatched => Revisions.Any(r => EstateModel.BodyString(r, "dispatchedAt") is not null);

        /// <summary>True when the run is charged: it was dispatched or may still be; a run that ended before any dispatch spent nothing.</summary>
        public bool Charged => Dispatched || InFlight;

        /// <summary>The launcher, the provider its operation names.</summary>
        public string Launcher => EstateModel.BodyString(Intent, "provider") ?? "?";

        /// <summary>The goal it is charged to, as its target names it; null when it names none.</summary>
        public string? Goal => Target("goal");

        /// <summary>The assignment it carries, as its target names it.</summary>
        public string? Assignment => Target("assignment");

        /// <summary>The agent principal it runs as.</summary>
        public string? Principal => Target("principal");

        /// <summary>The workspace, a repository and branch.</summary>
        public string? Workspace => Target("workspace");

        /// <summary>The cap its intent recorded.</summary>
        public JsonElement Cap => Intent.Body.TryGetProperty("cap", out JsonElement cap) ? cap : default;

        /// <summary>The usage its settlement recorded; undefined while it has none.</summary>
        public JsonElement Usage => Revisions.FirstOrDefault(r => EstateModel.BodyString(r, "status") is string status && Settled.IndexOf(status) >= 0) is RecordEnvelope settled
            && settled.Body.TryGetProperty("usage", out JsonElement usage) ? usage : default;

        /// <summary>A string value of the intent's target.</summary>
        public string? Target(string key) =>
            Intent.Body.TryGetProperty("target", out JsonElement target) && target.ValueKind == JsonValueKind.Object && target.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    /// <summary>A goal's ledger: what its budget grants, what its runs were charged, and what remains.</summary>
    /// <param name="Goal">The goal revision whose budget counts.</param>
    /// <param name="Budget">The charged units the budget states: wallMinutes, tokens and currency (in minor units).</param>
    /// <param name="Currency">The budget's currency unit, when it states currency.</param>
    /// <param name="AttemptsPerStep">How many runs each step may have.</param>
    /// <param name="Concurrency">How many runs may be in flight at once.</param>
    /// <param name="StatesConcurrency">Whether the budget states its concurrency.</param>
    /// <param name="Spent">What its runs were charged, by unit.</param>
    /// <param name="Runs">The runs charged to the goal, any revision of it, oldest first.</param>
    public sealed record Ledger(RecordEnvelope Goal, IReadOnlyDictionary<string, long> Budget, string? Currency, int AttemptsPerStep, int Concurrency, bool StatesConcurrency, IReadOnlyDictionary<string, long> Spent, IReadOnlyList<Run> Runs)
    {
        /// <summary>The runs in flight, each charged its cap.</summary>
        public int InFlight => Runs.Count(r => r.InFlight);

        /// <summary>What remains of a unit the budget states; null for a unit it does not.</summary>
        public long? Remaining(string unit) => Budget.TryGetValue(unit, out long cap) ? cap - Spent.GetValueOrDefault(unit) : null;

        /// <summary>The units of which nothing remains.</summary>
        public IReadOnlyList<string> Exhausted => ChargedUnits.Where(u => Remaining(u) is <= 0).ToList();

        /// <summary>The runs a step has had: those charged to an assignment of the step, any revision of it.</summary>
        public int Attempts(IReadOnlyCollection<string> step) => Runs.Count(r => r.Charged && r.Assignment is not null && step.Contains(r.Assignment));

        /// <summary>
        /// From 0.9.4 (GOAL-07), for a standing agent: each run's caps, its goal's budget by unit, while <see cref="Budget"/> and
        /// <see cref="Spent"/> are the caps and charges of the period that holds the time the ledger is read at; null for any other goal.
        /// </summary>
        internal IReadOnlyDictionary<string, long>? PerRun { get; init; }

        /// <summary>A unit's budget, spend and what remains, in words.</summary>
        public string Describe(string unit) => unit == "currency"
            ? $"currency {Spent.GetValueOrDefault(unit).ToString(CultureInfo.InvariantCulture)} of {Budget.GetValueOrDefault(unit).ToString(CultureInfo.InvariantCulture)} minor units of {Currency}"
            : $"{unit} {Spent.GetValueOrDefault(unit).ToString(CultureInfo.InvariantCulture)} of {Budget.GetValueOrDefault(unit).ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// Every agent run, oldest first: each operation of action agent-run whose first record was written before a record when one is
    /// given, with its revisions written before it.
    /// </summary>
    public static IReadOnlyList<Run> All(EstateModel model, RecordEnvelope? before = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        return model.AgentRunIndex.All(before).ToList();
    }

    internal static List<Run> ForGoal(EstateModel model, RecordEnvelope goal, RecordEnvelope? before = null) =>
        model.AgentRunIndex.ForGoals(model.Chain(model.Latest(goal)), before).ToList();

    // Index the intent's exact targets. The caller still decides which revisions of a goal or assignment belong together.
    internal sealed class RunIndex
    {
        private readonly Run[] runs;
        private readonly ILookup<string, Run> byGoal;
        private readonly ILookup<string, Run> byAssignment;

        internal RunIndex(EstateModel model)
        {
            runs = Ordered(model.OfType("operation")
                .Where(intent => intent.Supersedes is null && Action(model, intent) == OperationType.AgentRun)
                .Select(intent => Revisions(model, intent))).ToArray();
            byGoal = ByTarget(model, runs, "goal");
            byAssignment = ByTarget(model, runs, "assignment");
        }

        internal IEnumerable<Run> All(RecordEnvelope? before) => Before(runs, before);

        internal IEnumerable<Run> ForGoals(IReadOnlyList<string> goals, RecordEnvelope? before) => ForTargets(byGoal, goals, before);

        internal IEnumerable<Run> ForAssignments(IReadOnlyList<string> assignments, RecordEnvelope? before) => ForTargets(byAssignment, assignments, before);

        private static IEnumerable<Run> ForTargets(ILookup<string, Run> index, IReadOnlyList<string> ids, RecordEnvelope? before) =>
            Before(ids.Count == 1 ? index[ids[0]] : Ordered(ids.SelectMany(id => index[id])), before);

        private static IOrderedEnumerable<Run> Ordered(IEnumerable<Run> candidates) =>
            candidates.OrderBy(run => run.Intent.At, StringComparer.Ordinal).ThenBy(run => run.Id, StringComparer.Ordinal);

        private static string? Action(EstateModel model, RecordEnvelope intent)
        {
            model.Signatures?.Context?.ReadRunDiscoveryBody();
            return EstateModel.BodyString(intent, "action");
        }

        private static ILookup<string, Run> ByTarget(EstateModel model, IEnumerable<Run> runs, string field) => runs.Select(run =>
        {
            model.Signatures?.Context?.ReadRunDiscoveryBody();
            return (Run: run, Target: run.Target(field));
        }).Where(item => item.Target is not null).ToLookup(item => item.Target!, item => item.Run, StringComparer.Ordinal);

        private static Run Revisions(EstateModel model, RecordEnvelope intent)
        {
            var revisions = ImmutableArray.CreateBuilder<RecordEnvelope>();
            revisions.Add(intent);
            var seen = new HashSet<string>(StringComparer.Ordinal) { intent.Id };
            RecordEnvelope current = intent;
            while (model.SupersededBy.TryGetValue(current.Id, out string? next) && model.ById.TryGetValue(next, out RecordEnvelope? successor)
                && successor.Type == "operation" && seen.Add(successor.Id))
            {
                revisions.Add(successor);
                current = successor;
            }

            return new Run(intent, revisions.ToImmutable());
        }

        private static IEnumerable<Run> Before(IEnumerable<Run> candidates, RecordEnvelope? before)
        {
            if (before is null) return candidates;
            // Successors can be out of time order in damaged histories. As in the forward walk, stop at the first revision
            // that cannot be read before the boundary, even if a later successor claims an earlier time.
            return candidates.TakeWhile(run => GoalRules.Before(run.Intent, before)).Select(run =>
            {
                int length = 1;
                while (length < run.Revisions.Count && GoalRules.Before(run.Revisions[length], before)) length++;
                return length == run.Revisions.Count ? run : new Run(run.Intent, [.. run.Revisions.Take(length)]);
            });
        }
    }

    /// <summary>The run an id names: its intent's id, the id of any of its revisions, or its operation's identity; null when none.</summary>
    public static Run? Find(EstateModel model, string id)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(id);
        return All(model).FirstOrDefault(r => r.Revisions.Any(v => v.Id == id) || EstateModel.BodyString(r.Intent, "identity") == id);
    }

    /// <summary>
    /// What a run is charged, by unit: what its usage reports once it settled, and its cap in every unit its usage does not report or
    /// while it has not settled; nothing for a run that ended before anything was dispatched.
    /// </summary>
    public static IReadOnlyDictionary<string, long> ChargeOf(Run run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var charge = new Dictionary<string, long>(StringComparer.Ordinal);
        if (!run.Charged)
        {
            return charge;
        }

        JsonElement usage = run.IsSettled ? run.Usage : default;
        HashSet<string> unreported = Strings(usage, "unreported");
        foreach (string unit in ChargedUnits)
        {
            long? used = usage.ValueKind == JsonValueKind.Object && !unreported.Contains(unit) ? Amount(usage, unit) : null;
            if ((used ?? Amount(run.Cap, unit)) is long value)
            {
                charge[unit] = value;
            }
        }

        return charge;
    }

    /// <summary>
    /// The ledger of a goal revision, from the records before a record when one is given: its budget, and the charges of every run that
    /// names any revision of the goal.
    /// </summary>
    public static Ledger Of(EstateModel model, RecordEnvelope goal, RecordEnvelope? before = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(goal);
        List<Run> runs = ForGoal(model, goal, before);
        JsonElement budget = goal.Body.TryGetProperty("budget", out JsonElement b) ? b : default;
        var granted = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (string unit in ChargedUnits)
        {
            if (Amount(budget, unit) is long cap)
            {
                granted[unit] = cap;
            }
        }

        var spent = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (IReadOnlyDictionary<string, long> charge in runs.Select(ChargeOf))
        {
            foreach ((string unit, long value) in charge)
            {
                spent[unit] = spent.GetValueOrDefault(unit) + value;
            }
        }

        long? concurrency = Amount(budget, "concurrency");
        // From 0.9.4 (GOAL-07; design/standing-agents.md § 10): a standing agent's budget caps each run, and its period's caps bound what
        // the runs started in the UTC-anchored period that holds the time spend together; unknown usage is charged at its cap.
        if (StandingAgents.IsStanding(goal) && StandingAgents.PeriodOf(model, goal, runs, before?.AtTime ?? DateTimeOffset.UtcNow) is StandingAgents.Period period)
        {
            var periodCaps = ChargedUnits.Where(period.Caps.ContainsKey).ToDictionary(u => u, u => period.Caps[u], StringComparer.Ordinal);
            var periodSpent = ChargedUnits.ToDictionary(u => u, u => period.Spent.GetValueOrDefault(u), StringComparer.Ordinal);
            return new Ledger(goal, periodCaps, CurrencyUnit(budget), (int)(Amount(budget, "attemptsPerStep") ?? 0), (int)(concurrency ?? DefaultConcurrency), concurrency is not null, periodSpent, runs) { PerRun = granted };
        }

        return new Ledger(goal, granted, CurrencyUnit(budget), (int)(Amount(budget, "attemptsPerStep") ?? 0), (int)(concurrency ?? DefaultConcurrency), concurrency is not null, spent, runs);
    }

    /// <summary>The revision of the goal an id names that was current when a record was written, or the latest; null when the id names no goal or none before it.</summary>
    public static RecordEnvelope? GoalAt(EstateModel model, string goal, RecordEnvelope? before = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(goal);
        if (!model.ById.TryGetValue(goal, out RecordEnvelope? record) || record.Type != "goal")
        {
            return null;
        }

        RecordEnvelope? current = null;
        foreach (string id in model.Chain(model.Latest(record)))
        {
            if (before is null || GoalRules.Before(model.ById[id], before))
            {
                current = model.ById[id];
            }
        }

        return current;
    }

    /// <summary>
    /// The cap a new run of a goal takes from its budget: the wall minutes asked for, or what remains, whichever is less; the goal's
    /// attempts per step; and what remains of the tokens and the currency where the budget states them.
    /// </summary>
    public static JsonObject CapFor(Ledger ledger, long? wallMinutes = null)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        long remaining = Within(ledger, "wallMinutes", Math.Max(ledger.Remaining("wallMinutes") ?? 0, 0));
        var cap = new JsonObject
        {
            ["wallMinutes"] = wallMinutes is long asked ? Math.Min(asked, remaining) : remaining,
            ["attemptsPerStep"] = ledger.AttemptsPerStep,
        };
        if (ledger.Remaining("tokens") is long tokens)
        {
            cap["tokens"] = Within(ledger, "tokens", Math.Max(tokens, 0));
        }

        if (ledger.Remaining("currency") is long amount)
        {
            cap["currency"] = new JsonObject { ["amount"] = Within(ledger, "currency", Math.Max(amount, 0)), ["unit"] = ledger.Currency };
        }

        return cap;
    }

    /// <summary>What remains of a unit, no more than a standing agent's run may take of it (from 0.9.4, GOAL-07).</summary>
    private static long Within(Ledger ledger, string unit, long remaining) =>
        ledger.PerRun is { } perRun && perRun.TryGetValue(unit, out long each) ? Math.Min(remaining, each) : remaining;

    /// <summary>
    /// Why a run with a cap may not start now on an assignment of a goal revision, judged from the records before a record when one is
    /// given; empty when it may. The goal is active; the cap states exactly the units the budget grants other than concurrency, and
    /// no more attempts per step than the budget; each charged unit's cap is no larger than what remains; fewer runs are in flight
    /// than the goal's concurrency; and the step has had fewer runs than its attempts.
    /// </summary>
    public static IReadOnlyList<(string Code, string Message)> StartRefusals(EstateModel model, RecordEnvelope goal, string? assignment, JsonElement cap, RecordEnvelope? before = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(goal);
        var refusals = new List<(string Code, string Message)>();
        string status = GoalRules.Status(model, goal, before);
        if (status != "active")
        {
            refusals.Add(("operation.fenced", $"Goal {goal.Id} is {status}: a run starts only while its goal is active, and a goal that is budget-limited, paused or blocked runs nothing until it is resumed."));
        }

        Ledger ledger = Of(model, goal, before);
        foreach (string unit in ChargedUnits)
        {
            bool budgeted = ledger.Budget.ContainsKey(unit);
            bool capped = Amount(cap, unit) is not null;
            if (budgeted && !capped)
            {
                refusals.Add(("operation.cap", $"The goal's budget caps {unit}, and the run's cap states none."));
            }
            else if (!budgeted && capped)
            {
                refusals.Add(("operation.cap", $"The run's cap states {unit}, which the goal's budget does not grant."));
            }
        }

        if (ledger.Currency is not null && CurrencyUnit(cap) is string unitCapped && unitCapped != ledger.Currency)
        {
            refusals.Add(("operation.cap", $"The run's cap is in {unitCapped}, and the goal's budget in {ledger.Currency}."));
        }

        long? attempts = Amount(cap, "attemptsPerStep");
        if (attempts is null || attempts > ledger.AttemptsPerStep)
        {
            refusals.Add(("operation.cap", $"The run's cap states the step's attempts, at most the {ledger.AttemptsPerStep.ToString(CultureInfo.InvariantCulture)} the goal's budget grants."));
        }

        if (Amount(cap, "concurrency") is not null)
        {
            refusals.Add(("operation.cap", "A run's cap states no concurrency; the goal's budget says how many of its runs may be in flight."));
        }

        foreach (string unit in ChargedUnits.Where(ledger.Budget.ContainsKey))
        {
            long remaining = ledger.Remaining(unit)!.Value;
            if (remaining <= 0)
            {
                refusals.Add(("operation.budget", SpentRefusal(ledger, unit)));
            }
            else if (Amount(cap, unit) is long capped && capped > remaining)
            {
                refusals.Add(("operation.budget", $"The run's cap of {capped.ToString(CultureInfo.InvariantCulture)} {unit} is more than the {remaining.ToString(CultureInfo.InvariantCulture)} that remain of the goal's budget ({ledger.Describe(unit)})."));
            }
        }

        // From 0.9.4 (GOAL-07): a standing agent's run takes no more than its budget gives each run, carries an occurrence, and starts only
        // before its until time, outside its failure pause and within its period's runs.
        if (ledger.PerRun is { } perRun)
        {
            foreach ((string unit, long each) in perRun)
            {
                if (Amount(cap, unit) is long capped && capped > each)
                {
                    refusals.Add(("operation.budget", $"The run's cap of {capped.ToString(CultureInfo.InvariantCulture)} {unit} is more than the {each.ToString(CultureInfo.InvariantCulture)} the standing agent's budget gives each run."));
                }
            }
        }

        if (StandingAgents.IsStanding(goal))
        {
            refusals.AddRange(StandingAgents.RunRefusals(model, goal, assignment, before));
        }

        if (ConcurrencyRefusal(ledger) is string busy)
        {
            refusals.Add(("operation.budget", busy));
        }

        if (assignment is not null && AttemptsRefusal(model, ledger, assignment) is string used)
        {
            refusals.Add(("operation.budget", used));
        }

        if (assignment is not null)
        {
            IReadOnlyList<string> step = StepAssignments(model, assignment);
            Run? uncertain = model.AgentRunIndex.ForAssignments(step, before).FirstOrDefault(r => r.Status == "uncertain");
            if (uncertain is not null)
            {
                refusals.Add(("operation.unreconciled", $"Run {uncertain.Id} of assignment {assignment} is uncertain; reconcile its effect under its original identity before retrying, including on another branch or goal."));
            }

            if (UnresolvedResult(model, assignment, step, before) is RecordEnvelope unresolved)
            {
                refusals.Add(("operation.unreconciled", $"Result {unresolved.Id} of this flow step's work names effects whose outcome is not known; reconcile each by reading the outside state and revise the result without it before any retry (design/flow.md § 7)."));
            }
        }

        return refusals;
    }

    /// <summary>
    /// A result of a run's flow step that names effects whose outcome is not known, at its revision current before a record when one is
    /// given: under any assignment of the same step instance, so that no fresh assignment, worker start or stale rerun retries before the
    /// effect is reconciled by reading. Null for an assignment of ordinary work, whose results keep their earlier reading.
    /// </summary>
    private static RecordEnvelope? UnresolvedResult(EstateModel model, string assignment, IReadOnlyList<string> step, RecordEnvelope? before)
    {
        if (!model.ById.TryGetValue(assignment, out RecordEnvelope? record) || FlowRuns.StepOf(model.Latest(record)) is null)
        {
            return null;
        }

        bool Counts(RecordEnvelope r) => before is null || GoalRules.Before(r, before);
        foreach (RecordEnvelope attempt in step.SelectMany(id => model.About(id, "attempt")).Where(Counts))
        {
            List<RecordEnvelope> results = model.About(attempt.Id, "result").Where(Counts).ToList();
            foreach (RecordEnvelope result in results.Where(r => !results.Any(other => other.Supersedes == r.Id)))
            {
                if (result.Body.TryGetProperty("unresolvedEffects", out JsonElement effects) && effects.ValueKind == JsonValueKind.Array && effects.GetArrayLength() > 0)
                {
                    return result;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Why the goal's budget leaves nothing for another run of a step, whatever runs are in flight and whether the goal is active: a
    /// charged unit of which nothing remains, and, for a step that has an assignment, its attempts used up. Empty when the budget
    /// leaves something for a run; the run's cap is then what remains (<see cref="CapFor"/>). Routing reads it as whether the budget
    /// allows an agent to carry the step (design/goals.md § 6).
    /// </summary>
    public static IReadOnlyList<string> Exhausted(EstateModel model, Ledger ledger, string? assignment)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(ledger);
        var reasons = ChargedUnits.Where(u => ledger.Remaining(u) is <= 0).Select(u => SpentRefusal(ledger, u)).ToList();
        if (assignment is not null && AttemptsRefusal(model, ledger, assignment) is string used)
        {
            reasons.Add(used);
        }

        return reasons;
    }

    /// <summary>Why no further run of the goal starts while those in flight hold its concurrency; null when one may start.</summary>
    public static string? ConcurrencyRefusal(Ledger ledger)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        return ledger.InFlight >= ledger.Concurrency
            ? $"{ledger.InFlight.ToString(CultureInfo.InvariantCulture)} of the goal's runs {(ledger.InFlight == 1 ? "is" : "are")} in flight, and its budget allows {ledger.Concurrency.ToString(CultureInfo.InvariantCulture)} at a time{(ledger.StatesConcurrency ? string.Empty : ", one when it states no concurrency")}."
            : null;
    }

    private static string SpentRefusal(Ledger ledger, string unit) =>
        $"The goal's budget is spent: {ledger.Describe(unit)} charged to its runs, every run in flight at its cap.";

    /// <summary>
    /// The assignments whose runs count as one step's attempts, by every revision's id: for an assignment of a run's flow step, every
    /// assignment of its work order that names the same step instance, so that a fresh assignment of a stale, reopened or rerun step
    /// never starts its attempts afresh (design/flow.md § 7), a review's apart from the step's own and one review's per subject; for any
    /// other assignment, its own revisions.
    /// </summary>
    public static IReadOnlyList<string> StepAssignments(EstateModel model, string assignment)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(assignment);
        if (!model.ById.TryGetValue(assignment, out RecordEnvelope? record))
        {
            return [assignment];
        }

        RecordEnvelope latest = model.Latest(record);
        if (FlowRuns.StepOf(latest) is not FlowRuns.StepRef step || WorkView.OrderOfAssignment(model, latest) is not RecordEnvelope order)
        {
            return model.Chain(latest);
        }

        IReadOnlyList<string> orders = model.Chain(model.Latest(order));
        RecordReference? subject = step.Review ? FlowRuns.ReviewOf(latest)?.Subject : null;
        return model.OfType("assignment")
            .Where(a => a.Subject is not null && orders.Contains(a.Subject.Id) && FlowRuns.StepOf(a) == step
                && (subject is null || (FlowRuns.ReviewOf(a)?.Subject is RecordReference other && other.Id == subject.Id && other.Hash == subject.Hash)))
            .Select(a => a.Id).Append(assignment).Distinct(StringComparer.Ordinal).ToList();
    }

    private static string? AttemptsRefusal(EstateModel model, Ledger ledger, string assignment)
    {
        IReadOnlyList<string> step = StepAssignments(model, assignment);
        int had = ledger.Attempts(step);
        return had >= ledger.AttemptsPerStep
            ? $"The step has had {had.ToString(CultureInfo.InvariantCulture)} runs, the {ledger.AttemptsPerStep.ToString(CultureInfo.InvariantCulture)} attempts per step the goal's budget grants."
            : null;
    }

    /// <summary>A unit's amount in caps or usage: a number, or for currency the amount in minor units; null when it states none.</summary>
    public static long? Amount(JsonElement caps, string unit)
    {
        if (caps.ValueKind != JsonValueKind.Object || !caps.TryGetProperty(unit, out JsonElement value))
        {
            return null;
        }

        if (unit == "currency")
        {
            return value.ValueKind == JsonValueKind.Object && value.TryGetProperty("amount", out JsonElement amount) && amount.TryGetInt64(out long minor) ? minor : null;
        }

        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : null;
    }

    /// <summary>The currency unit caps or usage state, or null.</summary>
    public static string? CurrencyUnit(JsonElement caps) =>
        caps.ValueKind == JsonValueKind.Object && caps.TryGetProperty("currency", out JsonElement currency) && currency.ValueKind == JsonValueKind.Object && currency.TryGetProperty("unit", out JsonElement unit) && unit.ValueKind == JsonValueKind.String ? unit.GetString() : null;

    private static HashSet<string> Strings(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement values) && values.ValueKind == JsonValueKind.Array
            ? values.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToHashSet(StringComparer.Ordinal)
            : [];
}
