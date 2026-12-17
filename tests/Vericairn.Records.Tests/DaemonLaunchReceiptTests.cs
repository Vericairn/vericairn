// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Records.Processes;

namespace Vericairn.Records.Tests;

public sealed class DaemonLaunchReceiptTests
{
    [Fact]
    public void StaleRecoveryRemovesOnlyTheArtifactsOfTheReplacedProcess()
    {
        DirectoryInfo scratch = Directory.CreateTempSubdirectory("vericairn-launch-");
        try
        {
            string runtime = Path.Combine(scratch.FullName, "runtime");
            string previousSocketDirectory = Directory.CreateDirectory(Path.Combine(scratch.FullName, "previous socket directory")).FullName;
            string stableEndpoint = Path.Combine(previousSocketDirectory, "stable.sock");
            using Process current = Process.GetCurrentProcess();
            long marker = DaemonLaunchReceipt.ReadCreationMarker(current);
            DaemonLaunchReceipt live = Publish(Guid.NewGuid(), marker);
            DaemonLaunchReceipt dead = Publish(Guid.NewGuid(), marker + 1);
            Guid mismatchedName = Guid.NewGuid();
            dead.Publish(DaemonLaunchReceipt.PathIn(runtime, mismatchedName));
            File.WriteAllText(stableEndpoint, string.Empty);

            DaemonLaunchReceipt.ReclaimStale(runtime);

            Assert.False(File.Exists(DaemonLaunchReceipt.PathIn(runtime, dead.InstanceId)));
            if (!OperatingSystem.IsWindows()) Assert.False(File.Exists(dead.SocketPath));
            Assert.True(File.Exists(DaemonLaunchReceipt.PathIn(runtime, live.InstanceId)));
            if (!OperatingSystem.IsWindows()) Assert.True(File.Exists(live.SocketPath));
            Assert.True(File.Exists(DaemonLaunchReceipt.PathIn(runtime, mismatchedName)));
            Assert.True(File.Exists(stableEndpoint));

            DaemonLaunchReceipt Publish(Guid id, long creation)
            {
                string? socket = OperatingSystem.IsWindows() ? null : DaemonLaunchReceipt.LaunchAddress("unix", stableEndpoint, id);
                if (socket is not null) File.WriteAllText(socket, string.Empty);
                var receipt = new DaemonLaunchReceipt(current.Id, creation, id, socket);
                receipt.Publish(DaemonLaunchReceipt.PathIn(runtime, id));
                return receipt;
            }
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    [Fact]
    public void PublishingAnExistingLaunchIdLeavesTheOriginalReceipt()
    {
        DirectoryInfo scratch = Directory.CreateTempSubdirectory("vericairn-launch-");
        try
        {
            Guid id = Guid.NewGuid();
            string path = DaemonLaunchReceipt.PathIn(scratch.FullName, id);
            var original = new DaemonLaunchReceipt(1, 1, id);
            original.Publish(path);

            Assert.ThrowsAny<IOException>(() => (original with { CreationMarker = 2 }).Publish(path));

            Assert.Equal(original, DaemonLaunchReceipt.Read(path));
            Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(path)!));
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }
}
