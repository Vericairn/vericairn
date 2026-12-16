// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using Vericairn.BookFixture;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Sdk;

namespace Vericairn.Workbench.Tests;

[Collection("workbench")]
public sealed class HeldCommandsConnectionTests
{
    [Fact]
    public async Task TheUnsignedDesktopConnectionShowsTheAvailableCancelAndCompleteReviewCommands()
    {
        using var estate = new TestEstate(3);
        StoreSigner signer = estate.AdmitFileSigner();
        using EstateService service = EstateService.Open(estate.Root);
        service.KeyStores = [new FileKeyStore(service.Session.Home)];
        service.Providers = new();
        var disposition = new EffectReviewStop("Paperback edition", null, null, "The paperback stays held.", PreviewWhileHeld: true);
        var book = new BookEffectReview
        {
            HoldPublication = true,
            Disposition = disposition,
        };
        Assert.True(service.Providers.RegisterIfAbsent(book));
        RecordEnvelope operation = Assert.IsType<RecordEnvelope>(BookEffectReview.Hold(service, estate.OperatorId, book.Action,
            new(estate.Estate.Reference, new string('x', 512 * 1024))).Operation);
        RecordEnvelope request = Assert.Single(service.Session.Load().Current("operator-request"), item => item.Subject == operation.Reference);
        string cancel = "Example cancel " + operation.Id;
        book.Disposition = disposition with { Cancel = cancel };

        var endpoint = new DaemonEndpoint("pipe", "fixture", 1, "now", estate.Estate.Id, ApiVersion.Current);
        using var connection = new DaemonConnection(estate.Root, _ => endpoint,
            _ => new VericairnClient(new HttpClient(new LocalListingTransport(service, estate.OperatorId))
                { BaseAddress = new("http://fixture.invalid") }));
        CancellationToken token = TestContext.Current.CancellationToken;
        await connection.RefreshAsync(token);
        var act = new OperatorActDocument(() => connection.Api, () => estate.OperatorId, _ => null, () => signer.DeviceId);

        await act.RefreshAsync(token);

        OperatorEffectStopRow held = Assert.Single(act.EffectStops);
        Assert.Equal(cancel, held.Item.Clears);
        string export = $"vericairn operator act --review-request {request.Id} --device {signer.DeviceId} --by {estate.OperatorId}";
        Assert.Contains(export, held.Label, StringComparison.Ordinal);
        Assert.False(held.CanOpen);

        service.KeyStores = [];
        await act.RefreshAsync(token);
        OperatorEffectStopRow waiting = Assert.Single(act.EffectStops);
        Assert.Equal(held.Item.Reason, waiting.Item.Reason);
        Assert.DoesNotContain(cancel, waiting.Label, StringComparison.Ordinal);
        Assert.DoesNotContain(export, waiting.Label, StringComparison.Ordinal);
    }

    private sealed class LocalListingTransport(EstateService service, string principal) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.False(request.Headers.Contains(RequestSigning.DeviceHeader));
            using IDisposable local = service.ForLocalSocketRequest();
            HttpContent content = request.RequestUri!.PathAndQuery switch
            {
                "/v1/health" => JsonContent.Create(service.Health(), options: ProtocolJson.Options),
                "/v1/operator/unfinished" => JsonContent.Create(service.OperatorUnfinished(), options: ProtocolJson.Options),
                string path when path == $"/v1/operator/act?by={principal}&heldCommands=true"
                    => JsonContent.Create(service.OperatorActItems(principal, heldCommands: true), options: ProtocolJson.Options),
                _ => throw new InvalidOperationException("Unexpected Workbench request."),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
