// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class LinuxProcessDescriptorTests
{
    [Fact]
    public void AReportOfAMissingNamedOpenUsesTheKernelOperation()
    {
        const int pid = 42;
        const int descriptor = 15;

        Assert.Equal(descriptor, LinuxProcessDescriptor.OpenProcessDescriptor(pid, AbsentNamedOpen, actualPid =>
        {
            Assert.Equal(pid, actualPid);
            return descriptor;
        }));
        Assert.Equal(-1, LinuxProcessDescriptor.OpenProcessDescriptor(pid, _ => -1,
            _ => throw new InvalidOperationException("The named operation already returned a result.")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedDescriptorOpenUsesConclusiveProcfsExitOnly(bool procfsGroupExited)
    {
        Assert.Equal(procfsGroupExited, LinuxProcessDescriptor.HasExited(42, _ => -1, procfsGroupExited));
    }

    [Theory]
    [InlineData("Z", "1", true)]
    [InlineData("X", "1", true)]
    [InlineData("x", "1", true)]
    [InlineData("Z", "2", false)]
    [InlineData("Z", "0", false)]
    [InlineData("Z", "?", false)]
    [InlineData("S", "1", false)]
    public void ProcfsExitNeedsAnExitedLeaderAndExactlyOneThread(string state, string threads, bool exited)
    {
        // The count in field 20 lies between nice (19) and itrealvalue (21), before starttime (22).
        string stat = $"42 (run (harness)) {state} 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 {threads} 0 100 23";
        bool procfsGroupExited = RunProcesses.ParseLinuxStat(stat) is { WholeGroupExited: true };

        Assert.Equal(exited, LinuxProcessDescriptor.HasExited(42, _ => -1, procfsGroupExited));
    }

    [Fact]
    public void LinuxConfirmsWholeProcessExitWithoutTheNamedOpen()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Requires Linux thread-group descriptors and process exit readiness.");
        DirectoryInfo workspace = Directory.CreateTempSubdirectory("vc-process-descriptor-");
        try
        {
            var start = new ProcessStartInfo("/usr/bin/true") { WorkingDirectory = workspace.FullName };
            start.Environment.Clear();
            start.Environment["VERICAIRN_PROCESS_TEST_CHILD"] = "1";
            ContainedProcess child = ContainedProcess.Start(start);
            try
            {
                Assert.True(child.WaitForExit(TestTiming.HangTimeout));
                Assert.True(RunProcesses.ReadLinuxStat(FormattableString.Invariant($"/proc/{child.Id}/stat")) is { Exited: true });
                Assert.True(LinuxProcessDescriptor.HasExited(child.Id, AbsentNamedOpen));
                Assert.False(LinuxProcessDescriptor.HasExited(Environment.ProcessId, AbsentNamedOpen, procfsGroupExited: true));
            }
            finally
            {
                child.Close();
            }
        }
        finally
        {
            workspace.Delete();
        }
    }

    private static int AbsentNamedOpen(int pid) => throw new EntryPointNotFoundException("pidfd_open");
}
