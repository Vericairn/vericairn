// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Providers;

// A record contract that accepts an initial or revised record only from its dedicated runtime action.
internal sealed record RecordWriteRequirement(
    Func<string, JsonElement, bool> Applies,
    Problem DedicatedActionRequired,
    Problem SigningDeviceRequired);

// A record contract that needs an external judgment once the proposed estate passes record validation.
internal sealed record RecordWriteJudgment(
    string Contract,
    Func<RecordEnvelope, bool> Applies,
    Func<EstateService, EstateModel, EstateModel, RecordEnvelope, Problem?> Judge);
