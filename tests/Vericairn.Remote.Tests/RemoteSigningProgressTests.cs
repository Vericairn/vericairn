// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Vericairn.Presentation;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Remote;

namespace Vericairn.Remote.Tests;

public sealed class RemoteSigningProgressTests(HeadlessFixture fixture)
{
    private const string Preparing = "Preparing…";
    private const string Waiting = "Waiting for your presence…";
    private const string Submitting = "Submitting…";

    [Fact]
    public async Task TheViewShowsSigningProgressUntilTheResult()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            AsyncCommand command = await PrepareAsync(model, ask, "decision");
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var presence = new SigningGate(TestContext.Current.CancellationToken);
            connections.BeforePresenceSignature = presence.Pause;
            try
            {
                Grid? row = view.FindControl<Grid>("SigningProgress");
                Assert.NotNull(row);
                ProgressBar indicator = Assert.Single(row.Children.OfType<ProgressBar>());
                TextBlock status = Assert.Single(row.Children.OfType<TextBlock>());
                Assert.False(row.IsEffectivelyVisible);

                Task signing = command.ExecuteAsync();
                try
                {
                    await presence.WaitAsync();
                    Assert.True(row.IsEffectivelyVisible);
                    Assert.True(indicator.IsEffectivelyVisible);
                    Assert.True(indicator.IsIndeterminate);
                    Assert.True(status.IsEffectivelyVisible);
                    Assert.Equal(Waiting, status.Text);
                }
                finally
                {
                    presence.Release();
                    await signing;
                }

                Assert.False(row.IsEffectivelyVisible);
                Assert.Empty(status.Text!);
            }
            finally { window.Close(); }
            return true;
        });
    }

    [Fact]
    public async Task TheViewMarksTheSigningStatusAsAPoliteLiveRegion()
    {
        await fixture.UiAsync(() =>
        {
            var view = new RemoteView();
            Grid? row = view.FindControl<Grid>("SigningProgress");
            Assert.NotNull(row);
            TextBlock status = Assert.Single(row.Children.OfType<TextBlock>());
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(status));
            return Task.FromResult(true);
        });
    }

    [Fact]
    public async Task TheViewCallsTheVoiceOverBridgeForEachSigningPhaseAndTheDecisionOutcome()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            AsyncCommand command = await PrepareAsync(model, ask, "decision");
            (Window window, _) = RemoteFixtures.Show(model);
            var announcements = new List<string>();
            Action<string>? previous = RemoteApp.AnnounceSigningStatus;
            // The iOS head installs its UIKit announcement in this callback. Stand in for it on the headless platform.
            RemoteApp.AnnounceSigningStatus = announcements.Add;
            try
            {
                await command.ExecuteAsync();
                Assert.Equal([Preparing, Waiting, Submitting, model.DecisionMessage], announcements);
            }
            finally
            {
                RemoteApp.AnnounceSigningStatus = previous;
                window.Close();
            }
            return true;
        });
    }

    [Theory]
    [InlineData("decision")]
    [InlineData("acceptance")]
    [InlineData("act")]
    [InlineData("recommendations")]
    [InlineData("intervention")]
    public async Task EverySigningPathShowsEachPhaseUntilTheResult(string path)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope subject = path == "acceptance" ? RemoteDecisionSeed.Result(estate) : RemoteDecisionSeed.Ask(estate);
        if (path == "intervention") SeedIntervention(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            AsyncCommand command = await PrepareAsync(model, subject, path);
            Assert.True(command.CanExecute(null), model.DecisionEligibility);
            int signatures = connections.PresenceKeys.Signatures;
            var phases = ObserveSigning(model);

            await command.ExecuteAsync();

            AssertPhases(model, phases, Preparing, Waiting, Submitting, "");
            Assert.Equal(signatures + 1, connections.PresenceKeys.Signatures);
            switch (path)
            {
                case "act": Assert.Single(model.ActReceipts); break;
                case "recommendations": Assert.Single(model.AnswerReceipts); break;
                case "intervention": Assert.Equal("completed", Assert.Single(model.Interventions).State); break;
                default: Assert.Equal("completed", model.Decision!.State); break;
            }
            return true;
        });
    }

    [Fact]
    public async Task TheSignedWriteFinishesWhileTheDispatcherIsPaused()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            AsyncCommand command = await PrepareAsync(model, ask, "decision");
            var phases = ObserveSigning(model);
            CancellationToken cancellation = TestContext.Current.CancellationToken;
            var review = new SigningGate(cancellation);
            using var written = new ManualResetEventSlim();
            connections.BeforeReview = review.Pause;
            connections.AfterWrite = written.Set;

            Task signing = command.ExecuteAsync();
            bool finishedWithoutDispatch;
            try
            {
                await review.WaitAsync();
                // Resume the worker while keeping the dispatcher from processing its phase updates.
                review.Release();
                finishedWithoutDispatch = written.Wait(TestTiming.HangTimeout, cancellation);
            }
            finally
            {
                review.Release();
                await signing.WaitAsync(TestTiming.HangTimeout, cancellation);
            }

            Assert.True(finishedWithoutDispatch, "Timed out waiting for the signed write while the UI dispatcher was paused.");
            Assert.Equal("completed", model.Decision!.State);
            AssertPhases(model, phases, Preparing, Waiting, Submitting, "");
            return true;
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SigningProgressClearsAfterADeclineWithTheDispatcherHeld(bool declineAtPresencePrompt)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            AsyncCommand command = await PrepareAsync(model, ask, "decision");
            var phases = ObserveSigning(model);
            CancellationToken cancellation = TestContext.Current.CancellationToken;
            var review = new SigningGate(cancellation);
            connections.BeforeReview = review.Pause;
            connections.PresenceKeys.Decline = declineAtPresencePrompt;
            if (!declineAtPresencePrompt)
                connections.BeforePresenceSignature = () => estate.Add("ask", estate.BuilderId,
                    ask.Body.GetRawText().Replace("\"open\"", "\"notified\"", StringComparison.Ordinal), ask.Subject, ask.Id);
            int signatures = connections.PresenceKeys.Signatures;

            var dispatcherContext = Assert.IsType<AvaloniaSynchronizationContext>(SynchronizationContext.Current);
            var context = new SigningContinuationContext(dispatcherContext);
            SynchronizationContext.SetSynchronizationContext(context);
            Task signing;
            try { signing = command.ExecuteAsync(); }
            finally { SynchronizationContext.SetSynchronizationContext(dispatcherContext); }

            try
            {
                await review.WaitAsync();
                // Keep the UI thread occupied until both the phase and the completion are queued.
                context.WatchForPost();
                review.Release();
                Assert.True(context.WaitForPost(cancellation), "Timed out waiting for the declined signing continuation.");
                Assert.Equal(Preparing, model.SigningStatus);
                Assert.True(model.Busy);
            }
            finally
            {
                review.Release();
                await signing.WaitAsync(TestTiming.HangTimeout, cancellation);
            }

            Dispatcher.UIThread.RunJobs();
            Assert.False(model.Busy);
            Assert.Empty(model.SigningStatus);
            AssertPhases(model, phases, Preparing, Waiting, "");
            Assert.Equal("draft", model.Decision!.State);
            Assert.Equal(signatures + (declineAtPresencePrompt ? 0 : 1), connections.PresenceKeys.Signatures);
            Assert.Equal(0, connections.SignedWrites);
            return true;
        });
    }

    [Theory]
    [InlineData("presence canceled", "Nothing was signed or sent:")]
    [InlineData("refused", "Rejected: The runtime refused preparation.")]
    [InlineData("error", "Uncertain: the original submission has no confirmed outcome.")]
    public async Task SigningAnnouncesTheReachedPhasesAndClearsOnFailure(string outcome, string message)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            AsyncCommand command = await PrepareAsync(model, ask, "decision");
            Assert.True(command.CanExecute(null), model.DecisionEligibility);
            connections.PresenceKeys.Decline = outcome == "presence canceled";
            connections.RefusePrepared = outcome == "refused";
            connections.LoseSignedResponse = outcome == "error";
            var phases = ObserveSigning(model);

            await command.ExecuteAsync();

            string[] expected = outcome switch
            {
                "refused" => [Preparing, ""],
                "presence canceled" => [Preparing, Waiting, ""],
                _ => [Preparing, Waiting, Submitting, ""],
            };
            AssertPhases(model, phases, expected);
            Assert.StartsWith(message, model.DecisionMessage, StringComparison.Ordinal);
            Assert.Equal(outcome == "error", model.Decision!.Attempted);
            Assert.Equal(outcome == "error" ? 1 : 0, connections.SignedWrites);
            return true;
        });
    }

    [Fact]
    public async Task SubmittingIsSkippedWhenThePostSignatureRecheckDeclines()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            AsyncCommand command = await PrepareAsync(model, ask, "decision");
            int signatures = connections.PresenceKeys.Signatures;
            var phases = ObserveSigning(model);
            connections.BeforePresenceSignature = () => estate.Add("ask", estate.BuilderId,
                ask.Body.GetRawText().Replace("\"open\"", "\"notified\"", StringComparison.Ordinal), ask.Subject, ask.Id);

            await command.ExecuteAsync();

            Assert.Equal(signatures + 1, connections.PresenceKeys.Signatures);
            Assert.Equal(0, connections.SignedWrites);
            Assert.Equal("draft", model.Decision!.State);
            AssertPhases(model, phases, Preparing, Waiting, "");
            return true;
        });
    }

    [Fact]
    public async Task EveryPreparedSigningCommandStaysDisabledUntilThePendingResult()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        SeedIntervention(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            AsyncCommand intervention = await PrepareAsync(model, ask, "intervention");
            AsyncCommand act = await PrepareAsync(model, ask, "act");
            AsyncCommand recommendations = await PrepareAsync(model, ask, "recommendations");
            AsyncCommand decision = await PrepareAsync(model, ask, "decision");
            AsyncCommand[] commands = [act, decision, recommendations, intervention];
            Assert.All(commands, command => Assert.True(command.CanExecute(null)));

            List<bool>[] availability = [.. commands.Select(command =>
            {
                var changes = new List<bool>();
                command.CanExecuteChanged += (_, _) => changes.Add(command.CanExecute(null));
                return changes;
            })];
            CancellationToken cancellation = TestContext.Current.CancellationToken;
            var presence = new SigningGate(cancellation);
            var submission = new SigningGate(cancellation);
            connections.BeforePresenceSignature = presence.Pause;
            connections.AfterWrite = submission.Pause;

            Task signing = act.ExecuteAsync();
            try
            {
                AssertDisabled(Preparing);
                await presence.WaitAsync();
                AssertDisabled(Waiting);
                presence.Release();
                await submission.WaitAsync();
                AssertDisabled(Submitting);
                foreach (AsyncCommand command in commands) await command.ExecuteAsync();
                Assert.Equal(1, connections.PreparedCalls);
            }
            finally
            {
                presence.Release();
                submission.Release();
                await signing;
            }

            Assert.False(model.Busy);
            Assert.Single(model.ActReceipts);
            Assert.All(commands.Skip(1), command => Assert.True(command.CanExecute(null)));
            Assert.All(availability.Skip(1), changes => Assert.True(changes[^1]));
            return true;

            void AssertDisabled(string status)
            {
                Assert.True(model.Busy);
                Assert.All(commands, command => Assert.False(command.CanExecute(null)));
                Assert.All(availability, changes =>
                {
                    Assert.NotEmpty(changes);
                    Assert.DoesNotContain(true, changes);
                });
                Assert.Equal(status, model.SigningStatus);
            }
        });
    }

    [Theory]
    [InlineData("act")]
    [InlineData("recommendations")]
    public async Task AnActCannotReplayWhileItsSignedOutcomeIsRefreshingTheList(string path)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            AsyncCommand command = await PrepareAsync(model, ask, path);
            Assert.True(command.CanExecute(null));
            var reloadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reloadReply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            connections.WaitBeforeOperatorListReply = () =>
            {
                if (connections.SignedWrites == 0) return Task.CompletedTask;
                reloadStarted.TrySetResult();
                return reloadReply.Task;
            };

            Task signing = command.ExecuteAsync();
            try
            {
                await reloadStarted.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Assert.True(model.HasActChoices || model.HasAnswerChoices);
                Assert.False(signing.IsCompleted);
                Assert.True(model.Busy);
                Assert.False(command.CanExecute(null));
                int calls = connections.ApiCalls;
                await command.ExecuteAsync();
                Assert.Equal(calls, connections.ApiCalls);
                Assert.Equal(1, connections.PreparedCalls);
                Assert.Equal(1, connections.SignedWrites);
            }
            finally
            {
                reloadReply.TrySetResult();
                await signing;
            }

            Assert.False(model.Busy);
            Assert.False(model.HasActChoices || model.HasAnswerChoices);
            Assert.False(command.CanExecute(null));
            return true;
        });
    }

    internal static async Task<AsyncCommand> PrepareAsync(RemoteViewModel model, RecordEnvelope subject, string path)
    {
        switch (path)
        {
            case "act":
                await model.ReadActCommand.ExecuteAsync();
                model.ActReviewed = true;
                return model.SignActCommand;
            case "recommendations":
                await model.ReadAnswersCommand.ExecuteAsync();
                model.AnswersReviewed = true;
                return model.SignAnswersCommand;
            case "intervention":
                model.SelectedAssignment = Assert.Single(model.Assignments);
                await model.OpenAssignmentCommand.ExecuteAsync();
                model.InterventionTarget = Assert.Single(model.InterventionTargets);
                await model.ReviewPauseCommand.ExecuteAsync();
                return model.SubmitInterventionCommand;
            default:
                await RemoteDecisionSeed.Open(model, subject);
                RemoteDecisionSeed.Ready(model, "Proceed with the reviewed material.");
                return model.SubmitDecisionCommand;
        }
    }

    internal static void SeedIntervention(TestEstate estate)
    {
        RecordEnvelope goal = RemoteInspectionSeed.Goal(estate);
        estate.Add("goal-status", estate.OperatorId, """{"status":"active","note":"Activated before the review."}""", goal.Reference);
        RemoteInspectionSeed.Run(estate, RemoteInspectionSeed.Assign(estate), goal);
    }

    private static List<(string Text, bool Busy, bool OnUiThread)> ObserveSigning(RemoteViewModel model)
    {
        var phases = new List<(string Text, bool Busy, bool OnUiThread)>();
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(RemoteViewModel.SigningStatus))
                phases.Add((model.SigningStatus, model.Busy, Dispatcher.UIThread.CheckAccess()));
        };
        return phases;
    }

    private static void AssertPhases(RemoteViewModel model, List<(string Text, bool Busy, bool OnUiThread)> phases, params string[] expected)
    {
        Assert.Equal(expected, phases.Select(phase => phase.Text));
        Assert.All(phases, phase => Assert.True(phase.OnUiThread));
        Assert.All(phases.Where(phase => phase.Text.Length > 0), phase => Assert.True(phase.Busy));
        Assert.Empty(model.SigningStatus);
        Assert.False(model.Busy);
    }

    private sealed class SigningContinuationContext(AvaloniaSynchronizationContext dispatcherContext) : SynchronizationContext
    {
        private readonly TaskCompletionSource posted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool watching;

        public override void Post(SendOrPostCallback callback, object? state)
        {
            bool signal = Volatile.Read(ref watching);
            dispatcherContext.Post(Resume, state);
            if (signal) posted.TrySetResult();

            void Resume(object? argument)
            {
                SynchronizationContext? previous = Current;
                SetSynchronizationContext(this);
                try { callback(argument); }
                finally { SetSynchronizationContext(previous); }
            }
        }

        public void WatchForPost() => Volatile.Write(ref watching, true);

        public bool WaitForPost(CancellationToken cancellation) => posted.Task.Wait(TestTiming.HangTimeout, cancellation);
    }

    private sealed class SigningGate(CancellationToken cancellation)
    {
        private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Pause()
        {
            entered.SetResult();
            released.Task.WaitAsync(TestTiming.HangTimeout, cancellation).GetAwaiter().GetResult();
        }

        public Task WaitAsync() => entered.Task.WaitAsync(TestTiming.HangTimeout, cancellation);

        public void Release() => released.TrySetResult();
    }
}
