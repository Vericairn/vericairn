// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Objects;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.BookFixture;

public sealed record PaperbackEdition(RecordReference Charter, string Manuscript, EffectReviewExposure? Exposure = null);

public sealed class BookEffectReview(byte[]? manuscript = null) : IEffectReviewProvider, IEffectReviewPreparer<PaperbackEdition>
{
    public const string PaperbackIdentity = "evening-at-the-lighthouse:exposure:01D00000000000000000000000";
    private int reads;

    public string Action => "publish-book-edition";
    public EffectReviewStop? Disposition { get; set; }
    public EffectReviewPreparation? Preparation { get; init; }
    public bool ReadEmptyMaterial { get; init; }
    public System.Action? BeforePrepare { get; set; }
    public int Reads => Volatile.Read(ref reads);

    public EffectReviewStop? DescribeStop(EstateModel model, RecordEnvelope operation, string by) => Disposition;

    public EffectReviewPolicy? Policy(RecordEnvelope operation) => new(null, "Review the edition with verified presence.");

    public EffectReviewPreparation Prepare(string home, string estate, PaperbackEdition request)
    {
        BeforePrepare?.Invoke();
        if (Preparation is { } preparation) return preparation;
        using var custody = Custody(home, estate);
        return new(new JsonObject
        {
            ["edition"] = "paperback",
            ["manuscript"] = custody.Put(Encoding.UTF8.GetBytes(request.Manuscript)),
            ["charter"] = request.Charter.Id,
            ["charterHash"] = request.Charter.Hash,
        }) { Exposure = request.Exposure };
    }

    public EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging)
    {
        Interlocked.Increment(ref reads);
        if (!judging || ReadEmptyMaterial) return EffectReviewMaterial.Empty;
        JsonElement pins = operation.Body.GetProperty("target");
        string hash = pins.GetProperty("manuscript").GetString()!;
        using var custody = Custody(home, estate);
        byte[]? bytes = manuscript ?? custody.Read(hash);
        return bytes is null ? new([], [], "The exact paperback manuscript is unavailable.")
            : new([new("estate", pins.GetProperty("charter").GetString()!, pins.GetProperty("charterHash").GetString())],
                [new("Paperback manuscript", hash, bytes)]);
    }

    public static FileObjectStore Custody(string home, string estate) =>
        new(Path.Combine(home, "estates", estate, "book-manuscripts"));

    public static (RecordEnvelope? Operation, Problem Problem) Hold(EstateService service, string by, string action,
        PaperbackEdition edition, RecordEnvelope? replacing = null, string destination = "Book distribution") =>
        service.RecordHeldEffect(by, null, BookIntent(action), destination, edition, replacing);

    public static JsonObject BookIntent(string action) => new()
    {
        ["provider"] = "book-distribution",
        ["action"] = action,
        ["identity"] = PaperbackIdentity,
        ["intent"] = "Publish the paperback edition.",
        ["status"] = "not-started",
        ["target"] = new JsonObject(),
        ["evidence"] = new JsonArray(),
        ["exposure"] = JsonSerializer.SerializeToNode(new
        {
            verdict = "stop",
            code = "operation.exposure",
            facts = new[] { new { kind = "holds", name = "manuscript", source = "Paperback edition", state = "present" } },
        }),
    };
}
