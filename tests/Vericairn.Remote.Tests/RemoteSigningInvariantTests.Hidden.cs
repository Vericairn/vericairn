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

/// <summary> Finding 3: a review hidden without a page change is revoked.</summary>
public sealed partial class RemoteSigningInvariantTests
{
    // Finding 3: hiding the review without a page change ends its signature in flight.
    [Theory]
    [InlineData("decision", "drawer")]
    [InlineData("decision", "detach")]
    [InlineData("recommendations", "drawer")]
    [InlineData("recommendations", "collapse")]
    [InlineData("act", "drawer")]
    [InlineData("act", "collapse")]
    [InlineData("act", "detach")]
    [InlineData("intervention", "drawer")]
    public async Task HidingTheReviewWithoutAPageChangeEndsItsSignature(string path, string trigger)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope subject = RemoteDecisionSeed.Ask(estate);
        if (path == "intervention") RemoteSigningProgressTests.SeedIntervention(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        var gate = new SigningGate(TestContext.Current.CancellationToken);
        int dispatched = 0;
        connections.DispatchSignedIntervention = submit =>
        {
            Interlocked.Increment(ref dispatched);
            return submit();
        };
        if (path == "intervention") connections.BeforeInterventionSignature = gate.Pause;
        else connections.BeforePresenceSignature = gate.Pause;

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            RuntimeConnection account = model.Selected!.Connection;
            AsyncCommand command = await RemoteSigningProgressTests.PrepareAsync(model, subject, path);
            if (path is "recommendations" or "act") model.SelectedArea = RemoteViewModel.AttentionArea;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            window.Width = 393;
            window.Height = 852;
            RemoteApp.TrackPhoneModel(model);
            RemoteExpander? disclosure = path is "recommendations" or "act" ? BatchDisclosure(view, path) : null;
            if (disclosure is not null)
            {
                disclosure.IsExpanded = true;
                Dispatcher.UIThread.RunJobs();
            }
            int signatures = connections.PresenceKeys.Signatures;
            Task signing = command.ExecuteAsync();
            try
            {
                Task entered = await Task.WhenAny(gate.Entered, signing).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Assert.Same(gate.Entered, entered);
                switch (trigger)
                {
                    case "drawer":
                        view.GetControl<Button>("MenuButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.True(view.GetControl<Grid>("NavigationDrawer").IsVisible);
                        break;
                    case "collapse":
                        disclosure!.IsExpanded = false;
                        break;
                    case "detach":
                        window.Content = null;
                        break;
                }
                Dispatcher.UIThread.RunJobs();
            }
            finally
            {
                gate.Release();
                await signing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                window.Close();
            }

            Assert.Equal(signatures + 1, connections.PresenceKeys.Signatures);
            Assert.Equal(0, connections.SignedWrites);
            Assert.Equal(0, Volatile.Read(ref dispatched));
            Assert.All(connections.LoadDecisions(account), draft => Assert.False(draft.Attempted));
            Assert.All(connections.LoadInterventions(account), receipt => Assert.Null(receipt.Record));
            Assert.Empty(model.AnswerReceipts);
            Assert.Empty(model.ActReceipts);
            return true;
        });
    }

    // Finding 3: the drawer over an exact approval revokes it at once. The approval stays beneath the drawer but cannot be confirmed,
    // and closing the drawer returns to the originating review with the reason beside it.
    [Fact]
    public async Task TheDrawerOverAnExactApprovalRevokesIt()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope subject = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true, RenderPreparedCut = RemoteCutReviewSeed.Render };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            AsyncCommand command = await RemoteSigningProgressTests.PrepareAsync(model, subject, "decision");
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            int signatures = connections.PresenceKeys.Signatures;
            Task signing = command.ExecuteAsync();
            try
            {
                await WaitUntilAsync(model, () => model.HasCutReview, signing);
                Dispatcher.UIThread.RunJobs();
                view.GetControl<Button>("CutReviewMenuButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(view.GetControl<Grid>("NavigationDrawer").IsVisible);
                Assert.True(model.HasCutReview);
                Assert.False(model.ConfirmCutReviewCommand.CanExecute(null));
                await signing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();
                Assert.True(model.HasCutReview);
                view.GetControl<Button>("CloseMenuButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
            }
            finally
            {
                model.CancelCutReview();
                await signing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                window.Close();
            }

            Assert.False(view.GetControl<Grid>("NavigationDrawer").IsVisible);
            Assert.False(model.HasCutReview);
            Assert.True(view.GetControl<ScrollViewer>("DecisionScroll").IsEffectivelyVisible);
            Assert.False(model.MaterialReviewed);
            Assert.Equal(signatures, connections.PresenceKeys.Signatures);
            Assert.Equal(0, connections.SignedWrites);
            Assert.Equal("draft", model.Decision!.State);
            Assert.Contains("left this review", model.DecisionMessage, StringComparison.Ordinal);
            return true;
        });
    }
}
