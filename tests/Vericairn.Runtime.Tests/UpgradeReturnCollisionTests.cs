// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using static Vericairn.Runtime.Tests.UpgradeReturnInstructionsTests;

namespace Vericairn.Runtime.Tests;

/// <summary>FIX-252: only a path that the printed return puts back can stop it, and it touches no ordinary file.</summary>
[Collection("upgrade")]
public sealed class UpgradeReturnCollisionTests
{
    [Theory]
    [InlineData("ordinary file", true)]
    [InlineData("ordinary file", false)]
    [InlineData("submodule", true)]
    [InlineData("submodule", false)]
    public async Task AnEarlierFileOrSubmoduleThatBecameAFolderWithAnEstatePageStopsNothing(string earlier, bool committed)
    {
        OnWindowsRunOnly(earlier == "ordinary file" && committed);
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        ReturnShell commands = await InitRepository(root);
        const string place = "docs/handbook";
        const string page = place + "/a.md";
        string folder = Path.Combine(root, place);
        if (earlier == "submodule")
        {
            Directory.CreateDirectory(folder);
            await Git(folder, "init", "-q", "-b", "main");
            await KeepObjects(folder);
            estate.WriteFile(place + "/text.md", "Text of the submodule.");
            await Commit(folder, "The submodule's own commit");
        }
        else
        {
            estate.WriteFile(place, "An ordinary file.");
        }
        await Commit(root, "Before upgrade");
        Assert.StartsWith(earlier == "submodule" ? "160000 commit" : "100644 blob",
            await Git(root, "ls-tree", "HEAD", "--", place), StringComparison.Ordinal);
        UpgradeReturn applied = UpgradeReturnInstructionsTests.Upgrade(root, estate.OperatorId, check: false);
        await Commit(root, "Commit the upgrade");

        if (earlier == "submodule")
        {
            foreach (string file in Directory.EnumerateFiles(Path.Combine(folder, ".git"), "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(Path.Combine(folder, ".git"), recursive: true);
            await Git(root, "rm", "-q", "--cached", "--", place);
        }
        else
        {
            File.Delete(folder);
        }
        estate.WriteFile(page, "# A page of the estate");
        RecordWritten revision = Pin(root, estate.OperatorId, page);
        if (committed) await Commit(root, "Put a page of the estate in a folder of that name");

        await commands.Follow(applied);

        string saved = "vericairn-after-upgrade-" + applied.RestorePoint!.Id;
        Assert.Equal("# A page of the estate", await Git(root, "show", saved + ":" + page));
        Assert.Equal(revision.Id, await ReadRecord(root, saved, revision.Path));
        Assert.Empty(await Git(root, "ls-tree", "-r", "HEAD", "--", page));
        Assert.False(File.Exists(Path.Combine(root, page)));
        if (earlier == "submodule") Assert.Equal("Text of the submodule.", File.ReadAllText(Path.Combine(folder, "text.md")));
        using EstateService returned = EstateService.Open(root);
        Assert.DoesNotContain(EstateChecks.Run(returned.Session.Load()), finding => finding.Severity == Severity.Error);
        Write(returned, estate.OperatorId, "Written after the return");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnEarlierFolderOfOrdinaryFilesThatBecameAPageStaysAsItIs(bool committed)
    {
        OnWindowsRunOnly(committed);
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        ReturnShell commands = await InitRepository(root);
        const string page = "docs/handbook.md";
        const string ordinary = page + "/draft.txt";
        estate.WriteFile(ordinary, "An ordinary draft.");
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnInstructionsTests.Upgrade(root, estate.OperatorId, check: false);
        await Commit(root, "Commit the upgrade");
        Directory.Delete(Path.Combine(root, page), recursive: true);
        estate.WriteFile(page, "# A page of the estate");
        RecordWritten revision = Pin(root, estate.OperatorId, page);
        if (committed) await Commit(root, "Put a page in the folder's place");

        await commands.Follow(applied);

        // The return takes the page out. The draft that the person removed is not brought back, staged or committed again.
        string saved = "vericairn-after-upgrade-" + applied.RestorePoint!.Id;
        Assert.Equal("# A page of the estate", await Git(root, "show", saved + ":" + page));
        Assert.Equal(revision.Id, await ReadRecord(root, saved, revision.Path));
        Assert.False(Path.Exists(Path.Combine(root, page)));
        Assert.Equal(committed ? "" : ordinary, await Git(root, "ls-tree", "-r", "--name-only", "HEAD", "--", page));
        Assert.Equal(committed ? "" : ordinary, await Git(root, "ls-files", "--", page));
        Assert.Equal(committed ? "" : "D " + ordinary, await Git(root, "status", "--porcelain"));
    }

    [Theory]
    [InlineData("docs/Guide.md", "docs/guide.md")]
    [InlineData("docs/guide.md", "docs/Guide.md")]
    public async Task APageRenamedInCaseAloneComesBackUnderItsEarlierName(string earlier, string later)
    {
        OnWindowsRunOnly(earlier == "docs/Guide.md");
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        ReturnShell commands = await InitRepository(root);
        estate.WriteFile(earlier, "# Earlier page");
        Pin(root, estate.OperatorId, earlier);
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnInstructionsTests.Upgrade(root, estate.OperatorId, check: false);
        await Git(root, "mv", earlier, later);
        estate.WriteFile(later, "# Later page");
        RecordWritten revision = Pin(root, estate.OperatorId, later);
        await Commit(root, "Rename the page");

        await commands.Follow(applied);

        Assert.Equal([earlier], Directory.GetFiles(Path.Combine(root, "docs")).Select(file => "docs/" + Path.GetFileName(file)));
        Assert.Equal("# Earlier page", File.ReadAllText(Path.Combine(root, earlier)));
        Assert.Equal("# Later page", await Git(root, "show", $"vericairn-after-upgrade-{applied.RestorePoint!.Id}:{later}"));
        Assert.Equal(revision.Id, await ReadRecord(root, "vericairn-after-upgrade-" + applied.RestorePoint.Id, revision.Path));
        Assert.Empty(await Git(root, "status", "--porcelain"));
    }

    [Theory]
    [InlineData("file in the way of its folder")]
    [InlineData("folder in its place")]
    public async Task AnOrdinaryPathAtALaterPagesPlaceStopsNothing(string inTheWay)
    {
        OnWindowsRunOnly(inTheWay == "folder in its place");
        // The return only removes the later page. It puts nothing back that could collide with the working files.
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        ReturnShell commands = await InitRepository(root);
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnInstructionsTests.Upgrade(root, estate.OperatorId, check: false);
        const string page = "docs/notes/a.md";
        estate.WriteFile(page, "# Written after the upgrade");
        Pin(root, estate.OperatorId, page);
        await Commit(root, "Commit the upgrade and a page");
        string ordinary = inTheWay == "folder in its place" ? page + "/draft.txt" : "docs/notes";
        File.Delete(Path.Combine(root, page));
        if (inTheWay != "folder in its place") Directory.Delete(Path.Combine(root, "docs", "notes"));
        estate.WriteFile(ordinary, "Ordinary working file.");

        await commands.Follow(applied);

        Assert.Equal("Ordinary working file.", File.ReadAllText(Path.Combine(root, ordinary)));
        Assert.Equal("?? " + ordinary, await Git(root, "status", "--porcelain", "--untracked-files=all"));
        Assert.Empty(await Git(root, "ls-tree", "-r", "HEAD", "--", page));
        Assert.Equal("Ordinary working file.", await Git(root, "show", $"vericairn-after-upgrade-{applied.RestorePoint!.Id}:{ordinary}"));
        Assert.Equal("# Written after the upgrade", await Git(root, "show", $"vericairn-after-upgrade-{applied.RestorePoint.Id}^1:{page}"));
    }

    [Theory]
    [InlineData("working", "folder over a page")]
    [InlineData("staged", "folder over a page")]
    [InlineData("committed", "folder over a page")]
    [InlineData("working", "file over a folder")]
    [InlineData("staged", "file over a folder")]
    [InlineData("committed", "file over a folder")]
    public async Task ARealCollisionNamesTheMoveThatLetsTheReturnFinish(string state, string collision)
    {
        OnWindowsRunOnly((state, collision) == ("committed", "folder over a page"));
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        ReturnShell commands = await InitRepository(root);
        const string place = "docs/pinned.md";
        const string child = place + "/guide.md";
        (string earlier, string blocking) = collision == "folder over a page" ? (place, child) : (child, place);
        estate.WriteFile(earlier, "Earlier page.");
        Pin(root, estate.OperatorId, earlier);
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnInstructionsTests.Upgrade(root, estate.OperatorId, check: false);
        await Commit(root, "Commit the upgrade");
        File.Delete(Path.Combine(root, earlier));
        if (collision == "file over a folder") Directory.Delete(Path.Combine(root, place));
        estate.WriteFile(blocking, "Ordinary version.");
        if (state == "staged") await Git(root, "add", "-A");
        if (state == "committed") await Commit(root, "Replace the page");

        ProcessResult refused = await commands.RunReturn(applied);
        Assert.NotEqual(0, refused.ExitCode);
        AssertRefusalNames(earlier, refused);
        AssertRefusalNames(blocking, refused);
        AssertRefusalNames(state switch
        {
            "committed" => "Move the blocking version aside and commit the move before retrying.",
            "staged" => "Move the blocking version aside and stage the move before retrying.",
            _ => "Move the blocking version aside before retrying.",
        }, refused);
        Assert.Empty(await Git(root, "branch", "--list", "vericairn-after-upgrade-*"));

        // Do exactly what the message says, once.
        if (collision == "folder over a page") Directory.Move(Path.Combine(root, place), Path.Combine(root, "docs", "aside"));
        else File.Move(Path.Combine(root, place), Path.Combine(root, "docs", "aside"));
        string aside = collision == "folder over a page" ? "docs/aside/guide.md" : "docs/aside";
        if (state == "staged") await Git(root, "add", "-A");
        if (state == "committed") await Commit(root, "Move the blocking version aside");

        await commands.Follow(applied);
        Assert.Equal("Earlier page.", File.ReadAllText(Path.Combine(root, earlier)));
        Assert.Equal("Ordinary version.", File.ReadAllText(Path.Combine(root, aside)));
        using EstateService returned = EstateService.Open(root);
        Assert.DoesNotContain(EstateChecks.Run(returned.Session.Load()), finding => finding.Severity == Severity.Error);
    }
}
