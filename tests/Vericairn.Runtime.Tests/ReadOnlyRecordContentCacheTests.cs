// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class ReadOnlyRecordContentCacheTests
{
    [Fact]
    public void AReadOnlySessionReusesPersistedFindingsWithoutChangingTheStoreOrItsSidecars()
    {
        using var estate = new TestEstate(recordFormat: 3);
        AttentionContentCacheTests.AddOrder(estate, "sk-" + new string('x', 36));
        using EstateService writer = EstateService.Open(estate.Root);
        var expected = writer.Status();
        Assert.True(expected.HasErrors);
        Assert.True(writer.Session.ScannedRecordContents > 0);

        string database = writer.Session.Live.Path;
        string[] files = [database, database + "-wal", database + "-shm"];
        // The writer stays open so its WAL stays in place, and SQLite holds the database and its sidecars open for writing. Windows
        // refuses a reader that does not share writes, so each file is hashed sharing them, as the read-only session's own copy does.
        var original = files.Where(File.Exists).ToDictionary(path => path, SharedFileHash.Sha256);
        Assert.Contains(database + "-wal", original.Keys);

        using (EstateService reader = EstateService.OpenReadOnly(estate.Root))
        {
            var status = reader.Status();
            Assert.Equal(expected.Json.GetProperty("findings").GetRawText(), status.Json.GetProperty("findings").GetRawText());
            Assert.True(reader.Progress().HasErrors);
            Assert.Equal(0, reader.Session.ScannedRecordContents);
        }

        Assert.Equal(original.Keys, files.Where(File.Exists));
        foreach ((string path, string hash) in original) Assert.Equal(hash, SharedFileHash.Sha256(path));
    }
}
