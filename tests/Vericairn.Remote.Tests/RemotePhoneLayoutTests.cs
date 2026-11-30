// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vericairn.Records.Tests;

namespace Vericairn.Remote.Tests;

public sealed class RemotePhoneLayoutTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task WorkUsesTheScreenAndItsActionsScrollAboveTheTabStrip()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                model.SelectedArea = 1;
                window.Width = 360;
                window.Height = 640;
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var home = view.FindControl<TabControl>("Home")!;
                var work = view.FindControl<ScrollViewer>("WorkScroll")!;
                var workTab = Assert.IsType<TabItem>(home.SelectedItem);
                double tabTop = workTab.TranslatePoint(default, view)!.Value.Y;
                double workTop = work.TranslatePoint(default, view)!.Value.Y;

                Assert.True(work.Viewport.Height > view.Bounds.Height / 2,
                    $"Work has {work.Viewport.Height} of {view.Bounds.Height} dp.");
                Assert.True(workTop + work.Viewport.Height <= tabTop + 1);
                var open = Assert.Single(work.GetVisualDescendants().OfType<Button>(),
                    button => AutomationProperties.GetName(button) == "Open the selected work order");
                open.BringIntoView();
                window.UpdateLayout();
                Assert.True(open.TranslatePoint(default, view)!.Value.Y >= workTop - 1);
                Assert.True(open.TranslatePoint(new Point(0, open.Bounds.Height), view)!.Value.Y <= tabTop + 1);

                model.SelectedArea = 3;
                window.UpdateLayout();
                string[] headers = ["Communication", "Preferences and access", "Notifications"];
                foreach (string header in headers)
                {
                    var expander = Assert.Single(view.GetVisualDescendants().OfType<Expander>(),
                        expander => Equals(expander.Header, header));
                    Assert.True(expander.IsEffectivelyVisible);
                    Assert.Contains(expander.GetVisualAncestors(), ancestor => ancestor is ScrollViewer);
                }

                return true;
            }
            finally { window.Close(); }
        });
    }
}
