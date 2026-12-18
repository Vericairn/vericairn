// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Tests;

public sealed class ReleaseCommitVerificationExpiryTests
{
    private const string Step = "release-commit";

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    public void PassingVerificationStopsCountingAtExpiry(int ticksFromExpiry, bool current)
    {
        using var flow = new ReleaseCommitVerificationFixture();
        DateTimeOffset expires = flow.Run.Estate.Clock.AddMinutes(1);
        RecordEnvelope verification = flow.VerifyCi(expires: expires);
        flow.Run.AssertValid();
        flow.Run.Estate.SetClock(expires.AddTicks(ticksFromExpiry));

        FlowPosition.StepInstance step = flow.Run.Step(Step);
        if (current)
        {
            Assert.Equal("done", step.State);
            Assert.Equal(verification.Id, Assert.Single(step.Outputs, o => o.Name == "check").Carrier.Id);
        }
        else
        {
            Assert.NotEqual("done", step.State);
            Assert.DoesNotContain(step.Outputs, o => o.Name == "check");
        }
    }

    [Fact]
    public void LaterPassingVerificationRenewsTheClaimAtItsRecordedTime()
    {
        using var flow = new ReleaseCommitVerificationFixture();
        DateTimeOffset expires = flow.Run.Estate.Clock.AddMinutes(1);
        flow.VerifyCi(expires: expires);

        flow.Run.Estate.SetClock(expires.AddMinutes(1));
        RecordEnvelope renewal = flow.VerifyCi();
        flow.Run.AssertValid();

        flow.Run.Estate.SetClock(renewal.AtTime.AddTicks(-1));
        FlowPosition.StepInstance before = flow.Run.Step(Step);
        Assert.NotEqual("done", before.State);
        Assert.DoesNotContain(before.Outputs, o => o.Name == "check");

        flow.Run.Estate.SetClock(renewal.AtTime);
        FlowPosition.StepInstance renewed = flow.Run.Step(Step);
        Assert.Equal("done", renewed.State);
        Assert.Equal(renewal.Id, Assert.Single(renewed.Outputs, o => o.Name == "check").Carrier.Id);
    }

    [Fact]
    public void TheCheckOutputKeepsTheCurrentPassWhenANewerPassExpires()
    {
        using var flow = new ReleaseCommitVerificationFixture();
        RecordEnvelope current = flow.VerifyCi();
        DateTimeOffset expires = flow.Run.Estate.Clock.AddMinutes(1);
        RecordEnvelope expiring = flow.VerifyCi(expires: expires);
        flow.Run.AssertValid();

        flow.Run.Estate.SetClock(expires.AddTicks(-1));
        FlowPosition.StepInstance before = flow.Run.Step(Step);
        Assert.Equal(expiring.Id, Assert.Single(before.Outputs, o => o.Name == "check").Carrier.Id);

        flow.Run.Estate.SetClock(expires);
        FlowPosition.StepInstance after = flow.Run.Step(Step);
        Assert.Equal("done", after.State);
        Assert.Equal(current.Id, Assert.Single(after.Outputs, o => o.Name == "check").Carrier.Id);
    }

    [Fact]
    public void TheOriginalFlowStillCountsItsDocumentationChecksAfterExpiry()
    {
        using var flow = new ReleaseCommitVerificationFixture(legacy: true);
        DateTimeOffset expires = flow.Run.Estate.Clock.AddMinutes(1);
        RecordEnvelope[] checks = flow.Run.Estate.Load().Current("verification").ToArray();
        foreach (RecordEnvelope check in checks)
        {
            JsonObject body = PolicyFixture.Body(check);
            body["expires"] = RecordParser.FormatTimestamp(expires);
            flow.Run.Add("verification", body, builder: true, subject: check.Subject, supersedes: check.Id);
        }

        flow.Run.AssertValid();
        flow.Run.Estate.SetClock(expires.AddTicks(-1));
        FlowPosition.StepInstance before = flow.Run.Step("docs-before-freeze");
        Assert.Equal("done", before.State);
        string carrier = Assert.Single(before.Outputs).Carrier.Id;

        flow.Run.Estate.SetClock(expires.AddTicks(1));
        FlowPosition.StepInstance after = flow.Run.Step("docs-before-freeze");
        Assert.Equal("done", after.State);
        Assert.Equal(carrier, Assert.Single(after.Outputs).Carrier.Id);
        Assert.Equal("done", flow.Run.Step(Step).State);
        Assert.Equal("frozen-index", Assert.Single(flow.Run.Step(Step).Outputs).Name);
    }
}
