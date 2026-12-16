// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Packs.Software.Compatibility;

// Existing checked transport evidence for the Software routes that can dispatch.
internal interface ICheckedChangeExposure
{
    OutwardEffectInputs? Read(EstateService service, EstateService.ChangeConfiguration configuration,
        string head, string branch, string? targetHead, string? remoteHead);
}
