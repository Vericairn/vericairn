// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Templates;

/// <summary>Installed providers of values that a work step's done predicate reads from the records.</summary>
internal sealed record FlowDoneBindings(
    IReadOnlySet<string> Names,
    Func<EstateModel, RecordEnvelope, FlowDefinition, RecordEnvelope?, FlowDoneBindings.Values> Read)
{
    internal sealed record Values(IReadOnlyDictionary<string, string>? Fields, string Reason,
        Func<RecordEnvelope, bool>? Matches = null, Func<RecordEnvelope, EvidenceConfirmation, EvidenceMatch>? Confirm = null);

    private static readonly Dictionary<string, FlowDoneBindings> Installed = new(StringComparer.Ordinal)
    {
        [SoftwareReleaseVerification.BindingId] = SoftwareReleaseVerification.Bindings,
    };

    internal static FlowDoneBindings? Find(string? name) => name is null ? null : Installed.GetValueOrDefault(name);
}
