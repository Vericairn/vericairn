// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Daemon;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed partial class RuntimeInstallTests
{
    [Fact]
    public void InstallRefusesAnOccupiedEndpointBeforeWritingOrCallingTheManager()
    {
        using var fixture = new InstallFixture();
        fixture.RunServiceAction(fixture.UnmanagedDefinition());
        var lifecycle = new DaemonLifecycle(fixture.Context, fixture.Healthy);
        int managerCalls = 0;

        int code = fixture.Install(lifecycle, _ =>
        {
            managerCalls++;
            return new ServiceCommandResult(0);
        });

        Assert.Equal(CommandContext.Failed, code);
        Assert.Equal(0, managerCalls);
        Assert.False(File.Exists(fixture.Plan.UnitPath));
        Assert.Empty(fixture.Output.ToString());
        Assert.Contains(InstallFixture.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains(fixture.Root, fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("runtime stop", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("runtime install", fixture.Error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ServiceActionRefusesInconclusiveOwnershipOfTheLiveStore(bool respondsWithDifferentProfile)
    {
        using var fixture = new InstallFixture();
        fixture.RunServiceAction(fixture.UnmanagedDefinition());
        string file = DaemonHost.EndpointFilePath(fixture.Root);
        byte[] published = File.ReadAllBytes(file);
        var owner = Assert.IsType<DaemonEndpoint>(DaemonHost.Discover(fixture.Root));

        string error = ServiceAction.Refuse(fixture.Plan, fixture.Scratch, (endpoint, _) =>
        {
            Assert.Equal(owner, endpoint);
            return Task.FromResult<HealthResponse?>(respondsWithDifferentProfile ? fixture.Healthy(endpoint) with { Profile = "local-only" } : null);
        });

        Assert.Contains("Could not verify whether a daemon already serves", error, StringComparison.Ordinal);
        Assert.Equal(published, File.ReadAllBytes(file));
    }

    [Fact]
    public void ServiceServeBindingLeavesTheOwnerCheckToTheHost()
    {
        using var fixture = new InstallFixture();
        fixture.RunServiceAction(fixture.UnmanagedDefinition());
        string file = DaemonHost.EndpointFilePath(fixture.Root);
        byte[] published = File.ReadAllBytes(file);
        int hostChecks = 0, cliChecks = 0;

        string error = ServiceAction.Refuse(fixture.Plan, fixture.Scratch, (endpoint, _) =>
        {
            hostChecks++;
            return Task.FromResult<HealthResponse?>(fixture.Healthy(endpoint));
        }, endpoint =>
        {
            cliChecks++;
            return fixture.Healthy(endpoint);
        });

        Assert.Equal(0, cliChecks);
        Assert.Equal(1, hostChecks);
        Assert.Contains($"Daemon {InstallFixture.ProcessId} already serves {fixture.Root}", error, StringComparison.Ordinal);
        Assert.Contains("runtime stop", error, StringComparison.Ordinal);
        Assert.Equal(published, File.ReadAllBytes(file));
    }

    [Theory]
    [InlineData("macos")]
    [InlineData("linux")]
    [InlineData("windows")]
    public void InstallWaitsForTheGeneratedServiceActionToPublishAndServe(string platform)
    {
        using var fixture = new InstallFixture(platform);
        int polls = 0;
        var lifecycle = new DaemonLifecycle(fixture.Context, endpoint =>
        {
            Assert.Empty(fixture.Output.ToString());
            return ++polls == 1 ? null : fixture.Healthy(endpoint);
        });
        string? taskDefinition = null;
        ServiceCommandResult Manager(IReadOnlyList<string> command)
        {
            Assert.True(File.Exists(fixture.Plan.UnitPath));
            if (platform == "windows" && command.Contains("/Create", StringComparer.Ordinal))
                taskDefinition = File.ReadAllText(command[^1]);
            if (command.SequenceEqual(fixture.Plan.Install[^1]))
                fixture.RunServiceAction(platform switch
                {
                    "macos" => File.ReadAllText(command[^1]),
                    "windows" => Assert.IsType<string>(taskDefinition),
                    _ => File.ReadAllText(fixture.Plan.UnitPath),
                });
            return fixture.RunningManager(command);
        }

        int code = fixture.Install(lifecycle, Manager, TimeSpan.FromSeconds(5));

        Assert.True(code == CommandContext.Clean, fixture.Error.ToString());
        Assert.Equal(3, polls);
        using JsonDocument result = JsonDocument.Parse(fixture.Output.ToString());
        Assert.Equal(fixture.Plan.Label, result.RootElement.GetProperty("installed").GetString());
        Assert.Equal(InstallFixture.ProcessId, result.RootElement.GetProperty("processId").GetInt32());
        Assert.Equal(fixture.Home, result.RootElement.GetProperty("vericairnHome").GetString());
    }

    [Theory]
    [InlineData("macos", "state = exited\nlast exit code = 73\nfixture variable = omitted", "last exit code = 73")]
    [InlineData("linux", "ActiveState=failed\nResult=exit-code\nExecMainStatus=73", "ExecMainStatus=73")]
    [InlineData("windows", "Status: Ready\nLast Result: 73", "Last Result: 73")]
    public void InstallDiagnosesAStartThatTheManagerAcceptedButNeverServed(string platform, string status, string evidence)
    {
        using var fixture = new InstallFixture(platform);
        bool startRequested = false;
        var lifecycle = new DaemonLifecycle(fixture.Context, _ => null);
        ServiceCommandResult Manager(IReadOnlyList<string> command)
        {
            if (command.SequenceEqual(fixture.Plan.Install[^1]))
                startRequested = true;
            if (command.SequenceEqual(fixture.Plan.StartupStatus))
                return new ServiceCommandResult(0, status);
            return new ServiceCommandResult(0);
        }

        int code = fixture.Install(lifecycle, Manager);

        Assert.True(startRequested);
        Assert.Equal(CommandContext.Failed, code);
        Assert.Empty(fixture.Output.ToString());
        Assert.Contains(fixture.Plan.Label, fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains(evidence, fixture.Error.ToString(), StringComparison.Ordinal);
        if (platform == "macos")
        {
            Assert.Contains(Path.Combine(fixture.Home, "logs", fixture.Plan.Label + ".log"), fixture.Error.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("fixture variable", fixture.Error.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void InstallIgnoresAServiceActionFromAnEarlierInvocation()
    {
        using var fixture = new InstallFixture();
        ServicePlan earlier = fixture.PlanInstall();
        Assert.NotEqual(fixture.Plan.ServiceInvocation, earlier.ServiceInvocation);
        var lifecycle = new DaemonLifecycle(fixture.Context, fixture.Healthy);
        ServiceCommandResult Manager(IReadOnlyList<string> command)
        {
            if (command.SequenceEqual(fixture.Plan.Install[^1]))
                fixture.RunServiceAction(earlier.UnitContent);
            return fixture.RunningManager(command);
        }

        int code = fixture.Install(lifecycle, Manager, TimeSpan.FromMilliseconds(500));

        Assert.Equal(CommandContext.Failed, code);
        Assert.Empty(fixture.Output.ToString());
        Assert.NotNull(DaemonHost.DiscoverServiceAt(DaemonHost.EndpointFilePath(fixture.Root), earlier.ServiceInvocation!));
    }

    [Theory]
    [InlineData("unmanaged runtime")]
    [InlineData("different published root")]
    [InlineData("different serving root")]
    [InlineData("different home")]
    [InlineData("different process")]
    public void HealthFromAProcessThatCannotBeTheRequestedServiceDoesNotCountAsReady(string mismatch)
    {
        using var fixture = new InstallFixture();
        string alternateRoot = Path.Combine(fixture.Scratch, "different estate");
        var lifecycle = new DaemonLifecycle(fixture.Context, endpoint => fixture.Healthy(endpoint) with
        {
            Root = mismatch == "different serving root" ? alternateRoot : endpoint.Root,
            ProcessId = mismatch == "different process" ? InstallFixture.ProcessId + 1 : InstallFixture.ProcessId,
        });
        ServiceCommandResult Manager(IReadOnlyList<string> command)
        {
            if (command.SequenceEqual(fixture.Plan.Install[^1]))
            {
                fixture.RunServiceAction(mismatch == "unmanaged runtime"
                    ? fixture.UnmanagedDefinition() : File.ReadAllText(fixture.Plan.UnitPath));
                if (mismatch == "different published root")
                    fixture.RewritePublication("root", alternateRoot);
                if (mismatch == "different home")
                    fixture.RewritePublication("vericairnHome", Path.Combine(fixture.Scratch, "different home"));
            }
            return fixture.RunningManager(command);
        }

        int code = fixture.Install(lifecycle, Manager, TimeSpan.FromMilliseconds(500));

        Assert.Equal(CommandContext.Failed, code);
        Assert.Empty(fixture.Output.ToString());
    }

    private sealed class InstallFixture : IDisposable
    {
        internal static int ProcessId => Environment.ProcessId;
        private ServiceAction? action;
        private readonly TestEstate estate = new();
        private readonly CliHarness.IsolatedHome isolatedHome;

        internal InstallFixture(string platform = "linux", string? checkout = null)
        {
            Scratch = CliHarness.TempDirectory("runtime-install");
            Root = checkout is null ? estate.Root : Path.Combine(Scratch, checkout);
            if (checkout is not null)
                Directory.Move(estate.Root, Root);
            isolatedHome = new CliHarness.IsolatedHome(Scratch);
            Home = VericairnHome.Path();
            Context = new CommandContext(Output, Error, TestContext.Current.CancellationToken);
            Plan = PlanInstall(platform);
        }

        internal string Root { get; }
        internal string Scratch { get; }
        internal string Home { get; }
        internal ServicePlan Plan { get; }
        internal CommandContext Context { get; }
        internal StringWriter Output { get; } = new();
        internal StringWriter Error { get; } = new();

        internal ServicePlan PlanInstall(string platform = "linux")
        {
            string? original = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(Scratch, ".config"));
            try
            {
                return ServiceInstaller.PlanForInstall(platform, Root, estate.Estate.Id, ["vericairn"], Scratch, Home, 1000);
            }
            finally
            {
                Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", original);
            }
        }

        internal int Install(DaemonLifecycle lifecycle, Func<IReadOnlyList<string>, ServiceCommandResult> manager, TimeSpan? wait = null) => Invoke(
            Context, new RuntimeInstallCommand(Context, (root, planOnly, json) =>
                lifecycle.RuntimeInstall(root, planOnly, json, testPlan: Plan, execute: manager, startupWait: wait ?? TimeSpan.Zero)),
            ["--estate", Root, "runtime", "install", "--json"]);

        internal ServiceCommandResult RunningManager(IReadOnlyList<string> command)
        {
            if (Path.GetFileName(command[0]) == "powershell.exe")
                return RunningWindowsTask(Plan, ProcessId, ProcessId + 1);
            if (Plan.Platform == "macos" && command.SequenceEqual(ServiceOwnership.LaunchdProcessQuery))
                return new ServiceCommandResult(0, $"PID\tStatus\tLabel\n{ProcessId}\t0\t{Plan.Label}\n");
            if (!command.SequenceEqual(Plan.StartupStatus))
                return new ServiceCommandResult(0);

            return Plan.Platform switch
            {
                "linux" => new ServiceCommandResult(0, $"ActiveState=active\nMainPID={ProcessId}\n"),
                _ => new ServiceCommandResult(0, "Status: Running\n"),
            };
        }

        internal void RunServiceAction(string unitContent) =>
            action = ServiceAction.Start(Plan, unitContent, Scratch, TestContext.Current.CancellationToken);

        internal string UnmanagedDefinition() =>
            ServiceInstaller.Plan(Plan.Platform, Root, estate.Estate.Id, ["vericairn"], Scratch, Home, 1000).UnitContent;

        internal void RewritePublication(string property, string value)
        {
            string file = DaemonHost.EndpointFilePath(Root);
            JsonObject publication = JsonNode.Parse(File.ReadAllBytes(file))!.AsObject();
            publication[property] = value;
            File.WriteAllText(file, publication.ToJsonString(ProtocolJson.Options));
        }

        internal HealthResponse Healthy(DaemonEndpoint endpoint) =>
            new(ApiVersion.Current, "0.9.6", estate.Estate.Id, endpoint.Root, "repository-synced", estate.RecordFormat,
                endpoint.StartedAt, endpoint.ProcessId);

        public void Dispose()
        {
            action?.Dispose();
            isolatedHome.Dispose();
            Output.Dispose();
            Error.Dispose();
            estate.Dispose();
            CliHarness.Delete(Scratch);
        }
    }

    private static int Invoke(CommandContext context, Command command, string[] arguments)
    {
        var root = new VericairnCommand(context);
        var runtime = new Command("runtime");
        runtime.Subcommands.Add(command);
        root.Subcommands.Add(runtime);
        return context.Invoke(() => root.Parse(arguments).Invoke());
    }

}
