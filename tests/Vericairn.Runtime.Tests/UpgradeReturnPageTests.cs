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

/// <summary>FIX-252: a page that stays on a saved branch is named with the command that brings it back.</summary>
[Collection("upgrade")]
public sealed class UpgradeReturnPageTests
{
    [Theory]
    [InlineData("docs/side.md", false)]
    [InlineData("docs/a writer's page.md", false)]
    [InlineData("docs/side.md", true)]
    public async Task ThePageOfARecoveredRevisionIsNamedWithTheCommandThatBringsItBack(string page, bool revisedBeforeTheUpgrade)
    {
        OnWindowsRunOnly(revisedBeforeTheUpgrade);
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        string root = estate.Root;
        string op = estate.OperatorId;
        ReturnShell commands = await InitRepository(root);
        const string never = "docs/ordinary.md";
        estate.WriteFile(never, "Ordinary.");
        if (revisedBeforeTheUpgrade)
        {
            estate.WriteFile(page, "# The page before the upgrade");
            Pin(root, op, page);
        }
        await Commit(root, "Before upgrade");
        string fork = await Git(root, "rev-parse", "HEAD");
        UpgradeReturn applied = UpgradeReturnInstructionsTests.Upgrade(root, op, check: false);
        await Commit(root, "Commit the upgrade");
        await Git(root, "switch", "-q", "-c", "sibling", fork);
        // The product pins no name with an apostrophe. The printed command still has to quote one.
        bool fixtureName = page.Contains('\'', StringComparison.Ordinal);
        const string ordinary = "docs/side.md";
        if (fixtureName) estate.WriteFile(ordinary, "# The sibling's page");
        estate.WriteFile(page, "# The sibling's page");
        RecordWritten revision = Pin(root, op, fixtureName ? ordinary : page);
        string record = Path.Combine(root, revision.Path);
        if (fixtureName) File.WriteAllText(record, File.ReadAllText(record).Replace(ordinary, page, StringComparison.Ordinal));
        await Commit(root, "Commit a page and its revision");
        string tip = await Git(root, "rev-parse", "HEAD");
        await Git(root, "switch", "-q", "main");
        await Git(root, "merge", "-q", "--no-ff", "--no-edit", "sibling");
        estate.WriteFile(never, "An ordinary edit.");
        await commands.Follow(applied);

        ProcessResult recovered = await RunPrintedSiblingRecovery(commands, applied, tip, fork);

        Assert.True(recovered.ExitCode == 0, recovered.Error + recovered.Output);
        Assert.True(File.Exists(Path.Combine(root, revision.Path)));
        string saved = "vericairn-after-upgrade-" + applied.RestorePoint!.Id;
        Assert.Equal(1, Occurrences(recovered, $"Left on {saved}. To bring back the page {page}, copy aside any version of it that you want to keep, then run:"));
        Assert.Equal(1, Occurrences(recovered, "Left on " + saved + ". To bring back the page "));
        Assert.DoesNotContain(never, recovered.Output, StringComparison.Ordinal);
        if (!fixtureName)
        {
            using EstateService returned = EstateService.Open(root);
            Assert.Contains(EstateChecks.Run(returned.Session.Load()), finding => finding.Severity == Severity.Error);
        }

        string command = Assert.Single(recovered.Output.Split('\n').Select(line => line.Trim()),
            line => line.StartsWith("git -C ", StringComparison.Ordinal));
        ProcessResult back = await commands.RunCommands("page", [command], string.Empty);
        Assert.True(back.ExitCode == 0, back.Error + back.Output);
        Assert.Equal("# The sibling's page", File.ReadAllText(Path.Combine(root, page)));
        if (!fixtureName)
        {
            using EstateService complete = EstateService.Open(root);
            Assert.DoesNotContain(EstateChecks.Run(complete.Session.Load()), finding => finding.Severity == Severity.Error);
        }
    }
}
