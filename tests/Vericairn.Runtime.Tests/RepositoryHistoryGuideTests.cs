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

        string Section(string title) => string.Join(' ', lines.SkipWhile(line => !line.StartsWith(title, StringComparison.Ordinal)).Skip(1)
            .TakeWhile(line => !line.StartsWith("## ", StringComparison.Ordinal) && !line.StartsWith("### ", StringComparison.Ordinal)));
    }

    [Fact]
    public void TheGuideNamesTheSameWayAsTheRefusalOfAPushThatOnlyDeletesABranch()
    {
        string guard = string.Join(' ', File.ReadAllLines(Guide()).SkipWhile(line => !line.StartsWith("## The pre-push guard", StringComparison.Ordinal))
            .Skip(1).TakeWhile(line => !line.StartsWith("## ", StringComparison.Ordinal)));

        Assert.Contains("a push that only deletes a branch is refused with `change.public-unscanned`", guard, StringComparison.Ordinal);
        Assert.Contains("Delete that branch at the host, then scan again.", guard, StringComparison.Ordinal);
    }

    private static string Guide()
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "Vericairn.slnx"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        return Path.Combine(root, "docs", "changes.md");
    }
}
