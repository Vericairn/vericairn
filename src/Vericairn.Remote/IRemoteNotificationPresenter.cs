// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Remote;

/// <summary>The native notification surface supplied by a phone. Only opaque identifiers cross this boundary.</summary>
public interface IRemoteNotificationPresenter
{
    /// <summary>Whether this platform currently allows Remote to post an alert.</summary>
    bool CanShow => true;

    /// <summary>Requests permission after a person enables delivery.</summary>
    void RequestPermission();

    /// <summary>Checks for a first permission request at launch for an already opted-in account.</summary>
    void RequestPermissionOnLaunch() { }

    /// <summary>Posts a content-free local alert with a tap target for the event.</summary>
    void Show(RemoteNotificationTap tap);

    /// <summary>Clears this app's system alerts before changing the selected account.</summary>
    void Clear();
}
