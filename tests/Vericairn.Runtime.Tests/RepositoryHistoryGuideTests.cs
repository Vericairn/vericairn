// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Tests;

public sealed class RepositoryHistoryGuideTests
{
    // Every kind of place that a history finding can carry has a command in the guide that shows it.
    [Theory]
    [InlineData("message", "git cat-file -p")]
    [InlineData("author", "git cat-file -p")]
    [InlineData("header", "git cat-file -p")]
    [InlineData("tag name", "git cat-file -p")]
    [InlineData("ref name", "git for-each-ref")]
    [InlineData("file name", "git ls-tree -rt")]
    [InlineData("folder name", "git ls-tree -rt")]
    [InlineData("content", "git show")]
    public void TheGuideShowsHowToInspectEachKindOfPlace(string kind, string command)
    {
        string[] rows = [.. File.ReadAllLines(Guide())
            .SkipWhile(line => !line.TrimStart().StartsWith("| Kind of place |", StringComparison.Ordinal))
            .Skip(2).TakeWhile(line => line.TrimStart().StartsWith('|'))];

        string row = Assert.Single(rows, row => kind.Split(' ').All(word =>
            row.Split('|')[1].Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Contains(word, StringComparer.OrdinalIgnoreCase)));
        Assert.Contains(command, row, StringComparison.Ordinal);
    }

    // FIX-250: each place of the guide that describes what the scan of a push reads leads to the one section that says it whole.
    [Theory]
    [InlineData("## Push and open")]
    [InlineData("### Coverage (0.9.4)")]
    [InlineData("### Commit messages (0.9.4)")]
    [InlineData("## The pre-push guard (0.9.7)")]
    public void TheGuideSaysWhatTheScanOfAPushReadsWhereItDescribesTheScan(string heading)
    {
        string[] lines = File.ReadAllLines(Guide());
        Assert.Contains("(#commit-messages-and-authors-in-the-scan-097)", Section(heading), StringComparison.Ordinal);

        string scan = Section("### Commit messages and authors in the scan (0.9.7)");
        Assert.Contains("the message, the author and the committer", scan, StringComparison.Ordinal);
        Assert.Contains("git log --format=raw", scan, StringComparison.Ordinal);
        // What a person does about a commit that has left, what the scan does not find, and what can stay of it.
        Assert.Contains("Revoke it first. Then push the corrected commits on a new branch.", scan, StringComparison.Ordinal);
        Assert.Contains("A message in an encoding that is not based on ASCII, such as IBM037, can hide a credential", scan, StringComparison.Ordinal);
        Assert.Contains("It does not read the names of files, folders, branches and tags.", scan, StringComparison.Ordinal);
        Assert.Contains("when the process is killed outright", scan, StringComparison.Ordinal);

        string Section(string title) => string.Join(' ', lines.Select(line => line.TrimStart()).SkipWhile(line => !line.StartsWith(title, StringComparison.Ordinal)).Skip(1)
            .TakeWhile(line => !line.StartsWith("## ", StringComparison.Ordinal) && !line.StartsWith("### ", StringComparison.Ordinal)));
    }

    [Fact]
    public void TheGuideSaysWhatOneCompletedScanProtectsAndWhatItDoesNot()
    {
        string section = Section("### First push to an already-public repository");

        Assert.Contains("needs one completed scan of its whole history on record before its first guarded or checked push", section, StringComparison.Ordinal);
        Assert.Contains("One completed scan is enough, whatever it finds.", section, StringComparison.Ordinal);
        Assert.Contains("revoke it first", section, StringComparison.Ordinal);
        Assert.Contains("each old commit message that holds one is a finding too", section, StringComparison.Ordinal);
        Assert.Contains("a finding there refuses the push", section, StringComparison.Ordinal);
        Assert.Contains("A new scan is worth running now and then", section, StringComparison.Ordinal);
        Assert.Contains("git fetch <address> '+refs/pull/*/head:refs/pull/*/head' git for-each-ref --contains <commit-id>", section, StringComparison.Ordinal);
        string guard = Section("## The pre-push guard");
        Assert.Contains("What that scan found does not hold later pushes.", guard, StringComparison.Ordinal);
        Assert.DoesNotContain("at the host, then scan again", guard, StringComparison.Ordinal);
    }

    private static string Section(string heading) => string.Join(' ', File.ReadAllLines(Guide())
        .SkipWhile(line => !line.StartsWith(heading, StringComparison.Ordinal)).Skip(1)
        .TakeWhile(line => !line.StartsWith("## ", StringComparison.Ordinal) && !line.StartsWith("### ", StringComparison.Ordinal))
        .Select(line => line.Trim()));

    private static string Guide()
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "Vericairn.slnx"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        return Path.Combine(root, "docs", "changes.md");
    }
}
