// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;

namespace Vericairn.Mcp;

/// <summary>The authenticated standard-input server's restrictions. The worker supplies the exact brief and pin set.</summary>
public sealed record RunToolScope(bool BriefOnly, bool Triage, Func<bool> Active,
    Func<string, JsonObject?, bool> Permits, Func<string> Brief, Func<JsonObject, bool> WorkOrder)
{
    /// <summary>The exact admitted device that may sign this run's writes.</summary>
    public string? Device { get; init; }
}
