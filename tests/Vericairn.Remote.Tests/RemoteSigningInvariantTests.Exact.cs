// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Remote;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

/// <summary> Finding 2: an exact approval is a stage of one review instance and never outlives it.</summary>
public sealed partial class RemoteSigningInvariantTests
{
    // Finding 2: leaving the foreground ends an exact approval waiting for confirmation; returning cannot confirm it.
    [Theory]
    [InlineData("android-stop")]
    [InlineData("ios-background")]
    public async Task AnExactApprovalLeftForTheBackgroundCannotBeConfirmed(string trigger)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope subject = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true, RenderPreparedCut = RemoteCutReviewSeed.Render };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            AsyncCommand command = await RemoteSigningProgressTests.PrepareAsync(model, subject, "decision");
            (Window window, RemoteView _) = RemoteFixtures.Show(model);
            RemoteApp.TrackPhoneModel(model);
            int signatures = connections.PresenceKeys.Signatures;
            Task signing = command.ExecuteAsync();
            try
            {
                await WaitUntilAsync(model, () => model.HasCutReview, signing);
                if (trigger == "android-stop") RemoteApp.SetNotificationForeground(false);
                else RemoteApp.ObserveAppBackground();
                // The approval can no longer be confirmed, and it leaves the screen.
                Assert.False(model.ConfirmCutReviewCommand.CanExecute(null));
                Dispatcher.UIThread.RunJobs();
                Assert.False(model.HasCutReview);
                RemoteApp.SetNotificationForeground(true);
                Dispatcher.UIThread.RunJobs();
                if (model.ConfirmCutReviewCommand.CanExecute(null)) _ = model.ConfirmCutReviewCommand.ExecuteAsync();
                await signing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            }
            finally
            {
                model.CancelCutReview();
                await signing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                window.Close();
            }

            Assert.False(model.HasCutReview);
            Assert.Equal(signatures, connections.PresenceKeys.Signatures);
            Assert.Equal(0, connections.SignedWrites);
            Assert.Equal("draft", model.Decision!.State);
            Assert.Contains("left this review", model.DecisionMessage, StringComparison.Ordinal);
            return true;
        });
    }

    // Finding 2: a preparation that returns after Remote left the foreground opens no approval page.
    [Fact]
    public async Task APreparationReturningAfterTheBackgroundOpensNoApproval()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope subject = RemoteDecisionSeed.Ask(estate);
        var preparing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var connections = new FakeConnections(estate.Root)
        {
            EnableSignedWrites = true,
            RenderPreparedCut = RemoteCutReviewSeed.Render,
            WaitBeforeReview = () =>
            {
                preparing.TrySetResult();
                return resume.Task;
            },
        };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            AsyncCommand command = await RemoteSigningProgressTests.PrepareAsync(model, subject, "decision");
            (Window window, RemoteView _) = RemoteFixtures.Show(model);
            RemoteApp.TrackPhoneModel(model);
            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.HasCutReview) && model.HasCutReview) opened.TrySetResult();
            };
            Task signing = command.ExecuteAsync();
            try
            {
                Task first = await Task.WhenAny(preparing.Task, signing).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Assert.Same(preparing.Task, first);
                RemoteApp.SetNotificationForeground(false);
                RemoteApp.SetNotificationForeground(true);
                Dispatcher.UIThread.RunJobs();
                resume.TrySetResult();
                await Task.WhenAny(opened.Task, signing).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            }
            finally
            {
                resume.TrySetResult();
                model.CancelCutReview();
                await signing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                window.Close();
            }

            Assert.False(opened.Task.IsCompleted);
            Assert.Equal(0, connections.SignedWrites);
            Assert.Contains("left this review", model.DecisionMessage, StringComparison.Ordinal);
            return true;
        });
    }
}
