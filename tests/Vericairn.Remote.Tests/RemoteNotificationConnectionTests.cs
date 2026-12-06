// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

public sealed class RemoteNotificationConnectionTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task SdkLossAndRetryAreReportedAndAnIdleReplacementIsAlreadyResumed()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var handler = new ReconnectingRuntime();
        using var sdk = new VericairnClient(new HttpClient(handler) { BaseAddress = new Uri("http://runtime.invalid") });
        using var connections = new FakeConnections(estate.Root) { NotificationSdk = sdk };
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Test phone", TestContext.Current.CancellationToken);
        connections.SaveNotificationPreferences(phone, new("Private", ["decision-needed"]));
        var presenter = new DiagnosticPresenter();

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, presenter: presenter);
            try
            {
                await model.RefreshCommand.ExecuteAsync();
                await handler.IdleReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal("opening-checkpoint", connections.LoadNotificationCheckpoint(phone));
                model.SetNotificationForeground(false);
                await handler.IdleReadStopped.Task.WaitAsync(TimeSpan.FromSeconds(10));

                (RemoteNotificationStreamState, int, string)[] expected =
                [
                    (RemoteNotificationStreamState.Connecting, 1, "initial"),
                    (RemoteNotificationStreamState.Connected, 1, "initial"),
                    (RemoteNotificationStreamState.Lost, 1, "end-of-stream"),
                    (RemoteNotificationStreamState.Retrying, 2, "end-of-stream"),
                    (RemoteNotificationStreamState.Lost, 2, "transport"),
                    (RemoteNotificationStreamState.Retrying, 3, "transport"),
                    (RemoteNotificationStreamState.Resumed, 3, "transport"),
                ];
                Assert.Equal(expected, presenter.Connections.ToArray());
                return true;
            }
            finally { model.Selected = null; }
        });
    }

    private sealed class DiagnosticPresenter : IRemoteNotificationPresenter
    {
        internal ConcurrentQueue<(RemoteNotificationStreamState, int, string)> Connections { get; } = new();

        public void ObserveNotificationConnection(RemoteNotificationStreamState state, int attempt, string reason) =>
            Connections.Enqueue((state, attempt, reason));

        public void RequestPermission() { }
        public void Show(RemoteNotificationTap tap) { }
        public void Clear() { }
    }

    private sealed class ReconnectingRuntime : HttpMessageHandler
    {
        private int requests;
        internal TaskCompletionSource IdleReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource IdleReadStopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/v1/events", request.RequestUri!.AbsolutePath);
            int attempt = Interlocked.Increment(ref requests);
            if (attempt > 1) Assert.Contains("after=opening-checkpoint", request.RequestUri.Query, StringComparison.Ordinal);
            HttpContent content = attempt switch
            {
                1 => new StringContent("id: opening-checkpoint\n\n", Encoding.UTF8, EventVocabulary.StreamMediaType),
                2 => throw new HttpRequestException("A private transport diagnostic"),
                3 => new StreamContent(new IdleEventStream(IdleReadStarted, IdleReadStopped)),
                _ => throw new InvalidOperationException("Unexpected event stream attempt."),
            };
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            response.Headers.Add("Vericairn-Event-Delivery", "remote");
            return Task.FromResult(response);
        }
    }

    private sealed class IdleEventStream(TaskCompletionSource started, TaskCompletionSource stopped) : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
                return 0;
            }
            finally { stopped.TrySetResult(); }
        }
    }
}
