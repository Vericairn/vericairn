// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
public sealed class UpgradeReturnInstructionsTests
{
    private const string Resource = """{"kind":"service","name":"NAME","role":"A return test service.","location":{"url":"https://example.invalid/site"},"visibility":"public"}""";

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
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LocalReturnRestoresTheOriginalPinAndKeepsLaterRecordsObjectsAndEvents(bool withDocumentEdit, bool legacy)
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

        var commands = new ReturnShell(scratch.Root, root);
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

        string point = applied.RestorePoint!.Directory;
        if (legacy)
        {
            // Older restore points held only the state inventory and never copied estate files.
            string description = Path.Combine(point, "restore-point.json");
            JsonObject metadata = JsonNode.Parse(File.ReadAllText(description))!.AsObject();
            Assert.True(metadata.Remove("estateFiles"));
            Assert.True(metadata.Remove("estateFilesHash"));
            File.WriteAllText(description, metadata.ToJsonString());
            File.Delete(Path.Combine(point, UpgradeReturns.EstatePathsFileName));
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

        await commands.Follow(applied, earlierFiles);
        Assert.Equal(preview.Steps, applied.Steps);
        Assert.Equal(originalManifest, File.ReadAllBytes(manifest));
        if (withDocumentEdit) Assert.Equal(notesBefore, File.ReadAllBytes(notes));
        Assert.False(File.Exists(Path.Combine(clone, EventJournal.FileName)));
        string retained = Path.Combine(point, "after-upgrade");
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

        if (committedOnlyLaterRecord) await Commit(root, "Commit only the later record", later.Path);
        string upgradedTip = await Git(root, "rev-parse", "HEAD");
        UpgradeRestorePoint point = applied.RestorePoint!;
        Assert.Equal(!dirty, point.Clean);
        var wanted = new List<(string Source, string Path)>();
        if (dirty)
        {
            wanted.Add(("stash@{0}", "operator notes.txt"));
            wanted.Add(("stash@{0}^3", "untracked notes.txt"));
        }

        if (adoptedHistory)
            wanted.Add(("vericairn-after-upgrade-" + point.Id, later.Path));
        await commands.Follow(applied, upgradeCommit: upgradeCommit, wanted: wanted);
        Assert.Equal(preview.Steps, applied.Steps);
        Assert.Equal(manifestBefore, File.ReadAllBytes(Path.Combine(root, EstateLayout.ManifestPath)));
        string retainedCommit = committed || committedOnlyLaterRecord ? upgradedTip : "stash@{0}^3";
        if (committed || committedOnlyLaterRecord)
            Assert.NotEmpty(await Git(root, "for-each-ref", "--format=%(refname:short)", "--points-at", upgradedTip, "refs/heads"));
        if (committed)
            Assert.Equal("An edit unrelated to the estate's records.", File.ReadAllText(Path.Combine(root, unrelatedPath)));
        Assert.Equal(later.Id, await ReadRecord(root, retainedCommit, later.Path));
        if (checkpoint is not null) Assert.Equal(checkpoint.Id, await ReadRecord(root, retainedCommit, checkpoint.Path));

        if (dirty)
        {
            Assert.Equal("Edited before upgrade.", await Git(root, "show", "stash@{0}:operator notes.txt"));
            Assert.Equal("Untracked before upgrade.", await Git(root, "show", "stash@{0}^3:untracked notes.txt"));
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

    private static UpgradeReturn Upgrade(string root, string op, bool check, string? historyMemory = null)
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

    private static RecordWritten Write(EstateService service, string op, string name)
    {
        WriteOutcome outcome = service.NewRecord(new NewRecordRequest("resource", op, RunEstate.Json(Resource.Replace("NAME", name, StringComparison.Ordinal))));
        Assert.True(outcome.Ok, outcome.Problem?.Message);
        return outcome.Written!;
    }

    private static async Task<string> ReadRecord(string root, string commit, string path)
    {
        string bytes = await Git(root, "show", $"{commit}:{path}");
        using JsonDocument record = JsonDocument.Parse(bytes);
        return record.RootElement.GetProperty("id").GetString()!;
    }

    private static async Task Commit(string root, string message, params string[] paths)
    {
        await Git(root, ["add", "-A", .. paths.Where(path => Path.Exists(Path.Combine(root, path)))]);
        await Git(root, "commit", "-q", "-m", message);
    }

    private static Task<string> Git(string root, params string[] args) => Run(root, "git",
        ["-c", "core.autocrlf=false", "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", .. args]);

    private static async Task<string> Run(string root, string program, string[] args, string? input = null, string? tools = null)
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
            Assert.True(process.ExitCode == 0, await error);
            return (await output).Trim();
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

        internal ReturnShell(string folder, string root)
        {
            this.root = root;
            tools = Path.Combine(folder, "fixture commands");
            Directory.CreateDirectory(tools);
            // The shell reads the printed commands verbatim. Only the two runtime launches are stand-ins;
            // each test opens the restored estate with the earlier reader and exercises a real write below.
            if (OperatingSystem.IsWindows())
            {
                const string launcher = "@echo off\r\nif not exist \"%~2\\estate\\manifest.json\" exit /b 1\r\n";
                File.WriteAllText(Path.Combine(tools, "vericairn.cmd"), launcher + "if not \"%~3 %~4\"==\"runtime stop\" exit /b 1\r\n");
                previous = Path.Combine(tools, "previous vericairn.cmd");
                File.WriteAllText(previous, launcher + "if not \"%~3 %~4\"==\"runtime start\" exit /b 1\r\n");
                File.WriteAllText(Path.Combine(root, "bootstrap.ps1"), "if (($args -join ' ') -ne 'runtime start') { throw 'Unexpected bootstrap arguments.' }\nexit 0\n");
            }
            else
            {
                const string launcher = "#!/bin/sh\n[ -f \"$2/estate/manifest.json\" ] || exit 1\n";
                WriteExecutable(Path.Combine(tools, "vericairn"), launcher + "[ \"$3 $4\" = 'runtime stop' ]\n");
                previous = Path.Combine(tools, "previous vericairn");
                WriteExecutable(previous, launcher + "[ \"$3 $4\" = 'runtime start' ]\n");
                WriteExecutable(Path.Combine(root, "bootstrap"), "#!/bin/sh\n[ \"$*\" = 'runtime start' ]\n");
            }
        }

        internal async Task Follow(UpgradeReturn instructions, string? earlierFiles = null, string? upgradeCommit = null,
            IReadOnlyList<(string Source, string Path)>? wanted = null)
        {
            string[] mandatory = [.. instructions.Steps
                .Where(step => !step.StartsWith("To bring back", StringComparison.Ordinal))
                .SelectMany(Commands)];
            Assert.NotEmpty(mandatory);
            UpgradeRestorePoint point = instructions.RestorePoint!;
            var input = new List<string> { point.Directory };
            if (earlierFiles is not null) input.Add(earlierFiles);
            if (point.Commit is not null) input.Add(upgradeCommit ?? string.Empty);
            if (instructions.Steps.Any(step => step.StartsWith("Run the previous build", StringComparison.Ordinal)))
                input.Add(previous);

            var printed = new List<string>(mandatory);
            foreach ((string source, string path) in wanted ?? [])
            {
                printed.AddRange(Commands(Assert.Single(instructions.Steps, step => step.StartsWith("To bring back", StringComparison.Ordinal))));
                input.Add(source);
                input.Add(path);
            }

            string script = Path.Combine(tools, OperatingSystem.IsWindows() ? "return.ps1" : "return.sh");
            if (OperatingSystem.IsWindows())
                File.WriteAllLines(script, ["$ErrorActionPreference = 'Stop'", .. printed], new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            else
                File.WriteAllLines(script, ["set -e", .. printed]);
            if (OperatingSystem.IsWindows())
            {
                string shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
                await Run(root, shell, ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script], string.Join('\n', input), tools);
            }
            else
            {
                await Run(root, OperatingSystem.IsMacOS() ? "/bin/zsh" : "/bin/sh", [script], string.Join('\n', input), tools);
            }
        }

        private static IEnumerable<string> Commands(string step) => step.Split('\n')
            .Where(line => line.StartsWith("    ", StringComparison.Ordinal))
            .Select(line => line[4..]);

        private static void WriteExecutable(string path, string contents)
        {
            File.WriteAllText(path, contents);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

    }
}
