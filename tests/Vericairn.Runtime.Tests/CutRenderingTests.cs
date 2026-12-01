// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class CutRenderingTests
{
    [Fact]
    public void OnlyTheDeviceThatReviewedTheCanonicalRenderingMakesAnOrdinaryReviewCut()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var desktop = new WritePresenceSigner(fixture.Estate, fixture.Service, "desktop", charterPresence: null);
        string by = fixture.Estate.OperatorId;
        RecordEnvelope order = Assert.Single(fixture.Estate.Load().OfType("work-order"));
        var body = ReviewBody();
        string? rendering = null;
        fixture.Service.RenderedCutReview = (device, text) =>
        {
            Assert.Equal(desktop.Device, device);
            rendering = text;
            return true;
        };

        RecordWritten approved = WriteReview();
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope review = model.ById[approved.Id];
        Assert.NotNull(rendering);
        Assert.Contains(order.ComputedHash, rendering, StringComparison.Ordinal);
        string hash = ContentHash.Sha256(Encoding.UTF8.GetBytes(rendering));
        Assert.Equal(hash, EstateModel.BodyString(review, "renderedHash"));
        Assert.True(Origins(model).CanCut(review));

        fixture.Service.RenderedCutReview = null;
        body["renderedHash"] = hash;
        RecordWritten unseen = WriteReview();
        model = fixture.Service.Session.Load();
        Assert.False(Origins(model).CanCut(model.ById[unseen.Id]));

        body["summary"] = "The reviewed judgment has changed.";
        WriteOutcome stale = fixture.Service.NewRecord(new("review", by, JsonSerializer.SerializeToElement(body), Subject(order)));
        Assert.Null(stale.Written);
        Assert.Equal("conflict", stale.Problem?.Code);

        RecordWritten WriteReview() => RunEstate.Ok(fixture.Service.NewRecord(new("review", by,
            JsonSerializer.SerializeToElement(body), Subject(order))));
        ExposureOrigins Origins(EstateModel current) => RunAdmissionServiceTests.Admission(fixture, new object()).Origins(current);
    }

    [Fact]
    public void APreparedPhoneCutRequiresThePlannedSignersRenderingAcknowledgement()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var phone = new WritePresenceSigner(fixture.Estate, fixture.Service, "required", charterPresence: null, holdKey: false, standInAndroidTrust: true);
        string by = fixture.Estate.OperatorId;
        RecordEnvelope order = Assert.Single(fixture.Estate.Load().OfType("work-order"));
        using var scope = fixture.Service.ForDeviceRequest(phone.Device, phone.PublicKey);
        var request = new NewRecordRequest("review", by, JsonSerializer.SerializeToElement(ReviewBody()), Subject(order));

        RecordPrepared plan = Prepare();
        Assert.NotNull(plan.CutRendering);
        Assert.Equal(phone.Device, plan.SigningDevice);
        string signature = phone.Sign(RecordSigning.Digest(plan.Hash));
        Assert.Null(fixture.Service.NewSignedRecord(new(plan.Plan, signature)).Written);

        plan = Prepare();
        string renderedHash = plan.Record.GetProperty("body").GetProperty("renderedHash").GetString()!;
        signature = phone.Sign(RecordSigning.Digest(plan.Hash));
        RecordWritten written = RunEstate.Ok(fixture.Service.NewSignedRecord(new(plan.Plan, signature) { RenderedHash = renderedHash }));
        EstateModel model = fixture.Service.Session.Load();
        Assert.True(RunAdmissionServiceTests.Admission(fixture, new object()).Origins(model).CanCut(model.ById[written.Id]));

        RecordPrepared Prepare()
        {
            RecordPrepareResponse result = fixture.Service.PrepareRecord(request);
            Assert.True(result.Ok, result.Problem?.Message);
            return Assert.IsType<RecordPrepared>(result.Prepared);
        }
    }

    [Fact]
    public void AcceptanceAndRequestClosureUseTheExactDisplayedSubjectAndCustody()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var desktop = new WritePresenceSigner(fixture.Estate, fixture.Service, "desktop", charterPresence: null);
        string by = fixture.Estate.OperatorId;
        RecordEnvelope order = Assert.Single(fixture.Estate.Load().OfType("work-order"));
        var renderings = new List<string>();
        fixture.Service.RenderedCutReview = (device, rendering) =>
        {
            Assert.Equal(desktop.Device, device);
            renderings.Add(rendering);
            return true;
        };
        RecordWritten accepted = RunEstate.Ok(fixture.Service.NewRecord(new("acceptance", by,
            JsonSerializer.SerializeToElement(new { statement = "I accept the exact order.", self = true, basis = Array.Empty<string>() }), Subject(order))));

        const string payload = "This is the exact retained request content.";
        (ObjectStored? stored, _) = fixture.Service.ObjectPut(Encoding.UTF8.GetBytes(payload));
        JsonObject requestBody = ExposureStopFixture.Request(fixture.Estate);
        requestBody["content"] = new JsonArray(new JsonObject { ["kind"] = "file", ["hash"] = stored!.Hash, ["name"] = "held.txt" });
        RecordWritten opened = RunEstate.Ok(fixture.Service.OperatorRequestWrite(new(by, JsonSerializer.SerializeToElement(requestBody), Subject(order))));
        RecordWritten closed = RunEstate.Ok(fixture.Service.OperatorRequestDone(opened.Id, new(by, Expected: opened.Hash)));

        EstateModel model = fixture.Service.Session.Load();
        ExposureOrigins origins = RunAdmissionServiceTests.Admission(fixture, new object()).Origins(model);
        Assert.Equal(accepted.Id, origins.Cut(order)?.Id);
        Assert.True(origins.CanCut(model.ById[closed.Id]));
        Assert.Contains(payload, renderings[1], StringComparison.Ordinal);
        Assert.Equal(ContentHash.Sha256(Encoding.UTF8.GetBytes(renderings[1])),
            EstateModel.BodyString(model.ById[closed.Id], "renderedHash"));
    }

    [Fact]
    public void AdoptionShowsAndBindsTheOriginalPossibilityAndTheNewWorkOrder()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string by = fixture.Estate.OperatorId;
        RecordEnvelope idea = fixture.Estate.Add("possibility", fixture.Estate.BuilderId, """
            {"title":"Review the recorded finding","idea":"The reported behavior deserves a follow-up.",
             "origin":"The builder's observation.","disposition":"open",
             "draft":{"key":"IDEA-1","title":"Follow up on the finding","intent":"Inspect the reported behavior.",
              "scope":["Inspect the report."],"deliverables":["An assessment."],"exitQuestion":"Is the report reproduced?"}}
            """);
        using var desktop = new WritePresenceSigner(fixture.Estate, fixture.Service, "desktop", charterPresence: null);
        string? rendered = null;
        fixture.Service.RenderedCutReview = (device, text) =>
        {
            Assert.Equal(desktop.Device, device);
            rendered = text;
            return true;
        };

        RecordWritten created = RunEstate.Ok(fixture.Service.WorkNew(new WorkNewRequest(by) { FromPossibility = idea.Id }));
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope adoption = model.Latest(model.ById[idea.Id]);
        ExposureOrigins origins = RunAdmissionServiceTests.Admission(fixture, new object()).Origins(model);
        Assert.True(origins.CanCut(adoption));
        Assert.Equal(adoption.Id, origins.CuttingAdoption(model.ById[idea.Id].Reference, model.ById[created.Id])?.Id);
        Assert.Contains(idea.ComputedHash, rendered, StringComparison.Ordinal);
        Assert.Contains(created.Hash, rendered, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopCutHashesVisibleEscapesAndRetainsTheOriginalPayload()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var desktop = new WritePresenceSigner(fixture.Estate, fixture.Service, "desktop", charterPresence: null);
        string by = fixture.Estate.OperatorId;
        string? rendered = null;
        fixture.Service.RenderedCutReview = (device, text) =>
        {
            Assert.Equal(desktop.Device, device);
            rendered = text;
            return true;
        };

        const string payload = "Pay \u202EUSD \u2066\u2069\U000E0001 and keep literal \\u202e distinct.\n"
            + "Fillers \u115F\u1160\u2800\u3164\uFFA0 and selectors \u180F\uFE0F\U000E0100.";
        (ObjectStored? stored, _) = fixture.Service.ObjectPut(Encoding.UTF8.GetBytes(payload));
        JsonObject requestBody = ExposureStopFixture.Request(fixture.Estate);
        requestBody["content"] = new JsonArray(new JsonObject { ["kind"] = "file", ["hash"] = stored!.Hash, ["name"] = "name\u200B.txt" });
        RecordEnvelope order = Assert.Single(fixture.Estate.Load().OfType("work-order"));
        RecordWritten opened = RunEstate.Ok(fixture.Service.OperatorRequestWrite(new(by, JsonSerializer.SerializeToElement(requestBody), Subject(order))));
        RecordWritten closed = RunEstate.Ok(fixture.Service.OperatorRequestDone(opened.Id, new(by, Expected: opened.Hash)));

        Assert.NotNull(rendered);
        Assert.Contains("""Pay \u202eUSD \u2066\u2069\udb40\udc01 and keep literal \\u202e distinct.""", rendered, StringComparison.Ordinal);
        Assert.Contains("""Fillers \u115f\u1160\u2800\u3164\uffa0 and selectors \u180f\ufe0f\udb40\udd00.""", rendered, StringComparison.Ordinal);
        Assert.Contains("""name\u200b.txt""", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("\u202E", rendered, StringComparison.Ordinal);
        using JsonDocument shown = JsonDocument.Parse(rendered);
        JsonElement file = shown.RootElement.GetProperty("files")[0];
        Assert.Equal(payload, file.GetProperty("text").GetString());
        Assert.Equal(stored.Hash, file.GetProperty("hash").GetString());
        string? recordedHash = EstateModel.BodyString(fixture.Service.Session.Load().ById[closed.Id], "renderedHash");
        Assert.Equal(ContentHash.Sha256(Encoding.UTF8.GetBytes(rendered)), recordedHash);
        Assert.NotEqual(ContentHash.Sha256(CanonicalJson.SerializeUtf8(shown.RootElement)), recordedHash);
    }

    private static string Subject(RecordEnvelope record) => $"{record.Type}:{record.Id}:{record.ComputedHash}";

    private static JsonObject ReviewBody() => new()
    {
        ["independence"] = "self", ["outcome"] = "pass", ["summary"] = "The exact order passed review.",
        ["findings"] = new JsonArray(),
    };
}
