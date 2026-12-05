// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteBatchApprovalNavigationTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task BackFromSecondExactApprovalReturnsToTheBatchSigningAction()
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
            await model.ReadAnswersCommand.ExecuteAsync();
            Assert.Equal(2, model.AnswerChoices.Count);
            model.AnswersReviewed = true;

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
                    expander => Equals(expander.Header, "Answer asks with their recommendations"));
                batch.IsExpanded = true;
                Settle(window);
                var sign = Assert.Single(batch.GetVisualDescendants().OfType<Button>(),
                    button => Equals(button.Content, "Sign the act"));
                sign.BringIntoView();
                Settle(window);
                double offset = attention.Offset.Y;
                Assert.True(offset > 0);
                Assert.True(sign.IsEffectivelyEnabled);

                Task approval = NextApproval();
                Assert.IsAssignableFrom<IInvokeProvider>(Peer(sign).GetProvider<IInvokeProvider>()).Invoke();
                await approval.WaitAsync(TestTiming.HangTimeout, cancellation);
                Settle(window);

                approval = NextApproval();
                var confirm = view.GetControl<Button>("ConfirmCutReviewAction");
                Assert.IsAssignableFrom<IInvokeProvider>(Peer(confirm).GetProvider<IInvokeProvider>()).Invoke();
                await approval.WaitAsync(TestTiming.HangTimeout, cancellation);
                Settle(window);
                Assert.Equal(1, connections.SignedWrites);

                var back = new RoutedEventArgs(TopLevel.BackRequestedEvent);
                window.RaiseEvent(back);
                Assert.True(back.Handled);
                Settle(window);
                Assert.Same(sign, nativeFocus);
                Assert.InRange(attention.Offset.Y, Math.Min(offset, attention.ScrollBarMaximum.Y) - 1,
                    Math.Min(offset, attention.ScrollBarMaximum.Y) + 1);
                Assert.False(model.HasCutReview);
                Assert.Equal(1, connections.SignedWrites);
                return true;
            }
            finally
            {
                model.CancelCutReview();
                RemoteApp.FocusAccessibilityElement = previous;
                window.Close();
            }

            Task NextApproval()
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
        });
    }
}
