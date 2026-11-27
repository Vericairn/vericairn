// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class RunMcpBindingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BriefReachBindsTheExactRunAndDeviceAndServesOnlyPinsAndItsWrites(bool localDaemonScope)
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string agent = estate.Estate.BuilderId;
        string operatorId = estate.Estate.OperatorId;
        string runDevice = RunEstate.Ok(estate.Service.DeviceCreate(new DeviceCreateRequest(agent, "Run device", "file") { Purpose = "run" })).Id;
        RunEstate.Ok(estate.Service.DeviceAdmit(new AdmitRequest(runDevice, operatorId, "Allow the worker to bind this run device.")));

        // The fixture's operator no longer acts from the worker machine once its initial records are in place.
        new FileKeyStore(VericairnHome.Path()).Remove(estate.OperatorDevice);
        IAgentLauncher launcher = estate.Service.Providers.Launcher("generic")!;
        RunConfiguration configuration = launcher.Configuration!;
        string policy = configuration.Policy.GetRawText().TrimEnd()[..^1] + ""","restrictions":{"recordReach":"brief"}}""";
        estate.Service.WorkerOptions = estate.Service.WorkerOptions with
        {
            Configurations = new Dictionary<string, RunConfiguration> { ["generic"] = configuration with { Policy = RunEstate.Json(policy) } },
        };

        var admitted = RunAdmissionServiceTests.Prepare(estate, RunAdmissionServiceTests.Admission(estate, new object()));
        string previous = RunEstate.Ok(estate.Service.Attempt(new AttemptRequest(estate.Assignment, agent, "Fixture previous run", "An ordinary session attempt."))).Id;
        string ticket = File.ReadAllText(RunMcpBinding.TicketFile(admitted.Directory));
        string other = ticket[..^1] + (ticket[^1] == '0' ? "1" : "0");
        Assert.Null(estate.Service.ForRunMcp(other));
        var description = estate.Service.DescribeRunMcp(ticket);
        Assert.NotNull(description);
        Assert.Equal(new RunMcpBinding(admitted.Run, agent, runDevice), description.Value.Binding);
        Assert.Contains("A widget", RunMcpBinding.ReadBrief(admitted.Directory, description.Value.Run), StringComparison.Ordinal);
        Assert.Equal("mcp.record-reach", estate.Service.ForRunMcpOperation(ticket, "GET /v1/status").Problem?.Code);

        using (IDisposable? binding = localDaemonScope
            ? estate.Service.ForRunMcpOperation(ticket, "POST /v1/work/attempt").Scope
            : estate.Service.ForRunMcp(ticket))
        {
            Assert.NotNull(binding);
            Assert.NotNull(estate.Service.Record(estate.Assignment));
            Assert.Null(estate.Service.Record(previous));
            Assert.Equal("mcp.record-reach", estate.Service.ContextRead("not-a-brief-pin").Problem?.Code);
            var write = RunEstate.Ok(estate.Service.Attempt(new AttemptRequest(estate.Assignment, agent, "Fixture bound run", "The bound run's attempt.")));
            RecordResponse attempt = Assert.IsType<RecordResponse>(estate.Service.Record(write.Id));
            Assert.Contains(attempt.Envelope.GetProperty("signatures").EnumerateArray(), signature => signature.GetProperty("device").GetString() == runDevice);
            var observed = ObservedMcpWrites.Read(admitted.Directory);
            Assert.Equal(1, observed.Count);
            Assert.Equal(new RecordReference("attempt", write.Id, write.Hash), Assert.Single(observed.Records));
        }

        Assert.NotNull(estate.Service.Record(previous));
        admitted.Directory.Write(new RunObservedState { Run = admitted.Run, ExitedAt = "2026-11-27T00:00:00Z" });
        Assert.Null(estate.Service.ForRunMcp(ticket));
    }
}
