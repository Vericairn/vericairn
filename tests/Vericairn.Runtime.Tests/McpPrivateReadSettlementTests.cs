// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class McpPrivateReadSettlementTests
{
    [Fact]
    public void ADispatchedRunWithAnObservedPrivateReadSettles()
    {
        using var estate = new RunEstate(recordFormat: 3);
        estate.Service.WorkerOptions = estate.Service.WorkerOptions with { BeforeReadersStart = ObservedMcpWrites.MarkHeld };

        RunResponse started = estate.Start("generic", "generic", estate.Report("private-read"));
        Assert.True(started.Ok, started.Message);
        var directory = new RunDirectory(estate.Service.Session.Manifest.Estate, started.Run);
        estate.WaitUntil(() => directory.Read() is { Settled: not null } or { ExitedAt: not null, Problem: not null },
            "the worker to record its private-read settlement or a settlement refusal");
        Assert.Null(directory.Read()!.Problem);
        RunRow settled = estate.Row(started.Run);

        Assert.Equal("observed-success", settled.Status);
        Assert.Contains(settled.Signals!, signal => signal.Code == "private-read");
        Assert.Equal(0, estate.Service.Check().Errors);
    }
}
