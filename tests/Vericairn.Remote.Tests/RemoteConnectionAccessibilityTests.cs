// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Vericairn.Records.Tests;
using Vericairn.Sdk;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteConnectionAccessibilityTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task TheActionableHeaderPublishesItsNewLabelWhenTheConnectionExpires()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            var clock = new InspectionClock();
            var model = await RemoteInspectionSeed.Pair(connections, clock);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                Settle(window);
                var disclosure = Assert.Single(view.GetVisualDescendants().OfType<RemoteExpander>(),
                    expander => expander.Name == "ConnectionDisclosure" && expander.IsEffectivelyVisible);
                var header = Assert.Single(disclosure.GetVisualDescendants().OfType<ToggleButton>(),
                    toggle => toggle.Name == "PART_HeaderSite");
                var peer = Peer(header);
                string initialName = peer.GetName();
                Assert.StartsWith("Connection current", initialName, StringComparison.Ordinal);
                var published = new List<(string? OldName, string? NewName)>();
                peer.PropertyChanged += (_, change) =>
                {
                    if (change.Property == AutomationElementIdentifiers.NameProperty)
                        published.Add((change.OldValue as string, change.NewValue as string));
                };

                clock.Advance(TimeSpan.FromSeconds(61));
                model.RefreshFreshness();
                Settle(window);

                Assert.Equal(ConnectionStates.Cached, model.ConnectionState);
                string currentName = peer.GetName();
                Assert.StartsWith("Connection cached", currentName, StringComparison.Ordinal);
                Assert.NotEmpty(published);
                Assert.Equal(initialName, published[0].OldName);
                Assert.Equal(currentName, published[^1].NewName);
                return true;
            }
            finally { window.Close(); }
        });
    }
}
