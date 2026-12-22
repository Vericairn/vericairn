// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public class ContainedProcessTests
{
    [Fact]
    public void ObservationPipesAreNotInheritedByUnrelatedChildren()
    {
        using var run = new RunEstate();
        ContainedProcess process = Start(run, "generic");
        try
        {
            Assert.True(process.WaitForExit(TestTiming.HangTimeout));
            foreach (StreamReader stream in new[] { process.StandardOutput, process.StandardError })
            {
                SafeFileHandle handle = Assert.IsType<FileStream>(stream.BaseStream).SafeFileHandle;
                if (OperatingSystem.IsWindows())
                {
                    Assert.True(GetHandleInformation(handle, out uint flags));
                    Assert.Equal(0u, flags & 1u); // HANDLE_FLAG_INHERIT
                }
                else
                {
                    int flags = GetDescriptorFlags(checked((int)handle.DangerousGetHandle()), 1); // F_GETFD has no variadic argument.
                    Assert.NotEqual(-1, flags);
                    Assert.Equal(1, flags & 1); // FD_CLOEXEC
                }
            }
        }
        finally { process.Close(); }
    }

    [Fact]
    public void WindowsAccountingRequiresAnEmptySuccessfulInventoryEvenAfterItsLeaderExits()
    {
        using var run = new RunEstate();
        ContainedProcess process = Start(run, "generic");
        try
        {
            // Inject the native accounting result so its decision logic runs on every test platform.
            process.WindowsJobInventory = () => 1u;
            Assert.False(process.BoundaryExited()); // The leader's exit has not been observed yet.
            Assert.True(process.WaitForExit(TestTiming.HangTimeout));
            Assert.False(process.BoundaryExited()); // The job can still contain a helper or descendant.
            process.WindowsJobInventory = () => throw new System.ComponentModel.Win32Exception(5);
            Assert.Throws<System.ComponentModel.Win32Exception>(() => process.BoundaryExited());
            process.WindowsJobInventory = () => 0u;
            Assert.True(process.BoundaryExited());
        }
        finally
        {
            process.Close();
        }
    }

    [Fact]
    public void AGroupIsNeverSignaledAfterAnotherReaperTakesItsLeader()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "POSIX wait ownership regression; Windows keeps an owned job handle.");
        Assert.Throws<Vericairn.Runtime.Providers.ProviderRefusedException>(() => ContainedProcess.VerifyUnixHost(1));
        Assert.Throws<Vericairn.Runtime.Providers.ProviderRefusedException>(() => ContainedProcess.VerifyUnixHost(2, autoReap: true));
        using var run = new RunEstate();
        ContainedProcess process = Start(run, "generic");
        bool signaled = false;
        try
        {
            Assert.True(process.WaitForExit(TestTiming.HangTimeout));
            Assert.Equal(process.Id, waitpid(process.Id, out _, 0)); // Deliberately emulate a foreign reaper.
            process.UnixSignal = (_, _) => { signaled = true; return 0; }; // Never actually signal a potentially recycled group in a regression.
            System.ComponentModel.Win32Exception failure = Assert.Throws<System.ComponentModel.Win32Exception>(() => process.Signal(force: true));
            Assert.Equal(10, failure.NativeErrorCode); // ECHILD: ownership was lost.
            Assert.False(signaled);
        }
        finally
        {
            process.Close();
        }
    }

    [Fact]
    public void LinuxProcfsCannotCertifyContainmentWithAFilteredInventoryOrAMissingLeader()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This regression exercises Linux procfs; macOS uses libproc and Windows uses a Job Object.");
        Assert.False(ContainedProcess.ProcfsInventoryVisible("proc /proc proc rw,hidepid=2 0 0"));
        Assert.False(ContainedProcess.ProcfsInventoryVisible("proc /proc proc rw,hidepid=invisible 0 0"));
        using var run = new RunEstate();
        ContainedProcess process = Start(run, "generic");
        try
        {
            Assert.True(process.WaitForExit(TestTiming.HangTimeout));
            process.ProcfsDirectories = () => [];
            Assert.False(process.BoundaryExited());
            process.ProcfsDirectories = null;
            Assert.True(process.BoundaryExited());
        }
        finally
        {
            process.Close();
        }
    }

    [Fact]
    public void LinuxProcfsWithoutPidNamespacesReleasesAnUnreapedExitedGroup()
    {
        WithLinuxProcfs((process, procfs, _, inventories) =>
        {
            Assert.Null(RunProcesses.ReadLinuxPidNamespace(procfs));
            Assert.True(process.UnixMembersExited(procfs), "Both inventories should confirm the unreaped group exited.");
            Assert.Equal(2, inventories());
        });
    }

    [Fact]
    public void LinuxMountInfoAcceptsTheNativeProcfsMount()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Requires the Linux kernel's mountinfo.");
        Assert.True(ContainedProcess.HasUnobscuredProcfsMount(File.ReadLines("/proc/thread-self/mountinfo")));
    }

    [Theory]
    [InlineData("foreign PID view", 0)]
    [InlineData("listed PID namespace entry", 0)]
    [InlineData("filtered procfs", 0)]
    [InlineData("covered process directory", 0)]
    [InlineData("bound procfs subtree", 0)]
    [InlineData("duplicate procfs mount", 0)]
    [InlineData("PID-only procfs subset", 0)]
    [InlineData("empty namespace listing", 0)]
    [InlineData("status PID mismatch", 0)]
    [InlineData("live member", 1)]
    [InlineData("unreadable stat", 1)]
    public void LinuxProcfsWithMissingPidNamespaceMetadataHoldsWithoutExitProof(string obstacle, int expectedScans)
    {
        WithLinuxProcfs((process, procfs, childStat, inventories) =>
        {
            string self = Path.Combine(procfs, "self");
            string mountInfo = Path.Combine(procfs, "thread-self", "mountinfo");
            switch (obstacle)
            {
                case "foreign PID view":
                    // Equal numeric IDs do not make the ancestor and current PID namespaces equivalent.
                    int pid = Environment.ProcessId;
                    File.AppendAllText(Path.Combine(self, "status"), FormattableString.Invariant($"NStgid:\t{pid}\t{pid}\n"));
                    break;
                case "listed PID namespace entry":
                    File.WriteAllText(Path.Combine(self, "ns", "pid"), "");
                    break;
                case "filtered procfs":
                    File.WriteAllText(mountInfo, "42 1 0:8 / /proc rw - proc proc rw,hidepid=2\n");
                    break;
                case "covered process directory":
                    File.AppendAllText(mountInfo, FormattableString.Invariant($"43 42 0:9 / /proc/{process.Id + 1} ro - tmpfs tmpfs ro\n"));
                    break;
                case "bound procfs subtree":
                    File.WriteAllText(mountInfo, "42 1 0:8 /fs /proc rw - proc proc rw\n");
                    break;
                case "duplicate procfs mount":
                    File.AppendAllText(mountInfo, "43 42 0:9 / /proc rw - proc proc rw\n");
                    break;
                case "PID-only procfs subset":
                    File.WriteAllText(mountInfo, "42 1 0:8 / /proc rw - proc proc rw,subset=pid\n");
                    break;
                case "empty namespace listing":
                    File.Delete(Path.Combine(self, "ns", "mnt"));
                    break;
                case "status PID mismatch":
                    File.WriteAllText(Path.Combine(self, "status"),
                        FormattableString.Invariant($"Tgid:\t{Environment.ProcessId}\nPid:\t{Environment.ProcessId + 1}\n"));
                    break;
                case "live member":
                    File.WriteAllText(childStat, LinuxMemberStat(process.Id + 1, process.Id, 'S'));
                    break;
                case "unreadable stat":
                    File.Delete(childStat);
                    Directory.CreateDirectory(childStat);
                    break;
            }

            Assert.False(process.UnixMembersExited(procfs), obstacle);
            Assert.Equal(expectedScans, inventories());
        });
    }

    [Fact]
    public void LinuxProcfsWithMissingStatStillHoldsWhenThePidExists()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Requires the Linux PID existence check.");
        // The test host PID exists throughout the modeled scan, even after the fixture hides its stat.
        WithLinuxProcfs((process, procfs, childStat, inventories) =>
        {
            File.Delete(childStat);
            Assert.False(process.UnixMembersExited(procfs));
            Assert.Equal(1, inventories());
        }, descendantPid: Environment.ProcessId);
    }

    private static void WithLinuxProcfs(Action<ContainedProcess, string, string, Func<int>> check, int? descendantPid = null)
    {
        using var run = new RunEstate();
        ContainedProcess process = Start(run, "generic");
        try
        {
            Assert.True(process.WaitForExit(TestTiming.HangTimeout));
            int group = process.Id;
            int descendant = descendantPid ?? group + 1;
            string procfs = Path.Combine(run.Scratch, "proc");
            string self = Path.Combine(procfs, "self");
            string ns = Directory.CreateDirectory(Path.Combine(self, "ns")).FullName;
            File.WriteAllText(Path.Combine(ns, "mnt"), "");
            File.WriteAllText(Path.Combine(self, "status"), FormattableString.Invariant($"Tgid:\t{Environment.ProcessId}\nPid:\t{Environment.ProcessId}\n"));
            string threadSelf = Directory.CreateDirectory(Path.Combine(procfs, "thread-self")).FullName;
            File.WriteAllText(Path.Combine(threadSelf, "mountinfo"), "42 1 0:8 / /proc rw - proc proc rw\n");
            File.WriteAllText(Path.Combine(procfs, "mounts"), "proc /proc proc rw 0 0\n");
            string root = Directory.CreateDirectory(Path.Combine(procfs, group.ToString(CultureInfo.InvariantCulture))).FullName;
            string child = Directory.CreateDirectory(Path.Combine(procfs, descendant.ToString(CultureInfo.InvariantCulture))).FullName;
            File.WriteAllText(Path.Combine(root, "stat"), LinuxMemberStat(group, group, 'Z'));
            string childStat = Path.Combine(child, "stat");
            File.WriteAllText(childStat, LinuxMemberStat(descendant, group, 'Z'));
            process.LinuxNamedDescriptorOpen = pid =>
            {
                Assert.Equal(descendant, pid);
                return -1;
            };
            int scans = 0;
            process.ProcfsDirectories = () =>
            {
                scans++;
                return [root, child];
            };

            check(process, procfs, childStat, () => scans);
        }
        finally
        {
            process.Close();
        }
    }

    private static string LinuxMemberStat(int pid, int group, char state) =>
        FormattableString.Invariant($"{pid} (member) {state} 1 {group} 1 0 -1 0 0 0 0 0 0 0 0 0 20 0 1 0 100\n");

    [Fact]
    public async Task FailedMacInventoryNeverCertifiesAnEmptyBoundaryAndCanBeRetried()
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Skip("proc_listpids and its zero/errno contract are macOS-specific.");
        }

        using var run = new RunEstate();
        string stop = Path.Combine(run.Scratch, "stop-native-root");
        ContainedProcess process = Start(run, "child-survives-root", stop);
        Process? child = null;
        try
        {
            run.WaitUntil(() => File.Exists(run.Report("child-survives-root")) && File.Exists(run.Report("child-survives-root") + ".child"), "both members of the native process group");
            child = Process.GetProcessById(Assert.Single(FakeHarness.Reports(run.Report("child-survives-root") + ".child"))["process"]!.GetValue<int>());
            File.WriteAllText(stop, "stop the root; its child ignores this request");
            Assert.True(process.WaitForExit(TestTiming.HangTimeout));
            Assert.False(process.BoundaryExited()); // The same-group child is still alive after its leader exits.
            process.ProcessInventory = _ => (0, 1); // EPERM: libproc returns zero on failure.
            Assert.False(process.BoundaryExited());
            Assert.False(process.BoundaryExited());
            process.ProcessInventory = null;
            Assert.False(process.BoundaryExited());
        }
        finally
        {
            process.ProcessInventory = null;
            if (!process.BoundaryExited())
            {
                process.Signal(force: true);
            }

            Assert.True(process.WaitForExit(TestTiming.HangTimeout));
            if (child is not null)
                await child.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            Assert.True(process.BoundaryExited());
            process.Close();
            child?.Dispose();
        }
    }

    [Fact]
    public void AnExitedLeaderRemainsOwnedUntilGroupSignalingIsFinishedThenIsReaped()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("POSIX PID/group identity regression; Windows uses an owned Job Object.");
        }

        using var run = new RunEstate();
        ContainedProcess process = Start(run, "generic");
        Assert.True(process.WaitForExit(TestTiming.HangTimeout));
        try
        {
            Assert.Equal(0, kill(process.Id, 0)); // Still a waitable child: its numeric identity cannot be recycled.
            Assert.True(process.BoundaryExited());
        }
        finally
        {
            process.Close();
        }

        Assert.Equal(-1, waitpid(process.Id, out _, 1));
        Assert.Equal(10, Marshal.GetLastPInvokeError()); // ECHILD on macOS and Linux.
        Assert.Throws<ObjectDisposedException>(() => process.Signal(force: true));
    }

    [Fact]
    public async Task AbandoningSupervisionRetainsANativeOwnerThroughEventualExit()
    {
        using var run = new RunEstate();
        var directory = new RunDirectory(run.Service.Session.Manifest.Estate, Vericairn.Records.Identity.Ulid.NewUlid().Value);
        directory.Create();
        string report = run.Report("detached");
        using var ready = new FileSignal(run.Scratch);
        RunSupervisor supervisor = RunSupervisor.Start("detached", FakeHarness.Command("close-output", report), run.Scratch,
            WorkerEnvironment.Current(), new Vericairn.Packs.Software.GenericLauncher(), directory,
            new WorkerOptions { Heartbeat = TimeSpan.FromMilliseconds(20) }, 60, null);
        await ready.UntilAsync(() => File.Exists(report + ".closed"), "the child to close its output while staying alive", TestContext.Current.CancellationToken);
        Assert.Null(supervisor.Supervise(new CancellationToken(canceled: true)));
        Assert.False(supervisor.NativeResourcesClosed);
        File.WriteAllText(report + ".finish", "exit");
        await supervisor.WhenNativeResourcesClosed.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        if (!OperatingSystem.IsWindows())
        {
            bool reaped = kill(supervisor.ProcessId, 0) != 0;
            if (!reaped)
            {
                _ = waitpid(supervisor.ProcessId, out _, 1); // Clean up even when testing the old ownership bug.
            }

            Assert.True(reaped, "The detached owner must reap the child.");
            Assert.Equal(-1, waitpid(supervisor.ProcessId, out _, 1));
            Assert.Equal(10, Marshal.GetLastPInvokeError());
        }
        else
        {
            // Windows keeps the job alive until its processes exit; its process/job fields own SafeHandles.
            Assert.False(Alive(supervisor.ProcessId));
        }

        Assert.True(supervisor.NativeResourcesClosed);
        Assert.Null(directory.Read()!.ExitedAt);
        Assert.Null(directory.Read()!.Settled);
    }

    [Theory]
    [InlineData("run")]
    [InlineData("native")]
    [InlineData("host")]
    public async Task AStandInExitsWhenItsFixtureHostExitsWithoutDisposing(string fixture)
    {
        string directory = Directory.CreateTempSubdirectory("vericairn-stand-in-").FullName;
        string ready = Path.Combine(directory, "owner-ready");
        using Process owner = StartFixtureHost(ProcessHarness.StandInOwnerPrefix + fixture, ready);
        ContainedProcess? standIn = null;
        try
        {
            CancellationToken cancellation = TestContext.Current.CancellationToken;
            using var changed = new FileSignal(directory);
            owner.EnableRaisingEvents = true;
            owner.Exited += (_, _) => changed.Notify();
            await changed.UntilAsync(() => File.Exists(ready) || owner.HasExited, "the owner to publish its fixture command", TestTiming.ParallelHangTimeout, cancellation);
            Assert.True(File.Exists(ready), owner.HasExited ? await owner.StandardError.ReadToEndAsync(cancellation) : "The owner did not publish its command.");

            standIn = StartOwnedStandIn(ready, out string waiting);
            await changed.UntilAsync(() => File.Exists(waiting), "the fixture stand-in to start waiting", TestTiming.ParallelHangTimeout, cancellation);
            Assert.False(standIn.WaitForExit(TimeSpan.Zero));

            File.WriteAllText(ready + ".exit", "exit");
            await owner.WaitForExitAsync(cancellation).WaitAsync(TestTiming.ParallelHangTimeout, cancellation);
            Assert.Equal(0, owner.ExitCode);
            Assert.True(standIn.WaitForExit(TimeSpan.FromSeconds(15)), "The stand-in did not exit after its fixture host exited.");
            Assert.Equal(FakeHarness.OwnerGoneExitCode, standIn.ExitCode);
        }
        finally
        {
            if (!owner.HasExited)
            {
                owner.Kill();
                owner.WaitForExit((int)TestTiming.ParallelHangTimeout.TotalMilliseconds);
            }

            if (standIn is not null)
            {
                if (!standIn.WaitForExit(TimeSpan.Zero)) standIn.Signal(force: true);
                standIn.Close();
            }

            WorkspaceCleanup.Delete(directory);
        }
    }

    [Theory]
    [InlineData("stand-in-owner-run", false)]
    [InlineData("stand-in-owner-native", false)]
    [InlineData("stand-in-owner-host", false)]
    [InlineData("hold-stdout", false)]
    [InlineData("hold-stderr", false)]
    [InlineData("hold-stdout", true)]
    [InlineData("hold-stderr", true)]
    public async Task FixtureSubprocessesExitWhenTheOuterTestHostExits(string scenario, bool watchPipeLeader)
    {
        string directory = Directory.CreateTempSubdirectory("vericairn-outer-host-").FullName;
        string ready = Path.Combine(directory, "host-ready");
        string fixtureReady = watchPipeLeader ? ready + ".child" : ready;
        string childReady = fixtureReady + ".child";
        bool ownsStandIn = scenario.StartsWith(ProcessHarness.StandInOwnerPrefix, StringComparison.Ordinal);
        TimeSpan ownerExit = TimeSpan.FromSeconds(15);
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string fixtureScenario = ProcessHarness.FixtureHostPrefix + scenario;
        using Process host = StartFixtureHost(watchPipeLeader ? ProcessHarness.FixtureHostPrefix + fixtureScenario : fixtureScenario,
            ready, watchPipeLeader);
        ContainedProcess? standIn = null;
        Process? fixture = null;
        Process? child = null;
        try
        {
            using var changed = new FileSignal(directory);
            host.EnableRaisingEvents = true;
            host.Exited += (_, _) => changed.Notify();
            await changed.UntilAsync(() => File.Exists(ready) || host.HasExited, "the outer test host to signal readiness", TestTiming.ParallelHangTimeout, cancellation);
            Assert.True(File.Exists(ready), host.HasExited ? await host.StandardError.ReadToEndAsync(cancellation) : "The outer test host did not become ready.");
            if (watchPipeLeader)
            {
                fixture = Process.GetProcessById(int.Parse(File.ReadAllText(ready), CultureInfo.InvariantCulture));
            }
            Process holderHost = fixture ?? host;
            long hostStarted = FakeHarness.ProcessStart(holderHost.Id) ?? throw new InvalidOperationException("The fixture host could not be identified.");
            string expectedOwner = FakeHarness.HostOwnerIdentity(holderHost.Id, hostStarted);
            string identity = File.ReadAllText(ownsStandIn ? ready : childReady);
            child = Process.GetProcessById(int.Parse(identity, CultureInfo.InvariantCulture));
            Assert.False(child.HasExited);
            if (ownsStandIn)
            {
                standIn = StartOwnedStandIn(childReady, out string waiting);
                await changed.UntilAsync(() => File.Exists(waiting), "the fixture stand-in to start waiting", TestTiming.ParallelHangTimeout, cancellation);
                Assert.False(standIn.WaitForExit(TimeSpan.Zero));
            }

            string? pipeLeaderIdentity = null;
            if (watchPipeLeader)
            {
                pipeLeaderIdentity = File.ReadAllText(childReady + ProcessHarness.PipeLeaderIdentitySuffix);
                string observed = childReady + ProcessHarness.StreamHolderOwnerObservedSuffix;
                await changed.UntilAsync(() => File.Exists(observed), "the holder to observe the pipe leader exit", ownerExit, cancellation);
                Assert.False(host.HasExited);
                Assert.False(holderHost.HasExited);
                Assert.False(child.HasExited);
                Assert.NotEqual(expectedOwner, pipeLeaderIdentity);
                Assert.Equal(pipeLeaderIdentity, File.ReadAllText(observed));
                host.Kill(); // Leave the nested fixture and holder waiting, with no opportunity to dispose.
            }
            else
            {
                File.WriteAllText(ready + ".exit", "exit");
            }

            await host.WaitForExitAsync(cancellation).WaitAsync(TestTiming.HangTimeout, cancellation);
            if (fixture is not null)
            {
                await fixture.WaitForExitAsync(cancellation).WaitAsync(ownerExit, cancellation);
            }
            else
            {
                Assert.Equal(0, host.ExitCode);
            }
            await child.WaitForExitAsync(cancellation).WaitAsync(ownerExit, cancellation);
            if (standIn is not null)
            {
                Assert.True(standIn.WaitForExit(ownerExit), "The stand-in remained alive after the outer test host exited.");
                Assert.Equal(FakeHarness.OwnerGoneExitCode, standIn.ExitCode);
            }
            else if (watchPipeLeader)
            {
                Assert.Equal(pipeLeaderIdentity, File.ReadAllText(childReady + ProcessHarness.StreamHolderOwnerGoneSuffix));
                Assert.False(ProcessHarness.StreamHolderObservedHost(childReady, expectedOwner),
                    "The holder reported the earlier pipe leader exit, which is a different process from its host.");
            }
            else
            {
                Assert.True(ProcessHarness.StreamHolderObservedHost(childReady, expectedOwner),
                    $"The stream holder exited without reporting the loss of the outer test host {expectedOwner}.");
                Assert.False(ProcessHarness.StreamHolderObservedHost(childReady, FakeHarness.HostOwnerIdentity(holderHost.Id, hostStarted + 1)),
                    "The holder report also needs to match the host's start time.");
            }
        }
        finally
        {
            // Release a live child when the assertion fails or the ownership watcher is disabled.
            File.WriteAllText(childReady + ".exit", "exit");
            if (!host.HasExited)
            {
                host.Kill();
                await host.WaitForExitAsync(CancellationToken.None).WaitAsync(ownerExit, CancellationToken.None);
            }
            if (standIn is not null)
            {
                if (!standIn.WaitForExit(TimeSpan.Zero)) standIn.Signal(force: true);
                standIn.Close();
            }
            if (child is not null)
            {
                using (child) await child.WaitForExitAsync(CancellationToken.None).WaitAsync(ownerExit, CancellationToken.None);
            }
            if (fixture is not null)
            {
                using (fixture) await fixture.WaitForExitAsync(CancellationToken.None).WaitAsync(ownerExit, CancellationToken.None);
            }
            WorkspaceCleanup.Delete(directory);
        }
    }

    private static Process StartFixtureHost(string scenario, string ready, bool watchPipeLeader = false)
    {
        string directory = Path.GetDirectoryName(ready)!;
        ProcessStartInfo start = ProcessHarness.Command(scenario, ready);
        if (watchPipeLeader) start.Environment[ProcessHarness.StreamHolderWatchPipeLeader] = "1";
        start.Environment["TMPDIR"] = start.Environment["TEMP"] = start.Environment["TMP"] = directory;
        start.Environment[VericairnHome.EnvironmentVariable] = Directory.CreateDirectory(Path.Combine(directory, "home")).FullName;
        return Process.Start(start)!;
    }

    private static ContainedProcess StartOwnedStandIn(string ready, out string waiting)
    {
        ProcessHarness.OwnedStandIn launch = JsonSerializer.Deserialize<ProcessHarness.OwnedStandIn>(File.ReadAllText(ready))!;
        waiting = launch.Waiting;
        string[] command = launch.Command;
        var info = new ProcessStartInfo(command[0]) { WorkingDirectory = Path.GetDirectoryName(ready)! };
        foreach (string argument in command.Skip(1)) info.ArgumentList.Add(argument);
        return ContainedProcess.Start(info);
    }

    [Fact]
    public async Task AChildProcessReadsItsTestHostsIdentityAsTheHostDoes()
    {
        // Every stand-in and fixture host compares this identity with its owner's; a mismatch ends it as if its owner had exited.
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using Process child = Process.Start(ProcessHarness.Command("host-identity"))!;
        Task<string> output = child.StandardOutput.ReadToEndAsync(cancellation);
        Task<string> error = child.StandardError.ReadToEndAsync(cancellation);
        await child.WaitForExitAsync(cancellation).WaitAsync(TestTiming.HangTimeout, cancellation);
        Assert.True(child.ExitCode == 0, $"The child exited {child.ExitCode}: {await error}");
        Assert.Equal(FakeHarness.CurrentHostOwner, await output);
    }

    [Theory]
    [InlineData("hold-stdout")]
    [InlineData("hold-stderr")]
    public async Task TheStandInProbeDeadlineIncludesADescendantsOpenStream(string scenario)
    {
        string directory = Directory.CreateTempSubdirectory("vericairn-probe-").FullName;
        string ready = Path.Combine(directory, "child");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using Process leader = Process.Start(ProcessHarness.Command(scenario, ready))!;
        try
        {
            await leader.WaitForExitAsync(cancellation).WaitAsync(TestTiming.HangTimeout, cancellation);
            Assert.Equal(0, leader.ExitCode);
            int id = int.Parse(File.ReadAllText(ready), CultureInfo.InvariantCulture);
            using Process descendant = Process.GetProcessById(id);
            try
            {
                Task probe = Task.Run(() => FakeHarness.WaitForProbe(leader, TimeSpan.FromMilliseconds(250), "probe regression", cancellation), cancellation);
                IOException failure = await Assert.ThrowsAsync<IOException>(() => probe.WaitAsync(TimeSpan.FromSeconds(15), cancellation));
                Assert.IsType<TimeoutException>(failure.InnerException);
                Assert.False(descendant.HasExited);
            }
            finally
            {
                if (!descendant.HasExited) descendant.Kill();
                await descendant.WaitForExitAsync(cancellation).WaitAsync(TestTiming.HangTimeout, cancellation);
            }
        }
        finally
        {
            if (!leader.HasExited) leader.Kill(entireProcessTree: true);
            WorkspaceCleanup.Delete(directory);
        }
    }

    private static bool Alive(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    [Fact]
    public void AProgramIsStartedByAnAbsolutePathAndOneThatCannotBeResolvedStartsNothing()
    {
        // From 0.9.4 (FIX-161): the stand-in named relative to the start's working directory, which holds it, is refused before
        // anything is created, as is a bare name no absolute directory of PATH holds; both are the start failure callers handle.
        using var run = new RunEstate();
        string report = run.Report("generic");
        List<string> command = FakeHarness.Command("generic", report);
        string relative = Path.GetRelativePath(run.Scratch, command[0]);
        Assert.SkipWhen(Path.IsPathFullyQualified(relative), "The test executable is on another volume than the scratch directory, so no relative path reaches it.");
        Assert.True(File.Exists(Path.Combine(run.Scratch, relative)));
        foreach (string program in new[] { relative, "vericairn-absent-" + Guid.NewGuid().ToString("N") })
        {
            var info = new ProcessStartInfo(program) { WorkingDirectory = run.Scratch };
            foreach (string argument in command.Skip(1)) info.ArgumentList.Add(argument);
            System.ComponentModel.Win32Exception refused = Assert.Throws<Vericairn.Records.Processes.ProgramNotFoundException>(() => ContainedProcess.Start(info));
            Assert.Equal(2, refused.NativeErrorCode);
        }

        Assert.Empty(FakeHarness.Reports(report));
        ContainedProcess started = Start(run, "generic");
        try
        {
            Assert.True(started.WaitForExit(TestTiming.HangTimeout));
            Assert.Single(FakeHarness.Reports(report));
        }
        finally
        {
            started.Close();
        }
    }

    [Fact]
    public async Task AStartedGitFindsNoProgramThroughAnEmptyOrRelativeEntryOfItsStartersSearchPath()
    {
        // From 0.9.4 (FIX-161): a started program receives its starter's PATH without empty and relative entries, so git, which
        // reads an empty entry as its working directory, cannot start a program from there by name, whichever way it was started.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in program is a POSIX shell script; Windows is verified on a Windows machine.");
        if (OperatingSystem.IsWindows()) return;
        TestPrerequisites.RequireGit();
        string root = Directory.CreateTempSubdirectory("vericairn-search-path-").FullName;
        try
        {
            string directory = Directory.CreateDirectory(Path.Combine(root, "work")).FullName;
            string markers = Directory.CreateDirectory(Path.Combine(root, "markers")).FullName;
            string program = Path.Combine(directory, "git-" + ProcessHarness.OnwardCommand);
            File.WriteAllText(program, $"#!/bin/sh\necho ran > '{markers}/'\"$1\"\n");
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            string path = ":.:" + Environment.GetEnvironmentVariable("PATH");

            // Git given that search path itself runs the program from its working directory, and leaves the marker.
            var direct = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, ArgumentList = { ProcessHarness.OnwardCommand, "direct" } };
            direct.Environment["PATH"] = path;
            using (Process git = Process.Start(direct)!)
            {
                git.StandardOutput.ReadToEnd();
                git.StandardError.ReadToEnd();
                Assert.True(git.WaitForExit(TestTiming.HangTimeout));
            }

            Assert.True(File.Exists(Path.Combine(markers, "direct")));

            ProcessStartInfo child = ProcessHarness.Command("onward-git");
            child.Environment["PATH"] = path;
            child.Environment[ProcessHarness.DirectoryVariable] = directory;
            using Process starter = Process.Start(child)!;
            Task<string> output = starter.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            Task<string> error = starter.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await starter.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            Assert.True(starter.ExitCode == 0, await error);
            // Git ran both times and found no such command.
            Assert.Equal("Exited 1 1", await output);
            Assert.False(File.Exists(Path.Combine(markers, "contained")), "Git started through the containment primitive ran the program.");
            Assert.False(File.Exists(Path.Combine(markers, "started")), "Git started through the program resolver ran the program.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void AWindowsStartNamesTheProgramOrForABatchProgramTheSystemsCmdAndARefusedOneLooksForNothing()
    {
        // From 0.9.4 (FIX-165), on every platform: what a Windows start passes to CreateProcessW.
        (string application, string command) = ContainedProcess.WindowsCommandLine(@"C:\Program Files\Tool\tool.exe", ["a b", "x\"y", @"C:\dir\"],
            () => throw new InvalidOperationException("A program needs no interpreter."));
        Assert.Equal(@"C:\Program Files\Tool\tool.exe", application);
        Assert.Equal("\"C:\\Program Files\\Tool\\tool.exe\" \"a b\" \"x\\\"y\" \"C:\\dir\\\\\"", command);

        (application, command) = ContainedProcess.WindowsCommandLine(@"C:\script dir\probe.CMD", ["a b", "x\"y"], () => @"C:\Windows\System32\cmd.exe");
        Assert.Equal(@"C:\Windows\System32\cmd.exe", application);
        Assert.Equal("\"C:\\Windows\\System32\\cmd.exe\" /d /e:on /v:off /s /c \"\"C:\\script dir\\probe.CMD\" \"a b\" \"x\"\"y\"\"", command);

        Assert.Throws<Vericairn.Records.Processes.BatchArgumentRefusedException>(() => ContainedProcess.WindowsCommandLine(@"C:\tools\probe.bat", ["a b", "100%"],
            () => throw new InvalidOperationException("No interpreter is looked for.")));
    }

    // From 0.9.4 (FIX-165): a batch program in a folder whose name has a space runs through cmd.exe inside the job, receives its
    // arguments, gives its exit code, and leaves a descendant the job still holds and ends.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task OnWindowsABatchProgramRunsInsideTheJobWithItsArgumentsAndItsExitCode(int code)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "A batch program runs on Windows only; the command it is given is checked on every platform.");
        string root = Directory.CreateTempSubdirectory("vericairn-batch-").FullName;
        try
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "script dir")).FullName;
            string report = Path.Combine(root, "given.jsonl");
            string child = Path.Combine(root, "descendant.jsonl");
            // It records %~1 and %2 itself, hands %* to the stand-in harness, which records what it reads the C runtime's way, starts
            // a descendant and waits until it runs, and exits with the code.
            string script = BatchScript.Write(folder, "probe.cmd",
            [
                "@echo off",
                ">\"%~dp0one.txt\" echo(%~1",
                ">\"%~dp0two.txt\" echo(%2",
                BatchScript.Line(FakeHarness.Command("generic", report)) + " %*",
                .. BatchScript.Descendant(child),
                $"exit /b {code}",
            ]);
            var info = new ProcessStartInfo(script) { WorkingDirectory = root, ArgumentList = { "a b", "x\"y" } };

            ContainedProcess process = ContainedProcess.Start(info);
            Task drained = Task.WhenAll(process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken), process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken));
            try
            {
                Assert.True(process.WaitForExit(TestTiming.HangTimeout));
                Assert.Equal(code, process.ExitCode);
                Assert.Equal(["a b", "x\"y"], Assert.Single(FakeHarness.Reports(report))["arguments"]!.AsArray().Select(a => a!.GetValue<string>()));
                Assert.Equal("a b", File.ReadAllText(Path.Combine(folder, "one.txt")).TrimEnd('\r', '\n'));
                Assert.Equal("\"x\"\"y\"", File.ReadAllText(Path.Combine(folder, "two.txt")).TrimEnd('\r', '\n'));

                // cmd.exe has exited; the job still holds the script's descendant, and ends it.
                using Process descendant = BatchScript.DescendantProcess(child);
                Assert.False(process.BoundaryExited());
                process.Signal(force: true);
                Assert.True(descendant.WaitForExit((int)TestTiming.HangTimeout.TotalMilliseconds), "The job did not end the script's descendant.");
                await drained.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            }
            finally
            {
                if (!process.WaitForExit(TimeSpan.Zero) || !process.BoundaryExited()) process.Signal(force: true);
                process.Close();
            }
        }
        finally
        {
            WorkspaceCleanup.Delete(root);
        }
    }

    [Fact]
    public async Task OnWindowsABatchProgramCmdCannotBeGivenAsDataCreatesNothing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "A batch program runs on Windows only; the refusals are checked on every platform.");
        string root = Directory.CreateTempSubdirectory("vericairn-batch-").FullName;
        try
        {
            string marker = Path.Combine(root, "ran.txt");
            string script = BatchScript.Write(root, "probe.cmd", $">\"{marker}\" echo ran", "exit /b 0");
            string percent = BatchScript.Write(Directory.CreateDirectory(Path.Combine(root, "100%")).FullName, "probe.cmd", $">\"{marker}\" echo ran", "exit /b 0");
            var refused = new List<(string Script, string[] Arguments)>
            {
                (script, ["100%"]), (script, ["a b", "%PATH%"]), (script, ["a\nb"]), (script, ["a\rb"]), (script, ["a\u001Ab"]),
                (script, [new string('a', Vericairn.Records.Processes.ProgramPath.CommandLineLimit)]), (percent, ["a b"]),
            };
            foreach ((string program, string[] arguments) in refused)
            {
                var info = new ProcessStartInfo(program) { WorkingDirectory = root };
                foreach (string argument in arguments) info.ArgumentList.Add(argument);
                System.ComponentModel.Win32Exception failure = Assert.Throws<Vericairn.Records.Processes.BatchArgumentRefusedException>(() => ContainedProcess.Start(info));
                Assert.Equal(160, failure.NativeErrorCode);
                Assert.False(File.Exists(marker), "The batch program ran.");
            }

            // The same program with arguments cmd.exe reads as data runs, and leaves the marker.
            var accepted = new ProcessStartInfo(script) { WorkingDirectory = root, ArgumentList = { "a b", "&|<>^()!", "x\"y" } };
            ContainedProcess process = ContainedProcess.Start(accepted);
            try
            {
                Task drained = Task.WhenAll(process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken), process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken));
                Assert.True(process.WaitForExit(TestTiming.HangTimeout));
                Assert.Equal(0, process.ExitCode);
                await drained.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Assert.True(File.Exists(marker));
            }
            finally
            {
                process.Close();
            }
        }
        finally
        {
            WorkspaceCleanup.Delete(root);
        }
    }

    // From 0.9.4 (FIX-165): cmd.exe looks for what a batch program names bare in PATH only, never in the working directory it starts
    // in (the workspace, for runs, setup commands and harness probes), whichever way the batch program is started.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnWindowsABatchProgramFindsWhatItNamesBareInPathAndNeverInItsWorkingDirectory(bool contained)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "cmd.exe's search is Windows'; the variable that narrows it is checked on every platform.");
        string host = Environment.ProcessPath!;
        Assert.SkipWhen(Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase), "The program on PATH is a copy of the test executable's own host.");
        string root = Directory.CreateTempSubdirectory("vericairn-batch-").FullName;
        string name = "vericairn-probe-" + Guid.NewGuid().ToString("N");
        string onPath = Path.Combine(Path.GetDirectoryName(host)!, name + ".exe");
        try
        {
            string work = Directory.CreateDirectory(Path.Combine(root, "work")).FullName;
            string scripts = Directory.CreateDirectory(Path.Combine(root, "script dir")).FullName;
            string marker = Path.Combine(root, "working-directory-ran.txt");
            string report = Path.Combine(root, "path-ran.jsonl");
            string result = Path.Combine(root, "result.txt");
            // The working directory's program of that name: a copy of cmd.exe, which writes the marker its command line names.
            File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), Path.Combine(work, name + ".exe"));
            // The script names it bare; a copy of the test executable reads the same command line as the stand-in harness.
            string script = BatchScript.Write(scripts, "probe.cmd",
                "@echo off",
                $"{name} /d /c echo ran^>\"{marker}\" " + BatchScript.Line([FakeHarness.Marker, "generic", report]),
                $">\"{result}\" echo %errorlevel%",
                "exit /b 0");

            // Not on PATH: the working directory's program does not run, and cmd.exe finds no such command (error level 9009).
            Assert.Equal(0, await RunBatch(script, work, Environment.SystemDirectory, contained));
            Assert.False(File.Exists(marker), "cmd.exe ran the program in its working directory.");
            Assert.Equal("9009", File.ReadAllText(result).Trim());

            // In an absolute directory of PATH: that program runs, and still not the working directory's.
            File.Copy(host, onPath);
            Assert.Equal(0, await RunBatch(script, work, Path.GetDirectoryName(host) + ";" + Environment.SystemDirectory, contained));
            Assert.False(File.Exists(marker), "cmd.exe ran the program in its working directory.");
            Assert.Equal("0", File.ReadAllText(result).Trim());
            JsonObject given = Assert.Single(FakeHarness.Reports(report));
            Assert.Equal("generic", given["scenario"]!.GetValue<string>());
            Assert.Equal("1", given["environment"]![Vericairn.Records.Processes.ProgramPath.NoCurrentDirectorySearch]!.GetValue<string>());

            // Named from the working directory (.\name), its program runs: the marker's absence above was the search's doing.
            string named = BatchScript.Write(scripts, "named.cmd", "@echo off", $".\\{name} /d /c echo ran^>\"{marker}\"", "exit /b 0");
            Assert.Equal(0, await RunBatch(named, work, Environment.SystemDirectory, contained));
            Assert.True(File.Exists(marker));
        }
        finally
        {
            if (File.Exists(onPath)) File.Delete(onPath);
            WorkspaceCleanup.Delete(root);
        }
    }

    // Starts a batch program in a working directory with the PATH given, through the containment primitive or the resolver's start,
    // and waits for it; its exit code.
    private static async Task<int> RunBatch(string script, string directory, string path, bool contained)
    {
        var info = new ProcessStartInfo(script) { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        info.Environment["PATH"] = path;
        if (contained)
        {
            ContainedProcess process = ContainedProcess.Start(info);
            try
            {
                Task drained = Task.WhenAll(process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken), process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken));
                Assert.True(process.WaitForExit(TestTiming.HangTimeout));
                await drained.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                return process.ExitCode;
            }
            finally
            {
                process.Close();
            }
        }

        using Process started = Vericairn.Records.Processes.ProgramPath.Start(info)!;
        Task drainedOutput = Task.WhenAll(started.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken), started.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken));
        await started.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        await drainedOutput.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        return started.ExitCode;
    }

    private static ContainedProcess Start(RunEstate run, string scenario, string? stop = null)
    {
        List<string> command = FakeHarness.Command(scenario, run.Report(scenario));
        var info = new ProcessStartInfo(command[0]) { WorkingDirectory = run.Scratch };
        if (stop is not null)
        {
            info.Environment["VERICAIRN_STOP_FILE"] = stop;
        }

        foreach (string argument in command.Skip(1))
        {
            info.ArgumentList.Add(argument);
        }

        return ContainedProcess.Start(info);
    }

#pragma warning disable SYSLIB1054
    [DllImport("libc", SetLastError = true)] private static extern int kill(int pid, int signal);
    [DllImport("libc", SetLastError = true)] private static extern int waitpid(int pid, out int status, int options);
    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)] private static extern int GetDescriptorFlags(int descriptor, int command);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetHandleInformation(SafeFileHandle handle, out uint flags);
#pragma warning restore SYSLIB1054
}
