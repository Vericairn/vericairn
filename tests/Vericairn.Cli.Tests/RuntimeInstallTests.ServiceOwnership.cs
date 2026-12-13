// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Xml.Linq;
using Vericairn.Daemon;

namespace Vericairn.Cli.Tests;

public sealed partial class RuntimeInstallTests
{
    private static readonly string[] LaunchctlList = ["launchctl", "list"];

    [Theory]
    [InlineData("macos")]
    [InlineData("linux")]
    [InlineData("windows")]
    public void InstallRejectsTheMatchingInvocationWhenTheManagerReportsADifferentProcess(string platform)
    {
        using var fixture = new InstallFixture(platform);
        int healthChecks = 0;
        var lifecycle = new DaemonLifecycle(fixture.Context, endpoint =>
        {
            healthChecks++;
            return fixture.Healthy(endpoint);
        });
        bool queriedOwnership = false;
        ServiceCommandResult Manager(IReadOnlyList<string> command)
        {
            if (command.SequenceEqual(fixture.Plan.Install[^1]))
                fixture.RunServiceAction(File.ReadAllText(fixture.Plan.UnitPath));

            int servingPid = InstallFixture.ProcessId;
            int managedPid = servingPid + 1;
            if (platform == "windows" && Path.GetFileName(command[0]) == "powershell.exe")
            {
                Assert.Contains($".GetTask('{fixture.Plan.Label}')", command[^1], StringComparison.Ordinal);
                Assert.Contains(".GetInstances(0)", command[^1], StringComparison.Ordinal);
                queriedOwnership = true;
                return RunningWindowsTask(fixture.Plan, servingPid, managedPid, parentPid: managedPid + 1);
            }

            if (platform == "macos" && command.SequenceEqual(ServiceOwnership.LaunchdProcessQuery))
            {
                queriedOwnership = true;
                return new ServiceCommandResult(0, $"PID\tStatus\tLabel\n{servingPid}\t0\tunrelated.agent\n{managedPid}\t0\t{fixture.Plan.Label}\n");
            }

            if (platform == "linux" && command.SequenceEqual(fixture.Plan.StartupStatus))
            {
                queriedOwnership = true;
                return new ServiceCommandResult(0, $"ActiveState=active\nMainPID={managedPid}\nControlPID={servingPid}\n");
            }

            return fixture.RunningManager(command);
        }

        int code = fixture.Install(lifecycle, Manager, TimeSpan.FromMilliseconds(500));

        Assert.Equal(CommandContext.Failed, code);
        Assert.Empty(fixture.Output.ToString());
        Assert.True(healthChecks > 0);
        Assert.True(queriedOwnership);
    }

    [Fact]
    public void MacInstallFindsItsAgentInTheDocumentedLaunchctlList()
    {
        using var fixture = new InstallFixture("macos");
        int servingPid = InstallFixture.ProcessId;
        ServiceCommandResult Manager(IReadOnlyList<string> command)
        {
            if (command.SequenceEqual(fixture.Plan.Install[^1]))
                fixture.RunServiceAction(File.ReadAllText(fixture.Plan.UnitPath));

            if (command.SequenceEqual(LaunchctlList))
                return new ServiceCommandResult(0, $"PID\tStatus\tLabel\n-   0   other.agent\n{servingPid}  0\t {fixture.Plan.Label}\n");

            // The launchctl print diagnostics may change independently of list's documented columns.
            return new ServiceCommandResult(0, $"job {fixture.Plan.Label} has active process {servingPid}");
        }

        int code = fixture.Install(new DaemonLifecycle(fixture.Context, fixture.Healthy), Manager, TimeSpan.FromSeconds(1));

        Assert.True(code == CommandContext.Clean, fixture.Error.ToString());
        using JsonDocument result = JsonDocument.Parse(fixture.Output.ToString());
        Assert.Equal(servingPid, result.RootElement.GetProperty("processId").GetInt32());
    }

    [Theory]
    [InlineData(null, CommandContext.Clean)]
    [InlineData("engine only", CommandContext.Failed)]
    [InlineData("different registration", CommandContext.Failed)]
    [InlineData("reused engine PID", CommandContext.Failed)]
    public void WindowsInstallCorrelatesTheExecProcessWithTheExactRunningTask(string? mismatch, int expected)
    {
        const string checkout = "checkout 東京";
        using var fixture = new InstallFixture("windows", checkout);
        int servingPid = InstallFixture.ProcessId;
        int enginePid = servingPid + 1;
        bool queriedOwnership = false;
        ServiceCommandResult Manager(IReadOnlyList<string> command)
        {
            if (command.SequenceEqual(fixture.Plan.Install[^1]))
                fixture.RunServiceAction(File.ReadAllText(fixture.Plan.UnitPath));

            if (Path.GetFileName(command[0]) != "powershell.exe")
                return fixture.RunningManager(command);

            queriedOwnership = true;
            Assert.Contains($".GetTask('{fixture.Plan.Label}')", command[^1], StringComparison.Ordinal);
            Assert.Contains(".GetInstances(0)", command[^1], StringComparison.Ordinal);
            Assert.Contains("ToBase64String([Text.Encoding]::UTF8.GetBytes(", command[^1], StringComparison.Ordinal);
            Assert.Contains(checkout, File.ReadAllText(fixture.Plan.UnitPath), StringComparison.Ordinal);
            // The manager reports both observations rather than supplying a pre-verified PID.
            return mismatch switch
            {
                "engine only" => new ServiceCommandResult(0, $"EnginePID={servingPid}\n"),
                "different registration" => RunningWindowsTask(fixture.Plan, servingPid, enginePid, matchesRegistration: false),
                "reused engine PID" => RunningWindowsTask(fixture.Plan, servingPid, enginePid, parentCreatedAt: 3),
                _ => RunningWindowsTask(fixture.Plan, servingPid, enginePid),
            };
        }

        int code = fixture.Install(new DaemonLifecycle(fixture.Context, fixture.Healthy), Manager, TimeSpan.FromSeconds(1));

        Assert.True(queriedOwnership, fixture.Error.ToString());
        Assert.True(code == expected, fixture.Error.ToString());
        if (expected == CommandContext.Clean)
        {
            using JsonDocument result = JsonDocument.Parse(fixture.Output.ToString());
            Assert.Equal(servingPid, result.RootElement.GetProperty("processId").GetInt32());
        }
    }

    private static ServiceCommandResult RunningWindowsTask(ServicePlan plan, int processId, int enginePid,
        int? parentPid = null, bool matchesRegistration = true, long parentCreatedAt = 1)
    {
        XElement exec = XDocument.Load(plan.UnitPath).Descendants().Single(node => node.Name.LocalName == "Exec");
        string command = exec.Elements().Single(node => node.Name.LocalName == "Command").Value;
        string arguments = exec.Elements().Single(node => node.Name.LocalName == "Arguments").Value;
        byte[] evidence = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Path = "\\" + plan.Label,
            ActionPath = command,
            Arguments = matchesRegistration ? arguments : arguments + " --legacy",
            ParentCreatedAt = parentCreatedAt,
            Instances = new[] { new { Path = "\\" + plan.Label, InstanceGuid = Guid.NewGuid(), State = 4, EngineProcessId = enginePid } },
            Process = new
            {
                ProcessId = processId,
                ParentProcessId = parentPid ?? enginePid,
                CreatedAt = 2,
                ExecutablePath = command,
                CommandLine = $"\"{command}\" {arguments}",
            },
        });
        return new ServiceCommandResult(0, Convert.ToBase64String(evidence));
    }
}
