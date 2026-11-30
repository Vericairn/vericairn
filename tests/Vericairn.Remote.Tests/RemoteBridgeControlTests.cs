// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteBridgeControlTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task NotificationCheckboxesKeepTheirNamesWithNativeToggleState()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                model.SelectedArea = 5;
                Settle(window);
                var preferences = view.GetControl<ScrollViewer>("PreferencesScroll");
                RemoteCheckBox[] boxes = preferences.GetVisualDescendants().OfType<RemoteCheckBox>().ToArray();
                Assert.Equal(model.NotificationCategories.Count + 1, boxes.Length);
                Assert.Equal(model.NotificationCategories.Select(category => category.Category)
                    .Prepend("Enable notifications for this account"), boxes.Select(box => Peer(box).GetName()));
                Assert.All(boxes, box =>
                {
                    var peer = Peer(box);
                    Assert.Null(peer.GetProvider<IValueProvider>());
                    Assert.IsAssignableFrom<IToggleProvider>(peer.GetProvider<IToggleProvider>());
                });
                return true;
            }
            finally { window.Close(); }
        });
    }
}
