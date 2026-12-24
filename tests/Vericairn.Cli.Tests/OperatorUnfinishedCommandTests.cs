// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Reflection;
using Vericairn.Cli;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class OperatorUnfinishedCommandTests
{
    private static readonly string ActionIdentity = "operator-record:" + new string('a', 64);

    public OperatorUnfinishedCommandTests() => _ = CliHarness.BuiltExecutable;

    [Fact]
    public void UnfinishedIsAReadByDefaultAndFinishingNamesItsOperator()
    {
        RootCommand root = CliApp.Build(cancellationToken: TestContext.Current.CancellationToken);
        Command unfinished = Assert.IsType<OperatorUnfinishedCommand>(root.Subcommands.Single(c => c.Name == "operator").Subcommands.Single(c => c.Name == "unfinished"));
        Assert.Equal(["--finish", "--cancel", "--expected", "--by", "--wait-seconds"], unfinished.Options.Select(o => o.Name));
        Assert.Empty(root.Parse(["operator", "unfinished"]).Errors);
        Assert.Empty(root.Parse(["operator", "unfinished", "--finish", "--by", "operator", "--wait-seconds", "0"]).Errors);
    }

    [Fact]
    public void AnEstateWithoutAnUnfinishedActionSaysSoAndFinishingNeedsAnOperator()
    {
        using var estate = new TestEstate(3);
        int before = estate.Load().Records.Count;
        CliHarness.Outcome human = CliHarness.Run("--estate", estate.Root, "operator", "unfinished");
        Assert.Equal(0, human.Code);
        Assert.Contains("no unfinished operator action", human.Out, StringComparison.Ordinal);
        CliHarness.Outcome json = CliHarness.Run("--estate", estate.Root, "--json", "operator", "unfinished");
        Assert.Equal(0, json.Code);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, json.Json.GetProperty("action").ValueKind);
        Assert.NotEqual(0, CliHarness.Run("--estate", estate.Root, "operator", "unfinished", "--finish").Code);
        Assert.NotEqual(0, CliHarness.Run("--estate", estate.Root, "operator", "unfinished", "--by", estate.OperatorId).Code);
        Assert.Equal(before, estate.Load().Records.Count);
    }

    [Fact]
    public void AnUnfinishedActionShowsItsRecordPullRequestStageAndNextStep()
    {
        using var estate = new TestEstate(3);
        var action = new OperatorUnfinishedAction(ActionIdentity, "01M6D638WDQ105MT8421CKRK9G", "acceptance", "release:01M6D63QHMCEVJEKPQJ9YRYB24:sha256:" + new string('e', 64),
            estate.OperatorId, new("records/acceptance/2026-11/01M6D638WDQ105MT8421CKRK9G.json", "01M6D638WDQ105MT8421CKRK9G", "sha256:" + new string('f', 64)),
            "operator/01M6D638WDQ105MT8421CKRK9G", new string('a', 40), "merged", "508", new("records/operation/2026-11/merge.json", "01M6D68SA0392CSA439DGJ2XGH", "sha256:" + new string('1', 64)),
            new string('b', 40), "failed", null, null, true, "acceptance 01M6D638WDQ105MT8421CKRK9G, merged in pull request 508", "Rerun the failed target run, then finish it.");
        using EstateService service = EstateService.Open(estate.Root);
        IEstateApi api = DispatchProxy.Create<IEstateApi, FixedUnfinishedApi>();
        ((FixedUnfinishedApi)api).Target = service;
        ((FixedUnfinishedApi)api).Response = new(action);
        CliHarness.Outcome human = CliHarness.RunWithApi(api, null, ["--estate", estate.Root, "operator", "unfinished"]);
        Assert.Equal(0, human.Code);
        foreach (string expected in new[] { "Unfinished: acceptance 01M6D638WDQ105MT8421CKRK9G", "Action identity: " + ActionIdentity, "Pull request: 508", "target checks: failed", "Stage: merged", "Rerun the failed target run" })
            Assert.Contains(expected, human.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void FinishingShowsTheRecoveredAuditAndAsk()
    {
        using var estate = new TestEstate(3);
        using EstateService service = EstateService.Open(estate.Root);
        IEstateApi api = DispatchProxy.Create<IEstateApi, FixedUnfinishedApi>();
        var runtime = (FixedUnfinishedApi)api;
        runtime.Target = service;
        var audit = new RecordWritten("records/operation/2026-11/audit.json", "01M6D638WDQ105MT8421CKRK9G", "sha256:" + new string('a', 64));
        var ask = new RecordWritten("records/ask/2026-11/ask.json", "01M6D63QHMCEVJEKPQJ9YRYB24", "sha256:" + new string('b', 64));
        runtime.Disposition = new(ActionIdentity, "completed", "Finished from the recorded merge.", true, "Review the audit.",
            Change: new("change-merge", "observed-success", "The merge and its audit are recorded.", true, CheckStatus: "passed")
            {
                Audit = audit,
                AuditAsk = ask,
            });
        CliHarness.Outcome result = CliHarness.RunWithApi(api, null, "--estate", estate.Root, "operator", "unfinished", "--finish", "--by", estate.OperatorId);
        Assert.Equal(0, result.Code);
        Assert.Contains($"Target audit: {audit.Id} at {audit.Hash}", result.Out, StringComparison.Ordinal);
        Assert.Contains($"Target audit ask: {ask.Id} at {ask.Hash}", result.Out, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("canceled")]
    [InlineData("abandoned")]
    public void CancelSendsTheReasonAndExactIdentityAndReportsTheRuntimeDisposition(string status)
    {
        using var estate = new TestEstate(3);
        using EstateService service = EstateService.Open(estate.Root);
        IEstateApi api = DispatchProxy.Create<IEstateApi, FixedUnfinishedApi>();
        var runtime = (FixedUnfinishedApi)api;
        runtime.Target = service;
        runtime.Disposition = new(ActionIdentity, status, "The action was " + status + ".", true, "Start the next operator action.");
        const string reason = "The underlying decision changed.";

        CliHarness.Outcome outcome = CliHarness.RunWithApi(api, null, "--estate", estate.Root, "--json", "operator", "unfinished",
            "--cancel", reason, "--expected", ActionIdentity, "--by", estate.OperatorId);

        Assert.Equal(0, outcome.Code);
        Assert.Equal(new OperatorAbandonRequest(estate.OperatorId, ActionIdentity, reason), Assert.Single(runtime.AbandonRequests));
        Assert.Equal(status, outcome.Json.GetProperty("status").GetString());
        Assert.Equal(ActionIdentity, outcome.Json.GetProperty("identity").GetString());
    }

    [Fact]
    public void CancelRequiresTheReasonExactActionAndOperatorAndCannotAlsoFinish()
    {
        using var estate = new TestEstate(3);
        using EstateService service = EstateService.Open(estate.Root);
        IEstateApi api = DispatchProxy.Create<IEstateApi, FixedUnfinishedApi>();
        var runtime = (FixedUnfinishedApi)api;
        runtime.Target = service;
        (string[] Options, string Diagnostic)[] invalid =
        [
            (["--cancel", "unclear", "--by", estate.OperatorId], "--cancel requires --expected"),
            (["--cancel", "unclear", "--expected", ActionIdentity], "--cancel requires --by"),
            (["--cancel", "   ", "--expected", ActionIdentity, "--by", estate.OperatorId], "--cancel requires a reason"),
            (["--finish", "--cancel", "unclear", "--expected", ActionIdentity, "--by", estate.OperatorId], "Choose one of --finish or --cancel"),
            (["--expected", ActionIdentity], "Use --expected with --cancel"),
            (["--cancel", "unclear", "--expected", ActionIdentity, "--by", estate.OperatorId, "--wait-seconds", "0"], "Use --wait-seconds with --finish"),
        ];
        foreach ((string[] options, string diagnostic) in invalid)
        {
            CliHarness.Outcome outcome = CliHarness.RunWithApi(api, null, ["--estate", estate.Root, "operator", "unfinished", .. options]);
            Assert.Equal(2, outcome.Code);
            Assert.Contains(diagnostic, outcome.Err, StringComparison.Ordinal);
        }
        Assert.Empty(runtime.AbandonRequests);
    }

    [Fact]
    public void CancelWithAnUnknownOutcomeDirectsTheOperatorToReadCurrentState()
    {
        using var estate = new TestEstate(3);
        using EstateService service = EstateService.Open(estate.Root);
        IEstateApi api = DispatchProxy.Create<IEstateApi, FixedUnfinishedApi>();
        var runtime = (FixedUnfinishedApi)api;
        runtime.Target = service;
        runtime.AbandonFailure = new TimeoutException();

        CliHarness.Outcome outcome = CliHarness.RunWithApi(api, null, "--estate", estate.Root, "operator", "unfinished",
            "--cancel", "The underlying decision changed.", "--expected", ActionIdentity, "--by", estate.OperatorId);

        Assert.Equal(2, outcome.Code);
        Assert.Single(runtime.AbandonRequests);
        Assert.Contains("before it received the cancellation outcome", outcome.Out, StringComparison.Ordinal);
        Assert.Contains("Run vericairn operator unfinished to check this clone's current state.", outcome.Out, StringComparison.Ordinal);
    }

    public class FixedUnfinishedApi : DispatchProxy
    {
        public IEstateApi Target { get; set; } = null!;
        public OperatorUnfinishedResponse Response { get; set; } = new(null);
        public OperatorRecordResponse Disposition { get; set; } = null!;
        public Exception? AbandonFailure { get; set; }
        public List<OperatorAbandonRequest> AbandonRequests { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
        {
            nameof(IEstateApi.OperatorUnfinished) => Response,
            nameof(IEstateApi.OperatorUnfinishedAsync) => Task.FromResult(Response),
            nameof(IEstateApi.OperatorFinish) => Disposition,
            nameof(IEstateApi.OperatorFinishAsync) => Task.FromResult(Disposition),
            nameof(IEstateApi.OperatorAbandonAsync) => Abandon((OperatorAbandonRequest)args![0]!),
            _ => targetMethod.Invoke(Target, args),
        };

        private Task<OperatorRecordResponse> Abandon(OperatorAbandonRequest request)
        {
            AbandonRequests.Add(request);
            return AbandonFailure is null ? Task.FromResult(Disposition) : Task.FromException<OperatorRecordResponse>(AbandonFailure);
        }
    }
}
