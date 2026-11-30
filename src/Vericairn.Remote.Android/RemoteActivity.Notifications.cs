// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Remote.Android;

public sealed partial class RemoteActivity
{
    /// <inheritdoc />
    protected override void OnResume()
    {
        base.OnResume();
        AndroidNotifications.RegisterChannel();
        RemoteApp.SetNotificationForeground(true);
    }

    /// <inheritdoc />
    protected override void OnStop()
    {
        RemoteApp.SetNotificationForeground(false);
        base.OnStop();
    }
}
