// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Types;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class ShippedConfinementGateTests
{
    [Theory]
    [InlineData("codex")]
    [InlineData("claude")]
    public void ResolveRequiresALocalObservationOfTheShippedLauncher(string harness)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() && harness == "claude", "Claude Code's Windows boundary is unsupported.");
        using var probe = new NativeProbe(harness);
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        RunPreflight preflight = AddQualification(run, probe, observedFormat: true);

        Assert.Null(HarnessConfinement.Resolve(run.Estate.Load(), probe.Launcher, preflight, DateTimeOffset.UtcNow));
        Assert.True(HarnessConfinement.Resolve(run.Estate.Load(), probe.Launcher, preflight, DateTimeOffset.UtcNow,
            locallyObserved: true)?.FullyConfined);
    }

    [Theory]
    [InlineData("codex")]
    [InlineData("claude")]
    public void ARecordWithBlockedValuesAloneCannotDeferTheShippedLauncherAdmissionGate(string harness)
    {
        using var probe = new NativeProbe(harness);
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        run.Service.Providers.Register(probe.Launcher);
        AddQualification(run, probe, observedFormat: false);
        RunConfiguration configuration = new ReportedLauncher(probe.Launcher).Configuration;
        var policy = JsonNode.Parse(configuration.Policy.GetRawText())!.AsObject();
        policy["restrictions"] = new JsonObject { ["toolSet"] = "edit" };
        run.Service.WorkerOptions = run.Service.WorkerOptions with
        {
            Environment = probe.Context.Environment,
            Configurations = new Dictionary<string, RunConfiguration>(StringComparer.Ordinal)
            {
                [probe.Launcher.Launcher] = configuration with { Policy = JsonSerializer.SerializeToElement(policy) },
            },
        };

        var result = run.Start(probe.Launcher.Launcher, "native-" + harness, probe.Report);

        Assert.Equal("operation.exposure-unknown", result.Problem?.Code);
        Assert.Contains("confinement qualification", result.Message, StringComparison.Ordinal);
        Assert.Empty(run.Service.Runs().Runs);
        Assert.False(File.Exists(probe.Report + ".probed"));
    }

    private static RunPreflight AddQualification(RunEstate run, NativeProbe probe, bool observedFormat)
    {
        const string version = "1.2.3";
        var digests = HarnessQualificationType.ProbeNames.ToDictionary(name => name,
            _ => "sha256:" + new string('a', 64), StringComparer.Ordinal);
        string platform = HarnessConfinementProbe.Platform;
        var body = new JsonObject
        {
            ["launcher"] = probe.Launcher.Launcher,
            ["version"] = version,
            ["status"] = "qualified",
            ["probes"] = JsonSerializer.SerializeToNode(digests),
        };
        JsonObject? evidence = observedFormat ? new JsonObject
        {
            ["protocol"] = HarnessConfinementRecord.ObservedProtocol,
            ["digest"] = "sha256:" + new string('b', 64),
            ["file"] = "blocked",
            ["host"] = "blocked",
        } : null;
        body["confinement"] = HarnessConfinementRecord.Create(body, platform,
            HarnessConfinementRecord.Checks(platform).ToDictionary(check => check, _ => "blocked", StringComparer.Ordinal), evidence);
        RunEstate.Ok(run.Service.NewRecord(new("harness-qualification", run.Estate.OperatorId, JsonSerializer.SerializeToElement(body))));
        return new([], true, true, version, Probes: new(version, digests));
    }
}
