// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Providers;

/// <summary>Source checks and carried provenance declared by the Domain Pack for a release provider.</summary>
internal sealed record ReleaseSourcePolicy(
    Func<EstateModel, ProviderDescriptor, string, IReadOnlySet<string>> Resources,
    Func<EstateModel, string, string, ProviderDescriptor, string, string?, string, OutwardEffectInputs?> ReadExposure,
    Action<EstateModel, ReleaseSubmitRequest, string?, ProviderDescriptor, string, ReleasePolicyAssessment, List<FindingDto>> Check);
