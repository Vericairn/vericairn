// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Adapters.Git;
using Vericairn.Packs.Software;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using static Vericairn.Runtime.Tests.ChangesFlowTests;
using static Vericairn.Runtime.Tests.CommitMessageTests;

namespace Vericairn.Runtime.Tests;

public sealed class GuardJudgmentTests
{
    private static readonly string Zero = new('0', 40);
    private const string Trailer = "Signed-off-by: Estate Builder <builder@example.invalid>";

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
        using var f = new Fixture();
        const string recorded = "https://press.example.invalid/books/first";
        const string alias = "https://press.example.invalid/edition/first";
        string resource = f.Estate.Add("resource", f.Estate.OperatorId, $$"""
            {"kind":"repository","name":"Book destination","role":"Publication","location":{"url":"{{recorded}}"},"visibility":"private"}
            """).Id;
        string aliasResource = f.Estate.Add("resource", f.Estate.OperatorId, $$"""
            {"kind":"repository","name":"Book edition","role":"Publication","location":{"url":"{{alias}}"},"visibility":"private"}
            """).Id;
        JsonObject entry = f.Entry("code");
        entry["repository"] = resource;
        entry["provider"] = "book-editions";
        entry["target"] = "release";
        f.Declare(f.Product, entry);
        Assert.True(f.Service.Providers.RegisterIfAbsent(new BookGuardDestination()));
        Assert.Null(f.Service.Providers.PullRequests("book-editions"));
        f.Adapter.GuardDefaultBranch = "unrelated";

        Assert.Equal("guard.target", Assert.Throws<GuardRefusedException>(() => Judge(f, Update("release"), aliasResource, alias)).Code);
        Assert.Empty(Judge(f, Update("draft"), aliasResource, alias));
        Assert.Equal("guard.remote", Assert.Throws<GuardRefusedException>(
            () => Judge(f, Update("draft"), aliasResource, "https://press.example.invalid/books/another")).Code);
        Assert.Equal(0, f.Adapter.GuardDefaultReads);
    }

    private sealed class BookGuardDestination : IGuardDestinationProvider
    {
        private const string Recorded = "https://press.example.invalid/books/first";
        private const string Alias = "https://press.example.invalid/edition/first";

        public string Provider => "book-editions";

        public GuardDestination? Resolve(JsonElement location) =>
            SoftwareGuardDestinations.Text(location, "url") is Recorded or Alias ? new(Recorded, "first") : null;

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
        Assert.True(f.Service.ChangesPush(f.Push).Ok);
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
        f.Estate.Add("work-order", f.Estate.OperatorId, """
            {"key":"FIX-90","kind":"ordinary","title":"Widget cache fix","intent":"Repair the widget cache.","scope":["Repair the cache."],"exitQuestion":"Is it closed?","inputs":[],"deliverables":["The fix"],"disclosure":"held"}
            """);
        f.Adapter.Text = text;

        if (pass) Assert.Empty(Judge(f, Update("work/change")));
        else Assert.Equal("guard.disclosure", Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/change"))).Code);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    private static string Update(string branch, string? head = null, string? remoteHead = null) =>
        $"refs/heads/local {head ?? Head} refs/heads/{branch} {remoteHead ?? Zero}\n";

    // The fixture host only serves the widget and tools repositories that its checked changes configure.
    private sealed class MemoryGuardDestination(ControlledProvider provider) : IGuardDestinationProvider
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
        return readOnly.ChangesGuard(repository, fixture.Estate.Root, remote, GitPrePushUpdates.Read(input));
    }
}
