// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Presentation;
using Vericairn.Protocol;

namespace Vericairn.Workbench;

/// <summary>A document open in the center workspace; the kind picks the view.</summary>
public abstract class Document(string title, string kind) : Observable
{
    private ClientFailure? uncertainEffect;

    /// <summary>An interrupted effect on this editor, retained until its original operation is reconciled outside the editor.</summary>
    public ClientFailure? UncertainEffect
    {
        get => uncertainEffect;
        internal set
        {
            if (!Set(ref uncertainEffect, value)) return;
            NotifyCanSubmitChanged();
            OnUncertainEffectChanged();
        }
    }

    internal virtual void OnUncertainEffectChanged() { }

    /// <summary>Whether the editor may submit its draft.</summary>
    public bool CanSubmit => UncertainEffect is null && HasDraftToSubmit;

    internal virtual bool HasDraftToSubmit => true;

    internal virtual void NotifyCanSubmitChanged() => Raise(nameof(CanSubmit));

    // The fields of a form are set by the person alone: FormTemplate keeps the controls of one page from writing into another, and a page
    // that opens again sets its form's mark after it has taken the fields over.
    private protected void SetDraftField<T>(ref T field, T value, ref bool changed, [CallerMemberName] string property = "")
    {
        if (!Set(ref field, value, property)) return;
        changed = true;
        NotifyCanSubmitChanged();
    }

    internal const string UncertainRecovery =
        " Look for the submitted record in the original estate. For an assignment or work result, use vericairn work observe with the work order key."
        + " For any other subject, the Workbench guide (docs/workbench.md) says where to run records_list for the sent type and record_get to check the exact subject and words."
        + " If you confirm it was not written, copy any unsent words from your open tabs, restart Workbench, and reopen the subject to enter your draft again.";

    /// <summary>Tab title.</summary>
    public string Title { get; } = title;

    /// <summary>The kind of document, for tests and the shell.</summary>
    public string Kind { get; } = kind;

    internal virtual string PageIdentity => Title;

    internal bool IsBoundDraft => this is AssignmentComposer or ReviewWorkspace;
    internal IEstateConnection? OpenedConnection { get; set; }
    internal object? OpenedRuntime { get; set; }
    internal object? OpenedDraftTarget { get; set; }
    internal string? OpenedPrincipal { get; set; }
    internal string? OpenedPrincipalName { get; set; }

    internal virtual void TakeDraft(Document previous) { }
}

/// <summary>Plain text: observations, plans, records.</summary>
public sealed class TextDocument(string title, string text, string kind) : Document(title, kind)
{
    /// <summary>The text.</summary>
    public string Text { get; } = text;
}

/// <summary>The runtime's recorded progress, contributor claims and worker observations; refresh renews it in place.</summary>
public sealed class ProgressDocument() : Document("Progress", "progress")
{
    /// <summary>What the page says while the runtime gives no report.</summary>
    public const string Unavailable = "The runtime did not give the progress report; the estate is unavailable to this client.";

    private string text = Unavailable;

    /// <summary>The report's text, each line naming the records it rests on.</summary>
    public string Text { get => text; set => Set(ref text, value); }
}

/// <summary>
/// The Goals workspace (the estate's design/goals.md § 8): the estate's goals, and for the one selected its objective, its conditions with
/// their current verdicts, its plan and steps with the principal each reaches from the runtime's machine, spend against its budget from
/// the agent-run ledger, its asks and its evaluations. It reads the runtime's goal view and routed next steps and shows them; it
/// activates, accepts, funds and answers nothing, and takes no step: those are the sponsor's or an operator's, through the command line.
/// </summary>
public sealed class GoalsWorkspace : Document
{
    /// <summary>What the page says while the runtime gives no goal.</summary>
    public const string Unavailable = "The runtime gave no goal; the estate is unavailable to this client.";

    private readonly Func<IEstateApi?> api;
    private readonly Func<Func<CancellationToken, Task>, Task>? execute;

    /// <summary>The pending selection read, for callers that need to wait for it.</summary>
    public Task SelectionTask { get; private set; } = Task.CompletedTask;
    private GoalListRow? selected;
    private long selectionVersion;
    private string heading = string.Empty, objective = string.Empty, acceptance = string.Empty, next = string.Empty, note = Unavailable, flow = string.Empty;
    private string? standingProposalPreview;

    /// <summary>The workspace over the API the shell holds now.</summary>
    public GoalsWorkspace(Func<IEstateApi?> api, Func<Func<CancellationToken, Task>, Task>? execute = null) : base("Goals", "goals")
    {
        this.api = api;
        this.execute = execute;
    }

    /// <summary>The estate's goals.</summary>
    public ObservableCollection<GoalListRow> Goals { get; } = [];

    /// <summary>The goal shown; choosing one shows it.</summary>
    public GoalListRow? Selected
    {
        get => selected;
        set
        {
            if (!Set(ref selected, value)) return;
            selectionVersion++;
            if (!SelectionTask.IsCompleted)
            {
                ClearDetails();
                return;
            }

            SelectionTask = execute is null ? ShowSafelyAsync() : execute(ShowAsync);
        }
    }

    /// <summary>The selected goal's title and status.</summary>
    public string Heading { get => heading; private set => Set(ref heading, value); }

    /// <summary>Its objective, in the sponsor's words.</summary>
    public string Objective { get => objective; private set => Set(ref objective, value); }

    /// <summary>Who sponsors and accepts it, and whether it is ready for its acceptance.</summary>
    public string Acceptance { get => acceptance; private set => Set(ref acceptance, value); }

    /// <summary>What comes next.</summary>
    public string Next { get => next; private set => Set(ref next, value); }

    /// <summary>From 0.9.7 (FIX-205), for a run of a flow, the flow revision it runs: its id, version and hash; empty for any other goal.</summary>
    public string Flow { get => flow; private set { if (Set(ref flow, value)) Raise(nameof(HasFlow)); } }

    /// <summary>True while the goal shown is a run of a flow.</summary>
    public bool HasFlow => flow.Length > 0;

    /// <summary>What the page is, or why it shows nothing.</summary>
    public string Note { get => note; private set => Set(ref note, value); }

    /// <summary>The conditions with their current verdicts.</summary>
    public ObservableCollection<ConditionRow> Conditions { get; } = [];

    /// <summary>The plan's steps with the principal each reaches.</summary>
    public ObservableCollection<StepRow> Steps { get; } = [];

    /// <summary>Step previews and recorded agent runs for the selected goal.</summary>
    public ObservableCollection<RunCardRow> RunCards { get; } = [];

    /// <summary>Whether the runtime gave a run card for any step or agent run.</summary>
    public bool HasRunCards => RunCards.Count > 0;

    /// <summary>Spend against the budget.</summary>
    public ObservableCollection<SpendRow> Spend { get; } = [];

    /// <summary>The goal's asks, the recommendation first.</summary>
    public ObservableCollection<AskRow> Asks { get; } = [];

    /// <summary>The goal's evaluations.</summary>
    public ObservableCollection<EvaluationRow> Evaluations { get; } = [];

    /// <summary>For a run, its stops in the order the flow reaches them, the same stops status shows.</summary>
    public ObservableCollection<StopRow> Stops { get; } = [];

    /// <summary>True while the goal shown is a run with a stop to show.</summary>
    public bool HasStops => Stops.Count > 0;

    /// <summary>From 0.9.4 (GOAL-07), for a standing agent, its state, next occurrence, deferrals and period spend.</summary>
    public ObservableCollection<StandingRow> Standing { get; } = [];

    /// <summary>True while the goal shown is a standing agent.</summary>
    public bool HasStanding => Standing.Count > 0;

    /// <summary>The runtime's standing proposal preview, also read by the command line.</summary>
    public string? StandingProposalPreview
    {
        get => standingProposalPreview;
        private set { if (Set(ref standingProposalPreview, value)) Raise(nameof(HasStandingProposalPreview)); }
    }

    /// <summary>Whether there is a standing proposal preview to show.</summary>
    public bool HasStandingProposalPreview => StandingProposalPreview is not null;

    /// <summary>From 0.9.4 (PROC-18), for a run, each step whose timing gates its start with its due time, before it runs.</summary>
    public ObservableCollection<DueRow> Due { get; } = [];

    /// <summary>True while the goal shown is a run with a due time to show.</summary>
    public bool HasDue => Due.Count > 0;

    /// <summary>From 0.9.4 (PROC-19), for a run, each step's decision: who decided what and why, or that it waits on its decider.</summary>
    public ObservableCollection<DecisionRow> Decisions { get; } = [];

    /// <summary>True while the goal shown is a run with a decision to show.</summary>
    public bool HasDecisions => Decisions.Count > 0;

    /// <summary>Work orders proposed for the goal shown that wait for its sponsor's approval.</summary>
    public ObservableCollection<ProposedRow> Proposed { get; } = [];

    /// <summary>True while the goal shown has a proposed work order waiting for its sponsor.</summary>
    public bool HasProposed => Proposed.Count > 0;

    /// <summary>Reads the goals again and shows the one named, else the one shown, else the first open one.</summary>
    public async Task FillAsync(string? goal = null, CancellationToken cancellationToken = default)
    {
        IEstateApi? estate = api();
        IReadOnlyList<GoalRow> rows;
        try
        {
            rows = estate is null ? [] : await estate.GoalsAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (Exception exception) when ((exception is IOException or InvalidOperationException or HttpRequestException or JsonException) && ClientFailure.FromException(exception) is null)
        {
            Note = "The runtime did not answer: " + exception.Message;
            return;
        }

        string? keep = goal ?? selected?.Id;
        Goals.Clear();
        foreach (GoalRow row in rows)
        {
            Goals.Add(new GoalListRow(row.Id, row.Title, row.Status, row.SponsorName ?? row.Sponsor));
        }

        Note = estate is null ? Unavailable : Goals.Count == 0
            ? "No goal is proposed; vericairn goal propose proposes one."
            : "Each goal from the runtime's records; the steps are routed from the runtime's machine. Activation, acceptance, funding, answers and steps are the sponsor's or an operator's, through vericairn goal and vericairn ask; this page shows them.";
        GoalListRow? chosen = Goals.FirstOrDefault(g => g.Id == keep) ?? Goals.FirstOrDefault(g => g.Status is not ("achieved" or "impossible" or "abandoned")) ?? Goals.FirstOrDefault();
        selected = chosen;
        selectionVersion++;
        Raise(nameof(Selected));
        SelectionTask = ShowAsync(cancellationToken);
        await SelectionTask.ConfigureAwait(true);
    }

    private async Task ShowSafelyAsync()
    {
        try { await ShowAsync(CancellationToken.None).ConfigureAwait(true); }
        catch (Exception exception) when (ClientFailure.FromException(exception) is not null)
        {
            Note = ClientFailure.FromException(exception)!.Message;
        }
    }

    private void ClearDetails()
    {
        Heading = Objective = Acceptance = Next = Flow = string.Empty;
        Conditions.Clear();
        Steps.Clear();
        RunCards.Clear();
        Raise(nameof(HasRunCards));
        Spend.Clear();
        Asks.Clear();
        Evaluations.Clear();
        Stops.Clear();
        Standing.Clear();
        StandingProposalPreview = null;
        Due.Clear();
        Decisions.Clear();
        Proposed.Clear();
        Raise(nameof(HasStanding));
        Raise(nameof(HasStops));
        Raise(nameof(HasDue));
        Raise(nameof(HasDecisions));
        Raise(nameof(HasProposed));
    }

    private async Task ShowAsync(CancellationToken cancellationToken)
    {
        ClearDetails();
        // The shell runs one command at a time. Keep reading until the selected row is the one this command has read.
        long version;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            version = selectionVersion;
            try
            {
                await ShowSelectionAsync(selected, version, cancellationToken).ConfigureAwait(true);
            }
            catch (Exception exception) when (version != selectionVersion && !cancellationToken.IsCancellationRequested
                && ClientFailure.FromException(exception) is not null)
            {
                // A newer selection also supersedes an earlier goal's read failure.
            }
        }
        while (version != selectionVersion);
    }

    private async Task ShowSelectionAsync(GoalListRow? selection, long version, CancellationToken cancellationToken)
    {
        IEstateApi? estate = api();
        if (selection is null || estate is null) return;

        GoalPresentation view;
        bool proposed;
        try
        {
            GoalResponse? goal = await estate.GoalAsync(selection.Id, cancellationToken).ConfigureAwait(true);
            if (version != selectionVersion) return;
            NextResponse? routed = await estate.GoalNextAsync(selection.Id, cancellationToken).ConfigureAwait(true);
            if (version != selectionVersion) return;
            view = GoalPresentation.From(goal?.Json ?? default, routed?.Json ?? default);
            proposed = goal?.Json is { ValueKind: JsonValueKind.Object } details
                && details.TryGetProperty("status", out JsonElement lifecycle) && lifecycle.ValueKind == JsonValueKind.String
                && lifecycle.ValueEquals("proposed");
            foreach (RunCardRow card in RunCardRow.From(routed?.Json ?? default)) RunCards.Add(card);
            Raise(nameof(HasRunCards));
        }
        catch (Exception exception) when ((exception is IOException or InvalidOperationException or HttpRequestException or JsonException) && ClientFailure.FromException(exception) is null)
        {
            if (version == selectionVersion)
            {
                Heading = selection.Title;
                Objective = "The runtime did not answer: " + exception.Message;
            }
            return;
        }

        Heading = view.Heading;
        Objective = view.Objective;
        Acceptance = view.Acceptance;
        Next = view.Next;
        Flow = view.Flow;
        foreach (ConditionRow row in view.Conditions)
        {
            Conditions.Add(row);
        }

        foreach (StepRow row in view.Steps)
        {
            Steps.Add(row);
        }

        foreach (SpendRow row in view.Spend)
        {
            Spend.Add(row);
        }

        foreach (AskRow row in view.Asks)
        {
            Asks.Add(row);
        }

        foreach (EvaluationRow row in view.Evaluations)
        {
            Evaluations.Add(row);
        }

        foreach (StopRow row in view.Stops)
        {
            Stops.Add(row);
        }

        foreach (StandingRow row in view.Standing)
        {
            Standing.Add(row);
        }

        foreach (DueRow row in view.Due)
        {
            Due.Add(row);
        }

        foreach (DecisionRow row in view.Decisions)
        {
            Decisions.Add(row);
        }

        foreach (ProposedRow row in view.Proposed)
        {
            Proposed.Add(row);
        }

        Raise(nameof(HasStops));
        Raise(nameof(HasStanding));
        Raise(nameof(HasDue));
        Raise(nameof(HasDecisions));
        Raise(nameof(HasProposed));

        if (proposed && view.Standing.Count > 0)
        {
            string preview;
            try
            {
                GoalDueResponse? due = await estate.GoalDueAsync(selection.Id, cancellationToken: cancellationToken).ConfigureAwait(true);
                preview = due?.Text ?? "The runtime did not give the standing proposal preview.";
                if (due?.Json is { ValueKind: JsonValueKind.Object } report
                    && report.TryGetProperty("goal", out JsonElement reportedGoal) && reportedGoal.ValueKind == JsonValueKind.Object)
                {
                    if (reportedGoal.TryGetProperty("status", out JsonElement status) && status.ValueKind == JsonValueKind.String
                        && !status.ValueEquals("proposed")) return;
                    if (reportedGoal.TryGetProperty("id", out JsonElement id) && id.ValueKind == JsonValueKind.String
                        && !id.ValueEquals(view.Id))
                        preview = "The goal changed while reading its standing proposal preview. Refresh to see the current proposal.";
                }
            }
            catch (Exception exception) when ((exception is IOException or InvalidOperationException or HttpRequestException or JsonException or NotSupportedException) && ClientFailure.FromException(exception) is null)
            {
                preview = "The standing proposal preview is unavailable. " + exception.Message;
            }

            if (version == selectionVersion) StandingProposalPreview = preview;
        }
    }
}

/// <summary>A product as its record states it.</summary>
public sealed record ProductRow(string Id, string Name, string Slug, string Summary, string Editions, string Surfaces, string? ReleaseProvider = null, IReadOnlyDictionary<string, string>? ReleaseSettings = null, string? Hash = null);

/// <summary>The products of the estate from their records; projects are not a record type of format 1 and the page says so.</summary>
public sealed class ProductsDocument(IReadOnlyList<ProductRow> products) : Document("Products", "products")
{
    /// <summary>The products.</summary>
    public IReadOnlyList<ProductRow> Products { get; } = products;

    /// <summary>What the page cannot show yet.</summary>
    public string Note => Products.Count == 0 ? "No product record yet." : "Projects are added to the record format by the milestone that needs them; until then a product's work is its work orders.";
}

/// <summary>An assignment as the work order page lists it.</summary>
public sealed record AssignmentView(string Id, string Hash, string Contributor, string Attempts, string? LatestResultId, string? LatestResultState, string Summary);

/// <summary>A work order page: the brief, the assignments with their attempts and results, and the actions that start the loop.</summary>
public sealed class WorkOrderDocument : Document
{
    /// <summary>Builds the page from the work order's brief document.</summary>
    public WorkOrderDocument(string key, JsonElement brief, string observation, string communication = "") : base(key, "work-order")
    {
        Key = key;
        Observation = observation;
        Communication = communication;
        JsonElement order = brief.TryGetProperty("workOrder", out JsonElement o) ? o : default;
        Id = Str(order, "id") ?? string.Empty;
        Hash = Str(order, "hash") ?? string.Empty;
        JsonElement body = order.ValueKind == JsonValueKind.Object && order.TryGetProperty("body", out JsonElement b) ? b : default;
        Heading = $"{key}: {Str(body, "title")}";
        Kind2 = Str(body, "kind") ?? string.Empty;
        Intent = Str(body, "intent") ?? string.Empty;
        ExitQuestion = Str(body, "exitQuestion") ?? string.Empty;
        var assignments = new List<AssignmentView>();
        if (brief.TryGetProperty("assignments", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement a in list.EnumerateArray())
            {
                string? latestId = null, latestState = null;
                int attempts = 0;
                if (a.TryGetProperty("attempts", out JsonElement at) && at.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement attempt in at.EnumerateArray())
                    {
                        attempts++;
                        if (attempt.TryGetProperty("result", out JsonElement r) && r.ValueKind == JsonValueKind.Object)
                        {
                            latestId = Str(r, "id");
                            latestState = Str(r, "state");
                        }
                    }
                }

                string outcome = Str(a.TryGetProperty("brief", out JsonElement bb) ? bb : default, "outcome") ?? string.Empty;
                assignments.Add(new AssignmentView(Str(a, "id") ?? string.Empty, Str(a, "hash") ?? string.Empty, Str(a, "contributor") ?? "?", attempts.ToString(CultureInfo.InvariantCulture), latestId, latestState is null ? null : StateLanguage.Label("assignment", latestState), outcome));
            }
        }

        Assignments = assignments;
    }

    /// <summary>Work-order key.</summary>
    public string Key { get; }

    /// <summary>Current revision id.</summary>
    public string Id { get; }

    /// <summary>Current revision hash.</summary>
    public string Hash { get; }

    /// <summary>Key and title.</summary>
    public string Heading { get; }

    /// <summary>ordinary or milestone.</summary>
    public string Kind2 { get; }

    /// <summary>Intent.</summary>
    public string Intent { get; }

    /// <summary>Exit question.</summary>
    public string ExitQuestion { get; }

    /// <summary>The addressed recipient profile and its provenance.</summary>
    public string Communication { get; }

    private string observation = string.Empty;

    /// <summary>The current work observation, including requested claims beside liveness.</summary>
    public string Observation { get => observation; internal set => Set(ref observation, value); }

    /// <summary>Assignments.</summary>
    public IReadOnlyList<AssignmentView> Assignments { get; }

    /// <summary>The selected assignment.</summary>
    public AssignmentView? SelectedAssignment { get; set; }

    private static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>An attempt of an assignment with its result, if any.</summary>
public sealed record AttemptView(string Id, string By, string StartedAt, string Workspace, string Note, string? ResultId, string? ResultState, string? ResultOutcome, string? ResultSummary)
{
    /// <summary>First line.</summary>
    public string Heading => $"{StartedAt}  {Workspace}";

    /// <summary>Second line.</summary>
    public string Detail => ResultId is null ? $"{Note} (no result yet)" : $"result {ResultId[..Math.Min(12, ResultId.Length)]}: {ResultOutcome}; {ResultState}. {ResultSummary}";
}

/// <summary>An assignment page: the brief as delegated, the attempts and their results.</summary>
public sealed class AssignmentDocument : Document
{
    /// <summary>Builds the page from the assignment node of the work order's brief document.</summary>
    public AssignmentDocument(string key, JsonElement assignment, string contributorName, CommunicationProfile? communication = null, RecordResponse? original = null) : base($"Assignment {Str(assignment, "id")?[..12]}", "assignment")
    {
        Key = key;
        Id = Str(assignment, "id") ?? string.Empty;
        Hash = Str(assignment, "hash") ?? string.Empty;
        Contributor = contributorName;
        Heading = $"{key}: assignment {Id[..Math.Min(12, Id.Length)]} to {contributorName}";
        JsonElement brief = assignment.TryGetProperty("brief", out JsonElement b) ? b : default;
        var lines = new List<string> { "Outcome: " + (Str(brief, "outcome") ?? string.Empty) };
        foreach ((string name, string title) in new[] { ("permittedChanges", "Permitted changes"), ("prohibitedEffects", "Prohibited effects"), ("workspace", "Workspace"), ("limits", "Limits"), ("expectedOutputs", "Expected outputs"), ("reviewCriteria", "Review criteria") })
        {
            if (brief.ValueKind == JsonValueKind.Object && brief.TryGetProperty(name, out JsonElement list) && list.ValueKind == JsonValueKind.Array)
            {
                lines.Add(title + ":");
                lines.AddRange(list.EnumerateArray().Select(e => "- " + (e.ValueKind == JsonValueKind.String ? e.GetString() : e.GetRawText())));
            }
        }

        lines.Add("Recovery: " + (Str(brief, "recovery") ?? string.Empty));
        BriefText = string.Join("\n", lines);
        Note = Str(assignment, "note") ?? string.Empty;
        if (communication is not null)
        {
            string complete = original is null ? "\n\nAssignment view (original record unavailable):\n" + assignment.GetRawText()
                : "\n\nComplete original assignment:\n" + original.Envelope.GetRawText();
            BriefText = CommunicationPresentation.Protected(communication, "handoff", Id + " at " + Hash,
                "The delegated outcome, limits and original source follow.", BriefText + complete);
        }

        var attempts = new List<AttemptView>();
        if (assignment.TryGetProperty("attempts", out JsonElement at) && at.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement attempt in at.EnumerateArray())
            {
                JsonElement result = attempt.TryGetProperty("result", out JsonElement r) && r.ValueKind == JsonValueKind.Object ? r : default;
                JsonElement body = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("body", out JsonElement rb) ? rb : default;
                attempts.Add(new AttemptView(Str(attempt, "id") ?? string.Empty, Str(attempt, "by") ?? string.Empty, Str(attempt, "startedAt") ?? string.Empty, Str(attempt, "workspace") ?? string.Empty, Str(attempt, "note") ?? string.Empty, Str(result, "id"), result.ValueKind == JsonValueKind.Object ? StateLanguage.Label("assignment", Str(result, "state")) : null, Str(body, "outcome"), Str(body, "summary")));
            }
        }

        Attempts = attempts;
        LatestResultId = attempts.LastOrDefault(a => a.ResultId is not null)?.ResultId;
    }

    /// <summary>Work-order key.</summary>
    public string Key { get; }

    /// <summary>Assignment id.</summary>
    public string Id { get; }

    internal override string PageIdentity => Id;

    /// <summary>Assignment hash.</summary>
    public string Hash { get; }

    /// <summary>The contributor's name.</summary>
    public string Contributor { get; }

    /// <summary>Heading.</summary>
    public string Heading { get; }

    /// <summary>The brief as delegated.</summary>
    public string BriefText { get; }

    /// <summary>The assigning note.</summary>
    public string Note { get; }

    /// <summary>Attempts, oldest first.</summary>
    public IReadOnlyList<AttemptView> Attempts { get; }

    /// <summary>The selected attempt.</summary>
    public AttemptView? SelectedAttempt { get; set; }

    /// <summary>The latest result, if any.</summary>
    public string? LatestResultId { get; }

    private static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>A principal a work order can be delegated to.</summary>
public sealed record ContributorRow(string Id, string Name, string Kind)
{
    /// <summary>Display.</summary>
    public string Display => $"{Name} ({Kind})";
}

/// <summary>Composes an assignment: the brief's fields, one per line where a list is expected; nothing is sent until Submit.</summary>
public sealed class AssignmentComposer(string workOrderKey, IReadOnlyList<ContributorRow> contributors) : Document($"Assign {workOrderKey}", "composer")
{
    private string outcome = string.Empty, permittedChanges = string.Empty, prohibitedEffects = string.Empty, workspace = string.Empty, limits = string.Empty, expectedOutputs = string.Empty, reviewCriteria = string.Empty, recovery = string.Empty, note = string.Empty, status = "Not sent.";
    private ContributorRow? contributor = contributors.Count > 0 ? contributors[0] : null;
    private bool changed;
    private string? receipt;
    private ContributorRow? unlisted;

    /// <summary>The work order.</summary>
    public string WorkOrderKey { get; } = workOrderKey;

    /// <summary>Principals that can be assigned.</summary>
    public IReadOnlyList<ContributorRow> Contributors { get; } = contributors;

    /// <summary>The chosen contributor.</summary>
    public ContributorRow? Contributor
    {
        get => contributor;
        set
        {
            if (value is not null) unlisted = null;
            SetDraftField(ref contributor, value, ref changed);
        }
    }

    /// <summary>Outcome.</summary>
    public string Outcome { get => outcome; set => SetDraftField(ref outcome, value, ref changed); }

    /// <summary>Permitted changes, one per line.</summary>
    public string PermittedChanges { get => permittedChanges; set => SetDraftField(ref permittedChanges, value, ref changed); }

    /// <summary>Prohibited effects, one per line.</summary>
    public string ProhibitedEffects { get => prohibitedEffects; set => SetDraftField(ref prohibitedEffects, value, ref changed); }

    /// <summary>Workspace, one entry per line, never a machine path.</summary>
    public string Workspace { get => workspace; set => SetDraftField(ref workspace, value, ref changed); }

    /// <summary>Limits, one per line.</summary>
    public string Limits { get => limits; set => SetDraftField(ref limits, value, ref changed); }

    /// <summary>Expected outputs, one per line.</summary>
    public string ExpectedOutputs { get => expectedOutputs; set => SetDraftField(ref expectedOutputs, value, ref changed); }

    /// <summary>Review criteria, one per line.</summary>
    public string ReviewCriteria { get => reviewCriteria; set => SetDraftField(ref reviewCriteria, value, ref changed); }

    /// <summary>Recovery.</summary>
    public string Recovery { get => recovery; set => SetDraftField(ref recovery, value, ref changed); }

    /// <summary>Note.</summary>
    public string Note { get => note; set => SetDraftField(ref note, value, ref changed); }

    /// <summary>What the runtime answered.</summary>
    public string Status { get => status; internal set => Set(ref status, value); }

    /// <summary>The assignment id once written.</summary>
    public string? WrittenId { get; private set; }

    internal override string PageIdentity => WorkOrderKey;

    internal override void TakeDraft(Document previous)
    {
        if (previous is not AssignmentComposer before) return;
        if (before.WrittenId is null || before.changed)
        {
            ContributorRow? chosen = before.unlisted ?? before.Contributor;
            Contributor = Contributors.FirstOrDefault(candidate => candidate.Id == chosen?.Id);
            if (Contributor is null) unlisted = chosen;
            Outcome = before.Outcome;
            PermittedChanges = before.PermittedChanges;
            ProhibitedEffects = before.ProhibitedEffects;
            Workspace = before.Workspace;
            Limits = before.Limits;
            ExpectedOutputs = before.ExpectedOutputs;
            ReviewCriteria = before.ReviewCriteria;
            Recovery = before.Recovery;
            Note = before.Note;
        }

        changed = before.changed;
        WrittenId = before.WrittenId;
        receipt = before.receipt;
        UncertainEffect = before.UncertainEffect;
        ShowNotice(UncertainEffect is not null ? UncertainNotice : receipt ?? Status);
        NotifyCanSubmitChanged();
    }

    internal override bool HasDraftToSubmit => unlisted is null && (WrittenId is null || changed);

    internal string UncertainNotice => UncertainEffect?.Message + UncertainRecovery;

    internal void ShowNotice(string message)
    {
        if (unlisted is not null)
        {
            message += $"\nThe contributor on this form, {unlisted.Display}, is not in the list now.";
            if (UncertainEffect is null) message += " Send the assignment stays off until you choose a contributor.";
        }

        Status = message;
    }

    /// <summary>The brief as the runtime wants it.</summary>
    public JsonElement Brief()
    {
        var brief = new JsonObject
        {
            ["outcome"] = Outcome.Trim(),
            ["sources"] = new JsonArray(),
            ["permittedChanges"] = Lines(PermittedChanges),
            ["prohibitedEffects"] = Lines(ProhibitedEffects),
            ["workspace"] = Lines(Workspace),
            ["limits"] = Lines(Limits),
            ["expectedOutputs"] = Lines(ExpectedOutputs),
            ["reviewCriteria"] = Lines(ReviewCriteria),
            ["recovery"] = Recovery.Trim(),
        };
        using JsonDocument document = JsonDocument.Parse(brief.ToJsonString());
        return document.RootElement.Clone();
    }

    internal sealed record Submission(AssignRequest? Request, string? Refusal);

    internal Submission Capture(string? by)
    {
        if (string.IsNullOrWhiteSpace(by))
            return new(null, "No acting principal: this machine holds no admitted device, so nothing can be authored here.");
        if (Contributor is null)
            return new(null, "Choose a contributor.");
        return new(new AssignRequest(WorkOrderKey, Contributor.Id, by, Brief(), NoteToSend), null);
    }

    private string? NoteToSend => string.IsNullOrWhiteSpace(Note) ? null : Note.Trim();

    private bool Holds(AssignRequest sent) =>
        Contributor?.Id == sent.Contributor && NoteToSend == sent.Note && Brief().GetRawText() == sent.Brief.GetRawText();

    /// <summary>Sends the assignment; the runtime validates and signs.</summary>
    public Task SubmitAsync(IEstateApi api, string? by, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(api);
        return CanSubmit ? SendAsync(api, Capture(by), cancellationToken) : Task.CompletedTask;
    }

    internal async Task SendAsync(IEstateApi api, Submission submission, CancellationToken cancellationToken)
    {
        if (submission.Request is not { } request)
        {
            ShowNotice(submission.Refusal!);
            return;
        }

        WriteOutcome outcome = await api.AssignAsync(request, cancellationToken: cancellationToken).ConfigureAwait(true);
        if (outcome.Written is { } written)
        {
            WrittenId = written.Id;
            changed = !Holds(request);
            receipt = WithProblem($"Written: assignment {written.Id} ({written.Hash[..19]}...).", outcome.Problem);
            ShowNotice(receipt);
            NotifyCanSubmitChanged();
        }
        else
        {
            ShowNotice(Refusal(outcome.Problem));
        }
    }

    internal static string WithProblem(string stored, Problem? problem) =>
        problem is null ? stored : stored + "\n" + Refusal(problem);

    internal static string Refusal(Problem? problem)
    {
        if (problem is null)
        {
            return "Refused.";
        }

        var lines = new List<string> { $"{problem.Code}: {problem.Message}" };
        lines.AddRange(problem.Findings.Select(f => $"{f.Severity.ToUpperInvariant()} {f.Code} {f.Location}: {f.Message}"));
        return string.Join("\n", lines);
    }

    private static JsonArray Lines(string text) => new(text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Select(l => (JsonNode)l).ToArray());
}

/// <summary>A result awaiting a person.</summary>
public sealed record InboxRow(string Key, string AssignmentId, string ResultId, string Contributor, string Outcome, string State)
{
    /// <summary>First line.</summary>
    public string Heading => $"{Key}: result {ResultId[..Math.Min(12, ResultId.Length)]} from {Contributor}";

    /// <summary>Second line.</summary>
    public string Detail => $"{Outcome}; {State}";
}

/// <summary>Results across the estate that await review, from the status document.</summary>
public sealed class ResultInboxDocument(IReadOnlyList<InboxRow> rows) : Document("Result inbox", "inbox")
{
    /// <summary>The rows.</summary>
    public IReadOnlyList<InboxRow> Rows { get; } = rows;

    /// <summary>The selected row.</summary>
    public InboxRow? Selected { get; set; }

    /// <summary>What the inbox holds.</summary>
    public string Note => Rows.Count == 0 ? "No result awaits review." : $"{Rows.Count} result(s) await review; each is a claim to inspect. Enter opens the review workspace.";
}

/// <summary>An existing review of the subject, selectable as the basis of an acceptance.</summary>
public sealed class ReviewRow(string id, string by, string independence, string outcome, string summary, JsonElement findings = default, string hash = "") : Observable
{
    private bool selected;
    private bool isNew;

    internal string Hash { get; } = hash;
    internal bool IsNew { get => isNew; set { if (Set(ref isNew, value)) Raise(nameof(Display)); } }

    /// <summary>Record id.</summary>
    public string Id { get; } = id;

    /// <summary>Reviewer.</summary>
    public string By { get; } = by;

    /// <summary>Display.</summary>
    public string Display => (IsNew ? "New review: " : string.Empty) + Name;

    internal string Name => $"{Id[..Math.Min(12, Id.Length)]} {independence} {outcome}: {summary}";

    /// <summary>Every recorded finding, with its severity and location, independent of presentation depth.</summary>
    public string Findings { get; } = DescribeFindings(findings);

    /// <summary>Whether the acceptance cites it.</summary>
    public bool Selected { get => selected; set => Set(ref selected, value); }

    private static string DescribeFindings(JsonElement findings)
    {
        if (findings.ValueKind != JsonValueKind.Array)
        {
            return "Review findings unavailable; inspect the original record.";
        }

        if (findings.GetArrayLength() == 0)
        {
            return "No findings recorded.";
        }

        static string Field(JsonElement finding, string name) => finding.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
        return string.Join('\n', findings.EnumerateArray().Select(f =>
            Field(f, "severity") + ": " + Field(f, "summary") + (Field(f, "location") is { Length: > 0 } location ? " (" + location + ")" : string.Empty)));
    }
}

/// <summary>
/// The review and decision workspace for one exact result: what was claimed, the evidence and limitations, the reviews on
/// record, and the drafts of a review and an acceptance pinned to the result's hash. The client shows what it will send and
/// what the runtime answered; it decides neither independence nor authority.
/// </summary>
public sealed class ReviewWorkspace : Document
{
    private const string UncertainPreparation = "The previous send's outcome is unknown.";
    private const string ReviewRoleUnavailable = "The acting principal's role details are unavailable. Refresh and reopen the subject before sending a review.";
    private static readonly string[] FactTypes = ["acceptance", "amendment", "work-status", "verification", "retirement", "attempt", "result"];
    private Dictionary<string, string> seenReviews;
    private bool sending;
    private bool reviewChanged;
    private bool acceptanceChanged;
    private readonly List<ReviewRow> unlisted = [];
    private string? receipt;
    private PreparedAction prepared;
    private string reviewOutcome = "pass", reviewSummary = string.Empty, reviewFindings = string.Empty, acceptanceStatement = string.Empty, status = "Nothing sent.", preparedState = string.Empty;

    /// <summary>A workspace over a record (a result or a work order), pinned to its hash and to the facts about it now.</summary>
    public ReviewWorkspace(RecordResponse subject, string facts, string heading, string summaryText, IReadOnlyList<ReviewRow> reviews, string actingPrincipal, string? actingRole) : base(heading, "review")
    {
        SubjectId = subject.Id;
        prepared = new PreparedAction("review-and-acceptance", subject.Type, subject.Id, subject.Hash, facts);
        Heading = heading;
        SummaryText = summaryText;
        Reviews = new ObservableCollection<ReviewRow>(reviews);
        foreach (ReviewRow review in Reviews) review.PropertyChanged += BasisChanged;
        seenReviews = reviews.ToDictionary(review => review.Id, review => review.Hash, StringComparer.Ordinal);
        string author = subject.Envelope.TryGetProperty("by", out JsonElement by) ? by.GetString() ?? string.Empty : string.Empty;
        SelfAcceptance = author == actingPrincipal;
        Independence = SelfAcceptance ? "self" : actingRole switch
        {
            null => null,
            "operator" => "operator",
            _ => "independent-agent",
        };
        ActingPrincipal = actingPrincipal;
    }

    /// <summary>The outcomes a review can state.</summary>
    public static IReadOnlyList<string> Outcomes { get; } = ["pass", "findings", "fail"];

    /// <summary>The record under review.</summary>
    public string SubjectId { get; }

    /// <summary>What the client will declare to the runtime; the runtime verifies both against the records.</summary>
    public string Declaration
    {
        get
        {
            if (ActingPrincipal.Length == 0)
                return "No acting principal: this machine holds no admitted device, so nothing can be sent from here.";
            string self = SelfAcceptance ? "true" : "false";
            return Independence is null
                ? $"Acting as {ActingPrincipal}. {ReviewRoleUnavailable} The acceptance will state self = {self}."
                : $"Acting as {ActingPrincipal}. The review will state independence '{Independence}' and the acceptance self = {self}, both derived from who authored the subject; the runtime checks them.";
        }
    }

    /// <summary>The pinned subject and facts; re-pinned after a write of this workspace's own, which the person has just seen.</summary>
    public PreparedAction Prepared { get => prepared; private set => Set(ref prepared, value); }

    /// <summary>Heading.</summary>
    public string Heading { get; }

    /// <summary>The claim and its evidence, rendered.</summary>
    public string SummaryText { get; }

    /// <summary>Reviews of the subject on record.</summary>
    public ObservableCollection<ReviewRow> Reviews { get; }

    /// <summary>The review independence the runtime will verify, or null when the role needed to determine it is unavailable.</summary>
    public string? Independence { get; }

    /// <summary>Whether the acceptance would be a self-acceptance, derived the same way.</summary>
    public bool SelfAcceptance { get; }

    /// <summary>The acting principal.</summary>
    public string ActingPrincipal { get; }

    /// <summary>pass, findings or fail.</summary>
    public string ReviewOutcome { get => reviewOutcome; set => SetDraftField(ref reviewOutcome, value, ref reviewChanged); }

    /// <summary>What was reviewed and how.</summary>
    public string ReviewSummary { get => reviewSummary; set => SetDraftField(ref reviewSummary, value, ref reviewChanged); }

    /// <summary>Findings, one per line, optionally prefixed with error:, warning: or info:.</summary>
    public string ReviewFindings { get => reviewFindings; set => SetDraftField(ref reviewFindings, value, ref reviewChanged); }

    /// <summary>The acceptance statement.</summary>
    public string AcceptanceStatement { get => acceptanceStatement; set { if (Set(ref acceptanceStatement, value)) ChangeAcceptance(); } }

    /// <summary>What the runtime answered last.</summary>
    public string Status { get => status; internal set => Set(ref status, value); }

    /// <summary>The prepared action's state, including any unresolved send.</summary>
    public string PreparedState
    {
        get => preparedState;
        private set => Set(ref preparedState, value);
    }

    internal override void OnUncertainEffectChanged()
    {
        if (UncertainEffect is not null) PreparedState = UncertainPreparation;
    }

    /// <summary>Last written record id.</summary>
    public string? WrittenId { get; private set; }

    internal override string PageIdentity => SubjectId;
    internal bool NeedsAttention { get; private set; }

    /// <summary>Whether the review form can send its current draft.</summary>
    public bool CanSubmitReview => UncertainEffect is null && (WrittenId is null || reviewChanged);

    /// <summary>Whether the acceptance form can send its current draft.</summary>
    public bool CanSubmitAcceptance => UncertainEffect is null && unlisted.Count == 0 && (WrittenId is null || acceptanceChanged);

    internal override bool HasDraftToSubmit => CanSubmitReview || CanSubmitAcceptance;

    internal override void NotifyCanSubmitChanged()
    {
        base.NotifyCanSubmitChanged();
        Raise(nameof(CanSubmitReview));
        Raise(nameof(CanSubmitAcceptance));
    }

    internal bool CanSend(string type) => type == "review" ? CanSubmitReview : CanSubmitAcceptance;

    private void BasisChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ReviewRow.Selected)) ChangeAcceptance();
    }

    private void ChangeAcceptance()
    {
        acceptanceChanged = true;
        unlisted.Clear();
        NotifyCanSubmitChanged();
    }

    internal override void TakeDraft(Document previous)
    {
        if (previous is not ReviewWorkspace before) return;
        if (before.WrittenId is null || before.reviewChanged)
            (ReviewOutcome, ReviewSummary, ReviewFindings) = (before.ReviewOutcome, before.ReviewSummary, before.ReviewFindings);
        if (before.WrittenId is null || before.acceptanceChanged)
        {
            AcceptanceStatement = before.AcceptanceStatement;
            Check(before.Checked());
        }

        (reviewChanged, acceptanceChanged) = (before.reviewChanged, before.acceptanceChanged);
        WrittenId = before.WrittenId;
        receipt = before.receipt;
        UncertainEffect = before.UncertainEffect;
        ShowNotice(UncertainEffect is not null ? UncertainNotice : receipt ?? Status, needsAttention: UncertainEffect is not null || unlisted.Count != 0);
        NotifyCanSubmitChanged();
    }

    internal string UncertainNotice => UncertainEffect?.Message + UncertainRecovery;

    internal void ShowNotice(string message, bool needsAttention = true)
    {
        NeedsAttention = needsAttention;
        if (unlisted.Count != 0)
        {
            message += $"\nNo longer on record as you checked it: {string.Join("; ", unlisted.Select(review => review.Name))}. Look at the reviews that are checked now.";
            if (UncertainEffect is null) message += " Send the acceptance stays off until you change the acceptance.";
        }

        Status = message;
    }

    internal sealed record Submission(NewRecordRequest Record, IEstateApi Api, IEstateConnection? Connection,
        PreparedAction Pin, IReadOnlyDictionary<string, string> SeenReviews);

    internal Submission Capture(IEstateApi api, string type) =>
        new(new NewRecordRequest(type, ActingPrincipal, Body(type), Prepared.Subject), api, OpenedConnection, Prepared, seenReviews);

    private JsonElement Body(string type)
    {
        JsonObject body;
        if (type == "review")
        {
            var findings = new JsonArray();
            foreach (string line in ReviewFindings.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
            {
                string severity = "info";
                string text = line;
                foreach (string prefix in new[] { "error", "warning", "info" })
                {
                    if (line.StartsWith(prefix + ":", StringComparison.OrdinalIgnoreCase))
                    {
                        severity = prefix;
                        text = line[(prefix.Length + 1)..].Trim();
                    }
                }

                findings.Add(new JsonObject { ["severity"] = severity, ["summary"] = text });
            }

            body = new JsonObject { ["independence"] = Independence, ["outcome"] = ReviewOutcome, ["summary"] = ReviewSummary.Trim(), ["findings"] = findings };
        }
        else
        {
            body = new JsonObject
            {
                ["statement"] = AcceptanceStatement.Trim(),
                ["basis"] = new JsonArray(Reviews.Where(review => review.Selected).Select(review => (JsonNode)review.Id).ToArray()),
                ["self"] = SelfAcceptance,
            };
        }

        return JsonSerializer.SerializeToElement(body);
    }

    // An edit made while the request was on its way counts when the form no longer holds what was sent.
    private void Acknowledge(NewRecordRequest sent)
    {
        if (sent.Type == "review") reviewChanged = Body("review").GetRawText() != sent.Body.GetRawText();
        else acceptanceChanged = AcceptanceStatement.Trim() != Field(sent.Body, "statement")
            || !sent.Body.GetProperty("basis").EnumerateArray().Select(id => id.GetString()).ToHashSet().SetEquals(Checked().Select(review => review.Id));
        NotifyCanSubmitChanged();
    }

    // What the person checked, also where the list no longer shows it.
    private IReadOnlyList<ReviewRow> Checked() => [.. Reviews.Where(review => review.Selected), .. unlisted];

    private void Check(IReadOnlyList<ReviewRow> chosen)
    {
        var gone = new List<ReviewRow>();
        foreach (ReviewRow review in chosen)
        {
            if (Reviews.FirstOrDefault(row => row.Id == review.Id && row.Hash == review.Hash) is { } listed) listed.Selected = true;
            else gone.Add(review);
        }

        unlisted.Clear();
        unlisted.AddRange(gone);
    }

    /// <summary>Checks the pinned subject against the runtime; false when the draft must not be sent.</summary>
    public async Task<bool> CheckPreparedAsync(IEstateApi api, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(api);
        return await RecheckAsync(api, Prepared, seenReviews, cancellationToken).ConfigureAwait(true);
    }

    internal Task<bool> CheckSubmissionAsync(Submission submission, CancellationToken token)
    {
        if (submission.Record.Type == "review" && submission.Record.By.Length != 0 && Independence is null)
        {
            ShowNotice(ReviewRoleUnavailable + " Your draft is kept and nothing was sent.");
            return Task.FromResult(false);
        }

        return RecheckAsync(submission.Api, submission.Pin, submission.SeenReviews, token);
    }

    private async Task<bool> RecheckAsync(IEstateApi api, PreparedAction pin, IReadOnlyDictionary<string, string> seen, CancellationToken token)
    {
        NeedsAttention = false;
        string kept = UncertainEffect is null ? "Your draft is kept and nothing was sent" : "Your draft is kept";
        RecordResponse? current;
        string facts;
        try
        {
            current = await api.RecordAsync(SubjectId, cancellationToken: token).ConfigureAwait(true);
            facts = await ReadFactsAsync(api, SubjectId, token).ConfigureAwait(true);
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            return ShowCheckResult($"The subject or its facts could not be checked. Check the subject again. {kept}.");
        }

        IReadOnlyList<ReviewRow> latest;
        try
        {
            latest = await ReadReviewsAsync(api, SubjectId, token).ConfigureAwait(true);
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            return ShowCheckResult($"The reviews could not be read. Check the subject again. {kept}.");
        }

        PreparedState state = PreparedAction.Check(pin, current, IncludeFacts(facts, latest.Select(row => row.Id)));
        bool reviewsChanged = latest.Count != seen.Count || latest.Any(row => !IsSeen(row, seen));
        if (reviewsChanged)
        {
            ShowReviews(latest, seen);
            if (state == Presentation.PreparedState.Reusable) state = Presentation.PreparedState.NeedsReview;
        }

        string label = state switch
        {
            Presentation.PreparedState.NeedsReview when reviewsChanged => $"needs review: the reviews on record changed. {kept}",
            Presentation.PreparedState.NeedsReview when UncertainEffect is not null => $"needs review: new records about the subject appeared since this was prepared. {kept}",
            _ => PreparedAction.Label(state),
        };
        if (state == Presentation.PreparedState.NeedsReview)
            label += ". Review what changed and reopen the subject before sending.";
        if (state == Presentation.PreparedState.Withdrawn)
            label += ". Open the current subject to start a new draft.";
        return ShowCheckResult(label, reusable: state == Presentation.PreparedState.Reusable);
    }

    internal bool ShowCheckResult(string message, bool reusable = false)
    {
        PreparedState = reusable && UncertainEffect is not null
            ? "The check found no changes to the preparation. " + UncertainPreparation
            : message;
        if (UncertainEffect is not null) ShowNotice(UncertainNotice);
        else if (!reusable) ShowNotice(message);
        return reusable && UncertainEffect is null;
    }

    /// <summary>Sends the review as it stood when requested.</summary>
    public Task SubmitReviewAsync(IEstateApi api, CancellationToken cancellationToken = default) =>
        SubmitAsync(api, "review", cancellationToken);

    /// <summary>Sends the acceptance with the reviews selected when requested.</summary>
    public Task SubmitAcceptanceAsync(IEstateApi api, CancellationToken cancellationToken = default) =>
        SubmitAsync(api, "acceptance", cancellationToken);

    private async Task SubmitAsync(IEstateApi api, string type, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(api);
        if (sending || !CanSend(type)) return;
        Submission request = Capture(api, type);
        sending = true;
        try
        {
            if (await CheckSubmissionAsync(request, token).ConfigureAwait(true))
                await SendAsync(request, token).ConfigureAwait(true);
        }
        finally { sending = false; }
    }

    internal async Task SendAsync(Submission submission, CancellationToken token)
    {
        NeedsAttention = false;
        NewRecordRequest request = submission.Record;
        IEstateApi api = submission.Api;
        if (request.By.Length == 0)
        {
            ShowNotice("No acting principal. Select an admitted principal and reopen the subject. Your draft is kept and nothing was sent.");
            return;
        }

        token.ThrowIfCancellationRequested();
        WriteOutcome outcome;
        try
        {
            outcome = await api.NewRecordAsync(request, cancellationToken: token).ConfigureAwait(true);
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            ClientFailure? failure = ClientFailure.FromException(exception);
            if (exception is not IClientOperationFailure && failure?.Code != "refused")
            {
                var unknown = new ClientUnavailableException(true, exception);
                UncertainEffect = ClientFailure.FromException(unknown);
                ShowNotice(UncertainNotice);
                throw unknown;
            }

            if (failure?.OutcomeUnknown == true) UncertainEffect = failure;
            ShowNotice(UncertainEffect is not null ? UncertainNotice : failure?.Message ?? exception.Message);
            throw;
        }

        RecordWritten? written = outcome.Written;
        if (written is null && outcome.Problem is null)
        {
            var unknown = new ClientUnavailableException(true, new InvalidOperationException("The write returned no receipt or refusal."));
            UncertainEffect = ClientFailure.FromException(unknown);
            ShowNotice(UncertainNotice);
            throw unknown;
        }

        string result = written is null ? AssignmentComposer.Refusal(outcome.Problem) : $"Written: {request.Type} {written.Id}.";
        ReviewRow? ownReview = null;
        if (written is not null)
        {
            WrittenId = written.Id;
            receipt = AssignmentComposer.WithProblem(result, outcome.Problem);
            Prepared = submission.Pin with { Facts = IncludeFacts(submission.Pin.Facts, [written.Id]) };
            if (request.Type == "review")
            {
                seenReviews = new Dictionary<string, string>(submission.SeenReviews, StringComparer.Ordinal) { [written.Id] = written.Hash };
                ownReview = ToReview(written.Id, written.Hash, request.By, request.Body);
                ownReview.PropertyChanged += BasisChanged;
                Reviews.Add(ownReview);
            }
        }

        try
        {
            string laterNotice = string.Empty;
            try
            {
                IReadOnlyList<ReviewRow> latest = await ReadReviewsAsync(api, SubjectId, token).ConfigureAwait(true);
                if (latest.Any(review => !IsSeen(review, seenReviews)))
                {
                    if (ownReview is not null && !latest.Any(row => row.Id == ownReview.Id))
                        latest = [.. latest, ownReview];
                    ShowReviews(latest, seenReviews);
                    laterNotice = "A new review arrived while the request was on its way. Review it and reopen the subject before sending again.";
                    PreparedState = "needs review: the review list changed while this request was on its way";
                }
            }
            catch (Exception exception) when (IsReadFailure(exception))
            {
                laterNotice = "Later reviews could not be read. Check the subject to see the latest reviews.";
                PreparedState = "The review list is unknown until the next check.";
            }

            if (written is not null)
            {
                if (await HasStoredSignatureAsync(api, written, token).ConfigureAwait(true))
                    result = $"Written: {request.Type} {written.Id}. The stored record is signed.";
                result = AssignmentComposer.WithProblem(result, outcome.Problem);
                receipt = result;
            }

            if (laterNotice.Length != 0) result += "\n" + laterNotice;
            ShowNotice(result, needsAttention: written is null || outcome.Problem is not null || laterNotice.Length != 0);
        }
        finally
        {
            // The receipt is on the page now: what the form holds is compared with what was sent, and a Send that turns off with the focus
            // has the receipt to give it to.
            if (written is not null) Acknowledge(request);
        }
    }

    internal static string IncludeFacts(string facts, IEnumerable<string> ids) =>
        string.Join(",", facts.Split(',', StringSplitOptions.RemoveEmptyEntries).Concat(ids).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    internal static async Task<string> ReadFactsAsync(IEstateApi api, string subjectId, CancellationToken token)
    {
        var ids = new List<string>();
        foreach (string type in FactTypes)
        {
            IReadOnlyList<RecordResponse> records = await api.RecordsAsync(type, cancellationToken: token).ConfigureAwait(true);
            ids.AddRange(records.Where(record => NamesSubject(record, subjectId)).Select(record => record.Id));
        }

        return IncludeFacts(string.Empty, ids);
    }

    internal static async Task<IReadOnlyList<ReviewRow>> ReadReviewsAsync(IEstateApi api, string subjectId, CancellationToken token)
    {
        IReadOnlyList<RecordResponse> records = await api.RecordsAsync("review", cancellationToken: token).ConfigureAwait(true);
        return records.Where(record => NamesSubject(record, subjectId))
            .Select(record => ToReview(record.Id, record.Hash, Field(record.Envelope, "by"),
                record.Envelope.TryGetProperty("body", out JsonElement body) ? body : default)).ToArray();
    }

    private static bool NamesSubject(RecordResponse record, string subjectId) =>
        record.Envelope.TryGetProperty("subject", out JsonElement subject) && Field(subject, "id") == subjectId;

    private static string Field(JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()! : string.Empty;

    private static ReviewRow ToReview(string id, string hash, string by, JsonElement body) =>
        new(id, by, Field(body, "independence"), Field(body, "outcome"), Field(body, "summary"),
            body.ValueKind == JsonValueKind.Object && body.TryGetProperty("findings", out JsonElement findings) ? findings : default, hash);

    private static bool IsSeen(ReviewRow row, IReadOnlyDictionary<string, string> seen) =>
        seen.TryGetValue(row.Id, out string? hash) && hash == row.Hash;

    private void ShowReviews(IReadOnlyList<ReviewRow> latest, IReadOnlyDictionary<string, string> seen)
    {
        IReadOnlyList<ReviewRow> chosen = Checked();
        var displayed = Reviews.ToDictionary(row => row.Id, StringComparer.Ordinal);
        foreach (ReviewRow review in Reviews) review.PropertyChanged -= BasisChanged;
        Reviews.Clear();
        foreach (ReviewRow fresh in latest)
        {
            ReviewRow row = displayed.TryGetValue(fresh.Id, out ReviewRow? previous) && previous.Hash == fresh.Hash ? previous : fresh;
            row.IsNew = !IsSeen(row, seen);
            Reviews.Add(row);
        }

        Check(chosen);
        foreach (ReviewRow review in Reviews) review.PropertyChanged += BasisChanged;
        NotifyCanSubmitChanged();
    }

    internal static bool IsReadFailure(Exception exception) =>
        exception is OperationCanceledException or TimeoutException or IOException or HttpRequestException
            or InvalidOperationException or UnauthorizedAccessException or JsonException or ArgumentException;

    private static async Task<bool> HasStoredSignatureAsync(IEstateApi api, RecordWritten receipt, CancellationToken token)
    {
        try
        {
            RecordResponse? record = await api.RecordAsync(receipt.Id, cancellationToken: token).ConfigureAwait(true);
            return record is not null && record.Hash == receipt.Hash && record.Envelope.TryGetProperty("signatures", out JsonElement signatures)
                && signatures.ValueKind == JsonValueKind.Array && signatures.GetArrayLength() > 0;
        }
        catch (Exception exception) when (IsReadFailure(exception)) { return false; }
    }
}

/// <summary>Two records side by side with their difference; the raw sides are the alternative inspection path.</summary>
public sealed class ComparisonDocument(string title, string leftTitle, string leftText, string rightTitle, string rightText) : Document(title, "comparison")
{
    internal (string? Left, string Right)? ComparedRecords { get; init; }

    internal override string PageIdentity => ComparedRecords is { } records ? $"{records.Left}:{records.Right}" : base.PageIdentity;

    /// <summary>Left heading.</summary>
    public string LeftTitle { get; } = leftTitle;

    /// <summary>Left raw text.</summary>
    public string LeftText { get; } = leftText;

    /// <summary>Right heading.</summary>
    public string RightTitle { get; } = rightTitle;

    /// <summary>Right raw text.</summary>
    public string RightText { get; } = rightText;

    /// <summary>The difference, one mark per line.</summary>
    public string DiffText { get; } = Diff.Render(Diff.Lines(leftText, rightText));

    /// <summary>Counts.</summary>
    public string Summary { get; } = Count(leftText, rightText);

    private static string Count(string left, string right)
    {
        IReadOnlyList<DiffLine> lines = Diff.Lines(left, right);
        return $"{lines.Count(l => l.Mark == '-')} removed, {lines.Count(l => l.Mark == '+')} added, {lines.Count(l => l.Mark == ' ')} unchanged";
    }
}

/// <summary>The runtime workspace: the daemon's state and health, the install plan, and the consequential actions that follow the plan.</summary>
public sealed class RuntimeDocument : Document
{
    private bool canManage = true;

    /// <summary>Whether this client is on the runtime's machine.</summary>
    public bool CanManage { get => canManage; set => Set(ref canManage, value); }

    private string label = string.Empty, where = string.Empty, health = "No daemon answers.", plan = string.Empty, output = string.Empty, acting = string.Empty;
    private bool planShown;

    /// <summary>The runtime workspace.</summary>
    public RuntimeDocument() : base("Runtime", "runtime")
    {
    }

    /// <summary>The runtime state's label.</summary>
    public string Label { get => label; set => Set(ref label, value); }

    /// <summary>Where the daemon is, in words.</summary>
    public string Where { get => where; set => Set(ref where, value); }

    /// <summary>What the daemon reports about itself.</summary>
    public string Health { get => health; set => Set(ref health, value); }

    /// <summary>The per-user service unit and commands, as the command line printed them.</summary>
    public string Plan { get => plan; set => Set(ref plan, value); }

    /// <summary>Whether the plan has been shown in this workspace; install and uninstall wait for it.</summary>
    public bool PlanShown { get => planShown; set => Set(ref planShown, value); }

    /// <summary>What the last command printed.</summary>
    public string Output { get => output; set => Set(ref output, value); }

    /// <summary>The acting principal, repeated here because the workspace acts.</summary>
    public string Acting { get => acting; set => Set(ref acting, value); }
}

/// <summary>One destination of a release as the records show it, with the four stages the design keeps apart.</summary>
public sealed record DestinationRow(string Identity, string Version, string Repository, string OperationId, string OperationStatus, string? Run, string? ReleaseId, string? ReleaseStatus, string Preparation, string Submission, string ExternalReview, string Availability, string Provider = "", string? Product = null)
{
    /// <summary>The runtime's disposition and available next step for an exposure stop.</summary>
    public ExposureStopView? ExposureStop { get; init; }

    /// <summary>The runtime's format-3 destination evidence and edition authority.</summary>
    public ReleaseDestinationStatus? Evidence { get; init; }

    /// <summary>Whether the available records leave the destination evidence unresolved.</summary>
    public bool EvidenceUnavailable { get; init; }

    internal bool EarlierRuntimeBinding { get; init; }

    internal bool UsesDestinationBinding => Evidence is not null || EarlierRuntimeBinding;

    /// <summary>Whether the operator retired this edition.</summary>
    public bool IsHistorical => Evidence?.EditionStatus == "retired";

    /// <summary>First line.</summary>
    public string Heading => $"{Version} at {Repository} through {Provider}: {StateLanguage.Label("operation", OperationStatus)}"
        + (ReleaseStatus is null ? string.Empty : $"; release {StateLanguage.Label("release", ReleaseStatus)}")
        + (Evidence?.EditionStatus switch
        {
            "active" => "; authorized edition",
            "retired" => "; historical edition",
            _ => string.Empty,
        });

    /// <summary>The recorded stages, last provider observation and any authorized successor.</summary>
    public string Detail => $"preparation: {Preparation}. submission: {Submission}. external review: {ExternalReview}. observed availability: {Availability}."
        + (Evidence?.ProviderObservation is string observation ? $" Last provider observation: {observation}" : string.Empty)
        + (IsHistorical && Evidence?.ActiveVersion is string active ? $" Authorized edition: {active}." : string.Empty);
}

/// <summary>One setting the selected provider declares, as the release form shows it: the product's declared value, or empty for the provider's default.</summary>
public sealed class SettingField(ProviderSettingRow setting, string? declared) : Observable
{
    private string value = declared ?? string.Empty;

    /// <summary>The setting's name, which is also the field's accessible name.</summary>
    public string Name { get; } = setting.Name;

    /// <summary>What the setting is.</summary>
    public string Summary { get; } = setting.Summary;

    /// <summary>Whether the provider refuses without it.</summary>
    public bool Required { get; } = setting.Required;

    /// <summary>The label: name, and where the value comes from when the field is left empty.</summary>
    public string Label => Name + (declared is not null ? " (declared on the product)" : setting.Default is not null ? $" (default {setting.Default} when empty)" : setting.Required ? " (required)" : " (optional)");

    /// <summary>The value the request carries; empty means the product's or the provider's.</summary>
    public string Value { get => value; set => Set(ref this.value, value); }
}

/// <summary>
/// The release workspace over a provider's intent-then-effect flow: the provider and its declared settings (the product's
/// declared destination preselects them; nothing is selected for a product that declares none, or one the runtime cannot reach,
/// even after another product's provider was selected), submit (the intent is recorded before the dispatch), observe (the run,
/// the draft, the publication), accept the exact candidate, and the operator's manual publication shown as a command the client
/// never runs.
/// </summary>
public sealed partial class ReleaseWorkspace : Document
{
    private string version = string.Empty, commit = string.Empty, reconciliation = string.Empty, qualified = string.Empty, limitations = string.Empty, signing = "unsigned developer build", cancelReason = string.Empty, status = "Nothing sent.", publish = string.Empty;
    private ProductRow? product;
    private ProviderRow? provider;
    private DestinationRow? selected;
    private PublicationTarget? publicationTarget;
    private string? publicationCandidate;

    private sealed record PublicationTarget(string? Product, string Version, string? Provider, string? Destination);

    /// <summary>The release workspace over the products and the release providers the runtime can reach.</summary>
    public ReleaseWorkspace(IReadOnlyList<ProductRow> products, IReadOnlyList<ProviderRow> providers) : base("Releases", "release")
    {
        Products = products;
        Providers = providers;
        Product = products.Count > 0 ? products[0] : null;
    }

    /// <summary>Destinations: one per release operation on record.</summary>
    public ObservableCollection<DestinationRow> Destinations { get; } = [];

    /// <summary>Release records.</summary>
    public ObservableCollection<ReleaseRowView> Releases { get; } = [];

    /// <summary>The selected destination; observe and accept act on it.</summary>
    public DestinationRow? Selected
    {
        get => selected;
        set
        {
            if (!Set(ref selected, value)) return;
            ClearRecoveryPreview();
            Raise(nameof(HasRecovery));
            Raise(nameof(RecoveryDetails));
            Raise(nameof(CanPreviewRecovery));
            Raise(nameof(NeedsRecoveryHandoff));
            Raise(nameof(CanResumeRelease));
            Raise(nameof(CanReconcileRelease));
            Raise(nameof(Publish));
            Raise(nameof(CanAcceptDestination));
        }
    }

    /// <summary>Whether this selection can be used to start an acceptance.</summary>
    public bool CanAcceptDestination => Selected is not { IsHistorical: true } and not { EvidenceUnavailable: true };

    /// <summary>Products a release can belong to.</summary>
    public IReadOnlyList<ProductRow> Products { get; }

    /// <summary>The release providers the runtime can reach on its machine.</summary>
    public IReadOnlyList<ProviderRow> Providers { get; }

    /// <summary>The settings the selected provider declares, filled from the product's declaration.</summary>
    public ObservableCollection<SettingField> Settings { get; } = [];

    /// <summary>
    /// The product; its declared destination selects its provider. A product that declares none, or one the runtime cannot reach,
    /// clears the selection and its setting fields, so that no provider chosen for another product carries over to this one.
    /// </summary>
    public ProductRow? Product
    {
        get => product;
        set
        {
            if (Set(ref product, value))
            {
                Commit = string.Empty;
                SelectedProvider = value?.ReleaseProvider is string declared ? Providers.FirstOrDefault(p => p.Provider == declared) : null;
                RebuildSettings();
                Raise(nameof(Publish));
            }
        }
    }

    /// <summary>The provider the release goes through; chosen by the person or by the product's declaration, never by default.</summary>
    public ProviderRow? SelectedProvider
    {
        get => provider;
        set
        {
            if (Set(ref provider, value))
            {
                RebuildSettings();
            }
        }
    }

    /// <summary>Version to release.</summary>
    public string Version { get => version; set { if (Set(ref version, value)) Raise(nameof(Publish)); } }

    /// <summary>The exact prepared commit the runtime evaluates before dispatch.</summary>
    public string Commit { get => commit; set => Set(ref commit, value); }

    /// <summary>How an earlier failed, canceled or uncertain attempt was settled; required for a retry.</summary>
    public string Reconciliation { get => reconciliation; set => Set(ref reconciliation, value); }

    /// <summary>Qualified platforms for the candidate, one per line.</summary>
    public string Qualified { get => qualified; set => Set(ref qualified, value); }

    /// <summary>Known limitations for the candidate, one per line.</summary>
    public string Limitations { get => limitations; set => Set(ref limitations, value); }

    /// <summary>Signing state recorded on the candidate.</summary>
    public string Signing { get => signing; set => Set(ref signing, value); }

    /// <summary>A reason that cancels an intent never dispatched or an outcome reconciled as having had no effect.</summary>
    public string CancelReason { get => cancelReason; set => Set(ref cancelReason, value); }

    /// <summary>What the runtime answered last.</summary>
    public string Status { get => status; internal set => Set(ref status, value); }

    /// <summary>The operator's manual publication command, as the runtime named it; never run here.</summary>
    public string Publish => !MissingDestinationEvidence && (publicationTarget is null || (publicationTarget == CurrentPublicationTarget()
        && Selected is not { IsHistorical: true } && Selected is not { ReleaseStatus: "published" or "withdrawn" }
        && (Selected?.ReleaseId is not string release || release == publicationCandidate)))
        ? publish : string.Empty;

    private bool MissingDestinationEvidence => Selected?.EvidenceUnavailable ?? Destinations.Any(row => row.EvidenceUnavailable);

    private PublicationTarget CurrentPublicationTarget() => Selected is { } destination
        ? new(destination.Product, destination.Version, destination.Provider, destination.Repository)
        : new(Product?.Id, Version.Trim(), null, null);

    /// <summary>The last response.</summary>
    public ReleaseResponse? LastResponse { get; private set; }

    /// <summary>Submits the release: the runtime records the intent, then dispatches; nothing is published.</summary>
    public Task SubmitAsync(IEstateApi api, string? by, CancellationToken cancellationToken = default) => SendAsync(api, by, false, cancellationToken);

    /// <summary>Checks the form's exact submission without signing, recording, retaining or dispatching.</summary>
    public Task CheckAsync(IEstateApi api, string? by, CancellationToken cancellationToken = default) => SendAsync(api, by, true, cancellationToken);

    private async Task SendAsync(IEstateApi api, string? by, bool check, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(api);
        if (!check && string.IsNullOrWhiteSpace(by))
        {
            Status = "No acting principal: this machine holds no admitted device, so nothing can be authored here.";
            return;
        }

        if (Product is null || string.IsNullOrWhiteSpace(Version))
        {
            Status = "A product and a version are needed before anything is sent.";
            return;
        }

        if (!check && SelectedProvider is null)
        {
            Status = Product.ReleaseProvider is null
                ? "Choose the provider the release goes through; the product declares none, and nothing is selected for you."
                : $"Choose the provider the release goes through; the product declares {Product.ReleaseProvider}, which the runtime cannot reach, and nothing is selected for you.";
            return;
        }

        List<string> missing = Settings.Where(s => s.Required && s.Value.Trim().Length == 0 && Product.ReleaseSettings?.ContainsKey(s.Name) != true).Select(s => s.Name).ToList();
        if (!check && missing.Count > 0)
        {
            Status = $"The provider {SelectedProvider!.Provider} needs {string.Join(", ", missing)} before anything is sent.";
            return;
        }

        var values = Settings.Where(s => s.Value.Trim().Length > 0).ToDictionary(s => s.Name, s => s.Value.Trim(), StringComparer.Ordinal);
        var request = new ReleaseSubmitRequest(Product.Id, Version.Trim(), null, by ?? "", null, null, string.IsNullOrWhiteSpace(Reconciliation) ? null : Reconciliation.Trim(), SelectedProvider?.Provider, values,
            string.IsNullOrWhiteSpace(Commit) ? null : Commit.Trim(), Product.Hash)
        {
            ClientBuild = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(ReleaseWorkspace).Assembly)?.InformationalVersion,
        };
        await AnswerAsync(() => check ? api.ReleaseCheckAsync(request, cancellationToken) : api.ReleaseSubmitAsync(request, cancellationToken)).ConfigureAwait(true);
    }

    /// <summary>Observes the selected destination (or the form's product and version): the run, the draft, the publication; or cancels with the reason given.</summary>
    public async Task ObserveAsync(IEstateApi api, string? by, CancellationToken cancellationToken = default)
    {
        ClearPublication();
        ArgumentNullException.ThrowIfNull(api);
        if (string.IsNullOrWhiteSpace(by))
        {
            Status = "No acting principal: this machine holds no admitted device, so nothing can be authored here.";
            return;
        }

        string targetVersion = Selected?.Version ?? Version.Trim();
        if (targetVersion.Length == 0 || (Selected is null && Product is null))
        {
            Status = "Select a destination, or give a product and a version, before observing.";
            return;
        }

        if (MissingDestinationEvidence)
        {
            Status = MissingDestinationEvidenceStatus;
            return;
        }

        // The operator can retire an edition after this page was read, and an earlier Runtime does not refuse it.
        if ((Selected?.EarlierRuntimeBinding ?? Destinations.Any(row => row.EarlierRuntimeBinding))
            && await MayBeRetiredAsync(api, Selected is null ? Product!.Id : Selected.Product, targetVersion, cancellationToken).ConfigureAwait(true))
        {
            Status = MissingDestinationEvidenceStatus;
            return;
        }

        string? cancel = string.IsNullOrWhiteSpace(CancelReason) ? null : CancelReason.Trim();
        string signingState = string.IsNullOrWhiteSpace(Signing) ? "unsigned developer build" : Signing.Trim();
        ReleaseObserveRequest request = Selected is not null
            ? new ReleaseObserveRequest(targetVersion, Selected.Repository, by, Lines(Qualified), Lines(Limitations), signingState, cancel, Selected.Product, Selected.Provider)
            : new ReleaseObserveRequest(targetVersion, null, by, Lines(Qualified), Lines(Limitations), signingState, cancel, Product!.Id);
        await AnswerAsync(() => api.ReleaseObserveAsync(request, cancellationToken: cancellationToken), BoundPublicationTarget()).ConfigureAwait(true);
    }

    // The destination a command belongs to, wherever the rows are bound to their destinations. It shows for that selection alone.
    private PublicationTarget? BoundPublicationTarget() => Selected?.UsesDestinationBinding == true || Destinations.Any(row => row.UsesDestinationBinding)
        ? CurrentPublicationTarget() : null;

    private const string MissingDestinationEvidenceStatus =
        "The runtime did not supply the destination evidence. Refresh the estate or connect to a runtime that can identify this release operation.";

    private async Task<bool> MayBeRetiredAsync(IEstateApi api, string? subject, string named, CancellationToken cancellationToken)
    {
        try
        {
            EarlierRuntimeEditions editions = await EarlierRuntimeEditions.ReadAsync(api, cancellationToken).ConfigureAwait(true);
            return subject is null || editions.MayRetire(Products.Select(known => known.Id).ToHashSet(StringComparer.Ordinal), subject, named);
        }
        catch (Exception exception) when ((exception is IOException or InvalidOperationException or HttpRequestException or JsonException) && ClientFailure.FromException(exception) is null)
        {
            return true;
        }
    }

    private void RebuildSettings()
    {
        Settings.Clear();
        if (SelectedProvider is null)
        {
            return;
        }

        IReadOnlyDictionary<string, string>? declared = Product?.ReleaseProvider == SelectedProvider.Provider ? Product.ReleaseSettings : null;
        foreach (ProviderSettingRow setting in SelectedProvider.Settings)
        {
            Settings.Add(new SettingField(setting, declared is not null && declared.TryGetValue(setting.Name, out string? value) ? value : null));
        }
    }

    private async Task AnswerAsync(Func<Task<ReleaseResponse>> call, PublicationTarget? target = null)
    {
        SetPublication(string.Empty, target, null);
        try
        {
            LastResponse = null;
            ReleaseResponse response = await call().ConfigureAwait(true);
            LastResponse = response;
            string message = response.Problem is null ? response.Message : AssignmentComposer.Refusal(response.Problem);
            if (target is not null && response.Publish is { Length: > 0 } command)
            {
                message = message.Replace($"'{command}'", "the command under Publish by hand", StringComparison.Ordinal)
                    .Replace(command, "the command under Publish by hand", StringComparison.Ordinal);
            }
            Status = message;
            if (response.Check is { } check)
                Status += $"\nChecked commit: {check.Commit ?? "unavailable"}; product hash: {check.Expected ?? "unavailable"}." +
                    $"\nClient build: {check.ClientBuild ?? "unavailable"}; runtime build: {check.RuntimeBuild}." +
                    $"\nBasis size: {check.BasisBytes} bytes; nothing retained.";
            if (response.Policies is { } policies) Status += "\n" + policies.Text;
            foreach (string hash in response.BasisEvidence ?? []) Status += "\nRetained evidence: vericairn release basis " + hash;
            if (response.Ok) SetPublication(response.Publish, target, response.Candidate?.Id ?? response.ReleaseId);
        }
        catch (Exception exception) when (ClientFailure.FromException(exception) is not null)
        {
            Status = ClientFailure.FromException(exception)!.Message;
            throw;
        }
        catch (Exception exception) when ((exception is IOException or InvalidOperationException or HttpRequestException or JsonException) && ClientFailure.FromException(exception) is null)
        {
            Status = "The runtime did not answer: " + exception.Message;
        }
    }

    /// <summary>
    /// Removes the publication command an earlier answer named, with that answer and the status text, which can repeat it. An
    /// observation does this before anything else, so that one which stops early leaves no command on the page.
    /// </summary>
    internal void ClearPublication()
    {
        SetPublication(string.Empty, null, null);
        LastResponse = null;
        Status = string.Empty;
    }

    private void SetPublication(string? command, PublicationTarget? target, string? candidate)
    {
        publish = command ?? string.Empty;
        publicationTarget = target;
        publicationCandidate = candidate;
        Raise(nameof(Publish));
    }

    private static List<string> Lines(string text) => text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
}

/// <summary>A living document as the Documents page lists it: its state, what made it due, and its latest clearance.</summary>
public sealed class LivingDocumentRow(DocumentRow row)
{
    /// <summary>The runtime's row.</summary>
    public DocumentRow Row { get; } = row;

    /// <summary>The document and its state.</summary>
    public string Heading => $"{Row.Path}  {Row.State}{(Row.Level is null ? string.Empty : " at " + Row.Level)}{(Row.Title is null ? string.Empty : "  " + Row.Title)}";

    /// <summary>Every reason, missing contribution and note, or the latest clearance when it is current.</summary>
    public string Detail => string.Join("\n", Row.Reasons.Select(r => $"{r.On} ({r.Level}): {r.Summary}")
        .Concat(Row.Unavailable.Select(u => $"unavailable: {u} is provided by no installed pack"))
        .Concat(Row.Notes.Select(n => "note: " + n))
        .DefaultIfEmpty(Row.Clearance is null ? "Never cleared." : $"Cleared by {Row.Clearance}."));
}

/// <summary>
/// The Documents page: each declared living document with its state, what made it due and its latest clearance, and a review of
/// the selected one. The runtime reads the content, records the triggers the review answers and runs the declared checks; the
/// page decides neither independence nor clearance, and a refusal comes back with every reason.
/// </summary>
public sealed class LivingDocumentsWorkspace : Document
{
    private static readonly string[] Severities = ["error", "warning", "info"];
    private LivingDocumentRow? selected;
    private string outcome = "current", summary = string.Empty, commit = string.Empty, findings = string.Empty, status = "Nothing sent.";

    /// <summary>The page; fill it with the runtime's rows.</summary>
    public LivingDocumentsWorkspace() : base("Living documents", "documents")
    {
    }

    /// <summary>The declared documents.</summary>
    public ObservableCollection<LivingDocumentRow> Rows { get; } = [];

    /// <summary>The document a review is for.</summary>
    public LivingDocumentRow? Selected
    {
        get => selected;
        set
        {
            if (Set(ref selected, value))
            {
                Raise(nameof(CommitHint));
            }
        }
    }

    /// <summary>What a review can find.</summary>
    public IReadOnlyList<string> Outcomes { get; } = ["current", "revised", "needs-change"];

    /// <summary>
    /// current (the reviewer judges that the current exact bytes hold, whoever revised them), revised (the reviewer declares that it
    /// revised the content itself, which counts as self review) or needs-change (it is stale and stays due).
    /// </summary>
    public string Outcome { get => outcome; set => Set(ref outcome, value); }

    /// <summary>What was checked.</summary>
    public string Summary { get => summary; set => Set(ref summary, value); }

    /// <summary>The commit a document of another repository is reviewed at.</summary>
    public string Commit { get => commit; set => Set(ref commit, value); }

    /// <summary>Findings, one per line as severity: text.</summary>
    public string Findings { get => findings; set => Set(ref findings, value); }

    /// <summary>What the runtime answered.</summary>
    public string Status { get => status; set => Set(ref status, value); }

    /// <summary>What needs attention.</summary>
    public string Note => Rows.Count == 0
        ? "No living document is declared; declare one with vericairn docs declare."
        : $"{Rows.Count(r => r.Row.State != "current")} of {Rows.Count} need attention. A document due at refuse holds its product's next release.";

    /// <summary>Whether the selected document needs a commit.</summary>
    public string CommitHint => Selected?.Row.Repository is null ? "Commit (only for a document of another repository)" : "Commit (required: the document is in another repository)";

    /// <summary>Replaces the rows with the runtime's, keeping the selection.</summary>
    public void Fill(IReadOnlyList<DocumentRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        string? declaration = Selected?.Row.Declaration;
        Rows.Clear();
        foreach (DocumentRow row in rows)
        {
            Rows.Add(new LivingDocumentRow(row));
        }

        Selected = Rows.FirstOrDefault(r => r.Row.Declaration == declaration) ?? Rows.FirstOrDefault(r => r.Row.State != "current") ?? Rows.FirstOrDefault();
        Raise(nameof(Note));
    }

    /// <summary>Sends the review of the selected document as the acting principal.</summary>
    public async Task SubmitAsync(IEstateApi api, string? by, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(api);
        if (string.IsNullOrWhiteSpace(by))
        {
            Status = "No acting principal: this machine holds no admitted device, so nothing can be authored here.";
            return;
        }

        if (Selected is null)
        {
            Status = "Choose a document.";
            return;
        }

        if (string.IsNullOrWhiteSpace(Summary))
        {
            Status = "Say what was checked.";
            return;
        }

        var parsed = new List<DocumentFinding>();
        foreach (string line in Findings.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            string severity = Severities.FirstOrDefault(s => line.StartsWith(s + ":", StringComparison.OrdinalIgnoreCase)) ?? "info";
            parsed.Add(new DocumentFinding(severity, line.StartsWith(severity + ":", StringComparison.OrdinalIgnoreCase) ? line[(severity.Length + 1)..].Trim() : line));
        }

        string? reviewed = string.IsNullOrWhiteSpace(Commit) ? null : Commit.Trim();
        WriteOutcome sent = (await api.DocumentReviewAsync(Selected.Row.Declaration, new DocumentReviewRequest(by, Outcome, Summary.Trim(), parsed, reviewed), cancellationToken: cancellationToken).ConfigureAwait(true));
        Status = sent.Written is { } written
            ? AssignmentComposer.WithProblem($"Written: document review {written.Id}. The runtime read {Selected.Row.Path}, recorded the triggers the review answers and ran the declared checks.", sent.Problem)
            : AssignmentComposer.Refusal(sent.Problem);
    }
}
