// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Providers;

/// <summary>The checked push inputs supplied to the installed Domain Pack for preparation.</summary>
public sealed record PushEffectPreparation(IPushAdapter Adapter, string Directory, string Destination, string? ReceiverIdentity,
    PushPlan Plan, string Basis);
