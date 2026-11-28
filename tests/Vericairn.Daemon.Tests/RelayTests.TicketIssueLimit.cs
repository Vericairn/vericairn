// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public partial class RelayTests
{
    [Fact]
    public async Task ADeviceWithAFastClockCannotDrawATicketOnEveryCheck()
    {
        DaemonTestHome.Ensure();
        using var estate = new TestEstate(2);
        using EstateService service = EstateService.Open(estate.Root);
        string fast = AdmitRelayDevice(service, estate.OperatorId, "Fast phone");
        string other = AdmitRelayDevice(service, estate.OperatorId, "Other phone");
        var runtimeClock = new ManualTime(DateTimeOffset.UtcNow);
        var deviceClock = new ManualTime(runtimeClock.GetUtcNow().AddHours(25));
        string state = Directory.CreateDirectory(Path.Combine(estate.Root, "local", "relay")).FullName;
        await WithTicketRegistration(service, state, runtimeClock, async runtime =>
        {
            RelayRoute first = Assert.IsType<RelayRoute>(runtime.Issue(fast));
            var connection = new RuntimeConnection(fast, "runtime.invalid:7443", "estate", null, "pin", fast, "key",
                estate.OperatorId, null, ["local-network", "relay"], "") { Relay = first };
            var transport = new PairedConnectionTransport(connection, deviceClock, TimeSpan.FromSeconds(5));
            RelayRoute?[] attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            {
                Assert.True(transport.NeedsTicket);
                return runtime.Issue(fast);
            }, TestStop)));

            Assert.Equal(2, attempts.Count(route => route is not null));
            foreach (RelayRoute? route in attempts)
            {
                Assert.False(transport.Accept(route));
            }

            Assert.Equal(first, transport.Route);
            Assert.IsType<RelayRoute>(runtime.Issue(other));
        });

        await WithTicketRegistration(service, state, runtimeClock, runtime =>
        {
            Assert.Null(runtime.Issue(fast));
            runtimeClock.Advance(TimeSpan.FromHours(1));
            Assert.IsType<RelayRoute>(runtime.Issue(fast));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task SettingTheRuntimeClockBackStartsANewTicketWindow()
    {
        DaemonTestHome.Ensure();
        using var estate = new TestEstate(2);
        using EstateService service = EstateService.Open(estate.Root);
        string device = AdmitRelayDevice(service, estate.OperatorId, "Phone");
        string state = Directory.CreateDirectory(Path.Combine(estate.Root, "local", "relay")).FullName;
        var originalClock = new ManualTime(DateTimeOffset.UtcNow);
        await WithTicketRegistration(service, state, originalClock, runtime =>
        {
            Assert.IsType<RelayRoute>(runtime.Issue(device));
            Assert.IsType<RelayRoute>(runtime.Issue(device));
            Assert.IsType<RelayRoute>(runtime.Issue(device));
            Assert.Null(runtime.Issue(device));
            return Task.CompletedTask;
        });

        var correctedClock = new ManualTime(originalClock.GetUtcNow().AddHours(-2));
        await WithTicketRegistration(service, state, correctedClock, runtime =>
        {
            Assert.IsType<RelayRoute>(runtime.Issue(device));
            Assert.IsType<RelayRoute>(runtime.Issue(device));
            Assert.IsType<RelayRoute>(runtime.Issue(device));
            correctedClock.Advance(TimeSpan.FromMinutes(59));
            Assert.Null(runtime.Issue(device));
            correctedClock.Advance(TimeSpan.FromMinutes(1));
            Assert.IsType<RelayRoute>(runtime.Issue(device));
            return Task.CompletedTask;
        });
    }

    private static string AdmitRelayDevice(EstateService service, string principal, string name)
    {
        WriteOutcome created = service.DeviceCreate(new DeviceCreateRequest(principal, name, "file", ["relay"]));
        Assert.True(created.Ok, created.Problem?.Message);
        string device = created.Written!.Id;
        WriteOutcome admitted = service.DeviceAdmit(new AdmitRequest(device, principal, "Fixture."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);
        return device;
    }

    private static async Task WithTicketRegistration(EstateService service, string state, ManualTime clock, Func<RuntimeRelay, Task> check)
    {
        await using var relay = new InProcessRelay(clock);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        using var runtime = new RuntimeRelay(state, new Uri("https://relay.invalid"), service, clock,
            message => { if (message == "relay registration current") ready.TrySetResult(); }, (_, _) => Task.FromResult(relay.Connect()));
        Task running = runtime.RunAsync(stop.Token);
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(5), TestStop);
            await check(runtime);
        }
        finally
        {
            await stop.CancelAsync();
            await running;
        }
    }
}
