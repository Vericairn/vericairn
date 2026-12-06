// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Sdk;

namespace Vericairn.Remote;

public sealed partial class RemoteViewModel
{
    private const string PauseGoal = "Pause goal";
    private const string ContainRun = "Contain run";
    private RemoteInterventionTarget? interventionTarget;
    private RemoteIntervention? intervention;
    private RemoteIntervention? reviewedIntervention;
    private string interventionObservedAt = "";
    private string interventionMessage = "";
    private string interventionReconcileMessage = "";
    private IReadOnlyList<RemoteInterventionReceipt> interventions = [];
    private RemoteInterventionReceipt? selectedIntervention;
    private string interventionStorageProblem = "";

    /// <summary>Exact runs from the opened work detail.</summary>
    public IReadOnlyList<RemoteInterventionTarget> InterventionTargets =>
        WorkDetail?.Runs.Select(r => new RemoteInterventionTarget(r.Run, StateLanguage.Label("operation", r.Status))).ToList() ?? [];

    /// <summary>Changes the run under review without sending anything.</summary>
    public RemoteInterventionTarget? InterventionTarget
    {
        get => interventionTarget;
        set
        {
            if (Set(ref interventionTarget, value)) SetIntervention(null);
        }
    }

    /// <summary>The reviewed target and expected effect.</summary>
    public RemoteIntervention? Intervention => intervention;

    /// <summary>Whether there is an operation to review before submission.</summary>
    public bool HasIntervention => intervention is not null;

    /// <summary>The exact review remains on screen with the observed result after submission.</summary>
    public string InterventionReviewText => reviewedIntervention?.Review ?? "";

    /// <summary>Whether the intervention review replaces the work areas.</summary>
    public bool ShowInterventionReview => reviewedIntervention is not null;

    /// <summary>The action and effect from the exact review, retained with its outcome.</summary>
    public string InterventionHeading => reviewedIntervention?.OperationLabel ?? "";
    /// <summary>The requested effect and its consequences.</summary>
    public string InterventionEffect => reviewedIntervention?.Effect ?? "";
    /// <summary>Whether the review is for a pause of future work on a goal.</summary>
    public bool IsPauseReview => reviewedIntervention?.Operation == PauseGoal;
    /// <summary>A labeled view of both the target and the run used to inspect dispatch.</summary>
    public IReadOnlyList<RemoteReviewField> InterventionTargetFields
    {
        get
        {
            if (reviewedIntervention is not { } review) return [];
            return review.Operation == PauseGoal
                ? [new("Target goal", review.Target, true),
                   new("Active goal revision", review.ReviewedSubject?.Hash ?? "Unavailable", true),
                   new("Status revision", review.Revision, true),
                   new("Goal status", review.GoalStatus ?? "Unavailable"),
                   new("Run", review.Run ?? "Unavailable", true),
                   new("Run state", review.DispatchState ?? review.KnownState)]
                : [new("Target run", review.Target, true),
                   new("Operation revision", review.ReviewedSubject?.Id ?? "Unavailable", true),
                   new("Hash", review.Revision, true),
                   new("Run state", review.DispatchState ?? review.KnownState)];
        }
    }
    /// <summary>The acting account, runtime and freshness of this exact review.</summary>
    public IReadOnlyList<RemoteReviewField> InterventionDestinationFields => Selected is { } estate && ShowInterventionReview
        ? [.. ReviewDestination(estate), new("Runtime address", estate.Connection.Address),
           new("Work", WorkDetail?.Title ?? "Unavailable"), new(estate.Current ? "Observed" : "Cached", interventionObservedAt)] : [];
    /// <summary>What remains uncertain, and what the receipt can establish.</summary>
    public string InterventionUncertainty => IsPauseReview
        ? "The runtime must record the pause before new dispatch is blocked. This request does not establish what happens to an in-flight run."
        : "A signed request is a receipt. Transmission, harness acknowledgment and observed containment are separate facts.";
    /// <summary>Live eligibility and presence readiness beside the request.</summary>
    public string InterventionReadiness => !ShowInterventionReview || !HasIntervention
        ? "" : Selected?.Current != true ? "The runtime is unavailable. Reconnect and review the current target before requesting this action."
        : InterventionStorageProblem.Length != 0 ? ""
        : !HasPresenceKey ? "This phone needs an admitted presence key to sign. Add it with a new pairing code or continue in Workbench."
        : intervention?.ReviewedSubject is null ? "The runtime did not provide the exact record revision for signing. Inspect this action in Workbench."
        : "Signing asks for your presence and rechecks the exact target.";
    /// <summary>The original request and its exact signed record when known.</summary>
    public string InterventionReceipt => reviewedIntervention is not { } review ||
        SelectedIntervention is not { } receipt || !receipt.Request.SameReviewedOperation(review)
        ? "No request sent for this review."
        : $"Original request {receipt.Id}\nState: {receipt.State}" +
            (receipt.Record is null ? "" : $"\nRecord {receipt.Record}\n{receipt.RecordHash}");
    /// <summary>Whether the current review has an original request to reconcile.</summary>
    public bool CanReconcileReviewedIntervention => reviewedIntervention is { } review && SelectedIntervention is { } receipt &&
        receipt.Request.SameReviewedOperation(review);

    /// <summary>The request button shows progress in place throughout signing.</summary>
    public string InterventionActionLabel => InterventionSigningInProgress ? SigningStatus : "Request reviewed action";

    /// <summary>The latest refusal, request receipt or observation.</summary>
    public string InterventionMessage => InterventionReconcileMessage.Length != 0 ? InterventionReconcileMessage : InterventionRequestMessage;

    /// <summary>The current review or request outcome, shown by its action.</summary>
    public string InterventionRequestMessage
    {
        get => interventionMessage;
        private set
        {
            if (Set(ref interventionMessage, RemoteIntervention.PresentStopMarker(value)))
                Raise(nameof(InterventionMessage));
        }
    }

    /// <summary>The outcome of rereading an original request.</summary>
    public string InterventionReconcileMessage
    {
        get => interventionReconcileMessage;
        private set
        {
            if (!Set(ref interventionReconcileMessage, RemoteIntervention.PresentStopMarker(value))) return;
            Raise(nameof(InterventionMessage));
            Raise(nameof(InterventionReceiptObservation));
            Raise(nameof(InterventionRetainedObservation));
        }
    }

    /// <summary>The selected original's last observation or the result of attempting to reread it.</summary>
    public string InterventionReceiptObservation => InterventionReconcileMessage.Length != 0
        ? InterventionReconcileMessage : SelectedInterventionObservation;

    /// <summary>The original's last known observation when the reread reports a different result.</summary>
    public string InterventionRetainedObservation => InterventionReconcileMessage.Length != 0 &&
        InterventionReconcileMessage != SelectedInterventionObservation ? SelectedInterventionObservation : "";

    private string SelectedInterventionObservation => RemoteIntervention.PresentStopMarker(SelectedIntervention?.Observation ?? "");

    /// <summary>The connection's original intervention requests, including requests whose outcome remains unknown.</summary>
    public IReadOnlyList<RemoteInterventionReceipt> Interventions
    {
        get => interventions;
        private set => Set(ref interventions, value);
    }

    /// <summary>An original request to inspect or reconcile.</summary>
    public RemoteInterventionReceipt? SelectedIntervention
    {
        get => selectedIntervention;
        set
        {
            var previousKey = selectedIntervention?.Key;
            if (!Set(ref selectedIntervention, value)) return;
            if (previousKey != value?.Key) InterventionReconcileMessage = "";
            Raise(nameof(InterventionReceipt)); Raise(nameof(CanReconcileReviewedIntervention));
            Raise(nameof(InterventionReceiptObservation));
            Raise(nameof(InterventionRetainedObservation));
            NotifyInterventionCommands();
        }
    }

    /// <summary>Why app storage cannot retain original requests, when unavailable.</summary>
    public string InterventionStorageProblem
    {
        get => interventionStorageProblem;
        private set { if (Set(ref interventionStorageProblem, value)) Raise(nameof(InterventionReadiness)); }
    }

    /// <summary>Read the run's goal and review a pause of future dispatch.</summary>
    public AsyncCommand ReviewPauseCommand { get; private set; } = null!;
    /// <summary>Read the run and review a graceful stop with the runtime's grace period.</summary>
    public AsyncCommand ReviewCancelCommand { get; private set; } = null!;
    /// <summary>Read the run and review a stop with no additional grace before escalation.</summary>
    public AsyncCommand ReviewContainCommand { get; private set; } = null!;
    /// <summary>Send the reviewed request once after a live reread.</summary>
    public AsyncCommand SubmitInterventionCommand { get; private set; } = null!;
    /// <summary>Returns to the work detail without submitting or losing an observed request.</summary>
    public AsyncCommand CloseInterventionReviewCommand { get; private set; } = null!;
    /// <summary>Read the original outcome without resending.</summary>
    public AsyncCommand ReconcileInterventionCommand { get; private set; } = null!;

    private void InitializeInterventionCommands()
    {
        bool CanReview() => !Busy && Selected?.Current == true && InterventionTarget is not null && InterventionStorageProblem.Length == 0;
        ReviewPauseCommand = Command(() => ReviewInterventionAsync(PauseGoal), CanReview);
        ReviewCancelCommand = Command(() => ReviewInterventionAsync(RemoteIntervention.CancelRunOperation), CanReview);
        ReviewContainCommand = Command(() => ReviewInterventionAsync(ContainRun), CanReview);
        SubmitInterventionCommand = SigningCommand(SigningAction.Intervention, SubmitInterventionAsync, () => CanReview() && HasIntervention);
        CloseInterventionReviewCommand = Command(() => { SetIntervention(null); return Task.CompletedTask; }, () => !Busy && ShowInterventionReview);
        ReconcileInterventionCommand = Command(ReconcileInterventionAsync, () => !Busy && Selected?.Current == true && SelectedIntervention is not null);
    }

    private void NotifyInterventionCommands()
    {
        ReviewPauseCommand?.NotifyCanExecuteChanged();
        ReviewCancelCommand?.NotifyCanExecuteChanged();
        ReviewContainCommand?.NotifyCanExecuteChanged();
        SubmitInterventionCommand?.NotifyCanExecuteChanged();
        CloseInterventionReviewCommand?.NotifyCanExecuteChanged();
        ReconcileInterventionCommand?.NotifyCanExecuteChanged();
        Raise(nameof(InterventionReadiness));
        Raise(nameof(InterventionDestinationFields));
    }

    private void SetIntervention(RemoteIntervention? value, bool keepReview = false)
    {
        if (Set(ref intervention, value, nameof(Intervention))) Raise(nameof(HasIntervention));
        if (!keepReview && reviewedIntervention != value)
        {
            reviewedIntervention = value;
            interventionObservedAt = value is null ? "" : Now;
            Raise(nameof(InterventionReviewText));
            Raise(nameof(ShowInterventionReview));
            Raise(nameof(ShowAreas));
            Raise(nameof(InterventionHeading)); Raise(nameof(InterventionEffect)); Raise(nameof(IsPauseReview));
            Raise(nameof(InterventionTargetFields)); Raise(nameof(InterventionUncertainty));
            Raise(nameof(InterventionReceipt)); Raise(nameof(CanReconcileReviewedIntervention));
        }
        NotifyInterventionCommands();
    }

    private void RestoreInterventions()
    {
        InterventionStorageProblem = "";
        InterventionRequestMessage = "";
        InterventionReconcileMessage = "";
        InterventionTarget = null;
        SelectedIntervention = null;
        Interventions = [];
        if (Selected is not { } estate) return;
        try { Interventions = connections.LoadInterventions(estate.Connection); }
        catch (Exception exception) when (StorageFailure(exception))
        {
            InterventionStorageProblem = "The original interventions could not be read. Recover app storage before sending.";
        }
        NotifyInterventionCommands();
    }

    private async Task<IEstateApi?> CheckRuntimeAsync(RemoteEstate estate, bool allowPartial = false)
    {
        ConnectionStatus status = await ProbeConnectionAsync(estate).ConfigureAwait(true);
        if (Selected != estate) return null;
        ShowNode(estate, status.State, status.Message);
        if (status.State == ConnectionStates.Current || (allowPartial && status.State == ConnectionStates.Partial))
            return estate.Client ?? OpenClient(estate);
        estate.Current = false;
        return null;
    }

    private async Task RefreshInterventionReviewAsync(RemoteEstate estate, IEstateApi api)
    {
        if (Selected != estate || intervention is not { Run: string run } review) return;
        RemoteIntervention? fresh;
        try { fresh = await ReadInterventionAsync(api, review.Operation, run).ConfigureAwait(true); }
        catch (Exception exception) when (InterventionReadFailure(exception)) { fresh = null; }
        if (Selected != estate || intervention != review) return;

        if (fresh is null)
        {
            SetIntervention(null, keepReview: true);
            InterventionRequestMessage = "The exact target could not be confirmed. Reopen the intervention review to check its current state.";
            return;
        }
        interventionObservedAt = Now;
        SetIntervention(fresh);
        if (fresh != review)
            InterventionRequestMessage = "The target changed. Review the updated revision before requesting the action.";
    }

    private async Task ReviewInterventionAsync(string operation)
    {
        if (Selected is not { Current: true } estate || InterventionTarget is not { } target) return;
        Busy = true;
        SetIntervention(null);
        InterventionRequestMessage = "";
        InterventionReconcileMessage = "";
        try
        {
            if (await CheckRuntimeAsync(estate).ConfigureAwait(true) is not { } api)
            {
                if (Selected == estate) InterventionRequestMessage = "Reconnect to the runtime before reviewing an intervention.";
                return;
            }
            await RefreshUndeliveredAsync(estate, api).ConfigureAwait(true);
            RemoteIntervention? review = await ReadInterventionAsync(api, operation, target.Run).ConfigureAwait(true);
            if (Selected != estate || InterventionTarget != target) return;
            if (review is null)
            {
                InterventionRequestMessage = "The runtime did not report an eligible current target." + InterventionHandoff;
                return;
            }
            if (Interventions.FirstOrDefault(r => r.Blocks(review)) is { } prior)
            {
                SelectedIntervention = prior;
                InterventionRequestMessage = "This operation has an outstanding request. Reconcile it before acting again.";
                return;
            }
            SetIntervention(review);
        }
        catch (Exception exception) when (InterventionReadFailure(exception))
        {
            if (Selected == estate)
                InterventionRequestMessage = ClientFailure.FromException(exception) is { Code: "refused" } refusal
                    ? refusal.Message + InterventionHandoff
                    : "The exact target could not be read. Refresh the connection and review again.";
        }
        finally { Busy = false; }
    }

    private async Task<RemoteIntervention?> ReadInterventionAsync(IEstateApi api, string operation, string runId)
    {
        RunRow? run = (await api.RunsAsync().ConfigureAwait(true)).Runs.SingleOrDefault(r => r.Run == runId);
        if (run is null) return null;
        string dispatch = StateLanguage.Label("operation", run.Status);
        string state = $"Run {run.Run}; {dispatch}.";
        if (operation == PauseGoal)
        {
            if (run.Goal is not string goalId || await api.GoalAsync(goalId).ConfigureAwait(true) is not { ActiveStatusHash: { } activeHash } goal)
                return null;
            JsonElement basis = RemoteWorkDetail.Property(goal.Json, "goal");
            string id = RemoteWorkDetail.Text(basis, "id");
            if (id != goalId || RemoteWorkDetail.Text(goal.Json, "status") != "active") return null;
            string goalHash = RemoteWorkDetail.Text(basis, "hash");
            return new(PauseGoal, id, activeHash, state + $" Active goal revision {goalHash}; status {activeHash}.",
                "Prevents new dispatch for this goal. Runs already in flight continue. An authorized person can resume the goal.")
            {
                ReviewedSubject = goalHash.Length == 0 ? null : new("goal", id, goalHash),
                Run = run.Run,
                DispatchState = dispatch,
                GoalStatus = "active",
            };
        }

        if (run.Status is not ("not-started" or "dispatched" or "uncertain") || run.OperationHash is not string operationHash)
            return null;
        string? priorStop = null;
        if (run.Stop is { } stop)
        {
            if (operation != ContainRun || stop is not { Reason: string reason, EscalatedAt: null, ContainedAt: null } ||
                !Interventions.Any(r => r.Request.Operation == RemoteIntervention.CancelRunOperation && r.Request.Target == runId && r.Marker == reason))
                return null;

            priorStop = reason;
            state += $" The runtime reported an earlier stop request at {stop.RequestedAt} as {stop.State}.";
        }
        return new(operation, runId, operationHash, state + $" Operation revision {operationHash}.", operation == ContainRun
            ? "Requests containment of this run's launch boundary. Its worker may escalate without an additional grace period. The stop cannot be undone once observed."
            : "Requests termination of this run. Its worker gives the harness the configured grace period before escalating. The stop cannot be undone once observed.")
        {
            ExpectedStopReason = priorStop,
            ReviewedSubject = run.OperationRevision is { } revision ? new("operation", revision, operationHash) : null,
            Run = run.Run,
            DispatchState = priorStop is null ? dispatch : state,
        };
    }

    private async Task SubmitInterventionAsync()
    {
        if (Selected is not { Current: true } estate || intervention is not { } review || InterventionTarget is not { } run) return;
        // From 0.9.5 (REMOTE-16): the request action confirms the review on screen, whose every line has been in view; the attempt is
        // bound to that review instance before any read.
        RemoteSigningReview signing = ConfirmSigningReview(SigningAction.Intervention, review.Operation + ":" + review.Target, review.Revision,
            RemoteSigningReview.Digest(review.Operation, review.Target, review.Revision, review.KnownState, review.Effect, review.ReviewedSubject?.Id,
                review.ReviewedSubject?.Hash, review.Run, review.DispatchState, review.GoalStatus, review.ExpectedStopReason), "");
        try
        {
            IEstateApi? api = await CheckRuntimeAsync(estate).ConfigureAwait(true);
            if (!signing.Live)
            {
                if (Selected == estate) InterventionRequestMessage = StoppedProblem(signing, signed: false).Message + InterventionHandoff;
                return;
            }
            if (api is null || await ReadInterventionAsync(api, review.Operation, run.Run).ConfigureAwait(true) != review ||
                Selected != estate || intervention != review)
            {
                // The target can have changed because a request marked not delivered arrived late: read those receipts again.
                if (api is not null) await RefreshUndeliveredAsync(estate, api).ConfigureAwait(true);
                if (Selected == estate) InterventionRequestMessage = "The reviewed target changed or could not be confirmed. Review it again. Nothing was sent.";
                return;
            }

            // A missing record can be followed by a late arrival. Competing plans for the same review
            // keep one request identity and the same pin, which the runtime checks at the write boundary.
            RemoteInterventionReceipt? retry = Interventions.LastOrDefault(r => r.State == "not-delivered" && r.Request.SameReviewedOperation(review));
            RemoteInterventionReceipt receipt = retry ?? new(review, Guid.NewGuid().ToString("N"), "not-delivered", "");
            if (!signing.Live)
            {
                if (Selected == estate) InterventionRequestMessage = StoppedProblem(signing, signed: false).Message + InterventionHandoff;
                return;
            }
            if (await SendSignedInterventionAsync(signing, estate, api, review, receipt, retry is not null).ConfigureAwait(true) is not { } result) return;
            if (KeepIntervention(estate, result) && Selected == estate) InterventionRequestMessage = result.Observation;
        }
        catch (Exception exception) when (InterventionReadFailure(exception))
        {
            if (Selected == estate) InterventionRequestMessage = "The live review could not be refreshed. Nothing was sent.";
        }
        finally
        {
            if (Selected == estate) SetIntervention(null, keepReview: true);
        }
    }

    // A request marked not delivered can still arrive while its signed plan is valid. Every review and every refused submission reads
    // such receipts again first, so the phone shows what the runtime observed, never what an earlier read let it infer.
    private async Task RefreshUndeliveredAsync(RemoteEstate estate, IEstateApi api)
    {
        foreach (RemoteInterventionReceipt receipt in Interventions.Where(r => r.State == "not-delivered").ToArray())
        {
            RemoteInterventionReceipt observed = await ObserveInterventionAsync(api, estate.Connection.Principal, receipt).ConfigureAwait(true);
            if (observed != receipt) KeepIntervention(estate, observed);
        }
    }

    private async Task ReconcileInterventionAsync()
    {
        if (Selected is not { Current: true } estate || SelectedIntervention is not { } receipt) return;
        InterventionRequestMessage = "";
        InterventionReconcileMessage = "";
        Busy = true;
        try
        {
            if (await CheckRuntimeAsync(estate).ConfigureAwait(true) is not { } api)
            {
                if (Selected == estate) InterventionReconcileMessage = "Reconnect to the runtime to reconcile this original request.";
                return;
            }
            RemoteInterventionReceipt observed = await ObserveInterventionAsync(api, estate.Connection.Principal, receipt).ConfigureAwait(true);
            bool saved = KeepIntervention(estate, observed, message => InterventionReconcileMessage = message);
            if (Selected == estate)
            {
                if (saved) InterventionReconcileMessage = observed.Observation;
                else if (InterventionReconcileMessage.Length == 0) InterventionReconcileMessage = InterventionStorageProblem;
            }
        }
        catch (Exception exception) when (InterventionReadFailure(exception))
        {
            if (Selected == estate) InterventionReconcileMessage = "The runtime did not answer this reconciliation. The last observation is retained.";
        }
        finally { Busy = false; }
    }

    private static async Task<RemoteInterventionReceipt> ObserveInterventionAsync(IEstateApi api, string principal, RemoteInterventionReceipt receipt)
    {
        RecordResponse? record = await FindInterventionRecordAsync(api, principal, receipt).ConfigureAwait(true);
        if (record is null)
            return receipt.State is "pending" or "uncertain"
                ? receipt with { State = "not-delivered", Observation = "The runtime holds no signed record for this request. Review the current target before trying again." }
                : receipt;

        receipt = receipt with { Record = record.Id, RecordHash = record.Hash };
        if (receipt.Request.Operation == PauseGoal)
        {
            GoalResponse? goal = await api.GoalAsync(receipt.Request.Target).ConfigureAwait(true);
            string current = goal is null ? "" : $" The goal is currently {RemoteWorkDetail.Text(goal.Json, "status")}.";
            return receipt with
            {
                State = "completed",
                Observation = $"The runtime recorded a paused goal in {record.Id} at {record.Hash}.{current} Check the run separately for any run stopped.",
            };
        }

        RunRow? run = (await api.RunsAsync().ConfigureAwait(true)).Runs.SingleOrDefault(r => r.Run == receipt.Request.Target);
        if (run?.Stop is { } facts)
        {
            if (facts.Reason == receipt.Marker)
                return receipt with { State = facts.State, Observation = StopObservation(facts) };
            if (receipt.Pending || receipt.State == "not-delivered")
            {
                bool predecessor = facts.Reason == receipt.Request.ExpectedStopReason && facts.ContainedAt is null;
                return receipt with
                {
                    State = predecessor ? "recorded" : "superseded",
                    Observation = $"The runtime holds the signed record {record.Id}. A different worker stop was observed.\n" + StopObservation(facts),
                };
            }
        }

        return receipt.State is "pending" or "uncertain" or "not-delivered"
            ? receipt with { State = "recorded", Observation = $"The runtime holds the signed record {record.Id}. No worker stop was observed." }
            : receipt;
    }

    private static async Task<RecordResponse?> FindInterventionRecordAsync(IEstateApi api, string principal, RemoteInterventionReceipt receipt)
    {
        bool pause = receipt.Request.Operation == PauseGoal;
        string type = pause ? "goal-status" : "run-stop-request";
        if (receipt.Record is { } id && await api.RecordAsync(id).ConfigureAwait(true) is { } exact)
        {
            if (exact.Id != id || (receipt.RecordHash is { } hash && exact.Hash != hash) || !Matches(exact))
                throw new InvalidDataException("The runtime returned a different record for the prepared intervention.");
            return exact;
        }

        // Old receipts can lack a prepared id. A retry can also race an earlier plan for the same request.
        return (await api.RecordsAsync(type).ConfigureAwait(true)).FirstOrDefault(Matches);

        bool Matches(RecordResponse record)
        {
            if (record.Type != type || RemoteWorkDetail.Text(record.Envelope, "by") != principal) return false;
            JsonElement body = RemoteWorkDetail.Property(record.Envelope, "body");
            if (!pause)
                return RemoteWorkDetail.Text(body, "run") == receipt.Request.Target &&
                    RemoteWorkDetail.Text(body, "operation") == (receipt.Request.Operation == ContainRun ? "contain" : "cancel") &&
                    RemoteWorkDetail.Text(body, "requestId") == receipt.Id;
            JsonElement subject = RemoteWorkDetail.Property(record.Envelope, "subject");
            return RemoteWorkDetail.Text(subject, "id") == receipt.Request.Target &&
                RemoteWorkDetail.Text(body, "status") == "paused" && RemoteWorkDetail.Text(body, "note") == receipt.Marker;
        }
    }

    private bool KeepIntervention(RemoteEstate estate, RemoteInterventionReceipt receipt, Action<string>? report = null)
    {
        try
        {
            connections.SaveIntervention(estate.Connection, receipt);
            if (Selected == estate)
            {
                Interventions = connections.LoadInterventions(estate.Connection);
                SelectedIntervention = Interventions.Single(r => r.Key == receipt.Key);
                InterventionStorageProblem = "";
            }
            return true;
        }
        catch (Exception exception) when (StorageFailure(exception))
        {
            if (Selected == estate)
            {
                if (SelectedIntervention is { Record: not null } original && original.Key == receipt.Key)
                {
                    InterventionStorageProblem = "The latest intervention outcome could not be saved.";
                    (report ?? (message => InterventionRequestMessage = message))(
                        "The request may have been sent. Reconcile the saved original to check its outcome.");
                }
                else ShowInterventionStorageProblem();
            }
            return false;
        }
    }

    private void ShowInterventionStorageProblem()
    {
        InterventionStorageProblem = "The original intervention could not be kept. Recover app storage before sending.";
        NotifyInterventionCommands();
    }

    private static bool InterventionReadFailure(Exception exception) =>
        ClientFailure.FromException(exception) is not null || exception is NotSupportedException or JsonException or IOException or InvalidDataException or UnauthorizedAccessException;
}
