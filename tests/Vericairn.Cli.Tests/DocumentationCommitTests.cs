// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Vericairn.Adapters.Git;
using Vericairn.DocsTool;
using Vericairn.Records.Estate;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Packs.Software;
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

            // Only commit ids are asked, and only of a repository: a path in none is refused, saying so.
            Assert.Null(git.Publications(history.Root, ["HEAD"]));
            Assert.Null(git.Publications(history.Root, [history.Pushed.ToUpperInvariant()]));
            string outside = Path.Combine(root, "outside");
            Directory.CreateDirectory(outside);
            Assert.Contains("not inside a git working tree", Assert.Throws<ProviderRefusedException>(() => git.Publications(outside, [history.Pushed])).Message, StringComparison.Ordinal);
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
        string text = $"# Set\n\nBuild `{Fabricated}`.\nsha256:{sha256} and x{Fabricated.ToUpperInvariant()} are not ids.\n" +
            $"[Ours](https://github.com/Example/Widget/commit/{Fabricated.ToUpperInvariant()}) and [theirs](https://github.com/example/widget-docs/tree/{MixedCase(Elsewhere)}).\n";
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

        // Only a link whose host and path name another repository is left to it. This repository in any of its forms, a link that
        // names no repository and an id after a URL that has ended are judged (review round 1).
        const string Origin = "https://github.com/example/widget.git";
        string[] ours =
        [
            $"https://raw.githubusercontent.com/example/widget/{Fabricated}/README.md", $"https://www.github.com/example/widget/commit/{Fabricated}",
            $"https://github.com/example/widget.git/commit/{Fabricated}", $"https://api.github.com/repos/example/widget/commits/{Fabricated}",
            $"x://{Fabricated}", $"https://example.com/{Fabricated}", $"{{\"url\":\"https://github.com/example/other\",\"commit\":\"{Fabricated}\"}}",
            $"<https://github.com/Example/WIDGET/tree/{Fabricated}>", $"https://github.com/example/widget/blob/{Fabricated}/README.md",
            // A forge's API host names no repository here, so that the foundation holds no GitHub request endpoint; its links are judged.
            $"https://api.github.com/repos/example/other/commits/{Fabricated}",
            // A dot segment or a percent-encoded character can make a path resolve elsewhere than it reads (review round 3).
            $"https://github.com/example/other/../widget/commit/{Fabricated}", $"https://github.com/example/./widget/commit/{Fabricated}",
            $"https://github.com/example/widget%2Fcommit/{Fabricated}",
        ];
        string[] theirs =
        [
            $"https://github.com/example/other/commit/{Fabricated}", $"https://www.github.com/example/other/tree/{Fabricated}",
            $"https://raw.githubusercontent.com/example/other/{Fabricated}/README.md",
            $"https://github.com/example/other_repo/commit/{Fabricated}",
            $"<https://github.com/example/other/tree/branch)/{Fabricated}>",
            $"<https://github.com/example/other/tree/a~b/[draft]/{Fabricated}>",
            $"[x](<https://github.com/example/other/blob/main/demo!/file/-/{Fabricated}>)",
            $"See [the list\n2. continued](<https://github.com/example/other/commit built from {Fabricated}>)",
            $"> See [the list\ncontinued](<https://github.com/example/other/commit built from {Fabricated}>)",
            $"[a fork](https://github.com/someone/widget.git/commit/{Fabricated})", $"https://gitlab.com/example/group/widget/-/commit/{Fabricated}",
        ];
        foreach (string link in ours) Assert.True(DocumentationCommits.Judged(Assert.Single(DocumentationCommits.Find("guide.md", link)), Origin), link);
        foreach (string link in theirs) Assert.False(DocumentationCommits.Judged(Assert.Single(DocumentationCommits.Find("guide.md", link)), Origin), link);
        Assert.Null(DocumentationCommits.LinkRepository("api.github.com/repos/Example/Widget/commits/"));
        Assert.Equal("github.com/example/widget", DocumentationCommits.LinkRepository("raw.githubusercontent.com/Example/Widget/"));
        Assert.Equal("gitlab.com/example/group/widget", DocumentationCommits.LinkRepository("gitlab.com/example/group/widget/-/commit/"));
        Assert.Null(DocumentationCommits.LinkRepository("api.github.com/users/example/"));
        Assert.Null(DocumentationCommits.LinkRepository("example.com/"));

        // A path names a repository only on a known forge host or the origin's own host, before any query or fragment (review round 2).
        foreach (string link in new[] { $"https://example.com/a/b/{Fabricated}", $"https://vericairn.com/releases/notes/{Fabricated}", $"ssh://git@github.com/example/widget.git#{Fabricated}" })
            Assert.True(DocumentationCommits.Judged(Assert.Single(DocumentationCommits.Find("guide.md", link)), Origin), link);
        Assert.Null(DocumentationCommits.LinkRepository("example.com/a/b/"));
        Assert.Equal("git.example.org/team/other", DocumentationCommits.LinkRepository("git.example.org/team/other/commit/", "git.example.org"));
        const string SelfHosted = "https://git.example.org/team/widget.git";
        Assert.False(DocumentationCommits.Judged(Assert.Single(DocumentationCommits.Find("guide.md", $"https://git.example.org/team/other/commit/{Fabricated}")), SelfHosted));
        Assert.True(DocumentationCommits.Judged(Assert.Single(DocumentationCommits.Find("guide.md", $"https://git.example.org/team/widget/commit/{Fabricated}")), SelfHosted));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DocsCheckAttributesForeignCommitLinksOnlyWithAHostedOrigin(bool hostedOrigin)
    {
        string root = CliHarness.TempDirectory("docs-foreign-commit-origin");
        try
        {
            string set = CloneWithCommitLink(root, "estate", Elsewhere);
            if (hostedOrigin)
            {
                Git(Path.Combine(root, "clone"), "remote", "set-url", "origin", "https://github.com/example/widget.git");
                CliHarness.Outcome accepted = CliHarness.Run("--json", "docs", "check", set);
                Assert.True(accepted.Code == 0, accepted.Out + accepted.Err);
                Assert.Empty(accepted.Json.GetProperty("findings").EnumerateArray());
            }
            else
            {
                AssertMissingCommitFinding(set, hostedOrigin: false);
            }
        }
        finally
        {
            CliHarness.Delete(root);
        }
    }

    [Fact]
    public void DocsCheckRefusesOwnMissingCommitWithEitherOrigin()
    {
        string root = CliHarness.TempDirectory("docs-own-commit-origin");
        try
        {
            string set = CloneWithCommitLink(root, "widget", Fabricated);
            Git(Path.Combine(root, "clone"), "remote", "set-url", "origin", "https://github.com/example/widget.git");
            AssertMissingCommitFinding(set, hostedOrigin: true);

            Git(Path.Combine(root, "clone"), "remote", "set-url", "origin", Path.Combine(root, "source"));
            AssertMissingCommitFinding(set, hostedOrigin: false);
        }
        finally
        {
            CliHarness.Delete(root);
        }
    }

    private static string CloneWithCommitLink(string root, string repository, string commit)
    {
        History source = History.Create(Path.Combine(root, "source"));
        string clone = Path.Combine(root, "clone");
        Git(root, "clone", "--quiet", "--no-hardlinks", source.Root, clone);
        string set = Path.Combine(clone, "docs", "releases", "0.7.0");
        Directory.CreateDirectory(set);
        File.WriteAllText(Path.Combine(set, "manifest.json"), JsonSerializer.Serialize(new
        {
            format = "vericairn.docs/1", version = "0.7.0", commit = source.Pushed, documents = ReadmeOnly,
        }));
        File.WriteAllText(Path.Combine(set, "README.md"), $"# Widget 0.7.0\n\n[Source commit](https://github.com/example/{repository}/commit/{commit}).\n");
        return set;
    }

    private static void AssertMissingCommitFinding(string set, bool hostedOrigin)
    {
        CliHarness.Outcome refused = CliHarness.Run("--json", "docs", "check", set);
        Assert.True(refused.Code == 1, refused.Out + refused.Err);
        JsonElement finding = Assert.Single(refused.Json.GetProperty("findings").EnumerateArray());
        Assert.Equal("docs.commit", finding.GetProperty("Code").GetString());
        Assert.Equal("error", finding.GetProperty("severity").GetString());
        Assert.Equal("README.md", finding.GetProperty("Location").GetString());
        const string Existing = "Line 3 names a forty-digit id that is no commit of the repository, so no branch or tag reaches it; " +
            "the id is not repeated here, since it may not be a commit at all. Name a commit of the pushed history instead, or remove the id; " +
            "another repository's commit passes when a link names that repository, or when its clone is named with --also.";
        const string HostedOriginHint = " The clone's origin has no hosted repository identity, so the check cannot distinguish " +
            "links to other repositories' commits from links to this repository's commits. Set the clone's origin to the repository's " +
            "hosted URL so the check can attribute those links.";
        Assert.Equal(hostedOrigin ? Existing : Existing + HostedOriginHint, finding.GetProperty("Message").GetString());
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
            File.WriteAllText(Path.Combine(set, "README.md"), $"# Widget 0.7.0\n\nThe Release build of `{history.PreRebase.ToUpperInvariant()}` generated the references.\n" +
                $"The build is also linked [here](https://github.com/example/widget/commit/{MixedCase(history.PreRebase)}).\n");
            File.WriteAllText(Path.Combine(set, "guide.md"), $"# Guide\n\nSource commit: `{MixedCase(Fabricated)}`.\n" +
                $"The tagged fix is `{history.Tagged}`; [its follow-up](https://github.com/example/widget/commit/{history.Local}).\n" +
                $"[The example estate](https://github.com/example/estate/tree/{Elsewhere}).\n");

            CliHarness.Outcome refused = CliHarness.Run("--json", "docs", "check", set);
            Assert.True(refused.Code == 1, refused.Out + refused.Err);
            JsonElement[] findings = [.. refused.Json.GetProperty("findings").EnumerateArray().Where(f => f.GetProperty("Code").GetString() == "docs.commit")];
            Assert.Equal(3, findings.Length);
            Assert.All(findings, f => Assert.Equal("error", f.GetProperty("severity").GetString()));
            Assert.Contains(findings, f => f.GetProperty("Location").GetString() == "README.md" && f.GetProperty("Message").GetString()!.StartsWith($"Lines 3 and 4 name commit {history.PreRebase}, which no remote-tracking branch or tag", StringComparison.Ordinal));
            Assert.Contains(findings, f => f.GetProperty("Location").GetString() == "guide.md" && f.GetProperty("Message").GetString()!.StartsWith("Line 3 names a forty-digit id that is no commit of the repository", StringComparison.Ordinal));
            Assert.Contains(findings, f => f.GetProperty("Location").GetString() == "guide.md" && f.GetProperty("Message").GetString()!.StartsWith($"Line 4 names commit {history.Local},", StringComparison.Ordinal));
            // An id that is no commit may be a secret: it is located, never printed.
            Assert.DoesNotContain(Fabricated, refused.Out + refused.Err, StringComparison.Ordinal);
            Assert.DoesNotContain(MixedCase(Fabricated), refused.Out + refused.Err, StringComparison.Ordinal);
            Assert.DoesNotContain(Elsewhere, refused.Out + refused.Err, StringComparison.Ordinal);

            // Commits a remote-tracking branch or a tag reaches pass.
            File.WriteAllText(Path.Combine(set, "README.md"), $"# Widget 0.7.0\n\nThe Release build of `{history.Pushed.ToUpperInvariant()}` generated the references.\n");
            File.WriteAllText(Path.Combine(set, "guide.md"), $"# Guide\n\nThe tagged fix is `{MixedCase(history.Tagged)}`.\n[The example estate](https://github.com/example/estate/tree/{Elsewhere}).\n");
            CliHarness.Outcome passed = CliHarness.Run("docs", "check", set);
            Assert.True(passed.Code == 0, passed.Out + passed.Err);
            Assert.Contains("complete: 0 errors, 0 warnings", passed.Out, StringComparison.Ordinal);

            // A set that lies in no repository is not judged, and a warning says so.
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
            // A set that is not a frozen set of an earlier release is refused when its own shallow clone cannot judge an id (review round 2).
            CliHarness.Outcome partial = CliHarness.Run("--json", "docs", "check", clipped);
            Assert.True(partial.Code == 1, partial.Out + partial.Err);
            JsonElement unknown = Assert.Single(partial.Json.GetProperty("findings").EnumerateArray());
            Assert.Equal("error", unknown.GetProperty("severity").GetString());
            Assert.Contains("a shallow clone, lacks", unknown.GetProperty("Message").GetString(), StringComparison.Ordinal);
        }
        finally { CliHarness.Delete(root); }
    }

    [Fact]
    public void DocsCheckJudgesASpacedLinkAndEncodedGuidesThroughTheSharedJudgment()
    {
        string root = CliHarness.TempDirectory("docs-check-shared-judgment");
        try
        {
            History history = History.Create(Path.Combine(root, "repository"));
            string set = Path.Combine(history.Root, "docs", "releases", "0.7.0");
            Directory.CreateDirectory(set);
            File.WriteAllText(Path.Combine(set, "manifest.json"), JsonSerializer.Serialize(new { format = "vericairn.docs/1", version = "0.7.0", commit = history.Pushed, documents = ReadmeOnly }));
            // FIX-208 review round 6: an ID right after a foreign link written with a space before its destination (CommonMark
            // example 510), a UTF-16 guide with a byte-order mark, and the same guide without one, which reads as UTF-8 with NULs.
            File.WriteAllText(Path.Combine(set, "README.md"), $"# Widget 0.7.0\n\n[Elsewhere]( https://github.com/example/other/tree/(old)){MixedCase(history.PreRebase)}\n");
            File.WriteAllText(Path.Combine(set, "marked.md"), $"# Guide\n\nThis copy names {MixedCase(history.Local)}.\n", new UnicodeEncoding(bigEndian: true, byteOrderMark: true));
            File.WriteAllBytes(Path.Combine(set, "unmarked.md"), Encoding.Unicode.GetBytes($"# Guide\n\nThis copy names {history.Local}.\n"));

            CliHarness.Outcome refused = CliHarness.Run("--json", "docs", "check", set);
            Assert.True(refused.Code == 1, refused.Out + refused.Err);
            JsonElement[] findings = [.. refused.Json.GetProperty("findings").EnumerateArray().Where(f => f.GetProperty("Code").GetString() == "docs.commit")];
            Assert.Equal(3, findings.Length);
            Assert.All(findings, f => Assert.Equal("error", f.GetProperty("severity").GetString()));
            Assert.Contains(findings, f => f.GetProperty("Location").GetString() == "README.md" && f.GetProperty("Message").GetString()!.StartsWith($"Line 3 names commit {history.PreRebase}, which no remote-tracking branch or tag", StringComparison.Ordinal));
            Assert.Contains(findings, f => f.GetProperty("Location").GetString() == "marked.md" && f.GetProperty("Message").GetString()!.StartsWith($"Line 3 names commit {history.Local}, which no remote-tracking branch or tag", StringComparison.Ordinal));
            Assert.Contains(findings, f => f.GetProperty("Location").GetString() == "unmarked.md" && f.GetProperty("Message").GetString()!.Contains("could not be decoded", StringComparison.Ordinal));
        }
        finally { CliHarness.Delete(root); }
    }

    public static TheoryData<string, bool> ForeignLinkCases()
    {
        var cases = new TheoryData<string, bool>();
        foreach (var (name, _, _) in DocumentationLinkCases.ReviewCases(new string('d', 40)))
        {
            cases.Add(name, false);
            cases.Add(name, true);
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(ForeignLinkCases))]
    public void DocsCheckJudgesIdsOutsideValidForeignLinks(string name, bool older)
    {
        string root = CliHarness.TempDirectory("docs-check-foreign-link");
        try
        {
            History history = History.Create(Path.Combine(root, "repository"));
            Git(history.Root, "config", "remote.origin.url", "https://github.com/Vericairn/vericairn.git");
            string version = older ? "0.7.9" : ReferenceSet.ReleaseVersion;
            string releases = Path.Combine(history.Root, "docs", "releases"), set = Path.Combine(releases, version);
            Directory.CreateDirectory(set);
            File.WriteAllText(Path.Combine(set, "manifest.json"), JsonSerializer.Serialize(new
            {
                format = "vericairn.docs/1", version, commit = history.Pushed, documents = WithGuide,
                referenceInventory = ReferenceInventoryFiles.Name,
            }));
            foreach (string file in ReferenceInventory.ReferencePaths.Values)
                File.WriteAllText(Path.Combine(set, file), "# Reference\n");
            ReferenceInventoryFiles.Generate(set, history.Pushed, [], [], []);

            string commit = history.PreRebase;
            var (_, text, line) = DocumentationLinkCases.ReviewCases(MixedCase(commit)).Single(example => example.Name == name);
            File.WriteAllText(Path.Combine(set, "README.md"), $"# Vericairn {version}\n\n{text}\n\n" +
                $"[Other\nrepository](https://github.com/other/repo/commit/{commit})\n");
            File.WriteAllText(Path.Combine(set, "guide.md"), $"# Control\n\nThis guide names `{commit}`.\n");
            File.WriteAllText(Path.Combine(releases, "frozen-sha256.json"), Index.Replace("0.0.9", version, StringComparison.Ordinal));
            Dictionary<string, byte[]> before = Snapshot(releases);

            CliHarness.Outcome outcome = CliHarness.Run("--json", "docs", "check", set);

            Assert.True(outcome.Code == (older ? 0 : 1), outcome.Out + outcome.Err);
            JsonElement[] findings = [.. outcome.Json.GetProperty("findings").EnumerateArray()];
            JsonElement control = Assert.Single(findings, f => f.GetProperty("Location").GetString() == "guide.md");
            Assert.StartsWith($"Line 3 names commit {commit}, which no remote-tracking branch or tag", control.GetProperty("Message").GetString(), StringComparison.Ordinal);
            JsonElement readme = Assert.Single(findings, f => f.GetProperty("Location").GetString() == "README.md");
            Assert.StartsWith($"Line {line + 2} names commit {commit}, which no remote-tracking branch or tag", readme.GetProperty("Message").GetString(), StringComparison.Ordinal);
            Assert.Equal(2, findings.Length);
            Assert.All(findings, f =>
            {
                Assert.Equal("docs.commit", f.GetProperty("Code").GetString());
                Assert.Equal(older ? "warning" : "error", f.GetProperty("severity").GetString());
            });
            AssertSame(before, Snapshot(releases));
        }
        finally { CliHarness.Delete(root); }
    }

    [Fact]
    public void DocsCheckJudgesEveryLinkToThisRepositoryAndLeavesOnlyALinkToAnotherToIt()
    {
        string root = CliHarness.TempDirectory("docs-check-links");
        try
        {
            History history = History.Create(Path.Combine(root, "repository"));
            string set = Path.Combine(history.Root, "docs", "releases", "0.7.0");
            Directory.CreateDirectory(set);
            File.WriteAllText(Path.Combine(set, "manifest.json"), JsonSerializer.Serialize(new { format = "vericairn.docs/1", version = "0.7.0", commit = history.Pushed, documents = ReadmeOnly }));
            string id = history.PreRebase;
            File.WriteAllText(Path.Combine(set, "README.md"), $"# Widget 0.7.0\n\n" +
                $"https://raw.githubusercontent.com/example/widget/{id}/README.md\n" +
                $"https://www.github.com/example/widget/commit/{id}\n" +
                $"https://github.com/example/widget.git/commit/{id}\n" +
                $"https://api.github.com/repos/example/widget/commits/{id}\n" +
                $"x://{id}\n" +
                $"{{\"url\":\"https://github.com/example/other\",\"commit\":\"{id}\"}}\n" +
                $"<https://github.com/Example/WIDGET/tree/{id}>\n" +
                $"https://github.com/example/other/commit/{id}\n" +
                $"https://gitlab.com/example/group/widget/-/commit/{id}\n");

            CliHarness.Outcome refused = CliHarness.Run("--json", "docs", "check", set);
            Assert.True(refused.Code == 1, refused.Out + refused.Err);
            JsonElement finding = Assert.Single(refused.Json.GetProperty("findings").EnumerateArray());
            Assert.Equal("README.md", finding.GetProperty("Location").GetString());
            Assert.StartsWith($"Lines 3, 4, 5, 6, 7, 8 and 9 name commit {id}, which no remote-tracking branch or tag", finding.GetProperty("Message").GetString(), StringComparison.Ordinal);
        }
        finally { CliHarness.Delete(root); }
    }

    [Fact]
    public void AnotherRepositorysCommitInPlainTextPassesWhenItsCloneIsNamedAndAFrozenSetIsReportedNotRefused()
    {
        string root = CliHarness.TempDirectory("docs-check-also");
        try
        {
            History history = History.Create(Path.Combine(root, "repository"));
            History estate = History.Create(Path.Combine(root, "estate"), "estate");
            string releases = Path.Combine(history.Root, "docs", "releases"), set = Path.Combine(releases, "0.7.0");
            Directory.CreateDirectory(set);
            File.WriteAllText(Path.Combine(releases, "frozen-sha256.json"), Index);
            File.WriteAllText(Path.Combine(set, "manifest.json"), JsonSerializer.Serialize(new { format = "vericairn.docs/1", version = "0.7.0", commit = history.Pushed, documents = ReadmeOnly }));
            // The notes quote an estate commit from a record, as 0.6.1 to 0.9.0's notes do, in plain text.
            File.WriteAllText(Path.Combine(set, "README.md"), $"# Widget 0.7.0\n\nThe Release build of `{history.Pushed}` generated the references.\nCommitted only that file as {estate.Pushed}.\n");

            CliHarness.Outcome alone = CliHarness.Run("--json", "docs", "check", set);
            Assert.Equal(1, alone.Code);
            Assert.StartsWith("Line 4 names a forty-digit id that is no commit of the repository,", Assert.Single(alone.Json.GetProperty("findings").EnumerateArray()).GetProperty("Message").GetString(), StringComparison.Ordinal);
            CliHarness.Outcome named = CliHarness.Run("--json", "docs", "check", set, "--also", estate.Root);
            Assert.True(named.Code == 0, named.Out + named.Err);
            Assert.Empty(named.Json.GetProperty("findings").EnumerateArray());

            // A commit the named repository holds and does not publish is refused, and named.
            File.AppendAllText(Path.Combine(set, "README.md"), $"And then {estate.Local}.\n");
            CliHarness.Outcome local = CliHarness.Run("--json", "docs", "check", set, "--also", estate.Root);
            Assert.Equal(1, local.Code);
            Assert.StartsWith($"Line 5 names commit {estate.Local}, a commit that one of the other repositories named with --also holds and no remote-tracking branch or tag of it reaches",
                Assert.Single(local.Json.GetProperty("findings").EnumerateArray()).GetProperty("Message").GetString(), StringComparison.Ordinal);

            // A commit the set's own repository holds is judged by it alone: a clone of it that still reaches the commit, even one whose
            // origin names another repository, cannot publish it (review round 2).
            Git(history.Root, "branch", "keep", history.PreRebase);
            string mirror = Path.Combine(root, "mirror");
            Git(root, "clone", "--quiet", "--no-local", "--no-hardlinks", history.Root, mirror);
            Git(mirror, "config", "remote.origin.url", "https://github.com/example/mirror.git");
            Git(history.Root, "branch", "--quiet", "-D", "keep");
            File.WriteAllText(Path.Combine(set, "README.md"), $"# Widget 0.7.0\n\nThe Release build of `{history.PreRebase}` generated the references.\n");
            CliHarness.Outcome mirrored = CliHarness.Run("--json", "docs", "check", set, "--also", mirror, "--also", estate.Root);
            Assert.Equal(1, mirrored.Code);
            Assert.StartsWith($"Line 3 names commit {history.PreRebase}, which no remote-tracking branch or tag of the repository reaches",
                Assert.Single(mirrored.Json.GetProperty("findings").EnumerateArray()).GetProperty("Message").GetString(), StringComparison.Ordinal);

            // A shallow clone named with --also never weakens the check: what it lacks is not published there, and nothing more.
            string shallowEstate = Path.Combine(root, "shallow-estate");
            Git(root, "clone", "--quiet", "--depth", "1", "--branch", "main", "file://" + estate.Root, shallowEstate);
            Git(shallowEstate, "config", "remote.origin.url", "https://github.com/example/estate.git");
            File.WriteAllText(Path.Combine(set, "README.md"), $"# Widget 0.7.0\n\nThe Release build of `{history.Pushed}` generated the references.\nSource commit: `{Fabricated}`.\n");
            CliHarness.Outcome clipped = CliHarness.Run("--json", "docs", "check", set, "--also", shallowEstate);
            Assert.Equal(1, clipped.Code);
            JsonElement absent = Assert.Single(clipped.Json.GetProperty("findings").EnumerateArray());
            Assert.Equal("error", absent.GetProperty("severity").GetString());
            Assert.StartsWith("Line 4 names a forty-digit id that is no commit of the repository", absent.GetProperty("Message").GetString(), StringComparison.Ordinal);
            (int code, string text) = Tool(() => ReferenceSet.Freeze(set, json: false, declaration: null, also: [shallowEstate]), CommitPublication.Published);
            Assert.True(code == 1, text);
            Assert.Contains("is incomplete, so it is not frozen", text, StringComparison.Ordinal);

            // The build tooling's freeze takes the same clones: refused without them, frozen with them.
            File.WriteAllText(Path.Combine(set, "README.md"), $"# Widget 0.7.0\n\nThe Release build of `{history.Pushed}` generated the references.\nCommitted only that file as {estate.Pushed}.\n");
            (code, text) = Tool(() => ReferenceSet.Freeze(set, json: false, declaration: null), CommitPublication.Published);
            Assert.True(code == 1, text);
            Assert.Contains("is no commit of the repository", text, StringComparison.Ordinal);
            (code, text) = Tool(() => ReferenceSet.Freeze(set, json: false, declaration: null, also: [estate.Root]), CommitPublication.Published);
            Assert.True(code == 0, text);

            // Checking a frozen set of an earlier release than this build's reports what it names that no branch or tag reaches, and does
            // not refuse it; the release's own frozen set is refused (TheReleasesOwnFrozenSetIsRefused...).
            File.WriteAllText(Path.Combine(releases, "frozen-sha256.json"), Index.Replace("\"0.0.9\"", "\"0.7.0\"", StringComparison.Ordinal));
            File.WriteAllText(Path.Combine(set, "README.md"), $"# Widget 0.7.0\n\nThe Release build of `{history.PreRebase}` generated the references.\n");
            CliHarness.Outcome reported = CliHarness.Run("--json", "docs", "check", set);
            Assert.True(reported.Code == 0, reported.Out + reported.Err);
            Assert.Equal(1, reported.Json.GetProperty("warnings").GetInt32());
            JsonElement warning = Assert.Single(reported.Json.GetProperty("findings").EnumerateArray());
            Assert.Equal("warning", warning.GetProperty("severity").GetString());
            Assert.Contains($"names commit {history.PreRebase}", warning.GetProperty("Message").GetString(), StringComparison.Ordinal);
            Assert.EndsWith("The set is a frozen set of an earlier release, so this is reported, not refused: a frozen set is never changed, and a correction goes into the next set.", warning.GetProperty("Message").GetString(), StringComparison.Ordinal);
        }
        finally { CliHarness.Delete(root); }
    }

    [Fact]
    public void AClonesHardLinkedObjectsAreNamedAsWhyItsSetIsNotJudged()
    {
        string root = CliHarness.TempDirectory("docs-check-hard-links");
        try
        {
            // A clone made from a local path shares its object files with its source through hard links, which the git adapter's
            // hardened read refuses; the build tooling reads its own repository with plain git and still judges.
            History history = History.Create(Path.Combine(root, "repository"));
            string linked = Path.Combine(root, "linked");
            Git(root, "clone", "--quiet", "--local", history.Root, linked);
            string set = Path.Combine(linked, "docs", "releases", "0.7.0");
            Directory.CreateDirectory(set);
            File.WriteAllText(Path.Combine(set, "manifest.json"), JsonSerializer.Serialize(new { format = "vericairn.docs/1", version = "0.7.0", commit = history.Pushed, documents = ReadmeOnly }));
            File.WriteAllText(Path.Combine(set, "README.md"), $"# Widget 0.7.0\n\nThe Release build of `{history.Pushed}` generated the references.\n");
            // A set the check cannot judge is refused unless it is a frozen set of an earlier release (review round 2).
            CliHarness.Outcome unjudged = CliHarness.Run("--json", "docs", "check", set);
            Assert.True(unjudged.Code == 1, unjudged.Out + unjudged.Err);
            JsonElement refusal = Assert.Single(unjudged.Json.GetProperty("findings").EnumerateArray());
            Assert.Equal("error", refusal.GetProperty("severity").GetString());
            string message = refusal.GetProperty("Message").GetString()!;
            Assert.Contains("could not be read safely, so none is judged", message, StringComparison.Ordinal);
            Assert.Contains("hard links", message, StringComparison.Ordinal);
            Assert.Contains("git repack -a -d", message, StringComparison.Ordinal);
        }
        finally { CliHarness.Delete(root); }
    }

    // 0.9.5's frozen set at the two commits that named build commit b36db3ce, which no branch or tag reaches: at 087180e4 in the manifest
    // and the overview, at 842a4127 in the overview alone. Release preparation freezes the release's set before the release workflow's
    // docs check reads it in a clone of the pushed history, built at the release commit; that check refuses both (review round 2).
    [Theory]
    [InlineData("087180e4")]
    [InlineData("842a4127")]
    public void TheReleasesOwnFrozenSetIsRefusedWhereItNamesAnUnpushedCommit(string at)
    {
        const string Unpushed = "b36db3ce59d5bf3de4e604f18175513643afbc4c", Reachable = "e0cfc6ff38862a7d5d76675de8fcd369280384dd";
        string root = CliHarness.TempDirectory("docs-check-095-" + at);
        try
        {
            History history = History.Create(Path.Combine(root, "repository"), "vericairn");
            string fixture = Path.Combine(RepositoryRoot(), "tests", "fixtures", "release-095-sets", at);
            string version = ReferenceSet.ReleaseVersion;
            string releases = Path.Combine(history.Root, "docs", "releases"), set = Path.Combine(releases, version);
            Directory.CreateDirectory(set);
            // The set is this build's own, as the release workflow's command line is built at the release commit; the manifest's reachable
            // build commit is this repository's pushed one.
            foreach (string name in new[] { "README.md", "manifest.json" })
                File.WriteAllText(Path.Combine(set, name), File.ReadAllText(Path.Combine(fixture, name)).Replace("0.9.5", version, StringComparison.Ordinal).Replace(Reachable, history.Pushed, StringComparison.Ordinal));
            File.WriteAllText(Path.Combine(releases, "frozen-sha256.json"), Index.Replace("\"0.0.9\"", "\"" + version + "\"", StringComparison.Ordinal));
            string declaration = Path.Combine(releases, "documents.json");
            File.WriteAllText(declaration, JsonSerializer.Serialize(ReadmeOnly));

            CliHarness.Outcome check = CliHarness.Run("--json", "docs", "check", set, "--documents", declaration);
            Assert.True(check.Code == 1, check.Out + check.Err);
            JsonElement[] commits = [.. check.Json.GetProperty("findings").EnumerateArray().Where(f => f.GetProperty("Code").GetString() == "docs.commit")];
            Assert.All(commits, f => Assert.Equal("error", f.GetProperty("severity").GetString()));
            Assert.Contains(commits, f => f.GetProperty("Location").GetString() == "README.md"
                && f.GetProperty("Message").GetString()!.StartsWith("Line 46 names a forty-digit id that is no commit of the repository", StringComparison.Ordinal));
            Assert.Equal(at == "087180e4", commits.Any(f => f.GetProperty("Location").GetString() == "manifest.json"));
            Assert.DoesNotContain(Unpushed, check.Out, StringComparison.Ordinal);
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
        var estateRepository = estate.Add("resource", estate.OperatorId, """
            {"kind":"repository","name":"Fixture estate repository","role":"Fixture estate.","location":{"github":"Example/estate"},"visibility":"public"}
            """);
        using var api = EstateService.Open(estate.Root);
        var provider = new FakeReleaseProvider();
        api.Providers = new ProviderRegistry();
        api.Providers.Register(provider);
        var mirrorRepository = estate.Add("resource", estate.OperatorId, """
            {"kind":"repository","name":"Fixture mirror","role":"Fixture mirror of the release repository.","location":{"github":"Example/widget-mirror"},"visibility":"public"}
            """);
        string other = CliHarness.TempDirectory("release-check-other-clone"), mirror = CliHarness.TempDirectory("release-check-mirror-clone");
        RepositoryClones.Register(api.Session.Load().Manifest!.Estate, estateRepository.Id, other);
        RepositoryClones.Register(api.Session.Load().Manifest!.Estate, mirrorRepository.Id, mirror);
        string published = new('a', 40), local = new('b', 40), estateCommit = new('3', 40);
        string overview = $"# Widget 1.0.0\n\nThe Release build of `{published.ToUpperInvariant()}` generated the references.\n";
        var set = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["docs/releases/1.0.0/README.md"] = overview + $"Rebased away: `{local.ToUpperInvariant()}`.\nThe same build: `{MixedCase(local)}`.\n",
            ["docs/releases/1.0.0/guide.md"] = $"# Guide\n\nNo commit at all: `{MixedCase(Fabricated)}`.\n[Another repository](https://github.com/example/estate/tree/{Elsewhere}).\nQuoted from a record: {estateCommit}.\n",
        };
        IReadOnlyList<SourceFile>? readable = [.. set.Select(f => new SourceFile(f.Key, Encoding.UTF8.GetBytes(f.Value)))];
        var asked = new List<string>();
        var askedOther = new List<string>();
        // The release clone publishes the build commit; another registered clone, the estate's, publishes the commit the notes quote, and
        // would publish the release clone's unpushed commit if it were asked. A clone whose origin is the release repository's own, as a
        // mirror's may be, would publish every id; it never speaks (review round 3).
        CommitPublications? Held(string path, IReadOnlyCollection<string> commits)
        {
            if (path == other)
            {
                askedOther.AddRange(commits);
                return new("https://github.com/Example/estate.git", commits.ToDictionary(c => c, c => c == estateCommit || c == local ? CommitPublication.Published : CommitPublication.Absent, StringComparer.Ordinal));
            }

            if (path == mirror) return new("https://github.com/Example/widget.git", commits.ToDictionary(c => c, _ => CommitPublication.Published, StringComparer.Ordinal));

            asked.AddRange(commits);
            return new("https://github.com/Example/widget.git", commits.ToDictionary(c => c, c => c == published ? CommitPublication.Published
                : c == local ? CommitPublication.Unpublished : CommitPublication.Absent, StringComparer.Ordinal));
        }

        ReleaseGateSource.Prepare(api, "Example/widget", provider.HeadSha, files: path => path == "docs/releases/1.0.0/manifest.json" ? "{}"u8.ToArray() : null,
            trees: directory => directory == "docs/releases/1.0.0" ? readable : null, publications: Held, installReleaseAdmission: false);
        string[] arguments = ["--estate", estate.Root, "--json", "release", "submit", "--check", "--product", product.Id,
            "--version", "1.0.0", "--commit", provider.HeadSha, "--expected", product.ComputedHash, "--by", estate.OperatorId];

        // A host without the software admission check does not inspect the software documentation convention.
        CliHarness.Outcome withoutSoftware = CliHarness.RunWithApi(api, null, arguments);
        Assert.True(withoutSoftware.Code == 0, withoutSoftware.Out + withoutSoftware.Err);
        Assert.Empty(asked);
        Assert.Empty(askedOther);

        Composition.Register(api.Providers);
        CliHarness.Outcome refused = CliHarness.RunWithApi(api, null, arguments);
        Assert.Equal(2, refused.Code);
        JsonElement[] objections = [.. refused.Json.GetProperty("check").GetProperty("objections").EnumerateArray()];
        Assert.All(objections, o => Assert.Equal("release.documentation-commit", o.GetProperty("code").GetString()));
        Assert.Equal(2, objections.Length);
        Assert.Contains(objections, o => o.GetProperty("location").GetString() == "docs/releases/1.0.0/README.md" &&
            o.GetProperty("message").GetString()!.StartsWith($"Lines 4 and 5 name commit {local}, which no remote-tracking branch or tag of the registered clone", StringComparison.Ordinal));
        Assert.Contains(objections, o => o.GetProperty("location").GetString() == "docs/releases/1.0.0/guide.md" &&
            o.GetProperty("message").GetString()!.StartsWith("Line 3 names a forty-digit id that is no commit of the registered clone", StringComparison.Ordinal));
        Assert.All(objections, o => Assert.Contains("generate its references from a pushed commit", o.GetProperty("nextAction").GetString(), StringComparison.Ordinal));
        Assert.DoesNotContain(Fabricated, refused.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(MixedCase(Fabricated), refused.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(Elsewhere, refused.Out, StringComparison.Ordinal);
        Assert.Contains(published, asked);
        Assert.Equal(local, Assert.Single(asked, c => c.Equals(local, StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(estateCommit, askedOther);
        Assert.DoesNotContain(published, askedOther);
        Assert.DoesNotContain(local, askedOther);
        Assert.Empty(provider.Dispatches);

        // Every id reached, the check passes; a set that exists and cannot be read completely is refused.
        set["docs/releases/1.0.0/README.md"] = overview;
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
        CliHarness.Delete(other, mirror);
    }

    private static string MixedCase(string id) => id[..20].ToUpperInvariant() + id[20..];

    private static string RepositoryRoot()
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "Vericairn.slnx"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        return root;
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
        internal static History Create(string root, string label = "widget")
        {
            Directory.CreateDirectory(root);
            Git(root, "init", "--quiet", "--initial-branch=main");
            Git(root, "config", "remote.origin.url", $"https://github.com/example/{label}.git");
            string Commit(string file)
            {
                File.WriteAllText(Path.Combine(root, file), label + " " + file + "\n");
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
