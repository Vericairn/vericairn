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
public sealed class McpSettlementObservationTests
{
    [Fact]
    public void CancellationAtTheFinalCustodyCheckKeepsAlreadyObservedWrites()
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string agent = estate.Estate.BuilderId;
        string person = estate.Estate.OperatorId;
        string device = RunEstate.Ok(estate.Service.DeviceCreate(new(agent, "Run device", "file") { Purpose = "run" })).Id;
        RunEstate.Ok(estate.Service.DeviceAdmit(new(device, person, "Admit the fixture run device.")));
        Action restore = RunEstate.WithholdFixtureKeys(estate.OperatorDevice);
        var priorInventory = MachineDeviceInventory.NativeSource.Value;
        RecordWritten? written = null;
        MachineDeviceInventory.NativeSource.Value = () =>
        {
            if (AgentRuns.All(estate.Service.Session.Load()).SingleOrDefault() is not { } run) return new([], []);
            if (written is null)
            {
                RunDirectory directory = estate.Service.WorkerOptions.OpenRunDirectory(estate.Service.Session.Manifest.Estate, run.Id);
                using IDisposable binding = Assert.IsAssignableFrom<IDisposable>(
                    estate.Service.ForRunMcp(File.ReadAllText(RunMcpBinding.TicketFile(directory))));
                written = RunEstate.Ok(estate.Service.Attempt(new(estate.Assignment, agent, "Fixture run", "A bound attempt.")));
            }
            return new([], ["fixture custody became unavailable"]);
        };
        RunResponse refused;
        try { refused = estate.Start("generic", "generic", estate.Report("cancellation-with-observations")); }
        finally
        {
            MachineDeviceInventory.NativeSource.Value = priorInventory;
            restore();
        }

        Assert.Equal("canceled", refused.Status);
        Assert.False(refused.Ok);
        Assert.NotNull(written);
        RecordEnvelope canceled = AgentRuns.Find(estate.Estate.Load(), refused.Run)!.Latest;
        Assert.True(canceled.Body.TryGetProperty("writtenObserved", out JsonElement observation));
        Assert.True(observation.GetProperty("complete").GetBoolean());
        Assert.Equal(1, observation.GetProperty("count").GetInt64());
        JsonElement reference = Assert.Single(observation.GetProperty("records").EnumerateArray());
        Assert.Equal(written.Id, reference.GetProperty("id").GetString());
        Assert.Equal(written.Hash, reference.GetProperty("hash").GetString());
        Assert.Equal(0, estate.Service.Check().Errors);
    }

    [Theory]
    [InlineData("complete")]
    [InlineData("partial")]
    [InlineData("unreadable")]
    public void StoppingARunKeepsItsOutsideReadAndTheCompletenessOfItsWriteLog(string state)
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string agent = estate.Estate.BuilderId;
        string person = estate.Estate.OperatorId;
        string device = RunEstate.Ok(estate.Service.DeviceCreate(new(agent, "Run device", "file") { Purpose = "run" })).Id;
        RunEstate.Ok(estate.Service.DeviceAdmit(new(device, person, "Admit the fixture run device.")));
        new FileKeyStore(VericairnHome.Path()).Remove(estate.OperatorDevice);
        RecordWritten? written = null;
        estate.Service.WorkerOptions = estate.Service.WorkerOptions with
        {
            BeforeReadersStart = directory =>
            {
                using IDisposable? bound = estate.Service.ForRunMcp(File.ReadAllText(RunMcpBinding.TicketFile(directory)));
                Assert.NotNull(bound);
                written = RunEstate.Ok(estate.Service.Attempt(new(estate.Assignment, agent, "Fixture run", "A bound attempt.")));
                ObservedMcpWrites.MarkRead(directory);
                string log = Path.Combine(directory.Path, "mcp-writes.jsonl");
                if (state == "partial") File.AppendAllText(log, "{\n");
                if (state == "unreadable")
                {
                    File.Move(log, log + ".saved");
                    Directory.CreateDirectory(log);
                }
            },
        };

        RunResponse started = estate.Start("codex", "watch-codex-warning-hold", estate.Report("stop-with-mcp-observations"));
        Assert.True(started.Ok, started.Message);
        Assert.NotNull(written);
        Assert.True(estate.Service.RunStop(started.Run, new(person, "Stop the test run.", 1)).Ok);
        RunRow settled = estate.Settled(started.Run);
        Assert.NotNull(settled.Stop?.ContainedAt);
        Assert.Contains(settled.Signals!, signal => signal.Code == "outside-read");
        RecordEnvelope record = AgentRuns.Find(estate.Estate.Load(), started.Run)!.Latest;
        JsonElement observation = record.Body.GetProperty("writtenObserved");
        Assert.Equal(state == "complete", observation.GetProperty("complete").GetBoolean());
        if (state == "unreadable")
        {
            Assert.Equal(0, observation.GetProperty("count").GetInt64());
            Assert.Empty(observation.GetProperty("records").EnumerateArray());
        }
        else
        {
            Assert.Equal(1, observation.GetProperty("count").GetInt64());
            JsonElement reference = Assert.Single(observation.GetProperty("records").EnumerateArray());
            Assert.Equal("attempt", reference.GetProperty("type").GetString());
            Assert.Equal(written.Id, reference.GetProperty("id").GetString());
            Assert.Equal(written.Hash, reference.GetProperty("hash").GetString());
        }
        Assert.Equal(0, estate.Service.Check().Errors);
    }
}
