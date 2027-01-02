// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Upgrade;
using static Vericairn.Runtime.Tests.UpgradeReturnFixture;

namespace Vericairn.Runtime.Tests;

/// <summary>FIX-252: the printed instructions quote their paths, run in the named folder, and leave or refuse what they cannot return.</summary>
[Collection("upgrade")]
public sealed class UpgradeReturnInstructionsTests
{
    [Theory]
    [InlineData("C:\\Estate's files", "'C:\\Estate''s files'")]
    [InlineData("C:\\Estate\u2018s files", "'C:\\Estate\u2018\u2018s files'")]
    [InlineData("C:\\Estate\u2019s files", "'C:\\Estate\u2019\u2019s files'")]
    [InlineData("C:\\Estate\u201As files", "'C:\\Estate\u201A\u201As files'")]
    [InlineData("C:\\Estate\u201Bs files", "'C:\\Estate\u201B\u201Bs files'")]
    public void ReturnPathsEscapeEveryPowerShellSingleQuote(string path, string expected)
    {
        Assert.Equal(expected, EstateService.ReturnQuote(path, windows: true));
    }

    [Fact]
    public async Task RepositoryReturnPrintsItsOwnFailFastSettingInEachScript()
    {
        using var estate = new TestEstate(recordFormat: 2);
        estate.AdmitFileSigner();
        await InitRepository(estate.Root);
        await Commit(estate.Root, "Before upgrade");
        UpgradeReturn preview = UpgradeReturnFixture.Upgrade(estate.Root, estate.OperatorId, check: true);
        var setup = preview.Steps.Where(step => step.StartsWith("Stop the runtime", StringComparison.Ordinal)
            || step.StartsWith("Optional recovery.", StringComparison.Ordinal));
        string setting = OperatingSystem.IsWindows() ? "$ErrorActionPreference = 'Stop'" : "set -e";
        Assert.Equal(3, setup.Count());
        foreach (string step in setup)
            Assert.Contains(step.Split('\n'), line => line.Trim() == setting);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrintedPowerShellQuotesGitFunctionPathSeparators(bool nested)
    {
        using var estate = new TestEstate(recordFormat: 2);
        string repository = estate.Root;
        string root = nested ? Path.Combine(repository, "a project", "the estate") : repository;
        if (nested)
        {
            Directory.CreateDirectory(root);
            foreach (string directory in new[] { "estate", "records" })
                Directory.Move(Path.Combine(repository, directory), Path.Combine(root, directory));
        }
        await InitRepository(repository, root);
        await Commit(repository, "Before upgrade");
        string commit = await Git(repository, "rev-parse", "HEAD");
        using EstateService service = EstateService.OpenForUpgrade(root);
        var readability = new UpgradeReadability("previous build", UpgradeReadability.Readable, []);
        UpgradeReturn printed = service.ReturnOf(readability, commit, repositoryClean: true, [], windows: true);

        string[] recovery = printed.Steps.Where(step => step.StartsWith("Optional recovery.", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, recovery.Length);
        string returnScript = string.Join('\n', printed.Steps.Except(recovery));
        Assert.Contains("function G {", returnScript, StringComparison.Ordinal);
        Assert.Contains("function G {", recovery[1], StringComparison.Ordinal);
        Assert.Contains("git -C " + EstateService.ReturnQuote(root, windows: true), returnScript, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?m)(?:^|[ \t(])G[ \t]+[^\r\n]*[ \t]--(?=[ \t]|$)", string.Join('\n', printed.Steps));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepositoryReturnAndRecoveryUseThePrintedEstateFolder(bool nested)
    {
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string repository = estate.Root;
        string root = nested ? Path.Combine(repository, "a project", "the estate") : repository;
        if (nested)
        {
            Directory.CreateDirectory(root);
            foreach (string directory in new[] { "estate", "records" })
                Directory.Move(Path.Combine(repository, directory), Path.Combine(root, directory));
        }
        ReturnShell commands = await InitRepository(repository, root);
        // An enclosing project can have its own directories of the same name.
        if (nested) estate.WriteFile("records/ordinary.txt", "Project file.");
        const string page = "docs/guide.md";
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        File.WriteAllText(Path.Combine(root, page), "Earlier page.");
        Pin(root, estate.OperatorId, page);
        await Commit(repository, "Before upgrade");

        byte[] manifest = File.ReadAllBytes(Path.Combine(root, EstateLayout.ManifestPath));
        UpgradeReturn preview = UpgradeReturnFixture.Upgrade(root, estate.OperatorId, check: true);
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, estate.OperatorId, check: false);
        Assert.Equal(preview.Steps, applied.Steps);
        File.WriteAllText(Path.Combine(root, page), "Changed after upgrade.");
        Pin(root, estate.OperatorId, page);
        RecordWritten later;
        using (EstateService upgraded = EstateService.Open(root))
            later = Write(upgraded, estate.OperatorId, "Retain this newer record");
        await Commit(repository, "Upgrade commit");

        await commands.Follow(applied, wantedRecord: later.Path);
        Assert.Equal("Earlier page.", File.ReadAllText(Path.Combine(root, page)));
        string saved = "vericairn-after-upgrade-" + applied.RestorePoint!.Id;
        string prefix = nested ? "a project/the estate/" : string.Empty;
        Assert.Equal(later.Id, await ReadRecord(repository, saved, prefix + later.Path));
        if (nested) Assert.Equal("Project file.", File.ReadAllText(Path.Combine(repository, "records", "ordinary.txt")));

        RecordWritten written;
        using (EstateService earlier = EstateService.Open(root))
        {
            Assert.Equal(manifest, File.ReadAllBytes(Path.Combine(root, EstateLayout.ManifestPath)));
            Assert.DoesNotContain(EstateChecks.Run(earlier.Session.Load()), finding => finding.Severity == Severity.Error);
            written = Write(earlier, estate.OperatorId, "Written after the return");
        }
        await CommitPaths(root, "Write with the earlier release", written.Path);
        string head = await Git(repository, "rev-parse", "HEAD");
        ProcessResult repeated = await commands.RunReturn(applied);
        Assert.Equal(0, repeated.ExitCode);
        Assert.Contains("Already returned.", repeated.Output, StringComparison.Ordinal);
        Assert.Equal(head, await Git(repository, "rev-parse", "HEAD"));
        Assert.Equal(written.Id, await ReadRecord(repository, head, prefix + written.Path));
    }

    [Theory]
    [InlineData("unowned register file")]
    [InlineData("descendant of named page")]
    public async Task RepositoryReturnLeavesOrdinaryFilesInBothIndexAndWorkingTree(string kind)
    {
        using var estate = new TestEstate(recordFormat: 2);
        estate.AdmitFileSigner();
        string root = estate.Root;
        ReturnShell commands = await InitRepository(root);
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, estate.OperatorId, check: false);
        const string page = "docs/pinned.md";
        string ordinary = kind == "unowned register file" ? "docs/registers/work/editor notes.txt" : page + "/editor notes.txt";
        if (kind == "descendant of named page")
        {
            estate.WriteFile(page, "# A page written after the upgrade");
            Pin(root, estate.OperatorId, page);
            File.Delete(Path.Combine(root, page));
        }
        estate.WriteFile(ordinary, "Committed ordinary work.");
        await Commit(root, "Commit the upgrade and ordinary work");
        estate.WriteFile(ordinary, "Staged ordinary work.");
        await Git(root, "add", "--", ordinary);
        estate.WriteFile(ordinary, "Working ordinary edit.");

        await commands.Follow(applied);

        Assert.Equal("Committed ordinary work.", await Git(root, "show", "HEAD:" + ordinary));
        Assert.Equal("Staged ordinary work.", await Git(root, "show", ":" + ordinary));
        Assert.Equal("Working ordinary edit.", File.ReadAllText(Path.Combine(root, ordinary)));
    }

    [Theory]
    [InlineData("working directory")]
    [InlineData("empty directory")]
    [InlineData("working file")]
    public async Task RepositoryReturnNamesBothSidesOfAFileDirectoryCollisionBeforeSavingOrStaging(string collision)
    {
        using var estate = new TestEstate(recordFormat: 2);
        estate.AdmitFileSigner();
        string root = estate.Root;
        ReturnShell commands = await InitRepository(root);
        const string directory = "docs/pinned.md";
        const string child = directory + "/guide.md";
        string originalFile = collision == "working file" ? child : directory;
        estate.WriteFile(originalFile, "Earlier file.");
        Pin(root, estate.OperatorId, originalFile);
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, estate.OperatorId, check: false);
        await Commit(root, "Commit the upgrade");
        File.Delete(Path.Combine(root, originalFile));
        if (collision == "working file") Directory.Delete(Path.Combine(root, directory));
        if (collision == "empty directory") Directory.CreateDirectory(Path.Combine(root, directory));
        else estate.WriteFile(collision == "working file" ? directory : child, "Ordinary working version.");

        string head = await Git(root, "rev-parse", "HEAD");
        byte[] index = File.ReadAllBytes(Path.Combine(root, ".git", "index"));
        string status = await Git(root, "status", "--porcelain", "--untracked-files=all");
        ProcessResult refused = await commands.RunReturn(applied);

        Assert.NotEqual(0, refused.ExitCode);
        AssertRefusalNames(originalFile, refused);
        if (collision != "empty directory")
            AssertRefusalNames(child, refused);
        Assert.Contains("directory", refused.Output + refused.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(head, await Git(root, "rev-parse", "HEAD"));
        Assert.Empty(await Git(root, "branch", "--list", "vericairn-after-upgrade-*"));
        Assert.Equal(index, File.ReadAllBytes(Path.Combine(root, ".git", "index")));
        Assert.Equal(status, await Git(root, "status", "--porcelain", "--untracked-files=all"));
    }

    [Theory]
    [InlineData("../outside.md")]
    [InlineData("""docs/..\u002f..\u002foutside.md""")]
    public async Task RepositoryReturnRefusesUnsafeOrUnrepresentableRevisionPathsBeforeChangingTheEstate(string recordPath)
    {
        using var estate = new TestEstate(recordFormat: 2);
        estate.AdmitFileSigner();
        string root = estate.Root;
        string op = estate.OperatorId;
        ReturnShell commands = await InitRepository(root);
        const string guide = "docs/guide.md";
        string page = Path.Combine(root, guide);
        Directory.CreateDirectory(Path.GetDirectoryName(page)!);
        File.WriteAllText(page, "# Earlier page\n");
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, op, check: false);
        File.WriteAllText(page, "# Later page\n");
        RecordWritten pinned = Pin(root, op, guide);
        string record = Path.Combine(root, pinned.Path);
        string contents = File.ReadAllText(record);
        Assert.Contains(guide, contents, StringComparison.Ordinal);
        File.WriteAllText(record, contents.Replace(guide, recordPath, StringComparison.Ordinal));

        string head = await Git(root, "rev-parse", "HEAD");
        string index = await Git(root, "ls-files", "--stage");
        byte[] manifest = File.ReadAllBytes(Path.Combine(root, EstateLayout.ManifestPath));
        ProcessResult refused = await commands.RunReturn(applied);

        Assert.NotEqual(0, refused.ExitCode);
        string printedPath = OperatingSystem.IsWindows() && recordPath.Contains('\\')
            ? JsonSerializer.Deserialize<string>("\"" + recordPath + "\"")!
            : recordPath;
        AssertRefusalNames(printedPath, refused);
        Assert.Empty(await Git(root, "branch", "--list", "vericairn-after-upgrade-*"));
        Assert.Equal(head, await Git(root, "rev-parse", "HEAD"));
        Assert.Equal(index, await Git(root, "ls-files", "--stage"));
        Assert.Equal(manifest, File.ReadAllBytes(Path.Combine(root, EstateLayout.ManifestPath)));
        Assert.Equal("# Later page\n", File.ReadAllText(page));
        Assert.True(File.Exists(record));
    }
}
