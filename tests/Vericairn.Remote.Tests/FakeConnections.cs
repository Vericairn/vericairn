// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Vericairn.Records.Identity;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Remote;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

/// <summary>
/// Stands in for the phone's connections: pairing either keeps a connection or fails as told, each check reports the next state
/// queued (current by default), and the client is the estate's in-process service. The real path is covered by the Daemon tests.
/// </summary>
internal sealed partial class FakeConnections(string root) : IRemoteConnections, IDisposable
{
    private readonly EstateService service = EstateService.Open(root);
    private readonly DirectoryInfo phoneHome = Directory.CreateTempSubdirectory("vericairn-test-phone-");
    private TimeProvider? signingClock;

    /// <summary>Exercise the runtime's real preparation and submission paths under a controlled clock.</summary>
    public TimeProvider? SigningClock
    {
        get => signingClock;
        init
        {
            signingClock = value;
            if (value is null) return;
            service.PreparedClock = value;
            service.WorkerOptions = service.WorkerOptions with { Clock = value };
            service.Providers = new ProviderRegistry();
            service.Providers.Register(new SigningSource());
            Basis = null;
        }
    }

    /// <summary>The estate basis the runtime supplies to the phone; null leaves the in-process service to answer.</summary>
    public DecisionBasisResponse? Basis { get; set; } = new(true, new string('c', 40), new string('c', 40), []);

    public int BasisReads { get; private set; }

    public List<RuntimeConnection> Kept { get; } = [];

    public Func<OperatorActListResponse, OperatorActListResponse>? RewriteActListing { get; set; }

    public Exception? PairFailure { get; set; }

    public Func<RuntimeConnection, string?, IReadOnlyList<string>, CancellationToken, IAsyncEnumerable<EventStreamItem>>? NotificationStream { get; set; }
    public VericairnClient? NotificationSdk { get; set; }
    public Func<RuntimeConnection, string, string, bool>? CurrentPhoneNotification { get; set; }

    public Task<bool> PhoneNotificationIsCurrentAsync(IEstateApi client, RuntimeConnection connection, string key, string occurrence, CancellationToken cancellationToken)
    {
        if (client is CountingApi counting) ObjectDisposedException.ThrowIf(counting.Disposals != 0, counting);
        return Task.FromResult(CurrentPhoneNotification?.Invoke(connection, key, occurrence) ?? true);
    }

    public IEstateApi? NotificationClient { get; private set; }
    public Dictionary<string, RemoteNotificationPreferences> NotificationPreferences { get; } = [];
    public LocalNetworkConnections? PhoneNotifications { get; set; }
    public EventEnvelope? EventToRetrieve { get; set; }
    public AttentionResponse? NotificationAttention { get; set; }
    public List<string> NotificationReads { get; } = [];
    private readonly HashSet<(string Account, string Key)> rememberedReminders = [];

    public IRemoteConnections? ReminderStorage { get; set; }

    public bool RememberReminder(RuntimeConnection connection, string key) =>
        ReminderStorage?.RememberReminder(connection, key) ?? rememberedReminders.Add((connection.Id, key));

    public bool RememberReminder(RuntimeConnection connection, WindowReminder reminder) =>
        ReminderStorage?.RememberReminder(connection, reminder) ?? RememberReminder(connection, reminder.EventKey);

    public void PruneReminderClaims(RuntimeConnection connection, IReadOnlyList<WindowReminder> reminders, DateTimeOffset now,
        IReadOnlyList<string>? retainedMissedKeys = null) =>
        ReminderStorage?.PruneReminderClaims(connection, reminders, now, retainedMissedKeys);

    public IAsyncEnumerable<EventStreamItem> WatchNotificationsAsync(IEstateApi client, RuntimeConnection connection, string? after, IReadOnlyList<string> categories,
        CancellationToken cancellationToken)
    {
        if (client is CountingApi counting) ObjectDisposedException.ThrowIf(counting.Disposals != 0, counting);
        NotificationClient = client;
        return (NotificationStream ?? throw new NotSupportedException())(connection, after, categories, cancellationToken);
    }

    public IAsyncEnumerable<EventStreamItem> WatchNotificationsAsync(IEstateApi client, RuntimeConnection connection, string? after, IReadOnlyList<string> categories,
        Action<RemoteNotificationStreamState, int, string>? observe, CancellationToken cancellationToken)
    {
        if (NotificationSdk is { } sdk)
            return new LocalNetworkConnections(phoneHome.FullName, RequestKeys)
                .WatchNotificationsAsync(sdk, connection, after, categories, observe, cancellationToken);

        observe?.Invoke(RemoteNotificationStreamState.Connecting, 1, "initial");
        IAsyncEnumerable<EventStreamItem> stream = WatchNotificationsAsync(client, connection, after, categories, cancellationToken);
        observe?.Invoke(RemoteNotificationStreamState.Connected, 1, "initial");
        return stream;
    }

    public RemoteNotificationPreferences LoadNotificationPreferences(RuntimeConnection connection) =>
        NotificationPreferences.GetValueOrDefault(connection.Id, RemoteNotificationPreferences.Default);

    public void SaveNotificationPreferences(RuntimeConnection connection, RemoteNotificationPreferences preferences) =>
        NotificationPreferences[connection.Id] = preferences;

    private readonly Dictionary<string, string> notificationCheckpoints = [];
    private (string Connection, RemoteNotificationTap Tap)? postedNotification;
    private readonly Dictionary<string, IReadOnlyList<RemoteNotificationReceipt>> recentNotifications = [];

    public bool UnreadableNotificationCheckpoint { get; set; }

    public string? LoadNotificationCheckpoint(RuntimeConnection connection) =>
        UnreadableNotificationCheckpoint ? throw new IOException("Checkpoint is unreadable.")
            : PhoneNotifications?.LoadNotificationCheckpoint(connection) ?? notificationCheckpoints.GetValueOrDefault(connection.Id);

    public void SaveNotificationCheckpoint(RuntimeConnection connection, string cursor)
    {
        PhoneNotifications?.SaveNotificationCheckpoint(connection, cursor);
        notificationCheckpoints[connection.Id] = cursor;
    }

    public IReadOnlyList<RemotePendingPhoneAlert> LoadPendingPhoneAlerts(RuntimeConnection connection) =>
        PhoneNotifications?.LoadPendingPhoneAlerts(connection) ?? [];

    public void SavePendingPhoneAlerts(RuntimeConnection connection, IReadOnlyList<RemotePendingPhoneAlert> alerts) =>
        PhoneNotifications?.SavePendingPhoneAlerts(connection, alerts);

    public IReadOnlyList<RemoteNotificationReceipt> LoadRecentPhoneNotifications(RuntimeConnection connection) =>
        PhoneNotifications?.LoadRecentPhoneNotifications(connection) ?? recentNotifications.GetValueOrDefault(connection.Id, []);

    public IReadOnlyList<RemoteNotificationReceipt> LoadRecentPhoneNotifications(RuntimeConnection connection, out bool reset)
    {
        reset = false;
        return PhoneNotifications?.LoadRecentPhoneNotifications(connection, out reset) ?? recentNotifications.GetValueOrDefault(connection.Id, []);
    }

    public void RememberPhoneNotification(RuntimeConnection connection, RemoteNotificationTap tap, IReadOnlyList<RemoteNotificationReceipt> recent)
    {
        PhoneNotifications?.RememberPhoneNotification(connection, tap, recent);
        postedNotification = (connection.Id, tap);
        recentNotifications[connection.Id] = recent.ToArray();
    }

    public IReadOnlyList<RemoteNotificationReceipt> LoadPhoneNotificationReplay(RuntimeConnection connection, string checkpoint, out bool reset)
    {
        reset = false;
        return PhoneNotifications?.LoadPhoneNotificationReplay(connection, checkpoint, out reset) ?? [];
    }

    public void RememberPhoneNotificationReplay(RuntimeConnection connection, string checkpoint, RemoteNotificationReceipt receipt, bool first) =>
        PhoneNotifications?.RememberPhoneNotificationReplay(connection, checkpoint, receipt, first);

    public bool ReceivedPhoneNotification(RuntimeConnection connection, RemoteNotificationTap tap) =>
        postedNotification == (connection.Id, tap);

    private readonly Dictionary<(string Estate, string Principal, bool Breakthrough), DateTimeOffset[]> phoneAlertTimes = [];

    public IReadOnlyList<DateTimeOffset> LoadPhoneAlertTimes(RuntimeConnection connection, bool breakthrough = false) =>
        phoneAlertTimes.GetValueOrDefault((connection.Estate, connection.Principal, breakthrough), []);

    public void SavePhoneAlertTimes(RuntimeConnection connection, IReadOnlyList<DateTimeOffset> times, bool breakthrough = false) =>
        phoneAlertTimes[(connection.Estate, connection.Principal, breakthrough)] = times.ToArray();

    public bool CannotSignOut { get; set; }

    public void SignOut()
    {
        if (CannotSignOut) throw new IOException("Test sign-out storage is unavailable.");
        Kept.Clear();
        observations.Clear();
        decisions.Clear();
        NotificationPreferences.Clear();
        rememberedReminders.Clear();
        notificationCheckpoints.Clear();
        recentNotifications.Clear();
        phoneAlertTimes.Clear();
        postedNotification = null;
    }

    public Queue<(string State, string Message)> Checks { get; } = new();
    public string? ConnectionPath { get; set; }
    public CountingApi? ActiveClient { get; private set; }

    public IReadOnlyList<RuntimeConnection> List() => Kept;

    /// <summary>File-backed stand-in for an admitted presence key. Real phone attestation is tested by the daemon.</summary>
    public PresenceKeyStandIn PresenceKeys => presenceKeys ??= new(phoneHome.FullName, SecureEnclaveCustody.Kind);
    private PresenceKeyStandIn? presenceKeys;

    /// <summary>A store that signs in place of <see cref="PresenceKeys"/>, such as a stand-in for a platform's native prompt.</summary>
    public IDeviceKeyStore? PresenceSigner { get; set; }
    public FileKeyStore RequestKeys => new(phoneHome.FullName);

    /// <summary>Pairs like a phone whose custody cannot require presence: only the request key is registered.</summary>
    public bool WithoutPresenceKey { get; set; }

    public IRecordSigner? PairAdmissionSigner { get; set; }

    public int PresenceKeysAdded { get; private set; }

    public Task<RuntimeConnection> PairAsync(string address, string code, string deviceName, CancellationToken cancellationToken)
    {
        if (PairFailure is not null) throw PairFailure;
        DateTimeOffset at = service.WorkerOptions.Clock.GetUtcNow();
        var connection = new RuntimeConnection(Ulid.NewUlid().Value, address, Ulid.NewUlid().Value, "Test Estate", "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE", Ulid.NewUlid(at).Value,
            "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE", service.Session.Load().CurrentEstate!.Body.GetProperty("operator").GetString()!, "Test Operator", ["local-network"], "2026-11-01T12:00:00Z");
        if (EnableSignedWrites)
        {
            var keys = new FileKeyStore(phoneHome.FullName);
            string publicKey = RecordSigning.EncodePublicKey(keys.Create(connection.Device));
            connection = connection with { DevicePublicKey = publicKey };
            var body = DeviceRecords.Body(connection.Principal, "Test phone", "other", "file-owner-only", publicKey, ["local-network"], 3);
            var signer = new StoreSigner(keys, connection.Device);
            AuthoredRecord device = RecordAuthor.Create(new("device", connection.Principal, JsonSerializer.SerializeToElement(body), At: at, Id: connection.Device, Format: 3), signer);
            RecordAuthor.Write(root, device);
            RecordAuthor.Write(root, RecordAuthor.Create(new("admission", connection.Principal,
                JsonSerializer.SerializeToElement(new { principal = connection.Principal, status = "admitted", note = "Admit the test phone." }), device.Envelope.Reference, At: at, Format: 3), PairAdmissionSigner ?? signer));
            if (!WithoutPresenceKey) connection = WithPresenceDevice(connection);
        }
        Kept.Add(connection);
        return Task.FromResult(connection);
    }

    // Use the runtime's trusted desktop-presence admission to exercise signing without a real phone or attestation.
    // The second key is still held by the test client and admitted for the same person.
    private RuntimeConnection WithPresenceDevice(RuntimeConnection connection)
    {
        DateTimeOffset at = service.WorkerOptions.Clock.GetUtcNow();
        string id = Ulid.NewUlid(at).Value;
        string publicKey = RecordSigning.EncodePublicKey(PresenceKeys.Create(id));
        var body = DeviceRecords.Body(connection.Principal, "Test presence key", "macos", PresenceKeys.Kind, publicKey, ["local-network"], 3, "required");
        AuthoredRecord device = RecordAuthor.Create(new("device", connection.Principal, JsonSerializer.SerializeToElement(body), At: at, Id: id, Format: 3), new StoreSigner(PresenceKeys, id));
        RecordAuthor.Write(root, device);
        RecordAuthor.Write(root, RecordAuthor.Create(new("admission", connection.Principal,
            JsonSerializer.SerializeToElement(new { principal = connection.Principal, status = "admitted", note = "Test phone's presence key, admitted with it." }), device.Envelope.Reference, At: at, Format: 3),
            new StoreSigner(new FileKeyStore(phoneHome.FullName), connection.Device)));
        return connection with { PresenceDevice = id, PresenceDevicePublicKey = publicKey };
    }

    public bool HasPresenceKey(RuntimeConnection connection) => connection.PresenceDevice is string device && PresenceKeys.Has(device);

    public async Task<WriteOutcome> WriteAccessAskAsync(RuntimeConnection connection, NewRecordRequest ask, Func<RecordPrepared, bool> review)
    {
        using EstateService.RequestDeviceScope device = service.ForDeviceRequest(connection.Device, connection.DevicePublicKey, "local-network");
        return await DeviceSignedRecords.WriteAsync(service, ask, RequestKeys, connection.Device, review).ConfigureAwait(false);
    }

    public Task<RuntimeConnection> AddPresenceKeyAsync(RuntimeConnection connection, string code, string deviceName, CancellationToken cancellationToken)
    {
        if (PairFailure is not null) throw PairFailure;
        RuntimeConnection updated = WithPresenceDevice(Kept.Single(c => c.Id == connection.Id));
        Kept[Kept.FindIndex(c => c.Id == connection.Id)] = updated;
        PresenceKeysAdded++;
        return Task.FromResult(updated);
    }

    public Task<ConnectionStatus> ProbeAsync(RuntimeConnection connection, CancellationToken cancellationToken)
    {
        (string state, string message) = Checks.Count > 0 ? Checks.Dequeue() : (ConnectionStates.Current, "The runtime proved its identity and answered.");
        var observed = new ConnectionObservation(state, "2026-11-01T12:00:00Z", message) { Path = ConnectionPath };
        RuntimeConnection updated = connection with { Observed = observed, LastCurrent = state == ConnectionStates.Current ? observed : connection.LastCurrent };
        Kept[Kept.FindIndex(c => c.Id == connection.Id)] = updated;
        return Task.FromResult(new ConnectionStatus(updated, state, message));
    }

    public EstateService Service => service;
    public int ConnectionsMade { get; private set; }
    public int ApiCalls { get; private set; }
    public bool LoseAcknowledgmentResponse { get; set; }
    public bool LoseRunStopResponse { get; set; }
    public bool LoseDesktopHandoffResponse { get; set; }
    public bool CannotKeepObservation { get; set; }
    public bool EnableSignedWrites { get; set; }
    public bool CannotKeepDecision { get; set; }
    public bool LoseSignedResponse { get; set; }
    public bool EmptySignedResponse { get; set; }
    public bool HideWrittenRecord { get; set; }
    public bool FailRecordRead { get; set; }
    public Problem? WriteProblem { get; set; }
    public bool RefusePrepared { get; set; }
    public Action? BeforeReview { get; set; }
    public Action? BeforePresenceSignature { get; set; }
    public Action? AfterWrite { get; set; }
    public Action<string>? BeforeApiCall { get; set; }
    public Func<StatusResponse, StatusResponse>? RewriteStatus { get; set; }
    public Func<IEstateApi>? ConnectOverride { get; set; }
    public Func<CompanionRequest, bool>? CompanionRenditionUnavailable { get; set; }
    public Func<CompanionRequest, CompanionRequest>? MapCompanionRenditionRequest { get; set; }
    public Func<CompanionRequest, CompanionResponse, CompanionResponse>? TransformCompanionRendition { get; set; }
    public Func<Task>? WaitBeforeReview { get; set; }
    public Func<Task>? WaitBeforeOperatorListReply { get; set; }
    public Func<RecordPrepared, RecordPrepared>? ChangePrepared { get; set; }
    public int PreparedCalls { get; private set; }
    public int PresenceSignatures { get; private set; }
    public int SignedWrites { get; private set; }
    public RecordWritten? LastWritten { get; private set; }
    public IEstateApi Connect(RuntimeConnection connection)
    {
        ConnectionsMade++;
        if (ConnectOverride is not null) return ConnectOverride();
        IEstateApi client = DispatchProxy.Create<IEstateApi, CountingApi>();
        ActiveClient = (CountingApi)client;
        ((CountingApi)client).Inner = service;
        ((CountingApi)client).Called = () => ApiCalls++;
        ((CountingApi)client).BeforeCall = name => BeforeApiCall?.Invoke(name);
        ((CountingApi)client).StatusRead = status => RewriteStatus?.Invoke(status) ?? status;
        ((CountingApi)client).Companions = token => ReadCompanionAsync(connection, api => api.CompanionsAsync(token));
        ((CountingApi)client).RenderCompanion = (request, token) => RenderCompanionAsync(connection, request, token);
        ((CountingApi)client).CompanionSources = (request, token) => ReadCompanionAsync(connection, api => api.CompanionSourcesAsync(request, token));
        ((CountingApi)client).LoseAcknowledgmentResponse = () => LoseAcknowledgmentResponse;
        ((CountingApi)client).AttentionRead = () => NotificationAttention;
        ((CountingApi)client).EventRead = () =>
        {
            NotificationReads.Add(connection.Id);
            return EventToRetrieve;
        };
        ((CountingApi)client).LoseRunStopResponse = () => LoseRunStopResponse;
        ((CountingApi)client).WaitBeforeOperatorListReply = () => WaitBeforeOperatorListReply?.Invoke() ?? Task.CompletedTask;
        ((CountingApi)client).ActListing = listing => RewriteActListing?.Invoke(listing) ?? listing;
        ((CountingApi)client).PrepareHandoff = (request, token) => PrepareHandoffAsync(connection, request, token);
        ((CountingApi)client).Basis = () => { BasisReads++; return Basis; };
        ((CountingApi)client).RecordRead = record =>
        {
            if (FailRecordRead) throw new HttpRequestException("The record read failed.");
            return HideWrittenRecord && record?.Id == LastWritten?.Id ? null : record;
        };
        return client;
    }

    private async Task<T> ReadCompanionAsync<T>(RuntimeConnection connection, Func<IEstateApi, Task<T>> read)
    {
        // Match the verified local-network request context instead of inheriting the embedded caller's authority.
        using EstateService.RequestDeviceScope device = service.ForDeviceRequest(connection.Device, connection.DevicePublicKey, "local-network");
        return await read(service).ConfigureAwait(false);
    }

    private async Task<CompanionResponse> RenderCompanionAsync(RuntimeConnection connection, CompanionRequest request, CancellationToken token)
    {
        CompanionResponse response = await ReadCompanionAsync(connection,
            api => api.CompanionRenderAsync(MapCompanionRenditionRequest?.Invoke(request) ?? request, token)).ConfigureAwait(false);
        if (response.Status != "success") return response;
        if (CompanionRenditionUnavailable?.Invoke(request) == true)
            return CompanionResponse.Unavailable("The rendition is unavailable on this phone.");
        return TransformCompanionRendition?.Invoke(request, response) ?? response;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1852", Justification = "DispatchProxy generates a subclass at runtime.")]
    public class CountingApi : DispatchProxy, IPairedConnectionPath, IDisposable
    {
        public int Disposals { get; private set; }
        public string? ConnectionPath { get; private set; }
        public event EventHandler? ConnectionPathChanged;

        public void ChangeConnectionPath(string path)
        {
            ConnectionPath = path;
            ConnectionPathChanged?.Invoke(this, EventArgs.Empty);
        }

        public IEstateApi Inner { get; set; } = null!;
        public Action Called { get; set; } = null!;
        public Action<string> BeforeCall { get; set; } = null!;
        public Func<CancellationToken, Task<CompanionsResponse>> Companions { get; set; } = null!;
        public Func<CompanionRequest, CancellationToken, Task<CompanionResponse>> RenderCompanion { get; set; } = null!;
        public Func<CompanionRequest, CancellationToken, Task<CompanionResponse>> CompanionSources { get; set; } = null!;
        public Func<bool> LoseAcknowledgmentResponse { get; set; } = null!;
        public Func<bool> LoseRunStopResponse { get; set; } = null!;
        public Func<Task> WaitBeforeOperatorListReply { get; set; } = null!;
        public Func<OperatorActListResponse, OperatorActListResponse> ActListing { get; set; } = null!;
        public Func<DesktopHandoffRequest, CancellationToken, Task<DesktopHandoffResponse>> PrepareHandoff { get; set; } = null!;
        public Func<RecordResponse?, RecordResponse?> RecordRead { get; set; } = null!;
        public Func<EventEnvelope?> EventRead { get; set; } = null!;
        public Func<AttentionResponse?> AttentionRead { get; set; } = null!;
        public Func<DecisionBasisResponse?> Basis { get; set; } = null!;
        public Func<StatusResponse, StatusResponse> StatusRead { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ObjectDisposedException.ThrowIf(Disposals != 0, this);
            Called();
            BeforeCall(targetMethod!.Name);
            if (targetMethod!.Name == nameof(IEstateApi.EventGetAsync)) return Task.FromResult(EventRead());
            if (targetMethod.Name == nameof(IEstateApi.AttentionGetAsync) && AttentionRead() is AttentionResponse attention) return Task.FromResult(attention);
            if (targetMethod.Name == nameof(IEstateApi.CompanionsAsync)) return Companions((CancellationToken)args![0]!);
            if (targetMethod.Name == nameof(IEstateApi.CompanionRenderAsync)) return RenderCompanion((CompanionRequest)args![0]!, (CancellationToken)args[1]!);
            if (targetMethod.Name == nameof(IEstateApi.CompanionSourcesAsync)) return CompanionSources((CompanionRequest)args![0]!, (CancellationToken)args[1]!);
            if (targetMethod.Name == nameof(IEstateApi.PrepareDesktopHandoffAsync))
                return PrepareHandoff((DesktopHandoffRequest)args![0]!, (CancellationToken)args[1]!);
            if (targetMethod!.Name == nameof(IEstateApi.DecisionBasisAsync) && Basis() is DecisionBasisResponse basis) return Task.FromResult(basis);
            try
            {
                object? result = targetMethod!.Invoke(Inner, args);
                if (targetMethod.Name == nameof(IEstateApi.StatusAsync) && result is Task<StatusResponse> status) return ReadStatus(status);
                if (targetMethod.Name == nameof(IEstateApi.RecordAsync) && result is Task<RecordResponse?> record) return ReadRecord(record);
                return result switch
                {
                    Task<AttentionAcknowledgeResponse> acknowledgment when LoseAcknowledgmentResponse() => LostResponse(acknowledgment),
                    Task<RunStopResponse> requested when LoseRunStopResponse() => LostResponse(requested),
                    Task<OperatorActListResponse> act => ReadActListing(act),
                    Task<OperatorAnswerCandidatesResponse> answers => WaitForListReplyAsync(answers),
                    _ => result,
                };
            }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            { ExceptionDispatchInfo.Capture(exception.InnerException).Throw(); throw; }
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (disposing) Disposals++;
        }

        private async Task<StatusResponse> ReadStatus(Task<StatusResponse> response) => StatusRead(await response.ConfigureAwait(false));
        private async Task<RecordResponse?> ReadRecord(Task<RecordResponse?> response) => RecordRead(await response.ConfigureAwait(false));
        private async Task<OperatorActListResponse> ReadActListing(Task<OperatorActListResponse> response) =>
            ActListing(await WaitForListReplyAsync(response).ConfigureAwait(false));

        private async Task<T> WaitForListReplyAsync<T>(Task<T> response)
        {
            T result = await response.ConfigureAwait(false);
            await WaitBeforeOperatorListReply().ConfigureAwait(false);
            return result;
        }

        private static async Task<T> LostResponse<T>(Task<T> response)
        {
            _ = await response.ConfigureAwait(false);
            throw new HttpRequestException("The response was lost.");
        }
    }
    private string? handoffDevice;

    private async Task<DesktopHandoffResponse> PrepareHandoffAsync(RuntimeConnection connection, DesktopHandoffRequest request, CancellationToken token)
    {
        using EstateService.RequestDeviceScope device = ForHandoffDevice(connection);
        DesktopHandoffResponse response = await ((IEstateApi)service).PrepareDesktopHandoffAsync(request, token).ConfigureAwait(false);
        return LoseDesktopHandoffResponse ? throw new HttpRequestException("The response was lost.") : response;
    }

    internal DesktopHandoffResponse OpenHandoff(DesktopHandoffOpenRequest request)
    {
        using EstateService.RequestDeviceScope device = ForHandoffDevice(Kept.Single(c => c.Principal == request.By));
        using IDisposable socket = service.ForLocalSocketRequest();
        return service.OpenDesktopHandoff(request);
    }

    private EstateService.RequestDeviceScope ForHandoffDevice(RuntimeConnection connection)
    {
        if (service.Standing(connection.Device) is { } paired)
            return service.ForDeviceRequest(paired.Identity, paired.PublicKey);
        if (handoffDevice is null)
        {
            WriteOutcome created = service.DeviceCreate(new(connection.Principal, "Handoff fixture phone", "file"));
            Assert.True(created.Ok, created.Problem?.Message);
            handoffDevice = created.Written!.Id;
            WriteOutcome admitted = service.DeviceAdmit(new(handoffDevice, connection.Principal, "Handoff fixture admission."));
            Assert.True(admitted.Ok, admitted.Problem?.Message);
        }
        return service.ForDeviceRequest(handoffDevice, service.Standing(handoffDevice)!.PublicKey);
    }

    public IReadOnlyList<RemoteInterventionReceipt> LoadInterventions(RuntimeConnection connection) =>
        new LocalNetworkConnections(phoneHome.FullName, new FileKeyStore(phoneHome.FullName)).LoadInterventions(connection);

    public void SaveIntervention(RuntimeConnection connection, RemoteInterventionReceipt request)
    {
        BeforeSavingIntervention?.Invoke(request);
        new LocalNetworkConnections(phoneHome.FullName, new FileKeyStore(phoneHome.FullName)).SaveIntervention(connection, request);
    }

    public IReadOnlyList<DesktopHandoffRequest> LoadPendingHandoffs(RuntimeConnection connection) =>
        new LocalNetworkConnections(phoneHome.FullName, new FileKeyStore(phoneHome.FullName)).LoadPendingHandoffs(connection);

    public void KeepPendingHandoff(RuntimeConnection connection, DesktopHandoffRequest request) =>
        new LocalNetworkConnections(phoneHome.FullName, new FileKeyStore(phoneHome.FullName)).KeepPendingHandoff(connection, request);

    public void ForgetPendingHandoff(RuntimeConnection connection, string requestId) =>
        new LocalNetworkConnections(phoneHome.FullName, new FileKeyStore(phoneHome.FullName)).ForgetPendingHandoff(connection, requestId);

    private readonly Dictionary<string, RemoteObservation> observations = [];
    public RemoteObservation? LoadObservation(RuntimeConnection connection) => observations.GetValueOrDefault(connection.Id);
    public void SaveObservation(RuntimeConnection connection, RemoteObservation observation)
    {
        if (CannotKeepObservation) throw new IOException("App storage is unavailable.");
        observations[connection.Id] = JsonSerializer.Deserialize<RemoteObservation>(JsonSerializer.Serialize(observation, ProtocolJson.Options), ProtocolJson.Options)!;
    }

    private readonly Dictionary<string, Dictionary<string, RemoteDecisionDraft>> decisions = [];
    public IReadOnlyList<RemoteDecisionDraft> LoadDecisions(RuntimeConnection connection)
    {
        lock (decisions) return decisions.TryGetValue(connection.Id, out var saved) ? saved.Values.ToArray() : [];
    }
    /// <summary>Runs before a decision draft or original is kept, on the thread that keeps it.</summary>
    public Action<RemoteDecisionDraft>? BeforeSavingDecision { get; set; }

    public void SaveDecision(RuntimeConnection connection, RemoteDecisionDraft draft)
    {
        BeforeSavingDecision?.Invoke(draft);
        if (CannotKeepDecision) throw new IOException("App storage is unavailable.");
        lock (decisions)
        {
            if (!decisions.TryGetValue(connection.Id, out var saved)) decisions[connection.Id] = saved = [];
            if (saved.TryGetValue(draft.Key, out var previous) && previous.Attempted && previous.Prepared?.Id != draft.Prepared?.Id)
                throw new InvalidOperationException("The original was already attempted.");
            saved[draft.Key] = JsonSerializer.Deserialize<RemoteDecisionDraft>(JsonSerializer.Serialize(draft, ProtocolJson.Options), ProtocolJson.Options)!;
        }
    }

    /// <summary>App storage refuses to withdraw a kept original, while it still keeps drafts and originals.</summary>
    public bool CannotWithdrawDecision { get; set; }

    public void WithdrawDecision(RuntimeConnection connection, RemoteDecisionDraft draft, RecordPrepared undispatched)
    {
        if (CannotKeepDecision || CannotWithdrawDecision) throw new IOException("App storage is unavailable.");
        lock (decisions)
        {
            if (!decisions.TryGetValue(connection.Id, out var saved) || !saved.TryGetValue(draft.Key, out var previous) ||
                !LocalNetworkConnections.Withdrawable(previous, draft, undispatched))
                throw new InvalidOperationException("Only the exact original kept for a signature that never left this phone can be withdrawn.");
            saved[draft.Key] = JsonSerializer.Deserialize<RemoteDecisionDraft>(JsonSerializer.Serialize(draft, ProtocolJson.Options), ProtocolJson.Options)!;
        }
    }

    public Func<RecordDraft, JsonElement>? RenderPreparedCut { get; set; }

    public async Task<WriteOutcome> WriteSignedAsync(RuntimeConnection connection, NewRecordRequest request, Func<RecordPrepared, bool> review, Func<RecordPrepared, bool> beforeSend,
        CancellationToken cancellationToken = default)
    {
        if (request.Type == "run-stop-request" ||
            request.Type == "goal-status" && request.Body.TryGetProperty("activeStatusHash", out _))
            return WriteSignedIntervention(connection, request, review, beforeSend);

        // As on the phone: without the presence key nothing is prepared, signed or sent; the request key never signs a decision.
        if (!HasPresenceKey(connection)) return WriteOutcome.Fail(new("presence-required", "This phone holds no presence key for this connection.", []));
        PreparedCalls++;
        if (RefusePrepared) return WriteOutcome.Fail(new("refused", "The runtime refused preparation.", []));
        if (SigningClock is not null)
            return await WriteWithRuntimeAsync(connection, request, review, beforeSend).ConfigureAwait(false);
        string[]? subject = request.Subject?.Split(':', 3);
        DateTimeOffset at = service.WorkerOptions.Clock.GetUtcNow();
        var draft = new RecordDraft(request.Type, request.By, request.Body, subject is null ? null : new(subject[0], subject[1], subject[2]),
            At: at, Id: Ulid.NewUlid(at).Value, Format: 3);
        JsonElement? rendering = RenderPreparedCut?.Invoke(draft);
        if (rendering is JsonElement material)
        {
            JsonObject body = JsonNode.Parse(draft.Body.GetRawText())!.AsObject();
            body["renderedHash"] = ContentHash.Sha256(CutRenderingJson.SerializeUtf8(material));
            draft = draft with { Body = JsonSerializer.SerializeToElement(body) };
        }
        AuthoredRecord unsigned = RecordAuthor.Create(draft);
        using JsonDocument json = JsonDocument.Parse(unsigned.Bytes);
        var prepared = new RecordPrepared(Ulid.NewUlid().Value, unsigned.Envelope.Id, unsigned.Envelope.At, unsigned.Envelope.ComputedHash,
            RecordParser.FormatTimestamp(at.AddMinutes(10)), json.RootElement.Clone())
        {
            CutRendering = rendering,
            SigningDevice = rendering is null ? null : connection.PresenceDevice,
        };
        if (WaitBeforeReview is not null) await WaitBeforeReview().ConfigureAwait(false);
        BeforeReview?.Invoke();
        if (ChangePrepared is not null) prepared = ChangePrepared(prepared);
        if (!review(prepared)) return WriteOutcome.Fail(new("declined", "Nothing was signed or written.", []));
        RecordSignature signature;
        BeforePresenceSignature?.Invoke();
        try { signature = new StoreSigner(PresenceSigner ?? PresenceKeys, connection.PresenceDevice!).Sign(RecordSigning.Digest(prepared.Hash)); }
        catch (InvalidOperationException exception) { return WriteOutcome.Fail(new("not-signed", $"The presence key did not sign: {exception.Message} Nothing was signed or sent.", [])); }
        if (!beforeSend(prepared)) return WriteOutcome.Fail(new("declined", "The signature was discarded; nothing was sent or written.", []));
        // Dispatched: the signed request has left the phone, and what the runtime answers is up to it.
        return DispatchSigned?.Invoke(Submit) ?? Submit();

        WriteOutcome Submit()
        {
            AuthoredRecord written = RecordAuthor.Create(draft, new PresignedStandIn(connection.PresenceDevice!, signature));
            SignedWrites++;
            RecordAuthor.Write(root, written);
            LastWritten = new(written.RelativePath, written.Envelope.Id, written.Envelope.ComputedHash);
            AfterWrite?.Invoke();
            if (LoseSignedResponse) throw new HttpRequestException("The signed write response was lost.");
            if (EmptySignedResponse) return new(null, null);
            return new(LastWritten, WriteProblem);
        }
    }

    /// <summary>Wraps a decision's or batch record's signed request once it has left the phone, on the signing thread.</summary>
    public Func<Func<WriteOutcome>, WriteOutcome>? DispatchSigned { get; set; }

    private async Task<WriteOutcome> WriteWithRuntimeAsync(RuntimeConnection connection, NewRecordRequest request,
        Func<RecordPrepared, bool> review, Func<RecordPrepared, bool> beforeSend)
    {
        RecordPrepareResponse preparation;
        using (service.ForDeviceRequest(connection.Device, connection.DevicePublicKey, "local-network"))
            preparation = service.PrepareRecord(request);
        if (preparation.Prepared is not { } prepared) return WriteOutcome.Fail(preparation.Problem!);
        if (WaitBeforeReview is not null) await WaitBeforeReview().ConfigureAwait(false);
        BeforeReview?.Invoke();
        if (ChangePrepared is not null) prepared = ChangePrepared(prepared);
        if (!review(prepared)) return WriteOutcome.Fail(new("declined", "Nothing was signed or written.", []));
        BeforePresenceSignature?.Invoke();
        RecordSignature signature = new StoreSigner(PresenceSigner ?? PresenceKeys, connection.PresenceDevice!).Sign(RecordSigning.Digest(prepared.Hash));
        PresenceSignatures++;
        if (!beforeSend(prepared)) return WriteOutcome.Fail(new("declined", "The signature was discarded; nothing was sent or written.", []));
        SignedWrites++;
        using (service.ForDeviceRequest(connection.Device, connection.DevicePublicKey, "local-network"))
        {
            WriteOutcome outcome = service.NewSignedRecord(new(prepared.Plan, signature.Signature)
            {
                Device = connection.PresenceDevice,
                RenderedHash = DeviceSignedRecords.ReviewedCutHash(prepared, connection.PresenceDevice!),
            });
            LastWritten = outcome.Written;
            return outcome;
        }
    }

    public void Dispose()
    {
        service.Dispose();
        phoneHome.Delete(recursive: true);
    }

    // The signature the presence key made over the prepared hash, applied to exactly that record as the runtime applies it.
    private sealed class PresignedStandIn(string device, RecordSignature signature) : IRecordSigner
    {
        public string DeviceId => device;
        public RecordSignature Sign(ReadOnlySpan<byte> digest) => signature;
    }

    private sealed class SigningSource : ISourceAdapter
    {
        private static readonly string Head = new('c', 40);
        public ProviderDescriptor Descriptor { get; } = new("remote-signing-test", ISourceAdapter.Contract, "implemented", ["inspect"], []);
        public bool IsRepository(string path) => true;
        public RepositoryObservation Inspect(string path) => new(Head, "main", null, Head, true, 0, 0, [], [], "2026-11-01T12:00:00Z");
        public DesignChangeSet? InspectDesignChanges(string root, string baseCommit) =>
            baseCommit == Head ? new(baseCommit, Head, []) : null;
    }
}
