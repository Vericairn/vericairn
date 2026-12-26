// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// What the scan of a history and the guard advise about a branch that holds a finding, followed word for word in real repositories. The
/// rows on a held work order need no scanner. The others scan with the installed gitleaks and are skipped without one.
/// </summary>
public sealed class HistoryScanAdviceTests : IDisposable
{
    private const string HeldKey = "FIX-90";
    private const string Advice = "If only one branch other than the target, or only a tag, holds a finding, delete it at the host, then scan again. "
        + "If the target holds one, do not delete the target: keep the repository private at its host, or make it private there again.";
    private static readonly string None = new('0', 40);

    private readonly string root = Path.Combine(Path.GetTempPath(), "advice-" + Guid.NewGuid().ToString("N"));

    private string Clone => Path.Combine(root, "clone");
    private string Remote => Path.Combine(root, "remote.git");

    // While the record says private and the host public, the guard refuses every push, the deletion of the leaked branch too.
    [Theory]
    [InlineData("held work order")]
    [InlineData("credential")]
    public void ALeakedBranchIsDeletedAtTheHostBeforeTheRecordBecomesPublic(string finding)
    {
        ISecretScanner scanner = Scanner(finding);
        string basis = Start();
        string leaked = Leak(finding, basis);
        using ChangesFlowTests.Fixture fixture = Open("private", scanner);
        string next = Commit(basis, "Reviewed content.", "Add reviewed content");
        string push = Update("refs/heads/topic", next), deletion = $"(delete) {None} refs/heads/leaked {leaked}\n";

        foreach (string updates in new[] { push, deletion })
        {
            GuardRefusedException refused = Refused(fixture, updates);
            Assert.Equal("change.visibility-mismatch", refused.Code);
            Assert.EndsWith(Advice + " Until the host and the record agree, the guard refuses a deletion too.", refused.Message, StringComparison.Ordinal);
        }
        // The refusal of the deletion lasts until the host and the record agree, and a host that is private again agrees too.
        fixture.Provider.Memory.HostVisibility = RepositoryVisibility.Private;
        Assert.Empty(Judge(fixture, deletion));
        fixture.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        ChangeResponse found = Scan(fixture);
        Assert.Equal(leaked, Assert.Single(found.HistoryFindings!).ObjectId);
        Assert.Contains(Advice, found.Message, StringComparison.Ordinal);

        // The person deletes the branch on the host's own page. Nothing passes through the clone.
        Git(Remote, "update-ref", "-d", "refs/heads/leaked", leaked);
        ChangeResponse passed = Scan(fixture);
        Assert.True(passed.Ok, passed.Message);
        WriteOutcome published = Publish(fixture);
        Assert.True(published.Ok, published.Problem?.Message);

        Assert.Empty(Judge(fixture, push));
        Git(Clone, "push", "--quiet", "--", Remote, next + ":refs/heads/topic");
        Assert.Equal(next, Git(Remote, "rev-parse", "refs/heads/topic"));
    }

    // Review 1360: the most ordinary finding stands on the only branch. Deleting it would leave an empty remote, whose scan passes.
    [Theory]
    [InlineData("held work order")]
    [InlineData("credential")]
    public void ATargetWithAFindingIsKeptAndItsRepositoryStaysPrivate(string finding)
    {
        ISecretScanner scanner = Scanner(finding);
        string leaked = Leak(finding, Start(), "main");
        using ChangesFlowTests.Fixture fixture = Open("private", scanner);
        fixture.Provider.Memory.HostVisibility = RepositoryVisibility.Private;
        Assert.Equal(leaked + "\trefs/heads/main", Git(Clone, "ls-remote", "--refs", "--", Remote));

        ChangeResponse found = Scan(fixture);
        Assert.Equal(leaked, Assert.Single(found.HistoryFindings!).ObjectId);
        Assert.Contains(Advice, found.Message, StringComparison.Ordinal);
        Assert.False(Publish(fixture).Ok);

        // The person keeps the repository private, and work goes on from the target as it is.
        string push = Update("refs/heads/topic", Commit(leaked, "Reviewed content.", "Add reviewed content"));
        Assert.Empty(Judge(fixture, push));

        // The host shows it to the public after all: the guard says the same, and the way back is the one it names.
        fixture.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        GuardRefusedException refused = Refused(fixture, push);
        Assert.Equal("change.visibility-mismatch", refused.Code);
        Assert.Contains(Advice, refused.Message, StringComparison.Ordinal);
        fixture.Provider.Memory.HostVisibility = RepositoryVisibility.Private;
        Assert.Empty(Judge(fixture, push));
    }

    // The scan of a push covers every commit that the target does not hold, also those that the host already shows.
    [Theory]
    [InlineData("held work order", "guard.disclosure")]
    [InlineData("credential", "guard.scan")]
    public void ABranchWithAFindingThatTheTargetLacksTakesNoPushAndANewOneFromTheTargetDoes(string finding, string code)
    {
        ISecretScanner scanner = Scanner(finding);
        string basis = Start();
        string leaked = Leak(finding, basis);
        using ChangesFlowTests.Fixture fixture = Open("public", scanner);
        ChangeResponse found = Scan(fixture);
        Assert.Equal(leaked, Assert.Single(found.HistoryFindings!).ObjectId);
        Assert.Contains("The findings do not hold a push, unless its branch has one that the target does not have. Then start a new branch from the target. ",
            found.Message, StringComparison.Ordinal);

        string more = Commit(leaked, "Reviewed content.", "Add reviewed content");
        string removed = Git(Clone, "commit-tree", basis + "^{tree}", "-p", leaked, "-m", "Take the content out");
        Assert.Equal(code, Refused(fixture, Update("refs/heads/leaked", more, leaked)).Code);
        Assert.Equal(code, Refused(fixture, Update("refs/heads/leaked", removed, leaked)).Code);
        Assert.Equal(code, Refused(fixture, Update("refs/heads/from-leaked", more)).Code);

        string fresh = Commit(basis, "Reviewed content.", "Add reviewed content");
        Assert.Empty(Judge(fixture, Update("refs/heads/topic", fresh)));
        Assert.Empty(Judge(fixture, $"(delete) {None} refs/heads/leaked {leaked}\n"));
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) WorkspaceCleanup.Delete(root);
    }

    private static string Update(string name, string head, string? remoteHead = null) => $"refs/heads/local {head} {name} {remoteHead ?? None}\n";

    private static ChangeResponse Scan(ChangesFlowTests.Fixture fixture) => fixture.Service.ChangesScan(new(fixture.Product, fixture.Estate.OperatorId));

    // Revises the one repository resource to public.
    private static WriteOutcome Publish(ChangesFlowTests.Fixture fixture)
    {
        RecordEnvelope repository = Assert.Single(fixture.Estate.Load().Current("resource"));
        JsonObject body = JsonNode.Parse(repository.Body.GetRawText())!.AsObject();
        body["visibility"] = "public";
        return fixture.Service.NewRecord(new("resource", fixture.Estate.OperatorId, JsonSerializer.SerializeToElement(body), Supersedes: repository.Id));
    }

    private IReadOnlyList<string> Judge(ChangesFlowTests.Fixture fixture, string updates) =>
        GuardJudgmentTests.Judge(fixture, updates, remote: Remote, directory: Clone);

    private GuardRefusedException Refused(ChangesFlowTests.Fixture fixture, string updates) =>
        Assert.Throws<GuardRefusedException>(() => Judge(fixture, updates));

    private static ISecretScanner Scanner(string finding)
    {
        if (finding != "credential") return new PassingScanner();
        string? gitleaks = Environment.GetEnvironmentVariable("VERICAIRN_TEST_GITLEAKS");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(gitleaks), "Set VERICAIRN_TEST_GITLEAKS to an installed gitleaks of at least 8.25.0.");
        return new GitleaksScanner(info =>
        {
            if (info.FileName == "gitleaks") info.FileName = gitleaks!;
            return BoundedProcess.Run(info, TestTiming.HangTimeout, GitleaksScanner.OutputLimit);
        });
    }

    // A clone and a bare remote whose main holds one commit.
    private string Start()
    {
        TestPrerequisites.RequireGit();
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "gitconfig"), string.Empty);
        Git(root, "init", "--quiet", "--bare", "--initial-branch=main", "--", Remote);
        Git(root, "init", "--quiet", "--initial-branch=main", "--", Clone);
        string basis = Commit(null, "Initial content.", "Initial content");
        Git(Clone, "update-ref", "refs/heads/main", basis);
        Git(Clone, "push", "--quiet", "--", Remote, "main");
        return basis;
    }

    private string Leak(string finding, string basis, string branch = "leaked")
    {
        string leaked = finding == "credential"
            ? Commit(basis, "credential = " + SecretScanConfigurationTests.Token(), "Add fixture content")
            : Commit(basis, "Fixture content.", "Implements " + HeldKey);
        Git(Clone, "push", "--quiet", "--", Remote, leaked + ":refs/heads/" + branch);
        return leaked;
    }

    private string Commit(string? parent, string content, string message)
    {
        string file = Path.Combine(root, "content.txt");
        File.WriteAllText(file, content + "\n");
        string blob = Git(Clone, "hash-object", "-w", "--no-filters", "--", file);
        Git(Clone, "read-tree", "--empty");
        Git(Clone, "update-index", "--add", "--cacheinfo", "100644," + blob + ",content.txt");
        string tree = Git(Clone, "write-tree");
        return parent is null ? Git(Clone, "commit-tree", tree, "-m", message) : Git(Clone, "commit-tree", tree, "-p", parent, "-m", message);
    }

    private ChangesFlowTests.Fixture Open(string visibility, ISecretScanner scanner)
    {
        var fixture = new ChangesFlowTests.Fixture(visibility: visibility, clone: Clone);
        fixture.Provider.Remote = Remote;
        fixture.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        fixture.Service.Providers.PushAdapter = new GitPushAdapter(info =>
        {
            if (info.ArgumentList.Contains("config")) Isolate(info);
            return BoundedProcess.Run(info, TestTiming.HangTimeout);
        });
        fixture.Service.Providers.SecretScanner = scanner;
        fixture.Estate.AdmitFileSigner();
        fixture.Estate.Add("work-order", fixture.Estate.OperatorId, $$"""
            {"key":"{{HeldKey}}","kind":"ordinary","title":"Widget cache","intent":"Review a private widget cache change.",
             "scope":["Widget cache release"],"exitQuestion":"Is the release ready?","inputs":[],"deliverables":["The change"],"disclosure":"held"}
            """);
        return fixture;
    }

    private void Isolate(ProcessStartInfo info)
    {
        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(root, "gitconfig");
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
    }

    private string Git(string directory, params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        Isolate(info);
        foreach (string setting in new[] { "user.name=Test", "user.email=test@example.invalid", "commit.gpgsign=false", "maintenance.auto=false", "gc.auto=0" })
        {
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add(setting);
        }
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        ProcessResult result = BoundedProcess.Run(info, TestTiming.HangTimeout);
        Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, "The isolated fixture Git command did not succeed: " + arguments[0]);
        return result.StandardOutput.Trim();
    }

    // Finds nothing, so that only the estate's own rules on texts judge the commits.
    private sealed class PassingScanner : ISecretScanner, IHistorySecretScanner
    {
        public SecretScan Scan(string directory, PushPlan plan) => new("test-scanner", "1.0", plan.Range, "passed", 0);

        public SecretScan ScanHistory(string directory, string refsDigest) => new("test-scanner", "1.0", refsDigest, "passed", 0);
    }
}
