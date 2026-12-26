// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Records.Updates;
using Vericairn.Runtime.Events;
using Vericairn.Runtime.Objects;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Upgrade;
using static Vericairn.Runtime.Tests.UpgradeReturnFixture;

namespace Vericairn.Runtime.Tests;

/// <summary>FIX-252: a local-only return brings the earlier estate back, also after an interruption, and keeps the later records.</summary>
[Collection("upgrade")]
public sealed class UpgradeReturnLocalTests
{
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
        UpgradeReturn preview = UpgradeReturnFixture.Upgrade(root, op, check: true);
        if (stageFiles)
        {
            Assert.Equal(notesBefore, File.ReadAllBytes(notes));
            Assert.False(File.Exists(created));
        }

        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, op, check: false);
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

    [Fact]
    public async Task LocalRetryTreatsAnUnmarkedLiveStoreAndItsCompanionsAsOneItem()
    {
        using LocalRetryFixture fixture = await LocalRetryFixture.Prepare();
        await fixture.MovePresentFiles();
        LocalReturnCopy database = Assert.Single(fixture.Copies(), copy => copy.Name == "live.db");
        File.Copy(database.Source, database.Destination);
        string wal = database.Destination + "-wal";
        File.WriteAllBytes(wal, "New companion bytes after the interruption"u8.ToArray());
        Dictionary<string, byte[]> pointBefore = SnapshotReturnBytes(fixture.Point, omitRetention: true);
        Dictionary<string, byte[]> retentionBefore = SnapshotReturnBytes(fixture.Retention);

        ProcessResult retry = await fixture.Commands.RunReturn(fixture.Applied);

        Assert.NotEqual(0, retry.ExitCode);
        AssertRefusalNames("live.db-wal", retry);
        Assert.False(File.Exists(fixture.Completed));
        Assert.Equal(File.ReadAllBytes(database.Source), File.ReadAllBytes(database.Destination));
        Assert.Equal("New companion bytes after the interruption"u8.ToArray(), File.ReadAllBytes(wal));
        AssertReturnBytes(pointBefore, SnapshotReturnBytes(fixture.Point, omitRetention: true));
        AssertReturnBytes(retentionBefore, SnapshotReturnBytes(fixture.Retention));
    }

    [Fact]
    public async Task LocalRetryWithPathLauncherContinuesAfterTheManifestWasMoved()
    {
        using LocalRetryFixture fixture = await LocalRetryFixture.Prepare();
        await fixture.MovePresentFiles();
        File.Delete(Path.Combine(fixture.Root, OperatingSystem.IsWindows() ? "bootstrap.ps1" : "bootstrap"));
        Assert.False(File.Exists(Path.Combine(fixture.Root, EstateLayout.ManifestPath)));
        LocalReturnCopy manifest = Assert.Single(fixture.Copies(), copy => copy.Name == EstateLayout.ManifestPath);
        Dictionary<string, byte[]> pointBefore = SnapshotReturnBytes(fixture.Point, omitRetention: true);
        Dictionary<string, byte[]> retentionBefore = SnapshotReturnBytes(fixture.Retention, omitCopyMarks: true);

        ProcessResult retry = await fixture.Commands.RunReturn(fixture.Applied, throughStep: step =>
            step.StartsWith("Put back the exported local state", StringComparison.Ordinal));

        Assert.True(retry.ExitCode == 0, retry.Error + retry.Output);

        Assert.Equal(File.ReadAllBytes(manifest.Source), File.ReadAllBytes(manifest.Destination));
        AssertReturnBytes(pointBefore, SnapshotReturnBytes(fixture.Point, omitRetention: true));
        AssertReturnBytes(retentionBefore, SnapshotReturnBytes(fixture.Retention, omitCopyMarks: true));
    }

    [Fact]
    public async Task LocalRetryRemovesItsEmptyManifestTemporaryFile()
    {
        using LocalRetryFixture fixture = await LocalRetryFixture.Prepare();
        await fixture.MovePresentFiles();
        LocalReturnCopy manifest = Assert.Single(fixture.Copies(), copy => copy.Name == EstateLayout.ManifestPath);
        Directory.CreateDirectory(manifest.MarkDirectory);
        File.WriteAllBytes(manifest.Temporary, []);
        string ordinary = manifest.Temporary + ".notes";
        File.WriteAllText(ordinary, "Keep this ordinary file.");
        Dictionary<string, byte[]> pointBefore = SnapshotReturnBytes(fixture.Point, omitRetention: true);
        Dictionary<string, byte[]> retentionBefore = SnapshotReturnBytes(fixture.Retention, omitCopyMarks: true);

        await fixture.Commands.Follow(fixture.Applied);

        Assert.False(File.Exists(manifest.Temporary));
        Assert.Equal("Keep this ordinary file.", File.ReadAllText(ordinary));
        Assert.Equal(File.ReadAllBytes(manifest.Source), File.ReadAllBytes(manifest.Destination));
        AssertReturnBytes(pointBefore, SnapshotReturnBytes(fixture.Point, omitRetention: true));
        AssertReturnBytes(retentionBefore, SnapshotReturnBytes(fixture.Retention, omitCopyMarks: true));
    }
}
