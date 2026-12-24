// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;

namespace Vericairn.Presentation;

/// <summary>The recorded or previewed exposure facts, with the origin of each fact and the reviewed hand-offs.</summary>
internal static class ExposurePresentation
{
    internal static string Describe(JsonElement exposure)
    {
        if (exposure.ValueKind != JsonValueKind.Object) return "Exposure facts are unavailable for this run.";
        var lines = new List<string>();
        if (Text(exposure, "verdict") is { } verdict) lines.Add("Verdict · " + verdict);
        JsonElement[] facts = Items(exposure, "facts").ToArray();
        foreach ((string kind, string heading) in new[] { ("holds", "Holds"), ("reads", "Reads"), ("sends", "Sends") })
        {
            string[] values = facts.Where(fact => Text(fact, "kind") == kind)
                .Select(fact => $"{Text(fact, "name")} ({Text(fact, "state")}{(Property(fact, "unprobed").ValueKind == JsonValueKind.True ? ", unprobed" : "")}) from {Text(fact, "source")}").ToArray();
            string label = Property(Property(exposure, "factCounts"), kind) is { ValueKind: JsonValueKind.Number } count
                && count.TryGetInt32(out int total) && total > values.Length ? $" ({total} facts, {values.Length} shown)" : string.Empty;
            lines.Add($"{heading}{label}\n  {(values.Length == 0 ? "No facts reported" : string.Join("\n  ", values))}");
        }

        if (Property(exposure, "handoffs").ValueKind == JsonValueKind.Array)
        {
            string[] reviewed = Items(exposure, "handoffs").Select(Reference).OfType<string>().ToArray();
            lines.Add("Hand-offs\n  " + (reviewed.Length == 0 ? "None relied on" : string.Join("\n  ", reviewed)));
        }
        foreach (JsonElement label in Items(exposure, "labels").Where(label => label.ValueKind == JsonValueKind.String))
            lines.Add(label.GetString()!);
        return string.Join("\n", lines);
    }

    internal static string? Reference(JsonElement reference) =>
        Text(reference, "id") is { } id && Text(reference, "type") is { } type
            ? $"{type} {id}{(Text(reference, "hash") is { } hash ? " at " + hash : "")}" : null;

    internal static JsonElement Property(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement value) ? value : default;

    internal static string? Text(JsonElement parent, string name) =>
        Property(parent, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    internal static JsonElement.ArrayEnumerator Items(JsonElement parent, string name) =>
        Property(parent, name) is { ValueKind: JsonValueKind.Array } value ? value.EnumerateArray() : default;
}

/// <summary>A step's exposure preview or an agent run's recorded facts and audit signals.</summary>
public sealed record RunCardRow(string Heading, string Detail)
{
    /// <summary>Reads the cards supplied by the runtime for the goal's steps and runs.</summary>
    public static IReadOnlyList<RunCardRow> From(JsonElement next) => ExposurePresentation.Items(next, "runCards")
        .Where(card => card.ValueKind == JsonValueKind.Object).Select(card =>
        {
            string step = ExposurePresentation.Text(card, "step") ?? "Unlinked step";
            string state = ExposurePresentation.Text(card, "state") ?? "unknown";
            string? run = ExposurePresentation.Text(card, "run");
            string? title = ExposurePresentation.Text(card, "title");
            string heading = run is null ? $"{step}{(title is null || title == step ? "" : " · " + title)} ({state})" : $"{step} · Run {run} ({state})";
            string detail = ExposurePresentation.Describe(ExposurePresentation.Property(card, "exposure"));
            if (ExposurePresentation.Text(card, "reason") is { Length: > 0 } reason) detail += "\n" + reason;
            if (ExposurePresentation.Property(card, "openReading").ValueKind == JsonValueKind.True)
                detail += "\nExposure interval open · " + (ExposurePresentation.Text(card, "machine") ?? "Machine unknown");
            if (run is not null && state is "observed-success" or "known-failure" or "canceled")
            {
                string[] signals = ExposurePresentation.Items(card, "signals").Select(signal =>
                    $"{ExposurePresentation.Text(signal, "code")} ({ExposurePresentation.Text(signal, "severity")}) at {ExposurePresentation.Text(signal, "at")}. {ExposurePresentation.Text(signal, "summary")}").ToArray();
                detail += "\nAudit signals\n  " + (signals.Length == 0 ? "None recorded" : string.Join("\n  ", signals));
            }
            return new RunCardRow(heading, detail);
        }).ToArray();
}

/// <summary>An outward effect waiting for a person to review its exposure.</summary>
public sealed record ExposureStopView(string Heading, string Detail)
{
    /// <summary>The current disposition and applicable next step supplied by the runtime.</summary>
    public string? State { get; init; }

    /// <summary>The runtime's reason for the current disposition.</summary>
    public string? Reason { get; init; }

    /// <summary>The runtime's applicable next step.</summary>
    public string? NextStep { get; init; }

    /// <summary>Whether the next step is a command or guidance.</summary>
    public string? NextStepKind { get; init; }

    /// <summary>The addressed operator's exact recovery command, on a surface that keeps held-change commands.</summary>
    public string? RecoveryCommand { get; init; }

    /// <summary>The command that reads the complete exact rendering, on a surface that keeps held-change commands.</summary>
    public string? CompleteReviewCommand { get; init; }

    /// <summary>The exact operation that can be opened in a release handoff.</summary>
    public AttentionReference? ReleaseOperation { get; init; }

    /// <summary>The exact request revision, when the runtime supplied one for release recovery.</summary>
    public AttentionReference? ReleaseRequest { get; init; }

    /// <summary>The runtime's current release recovery decision.</summary>
    public ReleaseRecovery? Recovery { get; init; }

    /// <summary>Whether there is a checked recovery task to open on the desktop.</summary>
    public bool ReleaseHandoffAvailable => ReleaseOperation is not null && Recovery is { NextAction: "review" or "resume" or "reconcile" };

    /// <summary>Whether an exact release approval is waiting for operator review.</summary>
    public bool ReleaseReviewAvailable => ReleaseRequest is not null && Recovery is { NextAction: "review" };

    /// <summary>Human-facing recovery guidance common to Workbench and Remote.</summary>
    public static string DescribeRecovery(ReleaseRecovery recovery) => recovery.NextAction switch
    {
        "review" => "Review the exact release and authorize it with operator presence.",
        "resume" => "Resume the approved release on the runtime's machine.",
        "reconcile" => "Observe and reconcile the original provider run and draft before any further dispatch.",
        _ => "No release dispatch action is available.",
    };

    internal static IReadOnlyList<ExposureStopView> From(JsonElement status, bool heldCommands) => ExposurePresentation.Items(status, "exposureStops")
        .Select(stop =>
        {
            JsonElement operationPin = ExposurePresentation.Property(stop, "operation");
            JsonElement requestPin = ExposurePresentation.Property(stop, "request");
            string? operation = ExposurePresentation.Reference(operationPin);
            string? request = ExposurePresentation.Reference(requestPin);
            string? state = ExposurePresentation.Text(stop, "state");
            if (operation is null || ExposurePresentation.Text(ExposurePresentation.Property(stop, "operation"), "hash") is null)
                return new ExposureStopView("Exposure stop could not render", "Refresh status or inspect the effect in the runtime.");
            string heading = $"{ExposurePresentation.Text(stop, "action") ?? "Outward effect"} · {ExposurePresentation.Text(stop, "code") ?? "exposure stop"}";
            string? reason = ExposurePresentation.Text(stop, "reason");
            string? next = ExposurePresentation.Text(stop, "nextStep");
            string? nextKind = ExposurePresentation.Text(stop, "nextStepKind");
            // A surface whose held commands are deferred keeps the reason and guidance and shows no command.
            string? recover = heldCommands ? ExposurePresentation.Text(stop, "recoveryCommand") : null;
            string? review = heldCommands ? ExposurePresentation.Text(stop, "completeReviewCommand") : null;
            if (!heldCommands)
            {
                next = OperatorHeldItem.DisplayGuidance(next, nextKind);
                nextKind = "guidance";
            }
            string detail = string.Join('\n', new[] { operation, request ?? (state == "request-pending" ? "Operator request pending" : null), reason, next,
                recover is null ? null : "Recover: " + recover,
                review is null ? null : "Read the complete rendering on the runtime's desktop: " + review,
                ExposurePresentation.Describe(ExposurePresentation.Property(stop, "exposure")) }.Where(line => !string.IsNullOrEmpty(line)));
            var view = new ExposureStopView(heading, detail)
            {
                State = state, Reason = reason, NextStep = next, NextStepKind = nextKind,
                RecoveryCommand = recover, CompleteReviewCommand = review,
            };

            JsonElement recoveryJson = ExposurePresentation.Property(stop, "recovery");
            if (ExposurePresentation.Text(stop, "action") != "dispatch-release-workflow"
                || Pin(operationPin) is not { Type: "operation" } releaseOperation
                || releaseOperation.Id != ExposurePresentation.Text(recoveryJson, "stopOperation")
                || ExposurePresentation.Text(recoveryJson, "evidence") is not { } evidence
                || ExposurePresentation.Text(recoveryJson, "nextAction") is not { } action)
                return view;

            var recovery = new ReleaseRecovery(releaseOperation.Id, ExposurePresentation.Text(recoveryJson, "request"), evidence, action);
            JsonElement effect = ExposurePresentation.Items(status, "operations")
                .FirstOrDefault(row => ExposurePresentation.Text(row, "id") == releaseOperation.Id);
            if (ExposurePresentation.Text(effect, "identity") is { } identity) detail = $"{identity}\n{detail}";
            return view with
            {
                Heading = "Held release · " + evidence,
                Detail = detail + "\n" + DescribeRecovery(recovery),
                ReleaseOperation = releaseOperation,
                ReleaseRequest = Pin(requestPin) is { Type: "operator-request" } releaseRequest
                    && releaseRequest.Id == recovery.Request ? releaseRequest : null,
                Recovery = recovery,
            };
        }).ToArray();

    private static AttentionReference? Pin(JsonElement value) =>
        ExposurePresentation.Text(value, "type") is { } type && ExposurePresentation.Text(value, "id") is { } id
            && ExposurePresentation.Text(value, "hash") is { } hash ? new(type, id, hash) : null;
}
