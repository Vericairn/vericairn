// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Runtime.Objects;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.BookFixture;

public sealed record PaperbackEdition(RecordReference Charter, string Manuscript, EffectReviewExposure? Exposure = null);

public sealed class BookEffectReview(byte[]? manuscript = null) : IEffectReviewProvider, IEffectReviewPreparer<PaperbackEdition>
{
    public const string PaperbackIdentity = "evening-at-the-lighthouse:exposure:01D00000000000000000000000";
    public const string ManuscriptLabel = "Paperback manuscript";
    private int reads;

    public string Action => "publish-book-edition";
    public bool HoldPublication { get; init; }
    public bool RenderOnly { get; init; }
    public EffectReviewStop? Disposition { get; set; }
    public string? CancellationRefusal { get; init; }
    public EffectReviewPreparation? Preparation { get; init; }
    public bool ReadEmptyMaterial { get; init; }
    public bool ReadDifferentMaterial { get; set; }
    public System.Action? BeforeRead { get; set; }
    public System.Action? BeforePrepare { get; set; }
    public int Reads => Volatile.Read(ref reads);

    public EffectReviewStop? DescribeStop(EstateModel model, RecordEnvelope operation, string by) => Disposition;

    public string? CancellationProblem(EstateModel model, RecordEnvelope operation) => CancellationRefusal;

    public bool RequiresHold(JsonElement intent) => HoldPublication;

    public bool IsRenderOnly(JsonElement intent) => RenderOnly;

    public string? ReviewedExit(JsonElement intent) => RenderOnly ? null : "publish-paperback-edition";

    public EffectReviewRequest? DescribeRequest(RecordEnvelope operation) => HoldPublication
        ? new("Review the paperback manuscript", "Examine the exact manuscript and charter before signing.",
            "Publication remains held.")
        : null;

    public EffectReviewPolicy? Policy(RecordEnvelope operation) => new(null, "Review the edition with verified presence.");

    public bool VerifySettlement(string home, string estate, EstateModel model, RecordEnvelope operation, RecordEnvelope dispatch,
        RecordEnvelope settlement)
    {
        if (!settlement.Body.TryGetProperty("observed", out JsonElement observed) || observed.ValueKind != JsonValueKind.Object
            || !observed.TryGetProperty("reference", out JsonElement receipt) || receipt.ValueKind != JsonValueKind.String
            || receipt.GetString() is not { } hash || !ContentHash.IsValid(hash)) return false;
        using var receipts = DistributorReceipts(home, estate);
        return receipts.Read(hash, 1024) is { } bytes && bytes.AsSpan().SequenceEqual(ReceiptOf(dispatch));
    }

    internal static string ObservePublication(string home, string estate, RecordEnvelope dispatch)
    {
        using var receipts = DistributorReceipts(home, estate);
        return receipts.Put(ReceiptOf(dispatch));
    }

    private static FileObjectStore DistributorReceipts(string home, string estate) =>
        new(Path.Combine(home, "estates", estate, "book-distributor-receipts"));

    private static byte[] ReceiptOf(RecordEnvelope dispatch) =>
        Encoding.UTF8.GetBytes("The original book distributor confirmed publication for " + dispatch.Reference);

    public EffectReviewPreparation Prepare(string home, string estate, PaperbackEdition request)
    {
        BeforePrepare?.Invoke();
        if (Preparation is { } preparation) return preparation;
        using var custody = Custody(home, estate);
        byte[] bytes = Encoding.UTF8.GetBytes(request.Manuscript);
        string hash = custody.Put(bytes);
        EffectReviewExposure? exposure = request.Exposure;
        if (HoldPublication)
            exposure = (exposure ?? new([request.Charter], [])) with
            {
                Observe = context => [new(EffectReviewExposureKind.Reads, "charter review evidence", "Paperback edition",
                    context.Model.ById.TryGetValue(request.Charter.Id, out RecordEnvelope? charter)
                    && charter.Reference == request.Charter && context.Model.Counts(charter)
                        ? EffectReviewExposureState.Absent : EffectReviewExposureState.Unknown)],
            };
        return new(new JsonObject
        {
            ["edition"] = "paperback",
            ["manuscript"] = hash,
            ["charter"] = request.Charter.Id,
            ["charterHash"] = request.Charter.Hash,
        }) { Exposure = exposure, Material = new([request.Charter], [new(ManuscriptLabel, hash, bytes.Length)]) };
    }

    public EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging, int maximumBytes)
    {
        Interlocked.Increment(ref reads);
        BeforeRead?.Invoke();
        if (!judging || ReadEmptyMaterial) return EffectReviewMaterial.Empty;
        JsonElement pins = operation.Body.GetProperty("target");
        string hash = pins.GetProperty("manuscript").GetString()!;
        using var custody = Custody(home, estate);
        byte[]? bytes = manuscript ?? custody.Read(hash, maximumBytes);
        RecordReference[] records = [new("estate", pins.GetProperty("charter").GetString()!, pins.GetProperty("charterHash").GetString())];
        if (ReadDifferentMaterial && bytes is not null)
        {
            // This alternate file still passes its own content check.
            byte[] different = [.. bytes];
            different[0] = (byte)'X';
            return new(records, [new("Different manuscript", Vericairn.Records.Hashing.ContentHash.Sha256(different), different)]);
        }
        return bytes is null ? new([], [], "The exact paperback manuscript is unavailable.")
            : new(records, [new(ManuscriptLabel, hash, bytes)]);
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
        ["target"] = new JsonObject { ["receiver"] = "paperback-catalog" },
        ["evidence"] = new JsonArray(),
        ["exposure"] = JsonSerializer.SerializeToNode(new
        {
            verdict = "stop",
            code = "operation.exposure",
            facts = new[] { new { kind = "holds", name = "manuscript", source = "Paperback edition", state = "present" } },
        }),
    };
}
