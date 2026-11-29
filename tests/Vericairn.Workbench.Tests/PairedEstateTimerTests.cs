// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Security.Cryptography;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Updates;
using Vericairn.Sdk;

namespace Vericairn.Workbench.Tests;

[Collection("workbench")]
public sealed class PairedEstateTimerTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task TheWindowChecksADueTicketOnItsFifteenMinuteTimer()
    {
        string root = Seed.Temp("wb-ticket-timer");
        string principal = Seed.Init(root);
        using var service = new ServiceConnection(root);
        IEstateApi client = DispatchProxy.Create<IEstateApi, PairedEstatePathTests.PairedApi>();
        ((PairedEstatePathTests.PairedApi)client).Target = service.Api!;
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var clock = new TicketClock();
        string device = Ulid.NewUlid().Value;
        string relay = RelayProtocol.RandomId();
        var target = new RuntimeConnection(Ulid.NewUlid().Value, "runtime.invalid:7443", "estate", "Example Estate",
            "pin", device, "key", principal, "Operator", ["local-network", "relay"], "")
        {
            Relay = Issue(1),
        };
        RuntimeConnections store = PairedEstatePathTests.Keep(target, clock);
        var checkedTicket = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeCount = 0;
        using var shell = new ShellViewModel(_ => throw new InvalidOperationException("Do not open a local runtime."), new FakeRuntimeManager(),
            new Preferences(Seed.Temp("wb-ticket-preferences")), new ReleaseUpdates(new RecordedReleaseSource(null)), store,
            paired => new PairedEstateConnection(paired, (connection, _) =>
            {
                probeCount++;
                if (probeCount > 1)
                {
                    connection = connection with { Relay = Issue(probeCount) };
                    checkedTicket.TrySetResult();
                }

                return Task.FromResult(PairedEstatePathTests.Observation(connection));
            }, _ => client));

        await fixture.UiAsync(async () =>
        {
            var window = new MainWindow(shell);
            window.Show();
            try
            {
                Assert.Equal(TimeSpan.FromMinutes(15), window.TicketTimer.Interval);
                Assert.True(window.TicketTimer.IsEnabled);
                await shell.OpenPairedEstateAsync(target.Id, TestContext.Current.CancellationToken);
                var freshTick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                window.TicketTimer.Tick += (_, _) => freshTick.TrySetResult();
                window.TicketTimer.Interval = TimeSpan.FromMilliseconds(10);
                await freshTick.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Assert.Equal(1, probeCount);

                clock.Advance(TimeSpan.FromHours(10));
                await checkedTicket.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                await shell.PendingOperation;
                Assert.Equal(2, probeCount);
                Assert.False(shell.RelayRefreshDue);
            }
            finally { window.Close(); }

            Assert.False(window.TicketTimer.IsEnabled);
        });

        RelayRoute Issue(long counter) => new("https://relay.invalid", RelayProtocol.Issue(key, relay, device, clock.GetUtcNow().ToUnixTimeSeconds(), counter));
    }

    private sealed class TicketClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan amount) => now += amount;
    }
}
