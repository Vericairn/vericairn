// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Model;

namespace Vericairn.Runtime.Service;

internal sealed partial class RunDispatchService
{
    private const string ExposureRefusalsKey = "worker-exposure-refusals";
    private const int RetainedExposureRefusals = 20;

    internal void RememberExposureRefusal(Problem? problem, string? goal, string? assignment, string? step = null)
    {
        string? reason = problem?.Code switch
        {
            "operation.exposure" => "The proposed run's exposure prevented admission.",
            "operation.exposure-unknown" => "Unknown or changed exposure prevented admission.",
            "operation.triage-scope" => "The proposed triage run exceeded its permitted scope.",
            _ => null,
        };
        if (reason is null || session.IsReadOnly) return;

        try
        {
            lock (gate)
            {
                var row = new ExposureRefusalRow(RecordParser.FormatTimestamp(WorkerOptions.Clock.GetUtcNow()), goal, assignment, step,
                    problem!.Code, reason, problem.Findings.Take(100).ToArray());
                session.Live.UpdateMeta(ExposureRefusalsKey, saved =>
                {
                    ExposureRefusalRow[] recent = [row, .. ParseRefusals(saved)
                        .Where(previous => (previous.Goal, previous.Assignment, previous.Step, previous.Code) != (goal, assignment, step, row.Code))
                        .Take(RetainedExposureRefusals - 1)];
                    return JsonSerializer.Serialize(recent, ProtocolJson.Options);
                });
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Failure to retain a local observation cannot replace the admission refusal returned to the caller.
        }
    }

    internal IReadOnlyList<ExposureRefusalRow> ExposureRefusals()
    {
        if (session.IsReadOnly) return [];
        try { return ParseRefusals(session.Live.Meta(ExposureRefusalsKey)); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return []; }
    }

    private static ExposureRefusalRow[] ParseRefusals(string? saved)
    {
        if (saved is null) return [];
        try
        {
            return [.. (JsonSerializer.Deserialize<ExposureRefusalRow?[]>(saved, ProtocolJson.Options) ?? [])
                .OfType<ExposureRefusalRow>()
                .Where(row => row is { At.Length: > 0, Code.Length: > 0, Reason.Length: > 0, Facts: not null })
                .Take(RetainedExposureRefusals)
                .Select(row => row with { Facts = row.Facts.OfType<FindingDto>().ToArray() })];
        }
        catch (JsonException) { return []; }
    }
}
