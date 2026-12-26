// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using static Vericairn.Runtime.Tests.UpgradeReturnInstructionsTests;

namespace Vericairn.Runtime.Tests;

/// <summary>FIX-252: the return and the recovery keep an edit that a skip-worktree or assume-unchanged mark hides from Git.</summary>
[Collection("upgrade")]
public sealed class UpgradeReturnMarkTests
{
    internal const string Page = "docs/guide.md";
    private const string OtherPage = "docs/second.md";
    private const string Settings = "estate/settings.txt";
    private const string Ordinary = "docs/editor notes.txt";
    internal const string Edit = "My own edit.";

    public static TheoryData<string, string, bool> MarkedFiles()
    {
        var rows = new TheoryData<string, string, bool>();
        foreach (string mark in new[] { "--skip-worktree", "--assume-unchanged" })
        {
            foreach (string kind in new[] { "page", "page with a later version", "settings", "record" }) rows.Add(mark, kind, false);
            rows.Add(mark, "record", true);
        }
        return rows;
    }

    [Theory]
    [MemberData(nameof(MarkedFiles))]
    public async Task AnEditThatAMarkHidesFromGitIsSavedBeforeItsFileIsBroughtBack(string mark, string kind, bool interrupted)
    {
        OnWindowsRunOnly((mark, kind, interrupted) is ("--skip-worktree", "record", false) or ("--assume-unchanged", "page with a later version", _));
        using var estate = new TestEstate(recordFormat: 3);
        (ReturnShell commands, UpgradeReturn applied, RecordWritten later) = await UpgradedEstate(estate, revisePage: kind == "page with a later version");
        string root = estate.Root;
        string marked = kind switch { "settings" => Settings, "record" => later.Path, _ => Page };
        await Git(root, "update-index", mark, "--", marked, Ordinary);
        string marks = await Git(root, "ls-files", "-v", "--", Ordinary);
        estate.WriteFile(marked, Edit);
        estate.WriteFile(Ordinary, "An ordinary edit.");
        Assert.Empty(await Git(root, "status", "--porcelain"));

        if (interrupted)
        {
            await commands.RunReturn(applied, stopBefore: OperatingSystem.IsWindows() ? "if ($putBack.Count)" : "if test -s \"$scratch/put-back\"");
            Assert.False(File.Exists(Path.Combine(root, marked)));
        }
        await commands.Follow(applied);

        string saved = SavedBranch(applied);
        Assert.Equal(Edit, await Git(root, "show", saved + ":" + marked));
        Assert.Equal("An ordinary edit.", await Git(root, "show", saved + ":" + Ordinary));
        if (kind == "record")
        {
            Assert.False(File.Exists(Path.Combine(root, marked)));
            Assert.Empty(await Git(root, "ls-files", "--", marked));
        }
        else
        {
            Assert.Equal("Before the upgrade.", File.ReadAllText(Path.Combine(root, marked)));
            string left = kind == "page with a later version" ? "H" : mark == "--skip-worktree" ? "S" : "h";
            Assert.Equal(left + " " + marked, await Git(root, "ls-files", "-v", "--", marked));
        }
        Assert.Equal(marks, await Git(root, "ls-files", "-v", "--", Ordinary));
        Assert.Equal("An ordinary edit.", File.ReadAllText(Path.Combine(root, Ordinary)));
        Assert.Empty(await Git(root, "status", "--porcelain"));

        string head = await Git(root, "rev-parse", "HEAD");
        ProcessResult repeated = await commands.RunReturn(applied);
        Assert.Equal(0, repeated.ExitCode);
        Assert.Contains("Already returned.", repeated.Output, StringComparison.Ordinal);
        Assert.Equal(head, await Git(root, "rev-parse", "HEAD"));
    }

    [Theory]
    [InlineData("--skip-worktree")]
    [InlineData("--assume-unchanged")]
    public async Task TheAdviceForANewVersionWorksForAMarkedFile(string mark)
    {
        OnWindowsRunOnly(mark == "--skip-worktree");
        using var estate = new TestEstate(recordFormat: 3);
        (ReturnShell commands, UpgradeReturn applied, _) = await UpgradedEstate(estate);
        string root = estate.Root;
        await Git(root, "update-index", mark, "--", Page);
        await commands.RunReturn(applied, throughStep: step => step.StartsWith("Save the current repository", StringComparison.Ordinal));
        estate.WriteFile(Page, Edit);

        ProcessResult stopped = await commands.RunReturn(applied);

        Assert.NotEqual(0, stopped.ExitCode);
        AssertRefusalNames(Page, stopped);
        AssertRefusalNames("Copy that version aside", stopped);
        Assert.Equal(Edit, File.ReadAllText(Path.Combine(root, Page)));
        AssertRefusalNames("--ignore-skip-worktree-bits", stopped);
        string[] advice = OperatingSystem.IsWindows()
            // Windows PowerShell wraps the line of an error, so the test repeats the command.
            ? [$"$returnBranch = '{SavedBranch(applied)}'", $"$returnPath = '{Page}'",
                "git -C " + EstateService.ReturnQuote(root, windows: true) + " -c core.autocrlf=false --literal-pathspecs restore "
                    + "--ignore-skip-worktree-bits \"--source=$returnBranch\" --staged --worktree -- $returnPath"]
            : [$"returnBranch='{SavedBranch(applied)}'", $"returnPath='{Page}'", Printed(stopped, " restore ")];
        await Run(commands, advice);
        Assert.Equal("Before the upgrade.", File.ReadAllText(Path.Combine(root, Page)));
        await commands.Follow(applied);
    }

    [Theory]
    [InlineData("--skip-worktree")]
    [InlineData("--assume-unchanged")]
    public async Task TheOneRecordStepKeepsAnEditThatAMarkHides(string mark)
    {
        OnWindowsRunOnly(mark == "--skip-worktree");
        using var estate = new TestEstate(recordFormat: 3);
        (ReturnShell commands, UpgradeReturn applied, RecordWritten later) = await UpgradedEstate(estate, revisePage: true);
        string root = estate.Root;
        await commands.Follow(applied);
        await Git(root, "update-index", mark, "--", Page, OtherPage);
        estate.WriteFile(Page, Edit);
        Assert.Empty(await Git(root, "status", "--porcelain"));

        ProcessResult refused = await commands.RunOptional(applied, "one wanted record", SavedBranch(applied), later.Path, Page);

        Assert.NotEqual(0, refused.ExitCode);
        AssertRefusalNames($"Copy the changes to {Page} aside", refused);
        Assert.Equal(Edit, File.ReadAllText(Path.Combine(root, Page)));
        Assert.False(File.Exists(Path.Combine(root, later.Path)));

        // The saved version of the second page is the one that the index holds.
        File.Move(Path.Combine(root, Page), Path.Combine(root, ".git", "copied aside.md"));
        foreach ((string wanted, string page) in new[] { (later.Path, OtherPage), (Page, string.Empty) })
        {
            ProcessResult recovered = await commands.RunOptional(applied, "one wanted record", SavedBranch(applied), wanted, page);
            Assert.True(recovered.ExitCode == 0, recovered.Error + recovered.Output);
        }
        Assert.True(File.Exists(Path.Combine(root, later.Path)));
        Assert.Equal("Before the upgrade.", File.ReadAllText(Path.Combine(root, OtherPage)));
        Assert.Equal("After the upgrade.", File.ReadAllText(Path.Combine(root, Page)));
    }

    // Pinned pages, a settings file and an ordinary file, all committed before the upgrade, and a record written after it.
    internal static async Task<(ReturnShell Commands, UpgradeReturn Applied, RecordWritten Later)> UpgradedEstate(
        TestEstate estate, bool revisePage = false, bool severalPages = true)
    {
        estate.AdmitFileSigner();
        string root = estate.Root;
        ReturnShell commands = await InitRepository(root);
        foreach (string file in severalPages ? [Page, OtherPage, Settings, Ordinary] : new[] { Page, Settings })
            estate.WriteFile(file, "Before the upgrade.");
        Pin(root, estate.OperatorId, Page);
        if (severalPages) Pin(root, estate.OperatorId, OtherPage);
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnInstructionsTests.Upgrade(root, estate.OperatorId, check: false);
        RecordWritten later = WriteOne(root, estate.OperatorId, "Written after the upgrade");
        if (revisePage)
        {
            estate.WriteFile(Page, "After the upgrade.");
            Pin(root, estate.OperatorId, Page);
        }
        if (severalPages)
        {
            // A page that only the upgraded estate has is removed from the index too.
            estate.WriteFile("docs/later.md", "After the upgrade.");
            Pin(root, estate.OperatorId, "docs/later.md");
        }
        await Commit(root, "Commit the upgrade");
        return (commands, applied, later);
    }

    internal static string SavedBranch(UpgradeReturn applied) => "vericairn-after-upgrade-" + applied.RestorePoint!.Id;

    // The one command that a refusal printed, exactly as it stands.
    internal static string Printed(ProcessResult refused, string named) => Assert.Single((refused.Output + refused.Error).Split('\n').Select(line => line.Trim()),
        line => line.StartsWith("git -C ", StringComparison.Ordinal) && line.Contains(named, StringComparison.Ordinal));

    internal static async Task Run(ReturnShell commands, params string[] lines)
    {
        ProcessResult ran = await commands.RunCommands("printed", lines, string.Empty);
        Assert.True(ran.ExitCode == 0, ran.Error + ran.Output);
    }
}
