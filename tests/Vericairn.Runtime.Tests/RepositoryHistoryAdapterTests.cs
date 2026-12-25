// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Hashing;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class RepositoryHistoryAdapterTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "history-" + Guid.NewGuid().ToString("N"));
    private string Source => Path.Combine(root, "source");
    private string Clone => Path.Combine(root, "clone");
    private string Remote => Path.Combine(root, "remote.git");
    private string Configuration => Path.Combine(root, "gitconfig");

    [Fact]
    public void AllAdvertisedRefsAreScannedWithoutChangingTheRegisteredClone()
    {
        string basis = Start();
        string branch = Publish(basis, "refs/heads/active", "Branch message");
        string pull = Publish(basis, "refs/pull/42/head", "Closed pull request message");
        string other = Publish(basis, "refs/archive/previous", "Archive message");
        string tagged = CommitFrom(basis, "Tagged message");
        Git(Source, "tag", "-a", "reviewed", "-m", "Tag annotation", tagged);
        Git(Source, "push", "--", Remote, "refs/tags/reviewed");
        string tag = Git(Source, "rev-parse", "refs/tags/reviewed");
        string refs = Git(Clone, "for-each-ref", "--format=%(refname) %(objectname)");
        string objects = Git(Clone, "count-objects", "-v");
        string? snapshot = null;
        string? scannedDigest = null;
        var scanner = new HistoryScanner((directory, digest) =>
        {
            snapshot = directory;
            scannedDigest = digest;
            Assert.NotEqual(Clone, directory);
            Assert.Contains(tag, Git(directory, "for-each-ref", "--format=%(objectname)", "refs/vericairn/history").Split('\n'));
        });

        GitPushAdapter adapter = Adapter();
        RepositoryHistoryScan result = adapter.ScanHistory(Clone, Remote, scanner);

        string advertisement = "vericairn.remote-refs/1\n" + basis + "\tHEAD\n"
            + other + "\trefs/archive/previous\n" + branch + "\trefs/heads/active\n"
            + basis + "\trefs/heads/main\n" + pull + "\trefs/pull/42/head\n" + tag + "\trefs/tags/reviewed\n";
        Assert.Equal(ContentHash.Sha256(Encoding.UTF8.GetBytes(advertisement)), result.RefsDigest);
        Assert.Equal(result.RefsDigest, adapter.ObserveHistory(Remote));
        Assert.Equal(result.RefsDigest, scannedDigest);
        Assert.Equal(new SecretScan("test-scanner", "1.0", result.RefsDigest, "passed", 0), result.Secrets);
        var messages = result.Commits.ToDictionary(commit => commit.Commit, commit => commit.Message.TrimEnd('\r', '\n'), StringComparer.Ordinal);
        Assert.Equal(5, messages.Count);
        Assert.Equal("Initial message", messages[basis]);
        Assert.Equal("Branch message", messages[branch]);
        Assert.Equal("Closed pull request message", messages[pull]);
        Assert.Equal("Archive message", messages[other]);
        Assert.Equal("Tagged message", messages[tagged]);
        Assert.Equal(new[]
        {
            new HistoryScanText(branch, "ref name", "refs/heads/active"),
            new HistoryScanText(basis, "ref name", "refs/heads/main"),
            new HistoryScanText(tag, "ref name", "refs/tags/reviewed"),
            new HistoryScanText(tag, "tag name", "reviewed"),
            new HistoryScanText(tag, "message", "Tag annotation\n"),
        }, result.PolicyText);
        Assert.Equal(refs, Git(Clone, "for-each-ref", "--format=%(refname) %(objectname)"));
        Assert.Equal(objects, Git(Clone, "count-objects", "-v"));
        Assert.NotNull(snapshot);
        Assert.False(Directory.Exists(snapshot));
    }

    [Theory]
    [InlineData(true, "message", true)]
    [InlineData(true, "message", false)]
    [InlineData(true, "tag name", true)]
    [InlineData(true, "tag name", false)]
    [InlineData(false, "tag name", true)]
    [InlineData(false, "tag name", false)]
    public void TagObjectTextIsCheckedByTheHistoryPolicy(bool merged, string kind, bool held)
    {
        const string HeldKey = "FIX-90";
        const string BlockedTerm = "privatecitrus";
        string basis = Start();
        string match = held ? HeldKey : BlockedTerm;
        string name = kind == "tag name" ? "fixture/" + match : "reviewed";
        string message = kind == "message" ? "Reviewed " + match : "Tag annotation";
        string objectId;
        if (merged)
        {
            objectId = MergeWithSignedTag(basis, name, message);
            Git(Source, "push", "--", Remote, objectId + ":refs/heads/merged");
        }
        else
        {
            Git(Source, "tag", "-a", name, "-m", message, basis);
            objectId = Git(Source, "rev-parse", "refs/tags/" + name);
            // The advertised ref does not carry the name stored inside the tag.
            Git(Source, "push", "--", Remote, objectId + ":refs/tags/reviewed");
        }

        using var fixture = new ChangesFlowTests.Fixture(clone: Clone);
        fixture.Provider.Remote = Remote;
        fixture.Service.Providers.PushAdapter = Adapter();
        fixture.Service.Providers.SecretScanner = new HistoryScanner((_, _) => { });
        var signer = fixture.Estate.AdmitFileSigner();
        CommitMessageTests.Declare(fixture.Estate, signer, "fixture-terms",
            CommitMessageTests.Rule("terms", BlockedTerms.Kind, new() { ["terms"] = new JsonArray(BlockedTerm) }));
        fixture.Estate.Add("work-order", fixture.Estate.OperatorId, $$"""
            {"key":"{{HeldKey}}","kind":"ordinary","title":"Widget cache","intent":"Review a private widget cache change.",
             "scope":["Widget cache release"],"exitQuestion":"Is the release ready?","inputs":[],"deliverables":["The change"],"disclosure":"held"}
            """);

        ChangeResponse scan = fixture.Service.ChangesScan(new(fixture.Product, fixture.Estate.OperatorId));

        Assert.False(scan.Ok);
        Assert.Null(scan.Problem);
        Assert.Equal(new HistoryScanFinding(objectId, kind, held ? "disclosure-hold" : "blocked-term"),
            Assert.Single(scan.HistoryFindings!));
        Assert.False(JsonSerializer.Serialize(scan).Contains(match, StringComparison.Ordinal));
        RecordEnvelope observation = fixture.Estate.Load().ById[Assert.IsType<RecordWritten>(scan.Operation).Id];
        Assert.Equal(1, observation.Body.GetProperty("scan").GetProperty("findingCount").GetInt32());
        Assert.False(observation.Body.GetRawText().Contains(match, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARefMovingDuringObservationRefusesTheScanAndRemovesItsSnapshot(bool beforeFetch)
    {
        const string Ref = "refs/pull/42/head";
        string basis = Start();
        string original = Publish(basis, Ref, "Original pull request");
        string moved = Publish(basis, "refs/archive/new", "New pull request");
        string? snapshot = null;
        bool scanned = false;
        var scanner = new HistoryScanner((_, _) =>
        {
            scanned = true;
            Git(Remote, "update-ref", Ref, moved, original);
        });
        GitPushAdapter adapter = Adapter(info =>
        {
            if (!info.ArgumentList.Contains("fetch")) return;
            snapshot = info.WorkingDirectory;
            if (beforeFetch) Git(Remote, "update-ref", Ref, moved, original);
        });

        ProviderRefusedException refusal = Assert.Throws<ProviderRefusedException>(() => adapter.ScanHistory(Clone, Remote, scanner));

        Assert.Equal(!beforeFetch, scanned);
        Assert.Contains(beforeFetch ? "complete snapshot" : "refs changed", refusal.Message, StringComparison.Ordinal);
        Assert.Contains(original, refusal.Message, StringComparison.Ordinal);
        Assert.Contains("run the history scan again", refusal.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(snapshot);
        Assert.False(Directory.Exists(snapshot));
    }

    [Theory]
    [InlineData("duplicate ref")]
    [InlineData("duplicate peeled ref")]
    [InlineData("peeled ref without its tag")]
    [InlineData("unsupported ref name")]
    public void AnInvalidAdvertisementNamesTheObjectWithoutRepeatingTheRef(string cause)
    {
        string id = new('a', 40);
        const string Marker = "unpublished-ref";
        string tag = id + "\trefs/tags/" + Marker + "\n";
        string peeled = id + "\trefs/tags/" + Marker + "^{}\n";
        string advertisement = cause switch
        {
            "duplicate ref" => tag + tag,
            "duplicate peeled ref" => tag + peeled + peeled,
            "peeled ref without its tag" => peeled,
            _ => id + "\t" + Marker + "\n",
        };
        var adapter = new GitPushAdapter(info =>
        {
            if (info.ArgumentList.Contains("config")) return new(ProcessOutcome.Exited, true, 1, "", "");
            Assert.Contains("ls-remote", info.ArgumentList);
            Assert.Contains(Remote, info.ArgumentList);
            return new(ProcessOutcome.Exited, true, 0, advertisement, "");
        });

        ProviderRefusedException refusal = Assert.Throws<ProviderRefusedException>(() => adapter.ObserveHistory(Remote));

        Assert.Contains(id, refusal.Message, StringComparison.Ordinal);
        Assert.Contains(cause, refusal.Message, StringComparison.Ordinal);
        Assert.Contains("Check the corresponding ref on the remote and run the history scan again", refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSnapshotKeepsCaseDistinctRefsEvenOnACaseInsensitiveDisk()
    {
        string basis = Start();
        string upper = Publish(basis, "refs/archive/upper", "Uppercase branch");
        string lower = Publish(basis, "refs/archive/lower", "Lowercase branch");
        Git(Remote, "update-ref", "-d", "refs/archive/upper");
        Git(Remote, "update-ref", "-d", "refs/archive/lower");
        File.WriteAllText(Path.Combine(Remote, "packed-refs"),
            $"# pack-refs with: sorted\n{upper} refs/heads/Case\n{lower} refs/heads/case\n{basis} refs/heads/main\n");
        var scanner = new HistoryScanner((directory, _) =>
        {
            string[] fetched = Git(directory, "for-each-ref", "--format=%(objectname) %(refname)", "refs/vericairn/history").Split('\n');
            Assert.Contains(upper + " refs/vericairn/history/00000001", fetched);
            Assert.Contains(lower + " refs/vericairn/history/00000002", fetched);
        });

        RepositoryHistoryScan scan = Adapter().ScanHistory(Clone, Remote, scanner);

        Assert.Equal("passed", scan.Secrets.Verdict);
        Assert.Contains(scan.Commits, commit => commit.Commit == upper);
        Assert.Contains(scan.Commits, commit => commit.Commit == lower);
    }

    [Fact]
    public void AShallowRegisteredCloneContributesNoObjectsToTheScan()
    {
        string basis = Start();
        string head = Publish(basis, "refs/heads/main", "Remote head");
        WorkspaceCleanup.Delete(Clone);
        Git(root, "clone", "--quiet", "--depth=1", "--no-hardlinks", "--", new Uri(Remote).AbsoluteUri, Clone);
        Assert.Equal("true", Git(Clone, "rev-parse", "--is-shallow-repository"));
        var scanner = new HistoryScanner((directory, _) =>
        {
            Assert.False(File.Exists(Path.Combine(directory, "objects", "info", "alternates")));
            Assert.Equal("false", Git(directory, "rev-parse", "--is-shallow-repository"));
        });

        RepositoryHistoryScan scan = Adapter().ScanHistory(Clone, Remote, scanner);

        Assert.Equal("passed", scan.Secrets.Verdict);
        Assert.Contains(scan.Commits, commit => commit.Commit == head);
        Assert.Contains(scan.Commits, commit => commit.Commit == basis);
    }

    [Fact]
    public void AShallowRemoteNamesItsBoundaryAndTheRemedy()
    {
        string basis = Start();
        string head = CommitFrom(basis, "Remote shallow boundary");
        Git(Source, "update-ref", "refs/heads/main", head);
        WorkspaceCleanup.Delete(Remote);
        Git(root, "clone", "--quiet", "--bare", "--depth=1", "--no-hardlinks", "--", new Uri(Source).AbsoluteUri, Remote);
        Assert.Equal("true", Git(Remote, "rev-parse", "--is-shallow-repository"));
        bool scanned = false;

        ProviderRefusedException refusal = Assert.Throws<ProviderRefusedException>(() =>
            Adapter().ScanHistory(Clone, Remote, new HistoryScanner((_, _) => scanned = true)));

        Assert.False(scanned);
        Assert.Contains(head, refusal.Message, StringComparison.Ordinal);
        Assert.Contains("Restore the remote's complete history", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("refs/heads/active")]
    [InlineData("refs/pull/42/head")]
    [InlineData("refs/archive/previous")]
    [InlineData("tagged commit")]
    [InlineData("tag annotation")]
    [InlineData("standalone blob")]
    [InlineData("standalone tree")]
    public void GitleaksScansContentReachableOnlyFromTheAdvertisedRef(string location)
    {
        string material = SecretScanConfigurationTests.Token();
        GitleaksScanner scanner = InstalledScanner(material);
        string basis = Start();
        GitPushAdapter adapter = Adapter();
        RepositoryHistoryScan clean = adapter.ScanHistory(Clone, Remote, scanner);
        Assert.Equal("passed", clean.Secrets.Verdict);
        Assert.Equal(0, clean.Secrets.FindingCount);

        string testContent = "credential = " + material + "\n";
        string objectId;
        switch (location)
        {
            case "tagged commit":
                objectId = CommitFrom(basis, "Candidate commit", testContent);
                Git(Source, "tag", "-a", "held", "-m", "Unpublished candidate", objectId);
                Git(Source, "push", "--", Remote, "refs/tags/held");
                break;
            case "tag annotation":
                string annotation = Path.Combine(root, "annotation");
                File.WriteAllText(annotation, testContent);
                Git(Source, "tag", "-a", "held", "-F", annotation, basis);
                objectId = Git(Source, "rev-parse", "refs/tags/held");
                Git(Source, "push", "--", Remote, "refs/tags/held");
                break;
            case "standalone blob":
                string file = Path.Combine(root, "blob");
                File.WriteAllText(file, testContent);
                objectId = Git(Source, "hash-object", "-w", "--", file);
                Git(Source, "push", "--", Remote, objectId + ":refs/archive/proof");
                break;
            case "standalone tree":
                string commit = CommitFrom(basis, "Tree fixture", testContent);
                objectId = Git(Source, "rev-parse", commit + "^{tree}");
                Git(Source, "push", "--", Remote, objectId + ":refs/archive/proof");
                break;
            default:
                objectId = Publish(basis, location, "Add fixture content", testContent);
                break;
        }

        RepositoryHistoryScan result = adapter.ScanHistory(Clone, Remote, scanner);

        Assert.NotEqual(clean.RefsDigest, result.RefsDigest);
        Assert.Equal(result.RefsDigest, result.Secrets.Range);
        Assert.Equal("gitleaks", result.Secrets.Tool);
        Assert.Contains("; rules sha256:", result.Secrets.Version, StringComparison.Ordinal);
        Assert.Equal("findings", result.Secrets.Verdict);
        Assert.Equal(1, result.Secrets.FindingCount);
        Assert.Equal(new HistoryScanFinding(objectId, location == "tag annotation" ? "message" : "content", "github-pat"),
            Assert.Single(result.Findings));
        Assert.False(JsonSerializer.Serialize(result.Findings).Contains(material, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("message")]
    [InlineData("author name")]
    [InlineData("author address")]
    [InlineData("committer name")]
    [InlineData("committer address")]
    [InlineData("branch name")]
    [InlineData("tag name")]
    [InlineData("other ref name")]
    [InlineData("tag message")]
    [InlineData("file name")]
    [InlineData("folder name")]
    [InlineData("extra header")]
    [InlineData("merged signed tag")]
    [InlineData("author suffix")]
    [InlineData("message with non-UTF-8 bytes")]
    [InlineData("message with a replacement character")]
    public void ASecretInAdvertisedMetadataPreventsPublication(string field)
    {
        string material = SecretScanConfigurationTests.Token();
        GitleaksScanner scanner = InstalledScanner(material);
        string basis = Start();
        string refName = "refs/heads/metadata";
        string commit = basis;
        string? namedObject = null;
        string kind = "message";
        switch (field)
        {
            case "message":
                commit = CommitFrom(basis, "Fixture content: " + material);
                break;
            case "author name":
                commit = CommitFrom(basis, "Fixture metadata", identity: ("GIT_AUTHOR_NAME", material));
                kind = "author";
                break;
            case "author address":
                commit = CommitFrom(basis, "Fixture metadata", identity: ("GIT_AUTHOR_EMAIL", material + "@example.invalid"));
                kind = "author";
                break;
            case "committer name":
                commit = CommitFrom(basis, "Fixture metadata", identity: ("GIT_COMMITTER_NAME", material));
                kind = "author";
                break;
            case "committer address":
                commit = CommitFrom(basis, "Fixture metadata", identity: ("GIT_COMMITTER_EMAIL", material + "@example.invalid"));
                kind = "author";
                break;
            case "branch name":
                refName = "refs/heads/" + material;
                kind = "ref name";
                break;
            case "tag name":
                refName = "refs/tags/" + material;
                kind = "ref name";
                break;
            case "other ref name":
                refName = "refs/archive/" + material;
                kind = "ref name";
                break;
            case "tag message":
                refName = "refs/tags/held";
                string annotation = Path.Combine(root, "annotation");
                File.WriteAllText(annotation, material + "\n");
                Git(Source, "tag", "-a", "held", "-F", annotation, basis);
                commit = Git(Source, "rev-parse", refName);
                break;
            case "file name":
            case "folder name":
                (commit, namedObject) = HistoricalName(basis, field == "file name" ? material + ".txt" : material + "/fixture.txt");
                kind = field;
                break;
            case "extra header":
                commit = CommitWithRawHeader(basis, header => header + "\nfixture-review " + material);
                kind = "header";
                break;
            case "merged signed tag":
                commit = MergeWithSignedTag(basis, "held", material);
                kind = "header";
                break;
            case "author suffix":
                commit = CommitWithRawHeader(basis, header => header.Insert(header.IndexOf("\ncommitter ", StringComparison.Ordinal), " " + material));
                kind = "header";
                break;
            default:
                byte[] line = field == "message with non-UTF-8 bytes" ? [0xe9, (byte)'\n'] : Encoding.UTF8.GetBytes("\uFFFD\n");
                commit = CommitWithRawMessage(basis, [.. line, .. Encoding.ASCII.GetBytes(material + "\n")]);
                break;
        }

        Git(Source, "push", "--", Remote, commit + ":" + refName);
        using var fixture = new ChangesFlowTests.Fixture(clone: Clone);
        fixture.Provider.Remote = Remote;
        fixture.Service.Providers.PushAdapter = Adapter();
        fixture.Service.Providers.SecretScanner = scanner;
        fixture.Estate.AdmitFileSigner();

        ChangeResponse scan = fixture.Service.ChangesScan(new(fixture.Product, fixture.Estate.OperatorId));

        Assert.False(scan.Ok);
        Assert.Equal("known-failure", scan.Status);
        Assert.Contains("found material requiring review", scan.Message, StringComparison.Ordinal);
        Assert.Equal(new HistoryScanFinding(namedObject ?? commit, kind, "github-pat"), Assert.Single(scan.HistoryFindings!));
        Assert.False(JsonSerializer.Serialize(scan).Contains(material, StringComparison.Ordinal));
        EstateModel model = fixture.Estate.Load();
        RecordEnvelope observation = model.ById[Assert.IsType<RecordWritten>(scan.Operation).Id];
        Assert.Equal("findings", observation.Body.GetProperty("scan").GetProperty("verdict").GetString());
        Assert.Equal(1, observation.Body.GetProperty("scan").GetProperty("findingCount").GetInt32());
        Assert.False(observation.Body.GetRawText().Contains(material, StringComparison.Ordinal));
        Assert.DoesNotContain("github-pat", observation.Body.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(namedObject ?? commit, observation.Body.GetRawText(), StringComparison.Ordinal);

        RecordEnvelope repository = Assert.Single(model.Current("resource"));
        JsonObject updated = JsonNode.Parse(repository.Body.GetRawText())!.AsObject();
        updated["visibility"] = "public";
        WriteOutcome publication = fixture.Service.NewRecord(new("resource", fixture.Estate.OperatorId, JsonSerializer.SerializeToElement(updated), Supersedes: repository.Id));
        Assert.False(publication.Ok);
        Assert.Equal("change.public-unscanned", publication.Problem?.Code);
        Assert.False(JsonSerializer.Serialize(publication.Problem).Contains(material, StringComparison.Ordinal));
    }

    // What is already public holds no push: one completed scan names it, and refs that appear on the host later ask for no other scan.
    [Theory]
    [InlineData("default branch")]
    [InlineData("tag")]
    [InlineData("pull request")]
    public void AnAlreadyPublicRepositoryTakesCleanPushesAfterOneScanWhateverItFound(string place)
    {
        string material = SecretScanConfigurationTests.Token();
        GitleaksScanner scanner = InstalledScanner(material);
        string held = PublishFinding(Start(), place, material);
        int refReads = 0;
        using ChangesFlowTests.Fixture fixture = HistoryFixture("public", RepositoryVisibility.Public, scanner,
            info => refReads += info.ArgumentList.Contains("ls-remote") && info.ArgumentList[^1] == Remote ? 1 : 0);
        string first = CleanCommit("First reviewed content");
        string required = "This repository is public, and no completed scan of its whole history is on record. "
            + $"Run vericairn changes scan --history --repository default --product {fixture.Product} --by {fixture.Estate.OperatorId}, then push again. "
            + "One completed scan is enough, whatever it finds.";
        Assert.Equal(("change.public-unscanned", required), Refused(NewBranch(first)));

        ChangeResponse found = fixture.Service.ChangesScan(new(fixture.Product, fixture.Estate.OperatorId));

        Assert.Equal(new HistoryScanFinding(held, "content", "github-pat"), Assert.Single(found.HistoryFindings!));
        Assert.StartsWith("The advertised history scan found material requiring review. "
            + "This repository is already public: if a finding is a real credential, revoke it first. The findings do not hold its pushes. ",
            found.Message, StringComparison.Ordinal);
        JsonElement receipt = fixture.Estate.Load().ById[found.Operation!.Id].Body.GetProperty("scan");
        Assert.Equal(("findings", 1), (receipt.GetProperty("verdict").GetString(), receipt.GetProperty("findingCount").GetInt32()));
        refReads = 0;
        Assert.Empty(Judge(NewBranch(first)));
        Git(Clone, "push", "--quiet", "--", Remote, first + ":refs/heads/topic");

        // The host's other users go on: a new branch, a new tag and a pull request that holds the finding again.
        Git(Remote, "update-ref", "refs/heads/outside", held);
        Git(Remote, "update-ref", "refs/tags/outside", held);
        Git(Remote, "update-ref", "refs/pull/9/head", held);
        string second = CleanCommit("Second reviewed content");
        Assert.Empty(Judge($"refs/heads/topic {second} refs/heads/topic {first}\n"));
        Assert.Empty(Judge($"(delete) {None} refs/heads/outside {held}\n"));
        Assert.Equal(0, refReads);

        // The guide's two commands name every ref that holds the finding.
        Git(Clone, "fetch", "--quiet", Remote, "+refs/pull/*/head:refs/pull/*/head");
        string[] holders = Git(Clone, "for-each-ref", "--contains", held, "--format=%(refname)").Split('\n');
        Assert.Contains("refs/pull/9/head", holders);
        if (place == "pull request") Assert.Contains("refs/pull/7/head", holders);

        string own = CleanCommit("credential = " + material);
        Assert.Equal("guard.scan", Refused($"refs/heads/topic {own} refs/heads/topic {first}\n").Code);
        Assert.Equal(first, Git(Remote, "rev-parse", "refs/heads/topic"));

        IReadOnlyList<string> Judge(string updates) => GuardJudgmentTests.Judge(fixture, updates, remote: Remote, directory: Clone);

        (string Code, string Message) Refused(string updates)
        {
            GuardRefusedException refusal = Assert.Throws<GuardRefusedException>(() => Judge(updates));
            Assert.False(refusal.Message.Contains(material, StringComparison.Ordinal));
            return (refusal.Code, refusal.Message);
        }
    }

    [Theory]
    [InlineData("default branch")]
    [InlineData("tag")]
    [InlineData("pull request")]
    public void TheSameHistoryDoesNotMakeAPrivateRepositoryPublic(string place)
    {
        string material = SecretScanConfigurationTests.Token();
        GitleaksScanner scanner = InstalledScanner(material);
        string held = PublishFinding(Start(), place, material);
        using ChangesFlowTests.Fixture fixture = HistoryFixture("private", RepositoryVisibility.Private, scanner);

        ChangeResponse found = fixture.Service.ChangesScan(new(fixture.Product, fixture.Estate.OperatorId));

        Assert.Equal(new HistoryScanFinding(held, "content", "github-pat"), Assert.Single(found.HistoryFindings!));
        Assert.StartsWith("The advertised history scan found material requiring review. This repository cannot be recorded as public until a scan passes. ",
            found.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("do not hold", found.Message, StringComparison.Ordinal);
        RecordEnvelope repository = Assert.Single(fixture.Estate.Load().Current("resource"));
        JsonObject updated = JsonNode.Parse(repository.Body.GetRawText())!.AsObject();
        updated["visibility"] = "public";
        WriteOutcome publication = fixture.Service.NewRecord(new("resource", fixture.Estate.OperatorId, JsonSerializer.SerializeToElement(updated), Supersedes: repository.Id));
        Assert.Equal("change.public-unscanned", publication.Problem?.Code);
    }

    private static readonly string None = new('0', 40);

    private static string NewBranch(string head) => $"refs/heads/topic {head} refs/heads/topic {None}\n";

    private string PublishFinding(string basis, string place, string material)
    {
        string held = Publish(basis, place switch { "default branch" => "refs/heads/main", "tag" => "refs/tags/v1", _ => "refs/pull/7/head" },
            "Add fixture content", "credential = " + material + "\n");
        Git(Clone, "pull", "--quiet", "--ff-only");
        return held;
    }

    private ChangesFlowTests.Fixture HistoryFixture(string visibility, RepositoryVisibility host, ISecretScanner scanner,
        Action<ProcessStartInfo>? before = null)
    {
        var fixture = new ChangesFlowTests.Fixture(visibility: visibility, clone: Clone);
        fixture.Provider.Remote = Remote;
        fixture.Provider.Memory.HostVisibility = host;
        fixture.Service.Providers.PushAdapter = Adapter(before);
        fixture.Service.Providers.SecretScanner = scanner;
        fixture.Estate.AdmitFileSigner();
        return fixture;
    }

    private string CleanCommit(string content)
    {
        File.WriteAllText(Path.Combine(Clone, "topic.txt"), content + "\n");
        Git(Clone, "add", "--", "topic.txt");
        Git(Clone, "commit", "--quiet", "-m", "Change the topic");
        return Git(Clone, "rev-parse", "HEAD");
    }

    // Rules that accept a credential only before a quote, a space, a semicolon or the line's end, and one that needs no end. Git closes an
    // address with a bracket. Each value is made here, so that no file holds one.
    private static readonly (string Rule, string Prefix, string Characters, int Length, string End)[] Credentials =
    [
        ("npm-access-token", "np" + "m_", "abcdefghijklmnopqrstuvwxyz0123456789", 36, ""),
        ("stripe-access-token", "sk" + "_live_", "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 32, ""),
        ("gcp-api-key", "AI" + "za", "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 35, ""),
        ("anthropic-api-key", "sk-" + "ant-ap" + "i03-", "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 93, "AA"),
        ("openai-api-key", "s" + "k-", "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 20, "T3Blbk" + "FJ"),
        ("digitalocean-pat", "do" + "p_v1_", "0123456789abcdef", 64, ""),
        ("rubygems-api-token", "ruby" + "gems_", "0123456789abcdef", 48, ""),
        ("github-pat", "gh" + "p_", "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 36, ""),
    ];

    [Theory]
    [InlineData("author", "author", false)]
    [InlineData("author", "author", true)]
    [InlineData("author's name", "author", true)]
    [InlineData("committer", "author", false)]
    [InlineData("committer", "author", true)]
    [InlineData("tagger", "author", false)]
    [InlineData("tagger", "author", true)]
    [InlineData("merged tag's tagger", "header", false)]
    [InlineData("merged tag's tagger", "header", true)]
    [InlineData("Co-authored-by", "message", false)]
    [InlineData("Co-authored-by", "message", true)]
    [InlineData("Signed-off-by", "message", false)]
    [InlineData("Signed-off-by", "message", true)]
    [InlineData("merged tag's sign-off", "header", false)]
    [InlineData("merged tag's sign-off", "header", true)]
    public void ACredentialInAPersonsAddressIsFoundOnceWhateverEndItsRuleNeeds(string person, string kind, bool beforeAtSign)
    {
        GitleaksScanner scanner = InstalledScanner();
        string basis = Start();
        var expected = new List<HistoryScanFinding>();
        foreach ((string rule, string prefix, string characters, int length, string end) in Credentials)
        {
            string value = prefix + RandomNumberGenerator.GetString(characters, length) + end
                + (rule == "openai-api-key" ? RandomNumberGenerator.GetString(characters, length) : "");
            string address = beforeAtSign ? value + "@example.invalid" : value;
            string trailer = $"Change the fixture\n\n{(person.Contains('-', StringComparison.Ordinal) && !person.Contains(' ', StringComparison.Ordinal) ? person : "Signed-off-by")}: Test Person <{address}>";
            string id;
            switch (person)
            {
                case "author": id = CommitFrom(basis, "Fixture metadata", rule, ("GIT_AUTHOR_EMAIL", address)); break;
                case "author's name": id = CommitFrom(basis, "Fixture metadata", rule, ("GIT_AUTHOR_NAME", address)); break;
                case "committer": id = CommitFrom(basis, "Fixture metadata", rule, ("GIT_COMMITTER_EMAIL", address)); break;
                case "tagger":
                    Git(Source, ("GIT_COMMITTER_EMAIL", address), "tag", "-a", rule, "-m", "Tag annotation", basis);
                    id = Git(Source, "rev-parse", "refs/tags/" + rule);
                    break;
                case "merged tag's tagger": id = MergeWithSignedTag(CommitFrom(basis, "Tagged parent", rule), rule, "Tag annotation", address); break;
                case "merged tag's sign-off": id = MergeWithSignedTag(CommitFrom(basis, "Tagged parent", rule), rule, trailer.Replace("\n", "\n ", StringComparison.Ordinal)); break;
                default: id = CommitFrom(basis, trailer, rule); break;
            }
            Git(Source, "push", "--quiet", "--", Remote, id + ":refs/tags/" + rule);
            expected.Add(new(id, kind, rule));
        }

        RepositoryHistoryScan scan = Adapter().ScanHistory(Clone, Remote, scanner);

        Assert.Equal(expected.Select(finding => finding.Rule + " " + finding.Kind + " " + finding.ObjectId).Order(StringComparer.Ordinal),
            scan.Findings.Select(finding => finding.Rule + " " + finding.Kind + " " + finding.ObjectId).Order(StringComparer.Ordinal));
        Assert.Equal(("findings", expected.Count), (scan.Secrets.Verdict, scan.Secrets.FindingCount));
    }

    [Theory]
    [InlineData(3_000, 2_000)]
    [InlineData(20_000, 200)]
    public void AHistoryChangingOneFilePerCommitInAWideFolderCanBeScanned(int commits, int files)
    {
        GitleaksScanner scanner = InstalledScanner();
        _ = Start();
        using var history = new MemoryStream();
        using (var writer = new StreamWriter(history, new UTF8Encoding(false), leaveOpen: true))
        {
            writer.Write("blob\nmark :1\ndata 8\nInitial.\n");
            for (int index = 0; index < commits; index++)
            {
                writer.Write("commit refs/heads/wide\ncommitter Fixture <fixture@example.invalid> ");
                writer.Write((1_790_000_000 + index).ToString(CultureInfo.InvariantCulture));
                writer.Write(" +0000\ndata 7\nFixture\n");
                if (index == 0)
                {
                    for (int file = 0; file < files; file++)
                        writer.Write(FormattableString.Invariant($"M 100644 :1 wide/file-{file:D4}.txt\n"));
                }
                else
                {
                    string content = index.ToString(CultureInfo.InvariantCulture);
                    writer.Write(FormattableString.Invariant($"M 100644 inline wide/file-{index % files:D4}.txt\ndata {content.Length}\n{content}\n"));
                }
                writer.Write('\n');
            }
            writer.Write("done\n");
        }
        history.Position = 0;
        using GitHardening hardening = GitHardening.Create();
        Assert.Equal(0, GitFileSource.Run(GitPushAdapter.Local(Source, hardening, ["fast-import", "--quiet", "--done"]), out _, history));
        Git(Source, "push", "--", Remote, "refs/heads/wide");

        Stopwatch elapsed = Stopwatch.StartNew();
        RepositoryHistoryScan scan;
        try { scan = Adapter().ScanHistory(Clone, Remote, scanner); }
        finally
        {
            TestContext.Current.TestOutputHelper?.WriteLine(
                FormattableString.Invariant($"History scan ({commits} commits, {files} files): {elapsed.Elapsed.TotalSeconds:F2} s."));
        }

        Assert.Equal("passed", scan.Secrets.Verdict);
        Assert.Equal(commits + 1, scan.Commits.Count);
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("two folders")]
    [InlineData("restored")]
    public void ASecretNameIsReportedOnceAtTheFirstCommitThatHoldsItInScanOrder(string history)
    {
        string material = SecretScanConfigurationTests.Token();
        GitleaksScanner scanner = InstalledScanner(material);
        _ = Start();
        string filename = material + ".txt";
        string expected = Add("first", "Original content.\n");
        if (history == "deleted")
        {
            File.WriteAllText(Path.Combine(Source, "first", "other.txt"), "New neighboring file.\n");
            expected = Record("Change a file beside the historical name");
        }
        if (history != "two folders")
        {
            File.Delete(Path.Combine(Source, "first", filename));
            Record("Remove the historical name");
        }
        if (history == "two folders") expected = Add("second", "Content in the second folder.\n");
        if (history == "restored") expected = Add("first", "Content after restoring the name.\n");
        Git(Source, "push", "--", Remote, "HEAD:refs/heads/historical");

        RepositoryHistoryScan scan = Adapter().ScanHistory(Clone, Remote, scanner);

        Assert.Equal("findings", scan.Secrets.Verdict);
        Assert.Equal(1, scan.Secrets.FindingCount);
        Assert.Equal(new HistoryScanFinding(expected, "file name", "github-pat"), Assert.Single(scan.Findings));
        Assert.False(JsonSerializer.Serialize(scan.Findings).Contains(material, StringComparison.Ordinal));

        string Add(string folder, string content)
        {
            string directory = Path.Combine(Source, folder);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, filename), content);
            return Record("Add a historical name");
        }

        string Record(string message)
        {
            Git(Source, "add", "-A");
            Git(Source, "commit", "--quiet", "-m", message);
            return Git(Source, "rev-parse", "HEAD");
        }
    }

    [Fact]
    public void MetadataImportKeepsEachFolderBounded()
    {
        _ = Start();
        using var history = new MemoryStream();
        using (var writer = new StreamWriter(history, new UTF8Encoding(false), leaveOpen: true))
        {
            for (int index = 0; index < 600; index++)
            {
                writer.Write("commit refs/heads/many\ncommitter Fixture <fixture@example.invalid> ");
                writer.Write((1_790_000_000 + index).ToString(CultureInfo.InvariantCulture));
                writer.Write(" +0000\ndata 7\nFixture\n\n");
            }
            writer.Write("done\n");
        }
        history.Position = 0;
        using GitHardening hardening = GitHardening.Create();
        Assert.Equal(0, GitFileSource.Run(GitPushAdapter.Local(Source, hardening, ["fast-import", "--quiet", "--done"]), out _, history));
        Git(Source, "push", "--", Remote, "refs/heads/many");
        var scanner = new HistoryScanner((directory, _) =>
        {
            string[] folders = Git(directory, "ls-tree", "--name-only", "refs/vericairn/history-text:metadata").Split('\n');
            Assert.Equal(["0", "1"], folders);
            Assert.Equal(1000, Git(directory, "ls-tree", "--name-only", "refs/vericairn/history-text:metadata/0").Split('\n').Length);
        });

        RepositoryHistoryScan scan = Adapter().ScanHistory(Clone, Remote, scanner);

        Assert.Equal("passed", scan.Secrets.Verdict);
        Assert.Equal(601, scan.Commits.Count);
    }

    [Fact]
    public void APartialRegisteredCloneFetchesEverythingForTheHistoryScan()
    {
        string basis = Start();
        string head = Publish(basis, "refs/heads/main", "Remote head");
        Git(Remote, "config", "uploadpack.allowFilter", "true");
        WorkspaceCleanup.Delete(Clone);
        Git(root, "clone", "--quiet", "--no-hardlinks", "--no-checkout", "--filter=blob:none", "--",
            new Uri(Remote).AbsoluteUri, Clone);
        Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(Clone, ".git", "objects", "pack"), "*.promisor"));
        GitleaksScanner scanner = InstalledScanner();

        RepositoryHistoryScan result = Adapter().ScanHistory(Clone, Remote, scanner);

        Assert.Equal("passed", result.Secrets.Verdict);
        Assert.Contains(result.Commits, commit => commit.Commit == basis);
        Assert.Contains(result.Commits, commit => commit.Commit == head);
    }

    private static GitleaksScanner InstalledScanner(string? withheld = null)
    {
        string? gitleaks = Environment.GetEnvironmentVariable("VERICAIRN_TEST_GITLEAKS");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(gitleaks), "Set VERICAIRN_TEST_GITLEAKS to an installed gitleaks of at least 8.25.0.");
        return new GitleaksScanner(info =>
        {
            if (info.FileName == "gitleaks") info.FileName = gitleaks!;
            ProcessResult result = BoundedProcess.Run(info, TestTiming.HangTimeout, GitleaksScanner.OutputLimit);
            if (withheld is not null)
            {
                Assert.False(result.StandardOutput.Contains(withheld, StringComparison.Ordinal));
                Assert.False(result.StandardError.Contains(withheld, StringComparison.Ordinal));
                const string Report = "--report-path=";
                string? report = info.ArgumentList.FirstOrDefault(argument => argument.StartsWith(Report, StringComparison.Ordinal))?[Report.Length..];
                if (report is not null && File.Exists(report))
                    Assert.False(File.ReadAllText(report).Contains(withheld, StringComparison.Ordinal));
            }
            return result;
        });
    }

    private (string Head, string NamedCommit) HistoricalName(string basis, string name)
    {
        Git(Source, "checkout", "--quiet", "--detach", basis);
        string file = Path.Combine(Source, name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "Fixture content.\n");
        Git(Source, "add", "--", name);
        Git(Source, "commit", "--quiet", "-m", "Historical name");
        string named = Git(Source, "rev-parse", "HEAD");
        Git(Source, "rm", "--", name);
        Git(Source, "commit", "--quiet", "-m", "Remove historical name");
        return (Git(Source, "rev-parse", "HEAD"), named);
    }

    private string MergeWithSignedTag(string basis, string name, string message, string tagger = "test@example.invalid")
    {
        string parent = CommitFrom(basis, "Tagged parent");
        return CommitWithRawHeader(parent, header => header.Insert(header.IndexOf("\nauthor ", StringComparison.Ordinal),
                "\nparent " + parent)
            + "\nmergetag object " + parent + "\n type commit\n tag " + name + "\n tagger Test <" + tagger + "> 1 +0000\n \n "
            + message + "\n -----BEGIN PGP SIGNATURE-----\n fixture-signature\n -----END PGP SIGNATURE-----");
    }

    private string CommitWithRawHeader(string basis, Func<string, string> edit)
    {
        string body = Git(Source, "cat-file", "commit", basis);
        int split = body.IndexOf("\n\n", StringComparison.Ordinal);
        Assert.True(split >= 0);
        string input = Path.Combine(root, "raw-commit");
        File.WriteAllText(input, edit(body[..split]) + body[split..] + "\n");
        // Preserve header text Git's normal object writer rejects, such as a suffix after the author timestamp.
        return Git(Source, "hash-object", "--literally", "-w", "-t", "commit", "--", input);
    }

    private string CommitWithRawMessage(string basis, byte[] message)
    {
        string body = Git(Source, "cat-file", "commit", basis);
        int split = body.IndexOf("\n\n", StringComparison.Ordinal);
        Assert.True(split >= 0);
        string input = Path.Combine(root, "raw-commit");
        File.WriteAllBytes(input, [.. Encoding.ASCII.GetBytes(body[..(split + 2)]), .. message]);
        return Git(Source, "hash-object", "-w", "-t", "commit", "--", input);
    }

    private string Start()
    {
        TestPrerequisites.RequireGit();
        Directory.CreateDirectory(Source);
        File.WriteAllText(Configuration, string.Empty);
        Git(Source, "init", "--quiet", "--initial-branch=main");
        string basis = Commit("Initial message", "Initial content.\n");
        Git(root, "clone", "--quiet", "--bare", "--no-hardlinks", "--", Source, Remote);
        Git(root, "clone", "--quiet", "--no-hardlinks", "--", Remote, Clone);
        return basis;
    }

    private string Publish(string basis, string reference, string message, string content = "Fixture content.\n")
    {
        string commit = CommitFrom(basis, message, content);
        Git(Source, "push", "--", Remote, commit + ":" + reference);
        return commit;
    }

    private string CommitFrom(string basis, string message, string content = "Fixture content.\n",
        (string Name, string Value)? identity = null)
    {
        Git(Source, "checkout", "--quiet", "--detach", basis);
        return Commit(message, content, identity);
    }

    private string Commit(string message, string content, (string Name, string Value)? identity = null)
    {
        File.WriteAllText(Path.Combine(Source, "fixture.txt"), content);
        Git(Source, "add", "--", "fixture.txt");
        Git(Source, identity, "commit", "--quiet", "-m", message);
        return Git(Source, "rev-parse", "HEAD");
    }

    private GitPushAdapter Adapter(Action<ProcessStartInfo>? before = null) => new(info =>
    {
        if (info.ArgumentList.Contains("ls-remote")) Assert.Contains(Remote, info.ArgumentList);
        if (info.ArgumentList.Contains("fetch"))
            Assert.Contains(info.ArgumentList, argument => argument == Remote || argument == "remote.vericairn-history.url=" + Remote);
        if (info.ArgumentList.Contains("config")) Configure(info);
        before?.Invoke(info);
        return BoundedProcess.Run(info, TestTiming.HangTimeout);
    });

    private string Git(string directory, params string[] arguments) => Git(directory, null, arguments);

    private string Git(string directory, (string Name, string Value)? identity, params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        info.Environment.Clear();
        foreach (string name in new[] { "PATH", "PATHEXT", "SystemRoot", "WINDIR", "HOME", "USERPROFILE", "TEMP", "TMP", "TMPDIR" })
            if (Environment.GetEnvironmentVariable(name) is { } value) info.Environment[name] = value;
        info.Environment["VERICAIRN_HISTORY_FIXTURE"] = "1";
        Configure(info);
        if (identity is { } field) info.Environment[field.Name] = field.Value;
        foreach (string setting in new[] { "user.name=Test", "user.email=test@example.invalid", "commit.gpgsign=false", "tag.gpgSign=false", "core.autocrlf=false",
            "maintenance.auto=false", "gc.auto=0" })
        {
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add(setting);
        }
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        ProcessResult result = BoundedProcess.Run(info, TestTiming.HangTimeout);
        Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, "The isolated fixture Git command did not succeed: " + arguments[0]);
        return result.StandardOutput.Trim();
    }

    private void Configure(ProcessStartInfo info)
    {
        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_CONFIG_GLOBAL"] = Configuration;
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) WorkspaceCleanup.Delete(root);
    }

    private sealed class HistoryScanner(Action<string, string> inspect) : ISecretScanner, IHistorySecretScanner
    {
        public SecretScan Scan(string directory, PushPlan plan) => throw new NotSupportedException("Use the whole-history scan.");

        public SecretScan ScanHistory(string directory, string refsDigest)
        {
            inspect(directory, refsDigest);
            return new("test-scanner", "1.0", refsDigest, "passed", 0);
        }
    }
}
