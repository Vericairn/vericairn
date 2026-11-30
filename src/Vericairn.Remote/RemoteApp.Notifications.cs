// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Threading;

namespace Vericairn.Remote;

public partial class RemoteApp
{
    /// <summary>Starts or pauses the paired notification stream as the platform brings Remote into view or stops it.</summary>
    public static void SetNotificationForeground(bool foreground) => Dispatcher.UIThread.Post(() =>
    {
        if (activeModel?.TryGetTarget(out RemoteViewModel? model) == true)
            model.SetNotificationForeground(foreground);
    });

    /// <summary>Rechecks notification permission after the system dialog or phone settings change.</summary>
    public static void NotificationPermissionChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (activeModel?.TryGetTarget(out RemoteViewModel? model) == true)
            model.NotificationPermissionChanged();
    });
}
