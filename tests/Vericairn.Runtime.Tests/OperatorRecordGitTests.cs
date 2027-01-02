// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Adapters.Git;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class OperatorRecordGitTests : IDisposable
{
    private static readonly AdditionalRegister ExtraRegister = InstallRegister();
    private readonly string scratch = Path.Combine(Path.GetTempPath(), "vericairn-operator-git-" + Guid.NewGuid().ToString("N"));
    private readonly string root;
    private readonly string configuration;
    private readonly string hooks;
    private readonly GitRecordCommitAdapter adapter;
    private readonly RecordCommitBasis basis;
    private const string RecordPath = "records/acceptance/2026-10/example.json";
    private const string RecordText = "{\"statement\":\"An exact record with Unicode: café.\"}\n";
    private static readonly string ByteHash = ContentHash.Sha256(Encoding.UTF8.GetBytes(RecordText));
    private static readonly IReadOnlyDictionary<string, string> RecordFiles = new Dictionary<string, string>(StringComparer.Ordinal) { [RecordPath] = ByteHash };
    private static readonly HashSet<string> NoReceipts = new(StringComparer.Ordinal);
    private static readonly string[] MilestoneKeys = ["M-1", "M-2"];
    private static readonly string[] DecisionEffects = ["Record the terms."];
    private bool loseCommitReceipt;
    private bool refuseBranch;
    private int commits;

    public OperatorRecordGitTests()
    {
        root = Path.Combine(scratch, "estate");
        configuration = Path.Combine(scratch, "gitconfig");
        hooks = Path.Combine(scratch, "hooks");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(hooks);
        File.WriteAllText(configuration, string.Empty);
        Git("init", "--initial-branch=main");
        // The checks after a commit copy the object store, and Git can repack it in the background from about 100 loose objects.
        Git("config", "maintenance.auto", "false");
        Git("config", "gc.auto", "0");
        File.WriteAllText(Path.Combine(root, "readme.txt"), "Initial content.\n");
        Git("add", "readme.txt");
        Git("commit", "-m", "Initial content");
        commits = 0;
        adapter = new(Run);
        basis = adapter.Prepare(root);
    }

    [Fact]
    public void TheCommitContainsOnlyTheExactRecordAndLeavesRecordedReceiptsUntracked()
    {
        adapter.Branch(root, basis, "operator/example", RecordFiles);
        WriteRecord();
        const string receipt = "records/operation/2026-10/receipt.json";
        Write(receipt, "{}\n");
        var receipts = new HashSet<string>(StringComparer.Ordinal) { receipt };
        string head = adapter.Commit(root, "operator/example", basis.Head, RecordFiles, receipts);
        Assert.Equal(RecordPath, Git("diff-tree", "--no-commit-id", "--name-only", "-r", basis.Head, head));
        Assert.Equal(RecordText.TrimEnd(), Git("show", head + ":" + RecordPath));
        Assert.Equal("?? " + receipt, Git("status", "--porcelain=v1", "--untracked-files=all"));
        Assert.Equal(basis.Head, Git("rev-parse", "main"));
        adapter.Check(root, "operator/example", head, receipts);
        Assert.Equal(head, adapter.Commit(root, "operator/example", basis.Head, RecordFiles, receipts));
        Assert.Equal(1, commits);
        Git("checkout", "main");
        adapter.Verify(root, head, basis.Head, RecordFiles);
        Assert.Equal("main", Git("branch", "--show-current"));
    }

    [Theory]
    [InlineData("untracked")]
    [InlineData("modified")]
    [InlineData("staged")]
    public void OtherChangesRefuseBothPreparationAndCommitWithoutTouchingThem(string kind)
    {
        if (kind == "untracked") Write("other.txt", "Keep this.\n");
        else Write("readme.txt", "Keep this.\n");
        if (kind == "staged") Git("add", "readme.txt");
        string before = Git("status", "--porcelain=v1");
        Assert.Throws<ProviderRefusedException>(() => adapter.Prepare(root));
        Assert.Equal(before, Git("status", "--porcelain=v1"));
        Assert.Equal(0, commits);
        // Starting a branch outside the adapter does not make unrelated changes acceptable at the commit boundary.
        Git("checkout", "-b", "operator/example");
        WriteRecord();
        Assert.Throws<ProviderRefusedException>(() => adapter.Commit(root, "operator/example", basis.Head, RecordFiles, NoReceipts));
        Assert.Equal(basis.Head, Git("rev-parse", "HEAD"));
        Assert.Equal("Keep this.\n", File.ReadAllText(Path.Combine(root, kind == "untracked" ? "other.txt" : "readme.txt")));
    }

    [Fact]
    public void ANewActionToleratesOnlyTheNamedReceiptsOfTheActionItFinished()
    {
        const string receipt = "records/operation/2026-10/finished-receipt.json";
        Write(receipt, "{}\n");
        var receipts = new HashSet<string>(StringComparer.Ordinal) { receipt };
        Assert.Throws<ProviderRefusedException>(() => adapter.Prepare(root));
        Assert.Equal(basis, adapter.Prepare(root, receipts));
        adapter.Branch(root, basis, "operator/example", RecordFiles, receipts);
        Assert.Equal("operator/example", Git("branch", "--show-current"));
        WriteRecord();
        string head = adapter.Commit(root, "operator/example", basis.Head, RecordFiles, receipts);
        Assert.Equal(RecordPath, Git("diff-tree", "--no-commit-id", "--name-only", "-r", basis.Head, head));
        Assert.Equal("?? " + receipt, Git("status", "--porcelain=v1", "--untracked-files=all"));
        Git("checkout", "main");
        Write("other.txt", "Unrelated.\n");
        Assert.Throws<ProviderRefusedException>(() => adapter.Prepare(root, receipts));
        Assert.Throws<ProviderRefusedException>(() => adapter.Branch(root, basis, "operator/another", RecordFiles, receipts));
        Assert.Equal("main", Git("branch", "--show-current"));
    }

    [Fact]
    public void CarriedTrailRecordsAreCommittedWithTheRecordAndVerifiedExactly()
    {
        const string trail = "records/operation/2026-10/earlier-trail.json";
        const string committed = "records/operation/2026-10/committed.json";
        const string trailText = "{\"earlier\":true}\n";
        Write(committed, "{}\n");
        Git("add", "--", committed);
        Git("commit", "-m", "A record already committed");
        RecordCommitBasis start = adapter.Prepare(root);
        commits = 0;
        Write(trail, trailText);
        var carried = new Dictionary<string, string>(StringComparer.Ordinal) { [trail] = ContentHash.Sha256(Encoding.UTF8.GetBytes(trailText)) };
        var receipts = new HashSet<string>(StringComparer.Ordinal) { trail };
        // Only an untracked path is reported untracked: not a committed record, nor one the working tree does not hold.
        Assert.Equal([trail], adapter.Untracked(root, new HashSet<string>(StringComparer.Ordinal) { trail, committed, "records/operation/2026-10/absent.json" })!);
        adapter.Branch(root, start, "operator/example", RecordFiles, receipts);
        WriteRecord();
        string head = adapter.Commit(root, "operator/example", start.Head, RecordFiles, receipts, carried);
        Assert.Equal(new[] { RecordPath, trail }.Order(StringComparer.Ordinal), Git("diff-tree", "--no-commit-id", "--name-only", "-r", start.Head, head).Split('\n'));
        Assert.Equal(trailText.TrimEnd(), Git("show", head + ":" + trail));
        Assert.Contains("and carry 1 trail record of earlier actions", Git("log", "-1", "--format=%s", head), StringComparison.Ordinal);
        Assert.Empty(Git("status", "--porcelain=v1", "--untracked-files=all"));
        Assert.Empty(adapter.Untracked(root, receipts)!);
        Assert.Equal(head, adapter.Commit(root, "operator/example", start.Head, RecordFiles, receipts, carried));
        Assert.Equal(1, commits);
        adapter.Verify(root, head, start.Head, RecordFiles, carried);
        // The commit holds exactly the record and the carried records: without them it is not the original commit.
        Assert.Throws<ProviderRefusedException>(() => adapter.Verify(root, head, start.Head, RecordFiles));
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("not-a-record")]
    [InlineData("own-file")]
    public void ACarriedTrailRecordWithOtherBytesOrPathsRefusesBeforeCommitting(string difference)
    {
        const string trail = "records/operation/2026-10/earlier-trail.json";
        const string trailText = "{\"earlier\":true}\n";
        Write(trail, difference == "changed" ? "{\"changed\":true}\n" : trailText);
        string path = difference switch { "not-a-record" => "docs/registers/decisions/member.md", "own-file" => RecordPath, _ => trail };
        var carried = new Dictionary<string, string>(StringComparer.Ordinal) { [path] = difference == "own-file" ? ByteHash : ContentHash.Sha256(Encoding.UTF8.GetBytes(trailText)) };
        var receipts = new HashSet<string>(StringComparer.Ordinal) { trail };
        Git("checkout", "-b", "operator/example");
        WriteRecord();
        Assert.Throws<ProviderRefusedException>(() => adapter.Commit(root, "operator/example", basis.Head, RecordFiles, receipts, carried));
        Assert.Equal(basis.Head, Git("rev-parse", "HEAD"));
        Assert.Equal(0, commits);
    }

    [Fact]
    public void BranchingAndCommittingDoNotInvokeUserHooks()
    {
        foreach (string name in new[] { "post-checkout", "pre-commit" })
        {
            string hook = Path.Combine(hooks, name);
            File.WriteAllText(hook, "exit 1\n");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }
        adapter.Branch(root, basis, "operator/example", RecordFiles);
        WriteRecord();
        string head = adapter.Commit(root, "operator/example", basis.Head, RecordFiles, NoReceipts);
        Assert.Equal(RecordPath, Git("diff-tree", "--no-commit-id", "--name-only", "-r", basis.Head, head));
        Assert.Equal(1, commits);
    }

    [Fact]
    public void ACommitThatSucceededBeforeAnInterruptedReceiptIsRecognized()
    {
        adapter.Branch(root, basis, "operator/example", RecordFiles);
        WriteRecord();
        loseCommitReceipt = true;
        Assert.Throws<ProviderRefusedException>(() => adapter.Commit(root, "operator/example", basis.Head, RecordFiles, NoReceipts));
        string head = Git("rev-parse", "HEAD");
        loseCommitReceipt = false;
        var reopened = new GitRecordCommitAdapter(Run);
        reopened.Branch(root, basis, "operator/example", RecordFiles);
        Assert.Equal(head, reopened.Commit(root, "operator/example", basis.Head, RecordFiles, NoReceipts));
        Assert.Equal(1, commits);
    }

    [Fact]
    public void ARecoveredCommitCannotCarryAnUnrelatedMessage()
    {
        adapter.Branch(root, basis, "operator/example", RecordFiles);
        WriteRecord();
        string head = adapter.Commit(root, "operator/example", basis.Head, RecordFiles, NoReceipts);
        Assert.True(adapter.HasRuntimeCommitMetadata(root, head, RecordPath, 0, []));
        Git("commit", "--amend", "--no-gpg-sign", "-m", "An unrelated message");
        string amended = adapter.Commit(root, "operator/example", basis.Head, RecordFiles, NoReceipts);
        Assert.False(adapter.HasRuntimeCommitMetadata(root, amended, RecordPath, 0, []));
    }

    [Fact]
    public void ChangedRecordBytesCannotBeCommittedOrAcceptedAsARecoveredCommit()
    {
        adapter.Branch(root, basis, "operator/example", RecordFiles);
        WriteRecord();
        Write(RecordPath, "{}\n");
        Assert.Throws<ProviderRefusedException>(() => adapter.Commit(root, "operator/example", basis.Head, RecordFiles, NoReceipts));
        Assert.Equal(0, commits);
        Git("add", "--", RecordPath);
        Git("commit", "-m", "A different record");
        Assert.Throws<ProviderRefusedException>(() => adapter.Commit(root, "operator/example", basis.Head, RecordFiles, NoReceipts));
    }

    // FIX-137: a graft cannot make a commit whose real parent is an extra commit pass as the record's commit on its pinned base: the
    // extra commit adds a file the record's commit removes, so only the parent check could tell, and it reads the real parents.
    [Fact]
    public void AGraftCannotHideAnExtraCommitFromTheRecoveredCommitCheck()
    {
        adapter.Branch(root, basis, "operator/example", RecordFiles);
        Write("other.txt", "Additional content.\n");
        Git("add", "other.txt");
        Git("commit", "-m", "Another change");
        Git("rm", "-q", "other.txt");
        WriteRecord();
        Git("add", "--", RecordPath);
        Git("commit", "-m", "The record");
        string head = Git("rev-parse", "HEAD");
        Assert.Equal(RecordPath, Git("diff-tree", "--no-commit-id", "--name-only", "-r", basis.Head, head));
        File.WriteAllText(Path.Combine(root, ".git", "info", "grafts"), head + " " + basis.Head + "\n");
        Assert.Equal(basis.Head, Git("rev-parse", head + "^"));
        Assert.Throws<ProviderRefusedException>(() => adapter.Verify(root, head, basis.Head, RecordFiles));
    }

    [Fact]
    public void ABranchThatMovedOrHasExtraCommitsCannotResume()
    {
        adapter.Branch(root, basis, "operator/example", RecordFiles);
        WriteRecord();
        string head = adapter.Commit(root, "operator/example", basis.Head, RecordFiles, NoReceipts);
        Write("other.txt", "Additional content.\n");
        Git("add", "other.txt");
        Git("commit", "-m", "Another change");
        Assert.Throws<ProviderRefusedException>(() => adapter.Check(root, "operator/example", head, NoReceipts));
        Assert.Throws<ProviderRefusedException>(() => adapter.Commit(root, "operator/example", basis.Head, RecordFiles, NoReceipts));
    }

    [Fact]
    public void AStagedReceiptCannotBeSmuggledIntoTheRecordCommit()
    {
        adapter.Branch(root, basis, "operator/example", RecordFiles);
        WriteRecord();
        const string receipt = "records/operation/2026-10/receipt.json";
        Write(receipt, "{}\n");
        Git("add", "--", receipt);
        Assert.Throws<ProviderRefusedException>(() => adapter.Commit(root, "operator/example", basis.Head, RecordFiles, new HashSet<string>(StringComparer.Ordinal) { receipt }));
        Assert.Equal(0, commits);
        Assert.Equal(receipt, Git("diff", "--cached", "--name-only"));
    }

    [Fact]
    public void TheCommitContainsEveryPreparedMemberAndNoReceipts()
    {
        adapter.Branch(root, basis, "operator/example", RecordFiles);
        WriteRecord();
        var files = new Dictionary<string, string>(RecordFiles, StringComparer.Ordinal);
        foreach (string path in new[] { "docs/registers/decisions/member.md", "docs/another-register/member.md" })
        {
            const string text = "# An exact generated member\n\nRecorded terms: café.\n";
            Write(path, text);
            files.Add(path, ContentHash.Sha256(Encoding.UTF8.GetBytes(text)));
        }
        const string receipt = "records/operation/2026-10/receipt.json";
        Write(receipt, "{}\n");
        var receipts = new HashSet<string>(StringComparer.Ordinal) { receipt };
        string head = adapter.Commit(root, "operator/example", basis.Head, files, receipts);
        Assert.Equal(files.Keys.Order(StringComparer.Ordinal), Git("diff-tree", "--no-commit-id", "--name-only", "-r", basis.Head, head).Split('\n'));
        Assert.All(files, file => Assert.Equal(file.Value, ContentHash.Sha256(Encoding.UTF8.GetBytes(RunGitShow(head, file.Key)))));
        Assert.Equal("?? " + receipt, Git("status", "--porcelain=v1", "--untracked-files=all"));
        Assert.Equal(head, adapter.Commit(root, "operator/example", basis.Head, files, receipts));
        Assert.Equal(1, commits);
        Git("checkout", "main");
        adapter.Verify(root, head, basis.Head, files);
        Assert.Equal("main", Git("branch", "--show-current"));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("changed")]
    [InlineData("extra")]
    [InlineData("executable")]
    public void ARecoveredCommitMustContainExactlyTheRecordAndEveryMemberWithTheirOriginalBytesAndModes(string difference)
    {
        adapter.Branch(root, basis, "operator/example", RecordFiles);
        WriteRecord();
        const string member = "docs/registers/decisions/member.md";
        const string text = "# Exact member\n";
        var files = new Dictionary<string, string>(RecordFiles, StringComparer.Ordinal)
        {
            [member] = ContentHash.Sha256(Encoding.UTF8.GetBytes(text)),
        };
        if (difference != "missing") Write(member, difference == "changed" ? "# Changed member\n" : text);
        if (difference == "extra") Write("docs/registers/decisions/extra.md", "# Extra file\n");
        Git("add", ".");
        if (difference == "executable") Git("update-index", "--chmod=+x", "--", member);
        Git("commit", "-m", "A mismatched record commit");
        string head = Git("rev-parse", "HEAD");
        Assert.Throws<ProviderRefusedException>(() => adapter.Verify(root, head, basis.Head, files));
        Assert.Throws<ProviderRefusedException>(() => adapter.Commit(root, "operator/example", basis.Head, files, NoReceipts));
        Assert.Equal(head, Git("rev-parse", "HEAD"));
        Assert.Equal(1, commits);
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("extra")]
    public void UnexpectedMemberChangesRefuseBeforeCommitting(string difference)
    {
        adapter.Branch(root, basis, "operator/example", RecordFiles);
        WriteRecord();
        const string member = "docs/registers/decisions/member.md";
        const string text = "# Exact member\n";
        var files = new Dictionary<string, string>(RecordFiles, StringComparer.Ordinal)
        {
            [member] = ContentHash.Sha256(Encoding.UTF8.GetBytes(text)),
        };
        Write(member, difference == "changed" ? "# Changed member\n" : text);
        if (difference == "extra") Write("docs/registers/decisions/extra.md", "# Extra file\n");
        Assert.Throws<ProviderRefusedException>(() => adapter.Commit(root, "operator/example", basis.Head, files, NoReceipts));
        Assert.Equal(basis.Head, Git("rev-parse", "HEAD"));
        Assert.Equal(0, commits);
    }

    [Fact]
    public void ADirectoryInsideAnotherRepositoryIsNotTheEstateRepository()
    {
        string nested = Path.Combine(root, "nested");
        Directory.CreateDirectory(nested);
        Assert.Throws<ProviderRefusedException>(() => adapter.Prepare(nested));
    }

    [Fact]
    public void ASignedAcceptanceUsesARealLocalCommitAndResumesPastItsOwnUntrackedOperationReceipts()
    {
        using var estate = new TestEstate(3);
        RecordEnvelope repository = estate.Add("resource", estate.OperatorId, """{"kind":"repository","name":"Estate","role":"Estate","location":{"github":"Example/estate"},"visibility":"private"}""");
        estate.Add("product", estate.OperatorId, $$"""
            {"name":"Estate","slug":"estate","summary":"Test estate.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
             "changes":{"provider":"memory-pull-requests","repository":"{{repository.Id}}","target":"main","requiredChecks":["tests"]} }
            """);
        RecordEnvelope milestone = estate.Add("work-order", estate.OperatorId, """{"key":"M-1","kind":"milestone","title":"Milestone","intent":"Finish.","scope":["work"],"exitQuestion":"Done?","inputs":[],"deliverables":["result"]}""");
        estate.Add("work-status", estate.OperatorId, """{"status":"submitted","note":"Ready."}""", milestone.Reference);
        foreach (string file in Directory.EnumerateFiles(estate.Root, "*", SearchOption.AllDirectories))
            Write(Path.GetRelativePath(estate.Root, file), File.ReadAllText(file));
        RepositoryClones.Register(estate.Estate.Id, repository.Id, root);
        using EstateService service = EstateService.Open(root);
        string device = service.DeviceCreate(new(estate.OperatorId, "Operator device", "file")).Written!.Id;
        Assert.True(service.DeviceAdmit(new(device, estate.OperatorId, "Admit the operator.")).Ok);
        Git("add", ".");
        Git("commit", "-m", "Prepare the test estate");
        string before = Git("rev-parse", "HEAD");
        var remote = new RecordedRemote(() => Git("rev-parse", "refs/heads/main"));
        service.Providers = new() { RecordCommitAdapter = adapter, PushAdapter = remote, SecretScanner = remote };
        service.Providers.Register(remote.Memory);
        var request = new OperatorRecordRequest("acceptance", estate.OperatorId,
            JsonSerializer.SerializeToElement(new { statement = "I accept this milestone.", basis = Array.Empty<string>(), self = true }),
            $"work-order:{milestone.Id}:{milestone.ComputedHash}", WaitSeconds: 0);
        OperatorRecordResponse first = service.OperatorRecord(request, TestContext.Current.CancellationToken);
        Assert.False(first.Ok);
        Assert.Equal("known-failure", first.Change!.Status);
        Assert.Equal(0, remote.Pushes);
        Assert.Equal(first.Record!.Path, Git("diff-tree", "--no-commit-id", "--name-only", "-r", before, first.Head!));
        remote.ScanPasses = true;
        OperatorRecordResponse resumed = service.OperatorRecord(request with { Reconciliation = "The scanner is available and the failed scan had no external effect." }, TestContext.Current.CancellationToken);
        Assert.True(resumed.Ok, resumed.Message + " " + resumed.NextStep);
        Assert.Equal(first.Record, resumed.Record);
        Assert.Equal(first.Head, resumed.Head);
        Assert.Equal(1, remote.Pushes);
        Assert.Equal(2, remote.Memory.Effects);
        Assert.Equal(device, Assert.Single(service.Session.Load().ById[first.Record.Id].Signatures).Device);
        Assert.All(Git("status", "--porcelain=v1", "--untracked-files=all").Split('\n'), line => Assert.StartsWith("?? records/operation/", line, StringComparison.Ordinal));
        Assert.Equal(0, service.Validate().Errors);
    }

    [Fact]
    public void OperatorRecordReadsTheRepositoryHostOnlyAtStorage()
    {
        using var estate = new TestEstate(3);
        RecordEnvelope repository = estate.Add("resource", estate.OperatorId,
            """{"kind":"repository","name":"Estate","role":"Estate","location":{"github":"Example/estate"},"visibility":"private"}""");
        estate.Add("product", estate.OperatorId, $$"""
            {"name":"Estate","slug":"estate","summary":"Test estate.","editions":[{"name":"Community","slug":"community","summary":"Free."}],
             "surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
             "changes":{"provider":"memory-pull-requests","repository":"{{repository.Id}}","target":"main","requiredChecks":["tests"]} }
            """);
        estate.AdmitFileSigner();
        foreach (string file in Directory.EnumerateFiles(estate.Root, "*", SearchOption.AllDirectories))
            Write(Path.GetRelativePath(estate.Root, file), File.ReadAllText(file));
        RepositoryClones.Register(estate.Estate.Id, repository.Id, root);
        Git("add", ".");
        Git("commit", "-m", "Prepare the test estate");

        using EstateService service = EstateService.Open(root);
        var remote = new RecordedRemote(() => Git("rev-parse", "refs/heads/main")) { ScanPasses = true };
        service.Providers = new() { RecordCommitAdapter = adapter, PushAdapter = remote, SecretScanner = remote };
        service.Providers.Register(remote.Memory);
        SoftwareRepositoryPublication.Register(service.Providers);
        SoftwareGuardDestinations.Register(service.Providers);
        int reads = 0;
        service.Providers.Register(new GitHubPullRequestProvider(info =>
        {
            Assert.Contains("github.com/Example/cover", info.ArgumentList);
            reads++;
            return new(ProcessOutcome.Exited, true, 0, """{"nameWithOwner":"Example/cover","visibility":"PUBLIC"}""", "");
        }));
        using JsonDocument body = JsonDocument.Parse("""
            {"kind":"repository","name":"Cover","role":"Source","location":{"github":"Example/cover"},"visibility":"public"}
            """);

        OperatorRecordResponse result = service.OperatorRecord(new("resource", estate.OperatorId, body.RootElement, WaitSeconds: 0),
            TestContext.Current.CancellationToken);

        Assert.True(result.Ok, result.Message + " " + result.NextStep);
        Assert.NotNull(result.Record);
        Assert.Equal(1, reads);
    }

    // An operator record makes the only checked push of 0.9.7. Its branch starts at the local main, which can hold more than the target.
    // An adapter that can say so before the commit exists lets both be refused before the signature. Without that, the signed action meets them
    // at its push, and goes on beside the record of the scan that it asked for.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnOperatorRecordRequiresWorkflowPolicyBeforeTheHistoryScan(bool beforeTheSignature)
    {
        using var estate = new TestEstate(3);
        estate.AdmitFileSigner();
        string target = string.Empty;
        var remote = new RecordedRemote(() => target) { ScanPasses = true, CheckedOut = beforeTheSignature ? () => Git("rev-parse", "HEAD") : null };
        remote.Memory.HostVisibility = RepositoryVisibility.Public;
        RecordEnvelope scanned = Repository("""{"github":"Example/estate"}""", supersedes: null);
        RecordEnvelope declared = Product(scanned, supersedes: null);
        using (EstateService earlier = EstateService.Open(estate.Root))
        {
            RepositoryClones.Register(estate.Estate.Id, scanned.Id, root);
            Serve(earlier);
            ChangeResponse first = earlier.ChangesScan(new(declared.Id, estate.OperatorId));
            Assert.True(first.Ok, first.Message);
        }
        // The recorded location changed after that scan, so the repository needs one of its own.
        estate.SetClock(DateTimeOffset.UtcNow);
        RecordEnvelope repository = Repository("""{"github":"Example/estate","url":"https://github.com/Example/estate"}""", scanned.Id);
        RecordEnvelope product = Product(repository, declared.Id);
        foreach (string file in Directory.EnumerateFiles(estate.Root, "*", SearchOption.AllDirectories))
            Write(Path.GetRelativePath(estate.Root, file), File.ReadAllText(file));
        RepositoryClones.Register(estate.Estate.Id, repository.Id, root);
        Git("add", ".");
        Git("commit", "-m", "Prepare the test estate");
        target = Git("rev-parse", "HEAD");
        Write(".github/workflows/actions.allow", string.Empty);
        Write(".github/workflows/build.yml", "on: pull_request_target\npermissions: {}\njobs: {}\n");
        Git("add", ".");
        Git("commit", "-m", "Add a workflow that the policy refuses");
        using EstateService service = EstateService.Open(root);
        Serve(service);
        var request = new OperatorRecordRequest("decision", estate.OperatorId, JsonSerializer.Deserialize<JsonElement>($$"""
            {"title":"A recorded decision","stake":"low","decidedBy":"{{estate.OperatorId}}","decidedAt":"2026-10-20T12:00:00Z",
             "statement":"Keep the recorded terms.","summary":"A test decision.","synthesis":"An exact revision.","effects":["Record the terms."],"affects":[],"notAuthorized":[]}
            """), WaitSeconds: 0);

        // A signed action meets the missing scan only when the one on record is gone at its push, as for an action of an earlier version.
        string? present = null;
        if (!beforeTheSignature)
        {
            present = service.ChangesScan(new(product.Id, estate.OperatorId)).Operation!.Path;
            File.AppendAllText(Path.Combine(root, ".git", "info", "exclude"), "/" + present + "\n");
        }

        OperatorRecordResponse policyRefusal = service.OperatorRecord(request, TestContext.Current.CancellationToken);

        Assert.False(policyRefusal.Ok);
        Assert.Equal("change.workflow-policy", (policyRefusal.Problem ?? policyRefusal.Change?.Problem)?.Code);
        Assert.Equal(beforeTheSignature, policyRefusal.Record is null);
        Assert.Contains("forbidden trigger", policyRefusal.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, remote.Pushes);
        Assert.Equal(0, remote.Memory.Effects);

        // The target holds the workflow now, so this push brings none.
        target = Git("rev-parse", "main");
        if (present is not null) File.Delete(Path.Combine(root, present));
        OperatorRecordResponse historyRefusal = service.OperatorRecord(request with { Reconciliation = "The policy refused before the push. The target holds that commit now." },
            TestContext.Current.CancellationToken);

        Assert.False(historyRefusal.Ok);
        Assert.Equal("change.public-unscanned", (historyRefusal.Problem ?? historyRefusal.Change?.Problem)?.Code);
        Assert.Equal(beforeTheSignature, historyRefusal.Record is null);
        Assert.Equal(policyRefusal.Head, historyRefusal.Head);
        Assert.Equal(0, remote.Pushes);
        Assert.Equal(0, remote.Memory.Effects);

        ChangeResponse scan = service.ChangesScan(new(product.Id, estate.OperatorId));
        Assert.True(scan.Ok, scan.Message);
        OperatorRecordResponse recorded = service.OperatorRecord(request with { Reconciliation = "The push was refused before it started. One completed scan is on record now." },
            TestContext.Current.CancellationToken);

        Assert.True(recorded.Ok, recorded.Message + " " + recorded.NextStep);
        if (!beforeTheSignature) Assert.Equal(policyRefusal.Head, recorded.Head);
        Assert.Equal(beforeTheSignature, Git("ls-tree", "-r", "--name-only", recorded.Head!).Contains(scan.Operation!.Path, StringComparison.Ordinal));
        Assert.Equal(1, remote.Pushes);
        Assert.Equal(2, remote.Memory.Effects);

        void Serve(EstateService served)
        {
            served.Providers = new() { RecordCommitAdapter = adapter, PushAdapter = remote, SecretScanner = remote };
            served.Providers.Register(remote.Memory);
            SoftwareRepositoryPublication.Register(served.Providers);
        }

        RecordEnvelope Repository(string location, string? supersedes) => estate.Add("resource", estate.OperatorId,
            $$"""{"kind":"repository","name":"Estate","role":"Estate","location":{{location}},"visibility":"public"}""", supersedes: supersedes);

        RecordEnvelope Product(RecordEnvelope declaredRepository, string? supersedes) => estate.Add("product", estate.OperatorId, $$"""
            {"name":"Estate","slug":"estate","summary":"Test estate.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
             "changes":{"provider":"memory-pull-requests","repository":"{{declaredRepository.Id}}","target":"main","requiredChecks":["tests"]} }
            """, supersedes: supersedes);
    }

    // Judge the generated commit at preparation and again when resuming a retained commit.
    [Theory]
    [InlineData("legacy")]
    [InlineData("blocked subject")]
    [InlineData("next alternative")]
    [InlineData("all alternatives blocked")]
    [InlineData("retained commit")]
    [InlineData("confirmed push")]
    [InlineData("unconfirmed push")]
    public void AnOperatorActionsCommitCarriesTheRequiredTrailerAndMeetsTheSameMatcher(string scenario)
    {
        const string trailer = "Signed-off-by: Estate Operator <operator@example.invalid>";
        const string alternative = "Signed-off-by: Estate Reviewer <reviewer@example.invalid>";
        bool recoverPush = scenario is "confirmed push" or "unconfirmed push";
        bool alternatives = recoverPush || scenario is "next alternative" or "all alternatives blocked" or "retained commit";
        using var estate = new TestEstate(3);
        using var signing = new CommitMessageTests.Signing(estate);
        RecordEnvelope repository = estate.Add("resource", estate.OperatorId, """{"kind":"repository","name":"Estate","role":"Estate","location":{"github":"Example/estate"},"visibility":"private"}""");
        JsonObject entry = JsonNode.Parse($$"""
            {"provider":"memory-pull-requests","repository":"{{repository.Id}}","target":"main","requiredChecks":["tests"]}
            """)!.AsObject();
        JsonObject product = JsonNode.Parse("""
            {"name":"Estate","slug":"estate","summary":"Test estate.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}]}
            """)!.AsObject();
        if (alternatives)
        {
            entry["key"] = "estate";
            entry["role"] = "estate";
            entry["requiredChecks"]!.AsArray().Add(CheckedPushStatus.Context);
            product["changes"] = new JsonObject { ["repositories"] = new JsonArray(entry) };
        }
        else product["changes"] = entry;
        estate.Add("product", estate.OperatorId, product.ToJsonString(), signer: signing.Signer);
        RecordEnvelope milestone = estate.Add("work-order", estate.OperatorId, """{"key":"M-1","kind":"milestone","title":"Milestone","intent":"Finish.","scope":["work"],"exitQuestion":"Done?","inputs":[],"deliverables":["result"]}""");
        estate.Add("work-status", estate.OperatorId, """{"status":"submitted","note":"Ready."}""", milestone.Reference);
        JsonObject rule = CommitMessageTests.Rule("trailer", CommitMessages.Kind,
            new JsonObject { ["trailer"] = alternatives ? new JsonArray(trailer, alternative) : JsonValue.Create(trailer) },
            version: alternatives ? 2 : 1);
        if (alternatives) rule["requiresReader"] = true;
        CommitMessageTests.Declare(estate, signing, "commit-messages", rule);
        if (scenario == "blocked subject") Block("Record");
        if (scenario == "next alternative") Block("operator@example.invalid");
        if (scenario == "all alternatives blocked") Block("operator@example.invalid", "reviewer@example.invalid");
        estate.AdmitFileSigner(issuer: Assert.IsType<StoreSigner>(signing.Signer));
        foreach (string file in Directory.EnumerateFiles(estate.Root, "*", SearchOption.AllDirectories))
            Write(Path.GetRelativePath(estate.Root, file), File.ReadAllText(file));
        RepositoryClones.Register(estate.Estate.Id, repository.Id, root);
        using EstateService service = EstateService.Open(root);
        Assert.Equal(0, service.Validate().Errors);
        Git("add", ".");
        Git("commit", "-m", "Prepare the test estate");
        string prepared = Git("rev-parse", "HEAD");
        int preparedCommits = commits;
        var remote = new RecordedRemote(() => Git("rev-parse", "refs/heads/main"))
        {
            ScanPasses = scenario != "retained commit",
            PullChecksPending = scenario == "confirmed push",
            PushObservationUnavailable = scenario == "unconfirmed push",
        };
        service.Providers = new() { RecordCommitAdapter = adapter, PushAdapter = remote, SecretScanner = remote };
        service.Providers.Register(alternatives ? (IPullRequestProvider)remote : remote.Memory);
        var request = new OperatorRecordRequest("acceptance", estate.OperatorId,
            JsonSerializer.SerializeToElement(new { statement = "I accept this milestone.", basis = Array.Empty<string>(), self = true }),
            $"work-order:{milestone.Id}:{milestone.ComputedHash}", WaitSeconds: 0);
        OperatorRecordResponse response = service.OperatorRecord(request, TestContext.Current.CancellationToken);
        if (scenario is "blocked subject" or "all alternatives blocked")
        {
            Assert.False(response.Ok);
            Assert.Null(response.Record);
            Assert.Null(response.Head);
            Assert.Null(response.Branch);
            Assert.Equal("main", Git("branch", "--show-current"));
            Assert.Equal(prepared, Git("rev-parse", "HEAD"));
            Assert.Empty(service.Session.Load().OfType("acceptance"));
            Assert.Equal(0, remote.Pushes);
            Assert.Contains("carries a term of the estate's blocked terms", response.Message, StringComparison.Ordinal);
            return;
        }

        Assert.True(response.Head is not null && response.Head != prepared, response.Message);
        string message = Git("log", "-1", "--format=%B", response.Head!);
        Assert.EndsWith("\n\n" + (scenario == "next alternative" ? alternative : trailer), message, StringComparison.Ordinal);
        Assert.StartsWith("Record operator action ", message, StringComparison.Ordinal);
        if (scenario == "retained commit" || recoverPush)
        {
            Assert.Equal(recoverPush ? 1 : 0, remote.Pushes);
            Assert.NotNull(response.Record);
            if (scenario == "confirmed push")
            {
                Assert.Equal("waiting", response.Status);
                Assert.NotNull(response.Change?.Observation);
                Assert.Equal(1, remote.Memory.Effects);
            }
            if (scenario == "unconfirmed push")
            {
                Assert.Equal("uncertain", response.Change?.Status);
                Assert.Equal(0, remote.Memory.Effects);
            }
            RecordEnvelope terms = Block("operator@example.invalid");
            RecordEnvelope approval = estate.Load().ById[terms.Body.GetProperty("basis")[0].GetProperty("decision").GetProperty("id").GetString()!];
            foreach (RecordEnvelope record in new[] { approval, terms })
            {
                // Simulate a new estate policy visible to the record reader without disturbing the retained Git checkout.
                File.AppendAllText(Path.Combine(root, ".git", "info", "exclude"), "/" + record.ExpectedPath + "\n");
                Write(record.ExpectedPath, File.ReadAllText(Path.Combine(estate.Root, record.ExpectedPath)));
            }
            remote.ScanPasses = true;
            if (recoverPush)
            {
                remote.PushObservationUnavailable = false;
                remote.Memory.Checks = [new("tests", response.Head!, "completed", "success")];
                if (scenario == "confirmed push")
                {
                    PullRequestObservation pull = Assert.IsType<PullRequestObservation>(remote.Memory.Observe("Example/estate", response.Branch!));
                    remote.Memory.Set("Example/estate", pull with { Checks = remote.Memory.Checks });
                }
                OperatorRecordResponse resumed = service.OperatorRecord(request, TestContext.Current.CancellationToken);
                Assert.True(resumed.Ok, resumed.Message);
                Assert.Equal("completed", resumed.Status);
                Assert.Equal(response.Record, resumed.Record);
                Assert.Equal(response.Head, resumed.Head);
                Assert.Equal(response.Head, Git("rev-parse", "HEAD"));
                Assert.Equal(preparedCommits + 1, commits);
                Assert.Equal(1, remote.Pushes);
                Assert.Equal(2, remote.Memory.Effects);
                return;
            }
            OperatorRecordResponse retried = service.OperatorRecord(request with { Reconciliation = "The earlier scan stopped before dispatch." }, TestContext.Current.CancellationToken);
            Assert.False(retried.Ok);
            Assert.Equal(response.Record, retried.Record);
            Assert.Equal(response.Head, retried.Head);
            Assert.Equal(response.Head, Git("rev-parse", "HEAD"));
            Assert.Contains("retained commit", retried.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("reconcile", retried.NextStep, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, remote.Pushes);
            return;
        }
        Assert.Equal(1, remote.Pushes);
        Assert.True(response.Ok, response.Message);

        RecordEnvelope Block(params string[] terms) => CommitMessageTests.Declare(estate, signing, "terms",
            CommitMessageTests.Rule("terms", BlockedTerms.Kind, new JsonObject
            {
                ["terms"] = new JsonArray(terms.Select(term => (JsonNode?)JsonValue.Create(term)).ToArray()),
            }));
    }

    [Fact]
    public void AnActionStoppedAfterItsMergeIsFinishedByTheNextActionWithoutRecreatingItsBranch()
    {
        using var estate = new TestEstate(3);
        RecordEnvelope repository = estate.Add("resource", estate.OperatorId, """{"kind":"repository","name":"Estate","role":"Estate","location":{"github":"Example/estate"},"visibility":"private"}""");
        estate.Add("product", estate.OperatorId, $$"""
            {"name":"Estate","slug":"estate","summary":"Test estate.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
             "changes":{"provider":"memory-pull-requests","repository":"{{repository.Id}}","target":"main","requiredChecks":["tests"]} }
            """);
        RecordEnvelope[] milestones = [.. MilestoneKeys.Select(key =>
        {
            RecordEnvelope order = estate.Add("work-order", estate.OperatorId, $$"""{"key":"{{key}}","kind":"milestone","title":"Milestone {{key}}","intent":"Finish.","scope":["work"],"exitQuestion":"Done?","inputs":[],"deliverables":["result"]}""");
            estate.Add("work-status", estate.OperatorId, """{"status":"submitted","note":"Ready."}""", order.Reference);
            return order;
        })];
        foreach (string file in Directory.EnumerateFiles(estate.Root, "*", SearchOption.AllDirectories))
            Write(Path.GetRelativePath(estate.Root, file), File.ReadAllText(file));
        RepositoryClones.Register(estate.Estate.Id, repository.Id, root);
        using EstateService service = EstateService.Open(root);
        string device = service.DeviceCreate(new(estate.OperatorId, "Operator device", "file")).Written!.Id;
        Assert.True(service.DeviceAdmit(new(device, estate.OperatorId, "Admit the operator.")).Ok);
        Git("add", ".");
        Git("commit", "-m", "Prepare the test estate");
        var remote = new RecordedRemote(() => Git("rev-parse", "refs/heads/main")) { ScanPasses = true, TargetPending = true };
        service.Providers = new() { RecordCommitAdapter = adapter, PushAdapter = remote, SecretScanner = remote };
        service.Providers.Register(remote.Memory);
        OperatorRecordRequest Accept(RecordEnvelope order) => new("acceptance", estate.OperatorId,
            JsonSerializer.SerializeToElement(new { statement = "I accept this milestone.", basis = Array.Empty<string>(), self = true }),
            $"work-order:{order.Id}:{order.ComputedHash}", WaitSeconds: 0);
        OperatorRecordResponse first = service.OperatorRecord(Accept(milestones[0]), TestContext.Current.CancellationToken);
        Assert.False(first.Ok);
        Assert.Equal("pending", first.Change!.CheckStatus);
        Assert.Equal(first.Branch, Git("branch", "--show-current"));

        // As in the operator's own clone: the pull request merged, its branch was deleted, the receipts were committed separately
        // and the clone returned to main before main's run passed.
        Git("checkout", "main");
        Git("merge", "--no-ff", "--no-edit", first.Branch!);
        Git("branch", "-D", first.Branch!);
        Git("add", "records");
        Git("commit", "-m", "Commit the first action's receipts");
        Assert.Empty(Git("status", "--porcelain=v1", "--untracked-files=all"));
        string main = Git("rev-parse", "HEAD");
        remote.TargetPending = false;
        remote.Memory.SetTarget("Example/estate", new("main", remote.Memory.MergeCommit, [new("tests", remote.Memory.MergeCommit, "completed", "success")]));
        int before = commits;

        OperatorRecordResponse next = service.OperatorRecord(Accept(milestones[1]), TestContext.Current.CancellationToken);
        Assert.True(next.Ok, next.Message + " " + next.NextStep);
        Assert.Equal(before + 1, commits);
        Assert.Empty(Git("branch", "--list", first.Branch!));
        // The next commit carries the observations that finishing the first action wrote (FIX-126).
        string[] committed = Git("diff-tree", "--no-commit-id", "--name-only", "-r", main, next.Head!).Split('\n');
        Assert.Contains(next.Record!.Path, committed);
        string[] carried = [.. committed.Where(p => p != next.Record.Path)];
        Assert.NotEmpty(carried);
        EstateModel model = service.Session.Load();
        HashSet<string> merge = [.. model.Chain(model.Current("operation").Single(o => EstateModel.BodyString(o, "action") == "change-merge"
            && o.Body.GetProperty("target").GetProperty("head").GetString() == first.Head))];
        string?[] observations = [.. carried.Select(path =>
        {
            RecordEnvelope record = Assert.Single(model.Records, r => r.ExpectedPath == path);
            JsonElement target = record.Body.GetProperty("target");
            Assert.Equal("change-observe", EstateModel.BodyString(record, "action"));
            Assert.Contains(target.GetProperty("operation").GetString()!, merge);
            return target.GetProperty("observation").GetString();
        })];
        Assert.Contains("target-run", observations);
        Assert.All(observations, kind => Assert.True(kind is "target-run" or "target-history", $"Unexpected carried observation: {kind}."));
        Assert.Equal(next.Head + " " + main, Git("rev-list", "--parents", "-n", "1", next.Head!));
        Assert.All(Git("status", "--porcelain=v1", "--untracked-files=all").Split('\n'), line => Assert.StartsWith("?? records/operation/", line, StringComparison.Ordinal));
        Assert.Null(service.OperatorUnfinished().Action);
        Assert.Equal(2, remote.Pushes);
        Assert.Equal(0, service.Validate().Errors);
    }

    [Fact]
    public void ACompletedActionsTrailIsReportedUntilTheNextActionCarriesItIntoItsCommit()
    {
        using var estate = new TestEstate(3);
        (EstateService service, RecordedRemote remote, RecordEnvelope[] milestones) = TwoMilestones(estate);
        using EstateService owned = service;
        OperatorRecordResponse first = service.OperatorRecord(Accept(estate, milestones[0]), TestContext.Current.CancellationToken);
        Assert.True(first.Ok, first.Message + " " + first.NextStep);
        Assert.Contains("until the next operator action carries it", first.NextStep, StringComparison.Ordinal);
        byte[] firstRecord = File.ReadAllBytes(Path.Combine(root, first.Record!.Path));

        // The first action's push and merge trail is written after its commit and stays untracked; status and the check name the action.
        string[] trail = Untracked();
        Assert.NotEmpty(trail);
        Assert.All(trail, path => Assert.StartsWith("records/operation/", path, StringComparison.Ordinal));
        FindingDto reported = Assert.Single(service.Check().Findings, f => f.Code == "operator.trail-uncommitted");
        Assert.Equal(("warning", "operator-action:" + first.Record.Id), (reported.Severity, reported.Location));
        Assert.Contains($"{trail.Length} records of the push and merge trail of operator action acceptance {first.Record.Id} of work-order:{milestones[0].Id}", reported.Message, StringComparison.Ordinal);
        StatusResponse status = service.Status();
        Assert.Contains("operator.trail-uncommitted", status.Text, StringComparison.Ordinal);
        Assert.Contains("acceptance " + first.Record.Id, status.Text, StringComparison.Ordinal);
        Assert.False(status.HasErrors, status.Text);

        // As in the operator's clone: the pull request merged and the clone returned to main, the trail still untracked beside it.
        Git("checkout", "main");
        Git("merge", "--no-ff", "--no-edit", first.Branch!);
        Git("branch", "-D", first.Branch!);
        Assert.Equal(trail, Untracked());

        // Only the settled trail travels: an unrelated untracked record still refuses the next action, which writes nothing.
        WriteOutcome unrelated = service.NewRecord(new("work-status", estate.OperatorId, JsonSerializer.SerializeToElement(new { status = "submitted", note = "Again." }),
            $"work-order:{milestones[1].Id}:{milestones[1].ComputedHash}"));
        Assert.True(unrelated.Ok, unrelated.Problem?.Message);
        int recorded = service.Session.Load().Records.Count;
        OperatorRecordResponse refused = service.OperatorRecord(Accept(estate, milestones[1]), TestContext.Current.CancellationToken);
        Assert.False(refused.Ok);
        Assert.Contains("other changes", refused.Message, StringComparison.Ordinal);
        Assert.Equal(recorded, service.Session.Load().Records.Count);
        Git("add", "--", unrelated.Written!.Path);
        Git("commit", "-m", "Commit the unrelated record");
        string main = Git("rev-parse", "HEAD");

        // The next action carries every untracked record of the first trail into its own commit; the first record stays as it was.
        OperatorRecordResponse next = service.OperatorRecord(Accept(estate, milestones[1]), TestContext.Current.CancellationToken);
        Assert.True(next.Ok, next.Message + " " + next.NextStep);
        Assert.Contains($"Its commit carried {trail.Length} trail records of earlier actions.", next.NextStep, StringComparison.Ordinal);
        Assert.Equal(new[] { next.Record!.Path }.Concat(trail).Order(StringComparer.Ordinal), Git("diff-tree", "--no-commit-id", "--name-only", "-r", main, next.Head!).Split('\n'));
        Assert.Equal(firstRecord, File.ReadAllBytes(Path.Combine(root, first.Record.Path)));
        Assert.Contains($"and carry {trail.Length} trail records of earlier actions", Git("log", "-1", "--format=%s", next.Head!), StringComparison.Ordinal);

        // Now only the next action's own trail waits, and the check names that action alone.
        string[] left = Untracked();
        Assert.NotEmpty(left);
        Assert.Empty(left.Intersect(trail));
        FindingDto now = Assert.Single(service.Check().Findings, f => f.Code == "operator.trail-uncommitted");
        Assert.Contains("acceptance " + next.Record.Id, now.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(first.Record.Id, now.Message, StringComparison.Ordinal);
        Assert.Equal(2, remote.Pushes);
        Assert.Equal(0, service.Validate().Errors);

        // The carried records validate in the commit itself, beside the record they followed.
        string checkout = Path.Combine(scratch, "checked-commit");
        Git("worktree", "add", "--detach", checkout, next.Head!);
        FindingList findings = EstateChecks.Run(EstateLoader.Load(checkout));
        Assert.False(findings.HasErrors, string.Join('\n', findings));
    }

    [Theory]
    [InlineData("recovered while the action waits")]
    [InlineData("recovered when the action finishes")]
    [InlineData("recovered after an interrupted recovery")]
    [InlineData("written for the action's own audit")]
    public void AnAskThatAnActionWritesForAnAuditTravelsInItsTrail(string origin)
    {
        bool own = origin == "written for the action's own audit";
        using var estate = new TestEstate(3);
        (EstateService service, RecordedRemote remote, RecordEnvelope[] milestones) = TwoMilestones(estate);
        using EstateService owned = service;
        var host = new HistoryHost(remote.Memory);
        service.Providers = new() { RecordCommitAdapter = adapter, PushAdapter = remote, SecretScanner = remote };
        service.Providers.Register(host);

        // An on-demand audit found a gap and could not write its ask. Its records are committed, and the working tree is clean.
        RecordWritten? onDemand = null;
        if (!own)
        {
            host.Unread = "The oldest page could not be read.";
            Interrupt(true);
            ChangeResponse audited = service.ChangesAudit(new(service.Session.Load().Current("product").Single().Id, estate.OperatorId) { From = new string('c', 40) });
            onDemand = audited.Observation;
            Assert.NotNull(onDemand);
            Assert.Null(audited.Ask);
            Git("add", "--", "records");
            Git("commit", "-m", "Commit the audit");
            host.Unread = null;
        }
        Assert.Empty(Untracked());

        // The target's checks are pending at the first look and pass at the third, and every look checks the working tree.
        remote.TargetPending = true;
        host.PassAt = 3;
        if (own) host.UnreadAt = 2;
        bool waits = origin == "recovered while the action waits" || own;
        Interrupt(!waits);
        OperatorRecordResponse first = service.OperatorRecord(Accept(estate, milestones[0]) with { WaitSeconds = waits ? 9 : 0 }, TestContext.Current.CancellationToken);
        if (!waits)
        {
            Assert.Equal("pending", first.Change?.CheckStatus);
            Assert.Empty(service.Session.Load().Current("ask"));
            host.Pass();
            if (origin == "recovered after an interrupted recovery")
            {
                Assert.False(service.OperatorFinish(new(estate.OperatorId, 0), TestContext.Current.CancellationToken).Ok);
                Assert.Empty(service.Session.Load().Current("ask"));
            }
            Interrupt(false);
            first = service.OperatorFinish(new(estate.OperatorId, 0), TestContext.Current.CancellationToken);
        }
        Assert.True(first.Ok, first.Message + " " + first.NextStep);
        RecordEnvelope ask = Assert.Single(service.Session.Load().Current("ask"));
        Assert.Equal(own ? first.Change?.Audit?.Id : onDemand!.Id, ask.Subject?.Id);

        // The trail holds the exact ask, and the check counts it with the action's other records.
        string[] trail = Untracked();
        Assert.Contains(ask.ExpectedPath, trail);
        Assert.Single(trail, path => !path.StartsWith("records/operation/", StringComparison.Ordinal));
        Assert.Contains($"{trail.Length} records of the push and merge trail of operator action acceptance {first.Record!.Id}",
            Assert.Single(service.Check().Findings, finding => finding.Code == "operator.trail-uncommitted").Message, StringComparison.Ordinal);
        Git("checkout", "main");
        Git("merge", "--no-ff", "--no-edit", first.Branch!);
        Git("branch", "-D", first.Branch!);

        // Another question about the same earlier audit is not the action's record, and stops the next action like any other change.
        if (!own)
        {
            WriteOutcome other = service.NewRecord(new("ask", estate.OperatorId, JsonSerializer.SerializeToElement(new
            {
                to = estate.OperatorId, state = "open", question = "Who read this audit?", recommendation = "Name the reader.", consequence = "Nobody is named.",
            }), $"operation:{ask.Subject!.Id}:{ask.Subject.Hash}"));
            Assert.True(other.Ok, other.Problem?.Message);
            OperatorRecordResponse refused = service.OperatorRecord(Accept(estate, milestones[1]), TestContext.Current.CancellationToken);
            Assert.False(refused.Ok);
            Assert.Contains("other changes", refused.Message, StringComparison.Ordinal);
            Git("add", "--", other.Written!.Path);
            Git("commit", "-m", "Commit the other question");
        }

        string main = Git("rev-parse", "HEAD");
        remote.TargetPending = false;
        remote.Memory.MergeCommit = new('e', 40);
        host.Unread = null;
        OperatorRecordResponse next = service.OperatorRecord(Accept(estate, milestones[1]), TestContext.Current.CancellationToken);
        Assert.True(next.Ok, next.Message + " " + next.NextStep);
        Assert.Equal(new[] { next.Record!.Path }.Concat(trail).Order(StringComparer.Ordinal), Git("diff-tree", "--no-commit-id", "--name-only", "-r", main, next.Head!).Split('\n'));
        Assert.Empty(Untracked().Intersect(trail));
        Assert.Single(service.Session.Load().Current("ask"), record => record.Id == ask.Id);
        Assert.Equal(0, service.Validate().Errors);

        void Interrupt(bool asks) => service.BeforeValidatingRecords = !asks ? null : records =>
        {
            if (records.Any(record => record.Envelope.Type == "ask")) throw new IOException("Interrupted ask write.");
        };
    }

    [Theory]
    [InlineData("an observation of the merge after the merge queue stopped the action")]
    [InlineData("an observation of the merge after the action's own recovery failed")]
    [InlineData("an observation of the merge by another process while the action waits")]
    [InlineData("an audit on demand while the action is open")]
    [InlineData("an observation of the audit itself while the action is open")]
    [InlineData("an observation of the merge after the action finished")]
    public void ALostAskThatAnyCommandRecoversTravelsWithTheAction(string recovery)
    {
        using var estate = new TestEstate(3);
        (EstateService service, RecordedRemote remote, RecordEnvelope[] milestones) = TwoMilestones(estate);
        using EstateService owned = service;
        var host = new HistoryHost(remote.Memory);
        service.Providers = new() { RecordCommitAdapter = adapter, PushAdapter = remote, SecretScanner = remote };
        service.Providers.Register(host);
        string product = service.Session.Load().Current("product").Single().Id;
        string by = estate.OperatorId;
        bool queue = recovery.Contains("queue", StringComparison.Ordinal), waits = recovery.Contains("waits", StringComparison.Ordinal);
        bool finished = recovery.EndsWith("finished", StringComparison.Ordinal);
        ChangeResponse? lost = finished ? null : LoseAnAsk();

        // The action merges and stops, or waits, while the ask cannot be recorded.
        remote.Memory.QueueRequired = queue;
        remote.TargetPending = !finished;
        // A merge whose audit has a gap is read again at a later look, also after its action.
        if (finished) host.Unread = "The newest page could not be read.";
        Interrupt(!finished);
        EstateService? other = null;
        if (waits)
        {
            other = EstateService.Open(root);
            other.Providers = new() { RecordCommitAdapter = adapter, PushAdapter = remote, SecretScanner = remote };
            other.Providers.Register(host);
            host.PassAt = 4;
            host.OnLook = look =>
            {
                if (look == 2) Assert.NotNull(other.ChangesObserve(new(service.OperatorUnfinished().Action!.Merge!.Id, by)));
            };
        }
        using EstateService? process = other;
        OperatorRecordResponse action = service.OperatorRecord(Accept(estate, milestones[0]) with { WaitSeconds = waits ? 9 : 0 }, TestContext.Current.CancellationToken);
        if (!waits)
        {
            Assert.Equal(finished, action.Ok);
            string merge = finished ? action.Change!.Operation!.Id : service.OperatorUnfinished().Action!.Merge!.Id;
            if (finished) lost = LoseAnAsk();
            if (queue) remote.Memory.SettleQueue("Example/estate", "1", "merged");
            Assert.DoesNotContain(service.Session.Load().Current("ask"), ask => ask.Subject?.Id == lost!.Observation!.Id);
            Interrupt(false);
            host.Unread = finished ? "The newest page could not be read." : null;
            Assert.NotNull(recovery.Contains("on demand", StringComparison.Ordinal) ? service.ChangesAudit(Audit()).Ask
                : service.ChangesObserve(new(recovery.Contains("itself", StringComparison.Ordinal) ? lost!.Observation!.Id : merge, by)));
            host.Unread = null;
            RecordEnvelope recovered = Assert.Single(service.Session.Load().Current("ask"), ask => ask.Subject?.Id == lost!.Observation!.Id);
            Assert.Contains(recovered.ExpectedPath, Untracked());
            host.Pass();
            if (!finished) action = service.OperatorFinish(new(by, 0), TestContext.Current.CancellationToken);
        }
        Assert.True(action.Ok, action.Message + " " + action.NextStep);
        Interrupt(false);
        RecordEnvelope carried = Assert.Single(service.Session.Load().Current("ask"), ask => ask.Subject?.Id == lost!.Observation!.Id);

        // The next action goes on and takes the ask with the rest of the trail into its commit.
        string[] trail = Untracked();
        Assert.Contains(carried.ExpectedPath, trail);
        Git("checkout", "main");
        Git("merge", "--no-ff", "--no-edit", action.Branch!);
        Git("branch", "-D", action.Branch!);
        string main = Git("rev-parse", "HEAD");
        remote.Memory.QueueRequired = remote.TargetPending = false;
        remote.Memory.MergeCommit = new('e', 40);
        OperatorRecordResponse next = service.OperatorRecord(Accept(estate, milestones[1]), TestContext.Current.CancellationToken);
        Assert.True(next.Ok, next.Message + " " + next.NextStep);
        Assert.Equal(new[] { next.Record!.Path }.Concat(trail).Order(StringComparer.Ordinal), Git("diff-tree", "--no-commit-id", "--name-only", "-r", main, next.Head!).Split('\n'));
        Assert.Equal(0, service.Validate().Errors);

        ChangesAuditRequest Audit() => new(product, by) { From = new string('c', 40) };

        // An audit on demand finds a gap and cannot write its ask. Its records are committed, and the working tree is clean again.
        ChangeResponse LoseAnAsk()
        {
            string[] before = Untracked();
            host.Unread = "The oldest page could not be read.";
            Interrupt(true);
            ChangeResponse audited = service.ChangesAudit(Audit());
            Assert.NotNull(audited.Observation);
            Assert.Null(audited.Ask);
            host.Unread = null;
            Git(["add", "--", .. Untracked().Except(before)]);
            Git("commit", "-m", "Commit the audit");
            return audited;
        }

        void Interrupt(bool asks) => service.BeforeValidatingRecords = !asks ? null : records =>
        {
            if (records.Any(record => record.Envelope.Type == "ask")) throw new IOException("Interrupted ask write.");
        };
    }

    [Fact]
    public void AnEarlierMergeThatIsObservedMeanwhileLeavesTheOpenActionsRange()
    {
        using var estate = new TestEstate(3);
        (EstateService service, RecordedRemote remote, RecordEnvelope[] milestones) = TwoMilestones(estate);
        using EstateService owned = service;
        var host = new HistoryHost(remote.Memory);
        service.Providers = new() { RecordCommitAdapter = adapter, PushAdapter = remote, SecretScanner = remote };
        service.Providers.Register(host);
        string push = new('9', 40), second = new('e', 40);

        // The first merge's audit has a gap, so the second action's audit has the same start and names the direct push between the two.
        host.Unread = "An older page could not be read.";
        OperatorRecordResponse first = service.OperatorRecord(Accept(estate, milestones[0]), TestContext.Current.CancellationToken);
        Assert.True(first.Ok, first.Message + " " + first.NextStep);
        string start = Fact(first, "baseline");
        Git("checkout", "main");
        Git("merge", "--no-ff", "--no-edit", first.Branch!);
        host.Unread = null;
        host.Line = [remote.Memory.MergeCommit, push, second];
        remote.Memory.MergeCommit = second;
        remote.TargetPending = true;
        OperatorRecordResponse waiting = service.OperatorRecord(Accept(estate, milestones[1]), TestContext.Current.CancellationToken);
        Assert.Equal("pending", waiting.Change?.CheckStatus);
        Assert.Equal((start, "true"), (Fact(waiting, "baseline"), Fact(waiting, "complete")));
        Assert.Contains(push, EstateModel.BodyString(service.Session.Load().ById[waiting.Change!.AuditAsk!.Id], "question"), StringComparison.Ordinal);

        // The first merge has no whole audit of its own, so its next one starts after the second merge, does not find it there and asks.
        ChangeResponse observed = service.ChangesObserve(new(first.Change!.Operation!.Id, estate.OperatorId));
        Assert.Equal(second, service.Session.Load().ById[observed.Audit!.Id].Body.GetProperty("target").GetProperty("baseline").GetString());
        Assert.NotNull(observed.AuditAsk);
        host.Pass();
        int records = service.Session.Load().Records.Count;
        OperatorRecordResponse finished = service.OperatorFinish(new(estate.OperatorId, 0), TestContext.Current.CancellationToken);

        Assert.True(finished.Ok, finished.Message + " " + finished.NextStep);
        Assert.Equal((start, "true"), (Fact(finished, "baseline"), Fact(finished, "complete")));
        Assert.Contains(push, EstateModel.BodyString(service.Session.Load().ById[finished.Change!.AuditAsk!.Id], "question"), StringComparison.Ordinal);
        // The passing run is three records, and so is the audit. Its ask is one.
        Assert.Equal(records + 7, service.Session.Load().Records.Count);
        Assert.Equal(0, service.Validate().Errors);

        string Fact(OperatorRecordResponse response, string name) =>
            service.Session.Load().ById[response.Change!.Audit!.Id].Body.GetProperty("target").GetProperty(name).GetString()!;
    }

    [Fact]
    public void TheRuntimesOwnCommitStartsNoBackgroundMaintenance()
    {
        var commands = new List<string[]>();
        var observed = new GitRecordCommitAdapter(info =>
        {
            commands.Add([.. info.ArgumentList]);
            return Run(info);
        });
        observed.Branch(root, basis, "operator/example", RecordFiles);
        WriteRecord();
        observed.Commit(root, "operator/example", basis.Head, RecordFiles, NoReceipts);

        string[] commit = Assert.Single(commands, arguments => arguments.Contains("commit") && arguments.Contains("--only"));
        string[] settings = [.. commit.Zip(commit.Skip(1)).Where(pair => pair.First == "-c").Select(pair => pair.Second)];
        Assert.Contains("maintenance.auto=false", settings);
        Assert.Contains("gc.auto=0", settings);
    }

    /// <summary>The memory host with a target history. The target's checks pass, and its history can become unreadable, at chosen looks.</summary>
    private sealed class HistoryHost(MemoryPullRequestProvider memory) : ITargetHistoryProvider
    {
        private int looks;
        internal string? Unread { get; set; }
        internal int PassAt { get; set; }
        internal int UnreadAt { get; set; }
        internal Action<int>? OnLook { get; set; }
        /// <summary>The landings that the history shows after its start, when the test gives them.</summary>
        internal string[] Line { get; set; } = [];
        internal void Pass() => memory.SetTarget("Example/estate", new("main", memory.MergeCommit, [new("tests", memory.MergeCommit, "completed", "success")]));

        public string Provider => memory.Provider;
        public ProviderDescriptor Descriptor => memory.Descriptor;
        public string PushRemote(string destination) => memory.PushRemote(destination);
        public ChangeReceipt Open(string destination, string branch, string target, string head, string title, string body) => memory.Open(destination, branch, target, head, title, body);
        public PullRequestObservation? Observe(string destination, string numberOrBranch) => memory.Observe(destination, numberOrBranch);
        public ChangeReceipt Merge(string destination, string number, string head) => memory.Merge(destination, number, head);
        public MergeQueueObservation ObserveQueue(string destination, string number) => memory.ObserveQueue(destination, number);
        public ChangeReceipt Enqueue(string destination, string number, string head) => memory.Enqueue(destination, number, head);
        public TargetObservation ObserveTarget(string destination, string branch, string commit)
        {
            looks++;
            if (looks == PassAt) Pass();
            OnLook?.Invoke(looks);
            if (looks == UnreadAt) Unread = "The newest page could not be read.";
            return memory.ObserveTarget(destination, branch, commit);
        }
        public string? ObserveVisibility(string destination) => "private";
        public RepositoryVisibility ObserveRepositoryVisibility(string destination, CancellationToken cancellationToken = default) =>
            memory.ObserveRepositoryVisibility(destination, cancellationToken);
        public TargetHistoryObservation ObserveTargetHistory(string destination, string branch, string baseline, string? through = null, CancellationToken cancellationToken = default)
        {
            string head = through ?? new string('d', 40);
            if (Unread is null && Array.IndexOf(Line, head) is >= 0 and var end)
            {
                string[] landings = [.. Line[..(end + 1)].Skip(Array.IndexOf(Line, baseline) + 1)];
                return new(head, [.. landings.Select((landing, index) => new TargetHistoryCommit(landing, false, index == 0 ? baseline : landings[index - 1]))]) { CommitHistoryRead = true };
            }
            return Unread is { } reason ? new(head, [new(head, false)], Complete: false, Reason: reason) { CommitHistoryRead = false }
                : new(head, head == baseline ? [] : [new(head, false, baseline)]) { CommitHistoryRead = true };
        }
    }

    [Theory]
    [InlineData(false, "committed", "canceled")]
    [InlineData(true, "opened", "abandoned")]
    public void EndingAnUnfinishedActionKeepsItsBranchAndReceiptsAndLetsTheNextActionRun(bool opened, string stage, string disposition)
    {
        const string reason = "A separate operator action is needed first.";
        using var estate = new TestEstate(3);
        (EstateService service, RecordedRemote remote, RecordEnvelope[] milestones) = TwoMilestones(estate);
        using EstateService owned = service;
        remote.ScanPasses = opened;
        remote.PullChecksPending = opened;
        OperatorRecordRequest original = Accept(estate, milestones[0]);
        OperatorRecordResponse stopped = service.OperatorRecord(original, TestContext.Current.CancellationToken);
        Assert.False(stopped.Ok);
        OperatorUnfinishedAction unfinished = Assert.IsType<OperatorUnfinishedAction>(service.OperatorUnfinished().Action);
        Assert.Equal(stage, unfinished.Stage);
        RecordWritten record = Assert.IsType<RecordWritten>(stopped.Record);
        string head = Git("rev-parse", "HEAD");
        Assert.Equal(head, stopped.Head);
        byte[] recordBytes = File.ReadAllBytes(Path.Combine(root, record.Path));
        string[] receipts = Untracked();
        Assert.NotEmpty(receipts);
        Dictionary<string, byte[]> receiptBytes = receipts.ToDictionary(path => path, path => File.ReadAllBytes(Path.Combine(root, path)), StringComparer.Ordinal);
        int pushes = remote.Pushes;
        int effects = remote.Memory.Effects;
        Assert.Equal(opened ? (1, 1) : (0, 0), (pushes, effects));

        OperatorRecordResponse ended = service.OperatorAbandon(new(estate.OperatorId, unfinished.Identity, reason));

        Assert.True(ended.Ok, ended.Message + " " + ended.NextStep);
        Assert.Equal(disposition, ended.Status);
        Assert.Equal(new OperatorUnfinishedResponse(null), service.OperatorUnfinished());
        Assert.Equal(stopped.Branch, Git("branch", "--show-current"));
        Assert.Equal(head, Git("rev-parse", "HEAD"));
        Assert.Equal(recordBytes, File.ReadAllBytes(Path.Combine(root, record.Path)));
        Assert.Equal(receipts, Untracked());
        Assert.All(receiptBytes, receipt => Assert.Equal(receipt.Value, File.ReadAllBytes(Path.Combine(root, receipt.Key))));
        Assert.Equal((pushes, effects), (remote.Pushes, remote.Memory.Effects));
        if (opened) Assert.Equal("open", remote.Memory.Observe("Example/estate", unfinished.PullRequest!)?.State);

        service.Dispose();
        using EstateService reopened = EstateService.Open(root);
        reopened.Providers = new() { RecordCommitAdapter = adapter, PushAdapter = remote, SecretScanner = remote };
        reopened.Providers.Register(remote.Memory);
        Assert.Equal(new OperatorUnfinishedResponse(null), reopened.OperatorUnfinished());
        OperatorRecordResponse confirmation = reopened.OperatorAbandon(new(estate.OperatorId, unfinished.Identity, reason));
        Assert.Equal(ended, confirmation);
        Assert.False(reopened.OperatorAbandon(new(estate.OperatorId, unfinished.Identity, "Use a different explanation.")).Ok);
        OperatorRecordResponse repeated = reopened.OperatorRecord(original, TestContext.Current.CancellationToken);
        Assert.False(repeated.Ok);
        Assert.Contains(reason, repeated.Message, StringComparison.Ordinal);
        OperatorRecordRequest nextRequest = Accept(estate, milestones[1]);
        OperatorRecordResponse wrongBase = reopened.OperatorRecord(nextRequest, TestContext.Current.CancellationToken);
        Assert.False(wrongBase.Ok);
        Assert.Contains("intended base branch", wrongBase.Message, StringComparison.Ordinal);
        Assert.Equal((pushes, effects), (remote.Pushes, remote.Memory.Effects));

        // Use main as the base so the next action does not carry the original action's unmerged signed judgment.
        Git("checkout", "main");
        string main = Git("rev-parse", "HEAD");
        remote.ScanPasses = true;
        remote.PullChecksPending = false;
        OperatorRecordResponse next = reopened.OperatorRecord(nextRequest, TestContext.Current.CancellationToken);
        Assert.True(next.Ok, next.Message + " " + next.NextStep);
        Assert.Equal(head, Git("rev-parse", stopped.Branch!));
        Assert.Equal(recordBytes, Encoding.UTF8.GetBytes(RunGitShow(head, record.Path)));
        Assert.DoesNotContain(record.Path, Git("diff-tree", "--no-commit-id", "--name-only", "-r", main, next.Head!).Split('\n'));
        Assert.All(receiptBytes, receipt => Assert.Equal(receipt.Value, Encoding.UTF8.GetBytes(RunGitShow(next.Head!, receipt.Key))));
        Assert.Equal((pushes + 1, effects + 2), (remote.Pushes, remote.Memory.Effects));
        Assert.Equal(0, reopened.Validate().Errors);
    }

    [Fact]
    public void CancelingBeforeBranchCreationLeavesTheStoredRecordForExplicitLocalHousekeeping()
    {
        const string reason = "Leave the signed judgment in the clone for inspection.";
        using var estate = new TestEstate(3);
        (EstateService service, RecordedRemote remote, RecordEnvelope[] milestones) = TwoMilestones(estate);
        using EstateService owned = service;
        refuseBranch = true;
        OperatorRecordRequest original = Accept(estate, milestones[0]);
        OperatorRecordResponse stopped = service.OperatorRecord(original, TestContext.Current.CancellationToken);
        Assert.False(stopped.Ok);
        RecordWritten record = Assert.IsType<RecordWritten>(stopped.Record);
        OperatorUnfinishedAction unfinished = Assert.IsType<OperatorUnfinishedAction>(service.OperatorUnfinished().Action);
        Assert.Equal("recorded", unfinished.Stage);
        byte[] recordBytes = File.ReadAllBytes(Path.Combine(root, record.Path));
        string main = Git("rev-parse", "HEAD");

        OperatorRecordResponse canceled = service.OperatorAbandon(new(estate.OperatorId, unfinished.Identity, reason));

        Assert.True(canceled.Ok, canceled.Message + " " + canceled.NextStep);
        Assert.Equal("canceled", canceled.Status);
        Assert.Equal(new OperatorUnfinishedResponse(null), service.OperatorUnfinished());
        Assert.Equal("main", Git("branch", "--show-current"));
        Assert.Equal(main, Git("rev-parse", "HEAD"));
        Assert.Equal([record.Path], Untracked());
        Assert.Equal(recordBytes, File.ReadAllBytes(Path.Combine(root, record.Path)));
        Assert.Equal((0, 0), (remote.Pushes, remote.Memory.Effects));

        refuseBranch = false;
        OperatorRecordResponse repeated = service.OperatorRecord(original, TestContext.Current.CancellationToken);
        Assert.False(repeated.Ok);
        Assert.Contains(reason, repeated.Message, StringComparison.Ordinal);
        OperatorRecordRequest nextRequest = Accept(estate, milestones[1]);
        OperatorRecordResponse refused = service.OperatorRecord(nextRequest, TestContext.Current.CancellationToken);
        Assert.False(refused.Ok);
        Assert.Contains("other changes", refused.Message, StringComparison.Ordinal);

        Git("checkout", "-b", "keep-first-action");
        Git("add", "--", record.Path);
        Git("commit", "-m", "Retain the abandoned judgment locally");
        Git("checkout", "main");
        OperatorRecordResponse next = service.OperatorRecord(nextRequest, TestContext.Current.CancellationToken);
        Assert.True(next.Ok, next.Message + " " + next.NextStep);
        Assert.Equal(recordBytes, Encoding.UTF8.GetBytes(RunGitShow("keep-first-action", record.Path)));
        Assert.DoesNotContain(record.Path, Git("diff-tree", "--no-commit-id", "--name-only", "-r", main, next.Head!).Split('\n'));
        Assert.Equal((1, 2), (remote.Pushes, remote.Memory.Effects));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnInterruptedCommitResumesWithTheTrailItPinnedToCarry(bool targetHoldsPreviousHead)
    {
        using var estate = new TestEstate(3);
        (EstateService service, RecordedRemote remote, RecordEnvelope[] milestones) = TwoMilestones(estate);
        using EstateService owned = service;
        Assert.True(service.OperatorRecord(Accept(estate, milestones[0]), TestContext.Current.CancellationToken).Ok);
        // The memory provider accepted the first merge. Reflect its fast-forward in the target tip
        // without changing the branch on which the next operator action prepares its commit.
        if (targetHoldsPreviousHead) Git("branch", "-f", "main", "HEAD");
        string[] trail = Untracked();
        string before = Git("rev-parse", "HEAD");
        int committed = commits;
        loseCommitReceipt = true;
        OperatorRecordResponse first = service.OperatorRecord(Accept(estate, milestones[1]), TestContext.Current.CancellationToken);
        Assert.False(first.Ok);
        Assert.Equal(committed + 1, commits);
        loseCommitReceipt = false;
        service.Dispose();
        using EstateService reopened = EstateService.Open(root);
        reopened.Providers = new() { RecordCommitAdapter = adapter, PushAdapter = remote, SecretScanner = remote };
        reopened.Providers.Register(remote.Memory);
        OperatorRecordResponse resumed = reopened.OperatorRecord(Accept(estate, milestones[1]), TestContext.Current.CancellationToken);
        Assert.Equal(committed + 1, commits);
        if (!targetHoldsPreviousHead)
        {
            Assert.False(resumed.Ok);
            Assert.Equal("operation.range-review", resumed.Change!.Problem!.Code);
            Assert.Equal(3, remote.Memory.Effects);
            return;
        }
        Assert.True(resumed.Ok, resumed.Message + " " + resumed.NextStep);
        Assert.Equal(new[] { resumed.Record!.Path }.Concat(trail).Order(StringComparer.Ordinal), Git("diff-tree", "--no-commit-id", "--name-only", "-r", before, resumed.Head!).Split('\n'));
        Assert.Equal(2, remote.Pushes);
    }

    [Fact]
    public void OperatorRecordRefusesARecoveredCommitWithAnExtraPathBeforeDispatch()
    {
        using var estate = new TestEstate(3);
        (EstateService service, RecordedRemote remote, RecordEnvelope[] milestones) = TwoMilestones(estate);
        using EstateService owned = service;
        OperatorRecordRequest request = Accept(estate, milestones[0]);
        loseCommitReceipt = true;
        OperatorRecordResponse interrupted = service.OperatorRecord(request, TestContext.Current.CancellationToken);
        Assert.False(interrupted.Ok);
        RecordWritten record = Assert.IsType<RecordWritten>(interrupted.Record);
        string original = Git("rev-parse", "HEAD");
        Assert.True(adapter.HasRuntimeCommitMetadata(root, original, record.Path, 0, []));

        loseCommitReceipt = false;
        const string extra = "unreviewed.txt";
        Write(extra, "An extra path outside the signed operator action.\n");
        Git("add", "--", extra);
        Git("-c", "user.name=" + Git("show", "-s", "--format=%cn", original),
            "-c", "user.email=" + Git("show", "-s", "--format=%ce", original),
            "commit", "--amend", "--no-edit", "--no-gpg-sign", "--cleanup=verbatim");
        string changed = Git("rev-parse", "HEAD");
        Assert.NotEqual(original, changed);
        Assert.True(adapter.HasRuntimeCommitMetadata(root, changed, record.Path, 0, []));

        OperatorRecordResponse resumed = service.OperatorRecord(request, TestContext.Current.CancellationToken);
        Assert.False(resumed.Ok);
        Assert.Equal("stopped", resumed.Status);
        Assert.Equal(record, resumed.Record);
        Assert.Contains("does not contain exactly the original signed record", resumed.Message, StringComparison.Ordinal);
        Assert.Equal(changed, Git("rev-parse", "HEAD"));
        Assert.Equal(0, remote.Pushes);
        Assert.Equal(0, remote.Memory.Effects);
    }

    [Theory]
    [InlineData("clean")]
    [InlineData("signed record bytes")]
    [InlineData("signed record provenance")]
    [InlineData("register source")]
    [InlineData("register declaration")]
    [InlineData("trailer policy")]
    [InlineData("repository trailer")]
    public void OperatorRecordRequiresCleanExactContentAtMergeDispatch(string input)
    {
        const string trailer = "Signed-off-by: Estate Operator <operator@example.invalid>";
        using var estate = new TestEstate(3);
        RecordEnvelope repository = estate.Add("resource", estate.OperatorId, $$"""
            {"kind":"repository","name":"Estate","role":"Estate","location":{"github":"Example/estate","rootCommit":"{{basis.Head}}"},"visibility":"public"}
            """);
        JsonObject entry = JsonNode.Parse($$"""
            {"provider":"memory-pull-requests","repository":"{{repository.Id}}","target":"main","requiredChecks":["tests"]}
            """)!.AsObject();
        JsonObject productBody = JsonNode.Parse("""
            {"name":"Estate","slug":"estate","summary":"Test estate.","editions":[{"name":"Community","slug":"community","summary":"Free."}],
             "surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}]}
            """)!.AsObject();
        if (input == "repository trailer")
        {
            entry["key"] = "estate";
            entry["role"] = "estate";
            entry["requiredChecks"]!.AsArray().Add(CheckedPushStatus.Context);
            entry["settings"] = new JsonObject
            {
                ["messages"] = new JsonObject { ["trailer"] = trailer },
                ["requiresReader"] = true,
            };
            productBody["changes"] = new JsonObject { ["repositories"] = new JsonArray(entry) };
        }
        else productBody["changes"] = entry;
        using var policySigning = new CommitMessageTests.Signing(estate);
        RecordEnvelope product = estate.Add("product", estate.OperatorId, productBody.ToJsonString(),
            signer: input == "repository trailer" ? policySigning.Signer : null);
        RecordEnvelope policy = CommitMessageTests.Declare(estate, policySigning, "commit-messages",
            CommitMessageTests.Rule("trailer", CommitMessages.Kind, new JsonObject { ["trailer"] = trailer }));
        StoreSigner signer = estate.AdmitFileSigner(issuer: Assert.IsType<StoreSigner>(policySigning.Signer));
        foreach (string file in Directory.EnumerateFiles(estate.Root, "*", SearchOption.AllDirectories))
            Write(Path.GetRelativePath(estate.Root, file), File.ReadAllText(file));
        RepositoryClones.Register(estate.Estate.Id, repository.Id, root);
        using EstateService service = EstateService.Open(root);
        WriteOutcome declaration = service.NewRecord(new("living-document", estate.OperatorId, JsonSerializer.Deserialize<JsonElement>("""
            {"pathPattern":"docs/registers/decisions/{month}/{date}-{slug}-{id}.md","title":"Recorded decisions","kind":"generated","source":"estate-file",
             "generator":{"id":"vericairn.records/decisions","inputs":["format=1","audience=Internal","selection=all-revisions"]},
             "triggers":[],"checks":["matches-generator","links-resolve"],"summary":"One file per exact revision."}
            """)));
        Assert.True(declaration.Ok, declaration.Problem?.Message);
        WriteOutcome previous = service.NewRecord(new("decision", estate.OperatorId, Decision("Original terms")));
        Assert.True(previous.Ok, previous.Problem?.Message);
        Git("remote", "add", "origin", "https://github.com/Example/estate");
        string parent = Git("rev-parse", "HEAD");
        var remote = new RecordedRemote(() => parent) { ScanPasses = true };
        remote.Memory.HostVisibility = RepositoryVisibility.Public;
        service.Providers = new() { RecordCommitAdapter = adapter, PushAdapter = remote, SecretScanner = remote };
        service.Providers.Register(new GitCommandAdapter(Run));
        service.Providers.Register((IPullRequestProvider)remote);
        SoftwareRepositoryPublication.Register(service.Providers);
        string? selection = input == "repository trailer" ? "estate" : null;
        ChangeResponse scanned = service.ChangesScan(new(product.Id, estate.OperatorId, selection));
        Assert.True(scanned.Ok, scanned.Message);
        Git("add", ".");
        Git("commit", "-m", "Prepare the public estate and its decision register");
        parent = Git("rev-parse", "HEAD");
        int observations = 0;
        remote.BeforeMergeObservation = () =>
        {
            if (++observations != 1 || input == "clean") return;
            EstateModel model = service.Session.Load();
            RecordEnvelope signed = Assert.Single(model.OfType("decision"), d => d.Supersedes == previous.Written!.Id);
            Assert.Equal(signer.DeviceId, Assert.Single(signed.Signatures).Device);
            string home = service.Session.Home;
            string estateId = estate.Estate.Id;
            if (input == "signed record bytes")
            {
                // The valid signature changes the raw bytes while leaving the exact record pin and its observed provenance intact.
                AuthoredRecord replacement = RecordAuthor.Create(new(signed.Type, signed.By, signed.Body, signed.Subject, signed.Supersedes,
                    signed.AtTime, signed.Id, signed.Format), signer);
                Assert.Equal(signed.Reference, replacement.Envelope.Reference);
                string path = Path.Combine(root, signed.ExpectedPath);
                Assert.NotEqual(ContentHash.Sha256(File.ReadAllBytes(path)), ContentHash.Sha256(replacement.Bytes));
                ExposureWriteReceipts.Receipt receipt = Assert.IsType<ExposureWriteReceipts.Receipt>(ExposureWriteReceipts.Read(home, estateId, signed));
                ExposureWriteReceipts.Remember(home, estateId, replacement.Envelope, receipt);
                File.WriteAllBytes(path, replacement.Bytes);
                return;
            }

            RecordEnvelope source = input switch
            {
                "register source" => model.ById[previous.Written!.Id],
                "register declaration" => model.ById[declaration.Written!.Id],
                "trailer policy" => model.ById[policy.Id],
                "repository trailer" => model.ById[product.Id],
                _ => signed,
            };
            // Model a read-only provenance receipt arriving before merge dispatch. On the public estate it adds no holds,
            // so only the loss of the operator commit proof can require range review.
            var evidence = new ExposureOrigins.Evidence("fixture reading origin", Holds: false, Reads: true, Unknown: false);
            if (ExposureWriteReceipts.Read(home, estateId, source) is { } original)
            {
                string path = ExposureReceiptFiles.PathFor(home, estateId, source)!;
                File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(original with { Evidence = [.. original.Evidence, evidence] }, ProtocolJson.Options));
            }
            else ExposureWriteReceipts.Remember(home, estateId, source, new(source.AtTime.UtcTicks, [], [evidence]));
        };

        OperatorRecordResponse response = service.OperatorRecord(new("decision", estate.OperatorId, Decision("Revised terms"),
            Supersedes: previous.Written!.Id, WaitSeconds: 0), TestContext.Current.CancellationToken);
        Assert.True(observations == 1, $"Expected one merge observation, got {observations}. {response.Status}: {response.Message}");
        Assert.Equal(1, remote.Pushes);
        Assert.Equal(parent, Git("rev-parse", response.Head! + "^"));
        Assert.True(adapter.HasRuntimeCommitMetadata(root, response.Head!, response.Record!.Path, 0, [trailer]));
        if (input == "clean")
        {
            Assert.True(response.Ok, response.Message);
            Assert.Equal(2, remote.Memory.Effects);
        }
        else
        {
            Assert.False(response.Ok);
            Assert.Equal("operation.range-review", response.Change?.Problem?.Code);
            Assert.Equal(1, remote.Memory.Effects);
            Assert.Equal("open", remote.Memory.Observe("Example/estate", response.Change!.PullRequest!)?.State);
        }

        JsonElement Decision(string title) => JsonSerializer.SerializeToElement(new
        {
            title, statement = "Keep the recorded terms.", stake = "low", decidedBy = estate.OperatorId, decidedAt = "2026-10-20T12:00:00Z",
            summary = "A test decision.", synthesis = "An exact revision.", effects = DecisionEffects, affects = Array.Empty<string>(),
            notAuthorized = Array.Empty<string>(),
        });
    }

    // An estate with two submitted milestones, committed in the repository, the operator's device admitted and a remote whose scans pass.
    private (EstateService Service, RecordedRemote Remote, RecordEnvelope[] Milestones) TwoMilestones(TestEstate estate)
    {
        Git("rm", "--", "readme.txt");
        RecordEnvelope repository = estate.Add("resource", estate.OperatorId, """{"kind":"repository","name":"Estate","role":"Estate","location":{"github":"Example/estate"},"visibility":"private"}""");
        estate.Add("product", estate.OperatorId, $$"""
            {"name":"Estate","slug":"estate","summary":"Test estate.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
             "changes":{"provider":"memory-pull-requests","repository":"{{repository.Id}}","target":"main","requiredChecks":["tests"]} }
            """);
        RecordEnvelope[] milestones = [.. MilestoneKeys.Select(key =>
        {
            RecordEnvelope order = estate.Add("work-order", estate.OperatorId, $$"""{"key":"{{key}}","kind":"milestone","title":"Milestone {{key}}","intent":"Finish.","scope":["work"],"exitQuestion":"Done?","inputs":[],"deliverables":["result"]}""");
            estate.Add("work-status", estate.OperatorId, """{"status":"submitted","note":"Ready."}""", order.Reference);
            return order;
        })];
        foreach (string file in Directory.EnumerateFiles(estate.Root, "*", SearchOption.AllDirectories))
            Write(Path.GetRelativePath(estate.Root, file), File.ReadAllText(file));
        RepositoryClones.Register(estate.Estate.Id, repository.Id, root);
        EstateService service = EstateService.Open(root);
        string device = service.DeviceCreate(new(estate.OperatorId, "Operator device", "file")).Written!.Id;
        Assert.True(service.DeviceAdmit(new(device, estate.OperatorId, "Admit the operator.")).Ok);
        Git("add", ".");
        Git("commit", "-m", "Prepare the test estate");
        var remote = new RecordedRemote(() => Git("rev-parse", "refs/heads/main")) { ScanPasses = true };
        service.Providers = new() { RecordCommitAdapter = adapter, PushAdapter = remote, SecretScanner = remote };
        service.Providers.Register(remote.Memory);
        return (service, remote, milestones);
    }

    private static OperatorRecordRequest Accept(TestEstate estate, RecordEnvelope order) => new("acceptance", estate.OperatorId,
        JsonSerializer.SerializeToElement(new { statement = "I accept this milestone.", basis = Array.Empty<string>(), self = true }),
        $"work-order:{order.Id}:{order.ComputedHash}", WaitSeconds: 0);

    // The working tree's changes, each an untracked file, in path order.
    private string[] Untracked() => [.. Git("status", "--porcelain=v1", "--untracked-files=all").Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line =>
        {
            Assert.StartsWith("?? ", line, StringComparison.Ordinal);
            return line[3..];
        }).Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData("decision", "branch")]
    [InlineData("release", "branch")]
    [InlineData("decision", "scan")]
    [InlineData("release", "scan")]
    [InlineData("decision", "commit")]
    [InlineData("release", "commit")]
    [InlineData("decision", "members")]
    [InlineData("release", "members")]
    public void DeclaredRegistersTravelWithTheOperatorRecordAndResumeWithTheSameBytes(string type, string interruption)
    {
        using var estate = new TestEstate(3);
        Git("rm", "--", "readme.txt");
        RecordEnvelope repository = estate.Add("resource", estate.OperatorId, """{"kind":"repository","name":"Estate","role":"Estate","location":{"github":"Example/estate"},"visibility":"private"}""");
        RecordEnvelope product = estate.Add("product", estate.OperatorId, $$"""
            {"name":"Estate","slug":"estate","summary":"Test estate.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
             "changes":{"provider":"memory-pull-requests","repository":"{{repository.Id}}","target":"main","requiredChecks":["tests"]} }
            """);
        foreach (string file in Directory.EnumerateFiles(estate.Root, "*", SearchOption.AllDirectories))
            Write(Path.GetRelativePath(estate.Root, file), File.ReadAllText(file));
        RepositoryClones.Register(estate.Estate.Id, repository.Id, root);
        using EstateService service = EstateService.Open(root);
        string device = service.DeviceCreate(new(estate.OperatorId, "Operator device", "file")).Written!.Id;
        Assert.True(service.DeviceAdmit(new(device, estate.OperatorId, "Admit the operator.")).Ok);
        foreach (string register in new[] { "decisions", "releases" })
        {
            WriteOutcome declaration = service.NewRecord(new("living-document", estate.OperatorId, JsonSerializer.Deserialize<JsonElement>($$"""
                {"pathPattern":"docs/registers/{{register}}/{month}/{date}-{slug}-{id}.md","title":"Recorded {{register}}","kind":"generated","source":"estate-file",
                 "generator":{"id":"vericairn.records/{{register}}","inputs":["format=1","audience=Internal","selection=all-revisions"]},
                 "triggers":[],"checks":["matches-generator","links-resolve"],"summary":"One file per exact revision."}
                """)));
            Assert.True(declaration.Ok, declaration.Problem?.Message);
        }
        WriteOutcome additional = service.NewRecord(new("living-document", estate.OperatorId, JsonSerializer.Deserialize<JsonElement>($$"""
            {"pathPattern":"{{ExtraRegister.Descriptor.RequiredPattern}}","title":"Operator revisions","kind":"generated","source":"estate-file",
             "generator":{"id":"{{ExtraRegister.Id}}","inputs":["format=1","audience=Internal","selection=all-revisions"]},
             "triggers":[],"checks":["matches-generator","links-resolve"],"summary":"An additional register of the same exact records."}
            """)));
        Assert.True(additional.Ok, additional.Problem?.Message);
        Git("add", ".");
        Git("commit", "-m", "Prepare declared registers");
        string before = Git("rev-parse", "HEAD");
        commits = 0;
        var remote = new RecordedRemote(() => Git("rev-parse", "refs/heads/main"));
        service.Providers = new() { RecordCommitAdapter = adapter, PushAdapter = remote, SecretScanner = remote };
        service.Providers.Register(remote.Memory);
        string body = type == "decision" ? $$"""
            {"title":"A recorded decision","stake":"low","decidedBy":"{{estate.OperatorId}}","decidedAt":"2026-10-20T12:00:00Z",
             "statement":"Keep the recorded terms.","summary":"A test decision.","synthesis":"An exact revision.","effects":["Record the terms."],"affects":[],"notAuthorized":[]}
            """ : $$"""
            {"version":"1.0.0","status":"candidate","repository":"Example/estate","commit":"{{before}}",
             "artifacts":[{"name":"example.zip","hash":"sha256:{{new string('1', 64)}}","bytes":10,"platform":"linux-x64"}],
             "recordFormat":{"reads":[1,2,3],"writes":3},"evidence":[],"qualified":[],"signing":"unsigned developer build","limitations":[]}
            """;
        var request = new OperatorRecordRequest(type, estate.OperatorId, JsonSerializer.Deserialize<JsonElement>(body),
            type == "release" ? $"product:{product.Id}:{product.ComputedHash}" : null, WaitSeconds: 0);
        if (interruption == "branch") refuseBranch = true;
        if (interruption == "commit") loseCommitReceipt = true;
        int publications = 0;
        if (interruption == "members") service.BeforePublishingDocuments = _ => { if (++publications == 2) throw new IOException("Interrupted member publication."); };
        OperatorRecordResponse first = service.OperatorRecord(request, TestContext.Current.CancellationToken);
        Assert.False(first.Ok);
        Assert.NotNull(first.Record);
        if (interruption == "scan") Assert.Equal("known-failure", first.Change!.Status);
        else Assert.Null(first.Change);
        Assert.Equal(0, remote.Pushes);
        EstateModel model = service.Session.Load();
        RecordEnvelope declarationForType = model.Current("living-document")
            .Single(d => d.Body.GetProperty("generator").GetProperty("id").GetString() == "vericairn.records/" + (type == "decision" ? "decisions" : "releases"));
        GeneratedDocumentPlan plan = GeneratedDocumentVerification.Plan(model, declarationForType);
        DocumentFile member = Assert.Single(plan.Expected);
        DocumentFile extra = Assert.Single(GeneratedDocumentVerification.Plan(model, model.ById[additional.Written!.Id]).Expected);
        if (interruption == "members")
        {
            Assert.Equal(2, publications);
            Assert.True(Assert.Single(BatchJournal.All(service.Session).Journals).HasOutputs);
            Assert.Single(new[] { member, extra }, f => File.Exists(Path.Combine(root, f.Path)));
            Assert.Equal(0, commits);
        }
        else
        {
            Assert.True(plan.Current, string.Join('\n', plan.Problems));
            Assert.Equal(0, service.Validate().Errors);
            Assert.Equal(interruption == "branch" ? 0 : 1, commits);
        }
        byte[] original = File.ReadAllBytes(Path.Combine(root, first.Record.Path));
        byte[] originalMember = member.Bytes.ToArray();
        string originalHead = Git("rev-parse", "HEAD");
        service.Dispose();
        using EstateService reopened = EstateService.Open(root);
        reopened.Providers = new() { RecordCommitAdapter = adapter, PushAdapter = remote, SecretScanner = remote };
        reopened.Providers.Register(remote.Memory);
        remote.ScanPasses = true;
        loseCommitReceipt = false;
        refuseBranch = false;
        OperatorRecordResponse resumed = reopened.OperatorRecord(request with { Reconciliation = "The interrupted local step is recovered; the scanner is available." }, TestContext.Current.CancellationToken);
        Assert.True(resumed.Ok, resumed.Message + " " + resumed.NextStep);
        Assert.Equal(first.Record, resumed.Record);
        if (interruption is not ("members" or "branch")) Assert.Equal(originalHead, resumed.Head);
        if (interruption == "scan") Assert.Equal(first.Head, resumed.Head);
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(root, first.Record.Path)));
        Assert.Equal(originalMember, File.ReadAllBytes(Path.Combine(root, member.Path)));
        Assert.Equal(extra.Bytes.ToArray(), File.ReadAllBytes(Path.Combine(root, extra.Path)));
        Assert.Equal(device, Assert.Single(reopened.Session.Load().ById[first.Record.Id].Signatures).Device);
        Assert.Single(reopened.Session.Load().OfType(type));
        Assert.Empty(BatchJournal.All(reopened.Session).Journals);
        Assert.Equal(1, commits);
        Assert.Equal(1, remote.Pushes);
        Assert.Equal(2, remote.Memory.Effects);
        Assert.Equal(0, reopened.Validate().Errors);
        string[] expected = new[] { first.Record.Path, member.Path, extra.Path }.Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, Git("diff-tree", "--no-commit-id", "--name-only", "-r", before, resumed.Head!).Split('\n'));
        Assert.Equal(member.Hash, ContentHash.Sha256(Encoding.UTF8.GetBytes(RunGitShow(resumed.Head!, member.Path))));
        Assert.Equal(extra.Hash, ContentHash.Sha256(Encoding.UTF8.GetBytes(RunGitShow(resumed.Head!, extra.Path))));
        string checkout = Path.Combine(scratch, "checked-commit");
        Git("worktree", "add", "--detach", checkout, resumed.Head!);
        FindingList findings = EstateChecks.Run(EstateLoader.Load(checkout));
        Assert.False(findings.HasErrors, string.Join('\n', findings));
        OperatorRecordResponse repeated = reopened.OperatorRecord(request, TestContext.Current.CancellationToken);
        Assert.True(repeated.Ok, repeated.Message);
        Assert.Equal(resumed.Head, repeated.Head);
        Assert.Equal(1, commits);
        Write(member.Path, "Changed member.\n");
        OperatorRecordResponse changed = reopened.OperatorRecord(request, TestContext.Current.CancellationToken);
        Assert.False(changed.Ok);
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(root, first.Record.Path)));
        Assert.Equal("Changed member.\n", File.ReadAllText(Path.Combine(root, member.Path)));
        Assert.Equal(1, commits);
        Assert.Equal(1, remote.Pushes);
        Assert.Equal(2, remote.Memory.Effects);
    }

    private static AdditionalRegister InstallRegister()
    {
        var generator = new AdditionalRegister();
        DocumentGenerators.Register(generator);
        return generator;
    }

    private sealed class AdditionalRegister : IDocumentGenerator
    {
        public string Id => "example.operator/records";
        public DocumentGeneratorDescriptor Descriptor { get; } = DocumentGenerators.Find("vericairn.records/decisions")!.Descriptor! with
        {
            Id = "example.operator/records", RecordTypes = ["decision", "release"],
            RequiredPattern = "docs/registers/operator/{month}/{date}-{slug}-{id}.md",
        };
        public DocumentRenderResult Generate(DocumentGenerationContext context) => DocumentGenerators.Find(
            "vericairn.records/" + (context.Sources[0].RecordType == "decision" ? "decisions" : "releases"))!.Generate(context);
    }

    private string RunGitShow(string head, string path)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "show", head + ":" + path }) info.ArgumentList.Add(argument);
        ProcessResult result = Run(info);
        Assert.Equal(ProcessOutcome.Exited, result.Outcome);
        Assert.Equal(0, result.ExitCode);
        return result.StandardOutput;
    }

    private sealed class RecordedRemote(Func<string> targetTip) : IPushAdapter, IRepositoryHistoryAdapter, ISecretScanner, ICheckedPushProvider, IPushPolicySource, IPushPolicyBasis
    {
        internal Func<string>? CheckedOut { get; init; }
        public PushPlan? PlanFromHead(string directory, string remote, string target, ProductChangeDeclaration declaration) =>
            CheckedOut is null ? null : new("operator/new", target, CheckedOut(), targetTip(), null, targetTip());
        private static readonly string AdvertisedRefs = ContentHash.Sha256("fixture advertised refs"u8);
        internal MemoryPullRequestProvider Memory { get; } = new();
        private readonly GitPushAdapter git = new();
        internal bool ScanPasses { get; set; }
        internal bool PullChecksPending { get; set; }
        internal bool PushObservationUnavailable { get; set; }
        internal bool TargetPending { get; set; }
        internal Action? BeforeMergeObservation { get; set; }
        internal int Pushes { get; private set; }
        private string? pushed;
        private string? statusHead;
        public PushPlan Prepare(string directory, string remote, string branch, string target, string head) =>
            throw new InvalidOperationException("The runtime prepares a push with the records' heads.");
        public PushPlan Prepare(string directory, string remote, string branch, string target, string head, IReadOnlyList<string> recorded)
        {
            Memory.Checks = [PullChecksPending ? new("tests", head, "in_progress", null) : new("tests", head, "completed", "success")];
            Memory.SetTarget("Example/estate", new("main", Memory.MergeCommit, [TargetPending
                ? new("tests", Memory.MergeCommit, "in_progress", null) : new("tests", Memory.MergeCommit, "completed", "success")]));
            string basis = targetTip();
            Memory.TargetHead = basis;
            return new(branch, target, head, basis, null, basis);
        }
        public SecretScan Scan(string directory, PushPlan plan) => new("scanner", "1.0.0", plan.Range, ScanPasses ? "passed" : "unavailable", ScanPasses ? 0 : null);
        public RepositoryHistoryScan ScanHistory(string directory, string remote, ISecretScanner scanner) =>
            new(AdvertisedRefs, new("scanner", "1.0.0", AdvertisedRefs, "passed", 0), []);
        public string ObserveHistory(string remote) => AdvertisedRefs;
        public void Push(string directory, string remote, PushPlan plan, SecretScan scan) =>
            throw new InvalidOperationException("The runtime pushes with the records' heads.");
        public void Push(string directory, string remote, PushPlan plan, SecretScan scan, IReadOnlyList<string> recorded) { Assert.True(scan.Passed(plan)); pushed = plan.Head; Pushes++; }
        public string? Observe(string directory, string remote, string branch) => PushObservationUnavailable ? null : pushed;
        public PushPolicyCheck? PolicyForPush(string destination, ProductChangeDeclaration? declaration, out string? appliedRelaxation) =>
            ((IPushPolicySource)git).PolicyForPush(destination, declaration, out appliedRelaxation);
        // The commits' messages as git reads them from the clone, so the check reads what the record commit adapter wrote.
        public IReadOnlyList<PushedCommit>? CommitMessages(string directory, PushPlan plan) => git.CommitMessages(directory, plan);
        public IReadOnlyDictionary<string, IReadOnlyList<string>>? ChangedPaths(string directory, PushPlan plan) => git.ChangedPaths(directory, plan);
        public string? ChangedFileText(string directory, PushPlan plan, string commit, string path) => git.ChangedFileText(directory, plan, commit, path);

        public string Provider => Memory.Provider;
        public ProviderDescriptor Descriptor => Memory.Descriptor;
        public string PushRemote(string destination) => Memory.PushRemote(destination);
        public RepositoryVisibility ObserveRepositoryVisibility(string destination, CancellationToken cancellationToken = default) =>
            Memory.ObserveRepositoryVisibility(destination, cancellationToken);
        public ChangeReceipt Open(string destination, string branch, string target, string head, string title, string body) => Memory.Open(destination, branch, target, head, title, body);
        public PullRequestObservation? Observe(string destination, string numberOrBranch)
        {
            PullRequestObservation? pull = Memory.Observe(destination, numberOrBranch);
            return pull is not null && pull.Head == statusHead ? pull with
            {
                Checks = [.. pull.Checks, new ChangeCheck(CheckedPushStatus.Context, pull.Head, "completed", "success") { IsCommitStatus = true }],
            } : pull;
        }
        public void SetCheckedPushStatus(string destination, string head) => statusHead = head;
        public CheckedPushRulesObservation ObserveCheckedPushRules(string destination, string branch) =>
            new(true, [CheckedPushStatus.Context], false);
        public ChangeReceipt Merge(string destination, string number, string head) => Memory.Merge(destination, number, head);
        public TargetObservation ObserveTarget(string destination, string branch, string commit) => Memory.ObserveTarget(destination, branch, commit);
        public MergeQueueObservation ObserveQueue(string destination, string number)
        {
            BeforeMergeObservation?.Invoke();
            return Memory.ObserveQueue(destination, number);
        }
    }

    private void WriteRecord() => Write(RecordPath, RecordText);
    private void Write(string relative, string text)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
    private string Git(params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in args) info.ArgumentList.Add(argument);
        ProcessResult result = Run(info);
        Assert.Equal(ProcessOutcome.Exited, result.Outcome);
        Assert.True(result.ExitCode == 0, "The isolated git command did not succeed.");
        return result.StandardOutput.Trim();
    }
    private ProcessResult Run(ProcessStartInfo info)
    {
        Assert.Equal("git", info.FileName);
        Assert.DoesNotContain(info.ArgumentList, a => a is "push" or "fetch" or "ls-remote");
        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_CONFIG_GLOBAL"] = configuration;
        string[] args = info.ArgumentList.ToArray();
        if (refuseBranch && args.Contains("checkout")) return new(ProcessOutcome.Exited, true, 1, string.Empty, string.Empty);
        info.ArgumentList.Clear();
        foreach (string value in new[] { "user.name=Test", "user.email=test@example.invalid", "commit.gpgsign=false", "core.autocrlf=false", "core.hooksPath=" + hooks })
        { info.ArgumentList.Add("-c"); info.ArgumentList.Add(value); }
        foreach (string argument in args) info.ArgumentList.Add(argument);
        ProcessResult result = BoundedProcess.Run(info, TestTiming.HangTimeout);
        if (args.Contains("commit") && result.ExitCode == 0)
        {
            commits++;
            if (loseCommitReceipt) return new(ProcessOutcome.TimedOut, true, null, string.Empty, string.Empty);
        }
        return result;
    }

    public void Dispose() => WorkspaceCleanup.Delete(scratch);
}
