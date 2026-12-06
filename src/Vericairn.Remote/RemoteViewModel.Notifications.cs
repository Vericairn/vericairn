// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Net;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Sdk;

namespace Vericairn.Remote;

public sealed partial class RemoteViewModel
{
    private const int NoticeLimit = 32;
    private const string NotificationPreferencesSaved = "Notification preferences saved.";
    private const string ReplayHistoryResetMessage = "Notification replay history was reset.";
    private static readonly TimeSpan QueuedRecheckDelay = TimeSpan.FromSeconds(2);
    private readonly IRemoteNotificationPresenter? presenter;
    private CancellationTokenSource? notificationWatch;
    private Task? notificationTask;
    private bool notificationForeground = true;
    private Action<DateTimeOffset>? observeActiveAllowance;
    private readonly Dictionary<IEstateApi, NotificationClientUse> notificationClients = new(ReferenceEqualityComparer.Instance);

    private sealed class NotificationClientUse
    {
        internal int Watchers;
        internal bool Replaced;
    }
    private RemoteNotificationPreferences notificationPreferences = RemoteNotificationPreferences.Default;
    private IReadOnlyList<RemoteNotification> notifications = [];
    private IReadOnlyList<RemoteNotificationCategory> notificationCategories = [];
    private RemoteNotification? selectedNotification;
    private string notificationPrivacy = "Off";
    private string notificationMessage = string.Empty;
    private string notificationFeedMessage = string.Empty;
    private string notificationPermissionMessage = string.Empty;
    private string notificationEnableMessage = string.Empty;
    private string notificationSaveMessage = string.Empty;
    private string notificationOpenMessage = string.Empty;
    private string notificationDismissMessage = string.Empty;
    private string accessMessage = string.Empty;
    private string signOutMessage = string.Empty;
    private bool confirmSignOut;

    /// <summary>The privacy options available on this phone.</summary>
    public static IReadOnlyList<string> NotificationPrivacyOptions { get; } = ["Off", "Private", "Show category"];

    /// <summary>The device's privacy setting being edited.</summary>
    public string NotificationPrivacy
    {
        get => notificationPrivacy;
        set
        {
            if (!Set(ref notificationPrivacy, value)) return;
            Raise(nameof(NotificationDeliveryEnabled));
            Raise(nameof(ShowNotificationCategory));
            SaveNotificationPreferencesCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Whether delivery is selected independently of its categories.</summary>
    public bool NotificationDeliveryEnabled
    {
        get => NotificationPrivacy != "Off";
        set
        {
            if (value != NotificationDeliveryEnabled) NotificationPrivacy = value ? "Private" : "Off";
        }
    }

    /// <summary>Whether the in-app notice includes the category.</summary>
    public bool ShowNotificationCategory
    {
        get => NotificationPrivacy == "Show category";
        set
        {
            if (NotificationDeliveryEnabled) NotificationPrivacy = value ? "Show category" : "Private";
        }
    }

    /// <summary>The device's categories being edited.</summary>
    public IReadOnlyList<RemoteNotificationCategory> NotificationCategories
    {
        get => notificationCategories;
        private set
        {
            foreach (RemoteNotificationCategory category in notificationCategories)
                category.PropertyChanged -= NotificationCategoryChanged;
            Set(ref notificationCategories, value);
            foreach (RemoteNotificationCategory category in value)
                category.PropertyChanged += NotificationCategoryChanged;
            UpdateNotificationCategorySelection();
        }
    }

    /// <summary>Whether the notification selection needs a category before it can enable delivery.</summary>
    public bool NotificationCategorySelectionRequired => !NotificationCategories.Any(category => category.Selected);

    /// <summary>The private notifications for the current account.</summary>
    public IReadOnlyList<RemoteNotification> Notifications { get => notifications; private set => Set(ref notifications, value); }

    /// <summary>A notice selected for retrieval or local dismissal.</summary>
    public RemoteNotification? SelectedNotification
    {
        get => selectedNotification;
        set { if (Set(ref selectedNotification, value)) NotifyNotificationCommands(); }
    }

    /// <summary>What notification delivery or retrieval observed.</summary>
    public string NotificationMessage
    {
        get => notificationMessage;
        private set
        {
            Set(ref notificationMessage, value);
            if (notificationFeedMessage == value) return;
            notificationFeedMessage = value;
            Raise(nameof(NotificationFeedMessage));
        }
    }

    internal event Action<string>? NotificationFeedFailed;

    /// <summary>The delivery status shown with the notification list.</summary>
    public string NotificationFeedMessage => notificationFeedMessage == NotificationPermissionMessage ? "" : notificationFeedMessage;

    /// <summary>A refusal to enable delivery from the permission panel.</summary>
    public string NotificationEnableMessage { get => notificationEnableMessage; private set => Set(ref notificationEnableMessage, value); }

    /// <summary>The result of saving the account's notification preferences.</summary>
    public string NotificationSaveMessage { get => notificationSaveMessage; private set => Set(ref notificationSaveMessage, value); }

    // Keep the confirmation readable beside Save while the permission prompt or denial speaks.
    internal string NotificationSaveAnnouncement => NotificationSaveMessage == NotificationPreferencesSaved &&
        (NotificationPermissionMessage.Length != 0 || presenter?.PermissionRequestPending == true) ? string.Empty : NotificationSaveMessage;

    /// <summary>The result of checking the selected notice through current access.</summary>
    public string NotificationOpenMessage
    {
        get => notificationOpenMessage;
        private set
        {
            Set(ref notificationOpenMessage, value);
            Set(ref notificationMessage, value, nameof(NotificationMessage));
        }
    }

    /// <summary>Confirmation of a dismissal from this phone's list.</summary>
    public string NotificationDismissMessage { get => notificationDismissMessage; private set => Set(ref notificationDismissMessage, value); }

    /// <summary>Why the phone cannot post alerts even though the account opted in.</summary>
    public string NotificationPermissionMessage
    {
        get => notificationPermissionMessage;
        private set
        {
            if (!Set(ref notificationPermissionMessage, value)) return;
            Raise(nameof(NotificationPermissionStatus));
            Raise(nameof(NotificationFeedMessage));
        }
    }

    /// <summary>The permission state beside the enable action.</summary>
    public string NotificationPermissionStatus => NotificationPermissionMessage.Length > 0 ? NotificationPermissionMessage
        : presenter?.PermissionRequestPending == true ? "Waiting for your phone’s notification permission."
        : presenter?.CanShow switch
        {
            false => "Permission required to show notifications on this phone.",
            true => "This phone allows notifications.",
            _ => "System notifications are unavailable on this device.",
        };

    /// <summary>What remains on the runtime after signing out of this phone.</summary>
    public string AccessMessage
    {
        get => accessMessage;
        private set
        {
            if (!Set(ref accessMessage, value)) return;
            Raise(nameof(SignOutReviewed));
            NotifyNotificationCommands();
        }
    }

    /// <summary>A sign-out failure that requires another attempt.</summary>
    public string SignOutMessage { get => signOutMessage; private set => Set(ref signOutMessage, value); }

    /// <summary>Whether the user explicitly reviewed what leaves this phone on sign-out.</summary>
    public bool ConfirmSignOut
    {
        get => confirmSignOut;
        set { if (Set(ref confirmSignOut, value)) NotifyNotificationCommands(); }
    }

    /// <summary>Enables delivery for the selected categories and asks the platform for permission.</summary>
    public AsyncCommand EnableNotificationsCommand { get; private set; } = null!;

    /// <summary>Keeps the edited settings and replaces the account's former subscription.</summary>
    public AsyncCommand SaveNotificationPreferencesCommand { get; private set; } = null!;

    /// <summary>Retrieves the selected event through checked reads.</summary>
    public AsyncCommand OpenNotificationCommand { get; private set; } = null!;

    /// <summary>Dismisses the checked UI selection on this phone.</summary>
    public AsyncCommand DismissNotificationCommand { get; private set; } = null!;

    /// <summary>Forgets accounts, local keys and app data before another person uses this phone.</summary>
    public AsyncCommand SignOutCommand { get; private set; } = null!;

    /// <summary>Opens the sign-out review and counts locally retained original submissions.</summary>
    public AsyncCommand ReviewSignOutCommand { get; private set; } = null!;

    private void InitializeNotificationCommands()
    {
        SaveNotificationPreferencesCommand = Command(() => SaveNotificationPreferencesAsync(fromPermissionPanel: false),
            () => !Busy && Selected is not null && (!NotificationDeliveryEnabled || !NotificationCategorySelectionRequired));
        EnableNotificationsCommand = Command(() =>
        {
            NotificationDeliveryEnabled = true;
            return SaveNotificationPreferencesAsync(fromPermissionPanel: true);
        }, () => !Busy && Selected is not null && presenter is not null && !NotificationCategorySelectionRequired);
        OpenNotificationCommand = Command(OpenNotificationAsync, () => !Busy && SelectedNotification is not null);
        DismissNotificationCommand = Command(() =>
        {
            NotificationDismissMessage = string.Empty;
            Notifications = Notifications.Where(item => item != SelectedNotification).ToArray();
            SelectedNotification = null;
            NotificationDismissMessage = "Dismissed on this phone.";
            return Task.CompletedTask;
        }, () => !Busy && SelectedNotification is not null);
        ReviewSignOutCommand = Command(() =>
        {
            ReviewSignOut();
            return Task.CompletedTask;
        }, () => !Busy);
        SignOutCommand = Command(SignOutAsync, () => !Busy && SignOutReviewed && ConfirmSignOut);
    }

    private void NotificationCategoryChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(RemoteNotificationCategory.Selected))
            UpdateNotificationCategorySelection();
    }

    private void UpdateNotificationCategorySelection()
    {
        Raise(nameof(NotificationCategorySelectionRequired));
        EnableNotificationsCommand.NotifyCanExecuteChanged();
        SaveNotificationPreferencesCommand.NotifyCanExecuteChanged();
    }

    private void NotifyNotificationCommands()
    {
        SaveNotificationPreferencesCommand.NotifyCanExecuteChanged();
        EnableNotificationsCommand.NotifyCanExecuteChanged();
        OpenNotificationCommand.NotifyCanExecuteChanged();
        DismissNotificationCommand.NotifyCanExecuteChanged();
        ReviewSignOutCommand.NotifyCanExecuteChanged();
        SignOutCommand.NotifyCanExecuteChanged();
    }

    private static string FormatNotificationBacklog(RemoteNotificationBacklog backlog)
    {
        var counts = EventVocabulary.Categories.Where(category => backlog.CatchUp?.GetValueOrDefault(category) > 0)
            .Select(category => (Category: category.Replace('-', ' '), Count: backlog.CatchUp![category])).ToArray();
        long waiting = (long)backlog.Ordinary + backlog.Breakthrough - counts.Sum(item => (long)item.Count);
        string live = waiting switch
        {
            <= 0 => string.Empty,
            1 => "1 more notification was held at the delivery limit.",
            _ => $"{waiting} more notifications were held at the delivery limit.",
        };
        if (counts.Length == 0) return live;
        string details = string.Join(", ", counts.Select(item => $"{item.Count} {item.Category}"));
        return $"Catch-up summarized {details}. Open Attention for current state. {live}".TrimEnd();
    }

    private void ChangeNotificationAccount()
    {
        noticePreferencesOrigin = null;
        StopNotifications();
        ClearNotifications();
        NotificationOpenMessage = string.Empty;
        NotificationMessage = string.Empty;
        NotificationEnableMessage = NotificationSaveMessage = NotificationDismissMessage = string.Empty;
        AccessMessage = string.Empty;
        SignOutMessage = string.Empty;
        ConfirmSignOut = false;
        notificationPreferences = RemoteNotificationPreferences.Default;
        if (Selected is { } estate)
        {
            try { notificationPreferences = connections.LoadNotificationPreferences(estate.Connection); }
            catch (Exception exception) when (StorageFailure(exception))
            { NotificationMessage = "Notification preferences could not be read. Review and save them to start delivery."; }
        }

        CheckNotificationPermission();
        NotificationPrivacy = notificationPreferences.Privacy;
        NotificationCategories = EventVocabulary.Categories.Select(category =>
            new RemoteNotificationCategory(category, notificationPreferences.Categories.Contains(category, StringComparer.Ordinal))).ToArray();
        NotifyNotificationCommands();
    }

    private Task SaveNotificationPreferencesAsync(bool fromPermissionPanel)
    {
        NotificationEnableMessage = NotificationSaveMessage = string.Empty;
        RemoteEstate estate = Selected!;
        var preferences = new RemoteNotificationPreferences(NotificationPrivacy,
            NotificationCategories.Where(category => category.Selected).Select(category => category.Category).ToArray());
        try { connections.SaveNotificationPreferences(estate.Connection, preferences); }
        catch (Exception exception) when (StorageFailure(exception) || exception is ArgumentException)
        {
            const string failure = "Could not save the settings. The previous subscription is unchanged.";
            if (fromPermissionPanel) NotificationEnableMessage = failure;
            else NotificationSaveMessage = failure;
            return Task.CompletedTask;
        }

        StopNotifications();
        notificationPreferences = preferences;
        ClearNotifications();
        if (NotificationDeliveryRequested) presenter?.RequestPermission();
        StartNotifications(estate, null);
        if (!fromPermissionPanel) NotificationSaveMessage = NotificationPreferencesSaved;
        return Task.CompletedTask;
    }

    private bool NotificationDeliveryRequested => DeliveryRequested(notificationPreferences);

    private static bool DeliveryRequested(RemoteNotificationPreferences preferences) => preferences.Privacy != "Off" && preferences.Categories.Count > 0;

    private void StartNotifications(RemoteEstate estate, AttentionResponse? observed)
    {
        if (Selected != estate || !CheckNotificationPermission() || Pairing) return;
        if (!NotificationDeliveryRequested)
        {
            NotificationMessage = "Notifications are off for this account.";
            return;
        }

        if (notificationWatch is not null || !notificationForeground || !estate.Current || estate.Client is not { } api) return;
        string? savedCursor;
        try { savedCursor = connections.LoadNotificationCheckpoint(estate.Connection); }
        catch (Exception exception) when (StorageFailure(exception))
        {
            NotificationMessage = "Could not read the notification checkpoint. Refresh this estate to retry.";
            NotificationFeedFailed?.Invoke(NotificationFeedMessage);
            return;
        }

        var watch = new CancellationTokenSource();
        notificationWatch = watch;
        if (!notificationClients.TryGetValue(api, out NotificationClientUse? use))
            notificationClients.Add(api, use = new());
        use.Watchers++;
        notificationTask = FollowNotificationsAsync(estate, api, notificationPreferences, observed, savedCursor, watch);
    }

    private void StopNotifications()
    {
        CancellationTokenSource? watch = notificationWatch;
        notificationWatch = null;
        observeActiveAllowance = null;
        if (watch is null) return;
        watch.Cancel();
        presenter?.ObserveNotificationStream(RemoteNotificationStreamState.Stopped);
    }

    internal void SetNotificationForeground(bool foreground)
    {
        notificationForeground = foreground;
        if (!foreground)
        {
            ObserveAppBackground();
            StopNotifications();
        }
        else
        {
            if (NotificationDeliveryRequested) presenter?.RequestPermissionOnLaunch();
            NotificationPermissionChanged();
        }
    }

    internal void NotificationPermissionChanged()
    {
        if (!CheckNotificationPermission() || !notificationForeground) return;
        if (Selected is { } estate) StartNotifications(estate, null);
    }

    private bool CheckNotificationPermission()
    {
        Raise(nameof(NotificationPermissionStatus));
        presenter?.ObserveNotificationPreferences(notificationPreferences.Privacy != "Off", notificationPreferences.Categories.Count);
        bool blocked = NotificationDeliveryRequested && presenter is { CanShow: false };
        if (blocked) StopNotifications();

        string previousPermission = NotificationPermissionMessage;
        // The system prompt is still asking. Explain how to change Settings only after the answer.
        NotificationPermissionMessage = blocked && presenter is { PermissionRequestPending: false }
            ? presenter.PermissionBlockedMessage : string.Empty;
        if (blocked || NotificationMessage == previousPermission) NotificationMessage = NotificationPermissionMessage;
        return !blocked;
    }

    internal void ResumeNotifications()
    {
        ObserveNotificationClockChange();
        RefreshCommand.Execute(null);
    }

    internal void ObserveNotificationClockChange()
    {
        if (presenter is null) return;
        DateTimeOffset now = clock.GetUtcNow();
        foreach (RemoteEstate estate in Estates)
        {
            try
            {
                if (estate == Selected && observeActiveAllowance is { } observe)
                    observe(now);
                else
                {
                    _ = LoadPhoneAlerts(estate.Connection, now, breakthrough: false);
                    _ = LoadPhoneAlerts(estate.Connection, now, breakthrough: true);
                }
            }
            catch (Exception exception) when (StorageFailure(exception))
            {
                if (estate == Selected)
                    NotificationMessage = "Could not check the phone notification allowance after a clock change. Refresh to retry.";
            }
        }
    }

    private List<DateTimeOffset> LoadPhoneAlerts(RuntimeConnection connection, DateTimeOffset now, bool breakthrough)
    {
        List<DateTimeOffset> alerts = connections.LoadPhoneAlertTimes(connection, breakthrough).ToList();
        ClampFutureAlerts(connection, alerts, now, breakthrough);
        return alerts;
    }

    private void ClampFutureAlerts(RuntimeConnection connection, List<DateTimeOffset> alerts, DateTimeOffset now, bool breakthrough)
    {
        bool changed = false;
        for (int index = 0; index < alerts.Count; index++)
        {
            if (alerts[index] <= now) continue;
            alerts[index] = now;
            changed = true;
        }

        if (changed) connections.SavePhoneAlertTimes(connection, alerts, breakthrough);
    }

    private void DisposeReplacedClient(IEstateApi? api)
    {
        if (api is not IDisposable disposable) return;
        // A successful refresh can swap the active API while a watch still owns its replay state and open stream.
        // Let the watch finish before disposing the client it borrowed.
        if (notificationClients.TryGetValue(api, out NotificationClientUse? use))
            use.Replaced = true;
        else
            disposable.Dispose();
    }

    private void ReleaseNotificationClient(IEstateApi api)
    {
        NotificationClientUse use = notificationClients[api];
        if (--use.Watchers != 0) return;
        notificationClients.Remove(api);
        if (use.Replaced) (api as IDisposable)?.Dispose();
    }

    private async Task FollowNotificationsAsync(RemoteEstate estate, IEstateApi api, RemoteNotificationPreferences preferences, AttentionResponse? observed,
        string? savedCursor, CancellationTokenSource watch)
    {
        // Let the caller install the task before a synchronously refused subscription completes.
        await Task.Yield();
        CancellationToken cancellationToken = watch.Token;
        var seen = new Dictionary<(string Key, string Occurrence), DateTimeOffset>();
        var pending = new List<RemotePendingPhoneAlert>();
        bool pendingSaved = false;
        Task? followAllowance = null;
        CancellationTokenSource? allowanceDelay = null;
        string? streamCursor = savedCursor;
        var replay = new HashSet<(string Key, string Occurrence)>();
        bool deliveryUnavailable = false;
        bool historyReset = false;
        string backlogMessage = string.Empty;
        try
        {
            if (!IsCurrentWatch()) return;
            List<RemoteNotificationReceipt> recent = connections.LoadRecentPhoneNotifications(estate.Connection, out historyReset).ToList();
            if (savedCursor is not null)
            {
                IReadOnlyList<RemoteNotificationReceipt> restored = connections.LoadPhoneNotificationReplay(estate.Connection, savedCursor, out bool repaired);
                foreach (RemoteNotificationReceipt receipt in restored)
                    replay.Add((receipt.Key, receipt.Occurrence));
                historyReset |= repaired;
            }
            if (historyReset) NotificationMessage = ReplayHistoryResetMessage;
            DateTimeOffset loadedAt = clock.GetUtcNow();
            List<DateTimeOffset> ordinaryAlerts = presenter is null ? [] : LoadPhoneAlerts(estate.Connection, loadedAt, breakthrough: false);
            List<DateTimeOffset> breakthroughAlerts = presenter is null ? [] : LoadPhoneAlerts(estate.Connection, loadedAt, breakthrough: true);
            if (presenter is not null)
            {
                IReadOnlyList<RemotePendingPhoneAlert> restored = connections.LoadPendingPhoneAlerts(estate.Connection);
                pendingSaved = restored.Count > 0;
                pending.AddRange(restored.Where(alert => preferences.Categories.Contains(alert.Category, StringComparer.Ordinal) &&
                    !replay.Contains((alert.Key, alert.Occurrence)) &&
                    !recent.Any(receipt => receipt.Key == alert.Key && receipt.Occurrence == alert.Occurrence && receipt.ExpiresAt > loadedAt)));
                if (pending.Count != restored.Count) SavePending();
                if (pending.Count > 0) followAllowance = FollowPhoneAllowanceAsync();
            }
            observeActiveAllowance = now =>
            {
                ClampFutureAlerts(estate.Connection, ordinaryAlerts, now, breakthrough: false);
                ClampFutureAlerts(estate.Connection, breakthroughAlerts, now, breakthrough: true);
                allowanceDelay?.Cancel();
            };
            string? cursor = savedCursor;
            if (cursor is null)
            {
                AttentionResponse attention = observed ?? await api.AttentionGetAsync(estate.Connection.Principal, cancellationToken).ConfigureAwait(true);
                if (!IsCurrentWatch()) return;
                if (attention.Principal != estate.Connection.Principal) throw new InvalidOperationException("Notification attention belongs to another principal.");
                ShowReminders(attention);
                cursor = streamCursor = attention.EventsCursor;
                SaveCheckpoint();
            }
            else if (observed?.Principal == estate.Connection.Principal)
            {
                ReconcileReminders(observed);
            }

            while (!cancellationToken.IsCancellationRequested)
            {
                bool reset = false;
                await foreach (EventStreamItem item in connections.WatchNotificationsAsync(api, estate.Connection, cursor, preferences.Categories,
                    presenter is null ? null : presenter.ObserveNotificationConnection, cancellationToken).ConfigureAwait(true))
                {
                    if (!IsCurrentWatch()) return;
                    if (item.DeliveryUnavailable is bool unavailable) deliveryUnavailable = unavailable;
                    if (item.NotificationBacklog is { } backlog)
                    {
                        backlogMessage = FormatNotificationBacklog(backlog);
                    }

                    ReportDelivery(deliveryUnavailable
                        ? ("The runtime cannot judge notification delivery. Breakthrough notices can still arrive. " + backlogMessage).TrimEnd()
                        : string.IsNullOrEmpty(backlogMessage) ? FollowingNotifications(item.NotificationPath) : backlogMessage);
                    if (item.Reset)
                    {
                        presenter?.ObserveNotificationStream(RemoteNotificationStreamState.Reset);
                        ReportDelivery("Notification history could not be resumed. Reading current attention.");
                        ClearNotifications();
                        AttentionResponse attention = await api.AttentionGetAsync(estate.Connection.Principal, cancellationToken).ConfigureAwait(true);
                        if (!IsCurrentWatch()) return;
                        if (attention.Principal != estate.Connection.Principal || string.IsNullOrEmpty(attention.EventsCursor))
                            throw new InvalidOperationException("No current notification cursor was returned.");
                        seen.Clear();
                        ShowReminders(attention);
                        cursor = streamCursor = attention.EventsCursor;
                        SaveCheckpoint();
                        backlogMessage = string.Empty;
                        reset = true;
                        break;
                    }

                    if (item.Event is { } notice && notice.To == estate.Connection.Principal &&
                        notice.Category is { } category && preferences.Categories.Contains(category, StringComparer.Ordinal))
                    {
                        presenter?.ObserveNotificationStream(RemoteNotificationStreamState.EventReceived, category);
                        if (notice is { Kind: "due", Change: "cleared", Subject.Type: "reminder-missed" })
                        {
                            if (pending.RemoveAll(alert => alert.Key == notice.Key && alert.Reminder is not null) > 0)
                            {
                                if (pendingSaved) SavePending();
                                allowanceDelay?.Cancel();
                            }
                            RemoveReminderRow(notice.Key);
                        }
                        else if (notice.Kind == "due")
                        {
                            // Check current attention before posting a journaled reminder after an offline period.
                            AttentionResponse attention = await api.AttentionGetAsync(estate.Connection.Principal, cancellationToken).ConfigureAwait(true);
                            if (!IsCurrentWatch()) return;
                            if (attention.Principal == estate.Connection.Principal) ShowReminders(attention, notice.Key);
                        }
                        else
                        {
                            ShowNotification(notice.Key, notice.Occurrence ?? notice.At, category, journalOccurrence: notice.Occurrence is not null);
                        }
                    }

                    // An id-only checkpoint closes the replay interval. Until then events can repeat on reconnect.
                    if (streamCursor != item.Cursor && item.Event is null) seen.Clear();
                    streamCursor = item.Cursor;
                    SaveCheckpoint();
                }

                if (!reset) break;
            }

            if (IsCurrentWatch()) presenter?.ObserveNotificationStream(RemoteNotificationStreamState.Ended);
            if (followAllowance is not null) await followAllowance.ConfigureAwait(true);
            if (IsCurrentWatch()) ReportDelivery("Notification delivery ended. Refresh this estate to reconnect.");

            void SaveCheckpoint()
            {
                if (streamCursor is null || streamCursor == savedCursor) return;
                // Retain alerts before advancing past them. A crash between the writes can replay an already queued occurrence.
                SavePending();
                connections.SaveNotificationCheckpoint(estate.Connection, streamCursor);
                savedCursor = streamCursor;
                replay.Clear();
            }

            void SavePending()
            {
                if (!pendingSaved && pending.Count == 0) return;
                connections.SavePendingPhoneAlerts(estate.Connection, pending);
                pendingSaved = pending.Count > 0;
            }

            void ReconcileReminders(AttentionResponse attention)
            {
                // An unavailable journal can omit reminders from Attention without retiring their windows.
                if (string.IsNullOrEmpty(attention.EventsCursor)) return;
                WindowReminder[] reminders = attention.Items.Select(item => item.Reminder).OfType<WindowReminder>().ToArray();
                connections.PruneReminderClaims(estate.Connection, reminders, clock.GetUtcNow(),
                    attention.RetainedMissedReminderKeys);
                if (pending.Any(alert => alert.Reminder is not null))
                {
                    var deliverable = attention.Items.Where(item => item.AcknowledgedAt is null && item.Reminder is { Deliverable: true })
                        .Select(item => item.Reminder!.EventKey).ToHashSet(StringComparer.Ordinal);
                    if (pending.RemoveAll(alert => alert.Reminder is not null && !deliverable.Contains(alert.Key)) > 0)
                    {
                        if (pendingSaved) SavePending();
                        allowanceDelay?.Cancel();
                    }
                }
                var current = reminders.Select(reminder => reminder.EventKey).ToHashSet(StringComparer.Ordinal);
                RemoteNotification[] remaining = Notifications.Where(item => !item.Reminder || current.Contains(item.Key)).ToArray();
                if (remaining.Length == Notifications.Count) return;
                Notifications = remaining;
                if (SelectedNotification is { } selected && !remaining.Contains(selected)) SelectedNotification = null;
            }

            void RemoveReminderRow(string key)
            {
                Notifications = Notifications.Where(item => item.Key != key).ToArray();
                if (SelectedNotification?.Key == key) SelectedNotification = null;
            }

            void ShowReminders(AttentionResponse attention, string? key = null)
            {
                ReconcileReminders(attention);
                List<RemoteNotification>? catchUp = key is null ? [] : null;
                foreach (WindowReminder reminder in attention.Items.Where(item => item.AcknowledgedAt is null && item.Reminder is { Deliverable: true })
                    .Select(item => item.Reminder!)
                    .OrderByDescending(reminder => ReminderCategory(reminder) == "blocked")
                    .ThenByDescending(reminder => reminder.Due, StringComparer.Ordinal))
                {
                    string category = ReminderCategory(reminder);
                    if ((key is null || reminder.EventKey == key) && preferences.Categories.Contains(category, StringComparer.Ordinal))
                        ShowNotification(reminder.EventKey, reminder.Occurrence, category, reminder, catchUp);
                }

                if (catchUp is { Count: > 0 })
                    Notifications = catchUp.Concat(Notifications).Take(NoticeLimit).ToArray();
            }

            void ShowNotification(string key, string occurrence, string category, WindowReminder? reminder = null, List<RemoteNotification>? catchUp = null,
                bool journalOccurrence = false)
            {
                DateTimeOffset now = clock.GetUtcNow();
                bool shown = seen.TryGetValue((key, occurrence), out DateTimeOffset rememberedUntil) && rememberedUntil > now;
                if ((journalOccurrence && replay.Contains((key, occurrence))) || (shown && reminder is null) ||
                    recent.Any(receipt => receipt.Key == key && receipt.Occurrence == occurrence && receipt.ExpiresAt > now))
                    return;

                var alert = new RemotePendingPhoneAlert(key, occurrence, category, reminder, journalOccurrence);
                bool breakthrough = IsBreakthrough(category);
                bool post = presenter is not null && !pending.Any(item => IsBreakthrough(item.Category) == breakthrough) &&
                    TimeUntilPhoneAlertSlot(now, breakthrough) <= TimeSpan.Zero;
                if (post && !ClaimReminder(alert)) return;

                DateTimeOffset expiresAt = now + RemoteNotificationReceipt.Retention;
                if (!shown)
                {
                    seen[(key, occurrence)] = expiresAt;
                    if (seen.Count > EventVocabulary.JournalCapacity)
                    {
                        foreach (var expired in seen.Where(entry => entry.Value <= now).ToArray()) seen.Remove(expired.Key);
                        if (seen.Count > EventVocabulary.JournalCapacity)
                            throw new InvalidDataException("The notification stream did not advance its checkpoint.");
                    }

                    if (reminder is null || !Notifications.Any(item => item.Key == key && item.Occurrence == occurrence))
                    {
                        string text = preferences.Privacy == "Show category" ? "Vericairn attention: " + category.Replace('-', ' ') : "Vericairn has an update.";
                        var item = new RemoteNotification(key, text) { Occurrence = occurrence, Reminder = reminder is not null };
                        if (catchUp is null)
                            Notifications = new[] { item }.Concat(Notifications).Take(NoticeLimit).ToArray();
                        else if (catchUp.Count < NoticeLimit)
                            catchUp.Add(item);
                    }
                }
                if (post)
                    PostPhoneAlert(alert, now, breakthrough);
                else if (presenter is not null && catchUp is null && !pending.Any(item => item.Key == key && item.Occurrence == occurrence))
                {
                    if (pending.Count >= EventVocabulary.JournalCapacity)
                        throw new InvalidDataException("Too many notifications are waiting for a phone alert.");
                    pending.Add(alert);
                    if (followAllowance is null || followAllowance.IsCompleted)
                        followAllowance = FollowPhoneAllowanceAsync();
                    else
                        allowanceDelay?.Cancel();
                }
            }

            bool ClaimReminder(RemotePendingPhoneAlert alert) =>
                alert.Reminder is null || connections.RememberReminder(estate.Connection, alert.Reminder);

            void PostPhoneAlert(RemotePendingPhoneAlert alert, DateTimeOffset now, bool breakthrough)
            {
                List<DateTimeOffset> alerts = breakthrough ? breakthroughAlerts : ordinaryAlerts;
                alerts.Add(now);
                connections.SavePhoneAlertTimes(estate.Connection, alerts, breakthrough);
                recent.RemoveAll(receipt => receipt.ExpiresAt <= now);
                if (recent.Count == RemoteNotificationReceipt.Limit) recent.RemoveAt(0);
                var receipt = new RemoteNotificationReceipt(alert.Key, alert.Occurrence, now + RemoteNotificationReceipt.Retention);
                recent.Add(receipt);
                var tap = new RemoteNotificationTap(alert.Key, Guid.NewGuid().ToString("N"));
                connections.RememberPhoneNotification(estate.Connection, tap, recent);
                if (alert.JournalOccurrence && savedCursor is not null)
                {
                    if (replay.Count == EventVocabulary.JournalCapacity)
                        throw new InvalidDataException("The notification stream did not advance its checkpoint.");
                    // Keep receipts for journal occurrences that may replay from the saved checkpoint.
                    connections.RememberPhoneNotificationReplay(estate.Connection, savedCursor, receipt, replay.Count == 0);
                    replay.Add((alert.Key, alert.Occurrence));
                }
                presenter!.Show(tap);
            }

            async Task FollowPhoneAllowanceAsync()
            {
                await Task.Yield();
                try
                {
                    while (IsCurrentWatch() && pending.Count > 0)
                    {
                        DateTimeOffset now = clock.GetUtcNow();
                        TimeSpan delay = pending.Select(alert => IsBreakthrough(alert.Category)).Distinct()
                            .Min(breakthrough => TimeUntilPhoneAlertSlot(now, breakthrough));
                        if (delay > TimeSpan.Zero)
                        {
                            await WaitForPhoneAllowanceAsync(delay).ConfigureAwait(true);
                            continue;
                        }

                        var readyReminders = pending.Where(alert => alert.Reminder is not null &&
                            TimeUntilPhoneAlertSlot(now, IsBreakthrough(alert.Category)) <= TimeSpan.Zero).ToHashSet();
                        if (readyReminders.Count > 0)
                        {
                            // A reminder may be settled, acknowledged or withdrawn while waiting for a slot.
                            AttentionResponse attention;
                            try
                            {
                                attention = await api.AttentionGetAsync(estate.Connection.Principal, cancellationToken).ConfigureAwait(true);
                            }
                            catch (Exception exception) when (IsTransientQueuedRecheck(exception))
                            {
                                await WaitForPhoneAllowanceAsync(QueuedRecheckDelay).ConfigureAwait(true);
                                continue;
                            }
                            if (!IsCurrentWatch()) return;
                            if (attention.Principal != estate.Connection.Principal || string.IsNullOrEmpty(attention.EventsCursor))
                                throw new InvalidOperationException("No checked reminder state was returned.");
                            var current = attention.Items.Where(item => item.AcknowledgedAt is null && item.Reminder is { Deliverable: true })
                                .Select(item => (item.Reminder!.EventKey, item.Reminder.Occurrence)).ToHashSet();
                            foreach (RemotePendingPhoneAlert alert in readyReminders)
                            {
                                if (current.Contains((alert.Key, alert.Occurrence))) continue;
                                if (pending.Remove(alert)) RemoveReminderRow(alert.Key);
                            }
                            now = clock.GetUtcNow();
                        }

                        foreach (RemotePendingPhoneAlert alert in pending.OrderByDescending(item => item.Reminder?.Kind == "reminder-missed").ToArray())
                        {
                            if (!IsCurrentWatch()) return;
                            if (alert.Reminder is not null && !readyReminders.Contains(alert)) continue;
                            bool breakthrough = IsBreakthrough(alert.Category);
                            if (TimeUntilPhoneAlertSlot(now, breakthrough) > TimeSpan.Zero) continue;
                            if (alert.Reminder is null)
                            {
                                bool current;
                                try
                                {
                                    current = await connections.PhoneNotificationIsCurrentAsync(api, estate.Connection, alert.Key,
                                        alert.Occurrence, cancellationToken).ConfigureAwait(true);
                                }
                                catch (Exception exception) when (IsTransientQueuedRecheck(exception))
                                {
                                    await WaitForPhoneAllowanceAsync(QueuedRecheckDelay).ConfigureAwait(true);
                                    break;
                                }
                                if (!IsCurrentWatch()) return;
                                if (!pending.Contains(alert)) continue;
                                if (!current)
                                {
                                    pending.Remove(alert);
                                    Notifications = Notifications.Where(item => item.Key != alert.Key || item.Occurrence != alert.Occurrence).ToArray();
                                    if (SelectedNotification is { } selected && selected.Key == alert.Key && selected.Occurrence == alert.Occurrence)
                                        SelectedNotification = null;
                                    continue;
                                }

                                now = clock.GetUtcNow();
                                breakthrough = IsBreakthrough(alert.Category);
                                if (TimeUntilPhoneAlertSlot(now, breakthrough) > TimeSpan.Zero) continue;
                            }
                            if (ClaimReminder(alert)) PostPhoneAlert(alert, now, breakthrough);
                            pending.Remove(alert);
                        }

                        if (IsCurrentWatch() && pendingSaved) SavePending();
                    }
                }
                catch (Exception exception)
                {
                    if (IsCurrentWatch())
                    {
                        ReportFailure(exception);
                        watch.Cancel();
                    }
                }
            }

            async Task WaitForPhoneAllowanceAsync(TimeSpan delay)
            {
                using var wake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                allowanceDelay = wake;
                try { await Task.Delay(delay, clock, wake.Token).ConfigureAwait(true); }
                catch (OperationCanceledException) when (wake.IsCancellationRequested) { }
                finally { allowanceDelay = null; }
            }

            bool IsBreakthrough(string category)
            {
                IReadOnlyList<string> categories = estate.Observation?.Communication.QuietHours?.Breakthrough ?? AvailabilityRules.DefaultBreakthrough;
                return categories.Contains(category, StringComparer.Ordinal);
            }

            TimeSpan TimeUntilPhoneAlertSlot(DateTimeOffset now, bool breakthrough)
            {
                List<DateTimeOffset> alerts = breakthrough ? breakthroughAlerts : ordinaryAlerts;
                int limit = breakthrough ? EventVocabulary.RemoteBreakthroughNoticesPerWindow : EventVocabulary.RemoteNoticesPerWindow;
                ClampFutureAlerts(estate.Connection, alerts, now, breakthrough);
                alerts.RemoveAll(at => now - at >= EventVocabulary.RemoteNoticeWindow);
                return alerts.Count < limit ? TimeSpan.Zero : EventVocabulary.RemoteNoticeWindow - (now - alerts.Min());
            }

        }
        catch (Exception exception)
        {
            if (IsCurrentWatch()) ReportFailure(exception);
        }
        finally
        {
            if (notificationWatch == watch)
            {
                notificationWatch = null;
                observeActiveAllowance = null;
            }
            watch.Cancel();
            if (followAllowance is not null) await followAllowance.ConfigureAwait(true);
            watch.Dispose();
            ReleaseNotificationClient(api);
        }

        bool IsCurrentWatch() => notificationWatch == watch && Selected == estate && !cancellationToken.IsCancellationRequested;

        void ReportFailure(Exception exception)
        {
            presenter?.ObserveNotificationStream(RemoteNotificationStreamState.Failed);
            ClearNotifications();
            ReportDelivery(exception switch
            {
                NotSupportedException => "This runtime does not serve Remote notifications.",
                ClientRefusedException refusal => refusal.Message,
                _ => "Notification delivery is unavailable. Refresh to check current access.",
            });
            NotificationFeedFailed?.Invoke(NotificationFeedMessage);
        }

        void ReportDelivery(string message) => NotificationMessage = historyReset
            ? ReplayHistoryResetMessage + " " + message : message;
    }

    private static bool IsTransientQueuedRecheck(Exception exception) => exception switch
    {
        ClientRefusedException or HttpRequestException { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized
            or HttpStatusCode.Forbidden or HttpStatusCode.NotFound } => false,
        HttpRequestException or IOException or ClientTimeoutException => true,
        _ => false,
    };

    private static string FollowingNotifications(string? path) => path switch
    {
        "local-network" => "Following notifications over the local network.",
        "relay" => "Following notifications over the relay.",
        _ => "Following notifications.",
    };

    private void SuspendNotifications()
    {
        StopNotifications();
        ClearNotifications();
        NotificationMessage = "Notifications pause until this account has a current connection.";
    }

    private void ClearNotifications()
    {
        presenter?.Clear();
        Notifications = [];
        SelectedNotification = null;
    }

    private int? noticePreferencesOrigin;

    internal bool NoticeAttentionOpen => noticePreferencesOrigin is not null;
    internal event EventHandler? PhoneNoticeAttentionOpened;

    private bool BackToNoticePreferences()
    {
        if (SelectedArea != AttentionArea || noticePreferencesOrigin is not int origin) return false;
        noticePreferencesOrigin = null;
        SelectedArea = PreferencesArea;
        preferencesReturnArea = origin;
        Raise(nameof(AreaAfterBack));
        return true;
    }

    internal void OpenPhoneNotification(RemoteNotificationTap tap) => Command(() => OpenPhoneNotificationAsync(tap), () => !Busy).Execute(null);

    internal Task OpenPhoneNotificationAsync(RemoteNotificationTap tap) => PhoneNotificationRecipient(tap, reportFailure: true) is { } recipient
        ? ReadNotificationAsync(recipient, tap.Key, fromPhone: true)
        : Task.CompletedTask;

    internal void YieldCutReviewToPhoneNotification(RemoteNotificationTap tap)
    {
        if (HasCutReview && PhoneNotificationRecipient(tap, reportFailure: false) is not null)
            CancelCutReview();
    }

    private RemoteEstate? PhoneNotificationRecipient(RemoteNotificationTap tap, bool reportFailure)
    {
        string key = tap.Key;
        if (!Guid.TryParseExact(tap.Id, "N", out _) || key.Length != 71 || !key.StartsWith("sha256:", StringComparison.Ordinal) ||
            !key.Skip(7).All(Uri.IsHexDigit))
            return null;

        try
        {
            RemoteEstate? recipient = Estates.FirstOrDefault(estate => connections.ReceivedPhoneNotification(estate.Connection, tap));
            if (recipient is null) return null;
            RemoteNotificationPreferences preferences = recipient == Selected
                ? notificationPreferences : connections.LoadNotificationPreferences(recipient.Connection);
            // A saved Private preference without categories, valid for earlier clients, delivers nothing.
            return DeliveryRequested(preferences) ? recipient : null;
        }
        catch (Exception exception) when (StorageFailure(exception))
        {
            if (reportFailure) NotificationOpenMessage = "This phone could not check which account received the notice.";
            return null;
        }
    }

    private Task OpenNotificationAsync() => Selected is { } estate && SelectedNotification is { } notice && Notifications.Contains(notice)
        ? ReadNotificationAsync(estate, notice.Key, fromPhone: false)
        : Task.CompletedTask;

    private async Task ReadNotificationAsync(RemoteEstate estate, string key, bool fromPhone)
    {
        string? problem;
        Busy = true;
        try
        {
            Selected = estate;
            NotificationOpenMessage = string.Empty;
            problem = await ReadNotificationProblemAsync(estate, key).ConfigureAwait(true);
        }
        catch (Exception exception) when (DecisionFailure(exception) || exception is NotSupportedException)
        {
            problem = "The notice could not be checked. Refresh this estate before relying on it.";
        }
        finally { Busy = false; }

        if (Selected != estate) return;
        if (fromPhone)
        {
            // End the previous route before refreshing so a review cannot reopen over the checked result.
            DiscardApprovalPreferencesOrigin();
            noticePreferencesOrigin = null;
            SelectedArea = AttentionArea;
            CancelCutReview();
            SetDecision(null);
            SetPolicyDetail(null);
            SetIntervention(null);
            SetHandoff(null);
            RestorePendingHandoffMessage();
            Pairing = false;
        }
        if (problem is null)
        {
            await RefreshAsync().ConfigureAwait(true);
            if (Selected != estate) return;
            if (!estate.Current) problem = "The notice was checked, but current Attention could not be read. Refresh this estate.";
            else if (!fromPhone)
            {
                if (SelectedArea == PreferencesArea) noticePreferencesOrigin = preferencesReturnArea;
                SelectedArea = AttentionArea;
            }
        }
        NotificationOpenMessage = problem ?? "Event retrieved under current access.";
        if (fromPhone || problem is null) DetailMessage = NotificationOpenMessage;
        if (fromPhone) PhoneNoticeAttentionOpened?.Invoke(this, EventArgs.Empty);
    }

    private async Task<string?> ReadNotificationProblemAsync(RemoteEstate estate, string key)
    {
        const string unavailable = "This notice is no longer available. Refresh Attention for current state.";
        IEstateApi api = estate.Client ?? OpenClient(estate);
        EventEnvelope? item = await api.EventGetAsync(key, estate.Connection.Principal).ConfigureAwait(true);
        if (Selected != estate) return unavailable;
        if (item is not null && (item.To != estate.Connection.Principal || item.Key != key ||
            item.Category is not string category || !notificationPreferences.Categories.Contains(category, StringComparer.Ordinal)))
            return unavailable;

        if (item is null or { Kind: "due" })
        {
            // A reminder can still be checked in current attention after its journal entry expires.
            AttentionResponse attention = await api.AttentionGetAsync(estate.Connection.Principal).ConfigureAwait(true);
            if (Selected != estate || attention.Principal != estate.Connection.Principal || !attention.Items.Any(notice =>
                notice.Reminder is { } reminder && reminder.EventKey == key &&
                notificationPreferences.Categories.Contains(ReminderCategory(reminder), StringComparer.Ordinal)))
                return unavailable;
        }
        else if (item.Subject.Hash is not null)
        {
            RecordResponse? record = await api.RecordAsync(item.Subject.Id).ConfigureAwait(true);
            if (record is null || record.Hash != item.Subject.Hash || record.Type != item.Subject.Type || !record.Current)
                return "This notice refers to an earlier or unavailable observation. Refresh Attention for current state.";
        }

        return null;
    }

    private static string ReminderCategory(WindowReminder reminder) => reminder.Kind == "reminder-missed" ? "blocked" : "information";

    private void ReviewSignOut()
    {
        SignOutMessage = string.Empty;
        int unresolved = 0;
        bool incomplete = false;
        foreach (RemoteEstate estate in Estates)
        {
            try { unresolved += connections.LoadDecisions(estate.Connection).Count(d => d.Attempted && d.State is not ("completed" or "rejected")); }
            catch (Exception exception) when (StorageFailure(exception)) { incomplete = true; }
        }

        string state = Estates.Count == 0 ? "This phone has no readable pairing to check for outstanding submissions." :
            incomplete ? "Some original submissions could not be read on this phone." :
            $"This phone found {unresolved} decision submission(s) whose outcomes are unresolved while reading its paired accounts.";
        AccessMessage = state + " Signing out clears all pairings, request and presence keys, cached views, drafts and notification data on this phone. Remote work continues, and outstanding requests and estate history remain available on the runtime. Device admissions remain until an administrator revokes them.";
        ConfirmSignOut = false;
    }

    /// <summary>Whether the consequences of signing out have been reviewed on this account.</summary>
    public bool SignOutReviewed => !string.IsNullOrEmpty(AccessMessage);

    private async Task SignOutAsync()
    {
        SignOutMessage = string.Empty;
        Busy = true;
        StopNotifications();
        ClearNotifications();
        try
        {
            if (notificationTask is not null) await notificationTask.ConfigureAwait(true);
            connections.SignOut();
            foreach (RemoteEstate estate in Estates) SetClient(estate, null);
            Selected = null;
            Estates.Clear();
            AccessMessage = string.Empty;
            ConfirmSignOut = false;
            Code = Address = string.Empty;
            DeviceName = "Remote";
            PairingMessage = "Signed out of this phone. Pair with a new code to establish access. Remote work, outstanding requests and estate history remain on the runtime. Device admissions remain until an administrator revokes them.";
            Pairing = true;
        }
        catch (Exception exception) when (DecisionFailure(exception))
        {
            SignOutMessage = "Sign-out could not finish. Retry before sharing the phone. Any outstanding work or requests remain on the estate.";
        }
        finally { Busy = false; }
    }
}
