// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteKeyboardLayoutTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData("pairing", "This phone's name on the estate")]
    [InlineData("decision", "Your exact answer or acceptance statement, saved as a draft")]
    [InlineData("handoff", "Optional draft for the desktop")]
    public async Task AKeyboardResizedViewportKeepsTheFocusedFieldInView(string form, string fieldName)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model;
            if (form == "pairing")
            {
                model = new RemoteViewModel(connections, new InspectionClock());
            }
            else
            {
                model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
                await RemoteDecisionSeed.Open(model, ask);
                if (form == "handoff")
                    await model.ComposeDecisionHandoffCommand.ExecuteAsync();
            }

            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                window.UpdateLayout();
                var field = Assert.Single(view.GetVisualDescendants().OfType<TextBox>(),
                    field => AutomationProperties.GetName(field) == fieldName && field.IsEffectivelyVisible);
                var formScroll = field.GetVisualAncestors().OfType<ScrollViewer>().First();
                Assert.True(field.Focus());
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                AssertInViewport(field, formScroll);

                window.Height = 200;
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.True(field.IsFocused);
                AssertInViewport(field, formScroll);
                return true;
            }
            finally { window.Close(); }
        });
    }

    private static void AssertInViewport(Control control, ScrollViewer scroll)
    {
        double top = control.TranslatePoint(default, scroll)!.Value.Y;
        Assert.True(top >= -1 && top + control.Bounds.Height <= scroll.Viewport.Height + 1,
            $"Field at {top}–{top + control.Bounds.Height} dp in a {scroll.Viewport.Height} dp viewport.");
    }
}
