// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using Vericairn.Adapters.Git;
using Vericairn.Cli;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class ChangesCommandTests
{
    private static readonly string[] Actions = ["merge", "observe", "open", "push"];
    [Theory]
    [InlineData("push", "--branch")]
    [InlineData("open", "--branch")]
    [InlineData("merge", "--pull-request")]
    public void MutationsRequireAnExplicitHeadProductAndActor(string action, string selection)
    {
        RootCommand root = CliApp.Build(cancellationToken: TestContext.Current.CancellationToken);
        Command changes = root.Subcommands.Single(c => c.Name == "changes");
        Command command = changes.Subcommands.Single(c => c.Name == action);
        foreach (string option in new[] { "--head", "--product", "--by", selection })
            Assert.True(command.Options.Single(o => o.Name == option).Required);
        Assert.Contains(command.Options, o => o.Name == "--reconciliation" && !o.Required);
        Assert.NotEmpty(root.Parse(["changes", action]).Errors);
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
        ParseResult parsed = root.Parse(["changes", "observe", "--operation", "recorded-intent", "--by", "operator", "--resume"]);
        Assert.Empty(parsed.Errors);
        Assert.True(parsed.GetValue(resume));
        Assert.DoesNotContain(observe.Options, o => o.Name is "--product" or "--head" or "--provider");
    }

    [Fact]
    public void LocalCliReportsTheSpecificCheckoutRefusal()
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
        Assert.Equal("known-failure", result.Json.GetProperty("status").GetString());
        Assert.Equal("The worktree path must name a readable, absolute directory.", result.Json.GetProperty("message").GetString());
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
    public void HeldPushShowsItsExactReviewAndRequiresExplicitResumeAfterApproval()
    {
        CliHarness.EnsureHome();
        using var fixture = new StoppedChangeFixture();
        string root = fixture.Service.Session.Root;
        ChangesPushRequest push = fixture.Push;
        string by = fixture.Resume.By;
        string operation = fixture.Operation.Id;
        string request = fixture.Request.Id;
        CliHarness.Outcome held = CliHarness.RunWithApi(fixture.Service, null, "--estate", root, "changes", "push",
            "--product", push.Product, "--branch", push.Branch, "--head", push.Head, "--by", push.By);

        Assert.Equal(1, held.Code);
        Assert.Contains($"vericairn --embedded operator done {request} --by {by}", CliHarness.Unfold(held.Out), StringComparison.Ordinal);
        Assert.Contains($"vericairn changes observe --operation {operation} --by {by} --resume", CliHarness.Unfold(held.Out), StringComparison.Ordinal);
        Assert.Equal(0, fixture.Pushes);

        using WritePresenceSigner signer = fixture.DesktopSigner();
        fixture.Service.RenderedCutReview = new CommandContext().ShowRenderedCut;
        string[] done = ["--estate", root, "--embedded", "operator", "done", request, "--by", by, "--expected", fixture.Request.ComputedHash];
        CliHarness.Outcome preview = CliHarness.RunWithApi(fixture.Service, "\n", done);

        Assert.NotEqual(0, preview.Code);
        Assert.Contains("Review the exact material for signing device " + signer.Device, preview.Err, StringComparison.Ordinal);
        Assert.Contains("Outgoing commit range and payload", preview.Err, StringComparison.Ordinal);
        Assert.Contains("Exact test push payload.", preview.Err, StringComparison.Ordinal);
        Assert.Contains("Example/widget", preview.Err, StringComparison.Ordinal);
        Assert.Contains(push.Head, preview.Err, StringComparison.Ordinal);
        Assert.Contains(fixture.Operation.ComputedHash, preview.Err, StringComparison.Ordinal);
        Assert.Equal(0, signer.Signatures);
        Assert.Equal(0, fixture.Pushes);

        CliHarness.Outcome approved = CliHarness.RunWithApi(fixture.Service, "yes\n", done);
        Assert.True(approved.Code == 0, approved.Out + approved.Err);
        Assert.Equal(1, signer.Signatures);
        Assert.Equal(0, fixture.Pushes);

        CliHarness.Outcome resumed = CliHarness.RunWithApi(fixture.Service, null, "--estate", root, "--json", "changes", "observe",
            "--operation", operation, "--by", by, "--resume");
        Assert.True(resumed.Code == 0, resumed.Out + resumed.Err);
        Assert.Equal("observed-success", resumed.Json.GetProperty("status").GetString());
        Assert.Equal(1, fixture.Pushes);
    }

    [Fact]
    public void HeldPushWithMissingCustodyShowsCancellationInStatusAndObservation()
    {
        CliHarness.EnsureHome();
        using var fixture = new StoppedChangeFixture();
        string root = fixture.Service.Session.Root;
        string by = fixture.Resume.By;
        fixture.LoseReviewMaterial(corrupt: false);
        string cancel = $"vericairn changes observe --operation {fixture.Operation.Id} --by {by} --cancel <reason>";

        CliHarness.Outcome listed = CliHarness.RunWithApi(fixture.Service, null, "--estate", root, "operator", "act", "--ready", "--by", by);
        Assert.Equal(0, listed.Code);
        Assert.Contains("Exact review unavailable", CliHarness.Unfold(listed.Out), StringComparison.Ordinal);
        Assert.Contains("missing from custody", CliHarness.Unfold(listed.Out), StringComparison.Ordinal);
        Assert.Contains(cancel, CliHarness.Unfold(listed.Out), StringComparison.Ordinal);
        Assert.DoesNotContain("operator done", listed.Out, StringComparison.Ordinal);

        CliHarness.Outcome observed = CliHarness.RunWithApi(fixture.Service, null, "--estate", root, "changes", "observe",
            "--operation", fixture.Operation.Id, "--by", by);
        Assert.Equal(1, observed.Code);
        Assert.Contains("missing from custody", CliHarness.Unfold(observed.Out), StringComparison.Ordinal);
        Assert.Contains("--cancel <reason>", CliHarness.Unfold(observed.Out), StringComparison.Ordinal);
        Assert.DoesNotContain("operator done", observed.Out, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Pushes);
    }
}
