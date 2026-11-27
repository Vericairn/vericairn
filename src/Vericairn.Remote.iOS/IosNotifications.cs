// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Foundation;
using UserNotifications;

namespace Vericairn.Remote.iOS;

internal sealed class IosNotifications : UNUserNotificationCenterDelegate, IRemoteNotificationPresenter
{
    private const string Identifier = "vericairn-remote-attention";
    private const string EventKey = "vericairn.remote.event";
    private static UNUserNotificationCenter Center => UNUserNotificationCenter.Current;

    public void RequestPermission() => Center.RequestAuthorization(UNAuthorizationOptions.Alert, (_, _) => { });

    public void Show(string key)
    {
        using var content = new UNMutableNotificationContent
        {
            Title = "Vericairn",
            Body = "Vericairn has an update.",
            UserInfo = NSDictionary.FromObjectAndKey(new NSString(key), new NSString(EventKey)),
        };
        Center.RemoveDeliveredNotifications([Identifier]);
        using UNNotificationRequest request = UNNotificationRequest.FromIdentifier(Identifier, content, null);
        Center.AddNotificationRequest(request, _ => { });
    }

    public void Clear()
    {
        Center.RemovePendingNotificationRequests([Identifier]);
        Center.RemoveDeliveredNotifications([Identifier]);
    }

    public override void WillPresentNotification(UNUserNotificationCenter center, UNNotification notification,
        Action<UNNotificationPresentationOptions> completionHandler) => completionHandler(UNNotificationPresentationOptions.Banner);

    public override void DidReceiveNotificationResponse(UNUserNotificationCenter center, UNNotificationResponse response, Action completionHandler)
    {
        if (response.Notification.Request.Content.UserInfo[new NSString(EventKey)] is NSString key)
            RemoteApp.OpenNotification(key.ToString());
        completionHandler();
    }
}
