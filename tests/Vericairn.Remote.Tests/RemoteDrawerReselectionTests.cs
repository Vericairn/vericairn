// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemoteDrawerTests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteDrawerReselectionTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task SelectingTheCurrentDestinationAccessiblyClosesTheDrawerAndRestoresFocus()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            int workArea = RemoteIcons.Sections.Single(section => section.Label == "Work").Area;
            model.SelectedArea = workArea;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var accessibilityFocus = new List<Control>();
            Action<Control>? previous = RemoteApp.FocusAccessibilityElement;
            RemoteApp.FocusAccessibilityElement = accessibilityFocus.Add;
            try
            {
                var menu = view.GetControl<Button>("MenuButton");
                var drawer = view.GetControl<Grid>("NavigationDrawer");
                var areas = view.GetControl<ListBox>("DrawerAreas");
                await Tap(window, menu);
                Assert.True(drawer.IsEffectivelyVisible);
                var selected = Assert.Single(areas.GetVisualDescendants().OfType<ListBoxItem>(), row => row.IsSelected);
                var selection = Assert.IsAssignableFrom<ISelectionItemProvider>(Peer(selected));
                Assert.Equal("Work", Peer(selected).GetName());
                Assert.True(selection.IsSelected);

                selection.Select();
                Settle(window);

                Assert.False(drawer.IsEffectivelyVisible);
                Assert.Equal(workArea, model.SelectedArea);
                Assert.True(view.GetControl<ScrollViewer>("WorkScroll").IsEffectivelyVisible);
                Assert.Same(menu, window.FocusManager!.GetFocusedElement());
                Assert.Same(menu, accessibilityFocus[^1]);

                await Tap(window, menu);
                var handoffs = Assert.Single(areas.GetVisualDescendants().OfType<ListBoxItem>(), row => Peer(row).GetName() == "Handoffs");
                Assert.IsAssignableFrom<ISelectionItemProvider>(Peer(handoffs)).Select();
                Settle(window);
                Assert.False(drawer.IsEffectivelyVisible);
                Assert.True(view.GetControl<ScrollViewer>("HandoffsScroll").IsEffectivelyVisible);
                return true;
            }
            finally
            {
                RemoteApp.FocusAccessibilityElement = previous;
                window.Close();
            }
        });
    }
}
