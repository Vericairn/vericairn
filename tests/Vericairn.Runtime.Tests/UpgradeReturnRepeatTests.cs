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

/// <summary>FIX-252: a repeated return names what was committed since the interrupted one, and a second branch keeps it.</summary>
[Collection("upgrade")]
public sealed class UpgradeReturnRepeatTests
{
    private const string OrdinaryNotes = "docs/editor notes.txt";

    // The first three points end a printed step. The last two lie inside the step that commits.
    private static Task<ProcessResult> Interrupt(ReturnShell commands, UpgradeReturn applied, string point)
    {
        bool windows = OperatingSystem.IsWindows();
        return point switch
        {
            "saved" => Through("Save the current repository"),
            "moved" => Through("Move the present local state"),
            "copied" => Through("Put back the exported local state"),
            "removed" => commands.RunReturn(applied, stopBefore: windows ? "if ($putBack.Count)" : "if test -s \"$scratch/put-back\""),
            "put back" => commands.RunReturn(applied, stopBefore: windows ? "$commit = G commit-tree" : "commit=$(G commit-tree"),
            _ => throw new ArgumentOutOfRangeException(nameof(point), point, null),
        };

        Task<ProcessResult> Through(string name) =>
            commands.RunReturn(applied, throughStep: step => step.StartsWith(name, StringComparison.Ordinal));
    }

    public static TheoryData<string, string> InterruptedReturns()
    {
        var rows = new TheoryData<string, string>();
        foreach (string point in new[] { "saved", "moved", "copied", "removed", "put back" })
            foreach (string change in new[] { "committed", "uncommitted", "both", "ordinary", "merge", "nothing" })
                rows.Add(point, change);
        return rows;
    }

    [Theory]
    [MemberData(nameof(InterruptedReturns))]
    public async Task ARepeatNamesWhatWasCommittedSinceAndEveryRecordStaysWhereAStepNamesIt(string point, string change)
    {
        OnWindowsRunOnly((point, change) is ("saved", "both") or ("put back", "merge"));
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        string op = estate.OperatorId;
        ReturnShell commands = await InitRepository(root);
        estate.WriteFile(OrdinaryNotes, "Earlier.");
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnInstructionsTests.Upgrade(root, op, check: false);
        RecordWritten first = WriteOne(root, op, "Written before the return");
        await Commit(root, "Commit the upgrade");
        RecordWritten? later = null;
        if (change == "merge")
        {
            await Git(root, "switch", "-q", "-c", "side");
            later = WriteOne(root, op, "Written on another branch");
            await CommitPaths(root, "Commit a record on another branch", later.Path);
            await Git(root, "switch", "-q", "main");
        }

        await Interrupt(commands, applied, point);
        string saved = "vericairn-after-upgrade-" + applied.RestorePoint!.Id;
        string savedTip = await Git(root, "rev-parse", saved);
        Assert.NotEqual("Returned from restore point " + applied.RestorePoint.Id, await Git(root, "log", "-1", "--format=%s"));

        // Halfway through, the product refuses to write to the estate. A record can still arrive from another clone.
        RecordWritten Arrive(string name)
        {
            if (point != "removed") return WriteOne(root, op, name);
            RecordEnvelope arrived = estate.Add("resource", op, Resource.Replace("NAME", name, StringComparison.Ordinal));
            return new(arrived.ExpectedPath, arrived.Id, arrived.ComputedHash);
        }
        RecordWritten? uncommitted = null;
        if (change is "committed" or "both")
        {
            later = Arrive("Committed after the interruption");
            await CommitPaths(root, "Commit a record after the interruption", later.Path);
        }
        if (change is "uncommitted" or "both") uncommitted = Arrive("Not committed after the interruption");
        if (change == "ordinary")
        {
            estate.WriteFile(OrdinaryNotes, "Edited after the interruption.");
            await CommitPaths(root, "Edit an ordinary file", OrdinaryNotes);
        }
        if (change == "merge")
        {
            // Git merges only into a branch whose index has no other changes.
            if (await Git(root, "status", "--porcelain") != string.Empty) await Commit(root, "Commit the unfinished return");
            await Git(root, "merge", "-q", "--no-ff", "--no-edit", "side");
        }

        string second = saved + "-2";
        if (later is not null)
        {
            ProcessResult stopped = await RefusedWithoutAChange(root, commands, applied);
            AssertRefusalNames(later.Path, stopped);
            Assert.DoesNotContain(first.Path, stopped.Output + stopped.Error, StringComparison.Ordinal);
            Assert.DoesNotContain(OrdinaryNotes, stopped.Output + stopped.Error, StringComparison.Ordinal);
            string head = await Git(root, "rev-parse", "HEAD");
            await RunPrintedSave(commands, stopped);
            Assert.Equal(head, await Git(root, "rev-parse", second));
        }
        if (uncommitted is not null)
        {
            ProcessResult stopped = await RefusedWithoutAChange(root, commands, applied);
            AssertRefusalNames(uncommitted.Path, stopped);
            AssertRefusalNames("Copy that version aside", stopped);
            string aside = Path.Combine(root, ".git", "copied aside.json");
            File.Move(Path.Combine(root, uncommitted.Path), aside);
        }

        ProcessResult returned = await commands.RunReturn(applied);
        Assert.True(returned.ExitCode == 0, returned.Error + returned.Output);
        Assert.Equal(1, Occurrences(returned, "Saved Git branch: " + saved + (later is null ? "" : "-2")));
        Assert.Equal(savedTip, await Git(root, "rev-parse", saved));
        Assert.Equal(later is null ? saved : saved + "\n" + second,
            await Git(root, "for-each-ref", "--format=%(refname:short)", "refs/heads/vericairn-after-upgrade-*"));
        Assert.Equal(change == "ordinary" ? "Edited after the interruption." : "Earlier.",
            await Git(root, "show", "HEAD:" + OrdinaryNotes));
        Assert.Empty(await Git(root, "status", "--porcelain"));

        // The list names each saved record once, on the branch that the one-record step then reads.
        ProcessResult list = await RunPrintedSiblingRecovery(commands, applied, string.Empty, string.Empty);
        Assert.True(list.ExitCode == 0, list.Error + list.Output);
        await RecoverListed(commands, applied, list, first, saved);
        if (later is not null) await RecoverListed(commands, applied, list, later, second);

        using EstateService earlier = EstateService.Open(root);
        EstateModel model = earlier.Session.Load();
        Assert.DoesNotContain(EstateChecks.Run(model), finding => finding.Severity == Severity.Error);
        Assert.Contains(first.Id, model.ById.Keys);
        if (later is not null) Assert.Contains(later.Id, model.ById.Keys);
        Write(earlier, op, "Written after the return");
    }

    [Fact]
    public async Task ARepeatNamesEachEstateFileCommittedSinceAndNoOrdinaryOne()
    {
        OnWindowsRunOnly(false);
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        string op = estate.OperatorId;
        ReturnShell commands = await InitRepository(root);
        const string guide = "docs/guide with spaces.md";
        const string note = "docs/later note.md";
        const string estateFile = "estate/later file.txt";
        const string deleted = "estate/deleted since.txt";
        estate.WriteFile("docs/guide.md", "# Earlier guide");
        Pin(root, op, "docs/guide.md");
        estate.WriteFile(deleted, "Deleted after the interruption.");
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnInstructionsTests.Upgrade(root, op, check: false);
        estate.WriteFile("docs/guide.md", "# Second guide");
        Pin(root, op, "docs/guide.md");
        await Commit(root, "Commit the upgrade");
        await Interrupt(commands, applied, "saved");

        estate.WriteFile("docs/guide.md", "# Third guide");
        RecordWritten third = Pin(root, op, "docs/guide.md");
        estate.WriteFile(note, "# Never pinned");
        estate.WriteFile(guide, "# Never pinned either");
        estate.WriteFile(estateFile, "Kept in the estate folder.");
        File.Delete(Path.Combine(root, deleted));
        await Commit(root, "Work after the interruption");

        ProcessResult stopped = await RefusedWithoutAChange(root, commands, applied);
        string[] named = [.. (stopped.Output + stopped.Error).Split('\n').Select(line => line.Trim())
            .Where(line => line.StartsWith("docs/", StringComparison.Ordinal) || line.StartsWith("records/", StringComparison.Ordinal)
                || line.StartsWith("estate/", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
        Assert.Equal(new[] { "docs/guide.md", estateFile, third.Path }.Order(StringComparer.Ordinal), named);

        await RunPrintedSave(commands, stopped);
        await commands.Follow(applied);
        string saved = "vericairn-after-upgrade-" + applied.RestorePoint!.Id;
        Assert.Equal("# Earlier guide", File.ReadAllText(Path.Combine(root, "docs", "guide.md")));
        Assert.Equal("# Second guide", await Git(root, "show", saved + ":docs/guide.md"));
        Assert.Equal("# Third guide", await Git(root, "show", saved + "-2:docs/guide.md"));
        Assert.Equal("# Never pinned", File.ReadAllText(Path.Combine(root, note)));
        Assert.Equal("Deleted after the interruption.", File.ReadAllText(Path.Combine(root, deleted)));

        ProcessResult list = await RunPrintedSiblingRecovery(commands, applied, string.Empty, string.Empty);
        Assert.True(list.ExitCode == 0, list.Error + list.Output);
        // Both later versions of the page are named, each on its own branch.
        Assert.Equal(1, Occurrences(list, $"Left on {saved}. To bring back the page docs/guide.md,"));
        Assert.Equal(1, Occurrences(list, $"Left on {saved}-2. To bring back the page docs/guide.md,"));
        Assert.Equal(1, Occurrences(list, $"Left on {saved}-2. To recover by name: {third.Path}"));
        Assert.Equal(1, Occurrences(list, $"Left on {saved}-2. To recover by name: "));
        Assert.Equal(0, Occurrences(list, note));
        Assert.Equal(0, Occurrences(list, guide));
    }

    [Fact]
    public async Task EachRepeatAfterNewCommitsGetsItsOwnBranchAndNoneIsReturnedFrom()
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
        string saved = "vericairn-after-upgrade-" + applied.RestorePoint!.Id;
        await Interrupt(commands, applied, "saved");
        var later = new List<RecordWritten>();
        foreach (string branch in new[] { saved + "-2", saved + "-3" })
        {
            RecordWritten record = WriteOne(root, op, "Committed before " + branch[^1]);
            await CommitPaths(root, "Commit a record between two runs", record.Path);
            ProcessResult stopped = await RefusedWithoutAChange(root, commands, applied);
            AssertRefusalNames(record.Path, stopped);
            Assert.All(later, earlier => Assert.DoesNotContain(earlier.Path, stopped.Output + stopped.Error, StringComparison.Ordinal));
            later.Add(record);
            await RunPrintedSave(commands, stopped);
            Assert.Equal(await Git(root, "rev-parse", "HEAD"), await Git(root, "rev-parse", branch));
            await Interrupt(commands, applied, "saved");
        }

        // The return never adds its commit to a branch that saves records.
        await Git(root, "switch", "-q", saved + "-3");
        ProcessResult switched = await RefusedWithoutAChange(root, commands, applied);
        AssertRefusalNames("Switch back to the original branch", switched);
        AssertRefusalNames(saved + "-3", switched);
        await Git(root, "switch", "-q", "main");

        await commands.Follow(applied);
        ProcessResult list = await RunPrintedSiblingRecovery(commands, applied, string.Empty, string.Empty);
        await RecoverListed(commands, applied, list, later[0], saved + "-2");
        await RecoverListed(commands, applied, list, later[1], saved + "-3");

        await Git(root, "branch", "-q", "-D", saved, saved + "-2", saved + "-3");
        ProcessResult missing = await RunPrintedSiblingRecovery(commands, applied, string.Empty, string.Empty);
        Assert.NotEqual(0, missing.ExitCode);
        AssertRefusalNames("The saved Git branch of this restore point is missing.", missing);
    }

    [Fact]
    public async Task ASiblingMergedAfterTheInterruptionComesBackFromTheSecondBranch()
    {
        OnWindowsRunOnly(false);
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        string op = estate.OperatorId;
        ReturnShell commands = await InitRepository(root);
        await Commit(root, "Before upgrade");
        string fork = await Git(root, "rev-parse", "HEAD");
        UpgradeReturn applied = UpgradeReturnInstructionsTests.Upgrade(root, op, check: false);
        await Commit(root, "Commit the upgrade");
        await Git(root, "switch", "-q", "-c", "sibling", fork);
        RecordWritten early = WriteOne(root, op, "On the sibling before the interruption");
        await CommitPaths(root, "Commit a sibling record", early.Path);
        await Git(root, "switch", "-q", "main");
        await Git(root, "merge", "-q", "--no-ff", "--no-edit", "sibling");
        await Interrupt(commands, applied, "saved");
        await Git(root, "switch", "-q", "sibling");
        RecordWritten late = WriteOne(root, op, "On the sibling after the interruption");
        await CommitPaths(root, "Commit another sibling record", late.Path);
        string tip = await Git(root, "rev-parse", "HEAD");
        await Git(root, "switch", "-q", "main");
        await Git(root, "merge", "-q", "--no-ff", "--no-edit", "sibling");

        ProcessResult stopped = await RefusedWithoutAChange(root, commands, applied);
        AssertRefusalNames(late.Path, stopped);
        Assert.DoesNotContain(early.Path, stopped.Output + stopped.Error, StringComparison.Ordinal);
        await RunPrintedSave(commands, stopped);
        await commands.Follow(applied);
        ProcessResult recovered = await RunPrintedSiblingRecovery(commands, applied, tip, fork);

        Assert.True(recovered.ExitCode == 0, recovered.Error + recovered.Output);
        using EstateService returned = EstateService.Open(root);
        EstateModel model = returned.Session.Load();
        Assert.Contains(early.Id, model.ById.Keys);
        Assert.Contains(late.Id, model.ById.Keys);
        Assert.DoesNotContain(EstateChecks.Run(model), finding => finding.Severity == Severity.Error);
    }

    private static async Task<ProcessResult> RefusedWithoutAChange(string root, ReturnShell commands, UpgradeReturn applied)
    {
        async Task<string> State() => string.Join('\n', await Git(root, "rev-parse", "HEAD"), await Git(root, "for-each-ref", "refs/heads"),
            await Git(root, "ls-files", "--stage"), await Git(root, "status", "--porcelain", "--untracked-files=all"));
        string before = await State();
        ProcessResult refused = await commands.RunReturn(applied);
        Assert.NotEqual(0, refused.ExitCode);
        Assert.Equal(before, await State());
        return refused;
    }

    // Runs the one save command that the stop printed, exactly as it stands.
    private static async Task RunPrintedSave(ReturnShell commands, ProcessResult stopped)
    {
        string command = Assert.Single((stopped.Output + stopped.Error).Split('\n').Select(line => line.Trim()),
            line => line.StartsWith("git -C ", StringComparison.Ordinal) && line.Contains(" branch ", StringComparison.Ordinal));
        ProcessResult saved = await commands.RunCommands("save", [command], string.Empty);
        Assert.True(saved.ExitCode == 0, saved.Error + saved.Output);
    }
}
