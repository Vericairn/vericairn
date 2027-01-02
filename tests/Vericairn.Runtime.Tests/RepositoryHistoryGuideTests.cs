// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;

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
        Assert.Contains("A passed scan is no proof that a message or an author holds no credential. Keep credentials out of them, and revoke one that was written there.", scan, StringComparison.Ordinal);
        Assert.Contains("One that a comma, a full stop or a bracket follows is missed for about half of the kinds that were tried, in a message as in a file.", scan, StringComparison.Ordinal);
        Assert.Contains("A line such as `From:` or `Author:` in a message, and a co-author whose address stands on the next line, are read as running text, so most rules miss a credential between brackets there. "
            + "In an address, most rules also miss one that a plus sign or a point follows.", scan, StringComparison.Ordinal);
        Assert.Contains("when the process is killed outright", scan, StringComparison.Ordinal);
        Assert.Contains("A process that was started with the termination signal ignored goes on after that signal, but its scan ends incomplete and the push is refused.",
            scan, StringComparison.Ordinal);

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
        Assert.Contains("A new scan is worth running now and then", section, StringComparison.Ordinal);
        Assert.Contains("git fetch <address> '+refs/pull/*/head:refs/pull/*/head' git for-each-ref --contains <commit-id>", section, StringComparison.Ordinal);
        string guard = Section("## The pre-push guard");
        Assert.Contains("What that scan found does not hold a later push, unless the pushed branch has a finding that the target does not have.", guard,
            StringComparison.Ordinal);
    }

    // FIX-277: what four of the scan's allowances pass, and who scans a repository again.
    [Fact]
    public void TheGuideSaysWhatTheCorrectedAllowancesPassAndWhoScansAgain()
    {
        string section = Section("### Coverage (0.9.4)");

        Assert.Contains("one of the words `true`, `false` and `null`, each only when it is the whole value;", section, StringComparison.Ordinal);
        Assert.Contains("A variable passes only as the whole password, and a reference in double braces only as the whole user and the whole password;",
            section, StringComparison.Ordinal);
        Assert.Contains("a token of the older form without a digit, and none of the newer form, which begins with `hvs.`;", section, StringComparison.Ordinal);
        Assert.Contains("If you used the scan before 0.9.7, run [`changes scan --history`](#make-a-repository-public-097) once for each repository.",
            section, StringComparison.Ordinal);
        Assert.Contains("only a new scan reads old commits with the new rules.", section, StringComparison.Ordinal);
    }

    // Review 1351: each sentence says what the rule does, also where it does less than a reader could hope for.
    [Theory]
    [InlineData("What a push adds to files, and the [message, author and committer](#commit-messages-and-authors-in-the-scan-097) of each of its commits, is scanned each time. The names of files, folders, branches and tags are not. A finding refuses the push.")]
    [InlineData("Only a scan of the whole history reads the names of files, folders, branches and tags. A credential in such a name goes out with a push and holds no later one, and a scan of the history looks for it. It does not always find one in a file name with an ending, such as `.txt`. No release is set for reading these names at a push.")]
    [InlineData("When it refuses there, it leaves no signature, no commit, no branch and no unfinished action. Run the scan that the answer names, then the same `operator record` command again.")]
    [InlineData("Run the scan, leave its record where it is, and repeat the command with `--reconciliation`.")]
    [InlineData("If a branch has a finding in what this scan reads, and the target does not have it, the branch takes no push, not even one that takes the content out. Start a new branch from the target.")]
    [InlineData("If only one branch other than the target, or only a tag, holds a finding, delete it at the host, then scan again.")]
    [InlineData("If the target holds one, do not delete the target: keep the repository private at its host, or make it private there again.")]
    [InlineData("If the host does not show the repository to the public yet, keep it private there until a scan passes.")]
    public void TheGuideSaysWhatAPushAndAFindingDo(string sentence)
    {
        Assert.Contains(sentence, Section("### First push to an already-public repository"), StringComparison.Ordinal);
        string guide = string.Join(' ', File.ReadAllLines(Guide()));
        Assert.DoesNotContain("Everything that a push itself brings", guide, StringComparison.Ordinal);
        // Both changes come in 0.9.7. The change note is the text of the release's other documents.
        Assert.DoesNotContain("with FIX-250", guide + File.ReadAllText(Path.Combine(Path.GetDirectoryName(Guide())!, "changes", "0.9.7", "CODE-100.md")),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheSchemaSaysWhatAFindingHolds()
    {
        const string rule = "In a repository recorded as public they do not hold a push, unless its branch has one that the target does not have.";
        using JsonDocument schema = JsonDocument.Parse(OpenApiDocument.Json);
        Assert.EndsWith(rule, schema.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("ChangeResponse")
            .GetProperty("properties").GetProperty("historyFindings").GetProperty("description").GetString(), StringComparison.Ordinal);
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
