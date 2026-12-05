// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Remote;

/// <summary>The native notification surface supplied by a phone. No record contents cross this boundary.</summary>
public interface IRemoteNotificationPresenter
{
    /// <summary>Whether this platform currently allows Remote to post an alert.</summary>
    bool CanShow => true;

    /// <summary>Whether the system is still waiting for the person to answer a permission prompt.</summary>
    bool PermissionRequestPending => false;

    /// <summary>Explains the platform's permission state while it prevents posting an alert.</summary>
    string PermissionBlockedMessage => "Notifications are off. Allow notifications for Remote in your phone's settings to receive alerts.";

    /// <summary>Requests permission after a person enables delivery.</summary>
    void RequestPermission();

    /// <summary>Checks for a first permission request at launch for an already opted-in account.</summary>
    void RequestPermissionOnLaunch() { }

    /// <summary>Posts a content-free local alert with a tap target for the event.</summary>
    void Show(RemoteNotificationTap tap);

    /// <summary>Clears this app's system alerts before changing the selected account.</summary>
    void Clear();

    /// <summary>Reports the saved delivery setting and category count without identifying the account.</summary>
    void ObserveNotificationPreferences(bool optedIn, int categoryCount) { }

    /// <summary>Reports stream activity with only the recognized category of an authorized event.</summary>
    void ObserveNotificationStream(RemoteNotificationStreamState state, string? eventCategory = null) { }

    /// <summary>Reports the transport state, attempt and reason category. Can be called from the transport thread.</summary>
    void ObserveNotificationConnection(RemoteNotificationStreamState state, int attempt, string reason) => ObserveNotificationStream(state);
}

/// <summary>Content-free activity in Remote's event stream.</summary>
public enum RemoteNotificationStreamState
{
    /// <summary>Remote is opening the watch.</summary>
    Connecting,
    /// <summary>The transport opened the stream.</summary>
    Connected,
    /// <summary>Remote must read current state before reopening the watch.</summary>
    Reset,
    /// <summary>Remote received an event for its account in a selected category.</summary>
    EventReceived,
    /// <summary>Remote stopped watching.</summary>
    Stopped,
    /// <summary>The watch ended.</summary>
    Ended,
    /// <summary>The watch failed.</summary>
    Failed,
    /// <summary>An attempt ended or failed to open.</summary>
    Lost,
    /// <summary>The transport is opening another connection for the same watch.</summary>
    Retrying,
    /// <summary>The transport opened a replacement stream.</summary>
    Resumed,
}
