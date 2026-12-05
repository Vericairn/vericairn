// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Vericairn.Presentation;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Remote;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteBackNavigationTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData("ask")]
    [InlineData("result")]
    [InlineData("release")]
    public async Task PhoneBackClosesAnAttentionReviewToItsOriginAndRetainsTheDraft(string type)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope subject = type switch
        {
            "result" => RemoteDecisionSeed.Result(estate),
            "release" => estate.Add("release", estate.OperatorId, RemoteReleaseDecisionTests.Candidate,
                estate.Load().Current("product").Single().Reference),
            _ => RemoteDecisionSeed.Ask(estate),
        };
        using var connections = new FakeConnections(estate.Root);

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            (Window window, _) = RemoteFixtures.Show(model);
            try
            {
                await RemoteDecisionSeed.Open(model, subject);
                model.DecisionStatement = "Keep this draft.";
                Assert.True(model.HasDecisionReview);
                int calls = connections.ApiCalls;

                Assert.True(Back(window));
                Assert.False(model.HasDecisionReview);
                Assert.True(model.ShowAreas);
                Assert.Contains(model.DecisionDrafts, d => d.Statement == "Keep this draft.");
                Assert.Equal(0, model.SelectedArea);

                Assert.True(Back(window));
                Assert.Equal(-1, model.SelectedArea);
                Assert.False(Back(window));
                Assert.Equal(calls, connections.ApiCalls);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(-1, "HomeScroll", false)]
    [InlineData(0, "AttentionScroll", true)]
    [InlineData(1, "WorkScroll", false)]
    [InlineData(2, "ProductScroll", true)]
    [InlineData(3, "NodesScroll", false)]
    [InlineData(4, "HandoffsScroll", true)]
    public async Task BackFromDrawerPreferencesRestoresTheOrigin(int area, string viewport, bool headerBack)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = area;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                await RemoteDrawerTests.Tap(window, view.GetControl<Button>("MenuButton"));
                ListBoxItem preferences = Assert.Single(view.GetControl<ListBox>("DrawerAreas").GetVisualDescendants().OfType<ListBoxItem>(),
                    row => RemotePhoneLayoutTests.Peer(row).GetName() == "Preferences");
                await RemoteDrawerTests.Tap(window, preferences);
                Assert.True(view.GetControl<ScrollViewer>("PreferencesScroll").IsEffectivelyVisible);
                if (headerBack) await RemoteDrawerTests.Tap(window, view.GetControl<Button>("BackButton"));
                else Assert.True(Back(window));
                Assert.Equal(area, model.SelectedArea);
                Assert.True(view.GetControl<ScrollViewer>(viewport).IsEffectivelyVisible);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task BackFromAnAttentionWorkNoticeRestoresItsOriginAfterVisitingWork()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope order = estate.Load().Current("work-order").Single();
        estate.Add("work-status", estate.OperatorId, """{"status":"submitted","note":"Ready for acceptance."}""", order.Reference);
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
                window.Width = 393;
                window.Height = 280;
                Settle(window);
                Assert.True(view.GetControl<ScrollViewer>("WorkScroll").IsEffectivelyVisible);
                await RemoteDrawerTests.Tap(window, view.GetControl<Button>("MenuButton"));
                ListBoxItem attention = Assert.Single(view.GetControl<ListBox>("DrawerAreas").GetVisualDescendants().OfType<ListBoxItem>(),
                    row => Peer(row).GetName() == "Attention");
                await RemoteDrawerTests.Tap(window, attention);

                var scroll = view.GetControl<ScrollViewer>("AttentionScroll");
                var list = view.GetControl<ListBox>("AttentionList");
                Button OpenSubject() => Assert.Single(list.GetVisualDescendants().OfType<Button>(), button =>
                    Equals(button.Content, "Open subject") && button.CommandParameter is AttentionItem item && item.SubjectId == order.Id);
                Button open = OpenSubject();
                open.BringIntoView();
                Settle(window);
                double offset = scroll.Offset.Y;
                Assert.True(offset > 0);

                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                model.PropertyChanged += (_, _) =>
                {
                    if (model.HasWorkDetail && model.IsWorkArea && !model.Busy) entered.TrySetResult();
                };
                Assert.IsAssignableFrom<IInvokeProvider>(Peer(open)).Invoke();
                await entered.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Settle(window);
                Assert.Equal(order.Id, model.WorkDetail!.Id);

                Assert.True(Back(window));
                Settle(window);
                Assert.True(model.IsAttentionArea);
                Assert.False(model.HasWorkDetail);
                Button restored = OpenSubject();
                Assert.Same(restored, accessibilityFocus);
                Assert.Same(restored, window.FocusManager!.GetFocusedElement());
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

    [Fact]
    public async Task PhoneBackKeepsFirstUseOnPairing()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);

        await fixture.UiAsync(() =>
        {
            var model = new RemoteViewModel(connections);
            (Window window, _) = RemoteFixtures.Show(model);
            try
            {
                Assert.True(model.Pairing);
                Assert.True(Back(window));
                Assert.True(model.Pairing);
                return Task.FromResult(true);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task PhoneBackReturnsFromAddEstateAndAnAreaBeforeLeavingHome()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, _) = RemoteFixtures.Show(model);
            try
            {
                model.SelectedArea = 1;
                await model.AddEstateCommand.ExecuteAsync();
                Assert.True(model.Pairing);
                Assert.True(Back(window));
                Assert.False(model.Pairing);
                Assert.Equal(1, model.SelectedArea);
                Assert.True(Back(window));
                Assert.Equal(-1, model.SelectedArea);
                Assert.False(Back(window));
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task BackRestoresTheInvokedActionWhenKeyboardFocusWasOnAnotherControl()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            Control? accessibilityFocus = null;
            Action<Control>? previous = RemoteApp.FocusAccessibilityElement;
            RemoteApp.FocusAccessibilityElement = target => accessibilityFocus = target;
            try
            {
                Settle(window);
                var review = view.GetControl<ScrollViewer>("DecisionScroll");
                ComboBox stake = Assert.Single(review.GetVisualDescendants().OfType<ComboBox>());
                Button handoff = Assert.Single(review.GetVisualDescendants().OfType<Button>(),
                    button => Peer(button).GetName() == "Continue in Workbench");
                Assert.True(stake.Focus());
                handoff.BringIntoView();
                Settle(window);
                double offset = review.Offset.Y;
                Assert.Same(stake, window.FocusManager!.GetFocusedElement());

                Assert.IsAssignableFrom<IInvokeProvider>(Peer(handoff)).Invoke();
                Settle(window);
                Assert.True(model.HasHandoffForm);
                Assert.True(Back(window));
                Settle(window);
                Assert.False(model.HasHandoffForm);
                Assert.True(model.HasDecisionReview);
                Assert.Same(handoff, accessibilityFocus);
                Assert.Same(handoff, window.FocusManager.GetFocusedElement());
                Assert.InRange(review.Offset.Y, offset - 1, offset + 1);
                return true;
            }
            finally
            {
                RemoteApp.FocusAccessibilityElement = previous;
                window.Close();
            }
        });
    }

    private static bool Back(Window window)
    {
        var request = new RoutedEventArgs(TopLevel.BackRequestedEvent);
        window.RaiseEvent(request);
        return request.Handled;
    }
}
