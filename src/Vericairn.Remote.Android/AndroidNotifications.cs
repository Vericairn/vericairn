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
    private const string EventKey = "vericairn.remote.event";
    private const string TapId = "vericairn.remote.tap";
    internal static WeakReference<RemoteActivity>? Activity { get; set; }

    private static Context Context => global::Android.App.Application.Context;
    private static NotificationManager Manager => (NotificationManager)Context.GetSystemService(Context.NotificationService)!;

    public void RequestPermission()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33) &&
            Context.CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) != Permission.Granted &&
            Activity?.TryGetTarget(out RemoteActivity? activity) == true)
            activity.RequestPermissions([global::Android.Manifest.Permission.PostNotifications], 100);
    }

    public void Show(RemoteNotificationTap target)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33) &&
            Context.CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) != Permission.Granted) return;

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
