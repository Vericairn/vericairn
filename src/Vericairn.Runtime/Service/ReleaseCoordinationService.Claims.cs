// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Service;

// What the commands answer where the journal's rule on the claims of a version refuses them. The rule itself stands in ReleaseDispatchJournal.
internal sealed partial class ReleaseCoordinationService
{
    private static string OlderRecords(string version) =>
        $"These records are older than this computer's release journal, which holds a later step of release {version}. A build may have started.";

    private const string RestoreNewest = "Put the newest copy of the records back, then observe the release.";

    /// <summary>Why no cancellation may be signed: it says that nothing was started, so it needs the journal's proof of that.</summary>
    private Problem? CancellationRefusal(string version, string identity, RecordEnvelope current, string status, RecordEnvelope? stop)
    {
        string journalIdentity = JournalIdentity(identity);
        ReleaseClaimState state = dispatchJournal.State(journalIdentity, current);
        if (state == ReleaseClaimState.LaterStep)
            return new("release.claim", OlderRecords(version) + " " + RestoreNewest, []);
        if (stop is null)
            return state == ReleaseClaimState.NothingStarted ? null
                : new("release.reconcile", "The runtime has no verified non-dispatch for the original operation. Observe its provider outcome and keep this version held if a run may have started.", []);

        // The operator can also close a stop that this journal knows nothing of. A claim that nothing settled contradicts that.
        return status is "not-started" or "uncertain" or "known-failure" && dispatchJournal.HasOpenClaim(journalIdentity)
            ? new("release.reconcile", "A claim is unresolved. Observe and verify the original provider outcome before cancellation.", []) : null;
    }
}
