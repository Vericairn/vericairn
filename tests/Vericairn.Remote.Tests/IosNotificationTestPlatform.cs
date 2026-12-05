// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Remote.iOS;

// The permission presenter is the iOS implementation. These callbacks replace only UserNotifications and app dispatch.
internal sealed partial class IosNotifications
{
    private readonly Queue<Action<bool, bool>> settingsReads = new();
    internal Action? FinishAuthorization { get; private set; }
    internal Action? PermissionChanged { get; set; }

    private void RequestSystemPermission(Action finished) => FinishAuthorization = finished;
    private void ReadSystemPermission(Action<bool, bool> finished) => settingsReads.Enqueue(finished);
    private void NotifyPermissionChanged() => PermissionChanged?.Invoke();

    internal void ReplyToSettingsRead(bool determined, bool canShow) => settingsReads.Dequeue()(determined, canShow);

    public void Show(RemoteNotificationTap tap) { }
    public void Clear() { }
}
