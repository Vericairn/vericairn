// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Vericairn.Adapters.Git;
using Vericairn.Cli;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;
using Vericairn.Sdk;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class ChangesCommandTests
{
    private static readonly string[] Actions = ["audit", "guard", "merge", "observe", "open", "push", "scan"];

    [Fact]
    public void ObserveHelpDisclosesTheRemoteStatusWrite()
    {
        RootCommand root = CliApp.Build(cancellationToken: TestContext.Current.CancellationToken);
        Command changes = root.Subcommands.Single(command => command.Name == "changes");
        Command observe = changes.Subcommands.Single(command => command.Name == "observe");

        Assert.Contains("set the checked-push commit status on the host", observe.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void TheWorkspaceGuardRefusesWithoutOpeningAnEstate()
    {
        CliHarness.Outcome result = CliHarness.Run("--estate", "no-estate", "--json", "changes", "guard",
            "--workspace", "--", "origin", "https://example.invalid/repository.git");
        Assert.Equal(1, result.Code);
        Assert.Equal("guard.workspace", result.Json.GetProperty("problem").GetProperty("code").GetString());
    }

    [Fact]
    public void TheCloneGuardFailsClosedWhenTheEstateCannotBeOpened()
    {
        CliHarness.Outcome result = CliHarness.RunWithInput("", "--estate", "no-estate", "changes", "guard",
            "--repository", "resource", "--", "origin", "https://example.invalid/repository.git");
        Assert.Equal(1, result.Code);
        Assert.Contains("guard.unavailable", result.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void AGuardJudgmentPastItsDeadlineRefusesThePush()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var context = new CommandContext(output, error);
        int finished = 0;
        int result;
        try
        {
            result = ChangesGuardCommand.Judge(context, json: false, TimeSpan.FromMilliseconds(30), _ =>
            {
                SpinWait.SpinUntil(() => Volatile.Read(ref finished) == 1, TimeSpan.FromSeconds(2));
                return [];
            });
        }
        finally { Volatile.Write(ref finished, 1); }
        Assert.Equal(1, result);
        Assert.Contains("guard.unavailable", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("before its deadline", CliHarness.Unfold(error.ToString()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("push", "--branch")]
    [InlineData("open", "--branch")]
    [InlineData("merge", "--pull-request")]
    public void MutationsRequireAnExplicitHeadProductAndActor(string action, string selection)
    {
        RootCommand root = CliApp.Build(cancellationToken: TestContext.Current.CancellationToken);
        Command changes = root.Subcommands.Single(c => c.Name == "changes");
        Command command = changes.Subcommands.Single(c => c.Name == action);
        var required = new Dictionary<string, string>
        {
            ["--head"] = "commit", ["--product"] = "product", ["--by"] = "operator", [selection] = "selection",
        };
        string[] commandLine = action == "open" ? ["changes", action, "--title", "Change", "--body", "Review it."] : ["changes", action];
        foreach (string option in required.Keys)
        {
            string[] missingOne = [.. commandLine, .. required.Where(pair => pair.Key != option).SelectMany(pair => new[] { pair.Key, pair.Value })];
            Assert.NotEmpty(root.Parse(missingOne).Errors);
        }
        Assert.Empty(root.Parse([.. commandLine, .. required.SelectMany(pair => new[] { pair.Key, pair.Value })]).Errors);
        Assert.Contains(command.Options, o => o.Name == "--reconciliation" && !o.Required);
    }

    [Theory]
    [InlineData("push", "--branch", "work/change")]
    [InlineData("open", "--branch", "work/change")]
    [InlineData("merge", "--pull-request", "1")]
    public void RepositoryIsAnOptionalKeyAndOnlyPushAcceptsAWorktree(string action, string name, string value)
    {
        RootCommand root = CliApp.Build(cancellationToken: TestContext.Current.CancellationToken);
        Command command = root.Subcommands.Single(c => c.Name == "changes").Subcommands.Single(c => c.Name == action);
        Option<string?> repository = Assert.IsType<Option<string?>>(command.Options.Single(o => o.Name == "--repository"));
        Assert.False(repository.Required);
        string[] required = ["changes", action, "--product", "product", name, value, "--head", "commit", "--by", "operator"];
        if (action == "open") required = [.. required, "--title", "Change", "--body", "Review it."];
        Assert.Empty(root.Parse(required).Errors);
        ParseResult selected = root.Parse([.. required, "--repository", "tools"]);
        Assert.Empty(selected.Errors);
        Assert.Equal("tools", selected.GetValue(repository));
        ParseResult worktree = root.Parse([.. required, "--worktree", "linked"]);
        if (action == "push") Assert.Empty(worktree.Errors);
        else Assert.NotEmpty(worktree.Errors);
    }

    [Fact]
    public void HistoryScanRequiresAnExplicitProductPrincipalAndHistoryFlag()
    {
        RootCommand root = CliApp.Build(cancellationToken: TestContext.Current.CancellationToken);
        Command scan = root.Subcommands.Single(c => c.Name == "changes").Subcommands.Single(c => c.Name == "scan");
        Option<string?> repository = Assert.IsType<Option<string?>>(scan.Options.Single(o => o.Name == "--repository"));
        Assert.False(repository.Required);
        Assert.DoesNotContain(scan.Options, option => option.Name is "--worktree" or "--branch" or "--head");

        Assert.NotEmpty(root.Parse(["changes", "scan", "--product", "product", "--by", "operator"]).Errors);
        Assert.NotEmpty(root.Parse(["changes", "scan", "--history", "false", "--product", "product", "--by", "operator"]).Errors);
        Assert.NotEmpty(root.Parse(["changes", "scan", "--history", "--by", "operator"]).Errors);
        Assert.NotEmpty(root.Parse(["changes", "scan", "--history", "--product", "product"]).Errors);
        ParseResult selected = root.Parse(["changes", "scan", "--history", "--product", "product", "--by", "operator", "--repository", "tools"]);
        Assert.Empty(selected.Errors);
        Assert.Equal("tools", selected.GetValue(repository));
    }

    [Fact]
    public void HistoryScanAcceptsARepositoryRecordIdWithoutAProduct()
    {
        RootCommand root = CliApp.Build(cancellationToken: TestContext.Current.CancellationToken);
        ParseResult parsed = root.Parse(["changes", "scan", "--history", "--repository", "repository-record", "--by", "operator"]);
        Assert.Empty(parsed.Errors);

        parsed = root.Parse(["changes", "scan", "--history", "--by", "operator"]);
        Assert.Contains(parsed.Errors, error => error.Message.Contains("repository resource ID", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HistoryScanPrintsEachFindingLocationAndRule(bool json)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var context = new CommandContext(output, error);
        var location = new HistoryScanFinding(new string('a', 40), "file name", "scanner-rule");
        var response = new ChangeResponse("scan", "known-failure", "Review the findings.", false) { HistoryFindings = [location] };

        Assert.Equal(CommandContext.HasErrors, ChangesOutput.Write(context, response, json));

        Assert.Empty(error.ToString());
        if (json)
        {
            using JsonDocument result = JsonDocument.Parse(output.ToString());
            JsonElement finding = Assert.Single(result.RootElement.GetProperty("historyFindings").EnumerateArray());
            Assert.Equal(location, finding.Deserialize<HistoryScanFinding>(ProtocolJson.Options));
        }
        else
        {
            string answer = CliHarness.Unfold(output.ToString());
            Assert.Contains(location.ObjectId, answer, StringComparison.Ordinal);
            Assert.Contains(location.Kind, answer, StringComparison.Ordinal);
            Assert.Contains(location.Rule, answer, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ObservationKeepsTheOriginalIdentityAndMakesOperatorReconciliationExplicit()
    {
        RootCommand root = CliApp.Build(cancellationToken: TestContext.Current.CancellationToken);
        Command changes = root.Subcommands.Single(c => c.Name == "changes");
        Assert.Equal(Actions, changes.Subcommands.Select(c => c.Name).Order());
        Command observe = changes.Subcommands.Single(c => c.Name == "observe");
        Assert.True(observe.Options.Single(o => o.Name == "--operation").Required);
        Assert.True(observe.Options.Single(o => o.Name == "--by").Required);
        Assert.False(observe.Options.Single(o => o.Name == "--cancel").Required);
        Option<bool> resume = Assert.IsType<Option<bool>>(observe.Options.Single(o => o.Name == "--resume"));
        Assert.Contains("stopped opening or merge", resume.Description, StringComparison.Ordinal);
        Assert.Contains("Standalone pushes stay held", resume.Description, StringComparison.Ordinal);
        ParseResult parsed = root.Parse(["changes", "observe", "--operation", "recorded-intent", "--by", "operator", "--resume"]);
        Assert.Empty(parsed.Errors);
        Assert.True(parsed.GetValue(resume));
        Assert.DoesNotContain(observe.Options, o => o.Name is "--product" or "--head" or "--provider");
    }

    [Fact]
    public void AuditPassesTheDeclarationAndOperatorBaselineAndPrintsItsReceipts()
    {
        using var estate = new TestEstate(3);
        string baseline = new('a', 40);
        var auditRequest = new ChangesAuditRequest("product", "operator") { Repository = "code", From = baseline };
        var receipt = new RecordWritten("records/operation/audit.json", "audit-receipt", "sha256:" + new string('a', 64));
        var ask = new RecordWritten("records/ask/attention.json", "audit-ask", "sha256:" + new string('b', 64));
        using var api = new VericairnClient(new HttpClient(new AuditTransport(new(ApiVersion.Current, "0.9.7", estate.Estate.Id, estate.Root, "test", 3, estate.Estate.At, 0), auditRequest,
            new("audit", "observed-success", "One discrepancy.", true, Observation: receipt, Ask: ask)))
            { BaseAddress = new Uri("http://localhost/") });

        CliHarness.Outcome result = CliHarness.RunWithApi(api, null, "--estate", estate.Root, "--json", "changes", "audit", "--product", "product",
            "--repository", "code", "--by", "operator", "--from", baseline);

        Assert.Equal(0, result.Code);
        Assert.Equal(receipt.Id, result.Json.GetProperty("observation").GetProperty("id").GetString());
        Assert.Equal(ask.Id, result.Json.GetProperty("ask").GetProperty("id").GetString());
    }

    private sealed class AuditTransport(HealthResponse health, ChangesAuditRequest expected, ChangeResponse response) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/health") return new(HttpStatusCode.OK) { Content = JsonContent.Create(health, options: ProtocolJson.Options) };
            if (path == "/v1/presence/prompts") return new(HttpStatusCode.NotFound);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v1/changes/audit", path);
            Assert.Equal(expected, await request.Content!.ReadFromJsonAsync<ChangesAuditRequest>(ProtocolJson.Options, cancellationToken));
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(response, options: ProtocolJson.Options) };
        }
    }

    [Fact]
    public void PushHelpDescribesRenderAndHold()
    {
        RootCommand root = CliApp.Build(cancellationToken: TestContext.Current.CancellationToken);
        Command push = root.Subcommands.Single(c => c.Name == "changes").Subcommands.Single(c => c.Name == "push");
        Assert.Contains("Render and hold", push.Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("guard", "one completed changes scan --history on record before its first push",
        "What that scan finds does not hold a later push, unless the pushed branch has a finding that the target does not have.")]
    [InlineData("scan", "one completed scan before its first push, whatever it finds", "public in the records only after a passing scan")]
    public void HelpSaysWhatAPublicRepositoryNeedsBeforeItsFirstPush(string name, string rule, string rest)
    {
        RootCommand root = CliApp.Build(cancellationToken: TestContext.Current.CancellationToken);
        Command command = root.Subcommands.Single(c => c.Name == "changes").Subcommands.Single(c => c.Name == name);
        Assert.Contains(rule, command.Description, StringComparison.Ordinal);
        Assert.Contains(rest, command.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void GuardHelpSaysWhatTheSecretScanReads()
    {
        RootCommand root = CliApp.Build(cancellationToken: TestContext.Current.CancellationToken);
        Command guard = root.Subcommands.Single(c => c.Name == "changes").Subcommands.Single(c => c.Name == "guard");
        Assert.Contains("the added lines and each commit's message, author and committer", guard.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void EmbeddedRecoveryUsesTheRecordedOperationWithoutRepeatingItsPins()
    {
        CliHarness.EnsureHome();
        using var fixture = new StoppedChangeFixture(signedBuilder: true, requestPending: true);
        using EstateService runtime = EstateService.Open(fixture.Service.Root);
        runtime.HostsEmbedded = true;
        runtime.Providers = fixture.Service.Providers;
        using WritePresenceSigner signer = fixture.DesktopSigner(runtime);

        CliHarness.Outcome recovered = CliHarness.RunWithApi(runtime, null, "--estate", runtime.Root, "--embedded", "--json",
            "changes", "push", "--recover", fixture.Operation.Id, "--by", fixture.Resume.By);

        Assert.Equal(1, recovered.Code);
        Assert.Equal("not-started", recovered.Json.GetProperty("status").GetString());
        Assert.Equal(fixture.Operation.Id, recovered.Json.GetProperty("operation").GetProperty("id").GetString());
        RecordEnvelope request = Assert.Single(runtime.Session.Load().About(fixture.Operation.Id, "operator-request"));
        Assert.Equal(fixture.Operation.Reference, request.Subject);
        Assert.Equal(fixture.Resume.By, request.By);
        Assert.Equal(fixture.Push.By, EstateModel.BodyString(request, "askedBy"));
        Assert.Equal(0, fixture.Pushes);
    }

    [Fact]
    public void StandaloneCliReportsMissingPolicyBeforePreparingTheCheckout()
    {
        CliHarness.EnsureHome();
        using var estate = new TestEstate(3);
        string repository = estate.Add("resource", estate.OperatorId,
            """{"kind":"repository","name":"Widget","role":"Source","location":{"github":"Example/widget"},"visibility":"private"}""").Id;
        string product = estate.Add("product", estate.OperatorId, $$"""
            {"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
             "changes":{"provider":"memory-pull-requests","repository":"{{repository}}","target":"main","requiredChecks":[]} }
            """).Id;
        ContextJourneyTests.Git(estate.Root, "init", "--initial-branch=main");
        RepositoryClones.Register(estate.Estate.Id, repository, estate.Root);
        using EstateService service = EstateService.Open(estate.Root);
        service.HostsEmbedded = true;
        service.Providers = new() { PushAdapter = new GitPushAdapter(), SecretScanner = new GitleaksScanner() };
        service.Providers.Register(new MemoryPullRequestProvider());

        CliHarness.Outcome result = CliHarness.RunWithApi(service, null, "--estate", estate.Root, "--json", "changes", "push",
            "--product", product, "--branch", "work/change", "--head", new string('a', 40), "--by", estate.OperatorId,
            "--worktree", Path.Combine(estate.Root, "missing"));

        Assert.Equal(1, result.Code);
        Assert.Equal("not-started", result.Json.GetProperty("status").GetString());
        Assert.Contains("effect-review policy", result.Json.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Empty(service.Session.Load().OfType("operation"));
    }

    [Fact]
    public void ResumeReportsTheDuplicateRequestAndDispatchesNothing()
    {
        CliHarness.EnsureHome();
        using var fixture = new StoppedChangeDuplicateFixture();
        CliHarness.Outcome result = CliHarness.RunWithApi(fixture.Service, null, "--estate", fixture.Service.Session.Root, "--json", "changes", "observe",
            "--operation", fixture.Resume.Operation, "--by", fixture.Resume.By, "--resume");

        Assert.Equal(1, result.Code);
        var problem = result.Json.GetProperty("problem");
        Assert.Equal("operator-request.duplicate-stop", problem.GetProperty("code").GetString());
        Assert.Equal(fixture.Duplicate.ExpectedPath, Assert.Single(problem.GetProperty("findings").EnumerateArray()).GetProperty("location").GetString());
        Assert.Equal(0, fixture.Pushes);
    }

    [Fact]
    public void HeldPushShowsDesktopPreviewAndRefusesApprovalAndResume()
    {
        CliHarness.EnsureHome();
        using var fixture = new StoppedChangeFixture();
        string root = fixture.Service.Session.Root;
        string by = fixture.Resume.By;
        string operation = fixture.Operation.Id;
        string request = fixture.Request.Id;
        CliHarness.Outcome held = CliHarness.RunWithApi(fixture.Service, null, "--estate", root, "changes", "observe",
            "--operation", operation, "--by", by);

        Assert.Equal(1, held.Code);
        Assert.Contains("0.9.8", CliHarness.Unfold(held.Out), StringComparison.Ordinal);
        Assert.Contains("the runtime's desktop", CliHarness.Unfold(held.Out), StringComparison.Ordinal);
        Assert.DoesNotContain("operator done", CliHarness.Unfold(held.Out), StringComparison.Ordinal);
        Assert.DoesNotContain("--resume", CliHarness.Unfold(held.Out), StringComparison.Ordinal);

        using WritePresenceSigner signer = fixture.DesktopSigner();
        CliHarness.Outcome refused = CliHarness.RunWithApi(fixture.Service, "yes\n", "--estate", root, "--embedded", "operator", "done",
            request, "--by", by, "--expected", fixture.Request.ComputedHash);
        Assert.Equal(2, refused.Code);
        Assert.Contains("0.9.8", CliHarness.Unfold(refused.Out + refused.Err), StringComparison.Ordinal);
        Assert.Equal(0, signer.Signatures);

        CliHarness.Outcome resumed = CliHarness.RunWithApi(fixture.Service, null, "--estate", root, "--json", "changes", "observe",
            "--operation", operation, "--by", by, "--resume");
        Assert.Equal(1, resumed.Code);
        Assert.Equal("not-started", resumed.Json.GetProperty("status").GetString());
        Assert.Equal(0, fixture.Pushes);
    }

    [Fact]
    public void HeldPushWithMissingCustodyShowsTheSigningStepInStatusAndObservation()
    {
        CliHarness.EnsureHome();
        using var fixture = new StoppedChangeFixture();
        string root = fixture.Service.Session.Root;
        string by = fixture.Resume.By;
        fixture.LoseReviewMaterial(corrupt: false);
        const string next = "Use the addressed operator's admitted signing session";

        CliHarness.Outcome listed = CliHarness.RunWithApi(fixture.Service, null, "--estate", root, "operator", "act", "--ready", "--by", by);
        Assert.Equal(0, listed.Code);
        Assert.Contains("0.9.8", CliHarness.Unfold(listed.Out), StringComparison.Ordinal);
        Assert.Contains("missing from custody", CliHarness.Unfold(listed.Out), StringComparison.Ordinal);
        Assert.Contains(next, CliHarness.Unfold(listed.Out), StringComparison.Ordinal);
        Assert.DoesNotContain("--cancel", listed.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("operator done", listed.Out, StringComparison.Ordinal);

        CliHarness.Outcome observed = CliHarness.RunWithApi(fixture.Service, null, "--estate", root, "changes", "observe",
            "--operation", fixture.Operation.Id, "--by", by);
        Assert.Equal(1, observed.Code);
        Assert.Contains("missing from custody", CliHarness.Unfold(observed.Out), StringComparison.Ordinal);
        Assert.Contains(next, CliHarness.Unfold(observed.Out), StringComparison.Ordinal);
        Assert.DoesNotContain("--cancel", observed.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("operator done", observed.Out, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Pushes);
    }
}
