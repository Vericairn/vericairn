// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

/// <summary>A review of an exact record revision, with its independence stated honestly.</summary>
public sealed class ReviewType : IRecordType
{
    /// <inheritdoc />
    public string Name => "review";

    /// <inheritdoc />
    public string Summary => "A review of an exact subject revision. Independence is checked against who authored the subject: self, independent-agent, operator, or independent-person for repository instruction files without a commit range. A review of a goal is its evaluation: a verdict on each completion condition with the records it read, by a principal who authored none of the goal's steps. A review of a result with duties is signed duty evidence: it needs the expected current result hash and an admitted device whose key the runtime holds; a review of any other result needs neither, read list or not.";

    /// <inheritdoc />
    public string? SubjectType => null;

    /// <inheritdoc />
    public bool SubjectHashRequired => true;

    /// <inheritdoc />
    public IReadOnlyList<FieldDescription> Fields { get; } =
    [
        new("independence", "self|independent-agent|operator|independent-person", true, "self when the reviewer authored the subject; independent-agent for a different agent principal; operator for an operator; independent-person for a person who is neither an operator nor the resource author, on an instruction-file review without a commit range."),
        new("outcome", "pass|findings|fail", true, "The verdict."),
        new("summary", "string", true, "What was reviewed and how."),
        new("findings", "object[]", true, "severity (error|warning|info), summary, optional location; may be empty."),
        new("conditions", "object[]", false, "For a review of a goal, its evaluation, and only then: one entry per completion condition in the goal's order, each a verdict (" + string.Join('|', GoalRules.EvaluationVerdicts) + "), the reason and the records it read ({type, id, hash}); the outcome is pass when every verdict is met, fail when one is impossible, and findings otherwise.", 2),
        new("repositoryConfiguration", "object", false, "A human operator's signed review of the exact Git configuration of a repository resource, with the SHA-256 config and optional worktreeConfig hashes.", 3),
        new("read", "reference[]", false, "Unique exact evidence references for a result review. Optional, and never what makes a review duty evidence: a review of a result with duties is duty evidence with or without read, authored with the expected current result hash and an admitted-device signature; a review of a result without duties needs neither.", 3),
        new("range", "object", false, "For a person's review of a repository resource: base and head commits. The repository's one baseline omits base and supplies its root and remote (remote absent for a local repository).", 3),
        new("files", "object[]", false, "A person's review of a repository resource's instruction files, each with path, hash of its exact bytes and commit. An instruction-file review needs a presence-backed signature and a clean origin to count. Only reviews without a commit range may use independent-person.", 3),
        new("renderedHash", "hash", false, "Hash of the runtime's canonical rendering of what the presence-backed repository range review judges.", 3),
    ];

    /// <inheritdoc />
    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        BodyReader body = context.Body;
        DutyRecords.ReviewRead(context);
        string? independence = body.Enum("independence", true, "self", "independent-agent", "operator", "independent-person");
        string? outcome = body.Enum("outcome", true, "pass", "findings", "fail");
        body.Text("summary", true, 8000);
        IReadOnlyList<(BodyReader Reader, string? Verdict, int Read)>? conditions = body.Since(2, "conditions") ? Conditions(context, body.NestedArray("conditions", false, allowEmpty: false)) : null;
        foreach (BodyReader finding in body.NestedArray("findings", true, allowEmpty: true) ?? [])
        {
            finding.Enum("severity", true, "error", "warning", "info");
            finding.Text("summary", true, 2000);
            finding.Text("location", false, 500);
            finding.NoOtherKeys();
        }

        RecordEnvelope? subject = context.Record.Subject is null ? null : context.Find(context.Record.Subject.Id);
        RepositoryReviewRange.Validate(context, subject);
        bool instructions = RepositoryInstructionReview.Validate(context, subject, independence);
        if (body.Since(3, "renderedHash"))
        {
            string? rendered = body.Hash("renderedHash", false);
            if (rendered is not null && RepositoryReviewRange.Of(context.Record) is null)
                context.Error("review.range", "This version records a rendered hash only on a repository range review.");
        }

        BodyReader? configuration = body.Since(3, "repositoryConfiguration") ? body.Nested("repositoryConfiguration", false) : null;
        configuration?.Hash("config", true);
        configuration?.Hash("worktreeConfig", false);
        configuration?.NoOtherKeys();
        body.NoOtherKeys();
        RecordEnvelope? reviewer = context.Principal(context.Record.By);
        if (reviewer is null)
        {
            context.Error("review.author", $"Reviewing principal {context.Record.By} has no principal record.");
            return;
        }

        if (configuration is not null)
        {
            if (subject?.Type != "resource" || EstateModel.BodyString(subject, "kind") != "repository")
                context.Error("review.repository-configuration", "A Git configuration review names an exact repository resource revision.");
            if (EstateModel.BodyString(reviewer, "kind") != "human" || !context.HasRole(context.Record.By, Roles.Operator))
                context.Error("review.repository-configuration", "A Git configuration review is authored by a human operator.");
            if (context.Record.Signatures.Count == 0)
                context.Error("signature.required", "A Git configuration review requires an admitted-device signature from its human operator.");
        }

        if (subject is not null)
        {
            Evaluation(context, subject, conditions, outcome);
        }

        if (subject is null || independence is null || instructions)
        {
            return;
        }

        bool sameAuthor = subject.By == context.Record.By;
        string reviewerKind = reviewer.Body.TryGetProperty("kind", out System.Text.Json.JsonElement kind) ? kind.GetString() ?? string.Empty : string.Empty;
        string expected = sameAuthor ? "self" : context.HasRole(context.Record.By, Roles.Operator) ? "operator" : reviewerKind == "agent" ? "independent-agent" : "independent-agent";
        if (sameAuthor && independence != "self")
        {
            context.Error("review.independence", "The reviewer authored the subject, so independence must be 'self'.");
        }
        else if (!sameAuthor && independence == "self")
        {
            context.Error("review.independence", "The reviewer did not author the subject, so independence cannot be 'self'.");
        }
        else if (independence == "operator" && !context.HasRole(context.Record.By, Roles.Operator))
        {
            context.Error("review.independence", "Only an operator-role principal can record an operator review.");
        }
        else if (independence == "independent-agent" && reviewerKind != "agent")
        {
            context.Error("review.independence", $"'independent-agent' requires an agent principal; this reviewer is a {reviewerKind}. Expected '{expected}'.");
        }
    }

    /// <summary>An evaluation's verdicts: each condition's verdict, reason and the records it read, at the hashes it pins.</summary>
    private static List<(BodyReader Reader, string? Verdict, int Read)>? Conditions(ValidationContext context, IReadOnlyList<BodyReader>? conditions)
    {
        if (conditions is null)
        {
            return null;
        }

        var verdicts = new List<(BodyReader Reader, string? Verdict, int Read)>();
        foreach (BodyReader condition in conditions)
        {
            string? verdict = condition.Enum("verdict", true, GoalRules.EvaluationVerdicts);
            condition.Text("reason", true, 4000);
            IReadOnlyList<BodyReader>? read = condition.NestedArray("read", true, allowEmpty: true);
            condition.NoOtherKeys();
            foreach (BodyReader reference in read ?? [])
            {
                RecordReference? parsed = RecordParser.ParseReference(reference.Element, reference.Location, context.BodyFindings);
                if (parsed is not null && context.RequireReference("conditions.read", parsed.Id, parsed.Type) is RecordEnvelope target && parsed.Hash is not null && parsed.Hash != target.ComputedHash)
                {
                    reference.RelationshipError("review.read", "hash", $"Record {parsed.Id} does not have the pinned hash; an evaluation names the exact records it read.");
                }
            }

            verdicts.Add((condition, verdict, read?.Count ?? 0));
        }

        return verdicts;
    }

    /// <summary>
    /// A review of a goal is its evaluation (the estate's design/goals.md § 5): a verdict on each completion condition with the
    /// records it read, an outcome that follows from the verdicts, and an evaluator who authored none of the goal's steps.
    /// </summary>
    private static void Evaluation(ValidationContext context, RecordEnvelope subject, IReadOnlyList<(BodyReader Reader, string? Verdict, int Read)>? conditions, string? outcome)
    {
        if (subject.Type != "goal")
        {
            if (conditions is not null)
            {
                context.Error("review.conditions", "Only an evaluation of a goal gives a verdict per condition.");
            }

            return;
        }

        List<JsonElement> completion = subject.Body.TryGetProperty("completion", out JsonElement c) && c.ValueKind == JsonValueKind.Array ? c.EnumerateArray().ToList() : [];
        if (conditions is null)
        {
            context.Error("review.conditions", "A review of a goal is its evaluation and gives a verdict for each of its conditions.");
        }
        else if (conditions.Count != completion.Count)
        {
            context.Error("review.conditions", $"The goal has {completion.Count} completion conditions, and the evaluation gives {conditions.Count} verdicts; it gives one for each, in order.");
        }

        foreach (((BodyReader reader, string? verdict, int read), int index) in (conditions ?? []).Select((v, i) => (v, i)))
        {
            bool evidence = index < completion.Count && completion[index].ValueKind == JsonValueKind.Object && completion[index].TryGetProperty("evidence", out _);
            if (evidence && verdict == "met" && read == 0)
            {
                reader.Error("review.read", "read", "An evidence condition found met names the records the evaluator read.");
            }
        }

        if (outcome is not null && conditions is not null && conditions.All(v => v.Verdict is not null))
        {
            string expected = conditions.All(v => v.Verdict == "met") ? "pass" : conditions.Any(v => v.Verdict == "impossible") ? "fail" : "findings";
            if (outcome != expected)
            {
                context.Error("review.outcome", $"An evaluation's outcome follows its verdicts: {expected}, not {outcome}.");
            }
        }

        if (GoalRules.StepAuthors(context.Model, subject, context.Record).Contains(context.Record.By))
        {
            context.Error("review.evaluator", "A goal is evaluated by a principal other than any step's author; this principal authored one of its steps.");
        }
    }
}
