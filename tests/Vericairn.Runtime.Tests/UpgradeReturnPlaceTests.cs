// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.RegularExpressions;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using static Vericairn.Runtime.Tests.UpgradeReturnFixture;

namespace Vericairn.Runtime.Tests;

/// <summary>FIX-252: wherever a record written after the upgrade lies in the repository, a step names it and brings it back.</summary>
[Collection("upgrade")]
public sealed class UpgradeReturnPlaceTests
{
    [Theory]
    [InlineData(".gitignore", null)]
    [InlineData(".git/info/exclude", null)]
    [InlineData(".gitignore", "saved")]
    [InlineData(".gitignore", "removed")]
    public async Task ALaterEstateFileThatGitIgnoresIsSavedNamedAndTakenOut(string rules, string? interruption)
    {
        OnWindowsRunOnly((rules, interruption) is (".gitignore", null));
        const string earlyPage = "docs/early-side.md";
        const string latePage = "docs/late-side.md";
        const string earlyFile = "estate/early.private";
        const string lateFile = "estate/late.private";
        const string outside = "docs/outside.private";
        const string residue = "records/.DS_Store";
        using var estate = new TestEstate(recordFormat: 2);
        estate.AdmitFileSigner();
        string root = estate.Root;
        string op = estate.OperatorId;
        ReturnShell commands = await InitRepository(root);
        // A common template ignores every folder named release, and with it the folder of one record type, earlier records included.
        estate.WriteFile(rules, "records/resource/\n*.private\ndocs/*-side.md\n.DS_Store\n");
        RecordWritten early = WriteOne(root, op, "Written before the upgrade");
        estate.WriteFile(earlyPage, "# An earlier page");
        Pin(root, op, earlyPage);
        estate.WriteFile(earlyFile, "Earlier.");
        await Commit(root, "Before upgrade");
        foreach (string file in new[] { early.Path, earlyPage, earlyFile })
            File.SetLastWriteTimeUtc(Path.Combine(root, file), DateTime.UtcNow.AddHours(-1));
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, op, check: false);
        RecordWritten late = WriteOne(root, op, "Written after the upgrade");
        estate.WriteFile(latePage, "# A later page");
        Pin(root, op, latePage);
        estate.WriteFile(lateFile, "Later.");
        estate.WriteFile(outside, "Not the estate's.");
        estate.WriteFile(residue, "Residue.");
        await Commit(root, "Commit the upgrade");
        Assert.Empty(await Git(root, "ls-files", "--", late.Path, latePage, lateFile));

        if (interruption is not null) await Interrupt(commands, applied, interruption);
        ProcessResult returned = await commands.RunReturn(applied);

        Assert.True(returned.ExitCode == 0, returned.Error + returned.Output);
        string saved = "vericairn-after-upgrade-" + applied.RestorePoint!.Id;
        int named = interruption == "removed" ? 0 : 1;
        foreach (string file in new[] { late.Path, latePage, lateFile })
        {
            Assert.False(File.Exists(Path.Combine(root, file)), file);
            Assert.NotEmpty(await Git(root, "ls-tree", saved, "--", file));
            Assert.Equal(named, Occurrences(returned, file));
        }
        foreach (string file in new[] { early.Path, earlyPage, earlyFile, outside, residue })
        {
            Assert.True(File.Exists(Path.Combine(root, file)), file);
            Assert.Empty(await Git(root, "ls-tree", saved, "--", file));
        }
        Assert.Equal(1, Occurrences(returned, early.Path));
        Assert.Equal(1, Occurrences(returned, earlyFile));
        Assert.Equal(0, Occurrences(returned, outside));
        Assert.Equal(0, Occurrences(returned, residue));

        using (IDisposable earlierReader = RecordFormats.ReadThrough(2))
        using (EstateService earlier = EstateService.Open(root))
        {
            EstateModel model = earlier.Session.Load();
            Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
            Assert.Contains(early.Id, model.ById.Keys);
            Assert.DoesNotContain(late.Id, model.ById.Keys);
            Write(earlier, op, "Written after the return");
        }

        ProcessResult list = await RunPrintedSiblingRecovery(commands, applied, string.Empty, string.Empty);
        Assert.Equal(0, Occurrences(list, early.Path));
        await RecoverListed(commands, applied, list, late, saved);
        Assert.Equal(late.Id, await ReadRecord(root, string.Empty, late.Path));
    }

    [Theory]
    [InlineData("a new record")]
    [InlineData("a link to a record")]
    public async Task AnIgnoredRecordThatTheReturnCannotSaveStopsItByName(string kind)
    {
        OnWindowsRunOnly(false);
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        ReturnShell commands = await InitRepository(root);
        estate.WriteFile(".gitignore", "records/resource/\n");
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, estate.OperatorId, check: false);
        await Commit(root, "Commit the upgrade");
        string aside = Path.Combine(root, ".git", "copied aside.json");
        string path;
        if (kind == "a new record")
        {
            await Interrupt(commands, applied, "saved");
            path = WriteOne(root, estate.OperatorId, "Written after the interruption").Path;
        }
        else
        {
            path = "records/resource/linked.json";
            File.WriteAllText(Path.Combine(root, ".git", "far.json"), "{}");
            Directory.CreateDirectory(Path.Combine(root, "records", "resource"));
            File.CreateSymbolicLink(Path.Combine(root, path), Path.Combine(root, ".git", "far.json"));
        }
        string before = await Git(root, "for-each-ref") + await Git(root, "ls-files", "--stage");

        ProcessResult refused = await commands.RunReturn(applied);

        Assert.NotEqual(0, refused.ExitCode);
        AssertRefusalNames(path, refused);
        AssertRefusalNames("aside", refused);
        Assert.Equal(before, await Git(root, "for-each-ref") + await Git(root, "ls-files", "--stage"));
        Assert.True(File.Exists(Path.Combine(root, path)));
        File.Move(Path.Combine(root, path), aside);
        await commands.Follow(applied);
    }

    [Theory]
    [InlineData("deleted before the return", false)]
    [InlineData("deleted before the return", true)]
    [InlineData("deleted between two runs", false)]
    [InlineData("deleted without a commit", false)]
    [InlineData("only staged", false)]
    [InlineData("another branch", false)]
    [InlineData("a remote-tracking branch", false)]
    [InlineData("a merge that dropped it", false)]
    [InlineData("the stash", false)]
    [InlineData("an older stash of untracked files", false)]
    [InlineData("a detached head left behind", false)]
    [InlineData("a commit that was reset", false)]
    [InlineData("another worktree's detached head", false)]
    public async Task ARecordThatOnlyACommitHoldsIsListedWithItAndComesBack(string place, bool nested)
    {
        OnWindowsRunOnly(place == "deleted between two runs");
        using var estate = new TestEstate(recordFormat: 3);
        using var elsewhere = new TestEstate();
        estate.AdmitFileSigner();
        string repository = estate.Root;
        string root = repository;
        string op = estate.OperatorId;
        if (nested)
        {
            root = Path.Combine(repository, "a project", "the estate");
            Directory.CreateDirectory(root);
            foreach (string directory in new[] { "estate", "records" })
                Directory.Move(Path.Combine(repository, directory), Path.Combine(root, directory));
        }
        ReturnShell commands = await InitRepository(repository, root);
        await Commit(repository, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, op, check: false);
        await Commit(repository, "Commit the upgrade");
        if (place == "deleted between two runs") await Interrupt(commands, applied, "saved");
        if (place is "another branch" or "a remote-tracking branch" or "a merge that dropped it") await Git(root, "switch", "-q", "-c", "other");
        if (place == "a detached head left behind") await Git(root, "switch", "-q", "--detach");
        string checkout = root;
        if (place == "another worktree's detached head")
        {
            checkout = Path.Combine(elsewhere.Root, "a checkout");
            await Git(root, "worktree", "add", "-q", "--detach", checkout);
        }

        RecordWritten record = WriteOne(checkout, op, "Held by a commit alone");
        string file = Path.Combine(root, record.Path);
        if (place is "only staged" or "the stash") await Git(root, "add", "--", record.Path);
        else if (!place.Contains("untracked", StringComparison.Ordinal)) await CommitPaths(checkout, "Commit the record", record.Path);
        switch (place)
        {
            case "deleted before the return" or "deleted between two runs":
                await Git(root, "rm", "-q", "--", record.Path);
                await Git(root, "commit", "-q", "-m", "Delete the record");
                break;
            case "deleted without a commit" or "only staged":
                File.Delete(file);
                break;
            case "a remote-tracking branch":
                await Git(root, "update-ref", "refs/remotes/origin/other", "HEAD");
                break;
            case "the stash":
                await Git(root, "stash", "push", "-q");
                break;
            case "an older stash of untracked files":
                await Git(root, "stash", "push", "-q", "--include-untracked");
                File.WriteAllText(Path.Combine(root, "estate", "note.txt"), "Another change.");
                await Git(root, "stash", "push", "-q", "--include-untracked");
                break;
            case "a commit that was reset":
                await Git(root, "reset", "-q", "--hard", "HEAD^");
                break;
        }
        if (await Git(root, "branch", "--show-current") != "main") await Git(root, "switch", "-q", "main");
        if (place == "a merge that dropped it") await Git(root, "merge", "-q", "--no-edit", "--strategy=ours", "other");
        if (place is "a remote-tracking branch" or "a merge that dropped it") await Git(root, "branch", "-q", "-D", "other");
        Assert.False(File.Exists(file));

        await commands.Follow(applied);

        ProcessResult list = await RunPrintedSiblingRecovery(commands, applied, string.Empty, string.Empty);
        Assert.True(list.ExitCode == 0, list.Error + list.Output);
        Assert.Equal(1, Occurrences(list, record.Path));
        Assert.Equal(place == "another worktree's detached head" ? 1 : 0, Occurrences(list, "Another worktree"));
        Match named = Regex.Match(list.Output, @"Left in commit (?<commit>[0-9a-f]+)\. To recover by name: " + Regex.Escape(record.Path));
        Assert.True(named.Success, list.Output);
        ProcessResult recovered = await commands.RunOptional(applied, "one wanted record", named.Groups["commit"].Value, record.Path, string.Empty);
        Assert.True(recovered.ExitCode == 0, recovered.Error + recovered.Output);
        using EstateService returned = EstateService.Open(root);
        EstateModel model = returned.Session.Load();
        Assert.Contains(record.Id, model.ById.Keys);
        Assert.DoesNotContain(EstateChecks.Run(model), finding => finding.Severity == Severity.Error);
        // A record that is back in the estate is not listed again.
        Assert.Equal(0, Occurrences(await RunPrintedSiblingRecovery(commands, applied, string.Empty, string.Empty), record.Path));
    }

    [Fact]
    public async Task TheListNamesEachOtherWorktreeAndDoesNotLookIntoIt()
    {
        OnWindowsRunOnly(false);
        using var estate = new TestEstate(recordFormat: 3);
        using var elsewhere = new TestEstate();
        estate.AdmitFileSigner();
        string root = estate.Root;
        ReturnShell commands = await InitRepository(root);
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, estate.OperatorId, check: false);
        await Commit(root, "Commit the upgrade");
        string checkout = Path.Combine(elsewhere.Root, "a checkout");
        string gone = Path.Combine(elsewhere.Root, "a removed checkout");
        await Git(root, "worktree", "add", "-q", "-b", "work", checkout);
        await Git(root, "worktree", "add", "-q", "-b", "older", gone);
        RecordWritten record = WriteOne(checkout, estate.OperatorId, "Not committed in the other worktree");
        Directory.Delete(gone, recursive: true);
        // Git reads the index of a worktree in which it runs, and would fail on this one.
        string index = await Git(checkout, "rev-parse", "--path-format=absolute", "--git-path", "index");
        byte[] bytes = File.ReadAllBytes(index);
        File.WriteAllText(index, "Not an index.");
        await commands.Follow(applied);

        ProcessResult list = await RunPrintedSiblingRecovery(commands, applied, string.Empty, string.Empty);

        Assert.True(list.ExitCode == 0, list.Error + list.Output);
        const string advice = "A record that is not committed there stays there. Look for it there.";
        Assert.Equal(2, Occurrences(list, "Another worktree"));
        Assert.Equal(1, Occurrences(list, $"Another worktree: {await Git(root, "-C", checkout, "rev-parse", "--show-toplevel")}. {advice}"));
        Assert.Equal(1, Occurrences(list, "Another worktree, which cannot be reached: "));
        Assert.Equal(1, Occurrences(list, "a removed checkout. " + advice));
        Assert.Equal(0, Occurrences(list, record.Path));
        Assert.True(File.Exists(Path.Combine(checkout, record.Path)));
        File.WriteAllBytes(index, bytes);
        Assert.Equal("?? " + record.Path, await Git(checkout, "status", "--porcelain", "--untracked-files=all"));
    }

    private static Task<ProcessResult> Interrupt(ReturnShell commands, UpgradeReturn applied, string point) => point == "saved"
        ? commands.RunReturn(applied, throughStep: step => step.StartsWith("Save the current repository", StringComparison.Ordinal))
        : commands.RunReturn(applied, stopBefore: OperatingSystem.IsWindows() ? "if ($putBack.Count)" : "if test -s \"$scratch/put-back\"");
}
