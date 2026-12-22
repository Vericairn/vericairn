// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Updates;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;
using Vericairn.Runtime.Workers;
using Vericairn.TestSupport;

namespace Vericairn.Cli.Tests;

/// <summary>
/// vericairn worker, the worker contract on the command line (the estate's design/goals.md § 7): the launchers listed, an assignment
/// carried by a coding agent through Claude Code's launcher toward its exit question, the agent recording its attempt and result
/// through the MCP server the worker configured for it, the run's cap and usage listed, and a claim of done that stays a claim. Every
/// harness is the tests' stand-in; no coding agent runs.
/// </summary>
[Collection("cli")]
public sealed class WorkerJourneyTests : IDisposable
{
    private readonly IReadOnlyList<Vericairn.Runtime.Workers.IAgentLauncher> originalLaunchers;
    private readonly string? previousHome;
    private readonly string scratchHome;

    public WorkerJourneyTests()
    {
        _ = CliHarness.Run("--help");
        previousHome = Environment.GetEnvironmentVariable(VericairnHome.EnvironmentVariable);
        scratchHome = CliHarness.TempDirectory("worker-home");
        Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, scratchHome);
        var registry = Vericairn.Runtime.Providers.ProviderRegistry.Current;
        originalLaunchers = registry.Launchers.ToArray();
        foreach (var launcher in originalLaunchers) registry.Register(new ReportedLauncher(launcher));
    }

    public void Dispose()
    {
        foreach (var launcher in originalLaunchers) Vericairn.Runtime.Providers.ProviderRegistry.Current.Register(launcher);
        Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, previousHome);
        CliHarness.Delete(scratchHome);
    }

    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    private static readonly string[] GitIdentity = ["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false"];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnExitedRunCanBeSettledLaterFromTheCommandLine(bool json)
    {
        string root = CliHarness.TempDirectory("worker-settle");
        string scratch = CliHarness.TempDirectory("worker-settle-scratch");
        try
        {
            (string op, string builder, _, string assignment, string resource) = Estate(root, scratch);
            using EstateService service = EstateService.Open(root);
            service.WorkerOptions = new WorkerOptions { Heartbeat = TimeSpan.FromMilliseconds(100) };
            service.BeforeValidatingRecords = records =>
            {
                if (records.Any(r => r.Envelope.Type == "operation" && r.Envelope.Body.GetProperty("status").GetString() == "observed-success"))
                    throw new IOException("Synthetic failed settlement.");
            };
            RunResponse started = service.RunStart(new(assignment, "generic", builder, op, resource,
                Settings: new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = FakeHarness.Setting("generic", Path.Combine(scratch, "settle.jsonl")) }));
            Assert.True(started.Ok, started.Message);
            var directory = new RunDirectory(service.Session.Manifest.Estate, started.Run);
            using var changed = new FileSignal(root, directory.Path);
            changed.Until(() => directory.Read() is { ExitedAt: not null, Problem: not null }, "the failed settlement", TestContext.Current.CancellationToken);
            RecordResponse intent = service.Record(started.Run)!;
            string attentionAt = intent.Envelope.GetProperty("at").GetString()!;
            WriteOutcome warning = service.NewRecord(new("ask", op, JsonSerializer.SerializeToElement(new
            {
                to = op, state = "open", question = $"Run {started.Run} [loop/warning] needs attention at {attentionAt}: Repeated action. Inspect the run?",
                recommendation = "Inspect the run.", consequence = "The observation remains for review.",
            }), $"operation:{started.Run}:{intent.Hash}"));
            Assert.True(warning.Ok, warning.Problem?.Message);
            Assert.Contains(warning.Written!.Id, service.Asks().Text, StringComparison.Ordinal);
            string[] arguments = ["--estate", root, .. (json ? new[] { "--json" } : []), "worker", "settle", started.Run, "--by", op];
            CliHarness.Outcome unresolved = CliHarness.RunWithApi(service, null, arguments);
            Assert.Equal(2, unresolved.Code);
            Assert.Contains("could not be recorded", unresolved.Out, StringComparison.Ordinal);
            if (json) Assert.Equal("unresolved", unresolved.Json.GetProperty("problem").GetProperty("code").GetString());

            service.BeforeValidatingRecords = null;
            CliHarness.Outcome recovered = CliHarness.RunWithApi(service, null, arguments);
            Assert.Equal(0, recovered.Code);
            Assert.Contains("observed-success", recovered.Out, StringComparison.Ordinal);
            Assert.Null(directory.Read()!.Problem);
            var model = service.Session.Load();
            var ask = model.Latest(model.ById[warning.Written.Id]);
            Assert.Equal("withdrawn", ask.Body.GetProperty("state").GetString());
            Assert.DoesNotContain(warning.Written.Id, CliHarness.RunWithApi(service, null, "--estate", root, "ask").Out, StringComparison.Ordinal);
            if (json)
            {
                Assert.True(recovered.Json.GetProperty("ok").GetBoolean());
                Assert.Equal(started.Run, recovered.Json.GetProperty("run").GetString());
                Assert.Equal("operation", service.Record(recovered.Json.GetProperty("operation").GetProperty("id").GetString()!)!.Envelope.GetProperty("type").GetString());
            }
            CliHarness.Outcome again = CliHarness.RunWithApi(service, null, arguments);
            Assert.Equal(2, again.Code);
            Assert.Contains("nothing to settle", again.Out, StringComparison.Ordinal);
            Assert.Equal(0, service.Check().Errors);
        }
        finally { CliHarness.Delete(root, scratch); }
    }

    [Theory]
    [InlineData("printenv VERICAIRN_HOME", false)]
    [InlineData("echo $VERICAIRN_HOME", false)]
    [InlineData("cat \"$VERICAIRN_HOME/keys/device\"", true)]
    public void WorkerLocationObservationsContinueWhileCredentialObservationsStop(string command, bool stop)
    {
        string root = CliHarness.TempDirectory("worker-location");
        string scratch = CliHarness.TempDirectory("worker-location-scratch");
        try
        {
            (string op, string builder, _, string assignment, string resource) = Estate(root, scratch);
            string report = Path.Combine(scratch, "location.jsonl");
            File.WriteAllText(report + ".command", command);
            CliHarness.Outcome ran = CliHarness.Run("--estate", root, "worker", "run", assignment, "--launcher", "codex", "--agent", builder, "--by", op, "--repository", resource,
                "--setting", "command=" + FakeHarness.Setting("watch-codex-command-input", report));
            Assert.Contains(stop ? "known-failure" : "observed-success", ran.Out, StringComparison.Ordinal);
            string listed = CliHarness.Ok("--estate", root, "worker", "runs").Out;
            Assert.Equal(stop, listed.Contains("worker critical credentials", StringComparison.Ordinal));
            Assert.Equal(0, CliHarness.Run("--estate", root, "estate", "check").Code);
        }
        finally { CliHarness.Delete(root, scratch); }
    }

    [Fact]
    public void WorkerSettlementExcludesIgnoredOutputAndRetainsTheCommittedBranch()
    {
        string root = CliHarness.TempDirectory("worker-ignored");
        string scratch = CliHarness.TempDirectory("worker-ignored-scratch");
        try
        {
            (string op, string builder, _, string assignment, string resource) = Estate(root, scratch);
            string clone = Path.Combine(scratch, "widget");
            File.WriteAllText(Path.Combine(clone, ".gitignore"), "artifacts/\n");
            Git(clone, "add", ".gitignore");
            Git(clone, "commit", "-q", "-m", "Ignore build output");
            CliHarness.Ok("--estate", root, "worker", "run", assignment, "--launcher", "codex", "--agent", builder, "--by", op, "--repository", resource,
                "--setting", "command=" + FakeHarness.Setting("workspace-commit-ignored", Path.Combine(scratch, "commit.jsonl")));
            JsonElement run = Assert.Single(CliHarness.Ok("--estate", root, "--json", "worker", "runs").Json.GetProperty("runs").EnumerateArray());
            Assert.Equal("observed-success", run.GetProperty("status").GetString());
            Assert.Equal(1, run.GetProperty("scope").GetProperty("changed").GetInt32());
            Assert.Equal(0, run.GetProperty("scope").GetProperty("outsideCount").GetInt32());
            Git(clone, "cat-file", "-e", "refs/heads/work/w-1:widget/permitted.txt");
            Assert.False(Directory.Exists(Path.Combine(clone, "artifacts")));
            Assert.Equal(0, CliHarness.Run("--estate", root, "estate", "check").Code);
        }
        finally { CliHarness.Delete(root, scratch); }
    }

    [Fact]
    public void ExplicitExecutionChoicesReachTheIntentAndTheHarnessFromTheCommandLine()
    {
        string root = CliHarness.TempDirectory("worker-execution");
        string scratch = CliHarness.TempDirectory("worker-execution-scratch");
        try
        {
            (string op, string builder, _, string assignment, string resource) = Estate(root, scratch);
            CliHarness.Outcome ran = CliHarness.Ok("--estate", root, "worker", "run", assignment, "--launcher", "claude-code", "--agent", builder, "--by", op, "--repository", resource,
                "--configuration", "claude-code", "--execution", "model=model-b", "--execution", "effort=low", "--input-tokens", "200", "--output-tokens", "100", "--context-bytes", "1000000",
                "--setting", "command=" + FakeHarness.Setting("execution", Path.Combine(scratch, "report.jsonl")));
            Assert.Contains("settled without the agent's attempt", ran.Out, StringComparison.Ordinal);
            JsonElement run = Assert.Single(CliHarness.Ok("--estate", root, "--json", "worker", "runs").Json.GetProperty("runs").EnumerateArray());
            string status = CliHarness.Ok("--estate", root, "status").Out;
            Assert.Contains("worker signals", status, StringComparison.Ordinal);
            Assert.Contains("vericairn worker runs", status, StringComparison.Ordinal);
            Assert.Contains("settled without the agent's attempt", CliHarness.Ok("--estate", root, "worker", "runs").Out, StringComparison.Ordinal);
            using EstateService api = EstateService.Open(root);
            var custody = new RunDirectory(api.Session.Manifest.Estate, run.GetProperty("run").GetString()!);
            using JsonDocument retained = JsonDocument.Parse(File.ReadAllBytes(custody.ContextFile));
            JsonElement package = retained.RootElement.GetProperty("context");
            Assert.Equal("model-b", run.GetProperty("execution").GetProperty("requested").GetProperty("model").GetString());
            Assert.Equal(package.GetProperty("hash").GetString(), run.GetProperty("execution").GetProperty("contextPackage").GetString());
            Assert.Equal(package.GetProperty("bytes").GetInt64(), run.GetProperty("execution").GetProperty("allocation").GetProperty("context").GetProperty("bytes").GetInt64());
            Assert.Equal(1_000_000, run.GetProperty("execution").GetProperty("allocation").GetProperty("context").GetProperty("maxBytes").GetInt64());
            Assert.Equal(CanonicalJson.Serialize(run.GetProperty("execution")), CanonicalJson.Serialize(Vericairn.Records.Estate.AgentRuns.Find(api.Session.Load(), run.GetProperty("run").GetString()!)!.Intent.Body.GetProperty("execution")));
            Assert.Empty(api.Objects());
            Assert.Equal(200, run.GetProperty("execution").GetProperty("allocation").GetProperty("inputTokens").GetInt64());
            Assert.Equal("low", Assert.Single(run.GetProperty("executionObserved").GetProperty("reports").EnumerateArray()).GetProperty("effort").GetString());
            Assert.Contains("efforts:", CliHarness.Ok("--estate", root, "worker", "launchers").Out, StringComparison.Ordinal);
            Assert.Contains("--execution", CliHarness.Ok("goal", "step", "--help").Out, StringComparison.Ordinal);
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }
    }

    [Fact]
    public void WorkerRunsAndProgressShowRecordedObservationsAndAttention()
    {
        string root = CliHarness.TempDirectory("worker-watch");
        string scratch = CliHarness.TempDirectory("worker-watch-scratch");
        try
        {
            (string op, string builder, _, string assignment, string resource) = Estate(root, scratch);
            CliHarness.Outcome ran = CliHarness.Run("--estate", root, "worker", "run", assignment, "--launcher", "codex", "--agent", builder, "--by", op, "--repository", resource,
                "--setting", "command=" + FakeHarness.Setting("watch-codex-audit", Path.Combine(scratch, "audit.jsonl")));
            Assert.Contains("known-failure", ran.Out, StringComparison.Ordinal);
            string listed = CliHarness.Ok("--estate", root, "worker", "runs").Out;
            Assert.Contains("worker critical credentials", listed, StringComparison.Ordinal);
            Assert.Contains("ask ", listed, StringComparison.Ordinal);
            Assert.Contains("Worker observations of agent runs", CliHarness.Ok("--estate", root, "progress").Out, StringComparison.Ordinal);
            Assert.Equal(0, CliHarness.Run("--estate", root, "estate", "check").Code);
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }
    }

    [Fact]
    public void ACodingAgentCarriesAnAssignmentTowardItsExitQuestionAndItsClaimOfDoneStaysAClaim()
    {
        string root = CliHarness.TempDirectory("worker");
        string scratch = CliHarness.TempDirectory("worker-scratch");
        try
        {
            (string op, string builder, string goal, string assignment, string resource) = Estate(root, scratch);

            string launchers = CliHarness.Ok("--estate", root, "worker", "launchers").Out;
            Assert.Contains("claude-code  claude-code-cli  vericairn.launcher.agent/1  implemented", launchers, StringComparison.Ordinal);
            Assert.Contains("codex  codex-cli  vericairn.launcher.agent/1  implemented", launchers, StringComparison.Ordinal);
            Assert.Contains("generic  generic-process  vericairn.launcher.agent/1  implemented  (generic process launch is not complete agent support)", launchers, StringComparison.Ordinal);
            Assert.Contains("vericairn.launcher.agent/1", CliHarness.Ok("--estate", root, "release", "providers").Out, StringComparison.Ordinal);

            // Codex is refused before anything is recorded when its goals feature is off; the person learns why.
            CliHarness.Outcome off = CliHarness.Run("--estate", root, "worker", "run", assignment, "--launcher", "codex", "--agent", builder, "--by", op, "--repository", resource, "--setting", "command=" + FakeHarness.Setting("codex-goals-off", Path.Combine(scratch, "off.jsonl")));
            Assert.Equal(2, off.Code);
            Assert.Contains("Codex's goals feature is not enabled here", off.Err, StringComparison.Ordinal);
            Assert.Contains("--detach leaves the run to the daemon", CliHarness.Run("--estate", root, "worker", "run", assignment, "--launcher", "claude-code", "--agent", builder, "--by", op, "--repository", resource, "--detach").Err, StringComparison.Ordinal);

            // Through Claude Code's launcher the agent records its attempt and its result with the MCP server the worker configured.
            string report = Path.Combine(scratch, "claude.jsonl");
            CliHarness.Outcome ran = CliHarness.Run("--estate", root, "worker", "run", assignment, "--launcher", "claude-code", "--agent", builder, "--by", op, "--repository", resource, "--setting", "command=" + FakeHarness.Setting("mcp:" + assignment, report));
            Assert.True(ran.Code == 0, ran.Out + ran.Err + string.Join('\n', File.Exists(report) ? File.ReadAllLines(report).Select(l => l[..Math.Min(l.Length, 400)]) : []));
            Assert.Contains("dispatched  widget, branch work/w-1", ran.Out, StringComparison.Ordinal);
            Assert.Contains("cap wallMinutes 120, attemptsPerStep 2", ran.Out, StringComparison.Ordinal);
            Assert.DoesNotContain("settled without the agent's attempt", ran.Out, StringComparison.Ordinal);
            Assert.Contains("observed-success  claude-code as " + builder, ran.Out, StringComparison.Ordinal);
            Assert.Contains("tokens 600", ran.Out, StringComparison.Ordinal);

            string observed = CliHarness.Ok("--estate", root, "work", "observe", "W-1").Out;
            Assert.Contains("result", observed, StringComparison.Ordinal);
            Assert.Contains("completed, awaiting review: The widget builds and its tests pass. Done.", observed, StringComparison.Ordinal);
            JsonElement shown = CliHarness.Ok("--estate", root, "--json", "goal", "show", goal).Json;
            Assert.Equal("active", shown.GetProperty("status").GetString());
            Assert.False(shown.GetProperty("ready").GetBoolean());

            // The runs list gives each run's cap, its usage and its charge, and the goal's ledger.
            JsonElement runs = CliHarness.Ok("--estate", root, "--json", "worker", "runs").Json;
            JsonElement run = Assert.Single(runs.GetProperty("runs").EnumerateArray());
            Assert.Equal("observed-success", run.GetProperty("status").GetString());
            Assert.Equal(120, run.GetProperty("cap").GetProperty("wallMinutes").GetInt64());
            Assert.Equal(600, run.GetProperty("usage").GetProperty("tokens").GetInt64());
            JsonElement ledger = Assert.Single(runs.GetProperty("goals").EnumerateArray());
            Assert.Equal(goal, ledger.GetProperty("goal").GetString());
            Assert.Equal(run.GetProperty("charged").GetProperty("wallMinutes").GetInt64(), ledger.GetProperty("units")[0].GetProperty("spent").GetInt64());
            string listed = CliHarness.Ok("--estate", root, "worker", "runs").Out;
            Assert.Contains("  cap wallMinutes 120, attemptsPerStep 2", listed, StringComparison.Ordinal);
            Assert.Contains($"goal {goal}  active  Build the widget", listed, StringComparison.Ordinal);
            Assert.Equal(0, CliHarness.Run("--estate", root, "estate", "check").Code);
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }
    }

    [Fact]
    public void AStopNoWorkerObservesIsReportedAsRequestedOnTheCommandLine()
    {
        string root = CliHarness.TempDirectory("worker-stop");
        string scratch = CliHarness.TempDirectory("worker-stop-scratch");
        int harness = 0;
        try
        {
            (string op, string builder, _, string assignment, string resource) = Estate(root, scratch);
            string report = Path.Combine(scratch, "lingering.jsonl");
            string run;
            RunDirectory directory;
            using (EstateService service = EstateService.Open(root))
            {
                service.WorkerOptions = new WorkerOptions { Heartbeat = TimeSpan.FromMilliseconds(100) };
                RunResponse started = service.RunStart(new RunStartRequest(assignment, "generic", builder, op, resource, Settings: new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = FakeHarness.Setting("ack-stop", report) }));
                Assert.True(started.Ok, started.Message);
                run = started.Run;
                directory = new RunDirectory(service.Session.Manifest.Estate, run);
                using var changed = new FileSignal(scratch);
                changed.Until(() => File.Exists(report), "the stand-in to start", TestContext.Current.CancellationToken);
                Assert.True(File.Exists(report), "The stand-in did not start.");

                harness = FakeHarness.Reports(report)[0]["process"]!.GetValue<int>();
            }

            // The CLI is a separate process. Arrange its persisted observation as stale only after
            // the owning supervisor has been disposed; no sleeping ages the fixture on its behalf.
            RunObservedState state = Assert.IsType<RunObservedState>(directory.Read());
            Assert.NotNull(state.Heartbeat);
            state.Heartbeat = "2000-01-01T00:00:00Z";
            directory.Write(state);
            using (EstateService observer = EstateService.Open(root))
            {
                Assert.False(Assert.Single(observer.Runs().Runs, row => row.Run == run).Observed,
                    "The disposed supervisor remained observed.");
            }

            CliHarness.Outcome stopped = CliHarness.Ok("--estate", root, "worker", "stop", run, "--by", op, "--reason", "Nobody watches it.");
            Assert.Contains($"run {run}  stop requested", stopped.Out, StringComparison.Ordinal);
            Assert.Contains("transmitted: not observed", stopped.Out, StringComparison.Ordinal);
            Assert.Contains("A stop that is not observed stays requested", stopped.Out, StringComparison.Ordinal);
            Assert.Contains("stop requested at", CliHarness.Ok("--estate", root, "worker", "runs").Out, StringComparison.Ordinal);
            Assert.Equal(2, CliHarness.Run("--estate", root, "worker", "stop", "01M4TRNE1GYEK4P8MXQAB3C8Q4", "--by", op).Code);
            CliHarness.Outcome unsettled = CliHarness.Run("--estate", root, "--json", "worker", "settle", run, "--by", op);
            Assert.Equal(2, unsettled.Code);
            Assert.Equal("in-flight", unsettled.Json.GetProperty("problem").GetProperty("code").GetString());
        }
        finally
        {
            if (harness != 0)
            {
                try
                {
                    Process.GetProcessById(harness).Kill(entireProcessTree: true);
                }
                catch (ArgumentException)
                {
                    // It ended already.
                }
            }

            CliHarness.Delete(root, scratch);
        }
    }

    [Theory]
    [InlineData("settle")]
    [InlineData("stop")]
    public void LinuxSingleViewRecoverySettlesThroughTheCli(string command)
    {
        using var estate = new TestEstate(recordFormat: 2);
        estate.SetClock(DateTimeOffset.UtcNow.AddHours(-1));
        StoreSigner signer = estate.AdmitFileSigner();
        string op = estate.OperatorId;
        string run = Ulid.NewUlid(estate.Clock).Value;
        RecordEnvelope intent = estate.Add("operation", op, $$"""
            {"provider":"generic","action":"agent-run","identity":"{{run}}","intent":"Observe a fixture harness.",
             "target":{"assignment":"fixture","principal":"{{estate.BuilderId}}","workspace":"fixture","stallSeconds":"30"},
             "status":"not-started","cap":{"wallMinutes":1},"evidence":[]}
            """, id: run, signer: signer);
        string launchedAt = RecordParser.FormatTimestamp(estate.Clock.AddSeconds(1));
        JsonObject dispatch = JsonNode.Parse(intent.Body.GetRawText())!.AsObject();
        dispatch["status"] = "dispatched";
        dispatch["dispatchedAt"] = launchedAt;
        estate.Add("operation", op, dispatch.ToJsonString(), supersedes: run, signer: signer);

        // Open before writing the snapshot so the command exercises its own recovery after startup.
        using EstateService service = EstateService.Open(estate.Root);
        var directory = new RunDirectory(estate.Estate.Id, run);
        directory.Create();
        string procfs = Path.Combine(scratchHome, "proc");
        string self = Path.Combine(procfs, "self");
        string namespaces = Directory.CreateDirectory(Path.Combine(self, "ns")).FullName;
        File.WriteAllText(Path.Combine(namespaces, "mnt"), "");
        File.WriteAllText(Path.Combine(self, "status"), FormattableString.Invariant($"Pid:\t{Environment.ProcessId}\n"));
        string boot = Directory.CreateDirectory(Path.Combine(procfs, "sys", "kernel", "random")).FullName;
        File.WriteAllText(Path.Combine(boot, "boot_id"), Guid.NewGuid().ToString("D"));
        string threadSelf = Directory.CreateDirectory(Path.Combine(procfs, "thread-self")).FullName;
        File.WriteAllText(Path.Combine(threadSelf, "mountinfo"), "42 1 0:8 / /proc rw - proc proc rw\n");

        const int supervisor = int.MaxValue;
        const int harness = int.MaxValue - 1;
        const int member = int.MaxValue - 2;
        foreach (int pid in new[] { supervisor, harness, member })
        {
            string process = Directory.CreateDirectory(PidDirectory(pid)).FullName;
            int group = pid == supervisor ? supervisor : harness;
            File.WriteAllText(Path.Combine(process, "stat"),
                FormattableString.Invariant($"{pid} (fixture) S 1 {group} 1 0 -1 0 0 0 0 0 0 0 0 0 20 0 1 0 100\n"));
        }
        var state = new RunObservedState
        {
            Run = run,
            Supervisor = supervisor,
            ProcessId = harness,
            LaunchedAt = launchedAt,
            Heartbeat = launchedAt,
            HeartbeatSeconds = 1,
            MinuteTicks = TimeSpan.TicksPerMinute,
        };
        LinuxProcessEvidence? previous = RunProcesses.LinuxEvidence.Value;
        RunProcesses.LinuxEvidence.Value = new LinuxProcessEvidence(procfs, ProcessGone,
            group => group == harness && ProcessGone(harness) && ProcessGone(member));
        try
        {
            RunProcesses.ReadStarts(state);
            directory.Write(state);
            Directory.Delete(PidDirectory(harness), recursive: true);
            Directory.Delete(PidDirectory(member), recursive: true);
            Directory.Delete(PidDirectory(supervisor), recursive: true);
            Assert.Equal("dispatched", Assert.Single(service.Runs().Runs, row => row.Run == run).Status);

            CliHarness.Outcome result = CliHarness.RunWithApi(service, null, "--estate", estate.Root, "--json",
                "worker", command, run, "--by", op);

            Assert.True(result.Code == 0, result.Out + result.Err);
            RunRow settled = Assert.Single(service.Runs().Runs, row => row.Run == run);
            Assert.True(settled.Status == "known-failure", $"{settled.Status}: {result.Json.GetProperty("message").GetString()}");
            Assert.Equal("known-failure", directory.Read()!.Settled);
            if (command == "stop")
            {
                Assert.Equal("requested", settled.Stop!.State);
                Assert.Null(settled.Stop.TransmittedAt);
                Assert.Null(settled.Stop.ContainedAt);
            }
            else Assert.Null(settled.Stop);
        }
        finally { RunProcesses.LinuxEvidence.Value = previous; }

        string PidDirectory(int pid) => Path.Combine(procfs, pid.ToString(CultureInfo.InvariantCulture));
        bool ProcessGone(int pid) => !Directory.Exists(PidDirectory(pid));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ASeparateCliKeepsTheRecordedHarnessInFlightUntilItsIdentityIsGone(bool reused)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The delayed harness requires Linux identity checks during lost-observation recovery.");
        return SettleAfterHarnessEndsOrIsReplaced(reused, groupLeader: false);
    }

    [Fact]
    public Task ASeparateCliSettlesWhenAReplacementLeadsItsOwnLinuxProcessGroup()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux uses a comparable kernel start to prove group-number reuse.");
        return SettleAfterHarnessEndsOrIsReplaced(reused: true, groupLeader: true);
    }

    private async Task SettleAfterHarnessEndsOrIsReplaced(bool reused, bool groupLeader)
    {
        using var estate = new TestEstate(recordFormat: 2);
        new ReleaseUpdateStore().Configure(false);
        string scratch = CliHarness.TempDirectory("worker-live-settle-scratch");
        CancellationToken token = TestContext.Current.CancellationToken;
        try
        {
            // Date the fixture's intent and dispatch so the reader sees stale observations without a wall-clock wait.
            estate.SetClock(DateTimeOffset.UtcNow.AddHours(-1));
            StoreSigner signer = estate.AdmitFileSigner();
            string op = estate.OperatorId;
            string run = Ulid.NewUlid(estate.Clock).Value;
            RecordEnvelope intent = estate.Add("operation", op, $$"""
                {"provider":"generic","action":"agent-run","identity":"{{run}}","intent":"Observe a fixture harness.",
                 "target":{"assignment":"fixture","principal":"{{estate.BuilderId}}","workspace":"fixture","stallSeconds":"30"},
                 "status":"not-started","cap":{"wallMinutes":1},"evidence":[]}
                """, id: run, signer: signer);
            string launchedAt = RecordParser.FormatTimestamp(estate.Clock.AddSeconds(1));
            JsonObject dispatch = JsonNode.Parse(intent.Body.GetRawText())!.AsObject();
            dispatch["status"] = "dispatched";
            dispatch["dispatchedAt"] = launchedAt;
            estate.Add("operation", op, dispatch.ToJsonString(), supersedes: run, signer: signer);
            var directory = new RunDirectory(estate.Estate.Id, run);
            directory.Create();

            string report = Path.Combine(scratch, "lingering.jsonl");
            List<string> command = groupLeader
                ? ["/usr/bin/setsid", "--", "/bin/sh", "-c", """printf '%s\n' "$$"; exec /bin/cat"""]
                : FakeHarness.Command("scope-hang", report);
            ProcessStartInfo harnessStart = SettlementChild(command, scratch);
            harnessStart.RedirectStandardInput = groupLeader;
            using Process harness = Process.Start(harnessStart)!;
            try
            {
                if (groupLeader)
                {
                    string? leader = await harness.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(TestTiming.HangTimeout, token);
                    Assert.Equal(harness.Id.ToString(CultureInfo.InvariantCulture), leader);
                    Assert.False(ContainedProcess.UnixGroupGone(harness.Id));
                }
                else
                {
                    using var ready = new FileSignal(scratch);
                    await ready.UntilAsync(() => File.Exists(report), "the live harness", token);
                }
                // The supervisor's PID was reused. The ungrouped cases isolate the harness identity check.
                var retained = new RunObservedState
                {
                    Run = run,
                    Supervisor = Environment.ProcessId,
                    ProcessId = harness.Id,
                    LaunchedAt = launchedAt,
                    Heartbeat = launchedAt,
                    HeartbeatSeconds = 1,
                    MinuteTicks = TimeSpan.TicksPerMinute,
                };
                RunProcesses.ReadStarts(retained);
                Assert.NotNull(retained.ProcessStartedBootTicks);
                Assert.NotNull(retained.SupervisorStartedBootTicks);
                retained.SupervisorLinuxPidInode = null;
                retained.SupervisorStartedBootTicks -= 1;
                directory.Write(retained);

                CliHarness.Outcome live = await Settle();
                Assert.True(live.Code == 2, live.Out + live.Err);
                Assert.Equal("in-flight", live.Json.GetProperty("problem").GetProperty("code").GetString());
                string blocked = retained.ProcessLinuxPidInode is null
                    ? "Its harness boundary cannot be established gone" : "Its harness is still running";
                Assert.Contains(blocked, live.Json.GetProperty("message").GetString(), StringComparison.Ordinal);
                Assert.Null(directory.Read()!.Settled);

                if (reused)
                {
                    // Model PID reuse by retaining the same PID with an earlier start.
                    retained.ProcessLinuxPidInode = null;
                    retained.ProcessStartedBootTicks -= 1;
                    directory.Write(retained);
                    Assert.False(harness.HasExited);
                }
                else
                    await StopAndReap(harness);

                // CLI startup runs recovery before executing the command, so it already recorded the settlement.
                CliHarness.Outcome gone = await Settle();
                Assert.True(gone.Code == 2, gone.Out + gone.Err);
                Assert.Equal("already-settled", gone.Json.GetProperty("problem").GetProperty("code").GetString());
                Assert.Equal("known-failure", directory.Read()!.Settled);
                if (groupLeader)
                {
                    Assert.Null(directory.Read()!.ExitedAt);
                    Assert.False(harness.HasExited);
                    Assert.False(ContainedProcess.UnixGroupGone(harness.Id));
                }
            }
            finally { await StopAndReap(harness); }

            async Task<CliHarness.Outcome> Settle()
            {
                ProcessStartInfo start = SettlementChild([CliHarness.BuiltExecutable, "--embedded", "--estate", estate.Root,
                    "--json", "worker", "settle", run, "--by", op], scratch);
                start.Environment[VericairnHome.EnvironmentVariable] = scratchHome;
                CliChildCustody.Isolate(start);
                using Process cli = Process.Start(start)!;
                try
                {
                    Task<string> output = cli.StandardOutput.ReadToEndAsync(token);
                    Task<string> error = cli.StandardError.ReadToEndAsync(token);
                    await cli.WaitForExitAsync(token).WaitAsync(TestTiming.HangTimeout, token);
                    return new(cli.ExitCode, await output, await error);
                }
                finally { await StopAndReap(cli); }
            }
        }
        finally { CliHarness.Delete(scratch); }
    }

    private static ProcessStartInfo SettlementChild(List<string> command, string scratch)
    {
        var start = new ProcessStartInfo(command[0])
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string argument in command.Skip(1)) start.ArgumentList.Add(argument);
        start.Environment.Clear();
        foreach (string name in new[] { "PATH", "SYSTEMROOT", "WINDIR", "DOTNET_ROOT", "DOTNET_ROOT_ARM64", "DOTNET_ROOT_X64" })
            if (Environment.GetEnvironmentVariable(name) is string value) start.Environment[name] = value;
        foreach (string name in new[] { "HOME", "USERPROFILE", "TMPDIR", "TEMP", "TMP" }) start.Environment[name] = scratch;
        start.Environment["VERICAIRN_TEST_CHILD"] = "settlement";
        return start;
    }

    private static async Task StopAndReap(Process child)
    {
        if (!child.HasExited) child.Kill(entireProcessTree: true);
        await child.WaitForExitAsync().WaitAsync(TestTiming.HangTimeout);
    }

    /// <summary>An estate with the operator's key off this machine, the builder's admitted here, a goal activated, its work assigned to the builder, and the widget repository adopted with its clone registered.</summary>
    internal static (string Operator, string Builder, string Goal, string Assignment, string Resource) Estate(string root, string scratch)
    {
        string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Workers.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
        string builder = CliHarness.Ok("--estate", root, "--json", "records", "new", "principal", "--by", op, "--body", CliHarness.WriteJson(scratch, "builder.json", """{"kind":"agent","name":"Builder","roles":["builder"],"agent":{"vendor":"Example","product":"Example Agent"}}""")).Id;
        string operatorDevice = CliHarness.Ok("--estate", root, "--json", "devices", "create", "--principal", op, "--name", "Operator's laptop", "--custody", "file").Id;
        CliHarness.Ok("--estate", root, "--json", "devices", "admit", operatorDevice, "--by", op, "--note", "The first authority.");
        string builderDevice = CliHarness.Ok("--estate", root, "--json", "devices", "create", "--principal", builder, "--name", "Builder's device", "--custody", "file").Id;
        CliHarness.Ok("--estate", root, "--json", "devices", "admit", builderDevice, "--by", op, "--note", "The builder's.");
        new FileKeyStore(VericairnHome.Path()).Remove(operatorDevice);
        string goal = CliHarness.Ok("--estate", root, "--json", "goal", "propose", "--by", op, "--title", "Build the widget", "--objective", "Ship the widget.", "--done", """{"type":"work-order","fields":{"key":"W-1"},"state":"accepted"}""", "--budget", "wallMinutes=120", "--budget", "attemptsPerStep=2").Id;
        CliHarness.Ok("--estate", root, "--json", "goal", "activate", goal, "--by", op);
        CliHarness.Ok("--estate", root, "--json", "records", "new", "work-order", "--by", op, "--body", CliHarness.WriteJson(scratch, "order.json", $$"""{"key":"W-1","kind":"ordinary","title":"Build the widget","intent":"Build it.","scope":["widget"],"exitQuestion":"Does the widget build and pass its tests?","inputs":[{"type":"goal","id":"{{goal}}"}],"deliverables":["widget"]}"""));
        string clone = Path.Combine(scratch, "widget");
        Directory.CreateDirectory(clone);
        RepositoryProgramProbe.MakePrivateCheckout(clone);
        Git(clone, "init", "-q", "-b", "main");
        Git(clone, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(clone, "README.md"), "widget\n");
        Git(clone, "add", "README.md");
        Git(clone, "commit", "-q", "-m", "The first commit");
        string resource = CliHarness.Ok("--estate", root, "--json", "sources", "adopt", clone, "--by", op, "--name", "widget", "--role", "The widget's source.").Json.GetProperty("resource").GetProperty("id").GetString()!;
        CliHarness.Ok("--estate", root, "--json", "sources", "clone", clone, "--resource", resource);
        // From 0.9.4 (CODE-73) a brief with a path pattern names the repository its runs work in.
        string assignment = CliHarness.Ok("--estate", root, "--json", "work", "assign", "W-1", "--contributor", builder, "--by", op, "--repository", resource, "--brief", CliHarness.WriteJson(scratch, "brief.json", """{"outcome":"A widget.","sources":[],"permittedChanges":["path:widget/"],"prohibitedEffects":["no publication"],"workspace":["widget, a work branch"],"limits":[],"expectedOutputs":["widget"],"reviewCriteria":["the tests pass"],"recovery":"Record a result."}""")).Id;
        return (op, builder, goal, assignment, resource);
    }

    private static void Git(string directory, params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = directory };
        foreach (string argument in GitIdentity.Concat(arguments))
        {
            info.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(info)!;
        string error = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(TestTiming.HangTimeoutMilliseconds), "The fixture process did not exit.");
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', arguments)}: {error}");
    }
}
