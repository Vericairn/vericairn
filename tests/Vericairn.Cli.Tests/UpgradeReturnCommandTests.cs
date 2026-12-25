// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;
using Vericairn.Runtime.Upgrade;

namespace Vericairn.Cli.Tests;

/// <summary>FIX-145 through the command line: estate upgrade says whether the previous release reads the estate after it, and the way back.</summary>
[Collection("cli")]
public sealed class UpgradeReturnCommandTests
{
    private static readonly string[] GitSettings =
        ["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false"];

    [Fact]
    public void TheUpgradeNamesItsReadabilityItsRestorePointAndTheWayBack()
    {
        Assert.Equal(0, CliHarness.Run("estate", "upgrade", "--help").Code);
        Command upgrade = CliApp.Build(cancellationToken: TestContext.Current.CancellationToken).Subcommands.Single(c => c.Name == "estate").Subcommands.Single(c => c.Name == "upgrade");
        Assert.False(upgrade.Options.Single(o => o.Name == "--one-way").Required);

        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.3");
        f.Publish("0.9.4");
        using EstateService api = EstateService.Open(f.Estate.Root);
        CliHarness.Outcome check = CliHarness.RunWithApi(api, null, "--estate", f.Estate.Root, "estate", "upgrade", "--to", "0.9.4", "--check");
        Assert.Equal(0, check.Code);
        Assert.Contains("previous release: release 0.9.3 reads the estate after this upgrade", check.Out, StringComparison.Ordinal);
        Assert.Contains("restore point and way back:\n  1. Applying records a restore point before it writes anything", check.Out, StringComparison.Ordinal);

        CliHarness.Outcome applied = CliHarness.RunWithApi(api, null, "--estate", f.Estate.Root, "estate", "upgrade", "--to", "0.9.4", "--by", f.Estate.OperatorId);
        Assert.Equal(0, applied.Code);
        Assert.Matches(@"restore point [0-9A-Z]{26}: no repository commit; local state .+ \(sha256:[0-9a-f]{64}\)", applied.Out);
        Assert.Contains("way back to release 0.9.3:\n  1. Applying records a restore point before it writes anything", applied.Out, StringComparison.Ordinal);
        Assert.Contains("Run the previous release.", applied.Out, StringComparison.Ordinal);
        Assert.Contains(OperatingSystem.IsWindows() ? ".\\bootstrap.ps1 runtime start" : "./bootstrap runtime start", applied.Out, StringComparison.Ordinal);

        CliHarness.Outcome json = CliHarness.RunWithApi(api, null, "--estate", f.Estate.Root, "--json", "estate", "upgrade", "--to", "0.9.4", "--check");
        Assert.Equal("readable", json.Json.GetProperty("return").GetProperty("readability").GetString());
        Assert.False(json.Json.GetProperty("return").GetProperty("oneWay").GetBoolean());
    }

    [Fact]
    public void PreviewAndApplyPrintTheSameReturnCommands()
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.3");
        f.Publish("0.9.4");
        using EstateService api = EstateService.Open(f.Estate.Root);
        string[] command = ["--estate", f.Estate.Root, "estate", "upgrade", "--to", "0.9.4"];

        CliHarness.Outcome check = CliHarness.RunWithApi(api, null, [.. command, "--check"]);
        Assert.True(check.Code == 0, check.Err);
        CliHarness.Outcome applied = CliHarness.RunWithApi(api, null, [.. command, "--by", f.Estate.OperatorId]);
        Assert.True(applied.Code == 0, applied.Err);

        string[] commands = ReturnCommands(check.Out, "restore point and way back:");
        Assert.NotEmpty(commands);
        Assert.Equal(commands, ReturnCommands(applied.Out, "way back to release 0.9.3:"));

        static string[] ReturnCommands(string output, string heading) =>
            [.. output.Split('\n').SkipWhile(line => line != heading).Skip(1)
                .Where(line => line.StartsWith("    ", StringComparison.Ordinal))];
    }

    [Fact]
    public async Task ADirtyTreeIsNamedInThePreviewAndWarnedAboutBeforeTheUpgradeWrites()
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.3");
        f.Publish("0.9.4");
        string root = f.Estate.Root;
        await Git(root, "init", "-q", "-b", "main");
        await Git(root, "add", "-A");
        await Git(root, "commit", "-q", "-m", "Before the upgrade");
        File.WriteAllText(Path.Combine(root, "uncommitted notes.txt"), "Local work.");
        byte[] original = File.ReadAllBytes(f.ManifestPath);

        using EstateService api = EstateService.OpenForUpgrade(root);
        api.Providers = new();
        api.Providers.Register(new GitCommandAdapter());
        string[] command = ["--estate", root, "estate", "upgrade", "--to", "0.9.4"];

        CliHarness.Outcome preview = CliHarness.RunWithApi(api, null, [.. command, "--check"]);
        Assert.True(preview.Code == 0, preview.Err);
        Assert.Equal(original, File.ReadAllBytes(f.ManifestPath));

        const string warning = "The working tree has uncommitted changes.";
        using var diagnostics = new StringWriter { NewLine = "\n" };
        bool warnedBeforeWrite = false;
        EstateService.UpgradeStage = stage =>
        {
            if (stage == "staged")
                warnedBeforeWrite = diagnostics.ToString().Contains("warning: " + warning, StringComparison.Ordinal)
                    && File.ReadAllBytes(f.ManifestPath).AsSpan().SequenceEqual(original);
        };
        try
        {
            CliHarness.Outcome applied = CliHarness.RunWithApiAndErrorWriter(api, diagnostics, [.. command, "--by", f.Estate.OperatorId]);
            Assert.True(applied.Code == 0, applied.Err);
        }
        finally
        {
            EstateService.UpgradeStage = null;
        }

        Assert.True(warnedBeforeWrite, "The warning must already be visible before the upgrade writes the manifest.");
        Assert.Contains(warning, preview.Out, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("clean", "")]
    [InlineData("changed", " (with uncommitted changes)")]
    [InlineData("elsewhere", " (the working tree could not be checked)")]
    public async Task TheRestorePointLineSaysWhatWasSeenOfTheWorkingTree(string tree, string words)
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.3");
        f.Publish("0.9.4");
        using var place = new TestEstate();
        string root = f.Estate.Root;
        // A Git folder outside the estate is followed for the pin alone, so nothing says whether the tree is clean.
        string[] folder = tree == "elsewhere" ? ["--separate-git-dir=" + Path.Combine(place.Root, "git data")] : [];
        await Git(root, ["init", "-q", "-b", "main", .. folder]);
        await Git(root, "config", "maintenance.auto", "false");
        await Git(root, "add", "-A");
        await Git(root, "commit", "-q", "-m", "Before the upgrade");
        if (tree == "changed") File.WriteAllText(Path.Combine(root, "uncommitted notes.txt"), "Local work.");

        using EstateService api = EstateService.OpenForUpgrade(root);
        api.Providers = new();
        api.Providers.Register(new GitCommandAdapter());
        CliHarness.Outcome applied = CliHarness.RunWithApi(api, null, "--estate", root, "estate", "upgrade", "--to", "0.9.4", "--by", f.Estate.OperatorId);

        Assert.True(applied.Code == 0, applied.Err);
        Assert.Matches("restore point [0-9A-Z]{26}: commit [0-9a-f]{40}" + System.Text.RegularExpressions.Regex.Escape(words) + "; local state ", applied.Out);
    }

    [Theory]
    [InlineData("linked worktree", true)]
    [InlineData("submodule", true)]
    [InlineData("separate Git folder", true)]
    [InlineData("file over the read limit", true)]
    [InlineData("clean", false)]
    [InlineData("changed", false)]
    [InlineData("no repository", false)]
    public async Task ATreeThatCouldNotBeCheckedIsWarnedAboutBeforeTheUpgradeWrites(string tree, bool warns)
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.3");
        f.Publish("0.9.4");
        using var place = new TestEstate();
        string root = f.Estate.Root;
        if (tree != "no repository")
        {
            f.Estate.WriteFile("docs/ordinary.md", "Ordinary.");
            await Git(root, "init", "-q", "-b", "main");
            await Git(root, "config", "maintenance.auto", "false");
            await Git(root, "add", "-A");
            await Git(root, "commit", "-q", "-m", "Before the upgrade");
        }
        string checkout = Path.Combine(place.Root, "a checkout");
        // Git copies through a file address. A plain path would share its objects with the source through hard links.
        string source = new Uri(root).AbsoluteUri;
        switch (tree)
        {
            case "linked worktree":
                await Git(root, "worktree", "add", "-q", "-b", "work", checkout);
                root = checkout;
                break;
            case "submodule":
                Directory.CreateDirectory(checkout);
                await Git(checkout, "init", "-q", "-b", "main");
                await Git(checkout, "-c", "protocol.file.allow=always", "submodule", "add", "-q", source, "the estate");
                root = Path.Combine(checkout, "the estate");
                break;
            case "separate Git folder":
                await Git(place.Root, "clone", "-q", "--separate-git-dir=" + Path.Combine(place.Root, "git data"), source, checkout);
                root = checkout;
                break;
            case "file over the read limit":
                using (FileStream edit = File.OpenWrite(Path.Combine(root, "docs", "ordinary.md"))) edit.SetLength(64 * 1024 * 1024 + 1);
                break;
            case "changed":
                f.Estate.WriteFile("docs/ordinary.md", "Edited.");
                break;
        }

        const string warning = "The working tree could not be checked for uncommitted changes. The return keeps any such changes on the saved branch.";
        string manifest = Path.Combine(root, EstateLayout.ManifestPath);
        byte[] original = File.ReadAllBytes(manifest);
        using EstateService api = EstateService.OpenForUpgrade(root);
        api.Providers = new();
        api.Providers.Register(new GitCommandAdapter());
        string[] command = ["--estate", root, "estate", "upgrade", "--to", "0.9.4"];
        CliHarness.Outcome preview = CliHarness.RunWithApi(api, null, [.. command, "--check"]);
        Assert.True(preview.Code == 0, preview.Err);
        Assert.Equal(warns, preview.Out.Contains(warning, StringComparison.Ordinal));

        using var diagnostics = new StringWriter { NewLine = "\n" };
        string? beforeTheFirstWrite = null;
        EstateService.UpgradeStage = stage =>
        {
            if (stage == "restore-point" && File.ReadAllBytes(manifest).AsSpan().SequenceEqual(original)) beforeTheFirstWrite = diagnostics.ToString();
        };
        try
        {
            CliHarness.Outcome applied = CliHarness.RunWithApiAndErrorWriter(api, diagnostics, [.. command, "--by", f.Estate.OperatorId]);
            Assert.True(applied.Code == 0, applied.Err);
        }
        finally
        {
            EstateService.UpgradeStage = null;
        }

        Assert.NotNull(beforeTheFirstWrite);
        Assert.Equal(warns ? 1 : 0, beforeTheFirstWrite.Split('\n').Count(line => line == "warning: " + warning));
        Assert.Equal(tree == "changed", beforeTheFirstWrite.Contains("The working tree has uncommitted changes.", StringComparison.Ordinal));
        if (!warns) Assert.DoesNotContain(warning, diagnostics.ToString(), StringComparison.Ordinal);
    }

    private static async Task Git(string root, params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = root, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true,
        };
        RepositoryProgramProbe.Allowlist(start);
        foreach (string argument in GitSettings.Concat(arguments))
            start.ArgumentList.Add(argument);

        using Process process = Process.Start(start)!;
        CancellationToken token = TestContext.Current.CancellationToken;
        Task<string> error = process.StandardError.ReadToEndAsync(token);
        Task<string> output = process.StandardOutput.ReadToEndAsync(token);
        try
        {
            await process.WaitForExitAsync(token).WaitAsync(TestTiming.HangTimeout, token);
            await Task.WhenAll(error, output).WaitAsync(TestTiming.HangTimeout, token);
            Assert.True(process.ExitCode == 0, await error);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public void WithNoDaemonTheUpgradeOfARepositorySyncedEstateKeepsItsPopulatedLiveStore()
    {
        // FIX-174 (issue 440): the command line itself, with no daemon serving the estate, so it opens the estate for the upgrade
        // read-only (EstateService.OpenForUpgrade), as the published build did when the restore point left the live store out.
        using var f = new EstateLineFixture();
        string clone = OneWayEstate(f);
        string live = Path.Combine(clone, "live.db");
        IReadOnlyDictionary<string, long> before = RestorePointInspection.Rows(live);

        CliHarness.Outcome applied = CliHarness.Run("--estate", f.Estate.Root, "--json", "estate", "upgrade", "--to", "0.9.4", "--by", f.Estate.OperatorId, "--one-way");
        Assert.True(applied.Code == 0, applied.Err);
        JsonElement point = applied.Json.GetProperty("return").GetProperty("restorePoint");
        string[] files = [.. point.GetProperty("files").EnumerateArray().Select(file => file.GetString()!)];
        Assert.Equal(["live.db", "observers.json"], files);
        Assert.Equal(before, RestorePointInspection.Rows(Path.Combine(point.GetProperty("directory").GetString()!, "state", "live.db")));
        Assert.Equal("release 0.9.4", f.Estate.Load().Manifest!.Describe());
    }

    [Fact]
    public void WithNoDaemonAnExportThatFailsItsCheckRefusesTheUpgradeAndNothingChanges()
    {
        using var f = new EstateLineFixture();
        string clone = OneWayEstate(f);
        string[] estate = Snapshot(f.Estate.Root), state = Snapshot(clone);
        // The export reports success and writes an empty database, as the read-only session's export once wrote no file at all.
        UpgradeReturns.ExportWritten = path =>
        {
            if (path.StartsWith(clone + Path.DirectorySeparatorChar, StringComparison.Ordinal)) RestorePointInspection.Damage(path, "emptied");
        };
        CliHarness.Outcome refused;
        try
        {
            refused = CliHarness.Run("--estate", f.Estate.Root, "estate", "upgrade", "--to", "0.9.4", "--by", f.Estate.OperatorId, "--one-way");
        }
        finally
        {
            UpgradeReturns.ExportWritten = null;
        }

        Assert.NotEqual(0, refused.Code);
        string error = CliHarness.Unfold(refused.Err);
        Assert.Contains("The upgrade's restore point could not be recorded on this machine: its export of live.db holds no table files, where live.db holds", error, StringComparison.Ordinal);
        Assert.Contains("Nothing was applied, and nothing changed.", error, StringComparison.Ordinal);
        Assert.Equal(estate, Snapshot(f.Estate.Root));
        Assert.Equal(state, Snapshot(clone));
        Assert.False(Directory.Exists(Path.Combine(clone, UpgradeReturns.RestorePointsDirectory)));
        EstateModel model = f.Estate.Load();
        Assert.Equal("release 0.9.1", model.Manifest!.Describe());
        Assert.Empty(model.OfType("migration"));
    }

    [Fact]
    public void WithNoDaemonTheUpgradeIsRefusedWhileAnotherRuntimeHasTheEstateOpenAndNothingChanges()
    {
        // FIX-174: the restore point is recorded under the clone's writer lock held alone; another runtime with the estate open for
        // writing, here a session as a run's MCP server or a command in flight holds it, holds the lock shared.
        using var f = new EstateLineFixture();
        string clone = OneWayEstate(f);
        string[] estate = Snapshot(f.Estate.Root);
        CliHarness.Outcome refused;
        using (EstateService.Open(f.Estate.Root))
        {
            refused = CliHarness.Run("--estate", f.Estate.Root, "estate", "upgrade", "--to", "0.9.4", "--by", f.Estate.OperatorId, "--one-way");
        }

        Assert.NotEqual(0, refused.Code);
        string error = CliHarness.Unfold(refused.Err);
        Assert.Contains("The upgrade's restore point could not be recorded on this machine: a runtime has this estate open on this machine and holds its writer lock", error, StringComparison.Ordinal);
        Assert.Contains("Run the upgrade through the daemon serving the estate, or after stopping the daemon ('vericairn runtime stop'), closing any MCP server and letting other commands finish.", error, StringComparison.Ordinal);
        Assert.Contains("Nothing was applied, and nothing changed.", error, StringComparison.Ordinal);
        Assert.Equal(estate, Snapshot(f.Estate.Root));
        Assert.False(Directory.Exists(Path.Combine(clone, UpgradeReturns.RestorePointsDirectory)));
        EstateModel model = f.Estate.Load();
        Assert.Equal("release 0.9.1", model.Manifest!.Describe());
        Assert.Empty(model.OfType("migration"));
    }

    // An estate pinned to 0.9.1 whose upgrade to 0.9.4 is one-way, as in issue 440: the first device's admission names the first authority,
    // which 0.9.1 predates. A writable command before the upgrade left the clone's live store populated, with an observer beside it, and
    // closed; no daemon serves the estate. Returns the clone's directory.
    private static string OneWayEstate(EstateLineFixture f)
    {
        Assert.Equal(0, CliHarness.Run("estate", "upgrade", "--help").Code);
        f.Publish("0.9.4");
        string clone;
        using (EstateService api = EstateService.Open(f.Estate.Root))
        {
            string device = api.DeviceCreate(new DeviceCreateRequest(f.Estate.OperatorId, "Operator's laptop", "file")).Written!.Id;
            Assert.True(api.DeviceAdmit(new AdmitRequest(device, f.Estate.OperatorId, "The first authority.")).Ok);
            Assert.True(api.ObserverDeclare(new(f.Estate.OperatorId, "ci-main", "ci", 3600, 900)).Ok);
            clone = Path.GetDirectoryName(api.Session.Live.Path)!;
        }

        f.Follow(version: "0.9.1");
        Assert.True(File.Exists(Path.Combine(clone, "live.db")));
        Assert.False(File.Exists(Path.Combine(clone, "live.db-wal")));
        Assert.False(File.Exists(Path.Combine(clone, "daemon.json")));
        return clone;
    }

    // Each file is read sharing write and delete, as Windows requires beside a runtime that holds the live store or its lock open.
    private static string[] Snapshot(string root) => [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Select(file => Path.GetRelativePath(root, file) + " " + Hash(file)).Order(StringComparer.Ordinal)];

    private static string Hash(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
