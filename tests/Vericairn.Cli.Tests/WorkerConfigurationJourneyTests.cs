// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Cli;
using Vericairn.Daemon;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;
using Vericairn.Runtime.Workers;
using Vericairn.Sdk;

namespace Vericairn.Cli.Tests;

/// <summary>The CLI and daemon load local configuration before dispatch to a qualified native-protocol stand-in.</summary>
[Collection("cli")]
public class WorkerConfigurationJourneyTests
{
    [Theory]
    [InlineData(false, "high")]
    [InlineData(true, "high")]
    [InlineData(false, "max")]
    [InlineData(true, "max")]
    public async Task WorkerLoadsLocalConfigurationBeforeDispatchToAQualifiedHarness(bool daemon, string effort)
    {
        _ = CliHarness.Run("--help");
        string scratch = CliHarness.TempDirectory("stock-worker");
        string root = Path.Combine(scratch, "estate");
        string user = Path.Combine(scratch, "user");
        string report = Path.Combine(scratch, "dispatch.json");
        Directory.CreateDirectory(user);
        using var home = new CliHarness.IsolatedHome(scratch);
        try
        {
            if (daemon) CliHarness.RequireDaemonTransport(tls: false);
            (string op, string agent, _, string assignment, string repository) = WorkerJourneyTests.Estate(root, scratch);
            // The unconfined stock launcher can send while holding a private workspace with uncovered history.
            // Qualify the stand-in's exact version as confined. Keep the shipped adapter's native probes and command line.
            var launcher = new ConfinedFixtureLauncher();
            var registry = new ProviderRegistry();
            Composition.Register(registry);
            registry.Register(launcher);
            await using DaemonHost? host = daemon
                ? await DaemonHost.StartAsync(root, loopback: false, cancellationToken: TestContext.Current.CancellationToken)
                : null;
            using EstateService? embedded = daemon ? null : EstateService.Open(root);
            EstateService service = host?.Service ?? embedded!;
            using VericairnClient? client = host is null ? null : new VericairnClient(host.Endpoint);
            IEstateApi api = client is null ? service : client;
            service.Providers = registry;
            service.WorkerOptions = new WorkerOptions
            {
                Environment = new Dictionary<string, string>(WorkerEnvironment.Current(), WorkerEnvironment.Names)
                {
                    ["HOME"] = user, ["USERPROFILE"] = user, ["CODEX_HOME"] = Path.Combine(user, "codex"),
                },
                Vericairn = [CliHarness.BuiltExecutable],
            };
            launcher.Qualify(service, op);
            CliHarness.Outcome Run(params string[] arguments) => CliHarness.RunWithApi(api, null, ["--estate", root, .. arguments]);
            string[] run = ["worker", "run", assignment, "--launcher", "codex", "--agent", agent, "--by", op, "--repository", repository,
                "--setting", "command=" + FakeHarness.Setting("native-codex", report)];
            CliHarness.Outcome missing = Run([.. run, "--execution", "model=model-a", "--execution", "effort=high"]);
            Assert.Equal(2, missing.Code);
            Assert.Contains("vericairn worker configure --launcher codex --model <model> --effort <effort>", missing.Err, StringComparison.Ordinal);
            Assert.False(File.Exists(report + ".probed"));
            Assert.Empty(Run("--json", "worker", "runs").Json.GetProperty("runs").EnumerateArray());

            Success(Run("worker", "configure", "--launcher", "codex", "--model", "model-a", "--effort", effort,
                "--allow-model", "model-a", "--allow-model", "model-b", "--allow-effort", effort));
            Assert.Equal(2, Run("worker", "configure", "--launcher", "codex", "--model", "model-a", "--effort", "unlimited").Code);
            JsonElement shown = Success(Run("--json", "worker", "configure", "--launcher", "codex")).Json;
            Assert.Equal("model-a", shown.GetProperty("model").GetString());
            Assert.Equal(effort, shown.GetProperty("effort").GetString());
            Assert.Equal(["model-a", "model-b"], shown.GetProperty("allowedModels").EnumerateArray().Select(v => v.GetString()));
            foreach (string choice in new[] { "model=model-c", "effort=low", "effort=unlimited", "destination=unapproved", "adapter=local-lossless" })
            {
                Assert.Equal(2, Run([.. run, "--execution", choice]).Code);
                Assert.False(File.Exists(report + ".probed"));
            }

            // A configured model never grants another server, even at the shipped baseline version.
            foreach (string server in new[] { "ambient", "codex-server" })
            {
                File.WriteAllText(report + ".behavior", JsonSerializer.Serialize(new { mcp = server }));
                Assert.Equal(2, Run(run).Code);
                Assert.False(File.Exists(report));
                Assert.Empty(Run("--json", "worker", "runs").Json.GetProperty("runs").EnumerateArray());
            }
            File.WriteAllText(report + ".behavior", JsonSerializer.Serialize(new { nativeTool = daemon ? "create_goal" : "list_mcp_resources" }));

            Success(Run([.. run, "--execution", "model=model-b"]));
            string[] arguments = JsonSerializer.Deserialize<string[]>(File.ReadAllText(report))!;
            Assert.Equal("model-b", arguments[Array.IndexOf(arguments, "--model") + 1]);
            Assert.Contains("model_reasoning_effort=\"" + effort + "\"", arguments);
            JsonElement recorded = Assert.Single(Success(Run("--json", "worker", "runs")).Json.GetProperty("runs").EnumerateArray());
            Assert.Equal("observed-success", recorded.GetProperty("status").GetString());
            Assert.Equal(effort, recorded.GetProperty("execution").GetProperty("requested").GetProperty("effort").GetString());
            Assert.Equal("baseline", recorded.GetProperty("execution").GetProperty("harnessAdmission").GetProperty("kind").GetString());
            Assert.Contains("qualified-codex", recorded.GetProperty("execution").GetProperty("environment").GetProperty("policy").GetString(), StringComparison.Ordinal);
            Assert.DoesNotContain(scratch, recorded.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories), f => Path.GetFileName(f) == "codex.json");
            Success(Run("estate", "check"));
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    private sealed class ConfinedFixtureLauncher : IAgentLauncher, IHarnessConfinementProbe
    {
        private const string Version = "0.159.0-alpha.12.1";
        private static readonly HarnessProbeEvidence Evidence = new(Version, HarnessQualificationType.ProbeNames
            .ToDictionary(probe => probe, _ => "sha256:" + new string('a', 64), StringComparer.Ordinal));
        private readonly IAgentLauncher native = new CodexLauncher();

        public string Launcher => native.Launcher;
        public string? Harness => native.Harness;
        public ProviderDescriptor Descriptor => native.Descriptor;
        public RunCapabilities ExecutionCapabilities => native.ExecutionCapabilities;
        public RunConfiguration? Configuration => native.Configuration;
        public bool? StandardToolsSend => native.StandardToolsSend;
        public IReadOnlyList<string> EnvironmentNames => native.EnvironmentNames;

        internal void Qualify(EstateService service, string principal)
        {
            string platform = HarnessConfinementProbe.Platform;
            var qualification = new JsonObject
            {
                ["launcher"] = Launcher, ["version"] = Version, ["status"] = "qualified", ["probes"] = JsonSerializer.SerializeToNode(Evidence.Digests),
            };
            qualification["confinement"] = HarnessConfinementRecord.Create(qualification, platform, HarnessConfinementRecord.Checks(platform)
                .ToDictionary(channel => channel, _ => "blocked", StringComparer.Ordinal));
            WriteOutcome written = service.NewRecord(new NewRecordRequest("harness-qualification", principal, JsonSerializer.SerializeToElement(qualification)));
            Assert.True(written.Ok, written.Problem?.Message);
        }

        public string? Verify(IReadOnlyDictionary<string, string> settings, IReadOnlyDictionary<string, string> environment) => native.Verify(settings, environment);
        public LaunchContext Prepare(LaunchContext context) => native.Prepare(context);
        public IReadOnlyList<string> Command(LaunchContext context) => native.Command(context);
        public RunPreflight Preflight(LaunchContext context)
        {
            RunPreflight observed = native.Preflight(context);
            return observed.HarnessVersion == Version ? observed with { Probes = Evidence } : observed;
        }
        public HarnessSignal? Read(string line) => native.Read(line);
        public HarnessExecution? ReadExecution(string line) => native.ReadExecution(line);
        public ConfinementProbeReport? ObserveConfinement(LaunchContext prepared, ConfinementProbeChallenge challenge) =>
            throw new InvalidOperationException("The stand-in supplies recorded confinement evidence.");
    }

    private static CliHarness.Outcome Success(CliHarness.Outcome outcome)
    {
        Assert.True(outcome.Code == 0, outcome.Out + outcome.Err);
        return outcome;
    }
}
