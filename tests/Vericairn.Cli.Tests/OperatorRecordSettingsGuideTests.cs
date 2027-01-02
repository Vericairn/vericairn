// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.RegularExpressions;

namespace Vericairn.Cli.Tests;

/// <summary>
/// FIX-273: the early refusals of operator record and the upgrade's conversion request send a person to one section of the changes guide.
/// The section exists under that link, and it holds each step that the refusals leave to it.
/// </summary>
public sealed partial class OperatorRecordSettingsGuideTests
{
    private const string Link = "docs/changes.md#revise-the-product-that-holds-the-settings-097";
    private static readonly string[] Texts = ["src/Vericairn.Runtime/Service/EstateService.OperatorSettings.cs", "src/Vericairn.Records/Estate/CheckedChangeUpgrade.cs"];
    private static readonly string[] Steps =
    [
        "vericairn records new product --supersedes <product-id> --by <operator-id> --body product.json", "with `git push`",
        "vericairn --embedded operator record review", "set `mergeQueue: required`. If you added the status, also name `vericairn-checked-push` in `queueChecks`", "If you relaxed the status, keep that job out of `queueChecks`",
        "`hostStatus: none` and `requiresReader: true`", "with `--reconciliation` continues it", "`vericairn changes observe --operation <merge-id> --by <operator-id> --cancel <why>`",
        "An answer that says that the request may have taken effect needs one step before that", "So does the later answer that the queued merge remains unconfirmed",
        "commit the scan's record on the same branch, and push again",
        "sign that one first", "For a target without a merge queue, leave both fields out", "Then check out the target branch and update it",
        "You write that workflow for the repository. The [queue job contract](#queue-job-contract) has an example and says what the workflow policy asks for beside it", "Commit every new record and every generated file",
    ];

    [Fact]
    public void TheSectionThatTheRefusalsAndTheRequestNameExistsAndHoldsTheirSteps()
    {
        string root = RepositoryRoot();
        Assert.All(Texts, source => Assert.Contains(Link, File.ReadAllText(Path.Combine(root, source)), StringComparison.Ordinal));
        string guide = File.ReadAllText(Path.Combine(root, "docs", "changes.md")).ReplaceLineEndings("\n");
        string[] sections = Heading().Split(guide);
        string section = Assert.Single(sections, text => Anchor(text.Split('\n')[0]) == Link.Split('#')[1]);
        string flat = Regex.Replace(section, @"\s+", " ");
        Assert.All(Steps, step => Assert.Contains(step, flat, StringComparison.Ordinal));
    }

    private static string Anchor(string heading) => Regex.Replace(heading.ToLowerInvariant(), @"[^\w\- ]", "").Trim().Replace(' ', '-');

    [GeneratedRegex(@"^#{2,6} ", RegexOptions.Multiline)]
    private static partial Regex Heading();

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Vericairn.slnx"))) return directory.FullName;
        throw new InvalidOperationException("The repository root was not found above the test output.");
    }
}
