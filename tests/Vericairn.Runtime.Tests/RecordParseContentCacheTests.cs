// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Microsoft.Data.Sqlite;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class RecordParseContentCacheTests
{
    [Fact]
    public void ASecondViewReusesParsedRecordFindingsWithoutPersistedRows()
    {
        using var estate = new TestEstate();
        using EstateService service = EstateService.Open(estate.Root);
        Assert.False(service.Progress().HasErrors);
        long scanned = service.Session.ScannedRecordContents;
        Assert.True(scanned > 0);

        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = service.Session.Live.Path, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString()))
        {
            connection.Open();
            using SqliteCommand delete = connection.CreateCommand();
            delete.CommandText = "DELETE FROM record_content_checks;";
            Assert.Equal(scanned, delete.ExecuteNonQuery());
        }

        Assert.False(service.Progress().HasErrors);
        Assert.Equal(scanned, service.Session.ScannedRecordContents);
    }
}
