// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Tests;
using Vericairn.Records.Updates;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Upgrade;

namespace Vericairn.Runtime.Tests;

public sealed partial class UpgradeReturnInstructionsTests
{
    [Theory]
    [InlineData("first", true, false)]
    [InlineData("first", true, true)]
    [InlineData("middle", false, false)]
    [InlineData("middle", false, true)]
    [InlineData("last", false, false)]
    [InlineData("last", false, true)]
    [InlineData("last", true, true)]
    public async Task LocalRetryKeepsWorkAtEachCopyBoundary(string boundary, bool writeStore, bool lastCopyMarked)
    {
        using LocalRetryFixture fixture = await LocalRetryFixture.Prepare();
        await fixture.MovePresentFiles();
        LocalReturnCopy[] copies = fixture.Copies();
        string changedName = writeStore ? "live.db" : boundary == "middle" ? FileMigration.NewFile : FileMigration.ExistingFile;
        int lastCopy = boundary switch
        {
            "first" => 0,
            "middle" => Array.FindIndex(copies, copy => copy.Name == FileMigration.NewFile),
            _ => copies.Length - 1,
        };
        Assert.Equal("live.db", copies[0].Name);
        Assert.Equal(FileMigration.ExistingFile, copies[^1].Name);
        Assert.InRange(lastCopy, 0, copies.Length - 1);
        LocalReturnCopy changed = Assert.Single(copies, copy => copy.Name == changedName);
        int changedIndex = Array.IndexOf(copies, changed);
        Assert.InRange(changedIndex, 0, lastCopy);
        // Model the exact bytes after publication, before or after writing its completion mark.
        for (int index = 0; index <= lastCopy; index++)
        {
            LocalReturnCopy copy = copies[index];
            Directory.CreateDirectory(Path.GetDirectoryName(copy.Destination)!);
            File.Copy(copy.Source, copy.Destination);
            if (index < lastCopy || lastCopyMarked) copy.MarkDone();
        }
        if (writeStore)
        {
            using var store = new LiveStore(changed.Destination);
            store.Put("intervening-row.json", "Written after the interruption"u8.ToArray());
        }
        else
        {
            File.WriteAllBytes(changed.Destination, "Edited after the interruption.\r\n"u8.ToArray());
        }
        byte[] changedBytes = File.ReadAllBytes(changed.Destination);
        Dictionary<string, byte[]> retentionBefore = SnapshotReturnBytes(fixture.Retention, omitCopyMarks: true);
        Dictionary<string, byte[]> pointBefore = SnapshotReturnBytes(fixture.Point, omitRetention: true);
        Dictionary<string, byte[]?> liveBefore = copies.ToDictionary(copy => copy.Name, copy =>
            File.Exists(copy.Destination) ? File.ReadAllBytes(copy.Destination) : null, StringComparer.Ordinal);
        bool changedCopyMarked = changedIndex < lastCopy || lastCopyMarked;

        ProcessResult retry = await fixture.Commands.RunReturn(fixture.Applied);

        if (changedCopyMarked)
        {
            Assert.True(retry.ExitCode == 0, retry.Error + retry.Output);
            Assert.True(File.Exists(fixture.Completed));
        }
        else
        {
            Assert.NotEqual(0, retry.ExitCode);
            Assert.Contains(changed.Name, retry.Output + retry.Error, StringComparison.Ordinal);
            Assert.Contains("aside", retry.Output + retry.Error, StringComparison.Ordinal);
            Assert.False(File.Exists(fixture.Completed));
        }
        Assert.Equal(changedBytes, File.ReadAllBytes(changed.Destination));
        foreach (LocalReturnCopy copy in copies.Where(copy => copy != changed))
        {
            byte[]? expected = changedCopyMarked ? File.ReadAllBytes(copy.Source) : liveBefore[copy.Name];
            byte[]? actual = File.Exists(copy.Destination) ? File.ReadAllBytes(copy.Destination) : null;
            Assert.Equal(expected, actual);
        }
        AssertReturnBytes(pointBefore, SnapshotReturnBytes(fixture.Point, omitRetention: true));
        AssertReturnBytes(retentionBefore, SnapshotReturnBytes(fixture.Retention, omitCopyMarks: true));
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
        Assert.Contains("live.db-wal", retry.Output + retry.Error, StringComparison.Ordinal);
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

    private static Dictionary<string, byte[]> SnapshotReturnBytes(string folder, bool omitRetention = false, bool omitCopyMarks = false) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(name => !(omitRetention && name.StartsWith("after-upgrade/", StringComparison.Ordinal))
                && !(omitCopyMarks && (name.StartsWith("copy-marks/", StringComparison.Ordinal) || name == "copies-complete")))
            .ToDictionary(name => name, name => File.ReadAllBytes(Path.Combine(folder, name)), StringComparer.Ordinal);

    private static void AssertReturnBytes(Dictionary<string, byte[]> expected, Dictionary<string, byte[]> actual)
    {
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), actual.Keys.Order(StringComparer.Ordinal));
        foreach ((string path, byte[] bytes) in expected) Assert.Equal(bytes, actual[path]);
    }

    private sealed record LocalReturnCopy(string Name, string Source, string Destination, string MarkDirectory, string Temporary)
    {
        internal void MarkDone()
        {
            Directory.CreateDirectory(MarkDirectory);
            File.WriteAllBytes(Path.Combine(MarkDirectory, "done"), []);
        }
    }

    private sealed class LocalRetryFixture : IDisposable
    {
        private readonly TestEstate scratch;
        private readonly string clone;

        private LocalRetryFixture(TestEstate scratch, string root, string clone)
        {
            this.scratch = scratch;
            this.clone = clone;
            Root = root;
            foreach (string name in new[] { FileMigration.ExistingFile, FileMigration.NewFile })
            {
                string file = Path.Combine(root, name);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, "Contents before upgrade.\r\n");
            }
            Commands = new ReturnShell(scratch.Root, root);
            using IDisposable migration = EstateUpgrade.UseMigrations([new FileMigration()]);
            Applied = Upgrade(root, scratch.OperatorId, check: false);
        }

        internal static async Task<LocalRetryFixture> Prepare()
        {
            var scratch = new TestEstate(recordFormat: 2);
            try
            {
                scratch.AdmitFileSigner();
                using var previous = new PublishedReleaseFixture("9.1.0");
                previous.Build = previous.Build with { Reads = [1, 2], Writes = 2 };
                VerifiedRelease release = await previous.VerifyAsync();
                AuthoredRecord observation = RecordAuthor.Create(new RecordDraft("observation", scratch.OperatorId,
                    release.ObservationBody(), scratch.Estate.Reference, At: release.ObservedAt, Format: 2));
                var artifacts = new JsonObject();
                foreach (ReleaseArchive archive in release.Archives.Where(archive => archive.Name == ReleaseArchive.FileName(release.Build.Version, archive.Platform)))
                    artifacts[archive.Platform] = archive.Hash;
                var manifest = new JsonObject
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
                string root = Path.Combine(scratch.Root, "local retry's estate");
                string manifestPath = Path.Combine(root, EstateLayout.ManifestPath);
                Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
                File.WriteAllBytes(manifestPath, CanonicalJson.SerializePrettyUtf8(PolicyFixture.Element(manifest)));
                string clone;
                using (EstateSession writer = EstateSession.Open(root))
                {
                    foreach (RecordFile file in EstateLoader.EnumerateRecordFiles(scratch.Root)) writer.Live.Put(file.Path, file.Bytes);
                    writer.Write(observation);
                    clone = Path.GetDirectoryName(writer.Live.Path)!;
                }
                return new LocalRetryFixture(scratch, root, clone);
            }
            catch
            {
                scratch.Dispose();
                throw;
            }
        }

        internal string Root { get; }
        internal ReturnShell Commands { get; }
        internal UpgradeReturn Applied { get; }
        internal string Point => Applied.RestorePoint!.Directory;
        internal string Retention => Path.Combine(Point, "after-upgrade");
        internal string Completed => Path.Combine(Retention, "copies-complete");

        internal async Task MovePresentFiles()
        {
            ProcessResult moved = await Commands.RunReturn(Applied, throughStep: step =>
                step.StartsWith("Move the present local state", StringComparison.Ordinal));
            Assert.True(moved.ExitCode == 0, moved.Error + moved.Output);
            Assert.True(File.Exists(Path.Combine(Retention, "moves-complete")));
        }

        internal LocalReturnCopy[] Copies() => [
            .. CopiesIn("state", "state", UpgradeReturns.StatePathsFileName, clone)
                .Where(copy => copy.Name != "events.db" && !copy.Name.StartsWith("events.db-", StringComparison.Ordinal)),
            .. CopiesIn("estate", "estate-files", UpgradeReturns.EstateCopiesFileName, Root),
        ];

        private IEnumerable<LocalReturnCopy> CopiesIn(string kind, string source, string list, string destination)
        {
            return File.ReadAllLines(Path.Combine(Point, list)).Select((name, index) =>
            {
                string file = Path.Combine(destination, name);
                string temp = Path.Combine(Path.GetDirectoryName(file)!, $".return-{Applied.RestorePoint!.Id}-{kind}-{index + 1}");
                return new LocalReturnCopy(name, Path.Combine(Point, source, name), file,
                    Path.Combine(Retention, "copy-marks", kind, name), temp);
            });
        }

        public void Dispose() => scratch.Dispose();
    }
}
