// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using static Vericairn.Runtime.Tests.UpgradeReturnFixture;

namespace Vericairn.Runtime.Tests;

/// <summary>FIX-252: the printed steps give the same result whatever Git settings and attributes the person has at home.</summary>
[Collection("upgrade")]
public sealed class UpgradeReturnSettingsTests
{
    // Every setting that the steps turn off, turned on. Only the last two change no result by themselves.
    private static readonly string[] TurnedOff =
    [
        "submodule.recurse=true", "grep.lineNumber=true", "grep.column=true", "grep.fullName=true", "grep.patternType=fixed", "color.ui=always",
        "color.grep=always", "log.showSignature=true", "diff.orderFile=MISSING", "core.hooksPath=HOOKS", "core.safecrlf=true",
        "i18n.commitEncoding=UTF-16", "i18n.logOutputEncoding=UTF-16", "core.fsmonitor=MISSING", "core.quotePath=true",
    ];

    public static TheoryData<string> Homes() =>
    [
        "the settings that failed", "every setting that the steps turn off", "variables",
        "attributes: *.json -diff", "attributes: *.json binary", "attributes: *.md -diff",
        .. TurnedOff[..^2],
    ];

    [Theory]
    [MemberData(nameof(Homes))]
    public async Task TheReturnAndTheListGiveTheSameResultWithThesePersonalSettings(string home)
    {
        OnWindowsRunOnly(home is "the settings that failed" or "every setting that the steps turn off" or "attributes: *.json -diff");
        using var estate = new TestEstate(recordFormat: 3);
        using var person = new TestEstate();
        estate.AdmitFileSigner();
        string repository = estate.Root;
        string op = estate.OperatorId;
        // An estate in a project's subfolder, because some settings change which folder a printed name starts from.
        string root = Path.Combine(repository, "a project", "the estate");
        Directory.CreateDirectory(root);
        foreach (string directory in new[] { "estate", "records" })
            Directory.Move(Path.Combine(repository, directory), Path.Combine(root, directory));
        ReturnShell commands = await InitRepository(repository, root);
        DeclareRegister(root, op);
        const string guide = "docs/guide.md";
        const string late = "docs/late.md";
        const string mixed = "estate/mixed.txt";
        void Put(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, path))!);
            File.WriteAllText(Path.Combine(root, path), text);
        }
        estate.WriteFile(".gitattributes", "*.txt text=auto\n");
        Put(guide, "# Before the upgrade");
        Pin(root, op, guide);
        await Commit(repository, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, op, check: false);
        Put(guide, "# After the upgrade");
        Pin(root, op, guide);
        Put(late, "# A later page");
        Pin(root, op, late);
        await Commit(repository, "Commit the upgrade");
        string fork = await Git(root, "rev-parse", "HEAD");
        await Git(root, "switch", "-q", "-c", "sibling");
        RecordWritten work;
        using (EstateService upgraded = EstateService.Open(root)) work = WriteWorkOrder(upgraded, op, "TASK-1");
        await Commit(repository, "Commit a record and its generated page");
        string tip = await Git(root, "rev-parse", "HEAD");
        await Git(root, "switch", "-q", "main");
        await Git(root, "merge", "-q", "--no-ff", "--no-edit", "sibling");
        RecordWritten deleted = WriteOne(root, op, "Deleted again");
        await CommitPaths(root, "Commit a record", deleted.Path);
        await Sign(root, person.Root);
        await Git(root, "rm", "-q", "--", deleted.Path);
        await Git(root, "commit", "-q", "-m", "Delete it again");
        Put(mixed, "Written on\r\nanother system.\r\n");
        await UsePersonalSettings(commands, person.Root, home);

        await commands.Follow(applied);

        Assert.Equal("# Before the upgrade", File.ReadAllText(Path.Combine(root, guide)));
        Assert.False(File.Exists(Path.Combine(root, late)));
        Assert.False(File.Exists(Path.Combine(root, mixed)));
        string[] GeneratedPage() => Directory.GetFiles(Path.Combine(root, "docs"), $"*-{work.Id}.md", SearchOption.AllDirectories);
        Assert.Empty(GeneratedPage());
        Assert.Empty(await Git(root, "status", "--porcelain"));
        string saved = "vericairn-after-upgrade-" + applied.RestorePoint!.Id;
        foreach (string path in new[] { guide, late, mixed, work.Path }) Assert.NotEmpty(await Git(root, "ls-tree", saved, "--", path));

        ProcessResult list = await RunPrintedSiblingRecovery(commands, applied, string.Empty, string.Empty);
        Assert.True(list.ExitCode == 0, list.Error + list.Output);
        Assert.Equal(1, Occurrences(list, $"Left on {saved}. To bring back the page {guide},"));
        Assert.Equal(1, Occurrences(list, $"Left on {saved}. To bring back the page {late},"));
        Assert.Equal(1, Occurrences(list, $"Left on {saved}. To recover by name: {work.Path}"));
        // A line that a setting adds would be named as one more record.
        Assert.Equal(1, Occurrences(list, "Left in commit"));
        Match named = Regex.Match(list.Output, @"Left in commit (?<commit>[0-9a-f]+)\. To recover by name: " + Regex.Escape(deleted.Path));
        Assert.True(named.Success, list.Output);
        ProcessResult recovered = await commands.RunOptional(applied, "one wanted record", named.Groups["commit"].Value, deleted.Path, string.Empty);
        Assert.True(recovered.ExitCode == 0, recovered.Error + recovered.Output);
        ProcessResult sibling = await RunPrintedSiblingRecovery(commands, applied, tip, fork);
        Assert.True(sibling.ExitCode == 0, sibling.Error + sibling.Output);
        Assert.Single(GeneratedPage());
        using (EstateService returned = EstateService.Open(root))
        {
            EstateModel model = returned.Session.Load();
            Assert.Contains(deleted.Id, model.ById.Keys);
            Assert.Contains(work.Id, model.ById.Keys);
            Assert.DoesNotContain(EstateChecks.Run(model), finding => finding.Severity == Severity.Error);
        }

        string head = await Git(root, "rev-parse", "HEAD");
        ProcessResult repeated = await commands.RunReturn(applied);
        Assert.Equal(0, repeated.ExitCode);
        Assert.Contains("Already returned.", repeated.Output, StringComparison.Ordinal);
        Assert.Equal(head, await Git(root, "rev-parse", "HEAD"));
    }

    [Fact]
    public async Task AFilterThatStoresTheRevisionRecordsInAnotherFormStopsTheReturnByName()
    {
        OnWindowsRunOnly(false);
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        ReturnShell commands = await InitRepository(root);
        // The simplest filter whose stored form shows no name, as that of an encryption filter does.
        await Git(root, "config", "filter.sealed.clean", "sed 's/^/sealed /'");
        await Git(root, "config", "filter.sealed.smudge", "sed 's/^sealed //'");
        estate.WriteFile(".gitattributes", "records/document-revision/** filter=sealed\n");
        const string guide = "docs/guide.md";
        estate.WriteFile(guide, "# Before the upgrade");
        RecordWritten revision = Pin(root, estate.OperatorId, guide);
        await Commit(root, "Before upgrade");
        string earlier = await Git(root, "rev-parse", "HEAD");
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, estate.OperatorId, check: false);
        estate.WriteFile(guide, "# After the upgrade");
        Pin(root, estate.OperatorId, guide);
        await Commit(root, "Commit the upgrade");
        string before = await Git(root, "for-each-ref") + await Git(root, "ls-files", "--stage");

        ProcessResult refused = await commands.RunReturn(applied);

        Assert.NotEqual(0, refused.ExitCode);
        AssertRefusalNames(revision.Path, refused);
        AssertRefusalNames("Nothing changed.", refused);
        AssertRefusalNames(earlier, refused);
        Assert.Equal(before, await Git(root, "for-each-ref") + await Git(root, "ls-files", "--stage"));
        Assert.Empty(await Git(root, "status", "--porcelain"));
        Assert.Equal("# After the upgrade", File.ReadAllText(Path.Combine(root, guide)));
    }

    [Fact]
    public async Task AFilterAddedAfterTheUpgradeThatCannotReadTheEarlierPagesIsLeftBehindAsTheGuideSays()
    {
        OnWindowsRunOnly(false);
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        ReturnShell commands = await InitRepository(root);
        const string guide = "docs/guide.md";
        estate.WriteFile(guide, "# Before the upgrade");
        Pin(root, estate.OperatorId, guide);
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, estate.OperatorId, check: false);
        estate.WriteFile(guide, "# After the upgrade");
        Pin(root, estate.OperatorId, guide);
        await Commit(root, "Commit the upgrade");
        await Git(root, "config", "filter.sealed.clean", "sed 's/^/sealed /'");
        await Git(root, "config", "filter.sealed.smudge", "exit 1");
        await Git(root, "config", "filter.sealed.required", "true");
        const string attributes = ".git/info/attributes";
        estate.WriteFile(attributes, "docs/*.md filter=sealed\n");

        ProcessResult stopped = await commands.RunReturn(applied);

        Assert.NotEqual(0, stopped.ExitCode);
        string saved = "vericairn-after-upgrade-" + applied.RestorePoint!.Id;
        Assert.Equal("sealed # After the upgrade", await Git(root, "show", saved + ":" + guide));
        File.Delete(Path.Combine(root, attributes));
        // Git had already taken the page away, so the steps name it once.
        ProcessResult named = await commands.RunReturn(applied);
        Assert.NotEqual(0, named.ExitCode);
        AssertRefusalNames("An unsaved version would be replaced: " + guide, named);
        await Git(root, "restore", "--source=" + saved, "--staged", "--worktree", "--", guide);
        await commands.Follow(applied);
        Assert.Equal("# Before the upgrade", File.ReadAllText(Path.Combine(root, guide)));
        Assert.Empty(await Git(root, "status", "--porcelain"));
    }

    [Theory]
    [InlineData("records/closed")]
    [InlineData("estate/closed")]
    public async Task AFolderThatCannotBeOpenedStopsTheReturnByName(string folder)
    {
        OnWindowsRunOnly(false);
        if (OperatingSystem.IsWindows()) return;
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        ReturnShell commands = await InitRepository(root);
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, estate.OperatorId, check: false);
        await Commit(root, "Commit the upgrade");
        estate.WriteFile(folder + "/inside.json", "{}");
        string closed = Path.Combine(root, folder);
        UnixFileMode open = File.GetUnixFileMode(closed);
        string before = await Git(root, "for-each-ref") + await Git(root, "ls-files", "--stage");
        try
        {
            File.SetUnixFileMode(closed, UnixFileMode.None);

            ProcessResult refused = await commands.RunReturn(applied);

            Assert.NotEqual(0, refused.ExitCode);
            AssertRefusalNames(closed, refused);
            AssertRefusalNames("cannot be opened", refused);
            Assert.Equal(before, await Git(root, "for-each-ref") + await Git(root, "ls-files", "--stage"));
        }
        finally
        {
            File.SetUnixFileMode(closed, open);
        }
        await commands.Follow(applied);
        Assert.False(Directory.Exists(closed));
        Assert.Equal("{}", await Git(root, "show", $"vericairn-after-upgrade-{applied.RestorePoint!.Id}:{folder}/inside.json"));
    }

    private static void DeclareRegister(string root, string op)
    {
        using EstateService service = EstateService.Open(root);
        JsonObject register = CompanionReadTests.Declaration();
        register["pathPattern"] = "docs/registers/work/{month}/{date}-{slug}-{id}.md";
        register["generator"]!["id"] = "vericairn.records/work-orders";
        register["title"] = "Recorded work";
        WriteOutcome declared = service.NewRecord(new("living-document", op, PolicyFixture.Element(register)));
        Assert.True(declared.Ok, declared.Problem?.Message);
    }

    // Gives the last commit a signature, which log.showSignature makes Git check and print.
    private static async Task Sign(string root, string scratch)
    {
        string[] commit = (await Git(root, "cat-file", "commit", "HEAD")).ReplaceLineEndings("\n").Split("\n\n", 2);
        string file = Path.Combine(scratch, "signed commit");
        File.WriteAllText(file, commit[0] + "\ngpgsig -----BEGIN PGP SIGNATURE-----\n \n iQ==\n -----END PGP SIGNATURE-----\n\n" + commit[1] + "\n");
        await Git(root, "update-ref", "HEAD", await Git(root, "hash-object", "-t", "commit", "-w", "--no-filters", file));
    }

    private static async Task UsePersonalSettings(ReturnShell commands, string person, string home)
    {
        if (home == "variables")
        {
            commands.Variables["GREP_OPTIONS"] = "--color=always";
            commands.Variables["GIT_GLOB_PATHSPECS"] = "1";
            return;
        }
        const string given = "attributes: ";
        string attributes = Path.Combine(person, "personal attributes");
        if (home.StartsWith(given, StringComparison.Ordinal)) File.WriteAllText(attributes, home[given.Length..] + "\n");
        string[] settings = home switch
        {
            _ when File.Exists(attributes) => ["core.attributesFile=" + attributes],
            "the settings that failed" => ["submodule.recurse=true", "grep.lineNumber=true", "grep.column=true", "color.ui=always", "color.grep=always",
                "log.showSignature=true"],
            "every setting that the steps turn off" => TurnedOff,
            _ => [home],
        };
        string hooks = Path.Combine(person, "hooks");
        Directory.CreateDirectory(hooks);
        ReturnShell.WriteExecutable(Path.Combine(hooks, "post-checkout"), "#!/bin/sh\necho 'A tool of the person is missing.' >&2\nexit 2\n");
        string configuration = Path.Combine(person, "personal settings");
        foreach (string setting in settings)
        {
            string[] parts = setting.Split('=', 2);
            string value = parts[1] == "HOOKS" ? hooks : parts[1] == "MISSING" ? Path.Combine(person, "no such file") : parts[1];
            await Git(person, "config", "--file", configuration, parts[0], value);
        }
        if (settings.Contains("log.showSignature=true") && !OperatingSystem.IsWindows())
        {
            string program = Path.Combine(person, "gpg");
            ReturnShell.WriteExecutable(program, "#!/bin/sh\necho 'gpg: Good signature' >&2\nexit 0\n");
            await Git(person, "config", "--file", configuration, "gpg.program", program);
        }
        commands.Variables["GIT_CONFIG_GLOBAL"] = configuration;
    }
}
