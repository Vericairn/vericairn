// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Release;

/// <summary>A read-only admission check contributed by a host for a release provider it serves.</summary>
internal interface IReleaseAdmissionCheck
{
    string? PreparedRevision(string? requested, IReadOnlyDictionary<string, string> settings);
    IReadOnlyList<FindingDto> Evaluate(EstateModel model, string version, string? revision, IReadOnlySet<string> releaseSources,
        IReadOnlySet<string> readSources, ProviderRegistry providers);
    OutwardEffectInputs? EffectInputs(EstateModel model, EstateSession session, string version, string? revision,
        IReadOnlySet<string> releaseSources, ProviderRegistry providers);
    string? NextAction(string code);
}
