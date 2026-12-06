// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Threading;

namespace Vericairn.Remote;

public partial class RemoteApp
{
    /// <summary>
    /// Starts or pauses the paired notification stream as the platform brings Remote into view or stops it. Stopping is an actual
    /// background transition, so it discards any presence signature in flight at once, before the stream pauses.
    /// </summary>
    public static void SetNotificationForeground(bool foreground)
    {
        if (!foreground) ObserveAppBackground();
        Dispatcher.UIThread.Post(() =>
        {
            if (activeModel?.TryGetTarget(out RemoteViewModel? model) == true)
                model.SetNotificationForeground(foreground);
        });
    }

    /// <summary>
    /// Records that the operating system moved Remote to the background. Any presence signature still in flight is discarded and
    /// never sent, even if Remote returns before it completes. The app's own native presence prompt is not a background transition.
    /// </summary>
    public static void ObserveAppBackground()
    {
        if (activeModel?.TryGetTarget(out RemoteViewModel? model) == true)
            model.ObserveAppBackground();
    }

    /// <summary>Rechecks notification permission after the system dialog or phone settings change.</summary>
    public static void NotificationPermissionChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (activeModel?.TryGetTarget(out RemoteViewModel? model) == true)
            model.NotificationPermissionChanged();
    });
}
