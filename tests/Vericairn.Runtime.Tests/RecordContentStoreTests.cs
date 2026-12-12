// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class RecordContentStoreTests
{
    [Fact]
    public void CachedDiagnosticsReplayExactFindingsWithoutRetainingPropertyNamesOrProse()
    {
        string marker = "sk-" + new string('x', 36);
        const string token = "checkpoint2693";
        using var estate = new TestEstate(recordFormat: 3);
        var body = new JsonObject
        {
            ["summary"] = "Café above\nAn élan at " + token + " in May.",
            [marker + ".group"] = new JsonArray(new JsonObject { ["token"] = "fixture" }),
            [marker] = new JsonObject { ["group"] = new JsonArray(new JsonObject { ["password"] = "fixture" }) },
        };
        string relative = estate.Add("note", estate.OperatorId, body.ToJsonString()).ExpectedPath;
        string path = Path.Combine(estate.Root, relative);
        string digest = ContentHash.Sha256File(path);
        Finding[] expected;
        using (EstateService fill = EstateService.Open(estate.Root))
        {
            expected = CheckContent(fill, relative, forView: false);
            Assert.Contains(expected, item => item.Code == "secrets.pattern");
            Assert.Equal(2, expected.Count(item => item.Code == "secrets.key" && item.Location.Contains(marker, StringComparison.Ordinal)));
            Assert.Contains(expected, item => item.Code == "writing.spacing" && item.Message.Contains(token, StringComparison.Ordinal));
            Assert.Equal(expected, CheckContent(fill, relative, forView: true));
        }

        using EstateService reopened = EstateService.Open(estate.Root);
        Assert.Equal(expected, CheckContent(reopened, relative, forView: true));
        Assert.Equal(0, reopened.Session.ScannedRecordContents);
        File.Delete(path);
        _ = reopened.Status();
        Assert.False(reopened.Session.Live.Has(relative));

        using SqliteConnection cache = OpenDatabase(reopened.Session.Live.Path);
        string? retained = ReadPayload(cache, digest);
        Assert.NotNull(retained);
        Assert.False(retained.Contains(marker, StringComparison.Ordinal));
        Assert.False(retained.Contains(token, StringComparison.Ordinal));
    }

    [Fact]
    public void AProvisionalCacheCannotPassOldLiteralDiagnosticsToALaterExport()
    {
        string marker = "sk-" + new string('x', 36);
        const string oldToken = "checkpoint2693";
        string keyDigest = ContentHash.Sha256(Encoding.UTF8.GetBytes("old key record"));
        string proseDigest = ContentHash.Sha256(Encoding.UTF8.GetBytes("old prose record"));
        string safeDigest = ContentHash.Sha256(Encoding.UTF8.GetBytes("old record with no findings"));
        using var estate = new TestEstate();
        string path;
        using (EstateService service = EstateService.Open(estate.Root))
        {
            path = service.Session.Live.Path;
            using SqliteConnection legacy = OpenDatabase(path);
            using SqliteCommand sql = legacy.CreateCommand();
            sql.CommandText = """
                CREATE TABLE record_content_checks (scanner_version INTEGER NOT NULL, digest TEXT NOT NULL, findings TEXT NOT NULL,
                    PRIMARY KEY (scanner_version, digest));
                INSERT INTO record_content_checks VALUES (1, $keyDigest, $keyFinding), (1, $proseDigest, $proseFinding), (1, $safeDigest, '[]');
                """;
            sql.Parameters.AddWithValue("$keyDigest", keyDigest);
            sql.Parameters.AddWithValue("$keyFinding", JsonSerializer.Serialize(new[]
            {
                new Finding(Severity.Error, "secrets.key", "#$.body." + marker + ".password", "A legacy finding."),
            }));
            sql.Parameters.AddWithValue("$proseDigest", proseDigest);
            sql.Parameters.AddWithValue("$proseFinding", JsonSerializer.Serialize(new[]
            {
                new Finding(Severity.Warning, "writing.spacing", "#body.summary:1", "A legacy finding with " + oldToken),
            }));
            sql.Parameters.AddWithValue("$safeDigest", safeDigest);
            sql.ExecuteNonQuery();
        }
        Assert.True(ContainsText(path, marker));
        Assert.True(ContainsText(path, oldToken));

        using EstateService reopened = EstateService.Open(estate.Root);
        using SqliteConnection cache = OpenDatabase(path);
        Assert.Null(ReadPayload(cache, keyDigest));
        Assert.Null(ReadPayload(cache, proseDigest));
        Assert.Equal("[]", ReadPayload(cache, safeDigest));
        string export = Path.Combine(estate.Root, "copy.sqlite");
        SqliteExport.Export(path, export);
        Assert.False(ContainsText(export, marker));
        Assert.False(ContainsText(export, oldToken));
    }

    [Fact]
    public void AColdSessionReadsOnlyTheDigestsEncounteredByItsView()
    {
        using var estate = new TestEstate();
        int records = EstateLoader.EnumerateRecordFiles(estate.Root).Count;
        using (EstateService service = EstateService.Open(estate.Root))
        {
            Assert.False(service.Progress().HasErrors);
            using SqliteConnection connection = OpenDatabase(service.Session.Live.Path);
            using SqliteTransaction transaction = connection.BeginTransaction();
            using SqliteCommand insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO record_content_checks (scanner_version, digest, findings) VALUES ($version, $digest, '[]');";
            insert.Parameters.AddWithValue("$version", EstateChecks.RecordContentScannerVersion);
            SqliteParameter digest = insert.Parameters.Add("$digest", SqliteType.Text);
            for (int index = 0; index < 64; index++)
            {
                digest.Value = ContentHash.Sha256(Encoding.UTF8.GetBytes($"obsolete record {index}"));
                Assert.Equal(1, insert.ExecuteNonQuery());
            }
            transaction.Commit();
        }

        using EstateService reopened = EstateService.Open(estate.Root);
        Assert.False(reopened.Progress().HasErrors);
        Assert.Equal(0, reopened.Session.ScannedRecordContents);
        Assert.Equal(records, reopened.Session.Live.RecordContentRowsRead);
    }

    private static Finding[] CheckContent(EstateService service, string relative, bool forView) =>
        service.Session.CheckRepository(service.Session.Load(), null, forView)
            .Where(item => item.Location.StartsWith(relative, StringComparison.Ordinal) && item.Code is "secrets.key" or "secrets.pattern" or "writing.spacing")
            .ToArray();

    private static SqliteConnection OpenDatabase(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    private static string? ReadPayload(SqliteConnection connection, string digest)
    {
        using SqliteCommand query = connection.CreateCommand();
        query.CommandText = "SELECT findings FROM record_content_checks WHERE digest = $digest;";
        query.Parameters.AddWithValue("$digest", digest);
        return query.ExecuteScalar() as string;
    }

    private static bool ContainsText(string path, string text) =>
        File.ReadAllBytes(path).AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0;
}
