// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Providers;

// A checked pack validates the precise target and can authenticate histories written before explicit review lineage.
internal interface ICheckedEffectReview
{
    Problem? TargetProblem(string name, string revision, string declaredTarget);

    RecordEnvelope? HistoricalStop(EstateModel model, RecordEnvelope attempt, string identity);

    string? LegacyBase(EstateModel model, RecordEnvelope operation);
}

// The checked route consumes exposure evidence supplied by the pack that understands the carried material.
internal interface ICheckedChangeExposure
{
    OutwardEffectInputs? Read(EstateService service, EstateService.ChangeConfiguration configuration,
        string head, string branch, string? targetHead, string? remoteHead);
}
