// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

// What the commands answer where the journal's rule on the claims of a version refuses them. The rule itself stands in ReleaseDispatchJournal.
internal sealed partial class ReleaseCoordinationService
{
    private static string OlderRecords(string version) =>
        $"These records are older than this computer's release journal, which holds a later step of release {version}. A build may have started.";

    private const string RestoreNewest = "Put the newest copy of the records back, then observe the release.";

    /// <summary>
    /// What holds a version here beside this folder's own claims: another folder of the estate, or a file that cannot be read. The version
    /// stays held in each case, and the answer says how to go on. Only the operator's own screen shows the path.
    /// </summary>
    private Problem? HeldElsewhere(EstateModel model, string version, string identity, string by)
    {
        ReleaseClaimHolder holder = dispatchJournal.Holder(JournalIdentity(identity));
        string at = holder.Path is { } path && isRecoveryOperator(model, by, false) ? ": " + path : "";
        string? message = holder.Kind switch
        {
            ReleaseClaimHolderKind.AnotherFolder => $"Release {version} belongs to another folder of this estate on this computer{at}. Its submission there may have started a build, "
                + "so this folder submits, resumes and cancels nothing of it. Next: go on with the release in that folder, or observe it here to record its build.",
            ReleaseClaimHolderKind.MissingFolder => $"Release {version} belongs to another folder of this estate on this computer{at}. The estate is no longer there. Its submission may have "
                + "started a build, so the version stays held. Next: if the folder was moved or its disk is not connected, put it back and go on there. If it is gone, bring the newest records of the "
                + "estate into this folder and observe the release, which records its build when there is one. If there is none, this version cannot be submitted again, because nothing can "
                + $"prove any more that no build was started: use the next version number{NextVersion(version)}.",
            ReleaseClaimHolderKind.UnreadableList => Unreadable("The list of release claims that the folders of this estate share in this Vericairn home", "which folder submitted a version"),
            ReleaseClaimHolderKind.UnreadableJournal => Unreadable("The release journal of this folder in its Vericairn home", "what was submitted from here"),
            _ => null,
        };
        return message is null ? null : new("release.claim", message, []);

        string Unreadable(string file, string says) => $"{file} cannot be read{at}. It says {says}, so every version stays held until it can be read. Next: end other Vericairn commands and try "
            + "again. If that does not help, let the file belong to your account alone, readable and writable by nobody else. Do not delete the file, and do not put an older one in its place: a "
            + "release that has a build could then be started again. A backup is as dangerous as deleting the file, unless it was made after the last submission, resumption and cancellation of "
            + "every release of this estate. Without such a backup, leave the file as it is and submit the next version number from another Vericairn home that has the newest records."
            + (at.Length == 0 ? " The operator's own command names the file." : "");
    }

    // The number after this one, as an example: the operator chooses it.
    internal static string NextVersion(string version)
    {
        int last = version.LastIndexOfAny(['.', '-']) + 1;
        return last > 0 && !version.Contains('+', StringComparison.Ordinal) && long.TryParse(version.AsSpan(last), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long number) && number < long.MaxValue
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $", for example {version[..last]}{number + 1}") : "";
    }

    // Another home or folder refused or canceled the attempt that these records show. Only its journal can let the release go on.
    private const string UnknownAttempt = "The release journal of this folder has no entry of the last attempt, so nothing here proves that no build was started. "
        + "Next: submit the release again in the folder and Vericairn home that made the attempt. If that was here, use the next version number.";

    // How every version since 0.8.0 begins the reason of an intent that its last check canceled before the provider was called.
    internal const string NoProviderCalled = "Admission changed before dispatch; no provider was called. ";

    // Every release submit signs the basis of its admission in the version's first record, and has since 0.8.0.
    private const string AdmissionBasis = "Release admission basis ";

    internal static bool CarriesAdmissionBasis(JsonElement body) => RunExposure.Items(RunExposure.Child(body, "evidence")).Any(item =>
        ContentHash.IsValid(ReleasePin(item, "hash")) && ReleasePin(item, "summary")?.StartsWith(AdmissionBasis, StringComparison.Ordinal) == true);

    private enum DispatchOrigin
    {
        /// <summary>A submission of 0.9.7 or later, by its journal entry or its signed pins.</summary>
        Current,

        /// <summary>A submission of an earlier version, which signed neither the commit nor the addresses.</summary>
        EarlierVersion,

        /// <summary>A record written by hand, which no release submit prepared.</summary>
        ByHand,
    }

    /// <summary>Who began a version, by what its first record signs. What the journal knows of it is this runtime's own.</summary>
    private DispatchOrigin Origin(EstateModel model, RecordEnvelope current, string identity)
    {
        RecordEnvelope first = model.ById[model.Chain(current)[0]];
        if (dispatchJournal.State(JournalIdentity(identity), current) != ReleaseClaimState.Unclaimed) return DispatchOrigin.Current;
        if (!CarriesAdmissionBasis(first.Body)) return DispatchOrigin.ByHand;

        JsonElement target = PolicyRecords.Property(first.Body, "target");
        return new[] { IReleaseDispatchRecordFacts.Commit, IReleaseDispatchRecordFacts.Authorities, "releaseProductHash", "releaseDestination" }
            .Any(pin => PolicyRecords.Property(target, pin).ValueKind != JsonValueKind.Undefined) ? DispatchOrigin.Current : DispatchOrigin.EarlierVersion;
    }

    /// <summary>
    /// Why a version cannot go on here at all: an earlier version left it without a build to observe, or it was recorded by hand without
    /// the facts its provider needs. Null when it can. Neither answer asks to reconcile a version that may never have started.
    /// </summary>
    private Problem? EndedVersion(EstateModel model, RecordEnvelope current, string version, string identity, string provider)
    {
        var facts = Providers.Release(provider) as IReleaseDispatchRecordFacts;
        string? status = EstateModel.BodyString(current, "status");
        JsonElement target = PolicyRecords.Property(current.Body, "target");
        return Origin(model, current, identity) switch
        {
            DispatchOrigin.ByHand when facts is not null && !(facts.ValidCommit(ReleasePin(target, IReleaseDispatchRecordFacts.Commit))
                && facts.ValidAuthorities(ReleasePin(target, IReleaseDispatchRecordFacts.Authorities))) => new("release.dispatch-facts",
                $"Release {version} was recorded by hand, without the signed {IReleaseDispatchRecordFacts.Commit} and {IReleaseDispatchRecordFacts.Authorities} that '{provider}' needs, "
                + "so this provider neither submits nor observes it. Next: record the outcome by hand in the same operation, or use the next version number.", []),
            DispatchOrigin.EarlierVersion when status != "observed-success" && ReleasePin(target, "run") is null =>
                new("release.earlier-version", EarlierVersionLeft(model, current, version, identity, named: facts is not null || current.Format >= 3), []),
            _ => null,
        };
    }

    /// <summary>
    /// What 0.9.6 left of a version, and what follows here. A release that it held for review and never sent is told apart from one that
    /// it may have sent. It submits neither a held release again nor one of these after the upgrade.
    /// </summary>
    private static string EarlierVersionLeft(EstateModel model, RecordEnvelope current, string version, string identity, bool named)
    {
        const string next = "Next: use the next version number.";
        bool held = StoppedRelease(model, current, identity) is not null;
        RecordEnvelope[] revisions = [.. model.Chain(current).Select(id => model.ById[id])];
        // The release itself is the stop, or its one intent was canceled when the last check before the provider call held it.
        if (held && (OutwardExposure.IsStop(revisions[0]) || revisions is [_, { } settled] && EstateModel.BodyString(settled, "status") == "canceled"
            && EstateModel.BodyString(settled, "reconciliation")?.StartsWith(NoProviderCalled, StringComparison.Ordinal) == true))
            return $"Vericairn 0.9.6 held release {version} for review and sent nothing. Vericairn 0.9.7 and later cannot submit this version. {next}";

        // Without the provider's facts, record format 3 still shows an earlier version. Before it, another computer's runtime looks the same.
        return (named ? "Vericairn 0.9.6" : "Vericairn 0.9.6, or a runtime on another computer,")
            + $" left release {version} {(EstateModel.BodyString(current, "status") == "known-failure" ? "refused" : "without a build number")}{(held ? " and held its next submission for review" : "")}. "
            + $"Vericairn 0.9.7 and later cannot submit this version again, because nothing here proves that no build was started. {next}"
            + (held ? "" : " Such a release can only be finished in 0.9.6, before the upgrade.");
    }

    /// <summary>
    /// Why no cancellation may be signed. It says that nothing was started, so it needs this journal's own proof of that: the record's,
    /// or that of the stop which the record was about to claim. A journal that knows nothing of the release proves nothing.
    /// </summary>
    private Problem? CancellationRefusal(EstateModel model, string version, string identity, RecordEnvelope current, string status, RecordEnvelope? stop, string by)
    {
        // A record that names a run, or a person's own start, outweighs every journal: this one can be older than that build.
        SinceHeld? since = stop is null ? null : RecordedSince(model, model.Chain(current)[0] == stop.Id ? ReleaseRecord(model, stop) : current, stop);
        if ((since?.Start ?? since?.Run) is { } start)
            return new("release.reconcile", since!.Ended ? EndOutcome(model, version, since.End!, stop!) : StartOutcome(version, start, stop!), []);
        if (stop is null && StartBeside(model, current) is { } beside) return new("release.reconcile", StartedBeside(version, beside, current), []);
        if (stop is null && status is "not-started" or "uncertain" or "known-failure" && ReleaseDestinationBinding.FromOperation(current) is { } binding
            && RecordedHere(model, binding.Product, version, binding.Provider, binding.Destination) is { } release)
            return new("release.identity", BuiltAlready(version, release), []);
        string journalIdentity = JournalIdentity(identity);
        ReleaseClaimState state = dispatchJournal.State(journalIdentity, current);
        if (state == ReleaseClaimState.NothingStarted) return null;
        if (since?.End is { } end && status != "canceled" && model.Latest(stop!).Id != stop!.Id) return new("release.reconcile", EndOutcome(model, version, end, stop), []);
        if (HeldElsewhere(model, version, identity, by) is { } elsewhere) return elsewhere;
        if (state == ReleaseClaimState.LaterStep)
            return new("release.claim", OlderRecords(version) + " " + RestoreNewest, []);
        if (stop is null)
            return EndedVersion(model, current, version, identity, EstateModel.BodyString(current, "provider") ?? "") ?? new("release.reconcile", WithoutARun(version, current)
                ?? "The runtime has no verified non-dispatch for the original operation. Observe its provider outcome and keep this version held if a run may have started.", []);

        // The caller names a status that no cancellation follows.
        bool resumed = ResumedStop(current, stop);
        if (status is not ("not-started" or "uncertain" or "known-failure")) return null;
        bool unresolved = dispatchJournal.HasOpenClaim(journalIdentity) || dispatchJournal.IsFenced(journalIdentity), held = dispatchJournal.CanResume(stop, journalIdentity);
        // The stop's proof counts for an attempt only where the attempt's own record says that nothing was started.
        if (OutcomeUnknown(current, stop) && (unresolved || held)) return new("release.reconcile", UnknownOutcome(version, current, stop), []);
        if (resumed && held) return null;
        if (unresolved)
            return new("release.reconcile", "A claim is unresolved. Observe and verify the original provider outcome before cancellation.", []);
        return new("release.claim", dispatchJournal.Knows(stop) ? OlderRecords(version) + " " + RestoreNewest : resumed && !RefusedByLastCheck(current)
            ? $"Operation {current.Id} claimed release {version} for the approved stop {stop.Id}. The release journal of this folder has no entry of that claim, so nothing here proves that no build was started, and nothing was canceled. "
                + "Next: settle the release in the folder and Vericairn home that resumed it" + (NeedsItsRun(stop) ? $". If that was here, {LookForTheRun(version, ReleasePin(stop.Body.GetProperty("target"), "releaseCommit"))}"
                    : $", or observe it here to record its build. If that was here and there is no build, {NextNumber(version)}")
            : HeldInAnotherHome(version, stop, " and nothing was canceled"), []);
    }

    private static string HeldInAnotherHome(string version, RecordEnvelope stop, string outcome = " and the release does not go on here") =>
        $"Stop {stop.Id} holds release {version}. The release journal of this folder has no entry of that stop, so nothing here proves that no build was started,{outcome}. "
            + $"Next: cancel or resume the release in the folder and Vericairn home that held it. If that was here, {NextNumber(version)}";

    // The records show that the approved stop was to be resumed, and not what followed. This home's journal can be older than that.
    private string UnknownOutcome(string version, RecordEnvelope attempt, RecordEnvelope stop) =>
        $"Operation {attempt.Id} was to resume release {version} from the approved stop {stop.Id}, and its outcome is not known. {CountsAsStarted}, so the release is neither resumed nor canceled. "
            + "Next: " + FindTheBuild(version, stop);

    private string FindTheBuild(string version, RecordEnvelope stop) => NeedsItsRun(stop) ? LookForTheRun(version, ReleasePin(stop.Body.GetProperty("target"), "releaseCommit"))
        : $"observe the release, which records its build when there is one. {NoBuildFound(version)}";

    // A record says that a build was started: the attempt's own, or one that the stop does not account for.
    private string StartOutcome(string version, RecordEnvelope start, RecordEnvelope stop)
    {
        if (start.Type == "release") return BuiltAlready(version, start);
        string? run = RunOf(start);
        bool attempt = ResumedStop(start, stop);
        if (attempt && run is null) return UnknownOutcome(version, start, stop);
        return (attempt ? $"Operation {start.Id} resumed release {version} from the approved stop {stop.Id} and names run {run}. A build was started"
                : $"Operation {start.Id} records a start of release {version} apart from its stop {stop.Id}, and names {(run is null ? "no run" : "run " + run)}. It counts as started")
            + ", so the release is neither resumed nor canceled. Next: "
            + (run is null ? FindTheBuild(version, stop) : $"observe the release, which records the build of that run when the provider proves it. If the run failed, {NextNumber(version)}");
    }

    // A start that the release's current record does not follow: from a clone, or from before this home was put back.
    private static string StartedBeside(string version, RecordEnvelope start, RecordEnvelope current) =>
        $"Operation {start.Id} records a start of release {version}, and its current record {current.Id} does not follow it. {(RunOf(start) is { } run ? $"It names run {run}" : CountsAsStarted)}, "
            + $"so the release is neither submitted again nor canceled. Next: look at the provider for that build. {NoBuildFound(version)}";

    // A person can record a version that they built and published themselves without its operation. It has its one build all the same.
    private static string BuiltAlready(string version, RecordEnvelope release) =>
        $"Release {release.Id} records this version as {EstateModel.BodyString(release, "status")} at this destination, so it was built already. A version has one build. Next: {NextNumber(version)}";

    // A person ended the release, or closed its stop, by a record of their own.
    private static string EndOutcome(EstateModel model, string version, RecordEnvelope end, RecordEnvelope stop) =>
        (EstateModel.BodyString(end, "status") != "canceled" ? $"Operation {end.Id} closed stop {stop.Id} of release {version} as failed"
            : model.Chain(end)[0] == stop.Id ? $"Operation {end.Id} canceled stop {stop.Id} of release {version}"
            : $"Operation {end.Id} canceled release {version} apart from its stop {stop.Id}")
        + $", so the stop is not resumed. Next: {NextNumber(version)}";

    /// <summary>The release's own current record, for a stop that can have a line of its own.</summary>
    private static RecordEnvelope ReleaseRecord(EstateModel model, RecordEnvelope stop) => model.Latest(
        ReleasePin(stop.Body.GetProperty("target"), "priorReleaseIntent") is { } prior && model.ById.TryGetValue(prior, out RecordEnvelope? original) ? original : stop);

    // What follows a submission whose answer named no run, where no observation can record the build. Null where one can.
    private string? WithoutARun(string version, RecordEnvelope current) => RunOf(current) is not null || !NeedsItsRun(current) ? null
        : $"What became of operation {current.Id} is not known here. {CountsAsStarted}, so the release is neither submitted again nor canceled. Next: "
            + LookForTheRun(version, ReleasePin(current.Body.GetProperty("target"), "releaseCommit"));

    /// <summary>
    /// Whether the release's provider proves a build by the run that its answer named, and by nothing else. When that answer was lost, no
    /// observation can record the build. The provider says so without a request.
    /// </summary>
    private bool NeedsItsRun(RecordEnvelope operation)
    {
        JsonElement target = operation.Body.GetProperty("target");
        if (Providers.Release(EstateModel.BodyString(operation, "provider") ?? "") is not IReleaseDispatchProof proof) return false;
        try
        {
            return proof.ObserveReceiptProof(DispatchFor(ReleasePin(target, "releaseDestination") ?? "", ReleaseSettings(target), ReleasePin(target, "version") ?? "",
                ReleasePin(target, "releaseCommit")), null) is not null;
        }
        catch (ProviderRefusedException) { return false; }
    }

    private static string LookForTheRun(string version, string? commit) =>
        $"look at the provider for a run of {(commit is { Length: >= 12 } ? "commit " + commit[..12] : "the submitted commit")}. If there is one, finish the release by hand as Vericairn's guide describes under "
            + $"\"When checked observation cannot finish a release\". {NoBuildFound(version)}";

    // An observation that cannot be made without the run, which no answer named.
    private string WithoutItsRun(string version, string identity, RecordEnvelope current, string? commit) =>
        dispatchJournal.State(JournalIdentity(identity), current) == ReleaseClaimState.NothingStarted
            ? "The release journal of this folder proves that nothing was started. Next: use release observe --cancel <reason>, then submit the release again."
            : $"{CountsAsStarted}. Next: {LookForTheRun(version, commit)}";

    private const string CountsAsStarted = "Nothing here proves that no build was started";

    private static string NoBuildFound(string version) => "If there is none, " + NextNumber(version);

    private static string NextNumber(string version) => $"use the next version number{NextVersion(version)}.";

    /// <summary>Whether a revision of the release was written to claim this exact stop.</summary>
    private static bool ResumedStop(RecordEnvelope current, RecordEnvelope stop) => NamedStop(current.Body) == (stop.Id, stop.ComputedHash);

    /// <summary>The stop that a record of the release names, by its id and hash. The records tell by it who attempted the stop, and who ended its approval.</summary>
    internal static (string Stop, string Hash)? NamedStop(JsonElement body)
    {
        JsonElement target = PolicyRecords.Property(body, "target");
        return ReleasePin(target, "releaseStop") is { } stop && ReleasePin(target, "releaseStopHash") is { } hash ? (stop, hash) : null;
    }
}
