// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Avalonia.Threading;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Updates;
using Vericairn.Sdk;

namespace Vericairn.Workbench;

/// <summary>A region of the shell's primary navigation.</summary>
public sealed record Region(string Name, string Question);

/// <summary>A connection name and id for the Workbench opening controls.</summary>
public sealed record PairedEstateTarget(string Id, string Name);

/// <summary>
/// The shell's state: the target context, navigation, documents, the inspector, the activity log, the layout and the views
/// of home, work and runtime. Estate state comes from the runtime's responses; release notices are labelled machine-local knowledge.
/// </summary>
public sealed partial class ShellViewModel : Observable, IDisposable
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    private readonly Func<string, IEstateConnection> connect;
    private readonly IRuntimeManager runtime;
    private readonly Preferences preferences;
    private readonly ReleaseUpdates updates;
    private readonly RuntimeConnections pairedConnections;
    private readonly Func<RuntimeConnection, PairedEstateConnection> connectPaired;
    private string updateDisclosure = string.Empty;
    private string updateNotice = string.Empty;
    private PublishedRelease? availableRelease;
    private JsonElement updatePin;
    private IEstateConnection? connection;
    private LocalDraftTarget? localDraftTarget;
    private EstateView estate = EstateView.From(default(JsonElement), string.Empty);
    private Document? selectedDocument;
    private Region selectedRegion;
    private string inspector = "Select something to inspect it.";
    private string status = "No estate open.";
    private bool statusIsRefusal;
    private string actingPrincipal = "read-only: no admitted device on this machine";
    private DeviceRow? selectedActing;
    private bool choosingActing;
    private string? actingRole;
    private string? describedPrincipal;
    private string? describedPrincipalName;
    private string freshness = "no view yet";
    private string lastPersonObservation = "Last observed by a person: unknown.";
    private ShellLayout layout;
    private string estatePath = string.Empty;
    private bool choosingEstate;

    /// <summary>A shell over a way to connect and a runtime manager.</summary>
    public ShellViewModel(Func<string, IEstateConnection> connect, IRuntimeManager runtime, Preferences preferences)
        : this(connect, runtime, preferences, new ReleaseUpdates(Vericairn.Providers.GitHub.Releases.GitHubReleaseSource.Default)) { }

    internal ShellViewModel(Func<string, IEstateConnection> connect, IRuntimeManager runtime, Preferences preferences, ReleaseUpdates updates,
        RuntimeConnections? pairedConnections = null, Func<RuntimeConnection, PairedEstateConnection>? connectPaired = null)
    {
        RefreshCommand = new AsyncCommand(() => RefreshAsync(), () => !IsBusy, Unexpected);
        CancelCommand = new AsyncCommand(() => { CancelCurrentRequest(); return Task.CompletedTask; }, () => IsBusy, Unexpected);
        this.connect = connect;
        this.runtime = runtime;
        this.preferences = preferences;
        this.updates = updates;
        this.pairedConnections = pairedConnections ?? new RuntimeConnections();
        this.connectPaired = connectPaired ?? (target => new PairedEstateConnection(target, this.pairedConnections));
        layout = preferences.LoadLayout();
        Regions = new ObservableCollection<Region>(
        [
            new("Home", "What needs me? What changed?"),
            new("Work", "Who is doing what, with what permission?"),
            new("Goals", "What are we carrying out, and what waits on whom?"),
            new("Products", "What are we building and why?"),
            new("Releases", "What is ready, delivered, running or still owed?"),
            new("Runtime", "Is the daemon serving this estate, and how do I start or stop it?"),
            new("Records", "What exactly is on record?"),
        ]);
        selectedRegion = Regions[0];
        Recent = new ObservableCollection<string>(preferences.Recent());
    }

    /// <inheritdoc />
    public void Dispose()
    {
        CancelCurrentRequest();
        connection?.Dispose();
        connection = null;
    }

    /// <summary>Primary navigation.</summary>
    public ObservableCollection<Region> Regions { get; }

    /// <summary>Open documents.</summary>
    public ObservableCollection<Document> Documents { get; } = [];

    /// <summary>The activity log: what the client did and what the runtime answered.</summary>
    public ObservableCollection<string> Activity { get; } = [];

    /// <summary>Attention items of home.</summary>
    public ObservableCollection<AttentionItem> Attention { get; } = [];

    /// <summary>The progress report's summary on home, one row per section; opening a row opens the whole report.</summary>
    public ObservableCollection<ProgressRow> Progress { get; } = [];

    /// <summary>Work orders.</summary>
    public ObservableCollection<WorkOrderRow> WorkOrders { get; } = [];

    /// <summary>Assignments.</summary>
    public ObservableCollection<AssignmentRow> Assignments { get; } = [];

    /// <summary>Releases.</summary>
    public ObservableCollection<ReleaseRowView> Releases { get; } = [];

    /// <summary>The stops of the estate's runs, from status: each step that waits on a person, why, on whom, and a reserved act's exact command.</summary>
    public ObservableCollection<StopRow> Stops { get; } = [];

    /// <summary>True while a run has a stop to show.</summary>
    public bool HasStops => Stops.Count > 0;

    /// <summary>When the stops shown were derived: as of the estate's newest record, from canonical status.</summary>
    public string StopsAsOf { get; private set; } = string.Empty;

    /// <summary>From 0.9.4 (GOAL-07), the estate's standing agents, from status: each one's state, next occurrence, deferrals and period spend.</summary>
    public ObservableCollection<StandingRow> Standing { get; } = [];

    /// <summary>True while the estate has a standing agent to show.</summary>
    public bool HasStanding => Standing.Count > 0;

    /// <summary>From 0.9.4 (PROC-18), the due times of the estate's runs, from status: each step whose timing gates its start, before it runs.</summary>
    public ObservableCollection<DueRow> Due { get; } = [];

    /// <summary>True while a run has a due time to show.</summary>
    public bool HasDue => Due.Count > 0;

    /// <summary>From 0.9.4 (PROC-19), the decisions of the estate's runs, from status: who decided what and why, or that a step waits on its decider.</summary>
    public ObservableCollection<DecisionRow> Decisions { get; } = [];

    /// <summary>True while a run has a decision to show.</summary>
    public bool HasDecisions => Decisions.Count > 0;

    /// <summary>Recently opened estates.</summary>
    public ObservableCollection<string> Recent { get; }

    /// <summary>The connections paired from this machine and available to open.</summary>
    public IReadOnlyList<PairedEstateTarget> PairedEstates => pairedConnections.List()
        .Select(c => new PairedEstateTarget(c.Id, $"{c.EstateName ?? c.Estate} · {c.PrincipalName ?? c.Principal}")).ToList();

    /// <summary>Whether the estate opening controls are visible.</summary>
    public bool ShowEstatePicker => choosingEstate || !HasEstate;

    internal void ShowOpenEstate()
    {
        choosingEstate = true;
        Raise(nameof(PairedEstates));
        Raise(nameof(ShowEstatePicker));
    }

    private void EstateOpened()
    {
        choosingEstate = false;
        Raise(nameof(HasEstate));
        Raise(nameof(ShowEstatePicker));
        Raise(nameof(CanManageRuntime));
    }

    /// <summary>Admitted devices held on this machine; the acting principal is chosen among their principals.</summary>
    public ObservableCollection<DeviceRow> ActingCandidates { get; } = [];

    /// <summary>
    /// An explicit acting principal id (the --as argument). The selector then shows the admitted device of that principal held
    /// here, the one the runtime signs with; choosing another device in the selector replaces it.
    /// </summary>
    public string? ActingOverride
    {
        get => actingOverride;
        set
        {
            if (actingOverride == value) return;
            string? previous = ActingPrincipalId;
            actingOverride = value;
            if (connection is not null && previous != ActingPrincipalId) ShowActingWithoutDetails();
            ClearRemoteHandoffViews();
            RefreshHeldPreviewAccess();
            ClearReleaseRecoveryPreviews();
        }
    }

    private string? actingOverride;

    /// <summary>The chosen device, and so the acting principal.</summary>
    public DeviceRow? SelectedActing
    {
        get => selectedActing;
        set
        {
            if (Set(ref selectedActing, value))
            {
                // A person choosing a device chooses its principal, which replaces a principal named with --as; the shell's own
                // selection while it refreshes the candidates never does.
                if (!choosingActing && value is not null && ActingOverride is not null && value.Principal != ActingOverride)
                {
                    ActingOverride = null;
                }

                ShowActingWithoutDetails();
                ClearRemoteHandoffViews();
                RefreshHeldPreviewAccess();
                ClearReleaseRecoveryPreviews();
                if (IsBusy) actingRefreshPending = true;
                else _ = RefreshActingAsync();
            }
        }
    }

    private void ClearRemoteHandoffViews()
    {
        foreach (HandoffDocument page in Documents.OfType<HandoffDocument>()) page.ClearRemoteHandoffs();
    }

    private void ClearReleaseRecoveryPreviews()
    {
        foreach (ReleaseWorkspace page in Documents.OfType<ReleaseWorkspace>())
        {
            page.ClearRecoveryPreview();
            page.CanDispatchHere = false;
        }
    }

    /// <summary>The principal id writes are authored by, or null.</summary>
    public string? ActingPrincipalId => connection is PairedEstateConnection paired ? paired.Connection.Principal : ActingOverride ?? selectedActing?.Principal;

    /// <summary>The selected region.</summary>
    public Region SelectedRegion
    {
        get => selectedRegion;
        set
        {
            if (Set(ref selectedRegion, value) && value is not null)
            {
                Raise(nameof(HomeSelected));
                _ = SelectRegionAsync(value);
            }
        }
    }

    /// <summary>Whether home is the selected region.</summary>
    public bool HomeSelected => selectedRegion?.Name == "Home";

    /// <summary>The selected document.</summary>
    public Document? SelectedDocument { get => selectedDocument; set => Set(ref selectedDocument, value); }

    /// <summary>The inspector text.</summary>
    public string Inspector { get => inspector; private set => Set(ref inspector, value); }

    /// <summary>The status line.</summary>
    public string Status
    {
        get => status;
        internal set
        {
            if (status != value)
            {
                StatusIsRefusal = false;
                ProgressPollFailure = string.Empty;
            }
            Set(ref status, value);
        }
    }

    /// <summary>Whether the status line carries a refusal that should take focus.</summary>
    public bool StatusIsRefusal { get => statusIsRefusal; private set => Set(ref statusIsRefusal, value); }

    private void ShowShellRefusal(string message)
    {
        Status = message;
        StatusIsRefusal = true;
    }

    /// <summary>The machine-local release check's disclosure and off switch, visible even without an estate.</summary>
    public string UpdateDisclosure { get => updateDisclosure; private set => Set(ref updateDisclosure, value); }

    /// <summary>A newer published release and the explicit upgrade routes, outside canonical estate status.</summary>
    public string UpdateNotice
    {
        get => updateNotice;
        private set { if (Set(ref updateNotice, value)) Raise(nameof(HasUpdateNotice)); }
    }

    /// <summary>Whether there is a newer-release notice to display.</summary>
    public bool HasUpdateNotice => updateNotice.Length > 0;

    internal async Task RefreshUpdatesAsync()
    {
        availableRelease = await updates.CheckAsync().ConfigureAwait(true);
        UpdateDisclosure = ReleaseUpdates.Disclosure(updates.Enabled);
        RenderUpdateNotice();
    }

    private void RenderUpdateNotice()
    {
        string installed = typeof(ShellViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        UpdateNotice = connection is null ? ReleaseUpdates.Notice(availableRelease, installed)
            : ReleaseUpdates.EstateNotice(availableRelease, installed, updatePin);
    }

    /// <summary>The path typed on the first screen.</summary>
    public string EstatePath { get => estatePath; set => Set(ref estatePath, value); }

    /// <summary>Whether an estate is open (a connection exists, available or not).</summary>
    public bool HasEstate => connection is not null;

    /// <summary>Estate display name.</summary>
    public string EstateName => connection is null ? "No estate" : estate.Name;

    /// <summary>The pinned Vericairn.</summary>
    public string Pin => estate.Pin;

    /// <summary>The history line, in the words status prints: adopted or not, heads by short hash, witnessed count, tail and standing problems.</summary>
    public string History => connection is null ? string.Empty : estate.History;

    /// <summary>The runtime vocabulary word.</summary>
    public string RuntimeMode => connection?.Mode ?? "unavailable";

    /// <summary>The runtime mode's label.</summary>
    public string RuntimeLabel => connection is PairedEstateConnection paired ? paired.Label : StateLanguage.Label("runtime", RuntimeMode);

    /// <summary>Whether this session can use Workbench's machine-local runtime controls.</summary>
    public bool CanManageRuntime => connection is not PairedEstateConnection;

    internal bool RelayRefreshDue => connection is PairedEstateConnection paired && paired.Connection.RelayRefreshDue(pairedConnections.Clock.GetUtcNow());

    /// <summary>Where the daemon serves.</summary>
    public string RuntimeWhere => connection?.Where ?? string.Empty;

    /// <summary>The acting principal, as the devices held here say.</summary>
    public string ActingPrincipal { get => actingPrincipal; private set => Set(ref actingPrincipal, value); }

    /// <summary>The clock that dates each view; tests pin it to a time of day.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>When the view was taken.</summary>
    public string Freshness { get => freshness; private set => Set(ref freshness, value); }

    /// <summary>The last explicit human observation from status, distinct from this client's refresh time.</summary>
    public string LastPersonObservation { get => lastPersonObservation; private set => Set(ref lastPersonObservation, value); }

    /// <summary>The layout.</summary>
    public ShellLayout Layout
    {
        get => layout;
        private set
        {
            if (Set(ref layout, value))
            {
                preferences.SaveLayout(value);
                Raise(nameof(LeftVisible));
                Raise(nameof(RightVisible));
                Raise(nameof(BottomVisible));
            }
        }
    }

    /// <summary>Left panel visibility.</summary>
    public bool LeftVisible => layout.LeftVisible;

    /// <summary>Right panel visibility.</summary>
    public bool RightVisible => layout.RightVisible;

    /// <summary>Bottom panel visibility.</summary>
    public bool BottomVisible => layout.BottomVisible;

    private async Task OpenPairedEstateCoreAsync(string id, CancellationToken cancellationToken)
    {
        if (pairedConnections.Find(id) is not RuntimeConnection target)
        {
            Status = "This machine has no connection with that id. Check the paired connections and select one to open.";
            return;
        }

        bool reconnecting = connection is PairedEstateConnection previous
            && PairedRuntimeIdentity(previous.Connection) == PairedRuntimeIdentity(target);
        ClearPairedTargetViews(keepDrafts: reconnecting);
        connection?.Dispose();
        updatePin = default;
        UpdateNotice = string.Empty;
        PairedEstateConnection paired = connectPaired(target);
        paired.PathChanged += OnPairedPathChanged;
        connection = paired;
        EstateOpened();
        await RefreshCoreAsync(cancellationToken: cancellationToken).ConfigureAwait(true);
    }

    private void OnPairedPathChanged(object? sender, EventArgs args)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnPairedPathChanged(sender, args));
            return;
        }

        if (ReferenceEquals(sender, connection)) Raise(nameof(RuntimeLabel));
    }

    private void ClearPairedTargetViews(bool keepDrafts = false)
    {
        InvalidateCompanions();
        if (keepDrafts)
        {
            foreach (Document page in Documents.Where(page => !page.IsBoundDraft).ToArray()) Documents.Remove(page);
        }
        else
        {
            Documents.Clear();
        }
        SelectedDocument = null;
        Inspector = "Select something to inspect it.";
        estate = EstateView.From(default(JsonElement), string.Empty);
        Attention.Clear();
        Progress.Clear();
        WorkOrders.Clear();
        Assignments.Clear();
        Releases.Clear();
        Stops.Clear();
        Standing.Clear();
        Due.Clear();
        Decisions.Clear();
        ActingCandidates.Clear();
        selectedActing = null;
        Raise(nameof(SelectedActing));
        ActingPrincipal = "checking this machine's paired device";
        actingRole = null;
        Freshness = "no view yet";
        LastPersonObservation = "Last observed by a person: unknown.";
        StopsAsOf = string.Empty;
        Raise(nameof(EstateName));
        Raise(nameof(Pin));
        Raise(nameof(History));
        Raise(nameof(HasStops));
        Raise(nameof(HasStanding));
        Raise(nameof(HasDue));
        Raise(nameof(HasDecisions));
        Raise(nameof(StopsAsOf));
    }

    /// <summary>Opens an estate: connects, starts the daemon when none answers, and refreshes.</summary>
    private async Task OpenEstateCoreAsync(string root, CancellationToken cancellationToken = default)
    {
        root = root.Trim();
        if (string.IsNullOrEmpty(root))
        {
            Status = "Name the estate's root directory.";
            return;
        }

        if (!File.Exists(Path.Combine(root, "estate", "manifest.json")))
        {
            Status = $"{root} is not an estate root (no estate/manifest.json). Reconnect, locate it, inspect an export or recover; nothing is created here.";
            return;
        }

        if (connection is PairedEstateConnection) ClearPairedTargetViews();
        connection?.Dispose();
        updatePin = default;
        UpdateNotice = string.Empty;
        InvalidateCompanions();
        connection = connect(root);
        localDraftTarget = connection is DaemonConnection ? null : CaptureLocalDraftTarget(connection.Root);
        actingRole = null;
        // From 0.9.7 (FIX-205) the picker stays open over the estate until the open completes, so an open canceled with Escape or stopped by
        // a failure leaves one state: this connection held as the estate's, with the picker below its tabs and the layout of both.
        choosingEstate = true;
        Raise(nameof(CanManageRuntime));
        await connection.RefreshAsync(cancellationToken).ConfigureAwait(true);
        Log($"opened {root}: {connection.Mode}");
        // As before 0.9.7, the estate is remembered before its first status is read: once a daemon answers, or once the start command
        // has returned. An open whose first status read fails or reaches its deadline still lists the estate among the recent ones.
        if (connection.Api is null)
        {
            Status = "No daemon answers for this estate; starting the runtime.";
            await StartRuntimeCoreAsync(() => RememberEstate(root), cancellationToken).ConfigureAwait(true);
        }
        else
        {
            RememberEstate(root);
            await RefreshCoreAsync(rediscover: false, cancellationToken: cancellationToken).ConfigureAwait(true);
        }

        EstateOpened();
    }

    private void RememberEstate(string root)
    {
        preferences.Remember(root);
        if (!Recent.Contains(root))
        {
            Recent.Insert(0, root);
        }
    }

    /// <summary>
    /// From 0.9.7 (FIX-205), after an open that was canceled or failed, the status names what stopped it and how to open it again, and the
    /// picker's path field holds the estate's root, also when the open came from the command line or the recent list.
    /// </summary>
    private void EstateOpenStopped(string root, ClientFailure failure)
    {
        root = root.Trim();
        if (connection?.Root != root || !ShowEstatePicker)
        {
            return;
        }

        EstatePath = root;
        Status = $"Opening {root} stopped: {failure.Message} The estate picker stays open with its path in Estate root: choose Open or press Enter there to open it again.";
    }

    /// <summary>
    /// Refreshes every view from the runtime. A start passes its launched daemon's first status read, or how that read failed, which is
    /// reported as any failed status read is.
    /// </summary>
    private async Task RefreshCoreAsync(bool rediscover = true, StatusResponse? openingStatus = null, ExceptionDispatchInfo? openingFailure = null,
        bool showRegion = true, CancellationToken cancellationToken = default)
    {
        if (connection is null)
        {
            return;
        }

        if (rediscover)
        {
            await connection.RefreshAsync(cancellationToken).ConfigureAwait(true);
        }
        Raise(nameof(RuntimeMode));
        Raise(nameof(RuntimeLabel));
        Raise(nameof(RuntimeWhere));
        if (connection.Api is null)
        {
            Status = connection is PairedEstateConnection ? $"{connection.Root}: {RuntimeLabel}; {connection.Where}"
                : $"{connection.Root}: {StateLanguage.Label("runtime", "unavailable")}; the last view is kept as cached.";
            RequestState = "unavailable";
            Freshness = "cached";
            RefreshHeldPreviewAccess();
            InvalidateCompanions();
            foreach (HandoffDocument page in Documents.OfType<HandoffDocument>())
            {
                page.Unavailable();
            }
            return;
        }

        try
        {
            openingFailure?.Throw();
            StatusResponse response = openingStatus ?? await connection.Api.StatusAsync(cancellationToken: cancellationToken).ConfigureAwait(true);
            updatePin = response.Json.TryGetProperty("vericairn", out JsonElement pin) ? pin.Clone() : default;
            RenderUpdateNotice();
            LastPersonObservation = response.Json.TryGetProperty("lastObservedByPerson", out JsonElement observed) && observed.ValueKind == JsonValueKind.Object
                ? $"Last observed by a person: {Str(observed, "at")} · {Str(observed, "name") ?? Str(observed, "by")} · observation {Str(observed, "record")}."
                : "Last observed by a person: unknown (no estate observation recorded).";
            string now = Clock.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            estate = EstateView.From(response, now);
            Freshness = $"current as of {now}";

            Replace(Attention, estate.Attention);
            foreach (HandoffDocument page in Documents.OfType<HandoffDocument>())
            {
                await page.ReadRemoteHandoffsAsync(cancellationToken).ConfigureAwait(true);
                if (page.HasPackage)
                {
                    await page.CompareAsync(cancellationToken).ConfigureAwait(true);
                }
            }
            Replace(WorkOrders, estate.WorkOrders);
            Replace(Assignments, estate.Assignments);
            Replace(Releases, estate.Releases);
            Replace(Stops, estate.Stops);
            Replace(Standing, estate.Standing);
            Raise(nameof(HasStanding));
            Replace(Due, estate.Due);
            Replace(Decisions, estate.Decisions);
            StopsAsOf = estate.StopsAsOf;
            Raise(nameof(HasStops));
            Raise(nameof(HasDue));
            Raise(nameof(HasDecisions));
            Raise(nameof(StopsAsOf));
            List<CompanionCatalogDocument> catalogs = Documents.OfType<CompanionCatalogDocument>().ToList();
            if (catalogs.Count > 0)
            {
                CompanionsResponse coverage = await connection.Api.CompanionsAsync(cancellationToken).ConfigureAwait(true);
                foreach (CompanionCatalogDocument page in catalogs) page.Fill(coverage);
            }
            foreach (CompanionDocument page in Documents.OfType<CompanionDocument>().ToList())
                await page.RefreshAsync(connection.Api, cancellationToken: cancellationToken).ConfigureAwait(true);
            foreach (LivingDocumentsWorkspace page in Documents.OfType<LivingDocumentsWorkspace>().ToList())
            {
                page.Fill((await TryAsync(async () => (await connection.Api.DocumentsAsync(cancellationToken: cancellationToken).ConfigureAwait(true))).ConfigureAwait(true)) ?? []);
            }

            foreach (ReleaseWorkspace page in Documents.OfType<ReleaseWorkspace>().ToList())
            {
                await FillReleaseAsync(page, cancellationToken: cancellationToken).ConfigureAwait(true);
            }

            foreach (RuntimeDocument page in Documents.OfType<RuntimeDocument>().ToList())
            {
                await FillRuntimeAsync(page, cancellationToken: cancellationToken).ConfigureAwait(true);
            }

            foreach (GoalsWorkspace page in Documents.OfType<GoalsWorkspace>().ToList())
            {
                await page.FillAsync(cancellationToken: cancellationToken).ConfigureAwait(true);
            }
            IReadOnlyList<DeviceRow> devices = (await connection.Api.DevicesAsync(cancellationToken: cancellationToken).ConfigureAwait(true));
            List<DeviceRow> held = devices.Where(d => (connection is PairedEstateConnection paired
                ? d.Id == paired.Connection.Device : d.HeldHere) && d.Admission.StartsWith("admitted", StringComparison.OrdinalIgnoreCase)).ToList();
            string? previous = selectedActing?.Id;
            choosingActing = true;
            try
            {
                Replace(ActingCandidates, held);

                // A principal named with --as gets the device the runtime signs its records with: its first admitted device held
                // here, in the runtime's own order. Otherwise the chosen device stays chosen while it is held, or the first is.
                selectedActing = connection is not PairedEstateConnection && ActingOverride is not null
                    ? held.FirstOrDefault(d => d.Principal == ActingOverride)
                    : held.FirstOrDefault(d => d.Id == previous) ?? held.FirstOrDefault();
                Raise(nameof(SelectedActing));
                RefreshHeldPreviewAccess();
            }
            finally
            {
                choosingActing = false;
            }

            RecordResponse? principal = (await DescribeActingAsync(cancellationToken: cancellationToken).ConfigureAwait(true));
            string? recipient = HumanRecipient(principal);
            await RefreshCommunicationAsync(response, recipient, cancellationToken: cancellationToken).ConfigureAwait(true);
            // Home and required attention use the same observation, including its failure. A second fetch used to repeat
            // the full estate load just to present the same report under the now-known communication settings.
            ProgressResponse? progress = await TryAsync(() => connection.Api.ProgressAsync(cancellationToken)).ConfigureAwait(true);
            FillProgress(progress);
            await RefreshWorkObservationsAsync(connection.Api, cancellationToken).ConfigureAwait(true);
            await AddCommunicationAttentionAsync(recipient, progress, cancellationToken: cancellationToken).ConfigureAwait(true);
            Status = $"{estate.Name}: {estate.Records} records, {Attention.Count} attention items, {StateLanguage.Label("runtime", connection.Mode)}.";
            Raise(nameof(EstateName));
            Raise(nameof(Pin));
            Raise(nameof(History));
            if (showRegion) await ShowRegionAsync(SelectedRegion, cancellationToken: cancellationToken).ConfigureAwait(true);
        }
        catch (Exception exception) when ((exception is IOException or InvalidOperationException or HttpRequestException or JsonException) && ClientFailure.FromException(exception) is null)
        {
            Status = "The runtime did not answer: " + exception.Message;
            RequestState = "unavailable";
            Freshness = "cached";
            RefreshHeldPreviewAccess();
            InvalidateCompanions();
            foreach (HandoffDocument page in Documents.OfType<HandoffDocument>())
            {
                page.Unavailable();
            }
        }
    }

    private void ShowActingWithoutDetails()
    {
        string? id = ActingPrincipalId;
        string? device = ActingDeviceName(id);
        actingRole = null;
        ActingPrincipal = id is null
            ? "read-only: no admitted device on this machine"
            : $"{ActingName(id)} ({(device is null ? "named with --as" : "device " + device)}, details unavailable)";
        Raise(nameof(ActingPrincipalId));
    }

    private string? ActingDeviceName(string? id) => connection is PairedEstateConnection paired
        ? paired.Connection.Device
        : selectedActing is not null && selectedActing.Principal == id ? selectedActing.Name ?? selectedActing.Id : null;

    private async Task<RecordResponse?> DescribeActingAsync(CancellationToken cancellationToken = default)
    {
        string? id = ActingPrincipalId;
        IEstateConnection? target = connection;
        DeviceRow? device = selectedActing;
        ShowActingWithoutDetails();
        if (id is null || target?.Api is not IEstateApi api) return null;

        string? deviceName = ActingDeviceName(id);
        string name = ActingName(id);
        string? role = null;
        RecordResponse? principal = null;
        ExceptionDispatchInfo? principalFailure = null;
        try
        {
            // A principal is identified by its first record; its name and roles are those of its current revision.
            principal = await CurrentPrincipalAsync(api, id, cancellationToken: cancellationToken).ConfigureAwait(true);
            if (principal is not null && principal.Envelope.TryGetProperty("body", out JsonElement body))
            {
                name = body.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? name : name;
                if (body.TryGetProperty("roles", out JsonElement roles) && roles.ValueKind == JsonValueKind.Array)
                {
                    role = roles.EnumerateArray().Any(r => r.GetString() == "operator") ? "operator" : roles.EnumerateArray().Select(r => r.GetString()).FirstOrDefault() ?? string.Empty;
                }
            }
        }
        catch (Exception exception) when ((exception is IOException or InvalidOperationException or HttpRequestException or JsonException) && ClientFailure.FromException(exception) is null)
        {
            Log("principal lookup failed: " + exception.Message);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && ClientFailure.FromException(exception) is not null)
        {
            // Keep the command's failure reporting after publishing any independently readable policy.
            principalFailure = ExceptionDispatchInfo.Capture(exception);
        }

        if (!StillCurrent()) return null;
        if (principal is not null)
        {
            describedPrincipal = id;
            describedPrincipalName = name;
        }
        actingRole = role;

        string roleDetail = role is null ? ", role details unavailable" : string.Empty;
        if (deviceName is not null)
        {
            string deviceDetail = role is null ? ", details unavailable" : string.Empty;
            ActingPrincipal = $"{name} (device {deviceName}{deviceDetail})";
        }
        else
        {
            ActingPrincipal = $"{name} (named with --as, signing policy details unavailable{roleDetail})";
            bool? required = await SignaturesRequiredAsync(api, cancellationToken).ConfigureAwait(true);
            if (!StillCurrent()) return null;
            if (required is bool signaturesRequired)
            {
                ActingPrincipal = signaturesRequired
                    ? $"{name}: writes will be refused (named with --as; no admitted device of this principal is held here{roleDetail})"
                    : $"{name}: writes will be unsigned (named with --as; no device of this principal is held here{roleDetail})";
            }
        }

        principalFailure?.Throw();
        Raise(nameof(ActingPrincipalId));
        if (id == ActingPrincipalId)
            foreach (ReleaseWorkspace page in Documents.OfType<ReleaseWorkspace>())
                page.CanDispatchHere = CanManageRuntime && actingRole == "operator";
        return principal;

        // A new choice can replace this one while either read is waiting.
        bool StillCurrent() => ReferenceEquals(target, connection) && ReferenceEquals(api, Api)
            && ReferenceEquals(device, selectedActing) && id == ActingPrincipalId;
    }

    /// <summary>
    /// From 0.9.7 (FIX-205), the whole acting line in the inspector, for a keyboard user who reaches the target bar's acting line, which a
    /// narrow window shortens. From 0.9.7 a line for a principal named with --as leads with what happens to its writes.
    /// </summary>
    public void InspectActing() => Inspector = "Who acts: " + ActingPrincipal + "." + (ActingPrincipalId is null
        ? " Workbench writes nothing until a principal acts; the chooser beside this line lists the admitted devices held on this machine."
        : " Workbench's writes are authored as this principal; the chooser beside this line lists the admitted devices held on this machine.");

    /// <summary>Whether the estate's current policy requires signatures, or null when the read fails.</summary>
    private async Task<bool?> SignaturesRequiredAsync(IEstateApi api, CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<RecordResponse> charters = await api.RecordsAsync("estate", cancellationToken).ConfigureAwait(true);
            RecordResponse? charter = charters.Count > 0 ? charters[0] : null;
            return charter is not null
                && charter.Envelope.TryGetProperty("body", out JsonElement body)
                && body.TryGetProperty("policies", out JsonElement policies)
                && policies.TryGetProperty("signatures", out JsonElement policy)
                && policy.ValueKind == JsonValueKind.String
                && policy.GetString() == "required";
        }
        catch (Exception exception) when ((exception is IOException or InvalidOperationException or HttpRequestException or JsonException) && ClientFailure.FromException(exception) is null)
        {
            Log("estate policy lookup failed: " + exception.Message);
            return null;
        }
    }

    /// <summary>The current revision of the principal whose identity, the id of its first record, is given; or null.</summary>
    internal static async Task<RecordResponse?> CurrentPrincipalAsync(IEstateApi api, string identity, CancellationToken cancellationToken = default)
    {
        foreach (RecordResponse candidate in (await api.RecordsAsync("principal", cancellationToken: cancellationToken).ConfigureAwait(true)))
        {
            string first = candidate.Id;
            string? earlier = Supersedes(candidate.Envelope);
            var seen = new HashSet<string>(StringComparer.Ordinal) { first };
            while (earlier is not null && seen.Add(earlier))
            {
                first = earlier;
                earlier = (await api.RecordAsync(earlier, cancellationToken: cancellationToken).ConfigureAwait(true)) is RecordResponse previous ? Supersedes(previous.Envelope) : null;
            }

            if (first == identity)
            {
                return candidate;
            }
        }

        return null;
    }

    private static string? Supersedes(JsonElement envelope) =>
        envelope.TryGetProperty("supersedes", out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Starts the daemon through the runtime manager and reconnects.</summary>
    private Task StartRuntimeCoreAsync(CancellationToken cancellationToken = default) => StartRuntimeCoreAsync(null, cancellationToken);

    /// <summary>
    /// Starts the daemon through the runtime manager and reconnects. An open passes <paramref name="started"/>, which runs once the start
    /// command has returned, or at once where no start is made, and before any status is read.
    /// </summary>
    private async Task StartRuntimeCoreAsync(Action? started, CancellationToken cancellationToken)
    {
        if (connection is null || !CanManageRuntime)
        {
            started?.Invoke();
            return;
        }

        // The explicit Start command can be used while an estate is already connected.
        if (connection.Api is not null)
        {
            await connection.RefreshAsync(cancellationToken).ConfigureAwait(true);
            if (connection.Api is not null)
            {
                await RefreshCoreAsync(rediscover: false, cancellationToken: cancellationToken).ConfigureAwait(true);
                return;
            }
        }

        RuntimeOutcome outcome = await runtime.StartAsync(connection.Root, cancellationToken).ConfigureAwait(true);
        Log($"runtime start: {(outcome.Ok ? "answered" : "did not answer")}: {outcome.Output}");
        started?.Invoke();
        if (outcome is { Ok: true, Launch: null, LaunchedNothing: true })
        {
            // The start found a daemon already serving and launched nothing, so no receipt exists for its request. Workbench connects
            // through ordinary discovery, as before 0.9.7, and trusts the daemon only as far as that discovery checks it.
            await RefreshCoreAsync(cancellationToken: cancellationToken).ConfigureAwait(true);
            return;
        }

        (string? failure, StatusResponse? status, ExceptionDispatchInfo? statusFailure) = outcome switch
        {
            { Ok: false } => ("The start command failed.", null, null),
            { Launch: DaemonInstance launch } => await ConnectLaunchedRuntimeAsync(connection, launch, cancellationToken).ConfigureAwait(true),
            { LaunchReceiptUnavailable: true } => (DaemonConnection.LaunchReceiptRefusal + ".", null, null),
            _ => ("The start command did not identify a newly launched daemon.", null, null),
        };

        cancellationToken.ThrowIfCancellationRequested();
        // If the start failed, another daemon may have begun serving since the launcher checked.
        await RefreshCoreAsync(rediscover: !outcome.Ok, openingStatus: status, openingFailure: statusFailure, cancellationToken: cancellationToken)
            .ConfigureAwait(true);
        if (failure is not null && (outcome.Ok || connection.Api is null))
        {
            string startDetail = string.IsNullOrWhiteSpace(outcome.Output) ? string.Empty : $" Start reported: {outcome.Output}";
            Status = $"Workbench could not connect to a daemon from its start request for {connection.Root}. {failure}{startDetail}";
            Log(Status);
        }
    }

    /// <summary>
    /// Connects to the daemon a start launched: its launch is confirmed within the launch window, and its first estate status is read
    /// after the window, under the client's ordinary Status deadline as any status read is. Since 0.9.7 (FIX-224) a status read can wait
    /// on live confirmations longer than the window. A status read that fails is returned to be reported as any failed status read is,
    /// with the launched daemon connected; a launch that is not confirmed again after the read stays disconnected.
    /// </summary>
    private async Task<(string? Failure, StatusResponse? Status, ExceptionDispatchInfo? StatusFailure)> ConnectLaunchedRuntimeAsync(
        IEstateConnection target, DaemonInstance launch, CancellationToken cancellationToken)
    {
        if (await ReconnectLaunchedRuntimeAsync(target, launch, cancellationToken).ConfigureAwait(true) is { } failure)
        {
            return (failure, null, null);
        }

        try
        {
            (LaunchReconnect result, StatusResponse? status) = await target.ReadLaunchStatusAsync(cancellationToken).ConfigureAwait(true);
            return result == LaunchReconnect.Connected && status is not null
                ? (null, status, null)
                : ($"Expected process {launch.ProcessId}. {target.Where}.", null, null);
        }
        catch (Exception exception)
        {
            return (null, null, ExceptionDispatchInfo.Capture(exception));
        }
    }

    private async Task<string?> ReconnectLaunchedRuntimeAsync(IEstateConnection target, DaemonInstance launch, CancellationToken cancellationToken)
    {
        // Retry a missed probe within one deadline for health and the launch's confirmation. The first estate status is read after it.
        TimeSpan wait = TimeSpan.FromSeconds(10);
        using var deadline = new CancellationTokenSource(wait, Clock);
        using var reconnect = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        string instance = $"process {launch.ProcessId}";
        string? lastCheck = null;
        try
        {
            while (!reconnect.IsCancellationRequested)
            {
                LaunchReconnect observation = await target.ReconnectAsync(launch, reconnect.Token).ConfigureAwait(true);
                if (observation == LaunchReconnect.Connected) return null;
                if (observation == LaunchReconnect.Mismatch)
                    return $"Expected {instance}. {target.Where}.";
                lastCheck = target.Where;
                await Task.Delay(TimeSpan.FromMilliseconds(200), reconnect.Token).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // The reconnect window elapsed. The last transport detail is kept below.
        }

        return $"No verified startup response for {instance} within {wait.TotalSeconds:0} seconds. Last connection check: {lastCheck ?? target.Where}.";
    }

    /// <summary>Asks the daemon to stop and refreshes.</summary>
    private async Task StopRuntimeCoreAsync(CancellationToken cancellationToken = default)
    {
        if (connection is null || !CanManageRuntime)
        {
            return;
        }

        RuntimeOutcome outcome = await runtime.StopAsync(connection.Root, cancellationToken).ConfigureAwait(true);
        Log($"runtime stop: {outcome.Output}");
        await RefreshCoreAsync(cancellationToken: cancellationToken).ConfigureAwait(true);
    }

    /// <summary>Shows the install plan without installing; the runtime workspace, when open, records that the plan was shown.</summary>
    private async Task ShowInstallPlanCoreAsync(CancellationToken cancellationToken = default)
    {
        if (connection is null || !CanManageRuntime)
        {
            return;
        }

        RuntimeOutcome outcome = await runtime.InstallPlanAsync(connection.Root, cancellationToken).ConfigureAwait(true);
        if (Documents.OfType<RuntimeDocument>().FirstOrDefault() is RuntimeDocument page)
        {
            page.Plan = outcome.Output;
            page.PlanShown = outcome.Ok;
            page.Output = outcome.Ok ? "The plan is shown; install and uninstall follow it." : outcome.Output;
            SelectedDocument = page;
        }
        else
        {
            Open(new TextDocument("Runtime install plan", outcome.Output, "plan"));
        }
    }

    /// <summary>Installs the per-user service, after the plan was shown in the runtime workspace.</summary>
    private async Task InstallRuntimeCoreAsync(CancellationToken cancellationToken = default)
    {
        RuntimeDocument page = (await OpenRuntimeCoreAsync(cancellationToken: cancellationToken).ConfigureAwait(true));
        if (connection is null || !CanManageRuntime)
        {
            return;
        }

        if (!page.PlanShown)
        {
            page.Output = "Show the install plan first; installing changes this machine's login items.";
            Status = page.Output;
            return;
        }

        RuntimeOutcome outcome = await runtime.InstallAsync(connection.Root, cancellationToken).ConfigureAwait(true);
        page.Output = outcome.Output;
        Log($"runtime install: {(outcome.Ok ? "done" : "failed")}: {outcome.Output}");
        await RefreshCoreAsync(cancellationToken: cancellationToken).ConfigureAwait(true);
    }

    /// <summary>Removes the per-user service, after the plan was shown in the runtime workspace.</summary>
    private async Task UninstallRuntimeCoreAsync(CancellationToken cancellationToken = default)
    {
        RuntimeDocument page = (await OpenRuntimeCoreAsync(cancellationToken: cancellationToken).ConfigureAwait(true));
        if (connection is null || !CanManageRuntime)
        {
            return;
        }

        if (!page.PlanShown)
        {
            page.Output = "Show the install plan first; it names the service that uninstall removes.";
            Status = page.Output;
            return;
        }

        RuntimeOutcome outcome = await runtime.UninstallAsync(connection.Root, cancellationToken).ConfigureAwait(true);
        page.Output = outcome.Output;
        Log($"runtime uninstall: {(outcome.Ok ? "done" : "failed")}: {outcome.Output}");
        await RefreshCoreAsync(cancellationToken: cancellationToken).ConfigureAwait(true);
    }

    /// <summary>Opens or refreshes the runtime workspace.</summary>
    private async Task<RuntimeDocument> OpenRuntimeCoreAsync(CancellationToken cancellationToken = default)
    {
        RuntimeDocument page = Documents.OfType<RuntimeDocument>().FirstOrDefault() ?? new RuntimeDocument();
        await FillRuntimeAsync(page, cancellationToken: cancellationToken).ConfigureAwait(true);
        Open(page);
        return page;
    }

    private async Task FillRuntimeAsync(RuntimeDocument page, CancellationToken cancellationToken = default)
    {
        page.Label = RuntimeLabel;
        page.CanManage = CanManageRuntime;
        page.Where = RuntimeWhere;
        page.Acting = ActingPrincipal;
        HealthResponse? health = connection?.Api is null ? null : (await TryAsync(async () => (await connection.Api.HealthAsync(cancellationToken: cancellationToken).ConfigureAwait(true))).ConfigureAwait(true));
        page.Health = health is null ? "No daemon answers." : $"API {health.Api}; Vericairn {health.Vericairn}; estate {health.Estate}; profile {health.Profile}; record format {health.RecordFormat}; started {health.StartedAt}; process {health.ProcessId}.";
    }

    /// <summary>Opens or refreshes the whole progress report as the runtime renders it (GET /v1/progress), each line naming the records it rests on.</summary>
    private async Task<ProgressDocument> OpenProgressCoreAsync(CancellationToken cancellationToken = default)
    {
        ProgressDocument page = Documents.OfType<ProgressDocument>().FirstOrDefault() ?? new ProgressDocument();
        Open(page);
        FillProgress(connection?.Api is IEstateApi api ? (await TryAsync(() => api.ProgressAsync(cancellationToken)).ConfigureAwait(true)) : null);
        Inspector = page.Text == ProgressDocument.Unavailable ? page.Text : "The estate's recorded progress and latest local agent claims, labelled separately from worker observations. F5 refreshes it.";
        return page;
    }

    /// <summary>Polls progress claims, worker observations and attention without replacing the user's open editing documents.</summary>
    private async Task RefreshProgressCoreAsync(CancellationToken cancellationToken = default)
    {
        string unread = string.Empty;
        if (connection?.Api is IEstateApi api)
        {
            ProgressResponse? progress = await TryAsync(() => api.ProgressAsync(cancellationToken),
                exception => unread = "Progress refresh stopped. The runtime's progress reply could not be read: " + exception.Message).ConfigureAwait(true);
            await RefreshCommunicationAsync(cancellationToken: cancellationToken).ConfigureAwait(true);
            FillProgress(progress, onDemand: false);
            await RefreshWorkObservationsAsync(api, cancellationToken).ConfigureAwait(true);
            Replace(Attention, estate.Attention);

            await AddCommunicationAttentionAsync((await CommunicationRecipientAsync(cancellationToken: cancellationToken).ConfigureAwait(true)), progress, cancellationToken: cancellationToken).ConfigureAwait(true);
            if (progress is null)
            {
                Attention.Add(new AttentionItem("unknown-check", "Progress unavailable", "The runtime did not answer the progress read.", "unknown",
                    Freshness, "Reconnect and refresh before relying on the cached view."));
            }
        }

        // The notice beside a kept refusal states this poll's own outcome, never an earlier poll's.
        ProgressPollFailure = StatusIsRefusal ? unread : string.Empty;
    }

    /// <summary>Open the hand-over and resume page, preparing its first package only; reopening never replaces its retained basis.</summary>
    private async Task<HandoffDocument> OpenHandoffCoreAsync(CancellationToken cancellationToken = default)
    {
        HandoffDocument? page = Documents.OfType<HandoffDocument>().FirstOrDefault();
        if (page is null)
        {
            page = new HandoffDocument(() => connection?.Api, () => communication, () => ActingPrincipalId, SignedDesktopClient);
            await page.PrepareAsync(cancellationToken).ConfigureAwait(true);
        }

        await page.ReadRemoteHandoffsAsync(cancellationToken).ConfigureAwait(true);

        // The work page uses the full document area; Home's summary remains available through navigation.
        if (HomeSelected)
        {
            SelectedRegion = Regions.First(r => r.Name == "Work");
        }

        Open(page);
        Inspector = "A hand-over keeps its exact originals. Save it for another surface, or open a saved package to see every change since it. Refresh compares with the retained basis. Open handoffs prepared on the phone in From Remote.";
        return page;
    }

    private VericairnClient? SignedDesktopClient(IEstateApi estate, string principal) =>
        ReferenceEquals(connection?.Api, estate) && estate is VericairnClient runtimeClient && SelectedActing is { } device && device.Principal == principal &&
        DeviceRequestSigner.Find(device.Id) is { } signer ? DaemonConnection.Signing(runtimeClient, signer) : null;

    private async Task RefreshWorkObservationsAsync(IEstateApi api, CancellationToken cancellationToken)
    {
        foreach (WorkOrderDocument page in Documents.OfType<WorkOrderDocument>().ToArray())
        {
            ObserveResponse? observed = await TryAsync(async () => (await api.ObserveAsync(page.Id, cancellationToken).ConfigureAwait(true))!).ConfigureAwait(true);
            page.Observation = observed is null ? "Work observation unavailable; refresh before relying on earlier claims."
                : CommunicationPresentation.Protected(communication, "result", page.Key, "Complete work and result observations.", observed.Text);
        }
    }

    /// <summary>Explicitly record an observation by the selected person, through the runtime; a refresh alone never does this.</summary>
    private async Task ObserveEstateCoreAsync(CancellationToken cancellationToken = default)
    {
        if (connection?.Api is not { } api || ActingPrincipalId is not { } by)
        {
            Status = "Connect to the estate and select the observing person's admitted device first.";
            return;
        }

        WriteOutcome? result = (await TryAsync(async () => (await api.ObserveEstateAsync(new EstateObserveRequest(by), cancellationToken: cancellationToken).ConfigureAwait(true))).ConfigureAwait(true));
        if (result?.Written is { } written)
        {
            Log("person observed estate: " + written.Id);
            await RefreshCoreAsync(cancellationToken: cancellationToken).ConfigureAwait(true);
            Status = "Observation recorded: " + written.Id
                + (result.Problem is { } problem ? "\n" + problem.Message : string.Empty);
        }
        else
        {
            Status = result?.Problem?.Message ?? "The runtime did not record the observation.";
        }
    }

    /// <summary>The summary rows of home and an open report from one response of the runtime; without one, both say it is unavailable.</summary>
    private void FillProgress(ProgressResponse? progress, bool onDemand = true)
    {
        Replace(Progress, ProgressView.Summary(progress?.Json ?? default, communication.Fields.TryGetValue("progress", out CommunicationValue? frequency) ? frequency.Value : null, onDemand));
        foreach (ProgressDocument page in Documents.OfType<ProgressDocument>())
        {
            page.Text = progress is null ? ProgressDocument.Unavailable : CommunicationPresentation.Protected(communication, "status", "estate progress", "Complete recorded progress, with claims distinguished from observations.", progress.Text);
        }
    }

    /// <summary>
    /// Opens or refreshes the Goals workspace, showing the goal named or the one shown before: its objective, its conditions with their
    /// verdicts, its plan and steps with the principal each reaches, spend against its budget, its asks and its evaluations. It shows;
    /// it activates, accepts, funds and answers nothing.
    /// </summary>
    private async Task<GoalsWorkspace> OpenGoalsCoreAsync(string? goal = null, CancellationToken cancellationToken = default)
    {
        GoalsWorkspace page = Documents.OfType<GoalsWorkspace>().FirstOrDefault() ?? new GoalsWorkspace(() => connection?.Api, action => RunCommandAsync("Read goal", action));
        await page.FillAsync(goal, cancellationToken).ConfigureAwait(true);
        Open(page);
        Inspector = "The Goals workspace: each goal's objective, conditions, steps and the principal each reaches from the runtime's machine, spend, asks and evaluations. Activation, acceptance, funding and answers are the sponsor's or an operator's, through the command line. F5 refreshes it.";
        return page;
    }

    /// <summary>Opens or refreshes the Documents page: the declared living documents with their state and a review of one.</summary>
    private async Task<LivingDocumentsWorkspace> OpenLivingDocumentsCoreAsync(CancellationToken cancellationToken = default)
    {
        LivingDocumentsWorkspace page = Documents.OfType<LivingDocumentsWorkspace>().FirstOrDefault() ?? new LivingDocumentsWorkspace();
        page.Fill((await TryAsync(async () => connection?.Api is IEstateApi current ? (await current.DocumentsAsync(cancellationToken).ConfigureAwait(true)) : []).ConfigureAwait(true)) ?? []);
        Open(page);
        return page;
    }

    /// <summary>Opens or refreshes the release workspace.</summary>
    private async Task<ReleaseWorkspace> OpenReleaseCoreAsync(CancellationToken cancellationToken = default)
    {
        ReleaseWorkspace page = Documents.OfType<ReleaseWorkspace>().FirstOrDefault() ?? new ReleaseWorkspace((await ProductRowsAsync(cancellationToken: cancellationToken).ConfigureAwait(true)), ((await TryAsync(async () => connection?.Api is IEstateApi current ? (await current.ProvidersAsync(cancellationToken).ConfigureAwait(true)) : []).ConfigureAwait(true)) ?? []).Where(p => p.Kind == "release").ToList());
        await FillReleaseAsync(page, cancellationToken: cancellationToken).ConfigureAwait(true);
        Open(page);
        return page;
    }

    private async Task FillReleaseAsync(ReleaseWorkspace page, CancellationToken cancellationToken = default)
    {
        page.CanDispatchHere = CanManageRuntime && actingRole == "operator";
        IEstateApi? api = connection?.Api;
        var rows = new List<DestinationRow>();
        IReadOnlyList<RecordResponse> operations = api is null ? []
            : (await TryAsync(() => api.RecordsAsync("operation", cancellationToken)).ConfigureAwait(true)) ?? [];
        var releaseOperations = operations
            .Select(record => (Record: record, Body: Property(record.Envelope, "body")))
            .Where(operation => Str(operation.Body, "action") == "dispatch-release-workflow")
            .Select(operation => (operation.Record, operation.Body, Target: Property(operation.Body, "target"))).ToList();
        long? recordFormat = api is not null && releaseOperations.Any(operation => operation.Record.ReleaseDestination is null)
            ? (await TryAsync(() => api.HealthAsync(cancellationToken)).ConfigureAwait(true))?.RecordFormat : null;
        bool legacy = recordFormat is < 3;
        IReadOnlyList<RecordResponse>? releaseRecords = api is not null && (legacy || recordFormat is 3)
            ? await TryAsync(() => api.RecordsAsync("release", cancellationToken)).ConfigureAwait(true) : null;
        IReadOnlyList<RecordResponse>? unprojectedReleases = recordFormat is 3 ? releaseRecords : null;
        EarlierRuntimeEditions? editions = api is not null && unprojectedReleases is not null
            ? await TryAsync(() => EarlierRuntimeEditions.ReadAsync(api, cancellationToken)).ConfigureAwait(true) : null;
        var products = page.Products.Select(product => product.Id).ToHashSet(StringComparer.Ordinal);
        foreach ((RecordResponse operation, JsonElement body, JsonElement target) in releaseOperations)
        {
            string status = Str(body, "status") ?? "?";
            string version = Str(target, "version") ?? "?";
            string? run = Str(target, "run");
            ReleaseDestinationStatus? evidence = operation.ReleaseDestination;
            string identity = Str(body, "identity") ?? operation.Id;
            string provider = Str(body, "provider") ?? "?";
            string? product = Str(target, "product");
            int first = identity.IndexOf(':', StringComparison.Ordinal);
            int last = identity.LastIndexOf(":v", StringComparison.Ordinal);
            string destination = evidence?.Destination
                ?? (first >= 0 && last > first ? identity[(first + 1)..last] : Str(target, "repository") ?? "?");
            (bool canObserve, RecordResponse? unprojectedRelease) = evidence is null
                ? UnprojectedReleaseFor(operation, target, product, version, provider, destination, identity) : default;
            string stopId = Str(target, "releaseStop") ?? operation.Id;
            ExposureStopView? exposureStop = estate.ExposureStops.FirstOrDefault(stop => stop.ReleaseOperation?.Id == stopId);
            bool evidenceUnavailable = evidence is null && !legacy && !canObserve;
            RecordResponse? legacyRelease = evidence is null && legacy && status == "observed-success"
                ? LegacyReleaseFor(product, version, Str(target, "releaseDestination") ?? destination, Str(target, "releaseCommit")) : null;
            string? releaseStatus = evidence?.ReleaseStatus
                ?? ((unprojectedRelease ?? legacyRelease) is { } recorded ? Str(Property(recorded.Envelope, "body"), "status") : null);
            string submission = exposureStop?.Recovery?.Evidence ?? (status switch
            {
                "not-started" => "not dispatched",
                "canceled" => "canceled",
                "uncertain" => "uncertain: no run identified",
                _ => run is null ? "dispatched" : $"run {run} dispatched",
            });
            string review = status switch
            {
                "observed-success" when evidence is { ReleaseId: null } => "run succeeded and the provider release was observed",
                "observed-success" => "run succeeded and the draft was observed",
                "known-failure" => "known failure",
                "dispatched" => "run outcome not yet observed",
                "uncertain" => "unknown until reconciled",
                _ => "none",
            };
            string availability = releaseStatus switch
            {
                null when evidenceUnavailable => "destination evidence unavailable",
                null => "no candidate recorded",
                "candidate" => "draft observed; candidate recorded, not published",
                "published" => "published, observed",
                _ => StateLanguage.Label("release", releaseStatus),
            };
            rows.Add(new DestinationRow(identity, version, destination, operation.Id, status, run, evidence?.ReleaseId ?? legacyRelease?.Id ?? unprojectedRelease?.Id,
                releaseStatus, "intent recorded", submission, review, availability, provider, product)
            {
                ExposureStop = exposureStop,
                Evidence = evidence,
                EvidenceUnavailable = evidenceUnavailable,
                EarlierRuntimeBinding = canObserve,
            });
        }

        DestinationRow? before = page.Selected;
        DestinationRow? selected = rows.FirstOrDefault(row => row.OperationId == before?.OperationId) ?? rows.FirstOrDefault(row => row.Identity == before?.Identity
            && (!row.UsesDestinationBinding || row.Product == before?.Product));
        if (selected is { IsHistorical: true } historical && before is { IsHistorical: false })
        {
            selected = rows.LastOrDefault(row => row.Product == historical.Product && row.Evidence?.EditionStatus == "active"
                && row.Provider == historical.Provider && row.Repository == historical.Repository);
        }

        Replace(page.Destinations, rows);
        Replace(page.Releases, Releases.ToList());
        page.Selected = selected ?? rows.LastOrDefault(row => row.Evidence?.EditionStatus == "active")
            ?? rows.LastOrDefault(row => !row.IsHistorical) ?? rows.LastOrDefault();

        (bool CanObserve, RecordResponse? Release) UnprojectedReleaseFor(RecordResponse operation, JsonElement target, string? product,
            string version, string provider, string destination, string identity)
        {
            // The earlier Runtime looks up an explicit operation identity and then the product/version release.
            // Verify both joins from its existing records before forwarding an observation. It judges no edition authority,
            // so an edition the records may retire is held, as every edition is when they cannot be read.
            if (unprojectedReleases is null || editions is null || string.IsNullOrWhiteSpace(product) || ProductSubject(operation) != product
                || string.IsNullOrWhiteSpace(destination) || provider == "?" || version == "?"
                || identity != $"{provider}:{destination}:v{version}" || Property(target, "priorReleaseIntent").ValueKind != JsonValueKind.Undefined)
                return default;

            if (editions.MayRetire(products, product, version)) return default;

            string? destinationSetting = page.Providers.FirstOrDefault(row => row.Provider == provider)?.Destination;
            if (destinationSetting is not null && Str(target, destinationSetting) != destination)
                return default;

            if (releaseOperations.Any(other => other.Record.Id != operation.Id && Str(other.Target, "version") == version
                && Property(other.Target, "priorReleaseIntent").ValueKind == JsonValueKind.Undefined
                && (Str(other.Body, "identity") == identity || CouldBeSameProduct(Str(other.Target, "product"), product))))
                return default;

            RecordResponse[] possible = unprojectedReleases.Where(release => Str(Property(release.Envelope, "body"), "version") == version
                && (CouldBeSameProduct(ProductSubject(release), product) || Str(Property(release.Envelope, "body"), "repository") == destination)).Take(2).ToArray();
            return possible switch
            {
                [] => (true, null),
                [var release] when ProductSubject(release) == product && Str(Property(release.Envelope, "body"), "repository") == destination
                    && ReleaseDestinationBinding.BuildEvidence(Property(release.Envelope, "body")).Length <= 1
                    => (true, release),
                _ => default,
            };
        }

        // Before record format 3 a row shows a release only of its own product, destination, version and prepared commit.
        RecordResponse? LegacyReleaseFor(string? product, string version, string destination, string? commit) =>
            product is not null && (releaseRecords ?? []).Where(release => ProductSubject(release) == product
                && Property(release.Envelope, "body") is var body && Str(body, "repository") == destination && Str(body, "version") == version
                && (commit is null || Str(body, "commit") == commit)).Take(2).ToArray() is [var match]
            && ReleaseDestinationBinding.BuildEvidence(Property(match.Envelope, "body")).Length <= 1 ? match : null;

        bool CouldBeSameProduct(string? other, string product) => EarlierRuntimeEditions.CouldBeSameProduct(products, other, product);

        static JsonElement Property(JsonElement parent, string name) =>
            parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement value) ? value : default;

        static string? ProductSubject(RecordResponse record)
        {
            JsonElement subject = Property(record.Envelope, "subject");
            return Str(subject, "type") == "product" ? Str(subject, "id") : null;
        }
    }

    private async Task<List<ProductRow>> ProductRowsAsync(CancellationToken cancellationToken = default)
    {
        var rows = new List<ProductRow>();
        foreach (RecordResponse product in (await TryAsync(async () => connection?.Api is IEstateApi current ? (await current.RecordsAsync("product", cancellationToken).ConfigureAwait(true)) : []).ConfigureAwait(true)) ?? [])
        {
            JsonElement body = product.Envelope.TryGetProperty("body", out JsonElement b) ? b : default;
            string? releaseProvider = null;
            Dictionary<string, string>? releaseSettings = null;
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("release", out JsonElement release) && release.ValueKind == JsonValueKind.Object
                && release.TryGetProperty("destination", out JsonElement destination) && destination.ValueKind == JsonValueKind.Object)
            {
                releaseProvider = Str(destination, "provider");
                releaseSettings = destination.TryGetProperty("settings", out JsonElement settings) && settings.ValueKind == JsonValueKind.Object
                    ? settings.EnumerateObject().Where(s => s.Value.ValueKind == JsonValueKind.String).ToDictionary(s => s.Name, s => s.Value.GetString()!, StringComparer.Ordinal)
                    : new Dictionary<string, string>(StringComparer.Ordinal);
            }

            rows.Add(new ProductRow(product.Id, Str(body, "name") ?? "?", Str(body, "slug") ?? string.Empty, Str(body, "summary") ?? string.Empty, Names(body, "editions"), Names(body, "surfaces"), releaseProvider, releaseSettings, product.Hash));
        }

        return rows;
    }

    /// <summary>Shows an attention item in the inspector without opening anything.</summary>
    public void Inspect(AttentionItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Inspector = $"{item.KindLabel}\n\n{item.Subject}\n\n{item.Why}\n\nState: {item.State}\nAs of: {item.AsOf}\nNext: {item.NextAction}"
            + string.Concat((item.Notice?.Ask?.SubjectEvidence ?? []).Select(finding => "\nPinned evidence: " + finding));
    }

    /// <summary>Opens the subject of an attention item as a document.</summary>
    private async Task OpenAttentionCoreAsync(AttentionItem item, CancellationToken cancellationToken = default)
    {
        Inspect(item);
        if (item.SubjectType == "work-order" && item.SubjectId is not null)
        {
            await OpenWorkOrderCoreAsync(item.SubjectId, cancellationToken: cancellationToken).ConfigureAwait(true);
        }
        else if (item.SubjectType == "ask" && item.SubjectId is not null)
        {
            // An ask opens in the Goals workspace of its goal, where its recommendation sits beside the steps it holds; one with no goal opens as its record.
            IReadOnlyList<RecordResponse> asks = (await TryAsync(async () => (connection?.Api is IEstateApi current ? (await current.RecordAsync(item.SubjectId, cancellationToken).ConfigureAwait(true)) : null) is RecordResponse record ? [record] : (IReadOnlyList<RecordResponse>)[]).ConfigureAwait(true)) ?? [];
            string? goal = asks.Count == 1 && asks[0].Envelope.TryGetProperty("body", out JsonElement body) ? Str(body, "goal") : null;
            if (goal is not null)
            {
                await OpenGoalsCoreAsync(goal, cancellationToken: cancellationToken).ConfigureAwait(true);
                Inspect(item);
            }
            else
            {
                await OpenRecordCoreAsync(item.SubjectId, cancellationToken: cancellationToken).ConfigureAwait(true);
            }
        }
        else if (item.SubjectType == "result" && item.SubjectId is not null)
        {
            await OpenReviewCoreAsync(item.SubjectId, cancellationToken: cancellationToken).ConfigureAwait(true);
        }
        else if (item.SubjectId is not null)
        {
            await OpenRecordCoreAsync(item.SubjectId, cancellationToken: cancellationToken).ConfigureAwait(true);
        }
    }

    /// <summary>Opens a work order's page: brief, assignments, attempts and results.</summary>
    private async Task OpenWorkOrderCoreAsync(string keyOrId, CancellationToken cancellationToken = default)
    {
        Log($"open work order {keyOrId}");
        if (connection?.Api is null)
        {
            return;
        }

        try
        {
            ObserveResponse? observed = (await connection.Api.ObserveAsync(keyOrId, cancellationToken: cancellationToken).ConfigureAwait(true));
            BriefResponse? brief = (await connection.Api.BriefForAsync(keyOrId, (await CommunicationRecipientAsync(cancellationToken: cancellationToken).ConfigureAwait(true)), cancellationToken: cancellationToken).ConfigureAwait(true));
            if (brief?.Problem is not null)
            {
                Open(new TextDocument(keyOrId, brief.Markdown + "\n" + AssignmentComposer.Refusal(brief.Problem), "refused"));
                return;
            }

            if (observed is null || brief is null)
            {
                Open(new TextDocument(keyOrId, $"No work order '{keyOrId}'.", "missing"));
                return;
            }

            string key = brief.Json.TryGetProperty("workOrder", out JsonElement o) && o.TryGetProperty("body", out JsonElement b) && b.TryGetProperty("key", out JsonElement k) ? k.GetString() ?? keyOrId : keyOrId;
            Open(new WorkOrderDocument(key, brief.Json, CommunicationPresentation.Protected(communication, "result", key, "Complete work and result observations.", observed.Text), CommunicationPresentation.Describe(communication)));
        }
        catch (Exception exception) when ((exception is IOException or InvalidOperationException or HttpRequestException or JsonException) && ClientFailure.FromException(exception) is null)
        {
            Log("observe failed: " + exception.Message);
        }
    }

    /// <summary>Opens an assignment's page: the brief as delegated, the attempts and their results.</summary>
    private async Task<AssignmentDocument?> OpenAssignmentCoreAsync(string assignmentId, CancellationToken cancellationToken = default)
    {
        if (connection?.Api is null)
        {
            return null;
        }

        AssignmentRow? row = Assignments.FirstOrDefault(a => a.Id == assignmentId);
        BriefResponse? brief = row is null ? null : (await TryAsync(async () => (await connection.Api.BriefAsync(row.Key, cancellationToken: cancellationToken).ConfigureAwait(true)) ?? new BriefResponse(string.Empty, default)).ConfigureAwait(true));
        if (brief?.Problem is not null)
        {
            Open(new TextDocument(assignmentId, brief.Markdown + "\n" + AssignmentComposer.Refusal(brief.Problem), "refused"));
            return null;
        }

        JsonElement node = default;
        if (brief is not null && brief.Json.TryGetProperty("assignments", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            node = list.EnumerateArray().FirstOrDefault(a => Str(a, "id") == assignmentId);
        }

        if (row is null || node.ValueKind != JsonValueKind.Object)
        {
            Open(new TextDocument(assignmentId, $"No current assignment '{assignmentId}'.", "missing"));
            return null;
        }

        RecordResponse? original = (await TryAsync(async () => (await connection.Api.RecordAsync(assignmentId, cancellationToken: cancellationToken).ConfigureAwait(true))!).ConfigureAwait(true));
        CommunicationProfile profile = (await AssignmentCommunicationAsync(assignmentId, cancellationToken: cancellationToken).ConfigureAwait(true));
        if (original is null) { profile = profile with { Unavailable = "The exact assignment source is unavailable; the view cannot confirm completeness." }; }
        var page = new AssignmentDocument(row.Key, node, row.ContributorName ?? row.Contributor, profile, original);
        Open(page);
        return page;
    }

    /// <summary>Opens the assignment composer for a work order.</summary>
    private async Task<AssignmentComposer?> OpenComposerCoreAsync(string workOrderKey, CancellationToken cancellationToken = default)
    {
        if (connection is not { Api: { } api } target) return null;
        string? actor = ActingPrincipalId;
        string actorName = ActingName(actor);

        var contributors = new List<ContributorRow>();
        foreach (RecordResponse principal in (await TryAsync(async () => (await api.RecordsAsync("principal", cancellationToken: cancellationToken).ConfigureAwait(true))).ConfigureAwait(true)) ?? [])
        {
            JsonElement body = principal.Envelope.TryGetProperty("body", out JsonElement b) ? b : default;
            contributors.Add(new ContributorRow(principal.Id, Str(body, "name") ?? principal.Id, Str(body, "kind") ?? "?"));
        }

        var composer = new AssignmentComposer(workOrderKey, contributors);
        BindDraft(composer, target, api, actor, actorName);
        Open(composer);
        return composer;
    }

    /// <summary>Opens the result inbox: results awaiting review across the estate.</summary>
    public ResultInboxDocument OpenInbox()
    {
        var inbox = new ResultInboxDocument(Assignments.Where(a => a.State == "awaiting review" && a.LatestResult is not null).Select(a => new InboxRow(a.Key, a.Id, a.LatestResult!, a.ContributorName ?? a.Contributor, a.Outcome, a.StateLabel)).ToList());
        Open(inbox);
        return inbox;
    }

    /// <summary>Opens the review and decision workspace for a result or a work order revision.</summary>
    private async Task<ReviewWorkspace?> OpenReviewCoreAsync(string recordId, CancellationToken cancellationToken = default)
    {
        if (connection is not { Api: { } api } target) return null;
        string? actor = ActingPrincipalId;
        string actorName = ActingName(actor);
        string? role = actingRole;

        try
        {
            RecordResponse? record = await api.RecordAsync(recordId, cancellationToken: cancellationToken).ConfigureAwait(true);
            if (record is null)
            {
                Open(new TextDocument(recordId, $"No record '{recordId}'.", "missing"));
                return null;
            }

            JsonElement body = record.Envelope.TryGetProperty("body", out JsonElement b) ? b : default;
            string heading = record.Type == "result" ? $"Review result {record.Id[..12]}" : $"Review {record.Type} {record.Id[..12]}";
            string original = record.Type == "result" ? RenderResult(record, body) + "\n\nComplete original record:\n" + JsonSerializer.Serialize(record.Envelope, Pretty) : JsonSerializer.Serialize(record.Envelope, Pretty);
            string summary = CommunicationPresentation.Protected((await ResultCommunicationAsync(record, cancellationToken: cancellationToken).ConfigureAwait(true)), record.Type == "result" ? "result" : "decision", record.Id + " at " + record.Hash, Str(body, "summary") ?? heading, original);
            string facts = await ReviewWorkspace.ReadFactsAsync(api, record.Id, cancellationToken).ConfigureAwait(true);
            IReadOnlyList<ReviewRow> reviews;
            try
            {
                reviews = await ReviewWorkspace.ReadReviewsAsync(api, record.Id, cancellationToken).ConfigureAwait(true);
            }
            catch (Exception exception) when (ReviewWorkspace.IsReadFailure(exception))
            {
                ShowShellRefusal("The reviews could not be read. Open the subject again to read its reviews. Any open draft is kept.");
                Log(Status);
                return null;
            }

            var workspace = new ReviewWorkspace(record, ReviewWorkspace.IncludeFacts(facts, reviews.Select(review => review.Id)),
                heading, summary, reviews, actor ?? string.Empty, role);
            BindDraft(workspace, target, api, actor, actorName);
            Open(workspace);
            return workspace;
        }
        catch (Exception exception) when ((exception is IOException or InvalidOperationException or HttpRequestException or JsonException) && ClientFailure.FromException(exception) is null)
        {
            Log("review failed: " + exception.Message);
            return null;
        }
    }

    /// <summary>Opens the products page from the product records.</summary>
    private async Task OpenProductsCoreAsync(CancellationToken cancellationToken = default)
    {
        if (connection?.Api is null)
        {
            return;
        }

        Open(new ProductsDocument((await ProductRowsAsync(cancellationToken: cancellationToken).ConfigureAwait(true))));
    }

    /// <summary>Opens a comparison of a record with the record it supersedes, or of two records.</summary>
    private async Task OpenComparisonCoreAsync(string rightId, string? leftId = null, CancellationToken cancellationToken = default)
    {
        if (connection?.Api is null)
        {
            return;
        }

        try
        {
            RecordResponse? right = (await connection.Api.RecordAsync(rightId, cancellationToken: cancellationToken).ConfigureAwait(true));
            if (right is null)
            {
                Open(new TextDocument(rightId, $"No record '{rightId}'.", "missing"));
                return;
            }

            leftId ??= right.Envelope.TryGetProperty("supersedes", out JsonElement s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            RecordResponse? left = leftId is null ? null : (await connection.Api.RecordAsync(leftId, cancellationToken: cancellationToken).ConfigureAwait(true));
            string leftText = left is null ? "(no earlier revision)" : JsonSerializer.Serialize(left.Envelope, Pretty);
            Open(new ComparisonDocument($"Compare {right.Type} {right.Id[..12]}", left?.Id ?? "none", leftText, right.Id, JsonSerializer.Serialize(right.Envelope, Pretty))
            {
                ComparedRecords = (leftId, right.Id),
            });
        }
        catch (Exception exception) when ((exception is IOException or InvalidOperationException or HttpRequestException or JsonException) && ClientFailure.FromException(exception) is null)
        {
            Log("comparison failed: " + exception.Message);
        }
    }

    /// <summary>The API for documents that send requests, or null while unavailable.</summary>
    public IEstateApi? Api => connection?.Api;

    private static string RenderResult(RecordResponse record, JsonElement body)
    {
        var lines = new List<string>
        {
            $"Result {record.Id} ({record.Hash})",
            $"By {Str(record.Envelope, "by")} at {Str(record.Envelope, "at")}",
            $"Outcome: {StateLanguage.Label("result-outcome", Str(body, "outcome"))}",
            string.Empty,
            Str(body, "summary") ?? string.Empty,
            string.Empty,
        };
        if (body.TryGetProperty("progressClaim", out JsonElement claim))
        {
            lines.Add("Agent's last progress claim (context only; never evidence of completion):");
            lines.Add(JsonSerializer.Serialize(claim, Pretty));
            lines.Add(string.Empty);
        }
        foreach ((string name, string title) in new[] { ("outputs", "Outputs"), ("evidence", "Evidence"), ("checks", "Checks"), ("limitations", "Limitations"), ("unresolvedEffects", "Unresolved effects") })
        {
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out JsonElement list) && list.ValueKind == JsonValueKind.Array)
            {
                lines.Add(title + ":");
                foreach (JsonElement item in list.EnumerateArray())
                {
                    lines.Add("- " + (item.ValueKind == JsonValueKind.String ? item.GetString() : Str(item, "name") is string n ? $"{n}: {Str(item, "outcome") ?? Str(item, "hash") ?? string.Empty} {Str(item, "summary") ?? string.Empty}".Trim() : Str(item, "summary") ?? item.GetRawText()));
                }

                lines.Add(string.Empty);
            }
        }

        lines.Add("Next step: " + (Str(body, "nextStep") ?? string.Empty));
        return string.Join("\n", lines);
    }

    private async Task<T?> TryAsync<T>(Func<Task<T>> read, Action<Exception>? failed = null) where T : class
    {
        try
        {
            return await read().ConfigureAwait(true);
        }
        catch (Exception exception) when ((exception is IOException or InvalidOperationException or HttpRequestException or JsonException) && ClientFailure.FromException(exception) is null)
        {
            Log("read failed: " + exception.Message);
            failed?.Invoke(exception);
            return null;
        }
    }

    private static string Names(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out JsonElement list) && list.ValueKind == JsonValueKind.Array
            ? string.Join(", ", list.EnumerateArray().Select(e => Str(e, "name") ?? string.Empty).Where(s => s.Length > 0)) : string.Empty;

    private static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Opens an exact record beside its readable view; a work order (by key or id) opens as its page.</summary>
    private async Task OpenRecordCoreAsync(string id, CancellationToken cancellationToken = default)
    {
        if (connection?.Api is null)
        {
            return;
        }

        try
        {
            if (WorkOrders.Any(w => w.Key == id || w.Id == id))
            {
                await OpenWorkOrderCoreAsync(id, cancellationToken: cancellationToken).ConfigureAwait(true);
                return;
            }

            await OpenCompanionCoreAsync(new("vericairn.records/items", "item", id), cancellationToken).ConfigureAwait(true);
        }
        catch (Exception exception) when ((exception is IOException or InvalidOperationException or HttpRequestException or JsonException) && ClientFailure.FromException(exception) is null)
        {
            Log("record failed: " + exception.Message);
        }
    }

    /// <summary>Toggles the left panel.</summary>
    public void ToggleLeft() => Layout = Layout with { LeftVisible = !Layout.LeftVisible };

    /// <summary>Toggles the right panel.</summary>
    public void ToggleRight() => Layout = Layout with { RightVisible = !Layout.RightVisible };

    /// <summary>Toggles the bottom panel.</summary>
    public void ToggleBottom() => Layout = Layout with { BottomVisible = !Layout.BottomVisible };

    /// <summary>Recovers the default layout.</summary>
    public void ResetLayout() => Layout = ShellLayout.Default;

    /// <summary>Records resized panel sizes.</summary>
    public void RememberSizes(double left, double right, double bottom) => Layout = Layout with { LeftWidth = left, RightWidth = right, BottomHeight = bottom };

    /// <summary>
    /// Closes a document's tab (from 0.9.7, FIX-205, by its own control or Cmd+W, Ctrl+W elsewhere). The tab beside it opens when it was
    /// the open one. Closing sends, records and cancels nothing: an unsent draft goes with its tab, and an effect the session could not
    /// confirm stays in the reconciliation notice until its original operation is reconciled.
    /// </summary>
    public void Close(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        int index = Documents.IndexOf(document);
        if (index < 0)
        {
            return;
        }

        bool wasOpen = SelectedDocument == document;
        Documents.RemoveAt(index);
        if (wasOpen)
        {
            SelectedDocument = Documents.Count == 0 ? null : Documents[Math.Min(index, Documents.Count - 1)];
        }

        Log(document.UncertainEffect is ClientFailure unresolved
            ? $"closed {document.Title}; its unconfirmed effect still needs reconciliation: {unresolved.Message}"
            : $"closed {document.Title}");

        // Once no tab is left the center would be empty: Home's summary returns to it.
        if (Documents.Count == 0 && !HomeSelected)
        {
            SelectedRegion = Regions.First(r => r.Name == "Home");
        }
    }

    private async Task ShowRegionAsync(Region region, CancellationToken cancellationToken = default)
    {
        switch (region.Name)
        {
            case "Home":
                Inspector = Attention.Count == 0 ? "Nothing needs a person right now." : $"{Attention.Count} items need attention. Select one to see why and what to do next.";
                break;
            case "Work":
                Open(new TextDocument("Work", WorkOrders.Count == 0 ? "No work orders." : string.Join("\n", WorkOrders.Select(w => $"{w.Key,-14} {w.StatusLabel,-48} {w.Kind,-10} {w.Title}")) + "\n\nAssignments:\n" + string.Join("\n", Assignments.Select(a => $"{a.Key,-14} {a.ContributorName ?? a.Contributor,-20} attempts {a.Attempts}  {a.Outcome}, {a.StateLabel}")) + "\n\nOpen a work order by its key with Ctrl+G (Cmd+G on macOS); the result inbox is Ctrl+I (Cmd+I on macOS).", "work"));
                break;
            case "Goals":
                await OpenGoalsCoreAsync(cancellationToken: cancellationToken).ConfigureAwait(true);
                break;
            case "Products":
                await OpenProductsCoreAsync(cancellationToken: cancellationToken).ConfigureAwait(true);
                break;
            case "Releases":
                await OpenReleaseCoreAsync(cancellationToken: cancellationToken).ConfigureAwait(true);
                break;
            case "Runtime":
                await OpenRuntimeCoreAsync(cancellationToken: cancellationToken).ConfigureAwait(true);
                break;
            case "Records":
                Open(new TextDocument("Records", "Open a record or a work order by id or key with Ctrl+G (Cmd+G on macOS), or select an attention item.", "records"));
                break;
            default:
                break;
        }
    }

    /// <summary>Opens a document of this kind and identity, keeping any draft for the same estate target.</summary>
    public void Open(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.IsBoundDraft && document.OpenedConnection is null)
        {
            BindDraft(document, connection, Api, ActingPrincipalId, ActingName(ActingPrincipalId));
        }

        Document? existing = Documents.FirstOrDefault(page => DraftIdentity(page).Equals(DraftIdentity(document)));
        if (existing is not null && !ReferenceEquals(document, existing)) document.TakeDraft(existing);
        if (document.IsBoundDraft && UncertainDraft(DraftIdentity(document)) is { } unresolved)
        {
            document.UncertainEffect = unresolved;
            if (document is ReviewWorkspace review) review.ShowNotice(review.UncertainNotice);
            if (document is AssignmentComposer composer) composer.ShowNotice(composer.UncertainNotice);
        }

        if (existing is null) Documents.Add(document);
        else if (!ReferenceEquals(document, existing)) Documents[Documents.IndexOf(existing)] = document;

        SelectedDocument = document;
    }

    private void BindDraft(Document document, IEstateConnection? target, IEstateApi? api, string? actor, string actorName)
    {
        document.OpenedConnection = target;
        document.OpenedRuntime = RuntimeIdentity(target, api);
        document.OpenedDraftTarget = target switch
        {
            PairedEstateConnection paired => paired.Connection.Id,
            DaemonConnection local => local.DraftTarget,
            null => null,
            _ => localDraftTarget,
        };
        document.OpenedPrincipal = actor;
        document.OpenedPrincipalName = actorName;
    }

    // Refresh can replace a client without changing which runtime serves the open target.
    private static object? RuntimeIdentity(IEstateConnection? target, IEstateApi? api) => target switch
    {
        DaemonConnection local => local.Where,
        PairedEstateConnection paired => PairedRuntimeIdentity(paired.Connection),
        _ => api,
    };

    private static (string Id, string Estate, string Identity) PairedRuntimeIdentity(RuntimeConnection target) =>
        (target.Id, target.Estate, target.Identity);

    private static (object? Target, string Kind, string Identity) DraftIdentity(Document page) =>
        (page.OpenedDraftTarget, page.Kind, page.PageIdentity);

    private ClientFailure? UncertainDraft((object? Target, string Kind, string Identity) key)
    {
        if (uncertainDrafts.TryGetValue(key, out ClientFailure? unresolved)) return unresolved;
        if (key.Target is not LocalDraftTarget local) return null;

        // Until checkout and store are confirmed, show a hold that could belong to this page.
        // Keep the original hold under its own key so a later confirmed opening still finds it.
        foreach (var (previous, failure) in uncertainDrafts)
        {
            if (previous.Kind == key.Kind && previous.Identity == key.Identity
                && previous.Target is LocalDraftTarget prior && local.MayBeSame(prior))
                return failure;
        }

        return null;
    }

    private static LocalDraftTarget CaptureLocalDraftTarget(string root)
    {
        string? publication;
        try { publication = DaemonConnection.PublicationPath(root); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { publication = null; }
        return LocalDraftTarget.Capture(root, publication);
    }

    private string ActingName(string? principal) => principal is null ? "no acting principal"
        : ActingCandidates.FirstOrDefault(device => device.Principal == principal)?.PrincipalName
            ?? (describedPrincipal == principal ? describedPrincipalName : null) ?? principal;

    private void Log(string line) => Activity.Insert(0, $"{DateTime.UtcNow:HH:mm:ss}  {line}");

    private static void Replace<T>(ObservableCollection<T> target, IReadOnlyList<T> items)
    {
        target.Clear();
        foreach (T item in items)
        {
            target.Add(item);
        }
    }
}
