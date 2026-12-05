// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Vericairn.Presentation;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteDrawerTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheDrawerAnnouncesItsDestinationsAndSelectionAndRestoresMenuFocus(bool dark)
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var accessibilityFocus = new List<Control>();
            Action<Control>? previous = RemoteApp.FocusAccessibilityElement;
            RemoteApp.FocusAccessibilityElement = accessibilityFocus.Add;
            try
            {
                window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                var menu = view.GetControl<Button>("MenuButton");
                var drawer = view.GetControl<Grid>("NavigationDrawer");
                var areas = view.GetControl<ListBox>("DrawerAreas");
                var close = view.GetControl<Button>("CloseMenuButton");
                Assert.False(drawer.IsEffectivelyVisible);
                Assert.Empty(view.GetVisualDescendants().OfType<TabControl>());
                await Tap(window, menu);
                Assert.True(drawer.IsEffectivelyVisible);
                var nodes = Descendants(Peer(view)).ToArray();
                Assert.Contains(Peer(close), nodes);
                Assert.DoesNotContain(Peer(menu), nodes);
                Assert.Equal(1, Peer(view.GetControl<RemoteHeading>("NavigationHeading")).GetHeadingLevel());
                Assert.Same(close, window.FocusManager!.GetFocusedElement());
                Assert.Same(close, accessibilityFocus[^1]);
                Assert.Equal(new Thickness(2), Presenter(close).BorderThickness);
                Assert.Null(close.FocusAdorner);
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
                var workHeading = Assert.IsAssignableFrom<TextBlock>(accessibilityFocus[^1]);
                Assert.Equal("Work", workHeading.Text);
                Assert.Equal(1, Peer(workHeading).GetHeadingLevel());

                await Tap(window, menu);
                var selected = Assert.Single(areas.GetVisualDescendants().OfType<ListBoxItem>(), row => row.IsSelected);
                Assert.Equal("Work", Peer(selected).GetName());
                var selection = Assert.IsAssignableFrom<ISelectionItemProvider>(Peer(selected));
                Assert.True(selection.IsSelected);
                ContentPresenter selectionPresenter = Presenter(selected);
                Assert.Equal(new Thickness(4, 0, 0, 0), selectionPresenter.BorderThickness);
                Color indicator = Assert.IsAssignableFrom<ISolidColorBrush>(selectionPresenter.BorderBrush).Color;
                Color fill = Assert.IsAssignableFrom<ISolidColorBrush>(selectionPresenter.Background).Color;
                var drawerPanel = Assert.Single(drawer.Children.OfType<Border>(), border => border.Child is ScrollViewer);
                Color drawerSurface = Assert.IsAssignableFrom<ISolidColorBrush>(drawerPanel.Background).Color;
                Assert.True(Contrast(indicator, fill) >= 3, "The selection mark must contrast with its row fill.");
                Assert.True(Contrast(indicator, drawerSurface) >= 3, "The selection mark must contrast with the drawer.");
                Assert.Same(close, window.FocusManager.GetFocusedElement());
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
                Assert.Same(menu, accessibilityFocus[^1]);
                Assert.Contains(Peer(menu), Descendants(Peer(view)));
                Assert.Equal(1, model.SelectedArea);
                return true;
            }
            finally
            {
                RemoteApp.FocusAccessibilityElement = previous;
                window.Close();
            }
        });
    }

    private static ContentPresenter Presenter(Control control) =>
        Assert.Single(control.GetVisualDescendants().OfType<ContentPresenter>(),
            presenter => presenter.Name == "PART_ContentPresenter");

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
            Control? accessibilityFocus = null;
            Action<Control>? previous = RemoteApp.FocusAccessibilityElement;
            RemoteApp.FocusAccessibilityElement = target => accessibilityFocus = target;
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
                Assert.Same(view.GetControl<TextBlock>(isResult ? "DecisionQuestion" : "DecisionRecommendation"),
                    window.FocusManager!.GetFocusedElement());

                Back(window);
                Assert.False(model.HasDecisionReview);
                Assert.True(row.IsFocused || row.IsKeyboardFocusWithin, "Back should restore focus to the original Attention row.");
                Assert.Same(open, accessibilityFocus);
                Assert.Equal(AutomationControlType.Button, Peer(open).GetAutomationControlType());
                Assert.False(string.IsNullOrEmpty(Peer(open).GetAutomationId()));
                Assert.InRange(scroll.Offset.Y, offset - 1, offset + 1);
                return true;
            }
            finally
            {
                RemoteApp.FocusAccessibilityElement = previous;
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("WorkList", "Open work")]
    [InlineData("AssignmentList", "Open assignment")]
    public async Task ReturningFromWorkDetailsRestoresTheRowAction(string list, string action)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RemoteInspectionSeed.Assign(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 1;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            Control? accessibilityFocus = null;
            Action<Control>? previous = RemoteApp.FocusAccessibilityElement;
            RemoteApp.FocusAccessibilityElement = target => accessibilityFocus = target;
            try
            {
                window.Height = 235;
                Settle(window);
                var scroll = view.GetControl<ScrollViewer>("WorkScroll");
                var rows = view.GetControl<ListBox>(list);
                var open = Assert.Single(rows.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, action));
                open.BringIntoView();
                Settle(window);
                double offset = scroll.Offset.Y;
                Assert.True(offset > 0);
                object? item = open.CommandParameter;
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                model.PropertyChanged += (_, _) =>
                {
                    if (model.HasWorkDetail && !model.Busy) entered.TrySetResult();
                };
                Assert.IsAssignableFrom<IInvokeProvider>(Peer(open)).Invoke();
                await entered.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Settle(window);
                Back(window);
                Assert.False(model.HasWorkDetail);
                var restored = Assert.Single(rows.GetVisualDescendants().OfType<Button>(),
                    button => Equals(button.Content, action) && Equals(button.CommandParameter, item));
                Assert.Same(restored, accessibilityFocus);
                Assert.Same(restored, window.FocusManager!.GetFocusedElement());
                Assert.InRange(scroll.Offset.Y, offset - 1, offset + 1);
                Assert.Equal(AutomationControlType.Button, Peer(restored).GetAutomationControlType());
                Assert.False(string.IsNullOrEmpty(Peer(restored).GetAutomationId()));
                return true;
            }
            finally
            {
                RemoteApp.FocusAccessibilityElement = previous;
                window.Close();
            }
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

    private static IEnumerable<AutomationPeer> Descendants(AutomationPeer peer)
    {
        foreach (AutomationPeer child in peer.GetChildren())
        {
            yield return child;
            foreach (AutomationPeer descendant in Descendants(child)) yield return descendant;
        }
    }

    private static void Back(Window window)
    {
        var requested = new RoutedEventArgs(TopLevel.BackRequestedEvent);
        window.RaiseEvent(requested);
        Assert.True(requested.Handled);
        Settle(window);
    }
}
