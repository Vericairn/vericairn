// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Runtime.Store;
using static Vericairn.Runtime.Workers.RunExposure;

namespace Vericairn.Runtime.Workers;

/// <summary>The provenance of live notes, kept with their local text and observed again whenever a run would reach it.</summary>
internal static class ProgressExposure
{
    internal const string LivePrefix = "work-progress:";
    internal const string WritePrefix = "exposure-write:";
    private const string Observation = "exposureObservation";

    internal sealed record Observed(long? Stamp, IReadOnlyList<string> Devices, IReadOnlyList<ExposureOrigins.Evidence> Evidence,
        string? BoundRun = null, IReadOnlyList<RecordReference>? Settlements = null);

    internal static string WriteKey(RecordEnvelope record) => WritePrefix + record.Id + ":" + record.ComputedHash;

    internal static string WriteNote(WorkProgressClaim claim, ExposureOrigins origins, long? stamp, IReadOnlyList<string> devices,
        string? boundRun = null, bool unlaunched = false)
    {
        JsonObject value = JsonSerializer.SerializeToNode(claim, ProtocolJson.Options)!.AsObject();
        if (claim.Record is null)
        {
            var evidence = origins.OfNote(claim.By, devices, stamp, boundRun, writing: true)
                .Select(origin => new ExposureOrigins.Evidence(origin.Source, origin.Holds, origin.Reads, origin.Unknown)).ToList();
            if (unlaunched) evidence.Add(new("unlaunched session of " + claim.By, true, true, true));
            IReadOnlyList<RecordReference> settlements = origins.SettlementsAtWrite(claim.By, devices, stamp);
            value[Observation] = JsonSerializer.SerializeToNode(new Observed(stamp, devices, evidence, boundRun, settlements), ProtocolJson.Options);
        }
        return value.ToJsonString(ProtocolJson.Options);
    }

    internal static JsonElement Retained(RecordEnvelope record) => Child(record.Body, "progressClaim");

    internal static RecordReference? RetainedRecord(EstateModel model, RecordEnvelope result)
    {
        if (result.Type != "result" || Text(Retained(result), "record") is not string id
            || !model.ById.TryGetValue(id, out RecordEnvelope? progress) || progress.Type != "work-progress"
            || progress.Subject?.Id != result.Subject?.Id || progress.By != result.By) return null;
        return progress.Reference;
    }

    internal static IReadOnlyList<ExposureOrigins.Evidence> LiveEvidence(LiveStore store, string attempt, JsonElement progress)
    {
        if (!TryRead(store.Meta(LivePrefix + attempt), out WorkProgressClaim? claim, out Observed? observed) || claim!.Attempt != attempt || observed is null)
            return [];
        return CanonicalJson.Serialize(JsonSerializer.SerializeToElement(Retain(claim), ProtocolJson.Options)) == CanonicalJson.Serialize(progress)
            ? observed.Evidence : [];
    }

    internal static JsonObject Retain(WorkProgressClaim claim)
    {
        var retained = new JsonObject { ["phase"] = claim.Phase, ["note"] = claim.Note, ["at"] = claim.At, ["completed"] = claim.Completed };
        if (claim.Record is not null) retained["record"] = claim.Record;
        if (claim.Progress is JsonElement value) retained["progress"] = JsonNode.Parse(value.GetRawText());
        if (claim.StatusText is not null) retained["statusText"] = claim.StatusText;
        return retained;
    }

    internal static bool OutsideNote(EstateModel model, ExposureOrigins origins, string data) =>
        !TryRead(data, out WorkProgressClaim? claim, out Observed? observed) || observed is null
        || EvidenceOf(model, origins, claim!, observed).Any(origin => origin.Reads);

    internal static void ReadDiskNotes(LiveStore store, EstateModel model, ExposureOrigins origins, RunExposure exposure)
    {
        foreach (string key in store.MetaKeys(LivePrefix))
        {
            if (!TryRead(store.Meta(key), out WorkProgressClaim? claim, out Observed? observed)
                || claim!.Record is not null || key != LivePrefix + claim.Attempt
                || !model.ById.TryGetValue(claim.Attempt, out RecordEnvelope? attempt) || attempt.Type != "attempt" || attempt.By != claim.By) continue;

            string content = JsonSerializer.Serialize(claim, ProtocolJson.Options);
            string source = $"progress note for {attempt.Reference} at {ContentHash.Sha256(System.Text.Encoding.UTF8.GetBytes(content))}";
            foreach (ExposureOrigins.Evidence evidence in EvidenceOf(model, origins, claim, observed))
                if (evidence.Reads) exposure.Read("outside-derived progress note on disk", source + " via " + evidence.Source, evidence.Unknown);
        }
    }

    private static IEnumerable<ExposureOrigins.Evidence> EvidenceOf(EstateModel model, ExposureOrigins origins, WorkProgressClaim claim, Observed? observed) =>
        origins.OfNote(claim.By, observed?.Devices ?? DevicesOf(model, claim.By), observed?.Stamp, observed?.BoundRun, observed?.Settlements)
            .Select(origin => new ExposureOrigins.Evidence(origin.Source, origin.Holds, origin.Reads, origin.Unknown))
            .Concat(observed?.Evidence ?? []).Distinct();

    internal static IReadOnlyList<string> DevicesOf(EstateModel model, string author) => model.OfType("device")
        .Where(device => EstateModel.BodyString(device, "principal") == author)
        .Select(device => model.Chain(device)[0]).Distinct(StringComparer.Ordinal).ToArray();

    internal static IReadOnlyList<ExposureOrigins.Evidence> ReadWrites(LiveStore store, string key)
    {
        try
        {
            return store.Meta(key) is { } data ? JsonSerializer.Deserialize<ExposureOrigins.Evidence[]>(data, ProtocolJson.Options) ?? [] : [];
        }
        catch (JsonException) { return []; }
    }

    private static bool TryRead(string? data, out WorkProgressClaim? claim, out Observed? observed)
    {
        claim = null;
        observed = null;
        if (data is null) return false;
        try
        {
            using JsonDocument json = JsonDocument.Parse(data);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return false;
            claim = json.RootElement.Deserialize<WorkProgressClaim>(ProtocolJson.Options);
            JsonElement evidence = Child(json.RootElement, Observation);
            if (evidence.ValueKind == JsonValueKind.Object) observed = evidence.Deserialize<Observed>(ProtocolJson.Options);
            return claim is not null;
        }
        catch (JsonException) { return claim is not null; }
    }
}
