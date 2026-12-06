// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Threading;

namespace Vericairn.Remote.iOS;

internal sealed partial class IosNotifications : IRemoteNotificationPresenter
{
    private int permissionRead;
    private bool permissionChecked;
    private bool launchPermissionRequested;
    private bool authorizationRequestActive;

    public bool CanShow { get; private set; }
    public bool PermissionRequestPending { get; private set; }
    public string PermissionBlockedMessage => permissionChecked
        ? "Notifications are off. Allow notifications for Remote in iOS Settings to receive alerts."
        : "Checking this phone’s notification permission.";

    public void RequestPermissionOnLaunch()
    {
        if (!launchPermissionRequested) RequestPermission();
    }

    public void RequestPermission()
    {
        if (PermissionRequestPending) return;
        launchPermissionRequested = true;
        authorizationRequestActive = true;
        PermissionRequestPending = true;
        RequestSystemPermission(() => Dispatcher.UIThread.Post(() =>
        {
            authorizationRequestActive = false;
            RefreshPermission();
        }));
    }

    internal void RefreshPermission()
    {
        int read = ++permissionRead;
        ReadSystemPermission((determined, canShow) => Dispatcher.UIThread.Post(() =>
        {
            if (read != permissionRead) return;
            permissionChecked = determined;
            CanShow = canShow;
            if (!authorizationRequestActive) PermissionRequestPending = false;
            NotifyPermissionChanged();
        }));
    }
}
