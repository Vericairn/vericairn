// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;
using Vericairn.Presentation;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteDrawerTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task TheDrawerAnnouncesItsDestinationsAndSelectionAndRestoresMenuFocus()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                var menu = view.GetControl<Button>("MenuButton");
                var drawer = view.GetControl<Grid>("NavigationDrawer");
                var areas = view.GetControl<ListBox>("DrawerAreas");
                Assert.False(drawer.IsEffectivelyVisible);
                Assert.Empty(view.GetVisualDescendants().OfType<TabControl>());
                await Tap(window, menu);
                Assert.True(drawer.IsEffectivelyVisible);
                Assert.Contains(drawer, Assert.IsAssignableFrom<Visual>(window.FocusManager!.GetFocusedElement()).GetSelfAndVisualAncestors());
                Assert.Equal(AutomationControlType.List, Peer(areas).GetAutomationControlType());
                ListBoxItem[] rows = [.. areas.GetVisualDescendants().OfType<ListBoxItem>()];
                Assert.Equal(["Attention", "Work", "Products", "Nodes", "Handoffs", "Preferences"],
                    rows.Select(row => Peer(row).GetName()));
                Assert.All(rows, row => Assert.Equal(AutomationControlType.ListItem, Peer(row).GetAutomationControlType()));
                AssertTouchTargets(drawer);

                await Tap(window, rows[1]);
                Assert.False(drawer.IsEffectivelyVisible);
                Assert.Equal(1, model.SelectedArea);
                Assert.True(view.GetControl<ScrollViewer>("WorkScroll").IsEffectivelyVisible);

                await Tap(window, menu);
                var selected = Assert.Single(areas.GetVisualDescendants().OfType<ListBoxItem>(), row => row.IsSelected);
                Assert.Equal("Work", Peer(selected).GetName());
                var selection = Assert.IsAssignableFrom<ISelectionItemProvider>(Peer(selected));
                Assert.True(selection.IsSelected);
                var close = view.GetControl<Button>("CloseMenuButton");
                Assert.Contains("Close", Peer(close).GetName(), StringComparison.OrdinalIgnoreCase);
                // Screen navigation stays behind the open drawer during keyboard focus traversal.
                for (int step = 0; step < 8; step++)
                {
                    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    Settle(window);
                    Assert.Contains(drawer, Assert.IsAssignableFrom<Visual>(window.FocusManager.GetFocusedElement()).GetSelfAndVisualAncestors());
                }

                Back(window);
                Assert.False(drawer.IsEffectivelyVisible);
                Assert.True(menu.IsFocused);
                Assert.Equal(1, model.SelectedArea);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReturningFromAReviewRestoresTheSourceRowAndScroll(bool isResult)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope subject = isResult ? RemoteDecisionSeed.Result(estate) : RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                window.Width = 393;
                window.Height = 480;
                Settle(window);
                var scroll = view.GetControl<ScrollViewer>("AttentionScroll");
                var list = view.GetControl<ListBox>("AttentionList");
                var row = Assert.Single(list.GetVisualDescendants().OfType<ListBoxItem>(), candidate =>
                    candidate.DataContext is AttentionItem item && item.SubjectId == subject.Id);
                Assert.Contains(isResult ? "REMOTE-TEST: result" : "Which limit should apply?", Peer(row).GetName(), StringComparison.Ordinal);
                Assert.DoesNotContain(subject.Id, Peer(row).GetName(), StringComparison.Ordinal);
                var open = Assert.Single(row.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Open subject"));
                var acknowledge = Assert.Single(row.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Acknowledge"));
                Assert.Contains("Open subject", Peer(open).GetName(), StringComparison.OrdinalIgnoreCase);
                Assert.Contains("Acknowledge", Peer(acknowledge).GetName(), StringComparison.OrdinalIgnoreCase);
                Assert.True(open.Focus());
                open.BringIntoView();
                Settle(window);
                double offset = scroll.Offset.Y;
                Assert.True(offset > 0);
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                model.PropertyChanged += (_, _) =>
                {
                    if (model.HasDecisionReview && !model.Busy) entered.TrySetResult();
                };
                await Tap(window, open);
                await entered.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Settle(window);
                Assert.Equal(subject.Id, model.Decision!.Review.Subject.Id);
                Assert.IsAssignableFrom<TextBlock>(window.FocusManager!.GetFocusedElement());
                Assert.Equal(1, Peer((TextBlock)window.FocusManager.GetFocusedElement()!).GetHeadingLevel());

                Back(window);
                Assert.False(model.HasDecisionReview);
                Assert.True(row.IsFocused || row.IsKeyboardFocusWithin, "Back should restore focus to the original Attention row.");
                Assert.InRange(scroll.Offset.Y, offset - 1, offset + 1);
                return true;
            }
            finally { window.Close(); }
        });
    }

    internal static async Task Tap(Window window, Control control)
    {
        Settle(window);
        Point point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        Assert.True(new Rect(window.ClientSize).Contains(point), $"The {control.Name} center {point} is outside {window.ClientSize}.");
        var composition = Assert.IsAssignableFrom<CompositionVisual>(ElementComposition.GetElementVisual(control));
        await composition.Compositor.RequestCompositionBatchCommitAsync().Rendered.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        using IHeadlessTouchPointer contact = window.TouchBegin(point);
        window.TouchEnd(contact, point);
        Settle(window);
    }

    private static void Back(Window window)
    {
        var requested = new RoutedEventArgs(TopLevel.BackRequestedEvent);
        window.RaiseEvent(requested);
        Assert.True(requested.Handled);
        Settle(window);
    }
}
