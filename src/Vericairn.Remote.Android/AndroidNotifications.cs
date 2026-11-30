// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Android.App;
using Android.Content;
using Android.Content.PM;

namespace Vericairn.Remote.Android;

internal sealed class AndroidNotifications : IRemoteNotificationPresenter
{
    private const string Channel = "remote-attention";
    private const int Notification = 1;
    internal const int PermissionRequest = 100;
    private const string PermissionAsked = "notification-permission-asked";
    private const string EventKey = "vericairn.remote.event";
    private const string TapId = "vericairn.remote.tap";
    internal static WeakReference<RemoteActivity>? Activity { get; set; }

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

    public void RequestPermission() => RequestPermission(onlyFirstRequest: false);

    public void RequestPermissionOnLaunch() => RequestPermission(onlyFirstRequest: true);

    private static bool PermissionGranted => !OperatingSystem.IsAndroidVersionAtLeast(33) ||
        Context.CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) == Permission.Granted;

    private static void RequestPermission(bool onlyFirstRequest)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33) || PermissionGranted ||
            Activity is not { } reference || !reference.TryGetTarget(out RemoteActivity? activity)) return;

        using var preferences = activity.GetPreferences(FileCreationMode.Private);
        if (onlyFirstRequest && preferences?.GetBoolean(PermissionAsked, false) == true) return;
        using var editor = preferences?.Edit();
        editor?.PutBoolean(PermissionAsked, true)?.Apply();
        activity.RequestPermissions([global::Android.Manifest.Permission.PostNotifications], PermissionRequest);
    }

    public void Show(RemoteNotificationTap target)
    {
        if (!CanShow) return;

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
