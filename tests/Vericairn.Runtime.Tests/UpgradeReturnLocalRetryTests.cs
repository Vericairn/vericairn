// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Runtime.Store;
using static Vericairn.Runtime.Tests.UpgradeReturnFixture;

namespace Vericairn.Runtime.Tests;

/// <summary>FIX-252: a repeated local return finishes what an interrupted copy left, and replaces no newer file.</summary>
[Collection("upgrade")]
public sealed class UpgradeReturnLocalRetryTests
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
            AssertRefusalNames(changed.Name, retry, fileSystemPath: true);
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
}
