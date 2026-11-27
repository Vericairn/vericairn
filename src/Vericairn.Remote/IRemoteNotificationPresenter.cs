// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Remote;

/// <summary>The native notification surface supplied by a phone. Only the opaque key crosses this boundary.</summary>
public interface IRemoteNotificationPresenter
{
    /// <summary>Requests permission after a person enables delivery.</summary>
    void RequestPermission();

    /// <summary>Posts a content-free local alert with a tap target for the key.</summary>
    void Show(string key);

    /// <summary>Clears this app's system alerts before changing the selected account.</summary>
    void Clear();
}
