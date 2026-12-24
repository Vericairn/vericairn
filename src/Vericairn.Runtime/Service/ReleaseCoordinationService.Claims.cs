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
            // Without the provider's facts, record format 3 still shows an earlier version. Before it, another computer's runtime looks the same.
            DispatchOrigin.EarlierVersion when status != "observed-success" && ReleasePin(target, "run") is null =>
                new("release.earlier-version", (facts is not null || current.Format >= 3 ? "Vericairn 0.9.6" : "Vericairn 0.9.6, or a runtime on another computer,")
                    + $" left release {version} {(status == "known-failure" ? "refused" : "without a build number")}. "
                    + "Vericairn 0.9.7 and later cannot submit this version again, because nothing here proves that no build was started. "
                    + "Next: use the next version number. Such a release can only be finished in 0.9.6, before the upgrade.", []),
            _ => null,
        };
    }

    /// <summary>Why no cancellation may be signed: it says that nothing was started, so it needs the journal's proof of that.</summary>
    private Problem? CancellationRefusal(EstateModel model, string version, string identity, RecordEnvelope current, string status, RecordEnvelope? stop)
    {
        string journalIdentity = JournalIdentity(identity);
        ReleaseClaimState state = dispatchJournal.State(journalIdentity, current);
        if (state == ReleaseClaimState.LaterStep)
            return new("release.claim", OlderRecords(version) + " " + RestoreNewest, []);
        if (stop is null)
            return state == ReleaseClaimState.NothingStarted ? null
                : EndedVersion(model, current, version, identity, EstateModel.BodyString(current, "provider") ?? "") ?? new("release.reconcile", "The runtime has no verified non-dispatch for the original operation. Observe its provider outcome and keep this version held if a run may have started.", []);

        // The write itself asks for the exact stop's proof (CountsEffectCancellation). An attempt that resumed a stop is no stop, so its claim
        // is judged here, and a claim that nothing settled gets its own answer.
        return status is "not-started" or "uncertain" or "known-failure" && dispatchJournal.HasOpenClaim(journalIdentity)
            ? new("release.reconcile", "A claim is unresolved. Observe and verify the original provider outcome before cancellation.", []) : null;
    }
}
