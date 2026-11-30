// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class ExposureLocalStateTests
{
    [Fact]
    public async Task ConcurrentWorkersKeepOnePersistentInstallationIdentity()
    {
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-installation-");
        try
        {
            string estate = Vericairn.Records.Identity.Ulid.NewUlid().Value;
            int workers = 8;
            using var ready = new CountdownEvent(workers);
            using var start = new ManualResetEventSlim();
            CancellationToken token = TestContext.Current.CancellationToken;
            Task<string?>[] contenders = [.. Enumerable.Range(0, workers).Select(_ =>
                Task.Factory.StartNew(() =>
                {
                    ready.Signal();
                    start.Wait(token);
                    return WorkerInstallation.ReadOrCreate(home.FullName, estate);
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default))];
            bool allReady;
            try { allReady = ready.Wait(TestTiming.HangTimeout, token); }
            finally { start.Set(); }

            string?[] installations = await Task.WhenAll(contenders);
            Assert.True(allReady, "Workers did not reach the creation race.");
            string installation = Assert.IsType<string>(Assert.Single(installations.Distinct(StringComparer.Ordinal)));
            Assert.Equal(installation, WorkerInstallation.ValidId(installation));
            Assert.Equal(installation, WorkerInstallation.ReadOrCreate(home.FullName, estate));
            string directory = Path.Combine(home.FullName, "estates", estate);
            Assert.Equal("worker-installation", Path.GetFileName(Assert.Single(Directory.GetFiles(directory))));
            Assert.Equal(installation, File.ReadAllText(Path.Combine(directory, "worker-installation")));
        }
        finally { home.Delete(recursive: true); }
    }

    [Fact]
    public void AnInvalidOrLinkedInstallationFileStaysUnknown()
    {
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-installation-");
        try
        {
            string estate = Vericairn.Records.Identity.Ulid.NewUlid().Value;
            string installation = Assert.IsType<string>(WorkerInstallation.ReadOrCreate(home.FullName, estate));
            string path = Path.Combine(home.FullName, "estates", estate, "worker-installation");
            string invalid = new('z', 32);
            File.WriteAllText(path, invalid);
            Assert.Null(WorkerInstallation.ReadOrCreate(home.FullName, estate));
            Assert.Equal(invalid, File.ReadAllText(path));
            if (OperatingSystem.IsWindows()) return; // Creating a symlink requires privileges on Windows.

            string targetName = Guid.NewGuid().ToString("N");
            string target = Path.Combine(Path.GetDirectoryName(path)!, targetName);
            File.WriteAllText(target, installation);
            File.Delete(path);
            File.CreateSymbolicLink(path, targetName);
            Assert.Null(WorkerInstallation.ReadOrCreate(home.FullName, estate));
            Assert.Equal(targetName, new FileInfo(path).LinkTarget);
            Assert.Equal(installation, File.ReadAllText(target));
        }
        finally { home.Delete(recursive: true); }
    }

    [Fact]
    public void UpdatingLiveMetadataKeepsTheWriterLockUntilTheNewValueCommits()
    {
        DirectoryInfo scratch = Directory.CreateTempSubdirectory("vericairn-live-meta-");
        try
        {
            string path = Path.Combine(scratch.FullName, "live.db");
            using var first = new LiveStore(path);
            using var second = new LiveStore(path);
            first.SetMeta("counter", "0");
            using var competitor = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            competitor.Open();
            using SqliteCommand write = competitor.CreateCommand();
            write.CommandTimeout = 1;
            write.CommandText = "UPDATE meta SET value = '999' WHERE key = 'counter';";

            first.UpdateMeta("counter", previous =>
            {
                Assert.Equal("0", previous);
                SqliteException busy = Assert.Throws<SqliteException>(() => write.ExecuteNonQuery());
                Assert.Equal(5, busy.SqliteErrorCode);
                Assert.Equal("0", second.Meta("counter"));
                return "1";
            });
            second.UpdateMeta("counter", previous => (int.Parse(previous!, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture));
            Assert.Equal("2", first.Meta("counter"));

            Assert.Throws<InvalidOperationException>(() => first.UpdateMeta("counter", _ => throw new InvalidOperationException("Do not commit this update.")));
            second.UpdateMeta("counter", _ => "3");
            Assert.Equal("3", first.Meta("counter"));
        }
        finally { scratch.Delete(recursive: true); }
    }

    [Fact]
    public void ExposureRefusalsKeepOnlyTheTwentyNewestDistinctAttemptsAfterReopening()
    {
        using var run = new RunEstate(recordFormat: 3);
        run.Service.Providers.Register(new ReportedLauncher(new GenericLauncher()) { StandardToolsSend = true });
        string by = run.Estate.OperatorId;
        var requests = new List<RunStartRequest>();
        for (int i = 1; i <= 22; i++)
        {
            string key = "REFUSAL-" + i.ToString(CultureInfo.InvariantCulture);
            RunEstate.Ok(run.Service.NewRecord(new("work-order", by, RunEstate.Json($$"""
                {"key":"{{key}}","kind":"ordinary","title":"Try an exposure refusal","intent":"Exercise the run admission gate.",
                 "scope":["widget"],"exitQuestion":"Is the widget ready?","inputs":[{"type":"goal","id":"{{run.Goal}}"}],"deliverables":["widget"]}
                """))));
            string assignment = RunEstate.Ok(run.Service.Assign(new(key, run.Estate.BuilderId, by, RunEstate.Json(RunEstate.Brief))
            {
                Repository = run.Resource,
            })).Id;
            var request = new RunStartRequest(assignment, "generic", run.Estate.BuilderId, by, run.Resource, run.Goal,
                Settings: new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = FakeHarness.Setting("generic", run.Report("refused")) });
            requests.Add(request);
            Assert.Equal("operation.exposure", run.Service.RunStart(request).Problem?.Code);
        }

        Assert.Equal(20, RunEstate.Json(run.Service.Session.Live.Meta("worker-exposure-refusals")!).GetArrayLength());

        // A repeat is moved to the front, without evicting another distinct refusal.
        RunStartRequest repeated = requests[5];
        Assert.Equal("operation.exposure", run.Service.RunStart(repeated).Problem?.Code);
        run.Reopen();

        string[] expected = [repeated.Assignment, .. requests.Skip(2).Reverse().Where(request => request != repeated).Select(request => request.Assignment)];
        RunsResponse listed = run.Service.Runs();
        Assert.Equal(expected, listed.ExposureRefusals.Select(refusal => refusal.Assignment));
        Assert.Equal(expected, run.Service.Status().ExposureRefusals!.Select(refusal => refusal.Assignment));
        JsonElement retained = RunEstate.Json(run.Service.Session.Live.Meta("worker-exposure-refusals")!);
        Assert.Equal(20, retained.GetArrayLength());
        Assert.Empty(listed.Runs);
        Assert.False(File.Exists(run.Report("refused")));
    }
}
