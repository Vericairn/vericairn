// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;

namespace Vericairn.Sdk;

/// <summary>
/// Writes a record signed by this device's own key: the runtime prepares the exact record, this device's key signs its digest, and the
/// runtime verifies the signature against this admitted device before writing. A paired phone uses it so that its person's decision is
/// signed on the phone, never by a device on the runtime's machine.
/// </summary>
public static class DeviceSignedRecords
{
    /// <summary>Prepares, shows the prepared record to <paramref name="review"/> when given, signs with the device's key and writes.</summary>
    /// <param name="api">A client whose requests the same device signs.</param>
    /// <param name="request">The record to write; its id and time are the runtime's.</param>
    /// <param name="keys">The store holding the device's key.</param>
    /// <param name="device">The device's identity.</param>
    /// <param name="review">Sees the exact record before it is signed and returns false to sign nothing.</param>
    /// <param name="cancellationToken">Stops waiting; a stopped observation does not undo an effect.</param>
    public static async Task<WriteOutcome> WriteAsync(IEstateApi api, NewRecordRequest request, IDeviceKeyStore keys, string device,
        Func<RecordPrepared, bool>? review = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(keys);
        return await WriteCoreAsync(api, request, keys, device, named: false, review, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// From 0.9.0 (REMOTE-11): prepares with the client's own device and signs with its presence device, another admitted device of the
    /// same principal whose every signature needs its owner's presence. The signed request names that device; the runtime verifies the
    /// signature with its key and writes the record with its signature. Requests stay signed by the client's device.
    /// </summary>
    /// <param name="api">A client whose requests the paired device signs.</param>
    /// <param name="request">The record to write; its id and time are the runtime's.</param>
    /// <param name="presenceKeys">The store holding the presence device's key.</param>
    /// <param name="presenceDevice">The presence device's identity.</param>
    /// <param name="review">Sees the exact record before it is signed and returns false to sign nothing; the presence prompt follows it.</param>
    /// <param name="beforeSend">
    /// Called once the presence key has signed and before the signature is sent; returns false to send nothing. A caller that must keep
    /// the record's identity before it can leave keeps it here, so a declined or failed presence prompt leaves nothing to reconcile.
    /// </param>
    /// <param name="cancellationToken">Stops waiting; a stopped observation does not undo an effect.</param>
    /// <returns>The write's outcome; a <c>not-signed</c> problem when the presence key did not sign, in which case nothing was sent.</returns>
    public static async Task<WriteOutcome> WriteWithPresenceAsync(IEstateApi api, NewRecordRequest request, IDeviceKeyStore presenceKeys, string presenceDevice,
        Func<RecordPrepared, bool>? review = null, Func<RecordPrepared, bool>? beforeSend = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(presenceKeys);
        ArgumentException.ThrowIfNullOrWhiteSpace(presenceDevice);
        if (PresenceRefusal(presenceKeys) is { } refusal) return WriteOutcome.Fail(refusal);

        return await WriteCoreAsync(api, request, presenceKeys, presenceDevice, named: true, review, beforeSend, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Prepares the reviewed full batch, signs it once on the paired presence device, and writes its exact observation.</summary>
    /// <param name="api">A client whose requests the paired device signs.</param>
    /// <param name="preview">The successful preview previously shown to the person.</param>
    /// <param name="presenceKeys">The store holding the verified presence key.</param>
    /// <param name="presenceDevice">The verified presence device's identity.</param>
    /// <param name="review">Sees the exact unsigned record and can decline before the presence prompt.</param>
    /// <param name="beforeSend">Can retain the signed record's identity or decline before sending.</param>
    /// <param name="cancellationToken">Stops waiting. Once sent, an interrupted write can still take effect.</param>
    public static async Task<RunReconcileResponse> ReconcileRunsWithPresenceAsync(IEstateApi api, RunReconcileResponse preview,
        IDeviceKeyStore presenceKeys, string presenceDevice, Func<RecordPrepared, bool>? review = null,
        Func<RecordPrepared, bool>? beforeSend = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(presenceKeys);
        ArgumentException.ThrowIfNullOrWhiteSpace(presenceDevice);
        if (!preview.Ok || preview.Runs.Count == 0) return preview;
        if (PresenceRefusal(presenceKeys) is { } refusal) return preview with { Problem = refusal };

        RunReconcileResponse prepared = await api.RunReconcileAsync(
            new RunReconcileRequest(preview.By, [.. preview.Runs.Select(run => run.Settlement)]) { PresenceDevice = presenceDevice },
            cancellationToken).ConfigureAwait(false);
        if (!prepared.Ok) return prepared;
        if (prepared.Prepared is not { } plan)
            return prepared with { Problem = new Problem("refused", "The runtime prepared no reconciliation.", []) };

        WriteOutcome written = await SignPreparedAsync(api, plan, presenceKeys, presenceDevice, named: true, review, beforeSend, cancellationToken).ConfigureAwait(false);
        return prepared with { Prepared = null, Written = written.Written, Problem = written.Problem };
    }

    /// <summary>Verifies the complete canonical rendering against the record that will be signed and the device it was prepared for.</summary>
    public static string? ReviewedCutHash(RecordPrepared plan, string device)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.SigningDevice != device || plan.CutRendering is not { ValueKind: JsonValueKind.Object } rendering
            || !rendering.TryGetProperty("format", out JsonElement format)
            || format.ValueKind != JsonValueKind.String || format.GetString() != "vericairn.cut-rendering/1"
            || !rendering.TryGetProperty("cut", out JsonElement cut) || cut.ValueKind != JsonValueKind.Object
            || CutHash(plan) is not { } renderedHash) return null;
        try
        {
            return ContentHash.Sha256(CutRenderingJson.SerializeUtf8(rendering)) == renderedHash
                && ContentHash.Sha256(CanonicalJson.SerializeUtf8(plan.Record, RecordParser.HashExcludedKeys)) == plan.Hash
                && SameCutJudgment(plan.Record, cut)
                ? renderedHash : null;
        }
        catch (CanonicalJsonException) { return null; }
    }

    private static bool SameCutJudgment(JsonElement record, JsonElement cut)
    {
        var unsigned = JsonNode.Parse(record.GetRawText())!.AsObject();
        if (unsigned["type"]?.GetValueKind() != JsonValueKind.String || unsigned["by"]?.GetValueKind() != JsonValueKind.String)
            return false;

        var body = (JsonObject)unsigned["body"]!.DeepClone();
        body.Remove("renderedHash");
        var signedJudgment = new JsonObject
        {
            ["type"] = unsigned["type"]?.DeepClone(),
            ["by"] = unsigned["by"]?.DeepClone(),
            ["subject"] = unsigned["subject"]?.DeepClone(),
            ["supersedes"] = unsigned["supersedes"]?.DeepClone(),
            ["body"] = body,
        };
        var shownJudgment = JsonNode.Parse(cut.GetRawText())!.AsObject();
        return CanonicalJudgment(signedJudgment) == CanonicalJudgment(shownJudgment);
    }

    // Optional envelope fields may be omitted in the signed record and sent as null in the rendering.
    private static string CanonicalJudgment(JsonObject judgment)
    {
        if (!judgment.ContainsKey("subject")) judgment.Add("subject", null);
        if (!judgment.ContainsKey("supersedes")) judgment.Add("supersedes", null);
        if (judgment["subject"] is JsonObject subject && !subject.ContainsKey("hash")) subject.Add("hash", null);
        return CanonicalJson.Serialize(JsonSerializer.SerializeToElement(judgment));
    }

    private static string? CutHash(RecordPrepared plan) =>
        plan.Record.ValueKind == JsonValueKind.Object && plan.Record.TryGetProperty("body", out JsonElement body)
        && body.ValueKind == JsonValueKind.Object && body.TryGetProperty("renderedHash", out JsonElement hash)
        && hash.ValueKind == JsonValueKind.String ? hash.GetString() : null;

    private static Problem? PresenceRefusal(IDeviceKeyStore keys) => DeviceKeyStores.PresenceKinds.Contains(keys.Kind)
        ? null : new Problem("refused", $"{keys.Kind} custody cannot enforce its owner's presence, so it does not sign as a presence device. Nothing was prepared or signed.", []);

    private static async Task<WriteOutcome> WriteCoreAsync(IEstateApi api, NewRecordRequest request, IDeviceKeyStore keys, string device, bool named,
        Func<RecordPrepared, bool>? review, Func<RecordPrepared, bool>? beforeSend, CancellationToken cancellationToken)
    {
        RecordPrepareResponse prepared = await api.PrepareRecordAsync(named ? request with { SigningDevice = device } : request, cancellationToken).ConfigureAwait(false);
        if (!prepared.Ok || prepared.Prepared is not RecordPrepared plan)
        {
            return WriteOutcome.Fail(prepared.Problem ?? new Problem("refused", "The runtime prepared no record.", []));
        }

        return await SignPreparedAsync(api, plan, keys, device, named, review, beforeSend, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<WriteOutcome> SignPreparedAsync(IEstateApi api, RecordPrepared plan, IDeviceKeyStore keys, string device, bool named,
        Func<RecordPrepared, bool>? review, Func<RecordPrepared, bool>? beforeSend, CancellationToken cancellationToken)
    {
        string? renderedHash = null;
        if (plan.CutRendering is not null || CutHash(plan) is not null)
        {
            renderedHash = ReviewedCutHash(plan, device);
            if (renderedHash is null || review is null || PresenceRefusal(keys) is not null)
                return WriteOutcome.Fail(new Problem("refused", "The complete rendering, review and its exact presence device are required to sign this approval. Nothing was signed.", []));
        }
        if (review is not null && !review(plan))
        {
            return WriteOutcome.Fail(new Problem("declined", "Nothing was signed or written.", []));
        }

        RecordSignature signature;
        if (!named)
        {
            signature = new StoreSigner(keys, device).Sign(RecordSigning.Digest(plan.Hash));
        }
        else
        {
            try
            {
                // The prompt for the owner's presence is here. Whatever stops it, nothing has been sent, so it is reported as such.
                signature = new StoreSigner(keys, device).Sign(RecordSigning.Digest(plan.Hash));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return WriteOutcome.Fail(new Problem("not-signed", $"The presence key did not sign: {exception.Message} Nothing was signed or sent.", []));
            }
        }

        if (beforeSend is not null && !beforeSend(plan))
        {
            return WriteOutcome.Fail(new Problem("declined", "The signature was discarded; nothing was sent or written.", []));
        }

        return await api.NewSignedRecordAsync(new SignedRecordRequest(plan.Plan, signature.Signature) { Device = named ? device : null, RenderedHash = renderedHash }, cancellationToken).ConfigureAwait(false);
    }
}
