// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Serialization;

namespace Vericairn.Protocol;

/// <summary>A notice and its independent presentation state. Revision identifies the observed item, never an approval.</summary>
public sealed record AttentionNotice(string Kind, string Subject, string Why, string State, string AsOf, string NextAction,
    string SubjectType, string SubjectId, string Revision, string? AcknowledgedAt = null)
{
    /// <summary>The notice's stable identity within a principal's attention.</summary>
    public string Key => Kind + ":" + SubjectType + ":" + SubjectId;

    /// <summary>Acknowledgment never changes the subject's state or removes the notice.</summary>
    public string AttentionState => AcknowledgedAt is null ? "unacknowledged" : "acknowledged";

    /// <summary>Whether the next action is a command or guidance.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NextActionKind { get; init; }

    /// <summary>The bounded result of verifying the exact effect material.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Availability { get; init; }

    /// <summary>The exact subject to open when the source notice concerns another record.</summary>
    public AttentionReference? Target { get; init; }

    /// <summary>The exact evaluated condition behind a policy notice; absent on other notices and older runtimes.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PolicyAttention? Policy { get; init; }

    /// <summary>Exact live-clock window and delivery attempts, when this notice is a reminder.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WindowReminder? Reminder { get; init; }

    /// <summary>A preview of the exact delivered ask. Absent on other notices and older runtimes.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AskAttentionPreview? Ask { get; init; }
}

/// <summary>An exact condition with its basis digest, time and origin, plus operator preparation. The policy read carries the full basis inventory.</summary>
public sealed record PolicyAttention(PolicyFindingDto Finding, string Origin, IReadOnlyList<OperatorDutyDto> Operator);

/// <summary>One reminder, including its original UTC window and local time zone. Each attempt is an observation, independent of the work.</summary>
/// <param name="Occurrence">Stable identity of this exact window and revision.</param>
/// <param name="Kind">Advance, opening or missed, as named by the event's subject type.</param>
/// <param name="Opening">The original UTC opening.</param>
/// <param name="Closing">The original UTC closing.</param>
/// <param name="Zone">IANA zone used for the scheduled window.</param>
/// <param name="Due">The original UTC instant this notification concerns.</param>
/// <param name="EventKey">Stable key for the event journal's hint, including on another attempt after a restart.</param>
/// <param name="Deliverable">Whether a follower recovering a lost cursor can still present this notification.</param>
/// <param name="Attempts">UTC times when the runtime attempted to append this notification to the event journal.</param>
public sealed record WindowReminder(string Occurrence, string Kind, string Opening, string Closing, string Zone, string Due,
    string EventKey, bool Deliverable, IReadOnlyList<string> Attempts);

/// <summary>The authored question and recommendation already available to the recipient of a delivered ask.</summary>
public sealed record AskAttentionPreview(string Question, string Recommendation)
{
    /// <summary>The number of additional asks waiting for the recipient, omitted when none are queued.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Queued { get; init; }

    /// <summary>The subject as it is named for the recipient, when the ask has a subject.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Subject { get; init; }

    /// <summary>Evidence shown from the ask's exact pinned subject.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? SubjectEvidence { get; init; }
}

/// <summary>One principal's complete current attention, including acknowledged items.</summary>
public sealed record AttentionResponse(string Principal, string AsOf, IReadOnlyList<AttentionNotice> Items)
{
    /// <summary>The event journal's position as of this read, sealed for the reader, so a stream from it leaves no gap (0.9.2); null when the runtime keeps no journal.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EventsCursor { get; init; }

    /// <summary>Missed alert keys the runtime still keeps for this recipient, including temporarily hidden windows.
    /// Null when the runtime cannot give a complete inventory.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? RetainedMissedReminderKeys { get; init; }
}

/// <summary>Acknowledge only the exact observed notice for the acting principal, without a record or a signature.</summary>
public sealed record AttentionAcknowledgeRequest(string By, string Kind, string SubjectType, string SubjectId, string Expected);

/// <summary>The presentation state stored, or a refusal; this response never contains a written record.</summary>
public sealed record AttentionAcknowledgeResponse(AttentionNotice? Item, Problem? Problem = null)
{
    /// <summary>True only when the runtime confirmed the acknowledgment.</summary>
    public bool Ok => Item is not null && Problem is null;
}

public partial interface IEstateApi
{
    /// <summary>Reads attention for a principal, defaulting to the requesting device's principal or the local operator.</summary>
    AttentionResponse AttentionGet(string? principal = null) => throw new NotSupportedException("Attention presentation state is unavailable.");

    /// <summary>Stores unsigned presentation state only, shared by the principal's devices through this runtime.</summary>
    AttentionAcknowledgeResponse AttentionAcknowledge(AttentionAcknowledgeRequest request) => throw new NotSupportedException("Attention acknowledgment is unavailable.");

    /// <summary>The cancellable read bridge.</summary>
    Task<AttentionResponse> AttentionGetAsync(string? principal = null, CancellationToken cancellationToken = default) =>
        ClientOperation.RunSynchronousAsync(nameof(AttentionGet), () => AttentionGet(principal), false, this as IClientOperationLifetime, cancellationToken);

    /// <summary>The cancellable write bridge. Interruption does not imply that presentation state was stored.</summary>
    Task<AttentionAcknowledgeResponse> AttentionAcknowledgeAsync(AttentionAcknowledgeRequest request, CancellationToken cancellationToken = default) =>
        ClientOperation.RunSynchronousAsync(nameof(AttentionAcknowledge), () => AttentionAcknowledge(request), true, this as IClientOperationLifetime, cancellationToken);
}
