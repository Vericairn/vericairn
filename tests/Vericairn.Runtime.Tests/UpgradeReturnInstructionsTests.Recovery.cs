// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed partial class UpgradeReturnInstructionsTests
{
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
        UpgradeReturn applied = Upgrade(root, op, check: false);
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

    internal static Task<ProcessResult> RunPrintedSiblingRecovery(ReturnShell commands, UpgradeReturn applied, string tip, string fork) =>
        tip.Length == 0
            ? commands.RunOptional(applied, "sibling branches", applied.RestorePoint!.Directory, string.Empty)
            : commands.RunOptional(applied, "sibling branches", applied.RestorePoint!.Directory, tip, fork);

    internal static RecordWritten WriteOne(string root, string op, string name)
    {
        using EstateService service = EstateService.Open(root);
        return Write(service, op, name);
    }

    internal static async Task RecoverListed(ReturnShell commands, UpgradeReturn applied, ProcessResult list, RecordWritten record, string branch)
    {
        Assert.Equal(1, Occurrences(list, record.Path));
        Assert.Equal(1, Occurrences(list, $"Left on {branch}. To recover by name: {record.Path}"));
        ProcessResult recovered = await commands.RunOptional(applied, "one wanted record", branch, record.Path, string.Empty);
        Assert.True(recovered.ExitCode == 0, recovered.Error + recovered.Output);
    }

    internal static int Occurrences(ProcessResult result, string text) =>
        result.Output.ReplaceLineEndings("\n").Split('\n').Count(line => line.Contains(text, StringComparison.Ordinal));
}
