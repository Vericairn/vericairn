// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

internal record ChangeAuditScope(string Repository, string Provider, string Destination, string Target);
internal record ChangeAuditRead(IReadOnlyDictionary<string, string> Facts, IReadOnlyList<string> Findings, string Summary);
internal record ChangeAuditRange(string Baseline, string? Through = null, RecordEnvelope? EndpointReceipt = null);
/// <summary>The asks that answer for what an audit found, its own first and then the newest, and the findings that no ask answers for.</summary>
internal record ChangeAuditStanding(IReadOnlyList<RecordEnvelope> Asks, IReadOnlyList<string> Open);

/// <summary>The shipped pack's record contract, shared by bare readers and the live workflow.</summary>
internal abstract partial class ChangeAuditProfile
{
    internal static ChangeAuditProfile Shipped { get; } = ShippedProfile();
    private static partial ChangeAuditProfile ShippedProfile();

    internal abstract string Kind { get; }
    internal abstract ChangeAuditRange? Range(EstateModel model, ChangeAuditScope scope,
        RecordEnvelope? merge = null, RecordEnvelope? endpointReceipt = null, RecordEnvelope? before = null);
    internal abstract void Validate(ValidationContext context, JsonElement target);
    internal abstract ILookup<string, string?> CoveredLandings(EstateModel model, ChangeAuditScope scope);
    internal abstract bool AllowsBaseline(EstateModel model, string by, string baseline);
    internal abstract ChangeAuditRead Unavailable(ChangeAuditRange range, RecordEnvelope resource);
    internal abstract bool MatchesTarget(EstateModel model, ChangeAuditScope scope, RecordEnvelope receipt);
    /// <summary>Which asks answer for what a recorded audit found.</summary>
    internal abstract ChangeAuditStanding Standing(EstateModel model, RecordEnvelope receipt);
    /// <summary>Whether this ask answers for something that a recorded audit found. An ask that did at its time always does.</summary>
    internal abstract bool Answers(EstateModel model, RecordEnvelope receipt, string ask);
    /// <summary>The recorded audits of a target with a finding that no ask answers for, oldest first.</summary>
    internal abstract IEnumerable<RecordEnvelope> Unasked(EstateModel model, ChangeAuditScope scope);
    /// <summary>The receipt that already says what a reading says, when asks answer for all that it found and it closes nothing.</summary>
    internal abstract RecordEnvelope? Repeated(EstateModel model, ChangeAuditScope scope, ChangeAuditRange range, ChangeAuditRead read, string? merge);
    /// <summary>The question about these findings of a recorded audit.</summary>
    internal abstract string Question(RecordEnvelope receipt, IReadOnlyList<string> findings);
    internal abstract string Recommendation { get; }

    internal bool IsAudit(RecordEnvelope record) => record.Type == "operation" && Fact(record, "observation") == Kind;
    internal static bool NeedsAsk(RecordEnvelope record) => Fact(record, "attention") == "true";
    internal static string? Endpoint(RecordEnvelope receipt) => Fact(receipt, "through") ?? Fact(receipt, "observedHead");
    internal bool IsReceipt(RecordEnvelope record) => IsAudit(record)
        && EstateModel.BodyString(record, "status") is "observed-success" or "uncertain"
        && Fact(record, "complete") is "true" or "false";

    internal static string? Fact(RecordEnvelope record, string name) =>
        record.Body.TryGetProperty("target", out JsonElement target) ? Text(target, name) : null;

    protected static string? Text(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(name, out JsonElement fact) && fact.ValueKind == JsonValueKind.String ? fact.GetString() : null;
}
