// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Tests;
using static Vericairn.Runtime.Tests.UpgradeReturnInstructionsTests;
using static Vericairn.Runtime.Tests.UpgradeReturnMarkTests;

namespace Vericairn.Runtime.Tests;

/// <summary>FIX-252: the printed steps refuse a sparse checkout before they change anything, and name the command that leads on.</summary>
[Collection("upgrade")]
public sealed class UpgradeReturnSparseTests
{
    private const string NewPage = "docs/new.md";

    [Theory]
    [InlineData("an edited page outside")]
    [InlineData("the only page outside is edited")]
    [InlineData("a new page outside")]
    [InlineData("a sparse index")]
    [InlineData("the whole estate inside")]
    public async Task ASparseCheckoutIsRefusedBeforeAnythingChangesAndTheNamedCommandLeadsOn(string kind)
    {
        OnWindowsRunOnly(kind == "an edited page outside");
        using var estate = new TestEstate(recordFormat: 3);
        (ReturnShell commands, UpgradeReturn applied, RecordWritten later) = await UpgradedEstate(estate, severalPages: kind != "the only page outside is edited");
        string root = estate.Root;
        string[] inside = kind == "the whole estate inside" ? ["docs", "estate", "records"] : ["estate", "records"];
        await Git(root, ["sparse-checkout", "set", "--cone", kind == "a sparse index" ? "--sparse-index" : "--no-sparse-index", .. inside]);
        Assert.Equal(kind == "the whole estate inside", File.Exists(Path.Combine(root, Page)));
        string[] edited = kind switch
        {
            "a new page outside" => [NewPage],
            "a sparse index" => [],
            _ => [Page],
        };
        foreach (string page in edited) estate.WriteFile(page, Edit);
        if (edited is [NewPage]) Pin(root, estate.OperatorId, NewPage);
        SortedDictionary<string, string> before = Bytes(root, applied);

        ProcessResult refused = await commands.RunReturn(applied);

        AssertSparseRefusal(refused);
        Assert.Equal(before, Bytes(root, applied));
        Assert.Empty(await Git(root, "branch", "--list", "vericairn-after-upgrade-*"));
        await Run(commands, Printed(refused, " sparse-checkout disable"));
        await commands.Follow(applied);
        string saved = SavedBranch(applied);
        foreach (string page in edited) Assert.Equal(Edit, await Git(root, "show", saved + ":" + page));
        Assert.Equal(later.Id, await ReadRecord(root, saved, later.Path));
        Assert.Equal("Before the upgrade.", File.ReadAllText(Path.Combine(root, Page)));
        Assert.False(File.Exists(Path.Combine(root, NewPage)));
        Assert.False(File.Exists(Path.Combine(root, later.Path)));
        Assert.Empty(await Git(root, "status", "--porcelain"));
        Assert.Contains("Already returned.", (await commands.RunReturn(applied)).Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARepeatRefusesASparseCheckoutThatWasTurnedOnAfterTheInterruption()
    {
        OnWindowsRunOnly(false);
        using var estate = new TestEstate(recordFormat: 3);
        (ReturnShell commands, UpgradeReturn applied, RecordWritten later) = await UpgradedEstate(estate);
        string root = estate.Root;
        await commands.RunReturn(applied, throughStep: step => step.StartsWith("Move the present local state", StringComparison.Ordinal));
        await Git(root, "sparse-checkout", "set", "--cone", "estate", "records");
        SortedDictionary<string, string> before = Bytes(root, applied);

        ProcessResult refused = await commands.RunReturn(applied);

        AssertSparseRefusal(refused);
        Assert.Equal(before, Bytes(root, applied));
        await Run(commands, Printed(refused, " sparse-checkout disable"));
        await commands.Follow(applied);
        Assert.Equal(later.Id, await ReadRecord(root, SavedBranch(applied), later.Path));
        Assert.Equal("Before the upgrade.", File.ReadAllText(Path.Combine(root, Page)));
        Assert.Empty(await Git(root, "status", "--porcelain"));
    }

    [Theory]
    [InlineData("main")]
    [InlineData("linked")]
    public async Task OnlyTheSettingOfTheEstatesOwnWorktreeCounts(string sparse)
    {
        OnWindowsRunOnly(false);
        using var estate = new TestEstate(recordFormat: 3);
        using var place = new TestEstate();
        estate.AdmitFileSigner();
        ReturnShell commands = await InitRepository(estate.Root);
        await Commit(estate.Root, "Before upgrade");
        string linked = await UpgradeReturnLayoutTests.LinkedCheckout(estate.Root, place.Root, "linked worktree");
        (string root, string other) = sparse == "linked" ? (estate.Root, linked) : (linked, estate.Root);
        if (sparse == "main") commands = new ReturnShell(Path.Combine(place.Root, "tools"), root);
        UpgradeReturn applied = UpgradeReturnInstructionsTests.Upgrade(root, estate.OperatorId, check: false);
        await Commit(root, "Commit the upgrade");
        await Git(other, "sparse-checkout", "set", "--cone", "records");
        Assert.Equal("true", await Git(other, "config", "--get", "core.sparseCheckout"));

        await commands.Follow(applied);

        Assert.Equal("Returned from restore point " + applied.RestorePoint!.Id, await Git(root, "log", "-1", "--format=%s"));
        Assert.Equal("true", await Git(other, "config", "--get", "core.sparseCheckout"));
    }

    [Fact]
    public async Task EachRecoveryStepRefusesASparseCheckoutThatWasTurnedOnSince()
    {
        using var estate = new TestEstate(recordFormat: 3);
        (ReturnShell commands, UpgradeReturn applied, RecordWritten later) = await UpgradedEstate(estate, revisePage: true);
        string root = estate.Root;
        await commands.Follow(applied);
        await Git(root, "sparse-checkout", "set", "--cone", "estate", "records");
        SortedDictionary<string, string> before = Bytes(root, applied);

        ProcessResult one = await commands.RunOptional(applied, "one wanted record", SavedBranch(applied), later.Path, Page);
        ProcessResult siblings = await RunPrintedSiblingRecovery(commands, applied, string.Empty, string.Empty);

        AssertSparseRefusal(one);
        AssertSparseRefusal(siblings);
        Assert.Equal(before, Bytes(root, applied));
        await Run(commands, Printed(one, " sparse-checkout disable"));
        ProcessResult recovered = await commands.RunOptional(applied, "one wanted record", SavedBranch(applied), later.Path, Page);
        Assert.True(recovered.ExitCode == 0, recovered.Error + recovered.Output);
        Assert.Equal("After the upgrade.", File.ReadAllText(Path.Combine(root, Page)));
        Assert.True(File.Exists(Path.Combine(root, later.Path)));
    }

    private static void AssertSparseRefusal(ProcessResult refused)
    {
        Assert.NotEqual(0, refused.ExitCode);
        AssertRefusalNames("The estate is a sparse checkout", refused);
        AssertRefusalNames("Nothing changed.", refused);
    }

    // Every byte of the working tree, the index, the refs and the restore point. Only the test's own scripts are left out.
    private static SortedDictionary<string, string> Bytes(string root, UpgradeReturn applied)
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string folder in new[] { root, applied.RestorePoint!.Directory })
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories))
            {
                if (path.StartsWith(Path.Combine(root, ".git", "return-fixture"), StringComparison.Ordinal)) continue;
                files[path] = Directory.Exists(path) ? "directory" : Convert.ToHexString(File.ReadAllBytes(path));
            }
        }
        return files;
    }
}
