// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vericairn.Records.Canonical;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Types;

namespace Vericairn.Records.Estate;

/// <summary>
/// A run's position (the estate's design/flow.md §§ 5 to 8; design/release-procedure.md § 5): each step of its flow, once or once
/// per item, with its state derived from the records whenever it is asked and never stored, so a clone, a restore or a second machine
/// derives the same position. A step is done when its done predicates hold and each declared output exists at an exact hash, reviewed
/// where declared; stale when an input it used changed after use; blocked, with the failing predicate, while what it waits on is not
/// done or its preconditions fail; in review while its output awaits review; stopped while a person holds its role, it is a reserved
/// act, or required attention arises; next otherwise; and off when the run's configuration leaves it out. From 0.9.4 (FIX-143) a step
/// of a run its goal's sponsor closed that is neither done nor off is unsettled, with the closer's reason, and never done. Retries go by outcome
/// (§ 7): an uncertain effect stops the step until it is reconciled by reading; a failed run backs off within the step's attempts;
/// findings start another attempt within them; a failed step takes its failure route; and a spent retry budget stops it for the
/// sponsor, only what depends on it waiting. Every attempt stays recorded and shown. Reading grants nothing.
/// </summary>
public static partial class FlowPosition
{
    /// <summary>The states of a step of a run, in the state language's flow-step vocabulary.</summary>
    public static readonly ImmutableArray<string> States = ["done", "next", "blocked", "stale", "in-review", "stopped", "off", "unsettled"];

    /// <summary>
    /// The states of an item a step produces or collects (design/flow.md § 5): satisfied; missing; unproven (its provenance does not
    /// hold); unverified (a declared verification does not pass at its exact hash); in review (it awaits its review, or its review found
    /// what to change); stale (it changed after its review); and off (configured off, an optional item only).
    /// </summary>
    public static readonly ImmutableArray<string> ItemStates = ["satisfied", "missing", "unproven", "unverified", "in-review", "stale", "off"];

    /// <summary>
    /// The kinds of required attention a run raises, each an ask to the sponsor (design/flow.md §§ 7 and 8): an uncertain effect, a failed
    /// step whose failure route stops, a spent retry budget, the goal's limit of consecutive failed steps, an evaluation of impossible, and
    /// from 0.9.4 (PROC-18) a step that missed its deadline under the rule that asks the sponsor, and from 0.9.4 (PROC-19) a decision taking
    /// a path back past the most times its transition allows.
    /// </summary>
    public static readonly ImmutableArray<string> AttentionKinds = ["uncertain", "failed", "exhausted", "consecutive-failures", "impossible", "missed", "loop"];

    /// <summary>
    /// The states of a decision transition's decision for a step's current round (from 0.9.4, PROC-19): pending, waiting on its decider;
    /// held, its decider chose to hold it and decides again; in review, an agent's decision awaiting its review before it takes effect;
    /// taken, in effect, the steps its paths lead to eligible; returning, a path back taken, the earlier step running again first; and
    /// attention, its deadline missed or a path back taken past its limit, asked of the sponsor.
    /// </summary>
    public static readonly ImmutableArray<string> DecisionStates = ["pending", "held", "in-review", "taken", "returning", "attention"];

    /// <summary>The wait before the first run after a failed run; each further failed run in a row doubles it (design/flow.md § 7).</summary>
    public static readonly TimeSpan RetryBackoff = TimeSpan.FromMinutes(1);

    /// <summary>The longest wait between runs after failed runs.</summary>
    public static readonly TimeSpan RetryBackoffLimit = TimeSpan.FromHours(1);

    /// <summary>One item of a step instance with its state, derived from the records.</summary>
    /// <param name="Declared">The item as the flow declares it.</param>
    /// <param name="State">One of <see cref="ItemStates"/>.</param>
    /// <param name="Reasons">Why, every unmet requirement listed; empty when satisfied.</param>
    /// <param name="Value">The item as it exists now; null while missing or off.</param>
    /// <param name="Producer">Who produced it: a result's author, a record's author, a decision's decider.</param>
    /// <param name="Review">The review that satisfies its review requirement, when one does.</param>
    /// <param name="Evidence">The verifications that satisfy its evidence.</param>
    public sealed record ItemState(FlowOutput Declared, string State, IReadOnlyList<string> Reasons, Output? Value, string? Producer, RecordEnvelope? Review, IReadOnlyList<RecordEnvelope> Evidence)
    {
        /// <summary>True when the item holds every requirement it declares.</summary>
        public bool Satisfied => State == "satisfied";

        /// <summary>The review it takes, its step's when it declares none, with the reviewer role it names or the estate's reviewer role.</summary>
        public FlowReview? Requirement { get; init; }
    }

    /// <summary>A step's output as it exists now: the record that carries it and its exact hash.</summary>
    /// <param name="Name">The output's name.</param>
    /// <param name="Kind">The item's kind.</param>
    /// <param name="Carrier">The record that carries it: a file's result, or the record itself.</param>
    /// <param name="Hash">A file's content hash, or the record's hash.</param>
    /// <param name="MediaType">A file's media type, when its result names one.</param>
    public sealed record Output(string Name, string Kind, RecordEnvelope Carrier, string Hash, string? MediaType);

    /// <summary>An input of a step: what carries it now, what the step's brief pinned, and how it changed after use.</summary>
    /// <param name="Name">The input's name.</param>
    /// <param name="From">subject or step.</param>
    /// <param name="Source">The subject field, or the producing step instance and output, in words.</param>
    /// <param name="Carrier">The record that carries it now; null while it does not exist.</param>
    /// <param name="Hash">Its exact hash now: a file's or a record's.</param>
    /// <param name="Pinned">The record the step's brief pinned for it; null when none did.</param>
    /// <param name="Change">How it changed after the step used it; null when it did not.</param>
    public sealed record Input(string Name, string From, string Source, RecordEnvelope? Carrier, string? Hash, RecordReference? Pinned, string? Change)
    {
        /// <summary>The typed form this input receives in place of its carrier.</summary>
        public string? Projection { get; init; }

        /// <summary>The runtime's attributed, bounded projection; absent while its source cannot establish it.</summary>
        public JsonObject? Projected { get; init; }
    }

    /// <summary>A record predicate of a step, bound to the run, with its verdict.</summary>
    /// <param name="Predicate">The bound predicate.</param>
    /// <param name="Verdict">Its verdict now.</param>
    public sealed record Check(JsonElement Predicate, GoalPredicates.Verdict Verdict)
    {
        internal bool Bound { get; init; } = true;
        internal string? BindingReason { get; init; }
        internal IReadOnlyList<RecordEnvelope>? Selected { get; init; }
        internal IReadOnlyList<GoalPredicates.PlacedWorkBlocker> WaitingWork { get; init; } = [];
    }

    internal sealed record WaitingWorkOrder(string Key, string Title, string State, string? WaitsOn, string? WaitsOnName, string Action)
    {
        internal JsonObject ToJson() => new()
        {
            ["key"] = Key, ["title"] = Title, ["state"] = State, ["waitsOn"] = WaitsOn, ["waitsOnName"] = WaitsOnName, ["action"] = Action,
        };
    }

    /// <summary>One attempt at a step instance's work, as recorded: a later attempt never removes it (design/flow.md § 7).</summary>
    /// <param name="Assignment">The assignment it was made under.</param>
    /// <param name="Attempt">The attempt.</param>
    /// <param name="Result">Its result, at its current revision; null while it has none.</param>
    public sealed record AttemptState(RecordEnvelope Assignment, RecordEnvelope Attempt, RecordEnvelope? Result)
    {
        /// <summary>Its result's outcome, or open while it has none.</summary>
        public string Outcome => Result is null ? "open" : EstateModel.BodyString(Result, "outcome") ?? "?";
    }

    /// <summary>
    /// A review before hand-off a step instance waits on, which routing dispatches to its reviewer role (design/flow.md § 6): the items
    /// it covers, their one review requirement, the exact subject that carries them, the step's authors, who never review it unless the
    /// requirement is self, and the assignments that already carry it.
    /// </summary>
    /// <param name="Items">The items, by name; empty for a step that declares none, whose result it reviews.</param>
    /// <param name="Requirement">Their review requirement.</param>
    /// <param name="Role">The role whose principals review: the one the requirement names, or the estate's reviewer role.</param>
    /// <param name="Subject">The exact record that carries the items: a file's result, or the item's record.</param>
    /// <param name="Authors">The authors of the step's work.</param>
    /// <param name="Assignments">The review assignments of this subject and these items, oldest first; the last one holds the review.</param>
    public sealed record PendingReview(IReadOnlyList<string> Items, FlowReview Requirement, string Role, RecordEnvelope Subject, IReadOnlySet<string> Authors, IReadOnlyList<RecordEnvelope> Assignments)
    {
        /// <summary>The subject's exact hash.</summary>
        public string Hash => Subject.ComputedHash;

        /// <summary>What is reviewed, in words.</summary>
        public string What => Items.Count == 0 ? $"result {Subject.Id}" : $"item{(Items.Count == 1 ? string.Empty : "s")} {string.Join(", ", Items)} in {Subject.Type} {Subject.Id}";
    }

    /// <summary>Required attention a run raises (design/flow.md §§ 7 and 8), which becomes an ask to the sponsor.</summary>
    /// <param name="Kind">One of <see cref="AttentionKinds"/>.</param>
    /// <param name="Trigger">The record that raised it, which the ask names as its subject.</param>
    /// <param name="Summary">Why, in words.</param>
    public sealed record Attention(string Kind, RecordEnvelope Trigger, string Summary);

    /// <summary>A failure the latest work of a step instance stands on, and the route it takes (design/flow.md § 7).</summary>
    /// <param name="Record">The failing record: a result that is blocked or abandoned, or a review that failed it.</param>
    /// <param name="Summary">Why, in words.</param>
    /// <param name="Route">Its failure route.</param>
    public sealed record Failure(RecordEnvelope Record, string Summary, FlowFailure Route);

    /// <summary>
    /// A step's due time under its timing contract (from 0.9.4, PROC-18; design/flow.md § 7), computed from the records and the runtime's
    /// clock, never an author's claim: when it is due and why, the zone its local times are read in, its deadline and, once the deadline
    /// passed before the step was taken, the missed-time rule it took.
    /// </summary>
    /// <param name="At">When it is due: it starts no earlier, within its window; null while the time it counts from is not yet in the records.</param>
    /// <param name="Reason">Why, in words: what it counts from and how, or what it still waits for.</param>
    public sealed record StepDue(DateTimeOffset? At, string Reason)
    {
        /// <summary>The step's timing in words.</summary>
        public string Timing { get; init; } = "instant";

        /// <summary>The IANA time zone its local times are read in.</summary>
        public string Zone { get; init; } = FlowTiming.Utc;

        /// <summary>The latest time it may start before it is missed; null without a deadline, or while it is not yet due.</summary>
        public DateTimeOffset? Deadline { get; init; }

        /// <summary>The missed-time rule it took once its deadline passed before it was taken: late, skip or attention; null while it is not missed.</summary>
        public string? Missed { get; init; }

        /// <summary>The record its due time counts from, about which a missed step asks the sponsor.</summary>
        internal RecordEnvelope? From { get; init; }

        /// <summary>The end of the first observed reminder window, which may close earlier than the flow's deadline.</summary>
        internal DateTimeOffset? ReminderEnd { get; init; }

        /// <summary>The time the basis became eligible for a reminder.</summary>
        internal DateTimeOffset? ReminderReadyAt { get; init; }

        /// <summary>The reason a step not yet due is blocked, when it differs from the due time's own words.</summary>
        internal string? Blocking { get; init; }

        /// <summary>True when the sponsor answered an ask about the record it counts from, so a missed step runs once, late.</summary>
        internal bool Answered { get; init; }
    }

    /// <summary>
    /// A decision transition's decision for a step instance's current round (from 0.9.4, PROC-19; the estate's design/flow.md § 5): the
    /// step's item of kind decision, on record or, for a rule's not yet recorded, pending. A rule's is read from the records as they stood
    /// when the round began, naming the records it read, and recorded by who takes the step as a flow-decision observation; a role's
    /// principal, an agent or a person, records its own as a result of its current assignment of the step, with its paths, reasons and
    /// evidence by hash; a missed deadline takes the default path where the transition says so, recorded as a rule's is. The state is
    /// derived from those records, never stored, and the decision is distinct from the estate's decision records.
    /// </summary>
    /// <param name="State">One of <see cref="DecisionStates"/>.</param>
    /// <param name="Configured">The decider in this run: rule, role or rule-then-role.</param>
    /// <param name="Paths">The path or paths it takes; empty while it is pending or held.</param>
    /// <param name="Decider">Who decided: rule (a rule held), default (no rule held), agent, person or deadline; null while it is pending or held.</param>
    /// <param name="By">The principal who decided, for an agent's or a person's decision.</param>
    /// <param name="Record">The result that records an agent's or a person's decision.</param>
    /// <param name="Reasons">Why: the decider's reasons, or what the rule read and found.</param>
    /// <param name="Evidence">The records it rests on by hash: the evidence a principal named, or the records the rule read.</param>
    /// <param name="At">When it was decided: the result's time, the time as of which the rule read the records, or the deadline.</param>
    public sealed record StepDecision(string State, string Configured, IReadOnlyList<string> Paths, string? Decider, string? By, RecordEnvelope? Record, string Reasons,
        IReadOnlyList<RecordReference> Evidence, DateTimeOffset? At)
    {
        /// <summary>When the round began: the step ready, or due, or the step it went back to done again.</summary>
        public DateTimeOffset Since { get; init; }

        /// <summary>The review that let an agent's decision take effect, when its transition requires one.</summary>
        public RecordEnvelope? Review { get; init; }

        /// <summary>For a path back, the times the run took it before this decision, one a round.</summary>
        public int Taken { get; init; }

        /// <summary>For a rule's decision, the rule that matched, its number from 1, or default, or deadline for a deadline's default; null for a principal's.</summary>
        public string? Rule { get; init; }
    }

    /// <summary>One instance of a step: the step, once or once per name its each field lists, with its derived state.</summary>
    /// <param name="Step">The flow's step.</param>
    /// <param name="Instance">The instance, for a step that runs over a list under each.</param>
    /// <param name="State">One of <see cref="States"/>.</param>
    /// <param name="Reasons">Why it is in that state, the first reason first; every failing predicate of a blocked step.</param>
    /// <param name="Principal">Who holds it or would carry it by its role, from the records; null when no one is named.</param>
    /// <param name="Assignment">The assignment that holds it, the latest of its step.</param>
    /// <param name="Result">The holding assignment's latest result.</param>
    /// <param name="Review">The review that clears it: a work step's review before hand-off, or a review step's own review.</param>
    /// <param name="Outputs">Its outputs as they exist now.</param>
    /// <param name="Items">Each item it declares, with its state.</param>
    /// <param name="Inputs">Its inputs, now and as pinned.</param>
    /// <param name="Done">Its done predicates and their verdicts.</param>
    /// <param name="DoneAt">When it was done: its newest carrying record; null when it is not.</param>
    /// <param name="Waiting">For a stale step, whether something it waits on still holds it, so it reruns only once that is done.</param>
    public sealed record StepInstance(FlowStep Step, string? Instance, string State, IReadOnlyList<string> Reasons, string? Principal, RecordEnvelope? Assignment, RecordEnvelope? Result,
        RecordEnvelope? Review, IReadOnlyList<Output> Outputs, IReadOnlyList<ItemState> Items, IReadOnlyList<Input> Inputs, IReadOnlyList<Check> Done, DateTimeOffset? DoneAt, bool Waiting = false)
    {
        /// <summary>The open placed work that keeps the step's done predicates from holding.</summary>
        internal IReadOnlyList<WaitingWorkOrder> WaitingWork { get; init; } = [];

        /// <summary>The step instance an assignment names.</summary>
        public FlowRuns.StepRef Ref => new(Step.Key, Instance);

        /// <summary>The instance in words: key, or key[item].</summary>
        public string Name => Ref.ToString();

        /// <summary>
        /// Every attempt at its work, under each assignment that carried it, oldest first: no attempt or result is ever lost. From 0.9.7
        /// (FIX-207) that includes every superseded revision of the step's current assignments.
        /// </summary>
        public IReadOnlyList<AttemptState> Attempts { get; init; } = [];

        /// <summary>The agent runs its work has had, charged, counted against the goal's attempts per step across every assignment of it.</summary>
        public int AttemptsUsed { get; init; }

        /// <summary>The attempts per step the goal's budget grants.</summary>
        public int AttemptsAllowed { get; init; }

        /// <summary>The reviews before hand-off it waits on, which routing dispatches.</summary>
        public IReadOnlyList<PendingReview> Reviews { get; init; } = [];

        /// <summary>The required attention it raises, which becomes an ask to the sponsor; null when it raises none.</summary>
        public Attention? Attention { get; init; }

        /// <summary>The failure its latest work stands on; null when it stands on none.</summary>
        public Failure? Failed { get; init; }

        /// <summary>True when it reruns from a fresh assignment: stale, reopened by a failure route, or rerun after one.</summary>
        public bool Rerun { get; init; }

        /// <summary>
        /// Why a stopped step waits on a person, one of <see cref="FlowStops.Kinds"/> (design/flow.md § 8): a person holds its role or
        /// its assignment, it is a reserved act, or required attention arises; null when it is not stopped.
        /// </summary>
        public string? Stop { get; init; }

        /// <summary>
        /// For a reserved step that is next, the exact command the operator runs, computed from the records as they stand now and never
        /// before the step is next (design/release-procedure.md § 6); null for every other step.
        /// </summary>
        public string? Command { get; init; }

        /// <summary>
        /// For a reserved step, when it was asked: the current goal revision, or the latest time a step it waits on was done, whichever is
        /// later, and from 0.9.4 (FIX-144) no earlier than any optional step it waits on was skipped; a close of its request made earlier
        /// never answers this ask. Null for every other step.
        /// </summary>
        public DateTimeOffset? AskedSince { get; init; }

        /// <summary>
        /// Its due time under its timing contract (from 0.9.4, PROC-18), for a step neither done nor off whose timing gates its start: a
        /// delay, a time, a schedule, an event, a window or a deadline; null for an instant step and a watch.
        /// </summary>
        public StepDue? Due { get; init; }

        /// <summary>The reminder window remains available for reconciliation after the step settles.</summary>
        internal StepDue? ReminderDue { get; init; }

        /// <summary>The instant at which an armed reserved act must still be held, even when the step has settled.</summary>
        internal DateTimeOffset? ReservedActDueAt { get; init; }

        /// <summary>
        /// For an optional step that is off, when it was skipped in the run's current shape (from 0.9.4, FIX-144): the operator's dismissal
        /// of its request, or the goal revision that turned it off, unless it was done or dismissed before that revision; null when it was
        /// off since the run took its shape, and for every other step. The steps after it are asked no earlier.
        /// </summary>
        internal DateTimeOffset? SkippedAt { get; init; }

        /// <summary>
        /// From 0.9.4 (PROC-19), for a step with a decision transition, its decision for the current round: pending, held, in review,
        /// taken, returning or attention; null for every other step, and for one not yet ready to decide.
        /// </summary>
        public StepDecision? Decision { get; init; }

        /// <summary>From 0.9.4 (PROC-19), for a step that is off because a decision took another path, why; null otherwise.</summary>
        internal string? DecidedOff { get; init; }
    }

    /// <summary>A run's position.</summary>
    /// <param name="Goal">The goal's current revision.</param>
    /// <param name="Flow">The resolved flow; null when it does not resolve here.</param>
    /// <param name="Unavailable">Why the flow does not resolve here.</param>
    /// <param name="Configuration">The run's configuration.</param>
    /// <param name="Work">The run's work order.</param>
    /// <param name="Steps">Every step instance, in the flow's order.</param>
    public sealed record Position(RecordEnvelope Goal, FlowDefinition? Flow, string? Unavailable, FlowRuns.Configuration? Configuration, RecordEnvelope? Work, IReadOnlyList<StepInstance> Steps)
    {
        /// <summary>True when every step of the run is done or off: the run is complete, and the goal's evaluation and acceptance remain.</summary>
        public bool Complete => Flow is not null && Steps.Count > 0 && Steps.All(s => s.State is "done" or "off");

        /// <summary>
        /// The goal-status that closed the run (from 0.9.4, FIX-143): who decides for its goal, a person, closed it with a reason for each
        /// step it had not settled, and every step neither done nor off is unsettled; null while the run is not closed.
        /// </summary>
        public RecordEnvelope? Closing { get; init; }

        /// <summary>The step instances a closed run leaves unsettled; empty for a run that is not closed.</summary>
        public IEnumerable<StepInstance> Unsettled => Steps.Where(s => s.State == "unsettled");

        /// <summary>The instances that are part of the run.</summary>
        public IEnumerable<StepInstance> Running => Steps.Where(s => s.State != "off");

        /// <summary>The instance a step reference names, or null.</summary>
        public StepInstance? Find(FlowRuns.StepRef step) => Steps.FirstOrDefault(s => s.Ref == step.Work);

        /// <summary>
        /// The required attention the whole run raises: the goal's limit of consecutive failed steps reached, or an evaluation of
        /// impossible. Each fences the run's dispatch until the sponsor answers its ask.
        /// </summary>
        public IReadOnlyList<Attention> RunAttention { get; init; } = [];

        /// <summary>
        /// The run's stops, in the order the flow reaches them (design/flow.md § 8): each step, review or run-wide matter that waits on a
        /// person, with who it waits on, why and how it reaches them, at most three delivered to each person at a time.
        /// </summary>
        public IReadOnlyList<FlowStops.RunStop> Stops { get; init; } = [];

        /// <summary>The time the position was derived at: the read's, or for canonical status the records' own (<see cref="FlowStops.RecordedTime"/>).</summary>
        public DateTimeOffset At { get; init; }

        /// <summary>
        /// How many stops reach each person across every run, delivered or due: at most <see cref="FlowStops.PerDelivery"/>, the rest
        /// queued; what routing counts before it lets one more reach a person.
        /// </summary>
        public IReadOnlyDictionary<string, int> Reaching { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal);

        internal IReadOnlyDictionary<FlowRuns.StepRef, RecordEnvelope[]> TransitionInputs { get; init; } =
            new Dictionary<FlowRuns.StepRef, RecordEnvelope[]>();
    }

    /// <summary>
    /// Whether a principal holds a reserved act now (design/flow.md § 8; design/operating-modes.md § 6): a person with the operator role,
    /// to whom a reserved step's request is put. No grant of a reserved act takes effect before ID-04 makes its scope a checked name, so
    /// no agent holds one in this build. Whether a record is the act itself is <see cref="IsReservedAct"/>.
    /// </summary>
    public static bool HoldsReservedAct(EstateModel model, string? principal)
    {
        ArgumentNullException.ThrowIfNull(model);
        return GoalRules.IsPerson(model, principal) && model.HasRole(principal, Roles.Operator);
    }

    /// <summary>
    /// Whether a record is an act of a reserved step's holder (design/flow.md § 8): its signatures are authentic, so its author is who it
    /// claims, and that author was a person with the operator role, by an authentic chain of principal revisions, when it was made. A
    /// record's claimed author, an author's role granted later, and an unsigned or altered record never count; a past act of an operator
    /// whose role was revoked afterwards still does when signed history places it before the revocation (PolicyAuthority.OperatorAt).
    /// </summary>
    public static bool IsReservedAct(EstateModel model, RecordEnvelope record)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(record);
        return SignatureChecks.IsAuthentic(model, record) && PolicyAuthority.OperatorAt(model, record);
    }

    /// <summary>A timed act armed before it was due lapses if its author no longer held the operator role when it ran.</summary>
    internal static bool ReservedActLapsed(EstateModel model, RecordEnvelope act, DateTimeOffset at, DateTimeOffset? dueAt)
    {
        if (dueAt is not DateTimeOffset due || due > at || act.AtTime >= due)
            return false;
        if (model.CurrentPrincipal(act.By) is not RecordEnvelope current)
            return true;

        RecordEnvelope? then = model.Chain(current).Select(id => model.ById.GetValueOrDefault(id)).OfType<RecordEnvelope>().LastOrDefault(r => r.AtTime <= due);
        return then is null || EstateModel.BodyString(then, "kind") != "human" || !TJson.Strings(then.Body, "roles").Contains(Roles.Operator, StringComparer.Ordinal);
    }

    // A release run that names its destination counts publications there. Bind the destination at derivation time so the
    // historical flow definitions keep their exact pins and reservation checks can use the same predicate as completion.
    internal static JsonElement BindDonePredicate(EstateModel model, JsonElement predicate, IReadOnlyDictionary<string, string> bindings)
    {
        JsonElement bound = FlowRuns.Bind(predicate, bindings);
        string? destination = bindings.GetValueOrDefault("subject.destination") ?? bindings.GetValueOrDefault("subject.repository");
        JsonElement fields = TJson.Object(bound, "fields");
        if (model.Manifest?.RecordFormat is not >= 3 || string.IsNullOrWhiteSpace(destination)
            || TJson.Text(bound, "type") != "release" || TJson.Text(fields, "status") != "published"
            || fields.TryGetProperty("repository", out _))
            return bound;

        JsonObject scoped = JsonNode.Parse(bound.GetRawText())!.AsObject();
        scoped["fields"]!["repository"] = destination;
        return JsonSerializer.SerializeToElement(scoped);
    }

    /// <summary>Derives a run's position from the records at a time (due times, watches and backoffs read it); nothing is stored.</summary>
    public static Position Derive(EstateModel model, RecordEnvelope goal, DateTimeOffset at) => Derive(model, goal, at, deliver: true);

    /// <summary>
    /// A run's position, with its stops delivered across every run (at most three reach one person at a time, design/cohesion-contract.md
    /// § 5) or, for that delivery itself, each run's stops before it.
    /// </summary>
    internal static Position Derive(EstateModel model, RecordEnvelope goal, DateTimeOffset at, bool deliver, bool includeTransitionInputs = false)
    {
        using var confirmation = new EvidenceConfirmation();
        return Derive(model, goal, at, deliver, confirmation, includeTransitionInputs);
    }

    internal static Position Derive(EstateModel model, RecordEnvelope goal, DateTimeOffset at, bool deliver,
        EvidenceConfirmation confirmation, bool includeTransitionInputs = false)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(goal);
        RecordEnvelope current = model.Latest(goal);
        (FlowDefinition? flow, string? unavailable) = FlowRuns.Resolve(model, current);
        RecordEnvelope? work = FlowRuns.Work(model, current);
        if (flow is null)
        {
            return new Position(current, null, unavailable, null, work, []) { At = at };
        }

        FlowRuns.Configuration configuration = FlowRuns.Configure(model, current, flow);
        var evidence = new Dictionary<(string Binding, string? Result, string Record), EvidenceMatch>();
        var deriving = new Deriving(model, current, flow, configuration, work, at, [], null, evidence, confirmation);
        deriving.All();

        // From 0.9.4 (PROC-19) a decision that took a path back returns the run to that step, but only one that counts in its round, which
        // only a derivation can tell, since its round, its deadline and the kind of decider the round takes are derived: the first
        // derivation, without those returns, judges each deciding step's round, and the position is derived again with the returns of the
        // decisions it did not find counting for nothing.
        IReadOnlySet<string> discounted = deriving.Discounted;
        if (deriving.Returning)
        {
            deriving = new Deriving(model, current, flow, configuration, work, at, [], discounted, evidence, confirmation);
            deriving.All();
        }

        // A failure route through a branch returns the run to the branch's returnTo step once the branch's steps are done, which only a
        // derivation can tell: the position is derived once more with those returns.
        if (deriving.BranchReturns() is { Count: > 0 } returns)
        {
            deriving = new Deriving(model, current, flow, configuration, work, at, returns, discounted, evidence, confirmation);
            deriving.All();
        }

        // From 0.9.4 (FIX-143): a closed run's steps that are neither done nor off are unsettled, with the closer's reason, and the run
        // raises no attention and has no stop; nothing that comes after the closing makes an unsettled step done but its own records.
        RecordEnvelope? closing = GoalRules.Closing(model, current);
        // From 0.9.4 (PROC-19) a decision that ended the run turns off every step not done, whatever their order.
        List<StepInstance> derivedSteps = deriving.Ended();
        IReadOnlyList<StepInstance> steps = closing is null ? derivedSteps : Unsettle(derivedSteps, closing);
        string? retirement = RetiredReleaseRun(model, current, flow, work);
        if (retirement is not null && closing is null)
        {
            steps = steps.Select(step => step.State is "done" or "off" ? step : step with
            {
                State = "unsettled",
                Reasons = [retirement],
                Principal = null,
                Stop = null,
                Command = null,
                AskedSince = null,
                Due = null,
                ReminderDue = null,
                Attention = null,
                Reviews = [],
                WaitingWork = [],
                Waiting = false,
                Rerun = false,
            }).ToList();
        }
        // An ended run keeps its derived step history, while only a live run can wait on placed work.
        if (steps.Any(step => step.WaitingWork.Count > 0) && !GoalRules.IsLiveRunStatus(GoalRules.Status(model, current)))
        {
            steps = steps.Select(step => step.WaitingWork.Count == 0 ? step : step with { WaitingWork = [] }).ToList();
        }

        var position = new Position(current, flow, null, configuration, work, steps)
        {
            RunAttention = closing is null && retirement is null ? deriving.RunAttention() : [],
            At = at,
            Closing = closing,
        };
        if (includeTransitionInputs) position = position with { TransitionInputs = deriving.TransitionInputs(steps) };
        if (retirement is null) position = position with { Stops = FlowStops.Of(model, position, at) };
        if (!deliver)
        {
            return position;
        }

        (IReadOnlyList<FlowStops.RunStop> stops, IReadOnlyDictionary<string, int> reaching) = FlowStops.Deliver(model, position, at, confirmation);
        return position with { Stops = stops, Reaching = reaching };
    }

    // A release run binds an exact version and a work order that plans that edition. A carrier may since have been revised
    // for a different version, so read its retained plans when identifying the edition of this run.
    private static string? RetiredReleaseRun(EstateModel model, RecordEnvelope goal, FlowDefinition flow, RecordEnvelope? work)
    {
        if (model.Manifest is not { RecordFormat: >= 3 } || work is null
            || TJson.Text(TJson.Object(FlowRuns.Plan(goal), "subject"), "version") is not string version
            || FlowRuns.Product(model, goal, flow) is not string product)
            return null;

        bool carriesRelease = model.Chain(work).Select(id => TJson.Object(model.ById[id].Body, "releasePlan"))
            .Any(plan => TJson.Text(plan, "version") == version && TJson.Text(plan, "product") is string planned
                && LivingDocuments.ProductIdentity(model, planned) == product);
        if (!carriesRelease || ReleaseEditionAuthority.Read(model).For(product, version) is not { State: "retired" } edition)
            return null;

        return $"Release {version} is historical by operator decision {edition.Decision.Id}."
            + (edition.ActiveVersion is string successor ? $" Release {successor} is authorized to advance." : string.Empty);
    }

    /// <summary>
    /// A closed run's steps: each that is neither done nor off becomes unsettled, its first reason the closing's own reason for it, its
    /// stop, command, attention, reviews and waiting work gone. Its other reasons stay as derived.
    /// </summary>
    private static List<StepInstance> Unsettle(IReadOnlyList<StepInstance> instances, RecordEnvelope closing)
    {
        IReadOnlyList<RunClosings.Unsettled> named = RunClosings.Of(closing);
        return instances.Select(instance =>
        {
            if (instance.State is "done" or "off")
            {
                return instance;
            }

            string reason = named.FirstOrDefault(n => n.Key == instance.Step.Key && n.Instance == instance.Instance) is RunClosings.Unsettled own
                ? $"unsettled: its run was closed by goal-status {closing.Id} at {Time(closing.AtTime)} before this step was done: {own.Reason}"
                : $"unsettled: its run was closed by goal-status {closing.Id} at {Time(closing.AtTime)}, which names no reason for this step, done or off when the run was closed";
            return instance with { State = "unsettled", Reasons = [reason, .. instance.Reasons], Stop = null, Command = null, Attention = null, Reviews = [], WaitingWork = [], Rerun = false };
        }).ToList();
    }

    /// <summary>The closing of a closed run as JSON: its record, who closed it and when, its note, and each step it names with its reason and its state now.</summary>
    public static JsonObject? ClosingJson(EstateModel model, Position position)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(position);
        if (position.Closing is not RecordEnvelope closing)
        {
            return null;
        }

        return new JsonObject
        {
            ["record"] = new JsonObject { ["type"] = closing.Type, ["id"] = closing.Id, ["hash"] = closing.ComputedHash },
            ["by"] = closing.By,
            ["byName"] = Routing.NameOf(model, closing.By),
            ["at"] = closing.At,
            ["note"] = EstateModel.BodyString(closing, "note"),
            ["unsettled"] = new JsonArray(RunClosings.Of(closing).Select(u => (JsonNode)new JsonObject
            {
                ["key"] = u.Key,
                ["instance"] = u.Instance,
                ["reason"] = u.Reason,
                ["state"] = position.Find(u.Ref)?.State,
            }).ToArray()),
        };
    }

    /// <summary>The steps a closed run leaves unsettled, each with the closing's reason for it, on one line; empty for a run that is not closed.</summary>
    public static string UnsettledText(Position position)
    {
        ArgumentNullException.ThrowIfNull(position);
        if (position.Closing is not RecordEnvelope closing)
        {
            return string.Empty;
        }

        IReadOnlyList<RunClosings.Unsettled> named = RunClosings.Of(closing);
        return string.Join("; ", position.Unsettled.Select(s => $"{s.Name} ({named.FirstOrDefault(n => n.Key == s.Step.Key && n.Instance == s.Instance)?.Reason ?? "no reason named"})"));
    }

    /// <summary>
    /// The principals whose review of an item a requirement admits, as a test of each review: those the run names for its role, or with no
    /// role named any reviewer or operator, and those an assignment of the item's review carries; the producers too for the author's own
    /// review; and only a person in a role the flow marks a person's, whoever the roster or an assignment names.
    /// </summary>
    private static Func<RecordEnvelope, bool> ReviewAdmits(EstateModel model, RecordEnvelope goal, FlowDefinition flow, FlowReview required, IReadOnlyList<RecordEnvelope> reviews, string? item,
        IReadOnlyList<(RecordEnvelope Subject, string Hash)> versions, IReadOnlySet<string> producers)
    {
        HashSet<string> named = Routing.Principals(model, goal, required.Role ?? Roles.Reviewer).Principals.ToHashSet(StringComparer.Ordinal);
        named.UnionWith(reviews.Where(a => FlowRuns.ReviewOf(a) is FlowRuns.ReviewRef carried && (item is null ? carried.Items.Count == 0 : carried.Items.Contains(item, StringComparer.Ordinal))
                && versions.Any(v => v.Subject.Id == carried.Subject.Id))
            .Select(a => EstateModel.BodyString(a, "contributor")).OfType<string>());
        if (required.Independence == "self")
        {
            named.UnionWith(producers);
        }

        // A review in a role the flow marks a person's is a person's, whoever the roster or an assignment names.
        bool person = flow.Role(required.Role ?? Roles.Reviewer)?.Holder == "person";
        return review => (!person || GoalRules.IsPerson(model, review.By))
            && (named.Contains(review.By) || (required.Role is null && (model.HasRoleAt(review.By, Roles.Reviewer, review) || model.HasRoleAt(review.By, Roles.Operator, review))));
    }

    /// <summary>
    /// Whether a reviewer meets an independence: self admits anyone, the author's own check; independent another principal than the
    /// producers; person a person among them; other-harness an agent on another harness than the producer's. A review in a role the
    /// flow marks a person's is never an agent's.
    /// </summary>
    private static bool ReviewerQualifies(EstateModel model, FlowDefinition flow, string reviewer, HashSet<string> producers, string producer, FlowReview required)
    {
        if (flow.Role(required.Role ?? Roles.Reviewer)?.Holder == "person" && !GoalRules.IsPerson(model, reviewer))
        {
            return false;
        }

        if (required.Independence == "self")
        {
            return true;
        }

        if (producers.Contains(reviewer) || reviewer == producer)
        {
            return false;
        }

        return required.Independence switch
        {
            "person" => GoalRules.IsPerson(model, reviewer),
            "other-harness" => FlowRuns.Harness(model, reviewer) is string harness
                && producers.Append(producer).Select(p => FlowRuns.Harness(model, p)).OfType<string>().All(used => !string.Equals(used, harness, StringComparison.OrdinalIgnoreCase)),
            _ => true,
        };
    }

    /// <summary>
    /// The latest review of a principal's decision at its exact hash that its transition's review admits (from 0.9.4, PROC-19), recorded
    /// before a record when one is given: by a principal the run names for the review's role, or with no role named a reviewer or operator,
    /// or one an assignment of the step's review carries, who meets the review's independence and is never the decider. The one definition
    /// of a decision's review, which the position and the decisions' own reading share; null when none is recorded.
    /// </summary>
    internal static RecordEnvelope? DecisionReview(EstateModel model, RecordEnvelope goal, FlowDefinition flow, FlowReview required, RecordEnvelope decision, string decider,
        IReadOnlyList<RecordEnvelope> reviews, RecordEnvelope? before)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(flow);
        ArgumentNullException.ThrowIfNull(required);
        ArgumentNullException.ThrowIfNull(decision);
        var producers = new HashSet<string>(StringComparer.Ordinal) { decider };
        Func<RecordEnvelope, bool> admits = ReviewAdmits(model, model.Latest(goal), flow, required, reviews, null, [(decision, decision.ComputedHash)], producers);
        return model.Current("review")
            .Where(r => r.Subject is not null && r.Subject.Id == decision.Id && r.Subject.Hash == decision.ComputedHash && ReviewerQualifies(model, flow, r.By, producers, decider, required) && admits(r)
                && (before is null || GoalRules.Before(r, before)))
            .OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).LastOrDefault();
    }

    /// <summary>A return of the run to an earlier step by a failure route: the step, its instance (null for every one), when, and why.</summary>
    /// <param name="Target">The step returned to; null for a branch that returns to none.</param>
    /// <param name="Instance">Its instance, for a step that runs over the failed step's list.</param>
    /// <param name="Every">True when every instance of the step is returned to.</param>
    /// <param name="At">When: the failure, or when the branch's steps were done.</param>
    /// <param name="From">The failed step instance, in words.</param>
    /// <param name="Failure">The failure that takes the route.</param>
    /// <param name="Entry">True for the entry of a branch by a failure route, which reopens the branch's steps from the failure.</param>
    /// <param name="Decided">From 0.9.4 (PROC-19), for a decision's path back, why in words; null for a failure route.</param>
    /// <param name="Decision">From 0.9.4 (PROC-19), the decision that took the path back; null for a failure route.</param>
    private sealed record Return(string? Target, string? Instance, bool Every, DateTimeOffset At, string From, Failure Failure, bool Entry = false, string? Decided = null, StepDecision? Decision = null);

    private sealed class Deriving
    {
        private readonly EstateModel model;
        private readonly RecordEnvelope goal;
        private readonly FlowDefinition flow;
        private readonly FlowRuns.Configuration configuration;
        private readonly DateTimeOffset at;
        private IReadOnlyList<RecordEnvelope>? shape;
        private readonly Dictionary<string, FlowRuns.Configuration> configured = new(StringComparer.Ordinal);
        private readonly Dictionary<string, FlowTiming> timings = new(StringComparer.Ordinal);
        private readonly Dictionary<FlowRuns.StepRef, StepInstance> derived = [];
        private readonly Dictionary<FlowRuns.StepRef, List<RecordEnvelope>> held;
        private readonly Dictionary<FlowRuns.StepRef, List<RecordEnvelope>> history;
        private readonly Dictionary<FlowRuns.StepRef, RecordEnvelope> holders;
        private readonly Dictionary<FlowRuns.StepRef, List<RecordEnvelope>> reviewing;
        private readonly Dictionary<FlowRuns.StepRef, Failure> failures = [];
        private readonly List<Return> returns;
        private readonly HashSet<string> entered = new(StringComparer.Ordinal);
        private readonly AgentRuns.Ledger ledger;
        private readonly List<AgentRuns.Run> runs;
        private IReadOnlyList<LivingDocuments.State>? documents;
        private IReadOnlyDictionary<string, RecordEnvelope>? required;
        private HashSet<string>? answerablePlacedWorkAsks;
        private readonly Dictionary<string, List<FlowDecisions.Recorded>> decisions = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<(FlowDecisions.Recorded Decision, string Why)>> ignored = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Binding, string? Result, string Record), EvidenceMatch> evidence;
        private readonly EvidenceConfirmation confirmationReads;

        public Deriving(EstateModel model, RecordEnvelope goal, FlowDefinition flow, FlowRuns.Configuration configuration, RecordEnvelope? work, DateTimeOffset at, IReadOnlyList<Return> branchReturns,
            IReadOnlySet<string>? discounted, Dictionary<(string Binding, string? Result, string Record), EvidenceMatch> evidence,
            EvidenceConfirmation confirmationReads)
        {
            this.model = model;
            this.goal = goal;
            this.flow = flow;
            this.configuration = configuration;
            this.at = at;
            this.evidence = evidence;
            this.confirmationReads = confirmationReads;
            judging = discounted is null;
            List<(FlowRuns.StepRef Ref, RecordEnvelope Assignment)> stepped = work is null ? []
                : Routing.Assignments(model, work).Where(a => FlowRuns.StepOf(a) is not null).Select(a => (FlowRuns.StepOf(a)!, a)).ToList();
            // From 0.9.4 (ID-11): who holds each step now is the holder rule's; held keeps every current assignment, for its history.
            held = stepped.Where(s => !s.Ref.Review).GroupBy(s => s.Ref).ToDictionary(g => g.Key, g => g.Select(s => s.Assignment).ToList());
            // From 0.9.7 (FIX-207) history keeps every revision of each step's current assignments, so that one superseded to repin its
            // inputs keeps its attempts and results readable and its authors among the step's authors. Everything else reads held: the
            // step's decisions, its review step's reviewers and judges, its failures, provenance and the versions of its items.
            history = held.ToDictionary(h => h.Key, h => Routing.Revisions(model, h.Value).ToList());
            holders = work is null ? [] : Routing.Holding(model, work).Where(a => FlowRuns.StepOf(a) is { Review: false }).GroupBy(a => FlowRuns.StepOf(a)!)
                .ToDictionary(g => g.Key, g => g.Last());
            reviewing = stepped.Where(s => s.Ref.Review).GroupBy(s => s.Ref.Work).ToDictionary(g => g.Key, g => g.Select(s => s.Assignment).ToList());
            ledger = AgentRuns.Of(model, goal);
            runs = AgentRuns.All(model).Where(r => r.Assignment is not null).ToList();

            // The failures each work step instance's latest work stands on, read before any step is derived: a failure route reopens an
            // earlier step, and enters a branch whose steps are otherwise off.
            foreach (FlowStep step in flow.Steps.Where(s => s.Kind == "work" && !configuration.Off.ContainsKey(s.Key)))
            {
                foreach (string? item in step.Each is null ? [null] : FlowRuns.Items(model, goal, step.Each).Select(i => (string?)i))
                {
                    if (FailureOf(step, item) is Failure failure)
                    {
                        failures[new FlowRuns.StepRef(step.Key, item)] = failure;
                        if (failure.Route.Branch is string branch)
                        {
                            entered.Add(branch);
                        }
                    }
                }
            }

            // A route to an earlier step returns there at once; a branch's entry reopens its steps from the failure, so that a branch entered
            // again after an earlier failure runs again rather than counting what it did before.
            returns = failures.Where(f => f.Value.Route.Step is not null).Select(f => ReturnTo(f.Value.Route.Step!, f.Key, f.Value.Record.AtTime, f.Value))
                .Concat(failures.Where(f => f.Value.Route.Branch is not null).SelectMany(f => flow.Branches.First(b => b.Name == f.Value.Route.Branch).Steps
                    .Select(member => ReturnTo(member, f.Key, f.Value.Record.AtTime, f.Value) with { Entry = true })))
                .Concat(branchReturns).ToList();

            // From 0.9.4 (PROC-19) each decision step's decisions on record that stand, read before any step is derived: a principal's when
            // its role may decide, and a rule's or a deadline's default that the records alone do not refuse. Which counts in its round,
            // the first of the kind the round takes that holds there, is judged when the step is derived. A return for each that took a
            // path back and took effect, within its limit or once the sponsor answered, is read from the records too, so a return made stays
            // made whatever the deciding step's state reads later; but none for a decision that a derivation without those returns judged to
            // count for nothing in its round, nor any at all in that judging derivation. A return its step was done again after reopens
            // nothing.
            foreach (FlowStep step in flow.Steps.Where(s => s.Kind == "decision" && s.Transition is not null && !configuration.Off.ContainsKey(s.Key)))
            {
                FlowTransition transition = step.Transition!;
                string decider = configuration.Decider(step);
                List<FlowDecisions.Recorded> principals = decider == "rule" ? [] : FlowDecisions.PrincipalDecisions(model, flow, step, held.GetValueOrDefault(new FlowRuns.StepRef(step.Key, null)) ?? []);
                List<FlowDecisions.Recorded> rules = FlowDecisions.RuleDecisions(model, goal, step.Key).Where(r => FlowDecisions.Refusals(model, goal, flow, step, decider, r).Count == 0).ToList();
                // One the write boundary would have refused, written around the runtime, counts for nothing, and the step says why.
                List<(FlowDecisions.Recorded Decision, string Why)> refused = rules.Select(r => (Decision: r, Why: FlowDecisions.WrittenRefusal(model, flow, step, r))).Where(r => r.Why is not null).Select(r => (r.Decision, r.Why!)).ToList();
                ignored[step.Key] = refused;
                rules.RemoveAll(r => refused.Any(i => i.Decision.Record.Id == r.Record.Id));
                List<FlowDecisions.Recorded> standing = FlowDecisions.Standing(model, goal, flow, step, principals, rules);
                decisions[step.Key] = standing;
                List<FlowDecisions.Recorded> effective = standing.Where(d => !(discounted?.Contains(d.Record.Id) ?? false) && FlowDecisions.TookEffect(model, goal, flow, step, d)).ToList();
                foreach (FlowDecisions.Recorded decision in effective)
                {
                    if (decision.Paths.Select(transition.Path).OfType<FlowPath>().FirstOrDefault(p => p.Step is string target && target != step.Key && flow.IndexOf(target) < flow.IndexOf(step.Key)) is not FlowPath back)
                    {
                        continue;
                    }

                    Returning = true;
                    int prior = standing.Count(d => d.At < decision.At && d.Paths.Contains(back.Name, StringComparer.Ordinal) && FlowDecisions.TookEffect(model, goal, flow, step, d));
                    if (discounted is null || (back.Limit is int limit && prior >= limit && !Answered(decision.Record)))
                    {
                        continue;
                    }

                    string who = decision.Ruled ? "its rule" : Routing.NameOf(model, decision.By);
                    string why = $"the decision at {step.Key}, by {who} in {decision.Record.Type} {decision.Record.Id}, took path {back.Name} back to {back.Step} at {Time(decision.At)}";
                    var shown = new StepDecision("returning", decider, decision.Paths, decision.Ruled ? decision.Rule switch { "deadline" => "deadline", "default" => "default", _ => "rule" } : GoalRules.IsPerson(model, decision.By) ? "person" : "agent",
                        decision.Ruled ? null : decision.By, decision.Record, decision.Reasons, decision.Evidence, decision.At) { Taken = prior, Rule = decision.Rule };
                    returns.Add(new Return(back.Step, null, false, decision.At, step.Key,
                        new Failure(decision.Record, $"its decision took path {back.Name} back to {back.Step}", new FlowFailure("step", null, back.Step)), Decided: why, Decision: shown));
                }
            }
        }

        /// <summary>True for the derivation that judges each deciding step's round without the returns of decisions' paths back.</summary>
        private readonly bool judging;

        /// <summary>True when a decision on record took a path back and took effect, so that the position is derived again with its return.</summary>
        public bool Returning { get; private set; }

        /// <summary>
        /// The decisions this derivation judged to count for nothing in their round (from 0.9.4, PROC-19): a rule's or a deadline's default
        /// that does not hold there, a principal's in a round its rule takes, from an assignment that does not hold the round, recorded after
        /// a deadline under its default rule, or after one under its attention rule before the sponsor answered, and every decision after the
        /// round's first that counts. No return is made for any of them.
        /// </summary>
        public HashSet<string> Discounted { get; } = new(StringComparer.Ordinal);

        public List<StepInstance> Instances { get; } = [];

        /// <summary>Derives every step instance in the flow's order.</summary>
        public void All()
        {
            foreach (FlowStep step in flow.Steps)
            {
                IReadOnlyList<string> items = step.Each is null ? [] : FlowRuns.Items(model, goal, step.Each);
                if (step.Each is null)
                {
                    Add(Derive(step, null));
                }
                else if (items.Count == 0)
                {
                    Add(Off(step, null, $"the run's {step.Each} names no items"));
                }
                else
                {
                    foreach (string item in items)
                    {
                        Add(Derive(step, item));
                    }
                }
            }
        }

        private void Add(StepInstance instance)
        {
            Instances.Add(instance);
            derived[instance.Ref] = instance;
        }

        public Dictionary<FlowRuns.StepRef, RecordEnvelope[]> TransitionInputs(IReadOnlyList<StepInstance> steps)
        {
            var paths = steps.Where(step => step.Decision is { State: "taken", Record: not null })
                .SelectMany(step => step.Decision!.Paths.Select(name => (Path: step.Step.Transition!.Path(name), Record: step.Decision.Record!)))
                .Where(source => source.Path is { Ends: false }).ToArray();
            var inputs = new Dictionary<FlowRuns.StepRef, RecordEnvelope[]>();
            foreach (StepInstance step in steps)
            {
                string? branch = flow.BranchOf(step.Step.Key)?.Name;
                RecordEnvelope[] records = paths.Where(source => source.Path!.Step == step.Step.Key
                        || branch is not null && source.Path!.Branch == branch).Select(source => source.Record)
                    .Concat(returns.Where(back => back.Decision is { Record: not null } && back.Target == step.Step.Key
                        && (back.Every || back.Instance == step.Instance)).Select(back => back.Decision!.Record!))
                    .DistinctBy(record => record.Id, StringComparer.Ordinal).ToArray();
                if (records.Length > 0) inputs.Add(step.Ref, records);
            }
            return inputs;
        }

        /// <summary>
        /// The returns of failure routes through branches whose steps are now all done: each to the branch's returnTo step, or to none,
        /// from when the last of them was done; those this derivation already knows are not returned again.
        /// </summary>
        public List<Return> BranchReturns()
        {
            var found = new List<Return>();
            foreach ((FlowRuns.StepRef from, Failure failure) in failures.Where(f => f.Value.Route.Branch is not null))
            {
                FlowBranch? branch = flow.Branches.FirstOrDefault(b => b.Name == failure.Route.Branch);
                if (branch is null || BranchDone(branch, failure) is not DateTimeOffset done || returns.Any(r => !r.Entry && r.From == from.ToString() && r.Failure == failure))
                {
                    continue;
                }

                // A branch that names no step to return to returns to none, and the failed step stops for the sponsor.
                found.Add(branch.ReturnTo is string target ? ReturnTo(target, from, done, failure) : new Return(null, null, false, done, from.ToString(), failure));
            }

            return found;
        }

        /// <summary>
        /// When every step of a branch entered by a failure was done after it, or at once when every one of them is off; null while one
        /// is not.
        /// </summary>
        private DateTimeOffset? BranchDone(FlowBranch branch, Failure failure)
        {
            List<StepInstance> steps = Instances.Where(i => branch.Steps.Contains(i.Step.Key, StringComparer.Ordinal)).ToList();
            if (steps.Count == 0 || steps.Any(s => s.State is not ("done" or "off")))
            {
                return null;
            }

            if (steps.All(s => s.State == "off"))
            {
                return failure.Record.AtTime;
            }

            DateTimeOffset? last = steps.Where(s => s.State == "done").Select(s => s.DoneAt).Max();
            return last is DateTimeOffset time && time >= failure.Record.AtTime ? time : null;
        }

        private Return ReturnTo(string target, FlowRuns.StepRef from, DateTimeOffset when, Failure failure)
        {
            FlowStep? step = flow.Step(target);
            FlowStep? failed = flow.Step(from.Key);
            bool same = step?.Each is not null && step.Each == failed?.Each;
            return new Return(target, same ? from.Instance : null, step?.Each is not null && !same, when, from.ToString(), failure);
        }

        /// <summary>The required attention the whole run raises: the goal's limit of consecutive failed steps reached, or an evaluation of impossible.</summary>
        public List<Attention> RunAttention()
        {
            var raised = new List<Attention>();
            if (TJson.Object(goal.Body, "limits") is { ValueKind: JsonValueKind.Object } limits && limits.TryGetProperty("consecutiveFailures", out JsonElement limit)
                && limit.TryGetInt32(out int allowed) && allowed > 0)
            {
                // Each step that failed, and each step done, in time order: the failures since the last step done are consecutive.
                var events = new List<(DateTimeOffset At, RecordEnvelope? Failure)>();
                foreach (StepInstance instance in Instances.Where(i => i.Step.Kind == "work"))
                {
                    events.AddRange(FailuresOf(instance.Step, instance.Instance).Select(f => (f.AtTime, (RecordEnvelope?)f)));
                }

                events.AddRange(Instances.Where(i => i.State == "done" && i.DoneAt is not null).Select(i => (i.DoneAt!.Value, (RecordEnvelope?)null)));
                List<RecordEnvelope> trailing = events.OrderBy(e => e.At).ThenBy(e => e.Failure is null ? 0 : 1).Reverse().TakeWhile(e => e.Failure is not null).Select(e => e.Failure!).ToList();
                if (trailing.Count >= allowed)
                {
                    raised.Add(new Attention("consecutive-failures", trailing[0], $"the run has had {trailing.Count.ToString(CultureInfo.InvariantCulture)} failed steps in a row, the limit of {allowed.ToString(CultureInfo.InvariantCulture)} consecutive failures its goal sets: nothing more of it is dispatched until the sponsor answers"));
                }
            }

            if (GoalRules.CurrentEvaluation(model, goal) is RecordEnvelope evaluation && GoalRules.Verdicts(evaluation).Contains("impossible", StringComparer.Ordinal))
            {
                raised.Add(new Attention("impossible", evaluation, $"evaluation {evaluation.Id} judges a completion condition impossible: nothing more of the run is dispatched until the sponsor answers, ending the goal or revising it"));
            }

            return raised;
        }

        public static StepInstance Off(FlowStep step, string? item, string reason) => new(step, item, "off", [reason], null, null, null, null, [], [], [], [], null);

        private StepInstance Derive(FlowStep step, string? item)
        {
            if (configuration.Off.TryGetValue(step.Key, out string? off))
            {
                return Off(step, item, off) with { SkippedAt = TurnedOff(step, item) };
            }

            // From 0.9.4 (PROC-19) a step a decision did not take, or one after a decision that ended the run, is off.
            if (DecidedOff(step) is string decided)
            {
                return Off(step, item, decided) with { DecidedOff = decided };
            }

            // A decision that ended the run turns off a later step that is not done; an earlier one is turned off once all are derived.
            StepInstance running = Running(step, item);
            return running.State is not ("done" or "off") && Ending(flow.IndexOf(step.Key)) is string ended && Kept(step) is null
                ? Off(step, item, ended) with { DecidedOff = ended }
                : running;
        }

        /// <summary>Why the run ends before a place in the flow's order: an earlier step's decision in effect took a path that ends it; null otherwise.</summary>
        private string? Ending(int index)
        {
            foreach (FlowStep deciding in flow.Steps.Take(index).Where(s => s.Transition is not null))
            {
                if (InstanceOf(deciding.Key, null) is { Decision: { State: "taken" } decision } decided
                    && decision.Paths.Select(deciding.Transition!.Path).FirstOrDefault(p => p?.Ends == true) is FlowPath ending)
                {
                    return $"its run ends at {decided.Name}, whose decision took path {ending.Name}, to {ending.Leads}";
                }
            }

            return null;
        }

        /// <summary>
        /// Why a decision leaves a step out of the run (from 0.9.4, PROC-19): an earlier step's decision in effect took other paths than the
        /// one that leads here, or than the one that enters this step's branch, whatever the branch's predicates say; or every step this
        /// one waits on is off by a decision, a join among them. A step an estate policy requires and a required reserved step are never
        /// left out. A path that ends the run turns off every step not done once the run is derived (<see cref="Ended"/>). Null when no
        /// decision leaves it out.
        /// </summary>
        private string? DecidedOff(FlowStep step)
        {
            if (Kept(step) is not null)
            {
                return null;
            }

            int index = flow.IndexOf(step.Key);
            FlowBranch? branch = flow.BranchOf(step.Key);
            foreach (FlowStep deciding in flow.Steps.Take(index).Where(s => s.Transition is not null))
            {
                if (InstanceOf(deciding.Key, null) is not { Decision: { State: "taken" } decision } decided)
                {
                    continue;
                }

                FlowTransition transition = deciding.Transition!;
                List<FlowPath> taken = decision.Paths.Select(transition.Path).OfType<FlowPath>().ToList();
                if (taken.Any(p => p.Ends))
                {
                    continue;
                }

                List<FlowPath> here = transition.Paths.Where(p => p.Step == step.Key || (branch is not null && p.Branch == branch.Name)).ToList();
                if (here.Count > 0 && !taken.Any(p => p.Step == step.Key || (branch is not null && p.Branch == branch.Name)))
                {
                    return $"the decision at {decided.Name} took path{(taken.Count == 1 ? string.Empty : "s")} {string.Join(", ", taken.Select(p => p.Name))}, not {string.Join(" or ", here.Select(p => p.Name))}, which leads here";
                }
            }

            List<StepInstance> waited = step.After.SelectMany(key => derived.Values.Where(d => d.Step.Key == key))
                .Concat(step.Inputs.Where(i => i.Step is not null).SelectMany(i => derived.Values.Where(d => d.Step.Key == i.Step))).ToList();
            return waited.Count > 0 && waited.All(w => w.DecidedOff is not null)
                ? Ending(index) ?? $"every step it waits on is off by a decision: {string.Join("; ", waited.Select(w => $"{w.Name}, {w.DecidedOff}").Distinct(StringComparer.Ordinal))}"
                : null;
        }

        /// <summary>Why no decision turns a step off (from 0.9.4, PROC-19): an estate policy requires it, or it is a required reserved step; null otherwise.</summary>
        private string? Kept(FlowStep step) =>
            PolicyRequires(step) ? "an estate policy requires it" : step.Required && step.Reserved is not null ? $"it is a required reserved step ({step.Reserved})" : null;

        /// <summary>True when an earlier step's decision in effect took a path that enters a branch (from 0.9.4, PROC-19).</summary>
        private bool DecisionEnters(string branch) =>
            flow.Steps.Where(s => s.Transition is not null && s.Transition.Paths.Any(p => p.Branch == branch))
                .Any(s => InstanceOf(s.Key, null) is { Decision: { State: "taken" } decision } && decision.Paths.Any(n => s.Transition!.Path(n)?.Branch == branch));

        /// <summary>
        /// The derived steps, with a decision in effect that ended the run, or handed it to another flow, applied (from 0.9.4, PROC-19): every
        /// step not done, whatever its place in the flow's order, is off, but a step an estate policy requires or a required reserved step,
        /// which no decision turns off; the run then reads complete once those are done.
        /// </summary>
        public List<StepInstance> Ended()
        {
            StepInstance? ending = Instances.FirstOrDefault(i => i.Decision is { State: "taken" } d && d.Paths.Any(p => i.Step.Transition?.Path(p)?.Ends == true));
            if (ending is null)
            {
                return Instances;
            }

            FlowPath path = ending.Decision!.Paths.Select(p => ending.Step.Transition!.Path(p)).First(p => p?.Ends == true)!;
            string why = $"its run ends at {ending.Name}, whose decision took path {path.Name}, to {path.Leads}";
            return Instances.Select(i => i.State is "done" or "off" || i.Ref == ending.Ref || Kept(i.Step) is not null ? i : Off(i.Step, i.Instance, why) with { DecidedOff = why }).ToList();
        }

        /// <summary>A step instance the run's configuration leaves in it, derived from the records.</summary>
        private StepInstance Running(FlowStep step, string? item)
        {
            IReadOnlyDictionary<string, string> bindings = FlowRuns.Bindings(model, goal, flow, step, item, input => Carrier(input, item));
            // From 0.9.4 (PROC-19) a decision step with a transition is done when its decision takes effect, derived below.
            bool decides = step.Kind == "decision" && step.Transition is not null;
            DateTimeOffset? asked = step.Reserved is null ? null : AskedSince(step, item);
            string? asking = asked is not null && FlowStops.ClosesByRequest(step) ? CommandOf(step, bindings, EarlyInputs(step, item)).Command : null;
            if (asked is DateTimeOffset askedAt && asking is string now
                && FlowStops.ClosedRequest(model, goal, new FlowRuns.StepRef(step.Key, item), now, askedAt, at, done: true, closesOnly: true) is RecordEnvelope closed)
            {
                // {request}: the request the operator closed as done for this ask, with the step's current command, after it was asked.
                bindings = new Dictionary<string, string>(bindings, StringComparer.Ordinal) { ["request"] = model.Chain(closed)[0] };
            }

            if (flow.BranchOf(step.Key) is FlowBranch branch && !entered.Contains(branch.Name) && !DecisionEnters(branch.Name) && Failing(branch.When, bindings) is { Count: > 0 } entering)
            {
                return Off(step, item, $"its branch {branch.Name} is not entered: {entering[0]}");
            }

            // From 0.9.4 (FIX-144) an optional step left without an input by a step that was skipped was skipped when the last such was.
            if (!step.Required && step.Inputs.Select(i => (Input: i, Producer: Producer(i, item))).FirstOrDefault(p => p.Producer is { State: "off" }) is { Producer: not null } fed)
            {
                return Off(step, item, $"its input {fed.Input.Name} comes from {fed.Producer.Name}, which is off")
                    with { SkippedAt = step.Inputs.Select(i => Producer(i, item)).Where(p => p is { State: "off" }).Max(p => p!.SkippedAt) };
            }

            var reference = new FlowRuns.StepRef(step.Key, item);
            List<RecordEnvelope> assignments = held.GetValueOrDefault(reference) ?? [];
            List<RecordEnvelope> reviews = reviewing.GetValueOrDefault(reference) ?? [];
            RecordEnvelope? holder = holders.GetValueOrDefault(reference);
            RecordEnvelope? result = holder is null ? null : LatestResult(holder);
            // From 0.9.4 (PROC-18) the step's timing contract: when it is due, computed from the records and the clock, and whether it
            // missed its deadline. A step late under its rule says so after its other reasons.
            FlowTiming timing = TimingOf(step);
            List<StepInstance> waits = Dependencies(step, item).ToList();
            StepDue? due = DueOf(step, item, timing, waits, bindings, holder);
            DateTimeOffset? actDueAt = step.Reserved is not null && timing.Start != "due" ? due?.At : null;
            RecordEnvelope ActOf(RecordEnvelope record) => PublicationObservation(step, record, actDueAt) ?? record;

            // A reserved act's done predicates count only the records of a principal who holds it, the operator (design/flow.md § 8).
            Func<RecordEnvelope, bool>? admit = Admit(step);
            List<Check> done = DoneChecks(step, result, bindings, admit, actDueAt, includeWaitingWork: true);
            string? outcome = result is null ? null : EstateModel.BodyString(result, "outcome");
            Closing completion = Completion(step, item, assignments, reviews, result, done);
            (bool complete, List<Output> outputs, List<ItemState> items, RecordEnvelope? review, RecordEnvelope? findings, string? pending) =
                (completion.Complete, completion.Outputs, completion.Items, completion.Review, completion.Findings, completion.Pending);

            // From 0.9.4 (FIX-142): a step done at no time the records give, every done predicate a count of at most none, counts only once
            // every step it waits on is done. Before then its predicates hold only because nothing is there yet to count, as the documents
            // a publication makes due are not due before it, so the documentation pass after publication never reads done before it.
            bool vacuous = complete && FlowContract.Untimed(step.Kind, step.Outputs.Count, step.Done) && waits.Any(w => w.State is not ("done" or "off"));
            complete &= !vacuous;
            bool doneMet = done.All(d => d.Verdict.Value == "met");
            // From 0.9.4 (FIX-146) the reviews and verifications that satisfy its items count too: it is done only once the last of them is.
            DateTimeOffset? doneAt = complete ? new[] { step.Reserved is null ? result : null, review }.Concat(outputs.Select(o => o.Carrier)).Concat(done.SelectMany(d => Matches(d, admit)).Select(ActOf))
                .Concat(items.Where(i => i.Satisfied).SelectMany(i => i.Evidence.Prepend(i.Review)))
                .OfType<RecordEnvelope>().Select(r => (DateTimeOffset?)r.AtTime).Max() : null;
            List<Input> inputs = Inputs(step, item, holder, complete && holder is null ? doneAt : null);
            List<AttemptState> attempts = AttemptsOf(history.GetValueOrDefault(reference) ?? []);
            List<AgentRuns.Run> carried = RunsOf(assignments);
            int used = carried.Count(r => r.Charged);

            List<string> bindingReasons = outcome == "completed"
                ? done.Where(d => d.Verdict.Value != "met").Select(d => d.BindingReason).OfType<string>().ToList()
                : [];
            StepInstance Shaped(StepInstance instance) => instance with
            {
                Attempts = attempts, AttemptsUsed = used, AttemptsAllowed = ledger.AttemptsPerStep, AskedSince = asked,
                WaitingWork = instance.State is "done" or "off" ? [] : PlacedWorkRows(done.SelectMany(check => check.WaitingWork)),
                Due = instance.State is "done" or "off" ? null : due,
                ReminderDue = due?.ReminderEnd is not null ? due : null, ReservedActDueAt = actDueAt,
                Reasons = instance.State is "done" or "off" ? instance.Reasons : OpenReasons(instance.Reasons),
            };

            IReadOnlyList<string> OpenReasons(IReadOnlyList<string> reasons)
            {
                if (bindingReasons.Count > 0)
                {
                    reasons = [.. reasons, .. bindingReasons];
                }

                return !decides && due is { Missed: not null, Deadline: DateTimeOffset missedAt }
                    && (due.Missed is "late" or "skip" || due.Answered || step.Reserved is not null)
                    ? [.. reasons, Late(due, missedAt)] : reasons;
            }

            // A review step's own review names the exact result it judged, so a review of the current result is never stale.
            // A decision step's round moves with what it waits on, so its decision, not its inputs, says when it decides again.
            bool stale = !decides && inputs.Any(i => i.Change is not null) && (complete || holder is not null) && !(step.Kind == "review" && complete);
            Return? reopened = complete && !stale && !decides ? Reopened(step, item, doneAt) : null;
            string? lapsed = null;
            if (complete && !stale && reopened is null && !decides)
            {
                // From 0.9.4 (FIX-146) an optional item a goal revision of the run's current shape turned off settles its step as a step
                // turned off settles the steps after it: the step counts as done no earlier than that revision, unless the item was
                // satisfied before it, so no step after it reads asked from an earlier result that lacked the item.
                RecordEnvelope? judged = step.Reserved is not null ? (result is not null && IsReservedAct(model, result) ? result : null) : result;
                IReadOnlySet<string> authors = AuthorsOf(reference);
                RecordEnvelope? stepReview = step.Kind == "review" ? review : null;
                List<string> reasons = [Completed(step, result, review, done)];
                if (ItemsTurnedOff(step, output => Judge(step, output, judged, done, assignments, reviews, authors, stepReview, on: true)) is { } settled && doneAt is DateTimeOffset finished && settled.At > finished)
                {
                    doneAt = settled.At;
                    reasons.Add(settled.Why);
                }

                // From 0.9.4 (PROC-18) a reserved act at a time is checked when it is armed and again when it runs: the operator's act
                // recorded before its due time, such as arming a platform's scheduler, counts only once that time has come, and only while
                // its author still holds the act then; an act recorded at or after its time was checked when it was made. A due time as
                // before 0.9.4 keeps its meaning: it holds the step until then, and arms nothing.
                if (actDueAt is not DateTimeOffset dueAt)
                {
                    return Shaped(new StepInstance(step, item, "done", reasons, Who(holder), holder, result, review, outputs, items, inputs, done, doneAt));
                }

                List<RecordEnvelope> acts = done.SelectMany(d => Matches(d, admit))
                    .Select(ActOf).DistinctBy(r => r.Id).ToList();
                if (dueAt > at)
                {
                    return Shaped(new StepInstance(step, item, "blocked", [$"armed: the operator's act, recorded at {Time(doneAt ?? at)}, counts from {Time(dueAt)}, when the step is due ({due!.Reason}), while its author still holds the act then"],
                        Who(holder), holder, result, review, outputs, items, inputs, done, null));
                }

                lapsed = acts.FirstOrDefault(r => ReservedActLapsed(model, r, at, dueAt)) is RecordEnvelope gone
                    ? $"the operator's act {gone.Type} {gone.Id} no longer counts: {Routing.NameOf(model, gone.By)} does not hold the act at {Time(dueAt)}, when the step runs"
                    : null;
                if (lapsed is null)
                {
                    reasons.Add($"its act counts from {Time(dueAt)}, when it was due ({due!.Reason})");
                    return Shaped(new StepInstance(step, item, "done", reasons, Who(holder), holder, result, review, outputs, items, inputs, done, doneAt is DateTimeOffset acted && acted > dueAt ? acted : dueAt));
                }
            }

            // From 0.9.4 (FIX-142): an optional reserved step whose request for this ask the operator dismissed settles as skipped, with no
            // revision of the goal; a required step, or one an estate policy requires, never does, and stays asked as its stop says.
            // From 0.9.4 (FIX-144) the steps after it are asked from the dismissal, never before it.
            if (asked is DateTimeOffset askedFrom && asking is not null && !step.Required && !PolicyRequires(step)
                && FlowStops.Dismissal(model, goal, reference, asking, askedFrom, at) is RecordEnvelope dismissal)
            {
                return Off(step, item, Skipped(dismissal)) with { SkippedAt = dismissal.AtTime };
            }

            // Retries by outcome (design/flow.md § 7): an uncertain effect is reconciled by reading before any retry, so it stops the step
            // before anything would rerun it, stale, reopened or waiting.
            if (Uncertain(step, result, carried, done) is Attention uncertain)
            {
                StepInstance stopped = Shaped(new StepInstance(step, item, "stopped", [$"required attention: {uncertain.Summary}"], Who(holder), holder, result, review, outputs, items, inputs, done, null)) with { Stop = "attention" };
                return step.IsRouted ? stopped with { Attention = uncertain } : stopped;
            }

            // Blocked: what it waits on is not done, or a precondition, a trap, a due time or its role brief does not hold; every reason is
            // listed. A stale step shows stale, and reruns once nothing it waits on holds it.
            var blocked = new List<string>();
            foreach (StepInstance wait in waits.Where(w => w.State != "done"))
            {
                blocked.Add(wait.State == "off" ? $"it takes an input from {wait.Name}, which is off" : $"it waits on {wait.Name}, which is {wait.State}");
            }

            if (vacuous)
            {
                blocked.Add("its done predicates hold only because nothing is there yet to count, so they count once every step it waits on is done");
            }

            blocked.AddRange(Failing(step.Requires, bindings).Select(f => "a precondition fails: " + f));
            foreach (FlowTrap trap in step.Traps)
            {
                if (Failing(trap.Holds, bindings) is { Count: > 0 } sprung)
                {
                    blocked.Add($"trap {trap.Name}: {trap.Summary} ({sprung[0]}){Sprung(trap, bindings)}");
                }
            }

            // From 0.9.4 (PROC-18) a step starts no earlier than it is due, and only within its window; a reserved act due later that
            // nothing else holds is armed instead, its request put to the operator ahead of its time.
            string? notYet = null;
            if (due is not null)
            {
                if (due.At is not DateTimeOffset dueAt)
                {
                    if (waits.All(w => w.State is "done" or "off"))
                    {
                        blocked.Add(due.Reason);
                    }
                }
                else if (dueAt > at)
                {
                    notYet = due.Blocking ?? $"it is due at {Time(dueAt)}: {due.Reason}";
                    blocked.Add(notYet);
                }
                else if (timing.Windowed && holder is null && FlowTiming.TryZoneOf(due.Zone) is TimeZoneInfo zone && !timing.InWindow(at, zone))
                {
                    DateTimeOffset? opens = timing.NextOpen(at, zone);
                    blocked.Add($"it starts only within its window ({timing.Describe()}, in {due.Zone}){(opens is DateTimeOffset next ? $": it opens next at {Time(next)}" : ", which does not open again")}");
                }
            }

            // A step that missed its deadline before it was taken takes its rule: an optional one its rule skips is skipped from the
            // deadline; under attention, the default, the sponsor is asked and it runs once, late, when answered; under late it runs late.
            // A reserved act's request, already put to the operator, says it is late.
            if (due is { Missed: string missed, Deadline: DateTimeOffset deadline } && step.Reserved is null && !decides)
            {
                if (missed == "skip" && !step.Required && !PolicyRequires(step))
                {
                    return Off(step, item, $"skipped: it missed its deadline at {Time(deadline)} ({due.Reason}), and its timing skips an optional step that misses it") with { SkippedAt = deadline, ReminderDue = due.ReminderEnd is not null ? due : null };
                }

                if (missed == "attention" && !due.Answered)
                {
                    string summary = $"step {reference} missed its deadline at {Time(deadline)} without being taken ({due.Reason}): it runs once, late, when the sponsor answers, and only what depends on it waits";
                    return Shaped(new StepInstance(step, item, "stopped", ["required attention: " + summary, .. blocked], Who(holder), holder, result, review, outputs, items, inputs, done, null))
                        with { Stop = "attention", Attention = new Attention("missed", due.From ?? goal, summary) };
                }
            }

            // A role brief due at refuse holds a step before it is briefed: unassigned, or to rerun from a fresh assignment; a holder already
            // briefed goes on.
            string? briefDue = step.IsRouted ? RoleBriefDue(step) : null;
            if (briefDue is not null && (holder is null || stale))
            {
                blocked.Add(briefDue);
            }

            if (step.Reserved is not null && timing.Start != "due" && notYet is not null && blocked.Count == 1 && blocked[0] == notYet)
            {
                blocked.Clear();
            }

            // A reserved act whose input changed after it was done waits on the operator again, with the command the records give now.
            bool actAgain = stale && step.Reserved is not null && blocked.Count == 0;
            if (stale && !actAgain)
            {
                List<string> changed = inputs.Where(i => i.Change is not null).Select(i => i.Change!).ToList();
                changed.AddRange(blocked);
                changed.Add($"it reruns under its recovery: {step.Recovery}");
                if (blocked.Count == 0 && Spent(inputs.First(i => i.Change is not null).Carrier ?? holder!) is StepInstance exhausted)
                {
                    return exhausted with { Reasons = [.. changed, .. exhausted.Reasons] };
                }

                return Shaped(new StepInstance(step, item, "stale", changed, Who(holder), holder, result, review, outputs, items, inputs, done, null, blocked.Count > 0) { Rerun = blocked.Count == 0 && step.IsRouted });
            }

            // A step whose failure stands says so first, whatever else holds it, such as the earlier step its failure route returns to.
            if (blocked.Count > 0)
            {
                Failure? standing = failures.GetValueOrDefault(reference);
                // From 0.9.4 (PROC-19) a decision whose path back returned the run to a step it waits on says so first.
                Return? back = decides ? returns.LastOrDefault(r => r.Decided is not null && r.From == reference.ToString()) : null;
                if (back is not null)
                {
                    blocked.Insert(0, $"{back.Decided}: {back.Target} runs again first, and then it decides again");
                }

                // From 0.9.4 (PROC-19) a decision step that is ready but held by something else still judges its round, without the
                // returns of decisions' paths back, so that a return its decision made stays made and one that counts for nothing is not.
                if (decides && judging && Ready(waits) is not null)
                {
                    _ = Transitioned(step, step.Transition!, waits, due, reviews, bindings, Shaped(new StepInstance(step, item, "next", [], Who(holder), holder, result, review, outputs, items, inputs, done, null)));
                }

                return Shaped(new StepInstance(step, item, "blocked", standing is null ? blocked : [$"it failed: {standing.Summary}", .. blocked], Who(holder), holder, result, review, outputs, items, inputs, done, null)) with { Failed = standing, Decision = back?.Decision };
            }

            // From 0.9.4 (PROC-19) a ready decision step is decided by its rule or its role, and its decision takes effect.
            if (decides)
            {
                return Transitioned(step, step.Transition!, waits, due, reviews, bindings,
                    Shaped(new StepInstance(step, item, "next", [], Who(holder), holder, result, review, outputs, items, inputs, done, null)));
            }

            StepInstance Make(string state, string reason, string? principal = null) =>
                Shaped(new(step, item, state, pending is null || state is "in-review" ? [reason] : [reason, pending], principal ?? Who(holder), holder, result, review, outputs, items, inputs, done, null));

            // A reserved act is never run: it stops for the operator, and its exact command is computed now, from the records as they
            // stand, only because the step is next (design/flow.md § 8; design/release-procedure.md § 6).
            if (step.Reserved is string act)
            {
                (string? command, IReadOnlyList<string> unbound) = CommandOf(step, bindings, inputs);
                if (command is null)
                {
                    return Shaped(new StepInstance(step, item, "blocked", [$"its command cannot be computed from the records now: {string.Join("; ", unbound)}"], Who(holder), holder, result, review, outputs, items, inputs, done, null));
                }

                var waiting = new List<string> { $"a reserved act, {act}: it waits on a person who holds it, the operator, and no agent carries it without a grant in force within its bounds, none of which this build issues" };
                if (due?.At is DateTimeOffset armedFor && armedFor > at)
                {
                    waiting.Add($"armed: its act is due at {Time(armedFor)} ({due.Reason}); the operator may arm the platform's scheduler for that time, which is the act itself, or carry the act then, and the act counts from then while its author still holds it");
                }

                if (lapsed is not null)
                {
                    waiting.Add(lapsed);
                }

                if (actAgain)
                {
                    waiting.AddRange(inputs.Where(i => i.Change is not null).Select(i => i.Change! + ", so the act is carried again"));
                }

                if (pending is not null)
                {
                    waiting.Add(pending);
                }

                waiting.AddRange(done.Where(d => d.Verdict.Value != "met").Select(d => "it is done once the operator's act is recorded: " + d.Verdict.Reason));
                return Shaped(new StepInstance(step, item, "stopped", waiting, Who(holder), holder, result, review, outputs, items, inputs, done, null)) with { Stop = "reserved", Command = command };
            }

            // Reopened by a later step's failure route: it reruns from a fresh assignment, routed by its role, within its attempts.
            if (reopened is not null)
            {
                string why = reopened.Decided is string decidedBack
                    ? $"reopened: {decidedBack}; it reruns under its recovery: {step.Recovery}"
                    : reopened.Entry
                    ? $"reopened: step {reopened.From} failed ({reopened.Failure.Summary}), and its failure route enters branch {reopened.Failure.Route.Branch} again at {Time(reopened.At)}; it reruns under its recovery: {step.Recovery}"
                    : $"reopened: step {reopened.From} failed ({reopened.Failure.Summary}), and its failure route returns the run here at {Time(reopened.At)}; it reruns under its recovery: {step.Recovery}";
                return Fresh(why, reopened.Failure.Record);
            }

            Failure? failed = failures.GetValueOrDefault(reference);
            if (failed is not null)
            {
                return Failed(failed);
            }

            // A failed run of the holder's, with no result since, retries after a backoff; findings start another attempt; both within the
            // goal's attempts per step, and a spent budget stops the step for the sponsor.
            List<AgentRuns.Run> own = holder is null ? [] : RunsOf([holder]);
            List<AgentRuns.Run> failedRuns = FailedRuns(own, assignments);
            bool agent = holder is not null && step.IsRouted && EstateModel.BodyString(holder, "contributor") is string contributor && !GoalRules.IsPerson(model, contributor);
            bool running = own.Any(r => r.InFlight);
            bool again = result is null || findings is not null || failedRuns.Count > 0;
            if (agent && again && !running && used >= ledger.AttemptsPerStep)
            {
                RecordEnvelope trigger = findings ?? failedRuns.LastOrDefault()?.Latest ?? holder!;
                string spent = $"its retry budget is spent: its work has had {used.ToString(CultureInfo.InvariantCulture)} of the {ledger.AttemptsPerStep.ToString(CultureInfo.InvariantCulture)} runs the goal's attempts per step grant"
                    + (findings is not null ? $", and review {findings.Id} found what to change in result {result!.Id}" : failedRuns.Count > 0 ? $", and run {failedRuns[^1].Id} failed" : string.Empty)
                    + "; the sponsor is asked, and only what depends on it waits";
                return Make("stopped", "required attention: " + spent) with { Attention = new Attention("exhausted", trigger, spent), Stop = "attention" };
            }

            if (agent && failedRuns.Count > 0 && !running)
            {
                AgentRuns.Run last = failedRuns[^1];
                DateTimeOffset settled = last.Latest.AtTime;
                TimeSpan wait = Backoff(failedRuns.Count);
                if (settled + wait > at)
                {
                    return Shaped(new StepInstance(step, item, "blocked", [$"it backs off after run {last.Id} failed ({Observed(last)}), {failedRuns.Count.ToString(CultureInfo.InvariantCulture)} failed run{(failedRuns.Count == 1 ? string.Empty : "s")} in a row: another run after {Time(settled + wait)}, within its attempts ({used.ToString(CultureInfo.InvariantCulture)} of {ledger.AttemptsPerStep.ToString(CultureInfo.InvariantCulture)} used)"],
                        Who(holder), holder, result, review, outputs, items, inputs, done, null));
                }
            }

            // An item that exists and awaits its review, or changed after it, holds any step in review.
            if (step.Kind is not ("work" or "review") && doneMet && items.FirstOrDefault(i => !i.Satisfied && i.State != "off") is { State: "in-review" or "stale" })
            {
                return Make("in-review", pending!) with { Reviews = completion.Reviews };
            }

            if (step.Kind == "work" && result is not null && findings is null)
            {
                return Make("in-review", pending ?? $"its result {result.Id} is {outcome}{(doneMet ? string.Empty : ", and its done predicates do not hold")}: a review with findings sends it back for another attempt") with { Reviews = completion.Reviews };
            }

            if (timing.Start == "watch" && TJson.Object(timing.Element, "watch") is { ValueKind: JsonValueKind.Object } watch)
            {
                DateTimeOffset? started = waits.Select(w => w.DoneAt).Where(t => t is not null).Max() ?? Activated();
                TimeSpan limit = FlowContract.ParseDuration(TJson.Text(watch, "limit")) ?? TimeSpan.Zero;
                string watched = done.FirstOrDefault(d => d.Verdict.Value != "met")?.Verdict.Reason ?? "its done predicates";
                return started is DateTimeOffset since && since + limit < at
                    ? Make("stopped", $"the watch passed its limit at {Time(since + limit)} without its done predicates holding ({watched}): required attention") with { Stop = "attention" }
                    : Make("next", $"watched every {TJson.Text(watch, "every")} until its done predicates hold ({watched}){(started is DateTimeOffset begin ? $", until {Time(begin + limit)}" : string.Empty)}");
            }

            string? holding = holder is null ? null : EstateModel.BodyString(holder, "contributor");
            if (holding is not null && step.IsRouted)
            {
                string retry = failedRuns.Count > 0 ? $" after run {failedRuns[^1].Id} failed ({Observed(failedRuns[^1])}), within its attempts ({used.ToString(CultureInfo.InvariantCulture)} of {ledger.AttemptsPerStep.ToString(CultureInfo.InvariantCulture)} used)" : string.Empty;
                return GoalRules.IsPerson(model, holding)
                    ? Make("stopped", $"a person holds it: assigned to {Routing.NameOf(model, holding)} by assignment {holder!.Id}{(findings is null ? string.Empty : $", whose result {result!.Id} review {findings.Id} sent back")}") with { Stop = "person" }
                    : Make("next", findings is null
                        ? $"{Routing.NameOf(model, holding)} holds it by assignment {holder!.Id} and goes on with it{retry}"
                        : $"review {findings.Id} found what to change in result {result!.Id}: {Routing.NameOf(model, holding)} goes on with another attempt, within its attempts ({used.ToString(CultureInfo.InvariantCulture)} of {ledger.AttemptsPerStep.ToString(CultureInfo.InvariantCulture)} used)");
            }

            return ByKind(null);

            // A step not held, or held afresh: routed by its role, or carried as its kind is.
            StepInstance ByKind(string? first)
            {
                (string? principal, string role) = ByRole(step);
                string reason = step.Kind switch
                {
                    "effect" => $"an outside effect by the {TJson.Text(TJson.Object(step.Element, "effect"), "route")} route, which a person carries in this build; the step counts once its done predicates hold",
                    "exchange" => "an exchange: its export and its intake are carried by a person in this build, and the step counts once its done predicates hold",
                    "flow" => $"another run, of flow {TJson.Text(TJson.Object(step.Element, "flow"), "id")} {TJson.Text(TJson.Object(step.Element, "flow"), "version")}, which its sponsor proposes and activates; the step counts once its done predicates hold",
                    _ => role,
                };
                StepInstance Shown(string state, string text, string? who) =>
                    first is null ? Make(state, text, who) : Shaped(new StepInstance(step, item, state, [first, text], who, holder, result, review, outputs, items, inputs, done, null));
                if (step.Kind is "effect" or "exchange" or "flow")
                {
                    return Shown("stopped", reason, principal) with { Stop = "person" };
                }

                // No one named for the role is a stall the sponsor settles by naming one; a person named holds the step.
                if (principal is null || GoalRules.IsPerson(model, principal))
                {
                    return Shown("stopped", reason, principal) with { Stop = principal is null ? "attention" : "person" };
                }

                return Shown("next", step.Kind is "operation" or "decision"
                    ? $"{role}; it is carried by its action{(step.Action is null ? string.Empty : ": " + step.Action)}, and counts once its done predicates hold"
                    : role, principal);
            }

            // Held afresh: a routed step reruns from a fresh assignment, within the attempts its work has had; any other kind is carried again.
            StepInstance Fresh(string why, RecordEnvelope trigger)
            {
                if (briefDue is not null)
                {
                    return Shaped(new StepInstance(step, item, "blocked", [why, briefDue], Who(holder), holder, result, review, outputs, items, inputs, done, null));
                }

                if (Spent(trigger) is StepInstance spent)
                {
                    return spent with { Reasons = [why, .. spent.Reasons] };
                }

                return ByKind(why) with { Rerun = step.IsRouted };
            }

            // A routed step to run again from a fresh assignment, whose work has had every run the goal's attempts per step grant, by an
            // agent its role reaches: its retry budget is spent, and it stops for the sponsor.
            StepInstance? Spent(RecordEnvelope trigger)
            {
                if (!step.IsRouted || used < ledger.AttemptsPerStep || ByRole(step).Principal is not string next || GoalRules.IsPerson(model, next))
                {
                    return null;
                }

                string spent = $"its retry budget is spent: its work has had {used.ToString(CultureInfo.InvariantCulture)} of the {ledger.AttemptsPerStep.ToString(CultureInfo.InvariantCulture)} runs the goal's attempts per step grant, and it is to run again; the sponsor is asked, and only what depends on it waits";
                return Shaped(new StepInstance(step, item, "stopped", ["required attention: " + spent], next, holder, result, review, outputs, items, inputs, done, null)) with { Attention = new Attention("exhausted", trigger, spent), Stop = "attention" };
            }

            // A failed step takes its failure route (design/flow.md § 7): a stop for the sponsor, an earlier step the run returns to, or a branch.
            StepInstance Failed(Failure failure)
            {
                string first = $"it failed: {failure.Summary}";
                StepInstance Stop(string why) =>
                    Shaped(new StepInstance(step, item, "stopped", [first, "required attention: " + why], Who(holder), holder, result, review, outputs, items, inputs, done, null))
                    with { Attention = new Attention("failed", failure.Record, $"step {reference} failed: {failure.Summary}; {why}"), Failed = failure, Stop = "attention" };
                StepInstance Wait(string why) =>
                    Shaped(new StepInstance(step, item, "blocked", [first, why], Who(holder), holder, result, review, outputs, items, inputs, done, null)) with { Failed = failure };
                StepInstance Again(string why) => Fresh($"{first}; {why}", failure.Record) with { Failed = failure };
                switch (failure.Route.Route)
                {
                    case "step":
                        if (AllOff(failure.Route.Step!, item))
                        {
                            return Stop($"its failure route returns the run to {failure.Route.Step}, which is off in this run, so nothing can move: the sponsor is asked, and only what depends on it waits");
                        }

                        return ReturnedSince(failure.Route.Step!, item, failure.Record.AtTime) is DateTimeOffset back
                            ? Again($"its failure route returned the run to {failure.Route.Step}, done again at {Time(back)}, and it reruns from a fresh assignment under its recovery: {step.Recovery}")
                            : Wait($"its failure route returns the run to {failure.Route.Step}, which reruns first");
                    case "branch":
                        FlowBranch entered = flow.Branches.First(b => b.Name == failure.Route.Branch);
                        Return? returned = returns.LastOrDefault(r => !r.Entry && r.From == reference.ToString() && r.Failure == failure);
                        if (returned is null)
                        {
                            return Wait($"its failure route entered branch {entered.Name}: it waits on the branch's steps ({string.Join(", ", entered.Steps)}), then the run returns to {entered.ReturnTo ?? "no step, and the sponsor is asked"}");
                        }

                        if (returned.Target is null)
                        {
                            return Stop($"its failure route entered branch {entered.Name}, whose steps were done at {Time(returned.At)}, and the branch returns to no step: the sponsor is asked, and only what depends on it waits");
                        }

                        if (returned.Target != step.Key && AllOff(returned.Target, item))
                        {
                            return Stop($"branch {entered.Name}, its failure route, is done and returns the run to {returned.Target}, which is off in this run, so nothing can move: the sponsor is asked, and only what depends on it waits");
                        }

                        return returned.Target == step.Key
                            ? Again($"its failure route entered branch {entered.Name}, whose steps were done at {Time(returned.At)}, and the branch returns the run here: it reruns from a fresh assignment under its recovery: {step.Recovery}")
                            : ReturnedSince(returned.Target, item, returned.At) is DateTimeOffset since
                                ? Again($"branch {entered.Name} returned the run to {returned.Target}, done again at {Time(since)}, and it reruns from a fresh assignment under its recovery: {step.Recovery}")
                                : Wait($"branch {entered.Name}, its failure route, is done and returns the run to {returned.Target}, which reruns first");
                    default:
                        return Stop("its failure route stops here: the sponsor is asked, and only what depends on it waits");
                }
            }
        }

        private List<WaitingWorkOrder> PlacedWorkRows(IEnumerable<GoalPredicates.PlacedWorkBlocker> waiting) =>
            waiting.GroupBy(work => work.Order.Id, StringComparer.Ordinal)
                .OrderBy(group => EstateModel.BodyString(group.First().Order, "key"), StringComparer.Ordinal)
                .ThenBy(group => group.Key, StringComparer.Ordinal)
                .Select(group =>
                {
                    GoalPredicates.PlacedWorkBlocker work = group.First();
                    string key = EstateModel.BodyString(work.Order, "key") ?? work.Order.Id;
                    string? principal = PlacedWorkPrincipal(work);
                    // Acceptance or a specific new state also clears a maximum over the present open state.
                    bool hasSpecificStateChange = group.Any(item => item.Change == GoalPredicates.PlacedWorkChange.Accept || item.TargetState is not null);
                    string action = string.Join(". ", group
                        .Where(item => !hasSpecificStateChange || item.Change != GoalPredicates.PlacedWorkChange.ChangeState || item.TargetState is not null)
                        .Select(item => item.Action).Distinct(StringComparer.Ordinal));
                    return new WaitingWorkOrder(key, EstateModel.BodyString(work.Order, "title") ?? key, work.State,
                        principal, principal is null ? null : Routing.NameOf(model, principal), action);
                }).ToList();

        private string? PlacedWorkPrincipal(GoalPredicates.PlacedWorkBlocker work)
        {
            NextEligible.Relation[] blockers = NextEligible.Relations(model, work.Order).Where(relation => relation.Holds).ToArray();
            if (blockers.Length > 0)
            {
                // Name an actor only when every holding relation points to an answerable ask for the same operator.
                string?[] addressees = blockers.Select(relation => relation.Holder is { Type: "ask" } blockingAsk
                    ? PlacedWorkAnswerer(blockingAsk) : null).Distinct(StringComparer.Ordinal).ToArray();
                return addressees.Length == 1 ? addressees[0] : null;
            }

            IReadOnlyList<RecordEnvelope> holding = Routing.Holding(model, work.Order);
            RecordEnvelope? holder = holding.Count == 0 ? null : holding[^1];
            if (NextEligible.OrdinaryWaitingAsk(model, goal, work.Order, holding, holder, runs) is RecordEnvelope ask)
            {
                return PlacedWorkAnswerer(ask);
            }

            // A placement move names no next actor in the work-order routing rules.
            if (work.Change == GoalPredicates.PlacedWorkChange.MovePlacement)
            {
                return null;
            }

            if (work.EarlierRevision is not null || work.State is "submitted" or "accepted (earlier revision)" ||
                work.State == "retired" && work.Change == GoalPredicates.PlacedWorkChange.Accept)
            {
                string? root = Routing.RootOperator(model);
                return root is not null && GoalRules.IsPerson(model, root) &&
                    Routing.AllowsProposedAct(model, root, "acceptance", work.EarlierRevision ?? work.Order.Reference, at,
                        act => model.HasRoleAt(root, Roles.Operator, act))
                    ? root : null;
            }

            if (holder is not null)
            {
                return Routing.EligibleHolder(model, holder, at);
            }

            string? decider = Routing.Decider(model, goal);
            return decider is not null && GoalRules.IsPerson(model, decider) &&
                Routing.AllowsProposedAct(model, decider, "assignment", work.Order.Reference, at,
                    act => Routing.MayAssignOrdinaryWork(model, decider, work.Order, at, act))
                ? decider : null;
        }

        private string? PlacedWorkAnswerer(RecordEnvelope ask)
        {
            string? addressee = EstateModel.BodyString(ask, "to");
            // An unanswered ask belongs to its addressee. A different operator cannot answer it in their place.
            return addressee is not null && GoalRules.IsPerson(model, addressee) &&
                (answerablePlacedWorkAsks ??= OperatorAnswers.Answerable(model).Select(a => a.Id).ToHashSet(StringComparer.Ordinal)).Contains(ask.Id) &&
                Routing.AllowsProposedAct(model, addressee, "decision", null, at,
                    act => model.HasRoleAt(addressee, Roles.Operator, act))
                ? addressee : null;
        }

        /// <summary>
        /// A ready decision step's state from its transition (from 0.9.4, PROC-19; design/flow.md § 5), read from the decisions on record,
        /// a rule's evaluated again only over the records it names. Its round begins when what it waits on is done, or when it is due, and again once a step its decision
        /// went back to is done again; a hold opens a new round with the same holder. Each round takes one kind of decider: under a rule,
        /// a rule's decision; under the role, a principal's, or the default a deadline takes; under a rule then the role, the rule's where a
        /// rule held when the round began, and the role's otherwise. In each round the first decision of that kind that holds there is
        /// final: a principal's on the step's current assignment for the round, or a rule's recorded by who took the step, reading the
        /// records as they stood when the round began, or a deadline's default recorded once the deadline passed. Until one is recorded, a
        /// rule's decision, or the default a missed deadline takes, shows as pending with its path, and goal step records it; a role's
        /// principal decides otherwise, and a decision recorded after a deadline under its attention rule waits for the sponsor's answer,
        /// whatever path it takes. An agent's decision takes effect only once its review passes, where the transition asks one; a path back
        /// taken past its limit raises attention. Taken, a path forward or into a branch makes the steps it leads to eligible and the step is
        /// done; a path back returns the run to its step. Nothing reserved is performed: a reserved step a path leads to still stops for the
        /// operator.
        /// </summary>
        private StepInstance Transitioned(FlowStep step, FlowTransition transition, List<StepInstance> waits, StepDue? due, List<RecordEnvelope> reviews,
            IReadOnlyDictionary<string, string> bindings, StepInstance basis)
        {
            string decider = configuration.Decider(step);
            RecordEnvelope? holder = basis.Assignment;
            (DateTimeOffset At, RecordEnvelope Record, string What)? ready = Ready(waits);
            DateTimeOffset start = ready?.At ?? Activated() ?? goal.AtTime;
            RecordEnvelope trigger = ready?.Record ?? ActivationRecord() ?? goal;
            if (due?.At is DateTimeOffset dueAt && dueAt > start && dueAt <= at)
            {
                start = dueAt;
            }

            // The round's start moves past a path back's step done again; a hold moves only where the next decision may begin.
            DateTimeOffset round = start;
            DateTimeOffset? deadline = due?.Deadline;
            // A deadline takes the default path only of a decision a principal of its role makes, never of one only a person makes.
            bool defaults = transition.Deadline == "default" && !FlowDecisions.PersonDecides(flow, step);
            RecordEnvelope missedFrom = due?.From ?? trigger;
            var matched = new Dictionary<DateTimeOffset, StepDecision?>();
            List<FlowDecisions.Recorded> standing = decisions.GetValueOrDefault(step.Key) ?? [];
            var notes = new List<string>();
            FlowDecisions.Recorded? current = null;
            RecordEnvelope? passed = null;
            string state = "pending";
            int prior = 0;
            bool held = false;
            foreach (FlowDecisions.Recorded decision in standing)
            {
                // A decision recorded before this round began is of an earlier round, or of none, and makes no return in this one.
                if (decision.At < start)
                {
                    this.Discounted.Add(decision.Record.Id);
                    continue;
                }

                // A round's kind under a rule then the role, that no rule held, is no decision: it lets the role decide the round.
                if (decision.Rule == "none")
                {
                    continue;
                }

                if (decision.Ruled)
                {
                    // A rule's decision, or a deadline's default, counts only where it holds in this round.
                    if (Discounted(decision) is string discounted)
                    {
                        this.Discounted.Add(decision.Record.Id);
                        notes.Add($"{decision.Record.Type} {decision.Record.Id}, {(decision.Rule == "deadline" ? "a deadline's default" : "a rule's decision")} by {Routing.NameOf(model, decision.By)}, counts for nothing: {discounted}");
                        continue;
                    }
                }
                else
                {
                    // Only the step's current assignment for this round decides; a displaced or earlier one counts for nothing.
                    if (holder is null || model.Chain(decision.Assignment!)[0] != model.Chain(holder)[0] || holder.AtTime < round)
                    {
                        this.Discounted.Add(decision.Record.Id);
                        continue;
                    }

                    // Only a round its role takes takes a principal's decision: not one its rule takes, nor, under a rule then the role, one
                    // whose kind is not on record yet.
                    if (!RoleRound() || (Kind() is { } kind && kind.At > decision.At))
                    {
                        this.Discounted.Add(decision.Record.Id);
                        notes.Add($"result {decision.Record.Id} by {Routing.NameOf(model, decision.By)} counts for nothing: {(RuleRound() ? $"a rule held when this round began at {Time(start)}, so the round is its rule's" : RoleRound() ? $"it was recorded before observation {Kind()!.Record.Id} recorded that no rule held when this round began, and no principal decided the round before then" : $"no record says yet whether a rule held when this round began at {Time(start)}, and until goal step, or goal decide with the decision, records that none did, no principal decides it")}");
                        continue;
                    }

                    // Under its default rule a deadline takes the default path, and no decision recorded after it counts.
                    if (Missed() && defaults && decision.At > deadline)
                    {
                        this.Discounted.Add(decision.Record.Id);
                        continue;
                    }

                    if (decision.By is string by && !GoalRules.IsPerson(model, by) && transition.Review is { Independence: not "none" } required)
                    {
                        var producers = new HashSet<string>(StringComparer.Ordinal) { by };
                        RecordEnvelope? latest = DecisionReview(model, goal, flow, required, decision.Record, by, reviews, null);
                        string? outcome = latest is null ? null : EstateModel.BodyString(latest, "outcome");
                        passed = outcome == "pass" ? latest : null;
                        if (outcome is "findings" or "fail")
                        {
                            notes.Add($"review {latest!.Id} found what to change in its decision {decision.Record.Id}, which never takes effect: its decider decides again");
                            continue;
                        }

                        if (passed is null)
                        {
                            // A rule's decision later in a round whose agent's decision awaits review counts only where it holds there.
                            this.Discounted.UnionWith(standing.Where(d => d.Ruled && d.At >= start && Discounted(d) is not null).Select(d => d.Record.Id));
                            string role = required.Role ?? Roles.Reviewer;
                            return basis with
                            {
                                State = "in-review",
                                Reasons = [$"its decision {decision.Record.Id}, path {string.Join(", ", decision.Paths)} by {Routing.NameOf(model, by)}, an agent, awaits {Describe(required)} before it takes effect: a review of result {decision.Record.Id} at its exact hash with outcome pass", .. notes],
                                Reviews = [new PendingReview([], required with { Role = role }, role, decision.Record, producers, Carrying(reviews, decision.Record, []))],
                                Decision = Shown(decision, "in-review", decider, start, 0, null),
                            };
                        }
                    }

                    // A decision recorded after a deadline under its attention rule waits for the sponsor's answer, whatever path it takes.
                    if (Missed() && !defaults && decision.At > deadline && !Answered(missedFrom))
                    {
                        this.Discounted.Add(decision.Record.Id);
                        current = decision;
                        state = "late";
                        break;
                    }
                }

                FlowPath? back = BackOf(step, transition, decision.Paths);
                if (back is not null)
                {
                    // A path back counts the decisions that took it and took effect, one a round, before this one.
                    prior = standing.Count(d => d.At < decision.At && d.Paths.Contains(back.Name, StringComparer.Ordinal) && FlowDecisions.TookEffect(model, goal, flow, step, d));
                    if (back.Limit is int limit && prior >= limit && !Answered(decision.Record))
                    {
                        current = decision;
                        state = "attention";
                        break;
                    }

                    if (back.Step == step.Key)
                    {
                        notes.Add($"held: path {back.Name} {DeciderWords(model, Shown(decision, "held", decider, start, prior, passed))} at {Time(decision.At)}; its decider decides again");
                        start = decision.At.AddTicks(1);
                        held = true;
                        passed = null;
                        continue;
                    }

                    if (InstanceOf(back.Step!, null) is { State: "done", DoneAt: DateTimeOffset again } && again > decision.At)
                    {
                        notes.Add($"its decision {decision.Record.Id} took path {back.Name} back to {back.Step}, done again at {Time(again)}, so it decides again from then");
                        start = round = again;
                        held = false;
                        passed = null;
                        continue;
                    }

                    current = decision;
                    state = "returning";
                    break;
                }

                current = decision;
                state = "taken";
                break;
            }

            // The round's first decision that counts is final: every later one in the round counts for nothing.
            if (current is not null)
            {
                this.Discounted.UnionWith(standing.Skip(standing.IndexOf(current) + 1).Where(d => d.At >= start).Select(d => d.Record.Id));
            }

            // A rule's decision or round's kind for this round that the write boundary would have refused counts for nothing: the step says
            // why, naming the record, and the round stays pending.
            List<string> refused = (ignored.GetValueOrDefault(step.Key) ?? [])
                .Where(i => i.Decision.Rule == "deadline" || EstateModel.BodyString(i.Decision.Record, "asOf") == RecordParser.FormatTimestamp(start))
                .Select(i => $"observation {i.Decision.Record.Id}, {(i.Decision.Rule == "none" ? "the round's kind" : "a rule's decision")} by {Routing.NameOf(model, i.Decision.By)}, counts for nothing: {i.Why}; the runtime refuses such a record when it is written").ToList();
            notes.AddRange(refused);
            StepDecision Waiting(string waiting) => new(waiting, decider, [], null, null, null, string.Empty, [], null) { Since = start };
            if (current is null)
            {
                // A missed deadline takes the default path, which goal step records, or asks the sponsor before the decider decides late.
                if (Missed() && defaults && transition.Default is string fallback)
                {
                    return Ruled(basis, new StepDecision("pending", decider, [fallback], "deadline", null, null,
                        $"its deadline at {Time(deadline!.Value)} ({due!.Reason}) passed before a decision, and its transition takes its default path then", [], deadline) { Rule = "deadline", Since = start }, transition, notes);
                }

                if (Missed() && !Answered(missedFrom))
                {
                    string summary = $"step {basis.Name} missed its deadline at {Time(deadline!.Value)} without a decision ({due!.Reason}): its decider still decides once the sponsor answers, and only what depends on it waits";
                    return basis with
                    {
                        State = "stopped", Reasons = ["required attention: " + summary, Paths(transition), .. notes], Stop = "attention",
                        Attention = new Attention("missed", missedFrom, summary), Decision = Waiting("attention"),
                    };
                }

                if (Missed())
                {
                    notes.Add($"it missed its deadline at {Time(deadline!.Value)}, and the sponsor answered the ask about it: its decider decides, late");
                }

                // A rule decides at once, read as the records stood when the round began; until goal step records it, it shows pending.
                // Under a rule then the role, so does the round's kind until it is on record: the rule's path, or that no rule held.
                if ((decider == "rule" || (decider == "rule-then-role" && Kind() is null) ? Matched() : null) is StepDecision ruling)
                {
                    return Ruled(basis with { Rerun = ruling.Rule == "none" && holder is not null && holder.AtTime < round },
                        ruling with { Since = start, Reasons = refused.Count == 0 ? ruling.Reasons : $"{ruling.Reasons}; {string.Join("; ", refused)}" }, transition, notes);
                }

                return Pending(step, transition, basis, holder, round, notes, Waiting(held ? "held" : "pending"));
            }

            StepDecision shown = Shown(current, state, decider, start, prior, passed);
            if (state == "attention")
            {
                FlowPath back = BackOf(step, transition, current.Paths)!;
                string summary = $"step {basis.Name}'s decision takes path {back.Name} back to {back.Leads} again, past the limit of {back.Limit!.Value.ToString(CultureInfo.InvariantCulture)} its transition sets ({prior.ToString(CultureInfo.InvariantCulture)} taken): the sponsor is asked, and only what depends on it waits";
                return basis with
                {
                    State = "stopped", Reasons = ["required attention: " + summary, .. notes], Stop = "attention",
                    Attention = new Attention("loop", current.Record, summary), Decision = shown,
                };
            }

            if (state == "late")
            {
                string summary = $"step {basis.Name} missed its deadline at {Time(deadline!.Value)} ({due!.Reason}), and its decision {current.Record.Id}, path {string.Join(", ", current.Paths)}, recorded after it, takes effect once the sponsor answers; only what depends on it waits";
                return basis with
                {
                    State = "stopped", Reasons = ["required attention: " + summary, .. notes], Stop = "attention",
                    Attention = new Attention("missed", missedFrom, summary), Decision = shown with { State = "attention" },
                };
            }

            string said = $"decided: path{(current.Paths.Count == 1 ? string.Empty : "s")} {string.Join(", ", current.Paths.Select(p => $"{p} ({transition.Path(p)?.Leads ?? "?"})"))}, {DeciderWords(model, shown)} at {Time(current.At)}{(passed is null ? string.Empty : $", reviewed by {Routing.NameOf(model, passed.By)} in review {passed.Id}")}";
            if (state == "returning")
            {
                FlowPath back = BackOf(step, transition, current.Paths)!;
                return basis with
                {
                    State = "blocked", Reasons = [$"{said}: the run goes back to {back.Step}, which runs again from a fresh assignment, and then it decides again", .. notes],
                    Decision = shown,
                };
            }

            DateTimeOffset doneAt = new[] { current.At, passed?.AtTime }.Max() ?? current.At;
            return basis with { State = "done", Reasons = [said, .. notes], DoneAt = doneAt, Due = null, Decision = shown, WaitingWork = [] };

            // What a rule, or under a rule then the role the round's kind, would record as the records stood when the round began, read once
            // a round: shown until it is on record, never deciding the round itself.
            StepDecision? Matched()
            {
                if (!matched.TryGetValue(start, out StepDecision? found))
                {
                    found = RuleDecision(transition, decider, bindings, start);
                    matched[start] = found;
                }

                return found;
            }

            // Under a rule then the role, the round's kind as recorded: the first rule's decision, or record that no rule held, reading the
            // records as they stood when this round began. Never read again from the records now.
            FlowDecisions.Recorded? Kind() => decider == "rule-then-role"
                ? standing.FirstOrDefault(d => d.Ruled && d.Rule is not ("deadline" or "default") && EstateModel.BodyString(d.Record, "asOf") == RecordParser.FormatTimestamp(start))
                : null;

            // A round a rule takes: every round under a rule, and under a rule then the role one whose kind on record is a rule's decision.
            bool RuleRound() => decider == "rule" || Kind() is { Rule: not "none" };

            // A round the role takes: every round under the role, and under a rule then the role one whose kind on record is that no rule held.
            bool RoleRound() => decider == "role" || Kind() is { Rule: "none" };

            // A deadline passed before now in a round the role takes.
            bool Missed() => deadline is DateTimeOffset passedAt && passedAt < at && RoleRound();

            // Why a rule's decision, or a deadline's default, counts for nothing in this round; null when it holds here.
            string? Discounted(FlowDecisions.Recorded decision)
            {
                string stated = EstateModel.BodyString(decision.Record, "asOf") ?? "no time";
                if (decision.Rule == "deadline")
                {
                    if (!RoleRound())
                    {
                        return RuleRound() ? $"a rule held when this round began at {Time(start)}, so the round is its rule's" : $"no record says yet whether a rule held when this round began at {Time(start)}";
                    }

                    if (deadline is not DateTimeOffset passedAt || !Missed())
                    {
                        return deadline is DateTimeOffset pending ? $"the step's deadline at {Time(pending)} has not passed" : "the step has no deadline in this round";
                    }

                    if (decision.At < passedAt)
                    {
                        return $"it is dated {Time(decision.At)}, before the step's deadline at {Time(passedAt)}, and a deadline's default is recorded once its deadline passed";
                    }

                    if (decision.At > at + global::Vericairn.Records.History.SignedHistory.ClockTolerance)
                    {
                        return $"it is dated {Time(decision.At)}, later than now, and a record states when it was written, never a later time";
                    }

                    return stated == RecordParser.FormatTimestamp(passedAt) ? null : $"it names the deadline {stated}, not the step's deadline at {Time(passedAt)}";
                }

                if (stated != RecordParser.FormatTimestamp(start))
                {
                    return $"it reads the records as they stood at {stated}, not when this round began at {Time(start)}";
                }

                return decider == "rule-then-role" && Kind() is { } kind && kind.Record.Id != decision.Record.Id
                    ? kind.Rule == "none" ? $"observation {kind.Record.Id} records that no rule held when this round began at {Time(start)}, so the step's role decides it" : $"observation {kind.Record.Id} recorded this round's decision first"
                    : null;
            }
        }

        /// <summary>A decision on record as the position shows it, in a state, with the round's start, the times its path back was taken before and the review that let it take effect.</summary>
        private StepDecision Shown(FlowDecisions.Recorded decision, string state, string decider, DateTimeOffset since, int prior, RecordEnvelope? review) =>
            new(state, decider, decision.Paths, decision.Ruled ? decision.Rule switch { "deadline" => "deadline", "default" => "default", _ => "rule" } : GoalRules.IsPerson(model, decision.By) ? "person" : "agent",
                decision.Ruled ? null : decision.By, decision.Record, decision.Reasons, decision.Evidence, decision.At)
            { Since = since, Taken = prior, Review = review, Rule = decision.Rule };

        /// <summary>
        /// A rule's decision, or a missed deadline's default, not yet on record (from 0.9.4, PROC-19): the step is next, and goal step records
        /// the decision as the position shows it, signed by who takes the step; nothing after the step runs before it is recorded.
        /// </summary>
        private static StepInstance Ruled(StepInstance basis, StepDecision decision, FlowTransition transition, List<string> notes) => basis with
        {
            State = "next", Stop = null, Principal = null,
            Reasons = [decision.Rule == "none"
                ? $"no rule holds as the records stood at {Time(decision.At ?? decision.Since)}, so its role decides this round once that is on record: goal step records it, signed by who takes the step, and then routes the step to its role, or the principal holding its assignment records it with its decision"
                : $"{(decision.Decider == "deadline" ? "its deadline takes" : "its rule takes")} path {string.Join(", ", decision.Paths)} ({transition.Path(decision.Paths[0])?.Leads ?? "?"}), as the records stood at {Time(decision.At ?? decision.Since)}: goal step records that decision, signed by who takes the step, and the path is taken once it is recorded", Paths(transition), .. notes],
            Decision = decision,
        };

        /// <summary>
        /// A decision step waiting on its decider (from 0.9.4, PROC-19): the principal holding its assignment for this round goes on with it,
        /// an agent deciding and a person asked; otherwise it is routed by its role, a person's where only a person decides, and goal step
        /// assigns it afresh when the round began after the assignment that held it. A hold keeps its holder.
        /// </summary>
        private StepInstance Pending(FlowStep step, FlowTransition transition, StepInstance basis, RecordEnvelope? holder, DateTimeOffset round, List<string> notes, StepDecision decision)
        {
            bool fresh = holder is not null && holder.AtTime < round;
            string? holding = holder is null || fresh ? null : EstateModel.BodyString(holder, "contributor");
            string paths = Paths(transition);
            if (holding is not null)
            {
                return GoalRules.IsPerson(model, holding)
                    ? basis with { State = "stopped", Stop = "person", Reasons = [$"a person decides it: assigned to {Routing.NameOf(model, holding)} by assignment {holder!.Id}, who records its path, reasons and evidence", paths, .. notes], Decision = decision }
                    : basis with { State = "next", Reasons = [$"{Routing.NameOf(model, holding)} holds it by assignment {holder!.Id} and decides its path", paths, .. notes], Decision = decision };
            }

            (string? principal, string role) = ByRole(step);
            string personal = FlowDecisions.PersonDecides(flow, step) && transition.PersonOnly ? $"; the decision is a person's{(transition.Undelegable is string act ? $", an act never delegated ({act})" : ", as the flow requires")}" : string.Empty;
            if (principal is null || GoalRules.IsPerson(model, principal))
            {
                return basis with { State = "stopped", Stop = principal is null ? "attention" : "person", Principal = principal, Reasons = [role + personal, paths, .. notes], Decision = decision, Rerun = fresh };
            }

            return basis with { State = "next", Principal = principal, Reasons = [$"{role}, which decides its path", paths, .. notes], Decision = decision, Rerun = fresh };
        }

        /// <summary>A transition's paths in words.</summary>
        private static string Paths(FlowTransition transition) =>
            $"its paths: {string.Join("; ", transition.Paths.Select(p => $"{p.Name} to {p.Leads}{(p.Limit is int limit ? $", at most {limit.ToString(CultureInfo.InvariantCulture)} times" : string.Empty)}"))}{(transition.Several ? ", several at once allowed" : string.Empty)}";

        /// <summary>The path back among a decision's paths, to the deciding step itself or an earlier step; null when it takes none.</summary>
        private FlowPath? BackOf(FlowStep step, FlowTransition transition, IReadOnlyList<string> paths) =>
            paths.Select(transition.Path).OfType<FlowPath>().FirstOrDefault(p => FlowTransition.IsBack(p, flow.IndexOf, step.Key));

        /// <summary>
        /// A rule's decision (from 0.9.4, PROC-19), reading the records as they stood at a time: the first rule whose predicates all hold
        /// takes its path; when none does, under a rule the default path, and under a rule then the role the round's kind that no rule held,
        /// so the role decides. The records each rule read are named, and the rule that matched. Null where the role alone decides.
        /// </summary>
        private StepDecision? RuleDecision(FlowTransition transition, string decider, IReadOnlyDictionary<string, string> bindings, DateTimeOffset asOf)
        {
            if (decider == "role")
            {
                return null;
            }

            var read = new List<RecordReference>();
            var unmet = new List<string>();
            for (int index = 0; index < transition.Rules.Count; index++)
            {
                List<GoalPredicates.Verdict> verdicts = transition.Rules[index].When.Select(p => GoalPredicates.EvaluatePredicate(model, FlowRuns.Bind(p, bindings), asOf)).ToList();
                read.AddRange(verdicts.SelectMany(v => v.Read));
                string number = (index + 1).ToString(CultureInfo.InvariantCulture);
                if (verdicts.All(v => v.Value == "met"))
                {
                    return new StepDecision("pending", decider, [transition.Rules[index].Path], "rule", null, null,
                        $"rule {number} holds as the records stood at {Time(asOf)}: {string.Join("; ", verdicts.Select(v => v.Reason))}", Distinct(read), asOf) { Rule = number };
                }

                GoalPredicates.Verdict first = verdicts.First(v => v.Value != "met");
                unmet.Add($"rule {number} is {first.Value}: {first.Reason}");
            }

            return decider == "rule"
                ? new StepDecision("pending", decider, [transition.Default!], "default", null, null, $"no rule holds as the records stood at {Time(asOf)}, so it takes its default path ({string.Join("; ", unmet)})", Distinct(read), asOf) { Rule = "default" }
                : new StepDecision("pending", decider, [], "rule", null, null, $"no rule holds as the records stood at {Time(asOf)}, so its role decides this round ({string.Join("; ", unmet)})", Distinct(read), asOf) { Rule = "none" };

            static List<RecordReference> Distinct(List<RecordReference> references) => references.DistinctBy(r => r.Id).ToList();
        }

        /// <summary>True when every derived instance of a step a failure route returns to is off in this run, so the route cannot move.</summary>
        private bool AllOff(string key, string? item)
        {
            List<StepInstance> instances = derived.Values.Where(d => d.Step.Key == key && (flow.Step(key)?.Each is null || d.Instance == item || !derived.Values.Any(o => o.Step.Key == key && o.Instance == item))).ToList();
            return instances.Count > 0 && instances.All(i => i.State == "off");
        }

        /// <summary>When every instance of a step a failure route returns to was done again after a time; null while one is not.</summary>
        private DateTimeOffset? ReturnedSince(string key, string? item, DateTimeOffset since)
        {
            List<StepInstance> instances = derived.Values.Where(d => d.Step.Key == key).ToList();
            if (flow.Step(key)?.Each is not null && instances.Any(i => i.Instance == item))
            {
                instances = instances.Where(i => i.Instance == item).ToList();
            }

            if (instances.Count == 0 || instances.Any(i => i.State != "done" || i.DoneAt is not DateTimeOffset done || done <= since))
            {
                return null;
            }

            return instances.Max(i => i.DoneAt);
        }

        /// <summary>The latest return of a failure route to this step instance that its completion does not postdate; null when none reopens it.</summary>
        private Return? Reopened(FlowStep step, string? item, DateTimeOffset? doneAt) =>
            returns.Where(r => r.Target is not null && r.Target == step.Key && (r.Every || r.Instance == item) && doneAt is DateTimeOffset done && done <= r.At).OrderBy(r => r.At).LastOrDefault();

        /// <summary>
        /// The failure a work step instance's latest work stands on (design/flow.md § 7): the holder's latest result blocked or abandoned,
        /// or the latest review of its current result, or of a record item it produced, by a principal who judges the step, that failed it.
        /// A newer result, or a fresh assignment, leaves no failure standing.
        /// </summary>
        private Failure? FailureOf(FlowStep step, string? item)
        {
            RecordEnvelope? holder = holders.GetValueOrDefault(new FlowRuns.StepRef(step.Key, item));
            RecordEnvelope? result = holder is null ? null : LatestResult(holder);
            if (result is null)
            {
                return null;
            }

            if (EstateModel.BodyString(result, "outcome") is "blocked" or "abandoned")
            {
                return new Failure(result, $"its result {result.Id} is {EstateModel.BodyString(result, "outcome")}", step.FailureRoute);
            }

            RecordEnvelope? verdict = Verdicts(step, item, result).Where(r => EstateModel.BodyString(r, "outcome") == "fail")
                .OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).LastOrDefault();
            return verdict is null ? null : new Failure(verdict, $"review {verdict.Id} failed {verdict.Subject!.Type} {verdict.Subject.Id}", step.FailureRoute);
        }

        /// <summary>Every failing record of a work step instance's work, oldest first: results blocked or abandoned, and reviews that failed them.</summary>
        private IEnumerable<RecordEnvelope> FailuresOf(FlowStep step, string? item)
        {
            List<RecordEnvelope> assignments = held.GetValueOrDefault(new FlowRuns.StepRef(step.Key, item)) ?? [];
            Func<RecordEnvelope, bool> judges = Judges(step, item);
            IReadOnlySet<string> authors = AuthorsOf(new FlowRuns.StepRef(step.Key, item));
            foreach (AttemptState attempt in AttemptsOf(assignments).Where(a => a.Result is not null))
            {
                if (attempt.Outcome is "blocked" or "abandoned")
                {
                    yield return attempt.Result!;
                }
                else
                {
                    IReadOnlyList<string> chain = model.Chain(attempt.Result!);
                    foreach (RecordEnvelope failed in model.Current("review").Where(r => r.Subject is not null && chain.Contains(r.Subject.Id) && EstateModel.BodyString(r, "outcome") == "fail"
                        && !authors.Contains(r.By) && judges(r)))
                    {
                        yield return failed;
                    }
                }
            }
        }

        /// <summary>
        /// The verdicts that stand on a work step instance's latest work: for each subject, its current result or a record item it produced,
        /// the latest review of it by a principal who judges the step and is not its author.
        /// </summary>
        private IEnumerable<RecordEnvelope> Verdicts(FlowStep step, string? item, RecordEnvelope result)
        {
            IReadOnlySet<string> authors = AuthorsOf(new FlowRuns.StepRef(step.Key, item));
            Func<RecordEnvelope, bool> judges = Judges(step, item);
            var subjects = new List<IReadOnlyList<string>> { model.Chain(model.Latest(result)) };
            IReadOnlyDictionary<string, string> bindings = FlowRuns.Bindings(model, goal, flow, step, item, input => Carrier(input, item));
            List<Check> done = DoneChecks(step, result, bindings, null);
            foreach (FlowOutput output in step.Outputs.Where(o => o.Kind != "file"))
            {
                if (Resolve(step, output, result, done).Output is Output value)
                {
                    subjects.Add(model.Chain(value.Carrier));
                }
            }

            foreach (IReadOnlyList<string> chain in subjects)
            {
                RecordEnvelope? latest = model.Current("review").Where(r => r.Subject is not null && chain.Contains(r.Subject.Id) && !authors.Contains(r.By) && r.By != result.By && judges(r))
                    .OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).LastOrDefault();
                if (latest is not null)
                {
                    yield return latest;
                }
            }
        }

        /// <summary>
        /// Who judges a step instance's work, whose findings send it back and whose failure takes its failure route: an operator; a
        /// principal of the estate's reviewer role, by the roster or its own roles; a principal of the reviewer role an item's review
        /// names; a principal of a review step's role that reviews it, or the contributor of such a step's assignment; and the contributor
        /// of one of its own review assignments. Never a principal outside them, whatever it records.
        /// </summary>
        private Func<RecordEnvelope, bool> Judges(FlowStep step, string? item)
        {
            var named = new HashSet<string>(StringComparer.Ordinal);
            // A role the flow marks a person's judges only by its persons.
            void Add(string role, IEnumerable<string> principals) => named.UnionWith(principals.Where(p => !PersonHeld(role) || GoalRules.IsPerson(model, p)));
            List<FlowReview> requirements = step.Outputs.Select(o => ReviewOf(step, o)).Append(ReviewOf(step, null)).Where(r => r.Independence != "none").Distinct().ToList();
            foreach (FlowReview requirement in requirements)
            {
                Add(requirement.Role ?? Roles.Reviewer, Routing.Principals(model, goal, requirement.Role ?? Roles.Reviewer).Principals);
            }

            foreach (FlowStep reviewer in flow.Steps.Where(s => s.Kind == "review" && s.Inputs.Any(i => i.Step == step.Key)))
            {
                Add(reviewer.Role, Routing.Principals(model, goal, reviewer.Role).Principals);
                Add(reviewer.Role, held.Where(h => h.Key.Key == reviewer.Key).SelectMany(h => h.Value).Select(a => EstateModel.BodyString(a, "contributor")).OfType<string>());
            }

            Add(Roles.Reviewer, Routing.Principals(model, goal, Roles.Reviewer).Principals);
            named.UnionWith((reviewing.GetValueOrDefault(new FlowRuns.StepRef(step.Key, item)) ?? []).Select(a => EstateModel.BodyString(a, "contributor")).OfType<string>());
            bool reviewerHeld = PersonHeld(Roles.Reviewer);
            // Roles are read at each review's place, so a later promotion makes no earlier review a judgment.
            return review => named.Contains(review.By) || model.HasRoleAt(review.By, Roles.Operator, review)
                || (model.HasRoleAt(review.By, Roles.Reviewer, review) && (!reviewerHeld || GoalRules.IsPerson(model, review.By)));
        }

        /// <summary>
        /// Whether a principal may clear an item's review: a principal of the reviewer role it names, through the goal's roles or the
        /// roster; for a review that names none, a principal of the estate's reviewer role, by the roster or its own roles, or an operator;
        /// the contributor of a review assignment of the step instance that names this item and one of its versions; and for a self
        /// review, its producers. Its independence is judged apart.
        /// </summary>
        private Func<RecordEnvelope, bool> Admits(FlowReview required, List<RecordEnvelope> reviews, string? item, List<(RecordEnvelope Subject, string Hash)> versions, IReadOnlySet<string> producers) =>
            ReviewAdmits(model, goal, flow, required, reviews, item, versions, producers);

        /// <summary>A record's operation outcome in words, for a failed run: what was observed when it settled.</summary>
        private static string Observed(AgentRuns.Run run) =>
            TJson.Text(TJson.Object(run.Latest.Body, "observed"), "summary") is string summary ? $"{run.Status}: {(summary.Length > 160 ? summary[..159] + "…" : summary)}" : run.Status;

        /// <summary>
        /// The holder's failed runs in a row with no result since: the latest runs that settled as a known failure, newest last; empty
        /// when its latest run did not fail or a result was recorded after it.
        /// </summary>
        private List<AgentRuns.Run> FailedRuns(List<AgentRuns.Run> own, List<RecordEnvelope> assignments)
        {
            DateTimeOffset? lastResult = AttemptsOf(assignments).Where(a => a.Result is not null).Select(a => (DateTimeOffset?)a.Result!.AtTime).Max();
            var failed = new List<AgentRuns.Run>();
            foreach (AgentRuns.Run run in own.OrderByDescending(r => r.Intent.At, StringComparer.Ordinal))
            {
                if (run.Status != "known-failure" || (lastResult is DateTimeOffset after && after >= run.Intent.AtTime))
                {
                    break;
                }

                failed.Insert(0, run);
            }

            return failed;
        }

        /// <summary>The wait before another run after a number of failed runs in a row: doubling from <see cref="RetryBackoff"/>, at most <see cref="RetryBackoffLimit"/>.</summary>
        private static TimeSpan Backoff(int failed)
        {
            double seconds = RetryBackoff.TotalSeconds * Math.Pow(2, Math.Min(Math.Max(failed - 1, 0), 20));
            return TimeSpan.FromSeconds(Math.Min(seconds, RetryBackoffLimit.TotalSeconds));
        }

        /// <summary>
        /// An uncertain effect of a step (design/flow.md § 7), reconciled by reading before any retry: its holder's latest result naming
        /// effects whose outcome is not known, a run of its work left uncertain, or for a step carried by its action an operation its done
        /// predicates read left uncertain.
        /// </summary>
        private Attention? Uncertain(FlowStep step, RecordEnvelope? result, List<AgentRuns.Run> carried, List<Check> done)
        {
            if (result is not null && TJson.Strings(result.Body, "unresolvedEffects").ToList() is { Count: > 0 } effects)
            {
                return new Attention("uncertain", result, $"an uncertain effect: result {result.Id} names effects whose outcome is not known ({string.Join("; ", effects)}): each is reconciled by reading the outside state, and the result revised without it, before any retry");
            }

            if (carried.FirstOrDefault(r => r.Status == "uncertain") is AgentRuns.Run run)
            {
                return new Attention("uncertain", run.Latest, $"an uncertain effect: run {run.Id} of its work is uncertain: its effect is reconciled under its original identity by reading, before any retry");
            }

            if (step.IsRouted)
            {
                return null;
            }

            foreach (Check check in done.Where(d => d.Bound && TJson.Text(d.Predicate, "type") == "operation"))
            {
                JsonNode relaxed = JsonNode.Parse(check.Predicate.GetRawText())!;
                relaxed.AsObject().Remove("state");
                relaxed.AsObject().Remove("min");
                relaxed.AsObject().Remove("max");
                (relaxed["fields"] as JsonObject)?.Remove("status");
                if (GoalPredicates.Matching(model, JsonSerializer.SerializeToElement(relaxed)).LastOrDefault(o => EstateModel.BodyString(o, "status") == "uncertain") is RecordEnvelope operation)
                {
                    return new Attention("uncertain", operation, $"an uncertain effect: operation {operation.Id} ({EstateModel.BodyString(operation, "identity")}) is uncertain: it is reconciled under its identity by reading, before any retry");
                }
            }

            return null;
        }

        /// <summary>
        /// Why the role brief a step's brief carries holds it (design/process-profiles.md § 11): the estate's copy of the brief, a living
        /// document, due at level refuse, so that a role's instructions never silently fall behind the estate. Null when it does not hold.
        /// </summary>
        private string? RoleBriefDue(FlowStep step)
        {
            if (flow.Role(step.Role)?.Document is not string path)
            {
                return null;
            }

            documents ??= LivingDocuments.Derive(model);
            LivingDocuments.State? state = documents.FirstOrDefault(d => d.Path == path && d.Repository is null);
            return state is { Closes: true }
                ? $"its role brief, {state.Describe()}: a revision of it, or a review that clears it, comes before the {step.Role} role is briefed from it"
                : null;
        }

        /// <summary>A step's timing in this run (from 0.9.4, PROC-18): the one its configuration sets, unless the flow fixes it, else the flow's own.</summary>
        private FlowTiming TimingOf(FlowStep step)
        {
            if (!timings.TryGetValue(step.Key, out FlowTiming? timing))
            {
                timing = configuration.Timing(step);
                timings[step.Key] = timing;
            }

            return timing;
        }

        /// <summary>
        /// A step instance's due time under its timing (from 0.9.4, PROC-18; design/flow.md § 7), from the records and the clock: instant
        /// from when what it waits on was done, or the run's activation when it waits on nothing; a delay after the point it names; at the
        /// instant it names, a local time in its zone, or the time an output's record gives; the first time its schedule gives once it is
        /// ready; the first record after it is ready that its event's predicate counts, the records read again rather than any event
        /// trusted; then the first time its window opens. Its deadline follows its due time, and a deadline that passed before the step
        /// was taken, by an assignment or its act, is missed under its rule. Null for an instant step with no window or deadline, and for
        /// a watch.
        /// </summary>
        private StepDue? DueOf(FlowStep step, string? item, FlowTiming timing, List<StepInstance> waits, IReadOnlyDictionary<string, string> bindings, RecordEnvelope? holder)
        {
            if (timing.Untimed || timing.Start == "watch")
            {
                return null;
            }

            string zoneName = timing.Zone ?? configuration.Zone;
            if (FlowTiming.TryZoneOf(zoneName) is not TimeZoneInfo zone)
            {
                return new StepDue(null, $"its time zone {zoneName} has no rules on this machine, so its due time is not computed here") { Timing = timing.Describe(), Zone = zoneName };
            }

            (DateTimeOffset At, RecordEnvelope Record, string What)? ready = Ready(waits);
            DateTimeOffset? dueAt = null;
            RecordEnvelope? from = null;
            string? blocking = null;
            string reason;
            switch (timing.Start)
            {
                case "delay" or "due":
                    if (Point(timing.From, item, ready) is { } point)
                    {
                        dueAt = point.At + timing.After!.Value;
                        from = point.Record;
                        reason = $"{FlowTiming.Text(timing.After)} after {point.What} at {Time(point.At)}";
                        blocking = timing.Start == "due" ? $"it is due at {Time(dueAt.Value)}, {TJson.Text(TJson.Object(timing.Element, "due"), "after")} after {point.Name} was done" : null;
                    }
                    else
                    {
                        reason = $"it is due {FlowTiming.Text(timing.After)} after {PointWords(timing.From)}, which the records do not give yet";
                    }

                    break;
                case "at" when timing.Time is string time:
                    dueAt = FlowTiming.ParseInstant(time, out DateTimeOffset instant) ? instant : FlowTiming.LocalTime(time, out DateTime local) ? FlowTiming.LocalToInstant(local, zone) : null;
                    from = configuration.Values.GetValueOrDefault(FlowTiming.WhenOption + step.Key)?.Record ?? ActivationRecord() ?? goal;
                    reason = FlowTiming.ParseInstant(time, out _) ? $"at {time}" : $"at {time} in {zoneName}";
                    break;
                case "at":
                    RecordEnvelope? carrier = ItemCarrier(timing.Output!, item);
                    string? given = carrier is null ? null : FieldText(carrier.Body, timing.Field!);
                    if (given is not null && FlowTiming.ParseInstant(given, out DateTimeOffset taken))
                    {
                        dueAt = taken;
                        from = carrier;
                        reason = $"at {Time(taken)}, the time field {timing.Field} of item {timing.Output} gives in {carrier!.Type} {carrier.Id}";
                    }
                    else
                    {
                        reason = $"it is due at the time field {timing.Field} of item {timing.Output} gives, which the records do not give yet";
                    }

                    break;
                case "schedule":
                    if (ready is { } readyAt)
                    {
                        dueAt = timing.NextScheduled(readyAt.At, zone);
                        from = readyAt.Record;
                        reason = $"the first time its schedule gives ({timing.Describe()}) at or after it was ready, at {readyAt.What} at {Time(readyAt.At)}, in {zoneName}";
                    }
                    else
                    {
                        reason = "it is due on its schedule once what it waits on is done";
                    }

                    break;
                case "event":
                    JsonElement bound = FlowRuns.Bind(timing.Predicate, bindings);
                    if (ready is { } waiting && GoalPredicates.Matching(model, bound).Where(r => r.AtTime >= waiting.At).MinBy(r => r.AtTime) is RecordEnvelope happened)
                    {
                        dueAt = happened.AtTime;
                        from = happened;
                        reason = $"a {timing.EventKind} event whose predicate holds ({GoalPredicates.DescribePredicate(bound)}): {happened.Type} {happened.Id} at {Time(happened.AtTime)}, read from the records";
                    }
                    else
                    {
                        reason = ready is { } since
                            ? $"it waits for a {timing.EventKind} event whose predicate holds ({GoalPredicates.DescribePredicate(bound)}) after it was ready at {Time(since.At)}; the records are read again, never the event trusted"
                            : $"it waits for a {timing.EventKind} event whose predicate holds ({GoalPredicates.DescribePredicate(bound)}) once what it waits on is done";
                    }

                    break;
                default:
                    if (ready is { } readied)
                    {
                        dueAt = readied.At;
                        from = readied.Record;
                        reason = $"ready at {readied.What} at {Time(readied.At)}";
                    }
                    else
                    {
                        reason = "it starts once what it waits on is done";
                    }

                    break;
            }

            if (dueAt is DateTimeOffset unwindowed && timing.Windowed)
            {
                dueAt = timing.NextOpen(unwindowed, zone);
                reason += dueAt is not DateTimeOffset opened ? $", and its window ({timing.Describe()}) does not open after it" : opened == unwindowed ? string.Empty : $", in its window from {Time(opened)}";
                blocking = null;
            }

            DateTimeOffset? deadline = dueAt + timing.Deadline;
            string? missed = ready is not null && deadline is DateTimeOffset passed && passed < at && (holder is null || holder.AtTime > passed) ? timing.Missed : null;
            return new StepDue(dueAt, reason)
            {
                Timing = timing.Describe(), Zone = zoneName, Deadline = deadline, Missed = missed, From = from, Blocking = blocking,
                Answered = missed == "attention" && from is not null && Answered(from),
                ReminderEnd = timing.RemindBefore is not null && ready is not null && dueAt is DateTimeOffset opening && deadline is DateTimeOffset end
                    ? timing.FirstClose(opening, end, zone) ?? end : null,
                ReminderReadyAt = ready?.At,
            };
        }

        /// <summary>When a step instance is ready to start: the latest time a step it waits on was done, or the run's activation when none gives one; null while one is not done or off.</summary>
        private (DateTimeOffset At, RecordEnvelope Record, string What)? Ready(List<StepInstance> waits)
        {
            if (waits.Any(w => w.State is not ("done" or "off")))
            {
                return null;
            }

            StepInstance? latest = waits.Where(w => w.State == "done" && w.DoneAt is not null).MaxBy(w => w.DoneAt);
            if (latest is not null)
            {
                return (latest.DoneAt!.Value, DoneRecord(latest), $"{latest.Name}'s close");
            }

            return ActivationRecord() is RecordEnvelope activation ? (activation.AtTime, activation, "the run's activation") : null;
        }

        /// <summary>The point a delay counts from, with its record and in words: the close of what the step waits on, the run's activation, a step's close or an item's record.</summary>
        private (DateTimeOffset At, RecordEnvelope Record, string What, string Name)? Point(string? from, string? item, (DateTimeOffset At, RecordEnvelope Record, string What)? ready)
        {
            if (from is null or FlowTiming.Close)
            {
                return ready is { } readyAt ? (readyAt.At, readyAt.Record, readyAt.What, readyAt.What) : null;
            }

            if (from == FlowTiming.Activation)
            {
                return ActivationRecord() is RecordEnvelope activation ? (activation.AtTime, activation, "the run's activation", "the run's activation") : null;
            }

            if (from.Contains('.', StringComparison.Ordinal))
            {
                return ItemCarrier(from, item) is RecordEnvelope carrier ? (carrier.AtTime, carrier, $"the time of item {from}", from) : null;
            }

            return InstanceOf(from, item) is { State: "done", DoneAt: DateTimeOffset closed } instance ? (closed, DoneRecord(instance), $"{instance.Name}'s close", instance.Name) : null;
        }

        private static string PointWords(string? from) => from switch
        {
            null or FlowTiming.Close => "the close of the steps it waits on",
            FlowTiming.Activation => "the run's activation",
            _ when from.Contains('.', StringComparison.Ordinal) => $"the time of item {from}",
            _ => $"{from}'s close",
        };

        /// <summary>The record that carries an item of an earlier step instance, step.item, as it exists now; null while it does not.</summary>
        private RecordEnvelope? ItemCarrier(string reference, string? item)
        {
            string[] parts = reference.Split('.');
            return InstanceOf(parts[0], item)?.Items.FirstOrDefault(i => i.Declared.Name == parts[1] && i.State != "off")?.Value?.Carrier;
        }

        /// <summary>A field of a record's body by a dotted path; undefined when it has none.</summary>
        private static JsonElement FieldOf(JsonElement body, string path)
        {
            JsonElement value = body;
            foreach (string part in path.Split('.'))
            {
                value = TJson.Object(value, part);
            }

            return value;
        }

        private static string? FieldText(JsonElement body, string path) => FieldOf(body, path) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

        /// <summary>The record a step instance was done by at its done time: its result, review, an item's record, review or evidence, or a record its done predicates count.</summary>
        private RecordEnvelope DoneRecord(StepInstance instance)
        {
            List<RecordEnvelope> records = new[] { instance.Result, instance.Review }.Concat(instance.Outputs.Select(o => o.Carrier))
                .Concat(instance.Items.Where(i => i.Satisfied).SelectMany(i => i.Evidence.Prepend(i.Review)))
                .Concat(instance.Done.SelectMany(d => Matches(d, Admit(instance.Step))))
                .OfType<RecordEnvelope>().ToList();
            return records.FirstOrDefault(r => r.AtTime == instance.DoneAt) ?? records.MaxBy(r => r.AtTime) ?? ActivationRecord() ?? goal;
        }

        /// <summary>The goal revision's activation that counts, the first; null before it is activated.</summary>
        private RecordEnvelope? ActivationRecord() =>
            GoalRules.Statuses(model, goal).FirstOrDefault(s => EstateModel.BodyString(s, "status") == "active");

        /// <summary>True when an ask about a record, or a revision of it, was answered by a decision of who it was put to.</summary>
        private bool Answered(RecordEnvelope trigger)
        {
            IReadOnlyList<string> chain = model.Chain(trigger);
            return Routing.AsksOf(model, goal).Any(a => model.Latest(a).Subject is RecordReference subject && chain.Contains(subject.Id) && Asks.State(model, a).State == "answered");
        }

        /// <summary>A late step's words: when it missed its deadline, and that it runs once, late.</summary>
        private static string Late(StepDue due, DateTimeOffset missedAt) => due.Answered
            ? $"it missed its deadline at {Time(missedAt)}, and the sponsor answered the ask about it: it runs once, late"
            : due.Missed == "late" ? $"it missed its deadline at {Time(missedAt)}: its timing runs it once, late"
            : due.Missed == "skip" ? $"it missed its deadline at {Time(missedAt)}, and an estate policy requires it, so it is not skipped: it runs once, late"
            : $"it missed its deadline at {Time(missedAt)}: its request to the operator stays, late";

        /// <summary>True when an estate policy in force requires the step of the run's flow or a base it extends, so that nothing skips it.</summary>
        private bool PolicyRequires(FlowStep step)
        {
            required ??= FlowRuns.PolicyRequired(model, flow, FlowRuns.Product(model, goal, flow));
            return required.ContainsKey(step.Key);
        }

        /// <summary>Why a step whose request the operator dismissed is skipped, in words: the request, when, and the operator's own reason on one line.</summary>
        private string Skipped(RecordEnvelope dismissal)
        {
            string request = dismissal.Subject is { } pinned && model.ById.TryGetValue(pinned.Id, out RecordEnvelope? revision) ? model.Chain(revision)[0] : dismissal.Subject?.Id ?? "?";
            string reason = EstateModel.BodyString(dismissal, "reason") is string said ? SafeText(said, 300) : "no reason given";
            return $"skipped: the operator dismissed its request {request} at {Time(dismissal.AtTime)} ({reason}), and an optional step whose request the operator dismisses settles as skipped, without a revision of the goal";
        }

        private List<Check> DoneChecks(FlowStep step, RecordEnvelope? result, IReadOnlyDictionary<string, string> bindings,
            Func<RecordEnvelope, bool>? admit, DateTimeOffset? actDueAt = null, bool includeWaitingWork = false)
        {
            return step.Done.Select(predicate =>
            {
                string? provider = TJson.Text(predicate, "bindings");
                if (provider is null)
                {
                    JsonElement bound = BindDonePredicate(model, predicate, bindings);
                    var (judgment, matches, blockers) = GoalPredicates.Count(model, bound, admit, includeWaitingWork: includeWaitingWork);
                    return new Check(bound, PublicationBasis(step, judgment, matches, actDueAt)) { WaitingWork = blockers };
                }

                FlowDoneBindings.Values values = FlowDoneBindings.Find(provider)?.Read(model, goal, flow, result)
                    ?? new(null, $"The predicate's binding provider {provider} is unavailable.");
                if (values.Fields is null)
                {
                    return new Check(BindDonePredicate(model, predicate, bindings), new GoalPredicates.Verdict("not-met", values.Reason, []))
                    {
                        Bound = false, BindingReason = values.Reason,
                    };
                }

                var combined = new Dictionary<string, string>(bindings, StringComparer.Ordinal);
                foreach ((string name, string value) in values.Fields)
                {
                    combined[name] = value;
                }

                JsonElement resolved = BindDonePredicate(model, predicate, combined);
                string evaluatedAt = Time(at);
                bool CurrentMatch(RecordEnvelope record) =>
                    (EstateModel.BodyString(record, "expires") is not string expires || string.CompareOrdinal(expires, evaluatedAt) > 0)
                    && (values.Matches is null || values.Matches(record));

                var unconfirmed = new List<(RecordEnvelope Record, string Reason)>();
                var timedOut = new List<RecordEnvelope>();
                bool Filter(RecordEnvelope record)
                {
                    if (!CurrentMatch(record))
                    {
                        return false;
                    }

                    if (values.Confirm is null)
                    {
                        return true;
                    }

                    if (!confirmationReads.AllowsLiveReads)
                        return false;

                    // Failure routing and the step can read the same evidence in one derivation.
                    var key = (provider, result?.ComputedHash, record.ComputedHash);
                    if (!evidence.TryGetValue(key, out EvidenceMatch confirmation))
                    {
                        confirmation = values.Confirm(record, confirmationReads);
                        evidence.Add(key, confirmation);
                    }
                    if (confirmation.ObservedAt is DateTimeOffset observedAt && observedAt <= at)
                    {
                        return true;
                    }

                    if (confirmation.BudgetExpired)
                    {
                        timedOut.Add(record);
                    }
                    else if (confirmation.Reason is string detail)
                    {
                        unconfirmed.Add((record, detail));
                    }
                    return false;
                }

                var (verdict, selected, waiting) = GoalPredicates.Count(model, resolved, admit, at,
                    filter: Filter, includeWaitingWork: includeWaitingWork);
                string reason = values.Reason;
                if (verdict.Value != "met" && unconfirmed.Count != 0)
                {
                    string? detail = unconfirmed.Where(entry => admit is null || admit(entry.Record))
                        .OrderBy(entry => entry.Record.At, StringComparer.Ordinal).ThenBy(entry => entry.Record.Id, StringComparer.Ordinal)
                        .Select(entry => entry.Reason).LastOrDefault();
                    if (detail is not null) reason = detail;
                }

                if (verdict.Value != "met" && timedOut.Count != 0)
                {
                    string[] ids = timedOut.Where(record => admit is null || admit(record))
                        .Select(record => record.Id).Order(StringComparer.Ordinal).ToArray();
                    if (ids.Length != 0)
                        reason += $" The provider did not answer in time to confirm verification records {string.Join(", ", ids)}. Check provider access and retry goal next.";
                }

                // The predicate and its output share one evidence judgment even if the source changes during this read.
                verdict = PublicationBasis(step, verdict, selected, actDueAt);
                return new Check(resolved, verdict.Value == "met" ? verdict : verdict with { Reason = reason })
                {
                    BindingReason = reason,
                    Selected = selected,
                    WaitingWork = waiting,
                };
            }).ToList();
        }

        private IEnumerable<RecordEnvelope> Matches(Check check, Func<RecordEnvelope, bool>? admit) =>
            check.Bound ? check.Selected ?? GoalPredicates.Count(model, check.Predicate, admit).Matches : [];

        /// <summary>The records a step's done predicates count: for a reserved act only those of a principal who holds it; every record otherwise.</summary>
        private Func<RecordEnvelope, bool>? Admit(FlowStep step) => step.Reserved is null ? null
            : record => IsReservedAct(model, record) || PublicationObservation(step, record) is not null;

        // Keep the release as the matched record and any output carrier. A signed re-observation supplies the act and its time.
        private RecordEnvelope? PublicationObservation(FlowStep step, RecordEnvelope release, DateTimeOffset? dueAt = null) =>
            step.Reserved == "publish" && ReleasePublicationObservations.Find(model, release, at, dueAt, includeLapsed: true) is { Type: "observation" } observed
                ? observed : null;

        private GoalPredicates.Verdict PublicationBasis(FlowStep step, GoalPredicates.Verdict verdict, IReadOnlyList<RecordEnvelope> matches,
            DateTimeOffset? dueAt)
        {
            if (step.Reserved != "publish") return verdict;
            RecordReference[] observations = matches.Select(record => PublicationObservation(step, record, dueAt))
                .OfType<RecordEnvelope>().Select(record => record.Reference).Distinct().ToArray();
            return observations.Length == 0 ? verdict : verdict with { Read = [.. verdict.Read, .. observations] };
        }

        /// <summary>
        /// A reserved step's exact command, its declared action with each placeholder bound from the records as they stand now: the run's
        /// subject, instance, goal and work order, and the id or hash of each of its inputs as handed on. Null, with why, when a value is
        /// missing or is not one a command takes unquoted, so that no bound text can change what the command does.
        /// </summary>
        private (string? Command, IReadOnlyList<string> Unbound) CommandOf(FlowStep step, IReadOnlyDictionary<string, string> bindings, List<Input> inputs)
        {
            if (step.Action is not string action)
            {
                return (null, ["the step declares no action"]);
            }

            RecordEnvelope? release = model.Manifest?.RecordFormat >= 3 && step.Reserved == "publish"
                && inputs.FirstOrDefault(input => input.Name == "candidate")?.Carrier is { Type: "release" } candidate ? candidate : null;
            string? releaseDestination = release is null ? null : EstateModel.BodyString(release, "repository");
            if (release is not null && SoftwareFlows.PublicationProvider(step) is string provider
                && bindings.TryGetValue("subject.product", out string? product) && bindings.TryGetValue("subject.version", out string? version)
                && bindings.TryGetValue("subject.repository", out string? destination)
                && releaseDestination == destination
                && !MatchesPublicationCommand(release, new(product, version, provider, destination)))
            {
                return (null, [$"The publication command requires an accepted candidate built by {provider} at {destination}."]);
            }

            var unbound = new List<string>();
            string command = FlowContract.Placeholder().Replace(action, match =>
            {
                string name = match.Groups["name"].Value;
                string? value;
                if (name.StartsWith("input.", StringComparison.Ordinal) && name.Split('.') is [_, string input, string part])
                {
                    Input? handed = inputs.FirstOrDefault(i => i.Name == input);
                    value = handed?.Projection is not null ? null : part == "id" ? handed?.Carrier?.Id : part == "hash" ? handed?.Hash : null;
                }
                else
                {
                    value = bindings.GetValueOrDefault(name);
                }

                if (value is null)
                {
                    unbound.Add($"{{{name}}} has no value in the records");
                    return match.Value;
                }

                if (!CommandValue().IsMatch(value))
                {
                    unbound.Add($"{{{name}}} is a value with characters a command never takes unquoted, so it is not put in");
                    return match.Value;
                }

                if (releaseDestination is not null && (name is "subject.destination" or "subject.repository") && value != releaseDestination)
                {
                    unbound.Add($"The candidate records {releaseDestination}. Select that destination to publish.");
                    return match.Value;
                }

                return value;
            });
            return unbound.Count == 0 ? (command, []) : (null, unbound);
        }

        private bool MatchesPublicationCommand(RecordEnvelope release, ReleaseDestinationBinding selected)
        {
            if (!selected.MatchesRelease(model, release)) return false;
            if (ReleaseDestinationBinding.BuildEvidence(release).Length > 0 || Dispatches(model.OfType("operation"), "observed-success").Any())
                return selected.Matches(model, release);

            // An older candidate recorded before its build was observed can still be attributed to a sole matching dispatch.
            return Dispatches(model.Current("operation"), "dispatched").Select(build => build.Provider)
                .Distinct(StringComparer.Ordinal).Take(2).SequenceEqual([selected.Provider]);

            IEnumerable<ReleaseDestinationBinding> Dispatches(IEnumerable<RecordEnvelope> operations, string state) => operations
                .Where(operation => EstateModel.BodyString(operation, "status") == state && model.Counts(operation))
                .Select(ReleaseDestinationBinding.FromOperation).OfType<ReleaseDestinationBinding>()
                .Where(build => build.MatchesRelease(model, release));
        }

        /// <summary>Every attempt under a step's assignments, oldest first, each with its result at its current revision.</summary>
        private List<AttemptState> AttemptsOf(IEnumerable<RecordEnvelope> assignments) =>
            assignments.SelectMany(a => WorkView.AttemptsOf(model, a).Select(t => new AttemptState(a, t, WorkView.ResultOf(model, t))))
                .OrderBy(t => t.Attempt.At, StringComparer.Ordinal).ThenBy(t => t.Attempt.Id, StringComparer.Ordinal).ToList();

        /// <summary>
        /// The authors of a step instance's work (<see cref="FlowRuns.Authors"/>): from 0.9.7 (FIX-207) over every revision of its current
        /// assignments, so that a principal whose assignment of the step was superseded stays an author, as the record rules judge a review
        /// assignment.
        /// </summary>
        private IReadOnlySet<string> AuthorsOf(FlowRuns.StepRef reference) => FlowRuns.Authors(model, history.GetValueOrDefault(reference) ?? []);

        /// <summary>The agent runs on a step's assignments, any revision of them, oldest first.</summary>
        private List<AgentRuns.Run> RunsOf(IEnumerable<RecordEnvelope> assignments)
        {
            var ids = assignments.SelectMany(a => model.Chain(model.Latest(a))).ToHashSet(StringComparer.Ordinal);
            return runs.Where(r => ids.Contains(r.Assignment!)).OrderBy(r => r.Intent.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();
        }

        private sealed record Closing(bool Complete, List<Output> Outputs, List<ItemState> Items, RecordEnvelope? Review, RecordEnvelope? Findings, string? Pending, IReadOnlyList<PendingReview> Reviews);

        /// <summary>
        /// Whether a step closes, derived in this one place (design/flow.md § 5): every required item satisfied, each with its provenance,
        /// evidence and review, the step's review the default for an item that declares none; its done predicates holding; for a work step
        /// its result completed with no findings or failure standing; for a review step, its review of the exact result it reviews. A work
        /// step that declares no item takes the step's review on its result. The reviews it still waits on are grouped for routing.
        /// </summary>
        private Closing Completion(FlowStep step, string? item, List<RecordEnvelope> assignments, List<RecordEnvelope> reviews, RecordEnvelope? result, List<Check> done)
        {
            bool doneMet = done.All(d => d.Verdict.Value == "met");
            IReadOnlySet<string> authors = AuthorsOf(new FlowRuns.StepRef(step.Key, item));

            // A reserved act closes only on the records of the operator's act: its done predicates, counted from the operator's records,
            // and its items; a result counts only when the operator recorded it. No agent's work or claim closes it (design/flow.md § 8).
            if (step.Reserved is not null)
            {
                RecordEnvelope? own = result is not null && IsReservedAct(model, result) ? result : null;
                List<ItemState> acted = step.Outputs.Select(o => Judge(step, o, own, done, assignments, reviews, authors, null)).ToList();
                ItemState? unmet = acted.FirstOrDefault(i => !i.Satisfied && i.State != "off");
                return new Closing(doneMet && unmet is null, acted.Where(i => i.Value is not null && i.State != "off").Select(i => i.Value!).ToList(), acted, null, null,
                    unmet is null ? null : $"item {unmet.Declared.Name} is {unmet.State}: {unmet.Reasons[0]}", []);
            }

            RecordEnvelope? findings = null;
            RecordEnvelope? stepReview = null;
            bool failed = false;
            if (step.Kind == "review")
            {
                StepInstance? reviewed = step.Inputs.Where(i => i.Step is not null).Select(i => Producer(i, item)).FirstOrDefault();
                RecordEnvelope? subject = reviewed?.Result;
                stepReview = subject is null ? null : Passing(subject, AuthorsOf(reviewed!.Ref), flow.Role(step.Role)?.Holder == "person", Reviewers(step, assignments));
            }
            else if (step.Kind == "work" && result is not null)
            {
                RecordEnvelope? latest = LatestReview(result, authors, Judges(step, item));
                findings = latest is not null && EstateModel.BodyString(latest, "outcome") == "findings" ? latest : null;
                failed = latest is not null && EstateModel.BodyString(latest, "outcome") == "fail";
            }

            List<ItemState> items = step.Outputs.Select(o => Judge(step, o, result, done, assignments, reviews, authors, stepReview)).ToList();
            List<Output> outputs = items.Where(i => i.Value is not null && i.State != "off").Select(i => i.Value!).ToList();
            ItemState? open = items.FirstOrDefault(i => !i.Satisfied && i.State != "off");
            string? pending = open is null ? null : $"item {open.Declared.Name} is {open.State}: {open.Reasons[0]}";
            bool closed = doneMet && open is null;
            List<PendingReview> waiting = Pending(step, items, reviews, authors);
            if (step.Kind == "review")
            {
                return new Closing(closed && stepReview is not null, outputs, items, stepReview, null, stepReview is null ? null : pending, []);
            }

            if (step.Kind != "work")
            {
                return new Closing(closed, outputs, items, null, null, pending, waiting);
            }

            // A result naming effects whose outcome is not known closes nothing until they are reconciled (design/flow.md § 7).
            bool completed = result is not null && EstateModel.BodyString(result, "outcome") == "completed" && findings is null && !failed && !TJson.Strings(result.Body, "unresolvedEffects").Any();
            if (!completed || !closed || step.Outputs.Count > 0)
            {
                return new Closing(completed && closed, outputs, items, null, findings, completed ? pending : null, completed ? waiting : []);
            }

            FlowReview required = ReviewOf(step, null);
            if (required.Independence == "none")
            {
                return new Closing(true, outputs, items, null, null, null, []);
            }

            RecordEnvelope? review = Reviewed([(result!, result!.ComputedHash)], authors, result.By, required, reviews, null, out _, out _);
            if (review is not null)
            {
                return new Closing(true, outputs, items, review, null, null, []);
            }

            string role = required.Role ?? Roles.Reviewer;
            return new Closing(false, outputs, items, null, null, $"its result awaits {Describe(required)} before it is handed on: a review of result {result.Id} with outcome pass",
                [new PendingReview([], required with { Role = role }, role, result, authors, Carrying(reviews, result, []))]);
        }

        /// <summary>
        /// The reviews before hand-off a step instance waits on, for routing: each item that exists, holds its provenance and evidence, and
        /// awaits its review at its exact hash, grouped by the subject that carries it and its one review requirement.
        /// </summary>
        private static List<PendingReview> Pending(FlowStep step, List<ItemState> items, List<RecordEnvelope> reviews, IReadOnlySet<string> authors)
        {
            // Only a work step's review is routed as an assignment; another kind's item is reviewed by whoever carries it.
            if (step.Kind != "work" || step.Reserved is not null)
            {
                return [];
            }

            var pending = new List<PendingReview>();
            foreach (IGrouping<(string Subject, string Independence, string Role), ItemState> group in items
                .Where(i => i.State is "in-review" or "stale" && i.Value is not null && i.Requirement is { Independence: not "none" } && !i.Reasons.Any(r => r.StartsWith("review ", StringComparison.Ordinal)))
                .GroupBy(i => (i.Value!.Carrier.Id, i.Requirement!.Independence, i.Requirement.Role ?? Roles.Reviewer)))
            {
                RecordEnvelope subject = group.First().Value!.Carrier;
                List<string> names = group.Select(i => i.Declared.Name).ToList();
                pending.Add(new PendingReview(names, group.First().Requirement! with { Role = group.Key.Role }, group.Key.Role, subject, authors, Carrying(reviews, subject, names)));
            }

            return pending;
        }

        /// <summary>The review assignments that carry one review: of this exact subject and these items.</summary>
        private static List<RecordEnvelope> Carrying(List<RecordEnvelope> reviews, RecordEnvelope subject, List<string> items) =>
            reviews.Where(a => FlowRuns.ReviewOf(a) is FlowRuns.ReviewRef carried && carried.Subject.Id == subject.Id && carried.Subject.Hash == subject.ComputedHash
                && carried.Items.Order(StringComparer.Ordinal).SequenceEqual(items.Order(StringComparer.Ordinal), StringComparer.Ordinal)).ToList();

        /// <summary>
        /// One item's state (design/flow.md § 5): off when an extension or configuration turns it off; missing until it exists at an
        /// exact hash and is of its kind; unproven while the record that produced it does not show the declared provenance; unverified
        /// while a named check does not pass at its exact hash; and its review, the step's when it declares none, recorded at that hash
        /// by a principal of the reviewer role with the declared independence: in review until one passes, stale when only an earlier
        /// version passed, satisfied once one passes. With <paramref name="on"/>, an item configured off is judged as it would be on.
        /// </summary>
        private ItemState Judge(FlowStep step, FlowOutput output, RecordEnvelope? result, List<Check> done, List<RecordEnvelope> assignments, List<RecordEnvelope> reviews, IReadOnlySet<string> authors, RecordEnvelope? stepReview, bool on = false)
        {
            if (!on && configuration.ItemsOff.TryGetValue(step.Key + "." + output.Name, out string? off))
            {
                return new ItemState(output, "off", [off], null, null, null, []);
            }

            Output? value;
            string? missing;
            if (step.Kind == "review")
            {
                (value, missing) = stepReview is null
                    ? (null, $"no review of the exact result it reviews passes, by a principal of the {step.Role} role other than its author")
                    : (new Output(output.Name, output.Kind, stepReview, stepReview.ComputedHash, null), (string?)null);
            }
            else
            {
                (value, missing) = Resolve(step, output, result, done);
            }

            FlowReview? requirement = step.Kind == "review" ? null : ReviewOf(step, output);
            if (value is null)
            {
                return new ItemState(output, "missing", [missing!], null, null, null, []) { Requirement = requirement };
            }

            string producer = output.Kind == "decision" ? EstateModel.BodyString(value.Carrier, "decidedBy") ?? value.Carrier.By : value.Carrier.By;
            var reasons = new List<string>();
            string? state = null;
            List<string> unproven = Provenance(step, output, value, producer, assignments);
            if (unproven.Count > 0)
            {
                state = "unproven";
                reasons.AddRange(unproven);
            }

            // The versions of the item: for a file, every result of the step that carries it at the same hash; for a record, itself.
            List<(RecordEnvelope Subject, string Hash)> versions = output.Kind == "file"
                ? Results(assignments).Where(r => FileHash(r, output.Name) == value.Hash).Select(r => (r, r.ComputedHash)).ToList()
                : [(value.Carrier, value.Hash)];
            var evidence = new List<RecordEnvelope>();
            foreach (FlowEvidence declared in output.Evidence)
            {
                RecordEnvelope? verified = model.Current("verification").Where(v => v.Subject is not null && versions.Any(x => x.Subject.Id == v.Subject.Id && x.Hash == v.Subject.Hash)
                        && EstateModel.BodyString(v, "outcome") == "passed" && EstateModel.BodyString(v, "method") == declared.Method
                        && (declared.Command is null || EstateModel.BodyString(v, "command") == declared.Command)
                        && (declared.Role is null || EstateModel.BodyString(v, "role") == declared.Role)
                        && !(EstateModel.BodyString(v, "expires") is string expires && string.CompareOrdinal(expires, Time(at)) <= 0))
                    .OrderBy(v => v.At, StringComparer.Ordinal).ThenBy(v => v.Id, StringComparer.Ordinal).LastOrDefault();
                if (verified is null)
                {
                    state ??= "unverified";
                    reasons.Add($"its evidence {declared.Name} has no passing verification by {declared.Method}{(declared.Command is null ? string.Empty : $" running {declared.Command}")}{(declared.Role is null ? string.Empty : $" in the {declared.Role} role")} at its exact hash");
                }
                else
                {
                    evidence.Add(verified);
                }
            }

            RecordEnvelope? review = null;
            if (requirement is { Independence: not "none" } required)
            {
                var producers = new HashSet<string>(authors, StringComparer.Ordinal) { producer };
                List<(RecordEnvelope Subject, string Hash)> earlier = output.Kind == "file"
                    ? Results(assignments).Where(r => FileHash(r, output.Name) is string hash && hash != value.Hash).Select(r => (r, r.ComputedHash)).ToList()
                    : model.Chain(value.Carrier).Where(id => id != value.Carrier.Id && model.ById.ContainsKey(id)).Select(id => (model.ById[id], model.ById[id].ComputedHash)).ToList();
                review = Reviewed(versions, producers, producer, required, reviews, output.Name, out RecordEnvelope? sentBack, out _);
                RecordEnvelope? before = review is null ? Reviewed(earlier, producers, producer, required, reviews, output.Name, out _, out _) : null;
                if (review is null)
                {
                    state ??= sentBack is null && before is not null ? "stale" : "in-review";
                    reasons.Add(sentBack is not null ? $"review {sentBack.Id} found what to change in it"
                        : before is not null ? $"it changed after review {before.Id} passed an earlier version, and awaits {Describe(required)} at its exact hash"
                        : $"it awaits {Describe(required)} at its exact hash");
                }
            }

            return new ItemState(output, state ?? "satisfied", reasons, value, producer, review, evidence) { Requirement = requirement };
        }

        /// <summary>
        /// Why an item's provenance does not hold: its producer is not the declared principal, of the declared holder kind or named in the
        /// declared role; or the record that produced it does not show the declared inputs by hash, provider, tool or settings, as a
        /// result's or an operation's provenance records them, and else its assignment's pins and the run that carried it.
        /// </summary>
        private List<string> Provenance(FlowStep step, FlowOutput output, Output value, string producer, List<RecordEnvelope> assignments)
        {
            var reasons = new List<string>();
            bool person = GoalRules.IsPerson(model, producer);
            if (output.Kind is "attestation" or "decision" && !person)
            {
                reasons.Add($"a{(output.Kind == "attestation" ? "n attestation" : " decision")} is a person's, and {Routing.NameOf(model, producer)} is not a person");
            }

            if (output.Provenance is not FlowProvenance provenance)
            {
                return reasons;
            }

            if (provenance.Principal is string principal)
            {
                if (model.CurrentPrincipal(principal) is not RecordEnvelope named)
                {
                    reasons.Add($"it is to be produced by {principal}, which is not a principal of this estate");
                }
                else if (model.Chain(named)[0] != producer && named.Id != producer && principal != producer)
                {
                    reasons.Add($"it is to be produced by {Routing.NameOf(model, principal)}, and {Routing.NameOf(model, producer)} produced it");
                }
            }

            if (provenance.Holder is "person" && !person || provenance.Holder is "agent" && (model.CurrentPrincipal(producer) is not RecordEnvelope who || EstateModel.BodyString(who, "kind") != "agent"))
            {
                reasons.Add($"it is to be produced by {(provenance.Holder == "person" ? "a person" : "an agent")}, and {Routing.NameOf(model, producer)} produced it");
            }

            if (provenance.Role is string role && !Routing.Principals(model, goal, role).Principals.Contains(producer, StringComparer.Ordinal)
                && !(role == step.Role && assignments.Any(a => EstateModel.BodyString(a, "contributor") == producer)))
            {
                reasons.Add($"it is to be produced in the {role} role, and {Routing.NameOf(model, producer)} is not named in it");
            }

            // The record that produced it: a file's result, or a record item's own record, a result or an operation recording its provenance.
            JsonElement recorded = TJson.Object(value.Carrier.Body, "provenance");
            RecordEnvelope? assignment = output.Kind == "file" && WorkView.AttemptOfResult(model, value.Carrier) is RecordEnvelope attempt ? WorkView.AssignmentOfAttempt(model, attempt) : null;
            foreach (string input in provenance.Inputs)
            {
                if (!TJson.Array(recorded, "inputs").Any(p => TJson.Text(p, "name") == input)
                    && (assignment is null || !TJson.Array(TJson.Object(assignment.Body, "step"), "inputs").Any(p => TJson.Text(p, "name") == input)))
                {
                    reasons.Add($"it is to come from input {input}, and the record that produced it pins no hash of it");
                }
            }

            AgentRuns.Run? run = null;
            if (assignment is not null && (provenance.Provider is not null || provenance.Tool is not null || provenance.Settings.ValueKind == JsonValueKind.Object))
            {
                IReadOnlyList<string> chain = model.Chain(model.Latest(assignment));
                run = AgentRuns.All(model).Where(r => r.Assignment is not null && chain.Contains(r.Assignment) && r.Intent.AtTime <= value.Carrier.AtTime)
                    .OrderBy(r => r.Intent.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).LastOrDefault();
            }

            JsonElement requested = run is null ? default : TJson.Object(TJson.Object(run.Intent.Body, "execution"), "requested");
            var wanted = new List<(string Name, string Value, string? Recorded)>();
            if (provenance.Provider is string provider)
            {
                wanted.Add(("provider", provider, TJson.Text(recorded, "provider") ?? (value.Carrier.Type == "operation" ? EstateModel.BodyString(value.Carrier, "provider") : null) ?? TJson.Text(requested, "provider")));
            }

            if (provenance.Tool is string tool)
            {
                wanted.Add(("tool", tool, TJson.Text(recorded, "tool") ?? run?.Launcher));
            }

            if (provenance.Settings.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty setting in provenance.Settings.EnumerateObject())
                {
                    wanted.Add(("setting " + setting.Name, setting.Value.GetString()!, TJson.Text(TJson.Object(recorded, "settings"), setting.Name) ?? TJson.Text(requested, setting.Name)));
                }
            }

            foreach ((string name, string expected, string? actual) in wanted.Where(w => w.Recorded != w.Value))
            {
                reasons.Add(actual is null
                    ? $"it is to be produced with {name} {expected}, and the record that produced it shows none"
                    : $"it is to be produced with {name} {expected}, and the record that produced it shows {actual}");
            }

            return reasons;
        }

        /// <summary>
        /// The latest review that passes one of an item's versions at its exact hash under its requirement, by a principal it admits; and
        /// the latest such review of them that found what to change, when it is later than every pass.
        /// </summary>
        private RecordEnvelope? Reviewed(List<(RecordEnvelope Subject, string Hash)> versions, IReadOnlySet<string> producers, string producer, FlowReview required, List<RecordEnvelope> reviews, string? item, out RecordEnvelope? sentBack, out RecordEnvelope? latest)
        {
            Func<RecordEnvelope, bool> admits = Admits(required, reviews, item, versions, new HashSet<string>(producers, StringComparer.Ordinal) { producer });
            List<RecordEnvelope> qualifying = model.Current("review")
                .Where(r => r.Subject is not null && versions.Any(v => v.Subject.Id == r.Subject.Id && v.Hash == r.Subject.Hash) && Qualifies(r.By, producers, producer, required) && admits(r))
                .OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();
            latest = qualifying.LastOrDefault();
            sentBack = latest is not null && EstateModel.BodyString(latest, "outcome") is "findings" or "fail" ? latest : null;
            return latest is not null && EstateModel.BodyString(latest, "outcome") == "pass" ? latest : null;
        }

        /// <summary>True when the flow marks a role a person's, so that only a person carries its steps and its reviews.</summary>
        private bool PersonHeld(string role) => flow.Role(role)?.Holder == "person";

        /// <summary>
        /// Whether a reviewer meets an independence: self admits anyone, the author's own check; independent another principal than the
        /// producers; person a person among them; other-harness an agent on another harness than the producer's. A review in a role the
        /// flow marks a person's is never an agent's.
        /// </summary>
        private bool Qualifies(string reviewer, IReadOnlySet<string> producers, string producer, FlowReview required) =>
            ReviewerQualifies(model, flow, reviewer, producers as HashSet<string> ?? new HashSet<string>(producers, StringComparer.Ordinal), producer, required);

        private static string Describe(FlowReview review) => review.Independence switch
        {
            "self" => "the author's own review, labeled self",
            "person" => "a person's review",
            "other-harness" => "an independent review on another harness",
            _ => "an independent review",
        } + (review.Role is null ? string.Empty : $" in the {review.Role} role");

        /// <summary>Every current result of a step's assignments, oldest first.</summary>
        private List<RecordEnvelope> Results(List<RecordEnvelope> assignments) =>
            assignments.SelectMany(a => WorkView.AttemptsOf(model, a)).Select(a => WorkView.ResultOf(model, a)).OfType<RecordEnvelope>()
                .Where(r => EstateModel.BodyString(r, "outcome") == "completed").OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();

        private static string? FileHash(RecordEnvelope result, string name) =>
            TJson.Text(TJson.Array(result.Body, "outputs").FirstOrDefault(o => TJson.Text(o, "name") == name), "hash");

        /// <summary>
        /// One declared item as it exists now, at an exact hash and of its kind, or why it does not: a file by name and hash among a work
        /// step's completed result's outputs, of its declared media type; any other kind, the newest record of its type (and record kind)
        /// the done predicates count: an observation an operation observed to succeed or an observation record, a verification that
        /// passed, a decision, an attestation or a record of its declared type.
        /// </summary>
        private (Output? Output, string? Missing) Resolve(FlowStep step, FlowOutput output, RecordEnvelope? result, List<Check> done)
        {
            if (output.Kind == "file")
            {
                JsonElement named = result is null || EstateModel.BodyString(result, "outcome") != "completed" ? default : TJson.Array(result.Body, "outputs").FirstOrDefault(o => TJson.Text(o, "name") == output.Name);
                string? hash = TJson.Text(named, "hash");
                string? media = TJson.Text(named, "mediaType");
                return hash is not null && (output.MediaType is null || media == output.MediaType)
                    ? (new Output(output.Name, "file", result!, hash, media), null)
                    : (null, hash is null ? $"its result names no output {output.Name}" : $"its output {output.Name} is {media ?? "of no stated media type"}, not {output.MediaType}");
            }

            string[] types = (output.Counts ?? string.Empty).Split('|');
            RecordEnvelope? record = done.SelectMany(d => Matches(d, Admit(step)))
                .Where(r => types.Contains(r.Type, StringComparer.Ordinal) && (output.RecordKind is null || EstateModel.BodyString(r, "kind") == output.RecordKind))
                .OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).LastOrDefault();
            if (record is not null && output.Kind == "verification" && EstateModel.BodyString(record, "outcome") != "passed")
            {
                return (null, $"verification {record.Id} is {EstateModel.BodyString(record, "outcome")}, not passed");
            }

            if (record is not null && output.Kind == "observation" && record.Type == "operation" && EstateModel.BodyString(record, "status") != "observed-success")
            {
                return (null, $"operation {record.Id} is {EstateModel.BodyString(record, "status")}, not observed to succeed");
            }

            if (record is null && step.Reserved is not null && done.SelectMany(d => Matches(d, null))
                .Where(r => types.Contains(r.Type, StringComparer.Ordinal)).Select(r => r.Id).Distinct(StringComparer.Ordinal).ToList() is { Count: > 0 } refused)
            {
                return (null, $"no {string.Join(" or ", types)} record of the operator's act its done predicates count is its item {output.Name}; {string.Join(", ", refused)}, recorded by a principal who does not hold the act, does not count");
            }

            return record is null
                ? (null, $"no {string.Join(" or ", types)} record its done predicates count is its item {output.Name}")
                : (new Output(output.Name, output.Kind, record, record.ComputedHash, null), null);
        }

        /// <summary>The role's principal from the records, as the roster names it, skipping an agent in a role the flow marks person; and in words.</summary>
        private (string? Principal, string Reason) ByRole(FlowStep step)
        {
            (IReadOnlyList<string> principals, Routing.Source source) = Routing.Principals(model, goal, step.Role);
            // From 0.9.4 (PROC-19) a decision the flow requires of a person, or one never delegated, reaches only a person.
            bool person = flow.Role(step.Role)?.Holder == "person" || step.Transition is { PersonOnly: true };
            string? first = principals.FirstOrDefault(p => model.CurrentPrincipal(p) is not null && (!person || GoalRules.IsPerson(model, p)));
            if (first is null)
            {
                return (null, $"no principal of the {step.Role} role is named{(person ? ", a person's role," : string.Empty)} by {source.Description}: the sponsor names one in the roster or the goal's roles");
            }

            return GoalRules.IsPerson(model, first)
                ? (first, $"a person holds the {step.Role} role: {Routing.NameOf(model, first)}, from {source.Description}")
                : (first, $"routed by the {step.Role} role to {Routing.NameOf(model, first)}, from {source.Description}");
        }

        /// <summary>
        /// The steps an instance waits on: those it names or the step before it, through any that are off, and the producers of its inputs;
        /// each step that is off and passed through on the way is added to <paramref name="passed"/> when it is given.
        /// </summary>
        private IEnumerable<StepInstance> Dependencies(FlowStep step, string? item, List<StepInstance>? passed = null)
        {
            var seen = new HashSet<FlowRuns.StepRef>();
            foreach (StepInstance wait in step.After.SelectMany(key => Through(key, step.Each, item, seen, passed)))
            {
                yield return wait;
            }

            foreach (FlowInput input in step.Inputs.Where(i => i.Step is not null))
            {
                if (Producer(input, item) is StepInstance producer && seen.Add(producer.Ref))
                {
                    yield return producer;
                }
            }

            if (TimingOf(step).Waited is string from)
            {
                foreach (StepInstance wait in Through(from, step.Each, item, seen, passed))
                {
                    yield return wait;
                }
            }
        }

        private IEnumerable<StepInstance> Through(string key, string? each, string? item, HashSet<FlowRuns.StepRef> seen, List<StepInstance>? passed)
        {
            FlowStep? waited = flow.Step(key);
            if (waited is null)
            {
                yield break;
            }

            IEnumerable<StepInstance> instances = waited.Each is not null && waited.Each == each
                ? derived.Values.Where(d => d.Step.Key == key && d.Instance == item)
                : derived.Values.Where(d => d.Step.Key == key);
            foreach (StepInstance instance in instances.ToList())
            {
                if (instance.State == "off")
                {
                    passed?.Add(instance);
                    foreach (StepInstance earlier in waited.After.SelectMany(k => Through(k, waited.Each, instance.Instance, seen, passed)))
                    {
                        yield return earlier;
                    }
                }
                else if (seen.Add(instance.Ref))
                {
                    yield return instance;
                }
            }
        }

        /// <summary>The instance of an input's producing step: the same item for a step that runs over the same list, or its one instance.</summary>
        private StepInstance? Producer(FlowInput input, string? item) => input.Step is null ? null : InstanceOf(input.Step, item);

        /// <summary>
        /// When a reserved step was asked: the time the run took its current shape (<see cref="ShapedAt"/>), or the latest time a step it
        /// waits on was done, whichever is later; the latest time there is when one of them is not done or off, or is done at no time the
        /// records give, so that no close answers an ask not yet made. From 0.9.4 (FIX-144) it is no earlier than any optional step it
        /// waits on, directly or through steps that are off, was skipped (<see cref="StepInstance.SkippedAt"/>): until then the step
        /// waited on that one, so a close made while it waited answers nothing.
        /// </summary>
        private DateTimeOffset AskedSince(FlowStep step, string? item)
        {
            DateTimeOffset since = ShapedAt();
            var passed = new List<StepInstance>();
            foreach (StepInstance wait in Dependencies(step, item, passed))
            {
                if (wait.State == "off")
                {
                    passed.Add(wait);
                    continue;
                }

                if (wait.State != "done" || wait.DoneAt is not DateTimeOffset done)
                {
                    return DateTimeOffset.MaxValue;
                }

                if (done > since)
                {
                    since = done;
                }
            }

            foreach (StepInstance skipped in passed)
            {
                if (skipped.SkippedAt is DateTimeOffset when && when > since)
                {
                    since = when;
                }
            }

            return since;
        }

        /// <summary>
        /// The time of the oldest goal revision since which the run's flow pin, subject and options are unchanged: a revision that only
        /// grants more budget or changes the objective asks no reserved step again, while one that changes the version asks each anew.
        /// From 0.9.4 (FIX-142) a revision that only turns optional steps or optional items off asks nothing again either: what it leaves
        /// in the run keeps its command, so the operator's closes already recorded keep answering the same asks. A step that waited on a
        /// step such a revision turns off is asked only from that revision (FIX-144, <see cref="TurnedOff"/>), and one that waited on a
        /// step whose item such a revision turns off likewise (FIX-146, <see cref="ItemsTurnedOff"/>). From 0.9.4 (FIX-146) a revision
        /// that changes until asks each step anew, and the configurations compared are those resolved at each revision's activation.
        /// </summary>
        private DateTimeOffset ShapedAt() => Shape()[0].AtTime;

        /// <summary>The goal revisions since the run took its current shape (<see cref="ShapedAt"/>), oldest first, the current revision last.</summary>
        private IReadOnlyList<RecordEnvelope> Shape()
        {
            if (shape is not null)
            {
                return shape;
            }

            var since = new List<RecordEnvelope> { goal };
            IReadOnlyList<string> chain = model.Chain(goal);
            for (int i = chain.Count - 2; i >= 0 && model.ById.TryGetValue(chain[i], out RecordEnvelope? earlier) && earlier.Type == goal.Type && SameAsks(earlier); i--)
            {
                since.Insert(0, earlier);
            }

            return shape = since;
        }

        /// <summary>
        /// When an optional step the run's configuration turns off was skipped in the run's current shape (from 0.9.4, FIX-144): the time
        /// of the goal revision since which every revision turns it off, or, when it was done or skipped by the operator's dismissal before
        /// that revision, that earlier time, since the steps after it were asked from then; null when every revision since the run took its
        /// shape turns it off, so that it never held the steps after it in this shape.
        /// </summary>
        private DateTimeOffset? TurnedOff(FlowStep step, string? item)
        {
            if (OffSince(c => c.Off.ContainsKey(step.Key)) is not RecordEnvelope revision)
            {
                return null;
            }

            // Before that revision the step was part of the run: derived as it would be in it, it was done, or skipped, at a time the
            // records give, or it held the steps after it until the revision.
            DateTimeOffset turned = revision.AtTime;
            StepInstance running = Running(step, item);
            DateTimeOffset? settled = running.State switch
            {
                "done" => running.DoneAt,
                "off" => running.SkippedAt,
                _ => null,
            };
            return settled is DateTimeOffset earlier && earlier < turned ? earlier : turned;
        }

        /// <summary>
        /// The goal revision of the run's current shape since which every revision's configuration holds a condition, such as a step or an
        /// item off, when an earlier revision of the shape did not; null when every revision since the run took its shape holds it.
        /// </summary>
        private RecordEnvelope? OffSince(Func<FlowRuns.Configuration, bool> off)
        {
            IReadOnlyList<RecordEnvelope> revisions = Shape();
            int first = revisions.Count - 1;
            while (first > 0 && off(ConfigurationOf(revisions[first - 1])))
            {
                first--;
            }

            return first == 0 ? null : revisions[first];
        }

        /// <summary>
        /// From 0.9.4 (FIX-146): when a step done now settled for the steps after it, given that a goal revision of the run's current shape
        /// turned one of its optional items off, as a step turned off settles them (<see cref="TurnedOff"/>): for each such item, the
        /// revision since which every revision turns it off, or, when the item was satisfied before that revision, that earlier time, the
        /// latest of them with why; null when no revision of the shape turned an item of the step off. <paramref name="judge"/> judges an
        /// item as it would be with the item on.
        /// </summary>
        private (DateTimeOffset At, string Why)? ItemsTurnedOff(FlowStep step, Func<FlowOutput, ItemState> judge)
        {
            (DateTimeOffset At, string Why)? latest = null;
            foreach (FlowOutput output in step.Outputs.Where(o => !o.Required && configuration.ItemsOff.ContainsKey(step.Key + "." + o.Name)))
            {
                string key = step.Key + "." + output.Name;
                if (OffSince(c => c.ItemsOff.ContainsKey(key)) is not RecordEnvelope revision)
                {
                    continue;
                }

                // Before that revision the item was part of the step: satisfied at a time the records give, it settled the step then; else
                // the step was not done until the revision turned the item off.
                ItemState on = judge(output);
                DateTimeOffset? satisfied = on.Satisfied
                    ? new[] { on.Value?.Carrier, on.Review }.Concat(on.Evidence).OfType<RecordEnvelope>().Select(r => (DateTimeOffset?)r.AtTime).Max()
                    : null;
                (DateTimeOffset At, string Why) settled = satisfied is DateTimeOffset earlier && earlier < revision.AtTime
                    ? (earlier, $"its optional item {output.Name}, which goal revision {revision.Id} turned off, was satisfied at {Time(earlier)}")
                    : (revision.AtTime, $"it counts as done from {Time(revision.AtTime)}, when goal revision {revision.Id} turned its optional item {output.Name} off, so the steps after it are asked from then");
                if (latest is null || settled.At > latest.Value.At)
                {
                    latest = settled;
                }
            }

            return latest;
        }

        /// <summary>The run's configuration under a goal revision of its current shape: the current one's, or the earlier revision's own.</summary>
        private FlowRuns.Configuration ConfigurationOf(RecordEnvelope revision)
        {
            if (revision.Id == goal.Id)
            {
                return configuration;
            }

            if (!configured.TryGetValue(revision.Id, out FlowRuns.Configuration? earlier))
            {
                earlier = FlowRuns.Configure(model, revision, flow);
                configured[revision.Id] = earlier;
            }

            return earlier;
        }

        /// <summary>
        /// True when an earlier goal revision gives the run the asks the current one does: the same flow pin and subject, the same until
        /// step, and a configuration that is the same in effect but for optional steps or items the current revision turns off. From
        /// 0.9.4 (FIX-146) a revision that changes until asks every step again, and each revision's configuration is compared as it was
        /// resolved at its activation, so template defaults a revision takes in are compared even when the goal's own options are unchanged.
        /// </summary>
        private bool SameAsks(RecordEnvelope earlier)
        {
            JsonElement now = FlowRuns.Plan(goal);
            JsonElement then = FlowRuns.Plan(earlier);
            if (Member(now, "pin") != Member(then, "pin") || Member(now, "subject") != Member(then, "subject") || TJson.Text(now, "until") != TJson.Text(then, "until"))
            {
                return false;
            }

            FlowRuns.Configuration before = ConfigurationOf(earlier);
            return configuration.Values.Values.All(setting => before.Value(setting.Option) == setting.Value
                || (setting.Value == "off" && (setting.Option.StartsWith(FlowContract.StepOption, StringComparison.Ordinal) || setting.Option.StartsWith(FlowContract.ItemOption, StringComparison.Ordinal))))
                && before.Values.Keys.All(configuration.Values.ContainsKey);
        }

        /// <summary>A member of a goal revision's plan.flow, its pin, subject or options, as canonical JSON; "-" when it has none.</summary>
        private static string Member(JsonElement plan, string name) =>
            TJson.Object(plan, name) is { ValueKind: JsonValueKind.Object } value ? CanonicalJson.Serialize(value) : "-";

        /// <summary>A step's inputs as they are handed on now, by the records that carry them and their exact hashes, for its command before the step is derived.</summary>
        private List<Input> EarlyInputs(FlowStep step, string? item) => step.Inputs.Select(input =>
        {
            if (input.From == "subject")
            {
                RecordEnvelope? record = Carrier(input, item);
                return new Input(input.Name, "subject", "subject " + input.Field, record, record?.ComputedHash, null, null);
            }

            StepInstance? producer = Producer(input, item);
            Output? now = producer?.Outputs.FirstOrDefault(o => o.Name == input.Output);
            return new Input(input.Name, "step", input.Step + " output " + input.Output, now?.Carrier, now?.Hash, null, null)
            {
                Projection = input.Projection,
                Projected = now is null ? null : FlowProjections.Of(input, producer, now.Carrier),
            };
        }).ToList();

        /// <summary>The record that carries an input now: the subject field's record, or the producing step instance's output.</summary>
        private RecordEnvelope? Carrier(FlowInput input, string? item) => input.From == "subject"
            ? FlowRuns.SubjectInput(model, goal, input)
            : Producer(input, item)?.Outputs.FirstOrDefault(o => o.Name == input.Output)?.Carrier;

        private StepInstance? InstanceOf(string key, string? item) =>
            derived.GetValueOrDefault(new FlowRuns.StepRef(key, flow.Step(key)?.Each is null ? null : item));

        /// <summary>
        /// The step's inputs now, against the pins of its holding assignment's brief; a step done without an assignment used its inputs
        /// as they stood when it was done, so an input carried by a later record changed after use.
        /// </summary>
        private List<Input> Inputs(FlowStep step, string? item, RecordEnvelope? holder, DateTimeOffset? usedAt)
        {
            Dictionary<string, RecordReference> pins = holder is null ? [] : TJson.Array(TJson.Object(holder.Body, "step"), "inputs")
                .Where(i => TJson.Text(i, "name") is not null && TJson.Text(i, "type") is not null && TJson.Text(i, "id") is not null)
                .GroupBy(i => TJson.Text(i, "name")!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => new RecordReference(TJson.Text(g.First(), "type")!, TJson.Text(g.First(), "id")!, TJson.Text(g.First(), "hash")), StringComparer.Ordinal);
            var inputs = new List<Input>();
            JsonElement subject = TJson.Object(FlowRuns.Plan(goal), "subject");
            foreach (FlowInput input in step.Inputs)
            {
                RecordReference? pinned = pins.GetValueOrDefault(input.Name);
                if (input.From == "subject")
                {
                    JsonElement bound = TJson.Object(subject, input.Field!);
                    RecordEnvelope? record = TJson.Text(bound, "id") is string id && model.ById.TryGetValue(id, out RecordEnvelope? found) ? found : null;
                    inputs.Add(new Input(input.Name, "subject", "subject " + input.Field, record, record?.ComputedHash, pinned, null));
                    continue;
                }

                StepInstance? producer = Producer(input, item);
                Output? now = producer?.Outputs.FirstOrDefault(o => o.Name == input.Output);
                string source = $"{producer?.Name ?? input.Step} output {input.Output}";
                string? change = null;
                if (now is not null && pinned is not null)
                {
                    string? before = now.Kind == "file" && model.ById.TryGetValue(pinned.Id, out RecordEnvelope? carrier)
                        ? TJson.Text(TJson.Array(carrier.Body, "outputs").FirstOrDefault(o => TJson.Text(o, "name") == input.Output), "hash")
                        : pinned.Hash;
                    if (now.Kind == "file" ? before != now.Hash : (pinned.Id != now.Carrier.Id || pinned.Hash != now.Hash) && Published(now.Carrier)?.Id != pinned.Id)
                    {
                        change = $"its input {input.Name} changed after use: its brief pinned {pinned.Type} {pinned.Id}{(before is null ? string.Empty : " at " + before)}, and {source} is now {now.Hash} in {now.Carrier.Type} {now.Carrier.Id}";
                    }
                }
                else if (now is not null && pinned is null && holder is not null && now.Carrier.AtTime > holder.AtTime && !(Published(now.Carrier)?.AtTime <= holder.AtTime))
                {
                    // An assignment made without a pin of the input cannot have used an output recorded after it.
                    change = $"its input {input.Name} changed after use: {source} is now {now.Carrier.Type} {now.Carrier.Id} of {now.Carrier.At}, after assignment {holder.Id}, which pins no input {input.Name}, was made";
                }
                else if (now is not null && usedAt is DateTimeOffset used && now.Carrier.AtTime > used && !(Published(now.Carrier)?.AtTime <= used))
                {
                    change = $"its input {input.Name} changed after use: {source} is now {now.Carrier.Type} {now.Carrier.Id} of {now.Carrier.At}, after the step was done at {Time(used)}";
                }

                inputs.Add(new Input(input.Name, "step", source, now?.Carrier, now?.Hash, pinned, change)
                {
                    Projection = input.Projection,
                    Projected = now is null ? null : FlowProjections.Of(input, producer, now.Carrier),
                });
            }

            return inputs;
        }

        /// <summary>
        /// The candidate a release record publishes, when it is the publication of its direct predecessor (ReleaseType.IsPublicationOf):
        /// it differs from the candidate only in its status, publication time and address, and an acceptance of the candidate applies to it
        /// by design, so it is no change of an input a step used as the candidate. Null for any other record.
        /// </summary>
        private RecordEnvelope? Published(RecordEnvelope carrier) =>
            carrier.Type == "release" && carrier.Supersedes is string previous && model.ById.TryGetValue(previous, out RecordEnvelope? candidate) && ReleaseType.IsPublicationOf(model, candidate, carrier)
                ? candidate : null;

        /// <summary>The review an item takes, as <see cref="FlowRuns.ReviewRequirement"/> derives it for this run's configuration.</summary>
        private FlowReview ReviewOf(FlowStep step, FlowOutput? output) => FlowRuns.ReviewRequirement(flow, configuration, step, output);

        /// <summary>
        /// The latest current review of a result by a principal other than its authors, at any revision of it, among the admitted reviewers
        /// when they are given; null when there is none.
        /// </summary>
        private RecordEnvelope? LatestReview(RecordEnvelope result, IReadOnlySet<string> authors, Func<RecordEnvelope, bool>? admitted = null)
        {
            IReadOnlyList<string> chain = model.Chain(model.Latest(result));
            return model.Current("review").Where(r => r.Subject is not null && chain.Contains(r.Subject.Id) && !authors.Contains(r.By) && r.By != result.By
                    && (admitted is null || admitted(r)))
                .OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).LastOrDefault();
        }

        /// <summary>
        /// Who may carry a review step's review: a principal its role names, through the goal's roles or the roster, or a contributor of
        /// the review step's own assignments.
        /// </summary>
        private HashSet<string> Reviewers(FlowStep step, List<RecordEnvelope> assignments)
        {
            var reviewers = Routing.Principals(model, goal, step.Role).Principals.ToHashSet(StringComparer.Ordinal);
            reviewers.UnionWith(assignments.Select(a => EstateModel.BodyString(a, "contributor")).OfType<string>());
            return reviewers;
        }

        /// <summary>
        /// The latest independent review of a result by an admitted reviewer when it passes the result's exact hash, by a person when one
        /// is required; else null.
        /// </summary>
        private RecordEnvelope? Passing(RecordEnvelope result, IReadOnlySet<string> authors, bool person, IReadOnlySet<string> admitted)
        {
            Func<string, bool> admits = admitted.Contains;
            RecordEnvelope? latest = LatestReview(result, authors, r => admits(r.By));
            return latest is not null && EstateModel.BodyString(latest, "outcome") == "pass" && latest.Subject?.Id == result.Id && latest.Subject.Hash == result.ComputedHash
                && (!person || GoalRules.IsPerson(model, latest.By)) ? latest : null;
        }

        private RecordEnvelope? LatestResult(RecordEnvelope assignment)
        {
            IReadOnlyList<RecordEnvelope> attempts = WorkView.AttemptsOf(model, assignment);
            return attempts.Count == 0 ? null : WorkView.ResultOf(model, attempts[^1]);
        }

        private List<string> Failing(IEnumerable<JsonElement> predicates, IReadOnlyDictionary<string, string> bindings) =>
            predicates.Select(p => GoalPredicates.EvaluatePredicate(model, FlowRuns.Bind(p, bindings))).Where(v => v.Value != "met").Select(v => $"{v.Value}: {v.Reason}").ToList();

        /// <summary>
        /// What sprang a trap, in its own words: the summary of the newest record a bounded predicate of it counts beyond its bound, such as a
        /// failed check that lists each location it found, when a principal who takes the run's steps recorded it, shown as plain text on one
        /// line; empty when the records say nothing more, or say it through anyone else.
        /// </summary>
        private string Sprung(FlowTrap trap, IReadOnlyDictionary<string, string> bindings)
        {
            foreach (JsonElement predicate in trap.Holds.Where(p => p.TryGetProperty("max", out _)))
            {
                JsonElement bound = FlowRuns.Bind(predicate, bindings);
                IReadOnlyList<RecordEnvelope> matching = GoalPredicates.Matching(model, bound);
                if (GoalPredicates.EvaluatePredicate(model, bound).Value != "met" && matching.Count > 0 && Routing.MayTakeStep(model, goal, matching[^1].By, matching[^1].AtTime)
                    && EstateModel.BodyString(matching[^1], "summary") is string summary)
                {
                    RecordEnvelope found = matching[^1];
                    return $": {found.Type} {found.Id} says: {SafeText(summary, 1000)}";
                }
            }

            return string.Empty;
        }

        /// <summary>A record's text as plain text on one line: control and format characters, such as line breaks and direction overrides, become spaces; clipped to a length.</summary>
        private static string SafeText(string text, int length)
        {
            var plain = new StringBuilder(Math.Min(text.Length, length + 3));
            foreach (char c in text)
            {
                if (plain.Length >= length)
                {
                    plain.Append("...");
                    break;
                }

                plain.Append(char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ? ' ' : c);
            }

            return plain.ToString();
        }

        private static string? Who(RecordEnvelope? holder) => holder is null ? null : EstateModel.BodyString(holder, "contributor");

        private DateTimeOffset? Activated() =>
            GoalRules.Statuses(model, goal).FirstOrDefault(s => EstateModel.BodyString(s, "status") == "active")?.AtTime;

        private static string Completed(FlowStep step, RecordEnvelope? result, RecordEnvelope? review, List<Check> done)
        {
            var parts = new List<string>();
            if (result is not null && step.Kind == "work")
            {
                parts.Add($"result {result.Id} completed");
            }

            if (review is not null)
            {
                parts.Add($"review {review.Id} passed it");
            }

            if (done.Count > 0)
            {
                parts.Add("its done predicates hold");
            }

            return parts.Count == 0 ? "done" : string.Join("; ", parts);
        }
    }

    private static string Time(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>A step's due time in words (from 0.9.4, PROC-18): when, why, its timing and zone, its deadline and a missed-time rule it took.</summary>
    public static string DueText(StepDue due)
    {
        ArgumentNullException.ThrowIfNull(due);
        var text = new StringBuilder(due.At is DateTimeOffset at ? Time(at) : "not yet known");
        text.Append(" (").Append(due.Reason).Append("); timing: ").Append(due.Timing).Append(", in ").Append(due.Zone);
        if (due.Deadline is DateTimeOffset deadline)
        {
            text.Append("; deadline ").Append(Time(deadline));
        }

        if (due.Missed is string missed)
        {
            text.Append("; missed, its rule: ").Append(missed);
        }

        return text.ToString();
    }

    /// <summary>A step's due time as JSON (from 0.9.4, PROC-18), the same on every machine for the same records and time.</summary>
    public static JsonObject DueJson(StepDue due)
    {
        ArgumentNullException.ThrowIfNull(due);
        return new JsonObject
        {
            ["at"] = due.At is DateTimeOffset at ? Time(at) : null,
            ["reason"] = due.Reason,
            ["timing"] = due.Timing,
            ["zone"] = due.Zone,
            ["deadline"] = due.Deadline is DateTimeOffset deadline ? Time(deadline) : null,
            ["missed"] = due.Missed,
        };
    }

    /// <summary>Who decided, in words (from 0.9.4, PROC-19): the rule, its default, the deadline, or the principal and whether a person or an agent.</summary>
    internal static string DeciderWords(EstateModel model, StepDecision decision) => decision.Decider switch
    {
        "rule" => "by its rule",
        "default" => "by its rule's default",
        "deadline" => "by its deadline",
        "person" => $"by {Routing.NameOf(model, decision.By)}, a person",
        "agent" => $"by {Routing.NameOf(model, decision.By)}, an agent",
        _ => "not yet",
    };

    /// <summary>
    /// A step's decision in words (from 0.9.4, PROC-19): its state and decider; for one decided, its paths, who decided and when, why,
    /// the evidence by hash, the review that let it take effect and the times a path back was taken before.
    /// </summary>
    public static string DecisionText(EstateModel model, StepDecision decision)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(decision);
        var text = new StringBuilder(decision.State).Append(", decided by ").Append(decision.Configured).Append(" in this run");
        if (decision.Paths.Count > 0)
        {
            text.Append("; path").Append(decision.Paths.Count == 1 ? " " : "s ").Append(string.Join(", ", decision.Paths)).Append(' ').Append(DeciderWords(model, decision));
            if (decision.At is DateTimeOffset at)
            {
                text.Append(" at ").Append(Time(at));
            }

            if (decision.Record is RecordEnvelope record)
            {
                text.Append(" (result ").Append(record.Id).Append(')');
            }

            if (decision.Reasons.Length > 0)
            {
                text.Append(": ").Append(decision.Reasons);
            }
        }
        else if (decision.Rule == "none")
        {
            text.Append("; the round's kind").Append(decision.Record is RecordEnvelope kind ? $" (observation {kind.Id})" : string.Empty).Append(": ").Append(decision.Reasons);
        }

        if (decision.Evidence.Count > 0)
        {
            text.Append("; ").Append(decision.Record is null ? "records read: " : "evidence: ").Append(string.Join(", ", decision.Evidence.Select(e => $"{e.Type} {e.Id}{(e.Hash is null ? string.Empty : " at " + e.Hash)}")));
        }

        if (decision.Review is RecordEnvelope review)
        {
            text.Append("; reviewed in review ").Append(review.Id);
        }

        if (decision.Taken > 0)
        {
            text.Append("; its path back taken ").Append(decision.Taken.ToString(CultureInfo.InvariantCulture)).Append(decision.Taken == 1 ? " time" : " times").Append(" before");
        }

        return text.ToString();
    }

    /// <summary>A step's decision as JSON (from 0.9.4, PROC-19), the same on every machine for the same records and time.</summary>
    public static JsonObject DecisionJson(EstateModel model, StepDecision decision)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(decision);
        return new JsonObject
        {
            ["state"] = decision.State,
            ["decider"] = decision.Configured,
            ["paths"] = new JsonArray(decision.Paths.Select(p => (JsonNode)p).ToArray()),
            ["decidedBy"] = decision.Decider,
            ["by"] = decision.By,
            ["byName"] = decision.By is null ? null : Routing.NameOf(model, decision.By),
            ["record"] = decision.Record is null ? null : new JsonObject { ["type"] = decision.Record.Type, ["id"] = decision.Record.Id, ["hash"] = decision.Record.ComputedHash },
            ["reasons"] = decision.Reasons.Length == 0 ? null : decision.Reasons,
            ["evidence"] = new JsonArray(decision.Evidence.Select(e => (JsonNode)new JsonObject { ["type"] = e.Type, ["id"] = e.Id, ["hash"] = e.Hash }).ToArray()),
            ["at"] = decision.At is DateTimeOffset at ? Time(at) : null,
            ["since"] = Time(decision.Since),
            ["review"] = decision.Review is null ? null : new JsonObject { ["type"] = decision.Review.Type, ["id"] = decision.Review.Id, ["hash"] = decision.Review.ComputedHash },
            ["taken"] = decision.Taken,
        };
    }

    /// <summary>A closed run's words after its count of steps done: who closed it, when, and how many steps it left unsettled; null for a run that is not closed.</summary>
    internal static string? Closed(Position position)
    {
        if (position.Closing is not RecordEnvelope closing)
        {
            return null;
        }

        int unsettled = position.Unsettled.Count();
        return $"; the run was closed by goal-status {closing.Id} at {Time(closing.AtTime)}, {unsettled.ToString(CultureInfo.InvariantCulture)} unsettled step{(unsettled == 1 ? string.Empty : "s")}, never done";
    }

    /// <summary>A value a command takes unquoted: letters, digits and . _ : / @ + = , -, not starting with a dash, so a bound value is never an option or a shell word.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9._:/@+=,][A-Za-z0-9._:/@+=,\-]{0,499}\z")]
    internal static partial Regex CommandValue();

    /// <summary>
    /// The run's position as text: the flow, its configuration and every step with its state and why; a record-derived document passes
    /// <paramref name="commands"/> false, and its reserved step's command is left out. Goal next includes the placed work each step waits on.
    /// </summary>
    public static string RenderText(EstateModel model, Position position, bool commands = true) => RenderText(model, position, commands, waitingWork: false);

    internal static string RenderText(EstateModel model, Position position, bool commands, bool waitingWork)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(position);
        var text = new StringBuilder();
        TemplatePin? pin = FlowRuns.Pin(position.Goal);
        if (position.Flow is null)
        {
            text.Append("Flow: ").Append(pin is null ? "none" : $"{pin.Id} {pin.Version} ({pin.Hash})").Append(", not run here: ").Append(position.Unavailable).Append('\n');
            return text.ToString();
        }

        List<StepInstance> running = position.Running.ToList();
        text.Append("Flow: ").Append(position.Flow.Pin.Id).Append(' ').Append(position.Flow.Pin.Version).Append(" (").Append(position.Flow.Pin.Hash).Append("), ")
            .Append(running.Count(s => s.State == "done").ToString(CultureInfo.InvariantCulture)).Append(" of ").Append(running.Count.ToString(CultureInfo.InvariantCulture))
            .Append(running.Count == 1 ? " step" : " steps").Append(" done").Append(Closed(position) ?? (position.Complete ? "; the run is complete, and the goal's evaluation and acceptance remain" : string.Empty)).Append('\n');
        if (position.Closing is RecordEnvelope closing)
        {
            text.Append("  Closed by ").Append(Routing.NameOf(model, closing.By)).Append(" [principal ").Append(closing.By).Append("] at ").Append(closing.At).Append(": ")
                .Append(EstateModel.BodyString(closing, "note")).Append('\n');
        }
        if (position.Configuration!.Until is string until)
        {
            text.Append("  Ends at: ").Append(until).Append('\n');
        }

        List<FlowRuns.Setting> configured = position.Configuration.Values.Values.Where(v => v.Record is not null).OrderBy(v => v.Option, StringComparer.Ordinal).ToList();
        text.Append("  Configuration: ").Append(configured.Count == 0 ? "the flow's defaults" : string.Join("; ", configured.Select(v => $"{v.Option} {v.Value}, from {v.Source}"))).Append('\n');
        foreach (FlowStep step in MissingPaths(model, position))
        {
            text.Append("  ").Append(FlowPermissions.Code).Append(" — ").Append(FlowPermissions.Message(step.Key)).Append('\n');
        }

        List<StepInstance> next = running.Where(s => s.State == "next").ToList();
        text.Append("  Next: ").Append(next.Count == 0 ? "none" : string.Join(", ", next.Select(s => s.Name))).Append('\n');
        foreach (Attention attention in position.RunAttention)
        {
            text.Append("  Required attention (").Append(attention.Kind).Append("): ").Append(attention.Summary).Append(" [").Append(attention.Trigger.Type).Append(' ').Append(attention.Trigger.Id).Append("]\n");
        }

        FlowStops.AppendText(text, model, position.Stops, "  ", commands);

        int index = 0;
        foreach (StepInstance step in position.Steps)
        {
            text.Append("  ").Append((++index).ToString(CultureInfo.InvariantCulture)).Append(". ").Append(step.Name).Append("  ").Append(step.State).Append("  ").Append(step.Step.Title)
                .Append(" [").Append(step.Step.Kind).Append(", ").Append(step.Step.Role).Append(step.Step.Required ? string.Empty : ", optional").Append(step.Step.Reserved is null ? string.Empty : ", reserved " + step.Step.Reserved).Append("]\n");
            foreach (string reason in step.Reasons)
            {
                text.Append("       ").Append(reason).Append('\n');
            }

            if (waitingWork)
            {
                foreach (WaitingWorkOrder order in step.WaitingWork)
                {
                    string principal = order.WaitsOnName ?? order.WaitsOn ?? "a principal the records do not name";
                    text.Append("       ").Append(order.Key).Append("  ").Append(order.Title.ReplaceLineEndings(" ")).Append(" [").Append(order.State)
                        .Append("]; waits on ").Append(principal.ReplaceLineEndings(" ")).Append("; ").Append(order.Action).Append('\n');
                }
            }

            if (step.Due is StepDue due)
            {
                text.Append("       due: ").Append(DueText(due)).Append('\n');
            }

            if (step.Decision is StepDecision decision)
            {
                text.Append("       decision: ").Append(DecisionText(model, decision)).Append('\n');
            }

            foreach (ItemState item in step.Items)
            {
                text.Append("       item ").Append(item.Declared.Name).Append(item.Declared.Required ? string.Empty : " (optional)").Append(": ").Append(item.State);
                if (item.Value is Output value)
                {
                    text.Append(", ").Append(value.Hash).Append(" in ").Append(value.Carrier.Type).Append(' ').Append(value.Carrier.Id);
                }

                text.Append(item.Reasons.Count == 0 ? string.Empty : "; " + string.Join("; ", item.Reasons)).Append('\n');
            }

            foreach (PendingReview review in step.Reviews)
            {
                text.Append("       review before hand-off: ").Append(review.What).Append(" at ").Append(review.Hash).Append(", ").Append(review.Requirement.Independence)
                    .Append(" in the ").Append(review.Role).Append(" role").Append(review.Assignments.Count == 0 ? ", not yet assigned" : $", assignment {review.Assignments[^1].Id}").Append('\n');
            }

            if (step.Attempts.Count > 0 || step.AttemptsUsed > 0)
            {
                text.Append("       attempts: ").Append(step.Attempts.Count.ToString(CultureInfo.InvariantCulture)).Append(" recorded, ").Append(step.AttemptsUsed.ToString(CultureInfo.InvariantCulture))
                    .Append(" of ").Append(step.AttemptsAllowed.ToString(CultureInfo.InvariantCulture)).Append(" agent runs used");
                text.Append(step.Attempts.Count == 0 ? string.Empty : "; " + string.Join("; ", step.Attempts.Select(a => $"attempt {a.Attempt.Id} under assignment {a.Assignment.Id}: {a.Outcome}{(a.Result is null ? string.Empty : $" (result {a.Result.Id})")}"))).Append('\n');
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// The run's position as JSON, the same on every machine for the same records and time; a record-derived document passes
    /// <paramref name="commands"/> false, and its reserved step's command is left out.
    /// </summary>
    public static JsonObject RenderJson(EstateModel model, Position position, bool commands = true)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(position);
        TemplatePin? pin = position.Flow?.Pin ?? FlowRuns.Pin(position.Goal);
        var json = new JsonObject
        {
            ["pin"] = pin is null ? null : new JsonObject { ["id"] = pin.Id, ["version"] = pin.Version, ["hash"] = pin.Hash },
            ["available"] = position.Flow is not null,
            ["unavailable"] = position.Unavailable,
        };
        if (position.Flow is null)
        {
            return json;
        }

        json["chain"] = new JsonArray(position.Flow.Chain.Select(c => (JsonNode)new JsonObject { ["id"] = c.Id, ["version"] = c.Version, ["hash"] = c.Hash }).ToArray());
        json["work"] = position.Work is null ? null : new JsonObject { ["id"] = position.Work.Id, ["key"] = EstateModel.BodyString(position.Work, "key") };
        json["until"] = position.Configuration!.Until;
        json["configuration"] = new JsonArray(position.Configuration.Values.Values.OrderBy(v => v.Option, StringComparer.Ordinal).Select(v => (JsonNode)new JsonObject
        {
            ["option"] = v.Option,
            ["value"] = v.Value,
            ["source"] = v.Source,
            ["record"] = v.Record is null ? null : new JsonObject { ["type"] = v.Record.Type, ["id"] = v.Record.Id, ["hash"] = v.Record.ComputedHash },
        }).ToArray());
        JsonArray pathRefusals = PathRefusalsJson(model, position);
        if (pathRefusals.Count > 0)
        {
            json["pathRefusals"] = pathRefusals;
        }

        json["complete"] = position.Complete;
        if (ClosingJson(model, position) is JsonObject closed)
        {
            json["closed"] = closed;
        }

        json["attention"] = new JsonArray(position.RunAttention.Select(a => (JsonNode)AttentionJson(a)).ToArray());
        json["next"] = new JsonArray(position.Steps.Where(s => s.State == "next").Select(s => (JsonNode)s.Name).ToArray());
        json["stops"] = FlowStops.RenderJson(model, position.Stops, commands);
        json["steps"] = new JsonArray(position.Steps.Select(s => (JsonNode)WithDue(new JsonObject
        {
            ["key"] = s.Step.Key,
            ["instance"] = s.Instance,
            ["title"] = s.Step.Title,
            ["kind"] = s.Step.Kind,
            ["role"] = s.Step.Role,
            ["required"] = s.Step.Required,
            ["reserved"] = s.Step.Reserved,
            ["state"] = s.State,
            ["stop"] = s.Stop,
            ["command"] = commands ? s.Command : null,
            ["reasons"] = new JsonArray(s.Reasons.Select(r => (JsonNode)r).ToArray()),
            ["principal"] = s.Principal,
            ["principalName"] = s.Principal is null ? null : Routing.NameOf(model, s.Principal),
            ["assignment"] = Reference(s.Assignment),
            ["result"] = Reference(s.Result),
            ["review"] = Reference(s.Review),
            ["outputs"] = new JsonArray(s.Outputs.Select(o => (JsonNode)new JsonObject { ["name"] = o.Name, ["kind"] = o.Kind, ["hash"] = o.Hash, ["mediaType"] = o.MediaType, ["carrier"] = Reference(o.Carrier) }).ToArray()),
            ["items"] = new JsonArray(s.Items.Select(i => (JsonNode)new JsonObject
            {
                ["name"] = i.Declared.Name,
                ["kind"] = i.Declared.Kind,
                ["required"] = i.Declared.Required,
                ["state"] = i.State,
                ["reasons"] = new JsonArray(i.Reasons.Select(r => (JsonNode)r).ToArray()),
                ["hash"] = i.Value?.Hash,
                ["carrier"] = Reference(i.Value?.Carrier),
                ["producer"] = i.Producer,
                ["review"] = Reference(i.Review),
                ["evidence"] = new JsonArray(i.Evidence.Select(e => (JsonNode)Reference(e)!).ToArray()),
            }).ToArray()),
            ["inputs"] = new JsonArray(s.Inputs.Select(i => (JsonNode)new JsonObject
            {
                ["name"] = i.Name,
                ["from"] = i.From,
                ["source"] = i.Source,
                ["hash"] = i.Projection is null ? i.Hash : null,
                ["carrier"] = i.Projection is null ? Reference(i.Carrier) : null,
                ["projection"] = i.Projected?.DeepClone(),
                ["pinned"] = i.Pinned is null ? null : new JsonObject { ["type"] = i.Pinned.Type, ["id"] = i.Pinned.Id, ["hash"] = i.Pinned.Hash },
                ["change"] = i.Change,
            }).ToArray()),
            ["done"] = new JsonArray(s.Done.Select(d => (JsonNode)new JsonObject { ["description"] = GoalPredicates.DescribePredicate(d.Predicate), ["verdict"] = d.Verdict.Value, ["reason"] = d.Verdict.Reason }).ToArray()),
            ["doneAt"] = s.DoneAt is DateTimeOffset doneAt ? Time(doneAt) : null,
            ["recovery"] = s.Step.Recovery,
            ["traps"] = new JsonArray(s.Step.Traps.Select(t => (JsonNode)new JsonObject
            {
                ["name"] = t.Name,
                ["summary"] = t.Summary,
                ["check"] = t.Check,
                ["records"] = t.Holds.Count > 0,
            }).ToArray()),
            ["failure"] = s.Step.Kind == "work" ? s.Step.FailureRoute.Route : null,
            ["rerun"] = s.Rerun,
            ["attemptsUsed"] = s.AttemptsUsed,
            ["attemptsAllowed"] = s.AttemptsAllowed,
            ["attempts"] = new JsonArray(s.Attempts.Select(a => (JsonNode)new JsonObject
            {
                ["assignment"] = Reference(a.Assignment),
                ["attempt"] = Reference(a.Attempt),
                ["result"] = Reference(a.Result),
                ["outcome"] = a.Outcome,
            }).ToArray()),
            ["reviews"] = new JsonArray(s.Reviews.Select(r => (JsonNode)new JsonObject
            {
                ["items"] = new JsonArray(r.Items.Select(i => (JsonNode)i).ToArray()),
                ["independence"] = r.Requirement.Independence,
                ["role"] = r.Role,
                ["subject"] = Reference(r.Subject),
                ["assignment"] = r.Assignments.Count == 0 ? null : Reference(r.Assignments[^1]),
            }).ToArray()),
            ["attention"] = s.Attention is null ? null : AttentionJson(s.Attention),
            ["failed"] = s.Failed is null ? null : new JsonObject { ["record"] = Reference(s.Failed.Record), ["summary"] = s.Failed.Summary, ["route"] = s.Failed.Route.Route, ["branch"] = s.Failed.Route.Branch, ["step"] = s.Failed.Route.Step },
        }, s.Due, s.Decision)).ToArray());
        return json;

        // From 0.9.4 (PROC-18) a step whose timing gates its start carries its due time, and from 0.9.4 (PROC-19) a step with a
        // transition its decision.
        JsonObject WithDue(JsonObject step, StepDue? due, StepDecision? decision)
        {
            if (due is not null)
            {
                step["due"] = DueJson(due);
            }

            if (decision is not null)
            {
                step["decision"] = DecisionJson(model, decision);
            }

            return step;
        }

        static JsonObject? Reference(RecordEnvelope? record) => record is null ? null : new JsonObject { ["type"] = record.Type, ["id"] = record.Id, ["hash"] = record.ComputedHash };

        static JsonObject AttentionJson(Attention attention) => new() { ["kind"] = attention.Kind, ["summary"] = attention.Summary, ["trigger"] = Reference(attention.Trigger) };
    }
    internal static JsonArray PathRefusalsJson(EstateModel model, Position position) => new([.. MissingPaths(model, position).Select(step => new JsonObject
    {
        ["step"] = step.Key, ["code"] = FlowPermissions.Code, ["message"] = FlowPermissions.Message(step.Key),
    })]);

    private static IReadOnlyList<FlowStep> MissingPaths(EstateModel model, Position position) =>
        position is { Work: { } order, Flow: { } flow, Configuration: { } configuration, Closing: null, Complete: false }
        && GoalRules.Status(model, position.Goal) is "proposed" or "active"
            ? FlowPermissions.Missing(model, position.Goal, flow, configuration, order) : [];

}
