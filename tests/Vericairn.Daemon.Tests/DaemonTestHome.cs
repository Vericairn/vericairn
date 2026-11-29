// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Workers;

[assembly: AssemblyFixture(typeof(Vericairn.Daemon.Tests.DaemonHomeFixture))]

namespace Vericairn.Daemon.Tests;

/// <summary>Installs scratch signing custody before any daemon test runs.</summary>
public sealed class DaemonHomeFixture
{
    public DaemonHomeFixture() => DaemonTestHome.Ensure();
}

/// <summary>Live stores, certificates and keys of test estates never touch the developer's real per-user state.</summary>
internal static class DaemonTestHome
{
    private static readonly ConcurrentDictionary<string, string> Homes = new(StringComparer.Ordinal);
    private static readonly AsyncLocal<string?> RequestHome = new();
    private static readonly string Root;

    static DaemonTestHome()
    {
        Root = Path.Combine(Path.GetTempPath(), "vericairn-daemon-tests-home-" + Ulid.NewUlid().Value);
        Directory.CreateDirectory(Root);
        Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, Root);
        // A daemon request can arrive without the test's execution context. Its host supplies the
        // same scratch home explicitly, keeping independent estates' fixture keys disjoint.
        VericairnHome.Scope = () => RequestHome.Value ?? TestHome();
        DeviceKeyStores.AllOverride = () => [new FileKeyStore(VericairnHome.Path())];
        NativeConfinementCanary.RequireStandIns = true;
    }

    private static string TestHome()
    {
        if (TestContext.Current.Test?.UniqueID is not string test) return Root;
        return Homes.GetOrAdd(test, id =>
        {
            string home = Path.Combine(Root, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..12]);
            Directory.CreateDirectory(home);
            return home;
        });
    }

    internal static Task<DaemonHost> StartAsync(string root, string? endpoint = null, bool loopback = true,
        DaemonOptions? options = null, CancellationToken cancellationToken = default)
    {
        Ensure();
        TestPrerequisites.RequireLocalIpc();
        if (loopback || options?.LocalNetwork is not null)
        {
            TestPrerequisites.RequireLoopback();
            TestPrerequisites.RequireTlsCertificates();
        }
        string home = VericairnHome.Path();
        options ??= new DaemonOptions();
        options = options with
        {
            EnterRequestScope = () => new HomeScope(home),
            IdentityStore = options.IdentityStore ?? new FileKeyStore(home),
        };
        return DaemonHost.StartAsync(root, endpoint, loopback, options, cancellationToken);
    }

    internal static IDisposable UseEnvironmentHome() => new HomeScope(string.Empty);

    private sealed class HomeScope : IDisposable
    {
        private readonly string? previous = RequestHome.Value;

        internal HomeScope(string home) => RequestHome.Value = home;

        public void Dispose() => RequestHome.Value = previous;
    }

    /// <summary>Forces the static constructor.</summary>
    public static void Ensure()
    {
        // The work is in the static constructor.
    }

}


public sealed class DaemonCustodyIsolationTests
{
    [Fact]
    public void MachineInventoryUsesOnlyThisDaemonsFixtureHome()
    {
        string processHome = Environment.GetEnvironmentVariable(VericairnHome.EnvironmentVariable)!;
        string home = VericairnHome.Path();
        Assert.NotEqual(processHome, home);
        Assert.Equal(12, Path.GetRelativePath(processHome, home).Length);
        Assert.IsType<FileKeyStore>(Assert.Single(DeviceKeyStores.All()));

        string local = Ulid.NewUlid().Value;
        string foreign = Ulid.NewUlid().Value;
        new FileKeyStore(home).Create(local);
        new FileKeyStore(Path.Combine(processHome, "stand-in-other-machine", foreign)).Create(foreign);

        MachineDeviceInventory inventory = MachineDeviceInventory.Read();
        Assert.Contains(local, inventory.Held);
        Assert.DoesNotContain(foreign, inventory.Held);
    }
}
