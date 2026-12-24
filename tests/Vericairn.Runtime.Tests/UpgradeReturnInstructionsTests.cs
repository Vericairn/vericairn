// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub.Releases;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Records.Updates;
using Vericairn.Runtime.Events;
using Vericairn.Runtime.Objects;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Upgrade;

namespace Vericairn.Runtime.Tests;

[Collection("upgrade")]
public sealed partial class UpgradeReturnInstructionsTests
{
    internal const string Resource = """{"kind":"service","name":"NAME","role":"A return test service.","location":{"url":"https://example.invalid/site"},"visibility":"public"}""";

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

    [Theory]
    [InlineData(false, false, null)]
    [InlineData(true, false, null)]
    [InlineData(true, true, null)]
    [InlineData(true, false, "missing-database")]
    [InlineData(true, false, "missing-document")]
    [InlineData(true, false, "partial-move")]
    [InlineData(true, false, "partial-copy")]
    [InlineData(false, false, "bootstrap-only")]
    public async Task LocalReturnRestoresTheOriginalPinAndKeepsLaterRecordsObjectsAndEvents(
        bool withDocumentEdit, bool legacy, string? interruption = null)
    {
        using var scratch = new TestEstate(recordFormat: 2);
        scratch.AdmitFileSigner();
        string root = Path.Combine(scratch.Root, "local estate's operator\u2019s files");
        using var previous = new PublishedReleaseFixture("9.1.0");
        previous.Build = previous.Build with { Reads = [1, 2], Writes = 2 };
        VerifiedRelease release = await previous.VerifyAsync();
        string op = scratch.OperatorId;
        AuthoredRecord observation = RecordAuthor.Create(new RecordDraft("observation", op, release.ObservationBody(),
            scratch.Estate.Reference, At: release.ObservedAt, Format: 2));
        var artifacts = new JsonObject();
        foreach (ReleaseArchive archive in release.Archives.Where(archive => archive.Name == ReleaseArchive.FileName(release.Build.Version, archive.Platform)))
            artifacts[archive.Platform] = archive.Hash;
        string manifest = Path.Combine(root, EstateLayout.ManifestPath);
        Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
        var earlierManifest = new JsonObject
        {
            ["format"] = EstateManifest.Format1,
            ["estate"] = scratch.Estate.Id,
            ["recordFormat"] = scratch.RecordFormat,
            ["profile"] = "local-only",
            ["vericairn"] = new JsonObject
            {
                ["mode"] = "release", ["repository"] = VerifiedRelease.Repository, ["version"] = release.Build.Version,
                ["artifacts"] = artifacts, ["release"] = PolicyFixture.Ref(observation.Envelope),
            },
        };
        byte[] originalManifest = CanonicalJson.SerializePrettyUtf8(PolicyFixture.Element(earlierManifest));
        File.WriteAllBytes(manifest, originalManifest);
        using (EstateSession writer = EstateSession.Open(root))
        {
            foreach (RecordFile file in EstateLoader.EnumerateRecordFiles(scratch.Root))
                writer.Live.Put(file.Path, file.Bytes);
            writer.Write(observation);
        }

        string clone;
        string earlier;
        using (EstateService before = EstateService.Open(root))
        {
            clone = Path.GetDirectoryName(before.Session.Live.Path)!;
            before.EnableEvents(clone);
            earlier = Write(before, op, "Before").Id;
            before.DeriveEvents();
        }

        var commands = new ReturnShell(scratch.Root, root, bootstrapOnly: interruption == "bootstrap-only");
        string notes = Path.Combine(root, FileMigration.ExistingFile);
        byte[] notesBefore = "Work already in progress.\r\nSecond line.\n"u8.ToArray();
        if (withDocumentEdit) File.WriteAllBytes(notes, notesBefore);
        string? earlierFiles = null;
        if (legacy)
        {
            earlierFiles = Path.Combine(scratch.Root, "pre-upgrade estate backup");
            string backup = Path.Combine(earlierFiles, EstateLayout.ManifestPath);
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            File.Copy(manifest, backup);
        }

        bool stageFiles = withDocumentEdit && !legacy;
        var migration = new FileMigration();
        using IDisposable? migrations = stageFiles ? EstateUpgrade.UseMigrations([migration]) : null;
        string created = Path.Combine(root, FileMigration.NewFile);
        UpgradeReturn preview = Upgrade(root, op, check: true);
        if (stageFiles)
        {
            Assert.Equal(notesBefore, File.ReadAllBytes(notes));
            Assert.False(File.Exists(created));
        }

        UpgradeReturn applied = Upgrade(root, op, check: false);
        if (stageFiles)
        {
            Assert.Equal(FileMigration.UpdatedBytes, File.ReadAllBytes(notes));
            Assert.Equal(FileMigration.CreatedBytes, File.ReadAllBytes(created));
        }

        // A local-only estate has no working tree that anything saw.
        Assert.Equal((null, false), (applied.RestorePoint!.Commit, applied.RestorePoint.Clean));
        string point = applied.RestorePoint.Directory;
        if (legacy)
        {
            // Older restore points held only the state inventory and never copied estate files.
            string description = Path.Combine(point, "restore-point.json");
            JsonObject metadata = JsonNode.Parse(File.ReadAllText(description))!.AsObject();
            Assert.True(metadata.Remove("estateFiles"));
            Assert.True(metadata.Remove("estateFilesHash"));
            File.WriteAllText(description, metadata.ToJsonString());
            File.Delete(Path.Combine(point, UpgradeReturns.EstatePathsFileName));
            File.Delete(Path.Combine(point, "estate-copies"));
            Directory.Delete(Path.Combine(point, "estate-files"), recursive: true);
        }
        RecordWritten later;
        RecordWritten checkpoint;
        string cursor;
        string objectHash;
        using (EstateService upgraded = EstateService.Open(root))
        {
            upgraded.EnableEvents(clone);
            later = Write(upgraded, op, "Later");
            Assert.Equal(3, upgraded.Session.Load().ById[later.Id].Format);
            (HistoryCheckpointResponse? plan, Problem? checkProblem) = upgraded.HistoryCheckpoint(new(null, Adopt: true, Check: true));
            Assert.Null(checkProblem);
            (HistoryCheckpointResponse? adopted, Problem? problem) = upgraded.HistoryCheckpoint(new(op, Adopt: true, ExpectPlan: plan!.PlanHash));
            Assert.True(adopted?.Applied == true, problem?.Message);
            checkpoint = adopted!.Written!;
            upgraded.DeriveEvents();
            cursor = upgraded.Events().Cursor;
            objectHash = upgraded.Session.Objects.Put("An object written after upgrade."u8);
        }

        string[] companions = withDocumentEdit && !legacy
            ? [.. new[] { "live.db", "objects.db", EventJournal.FileName }
                .SelectMany(name => SqliteExport.Sidecars.Select(suffix => name + suffix))]
            : [];
        // An empty, closed companion is enough here. The records and objects themselves are real SQLite data.
        foreach (string companion in companions) File.WriteAllBytes(Path.Combine(clone, companion), []);

        string retained = Path.Combine(point, "after-upgrade");
        if (interruption is "missing-database" or "missing-document")
        {
            string missingName = interruption == "missing-database" ? "live.db" : FileMigration.ExistingFile;
            string missing = Path.Combine(point, interruption == "missing-database" ? "state" : "estate-files", missingName);
            Assert.True(File.Exists(missing));
            File.Delete(missing);
            byte[] liveBefore = File.ReadAllBytes(Path.Combine(clone, "live.db"));
            byte[] upgradedManifest = File.ReadAllBytes(manifest);

            ProcessResult refused = await commands.RunReturn(applied, earlierFiles);

            Assert.NotEqual(0, refused.ExitCode);
            AssertRefusalNames(missingName, refused);
            Assert.Equal(liveBefore, File.ReadAllBytes(Path.Combine(clone, "live.db")));
            Assert.Equal(upgradedManifest, File.ReadAllBytes(manifest));
            Assert.True(File.Exists(Path.Combine(clone, EventJournal.FileName)));
            Assert.Equal(FileMigration.UpdatedBytes, File.ReadAllBytes(notes));
            Assert.Equal(FileMigration.CreatedBytes, File.ReadAllBytes(created));
            return;
        }

        if (interruption == "partial-move")
        {
            string heldManifest = Path.Combine(retained, "estate-files", EstateLayout.ManifestPath);
            Directory.CreateDirectory(Path.GetDirectoryName(heldManifest)!);
            File.Move(manifest, heldManifest);
            File.Move(Path.Combine(clone, "live.db"), Path.Combine(retained, "live.db"));
        }
        if (interruption == "partial-copy")
        {
            ProcessResult moved = await commands.RunReturn(applied, throughStep: step =>
                step.StartsWith("Move the present local state", StringComparison.Ordinal));
            Assert.True(moved.ExitCode == 0, moved.Error);
            Assert.True(File.Exists(Path.Combine(retained, "moves-complete")));
            File.Copy(Path.Combine(point, "state", "live.db"), Path.Combine(clone, "live.db"));
            File.Copy(Path.Combine(point, "estate-files", EstateLayout.ManifestPath), manifest);
        }

        await commands.Follow(applied, earlierFiles);
        Assert.Equal(preview.Steps, applied.Steps);
        Assert.Equal(originalManifest, File.ReadAllBytes(manifest));
        if (withDocumentEdit) Assert.Equal(notesBefore, File.ReadAllBytes(notes));
        Assert.False(File.Exists(Path.Combine(clone, EventJournal.FileName)));
        if (stageFiles)
        {
            Assert.False(File.Exists(created));
            string copies = Path.Combine(retained, "estate-files");
            Assert.Equal(FileMigration.UpdatedBytes, File.ReadAllBytes(Path.Combine(copies, FileMigration.ExistingFile)));
            Assert.Equal(FileMigration.CreatedBytes, File.ReadAllBytes(Path.Combine(copies, FileMigration.NewFile)));
            Assert.Equal(1, migration.Applied);
        }

        Assert.True(File.Exists(Path.Combine(retained, EventJournal.FileName)));
        foreach (string companion in companions)
        {
            Assert.False(File.Exists(Path.Combine(clone, companion)));
            Assert.Equal(0, new FileInfo(Path.Combine(retained, companion)).Length);
        }

        using (var saved = new LiveStore(Path.Combine(retained, "live.db"), readOnly: true))
        {
            List<RecordEnvelope> preserved = [
                .. saved.Files().Select(record =>
                {
                    var findings = new FindingList();
                    RecordEnvelope? envelope = RecordParser.Parse(record.Bytes, record.Path, findings);
                    Assert.False(findings.HasErrors);
                    return Assert.IsType<RecordEnvelope>(envelope);
                }),
            ];
            Assert.Contains(preserved, record => record.Id == later.Id && record.Format == 3);
            Assert.NotEmpty(Assert.Single(preserved, record => record.Id == checkpoint.Id).Signatures);
        }

        using (var saved = new SqliteObjectStore(Path.Combine(retained, "objects.db"), readOnly: true))
            Assert.Equal("An object written after upgrade."u8.ToArray(), saved.Read(objectHash));

        using IDisposable earlierReader = RecordFormats.ReadThrough(previous.Build.Writes);
        using EstateService returned = EstateService.Open(root);
        Assert.Equal("release 9.1.0", returned.Session.Manifest.Describe());
        Assert.Contains(earlier, returned.Session.Load().ById.Keys);
        Assert.DoesNotContain(later.Id, returned.Session.Load().ById.Keys);
        Assert.Null(returned.Session.Objects.Read(objectHash));
        returned.EnableEvents(clone);
        for (int i = 0; i < 6; i++)
        {
            Write(returned, op, $"Returned {i}");
            returned.DeriveEvents();
        }

        Assert.True(returned.Events(cursor).Reset);
    }

    [Theory]
    [InlineData(false, false, true, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, true, false)]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, false, true)]
    public async Task RepositoryReturnRemovesLaterCheckpointsAndUnknownFormatsWithoutLosingTheirRecords(
        bool adoptedHistory, bool dirty, bool committed, bool committedOnlyLaterRecord)
    {
        using HistoryTriggerTests.Fixture? history = adoptedHistory ? new() : null;
        using TestEstate? plain = adoptedHistory ? null : new(recordFormat: 2);
        TestEstate estate = history?.Records.Estate ?? plain!;
        history?.Api.Dispose();
        if (plain is not null) plain.AdmitFileSigner();

        string root = estate.Root;
        string op = estate.OperatorId;
        await Git(root, "init", "-q", "-b", "main");
        await Git(root, "config", "core.autocrlf", "false");
        await Git(root, "config", "commit.gpgsign", "false");
        var commands = new ReturnShell(Path.Combine(root, ".git", "return-fixture"), root);
        string clone;
        using (EstateService before = EstateService.Open(root))
        {
            clone = Path.GetDirectoryName(before.Session.Live.Path)!;
            before.EnableEvents(clone);
            before.DeriveEvents();
        }

        string notes = Path.Combine(root, "operator notes.txt");
        string untracked = Path.Combine(root, "untracked notes.txt");
        File.WriteAllText(notes, "Committed before upgrade.");
        await Commit(root, "Before upgrade");
        byte[] manifestBefore = File.ReadAllBytes(Path.Combine(root, EstateLayout.ManifestPath));
        if (dirty)
        {
            File.WriteAllText(notes, "Edited before upgrade.");
            File.WriteAllText(untracked, "Untracked before upgrade.");
        }

        UpgradeReturn preview = Upgrade(root, op, check: true, history?.MemoryHome);
        UpgradeReturn applied = Upgrade(root, op, check: false, history?.MemoryHome);
        if (committed) await Commit(root, "Apply the upgrade", "records", "estate");
        string? upgradeCommit = committed ? await Git(root, "rev-parse", "HEAD") : null;
        RecordWritten later;
        RecordWritten? checkpoint = null;
        string cursor;
        using (EstateService upgraded = EstateService.Open(root))
        {
            upgraded.HistoryMemoryHome = history?.MemoryHome;
            upgraded.EnableEvents(clone);
            later = Write(upgraded, op, "After upgrade");
            Assert.Equal(3, upgraded.Session.Load().ById[later.Id].Format);
            if (adoptedHistory)
            {
                (HistoryCheckpointResponse? saved, Problem? problem) = upgraded.HistoryCheckpoint(new(op));
                Assert.True(saved?.Applied == true, problem?.Message);
                checkpoint = saved!.Written!;
            }
            upgraded.DeriveEvents();
            cursor = upgraded.Events().Cursor;
        }

        const string unrelatedPath = "book outline.txt";
        if (committed)
        {
            await Commit(root, "Work after upgrade", "records", "estate", "objects");
            File.WriteAllText(Path.Combine(root, unrelatedPath), "An edit unrelated to the estate's records.");
            await Commit(root, "Edit the outline", unrelatedPath);
        }

        if (committedOnlyLaterRecord)
        {
            await CommitPaths(root, "Commit only the later record", later.Path);
            await Commit(root, "Commit the upgrade separately", "records", "estate");
            upgradeCommit = await Git(root, "rev-parse", "HEAD");
        }
        if (dirty)
        {
            // Simulate a filesystem and Git configuration where a same-size edit can match the index's cached stat data.
            await Git(root, "config", "core.trustctime", "false");
            await Git(root, "config", "core.checkStat", "minimal");
            DateTime cachedTime = DateTime.UtcNow.AddMinutes(-1);
            File.WriteAllText(notes, "Staged before upgrade.");
            File.SetLastWriteTimeUtc(notes, cachedTime);
            await Git(root, "add", "--", "operator notes.txt");
            File.WriteAllText(notes, "Edited before upgrade.");
            File.SetLastWriteTimeUtc(notes, cachedTime);
        }
        string upgradedTip = await Git(root, "rev-parse", "HEAD");
        UpgradeRestorePoint point = applied.RestorePoint!;
        Assert.Equal(!dirty, point.Clean);
        string retainedCommit = "vericairn-after-upgrade-" + point.Id;
        await commands.Follow(applied, upgradeCommit: upgradeCommit, wantedRecord: adoptedHistory ? later.Path : null);
        Assert.Equal(preview.Steps, applied.Steps);
        Assert.Equal(manifestBefore, File.ReadAllBytes(Path.Combine(root, EstateLayout.ManifestPath)));
        Assert.Equal(upgradedTip, await Git(root, "rev-parse", retainedCommit + "^1"));
        Assert.Equal(upgradedTip, await Git(root, "rev-parse", "HEAD^"));
        Assert.Equal($"Returned from restore point {point.Id}", await Git(root, "log", "-1", "--format=%s"));
        Assert.Empty(await Git(root, "stash", "list"));
        if (committed)
            Assert.Equal("An edit unrelated to the estate's records.", File.ReadAllText(Path.Combine(root, unrelatedPath)));
        Assert.Equal(later.Id, await ReadRecord(root, retainedCommit, later.Path));
        if (checkpoint is not null) Assert.Equal(checkpoint.Id, await ReadRecord(root, retainedCommit, checkpoint.Path));

        if (dirty)
        {
            Assert.Equal("Edited before upgrade.", await Git(root, "show", retainedCommit + ":operator notes.txt"));
            Assert.Equal("Staged before upgrade.", await Git(root, "show", retainedCommit + "^2:operator notes.txt"));
            Assert.Equal("Staged before upgrade.", await Git(root, "show", ":operator notes.txt"));
            Assert.Equal("Untracked before upgrade.", await Git(root, "show", retainedCommit + ":untracked notes.txt"));
            Assert.Equal("Edited before upgrade.", File.ReadAllText(notes));
            Assert.Equal("Untracked before upgrade.", File.ReadAllText(untracked));
        }

        using IDisposable earlierReader = RecordFormats.ReadThrough(adoptedHistory ? 3 : 2);
        using EstateService returned = EstateService.Open(root);
        Assert.Equal(adoptedHistory ? 3 : 2, returned.Session.Manifest.RecordFormat);
        EstateModel model = returned.Session.Load();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        Assert.Equal(adoptedHistory, model.ById.ContainsKey(later.Id));
        if (checkpoint is not null) Assert.DoesNotContain(checkpoint.Id, model.ById.Keys);
        Assert.False(File.Exists(Path.Combine(clone, EventJournal.FileName)));
        returned.EnableEvents(clone);
        Write(returned, op, "After return");
        returned.DeriveEvents();
        Assert.True(returned.Events(cursor).Reset);
    }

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
        UpgradeReturn applied = Upgrade(root, op, check: false);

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

    [Theory]
    [InlineData(null)]
    [InlineData("working")]
    [InlineData("staged")]
    public async Task RepositoryReturnResumesOrRefusesANewVersionWithoutRewritingTheSavedBranch(string? newVersion)
    {
        using var estate = new TestEstate(recordFormat: 2);
        estate.AdmitFileSigner();
        string root = estate.Root;
        string op = estate.OperatorId;
        ReturnShell commands = await InitRepository(root);
        const string selected = "estate/return fixture.txt";
        string file = Path.Combine(root, selected);
        File.WriteAllText(file, "Earlier.");
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = Upgrade(root, op, check: false);
        File.WriteAllText(file, "Head.");
        await Commit(root, "Commit the upgrade");
        string oldHead = await Git(root, "rev-parse", "HEAD");
        File.WriteAllText(file, "Staged.");
        await Git(root, "add", "--", selected);
        File.WriteAllText(file, "Working.");

        string hook = Path.Combine(root, ".git", "hooks", "reference-transaction");
        Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
        ReturnShell.WriteExecutable(hook, """
            #!/bin/sh
            test "$1" = prepared || exit 0
            while read -r old new ref; do
              if test "$ref" = refs/heads/main; then
                printf '%s\n' 'Fixture interrupted the return commit.' >&2
                exit 1
              fi
            done
            """.ReplaceLineEndings("\n") + "\n");
        ProcessResult interrupted = await commands.RunReturn(applied, upgradeCommit: oldHead);
        File.Delete(hook);

        Assert.NotEqual(0, interrupted.ExitCode);
        Assert.Contains("Fixture interrupted the return commit", interrupted.Error, StringComparison.Ordinal);
        Assert.Equal(oldHead, await Git(root, "rev-parse", "HEAD"));
        string saved = "vericairn-after-upgrade-" + applied.RestorePoint!.Id;
        string savedTip = await Git(root, "rev-parse", saved);
        Assert.Equal(oldHead, await Git(root, "rev-parse", saved + "^1"));
        Assert.Equal("Staged.", await Git(root, "show", saved + "^2:" + selected));
        Assert.Equal("Working.", await Git(root, "show", saved + ":" + selected));

        if (newVersion is not null)
        {
            File.WriteAllText(file, "New after interruption.");
            if (newVersion == "staged")
            {
                await Git(root, "add", "--", selected);
                File.WriteAllText(file, "Working.");
            }
            string index = await Git(root, "show", ":" + selected);
            string live = File.ReadAllText(file);

            ProcessResult refused = await commands.RunReturn(applied, upgradeCommit: oldHead);

            Assert.NotEqual(0, refused.ExitCode);
            AssertRefusalNames(selected, refused);
            Assert.Contains("Copy that version aside", refused.Output + refused.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("restore", refused.Output + refused.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(oldHead, await Git(root, "rev-parse", "HEAD"));
            Assert.Equal(savedTip, await Git(root, "rev-parse", saved));
            Assert.Equal(index, await Git(root, "show", ":" + selected));
            Assert.Equal(live, File.ReadAllText(file));
            await Git(root, "restore", "--source=" + saved, "--staged", "--worktree", "--", selected);
        }

        await commands.Follow(applied, upgradeCommit: oldHead);
        Assert.Equal("Earlier.", File.ReadAllText(file));
        Assert.Equal(savedTip, await Git(root, "rev-parse", saved));
        Assert.Equal(oldHead, await Git(root, "rev-parse", "HEAD^"));
        Assert.Empty(await Git(root, "stash", "list"));

        using IDisposable earlierReader = RecordFormats.ReadThrough(2);
        RecordWritten returned;
        using (EstateService earlier = EstateService.Open(root))
            returned = Write(earlier, op, "Written after the first return");
        await CommitPaths(root, "Keep the earlier writer's new record", returned.Path);
        string returnedHead = await Git(root, "rev-parse", "HEAD");
        await commands.Follow(applied, upgradeCommit: oldHead);

        Assert.Equal(returnedHead, await Git(root, "rev-parse", "HEAD"));
        Assert.Equal(savedTip, await Git(root, "rev-parse", saved));
        using EstateService reopened = EstateService.Open(root);
        Assert.Contains(returned.Id, reopened.Session.Load().ById.Keys);
    }

    [Fact]
    public async Task RepositoryReturnRefusesAnUnfinishedMergeBeforeSavingOrChangingAnything()
    {
        using var estate = new TestEstate(recordFormat: 2);
        estate.AdmitFileSigner();
        string root = estate.Root;
        ReturnShell commands = await InitRepository(root);
        const string notes = "editor notes.txt";
        string file = Path.Combine(root, notes);
        File.WriteAllText(file, "Common.");
        await Commit(root, "Before upgrade");
        UpgradeReturn applied = Upgrade(root, estate.OperatorId, check: false);
        await Commit(root, "Commit the upgrade");
        string upgraded = await Git(root, "rev-parse", "HEAD");
        await Git(root, "branch", "other");
        File.WriteAllText(file, "Main.");
        await CommitPaths(root, "Work on main", notes);
        await Git(root, "switch", "other");
        File.WriteAllText(file, "Other.");
        await CommitPaths(root, "Work on other", notes);
        await Git(root, "switch", "main");
        Assert.NotEqual(0, (await RunProcess(root, "git", ["merge", "--no-edit", "other"])).ExitCode);
        string head = await Git(root, "rev-parse", "HEAD");
        string unmerged = await Git(root, "ls-files", "--unmerged");
        string working = File.ReadAllText(file);
        byte[] manifest = File.ReadAllBytes(Path.Combine(root, EstateLayout.ManifestPath));

        ProcessResult refused = await commands.RunReturn(applied, upgradeCommit: upgraded);

        Assert.NotEqual(0, refused.ExitCode);
        Assert.Contains("finish or abort the merge", refused.Output + refused.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await Git(root, "branch", "--list", "vericairn-after-upgrade-*"));
        Assert.Equal(head, await Git(root, "rev-parse", "HEAD"));
        Assert.Equal(unmerged, await Git(root, "ls-files", "--unmerged"));
        Assert.Equal(working, File.ReadAllText(file));
        Assert.Equal(manifest, File.ReadAllBytes(Path.Combine(root, EstateLayout.ManifestPath)));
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
        UpgradeReturn applied = Upgrade(root, op, check: false);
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
        UpgradeReturn applied = Upgrade(root, op, check: false);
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

    internal static RecordWritten WriteWorkOrder(EstateService estate, string op, string key)
    {
        JsonObject body = new()
        {
            ["key"] = key, ["kind"] = "ordinary", ["title"] = "Return test work",
            ["intent"] = "Test record custody.", ["scope"] = new JsonArray("Test the returned estate."),
            ["exitQuestion"] = "Can the earlier estate open and write?",
            ["inputs"] = new JsonArray(), ["deliverables"] = new JsonArray("A test result."),
        };
        WriteOutcome written = estate.NewRecord(new("work-order", op, PolicyFixture.Element(body)));
        Assert.True(written.Ok, written.Problem?.Message);
        return written.Written!;
    }

    internal static async Task<ReturnShell> InitRepository(string root, string? estateRoot = null)
    {
        TestPrerequisites.RequireGit();
        await Git(root, "init", "-q", "-b", "main");
        await Git(root, "config", "core.autocrlf", "false");
        await Git(root, "config", "commit.gpgsign", "false");
        await KeepObjects(root);
        return new ReturnShell(Path.Combine(root, ".git", "return-fixture"), estateRoot ?? root);
    }

    // Windows PowerShell needs about half a minute for each run of the printed return, and a hosted job has an hour.
    internal static void OnWindowsRunOnly(bool row) => Assert.SkipWhen(OperatingSystem.IsWindows() && !row,
        "Windows runs one row for each kind of printed command. Its other rows run the same commands on another history.");

    // Git can repack a repository in the background after a commit, while a test reads or writes its objects.
    internal static async Task KeepObjects(string repository)
    {
        await Git(repository, "config", "maintenance.auto", "false");
        await Git(repository, "config", "gc.auto", "0");
    }

    internal static async Task CommitPaths(string root, string message, params string[] paths)
    {
        await Git(root, ["add", "--", .. paths]);
        await Git(root, ["commit", "-q", "-m", message, "--only", "--", .. paths]);
    }

    internal static RecordWritten Pin(string root, string op, string path)
    {
        using EstateService estate = EstateService.Open(root);
        DocumentPinResponse pin = estate.DocumentPin(new(path, op, "Pin the guide."));
        Assert.True(pin.Ok, pin.Problem?.Message);
        return pin.Written!;
    }

    internal static UpgradeReturn Upgrade(string root, string op, bool check, string? historyMemory = null)
    {
        using var releases = new PublishedReleaseFixture();
        using var client = new HttpClient(releases);
        using EstateService service = EstateService.OpenForUpgrade(root);
        service.HistoryMemoryHome = historyMemory;
        service.DependencyBuild = releases.Build;
        service.DependencyPlatform = "linux-x64";
        service.Providers = new ProviderRegistry { VericairnReleases = new GitHubReleaseSource(client) };
        service.Providers.Register(new GitCommandAdapter());
        (UpgradeResponse? response, Problem? problem) = service.Upgrade(new(PublishedReleaseFixture.Version, op, check) { OneWay = true });
        Assert.Null(problem);
        Assert.Equal(!check, response!.Applied);
        return response.Return!;
    }

    internal static RecordWritten Write(EstateService service, string op, string name)
    {
        WriteOutcome outcome = service.NewRecord(new NewRecordRequest("resource", op, RunEstate.Json(Resource.Replace("NAME", name, StringComparison.Ordinal))));
        Assert.True(outcome.Ok, outcome.Problem?.Message);
        return outcome.Written!;
    }

    internal static async Task<string> ReadRecord(string root, string commit, string path)
    {
        string bytes = await Git(root, "show", $"{commit}:{path}");
        using JsonDocument record = JsonDocument.Parse(bytes);
        return record.RootElement.GetProperty("id").GetString()!;
    }

    internal static async Task Commit(string root, string message, params string[] paths)
    {
        await Git(root, ["add", "-A", .. paths.Where(path => Path.Exists(Path.Combine(root, path)))]);
        await Git(root, "commit", "-q", "-m", message);
    }

    internal static Task<string> Git(string root, params string[] args) => Run(root, "git",
        ["-c", "core.autocrlf=false", "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", .. args]);

    internal static void AssertRefusalNames(string name, ProcessResult refusal, bool fileSystemPath = false)
    {
        string message = refusal.Output + refusal.Error;
        if (OperatingSystem.IsWindows())
        {
            // Windows PowerShell can wrap a path at a space. Join-Path can also print native separators.
            message = Regex.Replace(message, @"[ \t]*\r?\n[ \t]*", " ");
            if (fileSystemPath)
                message = message.Replace('\\', '/');
        }
        Assert.Contains(name, message, StringComparison.Ordinal);
    }

    internal sealed record ProcessResult(int ExitCode, string Output, string Error);

    private static async Task<string> Run(string root, string program, string[] args)
    {
        ProcessResult result = await RunProcess(root, program, args);
        Assert.True(result.ExitCode == 0, result.Error);
        return result.Output.Trim();
    }

    private static async Task<ProcessResult> RunProcess(string root, string program, string[] args, string? input = null, string? tools = null)
    {
        var info = new ProcessStartInfo(program)
        {
            WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = input is not null, CreateNoWindow = true,
        };
        foreach (string argument in args) info.ArgumentList.Add(argument);
        RepositoryProgramProbe.Allowlist(info);
        if (tools is not null) info.Environment["PATH"] = tools + Path.PathSeparator + info.Environment["PATH"];
        info.Environment["GIT_AUTHOR_NAME"] = "Test";
        info.Environment["GIT_AUTHOR_EMAIL"] = "test@example.invalid";
        info.Environment["GIT_COMMITTER_NAME"] = "Test";
        info.Environment["GIT_COMMITTER_EMAIL"] = "test@example.invalid";
        using Process process = Process.Start(info)!;
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Task<string> output = process.StandardOutput.ReadToEndAsync(cancellation);
        Task<string> error = process.StandardError.ReadToEndAsync(cancellation);
        try
        {
            if (input is not null)
            {
                await process.StandardInput.WriteLineAsync(input);
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(cancellation).WaitAsync(TestTiming.HangTimeout, cancellation);
            await Task.WhenAll(output, error).WaitAsync(TestTiming.HangTimeout, cancellation);
            return new ProcessResult(process.ExitCode, await output, await error);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    private sealed class FileMigration : IRecordFormatMigration
    {
        internal const string ExistingFile = "operator notes.txt";
        internal const string NewFile = "docs/new directory/new upgrade file.txt";

        internal static byte[] UpdatedBytes => "Notes rewritten by the upgrade.\n"u8.ToArray();
        internal static byte[] CreatedBytes => "A file added by the upgrade.\n"u8.ToArray();

        public string Name => "stage-upgrade-return-files";
        public long FromFormat => 2;
        public long ToFormat => 3;
        internal int Applied { get; private set; }

        public void Apply(MigrationContext context)
        {
            Applied++;
            context.Stage(ExistingFile, UpdatedBytes);
            context.Stage(NewFile, CreatedBytes);
        }
    }

    internal sealed class ReturnShell
    {
        private readonly string tools;
        private readonly string root;
        private readonly string previous;

        internal ReturnShell(string folder, string root, bool bootstrapOnly = false)
        {
            this.root = root;
            tools = Path.Combine(folder, "fixture commands");
            Directory.CreateDirectory(tools);
            // The shell reads the printed commands verbatim. Only the two runtime launches are stand-ins;
            // each test opens the restored estate with the earlier reader and exercises a real write below.
            if (OperatingSystem.IsWindows())
            {
                const string launcher = "@echo off\r\nif not exist \"%~2\\estate\\manifest.json\" exit /b 1\r\n";
                File.WriteAllText(Path.Combine(tools, "vericairn.cmd"), bootstrapOnly
                    ? "@echo off\r\necho Bootstrap must stop the runtime. 1>&2\r\nexit /b 1\r\n"
                    : launcher + "if not \"%~3 %~4\"==\"runtime stop\" exit /b 1\r\n");
                previous = Path.Combine(tools, "previous vericairn.cmd");
                File.WriteAllText(previous, launcher + "if \"%~3 %~4\"==\"estate check\" exit /b 0\r\nif not \"%~3 %~4\"==\"runtime start\" exit /b 1\r\n");
                File.WriteAllText(Path.Combine(root, "bootstrap.ps1"),
                    "if (!(Test-Path -LiteralPath (Join-Path $PSScriptRoot 'estate/manifest.json'))) { exit 1 }\n"
                    + "if (($args -join ' ') -notin @('runtime start', 'runtime stop', 'estate check')) { throw 'Unexpected bootstrap arguments.' }\nexit 0\n");
            }
            else
            {
                const string launcher = "#!/bin/sh\n[ -f \"$2/estate/manifest.json\" ] || exit 1\n";
                WriteExecutable(Path.Combine(tools, "vericairn"), bootstrapOnly
                    ? "#!/bin/sh\nprintf '%s\\n' 'Bootstrap must stop the runtime.' >&2\nexit 1\n"
                    : launcher + "[ \"$3 $4\" = 'runtime stop' ]\n");
                previous = Path.Combine(tools, "previous vericairn");
                WriteExecutable(previous, launcher + "[ \"$3 $4\" = 'runtime start' ] || [ \"$3 $4\" = 'estate check' ]\n");
                WriteExecutable(Path.Combine(root, "bootstrap"),
                    "#!/bin/sh\n[ -f estate/manifest.json ] || exit 1\ncase \"$*\" in 'runtime start'|'runtime stop'|'estate check') exit 0 ;; esac\nexit 1\n");
            }
        }

        internal async Task Follow(UpgradeReturn instructions, string? earlierFiles = null, string? upgradeCommit = null,
            string? wantedRecord = null, string? wantedPage = null)
        {
            ProcessResult result = await RunReturn(instructions, earlierFiles, upgradeCommit, wantedRecord, wantedPage);
            Assert.True(result.ExitCode == 0, result.Error + result.Output);
        }

        internal async Task<ProcessResult> RunReturn(UpgradeReturn instructions, string? earlierFiles = null,
            string? upgradeCommit = null, string? wantedRecord = null, string? wantedPage = null,
            Func<string, bool>? throughStep = null, string? stopBefore = null)
        {
            var mandatory = new List<string>();
            bool reachedStep = throughStep is null;
            foreach (string step in instructions.Steps.Where(step => !Optional(step)))
            {
                mandatory.AddRange(Commands(step));
                if (throughStep?.Invoke(step) == true)
                {
                    reachedStep = true;
                    break;
                }
            }
            Assert.True(reachedStep, "The printed steps do not separate the requested return phase.");
            if (stopBefore is not null)
            {
                int stop = mandatory.FindIndex(line => line.StartsWith(stopBefore, StringComparison.Ordinal));
                Assert.True(stop > 0, "The printed steps have no line that starts with " + stopBefore);
                mandatory.RemoveRange(stop, mandatory.Count - stop);
                mandatory.Add("exit 1");
            }
            Assert.NotEmpty(mandatory);
            UpgradeRestorePoint point = instructions.RestorePoint!;
            var input = new List<string> { point.Directory };
            if (earlierFiles is not null) input.Add(earlierFiles);
            if (instructions.Steps.Any(step => step.Contains("Full upgrade commit ID", StringComparison.Ordinal)))
                input.Add(upgradeCommit ?? string.Empty);
            if (instructions.Steps.Any(step => step.StartsWith("Run the previous build", StringComparison.Ordinal)))
                input.Add(previous);

            if (wantedRecord is not null)
            {
                string select = instructions.Steps.First(Optional);
                mandatory.AddRange(Commands(select));
                bool old = select.Contains("Saved branch or stash revision", StringComparison.Ordinal);
                input.Add("vericairn-after-upgrade-" + point.Id);
                input.Add(wantedRecord);
                if (!old) input.Add(wantedPage ?? string.Empty);
            }
            return await RunCommands("return", mandatory, string.Join('\n', input));
        }

        /// <summary>Runs one optional step alone, as it was printed.</summary>
        internal Task<ProcessResult> RunOptional(UpgradeReturn instructions, string named, params string[] input) =>
            RunCommands("recover", Commands(Assert.Single(instructions.Steps, step => Optional(step)
                && step.Contains(named, StringComparison.Ordinal))), string.Join('\n', input));

        internal async Task<ProcessResult> RunCommands(string name, IEnumerable<string> lines, string input)
        {
            string script = Path.Combine(tools, name + (OperatingSystem.IsWindows() ? ".ps1" : ".sh"));
            if (OperatingSystem.IsWindows())
            {
                File.WriteAllLines(script, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                string shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
                return await RunProcess(root, shell, ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script], input, tools);
            }

            File.WriteAllLines(script, lines);
            // The macOS lane can run these fixtures in dash and zsh without adding a hosted CI dependency.
            string posixShell = Environment.GetEnvironmentVariable("VERICAIRN_TEST_RETURN_SHELL") ?? "/bin/sh";
            return await RunProcess(root, posixShell, [script], input, tools);
        }

        private static IEnumerable<string> Commands(string step) => step.Split('\n')
            .Where(line => line.StartsWith("    ", StringComparison.Ordinal))
            .Select(line => line[4..]);

        private static bool Optional(string step) => step.StartsWith("Optional recovery.", StringComparison.Ordinal) ||
            step.StartsWith("To bring back", StringComparison.Ordinal);

        internal static void WriteExecutable(string path, string contents)
        {
            File.WriteAllText(path, contents);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

    }
}
