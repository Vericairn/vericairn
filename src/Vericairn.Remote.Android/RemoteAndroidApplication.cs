// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Android.App;
using Android.Content;
using Android.Content.Res;
using Android.OS;
using Android.Content.PM;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;

[assembly: UsesPermission(Android.Manifest.Permission.Internet)]
[assembly: UsesPermission(Android.Manifest.Permission.PostNotifications)]
// The presence key's prompt: a strong biometric or the device credential before each signature.
[assembly: UsesPermission(Android.Manifest.Permission.UseBiometric)]

namespace Vericairn.Remote.Android;

/// <summary>
/// Starts Remote with this device's storage and Android Keystore: a request store, and from Android 11 a presence store whose keys
/// need the owner's presence at every signature. Backup is off: a replacement phone pairs afresh rather than inheriting connections
/// from a backup, and Keystore keys never leave the device anyway.
/// </summary>
[Application(AllowBackup = false, Label = "Remote")]
public sealed class RemoteAndroidApplication : AvaloniaAndroidApplication<RemoteApp>
{
    /// <summary>Called by the Android runtime.</summary>
    public RemoteAndroidApplication(IntPtr javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
    }

    private readonly ClockChangeReceiver clockChangeReceiver = new();

    /// <inheritdoc />
    public override void OnCreate()
    {
        base.OnCreate();
        using var filter = new IntentFilter(Intent.ActionTimeChanged);
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            RegisterReceiver(clockChangeReceiver, filter, ReceiverFlags.NotExported);
        else
            RegisterReceiver(clockChangeReceiver, filter);
    }

    private sealed class ClockChangeReceiver : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent?.Action == Intent.ActionTimeChanged) RemoteApp.ObservePhoneClockChange();
        }
    }

    /// <inheritdoc />
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        RemoteApp.NotificationPresenter = new AndroidNotifications();
        RemoteApp.Connections = () => new LocalNetworkConnections(Home(), new AndroidKeystoreDeviceKeyStore(), PresenceKeys());
        // The system font size setting, as a scale of the default.
        RemoteApp.SetPlatformTextScale(Resources?.Configuration?.FontScale ?? 1);
        return base.CustomizeAppBuilder(builder);
    }

    /// <summary>The presence key's store: Android Keystore with per-use authentication, from Android 11. Earlier versions have none and sign no decision.</summary>
    private static AndroidKeystoreDeviceKeyStore? PresenceKeys() => OperatingSystem.IsAndroidVersionAtLeast(30) ? new AndroidKeystoreDeviceKeyStore(presence: true) : null;

    private static string Home()
    {
        string home = Path.Combine(global::Android.App.Application.Context.FilesDir!.AbsolutePath, "vericairn");
        Directory.CreateDirectory(home);
        return home;
    }
}

/// <summary>Remote's one activity.</summary>
[Activity(Label = "Remote", MainLauncher = true, Theme = "@style/Theme.AppCompat.DayNight.NoActionBar",
    WindowSoftInputMode = global::Android.Views.SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode | ConfigChanges.FontScale)]
public sealed partial class RemoteActivity : AvaloniaMainActivity
{
    /// <inheritdoc />
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var activity = new WeakReference<RemoteActivity>(this);
        AndroidNotifications.Activity = activity;
        RemoteApp.FocusAccessibilityElement = FocusAccessibilityElement;
        RemoteApp.AnnounceSigningStatus = status =>
        {
            if (!activity.TryGetTarget(out RemoteActivity? current)) return;
            // Avalonia's Android bridge does not deliver live-region events for status text.
#pragma warning disable CA1422 // Use Android's announcement event until virtual text nodes support live regions.
            current.Window?.DecorView?.AnnounceForAccessibility(status);
#pragma warning restore CA1422
        };
    }

    /// <inheritdoc />
    public override void OnConfigurationChanged(Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        RemoteApp.SetPlatformTextScale(newConfig.FontScale);
    }
}

/// <summary>The app's private destination for its immutable notification pending intent.</summary>
[Activity(Exported = false, NoHistory = true, ExcludeFromRecents = true, Theme = "@android:style/Theme.NoDisplay")]
public sealed class RemoteNotificationActivity : Activity
{
    /// <inheritdoc />
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        AndroidNotifications.Open(Intent);
        using var main = new Intent(this, typeof(RemoteActivity));
        main.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        StartActivity(main);
        Finish();
    }
}
