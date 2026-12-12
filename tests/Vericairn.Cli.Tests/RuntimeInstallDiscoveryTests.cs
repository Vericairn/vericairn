// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vericairn.Daemon;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class RuntimeInstallDiscoveryTests
{
    [Theory]
    [InlineData("", "socket", 12345, true)]
    [InlineData("unix", "", 12345, true)]
    [InlineData("unix", "socket", 0, true)]
    [InlineData("unix", "socket", 12345, false)]
    public void PublicDiscoveryReturnsDeserializedRecordsWithoutInstallValidation(string kind, string address, int processId, bool hasRoot)
    {
        using var fixture = new InstallFixture();
        DaemonEndpoint published = fixture.Endpoint with { Kind = kind, Address = address, ProcessId = processId, Root = hasRoot ? fixture.Root : "" };
        File.WriteAllBytes(fixture.PathToEndpoint, JsonSerializer.SerializeToUtf8Bytes(published, ProtocolJson.Options));

        Assert.Equal(published, DaemonDiscovery.Discover(fixture.Root));
    }

    [Fact]
    public void PublicDiscoveryReportsAccessDeniedForAnExistingPublication()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("This fixture uses Unix file permissions.");
            return;
        }

        using var fixture = new InstallFixture();
        File.WriteAllBytes(fixture.PathToEndpoint, JsonSerializer.SerializeToUtf8Bytes(fixture.Endpoint, ProtocolJson.Options));
        UnixFileMode previous = File.GetUnixFileMode(fixture.PathToEndpoint);
        try
        {
            File.SetUnixFileMode(fixture.PathToEndpoint, UnixFileMode.None);
            Assert.SkipWhen(Record.Exception(() => File.ReadAllBytes(fixture.PathToEndpoint)) is not UnauthorizedAccessException,
                "This account can read the publication without read permission.");
            Assert.Throws<UnauthorizedAccessException>(() => DaemonDiscovery.Discover(fixture.Root));
        }
        finally
        {
            File.SetUnixFileMode(fixture.PathToEndpoint, previous);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALegacyRuntimeOnAnAliasedHomeRetainsOccupiedRecovery(bool legacyUsesAlias)
    {
        using var fixture = new InstallFixture();
        string physicalHome = fixture.Endpoint.VericairnHome!;
        string alias = Path.Combine(Path.GetDirectoryName(physicalHome)!, "home alias");
        EstateLinkJourneyTests.CreateDirectoryLink(alias, physicalHome);
        string legacyHome = legacyUsesAlias ? alias : physicalHome;
        string selectedHome = legacyUsesAlias ? physicalHome : alias;
        string relativeStore = Path.GetRelativePath(physicalHome, Path.GetDirectoryName(fixture.PathToEndpoint)!);
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.Combine(legacyHome, relativeStore))));
        string address = OperatingSystem.IsWindows()
            ? "vericairn-" + hash[..24]
            : Path.Combine(Path.GetDirectoryName(physicalHome)!, hash[..16] + ".sock");
        DaemonEndpoint legacy = fixture.Endpoint with { Address = address, VericairnHome = null };
        OwnerOnlyState.WriteAllBytes(fixture.PathToEndpoint, JsonSerializer.SerializeToUtf8Bytes(legacy, ProtocolJson.Options));
        Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, selectedHome);

        int code = fixture.Install(fixture.Healthy);

        string diagnostic = fixture.Error.ToString();
        Assert.Equal(CommandContext.Failed, code);
        Assert.Equal(0, fixture.ManagerCalls);
        Assert.False(File.Exists(fixture.Plan.UnitPath));
        Assert.Contains("Daemon 12345", diagnostic, StringComparison.Ordinal);
        Assert.Contains("runtime stop", diagnostic, StringComparison.Ordinal);
        Assert.Contains("runtime install", diagnostic, StringComparison.Ordinal);
        Assert.Contains(selectedHome, diagnostic, StringComparison.Ordinal);
        if (legacyUsesAlias)
            Assert.DoesNotContain("runtime uninstall", diagnostic, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"kind\":\"unix\",\"address\":")]
    [InlineData("{}")]
    [InlineData("null")]
    public void UnreadableEndpointDoesNotAllowRegistration(string contents)
    {
        using var fixture = new InstallFixture();
        File.WriteAllText(fixture.PathToEndpoint, contents);

        int code = fixture.Install(_ => throw new InvalidOperationException("The unreadable endpoint was probed."));

        Assert.Equal(0, fixture.ManagerCalls);
        Assert.False(File.Exists(fixture.Plan.UnitPath));
        Assert.Equal(CommandContext.Failed, code);
        Assert.Contains("Could not verify whether a daemon already serves", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains(fixture.PathToEndpoint, fixture.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void PublicationReplacesTheEndpointWithoutOverwritingAnOpenSnapshot()
    {
        using var fixture = new InstallFixture();
        DaemonEndpoint oldEndpoint = fixture.Endpoint;
        DaemonEndpoint newEndpoint = oldEndpoint with { Address = "new-address" };
        DaemonHost.WriteEndpoint(fixture.PathToEndpoint, oldEndpoint, new DaemonOptions());

        DaemonEndpoint? retainedSnapshot = null;
        bool replacedDuringProbe = false;
        int code;
        using (var snapshot = new FileStream(fixture.PathToEndpoint, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            code = fixture.Install(endpoint =>
            {
                Assert.Equal(oldEndpoint, endpoint);
                try
                {
                    DaemonHost.WriteEndpoint(fixture.PathToEndpoint, newEndpoint, new DaemonOptions());
                    replacedDuringProbe = true;
                }
                catch (Exception exception) when (OperatingSystem.IsWindows() && exception is (IOException or UnauthorizedAccessException))
                {
                    // The Windows replacement can wait for the held snapshot to close.
                    Assert.Equal(oldEndpoint, DaemonHost.Discover(fixture.Root));
                }

                retainedSnapshot = JsonSerializer.Deserialize<DaemonEndpoint>(snapshot, ProtocolJson.Options);
                return fixture.Healthy(endpoint);
            });
        }

        Assert.Equal(oldEndpoint, retainedSnapshot);
        DaemonHost.WriteEndpoint(fixture.PathToEndpoint, newEndpoint, new DaemonOptions());
        Assert.Equal(newEndpoint, DaemonHost.Discover(fixture.Root));
        Assert.Equal(CommandContext.Failed, code);
        Assert.Equal(0, fixture.ManagerCalls);
        Assert.False(File.Exists(fixture.Plan.UnitPath));
        Assert.Contains(replacedDuringProbe ? "changed during the check" : "already owns", fixture.Error.ToString(), StringComparison.Ordinal);
    }

    private sealed class InstallFixture : IDisposable
    {
        private readonly TestEstate estate = new();
        private readonly string scratch = CliHarness.TempDirectory("runtime-install-discovery");
        private readonly CliHarness.IsolatedHome isolatedHome;
        private readonly StringWriter output = new();

        internal InstallFixture()
        {
            isolatedHome = new CliHarness.IsolatedHome(scratch);
            string home = VericairnHome.Path();
            Plan = ServiceInstaller.Plan("linux", Root, estate.Estate.Id, ["vericairn"], scratch, home, 1000) with
            {
                UnitPath = Path.Combine(scratch, "fixture.service"),
            };
            PathToEndpoint = DaemonHost.EndpointFilePath(Root);
            Directory.CreateDirectory(Path.GetDirectoryName(PathToEndpoint)!);
            Endpoint = new DaemonEndpoint(OperatingSystem.IsWindows() ? "pipe" : "unix", "old-address",
                12345, "2026-12-05T18:00:00Z", Root, ApiVersion.Current) { VericairnHome = home };
        }

        internal string Root => estate.Root;
        internal string PathToEndpoint { get; }
        internal DaemonEndpoint Endpoint { get; }
        internal ServicePlan Plan { get; }
        internal StringWriter Error { get; } = new();
        internal int ManagerCalls { get; private set; }

        internal HealthResponse Healthy(DaemonEndpoint endpoint) => new(ApiVersion.Current, "0.9.6", estate.Estate.Id,
            endpoint.Root, "repository-synced", estate.RecordFormat, endpoint.StartedAt, endpoint.ProcessId);

        internal int Install(Func<DaemonEndpoint, HealthResponse?> probe)
        {
            var context = new CommandContext(output, Error, TestContext.Current.CancellationToken);
            var lifecycle = new DaemonLifecycle(context, probe);
            ServiceCommandResult Manager(IReadOnlyList<string> command)
            {
                ManagerCalls++;
                return new ServiceCommandResult(0);
            }

            var root = new VericairnCommand(context);
            var runtime = new Command("runtime");
            runtime.Subcommands.Add(new RuntimeInstallCommand(context, (selected, planOnly, json) =>
                lifecycle.RuntimeInstall(selected, planOnly, json, Plan, Manager, startupWait: TimeSpan.Zero)));
            root.Subcommands.Add(runtime);
            return root.Parse(["--estate", Root, "runtime", "install", "--json"]).Invoke();
        }

        public void Dispose()
        {
            isolatedHome.Dispose();
            output.Dispose();
            Error.Dispose();
            estate.Dispose();
            CliHarness.Delete(scratch);
        }
    }
}
