// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteKeyboardLayoutTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task TappingOutsideTheDecisionStatementClearsFocusAndPreservesTheDraft()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                var field = view.GetControl<TextBox>("DecisionStatement");
                var label = view.GetControl<TextBlock>("DecisionStatementLabel");
                var scroll = view.GetControl<ScrollViewer>("DecisionScroll");
                const string draft = "Keep the current limit for review.";
                model.DecisionStatement = draft;
                RemotePhoneLayoutTests.Settle(window);
                Assert.True(field.Focus());
                view.SetKeyboardHeight(320);
                RemotePhoneLayoutTests.Settle(window);
                AssertInViewport(field, scroll);
                AssertInViewport(label, scroll);

                await RemoteDrawerTests.Tap(window, field);
                Assert.True(field.IsFocused);
                await RemoteDrawerTests.Tap(window, label);
                Assert.False(field.IsFocused);
                Assert.Equal(draft, model.DecisionStatement);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task AKeyboardInsetKeepsTheCaretVisibleInALongDecisionStatement()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            const string line = "The reviewed statement.\n";
            model.DecisionStatement = string.Concat(Enumerable.Repeat(line, 44));
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 2);
                RemotePhoneLayoutTests.Settle(window);
                var field = view.GetControl<TextBox>("DecisionStatement");
                var scroll = view.GetControl<ScrollViewer>("DecisionScroll");
                var presenter = Assert.Single(field.GetVisualDescendants().OfType<TextPresenter>());
                Assert.True(field.Focus());
                field.CaretIndex = line.Length * 24;
                RemotePhoneLayoutTests.Settle(window);

                double CaretBottom() => presenter.TranslatePoint(presenter.CursorRectangle.BottomLeft, scroll)!.Value.Y;
                double oldViewportHeight = scroll.Viewport.Height;
                scroll.Offset = new Vector(scroll.Offset.X, scroll.Offset.Y + CaretBottom() - oldViewportHeight + 32);
                RemotePhoneLayoutTests.Settle(window);
                Assert.InRange(CaretBottom(), oldViewportHeight - 33, oldViewportHeight - 31);

                view.SetKeyboardHeight(320);
                RemotePhoneLayoutTests.Settle(window);

                Assert.True(field.IsFocused);
                Assert.True(field.Bounds.Height > scroll.Viewport.Height);
                Assert.InRange(CaretBottom(), presenter.CursorRectangle.Height, scroll.Viewport.Height + 1);
                return true;
            }
            finally
            {
                window.Close();
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 1);
            }
        });
    }

    [Theory]
    [InlineData("pairing", "This phone's name on the estate")]
    [InlineData("decision", "Your exact statement, saved as a draft")]
    [InlineData("handoff", "Draft to carry to Workbench")]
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
                RemotePhoneLayoutTests.Settle(window);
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

    [Theory]
    [InlineData("pairing", "This phone's name on the estate", 412, 915, 2)]
    [InlineData("decision", "Your exact statement, saved as a draft", 393, 852, 2)]
    [InlineData("handoff", "Draft to carry to Workbench", 412, 915, 1)]
    [InlineData("access", "Requested access change for the selected device", 393, 852, 1)]
    public async Task TheKeyboardInsetKeepsAControlAndItsLabelReachable(
        string form, string fieldName, double width, double height, double scale)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = form == "pairing"
                ? new RemoteViewModel(connections, new InspectionClock())
                : await RemoteInspectionSeed.Pair(connections, new InspectionClock());

            if (form is "decision" or "handoff")
                await RemoteDecisionSeed.Open(model, ask);
            if (form == "handoff")
                await model.ComposeDecisionHandoffCommand.ExecuteAsync();
            if (form == "access") model.SelectedArea = 5;

            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                RemoteApp.ApplyTextScale(Application.Current!.Resources, scale);
                window.Width = width;
                window.Height = height;
                RemotePhoneLayoutTests.Settle(window);
                if (form == "access")
                {
                    Assert.Single(view.GetVisualDescendants().OfType<Expander>(),
                        expander => expander.IsEffectivelyVisible && Equals(expander.Header, "Preferences and access")).IsExpanded = true;
                    RemotePhoneLayoutTests.Settle(window);
                }

                var field = Assert.Single(view.GetVisualDescendants().OfType<TextBox>(),
                    field => AutomationProperties.GetName(field) == fieldName && field.IsEffectivelyVisible);
                var label = Assert.IsType<TextBlock>(AutomationProperties.GetLabeledBy(field));
                var scroll = field.GetVisualAncestors().OfType<ScrollViewer>().First();
                field.BringIntoView();
                RemotePhoneLayoutTests.Settle(window);
                Assert.True(field.Focus());
                double before = scroll.Viewport.Height;

                view.SetKeyboardHeight(320);
                RemotePhoneLayoutTests.Settle(window);

                Assert.True(field.IsFocused);
                Assert.Equal(height, window.ClientSize.Height);
                Assert.Equal(before - 320, scroll.Viewport.Height, 1);
                AssertInViewport(field, scroll);
                AssertInViewport(label, scroll);
                if (form == "pairing")
                {
                    var action = view.GetControl<Button>("PairButton");
                    action.BringIntoView();
                    RemotePhoneLayoutTests.Settle(window);
                    AssertInViewport(action, scroll);
                }
                return true;
            }
            finally
            {
                window.Close();
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 1);
            }
        });
    }

    private static void AssertInViewport(Control control, ScrollViewer scroll)
    {
        double top = control.TranslatePoint(default, scroll)!.Value.Y;
        Assert.True(top >= -1 && top + control.Bounds.Height <= scroll.Viewport.Height + 1,
            $"Field at {top}–{top + control.Bounds.Height} dp in a {scroll.Viewport.Height} dp viewport.");
    }
}
