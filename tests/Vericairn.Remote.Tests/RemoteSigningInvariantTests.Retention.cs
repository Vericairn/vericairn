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
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Remote;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

/// <summary> Finding 4: dispatch is a step of its own, after retention.</summary>
public sealed partial class RemoteSigningInvariantTests
{
    // Finding 4: leaving while the original is being kept stops its dispatch, and the kept original is withdrawn as never sent.
    [Theory]
    [InlineData("decision", "background")]
    [InlineData("decision", "route")]
    [InlineData("intervention", "background")]
    [InlineData("intervention", "datacontext")]
    public async Task LeavingDuringRetentionStopsDispatch(string path, string trigger)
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
        int paused = 0;
        connections.BeforeSavingDecision = draft =>
        {
            if (draft.Attempted && !Dispatcher.UIThread.CheckAccess() && Interlocked.Exchange(ref paused, 1) == 0) gate.Pause();
        };
        connections.BeforeSavingIntervention = receipt =>
        {
            if (receipt.Record is not null && !Dispatcher.UIThread.CheckAccess() && Interlocked.Exchange(ref paused, 1) == 0) gate.Pause();
        };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            RuntimeConnection account = model.Selected!.Connection;
            AsyncCommand command = await RemoteSigningProgressTests.PrepareAsync(model, subject, path);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            RemoteApp.TrackPhoneModel(model);
            int signatures = connections.PresenceKeys.Signatures;
            Task signing = command.ExecuteAsync();
            try
            {
                Task entered = await Task.WhenAny(gate.Entered, signing).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Assert.Same(gate.Entered, entered);
                Leave(trigger, model, view, connections);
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
            if (path == "decision" && trigger == "background")
            {
                Assert.Equal("draft", model.Decision!.State);
                Assert.Contains("left this review", model.DecisionMessage, StringComparison.Ordinal);
            }
            return true;
        });
    }

    // The fifteenth review's second finding: dispatch was stopped, but this phone could not return the kept original to unsent. It was
    // never sent, so it is never recorded as refused by the runtime: it stays blocked from resubmission as uncertain, with the storage
    // problem and the instruction to reconcile it.
    [Theory]
    [InlineData("decision", "background")]
    [InlineData("decision", "route")]
    [InlineData("intervention", "background")]
    [InlineData("intervention", "datacontext")]
    public async Task AStoppedOriginalThatCannotBeWithdrawnIsNeverRecordedAsRefused(string path, string trigger)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope subject = RemoteDecisionSeed.Ask(estate);
        if (path == "intervention") RemoteSigningProgressTests.SeedIntervention(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true, CannotWithdrawDecision = true };
        var gate = new SigningGate(TestContext.Current.CancellationToken);
        int dispatched = 0;
        connections.DispatchSignedIntervention = submit =>
        {
            Interlocked.Increment(ref dispatched);
            return submit();
        };
        int paused = 0;
        int kept = 0;
        connections.BeforeSavingDecision = draft =>
        {
            if (draft.Attempted && !Dispatcher.UIThread.CheckAccess() && Interlocked.Exchange(ref paused, 1) == 0) gate.Pause();
        };
        connections.BeforeSavingIntervention = receipt =>
        {
            if (receipt.Record is not null && !Dispatcher.UIThread.CheckAccess() && Interlocked.Exchange(ref paused, 1) == 0)
            {
                Interlocked.Exchange(ref kept, 1);
                gate.Pause();
            }
            // Returning the kept request to unsent fails as app storage does.
            else if (receipt.Record is null && Volatile.Read(ref kept) == 1) throw new IOException("App storage is unavailable.");
        };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            RuntimeConnection account = model.Selected!.Connection;
            AsyncCommand command = await RemoteSigningProgressTests.PrepareAsync(model, subject, path);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            RemoteApp.TrackPhoneModel(model);
            Task signing = command.ExecuteAsync();
            try
            {
                Task entered = await Task.WhenAny(gate.Entered, signing).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Assert.Same(gate.Entered, entered);
                Leave(trigger, model, view, connections);
                Dispatcher.UIThread.RunJobs();
            }
            finally
            {
                gate.Release();
                await signing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                window.Close();
            }

            Assert.Equal(0, connections.SignedWrites);
            Assert.Equal(0, Volatile.Read(ref dispatched));
            const string unrecorded = "nothing was sent, but this phone could not record that";
            if (path == "decision")
            {
                RemoteDecisionDraft original = Assert.Single(connections.LoadDecisions(account));
                Assert.True(original.Attempted);
                Assert.Equal("uncertain", original.State);
                Assert.Null(original.Problem);
                Assert.Contains(unrecorded, original.Message, StringComparison.Ordinal);
                Assert.Contains("reconcile", original.Message, StringComparison.Ordinal);
                Assert.DoesNotContain("Rejected", original.Message, StringComparison.Ordinal);
                if (trigger == "background")
                {
                    Assert.Equal("uncertain", model.Decision!.State);
                    Assert.Contains(unrecorded, model.DecisionMessage, StringComparison.Ordinal);
                    Assert.False(model.SubmitDecisionCommand.CanExecute(null));
                }
            }
            else
            {
                RemoteInterventionReceipt original = Assert.Single(connections.LoadInterventions(account));
                Assert.NotNull(original.Record);
                Assert.Equal("uncertain", original.State);
                Assert.Contains(unrecorded, original.Observation, StringComparison.Ordinal);
                Assert.Contains("reconcile", original.Observation, StringComparison.Ordinal);
            }
            return true;
        });
    }

    // Finding 4: only the exact original kept for a signature that never left the phone returns to its draft.
    [Fact]
    public async Task AppStorageWithdrawsOnlyTheExactUndispatchedOriginal()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var fake = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        DirectoryInfo directory = Directory.CreateTempSubdirectory("vericairn-phone-withdrawal-");
        try
        {
            await fixture.UiAsync(async () =>
            {
                RemoteViewModel model = await RemoteInspectionSeed.Pair(fake, new InspectionClock());
                await RemoteDecisionSeed.Open(model, ask);
                RemoteDecisionSeed.Ready(model, "Keep the limit.");
                RemoteDecisionDraft draft = model.Decision!;
                RuntimeConnection connection = model.Selected!.Connection;
                await model.SubmitDecisionCommand.ExecuteAsync();
                RemoteDecisionDraft submitted = model.Decision!;
                RecordPrepared prepared = submitted.Prepared!;
                RemoteDecisionDraft kept = submitted with { Receipt = null, Problem = null, State = "uncertain" };
                RemoteDecisionDraft unsent = kept with { Request = null, Prepared = null, State = "draft", Message = "Nothing was sent." };
                var store = new LocalNetworkConnections(directory.FullName, new FileKeyStore(directory.FullName));
                store.SaveDecision(connection, kept);

                Assert.Throws<InvalidOperationException>(() => store.WithdrawDecision(connection, unsent, prepared with { Id = Ulid.NewUlid().Value }));
                Assert.Throws<InvalidOperationException>(() => store.WithdrawDecision(connection, unsent with { Statement = "Other words." }, prepared));
                Assert.Throws<InvalidOperationException>(() => store.WithdrawDecision(connection, kept, prepared));
                Assert.True(Assert.Single(store.LoadDecisions(connection)).Attempted);

                store.WithdrawDecision(connection, unsent, prepared);
                RemoteDecisionDraft withdrawn = Assert.Single(new LocalNetworkConnections(directory.FullName, new FileKeyStore(directory.FullName)).LoadDecisions(connection));
                Assert.False(withdrawn.Attempted);
                Assert.Equal(draft.Statement, withdrawn.Statement);

                // An original with a receipt reached the runtime and can never be withdrawn.
                store.SaveDecision(connection, submitted);
                Assert.Throws<InvalidOperationException>(() => store.WithdrawDecision(connection, unsent, prepared));
                return true;
            });
        }
        finally { directory.Delete(recursive: true); }
    }
}
