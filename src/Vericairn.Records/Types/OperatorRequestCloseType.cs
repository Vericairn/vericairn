// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

/// <summary>A signed done or dismissed outcome for one exact operator request.</summary>
public sealed class OperatorRequestCloseType : IRecordType
{
    /// <inheritdoc />
    public string Name => "operator-request-close";
    /// <inheritdoc />
    public string Summary => "A signed close of an exact request as done or dismissed. An agent preserves and cites the addressed operator's own words. Closure grants no acceptance or publication authority.";
    /// <inheritdoc />
    public string? SubjectType => "operator-request";
    /// <inheritdoc />
    public bool SubjectHashRequired => true;
    /// <inheritdoc />
    public long SinceFormat => 3;
    /// <inheritdoc />
    public IReadOnlyList<FieldDescription> Fields { get; } =
    [
        new("outcome", "done|dismissed", true, "The operator's disposition.", 3),
        new("reason", "string", false, "Required when dismissed.", 3),
        new("link", "string", false, "Optional evidence or observed destination. Required for a completed publication that does not use repository visibility proof.", 3),
        new("evidence", "object[]", false, "Evidence with summary and optional hash and location.", 3),
        new("operatorWords", "object", false, "Required for an agent: by (the operator), statement (verbatim), source (citation) and at (when said). The agent remains the record's author. From 0.9.4 a standing agent's publication request is closed by an operator who is a person directly, never by an agent citing words.", 3),
        new("renderedHash", "hash", false, "Hash of the runtime's canonical rendering of the exact request, its material and its disposition.", 3),
        new(RepositoryPublication.ProofField, "object", false, "The exact public repository resource revision, required when the runtime observes its publication on the host and closes the request.", 3),
    ];

    /// <inheritdoc />
    public void Validate(ValidationContext context)
    {
        ValidateOutcome(context);
        OperatorRequests.ValidateClosureConflict(context);
    }

    internal static void ValidateOutcome(ValidationContext context, bool historicalRequestRevision = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        string? outcome = context.Body.Enum("outcome", true, "done", "dismissed");
        string? reason = context.Body.Text("reason", outcome == "dismissed");
        if (outcome == "dismissed" && reason is not null && string.IsNullOrWhiteSpace(reason))
            context.BodyError("operator-request.reason", "A dismissal needs the operator's reason, not blank text.");
        RecordEnvelope? request = context.Find(context.Record.Subject?.Id);
        bool publishesRepository = request is not null && RepositoryPublication.IsRequest(request);
        context.Body.Text("link", outcome == "done" && request is not null && OperatorRequests.RequiresObservedLink(request), 2000);
        RepositoryPublication.ValidateProof(context, context.Body.Nested(RepositoryPublication.ProofField, publishesRepository && outcome == "done"), request, outcome);
        foreach (BodyReader evidence in context.Body.NestedArray("evidence", false, allowEmpty: false) ?? [])
        {
            evidence.Text("summary", true, 2000);
            evidence.Hash("hash", false);
            evidence.Text("location", false, 2000);
            evidence.NoOtherKeys();
        }
        string? to = request is null ? null : EstateModel.BodyString(request, "to");
        bool direct = context.Record.By == to;
        BodyReader? words = context.Body.Nested("operatorWords", !direct);
        if (words is not null)
        {
            if (words.Ulid("by", true) != to) context.Error("operator-request.words", "The cited words must be the addressed operator's.");
            string? statement = words.Text("statement", true, 20000);
            string? source = words.Text("source", true, 2000);
            if (statement is not null && string.IsNullOrWhiteSpace(statement) || source is not null && string.IsNullOrWhiteSpace(source))
                context.BodyError("operator-request.words", "The operator's words and their citation cannot be blank.");
            string? at = words.Timestamp("at", true);
            if (at is not null && (string.CompareOrdinal(at, context.Record.At) > 0 || request is not null && string.CompareOrdinal(at, request.At) < 0))
                context.Error("operator-request.words", "The operator's words follow the exact request and precede their recording.");
            words.NoOtherKeys();
        }
        context.Body.Hash("renderedHash", false);
        context.Body.NoOtherKeys();
        if (!direct && (context.Principal(context.Record.By) is not { } agent || EstateModel.BodyString(agent, "kind") != "agent"))
            context.Error("operator-request.author", "Only the addressed operator or an agent citing that operator's words records a close.");
        OperatorRequestRules.Closure(context, historicalRequestRevision);
        // The storing runtime checks observed origin. Readers can validate the operator's exact closure without its local receipts.
        if (outcome == "done" && request is not null && InstructionReviewUpgrade.IsRequest(request)
            && !InstructionReviewUpgrade.Settled(context.Model, request, context.Record,
                review => RepositoryInstructionReview.HasReviewForCheck(context.Model, review)))
            context.Error("operator-request.instructions", InstructionReviewUpgrade.IncompleteMessage);
    }
}

internal static class OperatorRequestRules
{
    internal static void Closure(ValidationContext context, bool historicalRequestRevision)
    {
        RecordEnvelope? request = context.Find(context.Record.Subject?.Id);
        if (request is not { Type: "operator-request" } || context.Record.Subject != request.Reference
            || !CurrentRevision(context, request, historicalRequestRevision))
            context.Error("operator-request.target", "A close pins the current exact request revision.");
        if (context.Record.Supersedes is not null)
            context.BodyError("operator-request.close-revision", "A request's outcome is retained; a closure cannot be superseded.");
        if (request is not null)
        {
            if (string.CompareOrdinal(context.Record.At, request.At) < 0)
                context.Error("operator-request.time", "A close follows its recorded request.");
            RecordEnvelope first = StandingOutputs.FirstOf(context.Model, request);
            if ((InstructionReviewUpgrade.IsRequest(request) || InstructionReviewUpgrade.IsRequest(first))
                && (context.Record.Type != "operator-request-close" || context.Record.By != EstateModel.BodyString(first, "to")
                    || !GoalRules.IsPerson(context.Model, context.Record.By) || !context.HasRole(context.Record.By, Roles.Operator)))
                context.Error("operator-request.instructions", "The addressed operator closes the upgrade instruction request directly.");
            if (RepositoryPublication.IsRequest(request)
                && (context.Record.Type != "operator-request-close" || context.Record.By != EstateModel.BodyString(request, "to")
                    || !GoalRules.IsPerson(context.Model, context.Record.By) || !context.HasRole(context.Record.By, Roles.Operator)))
                context.Error("operator-request.repository-publication", "The addressed operator closes the repository publication directly through the runtime's host visibility check.");
            // From 0.9.4 (GOAL-08): a standing agent's publication request is closed by an operator who is a person, directly.
            if (request.Type == "operator-request")
                StandingOutputs.ValidateClosure(context, request);
        }
        if (context.Record.Signatures.Count == 0)
            context.Error("signature.required", "An operator request's outcome requires its author's admitted-device signature.");
    }

    // A retained outcome can pin the revision current when it was made. New writes must pin the revision current now.
    private static bool CurrentRevision(ValidationContext context, RecordEnvelope request, bool historicalRequestRevision) =>
        context.Model.IsCurrent(request) || (historicalRequestRevision && context.Model.Counts(request)
            && context.Model.SupersededBy.TryGetValue(request.Id, out string? successor)
            && !GoalRules.Before(context.Model.ById[successor], context.Record));

    internal static void Observation(ValidationContext context, BodyReader? facts, string? asOf, bool historicalRequestRevision)
    {
        Closure(context, historicalRequestRevision);
        RecordEnvelope? request = context.Find(context.Record.Subject?.Id);
        if (facts is null) return;
        facts.Enum("outcome", true, "done");
        string? destination = facts.Text("destination", true, 1000);
        facts.Text("location", true, 2000);
        facts.Hash("evidenceHash", true);
        if (request is not null && (destination != EstateModel.BodyString(request, "destination") ||
            asOf is not null && string.CompareOrdinal(asOf, request.At) < 0))
            context.Error("operator-request.observation", "The observation proves the effect at the requested destination after its exact intent was recorded.");
        if (asOf is not null && string.CompareOrdinal(asOf, context.Record.At) > 0)
            context.Error("observation.future", "An observation cannot report a future effect.");
    }
}
