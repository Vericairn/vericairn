// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Runtime.Tests;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

[Collection("daemon")]
public sealed class ReleaseDispatchRecordApiTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnInitialDispatchWithoutSignedFactsIsRefusedBeforeSigning(bool sdk)
    {
        DaemonTestHome.Ensure();
        using var fixture = new GitHubProductReleaseProofTests.Fixture();
        var request = new NewRecordRequest("operation", fixture.Observe.By,
            JsonSerializer.SerializeToElement(fixture.DispatchIntent(historical: true)), fixture.ReleaseSubject);
        using var http = new HttpClient(new PolicyAdoptionApiTests.RouteHandler(fixture.Service)) { BaseAddress = new Uri("http://fixture.invalid") };
        using var client = new VericairnClient(http);
        int signatures = 0;
        fixture.Service.BeforeSigningRecord = () => signatures++;
        var before = fixture.RecordPins();
        WriteOutcome result;
        if (sdk)
            result = await Task.Run(() => client.NewRecord(request), TestContext.Current.CancellationToken);
        else
        {
            CancellationToken cancellation = TestContext.Current.CancellationToken;
            using HttpResponseMessage raw = await http.PostAsJsonAsync("/v1/records", request, ProtocolJson.Options, cancellation);
            Assert.Equal(System.Net.HttpStatusCode.UnprocessableEntity, raw.StatusCode);
            result = Assert.IsType<WriteOutcome>(await raw.Content.ReadFromJsonAsync<WriteOutcome>(ProtocolJson.Options, cancellation));
        }

        Assert.False(result.Ok);
        Assert.Contains("release submit", result.Problem!.Message, StringComparison.Ordinal);
        Assert.Equal(before, fixture.RecordPins());
        Assert.Equal(0, signatures);
        Assert.Equal(0, fixture.Dispatches);
        Assert.Empty(fixture.Reads);
    }
}
