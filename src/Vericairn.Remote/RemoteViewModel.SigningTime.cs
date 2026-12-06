// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using Vericairn.Protocol;

namespace Vericairn.Remote;

public sealed partial class RemoteViewModel
{
    private static readonly TimeSpan MaxSigningClockDifference = TimeSpan.FromMinutes(10);

    private async Task<(DateTimeOffset At, string? Problem)> ReadSigningTimeAsync(IEstateApi api, string principal, DateTimeOffset latestSubject)
    {
        long started = clock.GetTimestamp();
        AttentionResponse observation = await api.AttentionGetAsync(principal).ConfigureAwait(true);
        TimeSpan elapsed = clock.GetElapsedTime(started);
        DateTimeOffset at = ObservationTime(observation, principal);
        TimeSpan difference = clock.GetUtcNow() - at;
        // The sample comes from somewhere within this read and has whole-second precision. Refuse only if even
        // the nearest possible difference is outside the limit. The signed time itself stays at the observed second.
        TimeSpan wholeSecond = TimeSpan.FromSeconds(1);
        if (difference - elapsed - wholeSecond > MaxSigningClockDifference || -difference > MaxSigningClockDifference)
        {
            TimeSpan magnitude = difference.Duration();
            string duration = magnitude.TotalMinutes.ToString("0.##", CultureInfo.InvariantCulture);
            string direction = difference > TimeSpan.Zero ? "ahead of" : "behind";
            return (at, $"This phone's clock is about {duration} minutes {direction} the runtime's clock. The limit is ten minutes. Synchronize the clocks and review again. Nothing was signed or sent.");
        }

        return at < latestSubject
            ? (at, "The runtime's clock is earlier than the record being reviewed. Check the runtime's clock and review again. Nothing was signed or sent.")
            : (at, null);
    }

    private static async Task<DateTimeOffset> LatestSubjectTimeAsync(IEstateApi api, IEnumerable<(string Type, OperatorClosePin Pin)> subjects)
    {
        DateTimeOffset latest = DateTimeOffset.MinValue;
        foreach ((string type, OperatorClosePin pin) in subjects)
        {
            if (await api.RecordAsync(pin.Id).ConfigureAwait(true) is not { Current: true } record ||
                record.Id != pin.Id || record.Type != type || record.Hash != pin.Hash)
                throw new InvalidDataException("The record does not match the exact reviewed revision.");

            RemoteDecisionReader.Validate(record);
            DateTimeOffset at = SubjectTime(record);
            if (at > latest) latest = at;
        }
        return latest;
    }

    private static DateTimeOffset ObservationTime(AttentionResponse observation, string principal) =>
        observation.Principal == principal && RequestSigning.TryParseTime(observation.AsOf, out DateTimeOffset at)
            ? at : throw new InvalidDataException("The selected runtime did not report its current time.");

    private static bool PreparedTimeIsCurrent(IEstateApi api, string principal, RecordPrepared prepared) =>
        RequestSigning.TryParseTime(prepared.At, out DateTimeOffset at) &&
        at <= ObservationTime(api.AttentionGetAsync(principal).GetAwaiter().GetResult(), principal);

    private static DateTimeOffset SubjectTime(RecordResponse subject) =>
        RequestSigning.TryParseTime(RemoteDecisionReader.Text(subject.Envelope, "at"), out DateTimeOffset at)
            ? at : throw new InvalidDataException("The reviewed record has no valid time.");

    private static bool PreparedAtOrAfter(RecordPrepared prepared, DateTimeOffset at) =>
        RequestSigning.TryParseTime(prepared.At, out DateTimeOffset preparedAt) && preparedAt >= at;

    private async Task<WriteOutcome> WriteWithReviewedTimeAsync(RemoteSigningReview signing, RemoteEstate estate, IEstateApi api, NewRecordRequest request,
        DateTimeOffset runtimeAt, Func<bool> unchanged)
    {
        string? timeProblem = null;
        bool StillCurrent(RecordPrepared prepared)
        {
            if (!PreparedMatches(prepared, request)) return false;
            if (PreparedAtOrAfter(prepared, runtimeAt)) return unchanged();
            timeProblem = RuntimeClockMovedDuringPreparation;
            return false;
        }

        WriteOutcome outcome = await WriteWithSigningStatusAsync(signing, estate.Connection, request, StillCurrent, prepared =>
        {
            if (!StillCurrent(prepared)) return false;
            if (PreparedTimeIsCurrent(api, request.By, prepared)) return Selected == estate;
            timeProblem = RuntimeClockMovedDuringSigning;
            return false;
        }).ConfigureAwait(true);
        return timeProblem is not null && outcome.Written is null
            ? outcome with { Problem = new("declined", timeProblem, []) }
            : outcome;
    }
}
