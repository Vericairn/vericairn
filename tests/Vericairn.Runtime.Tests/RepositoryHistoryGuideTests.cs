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
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "Vericairn.slnx"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        string[] rows = [.. File.ReadAllLines(Path.Combine(root, "docs", "changes.md"))
            .SkipWhile(line => !line.TrimStart().StartsWith("| Kind of place |", StringComparison.Ordinal))
            .Skip(2).TakeWhile(line => line.TrimStart().StartsWith('|'))];

        string row = Assert.Single(rows, row => kind.Split(' ').All(word =>
            row.Split('|')[1].Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Contains(word, StringComparer.OrdinalIgnoreCase)));
        Assert.Contains(command, row, StringComparison.Ordinal);
    }
}
