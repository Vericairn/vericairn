// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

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
        var original = files.Where(File.Exists).ToDictionary(path => path, File.ReadAllBytes);
        Assert.Contains(database + "-wal", original.Keys);

        using (EstateService reader = EstateService.OpenReadOnly(estate.Root))
        {
            var status = reader.Status();
            Assert.Equal(expected.Json.GetProperty("findings").GetRawText(), status.Json.GetProperty("findings").GetRawText());
            Assert.True(reader.Progress().HasErrors);
            Assert.Equal(0, reader.Session.ScannedRecordContents);
        }

        Assert.Equal(original.Keys, files.Where(File.Exists));
        foreach ((string path, byte[] bytes) in original) Assert.Equal(bytes, File.ReadAllBytes(path));
    }
}
