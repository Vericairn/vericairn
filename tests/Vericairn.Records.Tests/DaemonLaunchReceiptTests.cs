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
    public void StaleRecoveryRetiresTheDeadReceiptAndRetainsLiveAndMisnamedReceipts()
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

        string liveContents = File.ReadAllText(livePath);
        string otherContents = File.ReadAllText(otherPath);

        DaemonLaunchReceipt.ReclaimStale(scratch.Runtime);

        AssertRetired(deadPath);
        Assert.Equal(liveContents, File.ReadAllText(livePath));
        Assert.Equal(otherContents, File.ReadAllText(otherPath));
    }

    [Theory]
    [InlineData("bound socket")]
    [InlineData("replaced socket")]
    [InlineData("regular file")]
    [InlineData("link")]
    [InlineData("directory")]
    [InlineData("nothing")]
    public void StaleRecoveryRetiresTheReceiptAndLeavesWhateverHoldsTheSocketName(string entry)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows launches use named pipes.");
        if (entry.EndsWith("socket", StringComparison.Ordinal)) TestPrerequisites.RequireLocalIpc();
        using var scratch = new Scratch();
        DaemonLaunchReceipt receipt = DeadLaunch(scratch.Sockets);
        string receiptPath = scratch.Publish(receipt);
        string socketPath = receipt.SocketPath!;
        string target = Path.Combine(scratch.Root, "target");
        string held = Path.Combine(scratch.Sockets, "held");
        switch (entry)
        {
            case "bound socket":
                // A hard-killed daemon leaves the socket it bound, with no listener.
                BindStale(socketPath);
                break;
            case "replaced socket":
                BindStale(socketPath);
                File.Move(socketPath, held);
                BindStale(socketPath);
                break;
            case "regular file":
                File.WriteAllText(socketPath, "keep this file");
                break;
            case "link":
                File.WriteAllText(target, "keep this file");
                File.CreateSymbolicLink(socketPath, target);
                break;
            case "directory":
                Directory.CreateDirectory(socketPath);
                File.WriteAllText(Path.Combine(socketPath, "keep"), "keep this file");
                break;
            case "nothing":
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(entry));
        }

        int? before = EntryType(socketPath);
        var log = new List<string>();

        DaemonLaunchReceipt.ReclaimStale(scratch.Runtime, log.Add);

        AssertRetired(receiptPath);
        Assert.Equal(before, EntryType(socketPath));
        if (entry == "replaced socket") Assert.Equal(RegularFileHandle.SocketMode, EntryType(held));
        if (entry == "regular file") Assert.Equal("keep this file", File.ReadAllText(socketPath));
        if (entry == "link")
        {
            Assert.Equal(target, new FileInfo(socketPath).LinkTarget);
            Assert.Equal("keep this file", File.ReadAllText(target));
        }
        if (entry == "directory") Assert.Equal("keep this file", File.ReadAllText(Path.Combine(socketPath, "keep")));
        Assert.Contains(log, line => line.StartsWith($"Retired daemon launch {receipt.InstanceId:N}:", StringComparison.Ordinal)
            && line.Contains($"any entry at its socket path {socketPath} was left in place", StringComparison.Ordinal));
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
        DaemonLaunchReceipt.ReclaimStale(indirectRuntime, log.Add);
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
        DaemonLaunchReceipt.ReclaimStale(scratch.Runtime, log.Add);
        Assert.True(File.Exists(path));
        Assert.Contains(log, line => line.Contains("extended access control list", StringComparison.Ordinal));
    }

    [Fact]
    public void RetirementActsOnlyThroughTheHandleThatVerifiedTheReceipt()
    {
        using var scratch = new Scratch();
        DaemonLaunchReceipt receipt = DeadLaunch();
        string path = scratch.Publish(receipt);
        string stable = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N"));
        File.WriteAllText(stable, "keep this file");
        var log = new List<string>();

        receipt.RemoveArtifacts(scratch.Runtime, log.Add);
        AssertRetired(path);
        Assert.Null(DaemonLaunchReceipt.ReadIn(scratch.Runtime, receipt.InstanceId));

        // Nothing remains to retire, and nothing else in the directory is touched.
        receipt.RemoveArtifacts(scratch.Runtime, log.Add);
        AssertRetired(path);
        Assert.Equal("keep this file", File.ReadAllText(stable));
        Assert.DoesNotContain(log, line => line.StartsWith("Left daemon launch", StringComparison.Ordinal));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Contains(log, line => line.Contains("its receipt was emptied in place through the descriptor that verified it", StringComparison.Ordinal)
                && line.Contains("nothing was removed by name", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("other contents")]
    [InlineData("link to the same contents")]
    [InlineData("hard link")]
    public void RetirementLeavesAReplacedReceiptInPlace(string fault)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() && fault == "hard link", "This fixture creates the hard link with POSIX link(2).");
        using var scratch = new Scratch();
        DaemonLaunchReceipt receipt = DeadLaunch();
        string path = scratch.Publish(receipt);
        string contents = File.ReadAllText(path);
        string target = Path.Combine(scratch.Root, "target");
        switch (fault)
        {
            case "other contents":
                File.Delete(path);
                (receipt with { CreationMarker = receipt.CreationMarker + 1 }).Publish(path);
                break;
            case "link to the same contents":
                File.Move(path, target);
                CreateReceiptLink(path, target);
                break;
            case "hard link":
                Assert.Equal(0, Link(path, target));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fault));
        }

        string replaced = File.ReadAllText(path);
        var log = new List<string>();

        receipt.RemoveArtifacts(scratch.Runtime, log.Add);

        Assert.Equal(replaced, File.ReadAllText(path));
        if (fault != "other contents") Assert.Equal(contents, File.ReadAllText(target));
        if (fault == "link to the same contents") Assert.Equal(target, new FileInfo(path).LinkTarget);
        AssertPreserved(log, receipt.InstanceId);
    }

    [Fact]
    public void AnEmptyReceiptIsNeitherReadNorRetiredAgain()
    {
        using var scratch = new Scratch();
        DaemonLaunchReceipt receipt = DeadLaunch();
        string path = scratch.Publish(receipt);
        // A receipt retired in place, or one whose launcher has created but not yet written it, is empty.
        string pending = DaemonLaunchReceipt.PathIn(scratch.Runtime, Guid.NewGuid());
        File.WriteAllBytes(pending, []);
        var log = new List<string>();

        DaemonLaunchReceipt.ReclaimStale(scratch.Runtime, log.Add);
        int lines = log.Count;
        DaemonLaunchReceipt.ReclaimStale(scratch.Runtime, log.Add);

        AssertRetired(path);
        Assert.Equal(lines, log.Count);
        Assert.Empty(File.ReadAllBytes(pending));
        Assert.Null(DaemonLaunchReceipt.ReadIn(scratch.Runtime, Guid.Parse(Path.GetFileName(pending))));
        Assert.DoesNotContain(log, line => line.Contains(Path.GetFileName(pending), StringComparison.Ordinal));
    }

    [Fact]
    public void PublicationCreatesOnlyTheReceiptAtItsFinalName()
    {
        using var scratch = new Scratch();
        DaemonLaunchReceipt receipt = DeadLaunch();

        string path = scratch.Publish(receipt);

        Assert.Equal([path], Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!));
        Assert.Equal(receipt, DaemonLaunchReceipt.ReadIn(scratch.Runtime, receipt.InstanceId));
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
        Task scan = Task.Factory.StartNew(() => DaemonLaunchReceipt.ReclaimStale(scratch.Runtime, log.Add),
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

    // Binds a socket and closes it without removing its entry, as a daemon that exits without cleanup leaves it.
    private static void BindStale(string path)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Bind(new KeptEndPoint(new UnixDomainSocketEndPoint(path)));
    }

    // Socket.Dispose unlinks the path of a bound UnixDomainSocketEndPoint; a wrapper keeps the entry.
    private sealed class KeptEndPoint(UnixDomainSocketEndPoint endpoint) : System.Net.EndPoint
    {
        public override AddressFamily AddressFamily => endpoint.AddressFamily;
        public override System.Net.SocketAddress Serialize() => endpoint.Serialize();
        public override System.Net.EndPoint Create(System.Net.SocketAddress socketAddress) => endpoint.Create(socketAddress);
        public override string ToString() => endpoint.ToString();
    }

    private static int? EntryType(string path)
    {
        using RegularFileHandle.OpenedDirectory directory = RegularFileHandle.OpenUnredirectedRoot(Path.GetDirectoryName(path)!);
        return directory.EntryType(Path.GetFileName(path));
    }

    // Windows deletes a verified receipt through the handle that verified it. macOS and Linux empty it in place.
    private static void AssertRetired(string path)
    {
        if (OperatingSystem.IsWindows()) Assert.False(File.Exists(path), $"{path} was not deleted.");
        else Assert.Empty(File.ReadAllBytes(path));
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
    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int Link([MarshalAs(UnmanagedType.LPUTF8Str)] string existing, [MarshalAs(UnmanagedType.LPUTF8Str)] string created);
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

        public void Dispose() => TestDirectoryCleanup.Delete(Root);
    }
}
