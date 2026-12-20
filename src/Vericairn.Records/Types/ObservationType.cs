// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Updates;

namespace Vericairn.Records.Types;

/// <summary>Something reported or measured about an exact subject, with an as-of time; not health unless it says so.</summary>
public sealed class ObservationType : IRecordType
{
    internal const string RunReconciliation = "run-reconciliation";

    /// <summary>What kinds of subject are observed so far.</summary>
    public static readonly ImmutableArray<string> Kinds = ["repository", "release", "workflow-run", "estate", "package", "vericairn-release", "operator-request", SecurityReportRules.TriageKind, FlowDecisions.ObservationKind, RunReconciliation];

    /// <inheritdoc />
    public string Name => "observation";

    /// <inheritdoc />
    public string Summary => "Something reported or measured about an exact subject with an as-of time: a repository, release or workflow run; from record format 2, a person's explicit observation of an estate; from format 3, package registry state with response evidence, the operator's security triage of an advisory, and from 0.9.4 a run's rule decision as the runtime evaluated it. Facts, never permission or health.";

    /// <inheritdoc />
    public string? SubjectType => null;

    /// <inheritdoc />
    public bool SubjectHashRequired => true;

    /// <inheritdoc />
    public IReadOnlyList<FieldDescription> Fields { get; } =
    [
        new("kind", string.Join('|', Kinds), true, "What was observed; estate requires record format 2, a human author and an exact estate subject. Run-reconciliation requires format 3, a person and an exact estate subject. Its settlements fact pins each terminal agent-run revision, processesGone records the process liveness check, and priorClosures pins previous reconciliation records."),
        new("asOf", FieldKinds.Timestamp, true, "When the observation was made."),
        new("summary", "string", true, "The observation in a sentence."),
        new("facts", "object", true, "Flat facts: strings, numbers, booleans or arrays of strings; never machine paths. An estate observation requires records (count), recordSetHash, pinHash and statusHash. An operator-request observation requires outcome (done), destination, location and evidenceHash, and its signed exact request subject. Format-3 package facts pin provider, product, productHash, package and version, with either release and releaseHash or reserved (the same version declared reserved in that exact product, with no release pins). The subject is the exact release, reserved product declaration or original account-holder intent. A format-3 security-triage, by the operator only, pins the exact GitHub repository resource and carries exactly advisory (GHSA identifier), repository (owner/name), contentHash (the provider response's hash), disposition (security, duplicate or no-action) and reason (at most 500 characters, required for no-action); never the advisory's text. From 0.9.4 a format-3 flow-decision records a run's rule decision, or the default its deadline takes, as the runtime evaluated it: its subject is the exact goal revision, its author takes the run's steps, and its facts are step, paths (the one path the rule takes), rule (the rule's number from 1, default or deadline; or none, with no path, recording under rule-then-role that no rule held, so the role decides the round, by who takes the run's steps or the principal holding the step's assignment) and read (each record the rule read as its type, id and hash separated by spaces); asOf is when the rule read the records, the round's start, and only the first for a round counts."),
        new("limitations", "string[]", true, "What the observation does not establish; may be empty."),
        new("evidence", "object[]", false, "For package observations: exact public registry url, response-body hash, HTTP status, byte count and content encoding for each response; hashes cover bytes before gzip decoding.", 3),
    ];

    /// <inheritdoc />
    public void Validate(ValidationContext context)
    {
        ValidateRecord(context);
        if (OperatorRequests.IsClosure(context.Record)) OperatorRequests.ValidateClosureConflict(context);
    }

    internal static void ValidateRecord(ValidationContext context, bool historicalRequestRevision = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        BodyReader body = context.Body;
        string? kind = body.Enum("kind", true, context.Format >= 3 ? Kinds : context.Format >= 2 ? ["repository", "release", "workflow-run", "estate", "vericairn-release"] : ["repository", "release", "workflow-run", "vericairn-release"]);
        string? asOf = body.Timestamp("asOf", true);
        body.Text("summary", true, 4000);
        BodyReader? facts = body.Nested("facts", true);
        if (kind == "operator-request") OperatorRequestRules.Observation(context, facts, asOf, historicalRequestRevision);
        if (kind == SecurityReportRules.TriageKind) SecurityReportRules.Triage(context, facts);
        if (kind == FlowDecisions.ObservationKind) FlowDecisions.ValidateObservation(context, facts, asOf);
        if (kind == RunReconciliation) ValidateRunReconciliation(context, facts);
        if (facts is not null)
        {
            if (kind == "vericairn-release") VericairnReleaseObservation.Validate(context, facts);
            if (kind == "estate")
            {
                facts.Number("records", true, min: 0);
                facts.Hash("recordSetHash", true);
                facts.Hash("pinHash", true);
                facts.Hash("statusHash", true);
            }

            foreach (JsonProperty property in facts.Element.EnumerateObject())
            {
                facts.Allow(property.Name);
                bool ok = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString()!.Length <= 2000,
                    JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => true,
                    JsonValueKind.Array => property.Value.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String && v.GetString()!.Length <= 2000),
                    _ => false,
                };
                if (!ok)
                {
                    facts.Error("body.type", property.Name, "Facts are strings, numbers, booleans or arrays of strings.");
                }
            }

            facts.NoOtherKeys();
        }

        body.StringArray("limitations", true, allowEmpty: true, maxItemLength: 2000);
        PackageRecordRules.Observation(context, kind, facts);
        body.NoOtherKeys();
        if (context.Principal(context.Record.By) is null)
        {
            context.Error("observation.author", $"Observing principal {context.Record.By} has no principal record.");
        }

        if (kind == "estate")
        {
            if (context.Principal(context.Record.By) is not { } person || EstateModel.BodyString(person, "kind") != "human")
            {
                context.Error("observation.person", "An estate observation is authored by a person; automation cannot advance a person's last observation.");
            }

            if (context.Record.Subject?.Type != "estate")
            {
                context.BodyError("observation.estate", "An estate observation pins an estate charter as its subject.");
            }

            if (asOf is not null && string.CompareOrdinal(asOf, context.Record.At) > 0)
            {
                context.BodyError("observation.future", "An estate observation cannot report seeing a future state.");
            }
        }
    }

    private static void ValidateRunReconciliation(ValidationContext context, BodyReader? facts)
    {
        const string code = "observation.run-reconciliation";
        if (context.Record.Subject?.Type != "estate" || context.Record.Supersedes is not null
            || context.Principal(context.Record.By) is not { } principal || EstateModel.BodyString(principal, "kind") != "human")
            context.Error(code, "A person's original run reconciliation pins the estate charter.");
        if (facts is null) return;

        IReadOnlyList<string>? settlements = facts.StringArray("settlements", true, allowEmpty: false);
        if (settlements is null) return;
        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (string pin in settlements)
        {
            int separator = pin.IndexOf('@', StringComparison.Ordinal);
            if (!pin.StartsWith("operation:", StringComparison.Ordinal) || separator <= "operation:".Length
                || !unique.Add(pin) || context.Find(pin["operation:".Length..separator]) is not RecordEnvelope operation
                || operation.Reference.ToString() != pin || EstateModel.BodyString(operation, "action") != OperationType.AgentRun
                || EstateModel.BodyString(operation, "status") is not ("observed-success" or "known-failure" or "canceled")
                || !operation.Body.TryGetProperty("observed", out JsonElement observation) || observation.ValueKind != JsonValueKind.Object)
                facts.Error(code, "settlements", "Each settlement pins a distinct terminal agent-run revision with an observation.");
        }
        if (facts.Flag("processesGone", false) is false)
            facts.Error(code, "processesGone", "A batch reconciliation records that its process boundaries were observed gone.");
        ValidateRunClosurePins(context, facts, "priorClosures");
        if (facts.Element.EnumerateObject().Any(property => property.Name is not ("settlements" or "processesGone" or "priorClosures")))
            facts.Error(code, "settlements", "A run reconciliation records the exact settlement pins, process liveness and prior closures.");
    }

    internal static void ValidateRunClosurePins(ValidationContext context, BodyReader body, string field)
    {
        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (string pin in body.StringArray(field, false, allowEmpty: true) ?? [])
        {
            int colon = pin.IndexOf(':', StringComparison.Ordinal);
            int at = pin.IndexOf('@', StringComparison.Ordinal);
            if (colon < 0 || at <= colon || !unique.Add(pin)
                || context.Find(pin[(colon + 1)..at]) is not { } record || record.Reference.ToString() != pin
                || !(record.Type == "observation" && EstateModel.BodyString(record, "kind") == RunReconciliation
                    || record.Type == "operation" && EstateModel.BodyString(record, "action") == OperationType.AgentRun
                        && !string.IsNullOrWhiteSpace(EstateModel.BodyString(record, "reconciliation"))))
                body.Error("observation.run-reconciliation", field, "Each prior closure pins a distinct reconciliation record.");
        }
    }

}
