// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Diagnostics;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteBatchApprovalNavigationTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData("Answer asks with their recommendations", 1, false)]
    [InlineData("Answer asks with their recommendations", 2, false)]
    [InlineData("Answer asks with their recommendations", 2, true)]
    [InlineData("Ready items: one reviewed act", 1, false)]
    [InlineData("Ready items: one reviewed act", 2, false)]
    [InlineData("Ready items: one reviewed act", 2, true)]
    public async Task BackFromExactApprovalReturnsToTheBatchSigningAction(string section, int approvalNumber, bool deferRestoration)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        _ = RemoteDecisionSeed.Ask(estate);
        _ = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root)
        {
            EnableSignedWrites = true,
            RenderPreparedCut = RemoteCutReviewSeed.Render,
        };

        await fixture.UiAsync(async () =>
        {
            var cancellation = TestContext.Current.CancellationToken;
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            if (section == "Answer asks with their recommendations")
            {
                await model.ReadAnswersCommand.ExecuteAsync();
                Assert.Equal(2, model.AnswerChoices.Count);
                model.AnswersReviewed = true;
            }
            else
            {
                await model.ReadActCommand.ExecuteAsync();
                Assert.Equal(2, model.ActChoices.Count);
                model.ActReviewed = true;
            }

            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            Action<Control>? previous = RemoteApp.FocusAccessibilityElement;
            Control? nativeFocus = null;
            RemoteApp.FocusAccessibilityElement = control => nativeFocus = control;
            try
            {
                window.Width = 393;
                window.Height = 620;
                var attention = view.GetControl<ScrollViewer>("AttentionScroll");
                var batch = Assert.Single(attention.GetVisualDescendants().OfType<Expander>(),
                    expander => Equals(expander.Header, section));
                batch.IsExpanded = true;
                Settle(window);
                var sign = Assert.Single(batch.GetVisualDescendants().OfType<Button>(),
                    button => Equals(button.Content, "Sign the act"));
                sign.BringIntoView();
                Settle(window);
                double offset = attention.Offset.Y;
                Assert.True(offset > 0);
                Assert.True(sign.IsEffectivelyEnabled);

                Task approval = NextApproval(model);
                Assert.IsAssignableFrom<IInvokeProvider>(Peer(sign).GetProvider<IInvokeProvider>()).Invoke();
                await approval.WaitAsync(TestTiming.HangTimeout, cancellation);
                Settle(window);

                if (approvalNumber == 2)
                {
                    approval = NextApproval(model);
                    var confirm = view.GetControl<Button>("ConfirmCutReviewAction");
                    Assert.IsAssignableFrom<IInvokeProvider>(Peer(confirm).GetProvider<IInvokeProvider>()).Invoke();
                    if (deferRestoration)
                    {
                        // Let the write and next approval advance while Loaded-priority restoration is still queued.
                        var elapsed = Stopwatch.StartNew();
                        while (!approval.IsCompleted && elapsed.Elapsed < TestTiming.HangTimeout)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
                            Thread.Yield();
                        }
                        Assert.True(approval.IsCompleted, "The second approval must open before deferred focus restoration.");
                    }
                    await approval.WaitAsync(TestTiming.HangTimeout, cancellation);
                    Settle(window);
                }
                Assert.Equal(approvalNumber - 1, connections.SignedWrites);
                Assert.Equal("Back to Attention", Peer(view.GetControl<Button>("BackButton")).GetName());
                Assert.Equal("Cancel, back to Attention", Peer(view.GetControl<Button>("CancelCutReviewAction")).GetName());

                var back = new RoutedEventArgs(TopLevel.BackRequestedEvent);
                window.RaiseEvent(back);
                Assert.True(back.Handled);
                Settle(window);
                Assert.Same(sign, nativeFocus);
                Assert.True(batch.IsExpanded);
                Assert.InRange(attention.Offset.Y, Math.Min(offset, attention.ScrollBarMaximum.Y) - 1,
                    Math.Min(offset, attention.ScrollBarMaximum.Y) + 1);
                Assert.False(model.HasCutReview);
                Assert.Equal(approvalNumber - 1, connections.SignedWrites);
                return true;
            }
            finally
            {
                model.CancelCutReview();
                RemoteApp.FocusAccessibilityElement = previous;
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LeavingExactApprovalUnsignedKeepsTheBatchChoicesAndClearsConfirmation(bool readyItems, bool declinePresence)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        _ = RemoteDecisionSeed.Ask(estate);
        string excluded = RemoteDecisionSeed.Ask(estate).Id;
        const string dismissalReason = "The original request is no longer needed.";
        string? dismissed = readyItems ? estate.Add("operator-request", estate.BuilderId,
            RemoteOperatorActTests.RequestBody(estate, 1).ToJsonString(),
            estate.Load().Current("work-order").Single().Reference).Id : null;
        using var connections = new FakeConnections(estate.Root)
        {
            EnableSignedWrites = true,
            RenderPreparedCut = RemoteCutReviewSeed.Render,
        };
        await fixture.UiAsync(async () =>
        {
            var cancellation = TestContext.Current.CancellationToken;
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            var read = readyItems ? model.ReadActCommand : model.ReadAnswersCommand;
            var sign = readyItems ? model.SignActCommand : model.SignAnswersCommand;
            await read.ExecuteAsync();
            if (readyItems)
            {
                Assert.Single(model.ActChoices, choice => choice.Item.Subject.Id == excluded).Choice = "wait";
                RemoteActChoice request = Assert.Single(model.ActChoices, choice => choice.Item.Subject.Id == dismissed);
                request.Choice = "dismiss";
                request.Reason = dismissalReason;
                model.ActReviewed = true;
            }
            else
            {
                Assert.Single(model.AnswerChoices, choice => choice.Item.Ask.Id == excluded).Selected = false;
                model.AnswersReviewed = true;
            }

            int presenceRequests = 0;
            connections.BeforePresenceSignature = () => Interlocked.Increment(ref presenceRequests);
            connections.PresenceKeys.Decline = declinePresence;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                Assert.True(sign.CanExecute(null));
                Task approval = NextApproval(model);
                Task signing = sign.ExecuteAsync();
                await approval.WaitAsync(TestTiming.HangTimeout, cancellation);
                Settle(window);
                Assert.True(view.GetControl<ScrollViewer>("CutReviewScroll").IsEffectivelyVisible);
                Assert.Equal(0, presenceRequests);

                if (declinePresence)
                {
                    await model.ConfirmCutReviewCommand.ExecuteAsync();
                }
                else
                {
                    var back = new RoutedEventArgs(TopLevel.BackRequestedEvent);
                    window.RaiseEvent(back);
                    Assert.True(back.Handled);
                }
                await signing.WaitAsync(TestTiming.HangTimeout, cancellation);
                Settle(window);

                Assert.True(view.GetControl<ScrollViewer>("AttentionScroll").IsEffectivelyVisible);
                Assert.Equal(declinePresence ? 1 : 0, presenceRequests);
                Assert.Equal(0, connections.SignedWrites);
                Assert.False(sign.CanExecute(null));
                string reset = readyItems ? model.ActReviewReset : model.AnswerReviewReset;
                Assert.StartsWith(declinePresence ? "Presence was not confirmed" : "The exact approval was closed", reset, StringComparison.Ordinal);
                if (readyItems)
                {
                    Assert.False(model.ActReviewed);
                    Assert.Equal("wait", Assert.Single(model.ActChoices, choice => choice.Item.Subject.Id == excluded).Choice);
                    RemoteActChoice request = Assert.Single(model.ActChoices, choice => choice.Item.Subject.Id == dismissed);
                    Assert.Equal("dismiss", request.Choice);
                    Assert.Equal(dismissalReason, request.Reason);
                }
                else
                {
                    Assert.False(model.AnswersReviewed);
                    Assert.False(Assert.Single(model.AnswerChoices, choice => choice.Item.Ask.Id == excluded).Selected);
                }
                return true;
            }
            finally
            {
                model.CancelCutReview();
                window.Close();
            }
        });
    }

    private static Task NextApproval(RemoteViewModel model)
    {
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.PropertyChanged += Changed;
        return arrived.Task;

        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName != nameof(model.HasCutReview) || !model.HasCutReview) return;
            model.PropertyChanged -= Changed;
            arrived.TrySetResult();
        }
    }
}
