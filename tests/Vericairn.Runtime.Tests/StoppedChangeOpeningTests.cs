// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;

namespace Vericairn.Runtime.Tests;

public sealed class StoppedChangeOpeningTests
{
    [Fact]
    public void TheOperatorCanRenderAndCloseAnOpeningWithItsExactRetainedTitleAndBody()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        fixture.Grant();
        var opening = fixture.Open with { By = fixture.Estate.BuilderId, Title = "Title with \"quotes\"", Body = "First line.\r\nSecond line with π.\n" };
        ChangeResponse stopped = fixture.Service.ChangesOpen(opening);
        Assert.Equal("operation.exposure-unknown", stopped.Problem?.Code);

        // Payload custody survives reopening the runtime and stays out of the repository's object store.
        fixture.Reopen();
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope operation = model.ById[stopped.Operation!.Id];
        string hash = ContentHash.Sha256(JsonSerializer.SerializeToUtf8Bytes(new { opening.Title, opening.Body }));
        Assert.Equal(hash, operation.Body.GetProperty("target").GetProperty("contentHash").GetString());
        Assert.False(fixture.Service.Session.Objects.Has(hash));

        RecordEnvelope request = Assert.Single(model.Current("operator-request"));
        using var signer = new WritePresenceSigner(fixture.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Service.RenderedCutReview = (device, rendering) =>
        {
            Assert.Equal(signer.Device, device);
            using JsonDocument view = JsonDocument.Parse(rendering);
            JsonElement file = Assert.Single(view.RootElement.GetProperty("files").EnumerateArray());
            Assert.Equal(hash, file.GetProperty("hash").GetString());
            using JsonDocument payload = JsonDocument.Parse(file.GetProperty("text").GetString()!);
            Assert.Equal(opening.Title, payload.RootElement.GetProperty("Title").GetString());
            Assert.Equal(opening.Body, payload.RootElement.GetProperty("Body").GetString());
            return true;
        };

        WriteOutcome closed = fixture.Service.OperatorRequestDone(request.Id, new(fixture.Estate.OperatorId, Expected: request.ComputedHash));

        Assert.True(closed.Ok, closed.Problem?.Message);
        RecordEnvelope closure = fixture.Service.Session.Load().ById[closed.Written!.Id];
        Assert.Equal(request.Reference, closure.Subject);
        Assert.NotNull(EstateModel.BodyString(closure, "renderedHash"));
        Assert.Empty(fixture.Service.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal(0, fixture.Provider.Calls);
    }
}
