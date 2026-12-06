// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed partial class RemoteReviewFeedbackTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeclinedDecisionPresenceRevealsTheOutcomeByTheSigningAction(bool exact)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        if (exact) connections.RenderPreparedCut = RemoteCutReviewSeed.Render;
        int presenceRequests = 0;
        connections.BeforePresenceSignature = () => Interlocked.Increment(ref presenceRequests);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            const string words = "Keep the limit.";
            RemoteDecisionSeed.Ready(model, words);
            connections.PresenceKeys.Decline = true;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var announcements = new List<string>();
            Action<string>? previous = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = announcements.Add;
            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            model.PropertyChanged += Observe;
            try
            {
                Enlarge(window);
                var decision = view.GetControl<ScrollViewer>("DecisionScroll");
                Button sign = RevealAction(window, decision, model.SubmitDecisionCommand);
                CancellationToken cancellation = TestContext.Current.CancellationToken;
                await RemoteDrawerTests.Tap(window, sign);
                if (exact)
                {
                    await opened.Task.WaitAsync(TestTiming.HangTimeout, cancellation);
                    Settle(window);
                    Assert.Equal(0, Volatile.Read(ref presenceRequests));
                    var cut = view.GetControl<ScrollViewer>("CutReviewScroll");
                    Button confirm = RevealAction(window, cut, model.ConfirmCutReviewCommand);
                    await RemoteDrawerTests.Tap(window, confirm);
                }
                await finished.Task.WaitAsync(TestTiming.HangTimeout, cancellation);
                Settle(window);

                Assert.True(decision.IsEffectivelyVisible);
                Assert.Equal(1, Volatile.Read(ref presenceRequests));
                Assert.Equal(0, connections.SignedWrites);
                Assert.Equal(words, model.DecisionStatement);
                Assert.False(model.MaterialReviewed);
                Assert.StartsWith("Presence was not confirmed.", model.DecisionReviewReset, StringComparison.Ordinal);
                var outcome = view.GetControl<TextBlock>("DecisionOutcome");
                Assert.StartsWith("Nothing was signed or sent:", outcome.Text, StringComparison.Ordinal);
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(outcome));
                Assert.Single(announcements, message => message == outcome.Text);
                AssertInViewport(sign, decision);
                double top = outcome.TranslatePoint(default, decision)!.Value.Y;
                Assert.InRange(top, 0, decision.Viewport.Height - 1);
                return true;
            }
            finally
            {
                model.PropertyChanged -= Observe;
                model.CancelCutReview();
                RemoteApp.AnnounceSigningStatus = previous;
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 1);
                window.Close();
            }

            void Observe(object? sender, PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(model.HasCutReview) && model.HasCutReview) opened.TrySetResult();
                if (args.PropertyName == nameof(model.Busy) && !model.Busy) finished.TrySetResult();
            }
        });
    }
}
