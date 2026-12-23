// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

public sealed class TargetHistoryProviderTests
{
    [Theory]
    [InlineData(true, false, null)]
    [InlineData(true, false, "The host returned only part of the requested data.")]
    [InlineData(false, false, null)]
    [InlineData(false, false, "The branch head is unavailable.")]
    [InlineData(false, true, null)]
    public void AnUnsetReadStatusForIncompleteOrInconsistentHistoryAsksTheOperator(bool hasLanding, bool complete, string? reason)
    {
        var provider = new TargetAuditTests.AuditProvider();
        using var fixture = new Fixture(provider: provider);
        string device = fixture.Estate.AdmitFileSigner().DeviceId;
        fixture.SeedPull();
        ChangeResponse merge = fixture.Service.ChangesMerge(fixture.Merge);
        Assert.True(merge.Ok, merge.Message);
        Assert.Null(merge.AuditAsk);
        provider.TargetHistory = (baseline, _) => new(hasLanding ? Merged : null,
            hasLanding ? [new(Merged, false, baseline)] : [], Complete: complete, Reason: reason);

        var custody = new RecordingCustody(VericairnHome.Path());
        fixture.Service.KeyStores = [custody];
        fixture.Service.PresenceRequired = id => id == device;
        long cursor = fixture.Service.PresencePrompts(new()).Cursor;

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });

        Assert.False(result.Ok);
        Assert.Equal("uncertain", result.Status);
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope audit = model.ById[Assert.IsType<RecordWritten>(result.Observation).Id];
        JsonElement target = audit.Body.GetProperty("target");
        Assert.Equal("false", target.GetProperty("historyComplete").GetString());
        Assert.Equal("true", target.GetProperty("historyAttention").GetString());
        Assert.Equal(hasLanding ? "1" : "0", target.GetProperty("matched").GetString());
        Assert.Equal("0", target.GetProperty("unmatched").GetString());
        RecordEnvelope ask = Assert.Single(model.Current("ask"));
        Assert.Equal(ask.Id, result.Ask?.Id);
        Assert.Equal(audit.Reference, ask.Subject);
        string question = EstateModel.BodyString(ask, "question")!;
        Assert.Contains("The target commit history could not be read completely.", question, StringComparison.Ordinal);
        if (reason is not null) Assert.Contains(reason, question, StringComparison.Ordinal);
        IReadOnlyList<PresenceNotice> notices = fixture.Service.PresencePrompts(new(cursor)).Notices;
        Assert.Equal(3, Assert.Single(notices, notice => notice.Kind == "announced").Count);
        Assert.Equal(4, Assert.Single(notices, notice => notice.Kind == "added").Count);
        Assert.Equal(4, notices.Count(notice => notice.Kind == "prompt"));
        Assert.Equal(4, custody.Reasons.Count);
        Assert.Equal("Signed 4 of 4.", notices[^1].Text);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(null, true, null)]
    [InlineData(true, false, "The queue workflow could not be read.")]
    public void ACompleteConsistentIntervalOrAnExplicitlyReadIntervalKeepsItsReading(bool? read, bool complete, string? reason)
    {
        var provider = new TargetAuditTests.AuditProvider();
        using var fixture = new Fixture(provider: provider);
        fixture.SeedPull();
        ChangeResponse merge = fixture.Service.ChangesMerge(fixture.Merge);
        Assert.True(merge.Ok, merge.Message);
        provider.TargetHistory = (baseline, _) => new(Merged, [new(Merged, false, baseline)], Complete: complete, Reason: reason)
        {
            CommitHistoryRead = read,
        };

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });

        Assert.Equal(complete, result.Ok);
        Assert.Equal(complete ? "observed-success" : "uncertain", result.Status);
        Assert.Null(result.Ask);
        Assert.Empty(fixture.Service.Session.Load().Current("ask"));
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }
}
