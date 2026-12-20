// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text.Json;
using Vericairn.Cli;
using Vericairn.Mcp;
using Vericairn.Protocol;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class OperatorRecordCommandTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RefusedOperatorActionPreflightReportsEachRecordFinding(bool finish)
    {
        CliHarness.EnsureHome();
        return OperatorRecordTests.AcceptanceFixture.RunAsync((estate, api, request) =>
        {
            string[] paths =
            [
                estate.Add("work-order", estate.OperatorId, "{}").ExpectedPath,
                estate.Add("work-order", estate.OperatorId, "{}").ExpectedPath,
            ];
            string source = Path.GetTempFileName();
            try
            {
                File.WriteAllText(source, request.Body.GetRawText());
                string[] command = finish
                    ? ["operator", "unfinished", "--finish", "--by", request.By]
                    : ["operator", "record", request.Type, "--by", request.By, "--body", source, "--subject", request.Subject!];
                CliHarness.Outcome Run(params string[] options) =>
                    CliHarness.RunWithApi(api, null, ["--estate", estate.Root, .. options, .. command]);
                CliHarness.Outcome json = Run("--json");
                Assert.Equal(CommandContext.HasErrors, json.Code);
                var problem = Assert.IsType<Problem>(json.Json.GetProperty("problem").Deserialize<Problem>(ProtocolJson.Options));
                Assert.All(paths, path => Assert.Contains(problem.Findings,
                    finding => finding.Location.StartsWith(path + "#body.", StringComparison.Ordinal)));
                CliHarness.Outcome text = Run();
                Assert.Equal(json.Code, text.Code);
                Assert.All(problem.Findings, finding => Assert.Contains(
                    $"{finding.Severity.ToUpperInvariant()} {finding.Code} {finding.Location}: {finding.Message}", text.Out, StringComparison.Ordinal));
                Assert.Empty(estate.Load().OfType("acceptance"));
            }
            finally { File.Delete(source); }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void RecordIsAnAdditionalCommandClassWithExplicitAuthorAndBody()
    {
        RootCommand root = CliApp.Build(cancellationToken: TestContext.Current.CancellationToken);
        Command family = root.Subcommands.Single(c => c.Name == "operator");
        Command record = Assert.IsType<OperatorRecordCommand>(family.Subcommands.Single(c => c.Name == "record"));
        Assert.Contains("commit it with its generated register members", record.Description, StringComparison.Ordinal);
        Assert.Contains(family.Subcommands, c => c is OperatorListCommand);
        Assert.NotEmpty(root.Parse(["operator", "record", "acceptance"]).Errors);
        Assert.All(record.Options.Where(o => o.Name is "--by" or "--body"), o => Assert.True(o.Required));
        Assert.DoesNotContain(record.Options, o => o.Name.Contains("key", StringComparison.Ordinal) || o.Name.Contains("token", StringComparison.Ordinal));
    }

    [Fact]
    public void TheShownOneStepCommandAcceptsTheSameBodyFromAFileAndReportsItsRefusalAsJson()
    {
        string root = CliHarness.TempDirectory("operator-record-estate");
        string scratch = CliHarness.TempDirectory("operator-record-input");
        try
        {
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Operator records.", "--operator-name", "Operator", "--organization", "Example", "--commit", "0123456789abcdef0123456789abcdef01234567").Json.GetProperty("operator").GetString()!;
            CliHarness.Ok("--estate", root, "--json", "records", "new", "ask", "--by", op, "--body", CliHarness.WriteJson(scratch, "ask.json",
                $$"""{"to":"{{op}}","question":"Proceed?","recommendation":"Review.","consequence":"Work waits.","state":"open"}"""));
            CliHarness.Outcome listed = CliHarness.Ok("--estate", root, "--json", "operator", "list");
            string[] args = listed.Json.GetProperty("items")[0].GetProperty("commands")[0].GetProperty("oneStep").GetProperty("arguments").EnumerateArray().Select(a => a.GetString()!).ToArray();
            Assert.Empty(CliApp.Build(cancellationToken: TestContext.Current.CancellationToken).Parse(args).Errors);
            int body = Array.IndexOf(args, "--body");
            Assert.Equal("-", args[body + 1]);
            // The in-process harness supplies standard input through the equivalent file option.
            args[body + 1] = CliHarness.WriteJson(scratch, "body.json", "{}");
            CliHarness.Outcome refused = CliHarness.Run(["--estate", root, "--json", .. args]);
            Assert.Equal(1, refused.Code);
            Assert.False(refused.Json.GetProperty("ok").GetBoolean());
            Assert.Contains("own admitted signing device", refused.Json.GetProperty("message").GetString()!, StringComparison.Ordinal);
            Assert.Contains("operator record decision", refused.Json.GetProperty("nextStep").GetString()!, StringComparison.Ordinal);
            using EstateService service = EstateService.Open(root);
            Assert.Empty(service.Session.Load().OfType("decision"));
            Assert.DoesNotContain(new ToolRegistry(service, op).All, t => t.Name.StartsWith("operator_", StringComparison.Ordinal));
        }
        finally { CliHarness.Delete(root); CliHarness.Delete(scratch); }
    }
}
