// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;

namespace Vericairn.Runtime.Providers;

/// <summary>A Domain Pack adapter's policy for a prepared push.</summary>
internal interface IPushPolicySource
{
    /// <summary>Checks the exact planned effect against the selected declaration and returns any refusal.</summary>
    string? CheckPushPolicy(string directory, PushPlan plan, JsonElement declaration);
}
