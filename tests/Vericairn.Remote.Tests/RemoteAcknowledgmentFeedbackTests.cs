// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteAcknowledgmentFeedbackTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AcknowledgmentOutcomeIsVisibleAndAnnouncedOnTheActionScreen(bool defer, bool refused)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        if (refused || !defer)
        {
            AttentionResponse attention = connections.Service.AttentionGet();
            AttentionNotice notice = Assert.Single(attention.Items, item => item.SubjectId == ask.Id);
            if (refused) notice = notice with { Revision = "sha256:" + new string('0', 64) };
            connections.NotificationAttention = attention with
            {
                Items = defer
                    ? attention.Items.Select(item => item.SubjectId == ask.Id ? notice : item).ToArray()
                    : [.. Enumerable.Range(1, 5).Select(index => notice with { SubjectId = $"earlier-notice-{index}", Target = null }), notice],
            };
        }

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            model.SelectedAttention = model.Attention.Single(item => item.SubjectId == ask.Id);
            if (defer) await RemoteDecisionSeed.Open(model, ask);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var announcements = new List<string>();
            var announced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Action<string>? prior = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = message =>
            {
                announcements.Add(message);
                announced.TrySetResult();
            };
            try
            {
                var action = defer ? model.DeferDecisionCommand : model.AcknowledgeCommand;
                var scroll = view.GetControl<ScrollViewer>(defer ? "DecisionScroll" : "AttentionScroll");
                var back = view.GetControl<Button>("BackButton");
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 2);
                window.Width = 393;
                window.Height = 420;
                Settle(window);
                Button button = defer
                    ? Assert.Single(view.GetControl<Panel>("DecisionActions").GetVisualDescendants().OfType<Button>(),
                        candidate => ReferenceEquals(action, candidate.Command))
                    : Assert.Single(scroll.GetVisualDescendants().OfType<Button>(), candidate =>
                        Equals(candidate.Content, "Acknowledge") &&
                        candidate.CommandParameter is AttentionItem item && item.SubjectId == ask.Id);
                double top = button.TranslatePoint(default, scroll)!.Value.Y;
                scroll.Offset += new Vector(0, top);
                Settle(window);
                AssertInViewport(button, scroll);
                Assert.True(scroll.Offset.Y > 0);
                if (defer) Assert.True(back.Focus());
                string reviewStatus = model.DecisionMessage;
                Assert.True(action.CanExecute(null));
                if (defer)
                    await action.ExecuteAsync();
                else
                {
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await announced.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                }
                Settle(window);

                string expected = refused
                    ? "This notice changed or is no longer present. Refresh attention before acknowledging it."
                    : "Acknowledged. This notice remains visible; its work has not changed.";
                var outcome = Assert.Single(scroll.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == expected);
                Assert.True(outcome.IsEffectivelyVisible);
                Assert.Equal(expected, Assert.Single(announcements));
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(outcome));
                Assert.Equal(refused ? "unacknowledged" : "acknowledged", model.SelectedAttention?.AttentionState);
                AssertInViewport(outcome, scroll);
                if (defer)
                {
                    AssertActionFeedback(button, outcome, scroll);
                    Assert.Same(back, window.FocusManager!.GetFocusedElement());
                    Assert.Equal(reviewStatus, view.GetControl<TextBlock>("DecisionOutcome").Text);
                }
                else
                {
                    var row = outcome.FindAncestorOfType<ListBoxItem>();
                    Assert.Equal(ask.Id, Assert.IsType<AttentionItem>(row?.DataContext).SubjectId);
                }

                if (refused)
                {
                    await action.ExecuteAsync();
                    Assert.Equal([expected, expected], announcements);
                }
                return true;
            }
            finally
            {
                RemoteApp.AnnounceSigningStatus = prior;
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 1);
                window.Close();
            }
        });
    }

    [Fact]
    public async Task RequestChangesShowsAndAnnouncesFeedbackBesideItsOwnAction()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var announcements = new List<string>();
            Action<string>? prior = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = announcements.Add;
            try
            {
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 2);
                window.Width = 393;
                window.Height = 480;
                Settle(window);
                var scroll = view.GetControl<ScrollViewer>("DecisionScroll");
                Button button = Assert.Single(scroll.GetVisualDescendants().OfType<Button>(),
                    candidate => ReferenceEquals(model.RequestDecisionChangesCommand, candidate.Command));
                button.BringIntoView();
                Settle(window);
                AssertInViewport(button, scroll);
                string? signingStatus = view.GetControl<TextBlock>("DecisionOutcome").Text;

                await model.RequestDecisionChangesCommand.ExecuteAsync();
                Settle(window);

                var outcome = Assert.Single(scroll.GetVisualDescendants().OfType<TextBlock>(), text =>
                    text.Text?.StartsWith("Request changes on the desktop in Workbench.", StringComparison.Ordinal) == true);
                Assert.True(outcome.IsEffectivelyVisible);
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(outcome));
                AssertActionFeedback(button, outcome, scroll);
                Assert.Equal(signingStatus, view.GetControl<TextBlock>("DecisionOutcome").Text);
                Assert.Equal(outcome.Text, Assert.Single(announcements));
                return true;
            }
            finally
            {
                RemoteApp.AnnounceSigningStatus = prior;
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 1);
                window.Close();
            }
        });
    }

    private static void AssertActionFeedback(Button action, TextBlock outcome, ScrollViewer scroll)
    {
        double afterAction = outcome.TranslatePoint(default, action)!.Value.Y - action.Bounds.Height;
        Assert.InRange(afterAction, 0, 9);
        AssertInViewport(action, scroll);
        if (action.Bounds.Height + afterAction + outcome.Bounds.Height <= scroll.Viewport.Height)
            AssertInViewport(outcome, scroll);
        else
            Assert.InRange(outcome.TranslatePoint(default, scroll)!.Value.Y, 0, scroll.Viewport.Height / 2);
    }
}
