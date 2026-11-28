// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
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
        RunRow settled = estate.Settled(started.Run);

        Assert.Equal("observed-success", settled.Status);
        Assert.Contains(settled.Signals!, signal => signal.Code == "private-read");
        Assert.Equal(0, estate.Service.Check().Errors);
    }
}
