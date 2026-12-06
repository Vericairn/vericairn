// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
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
/// A presence signature belongs to the review instance confirmed on screen in the foreground. From 0.9.5 (REMOTE-16) every
/// invalidation revokes that instance, and every step of the attempt checks it: once the app leaves the foreground, the review is
/// hidden or replaced, the account or view changes or a confirmed input changes, no presence prompt starts, a signature that
/// completes late is discarded, and nothing is kept or sent. Each case pairs one invalidation with one step of one signing path.
/// </summary>
public sealed class RemoteLateSignatureTests(HeadlessFixture fixture)
{
    private static readonly string[] Paths = ["decision", "exact", "recommendations", "act", "intervention"];
    private static readonly string[] Triggers =
        ["android-stop", "stop-state", "ios-background", "route", "account", "datacontext", "drawer", "detach", "collapse", "input"];
    private static readonly string[] Phases = ["preflight", "before-presence", "at-confirm", "during-presence", "after-signature", "retention"];

    public static TheoryData<string, string, string> Cases()
    {
        var cases = new TheoryData<string, string, string>();
        foreach (string path in Paths)
        foreach (string trigger in Triggers)
        foreach (string phase in Phases)
        {
            bool batch = path is "recommendations" or "act";
            // The exact approval asks for presence only after its on-screen confirmation, and only it waits at Confirm. The
            // intervention reads nothing after its signature, and only decisions and interventions keep an original before sending.
            // Only a batch has a disclosure to collapse, and an intervention has no input to change.
            if (path == "exact" && phase == "before-presence" || path != "exact" && phase == "at-confirm" ||
                path == "intervention" && phase == "after-signature" || batch && phase == "retention" ||
                trigger == "collapse" && !batch || trigger == "input" && path == "intervention") continue;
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
        var gate = new RemoteSigningInvariantTests.SigningGate(cancellation);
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
            bool batch = path is "recommendations" or "act";
            if (batch) model.SelectedArea = RemoteViewModel.AttentionArea;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            window.Width = 393;
            window.Height = 852;
            RemoteApp.TrackPhoneModel(model);
            if (batch)
            {
                RemoteSigningInvariantTests.BatchDisclosure(view, path).IsExpanded = true;
                Dispatcher.UIThread.RunJobs();
            }
            int signatures = connections.PresenceKeys.Signatures;
            int paused = 0;
            int triggered = 0;
            switch (phase)
            {
                case "preflight":
                    // The last read of each preflight on the interface thread, before the runtime is asked to prepare the record.
                    string read = path == "intervention" ? nameof(IEstateApi.GoalAsync) : nameof(IEstateApi.AttentionGetAsync);
                    connections.BeforeApiCall = name =>
                    {
                        if (name == read && Dispatcher.UIThread.CheckAccess() && Interlocked.Exchange(ref triggered, 1) == 0)
                            Leave(trigger, path, model, view, window, connections);
                    };
                    break;
                case "before-presence" when path == "intervention":
                    connections.BeforeApiCall = name =>
                    {
                        if (name == nameof(IEstateApi.PrepareRecordAsync) && Interlocked.Exchange(ref paused, 1) == 0) gate.Pause();
                    };
                    break;
                case "before-presence":
                    connections.BeforeReview = gate.Pause;
                    break;
                case "at-confirm":
                    break;
                case "during-presence" when path == "intervention":
                    connections.BeforeInterventionSignature = gate.Pause;
                    break;
                case "during-presence":
                    connections.BeforePresenceSignature = gate.Pause;
                    break;
                case "retention":
                    // While the signed original is kept, before it can be dispatched.
                    connections.BeforeSavingDecision = draft =>
                    {
                        if (draft.Attempted && !Dispatcher.UIThread.CheckAccess() && Interlocked.Exchange(ref paused, 1) == 0) gate.Pause();
                    };
                    connections.BeforeSavingIntervention = receipt =>
                    {
                        if (receipt.Record is not null && !Dispatcher.UIThread.CheckAccess() && Interlocked.Exchange(ref paused, 1) == 0) gate.Pause();
                    };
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
                if (path == "exact" && phase != "preflight")
                {
                    await RemoteSigningInvariantTests.WaitUntilAsync(model, () => model.HasCutReview, signing);
                    if (phase == "at-confirm")
                    {
                        Leave(trigger, path, model, view, window, connections);
                        Dispatcher.UIThread.RunJobs();
                        // Nothing confirms a revoked approval, even one that is still beneath the drawer.
                        Assert.False(model.ConfirmCutReviewCommand.CanExecute(null));
                        confirmed = model.ConfirmCutReviewCommand.ExecuteAsync();
                    }
                    // Confirm and sign lasts until the signature is handed to the client or the attempt stops.
                    else confirmed = model.ConfirmCutReviewCommand.ExecuteAsync();
                }
                if (phase is not ("preflight" or "at-confirm"))
                {
                    Task entered = await Task.WhenAny(gate.Entered, signing).WaitAsync(TestTiming.HangTimeout, cancellation);
                    Assert.Same(gate.Entered, entered);
                    Leave(trigger, path, model, view, window, connections);
                }
            }
            finally
            {
                gate.Release();
                await signing.WaitAsync(TestTiming.HangTimeout, cancellation);
                await confirmed.WaitAsync(TestTiming.HangTimeout, cancellation);
                connections.BeforeApiCall = null;
                if (model.HasCutReview) model.CancelCutReview();
                window.Close();
            }

            if (phase == "preflight") Assert.Equal(1, triggered);
            bool signedBefore = phase is "during-presence" or "after-signature" or "retention";
            Assert.Equal(signedBefore ? signatures + 1 : signatures, connections.PresenceKeys.Signatures);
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
            // Nothing regains eligibility without a new confirmation.
            Assert.False(model.SubmitDecisionCommand.CanExecute(null) || model.SignAnswersCommand.CanExecute(null) || model.SignActCommand.CanExecute(null));
            return true;
        });
    }

    private static readonly string[] RuntimeAnswers = ["refusal", "receipt", "uncertain"];

    public static TheoryData<string, string, string> AfterDispatchCases()
    {
        var cases = new TheoryData<string, string, string>();
        foreach (string path in Paths)
        foreach (string trigger in Triggers)
        foreach (string answer in RuntimeAnswers)
        {
            if (trigger == "collapse" && path is not ("recommendations" or "act") || trigger == "input" && path == "intervention") continue;
            cases.Add(path, trigger, answer);
        }
        return cases;
    }

    /// <summary>
    /// The phase after dispatch: the signed request has left the phone, so a revocation stops nothing. The runtime's answer, whether
    /// a receipt, a refusal with its code, message and findings, or an uncertain transport failure, is what Remote shows and keeps.
    /// </summary>
    [Theory]
    [MemberData(nameof(AfterDispatchCases))]
    public async Task TheRuntimesAnswerIsKeptWhenTheReviewLeavesAfterDispatch(string path, string trigger, string answer)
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
        var gate = new RemoteSigningInvariantTests.SigningGate(cancellation);
        var refusal = new Problem("after-dispatch-refusal", "The runtime refused the signed record it received.",
            [new FindingDto("error", "after-dispatch-finding", "record", "The finding the runtime returned with its refusal.")]);
        int paused = 0;
        int submitted = 0;
        WriteOutcome Answer(Func<WriteOutcome> submit)
        {
            // The request is in flight when the review leaves; the runtime answers afterwards.
            if (Interlocked.Exchange(ref paused, 1) == 0) gate.Pause();
            if (answer == "refusal") return WriteOutcome.Fail(refusal);
            Interlocked.Increment(ref submitted);
            WriteOutcome written = submit();
            if (answer == "uncertain") throw new HttpRequestException("The signed write response was lost.");
            return written;
        }
        connections.DispatchSigned = Answer;
        connections.DispatchSignedIntervention = Answer;

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            RuntimeConnection account = model.Selected!.Connection;
            model.Estates.Add(new RemoteEstate(account with { Id = Ulid.NewUlid().Value, Address = "192.168.1.21:7443" }));
            AsyncCommand command = await RemoteSigningProgressTests.PrepareAsync(model, subject, path == "exact" ? "decision" : path);
            Assert.True(command.CanExecute(null), model.DecisionEligibility);
            bool batch = path is "recommendations" or "act";
            if (batch) model.SelectedArea = RemoteViewModel.AttentionArea;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            window.Width = 393;
            window.Height = 852;
            RemoteApp.TrackPhoneModel(model);
            if (batch)
            {
                RemoteSigningInvariantTests.BatchDisclosure(view, path).IsExpanded = true;
                Dispatcher.UIThread.RunJobs();
            }

            Task signing = command.ExecuteAsync();
            Task confirmed = Task.CompletedTask;
            try
            {
                if (path == "exact")
                {
                    await RemoteSigningInvariantTests.WaitUntilAsync(model, () => model.HasCutReview, signing);
                    confirmed = model.ConfirmCutReviewCommand.ExecuteAsync();
                }
                Task entered = await Task.WhenAny(gate.Entered, signing).WaitAsync(TestTiming.HangTimeout, cancellation);
                Assert.Same(gate.Entered, entered);
                Leave(trigger, path, model, view, window, connections);
                Dispatcher.UIThread.RunJobs();
            }
            finally
            {
                gate.Release();
                await signing.WaitAsync(TestTiming.HangTimeout, cancellation);
                await confirmed.WaitAsync(TestTiming.HangTimeout, cancellation);
                if (model.HasCutReview) model.CancelCutReview();
                window.Close();
            }

            Assert.Equal(1, paused);
            Assert.Equal(answer == "refusal" ? 0 : 1, Volatile.Read(ref submitted));
            const string left = "left this review";
            switch (path)
            {
                case "decision" or "exact":
                {
                    RemoteDecisionDraft kept = Assert.Single(connections.LoadDecisions(account));
                    Assert.True(kept.Attempted);
                    Assert.DoesNotContain(left, kept.Message, StringComparison.Ordinal);
                    if (answer == "refusal")
                    {
                        Assert.Equal("rejected", kept.State);
                        Assert.Equal(refusal.Code, kept.Problem?.Code);
                        Assert.Contains(refusal.Message, kept.Message, StringComparison.Ordinal);
                        Assert.Contains("after-dispatch-finding: " + refusal.Findings[0].Message, kept.Message, StringComparison.Ordinal);
                    }
                    else if (answer == "receipt")
                    {
                        Assert.Equal(connections.LastWritten!.Id, kept.Receipt?.Id);
                        Assert.NotEqual("rejected", kept.State);
                    }
                    else
                    {
                        Assert.Equal("uncertain", kept.State);
                        Assert.Null(kept.Receipt);
                        Assert.StartsWith("Uncertain:", kept.Message, StringComparison.Ordinal);
                    }
                    break;
                }
                case "intervention":
                {
                    RemoteInterventionReceipt kept = Assert.Single(connections.LoadInterventions(account));
                    Assert.NotNull(kept.Record);
                    Assert.DoesNotContain(left, kept.Observation, StringComparison.Ordinal);
                    if (answer == "refusal")
                    {
                        Assert.Equal("rejected", kept.State);
                        Assert.Contains(refusal.Message, kept.Observation, StringComparison.Ordinal);
                        Assert.Contains("after-dispatch-finding: " + refusal.Findings[0].Message, kept.Observation, StringComparison.Ordinal);
                    }
                    else if (answer == "receipt") Assert.NotEqual("rejected", kept.State);
                    else Assert.Equal("uncertain", kept.State);
                    break;
                }
                default:
                {
                    string message = path == "act" ? model.ActMessage : model.AnswerMessage;
                    IReadOnlyList<string> receipts = path == "act" ? model.ActReceipts : model.AnswerReceipts;
                    if (answer == "receipt")
                    {
                        // The sent record keeps its receipt; a later record of the act is stopped by the revocation.
                        Assert.Contains(receipts, receipt => receipt.Contains(connections.LastWritten!.Id, StringComparison.Ordinal));
                        break;
                    }
                    Assert.Empty(receipts);
                    Assert.DoesNotContain(left, message, StringComparison.Ordinal);
                    if (answer == "refusal")
                    {
                        Assert.Contains(refusal.Message, message, StringComparison.Ordinal);
                        // A refusal is not an unsigned act: the choices are read again rather than kept as if nothing had left.
                        Assert.Contains(path == "act" ? "Read the ready items again" : "Read the asks again", message, StringComparison.Ordinal);
                    }
                    else Assert.Contains("could not be reached or answered unreadably", message, StringComparison.Ordinal);
                    break;
                }
            }
            return true;
        });
    }

    private static void Leave(string trigger, string path, RemoteViewModel model, RemoteView view, Window window, FakeConnections connections)
    {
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
                // Any route that replaces the review on screen counts.
                model.Pairing = true;
                Assert.True(view.GetControl<ScrollViewer>("PairingScroll").IsEffectivelyVisible);
                break;
            case "account":
                model.Selected = model.Estates[1];
                break;
            case "datacontext":
                view.DataContext = new RemoteViewModel(connections, new InspectionClock());
                break;
            case "drawer":
                // The drawer covers the review and removes it from the accessibility tree without changing the page.
                view.GetControl<Button>(model.HasCutReview ? "CutReviewMenuButton" : "MenuButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(view.GetControl<Grid>("NavigationDrawer").IsVisible);
                break;
            case "detach":
                window.Content = null;
                break;
            case "collapse":
                RemoteSigningInvariantTests.BatchDisclosure(view, path).IsExpanded = false;
                break;
            case "input":
                // A confirmed input changes under the attempt.
                if (path == "act") model.ActStake = "high";
                else if (path == "recommendations") model.AnswerStake = "high";
                else model.DecisionStatement = "Different words after confirmation.";
                break;
        }
    }

    private static Task WaitUntilAsync(RemoteViewModel model, Func<bool> condition, Task signing) =>
        RemoteSigningInvariantTests.WaitUntilAsync(model, condition, signing);
}
