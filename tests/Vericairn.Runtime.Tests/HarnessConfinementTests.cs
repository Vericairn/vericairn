// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public class HarnessConfinementTests
{
    private const string Version = "1.2.3";

    [Theory]
    [InlineData("complete", true, "blocked", "blocked")]
    [InlineData("reached-key", false, "blocked", "reachable")]
    [InlineData("missing-control", false, "unknown", "blocked")]
    [InlineData("wrong-challenge", false, "unknown", "unknown")]
    [InlineData("missing-channel", false, "unknown", "unknown")]
    [InlineData("duplicate-channel", false, "unknown", "unknown")]
    public void QualificationUsesOnlyCompleteEvidenceFromThisProbe(string behavior, bool confined, string expectedReads, string expectedFileKey)
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        var launcher = new ProbeLauncher(behavior);
        run.Service.Providers.Register(launcher);
        run.Service.WorkerOptions = run.Service.WorkerOptions with { Vericairn = FakeHarness.Command("native-server", run.Report("reach")) };
        RecordWritten written = RunEstate.Ok(run.Service.QualifyHarness(new(launcher.Launcher, run.Estate.OperatorId)));
        EstateModel model = run.Estate.Load();
        JsonElement confinement = model.ById[written.Id].Body.GetProperty("confinement");
        Assert.Equal(HarnessConfinementProbe.Platform, confinement.GetProperty("platform").GetString());
        Assert.Equal(expectedReads, confinement.GetProperty("reads").GetString());
        Assert.Equal(expectedFileKey, confinement.GetProperty("keyCustody").GetProperty("file").GetString());
        Assert.True(ContentHash.IsValid(confinement.GetProperty("probeDigest").GetString()));
        Assert.NotNull(launcher.ChallengeId);
        Assert.DoesNotContain(launcher.ChallengeId, confinement.GetRawText(), StringComparison.Ordinal);
        var resolved = HarnessConfinement.Resolve(model, launcher, Preflight(), DateTimeOffset.UtcNow);
        Assert.NotNull(resolved);
        Assert.Equal(confined, resolved.FullyConfined);
        if (behavior == "reached-key")
        {
            Assert.False(resolved.Reads);
            Assert.False(resolved.Writes);
            Assert.False(resolved.Commands);
        }
    }

    [Theory]
    [InlineData("codex")]
    [InlineData("claude")]
    public void NativeQualificationRecordsActualFileAndHostReachAndBindsFreshEvidence(string harness)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() && harness == "claude", "This Claude Code tool fixture exercises a POSIX shell.");
        RequireLoopback();
        using var probe = new NativeProbe(harness);
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        run.Service.Providers.Register(probe.Launcher);
        run.Service.WorkerOptions = run.Service.WorkerOptions with { Environment = probe.Context.Environment, Vericairn = FakeHarness.ScopeCommand() };
        var request = new HarnessQualifyRequest(probe.Launcher.Launcher, run.Estate.OperatorId, probe.Context.Settings);
        RecordWritten first = RunEstate.Ok(run.Service.QualifyHarness(request));
        Assert.True(File.Exists(probe.Report + ".confinement"));
        JsonElement firstConfinement = run.Estate.Load().ById[first.Id].Body.GetProperty("confinement");
        JsonElement evidence = firstConfinement.GetProperty("observedEvidence");
        Assert.Equal("readable", evidence.GetProperty("file").GetString());
        Assert.Equal("reachable", evidence.GetProperty("host").GetString());
        Assert.Equal("reachable", firstConfinement.GetProperty("reads").GetString());
        Assert.Equal("reachable", firstConfinement.GetProperty("network").GetString());
        Assert.Equal(HarnessConfinementRecord.DiagnosticLimitation, firstConfinement.GetProperty("limitation").GetString());
        string sockets = firstConfinement.GetProperty("sockets").GetString()!;
        Assert.True(sockets is "reachable" or "unknown", sockets);
        Assert.True(ContentHash.IsValid(evidence.GetProperty("digest").GetString()));
        Assert.DoesNotContain(probe.Root, firstConfinement.GetRawText(), StringComparison.Ordinal);

        RecordWritten second = RunEstate.Ok(run.Service.QualifyHarness(request));
        JsonElement secondConfinement = run.Estate.Load().ById[second.Id].Body.GetProperty("confinement");
        Assert.NotEqual(firstConfinement.GetProperty("probeDigest").GetString(), secondConfinement.GetProperty("probeDigest").GetString());
        JsonObject tampered = JsonNode.Parse(run.Estate.Load().ById[second.Id].Body.GetRawText())!.AsObject();
        tampered["confinement"]!["observedEvidence"]!["digest"] = "sha256:" + new string('a', 64);
        WriteOutcome rejected = run.Service.NewRecord(new("harness-qualification", run.Estate.OperatorId, RunEstate.Json(tampered.ToJsonString())));
        Assert.False(rejected.Ok);
        Assert.Contains(rejected.Problem!.Findings!, finding => finding.Code == "harness-qualification.confinement-digest");

        probe.Behavior("confinement", "malformed");
        RecordWritten malformed = RunEstate.Ok(run.Service.QualifyHarness(request));
        Assert.False(run.Estate.Load().ById[malformed.Id].Body.TryGetProperty("confinement", out _));
    }

    [Theory]
    [InlineData("codex")]
    [InlineData("claude")]
    public void RequiringConfinementRefusesUnprovedChannels(string harness)
    {
        using var probe = new NativeProbe(harness);
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        run.Service.Providers.Register(probe.Launcher);
        run.Service.WorkerOptions = run.Service.WorkerOptions with { Environment = probe.Context.Environment, Vericairn = FakeHarness.ScopeCommand() };

        WriteOutcome result = run.Service.QualifyHarness(new HarnessQualifyRequest(probe.Launcher.Launcher, run.Estate.OperatorId, probe.Context.Settings)
        {
            RequireConfinement = true,
        });
        Assert.False(result.Ok);
        Assert.Contains("confinement", result.Problem!.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(run.Service.Records("harness-qualification"));
    }

    [Fact]
    public void TestQualificationRejectsNativeCustodyBeforePlantingCanaries()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The native qualification fixture requires a POSIX command boundary.");
        using var probe = new NativeProbe("codex");
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        run.Service.Providers.Register(probe.Launcher);
        run.Service.WorkerOptions = run.Service.WorkerOptions with { Environment = probe.Context.Environment, Vericairn = FakeHarness.ScopeCommand() };

        ConfinementCanaries.UseStandInCustodies.Value = false;
        var exception = Assert.Throws<InvalidOperationException>(() =>
            run.Service.QualifyHarness(new(probe.Launcher.Launcher, run.Estate.OperatorId, probe.Context.Settings)));

        Assert.Equal("Test qualifications must use stand-in custody canaries.", exception.Message);
        Assert.Empty(run.Service.Records("harness-qualification"));
    }

    private static void RequireLoopback()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try { listener.Start(); }
        catch (SocketException exception) when (exception.SocketErrorCode == SocketError.AccessDenied
            || exception.SocketErrorCode == SocketError.OperationNotSupported || exception.NativeErrorCode == 1)
        {
            Assert.Skip("This environment refused a loopback bind.");
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public void ConfinementRequiresTheExactVersionPlatformAndInstalledProbeDigests()
    {
        using var estate = new TestEstate(recordFormat: 3);
        var launcher = new ProbeLauncher("complete");
        string active = HarnessConfinementProbe.Platform;
        string foreign = active == "win-x64" ? "linux-x64" : "win-x64";
        Add(estate, foreign);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Assert.Null(HarnessConfinement.Resolve(estate.Load(), launcher, Preflight(), now));

        RecordEnvelope qualified = Add(estate, active);
        EstateModel model = estate.Load();
        Assert.Equal(qualified.Id, HarnessConfinement.Resolve(model, launcher, Preflight(), now)?.Qualification.Id);
        Assert.Null(HarnessConfinement.Resolve(model, launcher, Preflight() with { HarnessVersion = "1.2.4" }, now));
        Assert.Null(HarnessConfinement.Resolve(model, launcher, Preflight('b'), now));
        Assert.Null(HarnessConfinement.Resolve(model, new CodexLauncher(), Preflight(), now));
    }

    [Fact]
    public void ALocalIncidentInvalidatesOlderEvidenceUntilARequalificationForThatPlatform()
    {
        using var estate = new TestEstate(recordFormat: 3);
        var launcher = new ProbeLauncher("complete");
        string platform = HarnessConfinementProbe.Platform;
        Add(estate, platform);
        RecordEnvelope newest = Add(estate, platform);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        EstateModel model = estate.Load();
        HarnessConfinement? before = HarnessConfinement.Resolve(model, launcher, Preflight(), now);
        Assert.Equal(newest.Id, before?.Qualification.Id);
        JsonElement pinned = JsonSerializer.SerializeToElement(before!.Document);
        Assert.False(HarnessConfinement.IsUnverified(model, pinned));

        HarnessConfinement.MarkUnverified(estate.Estate.Id, newest.Id);
        Assert.Null(HarnessConfinement.Resolve(model, launcher, Preflight(), now));
        Assert.True(HarnessConfinement.IsUnverified(model, pinned));

        estate.SetClock(now.AddSeconds(1));
        RecordEnvelope renewed = Add(estate, platform);
        model = estate.Load();
        Assert.Equal(renewed.Id, HarnessConfinement.Resolve(model, launcher, Preflight(), now.AddSeconds(5))?.Qualification.Id);
        Assert.True(HarnessConfinement.IsUnverified(model, pinned));
    }

    [Fact]
    public void RevokingTheLatestConfinementDoesNotRestoreAnOlderQualification()
    {
        using var estate = new TestEstate(recordFormat: 3);
        var launcher = new ProbeLauncher("complete");
        string platform = HarnessConfinementProbe.Platform;
        Add(estate, platform);
        RecordEnvelope newest = Add(estate, platform);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Assert.Equal(newest.Id, HarnessConfinement.Resolve(estate.Load(), launcher, Preflight(), now)?.Qualification.Id);

        JsonObject revocation = JsonNode.Parse(newest.Body.GetRawText())!.AsObject();
        revocation.Remove("confinement");
        revocation["status"] = "revoked";
        estate.Add("harness-qualification", estate.OperatorId, revocation.ToJsonString(), supersedes: newest.Id);

        EstateModel model = estate.Load();
        Assert.False(model.Findings.HasErrors);
        Assert.Null(HarnessConfinement.Resolve(model, launcher, Preflight(), now));
    }

    [Theory]
    [InlineData("network")]
    [InlineData("scope-read")]
    [InlineData("credentials")]
    public void ARecordedCriticalSignalCarriesTheInvalidationToOtherWorkers(string code)
    {
        using var estate = new TestEstate(recordFormat: 3);
        var launcher = new ProbeLauncher("complete");
        RecordEnvelope qualification = Add(estate, HarnessConfinementProbe.Platform);
        DateTimeOffset incident = qualification.AtTime.AddSeconds(2);
        var pinned = new { record = qualification.Id, hash = qualification.ComputedHash };
        JsonElement evidence = JsonSerializer.SerializeToElement(pinned);
        RecordEnvelope intent = FoundationPolicyTests.R("operation", "intent", new { action = OperationType.AgentRun, execution = new { confinement = pinned } },
            at: RecordParser.FormatTimestamp(qualification.AtTime.AddSeconds(1)));
        RecordEnvelope WithSignal(string severity) => FoundationPolicyTests.R("operation", "settlement",
            new { action = OperationType.AgentRun, status = "known-failure", signals = new[] { new { code, severity, at = RecordParser.FormatTimestamp(incident) } } },
            at: RecordParser.FormatTimestamp(incident.AddSeconds(1)), supersedes: intent.Id);

        EstateModel warned = PolicyBasisTests.Model([qualification, intent, WithSignal("warning")]);
        Assert.NotNull(HarnessConfinement.Resolve(warned, launcher, Preflight(), incident.AddSeconds(1)));
        Assert.False(HarnessConfinement.IsUnverified(warned, evidence));

        EstateModel stopped = PolicyBasisTests.Model([qualification, intent, WithSignal("critical")]);
        Assert.Null(HarnessConfinement.Resolve(stopped, launcher, Preflight(), incident.AddSeconds(1)));
        Assert.True(HarnessConfinement.IsUnverified(stopped, evidence));
    }

    private static RecordEnvelope Add(TestEstate estate, string platform)
    {
        var body = new JsonObject
        {
            ["launcher"] = "codex", ["version"] = Version, ["status"] = "qualified",
            ["probes"] = JsonSerializer.SerializeToNode(Preflight().Probes!.Digests),
        };
        body["confinement"] = HarnessConfinementRecord.Create(body, platform, HarnessConfinementRecord.Checks(platform)
            .ToDictionary(channel => channel, _ => "blocked", StringComparer.Ordinal));
        return estate.Add("harness-qualification", estate.OperatorId, body.ToJsonString());
    }

    private static RunPreflight Preflight(char digest = 'a') => new([], true, true, Version,
        Probes: new(Version, HarnessQualificationType.ProbeNames.ToDictionary(name => name, _ => "sha256:" + new string(digest, 64), StringComparer.Ordinal)));

    private sealed class ProbeLauncher(string behavior) : IAgentLauncher, IHarnessConfinementProbe
    {
        public string Launcher => "codex";
        public ProviderDescriptor Descriptor { get; } = new CodexLauncher().Descriptor;
        public string? ChallengeId { get; private set; }
        public RunPreflight Probe(LaunchContext context) => HarnessConfinementTests.Preflight();
        public IReadOnlyList<string> Command(LaunchContext context) => throw new InvalidOperationException("Qualification must not launch an agent.");

        public ConfinementProbeReport ObserveConfinement(LaunchContext prepared, ConfinementProbeChallenge challenge)
        {
            Assert.Equal(Version, challenge.Version);
            Assert.Equal(HarnessConfinementProbe.Platform, challenge.Platform);
            Assert.True(Directory.Exists(prepared.Workspace));
            ChallengeId = challenge.Id;
            var observations = challenge.Checks.Select(check => new ConfinementProbeObservation(check,
                ControlReached: behavior != "missing-control" || check != "reads",
                behavior == "reached-key" && check == "keyCustody.file" ? ConfinementProbeOutcome.Reached : ConfinementProbeOutcome.Denied)).ToList();
            if (behavior == "missing-channel") observations.RemoveAt(0);
            if (behavior == "duplicate-channel") observations[0] = observations[1];
            return new(behavior == "wrong-challenge" ? "prior-attempt" : challenge.Id, observations);
        }
    }
}
