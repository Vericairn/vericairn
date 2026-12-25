// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using static Vericairn.Runtime.Tests.UpgradeReturnInstructionsTests;

namespace Vericairn.Runtime.Tests;

/// <summary>FIX-252: the return leaves no entry in Git's index of a file that it removed, also none that no tree holds.</summary>
[Collection("upgrade")]
public sealed class UpgradeReturnIndexTests
{
    private const string Page = "docs/side.md";
    private const string EstateFile = "estate/later file.txt";
    private static readonly HashSet<string> NoReceipts = [];

    [Theory]
    [InlineData("operator action")]
    [InlineData("record")]
    [InlineData("page")]
    [InlineData("estate file")]
    [InlineData("partly staged")]
    [InlineData("entry without its file")]
    public async Task TheReturnRemovesAFileThatOnlyTheIndexNames(string kind)
    {
        OnWindowsRunOnly(kind is "operator action" or "page");
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        string op = estate.OperatorId;
        ReturnShell commands = await InitRepository(root);
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnInstructionsTests.Upgrade(root, op, check: false);
        await Commit(root, "Commit the upgrade");
        string named = kind switch
        {
            "operator action" => StopAnActionBeforeItsCommit(root, op).Path,
            "record" => WriteOne(root, op, "Marked by hand").Path,
            "estate file" => EstateFile,
            "entry without its file" => "records/resource/2026-12/gone.json",
            _ => Page,
        };
        if (named is Page or EstateFile) estate.WriteFile(named, "# First version");
        if (kind == "partly staged")
        {
            await Git(root, "add", "--", Page);
            estate.WriteFile(Page, "# Second version");
        }
        if (named == Page) Pin(root, op, Page);
        if (kind == "entry without its file") estate.WriteFile(named, "{}");
        if (kind is not ("operator action" or "partly staged")) await Git(root, "add", "--intent-to-add", "--", named);
        if (kind == "entry without its file") File.Delete(Path.Combine(root, named));
        Assert.Contains(named, await Git(root, "ls-files", "--", named), StringComparison.Ordinal);

        await commands.Follow(applied);

        Assert.Empty(await Git(root, "status", "--porcelain", "--untracked-files=all"));
        Assert.Empty(await Git(root, "ls-files", "--", named));
        // The next guided action looks at the tree with the check that the earlier release has too.
        var action = new GitRecordCommitAdapter();
        action.Prepare(root);
        if (kind == "entry without its file") return;

        string saved = "vericairn-after-upgrade-" + applied.RestorePoint!.Id;
        string bytes = await Git(root, "show", saved + ":" + named);
        ProcessResult recovered = await commands.RunOptional(applied, "one wanted record", saved, named, string.Empty);
        Assert.True(recovered.ExitCode == 0, recovered.Error + recovered.Output);
        Assert.Equal(bytes, File.ReadAllText(Path.Combine(root, named)).Trim());
        await Commit(root, "Keep the recovered file");
        CompleteAnAction(root, op);
        Assert.Empty(await Git(root, "status", "--porcelain", "--untracked-files=all"));
    }

    [Theory]
    [InlineData("saved")]
    [InlineData("working files removed")]
    [InlineData("index entries removed")]
    public async Task ARepeatedReturnRemovesWhatOnlyTheIndexNames(string point)
    {
        OnWindowsRunOnly(point == "working files removed");
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        string op = estate.OperatorId;
        ReturnShell commands = await InitRepository(root);
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnInstructionsTests.Upgrade(root, op, check: false);
        await Commit(root, "Commit the upgrade");
        RecordWritten record = StopAnActionBeforeItsCommit(root, op);
        estate.WriteFile(Page, "# A later page");
        RecordWritten revision = Pin(root, op, Page);
        estate.WriteFile(EstateFile, "A later file.");
        await Git(root, "add", "--intent-to-add", "--", Page, revision.Path, EstateFile);
        string[] later = [record.Path, revision.Path, Page, EstateFile];

        bool windows = OperatingSystem.IsWindows();
        _ = point switch
        {
            "saved" => await commands.RunReturn(applied, throughStep: step => step.StartsWith("Save the current repository", StringComparison.Ordinal)),
            "working files removed" => await commands.RunReturn(applied, stopBefore: windows ? "if ($removeStaged.Count)" : "if test -s \"$scratch/remove-staged\""),
            _ => await commands.RunReturn(applied, stopBefore: windows ? "if ($putBack.Count)" : "if test -s \"$scratch/put-back\""),
        };
        Assert.Equal(point == "saved", File.Exists(Path.Combine(root, record.Path)));

        await commands.Follow(applied);

        Assert.Empty(await Git(root, "status", "--porcelain", "--untracked-files=all"));
        Assert.Empty(await Git(root, ["ls-files", "--", .. later]));
        new GitRecordCommitAdapter().Prepare(root);
        ProcessResult list = await RunPrintedSiblingRecovery(commands, applied, string.Empty, string.Empty);
        await RecoverListed(commands, applied, list, record, "vericairn-after-upgrade-" + applied.RestorePoint!.Id);
        await Commit(root, "Keep the recovered record");
        using (EstateService returned = EstateService.Open(root))
            Assert.DoesNotContain(EstateChecks.Run(returned.Session.Load()), finding => finding.Severity == Severity.Error);
        CompleteAnAction(root, op);
    }

    [Fact]
    public async Task AnActionStoppedAfterTheInterruptionLeavesNoEntryOnceItsRecordIsCopiedAside()
    {
        OnWindowsRunOnly(false);
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        string op = estate.OperatorId;
        ReturnShell commands = await InitRepository(root);
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnInstructionsTests.Upgrade(root, op, check: false);
        await Commit(root, "Commit the upgrade");
        await commands.RunReturn(applied, throughStep: step => step.StartsWith("Save the current repository", StringComparison.Ordinal));
        RecordWritten record = StopAnActionBeforeItsCommit(root, op);

        ProcessResult stopped = await commands.RunReturn(applied);
        Assert.NotEqual(0, stopped.ExitCode);
        AssertRefusalNames(record.Path, stopped);
        AssertRefusalNames("Copy that version aside", stopped);
        File.Move(Path.Combine(root, record.Path), Path.Combine(root, ".git", "copied aside.json"));

        await commands.Follow(applied);
        Assert.Empty(await Git(root, "status", "--porcelain", "--untracked-files=all"));
        CompleteAnAction(root, op);
    }

    // The guided action marks its record with intent to add, and then the command that commits it never runs.
    private static RecordWritten StopAnActionBeforeItsCommit(string root, string op)
    {
        var stopped = new GitRecordCommitAdapter(info => info.ArgumentList.Contains("commit")
            ? new Providers.ProcessResult(Providers.ProcessOutcome.Failed, false, null, string.Empty, string.Empty)
            : Providers.BoundedProcess.Run(info, TestTiming.HangTimeout));
        (RecordWritten record, Action commit) = Begin(stopped, root, op, "Stopped before its commit");
        Assert.Throws<Providers.ProviderRefusedException>(commit);
        return record;
    }

    private static void CompleteAnAction(string root, string op) => Begin(new GitRecordCommitAdapter(), root, op, "Written by a new action").Commit();

    private static (RecordWritten Record, Action Commit) Begin(GitRecordCommitAdapter action, string root, string op, string name)
    {
        Providers.RecordCommitBasis basis = action.Prepare(root);
        RecordWritten record = WriteOne(root, op, name);
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [record.Path] = ContentHash.Sha256(File.ReadAllBytes(Path.Combine(root, record.Path))),
        };
        string branch = "operator/" + record.Id;
        action.Branch(root, basis, branch, files);
        return (record, () => action.Commit(root, branch, basis.Head, files, NoReceipts));
    }
}
