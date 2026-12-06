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

public sealed class RemoteUnavailableReviewTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 2)]
    public async Task FirstUnreadableReviewShowsAndAnnouncesTheDesktopRouteBesideOpenSubject(bool home, double textScale)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        if (!home)
        {
            AttentionResponse attention = connections.Service.AttentionGet();
            AttentionNotice notice = Assert.Single(attention.Items, item => item.SubjectId == ask.Id);
            connections.NotificationAttention = attention with
            {
                Items = [.. Enumerable.Range(1, 5).Select(index => notice with { SubjectId = $"earlier-notice-{index}", Target = null }), notice],
            };
        }

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            Assert.Empty(model.DecisionDrafts);
            if (!home) model.SelectedArea = 0;
            connections.FailRecordRead = true;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var announcements = new List<string>();
            Action<string>? previous = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = announcements.Add;
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.Busy) && !model.Busy) finished.TrySetResult();
            };
            try
            {
                RemoteApp.ApplyTextScale(Application.Current!.Resources, textScale);
                window.Width = 393;
                window.Height = 420;
                Settle(window);
                var scroll = view.GetControl<ScrollViewer>(home ? "HomeScroll" : "AttentionScroll");
                var action = Assert.Single(scroll.GetVisualDescendants().OfType<Button>(), button =>
                    Equals(button.Content, "Open subject") && button.CommandParameter is AttentionItem item && item.SubjectId == ask.Id);
                if (!home)
                {
                    // Side by side at the default size; at twice the size the attention card's actions stack.
                    var acknowledge = Assert.Single(scroll.GetVisualDescendants().OfType<Button>(), button =>
                        Equals(button.Content, "Acknowledge") && button.CommandParameter is AttentionItem item && item.SubjectId == ask.Id);
                    Assert.Equal(textScale > 1, acknowledge.TranslatePoint(default, action)!.Value.Y >= action.Bounds.Height);
                }
                scroll.Offset += new Vector(0, action.TranslatePoint(default, scroll)!.Value.Y);
                Settle(window);
                AssertInViewport(action, scroll);

                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await finished.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Settle(window);

                Assert.True(scroll.IsEffectivelyVisible);
                var outcome = Assert.Single(scroll.GetVisualDescendants().OfType<TextBlock>(), text =>
                    text.IsEffectivelyVisible && text.Text?.Contains("In Workbench, open Attention", StringComparison.Ordinal) == true);
                Assert.Contains($"ask {ask.Id}", outcome.Text, StringComparison.Ordinal);
                Assert.Equal(outcome.Text, Assert.Single(announcements));
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(outcome));
                // Directly under the action that caused it, with no other action between them, however the actions are laid out.
                double afterAction = outcome.TranslatePoint(default, action)!.Value.Y - action.Bounds.Height;
                Assert.InRange(afterAction, 0, 9);
                AssertInViewport(action, scroll);
                if (action.Bounds.Height + afterAction + outcome.Bounds.Height <= scroll.Viewport.Height)
                    AssertInViewport(outcome, scroll);
                else
                    Assert.InRange(outcome.TranslatePoint(default, scroll)!.Value.Y, 0, scroll.Viewport.Height / 2);
                Assert.False(model.HasDecisionReview);
                Assert.Empty(model.DecisionDrafts);
                Assert.Equal(0, connections.PreparedCalls);
                Assert.Equal(0, connections.SignedWrites);

                connections.FailRecordRead = false;
                await model.OpenAttentionCommand.ExecuteAsync();
                Settle(window);
                Assert.True(model.HasDecisionReview);
                Assert.Equal(ask.Id, model.Decision!.Review.Subject.Id);
                await model.CloseDecisionCommand.ExecuteAsync();
                Settle(window);
                Assert.False(outcome.IsEffectivelyVisible);
                return true;
            }
            finally
            {
                RemoteApp.AnnounceSigningStatus = previous;
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 1);
                window.Close();
            }
        });
    }
}
