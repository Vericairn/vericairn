// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Changes;

// Pack-owned evidence and retained payloads used by the checked change facade.
internal interface ICheckedChangeSupport
{
    string RangeHoldReason { get; }
    string StoreOpening(string home, string estate, byte[] bytes);
    byte[]? ReadOpening(string home, string estate, string hash);

    OutwardEffectInputs? Read(EstateService service, EstateService.ChangeConfiguration configuration,
        string head, string branch, string? targetHead, string? remoteHead);
}
