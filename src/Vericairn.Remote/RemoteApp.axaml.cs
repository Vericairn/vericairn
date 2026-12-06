// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace Vericairn.Remote;

/// <summary>The phone application: one view, a client of the runtimes this phone is paired with; never a host of a runtime.</summary>
public partial class RemoteApp : Application
{
    /// <summary>The phone's connections, which the platform head supplies before the application starts: its storage and key store.</summary>
    public static Func<IRemoteConnections>? Connections { get; set; }

    /// <summary>The phone's native notification surface.</summary>
    public static IRemoteNotificationPresenter? NotificationPresenter { get; set; }

    private static volatile WeakReference<RemoteViewModel>? activeModel;
    private static RemoteNotificationTap? pendingNotification;

    /// <summary>Queues a native tap for a checked read by the account that received the alert.</summary>
    public static void OpenNotification(RemoteNotificationTap tap)
    {
        Interlocked.Exchange(ref pendingNotification, tap);
        if (activeModel is not null) Dispatcher.UIThread.Post(OpenPendingNotification);
    }

    /// <summary>Rechecks local notification allowances when the system clock changes.</summary>
    public static void ObservePhoneClockChange()
    {
        if (activeModel is not null)
            Dispatcher.UIThread.Post(() =>
            {
                if (activeModel?.TryGetTarget(out RemoteViewModel? model) == true)
                    model.ObserveNotificationClockChange();
            });
    }

    /// <summary>Refreshes the selected estate when the phone activity opens or returns to the foreground.</summary>
    public static void ResumeConnection() => Dispatcher.UIThread.Post(() =>
    {
        if (activeModel?.TryGetTarget(out RemoteViewModel? model) == true)
            model.ResumeConnection();
    });

    private static void OpenPendingNotification()
    {
        if (activeModel?.TryGetTarget(out RemoteViewModel? model) != true || model is null) return;
        if (model.Busy)
        {
            // Confirmation can wait indefinitely. Cancel it for an admitted receipt, then let
            // the signing command finish retaining its draft before the checked read starts.
            if (model.HasCutReview && Volatile.Read(ref pendingNotification) is { } waiting)
                model.YieldCutReviewToPhoneNotification(waiting);
            return;
        }
        if (Interlocked.Exchange(ref pendingNotification, null) is RemoteNotificationTap tap) model.OpenPhoneNotification(tap);
    }

    private static double textScale = 1;

    /// <summary>Applies the system text-size setting at launch or when it changes while Remote is open.</summary>
    public static void SetPlatformTextScale(double scale)
    {
        textScale = scale;
        if (Current is RemoteApp app)
            ApplyTextScale(app.Resources, scale);
    }

    /// <summary>The platform's native announcement when its Avalonia accessibility bridge does not announce live regions.</summary>
    public static Action<string>? AnnounceSigningStatus { get; set; }

    /// <summary>Moves native screen-reader focus to a screen heading or to the returning navigation control.</summary>
    public static Action<Control>? FocusAccessibilityElement { get; set; }

    /// <summary>Closes any native choice sheet before checked navigation replaces its origin.</summary>
    public static Action? DismissNativePicker { get; set; }

    /// <summary>Scales Remote's text sizes, kept within what its layouts were checked at (0.8 to 3 times the default).</summary>
    public static void ApplyTextScale(IResourceDictionary resources, double scale)
    {
        ArgumentNullException.ThrowIfNull(resources);
        double clamped = double.IsFinite(scale) ? Math.Clamp(scale, 0.8, 3) : 1;
        resources["ControlContentThemeFontSize"] = 16 * clamped;
        resources["RemoteSmallFontSize"] = 14 * clamped;
        resources["RemoteHeadingFontSize"] = 20 * clamped;
        resources["RemoteTitleFontSize"] = 27.5 * clamped;
        resources["RemoteBodyLineHeight"] = 23.2 * clamped;
        resources["RemoteSmallLineHeight"] = 20.3 * clamped;
        resources["RemoteHeadingLineHeight"] = 25 * clamped;
        resources["RemoteTitleLineHeight"] = 31.35 * clamped;
    }

    /// <inheritdoc />
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    internal static void TrackPhoneModel(RemoteViewModel model)
    {
        activeModel = new(model);
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(RemoteViewModel.Selected) && !model.Busy)
                Dispatcher.UIThread.Post(() => model.RefreshCommand.Execute(null));
            if ((args.PropertyName == nameof(RemoteViewModel.Busy) && !model.Busy ||
                args.PropertyName == nameof(RemoteViewModel.HasCutReview) && model.HasCutReview) &&
                Volatile.Read(ref pendingNotification) is not null)
                Dispatcher.UIThread.Post(OpenPendingNotification);
        };
        Dispatcher.UIThread.Post(OpenPendingNotification);
    }

    /// <inheritdoc />
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is ISingleViewApplicationLifetime single)
        {
            IRemoteConnections connections = (Connections ?? throw new InvalidOperationException("The platform head supplies the phone's connections."))();
            ApplyTextScale(Resources, textScale);
            var model = new RemoteViewModel(connections, presenter: NotificationPresenter);
            TrackPhoneModel(model);
            single.MainView = new RemoteView { DataContext = model };

            // Android uses the activity's start callback, including its first launch.
            if (!OperatingSystem.IsAndroid() && TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
            {
                activatable.Activated += (_, args) =>
                {
                    if (args.Kind == ActivationKind.Background)
                        ResumeConnection();
                };
            }

            // Opening refreshes the selected estate before anything is relied on; a restored screen restores no permission.
            if (!OperatingSystem.IsAndroid()) ResumeConnection();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
