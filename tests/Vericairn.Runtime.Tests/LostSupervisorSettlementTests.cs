// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// FIX-82: a run whose supervising worker died is never observed exiting. Once that worker's process and the harness's boundary
/// are gone and nothing was observed for longer than the stall limit, worker stop, worker settle or a runtime start settles it as
/// exited without observation, once, releasing its branch, keeping its workspace and charging the usage observed up to its last
/// heartbeat. A run that may still be observed keeps today's answer. The supervisor here is a real process the test kills.
/// </summary>
public sealed class LostSupervisorSettlementTests
{
    private const string Budget = """{"wallMinutes":60,"tokens":5000,"attemptsPerStep":3,"concurrency":2}""";
    private const string CurrencyBudget = """{"wallMinutes":60,"tokens":5000,"currency":{"amount":1000,"unit":"USD"},"attemptsPerStep":3,"concurrency":2}""";
    private const string Draft = "uncommitted work kept for inspection\n";

    [Fact]
    public void LinuxSingleViewStartupSettlesAfterTheSupervisorAndWholeGroupWereReaped()
    {
        using var run = new RunEstate(Budget);
        Lost lost = Abandon(run, "single-view-startup");
        using var proc = new SingleViewProcfs(Path.Combine(run.Scratch, "proc"));
        proc.Capture(lost.State);
        WriteObservation(lost, TimeSpan.FromMinutes(3), tokens: 1200);
        proc.Reap(SingleViewProcfs.Member);
        proc.Reap(SingleViewProcfs.Harness);
        proc.Reap(SingleViewProcfs.Supervisor);

        run.Restart(lost.Options);

        RunRow settled = run.Row(lost.Run);
        Assert.Equal("known-failure", settled.Status);
        RunObservedState snapshot = lost.Directory.Read()!;
        Assert.Equal("known-failure", snapshot.Settled);
        Assert.True(snapshot.LinuxView is { SinglePidView: true, PidNamespace: null });
        Assert.Equal(proc.BootId, snapshot.LinuxBootId);
        Assert.Equal(123, snapshot.ProcessStartedBootTicks);
        Assert.Equal(123, snapshot.SupervisorStartedBootTicks);
        Assert.Equal(3, Revisions(run, lost.Run));
        Assert.Equal(0, Assert.Single(run.Service.Runs().Goals).InFlight);
        Assert.Equal(1200, settled.Charged.GetProperty("tokens").GetInt64());
    }

    [Theory]
    [InlineData("different boot")]
    [InlineData("boot unavailable")]
    [InlineData("no launch evidence")]
    [InlineData("no recovery evidence")]
    [InlineData("filtered procfs")]
    [InlineData("covered procfs")]
    [InlineData("/proc/sys")]
    [InlineData("/proc/sys/kernel")]
    [InlineData("/proc/sys/kernel/random")]
    [InlineData("/proc/sys/kernel/random/boot_id")]
    [InlineData("live harness")]
    [InlineData("live group member")]
    [InlineData("missing stat for a live PID")]
    [InlineData("unreadable stat")]
    [InlineData("old snapshot")]
    public void LinuxSingleViewKeepsTheBoundaryUnresolvedWithoutCompleteEvidence(string obstacle)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "single-pid-" + Guid.NewGuid().ToString("N"));
        using var proc = new SingleViewProcfs(scratch);
        try
        {
            var state = new RunObservedState();
            if (obstacle == "no launch evidence") File.Delete(proc.NamespaceEntry);
            proc.Capture(state);
            if (obstacle == "no launch evidence") File.WriteAllText(proc.NamespaceEntry, "");
            proc.Reap(SingleViewProcfs.Supervisor);
            if (obstacle != "live group member") proc.Reap(SingleViewProcfs.Member);
            if (obstacle is not ("live harness" or "missing stat for a live PID" or "unreadable stat"))
                proc.Reap(SingleViewProcfs.Harness);

            switch (obstacle)
            {
                case "different boot":
                    File.WriteAllText(proc.BootIdFile, Guid.NewGuid().ToString("D"));
                    break;
                case "boot unavailable":
                    File.Delete(proc.BootIdFile);
                    break;
                case "no recovery evidence":
                    File.Delete(proc.NamespaceEntry);
                    break;
                case "filtered procfs":
                    File.AppendAllText(proc.MountInfo, ",hidepid=2");
                    break;
                case "covered procfs":
                    File.AppendAllText(proc.MountInfo, $"\n12 10 0:2 / /proc/{SingleViewProcfs.Harness} rw - tmpfs tmpfs rw");
                    break;
                case "/proc/sys" or "/proc/sys/kernel" or "/proc/sys/kernel/random" or "/proc/sys/kernel/random/boot_id":
                    File.AppendAllText(proc.MountInfo, $"\n12 10 0:2 / {obstacle} rw - tmpfs tmpfs rw");
                    break;
                case "missing stat for a live PID":
                    File.Delete(proc.StatPath(SingleViewProcfs.Harness));
                    break;
                case "unreadable stat":
                    File.Delete(proc.StatPath(SingleViewProcfs.Harness));
                    Directory.CreateDirectory(proc.StatPath(SingleViewProcfs.Harness));
                    break;
                case "old snapshot":
                    // Revision 9 wrote the default view with no PID namespace on this kernel.
                    var old = JsonSerializer.SerializeToNode(state, ProtocolJson.Options)!.AsObject();
                    old["linuxView"] = JsonNode.Parse("""{"pidNamespace":null,"bootOffsetNanoseconds":null}""");
                    state = old.Deserialize<RunObservedState>(ProtocolJson.Options)!;
                    break;
            }

            Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.Boundary(state, DateTimeOffset.UtcNow));
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    private sealed class SingleViewProcfs : IDisposable
    {
        internal const int Supervisor = 41001;
        internal const int Harness = 41002;
        internal const int Member = 41003;
        private readonly string root;
        internal Guid BootId { get; } = Guid.NewGuid();
        private readonly LinuxProcessEvidence? previous = RunProcesses.LinuxEvidence.Value;

        internal SingleViewProcfs(string root)
        {
            this.root = root;
            Directory.CreateDirectory(Path.GetDirectoryName(NamespaceEntry)!);
            Directory.CreateDirectory(Path.GetDirectoryName(MountInfo)!);
            File.WriteAllText(NamespaceEntry, "");
            Directory.CreateDirectory(Path.GetDirectoryName(BootIdFile)!);
            File.WriteAllText(BootIdFile, BootId.ToString("D"));
            File.WriteAllText(MountInfo, "10 1 0:1 / /proc rw - proc proc rw");
            File.WriteAllText(Path.Combine(root, "self", "status"), FormattableString.Invariant($"Pid:\t{Environment.ProcessId}\n"));
            foreach (int pid in new[] { Supervisor, Harness, Member })
            {
                Directory.CreateDirectory(ProcessDirectory(pid));
                int group = pid == Supervisor ? Supervisor : Harness;
                File.WriteAllText(StatPath(pid),
                    FormattableString.Invariant($"{pid} (fixture) S 1 {group} 0 0 0 0 0 0 0 0 0 0 0 0 0 0 1 0 123"));
            }
            Evidence = new(root, pid => !Directory.Exists(ProcessDirectory(pid)),
                group => group == Harness && !Directory.Exists(ProcessDirectory(Harness)) && !Directory.Exists(ProcessDirectory(Member)));
        }

        internal LinuxProcessEvidence Evidence { get; }
        internal string BootIdFile => Path.Combine(root, "sys", "kernel", "random", "boot_id");
        internal string NamespaceEntry => Path.Combine(root, "self", "ns", "mnt");
        internal string MountInfo => Path.Combine(root, "thread-self", "mountinfo");
        private string ProcessDirectory(int pid) => Path.Combine(root, pid.ToString(CultureInfo.InvariantCulture));
        internal string StatPath(int pid) => Path.Combine(ProcessDirectory(pid), "stat");
        internal void Reap(int pid) => Directory.Delete(ProcessDirectory(pid), recursive: true);

        internal void Capture(RunObservedState state)
        {
            RunProcesses.LinuxEvidence.Value = Evidence;
            state.Supervisor = Supervisor;
            state.ProcessId = Harness;
            RunProcesses.ReadStarts(state);
        }

        public void Dispose() => RunProcesses.LinuxEvidence.Value = previous;
    }

    [Fact]
    public async Task LinuxUnprovenLegacyClockDoesNotRecoverWhileTheSupervisorIsLive()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The legacy projection reads the live supervisor's Linux procfs start.");
        using var run = new RunEstate(Budget);
        Lost lost = Abandon(run, "legacy-clock");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        // A later local start models the projection after a forward clock step without setting the host clock.
        TimeSpan untilProjectionIsLater = lost.LaunchedAt.AddSeconds(4) - DateTimeOffset.UtcNow;
        if (untilProjectionIsLater > TimeSpan.Zero) await Task.Delay(untilProjectionIsLater, cancellation);

        var start = new ProcessStartInfo("/usr/bin/sleep", "30") { UseShellExecute = false };
        start.Environment.Clear();
        start.Environment["VERICAIRN_PROCESS_TEST_CHILD"] = "1";
        using Process supervisor = Process.Start(start)!;
        try
        {
            Write(lost, supervisor.Id, lost.State.ProcessId!.Value, TimeSpan.FromMinutes(3), tokens: 1200);
            lost.State.SupervisorStartedBootTicks = null;
            lost.State.SupervisorLinuxPidInode = null;
            lost.State.SupervisorStartedUtcTicks = lost.LaunchedAt.UtcTicks;
            lost.Directory.Write(lost.State);
            Assert.Equal(ProcessJudgment.Gone, RunProcesses.Boundary(lost.State, lost.LaunchedAt));
            Assert.False(supervisor.HasExited);

            foreach (string path in new[] { "settle", "startup", "stop" })
            {
                string? message = Act(run, lost, path);
                Assert.Equal("dispatched", run.Row(lost.Run).Status);
                Assert.Equal(2, Revisions(run, lost.Run));
                Assert.Null(lost.Directory.Read()!.Settled);
                if (message is not null) Assert.Contains("supervised it cannot be established gone", message, StringComparison.Ordinal);
            }
        }
        finally
        {
            if (!supervisor.HasExited) supervisor.Kill();
            await supervisor.WaitForExitAsync(cancellation).WaitAsync(TestTiming.HangTimeout, cancellation);
        }
    }

    [Theory]
    [InlineData("settle")]
    [InlineData("startup")]
    [InlineData("stop")]
    public void NativeRecoveryUsesTheLaunchWindowForALiveSupervisor(string path)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS() || OperatingSystem.IsWindows(), "Pins native macOS and Windows recovery.");
        using var run = new RunEstate(Budget);
        Lost lost = Abandon(run, "native-start");
        // Keep the Windows process handle through recovery so its PID cannot be reused after exit.
        using Process? harness = OperatingSystem.IsWindows() ? StartWindowsHarness() : null;
        if (harness is not null)
        {
            try
            {
                lost.State.ProcessId = harness.Id;
                lost.State.ProcessStartedUtcTicks = harness.StartTime.ToUniversalTime().Ticks;
                Assert.True(harness.WaitForExit(TestTiming.ParallelHangTimeout), "The Windows stand-in did not exit.");
                Assert.Equal(0, harness.ExitCode);
            }
            finally
            {
                if (!harness.HasExited)
                {
                    harness.Kill();
                    Assert.True(harness.WaitForExit(TestTiming.ParallelHangTimeout), "The Windows stand-in did not exit after termination.");
                }
            }
        }

        using Process supervisor = Process.GetCurrentProcess();
        long actual = supervisor.StartTime.ToUniversalTime().Ticks;
        Assert.True(actual < lost.LaunchedAt.AddSeconds(5).UtcTicks);
        lost.State.Supervisor = supervisor.Id;
        lost.State.SupervisorStartedUtcTicks = actual - 1;
        WriteObservation(lost, TimeSpan.FromMinutes(3), tokens: 1200);

        Assert.Equal(ProcessJudgment.Gone, RunProcesses.Boundary(lost.State, lost.LaunchedAt));
        string? message = Act(run, lost, path);
        if (message is not null) Assert.Contains("The worker process that supervised it is still running", message, StringComparison.Ordinal);
        Assert.Equal("dispatched", run.Row(lost.Run).Status);
        Assert.Equal(2, Revisions(run, lost.Run));
        RunObservedState retained = lost.Directory.Read()!;
        Assert.Null(retained.Settled);
        Assert.Equal(lost.State.ProcessId, retained.ProcessId);
        Assert.Equal(lost.State.ProcessStartedUtcTicks, retained.ProcessStartedUtcTicks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NativeCustodyUsesTheNumericSupervisor(bool validLaunch)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS() || OperatingSystem.IsWindows(), "Pins native macOS and Windows custody.");
        using var run = new RunEstate(Budget);
        Lost lost = Abandon(run, "native-custody");
        Write(lost, Environment.ProcessId, lost.State.ProcessId!.Value, TimeSpan.FromMinutes(3), tokens: 1200);
        lost.State.SupervisorStartedUtcTicks = Assert.IsType<long>(lost.State.SupervisorStartedUtcTicks) - 1;
        if (!validLaunch) lost.State.LaunchedAt = null;

        string home = Path.Combine(run.Scratch, "custody");
        string runPath = Path.Combine(home, "estates", run.Service.Session.Manifest.Estate, "runs", lost.Run);
        Directory.CreateDirectory(runPath);
        string snapshot = Path.Combine(runPath, "state.json");
        File.WriteAllBytes(snapshot, JsonSerializer.SerializeToUtf8Bytes(lost.State, ProtocolJson.Options));
        Assert.True(CustodyGuard.UnsettledAgentRuns(home));

        lost.State.Supervisor = lost.Supervisor;
        File.WriteAllBytes(snapshot, JsonSerializer.SerializeToUtf8Bytes(lost.State, ProtocolJson.Options));
        Assert.False(CustodyGuard.UnsettledAgentRuns(home));
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("settle")]
    [InlineData("startup")]
    public void ARunWhoseSupervisorWasKilledSettlesOnceFreeingItsBranchKeepingItsWorkspaceAndChargingItsObservedUsage(string path)
    {
        using var run = new RunEstate(Budget);
        Lost lost = Abandon(run, "killed-supervisor");
        string draft = Path.Combine(lost.Workspace, "draft.txt");
        File.WriteAllText(draft, Draft);
        int harness = lost.State.ProcessId!.Value;

        // Evidence that the run may still be observed keeps today's answer on every path: the recorded worker running
        // (this process, started before the launch), the harness running, or a heartbeat within the stall limit.
        foreach ((string Case, int Supervisor, int Harness, TimeSpan Heartbeat) live in new[]
        {
            ("supervisor", Environment.ProcessId, harness, TimeSpan.FromMinutes(3)),
            ("harness", lost.Supervisor, Environment.ProcessId, TimeSpan.FromMinutes(3)),
            ("heartbeat", lost.Supervisor, harness, TimeSpan.FromHours(1) - TimeSpan.FromMinutes(1)),
        })
        {
            Write(lost, live.Supervisor, live.Harness, live.Heartbeat, tokens: 1200);
            string? message = Act(run, lost, path);
            // A startup that stores no settlement judges the estate once for both of its passes (FIX-136).
            if (path == "startup") Assert.Equal((1, 1), (run.Service.Session.Loads, run.Service.StartupJudgments));
            Assert.True(run.Row(lost.Run).Status == "dispatched", live.Case);
            Assert.Equal(2, Revisions(run, lost.Run));
            if (message is not null)
            {
                string reason = live.Case switch
                {
                    "heartbeat" => "within its stall limit",
                    "harness" when OperatingSystem.IsLinux() && lost.State.ProcessLinuxPidInode is null => "harness boundary cannot be established gone",
                    "harness" => "harness is still running",
                    _ when OperatingSystem.IsLinux() && lost.State.SupervisorLinuxPidInode is null => "worker process that supervised it cannot be established gone",
                    _ => "worker process that supervised it is still running",
                };
                Assert.Contains(reason, message, StringComparison.Ordinal);
            }
            if (path == "stop") Assert.Contains("stays in flight, charged at its cap", message, StringComparison.Ordinal);
        }

        Write(lost, lost.Supervisor, harness, TimeSpan.FromMinutes(3), tokens: 1200);
        string? settledMessage = Act(run, lost, path);
        // One that stores a settlement judges the estate again for its attention pass, which so reads what the settlement wrote.
        if (path == "startup") Assert.Equal(2, run.Service.StartupJudgments);
        if (settledMessage is not null) Assert.Contains("exited without observation", settledMessage, StringComparison.Ordinal);

        RunRow row = run.Row(lost.Run);
        Assert.Equal("known-failure", row.Status);
        Assert.Equal(3, Revisions(run, lost.Run));
        // Charged what was observed up to the last heartbeat, never the cap: three of ten wall minutes and 1200 of 5000 tokens.
        Assert.Equal(3, row.Charged.GetProperty("wallMinutes").GetInt64());
        Assert.Equal(1200, row.Charged.GetProperty("tokens").GetInt64());
        Assert.Empty(row.Usage!.Value.GetProperty("unreported").EnumerateArray());
        JsonElement settlement = AgentRuns.Find(run.Estate.Load(), lost.Run)!.Latest.Body;
        Assert.StartsWith("Exited without observation.", settlement.GetProperty("observed").GetProperty("summary").GetString(), StringComparison.Ordinal);
        Assert.Contains(settlement.GetProperty("evidence").EnumerateArray(),
            e => e.GetProperty("summary").GetString()!.Contains("Its exit was not observed", StringComparison.Ordinal));
        Assert.Contains(row.Signals!, s => s.Code == "audit-unverified" && s.Summary.Contains("exited without observation", StringComparison.Ordinal));
        Assert.Contains("unverified", row.Scope!.Problem, StringComparison.Ordinal);
        if (path == "stop")
        {
            // The stop is recorded as requested: no worker transmitted it, and no containment was observed.
            Assert.Equal(run.Estate.OperatorId, row.Stop!.RequestedBy);
            Assert.Null(row.Stop.TransmittedAt);
            Assert.Null(row.Stop.ContainedAt);
        }
        else Assert.Null(row.Stop);
        Assert.Equal("known-failure", lost.Directory.Read()!.Settled);
        Assert.Equal(0, Assert.Single(run.Service.Runs().Goals).InFlight);
        Assert.Equal(Draft, File.ReadAllText(draft));

        // Settled exactly once: stop, settle and a runtime start leave the settlement as it is.
        Assert.False(run.Service.RunStop(lost.Run, new RunStopRequest(run.Estate.OperatorId)).Ok);
        Assert.Equal("already-settled", run.Service.RunSettle(lost.Run, new(run.Estate.OperatorId)).Problem!.Code);
        run.Restart(lost.Options);
        Assert.Equal(3, Revisions(run, lost.Run));

        // The branch is free. The next run keeps the workspace path and replaces its uncommitted contents.
        string next = run.Report("next-attempt");
        RunResponse again = run.Start("generic", "generic", next, wallMinutes: 1);
        Assert.True(again.Ok, again.Message);
        Assert.Equal("observed-success", run.Settled(again.Run).Status);
        Assert.Equal(lost.Workspace, Assert.Single(FakeHarness.Reports(next))["directory"]!.GetValue<string>());
        Assert.False(File.Exists(draft));
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARequestedStopKeepsTheFindingsOfARefusedSettlementBatch(bool pauseGoal)
    {
        using var run = new RunEstate(Budget, keepOperatorKey: pauseGoal);
        Action restoreOperator = pauseGoal ? RunEstate.WithholdFixtureKeys(run.OperatorDevice) : static () => { };
        Lost lost;
        try { lost = Abandon(run, "refused-stop-settlement"); }
        finally { restoreOperator(); }
        Write(lost, lost.Supervisor, lost.State.ProcessId!.Value, TimeSpan.FromMinutes(3), tokens: 1200);

        // This retained warning would be written both on the settlement and in its review ask.
        string localPath = string.Join('/', "", "Users", "example", "notes");
        lost.State.Signals = [new("scope-settlement", "warning", lost.State.Heartbeat!, $"Inspect {localPath} for this fixture.")];
        lost.Directory.Write(lost.State);
        IReadOnlyList<AuthoredRecord>? batch = null;
        run.Service.BeforeValidatingRecords = records => batch = records;

        RunStopResponse stopped;
        if (pauseGoal)
        {
            WriteOutcome paused = run.Service.GoalPause(run.Goal, new(run.Estate.OperatorId) { StopRuns = true });
            Assert.True(paused.Ok, paused.Problem?.Message);
            Assert.Equal("goal-status", run.Estate.Load().ById[paused.Written!.Id].Type);
            JsonElement response = JsonSerializer.SerializeToElement(paused, ProtocolJson.Options);
            Assert.True(response.TryGetProperty("runStops", out JsonElement stops));
            stopped = Assert.Single(stops.Deserialize<RunStopResponse[]>(ProtocolJson.Options)!);
        }
        else
        {
            stopped = run.Service.RunStop(lost.Run, new(run.Estate.OperatorId, "End the fixture."));
        }

        Assert.True(stopped.Ok);
        Assert.Equal("requested", stopped.State);
        Assert.Equal("requested", stopped.Stop!.State);
        Assert.Null(stopped.Stop.TransmittedAt);
        Assert.Equal("dispatched", run.Row(lost.Run).Status);
        Assert.Equal(2, Revisions(run, lost.Run));
        Assert.NotNull(batch);
        Assert.Equal(["operation", "ask"], batch.Select(record => record.Envelope.Type));
        var expected = batch.SelectMany(record => EstateChecks.Content(record.RelativePath, record.Bytes))
            .Where(finding => finding.Severity == Severity.Error).OrderBy(finding => finding.Location, StringComparer.Ordinal)
            .Select(finding => new FindingDto("error", finding.Code, finding.Location, finding.Message)).ToArray();
        Assert.Equal(2, expected.Length);
        Assert.Equal("unresolved", stopped.Problem?.Code);
        Assert.Equal(expected, stopped.Problem!.Findings.OrderBy(finding => finding.Location, StringComparer.Ordinal));
        Assert.Equal(expected, run.Row(lost.Run).SettlementProblem!.Findings.OrderBy(finding => finding.Location, StringComparer.Ordinal));
        EstateModel model = run.Estate.Load();
        Assert.DoesNotContain(batch, record => model.ById.ContainsKey(record.Envelope.Id));
    }

    [Fact]
    public void TheReleasedTwoParameterSettledMethodIsStillPublic()
    {
        var method = typeof(RunSupervisor).GetMethod(nameof(RunSupervisor.Settled), [typeof(string), typeof(string)]);
        Assert.NotNull(method);
        Assert.False(method.IsStatic);
        Assert.Equal(typeof(void), method.ReturnType);
    }

    [Fact]
    public void AnObservedSettlementRefusalReachesTheRunAndStopReaders()
    {
        using var run = new RunEstate(Budget);
        Lost lost = Abandon(run, "observed-settlement-refusal");
        var finding = new FindingDto("error", "portability.absolute-path", "records/ask/review.json", "The review question contains a machine path.");
        var problem = new Problem("rejected", "The settlement batch was refused.", [finding]);
        lost.State.ExitedAt = lost.State.Heartbeat;
        lost.State.Problem = problem.Message;
        lost.State.SettlementProblem = problem;
        lost.Directory.Write(lost.State);

        RunStopResponse stopped = run.Service.RunStop(lost.Run, new(run.Estate.OperatorId, "End the fixture."));

        Assert.True(stopped.Ok);
        Assert.Equal("requested", stopped.State);
        Assert.Equal(finding, Assert.Single(stopped.Problem!.Findings));
        Assert.Equal(finding, Assert.Single(run.Row(lost.Run).SettlementProblem!.Findings));
    }

    [Theory]
    [InlineData(9000L)]
    [InlineData(null)]
    public void UsageObservedBeyondTheCapIsChargedAtMostTheCapAndUnreportedUsageAtTheCap(long? tokens)
    {
        using var run = new RunEstate(CurrencyBudget);
        Lost lost = Abandon(run, "beyond-the-cap");
        Write(lost, lost.Supervisor, lost.State.ProcessId!.Value, TimeSpan.FromMinutes(30), tokens);
        RunSettleResponse settled = run.Service.RunSettle(lost.Run, new(run.Estate.OperatorId));
        Assert.True(settled.Ok, settled.Message);
        Assert.Equal("known-failure", settled.Status);
        RunRow row = run.Row(lost.Run);
        Assert.Equal(10, row.Usage!.Value.GetProperty("wallMinutes").GetInt64());
        Assert.Equal(10, row.Charged.GetProperty("wallMinutes").GetInt64());
        Assert.Equal(5000, row.Charged.GetProperty("tokens").GetInt64());
        // No shipped launcher's price is retained while a run is observed, so currency is unknown and charged at its cap.
        Assert.Equal(1000, row.Charged.GetProperty("currency").GetProperty("amount").GetInt64());
        Assert.Equal(tokens is null ? ["tokens", "currency"] : ["currency"], row.Usage.Value.GetProperty("unreported").EnumerateArray().Select(u => u.GetString()));
        Assert.Equal(tokens is not null, row.Usage.Value.TryGetProperty("tokens", out _));
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Fact]
    public void ProcessIdentityCountsOnlyAnObservedAbsenceOrAnIdReusedAfterTheLaunch()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string scratch = Path.Combine(Path.GetTempPath(), "vericairn-lost-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            using var owner = FakeHarness.OwnStandIns(scratch);
            int killed = Killed(Path.Combine(scratch, "killed.jsonl"), condition =>
            {
                using var changed = new FileSignal(scratch);
                changed.Until(condition, "the stand-in supervisor", TestTiming.ParallelHangTimeout, TestContext.Current.CancellationToken);
            });
            var absent = new RunObservedState { ProcessId = killed };
            RunProcesses.ReadStarts(absent);
            Assert.Equal(ProcessJudgment.Gone, RunProcesses.Harness(absent, now).Judgment);
            Assert.Equal(ProcessJudgment.Gone, RunProcesses.Boundary(absent, now));
            // This process started before now, so it may be the recorded one.
            var live = new RunObservedState { ProcessId = Environment.ProcessId };
            Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.Harness(live, now).Judgment);
            Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.Boundary(live, now));
            using Process current = Process.GetCurrentProcess();
            Assert.Equal(OperatingSystem.IsLinux() ? ProcessJudgment.Unresolved : ProcessJudgment.Gone,
                RunProcesses.Harness(live, current.StartTime.ToUniversalTime().AddDays(-1)).Judgment);
            Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.Harness(new(), now).Judgment);
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    internal sealed record Lost(string Run, RunDirectory Directory, RunObservedState State, DateTimeOffset LaunchedAt, int Supervisor, string Workspace, WorkerOptions Options);

    // A run whose worker observed its exit is turned back into the snapshot its worker last wrote before it was killed: no exit,
    // no settlement, a supervisor process that is gone. Its harness really exited. The worker's clock then reads an hour after
    // the launch, beyond the stall limit, while the processes are the machine's own. A caller may start the run its own way, such
    // as a goal's step, with a cap of ten wall minutes.
    internal static Lost Abandon(RunEstate run, string name, Func<string, RunResponse>? start = null)
    {
        run.Service.BeforeValidatingRecords = RefuseSettlement;
        string report = run.Report(name);
        RunResponse started = start?.Invoke(report) ?? run.Start("generic", "generic", report, wallMinutes: 10);
        Assert.True(started.Ok, started.Message);
        Assert.Equal("dispatched", started.Status);
        var directory = new RunDirectory(run.Service.Session.Manifest.Estate, started.Run);
        run.WaitUntil(() => directory.Read() is { ExitedAt: not null, Problem: not null, Settled: null }, "the refused settlement");
        int supervisor = Killed(run.Report(name + "-supervisor"), condition => run.WaitUntil(condition, "the stand-in supervisor"));
        // Dispose joins the original supervision, which reaped the harness, before the snapshot is rewritten; the restart
        // below then recovers nothing from an exit.
        run.Service.Dispose();
        RunObservedState state = directory.Read()!;
        DateTimeOffset launched = DateTimeOffset.Parse(state.LaunchedAt!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        JsonObject reported = Assert.Single(FakeHarness.Reports(report));
        Assert.Equal(state.ProcessId, reported["process"]!.GetValue<int>());
        WorkerOptions options = run.Service.WorkerOptions with { Clock = new WorkerClock(launched.AddHours(1)) };
        var lost = new Lost(started.Run, directory, state, launched, supervisor, reported["directory"]!.GetValue<string>(), options);
        Write(lost, supervisor, state.ProcessId!.Value, TimeSpan.FromHours(1), tokens: null);
        run.Restart(options);
        return lost;
    }

    internal static void Write(Lost lost, int supervisor, int harness, TimeSpan heartbeat, long? tokens)
    {
        lost.State.Supervisor = supervisor;
        lost.State.ProcessId = harness;
        RunProcesses.ReadStarts(lost.State);
        WriteObservation(lost, heartbeat, tokens);
    }

    private static void WriteObservation(Lost lost, TimeSpan heartbeat, long? tokens)
    {
        RunObservedState state = lost.State;
        state.ExitCode = null;
        state.ExitedAt = null;
        state.Outcome = null;
        state.Scope = null;
        state.SettlementPrepared = false;
        state.Settled = null;
        state.Problem = null;
        state.SettlementProblem = null;
        state.Stop = null;
        state.Heartbeat = RecordParser.FormatTimestamp(lost.LaunchedAt + heartbeat);
        state.Heartbeats = 90;
        state.Tokens = tokens;
        lost.Directory.Write(state);
    }

    // The path under test: worker stop, worker settle, or a runtime start. Stop and settle report their message.
    private static string? Act(RunEstate run, Lost lost, string path)
    {
        if (path == "stop")
        {
            RunStopResponse asked = run.Service.RunStop(lost.Run, new RunStopRequest(run.Estate.OperatorId, "The shell that supervised it closed."));
            Assert.True(asked.Ok, asked.Message);
            Assert.Equal("requested", asked.State);
            return asked.Message;
        }

        if (path == "settle")
        {
            RunSettleResponse settled = run.Service.RunSettle(lost.Run, new(run.Estate.OperatorId));
            Assert.True(settled.Ok || settled.Problem!.Code == "in-flight", settled.Message);
            return settled.Message;
        }

        run.Restart(lost.Options);
        return null;
    }

    private static Process StartWindowsHarness()
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c exit 0")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        RepositoryProgramProbe.Allowlist(start);
        return Process.Start(start)!;
    }

    // A real supervisor stand-in: started, observed running, then killed and reaped.
    private static int Killed(string ready, Action<Func<bool>> waitUntil)
    {
        List<string> command = FakeHarness.Command("ignore-stop", ready);
        var info = new ProcessStartInfo(command[0]) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in command.Skip(1)) info.ArgumentList.Add(argument);
        RepositoryProgramProbe.Allowlist(info);
        using Process process = Process.Start(info)!;
        try
        {
            waitUntil(() => File.Exists(ready));
            return process.Id;
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            CancellationToken cancellation = TestContext.Current.CancellationToken;
            TestTiming.WaitForParallelAsync(process.WaitForExitAsync(cancellation), cancellationToken: cancellation).GetAwaiter().GetResult();
        }
    }

    private static int Revisions(RunEstate run, string id) => AgentRuns.Find(run.Estate.Load(), id)!.Revisions.Count;

    private static void RefuseSettlement(IReadOnlyList<AuthoredRecord> records)
    {
        if (records.Any(r => r.Envelope.Type == "operation" && EstateModel.BodyString(r.Envelope, "status") is "observed-success" or "known-failure"))
            throw new IOException("Synthetic settlement validation failure.");
    }
}
