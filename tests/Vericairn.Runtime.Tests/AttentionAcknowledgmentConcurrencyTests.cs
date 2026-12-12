// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Microsoft.Data.Sqlite;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class AttentionAcknowledgmentConcurrencyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExpiryPreservesAnAcknowledgmentSavedByAnotherRuntime(bool sameNoticeKey)
    {
        using var estate = new TestEstate(3);
        using EstateService first = EstateService.Open(estate.Root);
        using EstateService second = EstateService.Open(estate.Root);
        const string oldId = "old-observation";
        string newId = sameNoticeKey ? oldId : "new-observation";
        first.McpPublicAttention = () => Observation(oldId, "Earlier observation.");
        AttentionNotice old = Notice(first, estate.OperatorId, oldId);
        Assert.True(Acknowledge(first, estate.OperatorId, old).Ok);

        first.McpPublicAttention = () =>
        {
            // The first runtime has started its attention derivation but has yet to expire the earlier acknowledgment.
            second.McpPublicAttention = () => Observation(newId, "Updated observation.");
            AttentionNotice latest = Notice(second, estate.OperatorId, newId);
            Assert.Equal(sameNoticeKey, latest.Key == old.Key);
            Assert.NotEqual(old.Revision, latest.Revision);
            Assert.True(Acknowledge(second, estate.OperatorId, latest).Ok);
            return Observation(newId, "Updated observation.");
        };
        Assert.NotNull(Notice(first, estate.OperatorId, newId).AcknowledgedAt);

        AttentionNotice remaining = Notice(second, estate.OperatorId, newId);
        Assert.NotNull(remaining.AcknowledgedAt);
        using JsonDocument meta = JsonDocument.Parse(second.Session.Live.Meta("attention:" + estate.OperatorId)!);
        Assert.Equal(remaining.Key, Assert.Single(meta.RootElement.EnumerateObject()).Name);
    }

    [Fact]
    public void ExpiryPreservesAnAcknowledgmentSavedAgainInTheSameSecond()
    {
        using var estate = new TestEstate(3);
        using EstateService first = EstateService.Open(estate.Root);
        using EstateService second = EstateService.Open(estate.Root);
        var clock = new WorkerClock(estate.Clock);
        first.WorkerOptions = second.WorkerOptions = WorkerOptions.Default with { Clock = clock };
        const string id = "reappearing-observation";
        first.McpPublicAttention = () => Observation(id, "An observation.");
        AttentionNotice notice = Notice(first, estate.OperatorId, id);
        string? original = Acknowledge(first, estate.OperatorId, notice).Item?.AcknowledgedAt;
        Assert.NotNull(original);

        first.McpPublicAttention = () =>
        {
            Assert.DoesNotContain(second.AttentionGet(estate.OperatorId).Items, item => item.Key == notice.Key);
            second.McpPublicAttention = () => Observation(id, "An observation.");
            AttentionNotice returned = Notice(second, estate.OperatorId, id);
            Assert.Equal(notice.Revision, returned.Revision);
            Assert.Null(returned.AcknowledgedAt);
            Assert.Equal(original, Acknowledge(second, estate.OperatorId, returned).Item?.AcknowledgedAt);
            return null;
        };

        _ = first.AttentionGet(estate.OperatorId);
        Assert.Equal(original, Notice(second, estate.OperatorId, id).AcknowledgedAt);
    }

    [Fact]
    public void AStaleAcknowledgmentCannotReplaceTheRevisionAcceptedByAnotherRuntime()
    {
        using var estate = new TestEstate(3);
        using EstateService first = EstateService.Open(estate.Root);
        using EstateService second = EstateService.Open(estate.Root);
        const string id = "shared-observation";
        first.McpPublicAttention = () => Observation(id, "Earlier observation.");
        second.McpPublicAttention = () => Observation(id, "Updated observation.");
        AttentionNotice old = Notice(first, estate.OperatorId, id);
        AttentionNotice latest = Notice(second, estate.OperatorId, id);
        Assert.Equal(old.Key, latest.Key);
        Assert.NotEqual(old.Revision, latest.Revision);

        using SqliteConnection audit = OpenAudit(first);
        first.McpPublicAttention = () =>
        {
            Assert.True(Acknowledge(second, estate.OperatorId, latest).Ok);
            return Observation(id, "Earlier observation.");
        };
        Assert.Equal("conflict", Acknowledge(first, estate.OperatorId, old).Problem?.Code);
        Assert.Equal(0L, AuditedUpdates(audit));
        Assert.NotNull(Notice(second, estate.OperatorId, id).AcknowledgedAt);
    }

    [Fact]
    public void ARefusedAcknowledgmentDoesNotExpireAnotherNotice()
    {
        using var estate = new TestEstate(3);
        using EstateService service = EstateService.Open(estate.Root);
        const string oldId = "earlier-observation";
        const string newId = "current-observation";
        service.McpPublicAttention = () => Observation(newId, "Current observation.");
        AttentionNotice current = Notice(service, estate.OperatorId, newId);
        service.McpPublicAttention = () => Observation(oldId, "Earlier observation.");
        AttentionNotice old = Notice(service, estate.OperatorId, oldId);
        Assert.True(Acknowledge(service, estate.OperatorId, old).Ok);
        string key = "attention:" + estate.OperatorId;
        string? saved = service.Session.Live.Meta(key);

        using SqliteConnection audit = OpenAudit(service);
        service.McpPublicAttention = () => Observation(newId, "Current observation.");
        AttentionAcknowledgeRequest request = AttentionAcknowledgmentTests.Request(estate.OperatorId, current);
        Assert.Equal("conflict", service.AttentionAcknowledge(request with { Expected = old.Revision }).Problem?.Code);
        Assert.Equal(saved, service.Session.Live.Meta(key));
        Assert.Equal(0L, AuditedUpdates(audit));

        Assert.True(service.AttentionAcknowledge(request).Ok);
        Assert.Equal(1L, AuditedUpdates(audit));
        using JsonDocument remaining = JsonDocument.Parse(service.Session.Live.Meta(key)!);
        Assert.Equal(current.Key, Assert.Single(remaining.RootElement.EnumerateObject()).Name);
    }

    private static SqliteConnection OpenAudit(EstateService service)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = service.Session.Live.Path, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString());
        connection.Open();
        using SqliteCommand setup = connection.CreateCommand();
        setup.CommandText = """
            CREATE TABLE attention_updates (key TEXT NOT NULL);
            CREATE TRIGGER audit_attention_update AFTER UPDATE ON meta WHEN new.key LIKE 'attention:%'
            BEGIN INSERT INTO attention_updates VALUES (new.key); END;
            """;
        setup.ExecuteNonQuery();
        return connection;
    }

    private static long AuditedUpdates(SqliteConnection connection)
    {
        using SqliteCommand count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM attention_updates;";
        return (long)count.ExecuteScalar()!;
    }

    private static (string Subject, string SubjectId, string State, string Why, string Next) Observation(string id, string why) =>
        ("Runtime observation", id, "unavailable", why, "Inspect the runtime.");

    private static AttentionNotice Notice(EstateService service, string principal, string id) =>
        AttentionAcknowledgmentTests.Notice(service, principal, id);

    private static AttentionAcknowledgeResponse Acknowledge(EstateService service, string principal, AttentionNotice item) =>
        service.AttentionAcknowledge(AttentionAcknowledgmentTests.Request(principal, item));
}
