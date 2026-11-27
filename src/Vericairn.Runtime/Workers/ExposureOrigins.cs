// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using static Vericairn.Runtime.Workers.RunExposure;

namespace Vericairn.Runtime.Workers;

/// <summary>Derives the origin of records independently of their authors' stated times or labels.</summary>
internal sealed class ExposureOrigins(EstateModel model, Func<RecordEnvelope, long?> observed, IReadOnlySet<string>? unlaunched = null)
{
    internal const string SessionWritePrefix = "mcp-session-write:";
    internal static string SessionWriteKey(RecordEnvelope record) => SessionWritePrefix + record.Id + ":" + record.ComputedHash;

    internal sealed record Origin(string Source, bool Holds, bool Reads, bool Unknown, AgentRuns.Run? Run = null);

    internal sealed record Evidence(string Source, bool Holds, bool Reads, bool Unknown);

    internal Func<RecordEnvelope, IReadOnlyList<Evidence>>? WrittenEvidence { get; init; }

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
            JsonElement devices = Child(exposure, unverified ? "machineDevices" : "listedDevices");
            if (devices.ValueKind != JsonValueKind.Array) devices = Child(exposure, "listedDevices");
            bool outside = run.Revisions.Any(revision => Items(Child(revision.Body, "signals")).Any(signal => Text(signal, "code") == "outside-read"));
            bool held = run.Revisions.Any(revision => Items(Child(revision.Body, "signals")).Any(signal => Text(signal, "code") == "private-read"));
            if (model.Manifest is { } manifest)
            {
                var directory = new RunDirectory(manifest.Estate, run.Id);
                outside |= ObservedMcpWrites.HasRead(directory);
                held |= ObservedMcpWrites.HasHeld(directory);
            }
            return new Interval(run, Items(devices).Where(device => device.ValueKind == JsonValueKind.String)
                .Select(device => device.GetString()!).ToHashSet(StringComparer.Ordinal), Text(exposure, "runDevice"),
                exposure.ValueKind != JsonValueKind.Object || unverified && devices.ValueKind != JsonValueKind.Array,
                unverified || held || Counted(exposure, "holds"), unverified || outside || Counted(exposure, "reads"));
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
        var counted = new HashSet<Evidence>();
        foreach (Origin origin in Derive(record))
            if (counted.Add(new(origin.Source, origin.Holds, origin.Reads, origin.Unknown))) yield return origin;
        if (ProgressExposure.RetainedRecord(model, record) is { } retained && model.ById.TryGetValue(retained.Id, out RecordEnvelope? progress))
            foreach (Origin origin in Of(progress))
            {
                Origin inherited = origin with { Source = retained + " via " + origin.Source };
                if (counted.Add(new(inherited.Source, inherited.Holds, inherited.Reads, inherited.Unknown))) yield return inherited;
            }
        foreach (Evidence evidence in WrittenEvidence?.Invoke(record) ?? [])
            if (counted.Add(evidence))
                yield return new(evidence.Source, evidence.Holds, evidence.Reads, evidence.Unknown,
                    intervals.FirstOrDefault(interval => interval.Run.Intent.Reference.ToString() == evidence.Source)?.Run);
    }

    // The local write keeps positive observations only. It can never confer clean or bound authority on a subsequent reader.
    internal IReadOnlyList<Evidence> AtWrite(RecordEnvelope record, long stamp, RunMcpBinding? binding = null)
    {
        string[] signers = Signers(record);
        var evidence = Listed(signers, stamp, record.Id).Select(origin => new Evidence(origin.Source, origin.Holds, origin.Reads, origin.Unknown)).ToList();
        if (IsAgent(record.By))
        {
            Interval? bound = binding is { } verified && verified.Principal == record.By && signers.Length > 0 && signers.All(signer => signer == verified.Device)
                ? intervals.FirstOrDefault(interval => interval.Run.Id == verified.Run && interval.RunDevice == verified.Device) : null;
            if (bound is null) evidence.Add(new("unbound agent " + record.By, true, true, true));
            else if (bound.Holds || bound.Reads) evidence.Add(new(bound.Run.Intent.Reference.ToString(), bound.Holds, bound.Reads, false));
        }
        return evidence.Distinct().ToArray();
    }

    internal IEnumerable<Origin> OfNote(string author, IReadOnlyList<string> devices, long? stamp, string? boundRun = null)
    {
        foreach (Origin origin in Listed(devices.Select(Identity), stamp, null)) yield return origin;
        if (IsAgent(author))
        {
            Interval? bound = boundRun is null ? null : intervals.FirstOrDefault(interval => interval.Run.Id == boundRun
                && interval.Run.Principal == author && interval.RunDevice is not null && devices.Count == 1 && Identity(devices[0]) == interval.RunDevice
                && PossiblyOpen(interval.Run, stamp));
            if (bound is null) yield return new("unbound agent " + author, true, true, true);
            else if (bound.Holds || bound.Reads) yield return new(bound.Run.Intent.Reference.ToString(), bound.Holds, bound.Reads, false, bound.Run);
        }
    }

    private IEnumerable<Origin> Listed(IEnumerable<string> devices, long? stamp, string? record)
    {
        var signers = devices.ToHashSet(StringComparer.Ordinal);
        foreach (Interval interval in intervals)
        {
            if (interval.Run.Intent.Id == record || !PossiblyOpen(interval.Run, stamp)) continue;
            string source = interval.Run.Intent.Reference.ToString();
            if (signers.Overlaps(interval.Devices)) yield return new(source, interval.Holds, true, false, interval.Run);
            else if (signers.Count > 0 && interval.Legacy) yield return new(source, true, true, true, interval.Run);
        }
    }

    private string Identity(string device) => SignatureChecks.IdentityOf(model, device) ?? device;

    private string[] Signers(RecordEnvelope record) => record.Signatures.Select(signature => Identity(signature.Device)).ToArray();

    private bool IsAgent(string author) => model.CurrentPrincipal(author) is { } principal && EstateModel.BodyString(principal, "kind") == "agent";

    private IEnumerable<Origin> Derive(RecordEnvelope record)
    {
        bool agent = IsAgent(record.By);
        string[] signers = Signers(record);
        bool attributed = false;
        foreach (Interval interval in intervals)
        {
            AgentRuns.Run run = interval.Run;
            if (run.Intent.Id == record.Id) continue;
            bool listed = signers.Any(interval.Devices.Contains);
            bool ownsDevice = agent && run.Principal == record.By && interval.RunDevice is not null && signers.Contains(interval.RunDevice, StringComparer.Ordinal);
            bool legacy = interval.Legacy && signers.Length > 0;
            if ((!listed && !ownsDevice && !legacy) || !PossiblyOpen(run, Observed(record))) continue;

            string source = run.Intent.Reference.ToString();
            if (listed)
                yield return new(source, interval.Holds, true, false, run);
            if (ownsDevice && signers.All(signer => signer == interval.RunDevice) && HasBoundWrite(run, record))
            {
                attributed = true;
                if (interval.Holds || interval.Reads) yield return new(source, interval.Holds, interval.Reads, false, run);
            }
            else if (!listed && ownsDevice && interval.Reads)
                yield return new(source, interval.Holds, true, false, run);
            else if (!listed)
                yield return new(source, true, true, true, run);
        }
        // A run device by itself cannot establish that the run's MCP server logged this signature.
        if (agent && !attributed) yield return new("unbound agent " + record.By, true, true, true);
        if (unlaunched?.Contains(SessionWriteKey(record)) == true)
            yield return new("unlaunched session of " + record.By, true, true, true);
    }

    private bool HasBoundWrite(AgentRuns.Run run, RecordEnvelope record)
    {
        if (model.Manifest is not { } manifest) return false;
        try
        {
            return RunMcpBinding.OwnWrite(new RunDirectory(manifest.Estate, run.Id), record.Id, record.ComputedHash)
                && SignatureChecks.IsAuthentic(model, record);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private bool PossiblyOpen(AgentRuns.Run run, long? write)
    {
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

    internal static bool Counted(JsonElement exposure, string kind) =>
        exposure.ValueKind != JsonValueKind.Object || Items(Child(exposure, "facts"))
            .Any(fact => Text(fact, "kind") == kind && Text(fact, "state") != "absent");
}
