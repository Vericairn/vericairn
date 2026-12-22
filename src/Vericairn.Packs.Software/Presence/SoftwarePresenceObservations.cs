// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Records.Signing;

internal static partial class PresenceSessionProtocol
{
    internal const string CheckedPushStatusObservation = "push-status";
    internal const string CheckedPushStatusObservedAction = "change-push";
    internal const string CheckedPushStatusLabel = "the checked-push status on the exact head";

    internal const string TargetHistoryObservation = "target-history";
    internal const string TargetHistoryLabel = "the target branch's first-parent history";

    // The helper's generated table carries this release's kind and action pairs.
    static partial void RegisterPackObservations(Dictionary<string, PresenceObservationBinding> bindings)
    {
        bindings.Add(CheckedPushStatusObservation, new(CheckedPushStatusObservedAction, CheckedPushStatusLabel));
        bindings.Add(TargetHistoryObservation, new("change-merge", TargetHistoryLabel));
    }
}
