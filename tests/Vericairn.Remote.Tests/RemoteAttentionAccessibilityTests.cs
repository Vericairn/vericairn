// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Remote;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteAttentionAccessibilityTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheNextActionDisclosureUsesALeadingTriangleOnTheCardSurface(bool dark)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        _ = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                window.RequestedThemeVariant = theme;
                Settle(window);
                var disclosure = view.GetControl<ListBox>("AttentionList").GetVisualDescendants().OfType<Expander>()
                    .First(candidate => Equals(candidate.Header, "Next action"));
                var header = Assert.Single(disclosure.GetVisualDescendants().OfType<ToggleButton>());
                header.BringIntoView();
                Settle(window);

                var label = Assert.Single(header.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Next action");
                var marker = Assert.Single(header.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>(),
                    path => path.Fill is ISolidColorBrush);
                Assert.True(marker.TranslatePoint(default, header)!.Value.X + marker.Bounds.Width <=
                    label.TranslatePoint(default, header)!.Value.X);
                Assert.Equal(Matrix.Identity, marker.RenderTransform?.Value ?? Matrix.Identity);
                Border frame = header.GetVisualAncestors().OfType<Border>().First();
                Assert.True(Application.Current!.TryGetResource("BrandSurfaceRaised", theme, out object? cardBrush));
                Assert.Same(cardBrush, frame.Background);
                Assert.True(header.Bounds.Height >= 48);
                Assert.Equal("Next action, collapsed", Peer(header).GetName());

                await RemoteDrawerTests.Tap(window, header);

                Assert.True(disclosure.IsExpanded);
                Assert.Equal("Next action, expanded", Peer(header).GetName());
                Assert.NotEqual(Matrix.Identity, marker.RenderTransform?.Value ?? Matrix.Identity);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("failed check", "failed check", null, "unacknowledged")]
    [InlineData("incident", "incident or continuity concern", "2026-11-01T12:00:00Z", "acknowledged at 2026-11-01T12:00:00Z")]
    public async Task TheCardNameReadsOrdinaryNoticesInVisualOrder(string kind, string kindLabel, string? acknowledgedAt, string acknowledgment)
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            var clock = new InspectionClock();
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, clock);
            RemoteObservation observation = model.Selected!.Observation!;
            var notice = new AttentionNotice(kind, "Configuration", "The check found a problem.", "open",
                "2026-10-31T12:00:00Z", "Review the finding.", "finding", "configuration", "revision", acknowledgedAt);
            connections.SaveObservation(model.Selected.Connection, observation with
            {
                Attention = observation.Attention with { Items = [notice] },
            });

            var restored = new RemoteViewModel(connections, clock);
            var card = Assert.Single(restored.Attention);
            Assert.Equal(
                $"Configuration\n{kindLabel}\nThe check found a problem.\nState: open\n{acknowledgment}\n" +
                $"As of cached {observation.AsOf}; source 2026-10-31T12:00:00Z",
                card.AccessibleName);
            return true;
        });
    }
}
