// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Microsoft.Data.Sqlite;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Events;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class AttentionContentCacheTests
{
    private const string CredentialFinding = "secrets.pattern";
    private static readonly string[] OrderScope = ["test records"];
    private static readonly string[] OrderDeliverables = ["Current findings"];

    [Fact]
    public void AnAdvisoryMissCannotPruneAnAcknowledgment()
    {
        using var estate = new TestEstate(3);
        RecordEnvelope record = AddOrder(estate, "sk-" + new string('x', 36));
        string meta = "attention:" + estate.OperatorId;
        string? acknowledgedAt;
        string? saved;
        using (EstateService service = EstateService.Open(estate.Root))
        {
            AttentionNotice notice = FindingNotice(service);
            AttentionAcknowledgeResponse acknowledgment = service.AttentionAcknowledge(AttentionAcknowledgmentTests.Request(estate.OperatorId, notice));
            Assert.True(acknowledgment.Ok, acknowledgment.Problem?.Message);
            acknowledgedAt = acknowledgment.Item!.AcknowledgedAt;
            saved = service.Session.Live.Meta(meta);
            Assert.NotNull(saved);
            ReplaceCachedFindings(service, record, []);
        }

        using EstateService reopened = EstateService.Open(estate.Root);
        Assert.False(reopened.Progress().HasErrors);
        AttentionResponse attention = reopened.AttentionGet();
        Assert.Equal(saved, reopened.Session.Live.Meta(meta));
        Assert.Equal(acknowledgedAt, Assert.Single(attention.Items, item => item.State == CredentialFinding).AcknowledgedAt);
    }

    [Fact]
    public void AStatusPresentationCannotExpireAnAcknowledgmentFromCachedFindings()
    {
        using var estate = new TestEstate(3);
        RecordEnvelope record = AddOrder(estate, "sk-" + new string('x', 36));
        string meta = "attention:" + estate.OperatorId;
        using EstateService writer = EstateService.Open(estate.Root);
        AttentionNotice notice = FindingNotice(writer);
        Assert.True(writer.AttentionAcknowledge(AttentionAcknowledgmentTests.Request(estate.OperatorId, notice)).Ok);
        string? saved = writer.Session.Live.Meta(meta);
        Assert.NotNull(saved);
        ReplaceCachedFindings(writer, record, []);

        using EstateService reader = OpenForStatus(estate.Root);
        using (reader.Command(presentsStatusAttention: true))
        {
            Assert.False(reader.Status().HasErrors);
            Assert.DoesNotContain(reader.AttentionGet().Items, item => item.Key == notice.Key);
        }
        Assert.Equal(saved, reader.Session.Live.Meta(meta));
        Assert.NotNull(FindingNotice(reader).AcknowledgedAt);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void StatusExpiresAnAcknowledgmentBeforeTheSameFindingReturns(bool keepCleanRecord, int expectedScans)
    {
        using var estate = new TestEstate(3);
        RecordEnvelope record = AddOrder(estate, "sk-" + new string('x', 36));
        string path = Path.Combine(estate.Root, record.ExpectedPath);
        byte[] original = File.ReadAllBytes(path);
        AttentionNotice originalNotice;
        using (EstateService writer = EstateService.Open(estate.Root))
        {
            originalNotice = FindingNotice(writer);
            Assert.True(writer.AttentionAcknowledge(AttentionAcknowledgmentTests.Request(estate.OperatorId, originalNotice)).Ok);
        }

        File.Delete(path);
        if (keepCleanRecord) Assert.Equal(record.ExpectedPath, AddOrder(estate, "A clean record", record.Id).ExpectedPath);
        // A prior advisory read, without attention, can already have persisted the changed bytes' findings.
        using (EstateService progress = EstateService.Open(estate.Root)) progress.Progress();

        long scans;
        using (EstateService reader = OpenForStatus(estate.Root))
        using (reader.Command(presentsStatusAttention: true))
        {
            Assert.False(reader.Status().HasErrors);
            Assert.DoesNotContain(reader.AttentionGet().Items, item => item.Key == originalNotice.Key);
            Assert.Equal(1, reader.Session.Judgments.RepositoryCheckPasses);
            scans = reader.Session.ScannedRecordContents;
        }

        File.WriteAllBytes(path, original);
        using EstateService reopened = OpenForStatus(estate.Root);
        using IDisposable command = reopened.Command(presentsStatusAttention: true);
        Assert.True(reopened.Status().HasErrors);
        AttentionNotice returned = FindingNotice(reopened);
        Assert.Equal(originalNotice.Revision, returned.Revision);
        Assert.Null(returned.AcknowledgedAt);
        Assert.Equal(expectedScans, scans);
        Assert.Equal(0, reopened.Session.ScannedRecordContents);
    }

    [Fact]
    public void StatusAndAttentionShareTheWalkWhenTheFirstAcknowledgmentArrivesBetweenThem()
    {
        using var estate = new TestEstate(3);
        AddOrder(estate, "sk-" + new string('x', 36));
        using EstateService writer = EstateService.Open(estate.Root);
        AttentionNotice notice = FindingNotice(writer);

        using EstateService reader = OpenForStatus(estate.Root);
        using IDisposable command = reader.Command(presentsStatusAttention: true);
        Assert.True(reader.Status().HasErrors);
        Assert.True(writer.AttentionAcknowledge(AttentionAcknowledgmentTests.Request(estate.OperatorId, notice)).Ok);
        Assert.NotNull(FindingNotice(reader).AcknowledgedAt);
        Assert.Equal(1, reader.Session.Judgments.RepositoryCheckPasses);
    }

    [Fact]
    public void AStatusWalkCannotExpireAnAcknowledgmentSavedAfterItWalkedTheTree()
    {
        using var estate = new TestEstate(3);
        using EstateService reader = OpenForStatus(estate.Root);
        using IDisposable command = reader.Command(presentsStatusAttention: true);
        Assert.False(reader.Status().HasErrors);

        estate.WriteFile("unexpected.txt", "Appeared after status walked the tree.");
        using EstateService writer = EstateService.Open(estate.Root);
        AttentionNotice notice = Assert.Single(writer.AttentionGet().Items, item => item.State == "layout.unexpected");
        Assert.True(writer.AttentionAcknowledge(AttentionAcknowledgmentTests.Request(estate.OperatorId, notice)).Ok);
        string? saved = writer.Session.Live.Meta("attention:" + estate.OperatorId);
        Assert.NotNull(saved);

        Assert.DoesNotContain(reader.AttentionGet().Items, item => item.Key == notice.Key);
        Assert.Equal(saved, reader.Session.Live.Meta("attention:" + estate.OperatorId));
        Assert.Equal(1, reader.Session.Judgments.RepositoryCheckPasses);
    }

    [Fact]
    public void JournalBackedAttentionReusesOnlyLocallyScannedContentOnTheNextView()
    {
        using var estate = new TestEstate(3);
        RecordEnvelope record = AddOrder(estate, "sk-" + new string('x', 36));
        using (EstateService writer = EstateService.Open(estate.Root))
        {
            Assert.True(writer.Progress().HasErrors);
            ReplaceCachedFindings(writer, record, []);
        }

        string directory = Path.Combine(Path.GetTempPath(), "vericairn-attention-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            using EstateService service = EstateService.Open(estate.Root);
            Assert.False(service.Status().HasErrors);
            service.EnableEvents(directory);
            int records = EstateLoader.EnumerateRecordFiles(estate.Root).Count;
            Assert.Contains(service.AttentionGet().Items, item => item.State == CredentialFinding);
            Assert.Equal(records, service.Session.ScannedRecordContents);
            Assert.Contains(service.AttentionGet().Items, item => item.State == CredentialFinding);
            Assert.Equal(records, service.Session.ScannedRecordContents);

            // A cursor failure still answers the trusted attention read.
            service.EventPassStarting = () => throw new IOException("Journal unavailable.");
            AttentionResponse fallback = service.AttentionGet();
            Assert.Null(fallback.EventsCursor);
            Assert.Contains(fallback.Items, item => item.State == CredentialFinding);
            Assert.Equal(records, service.Session.ScannedRecordContents);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void AttentionRegistrationAndTheEventPumpUseFreshFindings()
    {
        using var estate = new TestEstate(3);
        RecordEnvelope record = AddOrder(estate, "sk-" + new string('x', 36));
        string directory = Path.Combine(Path.GetTempPath(), "vericairn-attention-cache-events-" + Guid.NewGuid().ToString("N"));
        try
        {
            string cursor;
            using (EstateService service = EstateService.Open(estate.Root))
            {
                Assert.True(service.Progress().HasErrors);
                service.EnableEvents(directory);
                AttentionResponse attention = service.AttentionGet(estate.OperatorId);
                Assert.Contains(attention.Items, item => item.State == CredentialFinding);
                cursor = Assert.IsType<string>(attention.EventsCursor);
                ReplaceCachedFindings(service, record, []);
            }

            using EstateService reopened = EstateService.Open(estate.Root);
            Assert.False(reopened.Progress().HasErrors);
            reopened.EnableEvents(directory);
            var filter = new EventFilter(Kinds: ["attention"], Types: ["finding"], Categories: ["failed-check"]);
            var (existing, problem) = reopened.OpenEvents(cursor, filter, estate.OperatorId);
            Assert.Null(problem);
            Assert.NotNull(existing);
            using var listening = existing.Listen();
            reopened.DeriveEvents();
            EventBatch changes = existing.Read();
            Assert.False(changes.Reset);
            Assert.Empty(changes.Events);

            EventsResponse builderStart = reopened.Events(filter: new EventFilter(Kinds: ["record"]), principal: estate.BuilderId);
            Assert.Null(builderStart.Problem);
            var (registered, registrationProblem) = reopened.OpenEvents(builderStart.Cursor, filter, estate.BuilderId);
            Assert.Null(registrationProblem);
            Assert.NotNull(registered);
            EventEnvelope actual = Assert.Single(registered.Read().Events);
            Assert.Equal(("raised", "finding", estate.BuilderId), (actual.Change, actual.Subject.Type, actual.To));

            using var builderListening = registered.Listen();
            long passes = reopened.Session.Judgments.RepositoryCheckPasses;
            reopened.DeriveEvents();
            Assert.Equal(passes + 1, reopened.Session.Judgments.RepositoryCheckPasses);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static AttentionNotice FindingNotice(EstateService service) => Assert.Single(service.AttentionGet().Items, item => item.State == CredentialFinding);

    private static EstateService OpenForStatus(string root) => EstateService.Open(root, null, null, oneShot: true,
        judgments: new JudgmentContext(new SignatureTables()));

    internal static RecordEnvelope AddOrder(TestEstate estate, string intent, string? id = null) => estate.Add("work-order", estate.OperatorId, JsonSerializer.Serialize(new
    {
        key = "CACHE-1", kind = "ordinary", title = "Check one record", intent, scope = OrderScope,
        exitQuestion = "Are findings current?", inputs = Array.Empty<string>(), deliverables = OrderDeliverables,
    }), id: id);

    internal static void ReplaceCachedFindings(EstateService service, RecordEnvelope record, Finding[] findings)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = service.Session.Live.Path, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString());
        connection.Open();
        using SqliteCommand update = connection.CreateCommand();
        update.CommandText = "UPDATE record_content_checks SET findings = $findings WHERE scanner_version = $version AND digest = $digest;";
        update.Parameters.AddWithValue("$findings", JsonSerializer.Serialize(findings));
        update.Parameters.AddWithValue("$version", EstateChecks.RecordContentScannerVersion);
        update.Parameters.AddWithValue("$digest", ContentHash.Sha256File(Path.Combine(service.Root, record.ExpectedPath)));
        Assert.Equal(1, update.ExecuteNonQuery());
    }
}
