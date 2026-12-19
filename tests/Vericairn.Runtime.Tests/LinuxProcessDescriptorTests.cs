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
                Assert.False(LinuxProcessDescriptor.HasExited(Environment.ProcessId, AbsentNamedOpen));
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
