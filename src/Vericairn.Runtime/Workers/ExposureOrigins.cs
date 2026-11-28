// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using static Vericairn.Runtime.Workers.RunExposure;

namespace Vericairn.Runtime.Workers;

/// <summary>Derives the origin of records independently of their authors' stated times or labels.</summary>
internal sealed class ExposureOrigins(EstateModel model, Func<RecordEnvelope, long?> observed,
    Func<RecordEnvelope, RecordReference?>? supervisedExit = null, Func<RecordEnvelope, string?>? reportedPresence = null, IReadOnlySet<string>? unlaunched = null)
{
    internal const string SessionWritePrefix = "mcp-session-write:";
    internal static string SessionWriteKey(RecordEnvelope record) => SessionWritePrefix + record.Id + ":" + record.ComputedHash;

    internal sealed record Origin(string Source, bool Holds, bool Reads, bool Unknown, AgentRuns.Run? Run = null);

    internal sealed record Evidence(string Source, bool Holds, bool Reads, bool Unknown);

    internal Func<RecordEnvelope, IReadOnlyList<Evidence>>? WrittenEvidence { get; init; }

    internal Func<RecordEnvelope, IReadOnlyList<RecordReference>>? SettlementsSeenAtWrite { get; init; }

    private sealed record Interval(AgentRuns.Run Run, RecordEnvelope? Settlement, HashSet<string> Devices, string? RunDevice,
        bool Legacy, bool Holds, bool Reads, bool ConfinedCustody)
    {
        internal bool AppliesTo(string author, HashSet<string> signers) => signers.Count > 0
            && (Legacy || signers.Overlaps(Devices) || Run.Principal == author && RunDevice is not null && signers.Contains(RunDevice));
    }

    private readonly Interval[] intervals = Intervals(model, supervisedExit, reportedPresence);

    internal IEnumerable<AgentRuns.Run> OpenReadingRuns(Func<AgentRuns.Run, bool> subsequentlyRead) =>
        intervals.Where(interval => interval.Settlement is null && (interval.Reads || interval.Legacy || subsequentlyRead(interval.Run)))
            .Select(interval => interval.Run);

    internal bool IsOpenReadingRun(string id) => OpenReadingRuns(_ => false).Any(run => run.Id == id);

    internal IEnumerable<AgentRuns.Run> SettledReadingRuns() => intervals
        .Where(interval => interval.Settlement is null && !interval.ConfinedCustody && (interval.Reads || interval.Legacy)
            && !interval.Run.InFlight && Child(interval.Run.Latest.Body, "observed").ValueKind == JsonValueKind.Object)
        .Select(interval => interval.Run);

    internal bool ListsDevice(string run, string device) =>
        intervals.Any(interval => interval.Run.Id == run && interval.Devices.Contains(Identity(device)));

    private static Interval[] Intervals(EstateModel model, Func<RecordEnvelope, RecordReference?>? supervisedExit,
        Func<RecordEnvelope, string?>? reportedPresence)
    {
        var qualifications = new Dictionary<(string?, string?), (bool Unverified, bool KeyCustody)>();
        var reconciliations = model.OfType("observation")
            .Where(record => EstateModel.BodyString(record, "kind") == ObservationType.RunReconciliation
                && record is { Subject.Type: "estate", Supersedes: null } && model.Counts(record)
                && SignatureChecks.IsAuthentic(model, record) && SignedWithHumanPresence(model, record, reportedPresence))
            .SelectMany(record => Items(Child(Child(record.Body, "facts"), "settlements"))
                .Where(pin => pin.ValueKind == JsonValueKind.String).Select(pin => (Pin: pin.GetString()!, Record: record)))
            .ToLookup(item => item.Pin, item => item.Record, StringComparer.Ordinal);
        return AgentRuns.All(model).Select(run =>
        {
            JsonElement execution = Child(run.Intent.Body, "execution");
            JsonElement exposure = Child(execution, "exposure");
            JsonElement confinement = Child(execution, "confinement");
            (bool unverified, bool keyCustody) = (false, false);
            if (confinement.ValueKind == JsonValueKind.Object)
            {
                var qualification = (Text(confinement, "record"), Text(confinement, "hash"));
                if (!qualifications.TryGetValue(qualification, out var verified))
                {
                    unverified = HarnessConfinement.IsUnverified(model, confinement);
                    keyCustody = !unverified && HarnessConfinement.HasBlockedKeys(model.ById[qualification.Item1!].Body.GetProperty("confinement"));
                    qualifications.Add(qualification, (unverified, keyCustody));
                }
                else (unverified, keyCustody) = verified;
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
            HashSet<string> listed = Items(devices).Where(device => device.ValueKind == JsonValueKind.String)
                .Select(device => Identity(model, device.GetString()!)).ToHashSet(StringComparer.Ordinal);
            string? runDevice = Text(exposure, "runDevice");
            RecordEnvelope? settlement = run.Revisions.FirstOrDefault(revision => Closes(model, run, revision, listed, keyCustody, runDevice, supervisedExit, reportedPresence));
            if (settlement is null && !keyCustody)
                settlement = run.Revisions.Where(revision =>
                        EstateModel.BodyString(revision, "status") is "observed-success" or "known-failure" or "canceled"
                        && Child(revision.Body, "observed").ValueKind == JsonValueKind.Object)
                    .SelectMany(revision => reconciliations[revision.Reference.ToString()])
                    .FirstOrDefault(record => record.By != run.Principal
                        && record.Signatures.All(signature => !listed.Contains(Identity(model, signature.Device))));
            return new Interval(run, settlement, listed, runDevice,
                exposure.ValueKind != JsonValueKind.Object || unverified && devices.ValueKind != JsonValueKind.Array,
                unverified || held || Counted(exposure, "holds"), unverified || outside || Counted(exposure, "reads"), keyCustody);
        }).ToArray();
    }

    private static bool Closes(EstateModel model, AgentRuns.Run run, RecordEnvelope revision, HashSet<string> listed, bool keyCustody, string? runDevice,
        Func<RecordEnvelope, RecordReference?>? supervisedExit, Func<RecordEnvelope, string?>? reportedPresence)
    {
        if (EstateModel.BodyString(revision, "status") is not ("observed-success" or "known-failure" or "canceled")
            || revision.Signatures.Count == 0) return false;

        HashSet<string> signers = revision.Signatures.Select(signature => Identity(model, signature.Device)).ToHashSet(StringComparer.Ordinal);
        if (signers.Overlaps(listed)) return false;
        // A supervisor and the agent can share a principal. Only the protected intent key can witness the exit.
        bool worker = keyCustody && revision.By == run.Intent.By && supervisedExit?.Invoke(revision) == run.Intent.Reference
            && (runDevice is null || !signers.Contains(Identity(model, runDevice)))
            && signers.SetEquals(run.Intent.Signatures.Select(signature => Identity(model, signature.Device)));
        return worker
            ? SignatureChecks.IsAuthentic(model, revision)
            : revision.By != run.Principal && !string.IsNullOrWhiteSpace(EstateModel.BodyString(revision, "reconciliation"))
                && SignatureChecks.IsAuthentic(model, revision) && SignedWithHumanPresence(model, revision, reportedPresence);
    }

    private readonly Dictionary<RecordEnvelope, long?> stamps = new();

    private long? Observed(RecordEnvelope record)
    {
        if (!stamps.TryGetValue(record, out long? stamp)) stamps.Add(record, stamp = observed(record));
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

    // The model immediately before a local write tells which known runs are still open, without comparing clocks.
    internal IReadOnlyList<Evidence> AtWrite(RecordEnvelope record, RunMcpBinding? binding = null)
    {
        string[] signers = Signers(record);
        var evidence = Listed(signers, interval => interval.Run.Id != record.Id && interval.Settlement is null)
            .Select(origin => new Evidence(origin.Source, origin.Holds, origin.Reads, origin.Unknown)).ToList();
        if (IsAgent(record.By))
        {
            Interval? bound = binding is { } verified && verified.Principal == record.By && signers.Length > 0 && signers.All(signer => signer == verified.Device)
                ? intervals.FirstOrDefault(interval => interval.Run.Id == verified.Run && interval.RunDevice == verified.Device) : null;
            if (bound is null) evidence.Add(new("unbound agent " + record.By, true, true, true));
            else if (bound.Holds || bound.Reads) evidence.Add(new(bound.Run.Intent.Reference.ToString(), bound.Holds, bound.Reads, false));
        }
        return evidence.Distinct().ToArray();
    }

    // A trusted closure already present can bound a local write even without a comparable local stamp.
    internal IReadOnlyList<RecordReference> SettlementsAtWrite(RecordEnvelope record, long? stamp) =>
        SettlementsAtWrite(record.By, record.Signatures.Select(signature => signature.Device), stamp);

    internal IReadOnlyList<RecordReference> SettlementsAtWrite(string author, IEnumerable<string> devices, long? stamp)
    {
        HashSet<string> signers = devices.Select(Identity).ToHashSet(StringComparer.Ordinal);
        return intervals.Where(interval => interval.Settlement is not null && interval.AppliesTo(author, signers)
                && (stamp is null || Observed(interval.Settlement) is not long end || stamp <= end))
            .Select(interval => interval.Settlement!.Reference).ToArray();
    }

    internal IEnumerable<Origin> OfNote(string author, IReadOnlyList<string> devices, long? stamp, string? boundRun = null,
        IReadOnlyList<RecordReference>? settlements = null, bool writing = false)
    {
        bool OpenAtNote(Interval interval) => writing ? interval.Settlement is null : PossiblyOpen(interval, stamp, settlements);
        foreach (Origin origin in Listed(devices.Select(Identity), OpenAtNote)) yield return origin;
        if (IsAgent(author))
        {
            Interval? bound = boundRun is null ? null : intervals.FirstOrDefault(interval => interval.Run.Id == boundRun
                && interval.Run.Principal == author && interval.RunDevice is not null && devices.Count == 1 && Identity(devices[0]) == interval.RunDevice
                && OpenAtNote(interval));
            if (bound is null) yield return new("unbound agent " + author, true, true, true);
            else if (bound.Holds || bound.Reads) yield return new(bound.Run.Intent.Reference.ToString(), bound.Holds, bound.Reads, false, bound.Run);
        }
    }

    private IEnumerable<Origin> Listed(IEnumerable<string> devices, Func<Interval, bool> possiblyOpen)
    {
        var signers = devices.ToHashSet(StringComparer.Ordinal);
        foreach (Interval interval in intervals)
        {
            if (!possiblyOpen(interval)) continue;
            string source = interval.Run.Intent.Reference.ToString();
            if (signers.Overlaps(interval.Devices)) yield return new(source, interval.Holds, true, false, interval.Run);
            else if (signers.Count > 0 && interval.Legacy) yield return new(source, true, true, true, interval.Run);
        }
    }

    private static string Identity(EstateModel model, string device) => SignatureChecks.IdentityOf(model, device) ?? device;

    private string Identity(string device) => Identity(model, device);

    private string[] Signers(RecordEnvelope record) => record.Signatures.Select(signature => Identity(signature.Device)).ToArray();

    private bool IsAgent(string author) => model.CurrentPrincipal(author) is { } principal && EstateModel.BodyString(principal, "kind") == "agent";

    private IEnumerable<Origin> Derive(RecordEnvelope record)
    {
        bool agent = IsAgent(record.By);
        string[] signers = Signers(record);
        bool attributed = false;
        IReadOnlyList<RecordReference>? settlements = SettlementsSeenAtWrite?.Invoke(record);
        foreach (Interval interval in intervals)
        {
            AgentRuns.Run run = interval.Run;
            if (run.Intent.Id == record.Id) continue;
            bool listed = signers.Any(interval.Devices.Contains);
            bool ownsDevice = agent && run.Principal == record.By && interval.RunDevice is not null && signers.Contains(interval.RunDevice, StringComparer.Ordinal);
            bool legacy = interval.Legacy && signers.Length > 0;
            if ((!listed && !ownsDevice && !legacy) || !PossiblyOpen(interval, Observed(record), settlements, record)) continue;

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

    private bool PossiblyOpen(Interval interval, long? write, IReadOnlyList<RecordReference>? settlements = null, RecordEnvelope? record = null)
    {
        RecordEnvelope intent = interval.Run.Intent;
        RecordEnvelope? settlement = interval.Settlement;
        if (settlement is not null && settlements?.Contains(settlement.Reference) == true) return false;
        if (write is long position && (Observed(intent) is long start && position < start
            || settlement is not null && Observed(settlement) is long stop && position > stop)) return false;

        // Without a local observation, an exact record pin can still establish order. The author's time and file mtime cannot.
        return record is null || !Pins(intent, record) && (settlement is null || !Pins(record, settlement));
    }

    private static bool Pins(RecordEnvelope record, RecordEnvelope earlier) =>
        record.Subject == earlier.Reference || References(record.Body).Contains(earlier.Reference);

    public bool CanCut(RecordEnvelope record)
    {
        return Observed(record) is not null && !Of(record).Any() && SignatureChecks.IsAuthentic(model, record)
            && SignedWithHumanPresence(model, record, reportedPresence);
    }

    internal static bool SignedWithHumanPresence(EstateModel model, RecordEnvelope record, Func<RecordEnvelope, string?>? reportedPresence)
    {
        if (reportedPresence is null || model.CurrentPrincipal(record.By) is not { } principal
            || EstateModel.BodyString(principal, "kind") != "human") return false;
        return record.Signatures.Count > 0 && record.Signatures.All(signature =>
        {
            if (!model.ById.TryGetValue(signature.Device, out var device)) return false;
            // A rename or rotation can leave several historical revisions. Judge the key that actually verified this signature.
            byte[] digest = RecordSigning.Digest(record.ComputedHash);
            RecordEnvelope[] verifying = model.Chain(model.Latest(device)).Select(id => model.ById[id])
                .Where(revision => EstateModel.BodyString(revision, "publicKey") is string key
                    && RecordSigning.Verify(key, digest, signature.Signature)).ToArray();
            return verifying.Length != 0 && verifying.All(revision => reportedPresence(revision) == "required"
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
