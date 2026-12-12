// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json.Nodes;
using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Policies;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// From 0.9.6 (FIX-212): one operation reads each pinned commit once. A temporary Git view copies the clone's whole object store, so a
/// check that opened one, and listed the same tree again, for every account over a pinned commit spent most of its time there.
/// </summary>
[Collection("policy-sources")]
public sealed class OperationReadTests
{
    private const int AccountCount = 12;
    private static readonly string[] AskOptions = ["Yes", "No"];

    [Fact]
    public void OneCheckOpensOneViewOfTheCloneForManyDocumentsPinnedAtOneCommit()
    {
        using var f = new DocumentPassFixture();
        Accounts(f);

        // Outside an operation every read opens a view of its own, as before.
        FindingsResponse alone;
        var before = new GitReadCounts();
        using (var service = EstateService.Open(f.Estate.Root))
        {
            GitReadCounts.Observed.Value = before;
            try { alone = service.Check(); }
            finally { GitReadCounts.Observed.Value = null; }
        }
        Assert.True(before.Views > AccountCount, $"Outside an operation the check opened {before.Views} views.");

        var counts = new GitReadCounts();
        FindingsResponse shared;
        using (var service = EstateService.Open(f.Estate.Root))
        {
            GitReadCounts.Observed.Value = counts;
            try
            {
                using (service.Command()) shared = service.Check();
            }
            finally { GitReadCounts.Observed.Value = null; }
        }
        // One view of the one registered clone, however many documents are pinned at its commits; the findings are unchanged.
        Assert.Equal(1, counts.Views);
        Assert.All(counts.TreeReads, read => Assert.True(read.Value == 1, $"{read.Key} was listed {read.Value} times."));
        Assert.Equal(alone.Findings.Select(Text), shared.Findings.Select(Text));
        Assert.Equal((alone.Summary, alone.Errors, alone.Warnings), (shared.Summary, shared.Errors, shared.Warnings));
    }

    [Fact]
    public void ARecordWriteOpensOneViewOfTheCloneForManyDocumentsPinnedAtOneCommit()
    {
        using var f = new DocumentPassFixture();
        string commit = Accounts(f);
        var before = new GitReadCounts();
        var after = new GitReadCounts();
        using (var service = EstateService.Open(f.Estate.Root))
        {
            GitReadCounts.Observed.Value = before;
            try { Assert.True(service.NewRecord(Ask(f, "first")).Ok); }
            finally { GitReadCounts.Observed.Value = null; }
            GitReadCounts.Observed.Value = after;
            try
            {
                using (service.Command()) Assert.True(service.NewRecord(Ask(f, "second")).Ok);
            }
            finally { GitReadCounts.Observed.Value = null; }
        }
        Assert.True(before.Views > AccountCount, $"Outside an operation the write opened {before.Views} views.");
        Assert.Equal(1, after.Views);
        Assert.All(after.TreeReads, read => Assert.True(read.Value == 1, $"{read.Key} was listed {read.Value} times."));
        Assert.NotEqual(string.Empty, commit);
    }

    [Fact]
    public void EveryPolicyReadInOneOperationListsEachPinnedCommitOnce()
    {
        using var fixture = new PolicyFixture();
        (string clone, RecordEnvelope resource) = ExactCommitReadTests.Repository(fixture);
        GitHistory.Import(clone, history => history.Commit("Many files",
            Enumerable.Range(0, 200).Select(i => ExactCommitReadTests.File($"docs/part-{i / 20:D2}/file-{i:D3}.md", $"File {i}.\n")).ToArray()));
        string commit = Assert.Single(GitHistory.Commits(clone));
        RecordEnvelope policy = fixture.Estate.Load().Current("estate-policy").FirstOrDefault() ?? fixture.Policy();
        fixture.Estate.SetClock(DateTimeOffset.Parse("2026-10-17T13:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        // Several accounts pin the same commit: each result's duty names it.
        for (int i = 0; i < 4; i++)
        {
            JsonObject link = fixture.DutyLink(policy);
            link["scope"]!["repositories"] = new JsonArray(new JsonObject { ["record"] = PolicyFixture.Ref(resource), ["commit"] = commit });
            fixture.Review(fixture.Result(link));
        }
        IPolicyRepositorySource? previous = PolicySources.RepositorySource;
        var counts = new GitReadCounts();
        try
        {
            // Nothing is retained across operations here, as when other commits have pushed this one out of the retained bound.
            PolicySources.RepositorySource = new GitPolicySource(0);
            using var api = EstateService.Open(fixture.Estate.Root);
            string? digest;
            GitReadCounts.Observed.Value = counts;
            using (api.Command())
            {
                digest = api.Policy("maintenance")!.Basis.Digest;
                api.Check();
                Assert.Equal(digest, api.Policy("maintenance")!.Basis.Digest);
                api.WritingExceptions();
            }
            GitReadCounts.Observed.Value = null;
            Assert.Equal(1, counts.Views);
            Assert.Equal(1, Assert.Single(counts.TreeReads).Value);
            Assert.Equal(commit, counts.TreeReads.Keys.Single());

            // The next operation starts empty and reads the commit again; outside one, each evaluation reads it.
            var next = new GitReadCounts();
            GitReadCounts.Observed.Value = next;
            using (api.Command()) Assert.Equal(digest, api.Policy("maintenance")!.Basis.Digest);
            Assert.Equal(1, next.TreeReads[commit]);
            var unscoped = new GitReadCounts();
            GitReadCounts.Observed.Value = unscoped;
            Assert.Equal(digest, api.Policy("maintenance")!.Basis.Digest);
            Assert.Equal(digest, api.Policy("maintenance")!.Basis.Digest);
            Assert.Equal(2, unscoped.TreeReads[commit]);
            Assert.Equal(2, unscoped.Views);
        }
        finally
        {
            GitReadCounts.Observed.Value = null;
            PolicySources.RepositorySource = previous;
        }
    }

    [Fact]
    public void AnOperationsViewFollowsTheCloneWhenItsReferencesMove()
    {
        using var f = new DocumentPassFixture();
        var source = new GitFileSource();
        EstateModel model = f.Estate.Load();
        string? temporary;
        using (OperationReads.Begin())
        {
            Assert.Equal(f.SecondCommit, source.Head(model, f.Readme));
            temporary = GitCommitReads.Current!.View(f.Repository.Root, out _)!.Control;
            Assert.True(Directory.Exists(temporary));
            // A commit made during the operation moves HEAD: the next reads see it, through a fresh view.
            f.Repository.WriteFile("README.md", "# Widget\n\nChanged during the operation.\n");
            f.Git("commit", "-am", "During the operation");
            string third = f.Git("rev-parse", "HEAD").Trim();
            Assert.Equal(third, source.Head(model, f.Readme));
            // The retired view's copy is removed at once, not kept until the operation ends.
            Assert.False(Directory.Exists(temporary));
            temporary = GitCommitReads.Current!.View(f.Repository.Root, out _)!.Control;
            Assert.Equal("# Widget\n\nChanged during the operation.\n", System.Text.Encoding.UTF8.GetString(source.Read(model, f.Readme, third)!));
            Assert.True(source.IsAncestor(model, f.Readme, f.SecondCommit, third));
            Assert.Equal(third, source.Resolve(model, f.Readme, "main"));
        }
        // The operation's views end with it.
        Assert.False(Directory.Exists(temporary));
        Assert.Null(GitCommitReads.Current);
    }

    [Fact]
    public void AReferenceThatMovesWhileTheCloneIsCopiedIsSeenByTheNextRead()
    {
        using var f = new DocumentPassFixture();
        var source = new GitFileSource();
        EstateModel model = f.Estate.Load();
        string? moved = null;
        using (OperationReads.Begin())
        {
            // HEAD moves after the view copied the references and before it copies the objects.
            AcquisitionGitView.AfterReferences.Value = () =>
            {
                if (moved is not null) return;
                f.Repository.WriteFile("README.md", "# Widget\n\nChanged while the clone was copied.\n");
                f.Git("commit", "-am", "While the clone was copied");
                moved = f.Git("rev-parse", "HEAD").Trim();
            };
            try
            {
                // The first read answers from the copy, made before the move; the next sees the move through a fresh view.
                Assert.Equal(f.SecondCommit, source.Head(model, f.Readme));
                Assert.NotNull(moved);
                Assert.Equal(moved, source.Head(model, f.Readme));
                Assert.True(source.IsAncestor(model, f.Readme, f.SecondCommit, moved!));
            }
            finally { AcquisitionGitView.AfterReferences.Value = null; }
        }
    }

    [Fact]
    public void AnEndedScopeKeepsNothingAndDisposesWhatItsLastReadMade()
    {
        using var f = new DocumentPassFixture();
        var source = new GitFileSource();
        EstateModel model = f.Estate.Load();
        using (OperationReads.Begin())
        {
            OperationReads scope = OperationReads.Open!;
            Assert.Equal(f.SecondCommit, source.Head(model, f.Readme));
            string temporary = GitCommitReads.Current!.View(f.Repository.Root, out _)!.Control;
            // A runtime that starts supervising a run ends its command's shared reads: their copies go, and later reads are their own.
            OperationReads.EndOpen();
            Assert.False(Directory.Exists(temporary));
            Assert.Null(OperationReads.Open);
            Assert.Null(GitCommitReads.Current);
            Assert.Equal(f.SecondCommit, source.Head(model, f.Readme));
            // An ended scope makes nothing.
            Assert.Null(scope.Shared<Disposable>("late", () => throw new InvalidOperationException("An ended scope made a value.")));
        }
        using (OperationReads.Begin())
        {
            // A value made while its scope ends, as when a read that outlived its command races the command's end, is disposed at
            // once, never kept or handed out.
            OperationReads racing = OperationReads.Open!;
            var late = new Disposable();
            Assert.Null(racing.Shared("late", () =>
            {
                racing.Dispose();
                return late;
            }));
            Assert.True(late.Disposed);
        }
    }

    [Fact]
    public void NoGitProcessOutlivesTheCommandAndARetiredReaderEndsBeforeItsCopyIsRemoved()
    {
        using var fixture = new PolicyFixture();
        (string clone, RecordEnvelope resource) = ExactCommitReadTests.Repository(fixture);
        GitHistory.Import(clone, history => history.Commit("Files", ExactCommitReadTests.File("docs/a.md", "a\n"), ExactCommitReadTests.File("docs/b.md", "b\n")));
        string first = Assert.Single(GitHistory.Commits(clone));
        EstateModel model = fixture.Estate.Load();
        IPolicyRepositorySource? previous = PolicySources.RepositorySource;
        var counts = new GitReadCounts();
        try
        {
            PolicySources.RepositorySource = new GitPolicySource(0);
            using var api = EstateService.Open(fixture.Estate.Root);
            GitReadCounts.Observed.Value = counts;
            using (api.Command())
            {
                // The read leaves its batch reader running for the rest of the operation.
                Assert.True(new GitPolicySource(0).Read(model, resource, first).Complete);
                int[] reading = [.. counts.Processes];
                Assert.Contains(reading, pid => !Gone(pid));
                string copy = GitCommitReads.Current!.View(clone, out _)!.Control;
                // A reference move retires the view: its reader has ended before its copy is removed.
                GitHistory.Run(clone, "update-ref", "refs/heads/moved", first);
                Assert.NotEqual(copy, GitCommitReads.Current!.View(clone, out _)!.Control);
                Assert.False(Directory.Exists(copy));
                Assert.All(reading, pid => Assert.True(Gone(pid), $"git process {pid} outlived its retired view."));
            }
            GitReadCounts.Observed.Value = null;
            // When the command ends, every git process it started has exited.
            Assert.NotEmpty(counts.Processes);
            Assert.All(counts.Processes, pid => Assert.True(Gone(pid), $"git process {pid} outlived its command."));
        }
        finally
        {
            GitReadCounts.Observed.Value = null;
            PolicySources.RepositorySource = previous;
        }
    }

    [Fact]
    public void AReaderStillRunningWhenTheProcessExitsIsEnded()
    {
        using var fixture = new PolicyFixture();
        (string clone, _) = ExactCommitReadTests.Repository(fixture);
        GitHistory.Import(clone, history => history.Commit("File", ExactCommitReadTests.File("docs/a.md", "a\n")));
        var counts = new GitReadCounts();
        GitReadCounts.Observed.Value = counts;
        GitBlobBatch? batch;
        try { batch = GitBlobBatch.Start(clone); }
        finally { GitReadCounts.Observed.Value = null; }
        Assert.NotNull(batch);
        int pid = Assert.Single(counts.Processes);
        Assert.False(Gone(pid));
        // On Windows the reader is in this process's kill-on-close job, so it ends with this process however this process ends.
        using (Process reader = Process.GetProcessById(pid))
            Assert.Equal(OperatingSystem.IsWindows() ? true : null, GitChildren.Contained(reader));
        // What the process-exit hook runs, limited to this test's reader: other tests in this host may be reading through theirs.
        GitChildren.EndAll(process => process.Id == pid);
        Assert.True(Gone(pid));
        batch!.Dispose();
    }

    private static bool Gone(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return process.HasExited;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return true;
        }
    }

    private sealed class Disposable : IDisposable
    {
        internal bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void ACommitMadeDuringAnOperationIsFoundAndAnInventoryMatchesItsReadOutsideOne()
    {
        using var fixture = new PolicyFixture();
        (string clone, RecordEnvelope resource) = ExactCommitReadTests.Repository(fixture);
        GitHistory.Import(clone, history => history.Commit("First", ExactCommitReadTests.File("docs/a.md", "a\n")));
        string first = Assert.Single(GitHistory.Commits(clone));
        EstateModel model = fixture.Estate.Load();
        using (OperationReads.Begin())
        {
            ExactCommitReadTests.Same(ExactCommitReadTests.Reference(clone, resource.Id, first), new GitPolicySource().Read(model, resource, first));
            // A commit made during the operation, after its view of the clone was opened.
            string tree = GitHistory.Run(clone, "rev-parse", first + "^{tree}").Trim();
            string second = GitHistory.Run(clone, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "commit-tree", tree, "-p", first, "-m", "Second").Trim();
            GitHistory.Run(clone, "update-ref", "refs/heads/fixture", second);
            PolicyRepository read = new GitPolicySource().Read(model, resource, second);
            Assert.True(read.Complete);
            ExactCommitReadTests.Same(ExactCommitReadTests.Reference(clone, resource.Id, second), read);
            Assert.False(new GitPolicySource().Read(model, resource, new string('0', 40)).Complete);
        }
    }

    // Many documents of the fixture's clone, each declared and cleared at the same commit: many accounts over one pin.
    private static string Accounts(DocumentPassFixture f)
    {
        for (int i = 0; i < AccountCount; i++) f.Repository.WriteFile($"docs/account-{i:D2}.md", $"Account {i}.\n");
        f.Git("add", "--all");
        f.Git("commit", "-m", "Many accounts on one commit");
        string commit = f.Git("rev-parse", "HEAD").Trim();
        for (int i = 0; i < AccountCount; i++) f.Clear(f.Declare($"docs/account-{i:D2}.md", releaseTrigger: false), commit);
        return commit;
    }

    private static NewRecordRequest Ask(DocumentPassFixture f, string name) => new("ask", f.Estate.OperatorId, System.Text.Json.JsonSerializer.SerializeToElement(new
    {
        question = $"Is the {name} measurement write prepared within its deadline?", options = AskOptions,
        recommendation = "Yes.", consequence = "None.", state = "open", to = f.Estate.OperatorId,
    }));

    private static string Text(FindingDto finding) => $"{finding.Severity} {finding.Code} {finding.Location} {finding.Message}";
}
