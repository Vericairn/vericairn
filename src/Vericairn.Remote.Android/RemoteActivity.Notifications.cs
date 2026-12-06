// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Android.Content.PM;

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
    /// <remarks>
    /// The system presence prompt is an overlay that leaves this activity started, so stopping is an actual background transition:
    /// it discards a presence signature in flight as well as pausing notifications.
    /// </remarks>
    protected override void OnStop()
    {
        RemoteApp.SetNotificationForeground(false);
        base.OnStop();
    }

    /// <inheritdoc />
    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == AndroidNotifications.PermissionRequest) AndroidNotifications.CompletePermissionRequest();
    }
}
