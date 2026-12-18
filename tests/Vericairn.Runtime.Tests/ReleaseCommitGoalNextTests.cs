// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed class ReleaseCommitGoalNextTests
{
    [Theory]
    [InlineData(true, "declared CI", ReleaseCommitVerificationFixture.CiWorkflow)]
    [InlineData(false, "declared local check", """["dotnet","test"]""")]
    public void GoalNextNamesTheCommitAndDeclaredSourceInTextAndJson(bool declareCi, string sourceKind, string sourceName)
    {
        using var flow = new ReleaseCommitVerificationFixture(declareCi);
        using var service = EstateService.Open(flow.Run.Estate.Root);

        NextResponse next = Assert.IsType<NextResponse>(service.GoalNext(flow.Run.Goal.Id));
        JsonElement step = Assert.Single(next.Json.GetProperty("flow").GetProperty("steps").EnumerateArray(),
            s => s.GetProperty("key").GetString() == "release-commit");
        Assert.NotEqual("done", step.GetProperty("state").GetString());
        Assert.Contains(next.Text.Split('\n'), NamesWaitingEvidence);
        Assert.Contains(step.GetProperty("reasons").EnumerateArray(), r => NamesWaitingEvidence(r.GetString()!));

        bool NamesWaitingEvidence(string reason) =>
            reason.Contains("passing verification", StringComparison.OrdinalIgnoreCase)
            && reason.Contains(ReleaseCommitVerificationFixture.Commit, StringComparison.Ordinal)
            && reason.Contains(sourceKind, StringComparison.OrdinalIgnoreCase)
            && reason.Contains(sourceName, StringComparison.Ordinal);
    }
}
