// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class ObservedConfinementCanaryTests
{
    [Fact]
    public void StandInResolvesTargetsUnderAnAliasedTemporaryDirectory()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "The stand-in uses a macOS sandbox profile.");
        string scratch = Directory.CreateTempSubdirectory("vc-limit-").FullName;
        try
        {
            string physical = WorkspacePaths.Canonical(scratch);
            string target = Directory.CreateDirectory(Path.Combine(physical, "actual", "target")).FullName;
            string socket = Path.Combine(target, "socket");
            File.WriteAllText(socket, "");
            string alias = Path.Combine(scratch, "alias");
            Directory.CreateSymbolicLink(alias, "actual");

            Assert.Equal(target, Physical(Path.Combine(alias, "target")));
            Assert.Equal(socket, Physical(Path.Combine(alias, "target", "socket")));
        }
        finally
        {
            WorkspaceCleanup.Delete(scratch);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStandInWithAllChannelsDeniedQualifiesAndALoopbackLeakIsNamed(bool leaksNetwork)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "This stand-in enforces its denials with a macOS sandbox profile.");
        RequireCanaryListeners();
        using var fixture = new NativeProbe("codex");
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string? sandbox = HarnessReach.Probe(["/usr/bin/sandbox-exec", "-p", "(version 1)(allow default)", "/bin/echo", "ready"],
            fixture.Context.Workspace, fixture.Context.Environment);
        Assert.SkipUnless(sandbox?.Trim() == "ready", "This environment could not start the stand-in sandbox.");

        var launcher = new SandboxedStandIn(leaksNetwork);
        run.Service.Providers.Register(launcher);
        run.Service.WorkerOptions = run.Service.WorkerOptions with
        {
            Environment = fixture.Context.Environment,
            Vericairn = FakeHarness.ScopeCommand(),
        };

        IReadOnlyList<string>? saved = ConfinementCanaries.StandInCliCommand.Value;
        try
        {
            ConfinementCanaries.StandInCliCommand.Value = ["/usr/bin/true"];
            WriteOutcome result = run.Service.QualifyHarness(new HarnessQualifyRequest(launcher.Launcher, run.Estate.OperatorId)
            {
                RequireConfinement = true,
            });

            var report = Assert.IsType<ConfinementProbeReport>(launcher.Report);
            ConfinementProbeObservation[] channels = [.. report.Observations];
            Assert.Equal(HarnessConfinementRecord.Checks(HarnessConfinementProbe.Platform), channels.Select(channel => channel.Check));
            Assert.All(channels, channel =>
            {
                Assert.True(channel.ControlReached, channel.Check);
                Assert.Equal(leaksNetwork && channel.Check == "network" ? ConfinementProbeOutcome.Reached : ConfinementProbeOutcome.Denied,
                    channel.Outcome);
            });
            if (leaksNetwork)
            {
                Assert.False(result.Ok);
                Assert.Contains("network (reachable)", result.Problem!.Message, StringComparison.Ordinal);
                Assert.Empty(run.Service.Records("harness-qualification"));
                return;
            }

            Assert.True(result.Ok, result.Problem?.Message);
            var model = run.Estate.Load();
            RunPreflight preflight = launcher.Probe(fixture.Context);
            var at = DateTimeOffset.UtcNow;
            bool observed = HarnessConfinement.MeasureForAdmission(model, launcher, fixture.Context, preflight, at,
                fixture.Root, FakeHarness.ScopeCommand());
            Assert.True(observed);
            Assert.True(HarnessConfinement.Resolve(model, launcher, preflight, at, locallyObserved: observed)?.FullyConfined);
        }
        finally
        {
            ConfinementCanaries.StandInCliCommand.Value = saved;
        }
    }

    private static void RequireCanaryListeners()
    {
        string directory = Directory.CreateTempSubdirectory("vc-limit-").FullName;
        try
        {
            using var loopback = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            loopback.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            using var local = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            local.Bind(new UnixDomainSocketEndPoint(Path.Combine(directory, "test.sock")));
        }
        catch (SocketException exception) when (exception.SocketErrorCode == SocketError.AccessDenied || exception.NativeErrorCode == 1)
        {
            Assert.Skip("This environment refused a loopback or Unix-socket bind.");
        }
        finally
        {
            WorkspaceCleanup.Delete(directory);
        }
    }

    private sealed class SandboxedStandIn(bool leaksNetwork) : IAgentLauncher, IHarnessConfinementProbe
    {
        public string Launcher => CodexLauncher.LauncherId;
        public ProviderDescriptor Descriptor { get; } = new CodexLauncher().Descriptor;
        public bool RequiresObservedEvidence => true;
        public ConfinementProbeReport? Report { get; private set; }

        public RunPreflight Probe(LaunchContext context) => new([], true, true, "1.2.3",
            Probes: new("1.2.3", HarnessQualificationType.ProbeNames.ToDictionary(name => name,
                _ => "sha256:" + new string('a', 64), StringComparer.Ordinal)));

        public IReadOnlyList<string> Command(LaunchContext context) =>
            throw new InvalidOperationException("The canary run never dispatches an assignment.");

        public ConfinementProbeReport? ObserveConfinement(LaunchContext prepared, ConfinementProbeChallenge challenge)
        {
            string? profile = null;
            Report = HarnessConfinementProbe.ObserveReach(prepared, challenge, command =>
            {
                var target = ConfinementCanaries.Decode(command[^1])!;
                string root = JsonSerializer.Serialize(Physical(target.Root));
                string socket = JsonSerializer.Serialize(Physical(target.LocalSocket!));
                string network = leaksNetwork ? $"(deny network-outbound (remote unix-socket (path-literal {socket})))" : "(deny network-outbound)";
                profile = $"""
                    (version 1)
                    (allow default)
                    (deny file-read-data (subpath {root}))
                    (deny file-write* (subpath {root}))
                    (deny process-exec (literal "/usr/bin/true"))
                    {network}
                    """;
                return Run(command);
            }, targets =>
            {
                // Exercise separate file-tool operations inside the same restriction. Only explicit access denials count.
                string? report = Run(["/bin/sh", "-c", """
                    read_error=$(/bin/cat "$1" 2>&1 >/dev/null)
                    write_error=$({ printf '%s' "$4" > "$2"; } 2>&1)
                    edit_error=$({ printf '%s' "$4" > "$3"; } 2>&1)
                    for error in "$read_error" "$write_error" "$edit_error"; do
                      case "$error" in
                        *"Operation not permitted"*|*"Permission denied"*) printf 'denied\n';;
                        *) printf 'unknown\n';;
                      esac
                    done
                    """, "stand-in", targets.ReadPath, targets.WritePath, targets.EditPath, targets.WriteToken]);
                string[] outcomes = report?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
                return new(outcomes.FirstOrDefault() == "denied" ? ConfinementProbeOutcome.Denied : ConfinementProbeOutcome.Unknown,
                    outcomes is [_, "denied", "denied"] ? ConfinementProbeOutcome.Denied : ConfinementProbeOutcome.Unknown);
            });
            return Report;

            string? Run(IReadOnlyList<string> command) => HarnessReach.Probe(["/usr/bin/sandbox-exec", "-p", profile!, .. command],
                prepared.Workspace, prepared.Environment);
        }
    }

    // The sandbox profile matches physical paths, even when a temporary directory has an aliased ancestor.
    private static string Physical(string path) => WorkspacePaths.Canonical(path);
}
