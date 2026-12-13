// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Daemon;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class RuntimeInstallReviewTests
{
    [Theory]
    [InlineData("different home")]
    [InlineData("different checkout")]
    [InlineData("different estate")]
    [InlineData("different process")]
    public void AStalePublicationDoesNotIdentifyAnUnrelatedDaemonAsTheOwner(string mismatch)
    {
        using var fixture = new InstallFixture();
        string root = mismatch == "different checkout" ? Path.Combine(fixture.Scratch, "other checkout") : fixture.Root;
        string home = mismatch == "different home" ? Path.Combine(fixture.Scratch, "other home") : fixture.Home;
        fixture.Publish(root, home);
        int registrationCalls = 0;

        int exit = fixture.Install(endpoint => fixture.Health(endpoint) with
        {
            Estate = mismatch == "different estate" ? Ulid.NewUlid().Value : fixture.EstateId,
            ProcessId = mismatch == "different process" ? endpoint.ProcessId + 1 : endpoint.ProcessId,
        }, _ =>
        {
            registrationCalls++;
            return new ServiceCommandResult(0);
        });

        Assert.Equal(CommandContext.Failed, exit);
        Assert.Equal(0, registrationCalls);
        Assert.False(File.Exists(fixture.Plan.UnitPath));
        Assert.DoesNotContain("already owns", fixture.Error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("macos", false)]
    [InlineData("macos", true)]
    [InlineData("linux", false)]
    [InlineData("linux", true)]
    [InlineData("windows", false)]
    [InlineData("windows", true)]
    public void UnansweredOrSupersededPreflightDoesNotRegister(string platform, bool replacePublication)
    {
        using var fixture = new InstallFixture(platform);
        using var running = fixture.StartService(fixture.Plan.UnitContent);
        int managerCalls = 0;

        int exit = fixture.Install(endpoint =>
        {
            if (!replacePublication)
                return null;

            DaemonEndpoint replacement = endpoint with { ProcessId = endpoint.ProcessId + 1 };
            DaemonHost.WriteEndpoint(DaemonHost.EndpointFilePath(fixture.Root), replacement, new DaemonOptions());
            return fixture.Health(replacement);
        }, _ =>
        {
            managerCalls++;
            return new ServiceCommandResult(0);
        });

        Assert.Equal(CommandContext.Failed, exit);
        Assert.Equal(0, managerCalls);
        Assert.False(File.Exists(fixture.Plan.UnitPath));
        Assert.Contains(replacePublication ? "changed during the check" : "is stale", fixture.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AStableUnansweredPublicationWithNoProcessPermitsRegistration()
    {
        using var fixture = new InstallFixture();
        fixture.Publish(fixture.Root, fixture.Home, processId: int.MaxValue);
        int managerCalls = 0;
        int exit = fixture.Install(_ => null, _ =>
        {
            managerCalls++;
            return new ServiceCommandResult(0);
        });

        Assert.Equal(CommandContext.Failed, exit);
        Assert.Equal(fixture.Plan.Install.Count + 1, managerCalls);
        Assert.True(File.Exists(fixture.Plan.UnitPath));
    }

    [Fact]
    public void ALocalOnlyCheckoutSharingTheLiveStoreReportsTheActualServingRoot()
    {
        using var fixture = new InstallFixture();
        string servingRoot = Path.Combine(fixture.Scratch, "serving checkout");
        fixture.SetManifest(node => node["profile"] = "local-only");
        fixture.Publish(servingRoot, fixture.Home);

        int exit = fixture.Install(endpoint => fixture.Health(endpoint) with { Profile = "local-only" },
            _ => throw new InvalidOperationException("The service manager must not run while this store is occupied."));

        Assert.Equal(CommandContext.Failed, exit);
        Assert.False(File.Exists(fixture.Plan.UnitPath));
        Assert.Contains("already owns", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains(servingRoot, fixture.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnOlderPublicationWithAnUnverifiedHomeDoesNotIdentifyAnOwner()
    {
        using var fixture = new InstallFixture();
        fixture.Publish(fixture.Root, home: null);

        int exit = fixture.Install(fixture.Health,
            _ => throw new InvalidOperationException("Registration requires a verified empty store."));

        Assert.Equal(CommandContext.Failed, exit);
        Assert.False(File.Exists(fixture.Plan.UnitPath));
        Assert.Contains("does not verify Vericairn home", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("runtime stop", fixture.Error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadinessRequiresTheEstateIdentityCapturedBeforeRegistration(bool replaceManifest)
    {
        using var fixture = new InstallFixture();
        string replacement = Ulid.NewUlid().Value;

        RuntimeInstallTests.ServiceAction? action = null;
        int healthCalls = 0;
        int exit;
        try
        {
            exit = fixture.Install(endpoint =>
            {
                healthCalls++;
                // When the checkout changes, the original host keeps serving its original estate and store.
                return fixture.Health(endpoint) with { Estate = replaceManifest ? fixture.EstateId : replacement };
            }, command =>
            {
                if (command.SequenceEqual(fixture.Plan.Install[^1]))
                {
                    action = fixture.StartService(File.ReadAllText(fixture.Plan.UnitPath));
                    if (replaceManifest)
                        fixture.SetManifest(node => node["estate"] = replacement);
                }

                return new ServiceCommandResult(0, $"ActiveState=active\nMainPID={Environment.ProcessId}\n");
            }, TimeSpan.FromMilliseconds(450));
        }
        finally
        {
            action?.Dispose();
        }

        Assert.True(healthCalls > 0);
        Assert.Equal(CommandContext.Failed, exit);
        Assert.Empty(fixture.Output.ToString());
        Assert.Contains(fixture.Plan.Label, fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("did not start serving", fixture.Error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("different estate")]
    [InlineData("different profile")]
    [InlineData("listener stopped")]
    public void ReadinessRechecksTheCheckoutAndHealthAfterTheOwnershipQuery(string change)
    {
        using var fixture = new InstallFixture();
        RuntimeInstallTests.ServiceAction? action = null;
        bool queriedOwnership = false;
        int exit;
        try
        {
            exit = fixture.Install(endpoint => change == "listener stopped" && queriedOwnership ? null : fixture.Health(endpoint), command =>
            {
                if (command.SequenceEqual(fixture.Plan.Install[^1]))
                    action = fixture.StartService(File.ReadAllText(fixture.Plan.UnitPath));

                if (command.SequenceEqual(fixture.Plan.StartupStatus) && !queriedOwnership)
                {
                    queriedOwnership = true;
                    if (change == "different estate")
                        fixture.SetManifest(node => node["estate"] = Ulid.NewUlid().Value);
                    if (change == "different profile")
                        fixture.SetManifest(node => node["profile"] = "local-only");
                }
                return new ServiceCommandResult(0, $"ActiveState=active\nMainPID={Environment.ProcessId}\n");
            }, TimeSpan.FromSeconds(1));
        }
        finally
        {
            action?.Dispose();
        }

        Assert.True(queriedOwnership);
        Assert.Equal(CommandContext.Failed, exit);
        Assert.Empty(fixture.Output.ToString());
        Assert.Contains("did not start serving", fixture.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ReadinessRejectsAChangedHealthStartMarkerAfterTheOwnershipQuery()
    {
        using var fixture = new InstallFixture();
        RuntimeInstallTests.ServiceAction? action = null;
        bool useReplacementStart = false;
        var observedStarts = new List<string>();
        int exit;
        try
        {
            exit = fixture.Install(endpoint =>
            {
                HealthResponse health = fixture.Health(endpoint);
                if (useReplacementStart)
                    health = health with { StartedAt = "2026-12-05T18:00:02Z" };

                observedStarts.Add(health.StartedAt);
                return health;
            }, command =>
            {
                if (command.SequenceEqual(fixture.Plan.Install[^1]))
                    action = fixture.StartService(File.ReadAllText(fixture.Plan.UnitPath));

                // Keep the host publication unchanged and change health across each ownership query, including retries.
                if (command.SequenceEqual(fixture.Plan.StartupStatus))
                    useReplacementStart = !useReplacementStart;

                return new ServiceCommandResult(0, $"ActiveState=active\nMainPID={Environment.ProcessId}\n");
            }, TimeSpan.FromSeconds(1));
        }
        finally
        {
            action?.Dispose();
        }

        Assert.True(observedStarts.Count >= 2);
        Assert.NotEqual(observedStarts[0], observedStarts[1]);
        Assert.Equal(CommandContext.Failed, exit);
        Assert.Empty(fixture.Output.ToString());
        Assert.Contains("did not start serving", fixture.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void RecoveryCommandsQuoteLiteralCheckoutPaths()
    {
        string checkout = OperatingSystem.IsWindows() ? "checkout 'with $HOME and `dollars`" : "checkout 'with $HOME and `dollars` and \"quotes\"";
        using var fixture = new InstallFixture(checkout: checkout);
        fixture.Publish(fixture.Root, fixture.Home);
        string rootArgument = OperatingSystem.IsWindows()
            ? fixture.Root.Replace("'", "''", StringComparison.Ordinal)
            : fixture.Root.Replace("'", "'\\''", StringComparison.Ordinal);

        Assert.Equal(CommandContext.Failed, fixture.Install(fixture.Health,
            _ => throw new InvalidOperationException("The service manager must not run while this store is occupied.")));
        Assert.Contains($"\n  vericairn --estate '{rootArgument}' runtime stop\n", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains($"\n  vericairn --estate '{rootArgument}' runtime install", fixture.Error.ToString(), StringComparison.Ordinal);

        File.Delete(DaemonHost.EndpointFilePath(fixture.Root));
        fixture.Error.GetStringBuilder().Clear();
        Assert.Equal(CommandContext.Failed, fixture.Install(_ => null, _ => new ServiceCommandResult(0)));
        Assert.Contains($"effective action names checkout '{fixture.Root}'", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("runtime uninstall", fixture.Error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("linux", "ExecMainStatus=73")]
    [InlineData("macos", "last exit code = 73")]
    [InlineData("windows", "Last Result: 73")]
    public void RejectedStartReportsManagerStatusAndHowToRemoveTheRetainedService(string platform, string status)
    {
        using var fixture = new InstallFixture(platform);
        var calls = new List<IReadOnlyList<string>>();
        int exit = fixture.Install(_ => null, command =>
        {
            calls.Add(command);
            if (command.SequenceEqual(fixture.Plan.StartupStatus))
                return new ServiceCommandResult(0, status);
            return command.SequenceEqual(fixture.Plan.Install[^1])
                ? new ServiceCommandResult(5, Error: "manager rejected start")
                : new ServiceCommandResult(0);
        });

        Assert.Equal(CommandContext.Failed, exit);
        Assert.Equal(fixture.Plan.Install.Count + 1, calls.Count);
        Assert.Equal(fixture.Plan.StartupStatus, calls[^1]);
        Assert.True(File.Exists(fixture.Plan.UnitPath));
        Assert.Empty(fixture.Output.ToString());
        Assert.Contains("manager rejected start", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains(status, fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("remains in place", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains(fixture.Plan.ServiceInvocation!, fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("only if its effective action names checkout", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("runtime uninstall", fixture.Error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedInstallRecoveryRequiresProofOfThePinnedRegistration(bool replaceManifest)
    {
        using var fixture = new InstallFixture();
        string otherRoot = CliHarness.Clone(fixture.Root, "second-checkout");
        ServicePlan other = ServiceInstaller.PlanForInstall("linux", otherRoot, fixture.EstateId, ["vericairn"], fixture.Scratch, fixture.Home, 1000);
        Assert.Equal(fixture.Plan.Label, other.Label);
        string replacement = Ulid.NewUlid().Value;
        var calls = new List<IReadOnlyList<string>>();
        RuntimeInstallTests.ServiceAction? action = null;
        int exit;
        try
        {
            if (!replaceManifest)
                action = RuntimeInstallTests.ServiceAction.Start(other, other.UnitContent, fixture.Scratch, TestContext.Current.CancellationToken);

            exit = fixture.Install(fixture.Health, command =>
            {
                calls.Add(command);
                if (replaceManifest && command.SequenceEqual(fixture.Plan.Install[^1]))
                {
                    action = fixture.StartService(File.ReadAllText(fixture.Plan.UnitPath));
                    fixture.SetManifest(node => node["estate"] = replacement);
                }

                return command.SequenceEqual(fixture.Plan.StartupStatus)
                    ? new ServiceCommandResult(0, $"ActiveState=active\nMainPID={Environment.ProcessId}\n") : new ServiceCommandResult(0);
            }, TimeSpan.FromMilliseconds(450));

            if (!replaceManifest)
                Assert.Equal(action!.Endpoint, DaemonHost.DiscoverServiceAt(DaemonHost.EndpointFilePath(otherRoot), other.ServiceInvocation!));
        }
        finally
        {
            action?.Dispose();
            CliHarness.Delete(otherRoot);
        }

        Assert.Equal(CommandContext.Failed, exit);
        string error = fixture.Error.ToString();
        Assert.Contains($"'{fixture.Plan.Label}.service'", error, StringComparison.Ordinal);
        Assert.Contains($"only if its effective action names checkout '{fixture.Root}', Vericairn home '{fixture.Home}' and service invocation '{fixture.Plan.ServiceInvocation}'",
            error, StringComparison.Ordinal);
        Assert.Contains($"'{fixture.Plan.UnitPath}' only after independently verifying", error, StringComparison.Ordinal);
        Assert.Contains("confirming a different registration does not use it", error, StringComparison.Ordinal);
        Assert.DoesNotContain(other.ServiceInvocation!, error, StringComparison.Ordinal);
        Assert.DoesNotContain("runtime uninstall", error, StringComparison.Ordinal);
        Assert.DoesNotContain(calls, command => fixture.Plan.Uninstall.Any(uninstall => command.SequenceEqual(uninstall)));
    }

    [Fact]
    public void AnOccupiedLoginServiceGetsUnregisterAndRetryInstructions()
    {
        using var fixture = new InstallFixture("macos");
        fixture.Publish(fixture.Root, fixture.Home, fixture.Plan.ServiceInvocation);
        Directory.CreateDirectory(Path.GetDirectoryName(fixture.Plan.UnitPath)!);
        File.WriteAllText(fixture.Plan.UnitPath, fixture.Plan.UnitContent);

        int exit = fixture.Install(fixture.Health, _ => throw new InvalidOperationException("Occupied preflight must not call launchctl."));

        Assert.Equal(CommandContext.Failed, exit);
        string diagnostic = fixture.Error.ToString();
        Assert.Contains("login-managed daemon", diagnostic, StringComparison.Ordinal);
        int removal = diagnostic.IndexOf("runtime uninstall", StringComparison.Ordinal);
        Assert.True(removal >= 0 && diagnostic.IndexOf("runtime install", StringComparison.Ordinal) > removal, diagnostic);
        Assert.Equal(fixture.Plan.UnitContent, File.ReadAllText(fixture.Plan.UnitPath));
    }

    [Fact]
    public void CancellationAfterTheStartRequestReportsTheRemainingRegistration()
    {
        using var fixture = new InstallFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        int exit = fixture.InstallWithCancellation(_ => null, command =>
        {
            if (command.SequenceEqual(fixture.Plan.Install[^1]))
                cancellation.Cancel();
            return new ServiceCommandResult(0);
        }, TimeSpan.FromSeconds(10), cancellation.Token);

        Assert.Equal(130, exit);
        Assert.True(File.Exists(fixture.Plan.UnitPath));
        Assert.Empty(fixture.Output.ToString());
        Assert.Contains(fixture.Plan.Label, fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("service may still start", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("runtime status", fixture.Error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnInFlightOwnershipQueryHonorsTheStartupDeadlineAndCancellation(bool cancel)
    {
        using var fixture = new InstallFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var releaseQuery = new ManualResetEventSlim();
        using var queryExited = new ManualResetEventSlim();
        RuntimeInstallTests.ServiceAction? action = null;
        var queryTime = new Stopwatch();
        TimeSpan untilExit;
        int statusQueries = 0;
        int exit;
        try
        {
            exit = fixture.InstallWithCancellation(fixture.Health, command =>
            {
                if (command.SequenceEqual(fixture.Plan.Install[^1]))
                    action = fixture.StartService(File.ReadAllText(fixture.Plan.UnitPath));

                if (command.SequenceEqual(fixture.Plan.StartupStatus) && Interlocked.Increment(ref statusQueries) == 1)
                {
                    queryTime.Start();
                    try
                    {
                        if (cancel)
                            cancellation.Cancel();
                        releaseQuery.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                    }
                    finally
                    {
                        queryExited.Set();
                    }
                }
                return new ServiceCommandResult(0, $"ActiveState=active\nMainPID={Environment.ProcessId}\n");
            }, cancel ? TimeSpan.FromSeconds(10) : TimeSpan.FromMilliseconds(500), cancellation.Token);
            untilExit = queryTime.Elapsed;
        }
        finally
        {
            releaseQuery.Set();
            if (queryTime.IsRunning)
                Assert.True(queryExited.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            action?.Dispose();
        }

        Assert.True(queryTime.IsRunning);
        Assert.True(untilExit < TimeSpan.FromSeconds(3), $"Ownership query delayed exit by {untilExit}.");
        Assert.Equal(cancel ? 130 : CommandContext.Failed, exit);
        Assert.Empty(fixture.Output.ToString());
        Assert.Contains(cancel ? "service may still start" : "did not start serving", fixture.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void CancellingAManagerQueryInterruptsTheSubprocessWait()
    {
        IReadOnlyList<string> command = OperatingSystem.IsWindows()
            ? [Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                "-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 5"]
            : ["/bin/sleep", "5"];
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(500));
        var elapsed = Stopwatch.StartNew();

        Assert.ThrowsAny<OperationCanceledException>(() => ServiceInstaller.Execute(command, cancellation.Token));
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(3), $"Subprocess cancellation took {elapsed.Elapsed}.");
    }

    private sealed class InstallFixture : IDisposable
    {
        private const string StartedAt = "2026-12-05T18:00:01Z";
        internal const int ProcessId = 12345;
        private readonly TestEstate estate = new();
        private readonly CliHarness.IsolatedHome isolatedHome;

        internal InstallFixture(string platform = "linux", string? checkout = null)
        {
            Scratch = CliHarness.TempDirectory("runtime-install-review");
            isolatedHome = new CliHarness.IsolatedHome(Scratch);
            Root = checkout is null ? estate.Root : Path.Combine(Scratch, checkout);
            if (checkout is not null)
            {
                string manifest = Path.Combine(Root, EstateLayout.ManifestPath);
                Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
                File.Copy(Path.Combine(estate.Root, EstateLayout.ManifestPath), manifest);
            }
            Home = VericairnHome.Path();
            Plan = ServiceInstaller.PlanForInstall(platform, Root, estate.Estate.Id, ["vericairn"], Scratch, Home, 1000)
                with { UnitPath = Path.Combine(Scratch, "service-definition") };
        }

        internal RuntimeInstallTests.ServiceAction StartService(string definition) =>
            RuntimeInstallTests.ServiceAction.Start(Plan, definition, Scratch, TestContext.Current.CancellationToken);

        internal string EstateId => estate.Estate.Id;
        internal string Root { get; }
        internal string Scratch { get; }
        internal string Home { get; }
        internal ServicePlan Plan { get; }
        internal StringWriter Output { get; } = new();
        internal StringWriter Error { get; } = new();

        internal void Publish(string root, string? home, string? invocation = null, int processId = ProcessId)
        {
            string file = DaemonHost.EndpointFilePath(Root);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(new
            {
                kind = OperatingSystem.IsWindows() ? "pipe" : "unix",
                address = "fixture-endpoint",
                processId,
                startedAt = StartedAt,
                root,
                api = ApiVersion.Current,
                vericairnHome = home,
                serviceInvocation = invocation,
            }));
        }

        internal HealthResponse Health(DaemonEndpoint endpoint) =>
            new(ApiVersion.Current, "0.9.6", EstateId, endpoint.Root, "repository-synced", estate.RecordFormat, StartedAt, endpoint.ProcessId);

        internal void SetManifest(Action<JsonObject> change)
        {
            string path = Path.Combine(Root, EstateLayout.ManifestPath);
            var node = JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
            change(node);
            File.WriteAllBytes(path, Vericairn.Records.Canonical.CanonicalJson.SerializePrettyUtf8(JsonSerializer.SerializeToElement(node)));
        }

        internal int Install(Func<DaemonEndpoint, HealthResponse?> probe, Func<IReadOnlyList<string>, ServiceCommandResult> manager,
            TimeSpan? wait = null) => InstallWithCancellation(probe, manager, wait, TestContext.Current.CancellationToken);

        internal int InstallWithCancellation(Func<DaemonEndpoint, HealthResponse?> probe, Func<IReadOnlyList<string>, ServiceCommandResult> manager,
            TimeSpan? wait, CancellationToken cancellationToken)
        {
            var context = new CommandContext(Output, Error, cancellationToken);
            var lifecycle = new DaemonLifecycle(context, probe);
            var root = new VericairnCommand(context);
            var runtime = new Command("runtime");
            runtime.Subcommands.Add(new RuntimeInstallCommand(context, (selected, planOnly, json) =>
                context.Invoke(() => lifecycle.RuntimeInstall(selected, planOnly, json, Plan, manager, wait ?? TimeSpan.Zero))));
            root.Subcommands.Add(runtime);
            return root.Parse(["--estate", Root, "runtime", "install", "--json"]).Invoke();
        }

        public void Dispose()
        {
            isolatedHome.Dispose();
            Output.Dispose();
            Error.Dispose();
            estate.Dispose();
            CliHarness.Delete(Scratch);
        }
    }
}
