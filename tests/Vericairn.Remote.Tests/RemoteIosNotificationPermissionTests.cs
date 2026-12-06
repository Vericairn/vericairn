// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation;
using Avalonia.Automation.Provider;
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
    [InlineData("resume", true)]
    public async Task IosPermissionWaitsForTheNativeAnswerAndSettingsRead(string entry, bool allowed)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        bool foreground = entry is "launch" or "resume";
        if (foreground) connections.SaveNotificationPreferences(account, new("Private", ["information"]));

        await fixture.UiAsync(async () =>
        {
            var presenter = new IosNotifications();
            var model = new RemoteViewModel(connections, new InspectionClock(), presenter);
            presenter.PermissionChanged = model.NotificationPermissionChanged;
            await model.RefreshCommand.ExecuteAsync();
            if (entry == "resume")
            {
                model.SetNotificationForeground(false);
                model.SelectedArea = RemoteViewModel.WorkArea;
            }
            else if (!foreground) model.SelectedArea = RemoteViewModel.PreferencesArea;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var announcements = new List<string>();
            Action<string>? previous = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = announcements.Add;
            try
            {
                ScrollViewer scroll = view.GetControl<ScrollViewer>(entry switch
                {
                    "launch" => "HomeScroll",
                    "resume" => "WorkScroll",
                    _ => "PreferencesScroll",
                });
                window.Height = 300;
                Settle(window);
                Button? action = null;
                if (entry == "resume")
                    action = scroll.GetVisualDescendants().OfType<Button>().Single(control => Equals(control.Content, "Open work"));
                else if (!foreground)
                {
                    model.NotificationCategories.Single(category => category.Category == "information").Selected = true;
                    if (entry == "save") model.NotificationDeliveryEnabled = true;
                    string id = entry == "enable" ? "Remote.Preferences.EnableNotifications" : "Remote.Preferences.SaveNotifications";
                    action = scroll.GetVisualDescendants().OfType<Button>().Single(control => AutomationProperties.GetAutomationId(control) == id);
                }
                if (action is not null)
                {
                    Assert.True(action.Focus());
                    action.BringIntoView();
                    Settle(window);
                    if (scroll.Offset.Y == 0) scroll.Offset = new(0, 30);
                    Assert.True(scroll.Offset.Y > 0);
                }
                else Assert.Same(view.GetControl<TextBlock>("HeaderEstateName"), window.FocusManager!.GetFocusedElement());
                var originalOffset = scroll.Offset;
                var originalFocus = window.FocusManager!.GetFocusedElement();

                if (foreground) model.SetNotificationForeground(true);
                else Assert.IsAssignableFrom<IInvokeProvider>(Peer(action!)).Invoke();
                Settle(window);
                Assert.NotNull(presenter.FinishAuthorization);
                AssertOrigin();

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
                var preferences = view.GetControl<ScrollViewer>("PreferencesScroll");
                Assert.Equal(!foreground, preferences.IsEffectivelyVisible);
                if (!foreground)
                    Assert.Contains(preferences.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == expected);
                AssertOrigin();
                Assert.Equal(allowed ? 0 : 1, announcements.Count(message => message.Contains("iOS Settings", StringComparison.Ordinal)));
                Assert.Equal("Private", connections.NotificationPreferences[account.Id].Privacy);
                return true;

                void AssertOrigin()
                {
                    Assert.True(scroll.IsEffectivelyVisible);
                    Assert.Equal(originalOffset, scroll.Offset);
                    Assert.Same(originalFocus, window.FocusManager.GetFocusedElement());
                }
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
