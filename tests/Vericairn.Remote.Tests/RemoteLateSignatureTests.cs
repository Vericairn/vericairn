// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Remote;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

/// <summary>
/// A presence signature belongs to the review on screen in the foreground. Once the app leaves the foreground or that review leaves
/// the screen, no presence prompt starts and a signature that completes late is discarded before anything is kept or sent.
/// </summary>
public sealed class RemoteLateSignatureTests(HeadlessFixture fixture)
{
    private static readonly string[] Paths = ["decision", "exact", "recommendations", "act", "intervention"];
    private static readonly string[] Triggers = ["android-stop", "stop-state", "ios-background", "route", "account", "datacontext"];
    private static readonly string[] Phases = ["before-presence", "during-presence", "after-signature"];

    public static TheoryData<string, string, string> Cases()
    {
        var cases = new TheoryData<string, string, string>();
        foreach (string path in Paths)
        foreach (string trigger in Triggers)
        foreach (string phase in Phases)
        {
            // The exact approval asks for presence only after its on-screen confirmation, and the intervention reads nothing after
            // its signature, so neither has a separate window for these phases.
            if (path == "exact" && phase == "before-presence" || path == "intervention" && phase == "after-signature") continue;
            cases.Add(path, trigger, phase);
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task NothingIsSignedOrSentAfterTheReviewLeavesTheForegroundScreen(string path, string trigger, string phase)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope subject = RemoteDecisionSeed.Ask(estate);
        if (path == "intervention") RemoteSigningProgressTests.SeedIntervention(estate);
        using var connections = new FakeConnections(estate.Root)
        {
            EnableSignedWrites = true,
            RenderPreparedCut = path == "exact" ? RemoteCutReviewSeed.Render : null,
        };
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        var gate = new Gate(cancellation);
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
            model.Estates.Add(new RemoteEstate(account with { Id = Ulid.NewUlid().Value, Address = "192.168.1.21:7443" }));
            AsyncCommand command = await RemoteSigningProgressTests.PrepareAsync(model, subject, path == "exact" ? "decision" : path);
            Assert.True(command.CanExecute(null), model.DecisionEligibility);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            RemoteApp.TrackPhoneModel(model);
            int signatures = connections.PresenceKeys.Signatures;
            int paused = 0;
            switch (phase)
            {
                case "before-presence" when path == "intervention":
                    connections.BeforeApiCall = name =>
                    {
                        if (name == nameof(IEstateApi.PrepareRecordAsync) && Interlocked.Exchange(ref paused, 1) == 0) gate.Pause();
                    };
                    break;
                case "before-presence":
                    connections.BeforeReview = gate.Pause;
                    break;
                case "during-presence" when path == "intervention":
                    connections.BeforeInterventionSignature = gate.Pause;
                    break;
                case "during-presence":
                    connections.BeforePresenceSignature = gate.Pause;
                    break;
                default:
                    // After the signature exists, while the phone reads the runtime's current time before keeping and sending it.
                    connections.BeforeApiCall = name =>
                    {
                        if (name == nameof(IEstateApi.AttentionGetAsync) && !Dispatcher.UIThread.CheckAccess() &&
                            connections.PresenceKeys.Signatures > signatures && Interlocked.Exchange(ref paused, 1) == 0)
                            gate.Pause();
                    };
                    break;
            }

            Task signing = command.ExecuteAsync();
            Task confirmed = Task.CompletedTask;
            try
            {
                if (path == "exact")
                {
                    await WaitUntilAsync(model, () => model.HasCutReview, signing, cancellation);
                    // Confirm and sign lasts until the signature is handed to the client or the attempt stops.
                    confirmed = model.ConfirmCutReviewCommand.ExecuteAsync();
                }
                Task entered = await Task.WhenAny(gate.Entered, signing).WaitAsync(TestTiming.HangTimeout, cancellation);
                Assert.Same(gate.Entered, entered);
                switch (trigger)
                {
                    case "android-stop":
                        // The Android activity's stop callback, on its main thread.
                        RemoteApp.SetNotificationForeground(false);
                        break;
                    case "stop-state":
                        // The managed state change that stop callback makes.
                        model.SetNotificationForeground(false);
                        break;
                    case "ios-background":
                        // The iOS application's entered-background observer, on its main thread.
                        RemoteApp.ObserveAppBackground();
                        break;
                    case "route":
                        // Navigation is held while signing; any route that replaces the review on screen counts.
                        model.Pairing = true;
                        Assert.True(view.GetControl<ScrollViewer>("PairingScroll").IsEffectivelyVisible);
                        break;
                    case "account":
                        model.Selected = model.Estates[1];
                        break;
                    case "datacontext":
                        view.DataContext = new RemoteViewModel(connections, new InspectionClock());
                        break;
                }
            }
            finally
            {
                gate.Release();
                await signing.WaitAsync(TestTiming.HangTimeout, cancellation);
                await confirmed.WaitAsync(TestTiming.HangTimeout, cancellation);
                window.Close();
            }

            Assert.Equal(phase == "before-presence" ? signatures : signatures + 1, connections.PresenceKeys.Signatures);
            Assert.Equal(0, connections.SignedWrites);
            Assert.Equal(0, Volatile.Read(ref dispatched));
            Assert.All(connections.LoadDecisions(account), draft => Assert.False(draft.Attempted));
            Assert.All(connections.LoadInterventions(account), receipt => Assert.Null(receipt.Record));
            Assert.Empty(model.AnswerReceipts);
            Assert.Empty(model.ActReceipts);
            if (path is "decision" or "exact" && trigger is "android-stop" or "stop-state" or "ios-background")
            {
                Assert.Equal("draft", model.Decision!.State);
                Assert.Contains("left this review", model.DecisionMessage, StringComparison.Ordinal);
            }
            return true;
        });
    }

    private static async Task WaitUntilAsync(RemoteViewModel model, Func<bool> condition, Task signing, CancellationToken cancellation)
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
            Task first = await Task.WhenAny(reached.Task, signing).WaitAsync(TestTiming.HangTimeout, cancellation);
            Assert.Same(reached.Task, first);
        }
        finally { model.PropertyChanged -= Changed; }
    }

    private sealed class Gate(CancellationToken cancellation)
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
