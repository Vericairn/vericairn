// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using Vericairn.Cli;
using Vericairn.Daemon;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Records.Updates;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;
using Vericairn.Runtime.Workers;
using Vericairn.Sdk;

namespace Vericairn.Cli.Tests;

/// <summary>Stock composition, built binaries and native-protocol stand-ins, with ordinary user configuration in HOME.</summary>
[Collection("cli")]
public class WorkspaceRootJourneyTests
{
    [Theory]
    [InlineData(false, "codex")]
    [InlineData(true, "codex")]
    [InlineData(false, "claude-code")]
    [InlineData(true, "claude-code")]
    public async Task AStockNativeRunStillChecksExposureWhenTheWorkspaceRootMovesOutsideTheUsersHome(bool daemon, string launcher)
    {
        if (daemon) CliHarness.RequireDaemonTransport(tls: false);
        await using var journey = new Journey(launcher);
        await journey.Configure();
        await using DaemonHost? host = daemon
            ? await DaemonHost.StartAsync(journey.Root, loopback: false, cancellationToken: TestContext.Current.CancellationToken)
            : null;
        using EstateService? embedded = daemon ? null : EstateService.Open(journey.Root);
        EstateService service = host?.Service ?? embedded!;
        using VericairnClient? client = host is null ? null : new VericairnClient(host.Endpoint);
        IEstateApi api = client is null ? service : client;

        // Use the shipped providers with an isolated in-process home so the custody check cannot query a real native store.
        var providers = new ProviderRegistry();
        Composition.Register(providers);
        service.Providers = providers;
        service.WorkerOptions = new WorkerOptions { Environment = journey.WorkerVariables };
        AssertExposureRefusal(journey.Run(api, native: true));

        CliHarness.Outcome invalid = await journey.Binary("worker", "configure", "--workspaces", Path.Combine(journey.User, "workspaces"));
        Assert.Equal(2, invalid.Code);
        Assert.Contains(".codex", invalid.Err, StringComparison.Ordinal);
        Assert.Contains(".claude", invalid.Err, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(journey.User, "workspaces")));
        Success(await journey.Binary("worker", "configure", "--workspaces", journey.Workspaces));
        Assert.Equal(Path.Combine(journey.CanonicalScratch, "workspaces"), Success(await journey.Binary("--json", "worker", "configure")).Json.GetProperty("root").GetString());

        AssertExposureRefusal(journey.Run(api, native: true));
        Assert.False(File.Exists(journey.Report));
        Assert.False(File.Exists(journey.Report + ".probed"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(journey.Workspaces));
        Assert.Empty(Success(await journey.Binary("--json", "worker", "runs")).Json.GetProperty("runs").EnumerateArray());
        AssertNoRecordedPaths(journey);
        Success(await journey.Binary("estate", "check"));

        static void AssertExposureRefusal(CliHarness.Outcome refused)
        {
            Assert.Equal(2, refused.Code);
            Assert.Contains("reads outside text and can send outward", refused.Err, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWorkspaceRootChangedBetweenIntentAndDispatchRefusesWithoutCharging(bool daemon)
    {
        if (daemon) CliHarness.RequireDaemonTransport(tls: false);
        await using var journey = new Journey("codex");
        Success(await journey.Binary("worker", "configure", "--workspaces", journey.Workspaces));
        await using DaemonHost? host = daemon
            ? await DaemonHost.StartAsync(journey.Root, loopback: false, cancellationToken: TestContext.Current.CancellationToken)
            : null;
        using EstateService? embedded = daemon ? null : EstateService.Open(journey.Root);
        EstateService service = host?.Service ?? embedded!;
        var providers = new ProviderRegistry();
        Composition.Register(providers);
        var launcher = new ReportedLauncher(providers.Launcher("codex")!)
        {
            BeforeCommand = () =>
            {
                string intent = Assert.Single(Directory.EnumerateFiles(Path.Combine(journey.Root, "records", "operation"), "*.json", SearchOption.AllDirectories));
                using JsonDocument record = JsonDocument.Parse(File.ReadAllBytes(intent));
                Assert.Equal("not-started", record.RootElement.GetProperty("body").GetProperty("status").GetString());
                Assert.Single(Directory.EnumerateDirectories(journey.Workspaces, ".git", SearchOption.AllDirectories));
                new WorkerConfigurationStore().WriteWorkspaceRoot(Path.Combine(journey.Scratch, "changed"));
            },
        };
        providers.Register(launcher);
        service.Providers = providers;
        service.WorkerOptions = new WorkerOptions { Environment = journey.WorkerVariables };
        using VericairnClient? client = host is null ? null : new VericairnClient(host.Endpoint);
        IEstateApi api = client is null ? service : client;

        CliHarness.Outcome refused = journey.Run(api);

        Assert.Equal(2, refused.Code);
        Assert.Contains("workspace root changed", refused.Err, StringComparison.Ordinal);
        Assert.All(FakeHarness.Reports(journey.Report),
            row => Assert.DoesNotContain("exec", row["arguments"]!.AsArray().Select(a => a!.GetValue<string>())));
        JsonElement settled = Assert.Single(Success(await journey.Binary("--json", "worker", "runs")).Json.GetProperty("runs").EnumerateArray());
        Assert.Equal("known-failure", settled.GetProperty("status").GetString());
        Assert.All(settled.GetProperty("charged").EnumerateObject(), unit => Assert.Equal(0, unit.Value.GetDecimal()));
        Assert.Equal(0, settled.GetProperty("usage").GetProperty("wallMinutes").GetInt64());
        AssertNoRecordedPaths(journey);
    }

    private static void AssertNoRecordedPaths(Journey journey)
    {
        foreach (string record in Directory.EnumerateFiles(Path.Combine(journey.Root, "records"), "*.json", SearchOption.AllDirectories))
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(record));
            Check(document.RootElement);
        }
        void Check(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.String)
            {
                Assert.DoesNotContain(journey.Scratch, value.GetString()!, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(journey.CanonicalScratch, value.GetString()!, StringComparison.OrdinalIgnoreCase);
            }
            else if (value.ValueKind == JsonValueKind.Object)
                foreach (JsonProperty property in value.EnumerateObject()) Check(property.Value);
            else if (value.ValueKind == JsonValueKind.Array)
                foreach (JsonElement item in value.EnumerateArray()) Check(item);
        }
    }

    internal sealed class Journey : IAsyncDisposable
    {
        private readonly string? previousHome;
        private readonly string launcher;
        private readonly string[] run;

        public Journey(string launcher)
        {
            _ = CliHarness.Run("--help");
            this.launcher = launcher;
            Scratch = CliHarness.TempDirectory("workspace-root");
            Root = Path.Combine(Scratch, "estate");
            User = Path.Combine(Scratch, "user");
            Home = Path.Combine(User, ".vericairn");
            Workspaces = Path.Combine(Scratch, "workspaces");
            Report = Path.Combine(Scratch, "dispatch.json");
            Directory.CreateDirectory(Path.Combine(User, ".claude"));
            Directory.CreateDirectory(Path.Combine(User, ".codex"));
            File.WriteAllText(Path.Combine(User, ".claude", "settings.json"), "{}");
            File.WriteAllText(Path.Combine(User, ".claude", ".credentials.json"), "{\"claudeAiOauth\":{\"subscriptionType\":\"pro\"}}");
            File.WriteAllText(Path.Combine(User, ".codex", "config.toml"), "# ordinary user configuration\n");
            previousHome = Environment.GetEnvironmentVariable(VericairnHome.EnvironmentVariable);
            Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, Home);
            new ReleaseUpdateStore(Home).Configure(false);
            (string op, string agent, _, string assignment, string repository) = WorkerJourneyTests.Estate(Root, Scratch);
            CanonicalScratch = Path.GetDirectoryName(Path.GetFullPath(Git(Clone, "rev-parse", "--show-toplevel")))!;
            run = ["worker", "run", assignment, "--launcher", launcher, "--agent", agent, "--by", op, "--repository", repository,
                "--setting", "command=" + FakeHarness.Setting(launcher == "codex" ? "native-codex" : "native-claude", Report)];
        }

        public string Scratch { get; }
        public string CanonicalScratch { get; }
        public string Root { get; }
        public string User { get; }
        public string Home { get; }
        public string Workspaces { get; }
        public string Report { get; }
        public string Clone => Path.Combine(Scratch, "widget");
        public IReadOnlyDictionary<string, string> WorkerVariables => new Dictionary<string, string>(WorkerEnvironment.Current(), WorkerEnvironment.Names)
        {
            ["HOME"] = User, ["USERPROFILE"] = User, ["CODEX_HOME"] = Path.Combine(User, ".codex"), ["CLAUDE_CONFIG_DIR"] = Path.Combine(User, ".claude"),
        };

        public async Task Configure() => Success(await Binary("worker", "configure", "--launcher", launcher, "--model", "model-a", "--effort", "high"));

        public CliHarness.Outcome Run(IEstateApi api, bool native = false) => CliHarness.RunWithApi(api, null,
            ["--estate", Root, .. run[..^2], "--setting", native ? run[^1] : "command=" + FakeHarness.Setting(launcher, Report)]);

        public async Task<CliHarness.Outcome> Binary(params string[] arguments)
        {
            var info = new ProcessStartInfo(CliHarness.BuiltExecutable)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (string argument in new[] { "--estate", Root }.Concat(arguments)) info.ArgumentList.Add(argument);
            info.Environment[VericairnHome.EnvironmentVariable] = Home;
            info.Environment["HOME"] = User;
            info.Environment["USERPROFILE"] = User;
            info.Environment["CODEX_HOME"] = Path.Combine(User, ".codex");
            info.Environment["CLAUDE_CONFIG_DIR"] = Path.Combine(User, ".claude");
            using Process process = Process.Start(info)!;
            Task<string> output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            Task<string> error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            try
            {
                await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                return new(process.ExitCode, await output, await error);
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }

        public ValueTask DisposeAsync()
        {
            Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, previousHome);
            CliHarness.Delete(Scratch);
            return ValueTask.CompletedTask;
        }
    }

    private static string Git(string directory, params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = directory };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        using Process process = Process.Start(info)!;
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(TestTiming.HangTimeoutMilliseconds), "The fixture process did not exit.");
        Assert.True(process.ExitCode == 0, error);
        return output.Trim();
    }

    internal static CliHarness.Outcome Success(CliHarness.Outcome outcome)
    {
        Assert.True(outcome.Code == 0, outcome.Out + outcome.Err);
        return outcome;
    }
}
