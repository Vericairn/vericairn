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

/// <summary> Finding 5: a native prompt starts and completes only as a step of its review.</summary>
public sealed partial class RemoteSigningInvariantTests
{
    // Finding 5: a native prompt queued to the interface thread starts only while its review is live, a revocation cancels a
    // started prompt, and the system's late success computes no signature.
    [Theory]
    [InlineData("queued")]
    [InlineData("started")]
    [InlineData("succeeded")]
    public async Task AQueuedNativePresencePromptHonorsTheReview(string moment)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope subject = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        var prompt = new QueuedPresenceStandIn(connections.PresenceKeys);
        connections.PresenceSigner = prompt;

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
                Task queued = await Task.WhenAny(prompt.Queued, signing).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Assert.Same(prompt.Queued, queued);
                if (moment != "queued") prompt.RunQueued();
                if (moment == "succeeded") prompt.Succeed();
                // The activity stops on its main thread while the start or the system's answer is still queued there.
                RemoteApp.SetNotificationForeground(false);
                prompt.RunQueued();
                // A prompt that is still showing can be answered later.
                if (moment != "succeeded") prompt.Succeed();
                prompt.RunQueued();
                await signing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            }
            finally
            {
                prompt.Abandon();
                await signing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                window.Close();
            }

            Assert.Equal(moment == "queued" ? 0 : 1, prompt.Started);
            Assert.Equal(moment == "queued" ? 0 : 1, prompt.Cancelled);
            Assert.Equal(signatures, connections.PresenceKeys.Signatures);
            Assert.Equal(0, connections.SignedWrites);
            Assert.Equal("draft", model.Decision!.State);
            // Presence was being asked for in every case, and the outcome says so.
            Assert.Contains(moment == "queued" ? "left this review" : "while it was asking for your presence", model.DecisionMessage, StringComparison.Ordinal);
            return true;
        });
    }

    // A revocation replaces the outcome only when it stopped a step. Cancelling a started prompt is such a stop, also when the system
    // never answers the cancelled prompt, as Android's does not.
    [Fact]
    public async Task ACancelledNativePromptKeepsTheReasonTheReviewEnded()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope subject = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        var prompt = new QueuedPresenceStandIn(connections.PresenceKeys);
        connections.PresenceSigner = prompt;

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
                Task queued = await Task.WhenAny(prompt.Queued, signing).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Assert.Same(prompt.Queued, queued);
                prompt.RunQueued();
                // The activity stops while the prompt is showing; the cancelled prompt is never answered.
                RemoteApp.SetNotificationForeground(false);
                prompt.RunQueued();
                await signing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            }
            finally
            {
                prompt.Abandon();
                await signing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                window.Close();
            }

            Assert.Equal(1, prompt.Started);
            Assert.Equal(1, prompt.Cancelled);
            Assert.Equal(signatures, connections.PresenceKeys.Signatures);
            Assert.Equal(0, connections.SignedWrites);
            Assert.Equal("draft", model.Decision!.State);
            Assert.Contains("while it was asking for your presence", model.DecisionMessage, StringComparison.Ordinal);
            return true;
        });
    }

    /// <summary>
    /// Stands in for Android's presence store: the signing thread queues the system prompt to the main thread and waits, and the
    /// system's answer arrives on the main thread too. The test runs that main-thread queue, so it can stop the activity first.
    /// </summary>
    private sealed class QueuedPresenceStandIn(PresenceKeyStandIn keys) : IDeviceKeyStore
    {
        private readonly ConcurrentQueue<Action> main = new();
        private readonly TaskCompletionSource queued = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource<byte[]>? outcome;
        private Action? succeed;
        private int started;
        private int cancelled;

        public string Kind => DeviceKeyStores.AndroidKeystoreKind;
        public Task Queued => queued.Task;
        public int Started => Volatile.Read(ref started);
        public int Cancelled => Volatile.Read(ref cancelled);
        public bool Has(string deviceId) => keys.Has(deviceId);
        public byte[] Create(string deviceId) => keys.Create(deviceId);
        public byte[]? PublicKey(string deviceId) => keys.PublicKey(deviceId);
        public void Remove(string deviceId) => keys.Remove(deviceId);
        public void Promote(string keyId, string deviceId) => keys.Promote(keyId, deviceId);

        public byte[] Sign(string deviceId, ReadOnlySpan<byte> digest)
        {
            byte[] bytes = digest.ToArray();
            var answer = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            outcome = answer;
            // As Android's store does: the queued start and the system's success are steps of the review that asked for the signature,
            // and a revocation after the start cancels the prompt.
            using var presence = new RemoteNativePresence(() =>
            {
                Interlocked.Increment(ref cancelled);
                answer.TrySetException(new InvalidOperationException(RemoteNativePresence.StoppedMessage));
            });
            main.Enqueue(() =>
            {
                if (!presence.TryStart(() =>
                {
                    Interlocked.Increment(ref started);
                    succeed = () => main.Enqueue(() =>
                    {
                        if (!presence.TryComplete(() => answer.TrySetResult(keys.Sign(deviceId, bytes))))
                            answer.TrySetException(new InvalidOperationException(RemoteNativePresence.StoppedMessage));
                    });
                }))
                    answer.TrySetException(new InvalidOperationException(RemoteNativePresence.StoppedMessage));
            });
            queued.TrySetResult();
            if (!((IAsyncResult)answer.Task).AsyncWaitHandle.WaitOne(TestTiming.HangTimeout)) throw new TimeoutException("The stand-in prompt was never answered.");
            return answer.Task.GetAwaiter().GetResult();
        }

        public void RunQueued()
        {
            while (main.TryDequeue(out Action? action)) action();
        }

        public void Succeed() => succeed?.Invoke();

        public void Abandon() => outcome?.TrySetException(new InvalidOperationException("The stand-in prompt was abandoned."));
    }
}
