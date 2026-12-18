// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Vericairn.Records.Processes;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

/// <summary>
/// A Unix daemon removes no entry at its socket addresses. It takes a free address, moves aside only a socket that refuses
/// connections, refuses anything else and leaves it in place, and leaves its own sockets in place when it stops, because no
/// operation on macOS or Linux removes a name only while it still holds the socket that was checked.
/// </summary>
public sealed class LocalSocketRetirementTests
{
    private const string Kept = "keep this file";
    private const int SocketMode = 0xc000;
    private const int SymbolicLinkMode = 0xa000;

    [Theory]
    [InlineData("regular file")]
    [InlineData("link")]
    [InlineData("live socket")]
    [InlineData("directory")]
    public async Task StartupRefusesAndLeavesAnEntryThatIsNotAStaleSocket(string entry)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows daemons serve named pipes.");
        TestPrerequisites.RequireLocalIpc();
        using var estate = new TestEstate();
        using var entries = new Entries(DaemonHost.DefaultEndpoint(estate.Root));
        string address = entries.Address;
        using Socket? live = entries.Create(address, entry);
        var log = new ConcurrentQueue<string>();

        IOException? refused = null;
        DaemonHost? started = null;
        try { started = await DaemonTestHome.StartAsync(estate.Root, loopback: false, options: new DaemonOptions { Log = log.Enqueue }, cancellationToken: TestContext.Current.CancellationToken); }
        catch (IOException exception) { refused = exception; }
        finally
        {
            if (started is not null) await started.DisposeAsync();
        }

        Assert.NotNull(refused);
        Assert.Contains($"Did not take the local socket address {address}", refused.Message, StringComparison.Ordinal);
        Assert.Contains("The entry there was left in place", refused.Message, StringComparison.Ordinal);
        const string unused = "This daemon's unused socket ";
        int named = refused.Message.IndexOf(unused, StringComparison.Ordinal);
        Assert.True(named >= 0, refused.Message);
        string fresh = entries.Track(refused.Message[(named + unused.Length)..refused.Message.IndexOf(" was left in place", named, StringComparison.Ordinal)]);
        Assert.Equal(Path.GetDirectoryName(address), Path.GetDirectoryName(fresh));
        Assert.Equal(SocketMode, Entries.Type(fresh));
        Assert.Contains(log, line => line.Contains($"Did not take the local socket address {address}", StringComparison.Ordinal));
        entries.AssertUnchanged(address, entry, live);
        Assert.Null(DaemonHost.Discover(estate.Root));
    }

    [Fact]
    public async Task StartupMovesAStaleSocketAsideAndLeavesIt()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows daemons serve named pipes.");
        TestPrerequisites.RequireLocalIpc();
        using var estate = new TestEstate();
        using var entries = new Entries(DaemonHost.DefaultEndpoint(estate.Root));
        string address = entries.Address;
        entries.Create(address, "stale socket");
        var log = new ConcurrentQueue<string>();

        await using (DaemonHost host = await DaemonTestHome.StartAsync(estate.Root, loopback: false, options: new DaemonOptions { Log = log.Enqueue }, cancellationToken: TestContext.Current.CancellationToken))
        {
            using var client = new VericairnClient(host.Endpoint);
            Assert.Equal(estate.Estate.Id, (await client.HealthAsync(TestContext.Current.CancellationToken)).Estate);
        }

        string prefix = $"Moved the stale socket that held {address} aside to ";
        string moved = Assert.Single(log, line => line.StartsWith(prefix, StringComparison.Ordinal));
        string aside = moved[prefix.Length..moved.IndexOf(" and left it there", StringComparison.Ordinal)];
        entries.Track(aside);
        Assert.Equal(Path.GetDirectoryName(address), Path.GetDirectoryName(aside));
        Assert.Equal(SocketMode, Entries.Type(aside));
        // The daemon's own socket stays at the address after it stops, for the next start to move aside.
        Assert.Equal(SocketMode, Entries.Type(address));
    }

    [Theory]
    [InlineData("own socket")]
    [InlineData("regular file")]
    [InlineData("link")]
    [InlineData("live socket")]
    public async Task ShutdownLeavesWhateverHoldsTheOrdinaryAddress(string entry)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows daemons serve named pipes.");
        TestPrerequisites.RequireLocalIpc();
        using var estate = new TestEstate();
        var log = new ConcurrentQueue<string>();
        DaemonHost host = await DaemonTestHome.StartAsync(estate.Root, loopback: false, options: new DaemonOptions { Log = log.Enqueue }, cancellationToken: TestContext.Current.CancellationToken);
        using var entries = new Entries(host.Endpoint.Address);
        string address = entries.Address;
        Socket? live = null;
        try
        {
            if (entry != "own socket")
            {
                // Something else takes the address while the daemon serves: the daemon's socket is moved aside and replaced.
                File.Move(address, entries.Track(entries.Name("served")));
                live = entries.Create(address, entry);
            }
        }
        finally
        {
            await host.DisposeAsync();
        }

        using (live)
        {
            entries.AssertUnchanged(address, entry == "own socket" ? "stale socket" : entry, live);
            Assert.Contains(log, line => line.StartsWith($"Left this daemon's socket {address} in place", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("own socket")]
    [InlineData("regular file")]
    [InlineData("link")]
    [InlineData("live socket")]
    public async Task ALaunchRecordsNoSocketProofAndLeavesItsSocketNameInPlace(string entry)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows launches use named pipes.");
        TestPrerequisites.RequireLocalIpc();
        using var estate = new TestEstate();
        Guid instanceId = Guid.NewGuid();
        using var entries = new Entries(DaemonLaunchReceipt.LaunchAddress("unix", DaemonHost.DefaultEndpoint(estate.Root), instanceId)!);
        string launchSocket = entries.Address;
        using Process current = Process.GetCurrentProcess();
        var receipt = new DaemonLaunchReceipt(current.Id, DaemonLaunchReceipt.ReadCreationMarker(current), instanceId, launchSocket);
        string receiptPath = DaemonLaunchReceipt.PathFor(estate.Root, instanceId);
        receipt.Publish(receiptPath);
        var log = new ConcurrentQueue<string>();
        DaemonHost host = await DaemonTestHome.StartAsync(estate.Root, loopback: false,
            options: new DaemonOptions { Launch = receipt, Log = log.Enqueue }, cancellationToken: TestContext.Current.CancellationToken);
        Socket? live = null;
        try
        {
            // The receipt is the launch's only evidence: nothing is recorded from whatever occupies the socket name after bind.
            Assert.Equal([receiptPath], Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(receiptPath)!));
            Assert.Equal(SocketMode, Entries.Type(launchSocket));
            if (entry != "own socket")
            {
                File.Move(launchSocket, entries.Track(entries.Name("served")));
                live = entries.Create(launchSocket, entry);
            }
        }
        finally
        {
            await host.DisposeAsync();
        }

        using (live)
        {
            entries.AssertUnchanged(launchSocket, entry == "own socket" ? "stale socket" : entry, live);
            Assert.Empty(File.ReadAllBytes(receiptPath));
            Assert.Contains(log, line => line.StartsWith($"Retired daemon launch {instanceId:N}: its receipt was emptied in place", StringComparison.Ordinal)
                && line.Contains($"any entry at its socket path {launchSocket} was left in place", StringComparison.Ordinal));
        }
    }

    /// <summary>Entries a test places beside a socket address, removed by the test when it ends.</summary>
    private sealed class Entries(string address) : IDisposable
    {
        private readonly List<string> created = [address];
        private readonly string target = Path.Combine(Path.GetTempPath(), "vc-link-" + Guid.NewGuid().ToString("N")[..12]);

        internal string Address => address;

        internal string Name(string purpose) =>
            Path.Combine(Path.GetDirectoryName(address)!, purpose[..1] + Guid.NewGuid().ToString("N")[..10]);

        internal string Track(string path)
        {
            created.Add(path);
            return path;
        }

        internal Socket? Create(string path, string entry)
        {
            switch (entry)
            {
                case "regular file":
                    File.WriteAllText(path, Kept);
                    return null;
                case "link":
                    File.WriteAllText(target, Kept);
                    File.CreateSymbolicLink(path, target);
                    return null;
                case "directory":
                    Directory.CreateDirectory(path);
                    File.WriteAllText(Path.Combine(path, "keep"), Kept);
                    return null;
                case "stale socket":
                    using (var stale = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
                        stale.Bind(new KeptEndPoint(new UnixDomainSocketEndPoint(path)));
                    return null;
                case "live socket":
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try
                    {
                        socket.Bind(new KeptEndPoint(new UnixDomainSocketEndPoint(path)));
                        socket.Listen(4);
                        return socket;
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                default:
                    throw new ArgumentOutOfRangeException(nameof(entry));
            }
        }

        internal void AssertUnchanged(string path, string entry, Socket? live)
        {
            switch (entry)
            {
                case "regular file":
                    Assert.Equal(RegularFileHandle.RegularMode, Type(path));
                    Assert.Equal(Kept, File.ReadAllText(path));
                    break;
                case "link":
                    Assert.Equal(SymbolicLinkMode, Type(path));
                    Assert.Equal(target, new FileInfo(path).LinkTarget);
                    Assert.Equal(Kept, File.ReadAllText(target));
                    break;
                case "directory":
                    Assert.Equal(RegularFileHandle.DirectoryMode, Type(path));
                    Assert.Equal(Kept, File.ReadAllText(Path.Combine(path, "keep")));
                    break;
                case "stale socket":
                    Assert.Equal(SocketMode, Type(path));
                    break;
                case "live socket":
                    Assert.Equal(SocketMode, Type(path));
                    using (var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
                    {
                        client.Connect(new UnixDomainSocketEndPoint(path));
                        using Socket accepted = live!.Accept();
                    }
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(entry));
            }
        }

        // The entry's own type, read without following a link.
        internal static int? Type(string path)
        {
            using RegularFileHandle.OpenedDirectory directory = RegularFileHandle.OpenUnredirectedRoot(Path.GetDirectoryName(path)!);
            try { return directory.Classify(Path.GetFileName(path)).Type; }
            catch (RegularFileHandle.LinkRefusedException) { return SymbolicLinkMode; }
            catch (FileNotFoundException) { return null; }
        }

        public void Dispose()
        {
            foreach (string path in created)
            {
                if (Type(path) == RegularFileHandle.DirectoryMode) Directory.Delete(path, recursive: true);
                else if (Type(path) is not null) File.Delete(path);
            }

            if (File.Exists(target)) File.Delete(target);
        }
    }

    // Socket.Dispose unlinks the path of a bound UnixDomainSocketEndPoint; binding through a wrapper keeps the entry.
    private sealed class KeptEndPoint(UnixDomainSocketEndPoint endpoint) : EndPoint
    {
        public override AddressFamily AddressFamily => endpoint.AddressFamily;
        public override SocketAddress Serialize() => endpoint.Serialize();
        public override EndPoint Create(SocketAddress socketAddress) => endpoint.Create(socketAddress);
        public override string ToString() => endpoint.ToString();
    }
}
