// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class ForegroundStopCommandTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AnInterruptKeepsTheStopResponseEvenWhenTheFollowEndsOnThatRead(bool goalStep, bool noRow)
    {
        CliHarness.EnsureHome();
        using var estate = new TestEstate(2);
        using EstateService service = EstateService.Open(estate.Root);
        string id = estate.OperatorId;
        var started = new RunResponse(id, "dispatched", "The run is dispatched.", true, Workspace: "fixture workspace");
        FindingDto[] findings =
        [
            new("error", "portability.absolute-path", "records/operation/settlement.json", "The settlement contains a machine path."),
            new("error", "portability.absolute-path", "records/ask/review.json", "The review contains a machine path."),
        ];
        var retained = new FindingDto("warning", "worker.audit", "records/ask/audit.json", "The earlier audit is incomplete.");
        var problem = new Problem("unresolved", "The settlement batch could not be recorded.", findings);
        JsonElement cap = JsonSerializer.SerializeToElement(new { wallMinutes = 5 });
        var row = new RunRow(id, id, "generic", estate.BuilderId, null, null, started.Workspace, "known-failure",
            cap, null, cap, null, null, false, true)
        {
            SettlementProblem = problem with { Findings = [findings[0], retained] },
        };
        FindingDto[] expected = noRow ? findings : [.. findings, retained];

        foreach (bool json in new[] { true, false })
        {
            IEstateApi api = DispatchProxy.Create<IEstateApi, InterruptingApi>();
            var stub = (InterruptingApi)api;
            using var output = new StringWriter();
            using var error = new StringWriter();
            var context = new CommandContext(output, error) { BorrowedApi = api };
            stub.Target = service;
            stub.Started = started;
            stub.Stop = new(id, "requested", problem.Message, true, new("2026-12-01T00:00:00Z", id), problem);
            stub.Rows = new(noRow ? [] : [row], []);
            // Drive the same handler as Ctrl+C, during the terminal row read, without a platform signal or a race against the poll.
            stub.Interrupt = () =>
            {
                var boundary = (ClientBoundary)typeof(CommandContext).GetField("boundary", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(context)!;
                boundary.Interrupt();
                boundary.Interrupt();
            };

            int code = context.Invoke(() => goalStep
                ? new GoalOperations(context).GoalStep(estate.Root, new(id, id, null, [], null, null, null, false), json)
                : new WorkerOperations(context).WorkerRun(estate.Root,
                    new(id, "generic", estate.BuilderId, id, id, null, null, null, null, [], false), json), json);

            Assert.Equal(CommandContext.HasErrors, code);
            Assert.Equal(1, stub.StopRequests);
            if (json)
            {
                using JsonDocument document = JsonDocument.Parse(output.ToString());
                JsonElement report = document.RootElement;
                if (goalStep)
                {
                    Assert.Equal(id, report.GetProperty("step").GetProperty("goal").GetString());
                    JsonElement settled = report.GetProperty("settled");
                    if (noRow) Assert.Equal(JsonValueKind.Null, settled.ValueKind);
                    else report = settled;
                }
                if (!noRow) Assert.Equal("known-failure", report.GetProperty("status").GetString());
                Problem actual = report.GetProperty("settlementProblem").Deserialize<Problem>(ProtocolJson.Options)!;
                Assert.Equal(problem.Code, actual.Code);
                Assert.Equal(problem.Message, actual.Message);
                Assert.Equal(expected, actual.Findings);
            }
            else
            {
                foreach (FindingDto finding in expected)
                {
                    string line = $"{finding.Severity.ToUpperInvariant()} {finding.Code} {finding.Location}: {finding.Message}";
                    Assert.Single(output.ToString().Split('\n'), text => text.Contains(line, StringComparison.Ordinal));
                }
            }
        }
    }

    [Fact]
    public void WorkerRunsReportsAllFindingsFromARefusedStartupWithdrawal()
    {
        CliHarness.EnsureHome();
        using RunAttentionFixture fixture = RunAttentionFixture.WithUnwithdrawableWarnings();
        using EstateService service = EstateService.Open(fixture.Estate.Root);

        string[] command = ["--estate", fixture.Estate.Root, "worker", "runs"];
        CliHarness.Outcome json = CliHarness.RunWithApi(service, null, [.. command, "--json"]);
        Assert.Equal(CommandContext.Clean, json.Code);
        RunRow row = Assert.Single(json.Json.Deserialize<RunsResponse>(ProtocolJson.Options)!.Runs);
        Assert.Equal("known-failure", row.Status);
        Assert.Contains(row.Signals!, signal => signal.Summary.Contains("could not be withdrawn", StringComparison.Ordinal));
        Problem problem = Assert.IsType<Problem>(row.SettlementProblem);
        Assert.Equal("rejected", problem.Code);
        Assert.Equal(2, problem.Findings.Count);
        Assert.Equal(2, problem.Findings.Select(finding => finding.Location).Distinct(StringComparer.Ordinal).Count());
        Assert.All(problem.Findings, finding =>
        {
            Assert.Equal("portability.absolute-path", finding.Code);
            Assert.StartsWith("records/ask/", finding.Location, StringComparison.Ordinal);
            Assert.Equal("Machine-specific absolute path. Use repository-relative paths or placeholders.", finding.Message);
        });

        CliHarness.Outcome human = CliHarness.RunWithApi(service, null, command);
        Assert.Equal(CommandContext.Clean, human.Code);
        foreach (FindingDto finding in problem.Findings)
            Assert.Contains($"ERROR {finding.Code} {finding.Location}: {finding.Message}", human.Out, StringComparison.Ordinal);
        Assert.All(fixture.Estate.Load().Current("ask"), ask => Assert.Equal("open", EstateModel.BodyString(ask, "state")));
    }

    public class InterruptingApi : DispatchProxy
    {
        public IEstateApi Target { get; set; } = null!;
        public RunResponse Started { get; set; } = null!;
        public RunStopResponse Stop { get; set; } = null!;
        public RunsResponse Rows { get; set; } = null!;
        public Action Interrupt { get; set; } = null!;
        public int StopRequests { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
        {
            nameof(IEstateApi.Runs) => Read(),
            nameof(IEstateApi.RunsAsync) => Task.FromResult(Read()),
            nameof(IEstateApi.RunStart) => Started,
            nameof(IEstateApi.RunStartAsync) => Task.FromResult(Started),
            nameof(IEstateApi.RunStopAsync) => Task.FromResult(RequestStop((RunStopRequest)args![1]!)),
            nameof(IEstateApi.GoalStep) => new GoalStepResponse((string)args![0]!, "run", Started.Message, true, Run: Started),
            nameof(IEstateApi.GoalStepAsync) => Task.FromResult(new GoalStepResponse((string)args![0]!, "run", Started.Message, true, Run: Started)),
            _ => targetMethod.Invoke(Target, args),
        };

        private RunsResponse Read()
        {
            Interrupt();
            return Rows;
        }

        private RunStopResponse RequestStop(RunStopRequest request)
        {
            Assert.Equal("interrupted at the command line", request.Reason);
            StopRequests++;
            return Stop;
        }
    }
}
