// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

/// <summary>An admitted brief-reach intent and its real ticket, shared by the stdio and socket journeys.</summary>
public sealed class RunMcpTransportFixture : IDisposable
{
    private readonly RunEstate estate = new(recordFormat: 3, keepOperatorKey: true);
    private readonly RunDirectory directory;

    public RunMcpTransportFixture(string recordReach = "brief")
    {
        try
        {
            string person = estate.Estate.OperatorId;
            Device = RunEstate.Ok(estate.Service.DeviceCreate(new(Principal, "Run device", "file") { Purpose = "run" })).Id;
            RunEstate.Ok(estate.Service.DeviceAdmit(new(Device, person, "Admit the fixture run device.")));
            new FileKeyStore(VericairnHome.Path()).Remove(estate.OperatorDevice);
            RunConfiguration configuration = estate.Service.Providers.Launcher("generic")!.Configuration!;
            var policy = JsonNode.Parse(configuration.Policy.GetRawText())!.AsObject();
            policy["restrictions"] = new JsonObject { ["recordReach"] = recordReach };
            estate.Service.WorkerOptions = estate.Service.WorkerOptions with
            {
                Configurations = new Dictionary<string, RunConfiguration>(StringComparer.Ordinal)
                {
                    ["generic"] = configuration with { Policy = JsonSerializer.SerializeToElement(policy) },
                },
            };

            var prepared = RunAdmissionServiceTests.Prepare(estate, RunAdmissionServiceTests.Admission(estate, new object()));
            directory = prepared.Directory;
            Run = prepared.Run;
            estate.Service.Dispose();
        }
        catch
        {
            estate.Dispose();
            throw;
        }
    }

    public string Root => estate.Estate.Root;
    public string Principal => estate.Estate.BuilderId;
    public string BuilderDevice => estate.BuilderDevice;
    public string Assignment => estate.Assignment;
    public string Device { get; }
    public string Run { get; }
    public string TicketPath => RunMcpBinding.TicketFile(directory);

    public void ObserveExit() => directory.Write(new() { Run = Run, ExitedAt = "2026-11-27T00:00:00Z" });

    public void Dispose() => estate.Dispose();
}
