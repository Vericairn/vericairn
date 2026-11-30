// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using Vericairn.Protocol;
using Vericairn.Runtime.Tests;
using Vericairn.Runtime.Workers;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

[Collection("daemon")]
public sealed class RunMcpTransportTests
{
    [Fact]
    public async Task TheLocalSocketAuthenticatesAndEnforcesTheRunMcpHeader()
    {
        DaemonTestHome.Ensure();
        using var fixture = new RunMcpTransportFixture();
        await using var host = await DaemonTestHome.StartAsync(fixture.Root, loopback: false, cancellationToken: TestContext.Current.CancellationToken);
        string ticket = File.ReadAllText(fixture.TicketPath);
        using var session = new VericairnClient(host.Endpoint);
        Assert.Null(session.Health().BoundRun);
        Assert.NotNull(session.Record(fixture.Assignment));

        using var bound = new VericairnClient(host.Endpoint);
        bound.SetRunMcpBinding(RunMcpBinding.Header, ticket);
        Assert.Equal(fixture.Run, bound.Health().BoundRun);
        Assert.NotNull(bound.Record(fixture.Assignment));
        Assert.Equal(HttpStatusCode.Forbidden, Assert.Throws<HttpRequestException>(() => bound.Status()).StatusCode);
        WriteOutcome written = bound.Attempt(new(fixture.Assignment, fixture.Principal, "Fixture", "Start the bound run."));
        Assert.True(written.Ok, written.Problem?.Message);
        var envelope = session.Record(written.Written!.Id)!.Envelope;
        Assert.Equal(fixture.Device, envelope.GetProperty("signatures")[0].GetProperty("device").GetString());

        using var wrong = new VericairnClient(host.Endpoint);
        wrong.SetRunMcpBinding(RunMcpBinding.Header, ticket[..^1] + (ticket[^1] == '0' ? "1" : "0"));
        Assert.Equal(HttpStatusCode.Forbidden, Assert.Throws<HttpRequestException>(() => wrong.Health()).StatusCode);

        fixture.ObserveExit();
        Assert.Equal(HttpStatusCode.Forbidden, Assert.Throws<HttpRequestException>(() => bound.Health()).StatusCode);
    }

    [Fact]
    public async Task TheLocalSessionMarkerWithholdsAnotherSessionsAttemptWithForbidden()
    {
        DaemonTestHome.Ensure();
        using var fixture = new RunMcpTransportFixture();
        await using var host = await DaemonTestHome.StartAsync(fixture.Root, loopback: false, cancellationToken: TestContext.Current.CancellationToken);
        using var writer = new VericairnClient(host.Endpoint);
        writer.EnableMcpScope();
        WriteOutcome written = writer.Attempt(new(fixture.Assignment, fixture.Principal, "Fixture", "The originating session's own words."));
        Assert.True(written.Ok, written.Problem?.Message);
        string id = written.Written!.Id;
        Assert.NotNull(writer.Record(id));
        Assert.DoesNotContain(writer.Records("attempt"), record => record.Id == id);
        string order = writer.Record(fixture.Assignment)!.Envelope.GetProperty("subject").GetProperty("id").GetString()!;
        Assert.Null(Assert.IsType<BriefResponse>(writer.BriefContext(order)).Problem);

        using var other = new VericairnClient(host.Endpoint);
        other.EnableMcpScope();
        Assert.Equal(HttpStatusCode.Forbidden, Assert.Throws<HttpRequestException>(() => other.Record(id)).StatusCode);

        using var ordinary = new VericairnClient(host.Endpoint);
        Assert.NotNull(ordinary.Record(id));
    }

}
