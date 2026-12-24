// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;

namespace Vericairn.Presentation;

/// <summary>A work order as a surface lists it.</summary>
public sealed record WorkOrderRow(string Key, string Kind, string Title, string Status, string Id)
{
    /// <summary>The label of the status.</summary>
    public string StatusLabel => StateLanguage.Label("work-order", Status);
}

/// <summary>An assignment as a surface lists it.</summary>
public sealed record AssignmentRow(string Key, string Id, string Contributor, string? ContributorName, int Attempts, string? LatestResult, string Outcome, string State)
{
    /// <summary>The label of the state.</summary>
    public string StateLabel => StateLanguage.Label("assignment", State);
}

/// <summary>A release as a surface lists it.</summary>
public sealed record ReleaseRowView(string? Version, string? Status, string? Commit, string Id)
{
    /// <summary>The label of the status.</summary>
    public string StatusLabel => StateLanguage.Label("release", Status);
}

/// <summary>An external operation as a surface lists it.</summary>
public sealed record OperationRow(string Identity, string? Provider, string? Action, string? Status, string Id)
{
    /// <summary>The label of the status.</summary>
    public string StatusLabel => StateLanguage.Label("operation", Status);
}

/// <summary>
/// A run of a flow as canonical status shows it: its goal, flow, position and stops as of the estate's newest record, the time
/// <paramref name="AsOf"/> names, so that canonical status never depends on when it is read.
/// </summary>
public sealed record FlowRunRow(string Goal, string Title, string Status, string Flow, int Done, int Steps, IReadOnlyList<string> Next, IReadOnlyList<StopRow> Stops, string? AsOf = null)
{
    /// <summary>From 0.9.4 (PROC-18), each step whose timing gates its start, with its due time; none when no step's does.</summary>
    public IReadOnlyList<DueRow> Due { get; init; } = [];

    /// <summary>From 0.9.4 (PROC-19), each step's decision: who decided what and why, or that it waits on its decider; none when no step has one.</summary>
    public IReadOnlyList<DecisionRow> Decisions { get; init; } = [];

    /// <summary>The run's steps with placed work the runtime reports they wait on.</summary>
    public IReadOnlyList<WaitingStepRow> WaitingSteps { get; init; } = [];

    /// <summary>The run and its position, in words.</summary>
    public string Heading => $"{Title}: {StateLanguage.Label("goal", Status)}; {Flow}, {Done.ToString(System.Globalization.CultureInfo.InvariantCulture)} of {Steps.ToString(System.Globalization.CultureInfo.InvariantCulture)} steps done; next: {(Next.Count == 0 ? "none" : string.Join(", ", Next))}{(AsOf is null ? string.Empty : $"; as of {AsOf}, the newest record")}";
}

/// <summary>A run step and its waiting work, as reported by the runtime.</summary>
public sealed record WaitingStepRow(string GoalTitle, string Name, string Title, IReadOnlyList<WaitingWorkRow> WaitingWork)
{
    /// <summary>The goal and the step that waits.</summary>
    public string Heading => $"{GoalTitle} — {Name}: {Title}";

    /// <summary>One line for each placed work order the step waits on.</summary>
    public string Detail => string.Join("\n", WaitingWork.Select(order => order.Heading));
}

/// <summary>
/// From 0.9.4 (OPS-22): an optional operator request, a possible todo, as status gives it: its recommendation first, what it asks, where it
/// lands, its guide and the commands that fetch its kit and close it whenever the operator chooses. It holds nothing.
/// </summary>
public sealed record TodoRow(string Id, string Revision, string Hash, string To, string Action, string Recommendation, string Destination, string Guide)
{
    /// <summary>The possible todo, in words.</summary>
    public string Heading => $"Possible todo: {Action}";

    /// <summary>Its recommendation, destination and the commands that fetch and finish it.</summary>
    public string Detail => $"Recommendation: {Recommendation}\nDestination: {Destination}\nRequest {Revision} at {Hash}\n" +
        $"Fetch its files and guide on a machine with the estate: vericairn operator fetch {Revision} --to <folder>\n" +
        $"Done: vericairn operator done {Revision} --by {To} --expected {Hash}\nDismiss: vericairn operator dismiss {Revision} --by {To} --expected {Hash} --reason <your-reason>\n" +
        "It holds no release's closing and no goal's evaluation.";
}

/// <summary>A finding as a surface lists it.</summary>
public sealed record FindingRow(string Severity, string Code, string Location, string Message);

/// <summary>
/// From 0.9.4: a standing agent as status, progress, the goal view, Workbench and Remote show it (the estate's design/standing-agents.md
/// § 11): its state, next occurrence, occurrences by state, period spend and failure pause, as the runtime rendered them as of
/// <paramref name="AsOf"/>; nothing here derives a state of its own.
/// </summary>
public sealed record StandingRow(string Goal, string Title, string State, string Reason, string? Next, int Due, int Deferred, int Running, int Settled, string? Period, string? AsOf = null)
{
    /// <summary>The agent and its state, in the state language.</summary>
    public string Heading => $"{Title}: {StateLanguage.Label("standing", State)}; next occurrence {Next ?? "on a record or a request"}";

    /// <summary>Its occurrences by state, its period's spend and why it is in its state.</summary>
    public string Detail => $"{Due.ToString(System.Globalization.CultureInfo.InvariantCulture)} due, {Deferred.ToString(System.Globalization.CultureInfo.InvariantCulture)} deferred, {Running.ToString(System.Globalization.CultureInfo.InvariantCulture)} running, {Settled.ToString(System.Globalization.CultureInfo.InvariantCulture)} awaiting review{(Period is null ? string.Empty : "; " + Period)}. {Reason}{(AsOf is null ? string.Empty : $" As of {AsOf}.")}";

    /// <summary>The rows of the standing agents a status, progress or goal document gives; none when it gives none.</summary>
    public static IReadOnlyList<StandingRow> From(JsonElement standing) =>
        standing.ValueKind switch
        {
            JsonValueKind.Array => standing.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.Object).Select(One).ToList(),
            JsonValueKind.Object => [One(standing)],
            _ => [],
        };

    private static StandingRow One(JsonElement s)
    {
        JsonElement goal = s.TryGetProperty("goal", out JsonElement g) ? g : default;
        JsonElement counts = s.TryGetProperty("counts", out JsonElement c) ? c : default;
        string? period = null;
        if (s.TryGetProperty("period", out JsonElement p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("caps", out JsonElement caps) && caps.ValueKind == JsonValueKind.Object)
        {
            JsonElement spent = p.TryGetProperty("spent", out JsonElement used) ? used : default;
            period = $"this period {string.Join(", ", caps.EnumerateObject().Select(cap => $"{cap.Name} {(spent.ValueKind == JsonValueKind.Object && spent.TryGetProperty(cap.Name, out JsonElement n) ? n.GetRawText() : "0")} of {cap.Value.GetRawText()}"))}";
        }

        return new StandingRow(Text(goal, "id") ?? "?", Text(goal, "title") ?? "?", Text(s, "state") ?? "?", Text(s, "reason") ?? string.Empty, Text(s, "next"),
            Count(counts, "due"), Count(counts, "deferred"), Count(counts, "running"), Count(counts, "settled"), period, Text(s, "asOf"));
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int Count(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : 0;
}

/// <summary>
/// A work order proposed for a goal whose plan says sponsor-approves, waiting for its sponsor's approval before it joins the goal, as
/// canonical status gives it (FIX-117).
/// </summary>
/// <param name="Goal">The goal's id.</param>
/// <param name="GoalTitle">The goal's title.</param>
/// <param name="Sponsor">Who approves it: the goal's sponsor; null when an operator does, for a goal an agent or a service sponsors.</param>
/// <param name="Key">The work order's key.</param>
/// <param name="Title">Its title.</param>
/// <param name="Id">Its latest revision's id.</param>
/// <param name="By">Who proposed that revision.</param>
public sealed record ProposalRow(string Goal, string GoalTitle, string? Sponsor, string Key, string Title, string Id, string By);

/// <summary>
/// One attention item of the shared attention model: kind, subject, why it matters, state, freshness and the next action.
/// Opening it goes to the subject; acknowledging it changes nothing but attention state.
/// </summary>
public sealed record AttentionItem(string Kind, string Subject, string Why, string State, string AsOf, string NextAction, string? SubjectType = null, string? SubjectId = null)
{
    /// <summary>The label of the kind.</summary>
    public string KindLabel => StateLanguage.Label("attention", Kind);

    /// <summary>The runtime's exact notice, when presentation state is supported.</summary>
    public AttentionNotice? Notice { get; init; }

    /// <summary>The attention state is separate from the subject's state.</summary>
    public string AttentionState => Notice?.AttentionState ?? "unacknowledged";

    /// <summary>The acknowledgment's own timestamp, separate from source freshness.</summary>
    public string AttentionDescription => Notice?.AcknowledgedAt is string at ? "acknowledged at " + at : AttentionState;

    /// <summary>Whether there is an exact subject to open.</summary>
    public bool CanOpenSubject => SubjectId is not null;

    /// <summary>Whether this notice has an outstanding acknowledgment.</summary>
    public bool CanAcknowledge => Notice is { AcknowledgedAt: null };

    /// <summary>The Remote card's summary in reading order, with the next action in its own disclosure.</summary>
    public string AccessibleName => string.Join('\n', Subject, KindLabel, Why, "State: " + State,
        AttentionDescription, "As of " + AsOf);

    /// <summary>The exact target, when the next-action text does not already give it.</summary>
    public string? NextActionSubjectId => SubjectId is string id && !NextAction.Contains(id, StringComparison.Ordinal) ? id : null;

    /// <summary>Maps a runtime notice without deriving acknowledgment from work state.</summary>
    public static AttentionItem From(AttentionNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        string kind = notice.SubjectType == "ask" && notice.Kind == "required-decision" ? "decision needed" : notice.Kind;
        return new(kind, notice.Subject, notice.Why, StateLanguage.Label(notice.SubjectType, notice.State), notice.AsOf, notice.NextAction,
            notice.Target?.Type ?? notice.SubjectType, notice.Target?.Id ?? notice.SubjectId) { Notice = notice };
    }
}

/// <summary>
/// The estate as the surfaces see it, derived from the status document the runtime renders (the same document on every
/// machine) and nothing else: no client computes a state the runtime did not.
/// </summary>
public sealed class EstateView
{
    private EstateView()
    {
    }

    /// <summary>Estate display name.</summary>
    public string Name { get; private set; } = "(no estate)";

    /// <summary>Estate slug.</summary>
    public string Slug { get; private set; } = string.Empty;

    /// <summary>Estate record id.</summary>
    public string? EstateId { get; private set; }

    /// <summary>Record count.</summary>
    public int Records { get; private set; }

    /// <summary>The pinned Vericairn: mode and version or commit.</summary>
    public string Pin { get; private set; } = "unknown";

    /// <summary>
    /// The history line (design/signed-history.md § 9), in the words status prints: adopted or not, the heads by the short hash
    /// <c>estate check --expect</c> accepts, how many records they witness, the unwitnessed tail and the standing problems.
    /// </summary>
    public string History { get; private set; } = "History: unknown";

    /// <summary>The history state word, in the state language's history vocabulary; null when the status gives none.</summary>
    public string? HistoryState { get; private set; }

    /// <summary>The history state's label.</summary>
    public string HistoryLabel => StateLanguage.Label("history", HistoryState);

    /// <summary>When the status was observed, as the runtime stamped it or as the client received it.</summary>
    public string AsOf { get; private set; } = string.Empty;

    /// <summary>Work orders.</summary>
    public IReadOnlyList<WorkOrderRow> WorkOrders { get; private set; } = [];

    /// <summary>Assignments.</summary>
    public IReadOnlyList<AssignmentRow> Assignments { get; private set; } = [];

    /// <summary>Releases.</summary>
    public IReadOnlyList<ReleaseRowView> Releases { get; private set; } = [];

    /// <summary>External operations.</summary>
    public IReadOnlyList<OperationRow> Operations { get; private set; } = [];

    /// <summary>Findings.</summary>
    public IReadOnlyList<FindingRow> Findings { get; private set; } = [];

    /// <summary>Reconcile tasks.</summary>
    public IReadOnlyList<FindingRow> Reconcile { get; private set; } = [];

    /// <summary>Work orders proposed for goals whose plan says sponsor-approves, each waiting for its sponsor's approval.</summary>
    public IReadOnlyList<ProposalRow> Proposals { get; private set; } = [];

    /// <summary>The runs of flows status shows, each with its stops.</summary>
    public IReadOnlyList<FlowRunRow> Runs { get; private set; } = [];

    /// <summary>Outward effects stopped for exposure, from the same status observation.</summary>
    public IReadOnlyList<ExposureStopView> ExposureStops { get; private set; } = [];

    /// <summary>Open exposure intervals for reading runs, from the same status observation.</summary>
    public IReadOnlyList<string> ReadingRuns { get; private set; } = [];

    /// <summary>From 0.9.4, the standing agents status shows, each as of the estate's newest record.</summary>
    public IReadOnlyList<StandingRow> Standing { get; private set; } = [];

    /// <summary>From 0.9.4 (OPS-22), the optional operator requests status shows as possible todos, in their own section.</summary>
    public IReadOnlyList<TodoRow> PossibleTodos { get; private set; } = [];

    /// <summary>Every run's stops, run by run, in the order each flow reaches them.</summary>
    public IReadOnlyList<StopRow> Stops => Runs.SelectMany(r => r.Stops).ToList();

    /// <summary>From 0.9.4 (PROC-18), every run's due times, run by run, shown before each step runs.</summary>
    public IReadOnlyList<DueRow> Due => Runs.SelectMany(r => r.Due).ToList();

    /// <summary>From 0.9.4 (PROC-19), every run's decisions, run by run: who decided what and why, or that a step waits on its decider.</summary>
    public IReadOnlyList<DecisionRow> Decisions => Runs.SelectMany(r => r.Decisions).ToList();

    /// <summary>The steps with waiting placed work across all runs in canonical status.</summary>
    public IReadOnlyList<WaitingStepRow> WaitingSteps => Runs.SelectMany(r => r.WaitingSteps).ToList();

    /// <summary>The runtime's live waiting steps and their read time, when that runtime supplies a live projection.</summary>
    public (string? AsOf, IReadOnlyList<WaitingStepRow> Steps)? LiveWaitingWork { get; private set; }

    /// <summary>
    /// When the stops were derived, in words: canonical status gives them as of the estate's newest record and leaves a reserved step's
    /// command to a live read; empty without runs.
    /// </summary>
    public string StopsAsOf => Runs.FirstOrDefault(r => r.AsOf is not null)?.AsOf is string at
        ? $"As of {at}, the estate's newest record. What fell due since, and each reserved step's exact command, show in a live read: the Goals workspace or vericairn goal next."
        : string.Empty;

    /// <summary>Attention items derived from the above, most urgent first.</summary>
    public IReadOnlyList<AttentionItem> Attention { get; private set; } = [];

    /// <summary>Builds the view from the runtime's status response.</summary>
    public static EstateView From(StatusResponse status, string asOf) => From(status, asOf, heldCommands: true);

    /// <summary>Builds the view with the held-effect guidance appropriate to the surface.</summary>
    public static EstateView From(StatusResponse status, string asOf, bool heldCommands)
    {
        ArgumentNullException.ThrowIfNull(status);
        EstateView view = From(status.Json, asOf, heldCommands);
        if (status.LiveWaitingWork is { ValueKind: JsonValueKind.Object } live)
        {
            view.LiveWaitingWork = (Str(live, "asOf"), Rows(live, "steps", step => WaitingStep(step, Str(step, "goalTitle") ?? "?")));
        }
        return view;
    }

    /// <summary>Builds the view from the canonical status document.</summary>
    public static EstateView From(JsonElement document, string asOf) => From(document, asOf, heldCommands: true);

    private static EstateView From(JsonElement document, string asOf, bool heldCommands)
    {
        var view = new EstateView { AsOf = asOf };
        if (document.ValueKind != JsonValueKind.Object)
        {
            return view;
        }

        if (document.TryGetProperty("estate", out JsonElement estate) && estate.ValueKind == JsonValueKind.Object)
        {
            view.Name = Str(estate, "name") ?? view.Name;
            view.Slug = Str(estate, "slug") ?? string.Empty;
            view.EstateId = Str(estate, "id");
        }

        if (document.TryGetProperty("records", out JsonElement records) && records.ValueKind == JsonValueKind.Number)
        {
            view.Records = records.GetInt32();
        }

        if (document.TryGetProperty("vericairn", out JsonElement pin) && pin.ValueKind == JsonValueKind.Object)
        {
            view.Pin = $"{Str(pin, "mode")} {Str(pin, "version") ?? Str(pin, "commit")}".Trim();
        }

        if (Vericairn.Records.History.HistoryLine.FromStatus(document) is { } line)
        {
            view.History = line;
            view.HistoryState = document.GetProperty("history").TryGetProperty("adopted", out JsonElement adopted) && adopted.ValueKind == JsonValueKind.True
                ? Vericairn.Records.History.HistoryLine.States[1] : Vericairn.Records.History.HistoryLine.States[0];
        }

        view.WorkOrders = Rows(document, "workOrders", e => new WorkOrderRow(Str(e, "key") ?? "?", Str(e, "kind") ?? "?", Str(e, "title") ?? "?", Str(e, "status") ?? "?", Str(e, "id") ?? string.Empty));
        view.Assignments = Rows(document, "assignments", e => new AssignmentRow(Str(e, "key") ?? "?", Str(e, "id") ?? string.Empty, Str(e, "contributor") ?? "?", Str(e, "contributorName"), Int(e, "attempts"), Str(e, "latestResult"), Str(e, "outcome") ?? "none", Str(e, "state") ?? "?"));
        view.Releases = Rows(document, "releases", e => new ReleaseRowView(Str(e, "version"), Str(e, "status"), Str(e, "commit"), Str(e, "id") ?? string.Empty));
        view.Operations = Rows(document, "operations", e => new OperationRow(Str(e, "identity") ?? "?", Str(e, "provider"), Str(e, "action"), Str(e, "status"), Str(e, "id") ?? string.Empty));
        view.Findings = Rows(document, "findings", e => new FindingRow(Str(e, "severity") ?? "info", Str(e, "code") ?? string.Empty, Str(e, "location") ?? string.Empty, Str(e, "message") ?? string.Empty));
        view.Runs = Rows(document, "runs", e =>
        {
            JsonElement goal = e.TryGetProperty("goal", out JsonElement g) ? g : default;
            JsonElement pin = e.TryGetProperty("pin", out JsonElement p) ? p : default;
            string goalTitle = Str(goal, "title") ?? "?";
            List<string> next = e.TryGetProperty("next", out JsonElement n) && n.ValueKind == JsonValueKind.Array ? n.EnumerateArray().Select(x => x.GetString() ?? "?").ToList() : [];
            return new FlowRunRow(Str(goal, "id") ?? "?", goalTitle, Str(goal, "status") ?? "?", pin.ValueKind == JsonValueKind.Object ? $"flow {Str(pin, "id")} {Str(pin, "version")}" : "no flow",
                Int(e, "done"), Int(e, "steps"), next, StopRow.From(e.TryGetProperty("stops", out JsonElement stops) ? stops : default), Str(e, "asOf"))
            {
                Due = DueRow.From(e.TryGetProperty("due", out JsonElement due) ? due : default),
                Decisions = DecisionRow.From(e.TryGetProperty("decisions", out JsonElement decisions) ? decisions : default),
                WaitingSteps = Rows(e, "waitingSteps", step => WaitingStep(step, goalTitle)),
            };
        });
        view.ExposureStops = ExposureStopView.From(document, heldCommands);
        view.ReadingRuns = Rows(document, "readingRunsByMachine", row => new ReadingRunsRow(Str(row, "machine"),
            ExposurePresentation.Items(row, "runs").Where(run => run.ValueKind == JsonValueKind.String).Select(run => run.GetString()!).ToArray()))
            .Select(RunExposurePresentation.ReadingRuns).ToArray();
        view.Standing = StandingRow.From(document.TryGetProperty("standingAgents", out JsonElement standing) ? standing : default);
        view.PossibleTodos = document.TryGetProperty("operatorRequests", out JsonElement requests) && requests.ValueKind == JsonValueKind.Object
            ? Rows(requests, "optional", e =>
            {
                JsonElement body = e.TryGetProperty("body", out JsonElement b) ? b : default;
                return new TodoRow(Str(e, "id") ?? "?", Str(e, "revision") ?? "?", Str(e, "hash") ?? "?", Str(body, "to") ?? "?", Str(body, "action") ?? "?",
                    Str(body, "recommendation") ?? "?", Str(body, "destination") ?? "?", Str(e, "guide") ?? string.Empty);
            })
            : [];
        view.Reconcile = Rows(document, "reconcile", e => new FindingRow("error", Str(e, "code") ?? string.Empty, Str(e, "location") ?? string.Empty, Str(e, "message") ?? string.Empty));
        view.Proposals = Rows(document, "proposals", e => new ProposalRow(Str(e, "goal") ?? "?", Str(e, "goalTitle") ?? "?", Str(e, "sponsor"), Str(e, "key") ?? "?", Str(e, "title") ?? "?", Str(e, "id") ?? string.Empty, Str(e, "by") ?? "?"));
        view.Attention = DeriveAttention(view);
        return view;
    }

    private static List<AttentionItem> DeriveAttention(EstateView view)
    {
        var items = new List<AttentionItem>();
        foreach (WorkOrderRow order in view.WorkOrders.Where(o => o.Status == "submitted"))
        {
            items.Add(new AttentionItem("decision needed", $"{order.Key} {order.Title}", order.Kind == "milestone" ? "A milestone is submitted; its acceptance is the operator's." : "Submitted; acceptance under recorded authority is pending.", order.StatusLabel, view.AsOf, "Review the result and accept or refuse the exact revision.", "work-order", order.Id));
        }

        foreach (WorkOrderRow order in view.WorkOrders.Where(o => o.Status == "accepted (earlier revision)"))
        {
            items.Add(new AttentionItem("decision needed", $"{order.Key} {order.Title}", "The work order was revised after its acceptance; the current revision has no acceptance.", order.StatusLabel, view.AsOf, "Reconsider the current revision.", "work-order", order.Id));
        }

        foreach (AssignmentRow assignment in view.Assignments.Where(a => a.State == "awaiting review" && !view.WorkOrders.Any(o => o.Key == a.Key && o.Status == "accepted")))
        {
            items.Add(new AttentionItem("decision needed", $"{assignment.Key}: result {Short(assignment.LatestResult)}", $"{assignment.ContributorName ?? assignment.Contributor} submitted a result ({assignment.Outcome}); it is a claim to inspect.", assignment.StateLabel, view.AsOf, "Review the exact result; accept it or request rework.", "result", assignment.LatestResult));
        }

        foreach (ProposalRow proposal in view.Proposals)
        {
            items.Add(new AttentionItem("decision needed", $"{proposal.Key} {proposal.Title}", $"Proposed for goal {proposal.GoalTitle} by {proposal.By}; its plan says the sponsor approves, so it joins the goal only once {(proposal.Sponsor is null ? "an operator" : "its sponsor, " + proposal.Sponsor + ",")} approves it.", "waiting for the sponsor", view.AsOf, "Read the work order; its sponsor approves it by recording its status planned.", "work-order", proposal.Id));
        }

        foreach (StandingRow agent in view.Standing.Where(s => s.State is "held" or "lapsed"))
        {
            items.Add(new AttentionItem("decision needed", $"standing agent {agent.Title}", agent.Reason, StateLanguage.Label("standing", agent.State), view.AsOf,
                agent.State == "held" ? "Answer the ask about its failures, or revise or stop it." : "Renew it with a revision its sponsor activates, or stop it.", "goal", agent.Goal));
        }

        foreach (ReleaseRowView release in view.Releases.Where(r => r.Status == "candidate"))
        {
            items.Add(new AttentionItem("decision needed", $"release {release.Version}", "A release candidate awaits the operator's acceptance of its exact hash.", release.StatusLabel, view.AsOf, "Accept the candidate from the recorded evidence, then observe the release again before publishing by hand.", "release", release.Id));
        }

        foreach (FindingRow finding in view.Findings.Where(f => f.Severity == "error"))
        {
            items.Add(new AttentionItem("failed check", finding.Location, finding.Message, finding.Code, view.AsOf, "Fix the cause; the estate check names it.", null, null));
        }

        foreach (FindingRow task in view.Reconcile)
        {
            items.Add(new AttentionItem("incident", task.Location, task.Message, task.Code, view.AsOf, "Settle the divergence with a reconciliation record.", null, null));
        }

        foreach (FindingRow finding in view.Findings.Where(f => f.Severity == "warning"))
        {
            items.Add(new AttentionItem("information", finding.Location, finding.Message, finding.Code, view.AsOf, "Consider the warning; it blocks nothing.", null, null));
        }

        return items;
    }

    private static WaitingStepRow WaitingStep(JsonElement step, string goalTitle) =>
        new(goalTitle, Str(step, "name") ?? "?", Str(step, "title") ?? "?", WaitingWorkRow.From(step));

    private static List<T> Rows<T>(JsonElement document, string name, Func<JsonElement, T> map) =>
        document.TryGetProperty(name, out JsonElement array) && array.ValueKind == JsonValueKind.Array ? array.EnumerateArray().Select(map).ToList() : [];

    private static string? Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int Int(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : 0;

    private static string Short(string? id) => id is null ? "?" : id.Length > 12 ? id[..12] : id;
}
