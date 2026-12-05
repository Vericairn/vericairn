// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Foundation;
using UserNotifications;

namespace Vericairn.Remote.iOS;

internal sealed partial class IosNotifications : UNUserNotificationCenterDelegate
{
    private const string Identifier = "vericairn-remote-attention";
    private const string EventKey = "vericairn.remote.event";
    private const string TapId = "vericairn.remote.tap";
    private static UNUserNotificationCenter Center => UNUserNotificationCenter.Current;
    private static void NotifyPermissionChanged() => RemoteApp.NotificationPermissionChanged();

    private static void RequestSystemPermission(Action finished) =>
        Center.RequestAuthorization(UNAuthorizationOptions.Alert, (_, _) => finished());

    private static void ReadSystemPermission(Action<bool, bool> finished)
    {
        Center.GetNotificationSettings(settings =>
        {
            bool canShow = settings.AuthorizationStatus is UNAuthorizationStatus.Authorized or UNAuthorizationStatus.Provisional &&
                (settings.AlertSetting == UNNotificationSetting.Enabled ||
                 settings.NotificationCenterSetting == UNNotificationSetting.Enabled ||
                 settings.LockScreenSetting == UNNotificationSetting.Enabled);
            finished(settings.AuthorizationStatus != UNAuthorizationStatus.NotDetermined, canShow);
        });
    }

    public void Show(RemoteNotificationTap tap)
    {
        if (!CanShow) return;
        using var payload = new NSMutableDictionary();
        payload[new NSString(EventKey)] = new NSString(tap.Key);
        payload[new NSString(TapId)] = new NSString(tap.Id);
        using var content = new UNMutableNotificationContent
        {
            Title = "Vericairn",
            Body = "Vericairn has an update.",
            UserInfo = payload,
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
        UNNotificationRequest request = response.Notification.Request;
        NSDictionary payload = request.Content.UserInfo;
        if (request.Identifier == Identifier && payload[new NSString(EventKey)] is NSString key && payload[new NSString(TapId)] is NSString id)
            RemoteApp.OpenNotification(new(key.ToString(), id.ToString()));
        completionHandler();
    }
}
