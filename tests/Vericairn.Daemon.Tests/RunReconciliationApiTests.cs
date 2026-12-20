// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Tests;
using Vericairn.Runtime.Workers;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

[Collection("daemon")]
public sealed class RunReconciliationApiTests
{
    private const string ProcessFixture = "--vericairn-run-reconcile-process";

    [Fact]
    public Task RestartedDaemonKeepsTheLiveHarnessRecordedByAnotherProcessOutOfReconciliation() =>
        ReconcileWithIndependentRecord(groupLeader: false);

    [Fact]
    public Task RestartedDaemonReconcilesWhenAReplacementLeadsItsOwnLinuxProcessGroup()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux uses a comparable kernel start to prove group-number reuse.");
        return ReconcileWithIndependentRecord(groupLeader: true);
    }

    private static async Task ReconcileWithIndependentRecord(bool groupLeader)
    {
        await using LocalNetworkHarness harness = await LocalNetworkHarness.StartAsync(recordFormat: 3);
        CancellationToken token = TestContext.Current.CancellationToken;
        using Process live = StartHeldProcess(groupLeader);
        string run;
        try
        {
            Assert.Equal("ready", await live.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(TestTiming.HangTimeout, token));
            if (groupLeader) Assert.False(ContainedProcess.UnixGroupGone(live.Id));
            RunObservedState observed = ReadIndependentProcessStart(live, token);
            Assert.True(observed.ProcessStartedBootTicks.HasValue || observed.ProcessStartedUtcTicks.HasValue);
            observed.LaunchedAt = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow);
            // The ungrouped case retains a boundary exit to isolate the identity check. The group case
            // requires the comparison to establish what happened without a retained boundary exit.
            if (!groupLeader) observed.ExitedAt = observed.LaunchedAt;
            run = AddSettledReadingRun(harness, observed);

            await harness.RestartAsync();
            Assert.False(live.HasExited);
            RunReconcileResponse preview = await harness.Socket.RunReconcileAsync(new(), token);
            Assert.True(preview.Ok, preview.Problem?.Message);
            Assert.Equal(1, preview.OpenRuns);
            Assert.Empty(preview.Runs);

            // Model PID reuse while the unrelated process and its group are still present.
            observed.ProcessLinuxPidInode = null;
            observed.ProcessStartedBootTicks -= 1;
            observed.ProcessStartedUtcTicks -= 1;
            var directory = new RunDirectory(harness.Estate.Estate.Id, run);
            directory.Write(observed);
            if (groupLeader) Assert.Null(directory.Read()!.ExitedAt);
            RunReconcileResponse reused = await harness.Socket.RunReconcileAsync(new(), token);
            Assert.True(reused.Ok, reused.Problem?.Message);
            Assert.Equal(run, Assert.Single(reused.Runs).Run);
            if (groupLeader)
            {
                Assert.False(live.HasExited);
                Assert.False(ContainedProcess.UnixGroupGone(live.Id));
            }
        }
        finally { await EndHeldProcess(live); }

        RunReconcileResponse ended = await harness.Socket.RunReconcileAsync(new(), token);
        Assert.True(ended.Ok, ended.Problem?.Message);
        Assert.Equal(run, Assert.Single(ended.Runs).Run);
    }

    [Fact]
    public async Task LinuxReconciliationNeedsProvenReuseOfALegacyPidEvenWithARetainedExit()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Requires a real Linux process group and kernel start readings.");
        await using LocalNetworkHarness harness = await LocalNetworkHarness.StartAsync(recordFormat: 3);
        CancellationToken token = TestContext.Current.CancellationToken;
        using Process live = StartHeldProcess(groupLeader: true);
        string run;
        RunObservedState legacy;
        try
        {
            Assert.Equal("ready", await live.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(TestTiming.HangTimeout, token));
            Assert.False(ContainedProcess.UnixGroupGone(live.Id));
            RunObservedState observed = ReadIndependentProcessStart(live, token);
            Assert.True(observed.ProcessStartedBootTicks > 0);
            DateTimeOffset earlier = live.StartTime.ToUniversalTime().AddMinutes(-1);
            legacy = new RunObservedState
            {
                Supervisor = observed.Supervisor,
                ProcessId = live.Id,
                ProcessStartedUtcTicks = earlier.UtcTicks,
                LaunchedAt = RecordParser.FormatTimestamp(earlier),
                ExitedAt = RecordParser.FormatTimestamp(earlier.AddSeconds(1)),
            };
            run = AddSettledReadingRun(harness, legacy);
            await harness.RestartAsync();

            RunReconcileResponse unproven = await harness.Socket.RunReconcileAsync(new(), token);
            Assert.True(unproven.Ok, unproven.Problem?.Message);
            Assert.Equal(1, unproven.OpenRuns);
            Assert.Empty(unproven.Runs);

            // Add independent evidence of reuse and keep the numeric replacement group alive.
            observed.Run = run;
            observed.ProcessStartedUtcTicks = legacy.ProcessStartedUtcTicks;
            observed.LaunchedAt = legacy.LaunchedAt;
            observed.ExitedAt = legacy.ExitedAt;
            ulong? liveInode = observed.ProcessLinuxPidInode;
            observed.ProcessLinuxPidInode = null;
            observed.ProcessStartedBootTicks -= 1;
            new RunDirectory(harness.Estate.Estate.Id, run).Write(observed);
            RunReconcileResponse proven = await harness.Socket.RunReconcileAsync(new(), token);
            Assert.True(proven.Ok, proven.Problem?.Message);
            Assert.Equal(run, Assert.Single(proven.Runs).Run);
            Assert.False(live.HasExited);
            Assert.False(ContainedProcess.UnixGroupGone(live.Id));

            // The old inode can also prove reuse when the retained reader's clock offset differs.
            RunObservedState reader = new() { Supervisor = Environment.ProcessId };
            RunProcesses.ReadStarts(reader);
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
            {
                Assert.NotNull(reader.SupervisorLinuxPidInode);
                Assert.NotNull(liveInode);
            }
            if (reader.SupervisorLinuxPidInode is ulong oldInode && liveInode is ulong newInode)
            {
                Assert.NotEqual(oldInode, newInode);
                LinuxProcessView view = Assert.IsType<LinuxProcessView>(observed.LinuxView);
                Assert.NotNull(view.BootOffsetNanoseconds);
                observed.LinuxView = view with { BootOffsetNanoseconds = view.BootOffsetNanoseconds + 1 };
                observed.ProcessLinuxPidInode = oldInode;
                new RunDirectory(harness.Estate.Estate.Id, run).Write(observed);

                RunReconcileResponse offset = await harness.Socket.RunReconcileAsync(new(), token);
                Assert.True(offset.Ok, offset.Problem?.Message);
                Assert.Equal(run, Assert.Single(offset.Runs).Run);
                Assert.False(live.HasExited);
                Assert.False(ContainedProcess.UnixGroupGone(live.Id));
            }
        }
        finally { await EndHeldProcess(live); }

        // Absence in this reader's namespace cannot recover the missing view of the old state.
        Assert.True(ContainedProcess.UnixProcessGone(live.Id));
        Assert.True(ContainedProcess.UnixGroupGone(live.Id));
        new RunDirectory(harness.Estate.Estate.Id, run).Write(legacy);
        RunReconcileResponse absent = await harness.Socket.RunReconcileAsync(new(), token);
        Assert.True(absent.Ok, absent.Problem?.Message);
        Assert.Equal(1, absent.OpenRuns);
        Assert.Empty(absent.Runs);
    }

    [Fact]
    public async Task ThePairedPhonesVerifiedPresenceClosesTheExactBatch()
    {
        await using LocalNetworkHarness harness = await LocalNetworkHarness.StartAsync(recordFormat: 3);
        CancellationToken token = TestContext.Current.CancellationToken;
        var presence = harness.AndroidPresence();
        string by = harness.Estate.OperatorId;
        RuntimeConnection phone = harness.Connections.Add(harness.Address, harness.Issue(by).Code,
            new PairingOptions("Phone") { PresenceKeyStore = presence });
        using VericairnClient client = harness.Connections.Connect(phone);
        string run = AddSettledReadingRun(harness);

        RunReconcileResponse local = await harness.Socket.RunReconcileAsync(new(), token);
        RunReconcileItem item = Assert.Single(local.Runs);
        Assert.Equal(run, item.Run);
        Assert.Equal(by, item.ObservedBy);
        Assert.Equal("gone", item.Liveness);
        Assert.Equal(1, local.OpenRuns);
        Assert.Equal("run.reconcile-device", (await harness.Socket.RunReconcileAsync(new(by, [item.Settlement]), token)).Problem?.Code);

        RunReconcileResponse preview = await client.RunReconcileAsync(new(), token);
        Assert.Equal(item, Assert.Single(preview.Runs));
        Assert.Null(preview.Prepared);
        await Assert.ThrowsAsync<ClientRefusedException>(() => client.RunReconcileAsync(new(by, [item.Settlement]), token));
        RunReconcileResponse unattended = await client.RunReconcileAsync(
            new RunReconcileRequest(by, [item.Settlement]) { PresenceDevice = phone.Device }, token);
        Assert.Equal("run.reconcile-device", unattended.Problem?.Code);

        int before = presence.Signatures;
        RunReconcileResponse signed = await DeviceSignedRecords.ReconcileRunsWithPresenceAsync(client, preview, presence, phone.PresenceDevice!,
            review: prepared =>
            {
                Assert.Equal(before, presence.Signatures);
                JsonElement record = prepared.Record;
                Assert.Equal(by, record.GetProperty("by").GetString());
                JsonElement body = record.GetProperty("body");
                Assert.Equal("run-reconciliation", body.GetProperty("kind").GetString());
                Assert.Equal(item.Settlement, Assert.Single(body.GetProperty("facts").GetProperty("settlements").EnumerateArray()).GetString());
                return true;
            }, cancellationToken: token);
        Assert.True(signed.Ok, signed.Problem?.Message);
        Assert.Equal(before + 1, presence.Signatures);
        RecordWritten written = Assert.IsType<RecordWritten>(signed.Written);
        EstateModel model = harness.Estate.Load();
        Assert.Equal(phone.PresenceDevice, Assert.Single(model.ById[written.Id].Signatures).Device);
        Assert.Empty((await harness.Socket.RunReconcileAsync(new(), token)).Runs);
        LocalNetworkWrite kept = Assert.Single(LocalNetworkLedger.Read(Path.GetDirectoryName(DaemonHost.EndpointFilePath(harness.Estate.Root))!),
            write => write.Record == written.Id);
        Assert.Equal((phone.Device, "POST /v1/records/signed"), (kept.Device, kept.Operation));
    }

    [Fact]
    public async Task APairedIosDevicesDeclaredPresenceCannotPrepareTheBatch()
    {
        await using LocalNetworkHarness harness = await LocalNetworkHarness.StartAsync(recordFormat: 3);
        CancellationToken token = TestContext.Current.CancellationToken;
        var presence = new PresenceKeyStandIn(harness.DeviceHome, DeviceKeyStores.IosSecureEnclaveKind);
        RuntimeConnection phone = harness.Connections.Add(harness.Address, harness.Issue(harness.Estate.OperatorId).Code,
            new PairingOptions("Phone") { PresenceKeyStore = presence });
        Assert.NotNull(phone.PresenceDevice);
        using VericairnClient client = harness.Connections.Connect(phone);
        string run = AddSettledReadingRun(harness);

        RunReconcileResponse preview = await client.RunReconcileAsync(new(), token);
        RunReconcileItem item = Assert.Single(preview.Runs);
        Assert.Equal(run, item.Run);
        Assert.Equal("gone", item.Liveness);
        int before = presence.Signatures;
        RunReconcileResponse refused = await client.RunReconcileAsync(
            new RunReconcileRequest(preview.By, [item.Settlement]) { PresenceDevice = phone.PresenceDevice }, token);
        Assert.Equal("run.reconcile-device", refused.Problem?.Code);
        Assert.Null(refused.Prepared);
        Assert.Equal(before, presence.Signatures);
        Assert.Equal(item, Assert.Single((await client.RunReconcileAsync(new(), token)).Runs));
    }

    private static string AddSettledReadingRun(LocalNetworkHarness harness, RunObservedState? state = null)
    {
        var estate = harness.Estate;
        string by = estate.OperatorId;
        string local = harness.OperatorDevice;
        var signer = new StoreSigner(new FileKeyStore(harness.Host.Service.Session.Home), local);
        estate.SetClock(DateTimeOffset.UtcNow);
        string run = Ulid.NewUlid().Value;
        string hash = ContentHash.Sha256([1]);
        const string choices = """
            {"model":"fixture","effort":"standard","provider":"fixture","destination":"local","dataBoundary":"local"}
            """;
        using JsonDocument inventory = JsonDocument.Parse($$"""
            [{"id":"fixture","kind":"harness","version":"1.0.0","hash":"{{hash}}","configurationHash":"{{hash}}",
              "environment":[],"destinations":[],"dependencies":[]}]
            """);
        string inventoryHash = ContentHash.Sha256(CanonicalJson.SerializeUtf8(inventory.RootElement));
        RecordEnvelope intent = estate.Add("operation", by, $$$$"""
            {"provider":"fixture","action":"agent-run","identity":"{{{{run}}}}","intent":"Fixture reading run.",
             "target":{"assignment":"fixture","principal":"{{{{estate.BuilderId}}}}","workspace":"fixture"},"status":"not-started","evidence":[],
             "cap":{"wallMinutes":1},"execution":{
                "configuration":"fixture","configurationHash":"{{{{hash}}}}","resolvedRevision":"1","harnessVersion":"1.0.0","role":"agent",
                "adapter":"disabled","contextPackage":"unknown",
                "requested":{{{{choices}}}},
                "provenance":[{"scope":"launcher","source":"fixture","policy":{"choices":{{{{choices}}}} }}],
                "allocation":{"unknown":[]},
                "environment":{"policy":"fixture","inventoryHash":"{{{{inventoryHash}}}}","variables":[],"inventory":{{{{inventory.RootElement.GetRawText()}}}}},
                "exposure":{"listedDevices":["{{{{local}}}}"],"handoffs":[],"labels":[],"verdict":"pass",
                            "facts":[{"kind":"reads","name":"outside text","source":"fixture","state":"present","unprobed":false}]}}}
            """, id: run, signer: signer);
        JsonObject body = JsonNode.Parse(intent.Body.GetRawText())!.AsObject();
        body["status"] = "canceled";
        body["observed"] = new JsonObject
        {
            ["summary"] = "The supervising worker observed the stand-in exit.",
            ["at"] = RecordParser.FormatTimestamp(estate.Clock.AddSeconds(1)),
        };
        var directory = new RunDirectory(estate.Estate.Id, run);
        directory.Create();
        state ??= ExitedStandIn();
        state.Run = run;
        directory.Write(state);
        estate.Add("operation", by, body.ToJsonString(), supersedes: intent.Id, signer: signer);
        return run;
    }

    private static RunObservedState ExitedStandIn()
    {
        using Process process = StartHeldProcess(groupLeader: false);
        var state = new RunObservedState
        {
            ProcessId = process.Id,
            LaunchedAt = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow),
        };
        RunProcesses.ReadStarts(state);
        process.StandardInput.Close();
        if (!process.WaitForExit(TestTiming.HangTimeoutMilliseconds))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            Assert.Fail("The stand-in harness did not exit.");
        }

        state.ExitedAt = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow);
        return state;
    }

    private static Process StartHeldProcess(bool groupLeader)
    {
        ProcessStartInfo hold = FixtureCommand("hold");
        if (groupLeader)
        {
            hold.ArgumentList.Insert(0, hold.FileName);
            hold.ArgumentList.Insert(0, "--");
            hold.FileName = "/usr/bin/setsid";
        }
        return Assert.IsType<Process>(Process.Start(hold));
    }

    private static RunObservedState ReadIndependentProcessStart(Process live, CancellationToken token)
    {
        using var recorder = Assert.IsType<Process>(Process.Start(FixtureCommand("record", live.Id.ToString(CultureInfo.InvariantCulture))));
        (int code, string output, string error) = FakeHarness.WaitForProbe(recorder, TestTiming.HangTimeout, "start recorder", token);
        Assert.True(code == 0, error);
        var observed = Assert.IsType<RunObservedState>(JsonSerializer.Deserialize<RunObservedState>(output, ProtocolJson.Options));
        Assert.Equal(recorder.Id, observed.Supervisor);
        Assert.Equal(live.Id, observed.ProcessId);
        return observed;
    }

    private static async Task EndHeldProcess(Process process)
    {
        process.StandardInput.Close();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TestTiming.HangTimeout);
        }
        catch (TimeoutException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(TestTiming.HangTimeout);
            throw;
        }
    }

    private static ProcessStartInfo FixtureCommand(params string[] arguments)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(RunReconciliationApiTests).Assembly.Location);
        start.ArgumentList.Add(ProcessFixture);
        foreach (string argument in arguments) start.ArgumentList.Add(argument);

        start.Environment.Clear();
        foreach (string name in new[] { "DOTNET_ROOT", "DOTNET_ROOT_ARM64", "DOTNET_ROOT_X64", "DOTNET_ROOT_X86", "SystemRoot" })
        {
            if (Environment.GetEnvironmentVariable(name) is string value) start.Environment[name] = value;
        }
        start.Environment["VERICAIRN_TEST_MARKER"] = "run-reconcile";
        return start;
    }

    [ModuleInitializer]
    internal static void RunProcessFixture()
    {
        string[] arguments = Environment.GetCommandLineArgs();
        if (arguments is [_, ProcessFixture, "hold"])
        {
            Console.WriteLine("ready");
            _ = Console.In.Read();
            Environment.Exit(0);
        }
        if (arguments is [_, ProcessFixture, "record", string target])
        {
            var state = new RunObservedState
            {
                Supervisor = Environment.ProcessId,
                ProcessId = int.Parse(target, CultureInfo.InvariantCulture),
            };
            RunProcesses.ReadStarts(state);
            Console.WriteLine(JsonSerializer.Serialize(state, ProtocolJson.Options));
            Environment.Exit(0);
        }
    }
}
