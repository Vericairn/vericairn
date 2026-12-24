// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

internal record ChangeAuditScope(string Repository, string Provider, string Destination, string Target);
internal record ChangeAuditRead(IReadOnlyDictionary<string, string> Facts, IReadOnlyList<string> Findings, string Summary);
internal record ChangeAuditRange(string Baseline, string? Through = null, RecordEnvelope? EndpointReceipt = null);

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
    internal abstract bool SameOutcome(RecordEnvelope receipt, ChangeAuditRead read);
    /// <summary>The recorded gap that a reading repeats: its ask names everything the reading found, and no later evidence closed it.</summary>
    internal abstract RecordEnvelope? StandingGap(EstateModel model, ChangeAuditScope scope, ChangeAuditRange range, ChangeAuditRead read,
        Func<RecordEnvelope, bool> valid);
    internal abstract string Question(RecordEnvelope receipt);
    internal abstract bool IsQuestion(RecordEnvelope receipt, string? question);
    internal abstract string Recommendation { get; }

    internal bool IsAudit(RecordEnvelope record) => record.Type == "operation" && Fact(record, "observation") == Kind;
    internal static bool NeedsAsk(RecordEnvelope record) => Fact(record, "attention") == "true";
    internal static string? Endpoint(RecordEnvelope receipt) => Fact(receipt, "through") ?? Fact(receipt, "observedHead");
    internal bool IsReceipt(RecordEnvelope record) => IsAudit(record)
        && EstateModel.BodyString(record, "status") is "observed-success" or "uncertain"
        && Fact(record, "complete") is "true" or "false";

    internal RecordEnvelope? Ask(EstateModel model, RecordEnvelope receipt) => model.OfType("ask").FirstOrDefault(ask =>
        ask.Subject == receipt.Reference && EstateModel.BodyString(ask, "to") == model.RootOperator
        && IsQuestion(receipt, EstateModel.BodyString(ask, "question")) && model.Counts(ask));

    internal static string? Fact(RecordEnvelope record, string name) =>
        record.Body.TryGetProperty("target", out JsonElement target) ? Text(target, name) : null;

    protected static string? Text(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(name, out JsonElement fact) && fact.ValueKind == JsonValueKind.String ? fact.GetString() : null;
}
