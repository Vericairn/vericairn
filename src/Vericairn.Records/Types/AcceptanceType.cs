// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

/// <summary>Acceptance of an exact subject revision by a principal allowed to accept it.</summary>
public sealed class AcceptanceType : IRecordType
{
    /// <summary>
    /// A principal other than the operator names a basis review whose outcome is not pass. From 0.9.2 the write boundary refuses a new
    /// acceptance with this finding; an acceptance already in the estate keeps its reading, and the check reports it as information.
    /// </summary>
    internal const string BasisOutcomeCode = "acceptance.basis-outcome";

    /// <inheritdoc />
    public string Name => "acceptance";

    /// <inheritdoc />
    public string Summary => "Acceptance of an exact subject revision: a work order, or a result toward one; a goal; or another record, such as a release candidate, which only the operator accepts. Milestones and their results need the operator; ordinary work may be self-accepted only under an explicit authority scope. A goal is accepted by its sponsor when the sponsor is a person and by an operator when an agent sponsors it, after its sponsor activated it, relying on its current evaluation, which finds every condition met, and never by that evaluation's author or by the author of one of its steps.";

    /// <inheritdoc />
    public string? SubjectType => null;

    /// <inheritdoc />
    public bool SubjectHashRequired => true;

    /// <inheritdoc />
    public IReadOnlyList<FieldDescription> Fields { get; } =
    [
        new("statement", "string", true, "What is accepted and on what basis."),
        new("basis", "ulid[]", true, "Review records of the same subject that the acceptance relies on; may be empty for operator acceptance. A goal's acceptance names the goal's current evaluation."),
        new("self", "boolean", true, "True when the accepting principal authored the subject; must match the facts."),
        new("renderedHash", "hash", false, "Hash of the runtime's canonical rendering of the acceptance and its exact subject and basis.", 3),
    ];

    /// <summary>The subject types whose acceptance follows rules of their own: a work order, a result toward one, and a goal.</summary>
    public static readonly ImmutableArray<string> SubjectTypes = ["work-order", "result", "goal"];

    /// <inheritdoc />
    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        BodyReader body = context.Body;
        body.Text("statement", true, 8000);
        IReadOnlyList<string>? basis = body.StringArray("basis", true, allowEmpty: true, maxItemLength: Identity.Ulid.Length);
        bool? self = body.Flag("self", true);
        if (body.Since(3, "renderedHash")) body.Hash("renderedHash", false);
        body.NoOtherKeys();
        if (context.Principal(context.Record.By) is null)
        {
            context.Error("acceptance.author", $"Accepting principal {context.Record.By} has no principal record.");
            return;
        }

        RecordEnvelope? subject = context.Record.Subject is null ? null : context.Find(context.Record.Subject.Id);
        if (subject is null)
        {
            return;
        }

        foreach (string id in basis ?? [])
        {
            RecordEnvelope? review = context.RequireReference("basis", id, "review");
            if (review is not null && review.Subject?.Id != subject.Id)
            {
                context.Error("acceptance.basis", $"Review {id} is not a review of this subject.");
            }
        }

        if (BasisOutcomeFinding(context.Model, context.Record, context.Location) is Finding outcome)
        {
            // Existing acceptances keep their reading. The write boundary promotes this finding only for proposed records.
            context.Findings.Add(outcome);
        }

        bool sameAuthor = subject.By == context.Record.By;
        if (self is not null && self.Value != sameAuthor)
        {
            context.Error("acceptance.self", sameAuthor ? "The accepting principal authored the subject; 'self' must be true." : "The accepting principal did not author the subject; 'self' must be false.");
        }

        bool isOperator = context.HasRole(context.Record.By, Roles.Operator);
        RecordEnvelope? order = subject.Type == "work-order" ? subject : subject.Type == "result" ? WorkView.OrderOfResult(context.Model, subject) : null;
        if (subject.Type == "goal")
        {
            // Who accepts a goal is one rule (GoalRules.AccepterOf); the rest is the same for every goal (design/goals.md § 5).
            foreach ((string code, string message) in GoalRules.AcceptanceRefusals(context.Model, subject, context.Record.By, basis ?? [], context.Record))
            {
                context.Error(code, message);
            }
        }
        else if (order is not null)
        {
            if (WorkAuthorityRefusal(context.Model, context.Record.By, order, subject.Type == "result", sameAuthor, context.Record) is string refusal)
            {
                context.Error("acceptance.policy", refusal);
            }
        }
        else if (!isOperator)
        {
            context.Error("acceptance.policy", $"Acceptance of a {subject.Type} record is reserved to the operator.");
        }

        RecordEnvelope latest = context.Model.Latest(subject);
        if (context.Model.IsCurrent(context.Record) && latest.Id != subject.Id &&
            !WorkOrderRevisions.IsCurrentSubject(context.Model, context.Record.Subject, latest) && !ReleaseType.IsPublicationOf(context.Model, subject, latest))
        {
            context.Warning("acceptance.unresolved", "The subject was superseded after this acceptance; it accepts an earlier revision and needs reconsideration.");
        }
    }

    /// <summary>
    /// Why a principal may not accept a work order, or a result toward it, at a record's place, or null when it may: a milestone and a
    /// result toward one are the operator's to accept; ordinary work is the operator's, its author's own under the
    /// 'self-accept-ordinary-work' scope, or another principal's under 'accept-work'. From 0.9.4 status also reads an acceptance of a work
    /// order as accepting its result only when its author could have accepted that result by this rule (FIX-141).
    /// </summary>
    internal static string? WorkAuthorityRefusal(EstateModel model, string? by, RecordEnvelope order, bool result, bool sameAuthor, RecordEnvelope record)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(record);
        string kind = order.Body.TryGetProperty("kind", out System.Text.Json.JsonElement k) ? k.GetString() ?? "milestone" : "milestone";
        bool isOperator = model.HasRoleAt(by, Roles.Operator, record);
        if (kind == "milestone" && !isOperator)
        {
            return result ? "A result toward a milestone work order is accepted by the operator." : "A milestone work order is accepted by the operator.";
        }

        if (kind == "ordinary" && !isOperator && !(sameAuthor ? model.HasScopeAt(by, Scopes.SelfAcceptOrdinaryWork, record) : model.HasScopeAt(by, Scopes.AcceptWork, record)))
        {
            return sameAuthor ? "Self-acceptance of ordinary work needs the 'self-accept-ordinary-work' authority scope." : "Accepting another principal's work needs the 'accept-work' authority scope.";
        }

        return null;
    }

    /// <summary>
    /// Information when a principal other than the operator accepts on a basis review of the same subject whose outcome is not pass;
    /// null otherwise. The operator's acceptance may rest on any review, or on none.
    /// </summary>
    internal static Finding? BasisOutcomeFinding(EstateModel model, RecordEnvelope acceptance, string location)
    {
        if (acceptance.Subject is null || model.HasRoleAt(acceptance.By, Roles.Operator, acceptance) || !acceptance.Body.TryGetProperty("basis", out System.Text.Json.JsonElement basis)
            || basis.ValueKind != System.Text.Json.JsonValueKind.Array)
        {
            return null;
        }

        List<string> unpassed = [];
        foreach (System.Text.Json.JsonElement id in basis.EnumerateArray())
        {
            if (id.ValueKind == System.Text.Json.JsonValueKind.String && id.GetString() is string named && model.ById.TryGetValue(named, out RecordEnvelope? review)
                && review.Type == "review" && review.Subject?.Id == acceptance.Subject.Id && EstateModel.BodyString(review, "outcome") is string outcome && outcome != "pass")
            {
                unpassed.Add($"{named} ({outcome})");
            }
        }

        return unpassed.Count == 0 ? null : new(Severity.Info, BasisOutcomeCode, location + "#body.basis",
            $"A principal other than the operator accepts only on reviews that passed; basis review {string.Join(", ", unpassed)} did not pass.");
    }
}
