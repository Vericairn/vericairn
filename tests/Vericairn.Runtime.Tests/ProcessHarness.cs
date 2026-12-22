// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

internal static class ProcessHarness
{
    private const string Marker = "--vericairn-process-test";
    internal const string StandInOwnerPrefix = "stand-in-owner-";
    internal const string FixtureHostPrefix = "fixture-host-";
    internal const string StreamHolderOwnerGoneSuffix = ".owner-gone";
    internal const string StreamHolderOwnerObservedSuffix = ".owner-observed";
    internal const string StreamHolderWatchPipeLeader = "VERICAIRN_PROCESS_TEST_WATCH_PIPE_LEADER";
    internal const string PipeLeaderIdentitySuffix = ".pipe-leader";
    private const string OwnerVariable = "VERICAIRN_PROCESS_TEST_OWNER";
    private const string PipeLeaderVariable = "VERICAIRN_PROCESS_TEST_PIPE_LEADER";

    /// <summary>The variable naming the working directory of the onward-git scenario.</summary>
    internal const string DirectoryVariable = "VERICAIRN_PROCESS_TEST_DIRECTORY";

    /// <summary>The external git command the onward-git scenario asks for: git-vericairn-standin, which git looks up by its search path.</summary>
    internal const string OnwardCommand = "vericairn-standin";

    internal static ProcessStartInfo Command(string scenario, string? ready = null)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Environment.CurrentDirectory,
        };
        if (Path.GetFileNameWithoutExtension(info.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            info.ArgumentList.Add(typeof(ProcessHarness).Assembly.Location);
        }

        info.ArgumentList.Add(Marker);
        info.ArgumentList.Add(scenario);
        if (ready is not null) info.ArgumentList.Add(ready);
        if (scenario.StartsWith(StandInOwnerPrefix, StringComparison.Ordinal)
            || scenario.StartsWith(FixtureHostPrefix, StringComparison.Ordinal) || scenario is "hold-stdout" or "hold-stderr" or "host-identity")
        {
            info.Environment[OwnerVariable] = FakeHarness.CurrentHostOwner
                ?? throw new InvalidOperationException("The test host process could not be identified.");
        }
        return info;
    }

    internal sealed class Scenario(string scenario) : IDisposable
    {
        private readonly string directory = CreateDirectory();
        private string Ready => Path.Combine(directory, "ready");
        internal ProcessStartInfo Command => ProcessHarness.Command(scenario, Ready);

        internal void WhenReady(Action action)
        {
            using var changed = new FileSignal(directory);
            changed.Until(() => File.Exists(Ready), "the child process to enter its scenario");
            Assert.True(File.Exists(Ready));
            action();
        }

        public void Dispose() => Directory.Delete(directory, recursive: true);

        private static string CreateDirectory()
        {
            string path = Path.Combine(Path.GetTempPath(), "vericairn-process-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }
    }

    internal sealed record RecordedRunStart(RunObservedState State, long LegacyUtcTicks);

    internal sealed record LegacyPidViewReport(string? PidNamespace, bool SupervisorAbsent, bool HarnessAbsent, bool GroupAbsent,
        ProcessJudgment Supervisor, ProcessJudgment Boundary, bool CustodyHeld);

    internal static void Intercept()
    {
        string[] arguments = Environment.GetCommandLineArgs();
        int at = Array.IndexOf(arguments, Marker);
        if (at < 0)
        {
            return;
        }

        string scenario = arguments[at + 1];
        if (scenario == "record-run-start")
        {
            int pid = int.Parse(arguments[at + 2], CultureInfo.InvariantCulture);
            using Process harness = Process.GetProcessById(pid);
            var state = new RunObservedState { Supervisor = Environment.ProcessId, ProcessId = pid };
            RunProcesses.ReadStarts(state);
            var observation = new RecordedRunStart(state, harness.StartTime.ToUniversalTime().Ticks);
            Console.WriteLine(JsonSerializer.Serialize(observation, ProtocolJson.Options));
            Console.Out.Flush();
            Environment.Exit(0);
        }

        if (scenario == "observe-legacy-pid-view")
        {
            string home = arguments[at + 2];
            var state = JsonSerializer.Deserialize<RunObservedState>(File.ReadAllText(arguments[at + 3]), ProtocolJson.Options)!;
            DateTimeOffset launched = DateTimeOffset.Parse(state.LaunchedAt!, CultureInfo.InvariantCulture);
            int pid = state.ProcessId!.Value;
            var reader = new RunObservedState { Supervisor = Environment.ProcessId };
            RunProcesses.ReadStarts(reader);
            var report = new LegacyPidViewReport(reader.LinuxView?.PidNamespace,
                AbsentInProcfs(state.Supervisor), AbsentInProcfs(pid), ContainedProcess.UnixGroupGone(pid),
                RunProcesses.Supervisor(state, launched).Judgment,
                RunProcesses.Boundary(state, launched), CustodyGuard.UnsettledAgentRuns(home));
            Console.WriteLine(JsonSerializer.Serialize(report, ProtocolJson.Options));
            Console.Out.Flush();
            Environment.Exit(0);

            static bool AbsentInProcfs(int target) => !File.Exists(FormattableString.Invariant($"/proc/{target}/stat"))
                && ContainedProcess.UnixProcessGone(target);
        }

        string? owner = Environment.GetEnvironmentVariable(OwnerVariable);
        if (scenario == "hold-stream")
        {
            RunStreamHolder(arguments[at + 2], owner);
            return;
        }

        using var ownership = FakeHarness.WatchHostOwner(owner);
        if (scenario.StartsWith(FixtureHostPrefix, StringComparison.Ordinal))
        {
            RunFixtureHost(scenario[FixtureHostPrefix.Length..], arguments[at + 2]);
        }
        if (scenario.StartsWith(StandInOwnerPrefix, StringComparison.Ordinal))
        {
            RunStandInOwner(scenario[StandInOwnerPrefix.Length..], arguments[at + 2]);
        }
        if (scenario is "hold-stdout" or "hold-stderr")
        {
            string ready = arguments[at + 2];
            // The holder always inherits its host. The negative control also observes this short-lived leader.
            ProcessStartInfo info = Command("hold-stream", ready);
            bool watchPipeLeader = Environment.GetEnvironmentVariable(StreamHolderWatchPipeLeader) == "1";
            if (watchPipeLeader)
            {
                info.Environment[PipeLeaderVariable] = FakeHarness.CurrentHostOwner
                    ?? throw new InvalidOperationException("The pipe leader process could not be identified.");
            }
            info.RedirectStandardOutput = scenario != "hold-stdout";
            info.RedirectStandardError = scenario != "hold-stderr";
            using Process child = Process.Start(info)!;
            PublishReady(ready, child.Id.ToString(CultureInfo.InvariantCulture));
            if (watchPipeLeader)
            {
                using var changed = new FileSignal(Path.GetDirectoryName(ready)!);
                changed.Until(() => File.Exists(ready + PipeLeaderIdentitySuffix),
                    "the fixture host to capture the pipe leader identity", hangTimeout: TestTiming.ParallelHangTimeout);
            }
            Environment.Exit(0); // Only the descendant retains the selected handle.
        }

        // Even the broken sequential reader has a finite test lifetime.
        using var guard = new Timer(_ => Environment.Exit(98), null, TestTiming.HangTimeout, Timeout.InfiniteTimeSpan);
        if (arguments.Length > at + 2) File.WriteAllText(arguments[at + 2], "ready");
        int code = Run(scenario);
        Console.Out.Flush();
        Console.Error.Flush();
        Environment.Exit(code);
    }

    private static void RunStreamHolder(string ready, string? owner)
    {
        string release = ready + ".exit";
        string? pipeLeader = Environment.GetEnvironmentVariable(PipeLeaderVariable);
        string? exitedHost = null;
        string? exitedLeader = null;
        using var changed = new FileSignal(Path.GetDirectoryName(ready)!);
        using var ownership = FakeHarness.WatchHostOwner(owner, (pid, started) =>
        {
            Volatile.Write(ref exitedHost, FakeHarness.HostOwnerIdentity(pid, started));
            changed.Notify();
        });
        using var observation = FakeHarness.WatchHostOwner(pipeLeader, (pid, started) =>
        {
            Volatile.Write(ref exitedLeader, FakeHarness.HostOwnerIdentity(pid, started));
            changed.Notify();
        });

        if (pipeLeader is not null)
        {
            changed.Until(() => Volatile.Read(ref exitedLeader) is not null || HostExitedOrReleased(),
                "the earlier pipe leader exit, release signal or loss of the host");
            if (Volatile.Read(ref exitedLeader) is string leaderIdentity && !HostExitedOrReleased())
            {
                PublishReady(ready + StreamHolderOwnerObservedSuffix, leaderIdentity);
            }
        }

        // The holder reports the watched identity from this thread before exiting.
        changed.Until(HostExitedOrReleased, "the stream holder release signal or loss of its host");
        if (Volatile.Read(ref exitedHost) is string hostIdentity && !File.Exists(release))
        {
            string? identity = pipeLeader is null ? hostIdentity : Volatile.Read(ref exitedLeader);
            if (identity is not null)
                PublishReady(ready + StreamHolderOwnerGoneSuffix, identity);
            Environment.Exit(FakeHarness.OwnerGoneExitCode);
        }

        Environment.Exit(0);

        bool HostExitedOrReleased() => Volatile.Read(ref exitedHost) is not null || File.Exists(release);
    }

    internal static bool StreamHolderObservedHost(string ready, string expectedOwner)
    {
        string report = ready + StreamHolderOwnerGoneSuffix;
        return File.Exists(report) && File.ReadAllText(report) == expectedOwner;
    }

    internal sealed record OwnedStandIn(string[] Command, string Waiting);

    private static void RunFixtureHost(string scenario, string ready)
    {
        string childReady = ready + ".child";
        using Process child = Process.Start(Command(scenario, childReady))!;
        using var changed = new FileSignal(Path.GetDirectoryName(ready)!);
        child.EnableRaisingEvents = true;
        child.Exited += (_, _) => changed.Notify();
        changed.Until(() => File.Exists(childReady) || child.HasExited,
            "the subprocess to publish its readiness", hangTimeout: TestTiming.ParallelHangTimeout);
        Assert.True(File.Exists(childReady));
        if (scenario is "hold-stdout" or "hold-stderr")
        {
            if (Environment.GetEnvironmentVariable(StreamHolderWatchPipeLeader) == "1")
            {
                // Read the live leader's identity from the process this fixture started, independently of the holder.
                PublishReady(childReady + PipeLeaderIdentitySuffix,
                    FakeHarness.HostOwnerIdentity(child.Id, FakeHarness.ProcessStart(child.Id)
                        ?? throw new InvalidOperationException("The pipe leader process could not be identified.")));
            }
            Assert.True(child.WaitForExit(TestTiming.HangTimeoutMilliseconds));
            Assert.Equal(0, child.ExitCode);
        }
        PublishReady(ready, child.Id.ToString(CultureInfo.InvariantCulture));
        changed.Until(() => File.Exists(ready + ".exit"), "the test host exit signal", hangTimeout: TestTiming.ParallelHangTimeout);
        Environment.Exit(0);
    }

    private static void RunStandInOwner(string kind, string ready)
    {
        using IDisposable? fixture = kind switch
        {
            "run" => new RunEstate(),
            "native" => new NativeProbe("codex"),
            "host" => null,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        OwnedStandIn standIn;
        if (fixture is NativeProbe native)
        {
            File.WriteAllText(native.Report + ".behavior", """{"pauseVersion":true}""");
            string[] command = JsonSerializer.Deserialize<string[]>(native.Context.Settings["command"])!;
            standIn = new([.. command, "--version"], native.Report + ".version-1");
        }
        else
        {
            string report = fixture is RunEstate run ? run.Report("owned") : ready + ".stand-in";
            standIn = new([.. FakeHarness.Command("close-output", report)], report + ".closed");
        }

        using var changed = new FileSignal(Path.GetDirectoryName(ready)!);
        PublishReady(ready, JsonSerializer.Serialize(standIn));
        changed.Until(() => File.Exists(ready + ".exit"), "the owner process exit signal", hangTimeout: TestTiming.ParallelHangTimeout);
        Environment.Exit(0); // The host exits without disposing its fixture.
    }

    private static void PublishReady(string ready, string value)
    {
        File.WriteAllText(ready + ".new", value);
        File.Move(ready + ".new", ready);
    }

    private static int Run(string scenario)
    {
        switch (scenario)
        {
            case "silent":
                using (var held = new ManualResetEventSlim()) held.Wait();
                return 0;
            case "stderr":
                Console.Error.Write(new string('e', 256 * 1024));
                Console.Out.Write("done");
                return 0;
            case "output-limit":
                Console.Out.Write(new string('o', 256 * 1024));
                return 0;
            case "nonzero":
                Console.Out.Write("output");
                Console.Error.Write("error");
                return 7;
            case "descendant":
                ProcessStartInfo info = Command("silent");
                info.RedirectStandardOutput = false;
                info.RedirectStandardError = false;
                using (Process child = Process.Start(info)!)
                {
                    Console.Out.WriteLine(child.Id);
                    Console.Out.Flush();
                }

                // The root exits; its descendant retains both inherited pipe handles.
                return 0;
            case "onward-git":
                // Started with empty and relative entries in its own PATH, this process starts git through the containment primitive
                // and through the program resolver's start, each asking git for an external command it would find only through them.
                string directory = Environment.GetEnvironmentVariable(DirectoryVariable)!;
                var contained = new ProcessStartInfo("git") { WorkingDirectory = directory, ArgumentList = { OnwardCommand, "contained" } };
                Vericairn.Runtime.Providers.ProcessResult result = Vericairn.Runtime.Providers.BoundedProcess.Run(contained, TestTiming.HangTimeout);
                var started = new ProcessStartInfo("git")
                {
                    WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                    ArgumentList = { OnwardCommand, "started" },
                };
                using (Process process = Vericairn.Records.Processes.ProgramPath.Start(started)!)
                {
                    Task<string> output = process.StandardOutput.ReadToEndAsync();
                    Task<string> error = process.StandardError.ReadToEndAsync();
                    process.WaitForExit();
                    _ = output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult();
                    Console.Out.Write($"{result.Outcome} {result.ExitCode} {process.ExitCode}");
                }

                return 0;
            case "host-identity":
                // The child has passed its owner check; it also writes the identity it reads for the test host.
                string hostOwner = Environment.GetEnvironmentVariable(OwnerVariable)!;
                int hostId = int.Parse(hostOwner[(hostOwner.IndexOf('=', StringComparison.Ordinal) + 1)..hostOwner.IndexOf('/', StringComparison.Ordinal)],
                    CultureInfo.InvariantCulture);
                Console.Out.Write(FakeHarness.ProcessStart(hostId) is long hostStarted ? FakeHarness.HostOwnerIdentity(hostId, hostStarted) : "unread");
                return 0;
            default:
                return 99;
        }
    }
}
