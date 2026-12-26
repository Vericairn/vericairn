// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Runtime.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class ReleaseDispatchRecordCommandTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void RecordsNewRefusesAnInitialDispatchWithoutItsSignedFacts(int format)
    {
        using var fixture = new GitHubProductReleaseProofTests.Fixture(recordFormat: format);
        string scratch = CliHarness.TempDirectory("release-record");
        try
        {
            string body = CliHarness.WriteJson(scratch, "operation.json", fixture.DispatchIntent(historical: true).ToJsonString());
            int signatures = 0;
            fixture.Service.BeforeSigningRecord = () => signatures++;
            var before = fixture.RecordPins();

            CliHarness.Outcome response = CliHarness.RunWithApi(fixture.Service, null, "--estate", fixture.Root, "--json", "records", "new", "operation",
                "--by", fixture.Observe.By, "--subject", fixture.ReleaseSubject, "--body", body);

            Assert.NotEqual(0, response.Code);
            Assert.Contains("release submit", response.Out + response.Err, StringComparison.Ordinal);
            Assert.Equal(before, fixture.RecordPins());
            Assert.Equal(0, signatures);
            Assert.Equal(0, fixture.Dispatches);
            Assert.Empty(fixture.Reads);
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }
}
