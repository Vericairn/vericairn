// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using Avalonia.Threading;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Sdk;

namespace Vericairn.Remote;

/// <summary>An estate this phone is paired with, and the last observation of it shown here.</summary>
public sealed class RemoteEstate(RuntimeConnection connection)
{
    /// <summary>The kept connection, updated with each check's observation.</summary>
    public RuntimeConnection Connection { get; internal set; } = connection;

    /// <summary>The estate's name, or its id when the runtime gave none.</summary>
    public string Name => Connection.EstateName ?? Connection.Estate;

    /// <summary>Who this phone acts as, and where the runtime is.</summary>
    public string Detail => $"{Connection.PrincipalName ?? Connection.Principal} at {Connection.Address}";

    /// <summary>The estate, acting account and runtime address spoken for a pairing choice.</summary>
    public string PickerName => $"{Name}\n{Detail}";

    internal IEstateApi? Client { get; set; }

    internal RemoteObservation? Observation { get; set; }

    internal bool Current { get; set; }

    internal DateTimeOffset? LastConnectionCheck { get; set; }

    internal DateTimeOffset? HomeReadAt { get; set; }

    internal string? DetailKey { get; set; }

    internal string? CacheProblem { get; set; }

    /// <inheritdoc />
    public override string ToString() => PickerName;
}

/// <summary>An assignment as the phone lists it: the work, who holds it, and its state's words.</summary>
public sealed record AssignmentItem(string Key, string Contributor, string State)
{
    /// <summary>The exact assignment to open.</summary>
    public string Id { get; init; } = string.Empty;
}

/// <summary>A product of the estate, as its record names it.</summary>
public sealed record ProductItem(string Name, string Id)
{
    /// <summary>The observed original product revision for desktop handoff.</summary>
    public string? Hash { get; init; }
}

/// <summary>The runtime this phone reaches, as its connection and last check describe it.</summary>
public sealed record NodeView(string Runtime, string Address, string Estate, string ActingAs, string Device, string Profiles, string PairedAt, string State, string Message, string LastCurrent)
{
    /// <summary>Whether the runtime recorded enrollment with the Android development signing key.</summary>
    public bool PresenceDevelopmentBuild { get; init; }
}

/// <summary>
/// Remote's shell: first use explains the companion role and pairs with an authorized estate; the home then shows the selected
/// estate's Attention, Work, Products, Nodes and Handoffs with its connection state and freshness. Every state shown is the runtime's
/// or the SDK's, in the shared state language. Eligible decisions use the phone's own key after an exact review.
/// </summary>
public sealed partial class RemoteViewModel : Observable
{
    private readonly IRemoteConnections connections;
    private readonly TimeProvider clock;
    private RemoteEstate? selected;
    private bool pairing;
    private bool busy;
    private string address = string.Empty;
    private string code = string.Empty;
    private string deviceName = "Remote";
    private string? pairingMessage;
    private string connectionState = string.Empty;
    private string? connectionPath;
    private IPairedConnectionPath? observedClient;
    private string connectionMessage = string.Empty;
    private string freshness = "not observed yet";
    private IReadOnlyList<AttentionItem> attention = [];
    private IReadOnlyList<WorkOrderRow> work = [];
    private IReadOnlyList<AssignmentItem> assignments = [];
    private IReadOnlyList<StopRow> stops = [];
    private IReadOnlyList<ProductItem> products = [];
    private NodeView? node;

    /// <summary>Creates the shell over the phone's connections.</summary>
    public RemoteViewModel(IRemoteConnections connections, TimeProvider? clock = null, IRemoteNotificationPresenter? presenter = null)
    {
        this.connections = connections ?? throw new ArgumentNullException(nameof(connections));
        this.clock = clock ?? TimeProvider.System;
        this.presenter = presenter;
        PairCommand = Command(PairAsync, () => !Busy && CanPair);
        RefreshCommand = Command(RefreshAsync, () => !Busy && Selected is not null);
        AddEstateCommand = Command(() => { SetCompanionsOpen(false); Pairing = true; return Task.CompletedTask; }, () => !Busy);
        CancelPairingCommand = Command(() => { Pairing = false; return Task.CompletedTask; }, () => !Busy && Estates.Count > 0);
        InitializeCutReviewCommands();
        InitializeDecisionCommands();
        InitializeAnswerCommands();
        InitializeActCommands();
        InitializeInspectionCommands();
        InitializePolicyCommands();
        InitializeNotificationCommands();
        InitializeDeviceAccessCommands();
        InitializeInterventionCommands();
        InitializeNodeCommands();
        InitializeHandoffCommands();
        InitializeCompanionCommands();
        foreach (RuntimeConnection connection in connections.List())
        {
            Estates.Add(Restore(connection));
        }

        Estates.CollectionChanged += (_, _) => Raise(nameof(HasEstates));

        pairing = Estates.Count == 0;
        selected = Estates.FirstOrDefault();
        RestoreDecisions();
        ChangeNotificationAccount();
        ObserveNotificationClockChange();
        RestoreInterventions();
        RestorePendingHandoffMessage();
        Show(selected);
    }

    /// <summary>Says how this copy of Remote was installed; there is no store distribution yet.</summary>
    public static string BuildLabel => "Developer build: installed for testing, not from an app store.";

    /// <summary>What Remote is for, shown at first use.</summary>
    public static string Companion => "Remote is the phone companion of an estate you already run: it shows what needs you, what is happening and where, and lets you decide when the complete material can be reviewed here. Your estate stays on its own runtime; nothing is copied to a cloud.";

    /// <summary>How to pair, shown beside the form.</summary>
    public static string PairingHelp => "On a machine running the estate's runtime with its local-network profile, an administrator runs vericairn devices pair for you; enter the address and the one-time code it prints. This phone keeps its own keys and connection: a request key that signs its requests without asking, and, where the phone can require your presence, a presence key that asks for Face ID, Touch ID, a fingerprint or the passcode and alone signs your decisions. Pairing asks for your presence once.";

    /// <summary>Estates this phone is paired with.</summary>
    public ObservableCollection<RemoteEstate> Estates { get; } = [];

    internal event EventHandler? WorkDetailAccountChanged;

    /// <summary>The estate the home shows.</summary>
    public RemoteEstate? Selected
    {
        get => selected;
        set
        {
            // Work details belong to one account. Leaving them, or arriving at the selected account's retained details from its
            // Work list, starts the selected account's Work at its heading with no other account's return route.
            bool leavingWorkDetail = !Pairing && IsWorkArea && HasWorkDetail && value is not null;
            if (!Set(ref selected, value)) return;
            LeaveSigningReview();
            DiscardApprovalPreferencesOrigin();
            CancelCutReview();
            ObserveClient(value?.Client);
            if (value is not null) value.Current = false;
            ChangeNotificationAccount();
            ClearDeviceAccess();
            SetCompanionsOpen(false);
            cachedCollection = cachedItem = null;
            SetHandoff(null);
            RestorePendingHandoffMessage();
            handoffsCurrent = false;
            nodesCurrent = false;
            SelectedProduct = null;
            RestoreInterventions();
            SetDecision(null);
            SetPolicyDetail(null);
            SetAnswerChoices([], false);
            AnswerMessage = string.Empty;
            ReadAnswersMessage = string.Empty;
            SetActListing(null);
            ActMessage = string.Empty;
            ReadActMessage = string.Empty;
            UnfinishedActionStatus = string.Empty;
            RestoreDecisions();
            DecisionMessage = string.Empty;
            detailCurrent = false;
            workDetailReturnArea = WorkArea;
            SelectedAttention = null;
            AttentionAcknowledgment = null;
            AttentionOpenFailure = null;
            SelectedWork = null;
            SelectedAssignment = null;
            DetailMessage = string.Empty;
            Show(value);
            RefreshCommand.NotifyCanExecuteChanged();
            if (leavingWorkDetail || !Pairing && IsWorkArea && HasWorkDetail) WorkDetailAccountChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Whether the pairing form is shown: at first use, or when adding an estate.</summary>
    public bool Pairing
    {
        get => pairing;
        set
        {
            if (!Set(ref pairing, value)) return;
            if (value) StopNotifications();
            else if (Selected is { } estate) StartNotifications(estate, null);
            if (!value) ScheduleConnectionRefresh();
            Raise(nameof(ShowHome));
            Raise(nameof(ShowAreas));
            Raise(nameof(HasHandoffForm));
            Raise(nameof(HasDecisionReview));
            Raise(nameof(HasPolicyDetail));
            Raise(nameof(ObservationUnavailable));
            CancelPairingCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Whether the home is shown.</summary>
    public bool ShowHome => !Pairing;

    /// <summary>Whether there is a home to return to from the pairing form.</summary>
    public bool HasEstates => Estates.Count > 0;

    /// <summary>Whether a command holding Remote's shared operation lock is in flight.</summary>
    public bool Busy
    {
        get => busy;
        private set
        {
            if (!Set(ref busy, value)) return;
            PairCommand.NotifyCanExecuteChanged();
            RefreshCommand.NotifyCanExecuteChanged();
            AddEstateCommand.NotifyCanExecuteChanged();
            CancelPairingCommand.NotifyCanExecuteChanged();
            NotifyInspectionCommands();
            NotifyDecisionCommands();
            NotifyAnswerCommands();
            NotifyActCommands();
            NotifyNotificationCommands();
            RequestAccessChangeCommand.NotifyCanExecuteChanged();
            NotifyInterventionCommands();
            NotifyHandoffCommands();
            NotifyCompanionCommands();
            CheckWorkersCommand?.NotifyCanExecuteChanged();
            if (!value) ScheduleConnectionRefresh();
        }
    }

    /// <summary>The runtime's local-network address, host:port.</summary>
    public string Address { get => address; set { if (Set(ref address, value)) PairCommand.NotifyCanExecuteChanged(); } }

    /// <summary>The one-time pairing code.</summary>
    public string Code { get => code; set { if (Set(ref code, value)) PairCommand.NotifyCanExecuteChanged(); } }

    /// <summary>The name this phone's device record carries.</summary>
    public string DeviceName { get => deviceName; set { if (Set(ref deviceName, value)) PairCommand.NotifyCanExecuteChanged(); } }

    /// <summary>What the last pairing attempt found.</summary>
    public string? PairingMessage { get => pairingMessage; private set => Set(ref pairingMessage, value); }

    /// <summary>The selected connection's state: connecting, current, cached, partial, denied or unavailable.</summary>
    public string ConnectionState
    {
        get => connectionState;
        private set
        {
            if (!Set(ref connectionState, value)) return;
            Raise(nameof(ConnectionLabel));
            Raise(nameof(StatusLine));
            Raise(nameof(CompactStatus));
            Raise(nameof(CompactConnectionState));
        }
    }

    /// <summary>The state's words in the shared state language.</summary>
    public string ConnectionLabel => ConnectionState.Length == 0 ? "not checked yet" : StateLanguage.Label("connection", ConnectionState);

    /// <summary>What the last check said.</summary>
    public string ConnectionMessage { get => connectionMessage; private set => Set(ref connectionMessage, value); }

    /// <summary>Whether the current observation could be retained across app restarts.</summary>
    public string CacheMessage => Selected?.CacheProblem ?? string.Empty;

    /// <summary>How fresh the home's content is.</summary>
    public string Freshness { get => freshness; private set { if (Set(ref freshness, value)) Raise(nameof(StatusLine)); } }

    /// <summary>The connection's state and the content's freshness, in one line.</summary>
    public string StatusLine => $"Connection {ConnectionWithPath} · {Freshness}";

    /// <summary>The compact connection state and observation age.</summary>
    public string CompactStatus => $"Connection {ConnectionWithPath} · {ObservationAge}";

    /// <summary>The primary text on the collapsed connection row.</summary>
    public string CompactConnectionState => $"Connection {ConnectionLabel}";

    /// <summary>The connection path and the home observation age shown beside the state.</summary>
    public string CompactConnectionDetails => connectionPath is null ? ObservationAge : $"{connectionPath} · {ObservationAge}";

    /// <summary>The first actionable observation on the estate home.</summary>
    public AttentionItem? HomeAttention => Attention.FirstOrDefault(item => item.CanOpenSubject);

    /// <summary>Whether the home can offer an exact subject to open.</summary>
    public bool HasHomeAttention => HomeAttention is not null;
    /// <summary>Whether this connection is current and ready to acknowledge a notice.</summary>
    public bool CanAcknowledgeNotices => !Busy && Selected?.Current == true;

    private string ConnectionWithPath => connectionPath is null ? ConnectionLabel : $"{ConnectionLabel} · {connectionPath}";

    internal bool RelayRefreshDue => Selected?.Connection.RelayRefreshDue(clock.GetUtcNow()) == true;

    /// <summary>Attention, most urgent first, as the runtime's status derives it.</summary>
    public IReadOnlyList<AttentionItem> Attention { get => attention; private set { if (Set(ref attention, value)) Raise(nameof(AttentionEmpty)); } }

    /// <summary>Whether nothing needs attention in the last observation.</summary>
    public bool AttentionEmpty => Selected?.Observation is not null && Attention.Count == 0;

    /// <summary>No successful observation has been kept for this connection.</summary>
    public bool ObservationUnavailable => ShowHome && Selected is not null && Selected.Observation is null;

    /// <summary>Work orders that are not accepted or retired.</summary>
    public IReadOnlyList<WorkOrderRow> Work { get => work; private set { if (Set(ref work, value)) Raise(nameof(WorkEmpty)); } }

    /// <summary>Whether no open work order was observed.</summary>
    public bool WorkEmpty => Selected?.Observation is not null && Work.Count == 0 && Assignments.Count == 0;

    /// <summary>Assignments that are not accepted.</summary>
    public IReadOnlyList<AssignmentItem> Assignments { get => assignments; private set { if (Set(ref assignments, value)) Raise(nameof(WorkEmpty)); } }

    /// <summary>The estate's products.</summary>
    public IReadOnlyList<ProductItem> Products { get => products; private set => Set(ref products, value); }

    /// <summary>
    /// The stops of the estate's runs from the last observation (the estate's design/flow.md § 8): each step that waits on a person, why,
    /// on whom, how it reaches them, and for the operator's next reserved step its exact command. Remote shows them; it carries none of
    /// them out, and a reserved act stays the operator's own.
    /// </summary>
    public IReadOnlyList<StopRow> Stops { get => stops; private set { if (Set(ref stops, value)) Raise(nameof(HasStops)); } }

    /// <summary>True while a run in the last observation has a stop to show.</summary>
    public bool HasStops => Stops.Count > 0;

    /// <summary>Run steps with placed work from the last runtime observation.</summary>
    public IReadOnlyList<WaitingStepRow> WaitingSteps { get => waitingSteps; private set { if (Set(ref waitingSteps, value)) Raise(nameof(HasWaitingSteps)); } }
    private IReadOnlyList<WaitingStepRow> waitingSteps = [];

    /// <summary>True while the last observation reports steps with waiting placed work.</summary>
    public bool HasWaitingSteps => WaitingSteps.Count > 0;

    /// <summary>The time and basis of the waiting-work rows shown.</summary>
    public string WaitingStepsAsOf { get => waitingStepsAsOf; private set => Set(ref waitingStepsAsOf, value); }
    private string waitingStepsAsOf = string.Empty;

    private IReadOnlyList<string> readingRuns = [];

    /// <summary>Current observation's open reading intervals, grouped by installation.</summary>
    public IReadOnlyList<string> ReadingRuns
    {
        get => readingRuns;
        private set { if (Set(ref readingRuns, value)) Raise(nameof(HasReadingRuns)); }
    }

    /// <summary>Whether the runtime reported any open reading intervals.</summary>
    public bool HasReadingRuns => ReadingRuns.Count > 0;

    private IReadOnlyList<ExposureStopView> exposureStops = [];

    /// <summary>The last observed outward effects stopped for exposure.</summary>
    public IReadOnlyList<ExposureStopView> ExposureStops
    {
        get => exposureStops;
        private set { if (Set(ref exposureStops, value)) Raise(nameof(HasExposureStops)); }
    }

    /// <summary>Whether the last observation contains an exposure stop.</summary>
    public bool HasExposureStops => ExposureStops.Count > 0;

    private IReadOnlyList<ExposureStopView> releaseExposureStops = [];

    /// <summary>Held releases and the serving runtime's recovery guidance.</summary>
    public IReadOnlyList<ExposureStopView> ReleaseExposureStops
    {
        get => releaseExposureStops;
        private set { if (Set(ref releaseExposureStops, value)) Raise(nameof(HasReleaseExposureStops)); }
    }

    /// <summary>Whether the last observation holds any release exposure stops.</summary>
    public bool HasReleaseExposureStops => ReleaseExposureStops.Count > 0;

    /// <summary>
    /// From 0.9.4 (GOAL-07), the estate's standing agents from the last observation: each one's state, next occurrence, deferrals and
    /// period spend. Remote shows them; it carries no occurrence, which goal step does through the runtime that serves the estate.
    /// </summary>
    public IReadOnlyList<StandingRow> Standing { get => standing; private set { if (Set(ref standing, value)) Raise(nameof(HasStanding)); } }
    private IReadOnlyList<StandingRow> standing = [];

    /// <summary>True while the last observation has a standing agent to show.</summary>
    public bool HasStanding => Standing.Count > 0;

    /// <summary>
    /// From 0.9.4 (OPS-22), the optional operator requests from the last observation: possible todos in their own section, each with its
    /// recommendation, guide and the commands that fetch its kit and close it whenever the operator chooses. They hold nothing.
    /// </summary>
    public IReadOnlyList<TodoRow> PossibleTodos { get => possibleTodos; private set { if (Set(ref possibleTodos, value)) Raise(nameof(HasPossibleTodos)); } }
    private IReadOnlyList<TodoRow> possibleTodos = [];

    /// <summary>True while the last observation has a possible todo to show.</summary>
    public bool HasPossibleTodos => PossibleTodos.Count > 0;


    /// <summary>
    /// From 0.9.4 (PROC-18), the due times of the estate's runs from the last observation: each step whose timing gates its start, when it
    /// is due and why, before it runs. Remote shows them; it starts nothing.
    /// </summary>
    public IReadOnlyList<DueRow> Due { get => due; private set { if (Set(ref due, value)) Raise(nameof(HasDue)); } }
    private IReadOnlyList<DueRow> due = [];

    /// <summary>True while a run in the last observation has a due time to show.</summary>
    public bool HasDue => Due.Count > 0;

    /// <summary>
    /// From 0.9.4 (PROC-19), the decisions of the estate's runs from the last observation: who decided what and why, or that a step waits
    /// on its decider. Remote shows them; a person decides with goal decide through the runtime that serves the estate.
    /// </summary>
    public IReadOnlyList<DecisionRow> Decisions { get => decisions; private set { if (Set(ref decisions, value)) Raise(nameof(HasDecisions)); } }
    private IReadOnlyList<DecisionRow> decisions = [];

    /// <summary>True while a run in the last observation has a decision to show.</summary>
    public bool HasDecisions => Decisions.Count > 0;

    /// <summary>When the stops shown were derived: as of the estate's newest record, from canonical status.</summary>
    public string StopsAsOf { get => stopsAsOf; private set => Set(ref stopsAsOf, value); }
    private string stopsAsOf = string.Empty;

    /// <summary>
    /// The estate's history line from the last observation, in the words status prints: adopted or not, the heads by the short hash a fresh
    /// machine checks a copy against with estate check --expect, the witnessed count, the tail and the standing problems.
    /// </summary>
    public string History { get => history; private set => Set(ref history, value); }
    private string history = string.Empty;

    /// <summary>The runtime this phone reaches.</summary>
    public NodeView? Node { get => node; private set => Set(ref node, value); }

    /// <summary>What Attention cannot do yet.</summary>
    public static string AttentionLater => "Acknowledging marks only your attention state. The item stays visible and its work remains unchanged. Offline acknowledgments are never queued.";

    /// <summary>What Work cannot do yet.</summary>
    public static string WorkLater => "Communication settings are read-only here. Sending clarifications to running attempts is unavailable in Remote.";

    /// <summary>What Nodes means, and does not.</summary>
    public static string NodesNote => "This is the runtime this phone reaches. A healthy connection here says nothing about workers running on other machines.";

    /// <summary>Pairs with a runtime.</summary>
    public AsyncCommand PairCommand { get; }

    /// <summary>Checks the selected connection and reads the estate again.</summary>
    public AsyncCommand RefreshCommand { get; }

    /// <summary>Shows the pairing form to add another estate.</summary>
    public AsyncCommand AddEstateCommand { get; }

    /// <summary>Returns from the pairing form to the home.</summary>
    public AsyncCommand CancelPairingCommand { get; }

    private bool CanPair => RuntimeConnection.TryParseAddress(Address.Trim(), out _, out _) && Code.Trim().Length > 0 && DeviceName.Trim().Length > 0;

    private string Now => clock.GetUtcNow().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);

    private async Task PairAsync()
    {
        Busy = true;
        PairingMessage = "Pairing…";
        try
        {
            RuntimeConnection connection = await connections.PairAsync(Address.Trim(), Code.Trim(), DeviceName.Trim(), CancellationToken.None).ConfigureAwait(true);
            // The SDK replaces an earlier connection to the same estate; show what it keeps.
            StopNotifications();
            foreach (RemoteEstate earlier in Estates) SetClient(earlier, null);
            Estates.Clear();
            foreach (RuntimeConnection kept in connections.List()) Estates.Add(Restore(kept));
            Code = string.Empty;
            PairingMessage = $"Paired with {connection.EstateName ?? connection.Estate} as {connection.PrincipalName ?? connection.Principal}." +
                (connections.HasPresenceKey(connection) ? " Its presence key signs your decisions after you confirm your presence."
                    : " This phone holds no presence key for it, so it signs no decision; a decision review offers to add one with a new code.");
            Selected = Estates.FirstOrDefault(e => e.Connection.Id == connection.Id) ?? Estates.LastOrDefault();
            SelectedArea = HomeArea;
            Pairing = false;
        }
        catch (PairingException exception)
        {
            PairingMessage = $"Not paired ({exception.Code}): {exception.Message}";
        }
        catch (Exception exception) when (ClientFailure.FromException(exception) is ClientFailure failure)
        {
            PairingMessage = $"Not paired ({failure.Code}): {failure.Message}";
        }
        catch (ArgumentException exception)
        {
            // From 0.9.5 (FIX-164): an address, code or name the SDK refuses before anything is sent, such as a mistyped code.
            string said = exception.ParamName is string name ? exception.Message.Replace($" (Parameter '{name}')", string.Empty, StringComparison.Ordinal) : exception.Message;
            PairingMessage = $"Not paired (refused): {said}";
        }
        finally
        {
            Busy = false;
        }

        if (!Pairing && Selected is not null)
        {
            refreshOnReady = false;
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    /// <summary>A command of this shell, whose unhandled exceptions <see cref="Unexpected"/> shows.</summary>
    private AsyncCommand Command(Func<Task> execute, Func<bool> canExecute) => new(execute, canExecute, Unexpected);

    /// <summary>
    /// From 0.9.5 (FIX-164): an exception no command expected is shown where the person is, on the pairing form or under the home's
    /// connection line, and Remote stays open; nothing is retried. Its type is named because a phone's own messages can be terse.
    /// </summary>
    private void Unexpected(Exception exception)
    {
        Busy = false;
        string said = $"{exception.GetType().Name}: {exception.Message.TrimEnd()}";
        if (!said.EndsWith('.')) said += ".";
        if (Pairing || Selected is null)
        {
            PairingMessage = $"Not paired: the pairing stopped on an unexpected error, {said}";
        }
        else
        {
            ConnectionMessage = $"The last action stopped on an unexpected error, {said} Refresh before relying on what is shown.";
        }
    }

    private async Task RefreshAsync()
    {
        if (Selected is not RemoteEstate estate) return;
        Busy = true;
        estate.Current = false;
        AccessDevices = [];
        SelectedAccessDevice = null;
        AccessDeviceMessage = "Checking your devices.";
        nodesCurrent = false;
        handoffsCurrent = false;
        detailCurrent = false;
        policyCurrent = false;
        NotifyPolicy();
        decisionCurrent = false;
        ClearConfirmationForRefresh();
        NotifyDecision();
        const string batchReviewReset = "The connection was refreshed. Review the current choices and confirm again before signing.";
        answersCurrent = false;
        if (AnswersReviewed) answerReviewReset = batchReviewReset;
        AnswersReviewed = false;
        actCurrent = false;
        if (ActReviewed) actReviewReset = batchReviewReset;
        ActReviewed = false;
        SetConnectionPath(null);
        if (CompanionsOpen) ShowCompanion(null);
        ConnectionState = ConnectionStates.Connecting;
        ConnectionMessage = "Checking the runtime's identity and this phone's access.";
        bool openingClient = false;
        try
        {
            ConnectionStatus status = await ProbeConnectionAsync(estate).ConfigureAwait(true);
            if (status.State is ConnectionStates.Current or ConnectionStates.Partial)
            {
                openingClient = true;
                IEstateApi api = OpenClient(estate);
                openingClient = false;
                DateTimeOffset readAt = clock.GetUtcNow();
                string observedAt = readAt.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
                StatusResponse response = await api.StatusAsync(CancellationToken.None).ConfigureAwait(true);
                IReadOnlyList<ProductItem> observedProducts = await ProductsAsync(api).ConfigureAwait(true);
                AttentionResponse observedAttention = await api.AttentionGetAsync(estate.Connection.Principal, CancellationToken.None).ConfigureAwait(true);
                CommunicationProfile profile = await api.CommunicationAsync(estate.Connection.Principal, cancellationToken: CancellationToken.None).ConfigureAwait(true);
                estate.Observation = new(response, observedAt, observedProducts, observedAttention, profile, estate.Observation?.Details ?? new Dictionary<string, RemoteWorkDetail>())
                {
                    PolicyDetails = estate.Observation?.PolicyDetails ?? new Dictionary<string, RemotePolicyDetail>(),
                    WorkerRuns = estate.Observation?.WorkerRuns,
                    WorkersAsOf = estate.Observation?.WorkersAsOf,
                    DesktopHandoffs = estate.Observation?.DesktopHandoffs,
                    HandoffsAsOf = estate.Observation?.HandoffsAsOf,
                };
                estate.HomeReadAt = readAt;
                estate.Current = true;
                Keep(estate);
                StartNotifications(estate, observedAttention);
                await ReadAccessDevicesAsync(estate).ConfigureAwait(true);
                await RefreshInterventionReviewAsync(estate, api).ConfigureAwait(true);
            }
            else SetClient(estate, null);
            if (Selected == estate)
            {
                Show(estate);
                ShowNode(estate, status.State, status.Message);
                if (!estate.Current)
                {
                    SuspendNotifications();
                    AccessDeviceMessage = "Device standing is unavailable. Refresh when the runtime is reachable.";
                }
            }
        }
        catch (Exception exception) when (openingClient || ClientFailure.FromException(exception) is not null ||
            exception is ObjectDisposedException or NotSupportedException or JsonException or IOException or UnauthorizedAccessException)
        {
            estate.Current = false;
            if (Selected == estate)
            {
                SuspendNotifications();
                AccessDeviceMessage = "Device standing is unavailable. Refresh when the runtime is reachable.";
                Show(estate);
                ClientFailure? failure = ClientFailure.FromException(exception);
                bool clientUnavailable = openingClient || exception is ObjectDisposedException;
                string state = clientUnavailable ? ConnectionStates.Unavailable :
                    failure?.Code == "refused" ? ConnectionStates.Denied :
                    estate.Observation is null || PathOf(estate) == ConnectionPaths.Relayed ? ConnectionStates.Unavailable : ConnectionStates.Cached;
                string message = failure?.Message ?? (clientUnavailable ? "The runtime connection could not be opened. Refresh to try again." :
                    "The runtime did not provide a complete readable observation. Update the runtime if needed and refresh.");
                ShowNode(estate, state, message);
            }
        }
        finally
        {
            if (Selected == estate && !estate.Current)
            {
                if (CompanionsOpen) CompanionReadUnavailable();
                else cachedCollection = cachedItem = null;
            }
            Busy = false;
        }
        if (Selected == estate && estate.Current && CompanionsOpen)
            await ReadCompanionsAsync(companionRequest, refresh: true).ConfigureAwait(true);
        if (Selected == estate && estate.Current && decision is { Attempted: false } draft)
            await OpenDecisionAsync(draft.Review.Subject.Id, refreshing: true).ConfigureAwait(true);
    }

    private RemoteEstate Restore(RuntimeConnection connection) => new(connection) { Observation = connections.LoadObservation(connection) };

    private void Keep(RemoteEstate estate)
    {
        if (estate.Observation is null) return;
        try { connections.SaveObservation(estate.Connection, estate.Observation); estate.CacheProblem = null; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { estate.CacheProblem = "This observation could not be kept in app storage. It remains visible until the app closes."; }
        if (Selected == estate) Raise(nameof(CacheMessage));
    }

    private void Show(RemoteEstate? estate)
    {
        RemoteObservation? observation = estate?.Observation;
        Raise(nameof(ObservationUnavailable));
        Raise(nameof(CacheMessage));
        EstateView? view = observation is null ? null : EstateView.From(observation.Status, observation.AsOf, heldCommands: false);
        string? attentionKey = SelectedAttention?.Notice?.Key;
        string? orderId = SelectedWork?.Id;
        string? assignmentId = SelectedAssignment?.Id;
        if (AttentionAcknowledgment is { } outcome && observation?.Attention.Items.Any(outcome.Matches) != true)
            AttentionAcknowledgment = null;
        if (AttentionOpenFailure is { } failure && observation?.Attention.Items.Any(failure.Matches) != true)
            AttentionOpenFailure = null;
        Attention = observation?.Attention.Items.Select(item => AttentionItem.From(item) with
        {
            Subject = AttentionSubject(item),
            Why = item.Ask is { } ask ? DescribeAsk(ask) : item.Why,
            NextAction = (item.State is "held" or "interrupted" or "request-pending")
                && (item.SubjectType is "operation" or "operator-request")
                ? OperatorHeldItem.DisplayGuidance(item.NextAction, item.NextActionKind) : item.NextAction,
            AsOf = $"{(estate!.Current ? "observed" : "cached")} {observation.AsOf}; source {item.AsOf}",
        }).ToList() ?? [];
        Raise(nameof(HomeAttention));
        Raise(nameof(HasHomeAttention));
        Work = view?.WorkOrders.Where(w => w.Status is not ("accepted" or "retired")).ToList() ?? [];
        Assignments = view?.Assignments.Where(a => a.State != "accepted").Select(a => new AssignmentItem(a.Key, a.ContributorName ?? a.Contributor, a.StateLabel) { Id = a.Id }).ToList() ?? [];
        SelectedAttention = Attention.FirstOrDefault(a => a.Notice?.Key == attentionKey);
        SelectedWork = Work.FirstOrDefault(w => w.Id == orderId);
        SelectedAssignment = Assignments.FirstOrDefault(a => a.Id == assignmentId);
        Products = observation?.Products ?? [];
        Stops = view?.Stops ?? [];
        if (view?.LiveWaitingWork is { } live)
        {
            WaitingSteps = live.Steps;
            WaitingStepsAsOf = live.AsOf is string readAt ? $"Last runtime read at {readAt}." : "Last runtime read.";
        }
        else
        {
            WaitingSteps = view?.WaitingSteps ?? [];
            string? recordedAt = view?.Runs.FirstOrDefault(run => run.WaitingSteps.Count > 0)?.AsOf;
            WaitingStepsAsOf = recordedAt is null ? "Historical rows from the estate's newest record."
                : $"Historical as of {recordedAt}, the estate's newest record.";
        }
        ExposureStops = view?.ExposureStops.Where(stop => stop.Recovery is null).ToArray() ?? [];
        ReleaseExposureStops = view?.ExposureStops.Where(stop => stop.Recovery is not null).ToArray() ?? [];
        ReadingRuns = view?.ReadingRuns ?? [];
        Standing = view?.Standing ?? [];
        PossibleTodos = view?.PossibleTodos ?? [];
        Due = view?.Due ?? [];
        Decisions = view?.Decisions ?? [];
        StopsAsOf = view?.StopsAsOf ?? string.Empty;
        History = view?.History ?? string.Empty;
        ShowHomeFreshness(estate);
        ObservationAge = observation is null ? "age unknown" : RemoteFreshness.Age(observation.AsOf, clock);
        Communication = observation is null ? "Communication settings have not been observed." :
            $"{(HomeObservationIsFresh(estate!) ? "Observed" : "Cached")} {observation.AsOf}; {ObservationAge}\n" + CommunicationPresentation.Describe(observation.Communication) +
            "\nPreview\n" + CommunicationPresentation.Preview(observation.Communication);
        WorkDetail = estate?.DetailKey is string key && observation?.Details.TryGetValue(key, out RemoteWorkDetail? detail) == true ? detail : null;
        RaiseDetailFreshness();
        if (estate is null)
        {
            Node = null;
            SetConnectionPath(null);
            ConnectionState = string.Empty;
            ConnectionMessage = string.Empty;
        }
        else
        {
            ConnectionObservation? checkedPath = estate.Connection.Observed;
            string state = estate.Current ? checkedPath?.State ?? ConnectionStates.Current
                : checkedPath?.State == ConnectionStates.Denied ? ConnectionStates.Denied
                : checkedPath is { State: ConnectionStates.Unavailable, Path: ConnectionPaths.Relayed } || observation is null
                    ? ConnectionStates.Unavailable : ConnectionStates.Cached;
            ShowNode(estate, state, estate.Connection.Observed?.Message ?? string.Empty);
        }
        ShowWorkers();
        ShowHandoffs();
        NotifyInspectionCommands();
    }

    private static string AttentionSubject(AttentionNotice notice)
    {
        if (notice.Ask is { } ask) return ask.Question;
        if (!Ulid.IsValid(notice.SubjectId)) return notice.Subject;
        if (notice.Subject == notice.SubjectId) return notice.SubjectType.Replace('-', ' ');
        string suffix = " " + notice.SubjectId;
        return notice.Subject.EndsWith(suffix, StringComparison.Ordinal) ? notice.Subject[..^suffix.Length] : notice.Subject;
    }

    private static string DescribeAsk(AskAttentionPreview ask)
    {
        string text = "Recommendation: " + ask.Recommendation;
        if (ask.Queued is int queued && queued > 0)
            text += queued == 1 ? "\n1 more ask waits in the queue." : $"\n{queued} more asks wait in the queue.";
        if (!string.IsNullOrWhiteSpace(ask.Subject))
            text += "\nSubject: " + ask.Subject;
        return text + string.Concat((ask.SubjectEvidence ?? []).Select(finding => "\nPinned evidence: " + finding));
    }

    private void SetClient(RemoteEstate estate, IEstateApi? client)
    {
        IEstateApi? previous = estate.Client;
        if (ReferenceEquals(previous, client)) return;
        estate.Client = client;
        if (Selected == estate)
        {
            ObserveClient(client);
            if (client is null) StopNotifications();
        }
        DisposeReplacedClient(previous);
    }

    private IEstateApi OpenClient(RemoteEstate estate)
    {
        IEstateApi api;
        try { api = connections.Connect(estate.Connection); }
        catch
        {
            SetClient(estate, null);
            throw;
        }
        SetClient(estate, api);
        return api;
    }

    private void ObserveClient(IEstateApi? client)
    {
        if (observedClient is not null) observedClient.ConnectionPathChanged -= OnClientPathChanged;
        observedClient = client as IPairedConnectionPath;
        if (observedClient is not null) observedClient.ConnectionPathChanged += OnClientPathChanged;
    }

    private void OnClientPathChanged(object? sender, EventArgs args)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnClientPathChanged(sender, args));
            return;
        }

        if (Selected is not { } estate || !ReferenceEquals(estate.Client, sender)) return;
        SetConnectionPath(PathOf(estate));
        if (Node is { } node) Node = node with { State = ConnectionWithPath };
    }

    private static string? PathOf(RemoteEstate estate) =>
        (estate.Client as IPairedConnectionPath)?.ConnectionPath ?? estate.Connection.Observed?.Path;

    private void SetConnectionPath(string? path)
    {
        if (!Set(ref connectionPath, path)) return;
        Raise(nameof(StatusLine));
        Raise(nameof(CompactStatus));
        Raise(nameof(CompactConnectionDetails));
    }

    private void ShowNode(RemoteEstate estate, string state, string message)
    {
        if (ConnectionCheckExpired(estate, state))
        {
            state = estate.Observation is null ? ConnectionStates.Unavailable : ConnectionStates.Cached;
            message = "The last connection check is out of date. Refresh to check again.";
        }
        RuntimeConnection c = estate.Connection;
        SetConnectionPath(PathOf(estate));
        ConnectionState = state;
        ConnectionMessage = message;
        Node = new NodeView(
            RuntimeIdentityScheme.Fingerprint(c.Identity), c.Address, c.EstateName ?? c.Estate, c.PrincipalName ?? c.Principal, c.Device, string.Join(", ", c.Profiles), c.PairedAt,
            ConnectionWithPath, message, c.LastCurrent?.At ?? "never")
        {
            PresenceDevelopmentBuild = c.PresenceDevice is { } device
                && (c.PresenceDevelopmentBuild == true || ObservedDevelopmentSigner(estate.Observation, device)),
        };
    }

    private static bool ObservedDevelopmentSigner(RemoteObservation? observation, string device) =>
        observation?.Status.Json is { ValueKind: JsonValueKind.Object } status
        && status.TryGetProperty("developmentBuildDevices", out JsonElement devices) && devices.ValueKind == JsonValueKind.Array
        && devices.EnumerateArray().Any(row => row.ValueKind == JsonValueKind.Object
            && row.TryGetProperty("id", out JsonElement id) && id.ValueKind == JsonValueKind.String && id.ValueEquals(device));

    private static async Task<IReadOnlyList<ProductItem>> ProductsAsync(IEstateApi api)
    {
        var items = new List<ProductItem>();
        foreach (RecordResponse product in await api.RecordsAsync("product", CancellationToken.None).ConfigureAwait(true))
        {
            JsonElement body = product.Envelope.TryGetProperty("body", out JsonElement b) ? b : default;
            string? name = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            string id = product.Envelope.TryGetProperty("id", out JsonElement i) && i.ValueKind == JsonValueKind.String ? i.GetString() ?? "?" : "?";
            items.Add(new ProductItem(name ?? id, id) { Hash = product.Hash });
        }

        return items;
    }
}
