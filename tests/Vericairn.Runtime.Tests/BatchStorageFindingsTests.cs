// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;

namespace Vericairn.Runtime.Tests;

public sealed class BatchStorageFindingsTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AStorageRefusalKeepsTheAdvisoryFromAnAdmittedBatch(int stopAt)
    {
        using var f = new ReleasePlanningFixture();
        JsonObject body = PolicyFixture.Body(f.First);
        body["title"] = "Finish by October13";
        RecordEnvelope revised = f.Records.Add("work-order", body, supersedes: f.First.Id);
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [revised.Id] = revised.ComputedHash,
            [f.Second.Id] = f.Second.ComputedHash,
        };
        int attempts = 0;
        f.Api.BeforeStoringTogether = _ =>
        {
            if (++attempts == stopAt) throw new IOException("Fixture storage interrupted.");
        };
        int before = f.Model.Records.Count;

        WorkMovePlanResponse failed = f.Api.WorkMovePlan("PLAN-1", f.Move with { ExpectedWork = expected });

        Assert.Equal(stopAt, attempts);
        Assert.Equal(stopAt - 1, failed.Written.Count);
        Assert.Equal(before + failed.Written.Count, f.Model.Records.Count);
        Assert.Equal("refused", failed.Problem!.Code);
        Assert.Contains("could not be stored", failed.Problem.Message, StringComparison.Ordinal);
        FindingDto advisory = Assert.Single(failed.Problem.Findings, finding => finding.Code == "writing.spacing");
        Assert.Equal("warning", advisory.Severity);
        Assert.Contains("October13", advisory.Message, StringComparison.Ordinal);
        Assert.StartsWith("records/work-order/", advisory.Location, StringComparison.Ordinal);
    }
}
