// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub.Releases;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Records.Updates;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Upgrade;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// FIX-145: an estate upgrade records a restore point and states how to return to the previous release; before applying it says whether the
/// previous release can still read the estate after it, and a one-way upgrade needs explicit confirmation.
/// </summary>
public sealed class UpgradeReturnTests
{
    [Fact]
    public async Task AReadableUpgradeRecordsARestorePointWhoseStatedStepsReturnTheEstateToThePreviousRelease()
    {
        TestPrerequisites.RequireGit();
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.3");
        f.Publish("0.9.4");
        Git(f.Estate.Root, "init", "-q", "-b", "main");
        var shell = new UpgradeReturnFixture.ReturnShell(Path.Combine(f.Estate.Root, ".git"), f.Estate.Root);
        // Git for Windows converts line endings on checkout by default; the clone here does so on every platform.
        Git(f.Estate.Root, "config", "core.autocrlf", "true");
        Git(f.Estate.Root, "add", "-A");
        Git(f.Estate.Root, "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "The estate before the upgrade");
        string commit = Git(f.Estate.Root, "rev-parse", "HEAD");
        byte[] manifestBefore = File.ReadAllBytes(f.ManifestPath);
        string[] filesBefore = Snapshot(f.Estate.Root, exclude: [".git", ".vericairn"]);

        string clone;
        UpgradeReturn back, preview;
        using (EstateService api = EstateService.Open(f.Estate.Root))
        {
            api.Providers = new Providers.ProviderRegistry();
            api.Providers.Register(new GitCommandAdapter());
            Assert.True(api.ObserverDeclare(new(f.Estate.OperatorId, "ci-main", "ci", 3600, 900)).Ok);

            (UpgradeResponse? check, Problem? none) = api.Upgrade(new("0.9.4", null, true));
            Assert.Null(none);
            Assert.Equal(("readable", false), (check!.Return!.Readability, check.Return.OneWay));
            Assert.Empty(check.Return.Reasons);
            Assert.Null(check.Return.RestorePoint);
            preview = check.Return;
            Assert.Contains("Applying records a restore point before it writes anything", check.Return.Steps[0], StringComparison.Ordinal);
            clone = Path.GetDirectoryName(api.Session.Live.Path)!;
            Assert.False(Directory.Exists(Path.Combine(clone, UpgradeReturns.RestorePointsDirectory)));

            (UpgradeResponse? applied, Problem? problem) = api.Upgrade(new("0.9.4", f.Estate.OperatorId, false));
            Assert.Null(problem);
            Assert.True(applied!.Applied);
            back = applied.Return!;
            UpgradeRestorePoint point = back.RestorePoint!;
            Assert.Equal((commit, true), (point.Commit, point.Clean));
            Assert.Equal(Path.Combine(clone, UpgradeReturns.RestorePointsDirectory, point.Id), point.Directory);
            Assert.Contains("live.db", point.Files);
            Assert.Contains("observers.json", point.Files);

            // The inventory names every exported file by its hash, and its own hash is the one the migration record names.
            using JsonDocument described = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(point.Directory, "restore-point.json")));
            Assert.Equal(UpgradeReturns.RestorePointFormat, described.RootElement.GetProperty("format").GetString());
            Assert.Equal(("release 0.9.3", "release 0.9.4"), (described.RootElement.GetProperty("fromPin").GetString(), described.RootElement.GetProperty("toPin").GetString()));
            JsonElement inventory = described.RootElement.GetProperty("state");
            foreach (JsonElement file in inventory.EnumerateArray())
                Assert.Equal(file.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(point.Directory, "state", file.GetProperty("name").GetString()!)))));
            Assert.Equal(point.StateHash, "sha256:" + Convert.ToHexStringLower(SHA256.HashData(CanonicalJson.SerializeUtf8(inventory))));
            string changes = api.Session.Load().OfType("migration").Single().Body.GetProperty("changes").GetRawText();
            Assert.Contains($"restore point {point.Id}: estate commit {commit} and this machine's local state, inventory {point.StateHash}", changes, StringComparison.Ordinal);
            Assert.Contains("readability by release 0.9.3: readable", changes, StringComparison.Ordinal);
            Assert.DoesNotContain(clone, changes, StringComparison.Ordinal);

            Assert.Equal(preview.Steps, back.Steps);
            Assert.Contains(back.Steps, step => step.Contains("runtime stop", StringComparison.Ordinal));
            Assert.Contains(back.Steps, step => step.Contains("vericairn-after-upgrade-", StringComparison.Ordinal));
            Assert.Contains(back.Steps, step => step.Contains("Returned from restore point", StringComparison.Ordinal));
            Assert.Contains(back.Steps, step => step.Contains("runtime start", StringComparison.Ordinal));

            // Work after the upgrade changes this machine's state; the way back returns it to what it was.
            Assert.True(api.ObserverWithdraw(new(f.Estate.OperatorId, "ci-main", "Moved elsewhere.")).Ok);
        }

        await shell.Follow(back);
        Assert.Equal(manifestBefore, File.ReadAllBytes(f.ManifestPath));
        // Every file of the estate returns with its exact bytes, though the clone converts line endings on checkout.
        Assert.Equal(filesBefore, Snapshot(f.Estate.Root, exclude: [".git", ".vericairn"]));

        using (EstateService returned = EstateService.Open(f.Estate.Root))
        {
            EstateModel model = returned.Session.Load();
            Assert.Equal("release 0.9.3", model.Manifest!.Describe());
            Assert.Empty(model.OfType("migration"));
            Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
            Assert.Equal("ci-main", Assert.Single(returned.Observers().Observers).Name);
        }
    }

    [Fact]
    public void AOneWayUpgradeIsNamedBeforeItIsAppliedAndNeedsExplicitConfirmation()
    {
        using var releases = new ReleaseLineFixture(2);
        TestEstate estate = releases.Estate;
        var manifest = new JsonObject
        {
            ["estate"] = estate.Estate.Id, ["format"] = EstateManifest.Format1, ["recordFormat"] = 2,
            ["vericairn"] = new JsonObject { ["mode"] = "release", ["repository"] = "Example/example", ["version"] = "0.8.4", ["artifacts"] = new JsonObject { ["linux-x64"] = "sha256:" + new string('1', 64) } },
        };
        File.WriteAllBytes(Path.Combine(estate.Root, EstateLayout.ManifestPath), CanonicalJson.SerializePrettyUtf8(JsonSerializer.SerializeToElement(manifest)));
        JsonObject body = ReleaseLineFixture.Body("0.9.4");
        body["artifacts"] = new JsonArray(new JsonObject { ["name"] = "vericairn-0.9.4-linux-x64.tar.gz", ["hash"] = "sha256:" + new string('1', 64), ["bytes"] = 10, ["platform"] = "linux-x64" });
        releases.Publish(body);
        string[] before = Snapshot(estate.Root);

        using EstateService api = EstateService.Open(estate.Root);
        (UpgradeResponse? check, Problem? none) = api.Upgrade(new("0.9.4", null, true));
        Assert.Null(none);
        Assert.Equal(("one-way", true), (check!.Return!.Readability, check.Return.OneWay));
        Assert.Equal("the estate moves from record format 2 to 3, and release 0.8.4 reads record formats up to 2", Assert.Single(check.Return.Reasons));

        (UpgradeResponse? refused, Problem? problem) = api.Upgrade(new("0.9.4", estate.OperatorId, false));
        Assert.Null(refused);
        Assert.Equal("one-way", problem!.Code);
        Assert.Contains("This upgrade is one-way: the estate moves from record format 2 to 3", problem.Message, StringComparison.Ordinal);
        Assert.Contains("Nothing changed. To apply it, run it again with --one-way.", problem.Message, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot(estate.Root));
        Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(api.Session.Live.Path)!, UpgradeReturns.RestorePointsDirectory)));

        (UpgradeResponse? applied, Problem? confirmed) = api.Upgrade(new("0.9.4", estate.OperatorId, false) { OneWay = true });
        Assert.Null(confirmed);
        Assert.True(applied!.Applied);
        Assert.True(applied.Return!.OneWay);
        Assert.NotNull(applied.Return.RestorePoint);
        Assert.True(Directory.Exists(applied.Return.RestorePoint.Directory));
        Assert.Contains(applied.Return.Steps, step => step.Contains("Leave newer formats and kinds", StringComparison.Ordinal));
        Assert.Contains("readability by release 0.8.4: one-way", api.Session.Load().OfType("migration").Single().Body.GetProperty("changes").GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public void AManifestFieldThePreviousReleasePredatesIsOneWayAndASourcePinsReadingIsUnconfirmed()
    {
        using (var f = new EstateLineFixture())
        {
            f.Publish("0.9.4");
            AdmitFirstDevice(f);
            // The device's admission named the first authority in the manifest; a manifest from before names none, so the upgrade adds it.
            f.Follow(version: "0.9.1");
            using EstateService api = EstateService.Open(f.Estate.Root);
            Assert.Null(api.Session.Load().Manifest!.FirstAuthority);
            UpgradeReturn back = api.Upgrade(new("0.9.4", null, true)).Plan!.Return!;
            Assert.Equal("one-way", back.Readability);
            Assert.Equal("release 0.9.1 predates the manifest's first authority, which 0.9.2 first reads", Assert.Single(back.Reasons));
        }

        using (var f = new EstateLineFixture())
        {
            f.Publish("0.9.4");
            AdmitFirstDevice(f);
            f.Follow();
            using EstateService api = EstateService.Open(f.Estate.Root);
            UpgradeReturn back = api.Upgrade(new("0.9.4", null, true)).Plan!.Return!;
            Assert.Equal(("unconfirmed", false), (back.Readability, back.OneWay));
            Assert.Contains("is a source build whose release is unknown, so whether it reads the manifest's first authority, which 0.9.2 first reads, cannot be confirmed", Assert.Single(back.Reasons), StringComparison.Ordinal);
            // Only a known one-way upgrade needs the confirmation; an unconfirmed one is applied, its restore point recorded.
            (UpgradeResponse? applied, Problem? problem) = api.Upgrade(new("0.9.4", f.Estate.OperatorId, false));
            Assert.Null(problem);
            Assert.NotNull(applied!.Return!.RestorePoint);
            Assert.Null(applied.Return.RestorePoint.Commit);
        }
    }

    [Fact]
    public void WithNoDaemonARepositorySyncedEstatesRestorePointHoldsItsPopulatedLiveStore()
    {
        // FIX-174 (issue 440): the command line's upgrade with no daemon opens the estate read-only (CommandContext.WithApi takes
        // EstateService.OpenForUpgrade), and that session's repository-synced store is transient, in memory; the live store's export
        // came from it and wrote no file.
        using var f = new EstateLineFixture();
        f.Publish("0.9.4");
        AdmitFirstDevice(f);
        f.Follow(version: "0.9.1");
        string clone = PopulateLiveStore(f);
        string live = Path.Combine(clone, "live.db");
        IReadOnlyDictionary<string, long> before = RestorePointInspection.Rows(live);
        Assert.True(before["files"] > 0 && before["meta"] > 0);

        using EstateService api = EstateService.OpenForUpgrade(f.Estate.Root);
        Assert.True(api.Session.IsReadOnly);
        (UpgradeResponse? applied, Problem? problem) = api.Upgrade(new("0.9.4", f.Estate.OperatorId, false) { OneWay = true });
        Assert.Null(problem);
        Assert.True(applied!.Applied);
        Assert.True(applied.Return!.OneWay);
        UpgradeRestorePoint point = applied.Return.RestorePoint!;
        Assert.Equal(["live.db", "observers.json"], point.Files);
        // The kept live store passes SQLite's integrity check and holds every row the clone's did.
        Assert.Equal(before, RestorePointInspection.Rows(Path.Combine(point.Directory, "state", "live.db")));
        Assert.Contains(applied.Return.Steps, step => step.StartsWith("Move the present local state", StringComparison.Ordinal) && step.Contains("-wal", StringComparison.Ordinal) && step.Contains("-shm", StringComparison.Ordinal));
        Assert.Contains("its live store included", api.Session.Load().OfType("migration").Single().Body.GetProperty("changes").GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-wal")]
    [InlineData("-shm")]
    [InlineData("-journal")]
    [InlineData("length")]
    [InlineData("mtime")]
    public void WithNoDaemonAChangeDuringAnImmutableExportRefusesTheUpgrade(string change)
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.3");
        f.Publish("0.9.4");
        string clone = PopulateLiveStore(f);
        string source = Path.Combine(clone, "probe.db");
        CreateDatabase(source, "CREATE TABLE payload (value INTEGER); INSERT INTO payload VALUES (1);");
        var stamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(source, stamp);
        string[] estate = Snapshot(f.Estate.Root);

        UpgradeReturns.ExportWritten = path =>
        {
            if (!path.StartsWith(clone + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.GetFileName(path) != "probe.db") return;
            switch (change)
            {
                case "length":
                    using (var stream = new FileStream(source, FileMode.Append, FileAccess.Write)) stream.WriteByte(0);
                    File.SetLastWriteTimeUtc(source, stamp);
                    break;
                case "mtime":
                    File.SetLastWriteTimeUtc(source, stamp.AddSeconds(2));
                    break;
                default:
                    File.WriteAllBytes(source + change, []);
                    break;
            }
        };
        try
        {
            using EstateService api = EstateService.OpenForUpgrade(f.Estate.Root);
            (UpgradeResponse? refused, Problem? problem) = api.Upgrade(new("0.9.4", f.Estate.OperatorId, false));
            Assert.Null(refused);
            Assert.Equal("refused", problem!.Code);
            Assert.Contains("probe.db changed while its restore copy was being made", problem.Message, StringComparison.Ordinal);
            Assert.Contains("let other commands using the estate finish, then retry the upgrade", problem.Message, StringComparison.Ordinal);
        }
        finally
        {
            UpgradeReturns.ExportWritten = null;
        }

        Assert.Equal(estate, Snapshot(f.Estate.Root));
        Assert.False(Directory.Exists(Path.Combine(clone, UpgradeReturns.RestorePointsDirectory)));
    }

    [Theory]
    [InlineData("search.db", "move the search index and its sidecars aside and run 'vericairn search index --rebuild'")]
    [InlineData("events.db", "move the event journal and its sidecars aside so the daemon can start a new journal")]
    [InlineData("objects.db", "recover the object store and its sidecars from a known-good backup")]
    [InlineData("extra.db", "move the database and its sidecars aside if it can be rebuilt, or recover them from a known-good backup")]
    public void ADatabaseThatFailsIntegrityNamesItsOwnRemedyOnOneLine(string name, string remedy)
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.3");
        f.Publish("0.9.4");
        string clone = PopulateLiveStore(f);
        // Change the index expression in the schema without rebuilding its entries. SQLite can still read the table, but its integrity
        // verdict names the inconsistent index, whose name includes a newline.
        CreateDatabase(Path.Combine(clone, name), """
            CREATE TABLE payload (value INTEGER);
            CREATE INDEX "probe
            rows" ON payload(value);
            INSERT INTO payload VALUES (1), (2);
            PRAGMA writable_schema=ON;
            UPDATE sqlite_master SET sql = replace(sql, 'payload(value)', 'payload(value + 1)') WHERE type = 'index';
            PRAGMA writable_schema=RESET;
            """);
        string[] estate = Snapshot(f.Estate.Root), state = Snapshot(clone);

        using (EstateService api = EstateService.OpenForUpgrade(f.Estate.Root))
        {
            (UpgradeResponse? refused, Problem? problem) = api.Upgrade(new("0.9.4", f.Estate.OperatorId, false));
            Assert.Null(refused);
            Assert.Equal("refused", problem!.Code);
            Assert.Multiple(
                () => Assert.Contains(remedy, problem.Message, StringComparison.Ordinal),
                () => Assert.Contains($"SQLite's integrity check found damage in {name} (row 1 missing from index probe rows)", problem.Message, StringComparison.Ordinal),
                () => Assert.DoesNotContain('\r', problem.Message),
                () => Assert.DoesNotContain('\n', problem.Message),
                () => Assert.DoesNotContain("its export", problem.Message, StringComparison.Ordinal));
        }

        Assert.Equal(estate, Snapshot(f.Estate.Root));
        Assert.Equal(state, Snapshot(clone));
        Assert.False(Directory.Exists(Path.Combine(clone, UpgradeReturns.RestorePointsDirectory)));
    }

    [Fact]
    public void AKnownDatabaseWithADamagedHeaderRefusesTheUpgrade()
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.3");
        f.Publish("0.9.4");
        string clone = PopulateLiveStore(f);
        File.WriteAllText(Path.Combine(clone, "search.db"), "Damaged header");

        using EstateService api = EstateService.OpenForUpgrade(f.Estate.Root);
        (UpgradeResponse? refused, Problem? problem) = api.Upgrade(new("0.9.4", f.Estate.OperatorId, false));
        Assert.Null(refused);
        Assert.Equal("refused", problem!.Code);
        Assert.Contains("search.db could not be read", problem.Message, StringComparison.Ordinal);
        Assert.Contains("'vericairn search index --rebuild'", problem.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(clone, UpgradeReturns.RestorePointsDirectory)));
    }

    [Theory]
    [InlineData("deleted", "its export of live.db wrote no file")]
    [InlineData("emptied", "its export of live.db holds no table files, where live.db holds")]
    [InlineData("short", "rows in table files, where live.db holds")]
    [InlineData("truncated", "SQLite could not check live.db")]
    public void WithNoDaemonAnExportThatFailsItsCheckRefusesTheOneWayUpgradeAndNothingChanges(string damage, string reason)
    {
        using var f = new EstateLineFixture();
        f.Publish("0.9.4");
        AdmitFirstDevice(f);
        f.Follow(version: "0.9.1");
        string clone = PopulateLiveStore(f);
        string[] estate = Snapshot(f.Estate.Root);
        string[] state = Snapshot(clone);

        // The export reports success and its copy is not what the live store holds, as the transient store's export did.
        UpgradeReturns.ExportWritten = path =>
        {
            if (path.StartsWith(clone + Path.DirectorySeparatorChar, StringComparison.Ordinal)) RestorePointInspection.Damage(path, damage);
        };
        try
        {
            using EstateService api = EstateService.OpenForUpgrade(f.Estate.Root);
            (UpgradeResponse? refused, Problem? problem) = api.Upgrade(new("0.9.4", f.Estate.OperatorId, false) { OneWay = true });
            Assert.Null(refused);
            Assert.Equal("refused", problem!.Code);
            Assert.StartsWith("The upgrade's restore point could not be recorded on this machine: ", problem.Message, StringComparison.Ordinal);
            Assert.Contains(reason, problem.Message, StringComparison.Ordinal);
            Assert.EndsWith("Nothing was applied, and nothing changed.", problem.Message, StringComparison.Ordinal);
        }
        finally
        {
            UpgradeReturns.ExportWritten = null;
        }

        // Nothing changed: the estate's files, the clone's live store and every file beside it, and no restore point is left.
        Assert.Equal(estate, Snapshot(f.Estate.Root));
        Assert.Equal(state, Snapshot(clone));
        Assert.False(Directory.Exists(Path.Combine(clone, UpgradeReturns.RestorePointsDirectory)));
        EstateModel model = f.Estate.Load();
        Assert.Equal("release 0.9.1", model.Manifest!.Describe());
        Assert.Empty(model.OfType("migration"));
    }

    [Fact]
    public void WithNoDaemonALiveStoreThatCannotBeReadRefusesTheUpgradeAndNamesItsRebuild()
    {
        using var f = new EstateLineFixture();
        f.Publish("0.9.4");
        AdmitFirstDevice(f);
        f.Follow(version: "0.9.1");
        string clone = PopulateLiveStore(f);
        RestorePointInspection.Damage(Path.Combine(clone, "live.db"), "truncated");
        string[] estate = Snapshot(f.Estate.Root);
        string[] state = Snapshot(clone);

        using (EstateService api = EstateService.OpenForUpgrade(f.Estate.Root))
        {
            (UpgradeResponse? refused, Problem? problem) = api.Upgrade(new("0.9.4", f.Estate.OperatorId, false) { OneWay = true });
            Assert.Null(refused);
            Assert.Equal("refused", problem!.Code);
            Assert.Contains("The upgrade's restore point could not be recorded on this machine: live.db could not be read (", problem.Message, StringComparison.Ordinal);
            Assert.Contains("run 'vericairn estate cache rebuild' to rebuild this clone's live store from the repository's records", problem.Message, StringComparison.Ordinal);
            Assert.EndsWith("Nothing was applied, and nothing changed.", problem.Message, StringComparison.Ordinal);
        }

        Assert.Equal(estate, Snapshot(f.Estate.Root));
        Assert.Equal(state, Snapshot(clone));
        Assert.False(Directory.Exists(Path.Combine(clone, UpgradeReturns.RestorePointsDirectory)));
    }

    [Fact]
    public void ARestorePointCopiesTheEventJournalADaemonHoldsOpenAsOneConsistentFile()
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.3");
        f.Publish("0.9.4");
        using EstateService api = EstateService.Open(f.Estate.Root);
        string clone = Path.GetDirectoryName(api.Session.Live.Path)!;
        // As the daemon serves the estate: its journal beside the live store, held open, its first observation in the write-ahead log,
        // and the search index, whose full-text tables keep their rows in shadow tables.
        api.EnableEvents(clone);
        api.DeriveEvents();
        Assert.Null(api.SearchIndex(new SearchIndexRequest()).Problem);
        string journal = Path.Combine(clone, "events.db");
        string search = Path.Combine(clone, "search.db");
        Assert.True(File.Exists(journal + "-wal") && File.Exists(journal + "-shm") && File.Exists(search));

        (UpgradeResponse? applied, Problem? problem) = api.Upgrade(new("0.9.4", f.Estate.OperatorId, false));
        Assert.Null(problem);
        UpgradeRestorePoint point = applied!.Return!.RestorePoint!;
        Assert.Contains("events.db", point.Files);
        Assert.Contains("live.db", point.Files);
        // One file each, read through SQLite, never the -wal and -shm a runtime holds open copied beside it.
        Assert.DoesNotContain(point.Files, name => name.EndsWith("-wal", StringComparison.Ordinal) || name.EndsWith("-shm", StringComparison.Ordinal));
        IReadOnlyDictionary<string, long> kept = RestorePointInspection.Rows(Path.Combine(point.Directory, "state", "events.db"));
        Assert.True(kept["observed"] > 0);
        Assert.Equal(RestorePointInspection.Rows(journal), kept);
        Assert.Contains("search.db", point.Files);
        Assert.Equal(RestorePointInspection.Rows(search), RestorePointInspection.Rows(Path.Combine(point.Directory, "state", "search.db")));
        Assert.Contains(applied.Return.Steps, step => step.StartsWith("Put back the exported local state, except the event journal and its sidecars.", StringComparison.Ordinal));
    }

    [Fact]
    public void WithNoDaemonAndNoLiveStoreOnDiskTheRestorePointHoldsNoneAndTheWayBackSaysSo()
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.3");
        f.Publish("0.9.4");
        using EstateService api = EstateService.OpenForUpgrade(f.Estate.Root);
        string live = api.Session.Live.Path;
        Assert.False(File.Exists(live));
        (UpgradeResponse? applied, Problem? problem) = api.Upgrade(new("0.9.4", f.Estate.OperatorId, false));
        Assert.Null(problem);
        UpgradeRestorePoint point = applied!.Return!.RestorePoint!;
        Assert.Null(point.Commit);
        Assert.DoesNotContain("live.db", point.Files);
        string changes = api.Session.Load().OfType("migration").Single().Body.GetProperty("changes").GetRawText();
        Assert.Contains($"restore point {point.Id}: this machine's local state, inventory {point.StateHash}", changes, StringComparison.Ordinal);
        Assert.DoesNotContain("its live store included", changes, StringComparison.Ordinal);
        Assert.Contains(applied.Return.Steps, step => step.Contains("A repository-synced estate with no exported live store rebuilds it from its records.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhileAnotherRuntimeHoldsTheWriterLockTheUpgradeIsRefusedAndNothingChanges(bool writable)
    {
        // FIX-174: the restore point is recorded under the clone's writer lock held alone, as a cache rebuild holds it. The command line
        // with no daemon opens the estate read-only; a writable session applying the upgrade, as the daemon's, holds its own share.
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.3");
        f.Publish("0.9.4");
        string clone = PopulateLiveStore(f);
        string live = Path.Combine(clone, "live.db");
        using EstateService api = writable ? EstateService.Open(f.Estate.Root) : EstateService.OpenForUpgrade(f.Estate.Root);
        string[] estate = Snapshot(f.Estate.Root);
        UpgradeResponse? refused;
        Problem? problem;
        // Another runtime has the estate open for writing, as a run's MCP server or a command in flight has: it holds the lock shared.
        using (EstateService.Open(f.Estate.Root))
        {
            string[] state = StateSnapshot(clone);
            IReadOnlyDictionary<string, long> rows = RestorePointInspection.Rows(live);
            (refused, problem) = api.Upgrade(new("0.9.4", f.Estate.OperatorId, false));
            Assert.Equal(state, StateSnapshot(clone));
            Assert.Equal(rows, RestorePointInspection.Rows(live));
        }

        Assert.Null(refused);
        Assert.Equal("refused", problem!.Code);
        Assert.StartsWith("The upgrade's restore point could not be recorded on this machine: ", problem.Message, StringComparison.Ordinal);
        Assert.Contains(writable
            ? "another runtime on this machine has this estate open beside the one applying the upgrade: an MCP server ('vericairn mcp serve', as an AI client or a run starts it) or a command in flight, and holds its writer lock"
            : "a runtime has this estate open on this machine and holds its writer lock: a daemon, an MCP server ('vericairn mcp serve', as an AI client or a run starts it) or another command in flight", problem.Message, StringComparison.Ordinal);
        Assert.Contains(writable
            ? "Let it finish or close it, then run the upgrade again through this runtime."
            : "Run the upgrade through the daemon serving the estate, or after stopping the daemon ('vericairn runtime stop'), closing any MCP server and letting other commands finish.", problem.Message, StringComparison.Ordinal);
        Assert.EndsWith("Nothing was applied, and nothing changed.", problem.Message, StringComparison.Ordinal);
        Assert.Equal(estate, Snapshot(f.Estate.Root));
        Assert.False(Directory.Exists(Path.Combine(clone, UpgradeReturns.RestorePointsDirectory)));
        Assert.Equal("release 0.9.3", f.Estate.Load().Manifest!.Describe());
        // A writable session keeps its share of the lock after the refusal, so a rebuild is still refused while it is open.
        using (FileStream? alone = LiveStoreRecovery.ExclusiveWriterLock(live)) Assert.Equal(!writable, alone is not null);

        // Once the other runtime has closed, the same upgrade applies.
        (UpgradeResponse? applied, Problem? none) = api.Upgrade(new("0.9.4", f.Estate.OperatorId, false));
        Assert.Null(none);
        Assert.True(applied!.Applied);
        Assert.Contains("live.db", applied.Return!.RestorePoint!.Files);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhileTheRestorePointIsRecordedNoRuntimeThatHonoursTheLockOpensTheEstateToWrite(bool writable)
    {
        // FIX-174: a process that writes the clone's state opens a writable session, which takes the writer lock shared before it opens
        // the live store; while the upgrade holds the lock alone, it is refused, so it cannot write the live store or a database beside
        // it during the copy, and the copy is the database as it stood.
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.3");
        f.Publish("0.9.4");
        string clone = PopulateLiveStore(f);
        string live = Path.Combine(clone, "live.db");
        string probe = Path.Combine(clone, "probe.db");
        CreateDatabase(probe, "CREATE TABLE ledger (id INTEGER PRIMARY KEY, amount INTEGER NOT NULL); INSERT INTO ledger VALUES (1, 5), (2, -5);");
        var during = new List<string>();
        UpgradeReturns.ExportWritten = path =>
        {
            if (Path.GetFileName(path) != "probe.db") return;
            try
            {
                // A writer that honours the lock: it opens a writable session, and only then writes.
                using EstateService writer = EstateService.Open(f.Estate.Root);
                CreateDatabase(probe, "UPDATE ledger SET amount = amount + 7 WHERE id = 1;");
                during.Add("opened and wrote");
            }
            catch (IOException exception)
            {
                during.Add(exception.Message);
            }
        };
        try
        {
            using EstateService api = writable ? EstateService.Open(f.Estate.Root) : EstateService.OpenForUpgrade(f.Estate.Root);
            IReadOnlyDictionary<string, long> before = RestorePointInspection.Rows(live);
            (UpgradeResponse? applied, Problem? problem) = api.Upgrade(new("0.9.4", f.Estate.OperatorId, false));
            Assert.Equal([LiveStoreRecovery.WriterLockHeldAlone], during);
            Assert.Null(problem);
            UpgradeRestorePoint point = applied!.Return!.RestorePoint!;
            Assert.Equal(before, RestorePointInspection.Rows(Path.Combine(point.Directory, "state", "live.db")));
            Assert.Equal(0L, Sum(Path.Combine(point.Directory, "state", "probe.db")));
            Assert.Equal(0L, Sum(probe));
            // The session that applied the upgrade holds its share of the lock again, as every writable session does.
            using (FileStream? alone = LiveStoreRecovery.ExclusiveWriterLock(live)) Assert.Null(alone);
        }
        finally
        {
            UpgradeReturns.ExportWritten = null;
        }

        using (FileStream? free = LiveStoreRecovery.ExclusiveWriterLock(live)) Assert.NotNull(free);

        static long Sum(string database)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT TOTAL(amount) FROM ledger;";
            return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AWritableSessionTakesItsShareBackWhenAnotherCommandTookTheLockAloneInTheGap(int gap)
    {
        // FIX-174: a writable session, as the daemon's, gives up its share of the writer lock for the hold and takes it back afterwards.
        // Another command can take the lock alone in the moment between: gap 1 falls before the hold, gap 2 after it. The session waits
        // until that command releases the lock, so it never runs on without its share, which would let a rebuild or another upgrade go
        // ahead as if the estate were closed.
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.3");
        f.Publish("0.9.4");
        string clone = PopulateLiveStore(f);
        string live = Path.Combine(clone, "live.db");
        using EstateService api = EstateService.Open(f.Estate.Root);
        string path = api.Session.Live.Path;
        int gaps = 0, refusals = 0;
        bool took = false;
        FileStream? competitor = null;
        EstateSession.WriterLockGap = at =>
        {
            if (at != path || ++gaps != gap) return;
            competitor = LiveStoreRecovery.ExclusiveWriterLock(live);
            took = competitor is not null;
        };
        EstateSession.RetakeRefused = at =>
        {
            if (at != path) return;
            refusals++;
            // The other command finishes and releases the lock.
            competitor?.Dispose();
            competitor = null;
        };
        UpgradeResponse? response;
        Problem? problem;
        try
        {
            (response, problem) = api.Upgrade(new("0.9.4", f.Estate.OperatorId, false));
        }
        finally
        {
            EstateSession.WriterLockGap = null;
            EstateSession.RetakeRefused = null;
            competitor?.Dispose();
        }

        Assert.True(took);
        Assert.Equal(1, refusals);
        if (gap == 1)
        {
            // The hold itself is refused while the other command holds the lock, and nothing is made.
            Assert.Null(response);
            Assert.Contains("another runtime on this machine has this estate open beside the one applying the upgrade", problem!.Message, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(clone, UpgradeReturns.RestorePointsDirectory)));
            Assert.Equal("release 0.9.3", f.Estate.Load().Manifest!.Describe());
        }
        else
        {
            Assert.Null(problem);
            Assert.True(response!.Applied);
            Assert.Contains("live.db", response.Return!.RestorePoint!.Files);
        }

        // Either way the session holds its share again.
        using (FileStream? alone = LiveStoreRecovery.ExclusiveWriterLock(live)) Assert.Null(alone);
    }

    [Fact]
    public void AWritableSessionThatCannotTakeItsShareBackRefusesTheUpgradeAndKeepsNoRestorePoint()
    {
        // FIX-174: when the other command still holds the lock alone after the session has tried for its bound, the hold ends inside the
        // recording, so the restore point already written is discarded and the upgrade is refused, saying to restart the runtime; the
        // session, still writable, takes its share back at its next hold.
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.3");
        f.Publish("0.9.4");
        string clone = PopulateLiveStore(f);
        string live = Path.Combine(clone, "live.db");
        using EstateService api = EstateService.Open(f.Estate.Root);
        string path = api.Session.Live.Path;
        api.Session.RetakeFor = TimeSpan.Zero;
        string[] estate = Snapshot(f.Estate.Root);
        int gaps = 0;
        FileStream? competitor = null;
        EstateSession.WriterLockGap = at =>
        {
            if (at == path && ++gaps == 2) competitor = LiveStoreRecovery.ExclusiveWriterLock(live);
        };
        UpgradeResponse? refused;
        Problem? problem;
        try
        {
            (refused, problem) = api.Upgrade(new("0.9.4", f.Estate.OperatorId, false));
            Assert.NotNull(competitor);
        }
        finally
        {
            EstateSession.WriterLockGap = null;
            competitor?.Dispose();
        }

        Assert.Null(refused);
        Assert.Equal("refused", problem!.Code);
        Assert.Equal($"The upgrade's restore point could not be recorded on this machine: {LiveStoreRecovery.ShareNotRetaken}. Nothing was applied, and nothing changed.", problem.Message);
        Assert.Equal(estate, Snapshot(f.Estate.Root));
        Assert.False(Directory.Exists(Path.Combine(clone, UpgradeReturns.RestorePointsDirectory)));
        Assert.Equal("release 0.9.3", f.Estate.Load().Manifest!.Describe());

        api.Session.RetakeFor = TimeSpan.FromSeconds(30);
        (UpgradeResponse? applied, Problem? none) = api.Upgrade(new("0.9.4", f.Estate.OperatorId, false));
        Assert.Null(none);
        Assert.True(applied!.Applied);
        using (FileStream? alone = LiveStoreRecovery.ExclusiveWriterLock(live)) Assert.Null(alone);
    }

    [Fact]
    public void ThePlanExplainsLiveStoreRebuildingEvenWhenThereIsAStoreToExport()
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.3");
        f.Publish("0.9.4");
        IReadOnlyList<string> steps;
        using (EstateService api = EstateService.OpenForUpgrade(f.Estate.Root))
        {
            Assert.False(File.Exists(api.Session.Live.Path));
            (UpgradeResponse? check, Problem? problem) = api.Upgrade(new("0.9.4", null, true));
            Assert.Null(problem);
            steps = check!.Return!.Steps;
            Assert.Contains(steps, step => step.Contains("A repository-synced estate with no exported live store rebuilds it from its records.", StringComparison.Ordinal));
        }

        PopulateLiveStore(f);
        using (EstateService api = EstateService.OpenForUpgrade(f.Estate.Root))
        {
            (UpgradeResponse? check, Problem? problem) = api.Upgrade(new("0.9.4", null, true));
            Assert.Null(problem);
            Assert.Equal(steps, check!.Return!.Steps);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheCheckAndApplyNameWhereUnrelatedChangesAreKeptWithOrWithoutALiveStore(bool liveStore)
    {
        TestPrerequisites.RequireGit();
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.3");
        Git(f.Estate.Root, "init", "-q", "-b", "main");
        Git(f.Estate.Root, "add", "-A");
        Git(f.Estate.Root, "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "The estate before the upgrade");
        string commit = Git(f.Estate.Root, "rev-parse", "HEAD");
        // The release record is written after the commit, so the working tree has uncommitted changes beside it.
        f.Publish("0.9.4");
        if (liveStore) PopulateLiveStore(f);

        using EstateService api = EstateService.OpenForUpgrade(f.Estate.Root);
        api.Providers = new Providers.ProviderRegistry();
        api.Providers.Register(new GitCommandAdapter());
        string[] original = Snapshot(f.Estate.Root, exclude: [".git"]);
        string clone = Path.GetDirectoryName(api.Session.Live.Path)!;
        string[] originalState = Directory.Exists(clone) ? StateSnapshot(clone) : [];
        (UpgradeResponse? check, Problem? checkProblem) = api.Upgrade(new("0.9.4", null, true));
        Assert.Null(checkProblem);
        Assert.False(check!.Applied);
        Assert.Null(check.Return!.RestorePoint);
        Assert.Equal(original, Snapshot(f.Estate.Root, exclude: [".git"]));
        Assert.Equal(originalState, Directory.Exists(clone) ? StateSnapshot(clone) : []);

        (UpgradeResponse? applied, Problem? problem) = api.Upgrade(new("0.9.4", f.Estate.OperatorId, false));
        Assert.Null(problem);
        UpgradeRestorePoint point = applied!.Return!.RestorePoint!;
        Assert.Equal((commit, false, liveStore), (point.Commit, point.Clean, point.Files.Contains("live.db")));
        Assert.Equal("uncommitted-changes", (string?)JsonSerializer.SerializeToNode(point, ProtocolJson.Options)!["workingTree"]);
        Assert.Equal(check.Return.Steps, applied.Return.Steps);
        Assert.Contains("The working tree has uncommitted changes.", check.Return.Steps[0], StringComparison.Ordinal);
        Assert.Contains("saved branch", check.Return.Steps[0], StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ACommittedPinInAnEstateTwoFoldersDownAllowsTheUpgrade(bool check) =>
        UpgradeWithCommittedPin("nested", check);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ALargeUnrelatedWorkingEditDoesNotRefuseACommittedPin(bool check) =>
        UpgradeWithCommittedPin("large-edit", check);

    [Theory]
    [InlineData("linked worktree", true)]
    [InlineData("linked worktree", false)]
    [InlineData("submodule", true)]
    [InlineData("submodule", false)]
    [InlineData("separate Git folder", true)]
    [InlineData("separate Git folder", false)]
    public Task ACommittedPinIsReadWhereTheGitFolderIsElsewhere(string layout, bool check) =>
        UpgradeWithCommittedPin(layout, check);

    [Theory]
    [InlineData("Caf\u00e9", true)]
    [InlineData("Caf\u00e9", false)]
    [InlineData("Cafe\u0301", true)]
    [InlineData("Cafe\u0301", false)]
    public Task ACommittedPinIsFoundBelowAFolderNameWithAnAccent(string folder, bool check) =>
        UpgradeWithCommittedPin("nested", check, folder);

    [Theory]
    [InlineData("bad-blob", true)]
    [InlineData("bad-ref", true)]
    [InlineData("shared objects", true)]
    [InlineData("shared objects", false)]
    [InlineData("missing Git folder", true)]
    [InlineData("missing Git folder", false)]
    public Task AnUnreadableCommittedPinSaysWhyItCouldNotBeRead(string damage, bool check) =>
        UpgradeWithCommittedPin(damage, check);

    private static async Task UpgradeWithCommittedPin(string layout, bool check, string group = "groups")
    {
        TestPrerequisites.RequireGit();
        using var scratch = new TestEstate();
        using var previous = new PublishedReleaseFixture("9.1.0");
        VerifiedRelease oldRelease = await previous.VerifyAsync();
        string repository = Path.Combine(scratch.Root, "repository");
        string root = layout == "nested" ? Path.Combine(repository, group, "one estate") : repository;
        var initialized = EstateInitializer.Initialize(root, new EstateInitialization("Example", "example", "Use a published dependency.",
            "Operator", "Example", null, VerifiedRelease.Repository, PublishedReleaseFixture.Commit) { Release = oldRelease });
        string ordinaryFile = Path.Combine(root, "docs", "ordinary.md");
        Directory.CreateDirectory(Path.GetDirectoryName(ordinaryFile)!);
        File.WriteAllText(ordinaryFile, "Ordinary working file.\n");
        Git(repository, "init", "-q", "-b", "main");
        Git(repository, "config", "core.autocrlf", "false");
        Git(repository, "config", "maintenance.auto", "false");
        Git(repository, "config", "gc.auto", "0");
        Git(repository, "add", "-A");
        Git(repository, "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "The estate before the upgrade");
        string commit = Git(repository, "rev-parse", "HEAD");
        bool elsewhere = layout is "linked worktree" or "submodule" or "separate Git folder";
        if (elsewhere || layout == "missing Git folder")
            root = await UpgradeReturnLayoutTests.LinkedCheckout(repository, scratch.Root, elsewhere ? layout : "separate Git folder");
        if (layout == "missing Git folder") Directory.Move(Path.Combine(scratch.Root, "git data"), Path.Combine(scratch.Root, "moved git data"));
        if (layout == "shared objects")
        {
            root = Path.Combine(scratch.Root, "a sharing clone");
            Git(scratch.Root, "clone", "-q", "--shared", "-c", "core.autocrlf=false", repository, root);
        }
        if (layout == "large-edit")
        {
            using FileStream edit = File.OpenWrite(ordinaryFile);
            edit.SetLength(64 * 1024 * 1024 + 1);
        }
        if (layout == "bad-blob")
        {
            string id = Git(repository, "rev-parse", $"HEAD:{EstateLayout.ManifestPath}");
            string blob = Path.Combine(repository, ".git", "objects", id[..2], id[2..]);
            File.SetAttributes(blob, FileAttributes.Normal);
            File.WriteAllText(blob, "Unreadable blob.\n");
        }
        if (layout == "bad-ref")
            File.WriteAllText(Path.Combine(repository, ".git", "refs", "heads", "main"), "Unreadable branch ref.\n");

        using var fixture = new PublishedReleaseFixture();
        using var client = new HttpClient(fixture);
        using EstateService service = EstateService.OpenForUpgrade(root);
        service.DependencyBuild = fixture.Build;
        service.DependencyPlatform = "linux-x64";
        service.Providers = new() { VericairnReleases = new GitHubReleaseSource(client) };
        service.Providers.Register(new GitCommandAdapter());
        string clone = Path.GetDirectoryName(service.Session.Live.Path)!;
        string[] before = Snapshot(root, exclude: [".git"]);
        (UpgradeResponse? response, Problem? problem) = service.Upgrade(new(PublishedReleaseFixture.Version,
            check ? null : initialized.Operator.Id, check) { OneWay = true });

        string? reason = layout switch
        {
            "bad-blob" => $"could not read the committed blob for {EstateLayout.ManifestPath}",
            "bad-ref" => "could not read the checked-out commit",
            "shared objects" => "objects/info/alternates points outside the selected operator boundary",
            "missing Git folder" => "Git could not find the folders that the repository's .git file names",
            _ => null,
        };
        if (reason is not null)
        {
            Assert.Null(response);
            Assert.Equal("refused", problem?.Code);
            Assert.Contains(reason, problem!.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("must be committed", problem.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("git clone --no-local", problem.Message, StringComparison.Ordinal);
            Assert.EndsWith("Nothing changed.", problem.Message, StringComparison.Ordinal);
            Assert.Empty(fixture.Requests);
            Assert.Equal(before, Snapshot(root, exclude: [".git"]));
            Assert.False(Directory.Exists(Path.Combine(clone, UpgradeReturns.RestorePointsDirectory)));
            return;
        }

        Assert.True(problem is null, problem?.Message);
        Assert.NotNull(response);
        Assert.Equal(!check, response.Applied);
        Assert.Contains($"pre-upgrade commit {commit}", response.Return!.Steps[0], StringComparison.Ordinal);
        bool seen = layout == "nested";
        if (!seen)
            Assert.Contains("The working tree could not be checked for uncommitted changes.", response.Return.Steps[0], StringComparison.Ordinal);
        if (check) return;

        // Each place that keeps the answer says clean only when the tree was seen to be clean.
        UpgradeRestorePoint point = response.Return.RestorePoint!;
        Assert.Equal((commit, seen), (point.Commit, point.Clean));
        string tree = seen ? "clean" : "not-checked";
        Assert.Equal(tree, (string?)JsonSerializer.SerializeToNode(point, ProtocolJson.Options)!["workingTree"]);
        JsonNode described = JsonNode.Parse(File.ReadAllBytes(Path.Combine(point.Directory, "restore-point.json")))!;
        Assert.Equal((seen, tree), ((bool)described["clean"]!, (string?)described["workingTree"]));
        string changes = service.Session.Load().OfType("migration").Single().Body.GetProperty("changes").GetRawText();
        Assert.Contains(seen ? $"estate commit {commit} and this machine" : $"estate commit {commit} with a working tree that could not be checked and this machine",
            changes, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ThePinIsReadOnceMoreWhenGitPackedItsObjectsMeanwhile(int vanished)
    {
        using var estate = new TestEstate(recordFormat: 3);
        estate.AdmitFileSigner();
        await UpgradeReturnFixture.InitRepository(estate.Root);
        await UpgradeReturnFixture.Commit(estate.Root, "Before upgrade");
        string[] before = Snapshot(estate.Root, exclude: [".git"]);
        using var releases = new PublishedReleaseFixture();
        using var client = new HttpClient(releases);
        using EstateService service = EstateService.OpenForUpgrade(estate.Root);
        service.DependencyBuild = releases.Build;
        service.DependencyPlatform = "linux-x64";
        var source = new PackedWhileRead(vanished);
        service.Providers = new() { VericairnReleases = new GitHubReleaseSource(client) };
        service.Providers.Register(source);

        (UpgradeResponse? response, Problem? problem) = service.Upgrade(new(PublishedReleaseFixture.Version, estate.OperatorId, Check: false) { OneWay = true });

        Assert.Equal(2, source.Readings);
        if (vanished == 1)
        {
            Assert.True(response?.Applied == true, problem?.Message);
            return;
        }
        Assert.Null(response);
        Assert.Contains("the entry is unavailable", problem!.Message, StringComparison.Ordinal);
        Assert.EndsWith("Nothing changed.", problem.Message, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot(estate.Root, exclude: [".git"]));
    }

    // Git's background maintenance packs the loose objects and removes their folders, also while they are read.
    private sealed class PackedWhileRead(int vanished) : ISourceAdapter, ISourceHeadFiles
    {
        private readonly GitCommandAdapter git = new();

        internal int Readings { get; private set; }

        public ProviderDescriptor Descriptor => git.Descriptor;

        public bool IsRepository(string path) => git.IsRepository(path);

        public RepositoryObservation Inspect(string path) => git.Inspect(path);

        SourceHeadFiles? ISourceHeadFiles.ReadFilesAtHead(string root, IReadOnlyList<string> paths) => ++Readings <= vanished
            ? throw new ProviderRefusedException("Could not read the Git metadata at \"2d\": the entry is unavailable.", new DirectoryNotFoundException())
            : ((ISourceHeadFiles)git).ReadFilesAtHead(root, paths);
    }

    [Theory]
    [InlineData("manifest", true)]
    [InlineData("manifest", false)]
    [InlineData("observation", true)]
    [InlineData("observation", false)]
    [InlineData("unborn", true)]
    [InlineData("unborn", false)]
    public async Task ARepositoryUpgradeRefusesAnUncommittedPresentPinBeforeWriting(string dirty, bool check)
    {
        TestPrerequisites.RequireGit();
        using var scratch = new TestEstate();
        using var previous = new PublishedReleaseFixture("9.1.0");
        VerifiedRelease oldRelease = await previous.VerifyAsync();
        string root = Path.Combine(scratch.Root, "dependent");
        var initialized = EstateInitializer.Initialize(root, new EstateInitialization("Example", "example", "Use a published dependency.",
            "Operator", "Example", null, VerifiedRelease.Repository, PublishedReleaseFixture.Commit) { Release = oldRelease });
        EstateModel current = EstateLoader.Load(root);
        string observation = Assert.Single(current.OfType("observation")).ExpectedPath;
        string changed = dirty == "observation" ? observation : EstateLayout.ManifestPath;

        Git(root, "init", "-q", "-b", "main");
        Git(root, "config", "core.autocrlf", "false");
        Git(root, "add", "-A");
        if (dirty == "observation") Git(root, "rm", "--cached", "--", observation);
        if (dirty != "unborn")
            Git(root, "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "The estate before the upgrade");
        if (dirty == "manifest")
        {
            string path = Path.Combine(root, EstateLayout.ManifestPath);
            JsonNode manifest = JsonNode.Parse(File.ReadAllBytes(path))!;
            manifest["vericairn"]!["channel"] = "prerelease";
            File.WriteAllBytes(path, CanonicalJson.SerializePrettyUtf8(JsonSerializer.SerializeToElement(manifest)));
        }
        Assert.False(EstateLoader.Load(root).Findings.HasErrors);

        using var fixture = new PublishedReleaseFixture();
        using var client = new HttpClient(fixture);
        using EstateService service = EstateService.OpenForUpgrade(root);
        service.DependencyBuild = fixture.Build;
        service.DependencyPlatform = "linux-x64";
        service.Providers = new() { VericairnReleases = new GitHubReleaseSource(client) };
        service.Providers.Register(new GitCommandAdapter());
        string clone = Path.GetDirectoryName(service.Session.Live.Path)!;
        string[] before = Snapshot(root, exclude: [".git"]);
        string[] state = Directory.Exists(clone) ? StateSnapshot(clone) : [];
        (UpgradeResponse? response, Problem? refusal) = service.Upgrade(new(PublishedReleaseFixture.Version,
            check ? null : initialized.Operator.Id, check) { OneWay = true });

        Assert.Null(response);
        Assert.NotNull(refusal);
        Assert.Equal("refused", refusal.Code);
        Assert.Contains($"Commit {changed}", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot(root, exclude: [".git"]));
        Assert.Equal(state, Directory.Exists(clone) ? StateSnapshot(clone) : []);
        Assert.False(Directory.Exists(Path.Combine(clone, UpgradeReturns.RestorePointsDirectory)));
        Assert.Empty(fixture.Requests);
    }

    // The clone's state, leaving out shared-memory files, which a reader of a database held open may rewrite.
    private static string[] StateSnapshot(string clone) => [.. Snapshot(clone).Where(entry => !entry.Split(':')[0].EndsWith("-shm", StringComparison.Ordinal))];

    private static void CreateDatabase(string path, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    // Opens the estate writable, as a command or daemon before the upgrade did, so the clone's live store holds its records and
    // metadata, and an observer beside it; closed, it leaves the live store alone on disk. Returns the clone's directory.
    private static string PopulateLiveStore(EstateLineFixture f)
    {
        string clone;
        using (EstateService api = EstateService.Open(f.Estate.Root))
        {
            Assert.False(api.Session.Load().Findings.HasErrors);
            Assert.True(api.ObserverDeclare(new(f.Estate.OperatorId, "ci-main", "ci", 3600, 900)).Ok);
            clone = Path.GetDirectoryName(api.Session.Live.Path)!;
        }

        Assert.True(File.Exists(Path.Combine(clone, "live.db")));
        Assert.False(File.Exists(Path.Combine(clone, "live.db-wal")));
        return clone;
    }

    private static void AdmitFirstDevice(EstateLineFixture f)
    {
        using EstateService api = EstateService.Open(f.Estate.Root);
        string device = api.DeviceCreate(new DeviceCreateRequest(f.Estate.OperatorId, "Operator's laptop", "file")).Written!.Id;
        Assert.True(api.DeviceAdmit(new AdmitRequest(device, f.Estate.OperatorId, "The first authority.")).Ok);
    }

    [Theory]
    [InlineData("0.9.2", "0.9.2", 0)]
    [InlineData("0.9.2-rc.1", "0.9.2", -1)]
    [InlineData("0.10.0", "0.9.2", 1)]
    [InlineData("0.9.1", "0.9.2", -1)]
    [InlineData("1.0.0+0123456", "0.9.2", 1)]
    public void AReleaseReadsWhatItsOwnOrALaterReleaseIntroducedAndAPrereleaseDoesNot(string version, string release, int order) =>
        Assert.Equal(order, Math.Sign(UpgradeReturns.Compare(version, release)));

    // The repository's files, leaving out the directories named (git's own, and the clone's working directory the runtime keeps). Each is
    // read sharing write and delete, as Windows requires beside a runtime that holds the live store or its lock open for writing.
    private static string[] Snapshot(string root, string[]? exclude = null) => [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Where(file => exclude is null || !exclude.Contains(Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0], StringComparer.Ordinal))
        .Select(file => Path.GetRelativePath(root, file) + ":" + Hash(file)).Order(StringComparer.Ordinal)];

    private static string Hash(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static string Git(string directory, params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        RepositoryProgramProbe.Allowlist(info);
        using Process process = Process.Start(info)!;
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error);
        return output.Trim();
    }
}

/// <summary>From 0.9.5 (FIX-174): what a restore point's exported databases hold, read from disposable copies of them.</summary>
public static class RestorePointInspection
{
    /// <summary>
    /// Every table's rows in the database, read from a copy of it and its write-ahead log, so nothing is created beside it; the copy must
    /// pass SQLite's integrity check. A virtual table keeps its rows in shadow tables, which are counted instead.
    /// </summary>
    public static IReadOnlyDictionary<string, long> Rows(string database)
    {
        string directory = Directory.CreateTempSubdirectory("vericairn-restore-point-").FullName;
        try
        {
            string copy = Path.Combine(directory, "copy.db");
            File.Copy(database, copy);
            if (File.Exists(database + "-wal")) File.Copy(database + "-wal", copy + "-wal");
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = copy, Pooling = false }.ToString());
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA integrity_check;";
            Assert.Equal("ok", command.ExecuteScalar());
            var tables = new List<string>();
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND sql NOT LIKE 'CREATE VIRTUAL TABLE%' ORDER BY name;";
            using (SqliteDataReader reader = command.ExecuteReader())
                while (reader.Read()) tables.Add(reader.GetString(0));
            var rows = new SortedDictionary<string, long>(StringComparer.Ordinal);
            foreach (string table in tables)
            {
                command.CommandText = $"SELECT COUNT(*) FROM \"{table}\";";
                rows[table] = (long)command.ExecuteScalar()!;
            }

            return rows;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Damages an exported copy as a test forces its export to fail: deleted, emptied, a row short, or truncated.</summary>
    public static void Damage(string copy, string damage)
    {
        switch (damage)
        {
            case "deleted":
                File.Delete(copy);
                break;
            case "emptied":
                File.WriteAllBytes(copy, []);
                break;
            case "short":
                using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = copy, Pooling = false }.ToString()))
                {
                    connection.Open();
                    using SqliteCommand command = connection.CreateCommand();
                    command.CommandText = "DELETE FROM files WHERE rowid = (SELECT MIN(rowid) FROM files);";
                    Assert.Equal(1, command.ExecuteNonQuery());
                }

                break;
            case "truncated":
                using (var stream = new FileStream(copy, FileMode.Open, FileAccess.Write))
                    stream.SetLength(4096);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(damage), damage, null);
        }
    }
}
