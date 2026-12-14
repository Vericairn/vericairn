// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Serialization;

namespace Vericairn.Protocol;

/// <summary>A standing effect's required grant and whether it is in force, with the operator request when applicable.</summary>
public sealed record StandingProposalNeed(string Effect,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Grant,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Availability,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OperatorRequest)
{
    /// <summary>The need in words, with quoted template fields and separate authority labels.</summary>
    public string RenderText()
    {
        string grant = Grant is null ? string.Empty : $" — grant {Quote(Grant)} ({(Availability == "in-force" ? "in force" : "missing")})";
        string request = OperatorRequest is null ? string.Empty : $" — operator request: {Quote(OperatorRequest)}";
        return Quote(Effect) + grant + request;
    }

    private static string Quote(string value)
    {
        string quoted = value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        return $"\"{DisplayText.SingleLinePreservingSpaces(quoted)}\"";
    }
}
