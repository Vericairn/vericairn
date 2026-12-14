// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

[Collection("status-performance")]
public sealed class FirstAuthorityCostTests(ITestOutputHelper output)
{
    [Fact]
    public void FirstAuthorityCheckAtFirstPartySizeReadsAndParsesTheRecordsOnce()
    {
        const int records = 22_397;
        const string costTests = "VERICAIRN_COST_TESTS";
        Assert.SkipUnless(Environment.GetEnvironmentVariable(costTests) == "1", $"The first-authority cost test runs when {costTests} is 1.");

        using var fixture = new HistoryFixture();
        int existing = Directory.EnumerateFiles(Path.Combine(fixture.Root, EstateLayout.RecordsDirectory), "*.json", SearchOption.AllDirectories).Count();
        for (int index = existing; index < records; index++)
        {
            fixture.Estate.Add("work-order", fixture.Estate.OperatorId, HistoryFixture.Order($"CFA-{index}"));
        }

        using EstateService service = EstateService.OpenReadOnly(fixture.Root);
        JudgmentContext judgments = service.Session.Judgments;
        var clock = Stopwatch.StartNew();
        (FirstAuthorityResponse? response, Problem? problem) = service.FirstAuthority(new FirstAuthorityRequest(Device: fixture.OperatorDevice.Id, Check: true));
        clock.Stop();

        Assert.Null(problem);
        Assert.NotNull(response);
        FirstAuthorityCandidate candidate = Assert.Single(response.Candidates);
        Assert.Equal(fixture.OperatorDevice.Id, candidate.Device);
        Assert.Equal(candidate.Admission, response.Change?.After);
        Assert.False(response.Applied);
        output.WriteLine($"First-authority check at {records:N0} records: {clock.Elapsed.TotalSeconds:F2} s, {judgments.Parses:N0} parses, {judgments.Judgments:N0} full judgments.");
        Assert.Equal(records, judgments.Parses);
        Assert.Equal(0, judgments.Judgments);
    }
}
