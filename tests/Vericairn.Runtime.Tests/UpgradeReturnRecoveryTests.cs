// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using static Vericairn.Runtime.Tests.UpgradeReturnFixture;

namespace Vericairn.Runtime.Tests;

/// <summary>FIX-252: records of the saved and the sibling branches come back with their pages.</summary>
[Collection("upgrade")]
public sealed class UpgradeReturnRecoveryTests
{
    [Fact]
    public async Task RepositoryReturnHandlesAMergedUpgradeAndASplitPageAndKeepsOtherBranchRecords()
    {
        using var estate = new TestEstate(recordFormat: 2);
        estate.AdmitFileSigner();
        string root = estate.Root;
        string op = estate.OperatorId;
        ReturnShell commands = await InitRepository(root);
        const string notes = "editor notes.txt";
        File.WriteAllText(Path.Combine(root, notes), "Head.");
        await Commit(root, "Common estate");
        await Git(root, "branch", "topic");

        RecordWritten sibling;
        using (EstateService earlier = EstateService.Open(root))
            sibling = Write(earlier, op, "From the other branch");
        await CommitPaths(root, "Write one record on main", sibling.Path);

        await Git(root, "switch", "topic");
        const string guide = "docs/guide.md";
        const string spacedGuide = "docs/guide with spaces.md";
        string page = Path.Combine(root, guide);
        string spacedPage = Path.Combine(root, spacedGuide);
        Directory.CreateDirectory(Path.GetDirectoryName(page)!);
        File.WriteAllText(page, "# Earlier page\n");
        File.WriteAllText(spacedPage, "# Earlier page with spaces\n");
        RecordWritten prior = Pin(root, op, guide);
        await CommitPaths(root, "Pin the topic's earlier page", guide, spacedGuide, prior.Path);
        string before = await Git(root, "rev-parse", "HEAD");
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, op, check: false);

        File.WriteAllText(page, "# Later page\n");
        await CommitPaths(root, "Edit the page separately", guide);
        RecordWritten later = Pin(root, op, guide);
        await CommitPaths(root, "Pin the edited page separately", later.Path);
        // The synthetic newer record uses a filename that today's pin command does not create.
        // The return still has to treat the decoded name as one repository-relative path.
        File.WriteAllText(spacedPage, "# Later page with spaces\n");
        string spacedPin = Path.Combine(root, Path.GetDirectoryName(later.Path)!, "fixture-spaced-page.json");
        File.WriteAllText(spacedPin, File.ReadAllText(Path.Combine(root, later.Path))
            .Replace(guide, spacedGuide, StringComparison.Ordinal));
        await Commit(root, "Commit the upgrade after the page revision");
        string upgradeCommit = await Git(root, "rev-parse", "HEAD");

        await Git(root, "switch", "main");
        await Git(root, "merge", "--no-ff", "--no-edit", "topic");
        string merged = await Git(root, "rev-parse", "HEAD");
        File.WriteAllText(Path.Combine(root, notes), "Staged.");
        await Git(root, "add", "--", notes);
        File.WriteAllText(Path.Combine(root, notes), "Working.");

        string siblingTip = await Git(root, "rev-parse", "HEAD^1");
        string siblingFork = await Git(root, "merge-base", before, siblingTip);
        await commands.Follow(applied, upgradeCommit: upgradeCommit);
        ProcessResult recovered = await RunPrintedSiblingRecovery(commands, applied, siblingTip, siblingFork);
        Assert.True(recovered.ExitCode == 0, recovered.Error + recovered.Output);

        string saved = "vericairn-after-upgrade-" + applied.RestorePoint!.Id;
        Assert.Equal(before, applied.RestorePoint.Commit);
        Assert.Equal(merged, await Git(root, "rev-parse", "HEAD^"));
        Assert.Equal("# Earlier page\n", File.ReadAllText(page));
        Assert.Equal("# Earlier page with spaces\n", File.ReadAllText(spacedPage));
        Assert.Equal(later.Id, await ReadRecord(root, saved, later.Path));
        Assert.Equal(sibling.Id, await ReadRecord(root, saved, sibling.Path));
        Assert.Equal("Staged.", await Git(root, "show", ":" + notes));
        Assert.Equal("Staged.", await Git(root, "show", saved + "^2:" + notes));
        Assert.Equal("Working.", File.ReadAllText(Path.Combine(root, notes)));
        Assert.False(File.Exists(Path.Combine(root, later.Path)));
        Assert.False(File.Exists(spacedPin));
        Assert.True(File.Exists(Path.Combine(root, sibling.Path)));

        using IDisposable earlierReader = RecordFormats.ReadThrough(2);
        using EstateService returned = EstateService.Open(root);
        EstateModel model = returned.Session.Load();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        Assert.Contains(prior.Id, model.ById.Keys);
        Assert.Contains(sibling.Id, model.ById.Keys);
        Assert.DoesNotContain(later.Id, model.ById.Keys);
        Write(returned, op, "After the merged return");
    }

    [Fact]
    public async Task RepositoryReturnBringsBackOneCompatibleRecordWithItsGeneratedPage()
    {
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        string op = estate.OperatorId;
        ReturnShell commands = await InitRepository(root);
        using (EstateService earlier = EstateService.Open(root))
        {
            JsonObject register = CompanionReadTests.Declaration();
            register["pathPattern"] = "docs/registers/work/{month}/{date}-{slug}-{id}.md";
            register["generator"]!["id"] = "vericairn.records/work-orders";
            register["title"] = "Recorded work";
            WriteOutcome declared = earlier.NewRecord(new("living-document", op, PolicyFixture.Element(register)));
            Assert.True(declared.Ok, declared.Problem?.Message);
        }
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, op, check: false);
        RecordWritten wanted, other;
        using (EstateService upgraded = EstateService.Open(root))
        {
            wanted = WriteWorkOrder(upgraded, op, "TASK-1");
            other = WriteWorkOrder(upgraded, op, "TASK-2");
        }
        string GeneratedPage(RecordWritten record) => Path.GetRelativePath(root, Assert.Single(
            Directory.GetFiles(Path.Combine(root, "docs", "registers", "work"), $"*-{record.Id}.md", SearchOption.AllDirectories)))
            .Replace(Path.DirectorySeparatorChar, '/');
        string wantedPage = GeneratedPage(wanted);
        string otherPage = GeneratedPage(other);
        byte[] pageBefore = File.ReadAllBytes(Path.Combine(root, wantedPage));

        await commands.Follow(applied, wantedRecord: wanted.Path, wantedPage: wantedPage);

        Assert.Equal(pageBefore, File.ReadAllBytes(Path.Combine(root, wantedPage)));
        Assert.False(File.Exists(Path.Combine(root, otherPage)));
        using EstateService returned = EstateService.Open(root);
        EstateModel model = returned.Session.Load();
        Assert.Contains(wanted.Id, model.ById.Keys);
        Assert.DoesNotContain(other.Id, model.ById.Keys);
        Assert.DoesNotContain(EstateChecks.Run(model), finding => finding.Severity == Severity.Error);
        WriteWorkOrder(returned, op, "TASK-3");
    }

    [Theory]
    [InlineData("before")]
    [InlineData("at")]
    [InlineData("after")]
    [InlineData("none")]
    public async Task RepositoryRecoveryRestoresMissingSiblingRecordsAndNamesTheOnesLeftSaved(string forkTiming)
    {
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        string op = estate.OperatorId;
        ReturnShell commands = await InitRepository(root);
        using (EstateService earlier = EstateService.Open(root))
        {
            JsonObject register = CompanionReadTests.Declaration();
            register["pathPattern"] = "docs/registers/work/{month}/{date}-{slug}-{id}.md";
            register["generator"]!["id"] = "vericairn.records/work-orders";
            register["title"] = "Recorded work";
            WriteOutcome declared = earlier.NewRecord(new("living-document", op, PolicyFixture.Element(register)));
            Assert.True(declared.Ok, declared.Problem?.Message);
        }
        await Commit(root, "Common estate");
        string fork = await Git(root, "rev-parse", "HEAD");
        const string notes = "docs/notes.txt";
        if (forkTiming == "before")
        {
            Directory.CreateDirectory(Path.Combine(root, "docs"));
            File.WriteAllText(Path.Combine(root, notes), "Written before the restore point.");
            await CommitPaths(root, "An edit before the upgrade", notes);
        }
        string before = await Git(root, "rev-parse", "HEAD");
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, op, check: false);
        Assert.Equal(before, applied.RestorePoint!.Commit);
        if (forkTiming == "after")
        {
            Directory.CreateDirectory(Path.Combine(root, "docs"));
            File.WriteAllText(Path.Combine(root, notes), "Written after the restore point.");
            await CommitPaths(root, "An edit after the restore point", notes);
            fork = await Git(root, "rev-parse", "HEAD");
        }
        await Commit(root, "Commit the upgrade");
        RecordWritten later;
        using (EstateService upgraded = EstateService.Open(root))
            later = Write(upgraded, op, "Leave this later record saved");
        await CommitPaths(root, "Commit a later record on main", later.Path);

        RecordWritten? sibling = null;
        string? page = null;
        byte[]? pageBytes = null;
        string tip = string.Empty;
        if (forkTiming != "none")
        {
            await Git(root, "switch", "-c", "sibling", fork);
            using (EstateService earlier = EstateService.Open(root))
                sibling = WriteWorkOrder(earlier, op, "TASK-1");
            page = Path.GetRelativePath(root, Assert.Single(
                Directory.GetFiles(Path.Combine(root, "docs", "registers", "work"), $"*-{sibling.Id}.md", SearchOption.AllDirectories)))
                .Replace(Path.DirectorySeparatorChar, '/');
            pageBytes = File.ReadAllBytes(Path.Combine(root, page));
            await CommitPaths(root, "Commit a compatible record and its generated page", sibling.Path, page);
            tip = await Git(root, "rev-parse", "HEAD");
            await Git(root, "switch", "main");
            await Git(root, "merge", "--no-ff", "--no-edit", "sibling");
        }
        await commands.Follow(applied);
        if (sibling is not null)
        {
            Assert.False(File.Exists(Path.Combine(root, sibling.Path)));
            Assert.False(File.Exists(Path.Combine(root, page!)));
        }

        ProcessResult recovery = await RunPrintedSiblingRecovery(commands, applied, tip, fork);

        Assert.True(recovery.ExitCode == 0, recovery.Error + recovery.Output);
        if (sibling is not null)
        {
            Assert.True(File.Exists(Path.Combine(root, sibling.Path)), recovery.Output);
            Assert.Equal(pageBytes, File.ReadAllBytes(Path.Combine(root, page!)));
        }
        Assert.Contains(later.Path, recovery.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(root, later.Path)));
        string saved = "vericairn-after-upgrade-" + applied.RestorePoint.Id;
        Assert.Equal(later.Id, await ReadRecord(root, saved, later.Path));

        using IDisposable earlierReader = RecordFormats.ReadThrough(3);
        using EstateService returned = EstateService.Open(root);
        EstateModel model = returned.Session.Load();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        Assert.DoesNotContain(EstateChecks.Run(model), finding => finding.Severity == Severity.Error);
        if (sibling is not null)
        {
            Assert.Contains(sibling.Id, model.ById.Keys);
            await CommitPaths(root, "Recover the earlier release's record after its check", sibling.Path, page!);
        }
        Write(returned, op, "After recovery");
    }
}
