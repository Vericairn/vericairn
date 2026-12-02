// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemotePreferenceFeedbackTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task SavingCategoriesWithDeliveryOffReportsTheSavedSettingsBesideSave()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = RemoteIcons.Sections.Single(section => section.Label == "Preferences").Area;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var announced = new List<string>();
            Action<string>? previous = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = announced.Add;
            try
            {
                Settle(window);
                var button = Assert.Single(view.GetVisualDescendants().OfType<Button>(),
                    control => AutomationProperties.GetAutomationId(control) == "Remote.Preferences.SaveNotifications");
                var panel = Assert.IsType<StackPanel>(button.Parent);
                int index = panel.Children.IndexOf(button) + 1;
                Assert.True(index < panel.Children.Count, "Save must have its own adjacent result.");
                var result = Assert.IsType<TextBlock>(panel.Children[index]);
                Assert.False(result.IsEffectivelyVisible);

                model.NotificationCategories[0].Selected = true;
                await model.SaveNotificationPreferencesCommand.ExecuteAsync();
                Settle(window);
                Assert.Equal("Notification preferences saved.", result.Text);
                Assert.True(result.IsEffectivelyVisible);
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(result));
                Assert.Contains("Notification preferences saved.", announced);
                Assert.Equal("Off", Assert.Single(connections.NotificationPreferences).Value.Privacy);
                return true;
            }
            finally
            {
                RemoteApp.AnnounceSigningStatus = previous;
                window.Close();
            }
        });
    }
}
