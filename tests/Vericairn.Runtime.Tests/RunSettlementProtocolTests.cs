// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Runtime.Tests;

public sealed class RunSettlementProtocolTests
{
    [Fact]
    public void RecoveryHasAnAdditiveContractAndDefaultInterfaceImplementations()
    {
        Assert.Contains(("POST", "/v1/runs/{id}/settle"), OpenApiDocument.Routes);
        using JsonDocument document = JsonDocument.Parse(OpenApiDocument.Json);
        JsonElement operation = document.RootElement.GetProperty("paths").GetProperty("/v1/runs/{id}/settle").GetProperty("post");
        Assert.Equal("#/components/schemas/RunSettleRequest", operation.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());
        Assert.Equal("#/components/schemas/RunSettleResponse", operation.GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());
        foreach (Type contract in new[] { typeof(RunSettleRequest), typeof(RunSettleResponse) })
            Assert.Equal(contract.GetProperties().Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name)).Order(),
                document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(contract.Name).GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.RunSettle))!.IsAbstract);
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.RunSettleAsync))!.IsAbstract);
    }

    [Fact]
    public async Task SynchronousAsyncAndCancellationBoundClientsSendTheSameRequestAndPreserveTheReceipt()
    {
        using var handler = new SettlementHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://fixture.invalid") };
        using var client = new VericairnClient(http);
        var bound = new CancellationBoundApi(client, TestContext.Current.CancellationToken);
        RunSettleResponse[] responses =
        [
            client.RunSettle("run:one/part", new("principal")),
            await client.RunSettleAsync("run:one/part", new("principal"), TestContext.Current.CancellationToken),
            bound.RunSettle("run:one/part", new("principal")),
            await bound.RunSettleAsync("run:one/part", new("principal"), TestContext.Current.CancellationToken),
        ];
        Assert.Equal(4, handler.Calls);
        Assert.All(responses, response => Assert.Equal(SettlementHandler.Response, response));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        ClientCancelledException failure = await Assert.ThrowsAsync<ClientCancelledException>(() =>
            client.RunSettleAsync("run:one/part", new("principal"), cancelled.Token));
        Assert.False(failure.OutcomeUnknown);
        Assert.Equal(4, handler.Calls);
    }

    [Fact]
    public async Task ReconciliationPreviewAndWriteReachTheSameRouteThroughTheSdk()
    {
        const string route = "/v1/runs/reconcile";
        Assert.Contains(("POST", route), OpenApiDocument.Routes);
        using JsonDocument openApi = JsonDocument.Parse(OpenApiDocument.Json);
        JsonElement operation = openApi.RootElement.GetProperty("paths").GetProperty(route).GetProperty("post");
        Assert.Equal("#/components/schemas/RunReconcileRequest", operation.GetProperty("requestBody").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());
        Assert.Equal("#/components/schemas/RunReconcileResponse", operation.GetProperty("responses").GetProperty("200")
            .GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());

        foreach (Type contract in new[] { typeof(RunReconcileRequest), typeof(RunReconcileItem), typeof(RunReconcileResponse) })
            Assert.Equal(contract.GetProperties().Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name)).Order(),
                openApi.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(contract.Name).GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());

        using var handler = new ReconcileHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://fixture.invalid") };
        using var client = new VericairnClient(http);
        RunReconcileResponse preview = client.RunReconcile(new());
        Assert.Null(preview.Written);
        Assert.Equal("gone", Assert.Single(preview.Runs).Liveness);
        Assert.Equal(2, preview.OpenRuns);
        var bound = new CancellationBoundApi(client, TestContext.Current.CancellationToken);
        RunReconcileResponse result = await bound.RunReconcileAsync(new(preview.By, [Assert.Single(preview.Runs).Settlement]),
            TestContext.Current.CancellationToken);
        Assert.Equal(preview.Runs, result.Runs);
        Assert.NotNull(result.Written);
    }

    [Fact]
    public async Task TheSdkPreparesTheReviewedBatchThenSendsTheNamedPresenceSignature()
    {
        using var estate = new TestEstate(recordFormat: 3);
        var keys = new RecordingCustody(Path.Combine(estate.Root, "phone"));
        string device = Ulid.NewUlid().Value;
        string publicKey = RecordSigning.EncodePublicKey(keys.Create(device));
        using var handler = new PairedReconciliationHandler(device, publicKey);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://fixture.invalid") };
        using var api = new VericairnClient(http);
        CancellationToken token = TestContext.Current.CancellationToken;
        RunReconcileResponse preview = await api.RunReconcileAsync(new(), token);
        Assert.Equal("worker", Assert.Single(preview.Runs).ObservedBy);
        RunReconcileResponse declined = await DeviceSignedRecords.ReconcileRunsWithPresenceAsync(api, preview, keys, device,
            review: _ => false, cancellationToken: token);
        Assert.Equal("declined", declined.Problem?.Code);
        Assert.Empty(keys.Reasons);
        Assert.Equal(0, handler.Writes);

        RunReconcileResponse result = await DeviceSignedRecords.ReconcileRunsWithPresenceAsync(api, preview, keys, device,
            review: plan =>
            {
                Assert.Empty(keys.Reasons);
                Assert.Equal("run-reconciliation", plan.Record.GetProperty("kind").GetString());
                return true;
            }, cancellationToken: token);
        Assert.True(result.Ok, result.Problem?.Message);
        Assert.NotNull(result.Written);
        Assert.Null(result.Prepared);
        Assert.Single(keys.Reasons);
        Assert.Equal(1, handler.Writes);
    }

    private sealed class PairedReconciliationHandler(string device, string publicKey) : HttpMessageHandler
    {
        private const string Pin = "operation:settlement";
        private static readonly string Hash = "sha256:" + new string('a', 64);
        internal int Writes { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            if (request.RequestUri!.AbsolutePath == "/v1/records/signed")
            {
                var sent = await request.Content!.ReadFromJsonAsync<SignedRecordRequest>(ProtocolJson.Options, cancellationToken);
                Assert.NotNull(sent);
                Assert.Equal(("preview-plan", device), (sent.Plan, sent.Device));
                Assert.True(RecordSigning.Verify(publicKey, RecordSigning.Digest(Hash), sent.Signature));
                Writes++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new WriteOutcome(new("observation.json", "observation", Hash), null), options: ProtocolJson.Options),
                };
            }

            Assert.Equal("/v1/runs/reconcile", request.RequestUri.AbsolutePath);
            var reconciliation = await request.Content!.ReadFromJsonAsync<RunReconcileRequest>(ProtocolJson.Options, cancellationToken);
            Assert.NotNull(reconciliation);
            var response = new RunReconcileResponse("person", [new("run", "observed-success", Pin, null, "Exit 0.") { ObservedBy = "worker" }]);
            if (reconciliation.Settlements is not null)
            {
                Assert.Equal("person", reconciliation.By);
                Assert.Equal(Pin, Assert.Single(reconciliation.Settlements));
                Assert.Equal(device, reconciliation.PresenceDevice);
                response = response with
                {
                    Prepared = new("preview-plan", "observation", "2026-11-01T00:00:00Z", Hash, "2026-11-01T00:10:00Z",
                        JsonSerializer.SerializeToElement(new { kind = "run-reconciliation" })),
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(response, options: ProtocolJson.Options) };
        }
    }

    private sealed class ReconcileHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v1/runs/reconcile", request.RequestUri!.AbsolutePath);
            var body = await request.Content!.ReadFromJsonAsync<RunReconcileRequest>(ProtocolJson.Options, cancellationToken);
            string pin = "operation:run@" + "sha256:" + new string('a', 64);
            if (body!.Settlements is not null) Assert.Equal(pin, Assert.Single(body.Settlements));
            RunReconcileResponse response = new("person", [new("run", "observed-success", pin, "2026-11-01T00:00:00Z", "Exit 0.") { Liveness = "gone" }],
                body.Settlements is null ? null : new("observation.json", "observation", "sha256:" + new string('b', 64))) { OpenRuns = 2 };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(response, options: ProtocolJson.Options) };
        }
    }

    private sealed class SettlementHandler : HttpMessageHandler
    {
        internal static readonly RunSettleResponse Response = new("run", "observed-success", "Recovered.", true, new("operation.json", "settlement", "sha256:" + new string('a', 64)));
        internal int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v1/runs/run%3Aone%2Fpart/settle", request.RequestUri!.AbsolutePath);
            Assert.Equal(new RunSettleRequest("principal"), await request.Content!.ReadFromJsonAsync<RunSettleRequest>(ProtocolJson.Options, cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Response, options: ProtocolJson.Options) };
        }
    }
}
