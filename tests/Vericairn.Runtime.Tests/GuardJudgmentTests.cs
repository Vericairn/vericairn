// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Adapters.Git;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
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
    private static readonly string AdvertisedRefs = "sha256:" + new string('a', 64);
    private static readonly string MovedRefs = "sha256:" + new string('b', 64);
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
        Assert.Contains("public disclosure hold was applied", Assert.Single(Judge(f, $"(delete) {Zero} refs/heads/work/topic {Head}\n", repository, remote)), StringComparison.Ordinal);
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

        Assert.Contains("public disclosure hold was applied", Assert.Single(Judge(f, Update("work/change"), repository, remote)), StringComparison.Ordinal);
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
    public void AGitHubGuardReadsVisibilityOnlyForTheBoundDestination()
    {
        using var f = new Fixture();
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        int count = f.Estate.Load().Records.Count;

        Assert.Equal("guard.remote", Assert.Throws<GuardRefusedException>(() =>
            Judge(f, Update("work/change"), remote: f.Provider.PushRemote("Example/tools"))).Code);
        Assert.Empty(f.Provider.VisibilityReads);

        GuardRefusedException refusal = Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/change")));
        Assert.Equal("change.visibility-mismatch", refusal.Code);
        Assert.Equal("Example/widget", Assert.Single(f.Provider.VisibilityReads));
        Assert.Equal(0, f.Adapter.Pushes);
        Assert.Equal(count, f.Estate.Load().Records.Count);
    }

    [Fact]
    public void AnUndeclaredGitHubUrlGuardObservesItsBoundHostRepository()
    {
        using var f = new Fixture();
        const string remote = "https://github.com/Example/cover.git";
        string repository = f.Estate.Add("resource", f.Estate.OperatorId, """
            {"kind":"repository","name":"Book cover","role":"Source","location":{"url":"https://github.com/Example/cover.git"},"visibility":"private"}
            """).Id;
        int reads = 0;
        f.Service.Providers.Register(new GitHubPullRequestProvider(info =>
        {
            Assert.Contains("github.com/Example/cover", info.ArgumentList);
            reads++;
            return new(ProcessOutcome.Exited, true, 0, """{"nameWithOwner":"Example/cover","visibility":"PUBLIC"}""", "");
        }));

        GuardRefusedException refusal = Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/change"), repository, remote));
        Assert.Equal("change.visibility-mismatch", refusal.Code);
        Assert.Equal(1, reads);
    }

    [Fact]
    public void AGuardAppliesThePublicHoldWhenItCannotReadHostVisibility()
    {
        using var f = new Fixture();
        HoldWork(f.Estate);
        f.Provider.VisibilityReadFails = true;
        f.Adapter.Text = "Implements FIX-90.";

        Assert.Equal("guard.disclosure", Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/change"))).Code);
        Assert.Equal("Example/widget", Assert.Single(f.Provider.VisibilityReads));

        f.Adapter.Text = "An unrelated change.";
        string notice = Assert.Single(Judge(f, Update("work/change")));
        Assert.Contains("The public disclosure hold was applied.", notice, StringComparison.Ordinal);
        Assert.Contains("sign in through the host's provider", notice, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Theory]
    [InlineData("https://github.com/Example/estate.git", true)]
    [InlineData("https://forge.example.invalid/Example/estate.git", false)]
    public void APrivateEstateWithAnUnreadableHostStillAdmitsAnOutsideDerivedRecord(string address, bool github)
    {
        using var f = new Fixture();
        RunEstate.Git(f.Estate.Root, "init", "-q", "-b", "main");
        string repository = f.Estate.Add("resource", f.Estate.OperatorId, JsonSerializer.Serialize(new
        {
            kind = "repository", name = "Estate records", role = "Source", location = new { url = address }, visibility = "private",
        })).Id;
        var reads = new List<string[]>();
        if (github)
            RepositoryPublicationPolicyTests.RegisterGitHubHost(f.Service.Providers, "Example/estate", answer: null, reads: reads);
        else
            Assert.Null(f.Service.Providers.PullRequests("git"));
        RecordEnvelope outside = f.Estate.Add("work-order", f.Estate.BuilderId, """
            {"key":"FIX-91","kind":"ordinary","title":"A draft change","intent":"Prepare a change.","scope":["Prepare the change."],"exitQuestion":"Is it ready?","inputs":[],"deliverables":["The change"]}
            """);
        f.Adapter.Paths = new Dictionary<string, IReadOnlyList<string>> { [Head] = [outside.ExpectedPath] };
        f.Adapter.Files[(Head, outside.ExpectedPath)] = File.ReadAllText(Path.Combine(f.Estate.Root, outside.ExpectedPath));
        HoldWork(f.Estate);

        string notice = Assert.Single(Judge(f, Update("work/change"), repository, address));
        Assert.Contains("The public disclosure hold was applied.", notice, StringComparison.Ordinal);
        Assert.Contains(github ? "sign in through the host's provider" : "scan its history and revise its record",
            notice, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.PathReads);

        f.Adapter.Text = "Implements FIX-90.";
        GuardRefusedException refusal = Assert.Throws<GuardRefusedException>(() =>
            Judge(f, Update("work/change"), repository, address));
        Assert.Equal("guard.disclosure", refusal.Code);
        Assert.Contains("held work order FIX-90", refusal.Message, StringComparison.Ordinal);
        if (github)
        {
            Assert.Equal(2, reads.Count);
            Assert.All(reads, read => Assert.Contains("github.com/Example/estate", read));
        }
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Fact]
    public void AnInstalledGuardUsesTheSameLocationPublicRevisionAndKeepsItsCoveragePin()
    {
        using var f = new Fixture();
        Assert.True(f.Service.ExerciseCheckedPush(f.Push).Ok);
        string repositoryId = f.Entry("code")["repository"]!.GetValue<string>();
        RecordPassingHistory(f);
        RecordPublicRevision(f, repositoryId);
        HoldWork(f.Estate);
        string next = new('d', 40);
        f.Adapter.ChooseBase = recorded => Assert.Single(recorded);
        f.Scanner.Result = new("scanner", "1.2.3", Head + ".." + next, "passed", 0);
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        f.Provider.VisibilityReads.Clear();
        f.Adapter.Text = "Implements FIX-90.";
        int count = f.Estate.Load().Records.Count;

        GuardRefusedException refusal = Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/change", next, Head), repositoryId));
        Assert.Equal("guard.disclosure", refusal.Code);
        Assert.Equal("Example/widget", Assert.Single(f.Provider.VisibilityReads));
        Assert.Equal(Head, Assert.Single(f.Adapter.Recorded.Last()));
        Assert.Equal(1, f.Adapter.Pushes);
        Assert.Equal(count, f.Estate.Load().Records.Count);
    }

    [Fact]
    public void AnUndeclaredPublicRepositoryNeedsOneCompletedScan()
    {
        using var fixture = new Fixture();
        const string address = "https://github.com/Example/cover.git";
        int reads = 0;
        fixture.Service.Providers.Register(new GitHubPullRequestProvider(info =>
        {
            Assert.Contains("github.com/Example/cover", info.ArgumentList);
            reads++;
            return new(ProcessOutcome.Exited, true, 0, """{"nameWithOwner":"Example/cover","visibility":"PUBLIC"}""", "");
        }));
        SoftwareGuardDestinations.Register(fixture.Service.Providers);
        fixture.Estate.AdmitFileSigner();
        WriteOutcome registered = fixture.Service.NewRecord(new("resource", fixture.Estate.OperatorId,
            JsonDocument.Parse("""
                {"kind":"repository","name":"Book cover","role":"Source","location":{"url":"https://github.com/Example/cover.git"},"visibility":"public"}
                """).RootElement));
        Assert.True(registered.Ok, registered.Problem?.Message);
        string repository = registered.Written!.Id;
        RepositoryClones.Register(fixture.Estate.Estate.Id, repository, fixture.Estate.Root);

        GuardRefusedException refused = Assert.Throws<GuardRefusedException>(() =>
            Judge(fixture, Update("work/change"), repository, address));
        Assert.Equal("change.public-unscanned", refused.Code);
        Assert.Contains($"vericairn changes scan --history --repository {repository} --by {fixture.Estate.OperatorId}", refused.Message, StringComparison.Ordinal);
        Assert.EndsWith("One completed scan is enough, whatever it finds.", refused.Message, StringComparison.Ordinal);

        fixture.Adapter.HistorySnapshot = new(AdvertisedRefs, new("scanner", "1.2.3", AdvertisedRefs, "passed", 0), []);
        fixture.Adapter.ObservedHistory = AdvertisedRefs;
        ChangeResponse scan = fixture.Service.ChangesScan(new(null, fixture.Estate.OperatorId, repository));
        Assert.True(scan.Ok, scan.Message);
        RecordEnvelope receipt = fixture.Estate.Load().ById[scan.Operation!.Id];
        Assert.Equal(repository, receipt.Subject!.Id);
        Assert.Equal("Example/cover", receipt.Body.GetProperty("target").GetProperty("destination").GetString());
        Assert.Empty(Judge(fixture, Update("work/change"), repository, address));
        fixture.Adapter.ObservedHistory = MovedRefs;
        Assert.Empty(Judge(fixture, Update("work/change"), repository, address));
        Assert.Empty(fixture.Adapter.HistoryObservations);
        Assert.Equal(4, reads);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    [Fact]
    public void AnAlreadyPublicRepositoryNeedsAHistoryScanBeforeItsFirstGuardedPush()
    {
        using var f = new Fixture(visibility: "public");
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;

        AssertFirstPublicPushRefused(f, Update("work/change"));
        Assert.Empty(f.Estate.Load().OfType("operation"));
        Assert.Equal(0, f.Adapter.Pushes);
    }

    // A push that only deletes is judged as every other: one completed scan admits it. No refusal sends the person to the host's own page.
    [Theory]
    [InlineData("a deletion", true)]
    [InlineData("a deletion", false)]
    [InlineData("two deletions", true)]
    [InlineData("a deletion and an update", true)]
    [InlineData("an update and a deletion", false)]
    [InlineData("an update", false)]
    public void ADeletionNeedsNothingBeyondTheOneScan(string push, bool recordedPublic)
    {
        using var f = new Fixture(visibility: recordedPublic ? "public" : "private");
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        string deletion = $"(delete) {Zero} refs/heads/work/leaked {Head}\n";
        string updates = push switch
        {
            "a deletion" => deletion,
            "two deletions" => deletion + $"(delete) {Zero} refs/heads/work/older {Basis}\n",
            "a deletion and an update" => deletion + Update("work/change"),
            "an update and a deletion" => Update("work/change") + deletion,
            _ => Update("work/change"),
        };
        string command = $"vericairn changes scan --history --repository default --product {f.Product} --by {f.Estate.OperatorId}";

        GuardRefusedException refused = Assert.Throws<GuardRefusedException>(() => Judge(f, updates));

        Assert.Equal((recordedPublic ? "change.public-unscanned" : "change.visibility-mismatch", recordedPublic
            ? $"This repository is public, and no completed scan of its whole history is on record. Run {command}, then {(push.Contains("update", StringComparison.Ordinal) ? "commit its record on this branch, then push again" : "push again")}. "
                + "One completed scan is enough, whatever it finds."
            : "The host reports a public repository and its resource does not. Scan the history and record the repository as public. "
                + $"Run {command}, and revise the resource to public after a passing scan. "
                + "If only one branch other than the target, or only a tag, holds a finding, delete it at the host, then scan again. "
                + "If the target holds one, do not delete the target: keep the repository private at its host, or make it private there again. "
                + "Until the host and the record agree, the guard refuses a deletion too."), (refused.Code, refused.Message));
        RecordPassingHistory(f);
        if (!recordedPublic) RecordPublicRevision(f, f.Entry("code")["repository"]!.GetValue<string>());
        f.Adapter.ObservedHistory = MovedRefs;
        Assert.Empty(Judge(f, updates));
        Assert.Empty(f.Adapter.HistoryObservations);
    }

    // The scan writes its record into the estate. Another repository's clone has nothing to commit.
    [Fact]
    public void AnotherClonesPushIsNotToldToCommitTheScansRecord()
    {
        using var f = new Fixture(visibility: "public");
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        string elsewhere = Path.Combine(f.Estate.Root, "..", "another-clone");

        Assert.Contains(", then commit its record on this branch, then push again. ", Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/change"))).Message, StringComparison.Ordinal);
        GuardRefusedException refused = Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/change"), directory: elsewhere));

        Assert.Equal("change.public-unscanned", refused.Code);
        Assert.Contains($"--by {f.Estate.OperatorId}, then push again. ", refused.Message, StringComparison.Ordinal);
    }

    // The target's rule comes before the repository's visibility and its scan, whatever else the push carries.
    [Theory]
    [InlineData("its deletion", true)]
    [InlineData("its deletion", false)]
    [InlineData("its deletion after another", true)]
    [InlineData("its deletion after another", false)]
    [InlineData("its deletion after an update", false)]
    [InlineData("its update", false)]
    [InlineData("a tag of its name", false)]
    public void APushThatNamesTheTargetGetsTheTargetsOwnRefusal(string push, bool recordedPublic)
    {
        using var f = new Fixture(visibility: recordedPublic ? "public" : "private");
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        string deletion = $"(delete) {Zero} refs/heads/main {Basis}\n";
        string updates = push switch
        {
            "its deletion" => deletion,
            "its deletion after another" => $"(delete) {Zero} refs/heads/work/leaked {Head}\n" + deletion,
            "its deletion after an update" => Update("work/change") + deletion,
            "its update" => Update("main"),
            _ => $"(delete) {Zero} refs/tags/main {Head}\n",
        };

        GuardRefusedException refused = Assert.Throws<GuardRefusedException>(() => Judge(f, updates));

        Assert.Equal(push == "a tag of its name" ? "change.visibility-mismatch" : "guard.target", refused.Code);
        if (push == "a tag of its name") return;
        Assert.DoesNotContain("at the host", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("scan", refused.Message, StringComparison.Ordinal);
        Assert.Empty(f.Provider.VisibilityReads);
        Assert.Equal(0, f.Adapter.Preparations);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void APublicHookResourceNeedsItsOwnReceiptAlongsideADeclaredPrivateResource(bool hostReadable, bool caseAlias)
    {
        using var f = new Fixture();
        f.Estate.AdmitFileSigner();
        const string destination = "Example/edition";
        const string address = "https://github.com/" + destination + ".git";
        string declaredDestination = caseAlias ? "example/edition" : destination;
        RepositoryPublicationPolicyTests.RegisterGitHubHost(f.Service.Providers, destination, "PUBLIC");
        string publicRepository = Register("public", destination);
        string privateRepository = Register("private", declaredDestination);
        JsonObject entry = f.Entry("code");
        entry["provider"] = "github-pull-requests";
        entry["repository"] = privateRepository;
        string product = f.Declare(f.Product, entry);
        var reads = new List<string[]>();
        RepositoryPublicationPolicyTests.RegisterGitHubHost(f.Service.Providers, destination,
            hostReadable ? "PUBLIC" : null, reads);
        f.Adapter.HistorySnapshot = new(AdvertisedRefs, new("scanner", "1.2.3", AdvertisedRefs, "passed", 0), []);
        f.Adapter.ObservedHistory = AdvertisedRefs;

        Assert.Empty(f.Estate.Load().Current("operation"));
        RefuseWithoutPublicReceipt();

        ChangeResponse privateScan = f.Service.ChangesScan(new(product, f.Estate.OperatorId, "code"));
        Assert.True(privateScan.Ok, ScanDiagnostic(privateScan));
        RefuseWithoutPublicReceipt();

        ChangeResponse publicScan = f.Service.ChangesScan(new(null, f.Estate.OperatorId, publicRepository));
        Assert.True(publicScan.Ok, ScanDiagnostic(publicScan));
        RecordEnvelope receipt = f.Estate.Load().ById[publicScan.Operation!.Id];
        Assert.Equal(publicRepository, receipt.Subject!.Id);
        Assert.Equal(destination, receipt.Body.GetProperty("target").GetProperty("destination").GetString());
        Assert.Equal(address, f.Adapter.HistoryScans.Last());

        IReadOnlyList<string> notices = Judge(f, Update("work/change"), publicRepository, address);
        if (hostReadable)
            Assert.Empty(notices);
        else
            Assert.Contains("sign in through the host's provider", Assert.Single(notices), StringComparison.Ordinal);
        Assert.Empty(f.Adapter.HistoryObservations);
        Assert.Equal(3, reads.Count);
        Assert.All(reads, read => Assert.Contains("github.com/" + declaredDestination, read));
        Assert.Equal(0, f.Adapter.Pushes);

        void RefuseWithoutPublicReceipt()
        {
            GuardRefusedException refused = Assert.Throws<GuardRefusedException>(() =>
                Judge(f, Update("work/change"), publicRepository, address));
            Assert.Equal("change.public-unscanned", refused.Code);
            Assert.Contains($"--repository {publicRepository} --by {f.Estate.OperatorId}", refused.Message, StringComparison.Ordinal);
            Assert.Empty(f.Adapter.HistoryObservations);
        }

        static string ScanDiagnostic(ChangeResponse scan) => scan.Message + "\n"
            + string.Join("\n", scan.Problem?.Findings.Select(finding => $"{finding.Code}: {finding.Message}") ?? []);

        string Register(string visibility, string repositoryName)
        {
            WriteOutcome written = f.Service.NewRecord(new("resource", f.Estate.OperatorId, JsonSerializer.SerializeToElement(new
            {
                kind = "repository", name = "Edition " + visibility, role = "Source", location = new { github = repositoryName }, visibility,
            })));
            Assert.True(written.Ok, written.Problem?.Message);
            string id = written.Written!.Id;
            RepositoryClones.Register(f.Estate.Estate.Id, id, f.Estate.Root);
            return id;
        }
    }

    [Theory]
    [InlineData("PUBLIC", true)]
    [InlineData(null, true)]
    [InlineData(null, false)]
    public void AnUndeclaredPublicRecordRequiresItsOwnReceiptAlongsideAPrivateHookAndDeclaration(
        string? hostVisibility, bool hasVisibilityReader)
    {
        using var f = new Fixture();
        f.Estate.AdmitFileSigner();
        const string destination = "Example/edition";
        const string address = "https://github.com/" + destination + ".git";
        const string publicAddress = "https://github.com/example/edition";
        RepositoryPublicationPolicyTests.RegisterGitHubHost(f.Service.Providers, destination, "PUBLIC");
        string publicRepository = Register("Published edition", new { url = publicAddress }, "public");
        string hookRepository = Register("Hook edition", new { url = address }, "private");
        string declaredRepository = Register("Declared edition", new { github = destination }, "private");
        JsonObject entry = f.Entry("code");
        entry["provider"] = "github-pull-requests";
        entry["repository"] = declaredRepository;
        f.Declare(f.Product, entry);
        f.Reopen();
        SoftwareGuardDestinations.Register(f.Service.Providers);
        var reads = new List<string[]>();
        if (hasVisibilityReader)
            RepositoryPublicationPolicyTests.RegisterGitHubHost(f.Service.Providers, destination, hostVisibility, reads);
        else
            Assert.Null(f.Service.Providers.PullRequests("github-pull-requests"));

        f.Adapter.HistorySnapshot = new(AdvertisedRefs, new("scanner", "1.2.3", AdvertisedRefs, "passed", 0), []);
        f.Adapter.ObservedHistory = AdvertisedRefs;

        Assert.Empty(f.Estate.Load().Current("operation"));
        RefuseWithoutPublicReceipt();

        Scan(hookRepository);
        RefuseWithoutPublicReceipt();

        Scan(publicRepository);
        Assert.Equal(publicAddress, f.Adapter.HistoryScans.Last());
        IReadOnlyList<string> notices = Judge(f, Update("work/change"), hookRepository, address);
        if (hostVisibility is null)
            Assert.Contains("public disclosure hold was applied", Assert.Single(notices), StringComparison.Ordinal);
        else
            Assert.Empty(notices);
        Assert.Empty(f.Adapter.HistoryObservations);
        Assert.Equal(hasVisibilityReader ? 3 : 0, reads.Count);
        Assert.All(reads, read => Assert.Contains("github.com/" + destination, read));
        Assert.Equal(0, f.Adapter.Pushes);

        void RefuseWithoutPublicReceipt()
        {
            GuardRefusedException refused = Assert.Throws<GuardRefusedException>(() =>
                Judge(f, Update("work/change"), hookRepository, address));
            Assert.Equal("change.public-unscanned", refused.Code);
            Assert.Contains($"--repository {publicRepository} --by {f.Estate.OperatorId}", refused.Message, StringComparison.Ordinal);
            Assert.Empty(f.Adapter.HistoryObservations);
        }

        void Scan(string repository)
        {
            ChangeResponse scan = f.Service.ChangesScan(new(null, f.Estate.OperatorId, repository));
            Assert.True(scan.Ok, scan.Message);
            Assert.Equal(repository, f.Estate.Load().ById[scan.Operation!.Id].Subject!.Id);
        }

        string Register(string name, object location, string visibility)
        {
            WriteOutcome written = f.Service.NewRecord(new("resource", f.Estate.OperatorId, JsonSerializer.SerializeToElement(new
            {
                kind = "repository", name, role = "Source", location, visibility,
            })));
            Assert.True(written.Ok, written.Problem?.Message);
            string id = written.Written!.Id;
            RepositoryClones.Register(f.Estate.Estate.Id, id, f.Estate.Root);
            return id;
        }
    }

    // The four answers of a host: readable and public, readable and private, unreadable, and no installed reader.
    public static TheoryData<string, string, bool> CorrectedPublicRecords()
    {
        TheoryData<string, string, bool> rows = new();
        foreach (string record in new[] { "public record", "public record, declared elsewhere", "hook record", "declared record", "both records", "root commit" })
        foreach (string host in new[] { "PUBLIC", "PRIVATE", "unreadable", "no reader" })
        foreach (bool sameRepository in new[] { true, false })
            rows.Add(record, host, sameRepository);
        return rows;
    }

    [Theory]
    [MemberData(nameof(CorrectedPublicRecords))]
    public void APublicRecordThatMatchesInAnyFieldIsCorrectedBeforeThePush(string record, string host, bool sameRepository)
    {
        const string cover = "Example/cover";
        const string coverAddress = "https://github.com/example/cover";
        const string other = "Example/other";
        const string otherAddress = "https://github.com/example/other";
        const string mirror = "https://git.example.invalid/team/mirror.git";
        const string address = "https://github.com/Example/cover.git";
        using var f = new Fixture();
        f.Estate.AdmitFileSigner();
        SoftwareGuardDestinations.Register(f.Service.Providers);
        var root = new string('a', 40);
        (JsonObject published, JsonObject hook) = record switch
        {
            "hook record" => (new JsonObject { ["github"] = other }, new JsonObject { ["github"] = cover, ["url"] = otherAddress }),
            "declared record" => (new JsonObject { ["url"] = otherAddress }, new JsonObject { ["url"] = coverAddress }),
            "both records" => (new JsonObject { ["github"] = other, ["url"] = mirror }, new JsonObject { ["github"] = cover, ["url"] = mirror }),
            "root commit" => (new JsonObject { ["rootCommit"] = root }, new JsonObject { ["github"] = cover, ["rootCommit"] = root }),
            _ => (new JsonObject { ["github"] = other, ["url"] = coverAddress }, new JsonObject { ["github"] = cover }),
        };
        string publicRepository = Add("Published edition", published, "public");
        string hookRepository = Add("Hook edition", hook, "private");
        string named = hookRepository;
        if (record == "declared record")
        {
            named = Add("Declared edition", new JsonObject { ["github"] = cover, ["url"] = otherAddress }, "private");
            Declare(named);
        }
        else if (record == "public record, declared elsewhere")
        {
            Declare(publicRepository);
        }
        Host();

        GuardRefusedException refused = Assert.Throws<GuardRefusedException>(Push);

        Assert.Equal("guard.remote", refused.Code);
        Assert.DoesNotContain("changes scan", refused.Message, StringComparison.Ordinal);
        const string correct = " Correct that resource's location so that it names one repository, then push again.";
        Assert.Equal(record switch
        {
            "hook record" or "declared record" => $"Resource {named} names two repositories. Its location.url matches public resource {publicRepository} "
                + "and its location.github does not." + correct
                + $" If the repository was renamed, write its present name or address into public resource {publicRepository} too.",
            "both records" => $"Public resource {publicRepository} names two repositories. Its location.url matches resource {named} and its location.github does not. "
                + $"Resource {named} names two repositories. Its location.url matches public resource {publicRepository} and its location.github does not. "
                + "Correct both locations so that each resource names one repository, then push again.",
            "root commit" => $"Public resource {publicRepository} and resource {named} have the same root commit, and resource {publicRepository} holds no name or address. "
                + "A fork has the root commit of its source, so the records do not show whether both are the same repository. "
                + $"Write the repository's own name or address into resource {publicRepository}, then push again.",
            _ => $"Public resource {publicRepository} names two repositories. Its location.url matches resource {named} and its location.github does not." + correct,
        }, refused.Message);
        Assert.Equal(0, f.Adapter.Pushes);

        f.Adapter.HistorySnapshot = new(AdvertisedRefs, new("scanner", "1.2.3", AdvertisedRefs, "passed", 0), []);
        f.Adapter.ObservedHistory = AdvertisedRefs;
        if (!sameRepository)
        {
            // The two are different repositories. Each record that is wrong gives up the other's field.
            if (record is "hook record" or "declared record")
            {
                Correct(named, new JsonObject { ["github"] = cover, ["url"] = coverAddress });
                if (record == "declared record") Declare(f.Estate.Load().Latest(f.Estate.Load().ById[named]).Id);
            }
            else if (record == "root commit")
            {
                // A public resource takes a new location only after a scan of it, through a resource that is registered there.
                Scan(Add("Fork", new JsonObject { ["url"] = mirror }, "private"));
                Correct(publicRepository, new JsonObject { ["url"] = mirror, ["rootCommit"] = root });
            }
            else
            {
                Correct(publicRepository, new JsonObject { ["github"] = other, ["url"] = otherAddress });
            }
            if (host == "PUBLIC")
            {
                // No record says public any more, and the host does. The hook's own record is the one to scan and publish.
                GuardRefusedException mismatch = Assert.Throws<GuardRefusedException>(Push);
                Assert.Equal("change.visibility-mismatch", mismatch.Code);
                Assert.DoesNotContain(publicRepository, mismatch.Message, StringComparison.Ordinal);
            }
            else
            {
                AssertAdmitted();
            }
            return;
        }

        // Both are one repository, as after a rename. The public resource takes its present location and then needs its own scan.
        if (record is "hook record" or "declared record")
        {
            Correct(named, new JsonObject { ["github"] = cover, ["url"] = coverAddress });
            if (record == "declared record") Declare(f.Estate.Load().Latest(f.Estate.Load().ById[named]).Id);
        }
        Scan(hookRepository);
        Correct(publicRepository, new JsonObject { ["github"] = cover });
        GuardRefusedException unscanned = Assert.Throws<GuardRefusedException>(Push);
        Assert.Equal("change.public-unscanned", unscanned.Code);
        string present = f.Estate.Load().Latest(f.Estate.Load().ById[publicRepository]).Id;
        Assert.Contains($"--repository {present} --by {f.Estate.OperatorId}", unscanned.Message, StringComparison.Ordinal);
        Scan(present);
        AssertAdmitted();

        IReadOnlyList<string> Push() => Judge(f, Update("work/change"), hookRepository, address);

        void AssertAdmitted()
        {
            IReadOnlyList<string> notices = Push();
            if (host is "unreadable" or "no reader")
                Assert.Contains("public disclosure hold was applied", Assert.Single(notices), StringComparison.Ordinal);
            else
                Assert.Empty(notices);
            Assert.Equal(0, f.Adapter.Pushes);
        }

        // The runtime that records a correction or a scan reads the host, whatever the hook can read.
        void Host(bool readable = false)
        {
            f.Reopen();
            SoftwareGuardDestinations.Register(f.Service.Providers);
            if (host == "no reader" && !readable)
                Assert.Null(f.Service.Providers.PullRequests("github-pull-requests"));
            else
                RepositoryPublicationPolicyTests.RegisterGitHubHost(f.Service.Providers, cover,
                    host is "PUBLIC" or "PRIVATE" ? host : readable ? "PRIVATE" : null);
        }

        string Add(string name, JsonObject location, string visibility)
        {
            // An earlier runtime can have recorded a public resource without its own destination.
            string id = f.Estate.Add("resource", f.Estate.OperatorId, new JsonObject
            {
                ["kind"] = "repository", ["name"] = name, ["role"] = "Source", ["location"] = location, ["visibility"] = visibility,
            }.ToJsonString()).Id;
            RepositoryClones.Register(f.Estate.Estate.Id, id, f.Estate.Root);
            return id;
        }

        void Declare(string repository)
        {
            JsonObject entry = f.Entry("code");
            entry["provider"] = "github-pull-requests";
            entry["repository"] = repository;
            EstateModel model = f.Estate.Load();
            f.Declare(model.Latest(model.ById[f.Product]).Id, entry);
        }

        void Correct(string repository, JsonObject location)
        {
            Host(readable: true);
            EstateModel model = f.Estate.Load();
            RecordEnvelope latest = model.Latest(model.ById[repository]);
            JsonObject body = JsonNode.Parse(latest.Body.GetRawText())!.AsObject();
            body["location"] = location;
            WriteOutcome written = f.Service.NewRecord(new("resource", f.Estate.OperatorId, JsonSerializer.SerializeToElement(body), Supersedes: latest.Id));
            Assert.True(written.Ok, written.Problem?.Message);
            RepositoryClones.Register(f.Estate.Estate.Id, written.Written!.Id, f.Estate.Root);
            Host();
        }

        void Scan(string repository)
        {
            Host(readable: true);
            ChangeResponse scan = f.Service.ChangesScan(new(null, f.Estate.OperatorId, repository));
            Assert.True(scan.Ok, scan.Message);
            Host();
        }
    }

    [Fact]
    public void APublicRecordOfThePushedRepositoryAsksForItsScanBesideOneThatNamesTwo()
    {
        const string address = "https://github.com/Example/cover.git";
        using var f = new Fixture();
        f.Estate.AdmitFileSigner();
        SoftwareGuardDestinations.Register(f.Service.Providers);
        string two = Add("""{"github":"Example/other","url":"https://github.com/Example/cover"}""", "public");
        string own = Add("""{"url":"https://github.com/example/cover","rootCommit":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}""", "public");
        string hook = Add("""{"github":"Example/cover"}""", "private");

        GuardRefusedException refused = Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/change"), hook, address));

        Assert.Equal("change.public-unscanned", refused.Code);
        Assert.Contains("--repository " + own, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(two, refused.Message, StringComparison.Ordinal);
        f.Adapter.HistorySnapshot = new(AdvertisedRefs, new("scanner", "1.2.3", AdvertisedRefs, "passed", 0), []);
        f.Adapter.ObservedHistory = AdvertisedRefs;
        Assert.True(f.Service.ChangesScan(new(null, f.Estate.OperatorId, own)).Ok);
        Assert.Contains("public disclosure hold was applied",
            Assert.Single(Judge(f, Update("work/change"), hook, address)), StringComparison.Ordinal);

        string Add(string location, string visibility)
        {
            string id = f.Estate.Add("resource", f.Estate.OperatorId, $$"""
                {"kind":"repository","name":"Edition","role":"Source","location":{{location}},"visibility":"{{visibility}}"}
                """).Id;
            RepositoryClones.Register(f.Estate.Estate.Id, id, f.Estate.Root);
            return id;
        }
    }

    [Theory]
    [InlineData("""{"github":"Example/source","rootCommit":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}""", "repository")]
    [InlineData("""{"rootCommit":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"}""", "repository")]
    [InlineData("""{"url":"https://github.com/Example/cover"}""", "service")]
    public void AForksPublicSourceOrAnotherKindOfRecordHoldsNoPush(string location, string kind)
    {
        using var f = new Fixture();
        SoftwareGuardDestinations.Register(f.Service.Providers);
        f.Estate.Add("resource", f.Estate.OperatorId, $$"""
            {"kind":"{{kind}}","name":"Published source","role":"Source","location":{{location}},"visibility":"public"}
            """);
        string hook = f.Estate.Add("resource", f.Estate.OperatorId, """
            {"kind":"repository","name":"Fork","role":"Source","location":{"github":"Example/cover","rootCommit":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},"visibility":"private"}
            """).Id;

        Assert.Contains("public disclosure hold was applied",
            Assert.Single(Judge(f, Update("work/change"), hook, "https://github.com/Example/cover.git")), StringComparison.Ordinal);
    }

    [Fact]
    public void AHookRecordWithOnlyARootCommitIsAskedForItsOwnLocationBesideAPublicRecordWithTheSameOne()
    {
        const string location = "https://git.example.invalid/team/fork.git";
        var root = new string('a', 40);
        using var f = new Fixture();
        SoftwareGuardDestinations.Register(f.Service.Providers);
        f.Service.Providers.RegisterIfAbsent(new RootGuardDestination());
        string published = f.Estate.Add("resource", f.Estate.OperatorId, $$"""
            {"kind":"repository","name":"Source","role":"Source","location":{"github":"Example/source","rootCommit":"{{root}}"},"visibility":"public"}
            """).Id;
        string hook = f.Estate.Add("resource", f.Estate.OperatorId, $$"""
            {"kind":"repository","name":"Fork","role":"Source","location":{"rootCommit":"{{root}}"},"visibility":"private"}
            """).Id;

        GuardRefusedException refused = Assert.Throws<GuardRefusedException>(() =>
            Judge(f, Update("work/change"), hook, RootGuardDestination.Prefix + root));

        Assert.Equal("guard.remote", refused.Code);
        Assert.Equal($"Public resource {published} and resource {hook} have the same root commit, and resource {hook} holds no name or address. "
            + "A fork has the root commit of its source, so the records do not show whether both are the same repository. "
            + $"Write the repository's own name or address into resource {hook}, then push again.", refused.Message);
        WriteOutcome located = f.Service.NewRecord(new("resource", f.Estate.OperatorId, JsonSerializer.SerializeToElement(new
        {
            kind = "repository", name = "Fork", role = "Source", location = new { url = location, rootCommit = root }, visibility = "private",
        }), Supersedes: hook));
        Assert.True(located.Ok, located.Problem?.Message);
        Assert.Contains("public disclosure hold was applied",
            Assert.Single(Judge(f, Update("work/change"), hook, location)), StringComparison.Ordinal);
    }

    private sealed class RootGuardDestination : IGuardDestinationProvider
    {
        internal const string Prefix = "https://archive.example.invalid/";

        public string Provider => "archive";

        public GuardDestination? Resolve(JsonElement location) => !location.TryGetProperty("url", out _) && !location.TryGetProperty("github", out _)
            && location.TryGetProperty("rootCommit", out JsonElement root) ? new(Prefix + root.GetString(), null) : null;

        public bool LocationsMatch(JsonElement first, JsonElement second) => Resolve(first) is { } resolved && resolved == Resolve(second);

        public bool MatchesSource(JsonElement location, string identity, string? address) => false;

        public string? MatchGuardAddress(string expectedAddress, string suppliedAddress) =>
            expectedAddress == suppliedAddress ? expectedAddress : null;
    }

    [Fact]
    public void APublicRecordDeclaredForAProviderThatCannotScanItNamesItsDeclaration()
    {
        const string address = "https://github.com/Example/edition.git";
        using var f = new Fixture();
        f.Estate.AdmitFileSigner();
        SoftwareGuardDestinations.Register(f.Service.Providers);
        RepositoryPublicationPolicyTests.RegisterGitHubHost(f.Service.Providers, "Example/edition", "PUBLIC");
        string published = Add("""{"github":"Example/edition"}""", "public");
        string hook = Add("""{"url":"https://github.com/Example/edition"}""", "private");
        JsonObject entry = f.Entry("code");
        entry["repository"] = published;
        entry["provider"] = "git";
        string product = f.Declare(f.Product, entry);

        GuardRefusedException refused = Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/change"), hook, address));

        Assert.Equal("guard.remote", refused.Code);
        Assert.Equal($"Public resource {published} names the repository pushed to, and its history cannot be scanned there. "
            + "The declared pull-request provider is unavailable. Correct the provider that the product declares, then try again. "
            + $"If no installed provider serves the repository's host, it needs no declaration: remove changes from product {product}.",
            refused.Message);
        entry["provider"] = "github-pull-requests";
        product = f.Declare(product, entry);
        f.Adapter.HistorySnapshot = new(AdvertisedRefs, new("scanner", "1.2.3", AdvertisedRefs, "passed", 0), []);
        f.Adapter.ObservedHistory = AdvertisedRefs;
        ChangeResponse scan = f.Service.ChangesScan(new(product, f.Estate.OperatorId, "code"));
        Assert.True(scan.Ok, scan.Message);
        Assert.Empty(Judge(f, Update("work/change"), hook, address));

        string Add(string location, string visibility)
        {
            string id = f.Estate.Add("resource", f.Estate.OperatorId, $$"""
                {"kind":"repository","name":"Edition","role":"Source","location":{{location}},"visibility":"{{visibility}}"}
                """).Id;
            RepositoryClones.Register(f.Estate.Estate.Id, id, f.Estate.Root);
            return id;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AGuardedPushOfADeclaredAddressNamesTheSameWayAsItsScan(bool declaredProviderCanScan)
    {
        const string address = "https://github.com/Example/edition.git";
        const string provider = "github-pull-requests";
        using var f = new Fixture();
        f.Estate.AdmitFileSigner();
        RepositoryPublicationPolicyTests.RegisterGitHubHost(f.Service.Providers, "Example/edition", "PRIVATE");
        string repository = Register(new JsonObject { ["url"] = address }, supersedes: null);
        JsonObject entry = f.Entry("code");
        entry["repository"] = repository;
        entry["provider"] = declaredProviderCanScan ? provider : "git";
        string product = f.Declare(f.Product, entry);

        GuardRefusedException refused = Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/change"), repository, address));
        ChangeResponse scan = f.Service.ChangesScan(new(product, f.Estate.OperatorId, "code"));

        Assert.Equal("guard.remote", refused.Code);
        Assert.Equal("change.history-scan", scan.Problem?.Code);
        Assert.StartsWith(refused.Message + " ", scan.Problem!.Message, StringComparison.Ordinal);
        string withoutDeclaration = $" If no installed provider serves the repository's host, it needs no declaration: remove changes from product {product}.";
        if (declaredProviderCanScan)
        {
            Assert.Equal("The declared provider cannot identify exactly one destination from this repository resource. "
                + "Record the repository in exactly one field that this provider reads: location.github. "
                + "Then point the product declaration to the revised resource, register its clone and try again." + withoutDeclaration, refused.Message);
            entry["repository"] = Register(new JsonObject { ["url"] = address, ["github"] = "Example/edition" }, supersedes: repository);
        }
        else
        {
            Assert.Equal("The declared pull-request provider is unavailable. Correct the provider that the product declares, then try again."
                + withoutDeclaration, refused.Message);
            entry["provider"] = provider;
            product = f.Declare(product, entry);
            Assert.Contains("location.github", Assert.Throws<GuardRefusedException>(() =>
                Judge(f, Update("work/change"), repository, address)).Message, StringComparison.Ordinal);
            entry["repository"] = Register(new JsonObject { ["github"] = "Example/edition" }, supersedes: repository);
        }
        product = f.Declare(product, entry);

        // The installed hook still names the resource that it was enrolled with.
        Assert.Empty(Judge(f, Update("work/change"), repository, address));
        f.Adapter.HistorySnapshot = new(AdvertisedRefs, new("scanner", "1.2.3", AdvertisedRefs, "passed", 0), []);
        ChangeResponse scanned = f.Service.ChangesScan(new(product, f.Estate.OperatorId, "code"));
        Assert.True(scanned.Ok, scanned.Message);

        string Register(JsonObject location, string? supersedes)
        {
            WriteOutcome written = f.Service.NewRecord(new("resource", f.Estate.OperatorId, JsonSerializer.SerializeToElement(new
            {
                kind = "repository", name = "Edition", role = "Source", location, visibility = "private",
            }), Supersedes: supersedes));
            Assert.True(written.Ok, written.Problem?.Message);
            RepositoryClones.Register(f.Estate.Estate.Id, written.Written!.Id, f.Estate.Root);
            return written.Written.Id;
        }
    }

    // No installed provider serves this host, so no provider that a product can declare leads out. The declaration has to go.
    [Theory]
    [InlineData("git", true)]
    [InlineData("github-pull-requests", true)]
    [InlineData("git", false)]
    [InlineData("github-pull-requests", false)]
    public void ARepositoryOnAHostWithoutAProviderIsAdmittedWithoutItsDeclaration(string provider, bool onlyDeclaration)
    {
        const string address = "https://git.example.invalid/team/source.git";
        using var f = new Fixture();
        f.Estate.AdmitFileSigner();
        SoftwareGuardDestinations.Register(f.Service.Providers);
        RepositoryPublicationPolicyTests.RegisterGitHubHost(f.Service.Providers, "Example/widget", "PRIVATE");
        WriteOutcome registered = f.Service.NewRecord(new("resource", f.Estate.OperatorId, JsonSerializer.SerializeToElement(new
        {
            kind = "repository", name = "Source", role = "Source", location = new { url = address }, visibility = "private",
        })));
        Assert.True(registered.Ok, registered.Problem?.Message);
        string repository = registered.Written!.Id;
        RepositoryClones.Register(f.Estate.Estate.Id, repository, f.Estate.Root);
        JsonObject entry = f.Entry("elsewhere");
        entry["repository"] = repository;
        entry["provider"] = provider;
        string product = onlyDeclaration ? f.Declare(f.Product, entry) : f.Declare(f.Product, f.Entry("code"), entry);

        GuardRefusedException refused = Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/change"), repository, address));

        Assert.Equal("guard.remote", refused.Code);
        Assert.EndsWith(" If no installed provider serves the repository's host, it needs no declaration: remove "
            + (onlyDeclaration ? "changes" : "the entry elsewhere of changes.repositories") + $" from product {product}.",
            refused.Message, StringComparison.Ordinal);
        JsonObject body = JsonNode.Parse(f.Estate.Load().ById[product].Body.GetRawText())!.AsObject();
        JsonArray entries = body["changes"]!["repositories"]!.AsArray();
        if (onlyDeclaration) body.Remove("changes");
        else entries.Remove(entries.Single(row => row!["key"]!.GetValue<string>() == "elsewhere"));
        WriteOutcome revised = f.Service.NewRecord(new("product", f.Estate.OperatorId, JsonSerializer.SerializeToElement(body), Supersedes: product));
        Assert.True(revised.Ok, revised.Problem?.Message + string.Concat(revised.Problem?.Findings.Select(finding => finding.Message) ?? []));
        Assert.Contains("If it is public, scan its history", Assert.Single(Judge(f, Update("work/change"), repository, address)), StringComparison.Ordinal);
    }

    [Fact]
    public void AnAlreadyPublicGitHubGuardStillNeedsItsScanWithoutTheVisibilityProvider()
    {
        using var f = new Fixture(visibility: "public");
        JsonObject entry = f.Entry("code");
        entry["provider"] = "github-pull-requests";
        f.Declare(f.Product, entry);
        Assert.Null(f.Service.Providers.PullRequests("github-pull-requests"));

        Assert.Equal("guard.remote", Assert.Throws<GuardRefusedException>(() =>
            Judge(f, Update("work/change"), remote: "https://github.com/Example/other.git")).Code);
        AssertFirstPublicPushRefused(f, Update("work/change"), "https://github.com/Example/widget.git");
    }

    // The scan on record is incomplete first, and admits nothing. One completed scan then does, whatever the host shows since.
    [Fact]
    public void TheFirstPublicGuardedPushRequiresWorkflowPolicyBeforeTheHistoryScan()
    {
        using var f = new Fixture(visibility: "public");
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        f.Estate.AdmitFileSigner();
        f.Adapter.HistorySnapshot = new(AdvertisedRefs, new("scanner", "1.2.3", AdvertisedRefs, "incomplete", null), []);
        Assert.NotNull(f.Service.ChangesScan(new(f.Product, f.Estate.OperatorId)).Operation);
        f.Adapter.WorkflowCheck = () => "The workflow declares write-all permissions.";
        string update = Update("work/change");
        int records = f.Estate.Load().Records.Count;

        GuardRefusedException policyRefusal = Assert.Throws<GuardRefusedException>(() => Judge(f, update));

        Assert.Equal("guard.workflow", policyRefusal.Code);

        f.Adapter.WorkflowCheck = null;
        AssertFirstPublicPushRefused(f, update);
        Assert.Equal(records, f.Estate.Load().Records.Count);

        RecordPassingHistory(f, admitSigner: false);
        f.Adapter.ObservedHistory = MovedRefs;
        Assert.Empty(Judge(f, update));
        Assert.Equal(3, f.Adapter.WorkflowChecks.Count);
        Assert.Empty(f.Adapter.HistoryObservations);
        Assert.Equal(0, f.Adapter.Pushes);
        Assert.Equal(records + 1, f.Estate.Load().Records.Count);
    }

    [Fact]
    public void AGuardScansOnlyTheOutgoingRangeAfterScanGatedPublicationAndRefMovement()
    {
        using var f = new Fixture();
        string repository = f.Entry("code")["repository"]!.GetValue<string>();
        RecordPassingHistory(f);
        RecordPublicRevision(f, repository);
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        f.Adapter.ObservedHistory = MovedRefs;
        int records = f.Estate.Load().Records.Count;
        int scans = 0;
        f.Scanner.BeforeScan = () => scans++;
        f.Reopen();

        Assert.Empty(Judge(f, Update("work/change")));

        Assert.Equal(1, scans);
        Assert.Empty(f.Adapter.HistoryObservations);
        Assert.Equal(0, f.Adapter.Pushes);
        Assert.Equal(records, f.Estate.Load().Records.Count);
    }

    [Fact]
    public void AGuardScansOnlyTheOutgoingRangeAfterTheFirstCheckedPublicPush()
    {
        using var f = new Fixture(visibility: "public");
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        RecordPassingHistory(f);
        ChangeResponse checkedPush = f.Service.ExerciseCheckedPush(f.Push);
        Assert.True(checkedPush.Ok, checkedPush.Message);
        Assert.NotNull(checkedPush.Observation);
        f.Adapter.ObservedHistory = MovedRefs;
        string next = new('d', 40);
        f.Adapter.ChooseBase = recorded => Assert.Single(recorded);
        f.Scanner.Result = new("scanner", "1.2.3", Head + ".." + next, "passed", 0);
        int scans = 0;
        f.Scanner.BeforeScan = () => scans++;

        Assert.Empty(Judge(f, Update("work/change", next, Head)));

        Assert.Equal(1, scans);
        Assert.Empty(f.Adapter.HistoryObservations);
        Assert.Equal(Head, Assert.Single(f.Adapter.Recorded.Last()));
        Assert.Equal(1, f.Adapter.Pushes);
    }

    private static void AssertFirstPublicPushRefused(Fixture f, string update, string? remote = null)
    {
        GuardRefusedException refusal = Assert.Throws<GuardRefusedException>(() => Judge(f, update, remote: remote));
        Assert.Equal("change.public-unscanned", refusal.Code);
        Assert.Contains("vericairn changes scan --history", refusal.Message, StringComparison.Ordinal);
    }

    private static void RecordPassingHistory(Fixture f, bool admitSigner = true)
    {
        if (admitSigner) f.Estate.AdmitFileSigner();
        f.Adapter.HistorySnapshot = new(AdvertisedRefs, new("scanner", "1.2.3", AdvertisedRefs, "passed", 0), []);
        f.Adapter.ObservedHistory = AdvertisedRefs;
        ChangeResponse scanned = f.Service.ChangesScan(new(f.Product, f.Estate.OperatorId));
        Assert.True(scanned.Ok, scanned.Message);
    }

    private static void RecordPublicRevision(Fixture f, string repository)
    {
        JsonObject revision = JsonNode.Parse(f.Estate.Load().ById[repository].Body.GetRawText())!.AsObject();
        revision["visibility"] = "public";
        WriteOutcome published = f.Service.NewRecord(new("resource", f.Estate.OperatorId, JsonSerializer.SerializeToElement(revision), Supersedes: repository));
        Assert.True(published.Ok, published.Problem?.Message);
        f.Adapter.HistoryObservations.Clear();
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
        HoldWork(estate);
        var adapter = new TestPushAdapter { GuardDefaultBranch = "unrelated", Text = "Implements FIX-90." };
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
    [InlineData("public", "Implements FIX-90.", "guard.disclosure")]
    [InlineData("public", null, "guard.disclosure")]
    [InlineData("public", "An unrelated change.", "change.public-unscanned")]
    [InlineData("private", "Implements FIX-90.", null)]
    public void TheGuardUsesTheCheckedPushDisclosureHold(string visibility, string? text, string? problem)
    {
        using var f = new Fixture(visibility: visibility);
        HoldWork(f.Estate);
        f.Adapter.Text = text;

        if (problem is null) Assert.Empty(Judge(f, Update("work/change")));
        else Assert.Equal(problem, Assert.Throws<GuardRefusedException>(() => Judge(f, Update("work/change"))).Code);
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
        string decision = Approve(f, signing.Signer);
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
        string decision = Approve(f, signing.Signer);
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
        string decision = Approve(f, signing.Signer);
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
        string decision = Approve(f, signing.Signer);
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
        string decision = Approve(f, signing.Signer);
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
        string decision = Approve(f, signing.Signer);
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
        IRecordSigner signer = f.Estate.AdmitFileSigner();
        RecordPassingHistory(f, admitSigner: false);
        string decision = Approve(f, signer);
        JsonObject code = f.Entry("code");
        code["settings"] = JsonNode.Parse(
            """{"requiresReader":true,"messages":{"blockedTerms":"refuse"},"guard":{"tags":"allowed"}}""");
        code["relaxations"] = new JsonArray(Approval("guard.tags", decision));
        f.Declare(f.Product, signer, code);
        HoldWork(f.Estate);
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
        IRecordSigner signer = f.Estate.AdmitFileSigner();
        RecordPassingHistory(f, admitSigner: false);
        Declare(f.Estate, signer, "commit-messages", Rule("messages", CommitMessages.Kind, new() { ["trailer"] = Trailer }));
        string decision = Approve(f, signer);
        JsonObject code = f.Entry("code");
        code["settings"] = JsonNode.Parse("""{"requiresReader":true,"guard":{"state":"off"}}""");
        code["relaxations"] = new JsonArray(Approval("guard.state", decision));
        f.Declare(f.Product, signer, code);
        HoldWork(f.Estate);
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

    private static void HoldWork(TestEstate estate) =>
        estate.Add("work-order", estate.OperatorId, """
            {"key":"FIX-90","kind":"ordinary","title":"Widget cache fix","intent":"Repair the widget cache.","scope":["Repair the cache."],"exitQuestion":"Is it closed?","inputs":[],"deliverables":["The fix"],"disclosure":"held"}
            """);

    private static string Approve(Fixture fixture, IRecordSigner signer) =>
        fixture.Estate.Add("decision", fixture.Estate.OperatorId, $$"""
            {"title":"Approve repository settings","statement":"Approve these settings.","summary":"Permit the declared relaxation.",
             "synthesis":"The operator reviewed the effects.","effects":["Apply the approved repository setting."],"affects":[],
             "decidedBy":"{{fixture.Estate.OperatorId}}","decidedAt":"2026-10-13T12:00:00Z","stake":"low",
             "notAuthorized":[]}
            """, signer: signer).Id;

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

    internal static IReadOnlyList<string> Judge(Fixture fixture, string updates, string? repository = null, string? remote = null,
        string? directory = null)
    {
        repository ??= fixture.Entry("code")["repository"]!.GetValue<string>();
        remote ??= fixture.Provider.PushRemote("Example/widget");
        SoftwareGuardDestinations.Register(fixture.Service.Providers);
        fixture.Service.Providers.RegisterIfAbsent(new MemoryGuardDestination(fixture.Provider));
        using EstateService readOnly = EstateService.OpenReadOnly(fixture.Estate.Root);
        readOnly.Providers = fixture.Service.Providers;
        using var input = new StringReader(updates);
        return readOnly.ChangesGuard(repository, directory ?? fixture.Estate.Root, remote, GitPrePushUpdates.Read(input, includeTags: true));
    }
}
