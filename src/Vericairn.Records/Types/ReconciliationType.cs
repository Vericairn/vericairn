// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

/// <summary>Settles divergent revisions of one record (two clones each superseded it) by keeping one successor and withdrawing the others.</summary>
public sealed class ReconciliationType : IRecordType
{
    /// <inheritdoc />
    public string Name => "reconciliation";

    /// <inheritdoc />
    public string Summary => "Settles divergent revisions of one record by keeping one successor and withdrawing the others. Communication scopes also permit their owner to settle independent first profiles at that exact scope. Nothing is deleted.";

    /// <inheritdoc />
    public string? SubjectType => null;

    /// <inheritdoc />
    public bool SubjectHashRequired => false;

    /// <inheritdoc />
    public IReadOnlyList<FieldDescription> Fields { get; } =
    [
        new("kept", "ulid", true, "The successor of the subject that remains current, or the chosen first communication profile at that scope."),
        new("withdrawn", "ulid[]", true, "The other successors of the subject (or first communication profiles at the same scope), withdrawn in favor of the kept one."),
        new("note", "string", true, "Why this one is kept and what, if anything, from the others must be carried into a later revision."),
        new("policyAuthority", "reference", false, "Exact bounded grant used to reconcile policy or exception history; no generic engineering grant substitutes.", 3),
    ];

    /// <inheritdoc />
    public void Validate(ValidationContext context) => Validate(context, checkedChangeConversion: true);

    internal static void ValidateBeforeCheckedChangeUpgrade(ValidationContext context) => Validate(context, checkedChangeConversion: false);

    private static void Validate(ValidationContext context, bool checkedChangeConversion)
    {
        ArgumentNullException.ThrowIfNull(context);
        BodyReader body = context.Body;
        string? kept = body.Ulid("kept", true);
        IReadOnlyList<string>? withdrawn = body.StringArray("withdrawn", true, allowEmpty: false, maxItemLength: Identity.Ulid.Length);
        body.Text("note", true, 4000);
        RecordEnvelope? subject = context.Find(context.Record.Subject?.Id);
        bool policy = subject?.Type is "estate-policy" or "policy-exception" or "writing-exception";
        bool policyGrant = subject?.Type == "authority" && PolicyAuthority.IsPolicyGrant(context.Model, subject);
        bool policyFormat = body.Since(3, "policyAuthority");
        if (policy)
        {
            if (!policyFormat) context.BodyError("policy.format", "Reconciling a policy or exception requires record format 3 and its bounded authority rules.");
            PolicyAuthority.Reconcile(context, subject!, context.Find(kept));
        }
        else if (policyFormat && body.Has("policyAuthority")) body.Error("policy.authority", "policyAuthority", "Only policy and exception reconciliation uses this grant.");
        if (policyGrant && !policyFormat) context.BodyError("policy.format", "Reconciling bounded policy authority requires record format 3.");
        body.Allow("policyAuthority");
        body.NoOtherKeys();
        bool communication = subject?.Type is "communication-setting" or "communication-delegation";
        // From 0.9.2 (FIX-100), operations recorded independently under one identity, such as two runtimes' concurrent intents, are
        // settled like independent first communication profiles: one kept current, the others closed with the settling principal's note.
        bool identity = SettlesIdentity(context.Model, context.Record);
        // From 0.9.4 (GOAL-07), assignments recorded independently for one occurrence of a standing agent, as two clones' merge leaves them,
        // are settled the same way: one kept, the others withdrawn, so the key is held by one assignment again.
        bool occurrence = SettlesOccurrence(context.Model, context.Record);
        if (context.Principal(context.Record.By) is null)
        {
            context.Error("reconciliation.author", $"Reconciling principal {context.Record.By} has no principal record.");
        }
        else if (policy)
        {
            // The bounded policy check above replaces the general engineering permission.
        }
        else if (policyGrant)
        {
            if (!PolicyAuthority.OperatorAt(context.Model, context.Record)) context.Error("policy.authority", "Only the operator reconciles bounded policy grants and their revocations.");
        }
        else if (checkedChangeConversion && subject is { Type: "product" } && CheckedChangeUpgrade.ReadsList(context.Model.Manifest?.Describe())
            && CheckedChangeUpgrade.WasPinnedLegacyHead(context.Model, subject))
        {
            if (!context.CheckingBody && CheckedChangeUpgrade.ReconciliationProblem(context.Model, context.Record, subject, withdrawn) is string problem)
                context.Error(CheckedChangeUpgrade.ReconciliationCode, problem);
        }
        else if (occurrence)
        {
            // The authority that assigns work settles which assignment of an occurrence stands; administration alone does not.
            if (!context.HasRole(context.Record.By, Roles.Operator) && !context.HasScope(context.Record.By, Scopes.LocalEngineering))
            {
                context.Error("reconciliation.author", "Assignments of one occurrence are settled by the operator or under the 'local-engineering' scope, the authority that assigns work.");
            }
        }
        else if (identity)
        {
            // The authority that records an operation settles which one of several stands; administration alone does not.
            if (!context.HasRole(context.Record.By, Roles.Operator) && !context.HasScope(context.Record.By, Scopes.LocalEngineering))
            {
                context.Error("reconciliation.author", "Operations sharing an identity are settled by the operator or under the 'local-engineering' scope, the authority that records operations.");
            }
        }
        else if (communication)
        {
            // Choosing a branch changes the effective preference or consent just as a direct edit does.
            bool allowed = EstateModel.BodyString(subject!, "scope") == "estate"
                ? context.HasRole(context.Record.By, Roles.Operator) || context.HasScope(context.Record.By, Scopes.Administer)
                : context.Record.By == EstateModel.BodyString(subject!, "recipient");
            if (!allowed)
            {
                context.Error("communication.authority", "Only the recipient reconciles their personal communication choices or delegations; estate defaults require administration.");
            }
        }
        else if (!context.HasRole(context.Record.By, Roles.Operator) && !context.HasScope(context.Record.By, Scopes.Administer) && !context.HasScope(context.Record.By, Scopes.LocalEngineering))
        {
            context.Error("reconciliation.author", "Divergent revisions are reconciled by the operator or under the 'administer' or 'local-engineering' scope.");
        }

        string? subjectId = context.Record.Subject?.Id;
        if (subjectId is null || kept is null || withdrawn is null)
        {
            return;
        }

        if (identity)
        {
            SettledIdentity(context, subject!, withdrawn.Append(kept).ToList());
        }

        if (occurrence)
        {
            SettledOccurrence(context, subject!, withdrawn.Append(kept).ToList(), kept);
        }

        foreach (string id in identity || occurrence ? [] : withdrawn.Append(kept))
        {
            RecordEnvelope? successor = context.Find(id);
            if (successor is null)
            {
                context.Error("reconciliation.successor", $"{id} does not exist.");
            }
            else if (communication && !CommunicationSettingType.SameScope(subject!, successor))
            {
                context.Error("reconciliation.successor", $"{id} is not the same communication scope as {subjectId}.");
            }
            else if (successor.Supersedes != subjectId && !(communication && subject!.Supersedes is null && successor.Supersedes is null))
            {
                context.Error("reconciliation.successor", $"{id} does not supersede the subject {subjectId}; a reconciliation settles only direct successors of one record.");
            }
        }

        if (withdrawn.Contains(kept, StringComparer.Ordinal))
        {
            context.BodyError("reconciliation.kept", "The kept successor cannot also be withdrawn.");
        }
    }

    /// <summary>
    /// Whether a reconciliation settles operations recorded independently under one identity (FIX-100): its subject is an operation and
    /// none of the records it keeps or withdraws is a revision of that subject. Such a settlement is signed, as policy reconciliations are.
    /// </summary>
    internal static bool SettlesIdentity(EstateModel model, RecordEnvelope reconciliation)
    {
        if (reconciliation.Type != "reconciliation" || reconciliation.Subject is not { } reference || !model.ById.TryGetValue(reference.Id, out RecordEnvelope? subject)
            || subject.Type != "operation")
        {
            return false;
        }

        List<string> named = Named(reconciliation);
        return named.Count > 0 && named.All(id => !model.ById.TryGetValue(id, out RecordEnvelope? record) || record.Supersedes != subject.Id);
    }

    /// <summary>
    /// Whether a reconciliation settles assignments recorded independently for one occurrence (from 0.9.4, GOAL-07): its subject is an
    /// assignment naming an occurrence and none of the records it keeps or withdraws is a revision of that subject.
    /// </summary>
    internal static bool SettlesOccurrence(EstateModel model, RecordEnvelope reconciliation)
    {
        if (reconciliation.Type != "reconciliation" || reconciliation.Subject is not { } reference || !model.ById.TryGetValue(reference.Id, out RecordEnvelope? subject)
            || subject.Type != "assignment" || Estate.StandingAgents.KeyOf(subject) is null)
        {
            return false;
        }

        List<string> named = Named(reconciliation);
        return named.Count > 0 && named.All(id => !model.ById.TryGetValue(id, out RecordEnvelope? record) || record.Supersedes != subject.Id);
    }

    // Every record kept or withdrawn is an assignment naming the subject's occurrence, the latest revision of its own chain, and no two of
    // them are revisions of one assignment. It settles a real duplicate only, as standing.duplicate reports one: two or more of them hold
    // the key when it is recorded (recorded before it, withdrawn by no earlier reconciliation, and not stranded, since a stranded
    // assignment holds nothing), and the one kept is one of those, so the key stays held and a settled occurrence stays settled.
    private static void SettledOccurrence(ValidationContext context, RecordEnvelope subject, List<string> named, string kept)
    {
        string? key = Estate.StandingAgents.KeyOf(subject);
        var chains = new HashSet<string>(StringComparer.Ordinal);
        var holders = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in named)
        {
            RecordEnvelope? record = context.Find(id);
            if (record is null)
            {
                context.Error("reconciliation.successor", $"{id} does not exist.");
            }
            else if (record.Type != "assignment" || Estate.StandingAgents.KeyOf(record) != key)
            {
                context.Error("reconciliation.occurrence", $"{id} is not an assignment of occurrence {key}; a reconciliation settles only the assignments of the subject's occurrence.");
            }
            else if (context.Model.OfType("assignment").Any(a => a.Supersedes == id))
            {
                context.Error("reconciliation.occurrence", $"{id} is an earlier revision of its assignment; name the assignment's latest revision.");
            }
            else if (!chains.Add(context.Model.Chain(record)[0]))
            {
                context.Error("reconciliation.occurrence", $"{id} revises an assignment the reconciliation already names; it settles independent assignments, one revision each.");
            }
            else if (HoldsAt(context, record))
            {
                holders.Add(id);
            }
        }

        if (holders.Count < 2)
        {
            context.Error("reconciliation.occurrence", $"Occurrence {key} is held by {holders.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)} of the assignments named, not a duplicate: a reconciliation settles an occurrence only while two or more current assignments that are not stranded hold its key.");
        }
        else if (!holders.Contains(kept))
        {
            context.Error("reconciliation.occurrence", $"{kept} does not hold occurrence {key}: it is stranded, withdrawn or later than this reconciliation, and the kept assignment is one that holds the key.");
        }
    }

    // An assignment holds its occurrence's key when a reconciliation is recorded: recorded before it, withdrawn by no earlier
    // reconciliation, and not stranded as the records then stood.
    private static bool HoldsAt(ValidationContext context, RecordEnvelope assignment)
    {
        RecordEnvelope reconciliation = context.Record;
        bool withdrawn = context.Model.OfType("reconciliation").Any(r => r.Id != reconciliation.Id && Estate.GoalRules.Before(r, reconciliation)
            && EstateModel.BodyString(r, "kept") != assignment.Id && Named(r).Contains(assignment.Id, StringComparer.Ordinal));
        return Estate.GoalRules.Before(assignment, reconciliation) && !withdrawn && !Estate.Routing.Stranded(context.Model, assignment, context.Model.Chain(assignment), reconciliation);
    }

    // Every record kept or withdrawn names an operation under the subject's identity, the latest revision of its own operation, and
    // no two of them revise one operation: they are independent current records, and nothing else is settled this way.
    private static void SettledIdentity(ValidationContext context, RecordEnvelope subject, List<string> named)
    {
        string? identity = EstateModel.BodyString(subject, "identity");
        var operations = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in named)
        {
            RecordEnvelope? record = context.Find(id);
            if (record is null)
            {
                context.Error("reconciliation.successor", $"{id} does not exist.");
            }
            else if (record.Type != "operation" || identity is null || EstateModel.BodyString(record, "identity") != identity)
            {
                context.Error("reconciliation.identity", $"{id} is not an operation under identity {identity}; a reconciliation settles only operations that share the subject's identity.");
            }
            else if (context.Model.OfType("operation").Any(o => o.Supersedes == id))
            {
                context.Error("reconciliation.identity", $"{id} is an earlier revision of its operation; name the operation's latest revision.");
            }
            else if (!operations.Add(context.Model.Chain(record)[0]))
            {
                context.Error("reconciliation.identity", $"{id} revises an operation the reconciliation already names; it settles independent operations, one revision each.");
            }
        }
    }

    private static List<string> Named(RecordEnvelope reconciliation)
    {
        var named = new List<string>();
        if (EstateModel.BodyString(reconciliation, "kept") is string kept) named.Add(kept);
        if (reconciliation.Body.TryGetProperty("withdrawn", out JsonElement withdrawn) && withdrawn.ValueKind == JsonValueKind.Array)
        {
            named.AddRange(withdrawn.EnumerateArray().Where(w => w.ValueKind == JsonValueKind.String).Select(w => w.GetString()!));
        }

        return named;
    }
}
