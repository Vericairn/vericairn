// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class RunMcpBindingTests
{
    [Theory]
    [InlineData("loopback")]
    [InlineData("local-network")]
    [InlineData("relay")]
    public void RunDeviceCreationRejectsNonLocalProfilesBeforeProvisioning(string profile)
    {
        using var estate = new RunEstate(recordFormat: 3);
        int devices = estate.Service.Devices().Count;
        WriteOutcome refused = estate.Service.DeviceCreate(new(estate.Estate.BuilderId, "Run device", "file", ["embedded", profile])
        {
            Purpose = "run",
        });

        Assert.False(refused.Ok);
        Assert.Contains("Run devices require", refused.Problem!.Message, StringComparison.Ordinal);
        Assert.Equal(devices, estate.Service.Devices().Count);
    }

    [Fact]
    public void SettlementRemovesTheTicketAndEndsItsAuthority()
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string agent = estate.Estate.BuilderId;
        string person = estate.Estate.OperatorId;
        string device = RunEstate.Ok(estate.Service.DeviceCreate(new(agent, "Run device", "file") { Purpose = "run" })).Id;
        RunEstate.Ok(estate.Service.DeviceAdmit(new(device, person, "Admit the fixture run device.")));
        new FileKeyStore(VericairnHome.Path()).Remove(estate.OperatorDevice);
        string? ticket = null;
        estate.Service.WorkerOptions = estate.Service.WorkerOptions with
        {
            BeforeReadersStart = directory => ticket = File.ReadAllText(RunMcpBinding.TicketFile(directory)),
        };

        RunResponse started = estate.Start("generic", "generic", estate.Report("bound-settlement"));
        Assert.True(started.Ok, started.Message);
        Assert.Equal("observed-success", estate.Settled(started.Run).Status);
        Assert.NotNull(ticket);
        var directory = new RunDirectory(estate.Service.Session.Manifest.Estate, started.Run);
        Assert.False(File.Exists(RunMcpBinding.TicketFile(directory)));
        Assert.Null(estate.Service.ForRunMcp(ticket));
    }

    [Fact]
    public void TheDaemonFilterLetsEstateReachDispatchItsWritesToTheService()
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string agent = estate.Estate.BuilderId;
        string person = estate.Estate.OperatorId;
        string device = RunEstate.Ok(estate.Service.DeviceCreate(new(agent, "Run device", "file") { Purpose = "run" })).Id;
        RunEstate.Ok(estate.Service.DeviceAdmit(new(device, person, "Admit the fixture run device.")));
        new FileKeyStore(VericairnHome.Path()).Remove(estate.OperatorDevice);
        var admitted = RunAdmissionServiceTests.Prepare(estate, RunAdmissionServiceTests.Admission(estate, new object()));
        string ticket = File.ReadAllText(RunMcpBinding.TicketFile(admitted.Directory));

        foreach (string route in new[]
        {
            "POST /v1/work/review", "POST /v1/goals", "POST /v1/goals/{id}/activate", "POST /v1/goals/{id}/step",
            "POST /v1/prompts", "POST /v1/prompts/use", "POST /v1/prompts/copy", "POST /v1/prompts/preferences",
        })
        {
            var result = estate.Service.ForRunMcpOperation(ticket, route);
            using IDisposable? scope = result.Scope;
            Assert.True(result.Problem is null, route + " was stopped at the binding filter.");
            Assert.NotNull(scope);
            Assert.Equal(admitted.Run, estate.Service.Health().BoundRun);
        }

        Assert.Equal("mcp.binding", estate.Service.ForRunMcpOperation(ticket, "POST /v1/devices").Problem?.Code);
    }

    [Fact]
    public void ABoundRunCanRetryItsOwnWithheldCompletion()
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        EstateService service = estate.Service;
        string agent = estate.Estate.BuilderId;
        string device = RunEstate.Ok(service.DeviceCreate(new DeviceCreateRequest(agent, "Run device", "file") { Purpose = "run" })).Id;
        RunEstate.Ok(service.DeviceAdmit(new AdmitRequest(device, estate.Estate.OperatorId, "Admit the fixture run device.")));
        new FileKeyStore(VericairnHome.Path()).Remove(estate.OperatorDevice);
        var admitted = RunAdmissionServiceTests.Prepare(estate, RunAdmissionServiceTests.Admission(estate, new object()));
        string ticket = File.ReadAllText(RunMcpBinding.TicketFile(admitted.Directory));
        ObservedMcpWrites.MarkRead(admitted.Directory);

        WorkProgressRequest request;
        WorkProgressResponse first;
        using (Assert.IsAssignableFrom<IDisposable>(service.ForRunMcp(ticket)))
        {
            string attempt = RunEstate.Ok(service.Attempt(new AttemptRequest(estate.Assignment, agent, "Fixture bound run", "Build it."))).Id;
            request = new WorkProgressRequest(attempt, agent, "build", "The build passed.", Completed: true);
            first = service.WorkProgress(request);
        }

        Assert.True(first.Ok, first.Problem?.Message);
        RecordWritten record = Assert.IsType<RecordWritten>(first.Written);
        using (service.ForMcpRequest(principal: agent))
        {
            Assert.Throws<McpExposureRefusal>(() => service.Record(record.Id));
            Assert.Equal("mcp.exposure", service.WorkProgress(request).Problem?.Code);
        }

        using (Assert.IsAssignableFrom<IDisposable>(service.ForRunMcpOperation(ticket, "POST /v1/work/progress").Scope))
        {
            WorkProgressResponse retry = service.WorkProgress(request);
            Assert.True(retry.Ok, retry.Problem?.Message);
            Assert.Equal(record, retry.Written);
            Assert.Equal(first.Claim, retry.Claim);
        }
    }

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
            DeviceRow localAuthority = Assert.Single(estate.Service.Devices());
            Assert.Equal((runDevice, agent, "admitted", "run"), (localAuthority.Id, localAuthority.Principal, localAuthority.Admission, localAuthority.Purpose));
            Assert.True(localAuthority.HeldHere);
            Assert.Null(localAuthority.PrincipalName);
            Assert.Null(localAuthority.Name);
            Assert.Null(localAuthority.Platform);
            Assert.Null(localAuthority.Custody);
            Assert.Null(localAuthority.Presence);
            Assert.Null(localAuthority.Profiles);
            Assert.NotNull(estate.Service.Record(estate.Assignment));
            Assert.Null(estate.Service.Record(previous));
            Assert.Equal("mcp.record-reach", estate.Service.ContextRead("not-a-brief-pin").Problem?.Code);
            var write = RunEstate.Ok(estate.Service.Attempt(new AttemptRequest(estate.Assignment, agent, "Fixture bound run", "The bound run's attempt.")));
            RecordResponse attempt = Assert.IsType<RecordResponse>(estate.Service.Record(write.Id));
            Assert.Contains(attempt.Envelope.GetProperty("signatures").EnumerateArray(), signature => signature.GetProperty("device").GetString() == runDevice);
            var observed = ObservedMcpWrites.Read(admitted.Directory);
            Assert.Equal(1, observed.Count);
            Assert.Equal(new RecordReference("attempt", write.Id, write.Hash), Assert.Single(observed.Records));

            var progress = new WorkProgressRequest(write.Id, agent, "build", "The bound run's progress.");
            Assert.True(estate.Service.WorkProgress(progress).Ok);
            string evidence = Path.Combine(admitted.Directory.Path, "mcp-writes", write.Id);
            using (FileStream locked = File.Open(evidence, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                // Metadata remains accessible while the recorded hash cannot be read.
                Assert.Null(estate.Service.Record(write.Id));
                Assert.Equal("mcp.record-reach", estate.Service.WorkProgress(progress).Problem?.Code);
            }
            Assert.NotNull(estate.Service.Record(write.Id));
            Assert.True(estate.Service.WorkProgress(progress).Ok);
        }

        Assert.NotNull(estate.Service.Record(previous));
        admitted.Directory.Write(new RunObservedState { Run = admitted.Run, ExitedAt = "2026-11-27T00:00:00Z" });
        Assert.Null(estate.Service.ForRunMcp(ticket));
    }
}
