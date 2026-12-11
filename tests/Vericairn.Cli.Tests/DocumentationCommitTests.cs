// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Vericairn.Adapters.Git;
using Vericairn.DocsTool;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Service;

namespace Vericairn.Cli.Tests;

/// <summary>
/// FIX-208: a documentation set names only commits of the repository's pushed history. 0.9.5's frozen set retained build commit
/// b36db3ce, which a rebase had left on one machine: the build tooling's comparison and the shipped check passed there, where the commit
/// was a local object, the release workflow's comparison failed, and the set's hand-kept README named the same commit where no check read
/// it. Preparing, comparing and checking a set, and the release submission check, now refuse a commit id, in any of the set's files,
/// that no remote-tracking branch or tag reaches, and preparation refuses an overview that names another build than its manifest.
/// </summary>
[Collection("cli")]
public sealed class DocumentationCommitTests
{
    private static readonly string[] GitSettings = ["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", "-c", "tag.gpgsign=false", "-c", "core.autocrlf=false"];

    private static readonly string[] WithGuide = ["README.md", "guide.md"];
    private static readonly string[] ReadmeOnly = ["README.md"];
    private static readonly string[] WithInstall = ["README.md", "install.md"];

    // An id no repository holds, and one a link to another repository names.
    private const string Fabricated = "5eed2080c0ffee2080d0c52080feed2080bead20";
    private const string Elsewhere = "fedcba9876543210fedcba9876543210fedcba98";

    private const string Index = """
        {
          "format": "vericairn.frozen-docs/1",
          "sets": {
            "0.0.9": {
              "README.md": "sha256:0000000000000000000000000000000000000000000000000000000000000000"
            }
          }
        }

        """;

    [Fact]
    public void TheGitAdapterTellsPushedTaggedLocalPreRebaseAbsentAndShallowCommitsApart()
    {
        string root = CliHarness.TempDirectory("commit-publications");
        try
        {
            History history = History.Create(Path.Combine(root, "repository"));
            var git = new GitCommandAdapter();
            string inside = Path.Combine(history.Root, "docs");
            Directory.CreateDirectory(inside);

            CommitPublications? read = git.Publications(inside, [history.Pushed, history.Local, history.Tagged, history.PreRebase, Fabricated]);
            Assert.NotNull(read);
            Assert.Equal("https://github.com/example/widget.git", read.Origin);
            Assert.Equal(CommitPublication.Published, read.Commits[history.Pushed]);
            Assert.Equal(CommitPublication.Published, read.Commits[history.Tagged]);
            Assert.Equal(CommitPublication.Unpublished, read.Commits[history.Local]);
            Assert.Equal(CommitPublication.Unpublished, read.Commits[history.PreRebase]);
            Assert.Equal(CommitPublication.Absent, read.Commits[Fabricated]);

            // A shallow clone holds only its boundary: what lies past it is unknown, never absent.
            string shallow = Path.Combine(root, "shallow");
            Git(root, "clone", "--quiet", "--depth", "1", "--branch", "main", "file://" + history.Root, shallow);
            CommitPublications? clipped = git.Publications(shallow, [history.Local, history.Pushed, Fabricated]);
            Assert.NotNull(clipped);
            Assert.Equal(CommitPublication.Published, clipped.Commits[history.Local]);
            Assert.Equal(CommitPublication.Unknown, clipped.Commits[history.Pushed]);
            Assert.Equal(CommitPublication.Unknown, clipped.Commits[Fabricated]);

            // Only commit ids are asked, and only of a repository.
            Assert.Null(git.Publications(history.Root, ["HEAD"]));
            Assert.Null(git.Publications(history.Root, [history.Pushed.ToUpperInvariant()]));
            string outside = Path.Combine(root, "outside");
            Directory.CreateDirectory(outside);
            Assert.Null(git.Publications(outside, [history.Pushed]));
        }
        finally { CliHarness.Delete(root); }
    }

    [Fact]
    public void ReadingATreeAtACommitTakesADirectoryBelowTheTopLevel()
    {
        string root = CliHarness.TempDirectory("nested-tree");
        try
        {
            History history = History.Create(root);
            string set = Path.Combine(root, "docs", "releases", "1.0.0");
            Directory.CreateDirectory(Path.Combine(set, "inputs"));
            File.WriteAllText(Path.Combine(set, "README.md"), "# Widget 1.0.0\n");
            File.WriteAllText(Path.Combine(set, "inputs", "commands.json"), "{}\n");
            File.WriteAllText(Path.Combine(root, "docs", "guide.md"), "# Guide\n");
            Git(root, "add", "--all");
            Git(root, "commit", "--quiet", "-m", "The set");
            string head = Git(root, "rev-parse", "HEAD").Trim();

            var git = new GitCommandAdapter();
            IReadOnlyList<SourceFile>? files = git.ReadTreeAtCommit(root, head, ["docs/releases/1.0.0"]);
            Assert.NotNull(files);
            Assert.Equal(["docs/releases/1.0.0/README.md", "docs/releases/1.0.0/inputs/commands.json"], files.Select(f => f.Path));
            Assert.Equal("# Widget 1.0.0\n", Encoding.UTF8.GetString(files[0].Bytes));
            Assert.Empty(git.ReadTreeAtCommit(root, head, ["docs/releases/2.0.0"])!);
            foreach (string unsafePath in new[] { "docs/../records", "docs//releases", "docs/releases/", "..", "docs\\releases" })
                Assert.Null(git.ReadTreeAtCommit(root, head, [unsafePath]));
            Assert.Null(git.ReadTreeAtCommit(root, Fabricated, ["docs/releases/1.0.0"]));
        }
        finally { CliHarness.Delete(root); }
    }

    [Fact]
    public void EveryCommitIdIsFoundWithItsLineAndALinkToAnotherRepositoryIsLeftToIt()
    {
        string sha256 = new('a', 64);
        string text = $"# Set\n\nBuild `{Fabricated}`.\nsha256:{sha256} and x{Fabricated} and {Fabricated.ToUpperInvariant()} are not ids.\n" +
            $"[Ours](https://github.com/Example/Widget/commit/{Fabricated}) and [theirs](https://github.com/example/widget-docs/tree/{Elsewhere}).\n";
        IReadOnlyList<DocumentationCommits.Occurrence> found = DocumentationCommits.Find("README.md", text);
        Assert.Equal([3, 5, 5], found.Select(o => o.Line));
        Assert.Equal([Fabricated, Fabricated, Elsewhere], found.Select(o => o.Commit));
        Assert.Null(found[0].Link);
        Assert.Equal("github.com/Example/Widget/commit/", found[1].Link);

        foreach (string origin in new[] { "https://github.com/example/widget.git", "git@github.com:example/widget.git", "ssh://git@github.com/example/widget", "https://token@github.com/Example/Widget/" })
        {
            Assert.Equal("github.com/example/widget", DocumentationCommits.Repository(origin));
            Assert.True(DocumentationCommits.Judged(found[0], origin));
            Assert.True(DocumentationCommits.Judged(found[1], origin));
            Assert.False(DocumentationCommits.Judged(found[2], origin));
        }

        // Without an origin naming a repository on a host, every id is judged.
        foreach (string? origin in new[] { null, "", "/srv/git/widget.git", "file:///srv/git/widget.git", "C:\\repos\\widget" })
        {
            Assert.Null(DocumentationCommits.Repository(origin));
            Assert.True(DocumentationCommits.Judged(found[2], origin));
        }
    }

    [Fact]
    public void DocsCheckRefusesEveryCommitIdNoBranchOrTagOfItsRepositoryReaches()
    {
        string root = CliHarness.TempDirectory("docs-check-commits");
        try
        {
            History history = History.Create(Path.Combine(root, "repository"));
            // A set before 0.8.0, which keeps no reference inventory, so that only its commits are in question.
            string set = Path.Combine(history.Root, "docs", "releases", "0.7.0");
            Directory.CreateDirectory(set);
            File.WriteAllText(Path.Combine(set, "manifest.json"), JsonSerializer.Serialize(new { format = "vericairn.docs/1", version = "0.7.0", commit = history.Pushed, documents = WithGuide }));

            // 0.9.5's case: the hand-kept README names the pre-rebase build commit; a guide names an id that is no commit, a commit of
            // this repository through a link and another repository's commit through its link.
            File.WriteAllText(Path.Combine(set, "README.md"), $"# Widget 0.7.0\n\nThe Release build of `{history.PreRebase}` generated the references.\n");
            File.WriteAllText(Path.Combine(set, "guide.md"), $"# Guide\n\nSource commit: `{Fabricated}`.\n" +
                $"The tagged fix is `{history.Tagged}`; [its follow-up](https://github.com/example/widget/commit/{history.Local}).\n" +
                $"[The example estate](https://github.com/example/estate/tree/{Elsewhere}).\n");

            CliHarness.Outcome refused = CliHarness.Run("--json", "docs", "check", set);
            Assert.True(refused.Code == 1, refused.Out + refused.Err);
            JsonElement[] findings = [.. refused.Json.GetProperty("findings").EnumerateArray().Where(f => f.GetProperty("Code").GetString() == "docs.commit")];
            Assert.Equal(3, findings.Length);
            Assert.All(findings, f => Assert.Equal("error", f.GetProperty("severity").GetString()));
            Assert.Contains(findings, f => f.GetProperty("Location").GetString() == "README.md" && f.GetProperty("Message").GetString()!.StartsWith($"Line 3 names commit {history.PreRebase}, which no remote-tracking branch or tag", StringComparison.Ordinal));
            Assert.Contains(findings, f => f.GetProperty("Location").GetString() == "guide.md" && f.GetProperty("Message").GetString()!.StartsWith("Line 3 names a forty-digit id that is no commit of the repository", StringComparison.Ordinal));
            Assert.Contains(findings, f => f.GetProperty("Location").GetString() == "guide.md" && f.GetProperty("Message").GetString()!.StartsWith($"Line 4 names commit {history.Local},", StringComparison.Ordinal));
            // An id that is no commit may be a secret: it is located, never printed.
            Assert.DoesNotContain(Fabricated, refused.Out + refused.Err, StringComparison.Ordinal);
            Assert.DoesNotContain(Elsewhere, refused.Out + refused.Err, StringComparison.Ordinal);

            // Commits a remote-tracking branch or a tag reaches pass.
            File.WriteAllText(Path.Combine(set, "README.md"), $"# Widget 0.7.0\n\nThe Release build of `{history.Pushed}` generated the references.\n");
            File.WriteAllText(Path.Combine(set, "guide.md"), $"# Guide\n\nThe tagged fix is `{history.Tagged}`.\n[The example estate](https://github.com/example/estate/tree/{Elsewhere}).\n");
            CliHarness.Outcome passed = CliHarness.Run("docs", "check", set);
            Assert.True(passed.Code == 0, passed.Out + passed.Err);
            Assert.Contains("complete: 0 errors, 0 warnings", passed.Out, StringComparison.Ordinal);

            // A set that lies in no repository, and one in a shallow clone that lacks a commit, are not judged; a warning says so.
            string outside = Path.Combine(root, "outside", "0.7.0");
            Directory.CreateDirectory(outside);
            foreach (string file in Directory.GetFiles(set)) File.Copy(file, Path.Combine(outside, Path.GetFileName(file)));
            File.WriteAllText(Path.Combine(outside, "README.md"), $"# Widget 0.7.0\n\nThe Release build of `{history.PreRebase}` generated the references.\n");
            CliHarness.Outcome unjudged = CliHarness.Run("--json", "docs", "check", outside);
            Assert.Equal(0, unjudged.Code);
            Assert.Equal(1, unjudged.Json.GetProperty("warnings").GetInt32());
            JsonElement warning = Assert.Single(unjudged.Json.GetProperty("findings").EnumerateArray());
            Assert.Equal("warning", warning.GetProperty("severity").GetString());
            Assert.Contains("lies in no repository", warning.GetProperty("Message").GetString(), StringComparison.Ordinal);

            string shallow = Path.Combine(root, "shallow");
            Git(root, "clone", "--quiet", "--depth", "1", "--branch", "main", "file://" + history.Root, shallow);
            string clipped = Path.Combine(shallow, "docs", "releases", "0.7.0");
            Directory.CreateDirectory(clipped);
            File.WriteAllText(Path.Combine(clipped, "manifest.json"), JsonSerializer.Serialize(new { format = "vericairn.docs/1", version = "0.7.0", commit = history.Local, documents = ReadmeOnly }));
            File.WriteAllText(Path.Combine(clipped, "README.md"), $"# Widget 0.7.0\n\nThe Release build of `{history.Local}` generated the references, after `{history.Pushed}`.\n");
            CliHarness.Outcome partial = CliHarness.Run("--json", "docs", "check", clipped);
            Assert.True(partial.Code == 0, partial.Out + partial.Err);
            JsonElement unknown = Assert.Single(partial.Json.GetProperty("findings").EnumerateArray());
            Assert.Equal("warning", unknown.GetProperty("severity").GetString());
            Assert.Contains("a shallow clone, lacks", unknown.GetProperty("Message").GetString(), StringComparison.Ordinal);
        }
        finally { CliHarness.Delete(root); }
    }

    [Fact]
    public void CompareAndPrepareRefuseABuildCommitNoBranchOrTagReachesBeforeAnyFileIsWritten()
    {
        string root = CliHarness.TempDirectory("docs-build-commit");
        try
        {
            (string releases, string set, string declaration) = BuildSet(root);
            Assert.Equal(0, Tool(() => ReferenceSet.Generate(set, declaration, json: false), CommitPublication.Published).Code);
            string build = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(set, "manifest.json"))).RootElement.GetProperty("commit").GetString()!;
            Assert.Equal(0, Tool(() => ReferenceSet.CompareWithBuild(set, json: false), CommitPublication.Published).Code);

            // 0.9.5's case: the set retains a build commit that is a local object no branch or tag reaches, as one a rebase left behind.
            (int code, string text) = Tool(() => ReferenceSet.CompareWithBuild(set, json: false), CommitPublication.Unpublished);
            Assert.Equal(1, code);
            Assert.Contains($"ERROR docs.build-commit manifest.json: The build commit {build} is in this repository, but no remote-tracking branch or tag reaches it", text, StringComparison.Ordinal);
            Assert.Contains("Build from a pushed commit", text, StringComparison.Ordinal);
            (code, text) = Tool(() => ReferenceSet.CompareWithBuild(set, json: false), CommitPublication.Absent);
            Assert.Equal(1, code);
            Assert.Contains($"The build commit {build} is not in this repository's history", text, StringComparison.Ordinal);
            (code, text) = Tool(() => ReferenceSet.CompareWithBuild(set, json: false), CommitPublication.Unknown);
            Assert.Equal(1, code);
            Assert.Contains($"The build commit {build} is not in this shallow clone", text, StringComparison.Ordinal);

            // Read from the repository's own history, a commit it does not hold is refused as well, in a full or a shallow clone.
            string manifestPath = Path.Combine(set, "manifest.json");
            byte[] manifest = File.ReadAllBytes(manifestPath);
            File.WriteAllText(manifestPath, Encoding.UTF8.GetString(manifest).Replace(build, Fabricated, StringComparison.Ordinal));
            (code, text) = Tool(() => ReferenceSet.CompareWithBuild(set, json: false), answer: null);
            Assert.Equal(1, code);
            Assert.Contains($"ERROR docs.build-commit manifest.json: The build commit {Fabricated} is not in this", text, StringComparison.Ordinal);
            File.WriteAllBytes(manifestPath, manifest);

            // Prepare refuses before anything is written: the set is neither assembled, frozen nor indexed.
            Directory.Delete(set, recursive: true);
            Dictionary<string, byte[]> before = Snapshot(releases);
            (code, text) = Tool(() => ReferenceSet.Prepare(set, declaration, json: false), CommitPublication.Unpublished);
            Assert.Equal(2, code);
            Assert.Contains($"The build commit {build} is in this repository, but no remote-tracking branch or tag reaches it", text, StringComparison.Ordinal);
            Assert.Contains("Build from a pushed commit", text, StringComparison.Ordinal);
            Assert.False(Directory.Exists(set));
            AssertSame(before, Snapshot(releases));
        }
        finally { CliHarness.Delete(root); }
    }

    [Fact]
    public void PreparationRefusesAnOverviewThatNamesAnotherBuildThanItsManifest()
    {
        string root = CliHarness.TempDirectory("docs-build-sentence");
        try
        {
            // A set before 0.8.0, which keeps no reference inventory, so that the freeze's check passes and only the overview is in question.
            string docs = Path.Combine(root, "docs"), releases = Path.Combine(docs, "releases"), set = Path.Combine(releases, "0.7.9");
            Directory.CreateDirectory(set);
            File.WriteAllText(Path.Combine(docs, "install.md"), "# Install 0.7.9\n");
            string declaration = Path.Combine(releases, "documents.json");
            File.WriteAllText(declaration, JsonSerializer.Serialize(WithInstall));
            File.WriteAllText(Path.Combine(releases, "frozen-sha256.json"), Index);
            string kept = new('c', 40), earlier = new('d', 40);
            File.WriteAllText(Path.Combine(set, "manifest.json"), JsonSerializer.Serialize(new { format = "vericairn.docs/1", version = "0.7.9", commit = kept, documents = WithInstall }));

            // 0.9.5's case: the overview still names the build its references were first generated from.
            string readme = Path.Combine(set, "README.md");
            File.WriteAllText(readme, $"# Vericairn 0.7.9\n\n## This documentation set\n\nThe Release build of `{earlier}` generated the references on\nDecember 10, 2026 UTC. The release commit is a different one.\n");
            Dictionary<string, byte[]> before = Snapshot(releases);
            (int code, string text) = Tool(() => ReferenceSet.Assemble(set, declaration, json: false, keepReferences: true), CommitPublication.Published);
            Assert.Equal(2, code);
            Assert.Contains($"The set's overview, README.md, names, at line 5, a build other than {kept}, the build commit of the set's references", text, StringComparison.Ordinal);
            Assert.Contains("never rewritten", text, StringComparison.Ordinal);
            Assert.DoesNotContain(earlier, text, StringComparison.Ordinal);
            AssertSame(before, Snapshot(releases));

            // An overview taken from a file is refused before it is taken.
            File.Delete(readme);
            string overview = Path.Combine(root, "overview.md");
            File.WriteAllText(overview, $"# Vericairn 0.7.9\n\nThe references come from the build of `{earlier}`.\n");
            before = Snapshot(releases);
            (code, text) = Tool(() => ReferenceSet.Assemble(set, declaration, json: false, overview: overview, keepReferences: true), CommitPublication.Published);
            Assert.Equal(2, code);
            Assert.Contains("at line 3, a build other than " + kept, text, StringComparison.Ordinal);
            AssertSame(before, Snapshot(releases));

            // An overview whose build sentence names the manifest's build commit, and another commit outside any build sentence, is kept.
            File.WriteAllText(overview, $"# Vericairn 0.7.9\n\nThe Release build of `{kept}` generated the references.\nThe previous release is `{earlier}`.\n");
            (code, text) = Tool(() => ReferenceSet.Assemble(set, declaration, json: false, overview: overview, keepReferences: true), CommitPublication.Published);
            Assert.True(code == 0, text);
            Assert.Equal(File.ReadAllBytes(overview), File.ReadAllBytes(readme));

            // An overview revised after assembling to name another build is refused at the freeze, and nothing is frozen.
            File.WriteAllText(readme, $"# Vericairn 0.7.9\n\nThe Release build of `{earlier}` generated the references.\n");
            string frozen = File.ReadAllText(Path.Combine(releases, "frozen-sha256.json"));
            (code, text) = Tool(() => ReferenceSet.Freeze(set, json: false), CommitPublication.Published);
            Assert.Equal(2, code);
            Assert.Contains($"names, at line 3, a build other than {kept}", text, StringComparison.Ordinal);
            Assert.Equal(frozen, File.ReadAllText(Path.Combine(releases, "frozen-sha256.json")));

            // When this build regenerates the references, the overview that named the build the set held before is refused first.
            (string buildReleases, string buildSet, string buildDeclaration) = BuildSet(Path.Combine(root, "build"));
            File.WriteAllText(Path.Combine(buildSet, "manifest.json"), JsonSerializer.Serialize(new { format = "vericairn.docs/1", version = ReferenceSet.ReleaseVersion, commit = earlier }));
            File.WriteAllText(Path.Combine(buildSet, "README.md"), $"# Vericairn {ReferenceSet.ReleaseVersion}\n\nThe Release build of `{earlier}` generated the references.\n");
            before = Snapshot(buildReleases);
            (code, text) = Tool(() => ReferenceSet.Assemble(buildSet, buildDeclaration, json: false), CommitPublication.Published);
            Assert.Equal(2, code);
            Assert.Contains("names, at line 3, a build other than ", text, StringComparison.Ordinal);
            AssertSame(before, Snapshot(buildReleases));
            (code, text) = Tool(() => ReferenceSet.Prepare(buildSet, buildDeclaration, json: false), CommitPublication.Published);
            Assert.Equal(2, code);
            Assert.Contains("revise its build sentence", text, StringComparison.Ordinal);
            AssertSame(before, Snapshot(buildReleases));
        }
        finally { CliHarness.Delete(root); }
    }

    [Fact]
    public void TheReleaseCheckRefusesACommitIdTheSetNamesThatNoBranchOrTagOfTheClonesReaches()
    {
        Directory.Delete(CliHarness.TempDirectory("release-check-bootstrap")); // Initialize the harness's isolated home first.
        using var estate = new TestEstate(recordFormat: 2);
        var product = estate.Add("product", estate.OperatorId, """
            {"name":"Widget","slug":"widget","summary":"Fixture product.","editions":[{"name":"Community","slug":"community","summary":"Fixture edition."}],
             "surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}],"release":{"destination":{"provider":"github-releases","settings":{"repository":"Example/widget"}}}}
            """);
        using var api = EstateService.Open(estate.Root);
        var provider = new FakeReleaseProvider();
        api.Providers = new ProviderRegistry();
        api.Providers.Register(provider);
        string published = new('1', 40), local = new('2', 40);
        var set = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["docs/releases/1.0.0/README.md"] = $"# Widget 1.0.0\n\nThe Release build of `{published}` generated the references.\n",
            ["docs/releases/1.0.0/guide.md"] = $"# Guide\n\nRebased away: `{local}`.\nNo commit at all: `{Fabricated}`.\n[Another repository](https://github.com/example/estate/tree/{Elsewhere}).\n",
        };
        IReadOnlyList<SourceFile>? readable = [.. set.Select(f => new SourceFile(f.Key, Encoding.UTF8.GetBytes(f.Value)))];
        var asked = new List<string>();
        CommitPublications? Held(IReadOnlyCollection<string> commits)
        {
            asked.AddRange(commits);
            return new("https://github.com/Example/widget.git", commits.ToDictionary(c => c, c => c == published ? CommitPublication.Published
                : c == local ? CommitPublication.Unpublished : CommitPublication.Absent, StringComparer.Ordinal));
        }

        ReleaseGateSource.Prepare(api, "Example/widget", provider.HeadSha, files: path => path == "docs/releases/1.0.0/manifest.json" ? "{}"u8.ToArray() : null,
            trees: directory => directory == "docs/releases/1.0.0" ? readable : null, publications: Held);
        string[] arguments = ["--estate", estate.Root, "--json", "release", "submit", "--check", "--product", product.Id,
            "--version", "1.0.0", "--commit", provider.HeadSha, "--expected", product.ComputedHash, "--by", estate.OperatorId];

        CliHarness.Outcome refused = CliHarness.RunWithApi(api, null, arguments);
        Assert.Equal(2, refused.Code);
        JsonElement[] objections = [.. refused.Json.GetProperty("check").GetProperty("objections").EnumerateArray()];
        Assert.All(objections, o => Assert.Equal("release.documentation-commit", o.GetProperty("code").GetString()));
        Assert.Equal(2, objections.Length);
        Assert.All(objections, o => Assert.Equal("docs/releases/1.0.0/guide.md", o.GetProperty("location").GetString()));
        Assert.Contains(objections, o => o.GetProperty("message").GetString()!.StartsWith($"Line 3 names commit {local}, which no remote-tracking branch or tag of the registered clone reaches", StringComparison.Ordinal));
        Assert.Contains(objections, o => o.GetProperty("message").GetString()!.StartsWith("Line 4 names a forty-digit id that is no commit of the registered clone", StringComparison.Ordinal));
        Assert.All(objections, o => Assert.Contains("generate its references from a pushed commit", o.GetProperty("nextAction").GetString(), StringComparison.Ordinal));
        Assert.DoesNotContain(Fabricated, refused.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(Elsewhere, refused.Out, StringComparison.Ordinal);
        Assert.Contains(local, asked);
        Assert.Empty(provider.Dispatches);

        // Every id reached, the check passes; a set that exists and cannot be read completely is refused.
        set["docs/releases/1.0.0/guide.md"] = "# Guide\n";
        readable = [.. set.Select(f => new SourceFile(f.Key, Encoding.UTF8.GetBytes(f.Value)))];
        CliHarness.Outcome passed = CliHarness.RunWithApi(api, null, arguments);
        Assert.True(passed.Code == 0, passed.Out + passed.Err);
        readable = null;
        CliHarness.Outcome unread = CliHarness.RunWithApi(api, null, arguments);
        Assert.Equal(2, unread.Code);
        JsonElement objection = Assert.Single(unread.Json.GetProperty("check").GetProperty("objections").EnumerateArray());
        Assert.Equal("docs/releases/1.0.0", objection.GetProperty("location").GetString());
        Assert.Contains("could not be read completely", objection.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Empty(provider.Dispatches);
    }

    // A set for this build's own version beside the sets, with the documents it declares, as the preparation tests make one.
    private static (string Releases, string Set, string Declaration) BuildSet(string root)
    {
        string docs = Path.Combine(root, "docs"), releases = Path.Combine(docs, "releases"), set = Path.Combine(releases, ReferenceSet.ReleaseVersion);
        Directory.CreateDirectory(set);
        string[] declared = ["README.md", "install.md", "cli-reference.md", "cli-client-outcomes.md", "api-reference.md", "record-reference.md", "api.md"];
        string declaration = Path.Combine(releases, "documents.json");
        File.WriteAllText(declaration, JsonSerializer.Serialize(declared));
        File.WriteAllText(Path.Combine(releases, "frozen-sha256.json"), Index);
        File.WriteAllText(Path.Combine(docs, "install.md"), $"# Install {ReferenceSet.ReleaseVersion}\n");
        File.WriteAllText(Path.Combine(docs, "api-v1.md"), "# API v1\n");
        File.WriteAllText(Path.Combine(docs, "cli-client-outcomes.md"), "# The maintained copy\n");
        return (releases, set, declaration);
    }

    // The tool's output and refusals together, with the given answer to whether a branch or tag reaches each commit; null reads the
    // build repository's own history.
    private static (int Code, string Text) Tool(Func<int> action, CommitPublication? answer)
    {
        var output = new StringWriter { NewLine = "\n" };
        TextWriter previousOut = Console.Out, previousError = Console.Error;
        Func<string, CommitPublication?>? previous = ReferenceSet.PublicationForTests;
        ReferenceSet.PublicationForTests = answer is null ? null : _ => answer;
        Console.SetOut(output);
        Console.SetError(output);
        try
        {
            return (action(), output.ToString().Trim());
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
            ReferenceSet.PublicationForTests = previous;
        }
    }

    private static Dictionary<string, byte[]> Snapshot(string directory) =>
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .ToDictionary(p => Path.GetRelativePath(directory, p).Replace('\\', '/'), File.ReadAllBytes, StringComparer.Ordinal);

    private static void AssertSame(Dictionary<string, byte[]> expected, Dictionary<string, byte[]> actual)
    {
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), actual.Keys.Order(StringComparer.Ordinal));
        foreach ((string path, byte[] bytes) in expected) Assert.True(bytes.AsSpan().SequenceEqual(actual[path]), path + " differs");
    }

    private static string Git(string directory, params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in GitSettings.Concat(arguments)) info.ArgumentList.Add(argument);
        using Process process = Process.Start(info)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit((int)TestTiming.HangTimeout.TotalMilliseconds));
        Assert.True(process.ExitCode == 0, error.GetAwaiter().GetResult());
        return output.GetAwaiter().GetResult();
    }

    // A repository whose history holds a commit a remote-tracking branch reaches, one only a tag reaches, a local commit on its branch
    // and a commit no ref reaches, as a rebase leaves behind; its origin names a repository on a host, which nothing here contacts.
    private sealed record History(string Root, string Pushed, string Local, string Tagged, string PreRebase)
    {
        internal static History Create(string root)
        {
            Directory.CreateDirectory(root);
            Git(root, "init", "--quiet", "--initial-branch=main");
            Git(root, "config", "remote.origin.url", "https://github.com/example/widget.git");
            string Commit(string file)
            {
                File.WriteAllText(Path.Combine(root, file), file + "\n");
                Git(root, "add", file);
                Git(root, "commit", "--quiet", "-m", file);
                return Git(root, "rev-parse", "HEAD").Trim();
            }

            string pushed = Commit("pushed.txt");
            Git(root, "update-ref", "refs/remotes/origin/main", pushed);
            string local = Commit("local.txt");
            Git(root, "checkout", "--quiet", "-b", "side", pushed);
            string tagged = Commit("tagged.txt");
            Git(root, "tag", "v1", tagged);
            Git(root, "checkout", "--quiet", "-b", "rebased", pushed);
            string preRebase = Commit("rebased.txt");
            Git(root, "checkout", "--quiet", "main");
            Git(root, "branch", "--quiet", "-D", "side", "rebased");
            return new History(root, pushed, local, tagged, preRebase);
        }
    }
}
