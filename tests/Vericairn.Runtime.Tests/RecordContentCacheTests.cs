// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class RecordContentCacheTests
{
    private const string CredentialFinding = "secrets.pattern";
    private static readonly string[] OrderScope = ["test records"];
    private static readonly string[] OrderDeliverables = ["Current findings"];

    [Fact]
    public void ViewsReuseFindingsAcrossRequestsAndReopenButRescanChangedBytes()
    {
        using var estate = new TestEstate(recordFormat: 3);
        string credential = Credential();
        string plain = new('q', credential.Length);
        RecordEnvelope record = AddOrder(estate, plain);
        string path = Path.Combine(estate.Root, record.ExpectedPath);
        DateTime stamp = File.GetLastWriteTimeUtc(path);
        using (EstateService service = EstateService.Open(estate.Root))
        {
            Assert.False(service.Status().HasErrors);
            long scanned = service.Session.ScannedRecordContents;
            Assert.Equal(EstateLoader.EnumerateRecordFiles(estate.Root).Count, scanned);

            Assert.False(service.Progress().HasErrors);
            Assert.DoesNotContain(service.AttentionGet().Items, item => item.State == CredentialFinding);
            Assert.Equal(scanned, service.Session.ScannedRecordContents);

            // The live record snapshot can still have the old bytes. The view checks the bytes opened by the repository walk.
            byte[] before = File.ReadAllBytes(path);
            byte[] after = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(before).Replace(plain, credential, StringComparison.Ordinal));
            Assert.Equal(before.Length, after.Length);
            File.WriteAllBytes(path, after);
            File.SetLastWriteTimeUtc(path, stamp);
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
            Assert.True(HasFinding(service.Status().Json, CredentialFinding, record.ExpectedPath));
            Assert.Equal(scanned + 1, service.Session.ScannedRecordContents);
            Assert.True(service.Progress().HasErrors);
            Assert.Contains(service.AttentionGet().Items, item => item.State == CredentialFinding);
            Assert.Equal(scanned + 1, service.Session.ScannedRecordContents);
        }

        using EstateService reopened = EstateService.Open(estate.Root);
        Assert.True(HasFinding(reopened.Status().Json, CredentialFinding, record.ExpectedPath));
        Assert.Equal(0, reopened.Session.ScannedRecordContents);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StaleScannerVersionsAndUnreadableFindingsRescanOnlyTheAffectedRecord(bool staleVersion)
    {
        using var estate = new TestEstate(recordFormat: 3);
        RecordEnvelope record = AddOrder(estate, Credential());
        using (EstateService service = EstateService.Open(estate.Root))
        {
            Assert.True(HasFinding(service.Status().Json, CredentialFinding, record.ExpectedPath));
            RewritePersistedCheck(service, record, staleVersion ? EstateChecks.RecordContentScannerVersion - 1 : EstateChecks.RecordContentScannerVersion,
                staleVersion ? "[]" : "{");
        }

        using EstateService reopened = EstateService.Open(estate.Root);
        Assert.True(reopened.Progress().HasErrors);
        Assert.Equal(1, reopened.Session.ScannedRecordContents);
        Assert.True(HasFinding(reopened.Status().Json, CredentialFinding, record.ExpectedPath));
        Assert.Equal(1, reopened.Session.ScannedRecordContents);
    }

    [Fact]
    public void EstateCheckRescansEvenWhenTheSameCommandHasUsedAForgedViewFinding()
    {
        using var estate = new TestEstate(recordFormat: 3);
        RecordEnvelope record = AddOrder(estate, Credential());
        using (EstateService service = EstateService.Open(estate.Root))
        {
            Assert.True(HasFinding(service.Status().Json, CredentialFinding, record.ExpectedPath));
            RewritePersistedCheck(service, record, EstateChecks.RecordContentScannerVersion, "[]");
        }

        using EstateService reopened = EstateService.Open(estate.Root, null, null, oneShot: true, judgments: null);
        using IDisposable command = reopened.Command();
        Assert.False(HasFinding(reopened.Status().Json, CredentialFinding, record.ExpectedPath));
        Assert.False(reopened.Progress().HasErrors);
        Assert.DoesNotContain(reopened.AttentionGet().Items, item => item.State == CredentialFinding);
        Assert.Equal(0, reopened.Session.ScannedRecordContents);

        Assert.Contains(reopened.Check().Findings, finding => finding.Code == CredentialFinding
            && finding.Location.StartsWith(record.ExpectedPath, StringComparison.Ordinal));
    }

    [Fact]
    public void ADeviceStatusUsesCurrentErrorsForTheDecisionGate()
    {
        using var estate = new TestEstate(recordFormat: 3);
        RecordEnvelope bad = AddOrder(estate, Credential());
        using (EstateService service = EstateService.Open(estate.Root))
        {
            Assert.True(HasFinding(service.Status().Json, CredentialFinding, bad.ExpectedPath));
            RewritePersistedCheck(service, bad, EstateChecks.RecordContentScannerVersion, "[]");
        }

        using EstateService reopened = EstateService.Open(estate.Root);
        var local = reopened.Status();
        Assert.False(local.HasErrors);
        Assert.False(HasFinding(local.Json, CredentialFinding, bad.ExpectedPath));

        using IDisposable device = reopened.ForDeviceRequest(estate.OperatorId, "verified fixture key", "local-network");
        var paired = reopened.Status();
        Assert.True(paired.HasErrors);
        Assert.True(HasFinding(paired.Json, CredentialFinding, bad.ExpectedPath));
    }

    [Theory]
    [InlineData("local-network")]
    [InlineData("relay")]
    public void PairedStatusScansEachCurrentRecordOnceWithoutTrustingAdvisoryReplay(string profile)
    {
        using var estate = new TestEstate(recordFormat: 3);
        RecordEnvelope record = AddOrder(estate, Credential());
        using (EstateService service = EstateService.Open(estate.Root))
        {
            Assert.True(service.Status().HasErrors);
            RewritePersistedCheck(service, record, EstateChecks.RecordContentScannerVersion, "[]");
        }

        using EstateService reopened = EstateService.Open(estate.Root);
        Assert.False(reopened.Status().HasErrors);
        Assert.Equal(0, reopened.Session.ScannedRecordContents);
        using IDisposable device = reopened.ForDeviceRequest(estate.OperatorId, "verified fixture key", profile);
        Assert.True(reopened.Status().HasErrors);
        int records = EstateLoader.EnumerateRecordFiles(estate.Root).Count;
        Assert.Equal(records, reopened.Session.ScannedRecordContents);
        Assert.True(reopened.Status().HasErrors);
        Assert.Equal(records, reopened.Session.ScannedRecordContents);

        // Equal length and mtime can leave the parsed model on old bytes. Use the current walker input for the trusted result.
        string path = Path.Combine(estate.Root, record.ExpectedPath);
        DateTime stamp = File.GetLastWriteTimeUtc(path);
        string source = File.ReadAllText(path);
        string edited = source.Replace(Credential(), new string('q', Credential().Length), StringComparison.Ordinal);
        Assert.NotEqual(source, edited);
        File.WriteAllText(path, edited);
        File.SetLastWriteTimeUtc(path, stamp);
        Assert.False(HasFinding(reopened.Status().Json, CredentialFinding, record.ExpectedPath));
        Assert.Equal(records + 1, reopened.Session.ScannedRecordContents);
        Assert.False(HasFinding(reopened.Status().Json, CredentialFinding, record.ExpectedPath));
        Assert.Equal(records + 1, reopened.Session.ScannedRecordContents);
    }

    [Fact]
    public void PairedStatusReusesFindingsForARecordFirstSeenDuringTheWalk()
    {
        using var estate = new TestEstate(recordFormat: 3);
        using EstateService service = EstateService.Open(estate.Root);
        RecordEnvelope? added = null;
        service.Session.Loaded = _ =>
        {
            service.Session.Loaded = null;
            added = AddOrder(estate, Credential());
        };

        using IDisposable device = service.ForDeviceRequest(estate.OperatorId, "verified fixture key", "local-network");
        StatusResponse first = service.Status();
        Assert.NotNull(added);
        int records = EstateLoader.EnumerateRecordFiles(estate.Root).Count;
        Assert.True(HasFinding(first.Json, CredentialFinding, added.ExpectedPath));
        Assert.Equal(records, service.Session.ScannedRecordContents);
        Assert.True(HasFinding(service.Status().Json, CredentialFinding, added.ExpectedPath));
        Assert.Equal(records, service.Session.ScannedRecordContents);
    }

    [Theory]
    [InlineData("local-network")]
    [InlineData("relay")]
    public void ADeviceStatusCannotGainErrorsFromTheViewCache(string profile)
    {
        using var estate = new TestEstate(recordFormat: 3);
        RecordEnvelope clean = estate.Builder;
        using (EstateService service = EstateService.Open(estate.Root))
        {
            Assert.False(service.Status().HasErrors);
            RewritePersistedCheck(service, clean, EstateChecks.RecordContentScannerVersion,
                JsonSerializer.Serialize(new[] { new Finding(Severity.Error, CredentialFinding, ":1", "Invented cache finding") }));
        }

        using EstateService reopened = EstateService.Open(estate.Root);
        Assert.True(reopened.Status().HasErrors);
        using IDisposable device = reopened.ForDeviceRequest(estate.OperatorId, "verified fixture key", profile);
        Assert.False(reopened.Status().HasErrors);
    }

    [Fact]
    public void ReadOnlyStatusAndProgressReuseUnchangedContentWithoutCreatingAStore()
    {
        using var estate = new TestEstate(recordFormat: 3);
        RecordEnvelope record = AddOrder(estate, Credential());
        using EstateService service = EstateService.OpenReadOnly(estate.Root);
        int files = EstateLoader.EnumerateRecordFiles(estate.Root).Count;

        Assert.True(HasFinding(service.Status().Json, CredentialFinding, record.ExpectedPath));
        Assert.Equal(files, service.Session.ScannedRecordContents);
        Assert.True(service.Progress().HasErrors);
        Assert.Equal(files, service.Session.ScannedRecordContents);
        Assert.False(File.Exists(service.Session.Live.Path));

        RecordEnvelope added = estate.Add("principal", estate.OperatorId,
            """
            {"kind":"human","name":"Another reader","roles":[]}
            """);
        Assert.True(HasFinding(service.Status().Json, CredentialFinding, record.ExpectedPath));
        Assert.Equal(files + 1, service.Session.ScannedRecordContents);
        Assert.NotNull(service.Record(added.Id));
        Assert.False(File.Exists(service.Session.Live.Path));
    }

    [Fact]
    public void ALineFindingFromTheCacheStaysWithItsWithheldMcpRecord()
    {
        using var fixture = new FlowFixture();
        RecordEnvelope record = fixture.Add("work-status", new() { ["status"] = "active", ["note"] = "Outside progress." },
            subject: fixture.Work.Reference);
        using (EstateService service = EstateService.Open(fixture.Estate.Root))
        {
            service.Session.Live.SetMeta(ExposureOrigins.SessionWriteKey(record), "fixture");
            Assert.False(HasFinding(service.Status().Json, CredentialFinding, record.ExpectedPath));
            RewritePersistedCheck(service, record, EstateChecks.RecordContentScannerVersion,
                JsonSerializer.Serialize(new[] { new Finding(Severity.Error, CredentialFinding, ":1", "Withheld cache marker") }));
        }

        using EstateService reopened = EstateService.Open(fixture.Estate.Root);
        Assert.True(HasFinding(reopened.Status().Json, CredentialFinding, record.ExpectedPath));
        using IDisposable mcp = reopened.ForMcpRequest();
        Assert.False(HasFinding(reopened.Status().Json, CredentialFinding, record.ExpectedPath));
        Assert.False(reopened.Progress().HasErrors);
    }

    [Fact]
    public void ObjectsAreRehashedWhileTheRecordCacheIsWarm()
    {
        using var estate = new TestEstate();
        using EstateService service = EstateService.Open(estate.Root);
        (ObjectStored? stored, Problem? problem) = service.ObjectPut("correct"u8.ToArray());
        Assert.Null(problem);
        Assert.NotNull(stored);
        string relative = EstateLayout.ObjectsDirectory + "/" + stored.Hash[ContentHash.Prefix.Length..];
        string path = Path.Combine(estate.Root, relative);
        DateTime stamp = File.GetLastWriteTimeUtc(path);

        Assert.False(service.Status().HasErrors);
        long scanned = service.Session.ScannedRecordContents;
        Assert.True(scanned > 0);
        Assert.Equal(0, service.ObjectsVerify().Errors);

        File.WriteAllBytes(path, "corrupt"u8.ToArray());
        File.SetLastWriteTimeUtc(path, stamp);
        Assert.True(HasFinding(service.Status().Json, "objects.hash", relative));
        Assert.True(service.Progress().HasErrors);
        Assert.Equal(scanned, service.Session.ScannedRecordContents);
        Assert.Contains(service.ObjectsVerify().Findings, finding => finding.Code == "objects.hash" && finding.Location == stored.Hash);
    }

    [Fact]
    public void AWriteChecksItsOwnBytesDespiteAForgedPersistedResult()
    {
        using var estate = new TestEstate(recordFormat: 3);
        DateTimeOffset at = estate.Clock.AddSeconds(1);
        string id = Ulid.NewUlid(at).Value;
        JsonElement body = Order(Credential());
        AuthoredRecord record = RecordAuthor.Create(new RecordDraft("work-order", estate.OperatorId, body, At: at, Id: id, Format: estate.RecordFormat));
        using (EstateService service = EstateService.Open(estate.Root))
        {
            Assert.False(service.Status().HasErrors);
            using var connection = OpenCache(service);
            using SqliteCommand insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO record_content_checks(scanner_version, digest, findings) VALUES ($version, $digest, '[]');";
            insert.Parameters.AddWithValue("$version", EstateChecks.RecordContentScannerVersion);
            insert.Parameters.AddWithValue("$digest", ContentHash.Sha256(record.Bytes));
            Assert.Equal(1, insert.ExecuteNonQuery());
        }

        using EstateService reopened = EstateService.Open(estate.Root);
        Assert.False(reopened.Status().HasErrors);
        Assert.Equal(0, reopened.Session.ScannedRecordContents);
        WriteOutcome outcome = reopened.NewRecord(new NewRecordRequest("work-order", estate.OperatorId, body, At: RecordParser.FormatTimestamp(at), Id: id));
        Assert.False(outcome.Ok);
        Assert.NotNull(outcome.Problem);
        Assert.Contains(outcome.Problem.Findings, finding => finding.Code == CredentialFinding);
        Assert.False(File.Exists(Path.Combine(estate.Root, record.RelativePath)));
    }

    [Fact]
    public void ACheckedPushStillCallsItsScannerDespiteAForgedViewResult()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        RecordEnvelope record = AddOrder(fixture.Estate, Credential());
        Assert.True(HasFinding(fixture.Service.Status().Json, CredentialFinding, record.ExpectedPath));
        RewritePersistedCheck(fixture.Service, record, EstateChecks.RecordContentScannerVersion, "[]");
        fixture.Reopen();
        Assert.False(HasFinding(fixture.Service.Status().Json, CredentialFinding, record.ExpectedPath));
        int scans = 0;
        fixture.Scanner.BeforeScan = () => scans++;
        fixture.Scanner.Result = new("scanner", "1.2.3", ChangesFlowTests.Basis + ".." + ChangesFlowTests.Head, "findings", 1);

        ChangeResponse outcome = fixture.Service.ChangesPush(fixture.Push);

        Assert.False(outcome.Ok);
        Assert.Contains("did not pass", outcome.Message, StringComparison.Ordinal);
        Assert.Equal(1, scans);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    private static string Credential() => "sk-" + new string('x', 36);

    private static JsonElement Order(string intent) => JsonSerializer.SerializeToElement(new
    {
        key = "CACHE-1", kind = "ordinary", title = "Check one record", intent, scope = OrderScope,
        exitQuestion = "Are findings current?", inputs = Array.Empty<string>(), deliverables = OrderDeliverables,
    });

    private static RecordEnvelope AddOrder(TestEstate estate, string intent) => estate.Add("work-order", estate.OperatorId, Order(intent).GetRawText());

    private static bool HasFinding(JsonElement status, string code, string path) =>
        status.GetProperty("findings").EnumerateArray().Any(finding => finding.GetProperty("code").ValueEquals(code)
            && finding.GetProperty("location").GetString()!.StartsWith(path, StringComparison.Ordinal));

    private static void RewritePersistedCheck(EstateService service, RecordEnvelope record, int version, string result)
    {
        using var connection = OpenCache(service);
        using SqliteCommand update = connection.CreateCommand();
        update.CommandText = """
            UPDATE record_content_checks SET scanner_version = $version, findings = $result
            WHERE scanner_version = $current AND digest = $digest;
            """;
        update.Parameters.AddWithValue("$version", version);
        update.Parameters.AddWithValue("$result", result);
        update.Parameters.AddWithValue("$current", EstateChecks.RecordContentScannerVersion);
        update.Parameters.AddWithValue("$digest", ContentHash.Sha256File(Path.Combine(service.Root, record.ExpectedPath)));
        Assert.Equal(1, update.ExecuteNonQuery());
    }

    private static SqliteConnection OpenCache(EstateService service)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = service.Session.Live.Path, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }
}
