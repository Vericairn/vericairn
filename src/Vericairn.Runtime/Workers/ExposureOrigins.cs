// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using static Vericairn.Runtime.Workers.RunExposure;

namespace Vericairn.Runtime.Workers;

/// <summary>Derives the origin of records independently of their authors' stated times or labels.</summary>
internal sealed class ExposureOrigins(EstateModel model, Func<RecordEnvelope, long?> observed)
{
    internal sealed record Origin(string Source, bool Holds, bool Reads, bool Unknown, AgentRuns.Run? Run = null);

    private sealed record Interval(AgentRuns.Run Run, HashSet<string> Devices, string? RunDevice, bool Legacy, bool Holds, bool Reads);

    private readonly Interval[] intervals = Intervals(model);

    private static Interval[] Intervals(EstateModel model)
    {
        var qualifications = new Dictionary<(string?, string?), bool>();
        return AgentRuns.All(model).Select(run =>
        {
            JsonElement execution = Child(run.Intent.Body, "execution");
            JsonElement exposure = Child(execution, "exposure");
            JsonElement confinement = Child(execution, "confinement");
            bool unverified = false;
            if (confinement.ValueKind == JsonValueKind.Object)
            {
                var qualification = (Text(confinement, "record"), Text(confinement, "hash"));
                if (!qualifications.TryGetValue(qualification, out unverified))
                    qualifications.Add(qualification, unverified = HarnessConfinement.IsUnverified(model, confinement));
            }
            return new Interval(run, Items(Child(exposure, unverified ? "machineDevices" : "listedDevices"))
                .Where(device => device.ValueKind == JsonValueKind.String).Select(device => device.GetString()!).ToHashSet(StringComparer.Ordinal),
                Text(exposure, "runDevice"), exposure.ValueKind != JsonValueKind.Object, unverified || Counted(exposure, "holds"), unverified || Counted(exposure, "reads"));
        }).ToArray();
    }

    private readonly Dictionary<string, long?> stamps = new(StringComparer.Ordinal);

    private long? Observed(RecordEnvelope record)
    {
        if (!stamps.TryGetValue(record.Id, out long? stamp)) stamps.Add(record.Id, stamp = observed(record));
        return stamp;
    }

    public IEnumerable<Origin> Of(RecordEnvelope record)
    {
        bool agent = model.CurrentPrincipal(record.By) is { } principal && EstateModel.BodyString(principal, "kind") == "agent";
        string[] signers = record.Signatures.Select(signature => SignatureChecks.IdentityOf(model, signature.Device) ?? signature.Device).ToArray();
        foreach (Interval interval in intervals)
        {
            AgentRuns.Run run = interval.Run;
            if (run.Intent.Id == record.Id) continue;
            bool listed = signers.Any(interval.Devices.Contains);
            bool ownsDevice = agent && run.Principal == record.By && interval.RunDevice is not null && signers.Contains(interval.RunDevice, StringComparer.Ordinal);
            bool legacy = interval.Legacy && signers.Length > 0;
            if ((!listed && !ownsDevice && !legacy) || !PossiblyOpen(run, record)) continue;

            string source = run.Intent.Reference.ToString();
            if (listed || ownsDevice && interval.Reads)
                yield return new(source, interval.Holds, true, false, run);
            else
                yield return new(source, true, true, true, run);
        }
        // A run device by itself cannot establish that the run's MCP server logged this signature.
        if (agent) yield return new("unbound agent " + record.By, true, true, true);
    }

    private bool PossiblyOpen(AgentRuns.Run run, RecordEnvelope record)
    {
        long? write = Observed(record);
        long? start = Observed(run.Intent);
        RecordEnvelope? end = run.Revisions.FirstOrDefault(revision =>
            EstateModel.BodyString(revision, "status") is "observed-success" or "known-failure" or "canceled");
        long? stop = end is null ? null : Observed(end);

        // An ambiguous interval is counted, including a signed record from another copy and an unsettled run.
        return !(write is long position && (start is long first && position < first || stop is long last && position > last));
    }

    public bool CanCut(RecordEnvelope record)
    {
        if (Observed(record) is null || Of(record).Any() || !SignatureChecks.IsAuthentic(model, record)
            || model.CurrentPrincipal(record.By) is not { } principal || EstateModel.BodyString(principal, "kind") != "human") return false;

        return record.Signatures.Count > 0 && record.Signatures.All(signature =>
        {
            if (!model.ById.TryGetValue(signature.Device, out var device)) return false;
            // A rename or rotation can leave several historical revisions. Judge the key that actually verified this signature.
            byte[] digest = RecordSigning.Digest(record.ComputedHash);
            RecordEnvelope[] verifying = model.Chain(model.Latest(device)).Select(id => model.ById[id])
                .Where(revision => EstateModel.BodyString(revision, "publicKey") is string key
                    && RecordSigning.Verify(key, digest, signature.Signature)).ToArray();
            return verifying.Length != 0 && verifying.All(revision => EstateModel.BodyString(revision, "presence") == "required"
                && DeviceKeyStores.PresenceKinds.Contains(EstateModel.BodyString(revision, "custody") ?? ""));
        });
    }

    public RecordEnvelope? Cut(RecordEnvelope input) =>
        model.IsCurrent(input) ? model.About(input.Id, "review").FirstOrDefault(review => model.IsCurrent(review)
            && review.Subject?.Hash == input.ComputedHash && EstateModel.BodyString(review, "outcome") == "pass"
            && EstateModel.BodyString(review, "renderedHash") == input.ComputedHash && CanCut(review)) : null;

    private static bool Counted(JsonElement exposure, string kind) =>
        exposure.ValueKind != JsonValueKind.Object || Items(Child(exposure, "facts"))
            .Any(fact => Text(fact, "kind") == kind && Text(fact, "state") != "absent");
}
