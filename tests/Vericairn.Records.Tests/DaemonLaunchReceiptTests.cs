// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using Vericairn.Records.Processes;

namespace Vericairn.Records.Tests;

public sealed class DaemonLaunchReceiptTests
{
    [Fact]
    public void StaleRecoveryRetainsLiveAndMisnamedReceipts()
    {
        using var scratch = new Scratch();
        using Process current = Process.GetCurrentProcess();
        long marker = DaemonLaunchReceipt.ReadCreationMarker(current);
        var live = new DaemonLaunchReceipt(current.Id, marker, Guid.NewGuid());
        var dead = new DaemonLaunchReceipt(current.Id, marker + 1, Guid.NewGuid());
        string livePath = scratch.Publish(live);
        string deadPath = scratch.Publish(dead);
        string otherPath = DaemonLaunchReceipt.PathIn(scratch.Runtime, Guid.NewGuid());
        dead.Publish(otherPath);

        DaemonLaunchReceipt.ReclaimStale(scratch.Runtime, trustedSocketDirectory: null);

        Assert.False(File.Exists(deadPath));
        Assert.True(File.Exists(livePath));
        Assert.True(File.Exists(otherPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaleRecoveryLeavesARegularFileOrLinkAtTheSocketName(bool link)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows launches use named pipes.");
        using var scratch = new Scratch();
        DaemonLaunchReceipt receipt = DeadLaunch(scratch.Sockets);
        string receiptPath = scratch.Publish(receipt);
        string socketPath = receipt.SocketPath!;
        string target = link ? Path.Combine(scratch.Root, "target") : socketPath;
        File.WriteAllText(target, "keep this file");
        if (link) File.CreateSymbolicLink(socketPath, target);
        var log = new List<string>();

        DaemonLaunchReceipt.ReclaimStale(scratch.Runtime, scratch.Sockets, log.Add);

        Assert.Equal("keep this file", File.ReadAllText(target));
        Assert.True(File.Exists(receiptPath));
        if (link) Assert.Equal(target, new FileInfo(socketPath).LinkTarget);
        AssertPreserved(log, receipt.InstanceId);
    }

    [Fact]
    public void UnixLaunchEvidenceRefusesAPathWhoseDirectoryWalkWouldNormalizeIt()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix bind uses the supplied pathname.");
        using var scratch = new Scratch();
        string linkedDirectory = Path.Combine(scratch.Root, "redirect");
        string alternateDirectory = Directory.CreateDirectory(Path.Combine(scratch.PrivateDirectory("alternate"), "nested")).FullName;
        Directory.CreateSymbolicLink(linkedDirectory, alternateDirectory);
        string indirectRuntime = Path.Combine(linkedDirectory, "..", Path.GetFileName(scratch.Runtime));
        DaemonLaunchReceipt receipt = DeadLaunch();
        string path = scratch.Publish(receipt);

        var log = new List<string>();
        Assert.Null(DaemonLaunchReceipt.ReadIn(indirectRuntime, receipt.InstanceId));
        DaemonLaunchReceipt.ReclaimStale(indirectRuntime, trustedSocketDirectory: null, log.Add);
        Assert.True(File.Exists(path));
        Assert.Contains(log, line => line.Contains("path is not absolute and normalized", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MacLaunchEvidenceRefusesAnExtendedDirectoryAclDespitePrivateModeBits()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "This fixture exercises macOS extended directory permissions.");
        using var scratch = new Scratch();
        DaemonLaunchReceipt receipt = DeadLaunch();
        string path = scratch.Publish(receipt);
        string directory = Path.GetDirectoryName(path)!;
        var start = new ProcessStartInfo("/bin/chmod") { UseShellExecute = false };
        start.ArgumentList.Add("+a");
        start.ArgumentList.Add("everyone allow add_file,search");
        start.ArgumentList.Add(directory);
        start.Environment.Clear();
        start.Environment["VERICAIRN_TEST_MARKER"] = "launch directory permissions";
        using Process chmod = Assert.IsType<Process>(Process.Start(start));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TestTiming.HangTimeout);
        await chmod.WaitForExitAsync(deadline.Token);
        Assert.Equal(0, chmod.ExitCode);
        if (!OperatingSystem.IsWindows()) Assert.Equal(RegularFileHandle.PrivateDirectoryMode, File.GetUnixFileMode(directory));

        var log = new List<string>();
        Assert.Null(DaemonLaunchReceipt.ReadIn(scratch.Runtime, receipt.InstanceId));
        DaemonLaunchReceipt.ReclaimStale(scratch.Runtime, trustedSocketDirectory: null, log.Add);
        Assert.True(File.Exists(path));
        Assert.Contains(log, line => line.Contains("extended access control list", StringComparison.Ordinal));
    }

    [Fact]
    public void StaleRecoveryRemovesTheProvenSocketAndItsReceipt()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows launches use named pipes.");
        TestPrerequisites.RequireLocalIpc();
        using var scratch = new Scratch();
        DaemonLaunchReceipt receipt = DeadLaunch(scratch.Sockets);
        string receiptPath = scratch.Publish(receipt);
        using Socket socket = Bind(receipt.SocketPath!);
        scratch.RecordBoundSocket(receipt, scratch.Sockets);
        string stablePath = Path.Combine(scratch.Sockets, "stable");
        File.WriteAllText(stablePath, "keep this file");

        DaemonLaunchReceipt.ReclaimStale(scratch.Runtime, scratch.Sockets);

        Assert.False(File.Exists(receiptPath));
        Assert.DoesNotContain(receipt.SocketPath!, Directory.EnumerateFileSystemEntries(scratch.Sockets));
        Assert.Equal("keep this file", File.ReadAllText(stablePath));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(receiptPath)!));
    }

    [Theory]
    [InlineData("another directory")]
    [InlineData("different identity")]
    [InlineData("non-private directory")]
    [InlineData("linked directory")]
    [InlineData("missing proof")]
    public void StaleRecoveryLeavesAnUnverifiedSocket(string fault)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows launches use named pipes.");
        TestPrerequisites.RequireLocalIpc();
        using var scratch = new Scratch();
        string actualDirectory = fault == "another directory" ? scratch.PrivateDirectory("other") : scratch.Sockets;
        DaemonLaunchReceipt receipt = DeadLaunch(actualDirectory);
        string receiptPath = scratch.Publish(receipt);
        string socketPath = receipt.SocketPath!;
        using Socket original = Bind(socketPath);
        if (fault != "missing proof") scratch.RecordBoundSocket(receipt, actualDirectory);
        using Socket? replacement = DamageOwnershipProof();
        var log = new List<string>();

        DaemonLaunchReceipt.ReclaimStale(scratch.Runtime, scratch.Sockets, log.Add);

        Assert.Contains(socketPath, Directory.EnumerateFileSystemEntries(actualDirectory));
        Assert.True(File.Exists(receiptPath));
        AssertPreserved(log, receipt.InstanceId);

        Socket? DamageOwnershipProof()
        {
            switch (fault)
            {
                case "another directory":
                case "missing proof":
                    break;
                case "different identity":
                    // Keep the original inode allocated while binding the replacement at its former name.
                    File.Move(socketPath, Path.Combine(actualDirectory, "held"));
                    return Bind(socketPath);
                case "non-private directory":
                    if (!OperatingSystem.IsWindows())
                        File.SetUnixFileMode(actualDirectory, RegularFileHandle.PrivateDirectoryMode | UnixFileMode.GroupExecute);
                    break;
                case "linked directory":
                    string moved = Path.Combine(scratch.Root, "moved");
                    Directory.Move(actualDirectory, moved);
                    Directory.CreateSymbolicLink(actualDirectory, moved);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(fault));
            }

            return null;
        }
    }

    [Theory]
    [InlineData("FIFO")]
    [InlineData("link to FIFO")]
    [InlineData("link to regular receipt")]
    [InlineData("directory")]
    public async Task StaleScanningLeavesUnusableReceiptsInPlace(string fault)
    {
        Assert.SkipWhen(fault is "FIFO" or "link to FIFO" && !OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux(),
            "This receipt fixture needs a Unix FIFO.");
        using var scratch = new Scratch();
        DaemonLaunchReceipt receipt = DeadLaunch();
        string path = scratch.Publish(receipt);
        string contents = File.ReadAllText(path);
        File.Delete(path);
        string target = Path.Combine(scratch.Root, "target");
        string? fifo = null;
        switch (fault)
        {
            case "FIFO":
                fifo = path;
                MakeFifo(fifo);
                break;
            case "link to FIFO":
                fifo = target;
                MakeFifo(fifo);
                CreateReceiptLink(path, fifo);
                break;
            case "link to regular receipt":
                File.WriteAllText(target, contents);
                CreateReceiptLink(path, target);
                break;
            case "directory":
                Directory.CreateDirectory(path);
                File.WriteAllText(Path.Combine(path, "keep"), "keep this file");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fault));
        }

        var log = new List<string>();
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        TimeSpan bound = TimeSpan.FromSeconds(3);
        Task scan = Task.Factory.StartNew(() => DaemonLaunchReceipt.ReclaimStale(scratch.Runtime, scratch.Sockets, log.Add),
            cancellation, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await scan.WaitAsync(bound, cancellation);
        }
        catch (TimeoutException) when (fifo is not null && !scan.IsCompleted)
        {
            // Unblock a regressed reader before tearing down the fixture.
            ReleaseFifoReader(fifo);
            await scan.WaitAsync(bound, cancellation);
            throw;
        }

        Assert.Contains(path, Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!));
        if (fault.StartsWith("link ", StringComparison.Ordinal))
        {
            Assert.Equal(target, new FileInfo(path).LinkTarget);
            Assert.Contains(target, Directory.EnumerateFileSystemEntries(scratch.Root));
        }
        if (fault == "link to regular receipt") Assert.Equal(contents, File.ReadAllText(target));
        if (fault == "directory") Assert.Equal("keep this file", File.ReadAllText(Path.Combine(path, "keep")));
        AssertPreserved(log, receipt.InstanceId);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void ASocketDirectoryThisUserOwnsWithAWiderModeIsRestrictedThroughItsDescriptor()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows daemons serve named pipes.");
        using var scratch = new Scratch();
        const UnixFileMode wide = RegularFileHandle.PrivateDirectoryMode | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        string directory = Directory.CreateDirectory(Path.Combine(scratch.Root, "wide"), wide).FullName;
        File.SetUnixFileMode(directory, wide);
        File.WriteAllText(Path.Combine(directory, "keep"), "keep this file");

        // Launch evidence still requires a private directory as it is; only the socket directory is restricted.
        Assert.ThrowsAny<IOException>(() => RegularFileHandle.OpenPrivateDirectory(directory).Dispose());
        Assert.Equal(wide, File.GetUnixFileMode(directory));

        RegularFileHandle.OpenPrivateDirectory(directory, tighten: true).Dispose();

        Assert.Equal(RegularFileHandle.PrivateDirectoryMode, File.GetUnixFileMode(directory));
        Assert.Equal("keep this file", File.ReadAllText(Path.Combine(directory, "keep")));
    }

    [Theory]
    [InlineData("linked directory")]
    [InlineData("linked parent")]
    [UnsupportedOSPlatform("windows")]
    public void ALinkedSocketDirectoryIsRefusedAndItsTargetLeftUnchanged(string fault)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows daemons serve named pipes.");
        using var scratch = new Scratch();
        const UnixFileMode wide = RegularFileHandle.PrivateDirectoryMode | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        string target = Directory.CreateDirectory(Path.Combine(scratch.Root, "target", "sockets"), wide).FullName;
        File.SetUnixFileMode(target, wide);
        string link = Path.Combine(scratch.Root, "link");
        string requested;
        if (fault == "linked directory")
        {
            Directory.CreateSymbolicLink(link, target);
            requested = link;
        }
        else
        {
            Directory.CreateSymbolicLink(link, Path.GetDirectoryName(target)!);
            requested = Path.Combine(link, "sockets");
        }

        Assert.ThrowsAny<IOException>(() => RegularFileHandle.OpenPrivateDirectory(requested, create: true, tighten: true).Dispose());

        Assert.Equal(wide, File.GetUnixFileMode(target));
    }

    [Fact]
    public void PublishingAnExistingLaunchIdLeavesTheOriginalReceipt()
    {
        using var scratch = new Scratch();
        var original = new DaemonLaunchReceipt(1, 1, Guid.NewGuid());
        string path = scratch.Publish(original);

        Assert.ThrowsAny<IOException>(() => (original with { CreationMarker = 2 }).Publish(path));

        Assert.Equal(original, DaemonLaunchReceipt.ReadIn(scratch.Runtime, original.InstanceId));
        Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(path)!));
    }

    private static DaemonLaunchReceipt DeadLaunch(string? socketDirectory = null)
    {
        using Process current = Process.GetCurrentProcess();
        Guid id = Guid.NewGuid();
        string? socketPath = socketDirectory is null ? null
            : DaemonLaunchReceipt.LaunchAddress("unix", Path.Combine(socketDirectory, "stable"), id);
        return new DaemonLaunchReceipt(current.Id, DaemonLaunchReceipt.ReadCreationMarker(current) + 1, id, socketPath);
    }

    private static Socket Bind(string path)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            socket.Bind(new UnixDomainSocketEndPoint(path));
            socket.Listen(1);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static void AssertPreserved(List<string> log, Guid id) =>
        Assert.Contains(log, line => line.StartsWith($"Left daemon launch {id:N} artifacts in place:", StringComparison.Ordinal));

    private static void CreateReceiptLink(string path, string target)
    {
        try { File.CreateSymbolicLink(path, target); }
        catch (Exception error) when (OperatingSystem.IsWindows()
            && (error is UnauthorizedAccessException || (error.HResult & 0xffff) == 1314))
        {
            Assert.Skip("Creating a symbolic link requires Windows Developer Mode or symbolic link privileges.");
        }
    }

    private static void MakeFifo(string path)
    {
        const uint ownerReadWrite = 0x180;
        int result = MkFifo(path, ownerReadWrite);
        Assert.True(result == 0, $"Could not create the fixture FIFO (errno {Marshal.GetLastPInvokeError()}).");
    }

    private static void ReleaseFifoReader(string path)
    {
        UnixFileOpenFlags flags = UnixFileOpenFlags.Current;
        using var writer = new SafeFileHandle(UnixFileOpen.OpenAt(-1, path,
            UnixFileOpenFlags.WriteOnly | flags.NoFollow | flags.NonBlock | flags.CloseOnExec), ownsHandle: true);
        Assert.False(writer.IsInvalid, $"Could not release the fixture FIFO reader (errno {Marshal.GetLastPInvokeError()}).");
    }

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
#pragma warning disable CA2101 // Explicit UTF-8 Unix paths.
    [DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int MkFifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
#pragma warning restore CA2101
#pragma warning restore SYSLIB1054

    private sealed class Scratch : IDisposable
    {
        // Keep these components short enough for sockaddr_un on macOS.
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("f");

        public Scratch()
        {
            Runtime = PrivateDirectory("r");
            Sockets = PrivateDirectory("s");
        }

        internal string Root => directory.FullName;
        internal string Runtime { get; }
        internal string Sockets { get; }

        internal string PrivateDirectory(string name)
        {
            string path = Path.Combine(Root, name);
            return OperatingSystem.IsWindows() ? Directory.CreateDirectory(path).FullName
                : Directory.CreateDirectory(path, RegularFileHandle.PrivateDirectoryMode).FullName;
        }

        internal string Publish(DaemonLaunchReceipt receipt)
        {
            string path = DaemonLaunchReceipt.PathIn(Runtime, receipt.InstanceId);
            receipt.Publish(path);
            return path;
        }

        internal void RecordBoundSocket(DaemonLaunchReceipt receipt, string socketDirectory)
        {
            using RegularFileHandle.OpenedDirectory sockets = RegularFileHandle.OpenUnredirectedRoot(socketDirectory);
            receipt.RecordBoundSocket(Runtime, sockets);
        }

        public void Dispose() => TestDirectoryCleanup.Delete(Root);
    }
}
