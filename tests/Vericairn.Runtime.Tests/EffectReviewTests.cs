// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Records.Authoring;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class EffectReviewTests
{
    [Fact]
    public void BookPublicationApprovalBindsThePacksRecordAndCustodyPins()
    {
        using var estate = new TestEstate(3);
        byte[] manuscript = "The lighthouse stood at the end of the road."u8.ToArray();
        string hash = ContentHash.Sha256(manuscript);
        RecordEnvelope operation = estate.Add("operation", estate.OperatorId, JsonSerializer.Serialize(new
        {
            provider = "book-distribution",
            action = "publish-book-edition",
            identity = "evening-at-the-lighthouse:paperback",
            intent = "Publish the paperback edition.",
            status = "not-started",
            target = new { effectReview = "required", edition = "paperback", manuscript = hash, charter = estate.Estate.Id, charterHash = estate.Estate.ComputedHash },
            evidence = Array.Empty<object>(),
            exposure = new
            {
                verdict = "stop", code = "operation.exposure",
                facts = new[] { new { kind = "holds", name = "manuscript", source = "Paperback edition", state = "present" } },
            },
        }));

        const string action = "Review the exact paperback manuscript.";
        RecordEnvelope request = estate.Add("operator-request", estate.OperatorId, JsonSerializer.Serialize(new
        {
            to = estate.OperatorId,
            askedBy = estate.OperatorId,
            action,
            why = "The edition awaits the publisher's approval.",
            recommendation = "Review the edition and decide whether to proceed.",
            consequence = "Publication waits.",
            kind = "action",
            destination = "Book distribution",
            content = new[] { new { kind = "text", text = action, hash = ContentHash.Sha256(Encoding.UTF8.GetBytes(action)) } },
        }), operation.Reference);
        var draft = new RecordDraft("operator-request-close", estate.OperatorId,
            JsonSerializer.SerializeToElement(new { outcome = "done" }), request.Reference);
        var model = estate.Load();
        var registry = new ProviderRegistry();

        CutRendering? Render(RecordDraft judgment) => CutRendering.Render(model, judgment, null, _ => null, _ => [],
            effectReviews: new(registry, estate.Root, estate.Estate.Id));

        Assert.Null(Render(draft));
        Assert.True(registry.RegisterIfAbsent(new BookEffectReview(manuscript)));

        JsonElement rendered = Assert.IsType<CutRendering>(Render(draft)).Document;
        Assert.Contains(rendered.GetProperty("records").EnumerateArray(), record =>
            record.GetProperty("id").ValueEquals(estate.Estate.Id) && record.GetProperty("hash").ValueEquals(estate.Estate.ComputedHash));
        JsonElement file = Assert.Single(rendered.GetProperty("files").EnumerateArray());
        Assert.Equal("Paperback manuscript", file.GetProperty("name").GetString());
        Assert.Equal(hash, file.GetProperty("hash").GetString());

        Assert.Null(Render(draft with { By = estate.BuilderId }));
        manuscript[0] = (byte)'t';
        Assert.Null(Render(draft));
    }

    private sealed class BookEffectReview(byte[] manuscript) : IEffectReviewProvider
    {
        public string Action => "publish-book-edition";

        public EffectReviewPolicy? Policy(RecordEnvelope operation) => new(null, "Review the edition with verified presence.");

        public EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging)
        {
            if (!judging) return EffectReviewMaterial.Empty;
            JsonElement pins = operation.Body.GetProperty("target");
            return new([new("estate", pins.GetProperty("charter").GetString()!, pins.GetProperty("charterHash").GetString())],
                [new("Paperback manuscript", pins.GetProperty("manuscript").GetString()!, manuscript)]);
        }
    }
}
