// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Remote;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

public sealed class RemoteConnectionResumeTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task TheCurrentLabelExpiresWithoutSendingANewRequest()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            var clock = new InspectionClock();
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, clock);
            int calls = connections.ApiCalls;
            model.SelectedWork = Assert.Single(model.Work);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                RemotePhoneLayoutTests.Settle(window);
                TextBlock status = Assert.Single(view.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Name == "StatusText" && text.IsEffectivelyVisible);
                TextBlock details = Assert.Single(view.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Name == "StatusDetails" && text.IsEffectivelyVisible);

                clock.Advance(TimeSpan.FromSeconds(59));
                model.RefreshFreshness();
                Assert.Equal(ConnectionStates.Current, model.ConnectionState);
                Assert.Equal("Connection current", status.Text);
                clock.Advance(TimeSpan.FromSeconds(1));
                model.RefreshFreshness();
                Assert.Equal(ConnectionStates.Cached, model.ConnectionState);
                Assert.StartsWith("Connection cached", status.Text, StringComparison.Ordinal);
                Assert.Contains("60 seconds old", details.Text, StringComparison.Ordinal);
                Assert.StartsWith("cached from ", model.Freshness, StringComparison.Ordinal);
                Assert.StartsWith("cached", model.Node!.State, StringComparison.Ordinal);
                Assert.Equal("60 seconds old", model.ObservationAge);
                Assert.Same(Assert.Single(model.Work), model.SelectedWork);
                Assert.Equal(calls, connections.ApiCalls);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task ReopeningInAddEstateRefreshesTheSelectedEstateAfterCanceling()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            var clock = new InspectionClock();
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, clock);
            RemoteEstate selected = Assert.IsType<RemoteEstate>(model.Selected);
            await model.AddEstateCommand.ExecuteAsync();
            clock.Advance(TimeSpan.FromMinutes(2));

            model.ResumeConnection();
            Dispatcher.UIThread.RunJobs();
            Assert.True(model.Pairing);
            Assert.Equal(ConnectionStates.Cached, model.ConnectionState);
            Assert.Equal(1, connections.ConnectionsMade);

            var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnChanged(object? sender, PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(RemoteViewModel.Busy) && !model.Busy && connections.ConnectionsMade > 1)
                    refreshed.TrySetResult();
            }

            model.PropertyChanged += OnChanged;
            try
            {
                await model.CancelPairingCommand.ExecuteAsync();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(2, connections.ConnectionsMade);
                await refreshed.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Assert.Same(selected, model.Selected);
                Assert.Equal(ConnectionStates.Current, model.ConnectionState);
                return true;
            }
            finally
            {
                model.PropertyChanged -= OnChanged;
            }
        });
    }

    [Fact]
    public async Task ReopeningDuringAnActionRefreshesAfterTheActionFinishes()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var connections = new FakeConnections(estate.Root)
        {
            EnableSignedWrites = true,
            WaitBeforeReview = async () => { started.TrySetResult(); await finish.Task; },
        };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            RemoteDecisionSeed.Ready(model, "Keep the limit.");
            var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnChanged(object? sender, PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(RemoteViewModel.Busy) && !model.Busy && connections.ConnectionsMade > 1)
                    refreshed.TrySetResult();
            }

            model.PropertyChanged += OnChanged;
            Task writing = model.SubmitDecisionCommand.ExecuteAsync();
            try
            {
                await started.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                model.ResumeConnection();
                Assert.True(model.Busy);
                Assert.Equal(1, connections.ConnectionsMade);
                finish.TrySetResult();
                await writing;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(2, connections.ConnectionsMade);
                await refreshed.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Assert.Equal(ConnectionStates.Current, model.ConnectionState);
                Assert.Single(estate.Load().Current("decision"));
                return true;
            }
            finally
            {
                finish.TrySetResult();
                model.PropertyChanged -= OnChanged;
            }
        });
    }
}
