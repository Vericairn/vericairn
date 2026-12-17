// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Release;

/// <summary>A read-only admission check contributed by a host for a release provider it serves.</summary>
internal interface IReleaseAdmissionCheck
{
    IReadOnlyList<FindingDto> Evaluate(EstateModel model, string version, string? commit, IReadOnlySet<string> releaseRepositories, ProviderRegistry providers);
    string? NextAction(string code);
}
