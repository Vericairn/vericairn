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

/// <summary>
/// From 0.9.5 (REMOTE-16): a signing attempt is bound to one review instance. Any invalidation revokes it at once, every step of the
/// attempt checks it, and nothing regains eligibility without a new confirmation. Each case reproduces one of the fourteenth review's
/// blocking signing findings.
/// </summary>
public sealed partial class RemoteSigningInvariantTests(HeadlessFixture fixture)
{
    // Finding 1: a review that leaves while preflight reads the runtime must not become the baseline of the signature.
    [Theory]
    [InlineData("decision", "background")]
    [InlineData("decision", "route")]
    [InlineData("decision", "datacontext")]
    [InlineData("recommendations", "background")]
    [InlineData("recommendations", "datacontext")]
    [InlineData("act", "background")]
    [InlineData("act", "route")]
    [InlineData("intervention", "background")]
    [InlineData("intervention", "datacontext")]
    public async Task AReviewLeftDuringPreflightIsNeverAdopted(string path, string trigger)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope subject = RemoteDecisionSeed.Ask(estate);
        if (path == "intervention") RemoteSigningProgressTests.SeedIntervention(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        int dispatched = 0;
        connections.DispatchSignedIntervention = submit =>
        {
            Interlocked.Increment(ref dispatched);
            return submit();
        };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            RuntimeConnection account = model.Selected!.Connection;
            AsyncCommand command = await RemoteSigningProgressTests.PrepareAsync(model, subject, path);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            RemoteApp.TrackPhoneModel(model);
            int signatures = connections.PresenceKeys.Signatures;
            // The last read of each preflight on the interface thread, before the runtime is asked to prepare the record.
            string preflight = path == "intervention" ? nameof(IEstateApi.GoalAsync) : nameof(IEstateApi.AttentionGetAsync);
            int armed = 1;
            connections.BeforeApiCall = name =>
            {
                if (name == preflight && Dispatcher.UIThread.CheckAccess() && Interlocked.Exchange(ref armed, 0) == 1)
                    Leave(trigger, model, view, connections);
            };
            try
            {
                Assert.True(command.CanExecute(null), model.DecisionEligibility);
                await command.ExecuteAsync().WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            }
            finally
            {
                connections.BeforeApiCall = null;
                window.Close();
            }

            Assert.Equal(0, armed);
            Assert.Equal(signatures, connections.PresenceKeys.Signatures);
            Assert.Equal(0, connections.SignedWrites);
            Assert.Equal(0, Volatile.Read(ref dispatched));
            Assert.All(connections.LoadDecisions(account), draft => Assert.False(draft.Attempted));
            Assert.All(connections.LoadInterventions(account), receipt => Assert.Null(receipt.Record));
            if (path == "decision" && trigger == "background")
            {
                Assert.Equal("draft", model.Decision!.State);
                Assert.Contains("left this review", model.DecisionMessage, StringComparison.Ordinal);
            }
            return true;
        });
    }

    // Finding 1, batches: a batch confirmation covers every record of the act. Leaving after one record must stop the next.
    [Theory]
    [InlineData("recommendations")]
    [InlineData("act")]
    public async Task LeavingWhileABatchRecordCompletesStopsTheNextRecord(string path)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope first = RemoteDecisionSeed.Ask(estate);
        RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            AsyncCommand command = await RemoteSigningProgressTests.PrepareAsync(model, first, path);
            Assert.Equal(2, path == "act" ? model.ActChoices.Count(c => c.Choice == "sign") : model.AnswerChoices.Count(c => c.Selected));
            (Window window, RemoteView _) = RemoteFixtures.Show(model);
            RemoteApp.TrackPhoneModel(model);
            int signatures = connections.PresenceKeys.Signatures;
            int left = 0;
            connections.AfterWrite = () =>
            {
                if (Interlocked.Exchange(ref left, 1) == 0)
                    Dispatcher.UIThread.Invoke(() => RemoteApp.SetNotificationForeground(false));
            };
            try
            {
                Assert.True(command.CanExecute(null));
                await command.ExecuteAsync().WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            }
            finally
            {
                connections.AfterWrite = null;
                window.Close();
            }

            Assert.Equal(1, left);
            Assert.Equal(signatures + 1, connections.PresenceKeys.Signatures);
            Assert.Equal(1, connections.SignedWrites);
            return true;
        });
    }

    internal static void Leave(string trigger, RemoteViewModel model, RemoteView view, FakeConnections connections)
    {
        switch (trigger)
        {
            case "background":
                RemoteApp.SetNotificationForeground(false);
                break;
            case "route":
                model.Pairing = true;
                break;
            case "datacontext":
                view.DataContext = new RemoteViewModel(connections, new InspectionClock());
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(trigger), trigger, "Unknown trigger.");
        }
    }

    internal static RemoteExpander BatchDisclosure(RemoteView view, string path) => view.GetControl<ScrollViewer>("AttentionScroll")
        .GetVisualDescendants().OfType<RemoteExpander>()
        .Single(expander => Avalonia.Automation.AutomationProperties.GetName(expander) ==
            (path == "act" ? "Ready items: one reviewed act" : "Answer asks with their recommendations"));

    internal static async Task WaitUntilAsync(RemoteViewModel model, Func<bool> condition, Task signing)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed(object? sender, PropertyChangedEventArgs args)
        {
            if (condition()) reached.TrySetResult();
        }
        model.PropertyChanged += Changed;
        try
        {
            if (condition()) return;
            Task first = await Task.WhenAny(reached.Task, signing).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            Assert.Same(reached.Task, first);
        }
        finally { model.PropertyChanged -= Changed; }
    }

    /// <summary>Pauses the signing thread at a phase until the test releases it.</summary>
    internal sealed class SigningGate(CancellationToken cancellation)
    {
        private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Entered => entered.Task;

        public void Pause()
        {
            entered.TrySetResult();
            released.Task.WaitAsync(TestTiming.HangTimeout, cancellation).GetAwaiter().GetResult();
        }

        public void Release() => released.TrySetResult();
    }
}
