// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Sdk;

namespace Vericairn.Remote;

public sealed partial class RemoteViewModel
{
    private const int NoticeLimit = 32;
    private readonly IRemoteNotificationPresenter? presenter;
    private CancellationTokenSource? notificationWatch;
    private Task? notificationTask;
    private string? notificationCursor;
    private RemoteNotificationPreferences notificationPreferences = RemoteNotificationPreferences.Default;
    private IReadOnlyList<RemoteNotification> notifications = [];
    private IReadOnlyList<RemoteNotificationCategory> notificationCategories = [];
    private RemoteNotification? selectedNotification;
    private string notificationPrivacy = "Off";
    private string notificationMessage = string.Empty;
    private string accessMessage = string.Empty;
    private bool confirmSignOut;

    /// <summary>The notification privacy choices for the selected account.</summary>
    public static IReadOnlyList<string> NotificationPrivacyOptions => RemoteNotificationPreferences.PrivacyOptions;

    /// <summary>The device's privacy setting being edited.</summary>
    public string NotificationPrivacy { get => notificationPrivacy; set => Set(ref notificationPrivacy, value); }

    /// <summary>The device's categories being edited.</summary>
    public IReadOnlyList<RemoteNotificationCategory> NotificationCategories
    {
        get => notificationCategories;
        private set => Set(ref notificationCategories, value);
    }

    /// <summary>The private notifications for the current account.</summary>
    public IReadOnlyList<RemoteNotification> Notifications { get => notifications; private set => Set(ref notifications, value); }

    /// <summary>A notice selected for retrieval or local dismissal.</summary>
    public RemoteNotification? SelectedNotification
    {
        get => selectedNotification;
        set { if (Set(ref selectedNotification, value)) NotifyNotificationCommands(); }
    }

    /// <summary>What notification delivery or retrieval observed.</summary>
    public string NotificationMessage { get => notificationMessage; private set => Set(ref notificationMessage, value); }

    /// <summary>Device recovery and the sign-out outcome.</summary>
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

    /// <summary>Whether the user explicitly reviewed what leaves this phone on sign-out.</summary>
    public bool ConfirmSignOut
    {
        get => confirmSignOut;
        set { if (Set(ref confirmSignOut, value)) NotifyNotificationCommands(); }
    }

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
        SaveNotificationPreferencesCommand = Command(SaveNotificationPreferencesAsync, () => !Busy && Selected is not null);
        OpenNotificationCommand = Command(OpenNotificationAsync, () => !Busy && SelectedNotification is not null);
        DismissNotificationCommand = Command(() =>
        {
            Notifications = Notifications.Where(item => item != SelectedNotification).ToArray();
            SelectedNotification = null;
            return Task.CompletedTask;
        }, () => !Busy && SelectedNotification is not null);
        ReviewSignOutCommand = Command(() =>
        {
            ReviewSignOut();
            return Task.CompletedTask;
        }, () => !Busy && HasEstates);
        SignOutCommand = Command(SignOutAsync, () => !Busy && SignOutReviewed && ConfirmSignOut && HasEstates);
    }

    private void NotifyNotificationCommands()
    {
        SaveNotificationPreferencesCommand.NotifyCanExecuteChanged();
        OpenNotificationCommand.NotifyCanExecuteChanged();
        DismissNotificationCommand.NotifyCanExecuteChanged();
        ReviewSignOutCommand.NotifyCanExecuteChanged();
        SignOutCommand.NotifyCanExecuteChanged();
    }

    private void ChangeNotificationAccount()
    {
        StopNotifications();
        notificationCursor = null;
        ClearNotifications();
        NotificationMessage = string.Empty;
        AccessMessage = string.Empty;
        ConfirmSignOut = false;
        notificationPreferences = RemoteNotificationPreferences.Default;
        if (Selected is { } estate)
        {
            try { notificationPreferences = connections.LoadNotificationPreferences(estate.Connection); }
            catch (Exception exception) when (StorageFailure(exception))
            { NotificationMessage = "Notification preferences could not be read. Review and save them to start delivery."; }
        }

        NotificationPrivacy = notificationPreferences.Privacy;
        NotificationCategories = EventVocabulary.Categories.Select(category =>
            new RemoteNotificationCategory(category, notificationPreferences.Categories.Contains(category, StringComparer.Ordinal))).ToArray();
        NotifyNotificationCommands();
    }

    private Task SaveNotificationPreferencesAsync()
    {
        RemoteEstate estate = Selected!;
        var preferences = new RemoteNotificationPreferences(NotificationPrivacy,
            NotificationCategories.Where(category => category.Selected).Select(category => category.Category).ToArray());
        try { connections.SaveNotificationPreferences(estate.Connection, preferences); }
        catch (Exception exception) when (StorageFailure(exception) || exception is ArgumentException)
        {
            NotificationMessage = "Could not save the settings. The previous subscription is unchanged.";
            return Task.CompletedTask;
        }

        StopNotifications();
        notificationPreferences = preferences;
        notificationCursor = null;
        ClearNotifications();
        if (preferences.Privacy != "Off" && preferences.Categories.Count > 0) presenter?.RequestPermission();
        StartNotifications(estate, null);
        return Task.CompletedTask;
    }

    private void StartNotifications(RemoteEstate estate, AttentionResponse? observed)
    {
        if (notificationWatch is not null || !estate.Current || Selected != estate || Pairing) return;
        if (notificationPreferences.Privacy == "Off" || notificationPreferences.Categories.Count == 0)
        {
            NotificationMessage = "Notifications are off for this account.";
            return;
        }

        var watch = new CancellationTokenSource();
        notificationWatch = watch;
        notificationTask = FollowNotificationsAsync(estate, notificationPreferences, notificationCursor, observed, watch);
    }

    private void StopNotifications()
    {
        CancellationTokenSource? watch = notificationWatch;
        notificationWatch = null;
        watch?.Cancel();
    }

    private async Task FollowNotificationsAsync(RemoteEstate estate, RemoteNotificationPreferences preferences, string? cursor,
        AttentionResponse? observed, CancellationTokenSource watch)
    {
        // Let the caller install the task before a synchronously refused subscription completes.
        await Task.Yield();
        CancellationToken cancellationToken = watch.Token;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var order = new Queue<string>();
        try
        {
            if (cursor is null)
            {
                AttentionResponse attention = observed ?? await estate.Client!.AttentionGetAsync(estate.Connection.Principal, cancellationToken).ConfigureAwait(true);
                if (!IsCurrentWatch()) return;
                if (attention.Principal != estate.Connection.Principal) throw new InvalidOperationException("Notification attention belongs to another principal.");
                ShowReminders(attention);
                notificationCursor = cursor = attention.EventsCursor;
            }

            while (!cancellationToken.IsCancellationRequested)
            {
                bool reset = false;
                await foreach (EventStreamItem item in connections.WatchNotificationsAsync(estate.Connection, cursor, preferences.Categories, cancellationToken)
                    .ConfigureAwait(true))
                {
                    if (!IsCurrentWatch()) return;
                    NotificationMessage = "Following local-network notifications.";
                    notificationCursor = item.Cursor;
                    if (item.Reset)
                    {
                        NotificationMessage = "Notification history could not be resumed. Reading current attention.";
                        ClearNotifications();
                        AttentionResponse attention = await estate.Client!.AttentionGetAsync(estate.Connection.Principal, cancellationToken).ConfigureAwait(true);
                        if (!IsCurrentWatch()) return;
                        if (attention.Principal != estate.Connection.Principal || string.IsNullOrEmpty(attention.EventsCursor))
                            throw new InvalidOperationException("No current notification cursor was returned.");
                        ShowReminders(attention);
                        notificationCursor = cursor = attention.EventsCursor;
                        reset = true;
                        break;
                    }

                    if (item.Event is not { } notice || notice.To != estate.Connection.Principal ||
                        notice.Category is not { } category || !preferences.Categories.Contains(category, StringComparer.Ordinal) ||
                        !seen.Add(notice.Key)) continue;
                    order.Enqueue(notice.Key);
                    if (order.Count > 256) seen.Remove(order.Dequeue());

                    if (notice.Kind == "due")
                    {
                        // After an offline period, the journal may still hold an obsolete advance or superseded window. Read
                        // the recipient's current reminder before presenting it, independently of the event's retained envelope.
                        AttentionResponse attention = await estate.Client!.AttentionGetAsync(estate.Connection.Principal, cancellationToken).ConfigureAwait(true);
                        if (!IsCurrentWatch()) return;
                        if (attention.Principal == estate.Connection.Principal) ShowReminders(attention, notice.Key);
                        continue;
                    }

                    ShowNotification(notice.Key, category);
                }

                if (!reset) break;
            }

            if (notificationWatch == watch)
                NotificationMessage = "Notification delivery ended. Refresh this estate to reconnect.";
        }
        catch (Exception exception)
        {
            if (notificationWatch == watch && !cancellationToken.IsCancellationRequested)
            {
                ClearNotifications();
                NotificationMessage = exception is NotSupportedException
                    ? "This runtime does not serve Remote notifications."
                    : "Notification delivery is unavailable. Refresh to check current access.";
            }
        }
        finally
        {
            if (notificationWatch == watch) notificationWatch = null;
            watch.Dispose();
        }

        bool IsCurrentWatch() => notificationWatch == watch && Selected == estate && !cancellationToken.IsCancellationRequested;

        void ShowReminders(AttentionResponse attention, string? key = null)
        {
            foreach (AttentionNotice item in attention.Items.Where(item => item.AcknowledgedAt is null && item.Reminder is { Deliverable: true })
                .OrderBy(item => item.AsOf, StringComparer.Ordinal))
            {
                WindowReminder reminder = item.Reminder!;
                string category = reminder.Kind == "reminder-missed" ? "blocked" : "information";
                if ((key is null || reminder.EventKey == key) && preferences.Categories.Contains(category, StringComparer.Ordinal)
                    && connections.RememberReminder(estate.Connection, reminder.EventKey))
                    ShowNotification(reminder.EventKey, category);
            }
        }

        void ShowNotification(string key, string category)
        {
            string text = preferences.Privacy == "Show category" ? "Vericairn attention: " + category.Replace('-', ' ') : "Vericairn has an update.";
            Notifications = new[] { new RemoteNotification(key, text) }.Concat(Notifications).Take(NoticeLimit).ToArray();
            presenter?.Show(key);
        }
    }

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

    internal void OpenPhoneNotification(string key)
    {
        if (Selected is null || notificationPreferences.Privacy == "Off" || key.Length != 71 ||
            !key.StartsWith("sha256:", StringComparison.Ordinal) || !key.Skip(7).All(Uri.IsHexDigit))
            return;

        SelectedNotification = Notifications.FirstOrDefault(notice => notice.Key == key);
        Command(() => ReadNotificationAsync(key), () => !Busy).Execute(null);
    }

    private Task OpenNotificationAsync() => SelectedNotification is { } notice && Notifications.Contains(notice)
        ? ReadNotificationAsync(notice.Key)
        : Task.CompletedTask;

    private async Task ReadNotificationAsync(string key)
    {
        if (Selected is not { } estate) return;
        Busy = true;
        try
        {
            estate.Client ??= connections.Connect(estate.Connection);
            EventEnvelope? item = await estate.Client.EventGetAsync(key, estate.Connection.Principal).ConfigureAwait(true);
            if (Selected != estate) return;
            if (item is null or { Kind: "due" })
            {
                // The journal may have expired a reminder that is still present in the exact, checked attention view.
                AttentionResponse attention = await estate.Client.AttentionGetAsync(estate.Connection.Principal).ConfigureAwait(true);
                if (Selected != estate) return;
                if (attention.Principal != estate.Connection.Principal || !attention.Items.Any(notice => notice.Reminder is { } reminder &&
                    reminder.EventKey == key && notificationPreferences.Categories.Contains(reminder.Kind == "reminder-missed" ? "blocked" : "information", StringComparer.Ordinal)))
                {
                    NotificationMessage = "This notice is no longer available. Refresh Attention for current state.";
                    return;
                }
            }
            else if (item.To != estate.Connection.Principal || item.Key != key || item.Category is not string category ||
                !notificationPreferences.Categories.Contains(category, StringComparer.Ordinal))
            {
                NotificationMessage = "This notice is no longer available. Refresh Attention for current state.";
                return;
            }
            else if (item.Subject.Hash is not null)
            {
                RecordResponse? record = await estate.Client.RecordAsync(item.Subject.Id).ConfigureAwait(true);
                if (Selected != estate) return;
                if (record is null || record.Hash != item.Subject.Hash || record.Type != item.Subject.Type || !record.Current)
                {
                    NotificationMessage = "This notice refers to an earlier or unavailable observation. Refresh Attention for current state.";
                    return;
                }
            }

            NotificationMessage = "Event retrieved under current access.";
        }
        catch (Exception exception) when (DecisionFailure(exception) || exception is NotSupportedException)
        {
            if (Selected == estate) NotificationMessage = "The notice could not be checked. Refresh this estate before relying on it.";
            return;
        }
        finally { Busy = false; }

        if (Selected == estate)
        {
            await RefreshAsync().ConfigureAwait(true);
            if (Selected == estate && estate.Current) SelectedArea = 0;
        }
    }

    private void ReviewSignOut()
    {
        int unresolved = 0;
        bool incomplete = false;
        foreach (RemoteEstate estate in Estates)
        {
            try { unresolved += connections.LoadDecisions(estate.Connection).Count(d => d.Attempted && d.State is not ("completed" or "rejected")); }
            catch (Exception exception) when (StorageFailure(exception)) { incomplete = true; }
        }

        string state = incomplete ? "Some original submissions could not be read on this phone." :
            $"This phone holds {unresolved} decision submission(s) whose outcomes are unresolved.";
        AccessMessage = state + " Reconcile outstanding requests on the estate. Signing out clears local data, drafts and keys. Remote work continues. An administrator can revoke the old request and presence devices.";
        ConfirmSignOut = false;
    }

    /// <summary>Whether the consequences of signing out have been reviewed on this account.</summary>
    public bool SignOutReviewed => !string.IsNullOrEmpty(AccessMessage);

    private async Task SignOutAsync()
    {
        Busy = true;
        StopNotifications();
        ClearNotifications();
        try
        {
            if (notificationTask is not null) await notificationTask.ConfigureAwait(true);
            connections.SignOut();
            foreach (RemoteEstate estate in Estates) (estate.Client as IDisposable)?.Dispose();
            Selected = null;
            Estates.Clear();
            Code = Address = string.Empty;
            DeviceName = "Remote";
            PairingMessage = "Signed out of this phone. Pair with a new code to establish access. Runtime requests and estate history remain with the estate.";
            Pairing = true;
        }
        catch (Exception exception) when (DecisionFailure(exception))
        {
            AccessMessage = "Sign-out could not finish. Retry before sharing the phone. Any outstanding work or requests remain on the estate.";
        }
        finally { Busy = false; }
    }
}
