// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Records.Tests;
using Vericairn.Remote;
using Vericairn.Remote.iOS;
using Vericairn.Sdk;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteIosNotificationPermissionTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData("enable", false)]
    [InlineData("save", true)]
    [InlineData("launch", false)]
    public async Task IosPermissionWaitsForTheNativeAnswerAndSettingsRead(string entry, bool allowed)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        if (entry == "launch") connections.SaveNotificationPreferences(account, new("Private", ["information"]));

        await fixture.UiAsync(async () =>
        {
            var presenter = new IosNotifications();
            var model = new RemoteViewModel(connections, new InspectionClock(), presenter);
            presenter.PermissionChanged = model.NotificationPermissionChanged;
            await model.RefreshCommand.ExecuteAsync();
            model.SelectedArea = RemoteViewModel.PreferencesArea;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var announcements = new List<string>();
            Action<string>? previous = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = announcements.Add;
            try
            {
                if (entry == "launch") model.SetNotificationForeground(true);
                else
                {
                    model.NotificationCategories.Single(category => category.Category == "information").Selected = true;
                    if (entry == "save") model.NotificationDeliveryEnabled = true;
                    await (entry == "enable" ? model.EnableNotificationsCommand : model.SaveNotificationPreferencesCommand).ExecuteAsync();
                }
                Assert.NotNull(presenter.FinishAuthorization);

                // Becoming active can return an undetermined settings snapshot while the prompt is still open.
                presenter.RefreshPermission();
                presenter.ReplyToSettingsRead(determined: false, canShow: false);
                Settle(window);
                AssertWaiting();

                presenter.FinishAuthorization();
                Settle(window);
                AssertWaiting();

                presenter.ReplyToSettingsRead(determined: true, canShow: allowed);
                Settle(window);
                Assert.False(((IRemoteNotificationPresenter)presenter).PermissionRequestPending);
                Assert.Equal(allowed, presenter.CanShow);
                string expected = allowed ? "This phone allows notifications." : presenter.PermissionBlockedMessage;
                Assert.Equal(expected, model.NotificationPermissionStatus);
                Assert.Contains(view.GetControl<ScrollViewer>("PreferencesScroll").GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsEffectivelyVisible && text.Text == expected);
                Assert.Equal(allowed ? 0 : 1, announcements.Count(message => message.Contains("iOS Settings", StringComparison.Ordinal)));
                Assert.Equal("Private", connections.NotificationPreferences[account.Id].Privacy);
                return true;
            }
            finally
            {
                RemoteApp.AnnounceSigningStatus = previous;
                window.Close();
            }

            void AssertWaiting()
            {
                Assert.True(((IRemoteNotificationPresenter)presenter).PermissionRequestPending);
                Assert.Empty(model.NotificationPermissionMessage);
                Assert.Equal("Waiting for your phone’s notification permission.", model.NotificationPermissionStatus);
                Assert.DoesNotContain(announcements, message => message.Contains("Settings", StringComparison.Ordinal));
            }
        });
    }
}
