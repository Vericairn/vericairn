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

        FlowPosition.StepInstance step = EvaluateAtClock(flow);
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
        FlowPosition.StepInstance before = EvaluateAtClock(flow);
        Assert.NotEqual("done", before.State);
        Assert.DoesNotContain(before.Outputs, o => o.Name == "check");

        flow.Run.Estate.SetClock(renewal.AtTime);
        FlowPosition.StepInstance renewed = EvaluateAtClock(flow);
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
        FlowPosition.StepInstance before = EvaluateAtClock(flow);
        Assert.Equal(expiring.Id, Assert.Single(before.Outputs, o => o.Name == "check").Carrier.Id);

        flow.Run.Estate.SetClock(expires);
        FlowPosition.StepInstance after = EvaluateAtClock(flow);
        Assert.Equal("done", after.State);
        Assert.Equal(current.Id, Assert.Single(after.Outputs, o => o.Name == "check").Carrier.Id);
    }

    [Fact]
    public void TheMatchedEvidenceMustHaveBeenObservedAtTheEvaluationTime()
    {
        using var flow = new ReleaseCommitVerificationFixture();
        RecordEnvelope verification = flow.VerifyCi();
        EstateModel model = flow.Run.Estate.Load();
        DateTimeOffset observedAt = verification.AtTime.AddTicks(1);
        model.MatchExternalEvidence = (_, record, _, _) => record.Id == verification.Id ? new(observedAt) : default;

        Assert.NotEqual("done", Evaluate(verification.AtTime).State);
        Assert.Equal("done", Evaluate(observedAt).State);

        FlowPosition.StepInstance Evaluate(DateTimeOffset at) =>
            Assert.Single(FlowPosition.Derive(model, flow.Run.Goal, at).Steps, step => step.Name == Step);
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

    private static FlowPosition.StepInstance EvaluateAtClock(ReleaseCommitVerificationFixture flow)
    {
        EstateModel model = flow.Run.Estate.Load();
        // These record-layer tests exercise timing after an opaque evidence match. Runtime tests stand in the provider.
        model.MatchExternalEvidence = (_, record, _, _) => new(record.AtTime);
        FlowPosition.Position position = FlowPosition.Derive(model, flow.Run.Goal, flow.Run.Estate.Clock);
        return Assert.Single(position.Steps, step => step.Name == Step);
    }

}
