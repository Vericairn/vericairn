// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

internal sealed partial class ReleaseCoordinationService
{
    internal const string VerifiedNonDispatch = "verified-non-dispatch";
    internal const string PossibleDispatch = "possible-dispatch";

    private static readonly string[] RecoveryPins = ["version", "product", "run", "releaseProductHash", "releaseCommit", "releaseDestination",
        "priorReleaseIntent", "releaseStop", "releaseStopHash", "releaseApproval", "releaseApprovalHash"];

    private sealed record ResumeRelease(RecordEnvelope Stop, RecordEnvelope Approval);

    private static string? ReleasePin(JsonElement target, string name) => RunExposure.Text(target, name);

    internal static Dictionary<string, string> ReleaseSettings(JsonElement target) => target.EnumerateObject()
        .Where(property => property.Value.ValueKind == JsonValueKind.String && !RecoveryPins.Contains(property.Name, StringComparer.Ordinal)
            && !ReleaseMetadataKeys.Contains(property.Name, StringComparer.Ordinal))
        .ToDictionary(property => property.Name, property => property.Value.GetString()!, StringComparer.Ordinal);

    private static IEnumerable<RecordEnvelope> ReleaseIdentity(IEnumerable<RecordEnvelope> operations, string provider, string destination,
        string version, IReleaseProvider? implementation)
    {
        string identity = ReleaseFlow.Identity(provider, destination, version);
        return operations.Where(operation => EstateModel.BodyString(operation, "action") == ReleaseFlow.DispatchAction
            && (EstateModel.BodyString(operation, "identity") == identity
                || implementation is { Descriptor.Destination: { } key } && EstateModel.BodyString(operation, "provider") == provider
                && operation.Body.TryGetProperty("target", out JsonElement target) && ReleasePin(target, "version") == version
                && ReleasePin(target, "priorReleaseIntent") is null && ReleasePin(target, key) is { } pinned
                && implementation.CanonicalDestination(pinned) == implementation.CanonicalDestination(destination)));
    }

    private string JournalIdentity(string identity)
    {
        int providerEnd = identity.IndexOf(':', StringComparison.Ordinal);
        int versionStart = identity.LastIndexOf(":v", StringComparison.Ordinal);
        if (providerEnd < 0 || versionStart <= providerEnd || Providers.Release(identity[..providerEnd]) is not { } provider)
            return identity;
        string destination = provider.CanonicalDestination(identity[(providerEnd + 1)..versionStart]);
        return identity[..(providerEnd + 1)] + destination + identity[versionStart..];
    }

    internal Func<EffectAttemptEvidenceContext, EffectAttemptEvidence?>? AttemptEvidenceReader(string action, string provider) =>
        action == ReleaseFlow.DispatchAction && Providers.Release(provider) is not null ? ReadAttemptEvidence : null;

    private EffectAttemptEvidence? ReadAttemptEvidence(EffectAttemptEvidenceContext context)
    {
        RecordEnvelope attempt = context.Attempt;
        if (!OutwardExposure.IsStop(attempt)
            || EstateModel.BodyString(attempt, "provider") is not { } provider || Providers.Release(provider) is null
            || EstateModel.BodyString(attempt, "identity") is not { } identity)
            return null;

        RecordEnvelope? original = attempt;
        if (ReleasePin(attempt.Body.GetProperty("target"), "priorReleaseIntent") is { } prior)
        {
            if (!context.Model.ById.TryGetValue(prior, out original)
                || EstateModel.BodyString(original, "provider") != provider
                || EstateModel.BodyString(original, "identity") is not { } originalIdentity)
                return null;
            identity = originalIdentity;
        }
        string journalIdentity = JournalIdentity(identity);
        RecordEnvelope release = context.Model.Latest(original);
        if (dispatchJournal.HasOpenClaim(journalIdentity) || dispatchJournal.IsFenced(journalIdentity) || MayHaveStarted(release)
            || RecordedSince(context.Model, release, attempt).Start is not null)
            return new(attempt.Reference, EffectAttemptState.PossibleDispatch);
        return dispatchJournal.ProvesNeverDispatched(attempt, journalIdentity)
            ? new(attempt.Reference, EffectAttemptState.NeverDispatched) : null;
    }

    private static DispatchRequest DispatchFor(string destination, IReadOnlyDictionary<string, string> settings, string version, string? commit) =>
        new(destination, settings, new Dictionary<string, string>(StringComparer.Ordinal) { ["version"] = version }, commit);

    private static RecordWritten OperationPin(RecordEnvelope record) => new(record.ExpectedPath, record.Id, record.ComputedHash);

    private static RecordEnvelope? RecordedRecoveredRelease(EstateModel model, RecordEnvelope current, RecordEnvelope stopped)
    {
        if (EstateModel.BodyString(current, "status") != "observed-success" || !model.IsCurrent(current)
            || !model.Counts(current) || !SignatureChecks.IsAuthentic(model, current))
            return null;

        JsonElement target = stopped.Body.GetProperty("target");
        if (ReleasePin(target, "product") is not { } product || ReleasePin(target, "version") is not { } version
            || ReleasePin(target, "releaseCommit") is not { } commit)
            return null;

        // The exact signed observation supplies the provider identity even when another provider serves the same product and version.
        RecordEnvelope[] matching = [.. model.Current("release").Where(release =>
            release.Subject is { Type: "product" } subject && (subject.Id == product || subject.Id == ReleasePin(current.Body.GetProperty("target"), "product"))
            && EstateModel.BodyString(release, "version") == version && EstateModel.BodyString(release, "commit") == commit
            && model.Counts(release) && SignatureChecks.IsAuthentic(model, release)
            && ReleaseDestinationBinding.BuildEvidence(release) is [var pin] && ReleaseDestinationBinding.OperationOf(pin) == current.Id
            && ReleasePin(pin, "hash") == current.ComputedHash).Take(2)];
        return matching.Length == 1 ? matching[0] : null;
    }

    private ReleaseRecovery Recovery(EstateModel model, RecordEnvelope current, RecordEnvelope stopped, string identity, string? by)
    {
        RecordEnvelope? request = by is null ? null : stopRequest(model, stopped, by);
        bool consumed = ReleasePin(current.Body.GetProperty("target"), "releaseStop") == stopped.Id;
        string? status = EstateModel.BodyString(current, "status");
        // Every version counts as claimed while a claims file cannot be read. No provider can settle that.
        bool unreadable = dispatchJournal.Holder(JournalIdentity(identity)).Kind is ReleaseClaimHolderKind.UnreadableList or ReleaseClaimHolderKind.UnreadableJournal;
        SinceHeld since = RecordedSince(model, current, stopped);
        // A build reconciled at one destination has nothing more to record when the version's release is another destination's.
        string evidence = RecordedRecoveredRelease(model, current, stopped) is not null || ReleasedElsewhere(model, current) || since.Start is { Type: "release" } ? "settled"
            : since.Ended ? "canceled"
            : since.Start is not null ? PossibleDispatch
            : RetiredStop(model, current, stopped, identity) is not null ? VerifiedNonDispatch
            : EstateModel.BodyString(model.Latest(stopped), "status") == "canceled" && !consumed ? "canceled"
            : consumed && (RefusedResume(model, current, stopped) || StillHeld(model, current, stopped, identity)) ? VerifiedNonDispatch
            : consumed && status == "canceled" && !dispatchJournal.HasOpenClaim(JournalIdentity(identity)) ? "canceled"
            : unreadable && !consumed ? PossibleDispatch
            : consumed || dispatchJournal.HasOpenClaim(JournalIdentity(identity)) ? "claimed"
            : status is "dispatched" or "observed-success" or "uncertain" ? PossibleDispatch
            : dispatchJournal.CanResume(stopped, JournalIdentity(identity)) || ProvenBefore(model, current, stopped, identity) is not null ? VerifiedNonDispatch : PossibleDispatch;
        // A retired edition is neither submitted, resumed nor observed, so its stop offers none of them.
        JsonElement target = stopped.Body.GetProperty("target");
        bool retired = Retirement(model, ReleasePin(target, "product") ?? "", ReleasePin(target, "version") ?? "") is not null;
        string action = evidence switch
        {
            _ when retired => "none",
            "canceled" or "settled" => "none",
            VerifiedNonDispatch when request is not null && stopApproval(model, stopped, by) is not null => "resume",
            VerifiedNonDispatch when request is not null && !OperatorRequests.Closures(model, request).Any() => "review",
            VerifiedNonDispatch => "none",
            _ when unreadable => "none",
            // The attempt's own record says that nothing was started. The home that held the stop can go on, and there is nothing to reconcile.
            "claimed" when RefusedByLastCheck(current) && !dispatchJournal.Knows(stopped) => "none",
            _ => "reconcile",
        };
        return new(stopped.Id, request?.Id, evidence, action)
        {
            RequestHash = request?.ComputedHash,
        };
    }

    internal static EffectReviewReferences? ReviewReferences(RecordEnvelope operation)
    {
        JsonElement target = RunExposure.Child(operation.Body, "target");
        if (EstateModel.BodyString(operation, "action") != ReleaseFlow.DispatchAction
            || ReleasePin(target, "releaseProductHash") is not { } productHash) return null;
        var product = new RecordReference("product", ReleasePin(target, "product") ?? "", productHash);
        EffectReviewStoredFile[] evidence = [.. RunExposure.Items(RunExposure.Child(operation.Body, "evidence"))
            .Select(item => ReleasePin(item, "hash")).OfType<string>().Select(hash => new EffectReviewStoredFile("Release evidence at " + hash, hash))];
        return new([product], evidence);
    }

    internal HeldEffectProjection? StatusRecovery(EstateModel model, RecordEnvelope stopped)
    {
        if (EstateModel.BodyString(stopped, "action") != ReleaseFlow.DispatchAction
            || ReleasePin(RunExposure.Child(stopped.Body, "target"), "releaseProductHash") is null)
            return null;
        string? by = model.CurrentEstate is { } estate ? EstateModel.BodyString(estate, "operator") : null;
        if (by is null || !isRecoveryOperator(model, by, false)) return new(null);
        RecordEnvelope current = model.Latest(stopped);
        if (ReleasePin(stopped.Body.GetProperty("target"), "priorReleaseIntent") is { } prior
            && model.ById.TryGetValue(prior, out RecordEnvelope? original))
            current = model.Latest(original);
        string identity = EstateModel.BodyString(current, "identity")!;
        if (StoppedRelease(model, current, identity)?.Id != stopped.Id) return null;
        ReleaseRecovery recovery = Recovery(model, current, stopped, identity, by);
        if (recovery.Evidence is "canceled" or "settled") return new(null);
        EffectReviewStop? pack = Providers.EffectReview(stopped)?.DescribeStop(model, stopped, by);
        return recovery.NextAction switch
        {
            "resume" when pack?.Resume is { } command => new(recovery, EffectReviewText.Bounded(command), "command"),
            "reconcile" when pack?.Reconcile is { Length: > 0 } command => new(recovery, EffectReviewText.Bounded(command), "command"),
            "review" when pack?.ReviewProblem is { } problem => new(recovery, EffectReviewText.Bounded(problem), "guidance"),
            _ => new(recovery),
        };
    }

    private ReleaseResponse HeldRelease(EstateModel model, RecordEnvelope current, RecordEnvelope stopped, string identity,
        string by, Problem? reason = null, bool preview = false)
    {
        if (!isRecoveryOperator(model, by, false))
            return ReleaseProblem(identity, "held", "refused", "A release recovery decision is available to the addressed operator.");
        // An earlier version's stop has one answer. It is neither reviewed, resumed nor reconciled here.
        if (EndedVersion(model, current, ReleasePin(stopped.Body.GetProperty("target"), "version") ?? "", identity, EstateModel.BodyString(current, "provider") ?? "") is { } ended)
            return ReleaseProblem(identity, "held", ended);
        ReleaseRecovery view = Recovery(model, current, stopped, identity, by);
        if (view.Evidence is "claimed" or PossibleDispatch)
            reason ??= HeldElsewhere(model, ReleasePin(stopped.Body.GetProperty("target"), "version") ?? "", identity, by);
        if (preview && view.NextAction == "review" && view.Request is { } request && model.ById.TryGetValue(request, out RecordEnvelope? exactRequest))
        {
            (JsonElement? rendering, Problem? refusal) = renderRecovery(model, exactRequest, by);
            view = view with { Rendering = rendering };
            reason = refusal;
        }
        SinceHeld since = RecordedSince(model, current, stopped);
        string version = ReleasePin(stopped.Body.GetProperty("target"), "version") ?? "";
        string message = view.NextAction switch
        {
            "review" => "The release is held before dispatch. The operator can review and approve the exact request with presence.",
            "resume" => "The release is held before dispatch. Resume the exact stopped operation to run the current release checks and claim it.",
            _ when view.Evidence == "canceled" && since.End is { } end && (model.Chain(end)[0] != stopped.Id || EstateModel.BodyString(end, "status") != "canceled") =>
                EndOutcome(model, version, end, stopped),
            _ when since.Start is { } start && (view.Evidence == PossibleDispatch || start.Type == "release") => StartOutcome(version, start, stopped),
            "reconcile" when OutcomeUnknown(current, stopped) => UnknownOutcome(version, current, stopped),
            "reconcile" when WithoutARun(version, current) is { } unnamed => unnamed,
            "reconcile" => "The provider outcome needs reconciliation. Observe the original identity and exact draft. Dispatch remains held.",
            _ when view.Evidence == "claimed" && RefusedByLastCheck(current) => HeldInAnotherHome(version, stopped),
            _ when view.Evidence == VerifiedNonDispatch => "The release is held before dispatch. Its exact operator request is unavailable or closed without an applicable approval.",
            _ when view.Evidence == "settled" => "The stopped release has a reconciled provider outcome.",
            _ => "The stopped release was canceled. Its disposition supplies no dispatch authority. Next: " + (dispatchJournal.Knows(stopped) ? ""
                : "go on in the folder and Vericairn home that held it, if a later step is recorded there. Otherwise ")
                + NextNumber(version),
        };
        string code = reason?.Code ?? RunExposure.Text(RunExposure.Child(stopped.Body, "exposure"), "code") ?? "operation.exposure";
        return new(identity, "held", reason?.Message ?? message, preview && reason is null, Operation: OperationPin(stopped),
            Problem: preview && reason is null ? null : new(code, reason?.Message ?? message, reason?.Findings ?? [])) { Recovery = view };
    }

    private bool RefusedResume(EstateModel model, RecordEnvelope attempt, RecordEnvelope stopped)
    {
        return ResumedStop(attempt, stopped) && !RecordedSince(model, attempt, stopped).Over && EstateModel.BodyString(attempt, "identity") is { } identity
            && (EstateModel.BodyString(attempt, "status") != "canceled" || AwaitsNextHold(model, attempt))
            && dispatchJournal.State(JournalIdentity(identity), attempt) == ReleaseClaimState.NothingStarted;
    }

    /// <summary>
    /// Whether the stop still holds the release for one resumption. This journal proves that nothing was started, and the records say so
    /// too: nobody attempted the stop, the last check refused the attempt, or the runtime ended the approval and has not held the release
    /// again, and no person canceled or started the release since. A journal that was put back from an earlier moment holds the same proof,
    /// so the records have the last word.
    /// </summary>
    private bool StillHeld(EstateModel model, RecordEnvelope current, RecordEnvelope stopped, string identity)
    {
        if (!dispatchJournal.CanResume(stopped, JournalIdentity(identity)) || RecordedSince(model, current, stopped).Over) return false;
        RecordEnvelope latest = model.Latest(stopped);
        return latest.Id == stopped.Id && !ResumedStop(current, stopped)
            || (latest.Id == stopped.Id || latest.Id == current.Id) && ResumedStop(current, stopped)
                && (RefusedByLastCheck(current) || EndedByRuntime(model, current, stopped));
    }

    /// <summary>Whether the record of an attempt says itself that the last check refused it before the provider was called.</summary>
    private static bool RefusedByLastCheck(RecordEnvelope attempt) => SaysRefusedByLastCheck(attempt.Body);

    // A record by hand cannot say this: the words are refused at its writing.
    internal static bool SaysRefusedByLastCheck(JsonElement body) => PolicyRecords.Text(body, "status") == "known-failure"
        && PolicyRecords.Text(PolicyRecords.Property(body, "target"), "run") is null && PolicyRecords.Property(body, "observed") is { ValueKind: JsonValueKind.Object } observed
        && PolicyRecords.Text(observed, "reference") is null
        && PolicyRecords.Text(observed, "summary")?.StartsWith(ReleaseFlow.RefusedBeforeDispatch + NoProviderCalled.TrimEnd(), StringComparison.Ordinal) == true;

    /// <summary>Whether the records show an attempt to resume a stop of the release, and not that it was refused or ended before any dispatch.</summary>
    private static bool MayHaveStarted(RecordEnvelope current) => ReleasePin(current.Body.GetProperty("target"), "releaseStop") is not null
        && EstateModel.BodyString(current, "status") != "canceled" && !RefusedByLastCheck(current);

    /// <summary>Whether the records show an attempt to resume this stop, and neither its refusal nor its run. It counts as started.</summary>
    private static bool OutcomeUnknown(RecordEnvelope current, RecordEnvelope stopped) => ResumedStop(current, stopped) && MayHaveStarted(current)
        && EstateModel.BodyString(current, "status") is "not-started" or "uncertain" or "known-failure"
        && ReleasePin(current.Body.GetProperty("target"), "run") is null && ReleasePin(RunExposure.Child(current.Body, "observed"), "reference") is null;

    /// <summary>What the records say of a release since a stop was held.</summary>
    /// <param name="Start">A start that no attempt to resume the stop accounts for.</param>
    /// <param name="End">A cancellation that is not an attempt's, or the closing of the stop itself.</param>
    /// <param name="Run">The newest record that names a run, an attempt's included.</param>
    /// <param name="Ended">Whether the end is the last word: no start stands beside it.</param>
    private sealed record SinceHeld(RecordEnvelope? Start, RecordEnvelope? End, RecordEnvelope? Run, bool Ended)
    {
        /// <summary>Whether the approval of the stop counts no longer, whatever the journal holds.</summary>
        public bool Over => Start is not null || End is not null;
    }

    /// <summary>
    /// What the records say of the release that this stop does not account for. A stop accounts for the records that it came after, which
    /// its signed identity names, and for the attempts that name it. Every other record of the release speaks for itself, wherever it came
    /// from and whatever time or id it has: a home that was put back and then got the newest records, a second home and a clock that is
    /// behind all bring records that are older than the stop and that nobody knew of when it was held.
    /// </summary>
    /// <remarks>
    /// A run, a start or an intent without its outcome counts as started, whatever followed it, and so does a version that a release record
    /// calls published or withdrawn at this destination. A cancellation ends the release. A failure without a start says nothing new; written
    /// on the stop's own record it closes the stop.
    /// </remarks>
    private SinceHeld RecordedSince(EstateModel model, RecordEnvelope current, RecordEnvelope stopped)
    {
        IReadOnlyList<string> line = model.Chain(current);
        HashSet<string> before = CameAfter(model, stopped);
        // What became of an earlier stop of this release is settled by the one that followed it.
        HashSet<string> settled = [.. before.Select(id => NamedStop(model.ById[id].Body)?.Stop).OfType<string>()];
        List<RecordEnvelope> starts = [], ends = [], runs = [];
        foreach (RecordEnvelope record in OfTheVersion(model, current))
        {
            if (before.Contains(record.Id) || OutwardExposure.IsStop(record)) continue;
            string first = model.Chain(record)[0];
            bool names = ResumedStop(record, stopped), run = RunOf(record) is not null, ofTheStop = first == stopped.Id;
            if (run) runs.Add(record);
            // An attempt is a revision of the release's own record that names the stop. The current record says what became of it, where it follows it.
            if (names && line.Contains(record.Id, StringComparer.Ordinal)) continue;
            if (run || CountsAsAStart(record)) starts.Add(record);
            string? status = EstateModel.BodyString(record, "status");
            if (model.IsCurrent(record) && !NamesItAnew(model, record) && !settled.Contains(first) && (status == "canceled" || status == "known-failure" && ofTheStop && !names)) ends.Add(record);
        }

        JsonElement held = stopped.Body.GetProperty("target");
        if (starts.Count == 0 && runs.Count == 0 && RecordedHere(model, ReleasePin(held, "product") ?? "", ReleasePin(held, "version") ?? "", EstateModel.BodyString(stopped, "provider") ?? "",
            ReleasePin(held, "releaseDestination") ?? "") is { } release) starts.Add(release);
        RecordEnvelope? start = starts.LastOrDefault(record => RunOf(record) is not null) ?? starts.LastOrDefault(), end = ends.LastOrDefault();
        return new(start, end, runs.LastOrDefault(), end is not null && starts.TrueForAll(record => model.Chain(end).Contains(record.Id, StringComparer.Ordinal)));
    }

    /// <summary>
    /// A start of the version that the release's current record does not follow, for a release that is not held: from a clone, or from before
    /// this home was put back. The journal's proof stands on the current record and says nothing of it.
    /// </summary>
    private RecordEnvelope? StartBeside(EstateModel model, RecordEnvelope current)
    {
        IReadOnlyList<string> line = model.Chain(current);
        RecordEnvelope[] starts = [.. OfTheVersion(model, current).Where(record => !line.Contains(record.Id, StringComparer.Ordinal) && !OutwardExposure.IsStop(record)
            && (RunOf(record) is not null || CountsAsAStart(record)))];
        return starts.LastOrDefault(record => RunOf(record) is not null) ?? starts.LastOrDefault();
    }

    /// <summary>
    /// The records that a stop came after, as its identity names them: the release's record that was refused or canceled, and the ending of
    /// the stop before it. A stop that is the release's own first record came after none. One that an unfinished build of 0.9.7 held names
    /// only the release's first record, and accounts for no more.
    /// </summary>
    private static HashSet<string> CameAfter(EstateModel model, RecordEnvelope stopped)
    {
        var before = new HashSet<string>(StringComparer.Ordinal);
        var stops = new Queue<RecordEnvelope>([stopped]);
        while (stops.TryDequeue(out RecordEnvelope? stop))
        {
            string identity = EstateModel.BodyString(stop, "identity") ?? "";
            int named = identity.LastIndexOf(StopSeparator, StringComparison.Ordinal);
            if (named < 0 || ReleasePin(stop.Body.GetProperty("target"), "priorReleaseIntent") is null) continue;
            foreach (string id in identity[(named + StopSeparator.Length)..].Split(':'))
            {
                if (!model.ById.TryGetValue(id, out RecordEnvelope? record) || before.Contains(id)) continue;
                before.UnionWith(model.Chain(record));
                // A stop that ended there came after records of its own.
                if (model.ById[model.Chain(record)[0]] is var first && OutwardExposure.IsStop(first)) stops.Enqueue(first);
            }
        }

        return before;
    }

    /// <summary>
    /// Every record of this version at this provider and destination: of its release, of another one that was begun under the same identity,
    /// and of each stop that held one of them.
    /// </summary>
    private IEnumerable<RecordEnvelope> OfTheVersion(EstateModel model, RecordEnvelope current)
    {
        JsonElement target = current.Body.GetProperty("target");
        string provider = EstateModel.BodyString(current, "provider") ?? "", identity = EstateModel.BodyString(current, "identity") ?? "";
        RecordEnvelope[] operations = [.. model.OfType("operation").Where(record => EstateModel.BodyString(record, "action") == ReleaseFlow.DispatchAction)];
        HashSet<string> roots = [model.Chain(current)[0]];
        if (ReleaseDestinationBinding.FromOperation(current) is { } binding)
            roots.UnionWith(ReleaseIdentity(operations, provider, binding.Destination, ReleasePin(target, "version") ?? "", Providers.Release(provider)).Select(record => model.Chain(record)[0]));
        else roots.UnionWith(operations.Where(record => EstateModel.BodyString(record, "identity") == identity).Select(record => model.Chain(record)[0]));
        return operations.Where(record => model.Chain(record)[0] is var first && (roots.Contains(first)
            || ReleasePin(model.ById[first].Body.GetProperty("target"), "priorReleaseIntent") is { } prior && roots.Contains(prior)));
    }

    // A start on record, or an intent that can have become one.
    private static bool CountsAsAStart(RecordEnvelope record) =>
        EstateModel.BodyString(record, "status") is "not-started" or "dispatched" or "uncertain" or "observed-success" || MayHaveStarted(record);

    // Whether a record is the first of its line to name its stop. The runtime's own ending of an approval is.
    private static bool NamesItAnew(EstateModel model, RecordEnvelope record) => NamedStop(record.Body) is { } named
        && (record.Supersedes is not { } before || !model.ById.TryGetValue(before, out RecordEnvelope? earlier) || NamedStop(earlier.Body) != named);

    /// <summary>
    /// The release record that says that the version was published at this destination, or withdrawn after that, whoever wrote it. Another
    /// destination's leaves it open, and so does a candidate: a person can record one before its build.
    /// </summary>
    private RecordEnvelope? RecordedHere(EstateModel model, string product, string version, string provider, string destination) =>
        model.Current("release").FirstOrDefault(release => EstateModel.BodyString(release, "status") is "published" or "withdrawn"
            && EstateModel.BodyString(release, "version") == version && SameProduct(model, release.Subject?.Id, product)
            && Providers.Release(provider) is { } implementation
            && implementation.CanonicalDestination(EstateModel.BodyString(release, "repository") ?? "") == implementation.CanonicalDestination(destination)
            && ReleaseDestinationBinding.BuildEvidence(release).All(pin => ReleaseDestinationBinding.Resolve(model, pin) is not { } build || EstateModel.BodyString(build, "provider") == provider));

    /// <summary>The run that a record of the release names, as the provider's receipt or as what was observed.</summary>
    private static string? RunOf(RecordEnvelope record) =>
        ReleasePin(RunExposure.Child(record.Body, "target"), "run") ?? ReleasePin(RunExposure.Child(record.Body, "observed"), "reference");

    // The runtime's own ending of an approval names it where the record before did not. A person's cancellation names nothing of its own:
    // it only keeps what the canceled attempt named. One that names more is refused at its writing.
    private static bool EndedByRuntime(EstateModel model, RecordEnvelope ended, RecordEnvelope stopped) =>
        EstateModel.BodyString(ended, "status") == "canceled" && ResumedStop(ended, stopped)
        && ended.Supersedes is { } before && model.ById.TryGetValue(before, out RecordEnvelope? earlier) && !ResumedStop(earlier, stopped)
        && AwaitsNextHold(model, ended);

    // Whether a canceled attempt ended before the provider was called, by its own proof or by what only the runtime can have recorded. The proof
    // of its stop alone does not say so: this journal can be older than the attempt, and a person can have canceled one whose outcome nobody knows.
    private bool EndedBeforeTheCall(EstateModel model, RecordEnvelope canceled, RecordEnvelope stopped, string identity) =>
        dispatchJournal.State(JournalIdentity(identity), canceled) == ReleaseClaimState.NothingStarted || EndedByRuntime(model, canceled, stopped)
            || canceled.Supersedes is { } before && model.ById.TryGetValue(before, out RecordEnvelope? earlier) && RefusedByLastCheck(earlier);

    // The last check gives this reason to an attempt that it cancels. A person can write the same words, so they prove nothing by themselves.
    private static bool SaysNoProviderCalled(RecordEnvelope canceled) =>
        EstateModel.BodyString(canceled, "reconciliation")?.StartsWith(NoProviderCalled, StringComparison.Ordinal) == true;

    // Between the identity of a release and the ids of the records that its stop came after.
    private const string StopSeparator = ":exposure:";

    // The identity of a stop that follows such a cancellation ends with its id. Once there is one, whatever became of it, nothing goes on from here.
    private static bool AwaitsNextHold(EstateModel model, RecordEnvelope ended) => !model.OfType("operation").Any(record =>
        OutwardExposure.IsStop(record) && EstateModel.BodyString(record, "identity")?.EndsWith(":" + ended.Id, StringComparison.Ordinal) == true);

    // A refused resumption that entered no claim: the stop stays, and with it the approval of its exact subject.
    private ReleaseResponse StaysHeld(ReleaseResponse refusal, EstateModel model, RecordEnvelope current, RecordEnvelope stopped, string by)
    {
        bool sameProduct = ReleasePin(stopped.Body.GetProperty("target"), "product") is { } product
            && model.ById.TryGetValue(product, out RecordEnvelope? pinned) && model.Latest(pinned).Id == pinned.Id;
        return refusal with
        {
            Status = "held",
            Message = refusal.Message + $" Nothing was started. The approved stop {stopped.Id} stays held. Correct the cause, then resume the stop again: "
                + (sameProduct ? "the same approval still counts." : "the product was revised, so the release is then held for a fresh approval."),
            Recovery = Recovery(model, current, stopped, refusal.Identity, by),
        };
    }

    // A runtime ends an approval whose product or evidence changed on the stop's own line, where the release's intent is canceled already.
    // The stop that replaces it can still be missing.
    private static RecordEnvelope? Retired(EstateModel model, RecordEnvelope stopped) =>
        model.Latest(stopped) is { } latest && EndedByRuntime(model, latest, stopped) ? latest : null;

    /// <summary>The cancellation from which a retired stop is still to be replaced, where this journal proves that nothing was started.</summary>
    private RecordEnvelope? RetiredStop(EstateModel model, RecordEnvelope current, RecordEnvelope stopped, string identity) =>
        Retired(model, stopped) is { } retired && retired.Id != current.Id && !RecordedSince(model, current, stopped).Over
        && (dispatchJournal.CanResume(stopped, JournalIdentity(identity)) || dispatchJournal.State(JournalIdentity(identity), retired) == ReleaseClaimState.NothingStarted) ? retired : null;

    // A process can end after it signed the stop that goes on from a proven record, and before the proof was moved to it. Only this
    // journal's proof on that record shows this. A stop without one is another home's.
    private RecordEnvelope? ProvenBefore(EstateModel model, RecordEnvelope current, RecordEnvelope stopped, string identity)
    {
        if (stopped.Id == current.Id || ResumedStop(current, stopped) || dispatchJournal.Knows(stopped)) return null;
        // The proof stands on one of the records that the stop came after.
        return CameAfter(model, stopped).Select(id => model.ById[id]).FirstOrDefault(record =>
            dispatchJournal.State(JournalIdentity(identity), record) == ReleaseClaimState.NothingStarted);
    }

    private bool Incomplete(EstateModel model, RecordEnvelope current, RecordEnvelope stopped, string identity) => ProvenBefore(model, current, stopped, identity) is not null
        || !OperatorRequestType.StopRequestRoots(model, stopped).Any() && dispatchJournal.CanResume(stopped, JournalIdentity(identity)) && !RecordedSince(model, current, stopped).Over;

    // Completes such a stop: its proof, and the request that the operator approves. Caller holds the gate and the write lock.
    private void CompleteStop(EstateModel model, RecordEnvelope current, RecordEnvelope stopped, string identity)
    {
        if (ProvenBefore(model, current, stopped, identity) is { } proven)
            _ = dispatchJournal.TakeOver(JournalIdentity(identity), proven, stopped, hold: true);
        if (Incomplete(session.Load(), current, stopped, identity))
            _ = ensureOutwardExposureRequest(stopped, ReleasePin(stopped.Body.GetProperty("target"), "releaseDestination") ?? "");
    }

    private ReleaseResponse ResumeStoppedRelease(ReleaseObserveRequest request)
    {
        if (!Ulid.IsValid(request.Resume))
            return ReleaseProblem("release " + request.Version, "held", "release.resume", "Name the exact stopped release operation.");
        ReleaseSubmitRequest submission;
        ResumeRelease resume;
        lock (gate)
        {
            EstateModel model = session.Load();
            if (!isRecoveryOperator(model, request.By, true))
                return ReleaseProblem("release " + request.Version, "held", "refused", "Only the addressed human operator can resume a stopped release from the dispatching runtime.");
            RecordEnvelope? current = FindReleaseOperation(request).Operation;
            if (current is null && string.IsNullOrWhiteSpace(request.Product) && string.IsNullOrWhiteSpace(request.Repository)
                && string.IsNullOrWhiteSpace(request.Provider) && model.ById.TryGetValue(request.Resume!, out RecordEnvelope? named)
                && OutwardExposure.IsStop(named) && EstateModel.BodyString(named, "action") == ReleaseFlow.DispatchAction
                && ReleasePin(named.Body.GetProperty("target"), "version") == request.Version)
            {
                string original = ReleasePin(named.Body.GetProperty("target"), "priorReleaseIntent") ?? named.Id;
                if (model.ById.TryGetValue(original, out RecordEnvelope? operation)) current = model.Latest(operation);
            }
            if (current is null)
                return ReleaseProblem("release " + request.Version, "unknown", "not-found", "No release operation matches the selection.");
            string identity = EstateModel.BodyString(current, "identity")!;
            if (Retirement(model, ReleasePin(current.Body.GetProperty("target"), "product") ?? "", request.Version) is { } retired)
                return RetiredRelease(identity, request.Version, retired, current);
            if (StoppedRelease(model, current, identity) is not { } stopped || stopped.Id != request.Resume || !model.Counts(stopped))
                return ReleaseProblem(identity, "held", "release.resume", "The selected operation is not the current stop for this release.");
            if (Incomplete(model, current, stopped, identity))
            {
                using WorkingTreeLock.Hold? completion = session.WriteLock is null ? null : session.HoldWriteLock();
                CompleteStop(model, current, stopped, identity);
                model = session.Load();
            }
            if (!RefusedResume(model, current, stopped) && !StillHeld(model, current, stopped, identity) && RetiredStop(model, current, stopped, identity) is null)
                return HeldRelease(model, current, stopped, identity, request.By);
            RecordEnvelope? approved = stopApproval(model, stopped, request.By);
            if (approved is null)
                return HeldRelease(model, current, stopped, identity, request.By);
            JsonElement target = stopped.Body.GetProperty("target");
            if (ReleasePin(target, "releaseCommit") is not { } commit || ReleasePin(target, "releaseProductHash") is not { } productHash
                || ReleasePin(target, "product") is not { } product)
                return ReleaseProblem(identity, "held", "release.resume", "The exact prepared product and release commit are unavailable. Reconcile this release, then use release submit to prepare an intent if no run was dispatched.");
            if (Providers.Release(EstateModel.BodyString(stopped, "provider") ?? "") is IReleaseDispatchRecordFacts
                && string.IsNullOrWhiteSpace(ReleasePin(target, IReleaseDispatchRecordFacts.Authorities)))
                return ReleaseProblem(identity, "held", "release.resume", "This stop lacks the signed release address list. Reconcile this release, then use release submit to prepare an intent if no run was dispatched.");
            resume = new(stopped, approved);
            submission = new(product, request.Version, null, request.By, Provider: EstateModel.BodyString(stopped, "provider"),
                Settings: ReleaseSettings(target), Commit: commit, Expected: productHash)
            {
                ClientBuild = EstateService.Version,
                Line = ReleasePin(target, "releaseLine"),
                Channel = ReleasePin(target, "releaseChannel"),
                EndOfSupport = ReleasePin(target, "releaseEndOfSupport"),
                BackportOf = ReleasePin(target, "releaseBackport") is { } backport && ReleasePin(target, "releaseBackportHash") is { } hash
                    ? new(backport, hash) : null,
            };
        }

        var checkpoint = new System.Runtime.CompilerServices.StrongBox<TriggeredCheckpoint?>();
        ReleaseResponse result = Submit(submission, checkOnly: false, checkpoint, resume: resume);
        if (result.Recovery is null && dispatchJournal.HasOpenClaim(JournalIdentity(result.Identity)))
            result = result with
            {
                Recovery = new(resume.Stop.Id, resume.Approval.Subject?.Id, "claimed", "reconcile")
                {
                    RequestHash = resume.Approval.Subject?.Hash,
                },
            };
        // Admission can refuse the resumption before its intent is signed, with the same way on.
        if (result is { Recovery: null, Problem: { Code: "refused", Findings.Count: > 0 } })
        {
            lock (gate)
            {
                EstateModel model = session.Load();
                if (CurrentOperation(result.Identity) is { } current && StillHeld(model, current, resume.Stop, result.Identity))
                    result = StaysHeld(result, model, current, resume.Stop, request.By);
            }
        }
        return checkpoint.Value is null ? result : result with { Checkpoint = checkpoint.Value };
    }

    private Problem? CheckReleaseApproval(EstateModel model, ResumeRelease resume, string by, JsonObject prepared,
        RecordEnvelope effect, ProviderDescriptor provider, string destination, string? commit, IReleaseAdmissionCheck? releaseCheck)
    {
        if (!isRecoveryOperator(model, by, true) || stopApproval(model, resume.Stop, by)?.Reference != resume.Approval.Reference)
            return new("release.approval", "The exact current operator approval is required at dispatch.", []);

        var intent = prepared.DeepClone().AsObject();
        intent.Remove("exposure");
        if (SetReleaseExposure(model, by, intent, effect.Reference, null, provider, destination, commit, releaseCheck) is { Code: "release.source-unavailable" } unavailable)
            return unavailable;
        if (intent["exposure"] is not JsonObject exposure)
            return new("release.exposure", "The runtime could not verify the acting device's exposure.", []);

        bool readsAsActor = exposure["facts"]!.AsArray().OfType<JsonNode>().Any(fact =>
            fact["kind"]?.GetValue<string>() == "reads" && fact["state"]?.GetValue<string>() != "absent"
            && (fact["name"]?.GetValue<string>() is "effect origin" or "unlaunched session"));
        return readsAsActor || EstateService.WidenedOutwardExposure(resume.Stop, intent, retainEarlierFacts: false)
            ? new("release.exposure", "The release's exposure changed after review or the acting device has outside reads. Reconcile the held release and obtain a fresh rendered judgment.", [])
            : null;
    }

    private static bool SameReleasePins(JsonObject intent, RecordEnvelope stopped)
    {
        JsonObject target = JsonNode.Parse(stopped.Body.GetProperty("target").GetRawText())!.AsObject();
        target.Remove("priorReleaseIntent");
        return EstateModel.BodyString(stopped, "provider") == intent["provider"]?.GetValue<string>()
            && JsonNode.DeepEquals(target, intent["target"]);
    }

    private static void BindReleaseApproval(JsonObject claim, ResumeRelease resume)
    {
        JsonNode target = claim["target"]!;
        target["releaseStop"] = resume.Stop.Id;
        target["releaseStopHash"] = resume.Stop.ComputedHash;
        target["releaseApproval"] = resume.Approval.Id;
        target["releaseApprovalHash"] = resume.Approval.ComputedHash;
    }

    // An inferred run on a reconciliation revision cannot stand in for the provider's own receipt.
    private static string? RecordedDispatchRun(EstateModel model, RecordEnvelope current, string runId)
    {
        foreach (string id in model.Chain(current).Reverse())
        {
            RecordEnvelope revision = model.ById[id];
            if (ReleasePin(RunExposure.Child(revision.Body, "target"), "run") != runId)
                break;
            if (EstateModel.BodyString(revision, "status") == "dispatched" && SignatureChecks.IsAuthentic(model, revision))
                return runId;
        }

        return null;
    }

    private static bool ExactRecoveredDraft(IReleaseProvider provider, DispatchRequest request, ReleaseDispatchObservation proof) =>
        (proof.Run.HeadSha == request.ExpectedCommit || request.UseLegacyReceiptCommit
            && provider is IReleaseDispatchRecordFacts facts && facts.ValidCommit(proof.Run.HeadSha))
        && proof.Draft.TargetCommit == proof.Run.HeadSha
        && proof.Run.Status == "completed" && proof.Run.Conclusion == "success"
        && proof.Draft.Draft && proof.Draft.Tag == ReleaseFlow.Tag(request.Inputs["version"])
        && proof.Draft.ChecksumNames is { Count: > 0 };
}
