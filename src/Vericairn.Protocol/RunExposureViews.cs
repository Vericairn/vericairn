// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;

namespace Vericairn.Protocol;

/// <summary>A run's recorded admission facts and audit signals.</summary>
public sealed record RunExposureRow(string Run, string Status, string? Goal, string? Assignment, string? Machine,
    JsonElement? Exposure, IReadOnlyList<RunSignal> Signals);

/// <summary>Reading runs still open for a worker installation; older runs may have no recorded machine.</summary>
public sealed record ReadingRunsRow(string? Machine, IReadOnlyList<string> Runs);

/// <summary>An outward effect awaiting a person, with the exact operation and request it relies on.</summary>
public sealed record ExposureStopRow(AttentionReference Operation, AttentionReference? Request, string Action, string Code, string Reason, JsonElement Exposure)
{
    /// <summary>The current shared disposition of an effect review, when available.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? State { get; init; }

    /// <summary>The applicable next step for the addressed operator.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? NextStep { get; init; }

    /// <summary>Whether the next step is a command or guidance.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? NextStepKind { get; init; }

    /// <summary>The bounded result of verifying the exact effect material.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Availability { get; init; }

    /// <summary>The addressed operator's exact recovery command, when the runtime's recovery writer would accept it.</summary>
    /// <remarks>Only command-enabled consumers show it. Surfaces whose held commands are deferred show the reason and guidance.</remarks>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RecoveryCommand { get; init; }

    /// <summary>The command that reads the complete exact rendering on the runtime's desktop, when available.</summary>
    /// <remarks>Only command-enabled consumers show it.</remarks>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CompleteReviewCommand { get; init; }

    /// <summary>The release recovery decision, present on release exposure stops.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ReleaseRecovery? Recovery { get; init; }
}

/// <summary>A refusal observed by this worker installation; the refused run has no signed intent.</summary>
public sealed record ExposureRefusalRow(string At, string? Goal, string? Assignment, string? Step, string Code, string Reason,
    IReadOnlyList<FindingDto> Facts);

/// <summary>Why a ledger currently fences a new run.</summary>
public sealed record RunFence(string Code, string Reason);

/// <summary>Human rendering of the record-derived run exposure shared by status and worker runs.</summary>
public static class RunExposurePresentation
{
    /// <summary>The facts and sources relied on when forming the verdict.</summary>
    public static IEnumerable<string> Facts(JsonElement? exposure)
    {
        if (exposure is not { ValueKind: JsonValueKind.Object } report)
        {
            yield return "Exposure unknown (no admission facts recorded).";
            yield break;
        }

        yield return "Exposure verdict " + (Text(report, "verdict") ?? "unknown");
        foreach (JsonElement fact in Items(report, "facts"))
        {
            yield return $"{Text(fact, "kind")} {Text(fact, "name")}: {Text(fact, "state")} from {Text(fact, "source")}"
                + (fact.ValueKind == JsonValueKind.Object && fact.TryGetProperty("unprobed", out JsonElement unprobed) && unprobed.ValueKind == JsonValueKind.True ? " (unprobed)" : "");
        }

        foreach (JsonElement handoff in Items(report, "handoffs"))
        {
            yield return $"Hand-off {Text(handoff, "type")} {Text(handoff, "id")} at {Text(handoff, "hash")}";
        }
    }

    /// <summary>One line identifying a machine's open runs, including runs without an attributable machine.</summary>
    public static string ReadingRuns(ReadingRunsRow row)
    {
        const int maxShown = 8;
        return $"  {row.Machine ?? "Machine unknown"}: {string.Join(", ", row.Runs.Take(maxShown))}"
            + (row.Runs.Count > maxShown ? $" (+{row.Runs.Count - maxShown} more of {row.Runs.Count})" : "");
    }

    /// <summary>Identifies a recorded outward effect and the request that is waiting on a person.</summary>
    public static string Stop(ExposureStopRow row) =>
        $"  [{row.Code}] {row.Action}, operation {row.Operation.Id} at {row.Operation.Hash}"
        + (row.Request is { } request ? $", request {request.Id} at {request.Hash}" : row.State == "request-pending" ? ", request pending" : "")
        + ": " + row.Reason + (row.NextStep is { Length: > 0 } next ? "\n    " + next : "")
        + (row.RecoveryCommand is { Length: > 0 } recover ? "\n    Recover: " + recover : "")
        + (row.CompleteReviewCommand is { Length: > 0 } review ? "\n    Read the complete rendering on the runtime's desktop: " + review : "")
        + (row.Recovery is { } recovery ? $" Dispatch evidence is {recovery.Evidence}. Authorized next action is {recovery.NextAction}." : "");

    /// <summary>Identifies a refused launch and explains the local observation in words.</summary>
    public static string Refusal(ExposureRefusalRow row) =>
        $"  {row.At} [{row.Code}]"
        + (row.Goal is null ? "" : $" goal {row.Goal}")
        + (row.Assignment is null ? "" : $" assignment {row.Assignment}")
        + (row.Step is null ? "" : $" step {row.Step}")
        + $": {row.Reason}";

    private static JsonElement.ArrayEnumerator Items(JsonElement owner, string name) =>
        owner.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : default;

    private static string? Text(JsonElement owner, string name) =>
        owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
}
