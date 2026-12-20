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
    Func<RecordEnvelope, RecordReference?>? supervisedExit = null, Func<RecordEnvelope, string?>? reportedPresence = null)
{
    internal const string SessionWritePrefix = "mcp-session-write:";
    internal static string SessionWriteKey(RecordEnvelope record) => SessionWritePrefix + record.Id + ":" + record.ComputedHash;

    internal sealed record Origin(string Source, bool Holds, bool Reads, bool Unknown, AgentRuns.Run? Run = null);

    internal sealed record Evidence(string Source, bool Holds, bool Reads, bool Unknown);

    internal Func<RecordEnvelope, IReadOnlyList<Evidence>>? WrittenEvidence { get; init; }

    internal Func<RecordEnvelope, bool>? IsUnlaunchedWrite { get; init; }

    internal Func<RecordEnvelope, IReadOnlyList<RecordReference>>? SettlementsSeenAtWrite { get; init; }

    private sealed record Interval(AgentRuns.Run Run, RecordEnvelope? Settlement, HashSet<string> Devices, string? RunDevice,
        bool Legacy, bool Holds, bool Reads, bool ConfinedCustody)
    {
        internal RecordEnvelope? Settlement { get; set; } = Settlement;
        internal bool OpenForReconciliation => Settlement is null && !ConfinedCustody;

        internal bool AppliesTo(string author, HashSet<string> signers) => signers.Count > 0
            && (Legacy || signers.Overlaps(Devices) || Run.Principal == author && RunDevice is not null && signers.Contains(RunDevice));
    }

    private readonly Interval[] intervals = Intervals(model, observed, supervisedExit, reportedPresence);

    internal IEnumerable<AgentRuns.Run> OpenRunIntervals() =>
        intervals.Where(interval => interval.Settlement is null).Select(interval => interval.Run);

    internal IEnumerable<AgentRuns.Run> OpenReadingRuns(Func<AgentRuns.Run, bool> subsequentlyRead) =>
        intervals.Where(interval => interval.Settlement is null && (interval.Reads || interval.Legacy || subsequentlyRead(interval.Run)))
            .Select(interval => interval.Run);

    internal bool IsOpenReadingRun(string id) => OpenReadingRuns(_ => false).Any(run => run.Id == id);

    internal Origin OfRun(AgentRuns.Run run)
    {
        Interval? interval = intervals.FirstOrDefault(candidate => candidate.Run.Id == run.Id);
        return interval is null || interval.Legacy
            ? new(run.Intent.Reference.ToString(), true, true, true, run)
            : new(run.Intent.Reference.ToString(), interval.Holds, interval.Reads, false, run);
    }

    internal int OpenRuns => intervals.Count(interval => interval.OpenForReconciliation);

    internal string? UnreconciledLegacyRun => intervals.FirstOrDefault(interval => interval.Legacy && interval.OpenForReconciliation
        && Child(Child(interval.Run.Intent.Body, "execution"), "exposure").ValueKind != JsonValueKind.Object)?.Run.Id;

    internal IEnumerable<AgentRuns.Run> TerminalUnconfinedRuns() => intervals
        .Where(interval => interval.OpenForReconciliation && Terminal(interval.Run.Latest)
            && Child(interval.Run.Latest.Body, "observed").ValueKind == JsonValueKind.Object)
        .Select(interval => interval.Run);

    internal bool ListsDevice(string run, string device) =>
        intervals.Any(interval => interval.Run.Id == run && interval.Devices.Contains(Identity(device)));

    internal bool ListedByOpenUnconfinedRun(string device) => intervals.Any(interval =>
        interval.OpenForReconciliation && interval.Devices.Contains(Identity(device)));

    internal string[] ReconciliationsBy(IEnumerable<string> devices)
    {
        HashSet<string> listed = devices.Select(Identity).ToHashSet(StringComparer.Ordinal);
        return [.. intervals.Where(interval => !interval.ConfinedCustody && interval.Settlement is not null)
            .Select(interval => interval.Settlement!)
            .Where(record => Signers(record).Any(listed.Contains))
            .Select(record => record.Reference.ToString()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    internal string[] PriorClosures() => [.. intervals
        .Where(interval => !interval.ConfinedCustody && interval.Settlement is not null)
        .Select(interval => interval.Settlement!.Reference.ToString()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    private static Interval[] Intervals(EstateModel model, Func<RecordEnvelope, long?> observed,
        Func<RecordEnvelope, RecordReference?>? supervisedExit, Func<RecordEnvelope, string?>? reportedPresence)
    {
        var qualifications = new Dictionary<(string?, string?), (bool Unverified, bool Keys, bool LocalSigning, string? Source)>();
        Interval[] intervals = AgentRuns.All(model).Select(run =>
        {
            JsonElement execution = Child(run.Intent.Body, "execution");
            JsonElement exposure = Child(execution, "exposure");
            JsonElement confinement = Child(execution, "confinement");
            bool hasConfinement = confinement.ValueKind == JsonValueKind.Object;
            bool unverified = false;
            bool keyCustody = false;
            if (hasConfinement)
            {
                var qualification = (Text(confinement, "record"), Text(confinement, "hash"));
                if (!qualifications.TryGetValue(qualification, out var verified))
                {
                    if (HarnessConfinement.IsUnverified(model, confinement)) verified = (true, false, false, null);
                    else
                    {
                        RecordEnvelope pin = model.ById[qualification.Item1!];
                        JsonElement channels = pin.Body.GetProperty("confinement");
                        verified = (false, HarnessConfinement.HasBlockedKeys(channels),
                            HarnessConfinement.HasBlockedLocalSigning(channels), pin.Reference.ToString());
                    }
                    qualifications.Add(qualification, verified);
                }
                unverified = verified.Unverified;
                // Admission records absent file reach only with confined commands or a shell-less tool set.
                keyCustody = verified.Keys && (verified.LocalSigning || Items(Child(exposure, "facts")).Any(fact =>
                    Text(fact, "kind") == "holds" && Text(fact, "name") == "same-user file reach" && Text(fact, "state") == "absent"
                    && Text(fact, "source") == verified.Source));
            }
            bool outside = run.Revisions.Any(revision => Items(Child(revision.Body, "signals")).Any(signal => Text(signal, "code") == "outside-read"));
            bool held = run.Revisions.Any(revision => Items(Child(revision.Body, "signals")).Any(signal => Text(signal, "code") == "private-read"));
            if (model.Manifest is { } manifest)
            {
                var directory = new RunDirectory(manifest.Estate, run.Id);
                outside |= ObservedMcpWrites.HasRead(directory);
                held |= ObservedMcpWrites.HasHeld(directory);
            }
            bool reads = unverified || outside || Counted(exposure, "reads");
            bool useMachineDevices = hasConfinement && reads && !keyCustody;
            JsonElement devices = Child(exposure, useMachineDevices ? "machineDevices" : "listedDevices");
            if (devices.ValueKind != JsonValueKind.Array) devices = Child(exposure, "listedDevices");
            HashSet<string> listed = Items(devices).Where(device => device.ValueKind == JsonValueKind.String)
                .Select(device => Identity(model, device.GetString()!)).ToHashSet(StringComparer.Ordinal);
            string? runDevice = Text(exposure, "runDevice");
            bool workerSettled = WorkerSettlement(model, run, run.Latest, listed, runDevice, supervisedExit);
            return new Interval(run, keyCustody && workerSettled ? run.Latest : null, listed, runDevice,
                exposure.ValueKind != JsonValueKind.Object || unverified && devices.ValueKind != JsonValueKind.Array,
                unverified || held || Counted(exposure, "holds"), reads, keyCustody);
        }).ToArray();

        ApplyReconciliations(model, intervals, observed, reportedPresence);
        return intervals;
    }

    private sealed record Closure(RecordEnvelope Record, Interval[] Runs);

    private static void ApplyReconciliations(EstateModel model, Interval[] intervals, Func<RecordEnvelope, long?> observed,
        Func<RecordEnvelope, string?>? reportedPresence)
    {
        if (reportedPresence is null || intervals.Length == 0) return;
        var listed = intervals.Where(interval => !interval.ConfinedCustody && (interval.Reads || interval.Legacy))
            .SelectMany(interval => interval.Devices.Select(device => (Device: device, Interval: interval)))
            .ToLookup(item => item.Device, item => item.Interval, StringComparer.Ordinal);

        var settlements = intervals.Where(interval => interval.OpenForReconciliation)
            .SelectMany(interval => interval.Run.Revisions.Where(revision => Terminal(revision)
                && Child(revision.Body, "observed").ValueKind == JsonValueKind.Object)
                .Select(revision => (Pin: revision.Reference.ToString(), Interval: interval)))
            .ToDictionary(entry => entry.Pin, entry => entry.Interval, StringComparer.Ordinal);

        IEnumerable<Closure> batches = model.OfType("observation").Where(record =>
            EstateModel.BodyString(record, "kind") == ObservationType.RunReconciliation
            && record is { Subject.Type: "estate", Supersedes: null } && model.Counts(record))
            .Select(record =>
            {
                JsonElement facts = Child(record.Body, "facts");
                Interval[] runs = Child(facts, "processesGone").ValueKind == JsonValueKind.True
                    ? [.. StringValues(Child(facts, "settlements")).Select(pin => settlements.GetValueOrDefault(pin)).OfType<Interval>()] : [];
                return new Closure(record, runs);
            });

        IEnumerable<Closure> individual = intervals.Where(interval => interval.Settlement is null)
            .SelectMany(interval => interval.Run.Revisions.Where(revision => Terminal(revision)
                && !string.IsNullOrWhiteSpace(EstateModel.BodyString(revision, "reconciliation")))
                .Select(revision => new Closure(revision, [interval])));

        var pending = batches.Concat(individual).Where(closure => closure.Runs.Length > 0
                && SignatureChecks.IsAuthentic(model, closure.Record)
                && SignedWithHumanPresence(model, closure.Record, reportedPresence))
            .OrderBy(closure => observed(closure.Record) ?? long.MaxValue)
            .ThenBy(closure => closure.Record.Id, StringComparer.Ordinal).ToList();

        // A closure can rely only on an already established earlier end, never on another pending claim.
        // Exact signed pins carry the causal order to readers without the signing machine's write stamps.
        bool changed;
        do
        {
            changed = false;
            foreach (Closure closure in pending)
            {
                if (closure.Runs.All(interval => interval.Settlement is not null)) continue;
                RecordEnvelope record = closure.Record;
                long? position = observed(record);
                if (record.Signatures.Any(signature => listed[Identity(model, signature.Device)].Any(PossiblyOpenHere)))
                    continue;
                foreach (Interval interval in closure.Runs)
                {
                    if (interval.Settlement is not null || record.By == interval.Run.Principal) continue;
                    interval.Settlement = record;
                    changed = true;
                }

                bool PossiblyOpenHere(Interval interval)
                {
                    RecordEnvelope intent = interval.Run.Intent;
                    RecordEnvelope? end = interval.Settlement;
                    return !Pins(intent, record) && (position is null || observed(intent) is not long start || start <= position)
                        && (end is null || end == record || !Pins(record, end)
                            && (position is null || observed(end) is not long stop || stop >= position));
                }
            }
        }
        while (changed);
    }

    private static IEnumerable<string> StringValues(JsonElement array) =>
        Items(array).Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!);

    private static bool WorkerSettlement(EstateModel model, AgentRuns.Run run, RecordEnvelope revision, HashSet<string> listed,
        string? runDevice, Func<RecordEnvelope, RecordReference?>? supervisedExit)
    {
        if (!Terminal(revision) || Child(revision.Body, "observed").ValueKind != JsonValueKind.Object
            || revision.By != run.Intent.By || revision.Signatures.Count == 0 || supervisedExit?.Invoke(revision) != run.Intent.Reference)
            return false;

        HashSet<string> signers = revision.Signatures.Select(signature => Identity(model, signature.Device)).ToHashSet(StringComparer.Ordinal);
        // A supervisor and the agent can share a principal. Only the intent's distinct, unlisted signing device can witness exit.
        return !signers.Overlaps(listed) && (runDevice is null || !signers.Contains(Identity(model, runDevice)))
            && signers.SetEquals(run.Intent.Signatures.Select(signature => Identity(model, signature.Device)))
            && SignatureChecks.IsAuthentic(model, revision);
    }

    private static bool Terminal(RecordEnvelope revision) =>
        EstateModel.BodyString(revision, "status") is "observed-success" or "known-failure" or "canceled";

    private readonly Dictionary<RecordEnvelope, long?> stamps = new();

    private long? Observed(RecordEnvelope record)
    {
        if (!stamps.TryGetValue(record, out long? stamp)) stamps.Add(record, stamp = observed(record));
        return stamp;
    }

    public IEnumerable<Origin> Of(RecordEnvelope record) => Of(record, includeAnsweredAsks: true);

    private IEnumerable<Origin> Of(RecordEnvelope record, bool includeAnsweredAsks)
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
        // An ordinary answer still disposes of the ask. Only a locally verified cut clears the
        // outside material the answer inherits from the ask.
        if (includeAnsweredAsks && record.Type == "decision"
            && Child(record.Body, "answers") is { ValueKind: JsonValueKind.Array } answers && answers.GetArrayLength() > 0
            && !CanCut(record))
            foreach (string id in EstateModel.AnswerIds(record).Distinct(StringComparer.Ordinal))
            {
                if (model.ById.GetValueOrDefault(id) is not { Type: "ask" } ask) continue;
                foreach (Origin origin in Of(ask).Where(origin => origin.Reads))
                {
                    Origin inherited = origin with { Source = ask.Reference + " via " + origin.Source };
                    if (counted.Add(new(inherited.Source, inherited.Holds, inherited.Reads, inherited.Unknown))) yield return inherited;
                }
            }
        foreach (Evidence evidence in WrittenEvidence?.Invoke(record) ?? [])
            if (counted.Add(evidence))
                yield return new(evidence.Source, evidence.Holds, evidence.Reads, evidence.Unknown,
                    intervals.FirstOrDefault(interval => interval.Run.Intent.Reference.ToString() == evidence.Source)?.Run);
    }

    // The model immediately before a local write tells which known runs are still open, without comparing clocks.
    internal IReadOnlyList<Evidence> AtWrite(RecordEnvelope record, RunMcpBinding? binding = null) =>
        AtWrite(record, record.Signatures.Select(signature => signature.Device), binding);

    internal IReadOnlyList<Evidence> AtWrite(RecordEnvelope record, IEnumerable<string> devices, RunMcpBinding? binding = null) =>
        AtWrite(record.By, devices, binding, record.Id);

    internal IReadOnlyList<Evidence> AtWrite(string author, IEnumerable<string> devices, RunMcpBinding? binding = null, string? recordId = null)
    {
        string[] signers = devices.Select(Identity).ToArray();
        var evidence = Listed(signers, interval => interval.Run.Id != recordId && interval.Settlement is null)
            .Select(origin => new Evidence(origin.Source, origin.Holds, origin.Reads, origin.Unknown)).ToList();
        if (IsAgent(author))
        {
            Interval? bound = binding is { } verified && verified.Principal == author && signers.Length > 0 && signers.All(signer => signer == verified.Device)
                ? intervals.FirstOrDefault(interval => interval.Run.Id == verified.Run && interval.RunDevice == verified.Device) : null;
            if (bound is null) evidence.Add(new("unbound agent " + author, true, true, true));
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
        if (IsUnlaunchedWrite?.Invoke(record) == true)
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

    private static bool Pins(RecordEnvelope record, RecordEnvelope earlier)
    {
        if (record.Subject == earlier.Reference || References(record.Body).Contains(earlier.Reference)) return true;
        return earlier.Type is "observation" or "operation"
            && ReconciliationPins(record).Contains(earlier.Reference.ToString(), StringComparer.Ordinal);
    }

    private static IEnumerable<string> ReconciliationPins(RecordEnvelope record)
    {
        if (record.Type == "observation" && EstateModel.BodyString(record, "kind") == ObservationType.RunReconciliation)
            return StringValues(Child(Child(record.Body, "facts"), "priorClosures"));
        if (record.Type != "operation" || EstateModel.BodyString(record, "action") != OperationType.AgentRun) return [];
        return record.Supersedes is null
            ? StringValues(Child(Child(Child(record.Body, "execution"), "exposure"), "priorReconciliations"))
            : StringValues(Child(record.Body, "reconciliationBasis"));
    }

    internal Func<RecordEnvelope, (string? Device, string? Hash)>? RenderedAtWrite { get; init; }

    internal Func<RecordEnvelope, WorkspaceHistory?, string?>? RenderCutHash { get; init; }

    public bool CanCut(RecordEnvelope record) => CanCut(record, null);

    internal bool CanCut(RecordEnvelope record, WorkspaceHistory? history, Func<RecordEnvelope, string?>? render = null) =>
        CutRendering.IsCut(record) && (record.Type != "decision" || EstateModel.BodyString(record, "decidedBy") == record.By)
        && EstateModel.BodyString(record, CutRendering.Field) is { } recorded
        && RenderedAtWrite?.Invoke(record) is { Device: string device, Hash: string rendered } && rendered == recorded
        && record.Signatures.Count == 1 && Identity(record.Signatures[0].Device) == device
        && CanEstablishHumanOrigin(record) && (render is null ? RenderCutHash?.Invoke(record, history) : render(record)) == recorded
        && (record.Type != "acceptance" || ReviewBasisStillCuts(record));

    private bool ReviewBasisStillCuts(RecordEnvelope acceptance)
    {
        foreach (string id in StringValues(Child(acceptance.Body, "basis")))
        {
            if (!model.ById.TryGetValue(id, out RecordEnvelope? review) || review.Type != "review") return false;
            if (EstateModel.BodyString(review, CutRendering.Field) is not null && (!model.IsCurrent(review) || !CanCut(review)))
                return false;
        }
        return true;
    }

    internal bool ObservedWithoutExposure(RecordEnvelope record) => Observed(record) is not null && !Of(record).Any();

    // Judge the signer independently of the material this cut would clear.
    internal bool CanEstablishHumanOrigin(RecordEnvelope record) =>
        Observed(record) is not null && !Of(record, includeAnsweredAsks: false).Any() && SignatureChecks.IsAuthentic(model, record)
        && SignedWithHumanPresence(model, record, reportedPresence);

    internal string? InstructionReviewProblem(RecordEnvelope review)
    {
        if (!RepositoryInstructionReview.HasRecordedPresence(model, review)) return null;

        string? missingReviewReceipt = Observed(review) is null ? InstructionReviewUpgrade.WaitingForReceiptMessage : null;
        AgentRuns.Run? run = Of(review).Select(origin => origin.Run).OfType<AgentRuns.Run>().FirstOrDefault();
        if (run is null) return missingReviewReceipt;
        Interval interval = intervals.First(candidate => candidate.Run.Id == run.Id);

        string reason;
        if (Child(Child(run.Intent.Body, "execution"), "exposure").ValueKind != JsonValueKind.Object)
            reason = $"Run {run.Id} predates 0.9.5. It did not record a device inventory, so it can affect every review signer.";
        else if (Observed(run.Intent) is null || (Terminal(run.Latest) && Observed(run.Latest) is null))
            reason = $"Run {run.Id} is missing local write receipts. This machine cannot establish that the review was signed outside the run's exposure interval.";
        else if (interval.OpenForReconciliation)
            reason = $"Run {run.Id} lists the review's signing device and remains open for exposure accounting.";
        else
            reason = $"Run {run.Id} affects the review's origin because the review was signed during its exposure interval.";

        string remedy = interval.OpenForReconciliation ? InstructionReviewReconciliationRemedy
            : "Record a new review of the named bytes outside the run's exposure interval.";
        return string.Join(" ", new[] { reason, remedy, missingReviewReceipt }.OfType<string>());
    }

    internal static bool SignedWithHumanPresence(EstateModel model, RecordEnvelope record, Func<RecordEnvelope, string?>? reportedPresence) =>
        reportedPresence is not null && SignatureChecks.SignedWithHumanPresence(model, record, reportedPresence);

    public RecordEnvelope? Cut(RecordEnvelope input)
    {
        if (!model.IsCurrent(input)) return null;
        var judgments = model.About(input.Id, "review").Where(review => EstateModel.BodyString(review, "outcome") == "pass"
                && !review.Body.TryGetProperty("range", out _) && !review.Body.TryGetProperty("files", out _))
            .Concat(model.About(input.Id, "acceptance"));
        if (input.Type == "ask")
            judgments = judgments.Concat(model.DecisionsAnswering([input.Id]).Where(decision =>
                decision.By == EstateModel.BodyString(input, "to") && decision.By == EstateModel.BodyString(decision, "decidedBy")));
        return judgments.FirstOrDefault(judgment => model.IsCurrent(judgment)
            && (judgment.Type == "decision" || judgment.Subject == input.Reference) && CanCut(judgment));
    }

    internal RecordEnvelope? CuttingAdoption(RecordReference possibility, RecordEnvelope order)
    {
        if (possibility.Type != "possibility" || order.Type != "work-order"
            || !model.ById.TryGetValue(possibility.Id, out RecordEnvelope? source) || source.Type != "possibility"
            || model.Latest(source) is not { Supersedes: string previous } adopted
            || possibility.Hash is not null && (previous != source.Id || possibility.Hash != source.ComputedHash))
            return null;

        JsonElement target = Child(adopted.Body, "adoptedAs");
        return Text(target, "type") == order.Type && Text(target, "id") == order.Id && Text(target, "hash") == order.ComputedHash
            && CanCut(adopted) ? adopted : null;
    }

    internal static bool Counted(JsonElement exposure, string kind) =>
        exposure.ValueKind != JsonValueKind.Object || Items(Child(exposure, "facts"))
            .Any(fact => Text(fact, "kind") == kind && Text(fact, "state") != "absent");
}
