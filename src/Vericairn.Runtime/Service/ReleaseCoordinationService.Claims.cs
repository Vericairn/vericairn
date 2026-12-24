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

    // How every version since 0.8.0 begins the reason of an intent that its last check canceled before the provider was called.
    private const string NoProviderCalled = "Admission changed before dispatch; no provider was called. ";

    // Every release submit signs the basis of its admission in the version's first record, and has since 0.8.0.
    private const string AdmissionBasis = "Release admission basis ";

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
        if (!RunExposure.Items(RunExposure.Child(first.Body, "evidence")).Any(item => ContentHash.IsValid(ReleasePin(item, "hash"))
            && ReleasePin(item, "summary")?.StartsWith(AdmissionBasis, StringComparison.Ordinal) == true)) return DispatchOrigin.ByHand;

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
    private Problem? CancellationRefusal(EstateModel model, string version, string identity, RecordEnvelope current, string status, RecordEnvelope? stop)
    {
        string journalIdentity = JournalIdentity(identity);
        ReleaseClaimState state = dispatchJournal.State(journalIdentity, current);
        if (state == ReleaseClaimState.NothingStarted) return null;
        if (state == ReleaseClaimState.LaterStep)
            return new("release.claim", OlderRecords(version) + " " + RestoreNewest, []);
        if (stop is null)
            return EndedVersion(model, current, version, identity, EstateModel.BodyString(current, "provider") ?? "") ?? new("release.reconcile", "The runtime has no verified non-dispatch for the original operation. Observe its provider outcome and keep this version held if a run may have started.", []);

        // The caller names a status that no cancellation follows.
        bool resumed = ResumedStop(current, stop);
        if (status is not ("not-started" or "uncertain" or "known-failure") || resumed && dispatchJournal.CanResume(stop, journalIdentity)) return null;
        if (dispatchJournal.HasOpenClaim(journalIdentity) || dispatchJournal.IsFenced(journalIdentity))
            return new("release.reconcile", "A claim is unresolved. Observe and verify the original provider outcome before cancellation.", []);
        return new("release.claim", dispatchJournal.Knows(stop) ? OlderRecords(version) + " " + RestoreNewest : resumed
            ? $"Operation {current.Id} claimed release {version} for the approved stop {stop.Id}. The release journal of this folder has no entry of that claim, so nothing here proves that no build was started, and nothing was canceled. "
                + "Next: settle the release in the folder and Vericairn home that resumed it, or observe it here to record its build."
            : $"Stop {stop.Id} holds release {version}. The release journal of this folder has no entry of that stop, so nothing here proves that no build was started, and nothing was canceled. "
                + "Next: cancel or resume the release in the folder and Vericairn home that held it.", []);
    }

    /// <summary>Whether a revision of the release was written to claim this exact stop.</summary>
    private static bool ResumedStop(RecordEnvelope current, RecordEnvelope stop)
    {
        JsonElement target = PolicyRecords.Property(current.Body, "target");
        return ReleasePin(target, "releaseStop") == stop.Id && ReleasePin(target, "releaseStopHash") == stop.ComputedHash;
    }
}
