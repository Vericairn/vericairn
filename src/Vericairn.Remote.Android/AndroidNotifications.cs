// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Util;
using Vericairn.Protocol;

namespace Vericairn.Remote.Android;

internal sealed class AndroidNotifications : IRemoteNotificationPresenter
{
    private const string DiagnosticTag = "VericairnRemote";
    private const string Channel = "remote-attention";
    private const int Notification = 1;
    internal const int PermissionRequest = 100;
    private const string PermissionAsked = "notification-permission-asked";
    private const string EventKey = "vericairn.remote.event";
    private const string TapId = "vericairn.remote.tap";
    private static bool permissionRequestPending;
    internal static WeakReference<RemoteActivity>? Activity { get; set; }

    public bool PermissionRequestPending => permissionRequestPending;

    private static Context Context => global::Android.App.Application.Context;
    private static NotificationManager Manager => (NotificationManager)Context.GetSystemService(Context.NotificationService)!;

    public bool CanShow
    {
        get
        {
            if (!PermissionGranted || !Manager.AreNotificationsEnabled()) return false;
            using NotificationChannel? channel = Manager.GetNotificationChannel(Channel);
            return channel is not null && channel.Importance != NotificationImportance.None;
        }
    }

    public string PermissionBlockedMessage => "Notifications are off. Allow notifications for Remote in Android Settings to receive alerts.";

    public void RequestPermission() => RequestPermission(onlyFirstRequest: false);

    public void RequestPermissionOnLaunch() => RequestPermission(onlyFirstRequest: true);

    private static bool PermissionGranted => !OperatingSystem.IsAndroidVersionAtLeast(33) ||
        Context.CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) == Permission.Granted;

    private static void RequestPermission(bool onlyFirstRequest)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33) || PermissionGranted || permissionRequestPending ||
            Activity is not { } reference || !reference.TryGetTarget(out RemoteActivity? activity)) return;

        using var preferences = activity.GetPreferences(FileCreationMode.Private);
        if (onlyFirstRequest && preferences?.GetBoolean(PermissionAsked, false) == true) return;
        using var editor = preferences?.Edit();
        editor?.PutBoolean(PermissionAsked, true)?.Apply();
        Log.Info(DiagnosticTag, "permission=requested");
        permissionRequestPending = true;
        activity.RequestPermissions([global::Android.Manifest.Permission.PostNotifications], PermissionRequest);
    }

    internal static void CompletePermissionRequest()
    {
        permissionRequestPending = false;
        RemoteApp.NotificationPermissionChanged();
    }

    public void ObserveNotificationPreferences(bool optedIn, int categoryCount)
    {
        string permission = !OperatingSystem.IsAndroidVersionAtLeast(33) ? "not-required" :
            PermissionGranted ? "granted" : "denied";
        bool appEnabled = Manager.AreNotificationsEnabled();
        using NotificationChannel? channel = Manager.GetNotificationChannel(Channel);
        bool channelEnabled = channel is not null && channel.Importance != NotificationImportance.None;
        Log.Info(DiagnosticTag, $"optedIn={optedIn} categories={categoryCount} permission={permission} " +
            $"appEnabled={appEnabled} channelExists={channel is not null} channelEnabled={channelEnabled}");
    }

    public void ObserveNotificationStream(RemoteNotificationStreamState state, string? eventCategory)
    {
        if (state == RemoteNotificationStreamState.EventReceived)
        {
            // The category is the only event field admitted to logcat.
            Log.Info(DiagnosticTag, eventCategory is not null && EventVocabulary.Categories.Contains(eventCategory) ?
                $"lastEvent={eventCategory}" : "lastEvent=unknown");
        }
        else
        {
            Log.Info(DiagnosticTag, $"watch={state.ToString().ToLowerInvariant()}");
        }
    }

    public void ObserveNotificationConnection(RemoteNotificationStreamState state, int attempt, string reason)
    {
        string category = reason is "initial" or "end-of-stream" or "timeout" or "refused" or "runtime-response" or
            "transport" or "unavailable" or "unsupported" or "invalid-frame" ? reason : "unexpected";
        Log.Info(DiagnosticTag, $"watch={state.ToString().ToLowerInvariant()} attempt={attempt} reason={category}");
    }

    public void Show(RemoteNotificationTap target)
    {
        if (!CanShow)
        {
            Log.Info(DiagnosticTag, "notification=blocked");
            return;
        }

        using var intent = new Intent(Context, typeof(RemoteNotificationActivity));
        intent.SetData(global::Android.Net.Uri.Parse("vericairn-notification:" + target.Id));
        intent.PutExtra(EventKey, target.Key);
        intent.PutExtra(TapId, target.Id);
        using PendingIntent? tap = PendingIntent.GetActivity(Context, Notification, intent, PendingIntentFlags.OneShot | PendingIntentFlags.Immutable);
        using var builder = new global::Android.App.Notification.Builder(Context, Channel);
        using global::Android.App.Notification alert = builder.SetSmallIcon(global::Android.Resource.Drawable.IcDialogInfo)
            .SetContentTitle("Vericairn").SetContentText("Vericairn has an update.")
            .SetContentIntent(tap).SetAutoCancel(true).Build();
        Manager.Notify(Notification, alert);
        Log.Info(DiagnosticTag, "notification=posted");
    }

    internal static void RegisterChannel()
    {
        using var channel = new NotificationChannel(Channel, "Vericairn attention", NotificationImportance.Default);
        Manager.CreateNotificationChannel(channel);
    }

    public void Clear() => Manager.Cancel(Notification);

    internal static void Open(Intent? intent)
    {
        if (intent?.GetStringExtra(EventKey) is string key && intent.GetStringExtra(TapId) is string id)
            RemoteApp.OpenNotification(new(key, id));
    }
}
