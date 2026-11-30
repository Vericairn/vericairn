// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Controls;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

public sealed class RemoteNotificationStartupFeedbackTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnreadableCheckpointAnnouncesTheFeedFailureOnce(bool preferencesOpen)
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root) { UnreadableNotificationCheckpoint = true };
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "fixture", "Test phone", CancellationToken.None);
        connections.SaveNotificationPreferences(phone, new("Private", ["decision-needed"]));
        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections);
            if (preferencesOpen) model.SelectedArea = 5;
            (Window window, _) = RemoteFixtures.Show(model);
            var announcements = new List<string>();
            Action<string>? prior = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = announcements.Add;
            try
            {
                await model.RefreshCommand.ExecuteAsync();
                const string failure = "Could not read the notification checkpoint. Refresh this estate to retry.";
                Assert.Equal(failure, model.NotificationFeedMessage);
                Assert.Null(connections.NotificationClient);
                Assert.Equal(failure, Assert.Single(announcements, message => message == failure));

                // Permission and foreground callbacks may attempt startup again.
                model.NotificationPermissionChanged();
                Assert.Single(announcements, message => message == failure);
                return true;
            }
            finally
            {
                RemoteApp.AnnounceSigningStatus = prior;
                model.Selected = null;
                window.Close();
            }
        });
    }
}
