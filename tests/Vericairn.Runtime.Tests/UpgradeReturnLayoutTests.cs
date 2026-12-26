// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using static Vericairn.Runtime.Tests.UpgradeReturnFixture;

namespace Vericairn.Runtime.Tests;

/// <summary>FIX-252: an estate in a linked worktree, in a submodule or beside a separate Git folder follows the printed return too.</summary>
[Collection("upgrade")]
public sealed class UpgradeReturnLayoutTests
{
    [Theory]
    [InlineData("linked worktree", false)]
    [InlineData("submodule", false)]
    [InlineData("separate Git folder", false)]
    [InlineData("linked worktree", true)]
    public async Task TheReturnAndTheRecoveryWorkWhereTheGitFolderIsElsewhere(string layout, bool nested)
    {
        OnWindowsRunOnly(nested);
        using var estate = new TestEstate(recordFormat: 3);
        using var place = new TestEstate();
        estate.AdmitFileSigner();
        string op = estate.OperatorId;
        string root = estate.Root;
        if (nested)
        {
            root = Path.Combine(estate.Root, "a project", "the estate");
            Directory.CreateDirectory(root);
            foreach (string directory in new[] { "estate", "records" })
                Directory.Move(Path.Combine(estate.Root, directory), Path.Combine(root, directory));
        }
        await InitRepository(estate.Root, root);
        await Commit(estate.Root, "Before upgrade");
        string checkout = await LinkedCheckout(estate.Root, place.Root, layout);
        await KeepObjects(checkout);
        root = nested ? Path.Combine(checkout, "a project", "the estate") : checkout;
        Assert.True(File.Exists(Path.Combine(checkout, ".git")));
        var commands = new ReturnShell(Path.Combine(place.Root, "tools"), root);
        string before = await Git(checkout, "rev-parse", "HEAD");
        byte[] manifest = File.ReadAllBytes(Path.Combine(root, EstateLayout.ManifestPath));

        UpgradeReturn preview = UpgradeReturnFixture.Upgrade(root, op, check: true);
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, op, check: false);
        Assert.Equal(preview.Steps, applied.Steps);
        Assert.Equal(before, applied.RestorePoint!.Commit);
        Assert.False(applied.RestorePoint.Clean);
        RecordWritten later = WriteOne(root, op, "Written after the upgrade");
        await Commit(checkout, "Commit the upgrade");
        string upgraded = await Git(checkout, "rev-parse", "HEAD");
        await commands.Follow(applied);

        Assert.Equal(manifest, File.ReadAllBytes(Path.Combine(root, EstateLayout.ManifestPath)));
        Assert.Equal(upgraded, await Git(checkout, "rev-parse", "HEAD^"));
        ProcessResult list = await RunPrintedSiblingRecovery(commands, applied, string.Empty, string.Empty);
        // The checkout in which the steps run is not another one, whatever Git calls it.
        Assert.Equal(layout == "linked worktree" ? 1 : 0, Occurrences(list, "Another worktree"));
        await RecoverListed(commands, applied, list, later, "vericairn-after-upgrade-" + applied.RestorePoint.Id);
        using (EstateService returned = EstateService.Open(root))
        {
            EstateModel model = returned.Session.Load();
            Assert.Contains(later.Id, model.ById.Keys);
            Assert.DoesNotContain(EstateChecks.Run(model), finding => finding.Severity == Severity.Error);
            Write(returned, op, "Written after the return");
        }
        await Commit(checkout, "Work with the earlier release");
        string head = await Git(checkout, "rev-parse", "HEAD");
        ProcessResult repeated = await commands.RunReturn(applied);
        Assert.Equal(0, repeated.ExitCode);
        Assert.Contains("Already returned.", repeated.Output, StringComparison.Ordinal);
        Assert.Equal(head, await Git(checkout, "rev-parse", "HEAD"));
    }

    // A checkout of the repository's main commit whose .git is a file.
    internal static async Task<string> LinkedCheckout(string repository, string place, string layout)
    {
        string checkout = Path.Combine(place, "a checkout");
        if (layout == "linked worktree")
        {
            await Git(repository, "worktree", "add", "-q", "-b", "work", checkout);
            return checkout;
        }
        // Git copies through a file address. A plain path would share its objects with the source through hard links.
        string source = new Uri(repository).AbsoluteUri;
        if (layout == "separate Git folder")
        {
            await Git(place, "clone", "-q", "--separate-git-dir=" + Path.Combine(place, "git data"), source, checkout);
            return checkout;
        }

        string project = Path.Combine(place, "a project");
        Directory.CreateDirectory(project);
        await Git(project, "init", "-q", "-b", "main");
        await Git(project, "-c", "protocol.file.allow=always", "submodule", "add", "-q", source, "the estate");
        await Git(project, "commit", "-q", "-m", "Add the estate as a submodule");
        return Path.Combine(project, "the estate");
    }
}
