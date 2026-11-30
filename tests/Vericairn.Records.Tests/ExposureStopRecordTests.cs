// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Records.Model;

namespace Vericairn.Records.Tests;

public sealed class ExposureStopRecordTests
{
    [Fact]
    public void AStoppedEffectAndItsExactOperatorRequestAreValid()
    {
        using var fixture = new PolicyFixture();
        (RecordEnvelope operation, RecordEnvelope request) = ExposureStopFixture.Record(fixture);
        Assert.Equal(operation.Reference, request.Subject);
    }

    [Fact]
    public void ASecondRequestForTheSameStopHasAnErrorAtTheSecondRecord()
    {
        using var fixture = new PolicyFixture();
        (RecordEnvelope operation, RecordEnvelope request) = ExposureStopFixture.Record(fixture);
        RecordEnvelope duplicate = fixture.Add("operator-request", PolicyFixture.Body(request), subject: operation.Reference);

        Finding finding = Assert.Single(fixture.Estate.Load().Findings, item => item.Code == "operator-request.duplicate-stop");
        Assert.Equal(Severity.Error, finding.Severity);
        Assert.Equal(duplicate.ExpectedPath, finding.Location);
    }

    [Theory]
    [InlineData("pass", true, "operator-request.subject")]
    [InlineData("stop", false, "record.subject")]
    public void ARequestNeedsTheExactStoppedIntent(string verdict, bool exact, string code)
    {
        using var fixture = new PolicyFixture();
        RecordEnvelope operation = fixture.Add("operation", ExposureStopFixture.Operation(verdict));
        RecordReference subject = exact ? operation.Reference : operation.Reference with { Hash = null };
        RecordEnvelope request = fixture.Add("operator-request", ExposureStopFixture.Request(fixture.Estate), subject: subject);
        Assert.Contains(fixture.Estate.Load().Findings, finding => finding.Code == code
            && finding.Location.StartsWith(request.ExpectedPath, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOperationKeepsTheExposureRecordedInItsIntent(bool omit)
    {
        using var fixture = new PolicyFixture();
        JsonObject body = ExposureStopFixture.Operation();
        RecordEnvelope operation = fixture.Add("operation", body);
        body["status"] = "canceled";
        if (omit) body.Remove("exposure");
        else body["exposure"]!["verdict"] = "pass";
        RecordEnvelope changed = fixture.Add("operation", body, supersedes: operation.Id);
        Assert.Contains(fixture.Estate.Load().Findings, finding => finding.Code == "operation.exposure"
            && finding.Location.StartsWith(changed.ExpectedPath, StringComparison.Ordinal));
    }
}
