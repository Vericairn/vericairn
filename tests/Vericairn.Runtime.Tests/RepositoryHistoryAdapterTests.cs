// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text;
using Vericairn.Adapters.Git;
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
            Assert.Equal(tag, Git(directory, "rev-parse", "refs/vericairn/history/tags/reviewed"));
            Assert.Contains("Tag annotation", Git(directory, "show", "refs/vericairn/non-commit-objects:tag-" + tag), StringComparison.Ordinal);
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
        Assert.Equal(refs, Git(Clone, "for-each-ref", "--format=%(refname) %(objectname)"));
        Assert.Equal(objects, Git(Clone, "count-objects", "-v"));
        Assert.NotNull(snapshot);
        Assert.False(Directory.Exists(snapshot));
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
        Assert.NotNull(snapshot);
        Assert.False(Directory.Exists(snapshot));
    }

    [Theory]
    [InlineData("refs/heads/active")]
    [InlineData("refs/pull/42/head")]
    [InlineData("refs/archive/previous")]
    [InlineData("tagged commit")]
    [InlineData("tag annotation")]
    [InlineData("standalone blob")]
    public void GitleaksScansContentReachableOnlyFromTheAdvertisedRef(string location)
    {
        string? gitleaks = Environment.GetEnvironmentVariable("VERICAIRN_TEST_GITLEAKS");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(gitleaks), "Set VERICAIRN_TEST_GITLEAKS to an installed gitleaks of at least 8.25.0.");
        string basis = Start();
        var scanner = new GitleaksScanner(info =>
        {
            if (info.FileName == "gitleaks") info.FileName = gitleaks!;
            return BoundedProcess.Run(info, TestTiming.HangTimeout, GitleaksScanner.OutputLimit);
        });
        GitPushAdapter adapter = Adapter();
        RepositoryHistoryScan clean = adapter.ScanHistory(Clone, Remote, scanner);
        Assert.Equal("passed", clean.Secrets.Verdict);
        Assert.Equal(0, clean.Secrets.FindingCount);

        string testContent = "credential = " + SecretScanConfigurationTests.Token() + "\n";
        switch (location)
        {
            case "tagged commit":
                Git(Source, "tag", "-a", "held", "-m", "Unpublished candidate", CommitFrom(basis, "Candidate commit", testContent));
                Git(Source, "push", "--", Remote, "refs/tags/held");
                break;
            case "tag annotation":
                string annotation = Path.Combine(root, "annotation");
                File.WriteAllText(annotation, testContent);
                Git(Source, "tag", "-a", "held", "-F", annotation, basis);
                Git(Source, "push", "--", Remote, "refs/tags/held");
                break;
            case "standalone blob":
                string file = Path.Combine(root, "blob");
                File.WriteAllText(file, testContent);
                string blob = Git(Source, "hash-object", "-w", "--", file);
                Git(Source, "push", "--", Remote, blob + ":refs/archive/proof");
                break;
            default:
                Publish(basis, location, "Add fixture content", testContent);
                break;
        }

        RepositoryHistoryScan result = adapter.ScanHistory(Clone, Remote, scanner);

        Assert.NotEqual(clean.RefsDigest, result.RefsDigest);
        Assert.Equal(result.RefsDigest, result.Secrets.Range);
        Assert.Equal("gitleaks", result.Secrets.Tool);
        Assert.Contains("; rules sha256:", result.Secrets.Version, StringComparison.Ordinal);
        Assert.Equal("findings", result.Secrets.Verdict);
        Assert.Equal(1, result.Secrets.FindingCount);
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

    private string CommitFrom(string basis, string message, string content = "Fixture content.\n")
    {
        Git(Source, "checkout", "--quiet", "--detach", basis);
        return Commit(message, content);
    }

    private string Commit(string message, string content)
    {
        File.WriteAllText(Path.Combine(Source, "fixture.txt"), content);
        Git(Source, "add", "--", "fixture.txt");
        Git(Source, "commit", "--quiet", "-m", message);
        return Git(Source, "rev-parse", "HEAD");
    }

    private GitPushAdapter Adapter(Action<ProcessStartInfo>? before = null) => new(info =>
    {
        if (info.ArgumentList.Contains("ls-remote") || info.ArgumentList.Contains("fetch")) Assert.Contains(Remote, info.ArgumentList);
        if (info.ArgumentList.Contains("config")) Configure(info);
        before?.Invoke(info);
        return BoundedProcess.Run(info, TestTiming.HangTimeout);
    });

    private string Git(string directory, params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        Configure(info);
        foreach (string setting in new[] { "user.name=Test", "user.email=test@example.invalid", "commit.gpgsign=false", "tag.gpgSign=false", "core.autocrlf=false" })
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
