// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Daemon;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Types;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;
using Vericairn.Runtime.Workers;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public class HarnessQualificationTests
{
    [Fact]
    public void QualifyCommandExplainsExactLocalProbesAndHumanAuthority()
    {
        CliHarness.Outcome result = CliHarness.Run("worker", "qualify", "--help");
        Assert.Equal(0, result.Code);
        foreach (string word in new[] { "--launcher", "--by", "--confinement", "human", "exact", "probe", "Remote" })
            Assert.Contains(word, result.Out, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("codex")]
    [InlineData("claude-code")]
    public Task QualifyRunsTheNewerStandInThroughTheCliSdkAndDaemon(string launcher) => Qualify(launcher, throughDaemon: true);

    [Theory]
    [InlineData("codex")]
    [InlineData("claude-code")]
    public Task EmbeddedQualificationUsesStandInsAndReportsTheDiagnostic(string launcher) => Qualify(launcher, throughDaemon: false);

    private static async Task Qualify(string launcher, bool throughDaemon)
    {
        string root = CliHarness.TempDirectory("qualification-estate");
        string scratch = CliHarness.TempDirectory("qualification-scratch");
        try
        {
            CliHarness.Outcome initialized = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Qualification journey.",
                "--operator-name", "Operator", "--organization", "Example", "--commit", "0123456789abcdef0123456789abcdef01234567");
            string op = initialized.Json.GetProperty("operator").GetString()!;
            string device = CliHarness.Ok("--estate", root, "--json", "devices", "create", "--principal", op, "--name", "Qualifier", "--custody", "file").Id;
            CliHarness.Ok("--estate", root, "devices", "admit", device, "--by", op, "--note", "Admit the operator.");
            IAgentLauncher native = launcher == "codex" ? new CodexLauncher() : new ClaudeCodeLauncher();
            string login = Directory.CreateDirectory(Path.Combine(scratch, "login")).FullName;
            string user = Directory.CreateDirectory(Path.Combine(scratch, "user")).FullName;
            string report = Path.Combine(scratch, "dispatch.jsonl");
            File.WriteAllText(Path.Combine(login, "auth.json"), "synthetic-login");
            File.WriteAllText(Path.Combine(login, ".credentials.json"), "{\"claudeAiOauth\":{\"subscriptionType\":\"pro\"}}");
            File.WriteAllText(report + ".behavior", JsonSerializer.Serialize(new { version = launcher == "codex" ? "codex-cli 0.160.0" : "2.1.297 (Claude Code)" }));
            var environment = WorkerEnvironment.Build(WorkerEnvironment.Current(), native.EnvironmentNames);
            environment["HOME"] = user;
            environment["USERPROFILE"] = user;
            environment[launcher == "codex" ? "CODEX_HOME" : "CLAUDE_CONFIG_DIR"] = login;
            if (throughDaemon) CliHarness.RequireDaemonTransport(tls: false);
            await using DaemonHost? host = throughDaemon
                ? await DaemonHost.StartAsync(root, loopback: false, cancellationToken: TestContext.Current.CancellationToken)
                : null;
            using EstateService? embedded = host is null ? EstateService.Open(root) : null;
            EstateService service = host?.Service ?? embedded!;
            service.Providers.Register(native);
            service.WorkerOptions = new WorkerOptions
            {
                Environment = environment,
                Vericairn = FakeHarness.ScopeCommand(),
                UseStandInCustodies = true,
            };
            string[] args = ["--estate", root, "--json", "worker", "qualify", "--launcher", launcher, "--by", op,
                "--setting", "command=" + FakeHarness.Setting(launcher == "codex" ? "native-codex" : "native-claude", report)];
            CliHarness.Outcome qualified = host is null ? CliHarness.RunWithApi(service, null, args) : CliHarness.Ok(args);
            Assert.True(qualified.Code == 0, qualified.Err);
            Assert.Contains(HarnessConfinementRecord.DiagnosticLimitation, qualified.Err, StringComparison.Ordinal);
            CliHarness.Outcome confinement = host is null
                ? CliHarness.RunWithApi(service, null, [.. args, "--confinement"])
                : CliHarness.Run([.. args, "--confinement"]);
            Assert.NotEqual(0, confinement.Code);
            Assert.Contains(HarnessConfinementRecord.DiagnosticLimitation, confinement.Err, StringComparison.Ordinal);
            RecordResponse record = service.Record(qualified.Id)!;
            Assert.Equal("harness-qualification", record.Type);
            Assert.Contains(launcher == "codex" ? "0.160.0" : "2.1.297", record.Envelope.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain(scratch, record.Envelope.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain("synthetic-login", record.Envelope.GetRawText(), StringComparison.Ordinal);
            Assert.False(File.Exists(report));
            Assert.Equal(0, service.Check().Errors);
            Assert.Contains(HarnessConfinementRecord.DiagnosticLimitation, service.Status().Text, StringComparison.Ordinal);
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }
    }
}
