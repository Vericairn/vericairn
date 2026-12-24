// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

/// <summary>OPS-24 (0.9.4): the reviewed act over the API and the SDK, bound to the authenticated device.</summary>
[Collection("daemon")]
public sealed class OperatorActApiTests
{
    public OperatorActApiTests() => DaemonTestHome.Ensure();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SdkAndApiCarryTheReviewedListAndTheActWithoutASocket(bool asynchronous)
    {
        using var f = new OperatorCloseFixture();
        f.Add("STEP-1");
        // From 0.9.7 (FIX-202) a held step travels with the listing, apart from the ready items.
        f.Add("HELD", reviewOutcome: "findings");
        OperatorAnswerTests.Ask(f, "Ship it?", "Ship it now.");
        RecordEnvelope publication = f.Estate.AddRepositoryPublicationRequest();
        await using ServiceProvider services = new ServiceCollection().AddLogging().AddRouting().BuildServiceProvider();
        var routes = new MemoryRoutes(services);
        ApiRoutes.Map(routes, f.Api, () => Assert.Fail("An act cannot shut down the runtime."));
        using var client = new VericairnClient(new HttpClient(new RouteTransport(routes, services)) { BaseAddress = new Uri("http://localhost/") });
        OperatorActListResponse listed = asynchronous
            ? await client.OperatorActItemsAsync(f.Estate.OperatorId, TestContext.Current.CancellationToken) : client.OperatorActItems(f.Estate.OperatorId);
        Assert.True(listed.Ok, listed.Problem?.Message);
        Assert.Equal(JsonSerializer.Serialize(f.Api.OperatorActItems(f.Estate.OperatorId), ProtocolJson.Options), JsonSerializer.Serialize(listed, ProtocolJson.Options));
        Assert.Equal(("close:HELD", "review"), (listed.Held[0].Id, listed.Held[0].Hold));
        OperatorHeldItem heldPublication = Assert.Single(listed.Held, item => item.Kind == OperatorHeldItem.RepositoryPublication);
        Assert.Equal(new OperatorClosePin(publication.Id, publication.ComputedHash), heldPublication.Subject);
        Assert.Equal("separate-command", heldPublication.Hold);
        using JsonDocument schema = JsonDocument.Parse(OpenApiDocument.Json);
        JsonElement hold = schema.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("OperatorHeldItem")
            .GetProperty("properties").GetProperty("hold");
        string?[] allowedHolds = [.. hold.GetProperty("enum").EnumerateArray().Select(value => value.GetString())];
        Assert.All(listed.Held, item => Assert.Contains(item.Hold, allowedHolds));
        Assert.Contains("separate-command", hold.GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.Contains($"vericairn operator done {publication.Id} --by {f.Estate.OperatorId} --expected {publication.ComputedHash}",
            heldPublication.Clears, StringComparison.Ordinal);
        Assert.DoesNotContain(listed.Items, item => item.Subject.Id == publication.Id);
        var misplaced = new OperatorActChoice("request:" + publication.Id, "sign", heldPublication.Subject, []);
        OperatorActResponse refused = await client.OperatorActAsync(new(f.Estate.OperatorId, [listed.Items[0].Choose(), misplaced]),
            TestContext.Current.CancellationToken);
        Assert.Empty(refused.Written);
        Assert.Contains(heldPublication.Clears, refused.Problem?.Message, StringComparison.Ordinal);
        OperatorCloseCandidatesResponse closing = asynchronous ? await client.OperatorCloseCandidatesAsync(TestContext.Current.CancellationToken) : client.OperatorCloseCandidates();
        Assert.Equal(JsonSerializer.Serialize(f.Api.OperatorCloseCandidates(), ProtocolJson.Options), JsonSerializer.Serialize(closing, ProtocolJson.Options));
        Assert.Equal("HELD", Assert.Single(closing.Held).Key);
        Assert.Equal("denied", client.OperatorActItems(f.Estate.BuilderId).Problem?.Code);
        var request = new OperatorActRequest(f.Estate.OperatorId, [listed.Items[0].Choose(), listed.Items[1].Choose("wait")], All: true);
        OperatorActResponse acted = asynchronous ? await client.OperatorActAsync(request, TestContext.Current.CancellationToken) : client.OperatorAct(request);
        Assert.True(acted.Ok, acted.Problem?.Message);
        Assert.Equal("close:STEP-1", Assert.Single(acted.Written).Item);
        OperatorActListResponse remaining = await new CancellationBoundApi(client, TestContext.Current.CancellationToken).OperatorActItemsAsync(f.Estate.OperatorId, TestContext.Current.CancellationToken);
        Assert.Equal("answer", Assert.Single(remaining.Items).Kind);
        Assert.Equal(0, f.Api.Validate().Errors);
    }

    [Fact]
    public async Task AnAddressedOperatorsHeldPushOpensAsTheCanonicalRenderingOnlyFromTheLocalSocket()
    {
        using var stop = new StoppedChangeFixture();
        EstateService runtime = stop.Service;
        await using ServiceProvider services = new ServiceCollection().AddLogging().AddRouting().BuildServiceProvider();
        var routes = new MemoryRoutes(services);
        ApiRoutes.Map(routes, runtime, () => Assert.Fail("A held push review cannot shut down the runtime."));
        using var client = new VericairnClient(new HttpClient(new RouteTransport(routes, services)) { BaseAddress = new Uri("http://localhost/") });
        CancellationToken token = TestContext.Current.CancellationToken;
        string by = stop.Resume.By;
        OperatorActListResponse local;
        using var signer = stop.DesktopSigner();
        using (runtime.ForLocalSocketRequest())
        {
            OperatorActListResponse listed = await client.OperatorActItemsAsync(by, heldCommands: true, token);
            Assert.DoesNotContain(listed.Items, item => item.Subject.Id == stop.Request.Id);
            OperatorHeldItem held = Assert.Single(listed.Held, item => item.Kind == "effect-stop");
            Assert.Equal(("effect-unavailable", stop.Request.Id), (held.Hold, held.Subject.Id));
            Assert.True(held.LocalPreviewAvailable);
            Assert.Contains(stop.Operation.Id, held.Reason, StringComparison.Ordinal);
            Assert.DoesNotContain("operator done", held.Clears, StringComparison.Ordinal);
            Assert.Equal($"vericairn changes observe --operation {stop.Operation.Id} --by {by} --cancel <reason>", held.Clears);
            Assert.Equal(0, signer.Signatures);
            Assert.Null(listed.ExactReview);

            OperatorActListResponse unsigned = await client.OperatorHeldReviewAsync(by, stop.Request.Id, token);
            Assert.Equal("denied", unsigned.Problem?.Code);
            Assert.Null(unsigned.ExactReview);
            using EstateService.RequestDeviceScope signedLocal = runtime.ForDeviceRequest(signer.Device, signer.PublicKey);
            OperatorActListResponse signedListing = await client.OperatorActItemsAsync(by, heldCommands: true, token);
            Assert.EndsWith("--cancel <reason>", Assert.Single(signedListing.Held, item => item.Subject.Id == stop.Request.Id).Clears,
                StringComparison.Ordinal);
            local = await client.OperatorHeldReviewAsync(by, stop.Request.Id, token);
        }
        OperatorHeldReview review = Assert.IsType<OperatorHeldReview>(local.ExactReview);
        Assert.Equal(new OperatorClosePin(stop.Request.Id, stop.Request.ComputedHash), review.Request);
        Assert.Equal(new OperatorClosePin(stop.Operation.Id, stop.Operation.ComputedHash), review.Effect);
        Assert.Equal(ContentHash.Sha256(CutRenderingJson.SerializeUtf8(review.Rendering)), review.Hash);
        JsonElement file = Assert.Single(review.Rendering.GetProperty("files").EnumerateArray());
        Assert.Equal("Outgoing commit range and payload", file.GetProperty("name").GetString());
        Assert.Contains("Exact test push payload.", file.GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Contains(stop.Operation.Body.GetProperty("target").GetProperty("destination").GetString()!,
            review.Rendering.GetRawText(), StringComparison.Ordinal);

        using (runtime.ForDeviceRequest(signer.Device, signer.PublicKey, "local-network"))
        {
            OperatorActListResponse phone = await client.OperatorActItemsAsync(by, heldCommands: true, token);
            Assert.Contains(phone.Held, item => item.Subject.Id == stop.Request.Id);
            Assert.Null(phone.ExactReview);
            OperatorActListResponse denied = await client.OperatorHeldReviewAsync(by, stop.Request.Id, token);
            Assert.Equal("denied", denied.Problem?.Code);
            Assert.Null(denied.ExactReview);
            OperatorActListResponse complete = await client.OperatorHeldReviewAsync(by, stop.Request.Id, complete: true, token);
            Assert.Equal("denied", complete.Problem?.Code);
            Assert.Null(complete.ExactReview);
        }
        Assert.Empty(runtime.Records("operator-request-close"));
        Assert.Equal(0, stop.Pushes);
    }

    [Theory]
    [InlineData(false, "missing from custody")]
    [InlineData(true, "is corrupt")]
    public async Task HeldEffectStatusRefusesUnavailableCustodyAndOffersCancellation(bool corrupt, string detail)
    {
        using var stop = new StoppedChangeFixture();
        EstateService runtime = stop.Service;
        await using ServiceProvider services = new ServiceCollection().AddLogging().AddRouting().BuildServiceProvider();
        var routes = new MemoryRoutes(services);
        ApiRoutes.Map(routes, runtime, () => Assert.Fail("A held effect review cannot shut down the runtime."));
        using var client = new VericairnClient(new HttpClient(new RouteTransport(routes, services)) { BaseAddress = new Uri("http://localhost/") });
        CancellationToken token = TestContext.Current.CancellationToken;
        string by = stop.Resume.By;
        using var signer = stop.DesktopSigner();
        string cancel = $"vericairn changes observe --operation {stop.Operation.Id} --by {by} --cancel <reason>";
        using (runtime.ForLocalSocketRequest())
        using (runtime.ForDeviceRequest(signer.Device, signer.PublicKey))
        {
            OperatorActListResponse available = await client.OperatorActItemsAsync(by, heldCommands: true, token);
            OperatorHeldItem actionable = Assert.Single(available.Held, item => item.Subject.Id == stop.Request.Id);
            Assert.True(actionable.LocalPreviewAvailable);
            Assert.Equal(cancel, actionable.Clears);

            OperatorActListResponse act = await client.OperatorActItemsAsync(by, token);
            OperatorHeldItem display = Assert.Single(act.Held, item => item.Subject.Id == stop.Request.Id);
            Assert.Equal(actionable.Reason, display.Reason);
            Assert.Equal(OperatorHeldItem.CommandLineGuidance, display.Clears);
            Assert.Equal("guidance", display.NextStepKind);
            Assert.Null(display.LocalPreviewAvailable);
            Assert.Null(act.ExactReview);
            Assert.DoesNotContain(act.Items, item => item.Subject.Id == stop.Request.Id);
            stop.LoseReviewMaterial(corrupt);

            OperatorActListResponse listed = await client.OperatorActItemsAsync(by, heldCommands: true, token);
            AssertUnavailable(listed);
            OperatorActListResponse opened = await client.OperatorHeldReviewAsync(by, stop.Request.Id, token);
            Assert.Null(opened.ExactReview);
            Assert.Equal("refused", opened.Problem?.Code);
            Assert.Contains(detail, opened.Problem?.Message, StringComparison.Ordinal);
            Assert.Contains(cancel, opened.Problem?.Message, StringComparison.Ordinal);
        }

        using (runtime.ForDeviceRequest(signer.Device, signer.PublicKey, "local-network"))
            AssertUnavailable(await client.OperatorActItemsAsync(by, heldCommands: true, token));
        Assert.Empty(runtime.Records("operator-request-close"));
        Assert.Equal(0, stop.Pushes);

        void AssertUnavailable(OperatorActListResponse listing)
        {
            Assert.True(listing.Ok, listing.Problem?.Message);
            Assert.DoesNotContain(listing.Items, item => item.Subject.Id == stop.Request.Id);
            OperatorHeldItem hold = Assert.Single(listing.Held, item => item.Subject.Id == stop.Request.Id);
            Assert.Equal("effect-unavailable", hold.Hold);
            Assert.NotEqual(true, hold.LocalPreviewAvailable);
            Assert.Contains("0.9.8", hold.Reason, StringComparison.Ordinal);
            Assert.Contains(detail, hold.Reason, StringComparison.Ordinal);
            Assert.Contains("unknown", hold.Reason, StringComparison.Ordinal);
            Assert.Equal(cancel, hold.Clears);
            Assert.Null(listing.ExactReview);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LocalAuthenticationServesTheExactHeldRenderingWithoutAnyPushAdapter(bool localDestination)
    {
        using var stop = new StoppedChangeFixture(localDestination);
        using var signer = stop.DesktopSigner();
        EstateService runtime = stop.Service;
        runtime.Providers = new();
        SoftwareEffectReviews.Register(runtime.Providers);
        var time = new ManualTime(DateTimeOffset.UtcNow);
        await using var host = new DaemonHost(runtime, Path.Combine(runtime.Root, "endpoint.json"), runtime.Root,
            new DaemonOptions { Time = time }, certificates: null, identity: null);
        host.Authenticator.StartAccepting();
        time.Advance(TimeSpan.FromSeconds(1));

        await using ServiceProvider services = new ServiceCollection().AddLogging().AddRouting().BuildServiceProvider();
        var routes = new MemoryRoutes(services);
        RouteGroupBuilder group = routes.MapGroup(string.Empty);
        group.AddEndpointFilter(new RequestScope(runtime, new LocalNetworkLedger(runtime.Root)));
        ApiRoutes.Map(group, runtime, () => Assert.Fail("A held review cannot shut down the runtime."));
        using var unsigned = new VericairnClient(new HttpClient(new RouteTransport(routes, services, host))
            { BaseAddress = new Uri("http://localhost/") });
        using var signed = new VericairnClient(new HttpClient(new RouteTransport(routes, services, host, new DesktopRequestSigner(signer)))
            { BaseAddress = new Uri("http://localhost/") });
        CancellationToken token = TestContext.Current.CancellationToken;
        string by = stop.Resume.By;

        ClientRefusedException refused = await Assert.ThrowsAsync<ClientRefusedException>(
            () => unsigned.OperatorHeldReviewAsync(by, stop.Request.Id, token));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Contains("admitted Workbench device", refused.Message, StringComparison.Ordinal);
        OperatorActListResponse reviewed = await signed.OperatorHeldReviewAsync(by, stop.Request.Id, token);
        OperatorHeldReview rendering = Assert.IsType<OperatorHeldReview>(reviewed.ExactReview);
        Assert.Equal(new OperatorClosePin(stop.Operation.Id, stop.Operation.ComputedHash), rendering.Effect);
        Assert.Equal(new OperatorClosePin(stop.Request.Id, stop.Request.ComputedHash), rendering.Request);
        Assert.Equal(ContentHash.Sha256(CutRenderingJson.SerializeUtf8(rendering.Rendering)), rendering.Hash);
        Assert.Contains("Exact test push payload.", rendering.Rendering.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(1, signer.Signatures);
        Assert.Empty(runtime.Records("operator-request-close"));
        Assert.Equal(0, stop.Pushes);
    }

    [Fact]
    public async Task ReleasePreviewOnTheLocalSocketAuthenticatesTheRequestedOperator()
    {
        using var fixture = new StoppedChangeFixture();
        using var signer = fixture.DesktopSigner();
        EstateService runtime = fixture.Service;
        var time = new ManualTime(DateTimeOffset.UtcNow);
        await using var host = new DaemonHost(runtime, Path.Combine(runtime.Root, "endpoint.json"), runtime.Root,
            new DaemonOptions { Time = time }, certificates: null, identity: null);
        host.Authenticator.StartAccepting();
        time.Advance(TimeSpan.FromSeconds(1));

        await using ServiceProvider services = new ServiceCollection().AddLogging().AddRouting().BuildServiceProvider();
        var routes = new MemoryRoutes(services);
        RouteGroupBuilder group = routes.MapGroup(string.Empty);
        group.AddEndpointFilter(new RequestScope(runtime, new LocalNetworkLedger(runtime.Root)));
        ApiRoutes.Map(group, runtime, () => Assert.Fail("A release preview cannot shut down the runtime."));
        using var unsigned = new VericairnClient(new HttpClient(new RouteTransport(routes, services, host))
            { BaseAddress = new Uri("http://localhost/") });
        using var signed = new VericairnClient(new HttpClient(new RouteTransport(routes, services, host, new DesktopRequestSigner(signer)))
            { BaseAddress = new Uri("http://localhost/") });
        CancellationToken token = TestContext.Current.CancellationToken;
        string by = fixture.Resume.By;
        string other = runtime.Records("principal").First(principal => principal.Id != by).Id;
        var preview = new ReleaseObserveRequest("1.0.0", null, by) { PreviewRecovery = true };

        Assert.Equal("not-found", (await unsigned.ReleaseObserveAsync(preview, token)).Problem?.Code);
        Assert.Equal("not-found", (await signed.ReleaseObserveAsync(preview, token)).Problem?.Code);
        ClientRefusedException refused = await Assert.ThrowsAsync<ClientRefusedException>(
            () => signed.ReleaseObserveAsync(preview with { By = other }, token));

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(2, signer.Signatures);
        Assert.Empty(runtime.Records("operator-request-close"));
        Assert.Equal(0, fixture.Pushes);
    }

    [Fact]
    public async Task SignedLocalCompleteReadReturnsExactMaterialOnBothSidesOfTheDisplayLimit()
    {
        const int limit = 512 * 1024;
        foreach (int extraPayloadBytes in new[] { 32 * 1024, limit })
        {
            bool tooLarge = extraPayloadBytes == limit;
            using var stop = new StoppedChangeFixture(localDestination: true, extraPayloadBytes: extraPayloadBytes);
            using var signer = stop.DesktopSigner();
            EstateService runtime = stop.Service;
            var time = new ManualTime(DateTimeOffset.UtcNow);
            await using var host = new DaemonHost(runtime, Path.Combine(runtime.Root, "endpoint.json"), runtime.Root,
                new DaemonOptions { Time = time }, certificates: null, identity: null);
            host.Authenticator.StartAccepting();
            time.Advance(TimeSpan.FromSeconds(1));

            await using ServiceProvider services = new ServiceCollection().AddLogging().AddRouting().BuildServiceProvider();
            var routes = new MemoryRoutes(services);
            RouteGroupBuilder group = routes.MapGroup(string.Empty);
            group.AddEndpointFilter(new RequestScope(runtime, new LocalNetworkLedger(runtime.Root)));
            ApiRoutes.Map(group, runtime, () => Assert.Fail("Reading a complete rendering cannot shut down the runtime."));
            using var unsigned = new VericairnClient(new HttpClient(new RouteTransport(routes, services, host))
                { BaseAddress = new Uri("http://localhost/") });
            using var signed = new VericairnClient(new HttpClient(new RouteTransport(routes, services, host, new DesktopRequestSigner(signer)))
                { BaseAddress = new Uri("http://localhost/") });
            CancellationToken token = TestContext.Current.CancellationToken;
            string by = stop.Resume.By;

            ClientRefusedException denied = await Assert.ThrowsAsync<ClientRefusedException>(
                () => unsigned.OperatorHeldReviewAsync(by, stop.Request.Id, complete: true, token));
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            OperatorHeldItem unsignedItem = Assert.Single((await unsigned.OperatorActItemsAsync(by, heldCommands: true, token)).Held);
            OperatorActListResponse actionable = await signed.OperatorActItemsAsync(by, heldCommands: true, token);
            OperatorActListResponse displayed = await signed.OperatorActItemsAsync(by, token);
            OperatorHeldItem commandItem = Assert.Single(actionable.Held);
            OperatorHeldItem displayItem = Assert.Single(displayed.Held);
            Assert.Equal(commandItem.Reason, displayItem.Reason);
            Assert.Null(displayItem.CompleteReviewCommand);
            Assert.Null(displayItem.LocalPreviewAvailable);
            string export = $"vericairn operator act --review-request {stop.Request.Id} --device {signer.Device} --by {by}";
            Assert.Equal(export, commandItem.CompleteReviewCommand);
            Assert.Equal(export, unsignedItem.CompleteReviewCommand);
            Assert.Equal(commandItem.Clears, unsignedItem.Clears);
            int listingSignatures = signer.Signatures;
            Assert.Equal(2, listingSignatures);

            OperatorActListResponse preview = await signed.OperatorHeldReviewAsync(by, stop.Request.Id, token);
            Assert.Equal(!tooLarge, preview.Ok);
            if (tooLarge)
            {
                Assert.Contains("exceeds Workbench's preview limit", preview.Problem?.Message, StringComparison.Ordinal);
                Assert.Contains(export, preview.Problem?.Message, StringComparison.Ordinal);
            }

            OperatorActListResponse complete = await signed.OperatorHeldReviewAsync(by, stop.Request.Id, complete: true, token);
            Assert.True(complete.Ok, complete.Problem?.Message);
            OperatorHeldReview exact = Assert.IsType<OperatorHeldReview>(complete.ExactReview);
            Assert.Equal(new OperatorClosePin(stop.Request.Id, stop.Request.ComputedHash), exact.Request);
            Assert.Equal(new OperatorClosePin(stop.Operation.Id, stop.Operation.ComputedHash), exact.Effect);
            Assert.Equal(ContentHash.Sha256(CutRenderingJson.SerializeUtf8(exact.Rendering)), exact.Hash);
            Assert.Equal(tooLarge, Encoding.UTF8.GetByteCount(exact.Rendering.GetRawText()) > limit);
            if (!tooLarge) Assert.Equal(preview.ExactReview?.Hash, exact.Hash);

            JsonElement file = Assert.Single(exact.Rendering.GetProperty("files").EnumerateArray());
            string payload = file.GetProperty("text").GetString()!;
            Assert.EndsWith("Exact test push payload.\n" + new string('x', extraPayloadBytes), payload, StringComparison.Ordinal);
            Assert.Equal(stop.Operation.Body.GetProperty("target").GetProperty("pushPayloadHash").GetString(),
                ContentHash.Sha256(Encoding.UTF8.GetBytes(payload)));
            Assert.Equal(2, signer.Signatures - listingSignatures);
            Assert.Empty(runtime.Records("operator-request-close"));
            Assert.Equal(0, stop.Pushes);
        }
    }

    [Fact]
    public async Task TheSdkRejectsACompleteRenderingWithAChangedRequestOperationOrRenderingHash()
    {
        const string by = "operator";
        var request = new OperatorClosePin("request", ContentHash.Sha256("request"u8));
        var operation = new OperatorClosePin("operation", ContentHash.Sha256("operation"u8));
        var requestReference = new { type = "operator-request", id = request.Id, hash = request.Hash };
        var operationReference = new { type = "operation", id = operation.Id, hash = operation.Hash };
        JsonElement rendering = JsonSerializer.SerializeToElement(new
        {
            format = "vericairn.cut-rendering/1",
            cut = new { type = "operator-request-close", by, subject = requestReference },
            records = new object[] { new { requestReference.type, requestReference.id, requestReference.hash, subject = operationReference }, operationReference },
        }, ProtocolJson.Options);
        var exact = new OperatorHeldReview(request, operation, ContentHash.Sha256(CutRenderingJson.SerializeUtf8(rendering)), rendering);
        string changed = ContentHash.Sha256("different"u8);
        OperatorHeldReview[] changedReviews =
        [
            exact with { Request = request with { Hash = changed } },
            exact with { Effect = operation with { Hash = changed } },
            exact with { Hash = changed },
        ];
        CancellationToken token = TestContext.Current.CancellationToken;
        foreach (OperatorHeldReview changedReview in changedReviews)
        {
            using var client = new VericairnClient(new HttpClient(new HeldReviewTransport(new(by, []) { ExactReview = changedReview }))
                { BaseAddress = new Uri("http://localhost/") });
            JsonException refused = await Assert.ThrowsAsync<JsonException>(
                () => client.OperatorHeldReviewAsync(by, request.Id, complete: true, token));
            Assert.Contains("does not verify", refused.Message, StringComparison.Ordinal);
        }
    }

    [Fact(Timeout = TestTiming.HangTimeoutMilliseconds)]
    public async Task TheLocalListenerAuthenticatesTheOpeningDeviceBeforeServingTheExactReview()
    {
        using var stop = new StoppedChangeFixture(localDestination: true);
        using WritePresenceSigner signer = stop.DesktopSigner();
        string root = stop.Service.Root;
        stop.Service.Dispose();
        CancellationToken token = TestContext.Current.CancellationToken;
        await using DaemonHost host = await DaemonTestHome.StartAsync(root, loopback: false, cancellationToken: token);
        host.Service.Providers = new();
        SoftwareEffectReviews.Register(host.Service.Providers);
        using var unsigned = new VericairnClient(host.Endpoint);
        using var signed = new VericairnClient(host.Endpoint, new DesktopRequestSigner(signer));
        string by = stop.Resume.By;

        ClientRefusedException refused = await Assert.ThrowsAsync<ClientRefusedException>(
            () => unsigned.OperatorHeldReviewAsync(by, stop.Request.Id, token));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Contains("admitted Workbench device", refused.Message, StringComparison.Ordinal);
        OperatorActListResponse reviewed = await signed.OperatorHeldReviewAsync(by, stop.Request.Id, token);
        Assert.Equal(stop.Operation.Id, reviewed.ExactReview?.Effect.Id);
        Assert.Equal(1, signer.Signatures);
        Assert.Empty(host.Service.Records("operator-request-close"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheRouteBindsTheActingOperatorToTheAuthenticatedDevice(bool localNetwork)
    {
        using var f = new OperatorCloseFixture();
        f.Add("STEP-1");
        var scope = new RequestScope(f.Api, new LocalNetworkLedger(f.Estate.Root));
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/v1/operator/act";
        context.Items[RequestAuthenticator.DeviceItem] = new AuthenticatedDevice("device", f.Estate.BuilderId, "public-key", localNetwork);
        bool reached = false;
        var request = new OperatorActRequest(f.Estate.OperatorId, [.. f.Api.OperatorActItems(f.Estate.OperatorId).Items.Select(i => i.Choose())]);
        object? response = await scope.InvokeAsync(new DefaultEndpointFilterInvocationContext(context, request), _ =>
        { reached = true; return ValueTask.FromResult<object?>(null); });
        Assert.False(reached);
        Assert.Equal(StatusCodes.Status401Unauthorized, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
        Assert.Empty(f.Estate.Load().OfType("acceptance"));
    }

    [Fact]
    public async Task TheLocalNetworkLedgerKeepsRefusedActsAndAnswersAsFailed()
    {
        using var f = new OperatorCloseFixture();
        f.Add("STEP-1");
        RecordEnvelope first = OperatorAnswerTests.Ask(f, "Ship it?", "Ship it now.");
        OperatorAnswerTests.Ask(f, "And this?", "Take it too.");
        // The operator's phone, paired over the local network.
        WriteOutcome paired = f.Api.DeviceCreate(new(f.Estate.OperatorId, "Paired test device", "file", ["local-network"]));
        Assert.True(paired.Ok, paired.Problem?.Message);
        Assert.True(f.Api.DeviceAdmit(new(paired.Written!.Id, f.Estate.OperatorId, "Test access.")).Ok);
        DeviceStanding standing = f.Api.Standing(paired.Written.Id)!;
        var scope = new RequestScope(f.Api, new LocalNetworkLedger(f.Estate.Root));
        async Task<object?> Send(string path, object request, Func<object> handle)
        {
            var context = new DefaultHttpContext();
            context.Request.Method = "POST";
            context.Request.Path = path;
            context.Items[RequestAuthenticator.DeviceItem] = new AuthenticatedDevice(standing.Identity, standing.Principal, standing.PublicKey, LocalNetwork: true);
            return await scope.InvokeAsync(new DefaultEndpointFilterInvocationContext(context, request), _ => ValueTask.FromResult<object?>(Results.Json(handle(), ProtocolJson.Options)));
        }

        OperatorActItem close = f.Api.OperatorActItems(f.Estate.OperatorId).Items.Single(i => i.Kind == "close");
        OperatorActRequest stale = new(f.Estate.OperatorId, [close.Choose() with { Subject = new(close.Subject.Id, "sha256:" + new string('0', 64)) }]);
        await Send("/v1/operator/act", stale, () => f.Api.OperatorAct(stale));
        Assert.Equal(("POST /v1/operator/act", "failed", (string?)null), (LocalNetworkLedger.Read(f.Estate.Root)[^1].Operation, LocalNetworkLedger.Read(f.Estate.Root)[^1].State, LocalNetworkLedger.Read(f.Estate.Root)[^1].Record));

        OperatorActRequest act = new(f.Estate.OperatorId, [close.Choose()]);
        OperatorActResponse acted = Assert.IsType<OperatorActResponse>(Assert.IsAssignableFrom<IValueHttpResult>(await Send("/v1/operator/act", act, () => f.Api.OperatorAct(act))).Value);
        Assert.Equal("presence-required", acted.Problem?.Code);
        Assert.Empty(acted.Written);
        LocalNetworkWrite kept = LocalNetworkLedger.Read(f.Estate.Root)[^1];
        Assert.Equal(("POST /v1/operator/act", "failed", (string?)null), (kept.Operation, kept.State, kept.Record));

        OperatorAnswerRequest staleAnswer = new(f.Estate.OperatorId, [new(new(first.Id, "sha256:" + new string('0', 64)), OperatorAnswers.RecommendationHash(first)!)]);
        await Send("/v1/operator/answers", staleAnswer, () => f.Api.OperatorAnswer(staleAnswer));
        Assert.Equal("failed", LocalNetworkLedger.Read(f.Estate.Root)[^1].State);
        OperatorAnswerRequest answer = new(f.Estate.OperatorId, [.. f.Api.OperatorAnswerCandidates(f.Estate.OperatorId).Items.Select(i => i.ToSelection())], All: true);
        OperatorAnswerResponse answered = Assert.IsType<OperatorAnswerResponse>(Assert.IsAssignableFrom<IValueHttpResult>(await Send("/v1/operator/answers", answer, () => f.Api.OperatorAnswer(answer))).Value);
        Assert.Equal("presence-required", answered.Problem?.Code);
        Assert.Empty(answered.Written);
        kept = LocalNetworkLedger.Read(f.Estate.Root)[^1];
        Assert.Equal(("POST /v1/operator/answers", "failed", (string?)null), (kept.Operation, kept.State, kept.Record));
    }

    [Fact]
    public void TheContractDescribesBothRoutesAndEveryChoiceField()
    {
        Assert.True(RequestScope.Covers("GET /v1/operator/act"));
        Assert.True(RequestScope.Covers("POST /v1/operator/act"));
        Assert.True(RequestScope.Covers(typeof(OperatorActRequest)));
        using JsonDocument contract = JsonDocument.Parse(OpenApiDocument.Json);
        JsonElement path = contract.RootElement.GetProperty("paths").GetProperty("/v1/operator/act");
        Assert.Equal(["by", "heldCommands", "reviewRequest", "completeReview"],
            path.GetProperty("get").GetProperty("parameters").EnumerateArray().Select(parameter => parameter.GetProperty("name").GetString()));
        Assert.Equal("#/components/schemas/OperatorActRequest", path.GetProperty("post").GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());
        JsonElement schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");
        Assert.Equal(["by", "choices"], schemas.GetProperty("OperatorActRequest").GetProperty("required").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal(["sign", "wait", "dismiss"], schemas.GetProperty("OperatorActChoice").GetProperty("properties").GetProperty("choice").GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        JsonElement actItem = schemas.GetProperty("OperatorActItem"), actChoice = schemas.GetProperty("OperatorActChoice");
        Assert.Equal("string", actItem.GetProperty("properties").GetProperty("publicationDestination").GetProperty("type").GetString());
        Assert.DoesNotContain(actItem.GetProperty("required").EnumerateArray(), field => field.GetString() == "publicationDestination");
        Assert.Equal("string", actChoice.GetProperty("properties").GetProperty("link").GetProperty("type").GetString());
        Assert.DoesNotContain(actChoice.GetProperty("required").EnumerateArray(), field => field.GetString() == "link");
        // From 0.9.7 (FIX-202): both listings carry the held items, each with its hold, reason, what clears it and its reviews.
        foreach (string listing in new[] { "OperatorActListResponse", "OperatorCloseCandidatesResponse" })
            Assert.Equal("#/components/schemas/OperatorHeldItem", schemas.GetProperty(listing).GetProperty("properties").GetProperty("held").GetProperty("items").GetProperty("$ref").GetString());
        JsonElement held = schemas.GetProperty("OperatorHeldItem");
        Assert.Equal(["outcome", "unreviewed", "review", "effect-review", "effect-resume", "effect-unavailable", "effect-reconcile", "separate-command"],
            held.GetProperty("properties").GetProperty("hold").GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal("boolean", held.GetProperty("properties").GetProperty("localPreviewAvailable").GetProperty("type").GetString());
        Assert.Equal(["id", "kind", "title", "subjectType", "subject", "hold", "reason", "clears", "reviews"], held.GetProperty("required").EnumerateArray().Select(v => v.GetString()));
    }

    private sealed class MemoryRoutes(IServiceProvider services) : IEndpointRouteBuilder
    {
        public IServiceProvider ServiceProvider => services;
        public ICollection<EndpointDataSource> DataSources { get; } = [];
        public IApplicationBuilder CreateApplicationBuilder() => new ApplicationBuilder(services);
    }

    // Exercise the actual route delegates and both SDK transports without opening a local socket, the query string included.
    private sealed class RouteTransport(MemoryRoutes routes, IServiceProvider services, DaemonHost? host = null,
        IRequestSigner? signer = null) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RouteEndpoint endpoint = Assert.Single(routes.DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>(),
                e => e.RoutePattern.RawText == request.RequestUri!.AbsolutePath && e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Contains(request.Method.Method));
            var context = new DefaultHttpContext { RequestServices = services, RequestAborted = cancellationToken };
            context.Request.Method = request.Method.Method;
            context.Request.Path = request.RequestUri!.AbsolutePath;
            context.Request.QueryString = new QueryString(request.RequestUri.Query);
            byte[] input = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            using var body = new MemoryStream(input);
            context.Request.Body = body;
            context.Request.ContentType = "application/json";
            context.Request.ContentLength = input.Length;
            context.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetection(input.Length > 0));
            using var output = new MemoryStream();
            context.Response.Body = output;
            if (host is null) await endpoint.RequestDelegate!(context);
            else
            {
                string target = request.RequestUri.PathAndQuery;
                context.Request.Host = new HostString(request.RequestUri.Host);
                context.Features.Get<IHttpRequestFeature>()!.RawTarget = target;
                context.SetEndpoint(endpoint);
                if (signer is not null)
                {
                    string at = RequestSigning.FormatTime(host.Time.GetUtcNow());
                    context.Request.Headers[RequestSigning.DeviceHeader] = signer.DeviceId;
                    context.Request.Headers[RequestSigning.SignedAtHeader] = at;
                    context.Request.Headers[RequestSigning.SignatureHeader] =
                        Base64Url.EncodeToString(signer.Sign(RequestSigning.Digest(request.Method.Method, target, at, input)));
                }
                var connection = new DefaultConnectionContext();
                context.Features.Set(connection.Features.Get<IConnectionItemsFeature>());
                await DaemonHost.MarkLocalSocket(_ => host.AuthenticateAsync(context, endpoint.RequestDelegate!))(connection);
            }
            return new HttpResponseMessage((HttpStatusCode)context.Response.StatusCode) { Content = new ByteArrayContent(output.ToArray()) };
        }
    }

    private sealed record BodyDetection(bool CanHaveBody) : IHttpRequestBodyDetectionFeature;

    private sealed class HeldReviewTransport(OperatorActListResponse response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(response, ProtocolJson.Options), Encoding.UTF8, "application/json"),
            });
    }

    private sealed class DesktopRequestSigner(WritePresenceSigner signer) : IRequestSigner
    {
        public string DeviceId => signer.Device;
        public byte[] Sign(ReadOnlySpan<byte> digest) => Base64Url.DecodeFromChars(signer.Sign(digest));
    }
}
