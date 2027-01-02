// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Tests;
using Vericairn.Records.Updates;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Upgrade;

namespace Vericairn.Runtime.Tests;

internal static partial class UpgradeReturnFixture
{
    internal static Dictionary<string, byte[]> SnapshotReturnBytes(string folder, bool omitRetention = false, bool omitCopyMarks = false) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(name => !(omitRetention && name.StartsWith("after-upgrade/", StringComparison.Ordinal))
                && !(omitCopyMarks && (name.StartsWith("copy-marks/", StringComparison.Ordinal) || name == "copies-complete")))
            .ToDictionary(name => name, name => File.ReadAllBytes(Path.Combine(folder, name)), StringComparer.Ordinal);

    internal static void AssertReturnBytes(Dictionary<string, byte[]> expected, Dictionary<string, byte[]> actual)
    {
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), actual.Keys.Order(StringComparer.Ordinal));
        foreach ((string path, byte[] bytes) in expected) Assert.Equal(bytes, actual[path]);
    }

    internal sealed record LocalReturnCopy(string Name, string Source, string Destination, string MarkDirectory, string Temporary)
    {
        internal void MarkDone()
        {
            Directory.CreateDirectory(MarkDirectory);
            File.WriteAllBytes(Path.Combine(MarkDirectory, "done"), []);
        }
    }

    internal sealed class LocalRetryFixture : IDisposable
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
