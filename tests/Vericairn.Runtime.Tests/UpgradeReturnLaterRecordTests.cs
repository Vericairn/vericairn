// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Events;
using Vericairn.Runtime.Service;
using static Vericairn.Runtime.Tests.UpgradeReturnFixture;

namespace Vericairn.Runtime.Tests;

/// <summary>FIX-252: a repository return removes the later records and unknown formats, and its saved branch keeps them.</summary>
[Collection("upgrade")]
public sealed class UpgradeReturnLaterRecordTests
{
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

        UpgradeReturn preview = UpgradeReturnFixture.Upgrade(root, op, check: true, history?.MemoryHome);
        UpgradeReturn applied = UpgradeReturnFixture.Upgrade(root, op, check: false, history?.MemoryHome);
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
}
