// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using static Vericairn.Runtime.Tests.UpgradeReturnFixture;

namespace Vericairn.Runtime.Tests;

/// <summary>FIX-252: an interrupted repository return resumes or refuses a new version, and an unfinished merge stops it.</summary>
[Collection("upgrade")]
public sealed class UpgradeReturnResumeTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("working")]
    [InlineData("staged")]
    public async Task RepositoryReturnResumesOrRefusesANewVersionWithoutRewritingTheSavedBranch(string? newVersion)
    {
        using var estate = new TestEstate(recordFormat: 2);
        estate.AdmitFileSigner();
        string root = estate.Root;
        string op = estate.OperatorId;
        ReturnShell commands = await InitRepository(root);
        const string selected = "estate/return fixture.txt";
        string file = Path.Combine(root, selected);
        File.WriteAllText(file, "Earlier.");
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, op, check: false);
        File.WriteAllText(file, "Head.");
        await Commit(root, "Commit the upgrade");
        string oldHead = await Git(root, "rev-parse", "HEAD");
        File.WriteAllText(file, "Staged.");
        await Git(root, "add", "--", selected);
        File.WriteAllText(file, "Working.");

        string hook = Path.Combine(root, ".git", "hooks", "reference-transaction");
        Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
        ReturnShell.WriteExecutable(hook, """
            #!/bin/sh
            test "$1" = prepared || exit 0
            while read -r old new ref; do
              if test "$ref" = refs/heads/main; then
                printf '%s\n' 'Fixture interrupted the return commit.' >&2
                exit 1
              fi
            done
            """.ReplaceLineEndings("\n") + "\n");
        ProcessResult interrupted = await commands.RunReturn(applied, upgradeCommit: oldHead);
        File.Delete(hook);

        Assert.NotEqual(0, interrupted.ExitCode);
        Assert.Contains("Fixture interrupted the return commit", interrupted.Error, StringComparison.Ordinal);
        Assert.Equal(oldHead, await Git(root, "rev-parse", "HEAD"));
        string saved = "vericairn-after-upgrade-" + applied.RestorePoint!.Id;
        string savedTip = await Git(root, "rev-parse", saved);
        Assert.Equal(oldHead, await Git(root, "rev-parse", saved + "^1"));
        Assert.Equal("Staged.", await Git(root, "show", saved + "^2:" + selected));
        Assert.Equal("Working.", await Git(root, "show", saved + ":" + selected));

        if (newVersion is not null)
        {
            File.WriteAllText(file, "New after interruption.");
            if (newVersion == "staged")
            {
                await Git(root, "add", "--", selected);
                File.WriteAllText(file, "Working.");
            }
            string index = await Git(root, "show", ":" + selected);
            string live = File.ReadAllText(file);

            ProcessResult refused = await commands.RunReturn(applied, upgradeCommit: oldHead);

            Assert.NotEqual(0, refused.ExitCode);
            AssertRefusalNames(selected, refused);
            Assert.Contains("Copy that version aside", refused.Output + refused.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("restore", refused.Output + refused.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(oldHead, await Git(root, "rev-parse", "HEAD"));
            Assert.Equal(savedTip, await Git(root, "rev-parse", saved));
            Assert.Equal(index, await Git(root, "show", ":" + selected));
            Assert.Equal(live, File.ReadAllText(file));
            await Git(root, "restore", "--source=" + saved, "--staged", "--worktree", "--", selected);
        }

        await commands.Follow(applied, upgradeCommit: oldHead);
        Assert.Equal("Earlier.", File.ReadAllText(file));
        Assert.Equal(savedTip, await Git(root, "rev-parse", saved));
        Assert.Equal(oldHead, await Git(root, "rev-parse", "HEAD^"));
        Assert.Empty(await Git(root, "stash", "list"));

        using IDisposable earlierReader = RecordFormats.ReadThrough(2);
        RecordWritten returned;
        using (EstateService earlier = EstateService.Open(root))
            returned = Write(earlier, op, "Written after the first return");
        await CommitPaths(root, "Keep the earlier writer's new record", returned.Path);
        string returnedHead = await Git(root, "rev-parse", "HEAD");
        await commands.Follow(applied, upgradeCommit: oldHead);

        Assert.Equal(returnedHead, await Git(root, "rev-parse", "HEAD"));
        Assert.Equal(savedTip, await Git(root, "rev-parse", saved));
        using EstateService reopened = EstateService.Open(root);
        Assert.Contains(returned.Id, reopened.Session.Load().ById.Keys);
    }

    [Fact]
    public async Task RepositoryReturnRefusesAnUnfinishedMergeBeforeSavingOrChangingAnything()
    {
        using var estate = new TestEstate(recordFormat: 2);
        estate.AdmitFileSigner();
        string root = estate.Root;
        ReturnShell commands = await InitRepository(root);
        const string notes = "editor notes.txt";
        string file = Path.Combine(root, notes);
        File.WriteAllText(file, "Common.");
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, estate.OperatorId, check: false);
        await Commit(root, "Commit the upgrade");
        string upgraded = await Git(root, "rev-parse", "HEAD");
        await Git(root, "branch", "other");
        File.WriteAllText(file, "Main.");
        await CommitPaths(root, "Work on main", notes);
        await Git(root, "switch", "other");
        File.WriteAllText(file, "Other.");
        await CommitPaths(root, "Work on other", notes);
        await Git(root, "switch", "main");
        Assert.NotEqual(0, (await RunProcess(root, "git", ["merge", "--no-edit", "other"])).ExitCode);
        string head = await Git(root, "rev-parse", "HEAD");
        string unmerged = await Git(root, "ls-files", "--unmerged");
        string working = File.ReadAllText(file);
        byte[] manifest = File.ReadAllBytes(Path.Combine(root, EstateLayout.ManifestPath));

        ProcessResult refused = await commands.RunReturn(applied, upgradeCommit: upgraded);

        Assert.NotEqual(0, refused.ExitCode);
        Assert.Contains("finish or abort the merge", refused.Output + refused.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await Git(root, "branch", "--list", "vericairn-after-upgrade-*"));
        Assert.Equal(head, await Git(root, "rev-parse", "HEAD"));
        Assert.Equal(unmerged, await Git(root, "ls-files", "--unmerged"));
        Assert.Equal(working, File.ReadAllText(file));
        Assert.Equal(manifest, File.ReadAllBytes(Path.Combine(root, EstateLayout.ManifestPath)));
    }
}
