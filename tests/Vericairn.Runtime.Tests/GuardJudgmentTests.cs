// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Adapters.Git;
using Vericairn.Packs.Software;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using static Vericairn.Runtime.Tests.ChangesFlowTests;
using static Vericairn.Runtime.Tests.CommitMessageTests;

namespace Vericairn.Runtime.Tests;

public sealed class GuardJudgmentTests
{
    private static readonly string Zero = new('0', 40);
    private const string Trailer = "Signed-off-by: Estate Builder <builder@example.invalid>";

    [Theory]
    [InlineData(typeof(CheckedChangeSettings), "GuardExemptBranches")]
    [InlineData(typeof(CheckedChangeSettings), "WorkflowAllowList")]
    [InlineData(typeof(CheckedChangeSettings), "HostStatusRequired")]
    [InlineData(typeof(GuardUpdate), "IsTag")]
    public void CoreGuardContractsHaveNoSoftwareSettingOrRefType(Type contract, string softwareMember)
    {
        const BindingFlags members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        Assert.Empty(contract.GetMember(softwareMember, members));
    }

    [Theory]
    [InlineData("scratch/*", "scratch/notes", "main", true)]
    [InlineData("scratch/*", "scratch/team/notes", "main", false)]
    [InlineData("scratch/**", "scratch/team/notes", "main", true)]
    [InlineData("scratch", "scratch/team", "main", false)]
    [InlineData("**", "main", "main", false)]
    public void BranchPatternsMatchWholeRefsAndNeverExemptTheTarget(string pattern, string branch, string target, bool expected)
    {
        const string exemption = "guard.exemptBranches";
        var settings = new CheckedChangeSettings
        {
            Domain = new(JsonSerializer.SerializeToElement(new { guard = new { exemptBranches = new[] { pattern } } }), [exemption]),
            Relaxations = [new(exemption, ApprovalReason, "fixture-decision")],
        };
        var registry = new ProviderRegistry();
        SoftwareGuardDestinations.Register(registry);
        GuardRules rules = registry.CheckedChangeGuardRules!(settings);
        Assert.Equal(expected ? exemption : null, rules.ExemptDestination!(branch, target));
    }

    [Fact]
    public void AGuardUsesTheSelectedListEntryAndWritesNoRecordOrHostEffect()
    {
        using var f = new Fixture();
        JsonObject code = f.Entry("code");
        JsonObject tools = f.OtherEntry();
        tools["target"] = "integration";
        f.Declare(f.Product, code, tools);
        string repository = tools["repository"]!.GetValue<string>();
        string remote = f.Provider.PushRemote("Example/tools");
        int count = f.Estate.Load().Records.Count;
        int scans = 0;
        f.Scanner.BeforeScan = () => scans++;

        Assert.Equal("guard.remote", Assert.Throws<GuardRefusedException>(() =>
            Judge(f, Update("work/topic"), repository, f.Provider.PushRemote("Example/widget"))).Code);
        Assert.Equal("guard.target", Assert.Throws<GuardRefusedException>(() =>
            Judge(f, Update("integration"), repository, remote)).Code);
        Assert.Empty(Judge(f, Update("main"), repository, remote));

        Assert.Equal(1, scans);
        Assert.Equal(0, f.Adapter.GuardDefaultReads);
        Assert.Equal(0, f.Adapter.Pushes);
        Assert.Equal(0, f.Provider.Calls);
        Assert.Equal(count, f.Estate.Load().Records.Count);
    }

    [Theory]
    [InlineData("guard.workflow")]
    [InlineData("guard.edition")]
    public void TheGuardChecksTheExactUpdateUsingTheSelectedWorkflowAllowList(string code)
    {
        using var f = new Fixture();
        JsonObject tools = f.OtherEntry();
        const string allowList = "policy/workflow-actions";
        tools["settings"] = new JsonObject { ["workflows"] = new JsonObject { ["allowList"] = allowList } };
        f.Declare(f.Product, f.Entry("code"), tools);
        string repository = tools["repository"]!.GetValue<string>();
        string remote = f.Provider.PushRemote("Example/tools");
        f.Adapter.WorkflowCheck = () => "The declared allow list does not include an action.";
        f.Adapter.GuardPolicyCode = code;

        var refusal = Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/topic"), repository, remote));

        Assert.Equal(code, refusal.Code);
        Assert.Contains(Head, refusal.Message, StringComparison.Ordinal);
        var check = Assert.Single(f.Adapter.WorkflowChecks);
        Assert.Equal(allowList, check.AllowList);
        Assert.Equal(Head, check.Plan.Head);
        Assert.Equal(Basis + ".." + Head, check.Plan.Range);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Fact]
    public void AnUndeclaredRepositoryUsesTheDefaultBranchObservedAtItsRemote()
    {
        using var f = new Fixture();
        const string remote = "https://example.invalid/repository.git";
        string repository = f.Estate.Add("resource", f.Estate.OperatorId, """
            {"kind":"repository","name":"Tools","role":"Source","location":{"url":"https://example.invalid/repository.git"},"visibility":"private"}
            """).Id;
        f.Adapter.GuardDefaultBranch = "integration";

        Assert.Equal("guard.target", Assert.Throws<GuardRefusedException>(() =>
            Judge(f, $"(delete) {Zero} refs/heads/integration {Head}\n", repository, remote)).Code);
        Assert.Empty(Judge(f, $"(delete) {Zero} refs/heads/work/topic {Head}\n", repository, remote));
        Assert.Equal(2, f.Adapter.GuardDefaultReads);
        Assert.Equal(0, f.Adapter.Preparations);
    }

    [Theory]
    [InlineData("https://github.com/Example/cover.git")]
    [InlineData("git@github.com:Example/cover.git")]
    public void AnUndeclaredNamedRepositoryUsesItsInstalledDestinationProvider(string remote)
    {
        using var f = new Fixture();
        string repository = f.Estate.Add("resource", f.Estate.OperatorId, """
            {"kind":"repository","name":"Book cover","role":"Source","location":{"github":"Example/cover"},"visibility":"private"}
            """).Id;
        f.Adapter.GuardDefaultBranch = "integration";

        Assert.Empty(Judge(f, Update("work/change"), repository, remote));
        Assert.Equal("guard.target", Assert.Throws<GuardRefusedException>(() =>
            Judge(f, Update("integration"), repository, remote)).Code);
        Assert.Equal(2, f.Adapter.GuardDefaultReads);

        const string other = "https://github.com/Example/other.git";
        GuardRefusedException refusal = Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/change"), repository, other));
        Assert.Equal("guard.remote", refusal.Code);
        Assert.DoesNotContain(other, refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASecondResourceForTheSameGitHubDestinationStillUsesTheDeclaredTarget()
    {
        using var f = new Fixture();
        string repository = f.Estate.Add("resource", f.Estate.OperatorId, """
            {"kind":"repository","name":"Widget URL","role":"Source","location":{"url":"https://github.com/Example/widget.git"},"visibility":"private"}
            """).Id;
        f.Adapter.GuardDefaultBranch = "integration";
        var refused = Assert.Throws<GuardRefusedException>(() => Judge(f, Update("main"), repository));
        Assert.Equal("guard.target", refused.Code);
        Assert.Equal(0, f.Adapter.GuardDefaultReads);
    }

    [Fact]
    public void ADeclaredBookEditionUsesItsTargetThroughAnAliasWithoutAPullRequestProvider()
    {
        using var estate = new TestEstate(recordFormat: 3);
        const string recorded = BookGuardDestination.Recorded;
        const string alias = BookGuardDestination.Alias;
        string resource = estate.Add("resource", estate.OperatorId, $$"""
            {"kind":"repository","name":"Book destination","role":"Publication","location":{"url":"{{recorded}}"},"visibility":"private"}
            """).Id;
        string aliasResource = estate.Add("resource", estate.OperatorId, $$"""
            {"kind":"repository","name":"Book edition","role":"Publication","location":{"url":"{{alias}}"},"visibility":"private"}
            """).Id;
        estate.Add("product", estate.OperatorId, $$"""
            {"name":"First Book","slug":"first-book","summary":"The first book from the press.",
             "editions":[{"name":"First","slug":"first","summary":"First edition."}],
             "surfaces":[{"name":"Press","slug":"press","summary":"Publication."}],
             "changes":{"repositories":[{"key":"first-edition","role":"other","repository":"{{resource}}",
                                         "provider":"book-editions","target":"release","requiredChecks":[]}]}
            }
            """);
        var adapter = new TestPushAdapter { GuardDefaultBranch = "unrelated" };
        var scanner = new TestScanner();
        int scans = 0;
        scanner.BeforeScan = () => scans++;
        using EstateService service = EstateService.OpenReadOnly(estate.Root);
        service.Providers = new() { PushAdapter = new ChangesFlowTests.PushWithoutWorkflowSource(adapter), SecretScanner = scanner };
        var destination = new BookGuardDestination();
        Assert.True(service.Providers.RegisterIfAbsent(destination));

        Assert.Equal("guard.target", Assert.Throws<GuardRefusedException>(() => JudgeEdition("release", alias)).Code);
        Assert.Empty(JudgeEdition("draft", alias));
        Assert.Equal("guard.remote", Assert.Throws<GuardRefusedException>(
            () => JudgeEdition("draft", "https://press.example.invalid/books/another")).Code);
        Assert.Equal(0, adapter.GuardDefaultReads);
        Assert.Equal(1, scans);
        Assert.Same(destination, Assert.Single(service.Providers.GuardDestinationProviders));
        Assert.Null(service.Providers.PullRequests(destination.Provider));
        Assert.Null(service.Providers.PullRequests("memory-pull-requests"));

        IReadOnlyList<string> JudgeEdition(string edition, string remote) =>
            service.ChangesGuard(aliasResource, estate.Root, remote, [new(edition, Head, null)]);
    }

    private sealed class BookGuardDestination : IGuardDestinationProvider
    {
        internal const string Recorded = "https://press.example.invalid/books/first";
        internal const string Alias = "https://press.example.invalid/edition/first";

        public string Provider => "book-editions";

        public GuardDestination? Resolve(JsonElement location) =>
            location.ValueKind == JsonValueKind.Object && location.TryGetProperty("url", out JsonElement url)
            && url.ValueKind == JsonValueKind.String && url.GetString() is Recorded or Alias
                ? new(Recorded, "first") : null;

        public bool LocationsMatch(JsonElement first, JsonElement second) =>
            Resolve(first) is { } resolved && resolved == Resolve(second);

        public bool MatchesSource(JsonElement location, string identity, string? address) =>
            Resolve(location) is not null && address is Recorded or Alias;

        public string? MatchGuardAddress(string expectedAddress, string suppliedAddress) =>
            expectedAddress == Recorded && suppliedAddress is Recorded or Alias ? Recorded : null;
    }

    [Fact]
    public void ACompleteCheckedPushProvidesARecordedBasisToTheGuard()
    {
        using var f = new Fixture();
        Assert.True(f.Service.ExerciseCheckedPush(f.Push).Ok);
        string next = new('d', 40);
        f.Adapter.ChooseBase = recorded => Assert.Single(recorded);
        f.Scanner.Result = new("scanner", "1.2.3", Head + ".." + next, "passed", 0);

        Assert.Empty(Judge(f, Update("work/change", next, Head)));
        Assert.Equal(Head, Assert.Single(f.Adapter.Recorded.Last()));
        Assert.Equal(1, f.Adapter.Pushes);
    }

    [Theory]
    [InlineData("unavailable")]
    [InlineData("old")]
    [InlineData("findings")]
    [InlineData("wrong range")]
    public void TheGuardRequiresTheSharedScannerToPassTheExactRange(string reason)
    {
        using var f = new Fixture();
        if (reason == "unavailable") f.Service.Providers.SecretScanner = null;
        else f.Scanner.Result = reason switch
        {
            "old" => new("scanner", "unknown", Basis + ".." + Head, "passed", 0),
            "findings" => new("scanner", "1.2.3", Basis + ".." + Head, "failed", 1),
            _ => new("scanner", "1.2.3", Head + ".." + Head, "passed", 0),
        };

        Assert.Equal("guard.scan", Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/change"))).Code);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Theory]
    [InlineData("blocked", false)]
    [InlineData("warn", true)]
    [InlineData("missing trailer", false)]
    [InlineData("unreadable", false)]
    public void TheGuardUsesTheSameMessagePoliciesWithoutPrintingMatchedText(string reason, bool pass)
    {
        using var f = new Fixture();
        using var signing = new Signing(f.Estate);
        Declare(f.Estate, signing, "avoid-terms", Rule("terms", BlockedTerms.Kind, new JsonObject { ["terms"] = new JsonArray("Tern") }));
        RecordEnvelope policy = Declare(f.Estate, signing, "commit-messages", Rule("messages", CommitMessages.Kind, new JsonObject
        {
            ["trailer"] = Trailer,
            ["blockedTerms"] = reason == "warn" ? "warn" : "refuse",
        }));
        f.Adapter.Commits = reason switch
        {
            "unreadable" => null,
            "missing trailer" => [new(Head, "Clean subject")],
            _ => [new(Head, "Tern contributes\n\n" + Trailer)],
        };
        string message;
        if (pass) message = Assert.Single(Judge(f, Update("work/change")));
        else
        {
            var error = Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/change")));
            Assert.Equal("guard.message", error.Code);
            message = error.Message;
        }
        Assert.DoesNotContain("Tern", message, StringComparison.OrdinalIgnoreCase);
        if (reason is "warn" or "missing trailer") Assert.Contains(policy.Id, message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public", "Implements FIX-90.", false)]
    [InlineData("public", null, false)]
    [InlineData("public", "An unrelated change.", true)]
    [InlineData("private", "Implements FIX-90.", true)]
    public void TheGuardUsesTheCheckedPushDisclosureHold(string visibility, string? text, bool pass)
    {
        using var f = new Fixture(visibility: visibility);
        HoldWork(f);
        f.Adapter.Text = text;

        if (pass) Assert.Empty(Judge(f, Update("work/change")));
        else Assert.Equal("guard.disclosure", Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/change"))).Code);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    private const string ApprovalReason = "Allow this repository during the transition.";

    [Fact]
    public void TheGuardUsesTheRepositoryWarningAndTrailerWaiverAndPrintsTheirApprovals()
    {
        using var f = new Fixture();
        using var signing = new Signing(f.Estate);
        Declare(f.Estate, signing, "avoid-terms", Rule("terms", BlockedTerms.Kind, new() { ["terms"] = new JsonArray("Tern") }));
        Declare(f.Estate, signing, "commit-messages", Rule("messages", CommitMessages.Kind, new() { ["trailer"] = Trailer }));
        string decision = Approve(f, signing);
        JsonObject code = f.Entry("code");
        code["settings"] = JsonNode.Parse("""{"requiresReader":true,"messages":{"blockedTerms":"warn","trailer":"none"}}""");
        code["relaxations"] = new JsonArray(Approval("messages.blockedTerms", decision), Approval("messages.trailer", decision));
        JsonObject tools = f.OtherEntry();
        f.Declare(f.Product, signing.Signer, code, tools);
        string toolsRepository = tools["repository"]!.GetValue<string>();
        int records = f.Estate.Load().Records.Count;
        f.Adapter.Commits = [new(Head, "Tern adds a feature")];

        Assert.Equal("guard.message", Assert.Throws<GuardRefusedException>(() =>
            Judge(f, Update("work/topic"), toolsRepository, f.Provider.PushRemote("Example/tools"))).Code);
        string result = string.Join("\n", Judge(f, Update("work/topic")));
        Assert.Contains("messages.blockedTerms", result, StringComparison.Ordinal);
        Assert.Contains("messages.trailer", result, StringComparison.Ordinal);
        Assert.Contains(decision, result, StringComparison.Ordinal);
        Assert.Contains(ApprovalReason, result, StringComparison.Ordinal);
        Assert.DoesNotContain("Tern", result, StringComparison.OrdinalIgnoreCase);

        f.Adapter.Commits = [new(Head, "Clean subject\n\n" + Trailer)];
        Assert.Empty(Judge(f, Update("work/topic")));
        f.Adapter.Commits = null;
        Assert.Equal("guard.message", Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/topic"))).Code);
        Assert.Equal(records, f.Estate.Load().Records.Count);
    }

    [Fact]
    public void TheGuardPrintsTheApprovalWhenAnExactReplacementTrailerIsNeeded()
    {
        using var f = new Fixture();
        using var signing = new Signing(f.Estate);
        Declare(f.Estate, signing, "commit-messages", Rule("messages", CommitMessages.Kind, new() { ["trailer"] = Trailer }));
        string decision = Approve(f, signing);
        const string replacement = "Reviewed-by: Repository Reviewer";
        JsonObject entry = f.Entry("code");
        entry["settings"] = new JsonObject
        {
            ["requiresReader"] = true,
            ["messages"] = new JsonObject { ["trailer"] = replacement },
        };
        entry["relaxations"] = new JsonArray(Approval("messages.trailer", decision));
        f.Declare(f.Product, signing.Signer, entry);
        int records = f.Estate.Load().Records.Count;

        f.Adapter.Commits = [new(Head, "A clean change\n\n" + replacement)];
        string notice = Assert.Single(Judge(f, Update("work/topic")));
        Assert.Contains("messages.trailer", notice, StringComparison.Ordinal);
        Assert.Contains(decision, notice, StringComparison.Ordinal);
        Assert.Contains(ApprovalReason, notice, StringComparison.Ordinal);

        f.Adapter.Commits = [new(Head, "A clean change\n\n" + replacement + "\n" + Trailer)];
        Assert.Empty(Judge(f, Update("work/topic")));
        Assert.Equal("guard.target", Assert.Throws<GuardRefusedException>(() => Judge(f, Update("main"))).Code);
        Assert.Equal(records, f.Estate.Load().Records.Count);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Fact]
    public void AppliedGuardApprovalKeepsItsDecisionWithoutRepeatingCredentialShapedText()
    {
        using var f = new Fixture();
        using var signing = new Signing(f.Estate);
        string decision = Approve(f, signing);
        string inert = "sk-" + new string('x', 36);
        JsonObject code = f.Entry("code");
        code["settings"] = new JsonObject { ["requiresReader"] = true, ["guard"] = new JsonObject { ["state"] = "off" } };
        JsonObject approval = Approval("guard.state", decision);
        approval["reason"] = "Transition reference " + inert;
        code["relaxations"] = new JsonArray(approval);
        f.Declare(f.Product, signing.Signer, code);

        IReadOnlyList<string> notices = Judge(f, Update("work/topic"));
        Assert.All(notices, text => Assert.False(text.Contains(inert, StringComparison.Ordinal), "The guard printed credential-shaped text."));
        string notice = Assert.Single(notices);
        Assert.Contains("Transition reference <secret>", notice, StringComparison.Ordinal);
        Assert.Contains(decision, notice, StringComparison.Ordinal);
    }

    [Fact]
    public void AnInheritedVersionTwoGuardWarningPrintsItsPolicyDecisionAndReason()
    {
        using var f = new Fixture();
        using var signing = new Signing(f.Estate);
        Declare(f.Estate, signing, "avoid-terms", Rule("terms", BlockedTerms.Kind, new() { ["terms"] = new JsonArray("Tern") }));
        string decision = Approve(f, signing);
        JsonObject rule = Rule("messages", CommitMessages.Kind, new()
        {
            ["blockedTerms"] = "warn", ["reason"] = ApprovalReason, ["decision"] = decision,
        });
        rule["version"] = 2;
        RecordEnvelope policy = Declare(f.Estate, signing, "commit-messages", rule);
        f.Adapter.Commits = [new(Head, "Tern adds a feature")];

        string warning = Assert.Single(Judge(f, Update("work/topic")));
        Assert.Contains(policy.Id, warning, StringComparison.Ordinal);
        Assert.Contains(decision, warning, StringComparison.Ordinal);
        Assert.Contains(ApprovalReason, warning, StringComparison.Ordinal);
        Assert.DoesNotContain("Tern", warning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheGuardOnlyReportsABranchExemptionWhenNeededAndStillProtectsTheTarget()
    {
        using var f = new Fixture();
        using var signing = new Signing(f.Estate);
        string decision = Approve(f, signing);
        JsonObject code = f.Entry("code");
        code["settings"] = JsonNode.Parse("""{"requiresReader":true,"guard":{"exemptBranches":["work/**"]}}""");
        code["relaxations"] = new JsonArray(Approval("guard.exemptBranches", decision));
        f.Declare(f.Product, signing.Signer, code);

        Assert.Empty(Judge(f, Update("work/topic")));
        f.Adapter.GuardNonFastForward = true;
        string notice = Assert.Single(Judge(f, Update("work/topic", remoteHead: Basis)));
        Assert.Contains("guard.exemptBranches", notice, StringComparison.Ordinal);
        Assert.Contains(decision, notice, StringComparison.Ordinal);
        Assert.Contains(ApprovalReason, notice, StringComparison.Ordinal);
        Assert.Equal("guard.non-fast-forward", Assert.Throws<GuardRefusedException>(() =>
            Judge(f, Update("release", remoteHead: Basis))).Code);
        Assert.Equal("guard.target", Assert.Throws<GuardRefusedException>(() => Judge(f, Update("main"))).Code);
    }

    [Fact]
    public void AnApprovedTagStillNeedsTheScanAndAnUnsupportedRefStillRefuses()
    {
        using var f = new Fixture();
        using var signing = new Signing(f.Estate);
        string decision = Approve(f, signing);
        JsonObject code = f.Entry("code");
        code["settings"] = JsonNode.Parse("""{"requiresReader":true,"guard":{"tags":"allowed"}}""");
        code["relaxations"] = new JsonArray(Approval("guard.tags", decision));
        f.Declare(f.Product, signing.Signer, code);
        string tag = $"refs/tags/v1 {Head} refs/tags/v1 {Zero}\n";

        string notice = Assert.Single(Judge(f, tag));
        Assert.Contains("guard.tags", notice, StringComparison.Ordinal);
        Assert.Contains(decision, notice, StringComparison.Ordinal);
        Assert.Contains(ApprovalReason, notice, StringComparison.Ordinal);
        f.Service.Providers.SecretScanner = null;
        Assert.Equal("guard.scan", Assert.Throws<GuardRefusedException>(() => Judge(f, tag)).Code);
        Assert.Equal("guard.ref", Assert.Throws<GuardRefusedException>(() =>
            Judge(f, $"refs/notes/n {Head} refs/notes/n {Zero}\n")).Code);
    }

    [Fact]
    public void AnApprovedTagCannotPublishAHeldWorkOrderThroughItsDestinationName()
    {
        using var f = new Fixture(visibility: "public");
        using var signing = new Signing(f.Estate);
        string decision = Approve(f, signing);
        JsonObject code = f.Entry("code");
        code["settings"] = JsonNode.Parse(
            """{"requiresReader":true,"messages":{"blockedTerms":"refuse"},"guard":{"tags":"allowed"}}""");
        code["relaxations"] = new JsonArray(Approval("guard.tags", decision));
        f.Declare(f.Product, signing.Signer, code);
        HoldWork(f);
        f.Adapter.ChooseBase = _ => Head;
        f.Adapter.TargetHead = Head;
        f.Adapter.Commits = [];
        f.Adapter.Text = "";
        int count = f.Estate.Load().Records.Count;

        Assert.Single(Judge(f, $"refs/tags/local {Head} refs/tags/release/clean {Zero}\n"));
        var refusal = Assert.Throws<GuardRefusedException>(() =>
            Judge(f, $"refs/tags/local {Head} refs/tags/release/FIX-90 {Zero}\n"));

        Assert.Equal("guard.disclosure", refusal.Code);
        Assert.DoesNotContain("refs/tags/release", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.Pushes);
        Assert.Equal(0, f.Provider.Calls);
        Assert.Equal(count, f.Estate.Load().Records.Count);
    }

    [Fact]
    public void TheOffApprovalKeepsRequiredJudgmentsAndIsPrinted()
    {
        using var f = new Fixture(visibility: "public");
        using var signing = new Signing(f.Estate);
        Declare(f.Estate, signing, "commit-messages", Rule("messages", CommitMessages.Kind, new() { ["trailer"] = Trailer }));
        string decision = Approve(f, signing);
        JsonObject code = f.Entry("code");
        code["settings"] = JsonNode.Parse("""{"requiresReader":true,"guard":{"state":"off"}}""");
        code["relaxations"] = new JsonArray(Approval("guard.state", decision));
        f.Declare(f.Product, signing.Signer, code);
        HoldWork(f);
        f.Adapter.Commits = [new(Head, "Clean subject")];

        string notice = Assert.Single(Judge(f, Update("work/topic")));
        Assert.Contains("guard.state", notice, StringComparison.Ordinal);
        Assert.Contains(decision, notice, StringComparison.Ordinal);
        Assert.Contains(ApprovalReason, notice, StringComparison.Ordinal);
        Assert.Equal("guard.target", Assert.Throws<GuardRefusedException>(() => Judge(f, Update("main"))).Code);
        f.Adapter.Text = null;
        Assert.Equal("guard.disclosure", Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/topic"))).Code);
        f.Adapter.Commits = null;
        Assert.Equal("guard.message", Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/topic"))).Code);
        f.Service.Providers.SecretScanner = null;
        Assert.Equal("guard.scan", Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/topic"))).Code);
    }

    private static void HoldWork(Fixture fixture) =>
        fixture.Estate.Add("work-order", fixture.Estate.OperatorId, """
            {"key":"FIX-90","kind":"ordinary","title":"Widget cache fix","intent":"Repair the widget cache.","scope":["Repair the cache."],"exitQuestion":"Is it closed?","inputs":[],"deliverables":["The fix"],"disclosure":"held"}
            """);

    private static string Approve(Fixture fixture, Signing signing) =>
        fixture.Estate.Add("decision", fixture.Estate.OperatorId, $$"""
            {"title":"Approve repository settings","statement":"Approve these settings.","summary":"Permit the declared relaxation.",
             "synthesis":"The operator reviewed the effects.","effects":["Apply the approved repository setting."],"affects":[],
             "decidedBy":"{{fixture.Estate.OperatorId}}","decidedAt":"2026-10-13T12:00:00Z","stake":"low",
             "notAuthorized":[]}
            """, signer: signing.Signer).Id;

    private static JsonObject Approval(string setting, string decision) =>
        new() { ["setting"] = setting, ["reason"] = ApprovalReason, ["decision"] = decision };

    private static string Update(string branch, string? head = null, string? remoteHead = null) =>
        $"refs/heads/local {head ?? Head} refs/heads/{branch} {remoteHead ?? Zero}\n";

    // The fixture host only serves the widget and tools repositories that its checked changes configure.
    internal sealed class MemoryGuardDestination(ControlledProvider provider) : IGuardDestinationProvider
    {
        private readonly GitHubGuardDestination names = new();

        public string Provider => provider.Provider;

        public GuardDestination? Resolve(JsonElement location) => names.Resolve(location)?.DeclarationKey is { } destination
            && destination is "Example/widget" or "Example/tools"
            ? new(provider.PushRemote(destination), destination) : null;

        public bool LocationsMatch(JsonElement first, JsonElement second) => Resolve(second) is not null && names.LocationsMatch(first, second);

        public bool MatchesSource(JsonElement location, string identity, string? address) => names.MatchesSource(location, identity, address);

        public string? MatchGuardAddress(string expectedAddress, string suppliedAddress) =>
            expectedAddress == suppliedAddress ? expectedAddress : null;
    }

    private static IReadOnlyList<string> Judge(Fixture fixture, string updates, string? repository = null, string? remote = null)
    {
        repository ??= fixture.Entry("code")["repository"]!.GetValue<string>();
        remote ??= fixture.Provider.PushRemote("Example/widget");
        SoftwareGuardDestinations.Register(fixture.Service.Providers);
        fixture.Service.Providers.RegisterIfAbsent(new MemoryGuardDestination(fixture.Provider));
        using EstateService readOnly = EstateService.OpenReadOnly(fixture.Estate.Root);
        readOnly.Providers = fixture.Service.Providers;
        using var input = new StringReader(updates);
        return readOnly.ChangesGuard(repository, fixture.Estate.Root, remote, GitPrePushUpdates.Read(input, includeTags: true));
    }
}
