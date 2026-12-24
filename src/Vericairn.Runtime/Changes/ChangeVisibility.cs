// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Changes;

internal readonly record struct ChangeVisibility(bool RecordedPublic, RepositoryVisibility Host)
{
    internal const string MismatchCode = "change.visibility-mismatch";
    internal const string UnavailableCode = "change.visibility-unavailable";

    // An unauthenticated guard can still apply the hold. The checked push refuses incomplete observations separately.
    internal bool ApplyPublicHold => RecordedPublic || Host is RepositoryVisibility.Public or RepositoryVisibility.Unavailable;

    // A public record may precede the host transition.
    internal Problem? Mismatch => !RecordedPublic && Host == RepositoryVisibility.Public
        ? new(MismatchCode, "The host reports a public repository and its resource does not. Scan the history and record the repository as public.", [])
        : null;

    internal static ChangeVisibility Observe(IPullRequestProvider provider, string destination, bool recordedPublic,
        CancellationToken cancellationToken = default)
    {
        RepositoryVisibility host;
        try { host = provider.ObserveRepositoryVisibility(destination, cancellationToken); }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException or IOException or UnauthorizedAccessException)
        {
            host = RepositoryVisibility.Unavailable;
        }
        return new(recordedPublic, Enum.IsDefined(host) ? host : RepositoryVisibility.Unavailable);
    }
}
