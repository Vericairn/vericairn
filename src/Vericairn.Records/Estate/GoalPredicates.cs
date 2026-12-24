// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.ObjectModel;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Estate;

/// <summary>
/// The record-predicate language of a goal's completion conditions and its evaluator (the estate's design/goals.md § 5): a predicate
/// counts the current records of one type that match it and holds when the count is within its bounds. A record matches when it is
/// about the predicate's subject (any revision of it), belongs to its product (living documents), has every body field it names
/// equal to the string it gives (a field may be a dotted path into nested objects, such as placement.carrier), and is in the state it names, the state status derives. A
/// predicate over the work orders placed in a carrier never counts the carrier itself. Without bounds a predicate asks that at
/// least one record match. Every verdict is met, not-met or unknown, the last when the records cannot decide it here, and names the
/// records it read at their exact hashes.
/// </summary>
public static class GoalPredicates
{
    /// <summary>A predicate's verdicts.</summary>
    public static readonly ImmutableArray<string> Verdicts = ["met", "not-met", "unknown"];

    /// <summary>The states a predicate may name, by record type: the states status derives for records of that type.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> States { get; } = new ReadOnlyDictionary<string, IReadOnlyList<string>>(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
    {
        ["ask"] = ["open", "notified", "withdrawn", "answered"],
        ["living-document"] = ["current", "due"],
        ["work-order"] = ["planned", "active", "paused", "submitted", "retired", "accepted", "accepted (earlier revision)"],
    });

    private enum Match
    {
        No,
        Yes,
        Undecided,
    }

    /// <summary>A condition's verdict: met, not-met or unknown; why, in words; and the records it read, each at its exact hash.</summary>
    /// <param name="Value">met, not-met or unknown.</param>
    /// <param name="Reason">Why, in words.</param>
    /// <param name="Read">The records the verdict read, oldest first.</param>
    public sealed record Verdict(string Value, string Reason, IReadOnlyList<RecordReference> Read);

    /// <summary>
    /// Evaluates one completion condition from the current records: a record predicate gets its verdict here; an evidence statement is
    /// unknown here, since an evaluator who did none of the work judges it.
    /// </summary>
    public static Verdict Evaluate(EstateModel model, JsonElement condition)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (condition.ValueKind == JsonValueKind.Object && condition.TryGetProperty("record", out JsonElement predicate))
        {
            return EvaluatePredicate(model, predicate);
        }

        string check = Text(condition, "check") ?? "how it is shown is not stated";
        return new Verdict("unknown", $"An evidence statement, judged by an evaluator who did none of the work: {check}", []);
    }

    /// <summary>Evaluates a record predicate from the current records.</summary>
    public static Verdict EvaluatePredicate(EstateModel model, JsonElement predicate) => Count(model, predicate, null).Verdict;

    /// <summary>
    /// Evaluates a record predicate counting toward its minimum only the matching records a rule admits, such as a reserved act's done
    /// predicates, which count only the records of a principal who holds the act (the estate's design/flow.md § 8). Every matching
    /// record still counts toward its maximum, and the reason names those not admitted, so a refusal never makes a predicate hold.
    /// </summary>
    public static Verdict EvaluatePredicate(EstateModel model, JsonElement predicate, Func<RecordEnvelope, bool>? admit) => Count(model, predicate, admit).Verdict;

    /// <summary>
    /// The current records a record predicate counts, oldest first: those it decides match, without those it cannot decide here. A
    /// flow step's record outputs are the newest of these of the output's type (the estate's design/flow.md § 5).
    /// </summary>
    public static IReadOnlyList<RecordEnvelope> Matching(EstateModel model, JsonElement predicate)
    {
        ArgumentNullException.ThrowIfNull(model);
        return Count(model, predicate, null).Matches;
    }

    /// <summary>The current records a record predicate counts that a rule admits, oldest first; every record when no rule is given.</summary>
    public static IReadOnlyList<RecordEnvelope> Matching(EstateModel model, JsonElement predicate, Func<RecordEnvelope, bool>? admit)
    {
        ArgumentNullException.ThrowIfNull(model);
        return Count(model, predicate, admit).Matches;
    }

    /// <summary>
    /// Evaluates a record predicate over the current records made at or before a time (from 0.9.4, PROC-19): a decision transition's rule
    /// reads the records as they stood when its step was ready, so a record made later never changes a decision already taken. A state
    /// the predicate names is read as status derives it now.
    /// </summary>
    internal static Verdict EvaluatePredicate(EstateModel model, JsonElement predicate, DateTimeOffset asOf) => Count(model, predicate, null, asOf).Verdict;

    /// <summary>
    /// Evaluates a record predicate as of a time over only the records given, each read at the content it has (from 0.9.4, PROC-19): a
    /// recorded rule decision is evaluated again over the records it names, so a record made later, or left out of them, never changes
    /// what it shows. A state the predicate names is read as status derives it now.
    /// </summary>
    internal static Verdict EvaluatePredicate(EstateModel model, JsonElement predicate, DateTimeOffset asOf,
        IReadOnlyCollection<RecordEnvelope> within, bool legacyWorkOrderCutoff = false) =>
        Count(model, predicate, null, asOf, within, legacyWorkOrderCutoff: legacyWorkOrderCutoff).Verdict;

    /// <summary>
    /// The records a predicate counts among as of a time, before any state is read (from 0.9.4, PROC-19): the current records of its type
    /// made at or before it that match its subject, product and fields, which a recorded rule decision names among the records it read.
    /// </summary>
    internal static IReadOnlyList<RecordEnvelope> Candidates(EstateModel model, JsonElement predicate, DateTimeOffset asOf)
    {
        ArgumentNullException.ThrowIfNull(model);
        return Text(predicate, "type") is string type && RecordTypeRegistry.Find(type) is not null ? Select(model, predicate, type, asOf, null) : [];
    }

    internal enum PlacedWorkChange
    {
        Accept,
        ChangeState,
        MovePlacement,
    }

    internal sealed record PlacedWorkBlocker(RecordEnvelope Order, string State, PlacedWorkChange Change, string? TargetState = null,
        RecordReference? EarlierRevision = null)
    {
        internal string Action => Change switch
        {
            PlacedWorkChange.Accept when EarlierRevision is { Type: "result" } result => $"Accept the earlier result {result.Id}",
            PlacedWorkChange.Accept when EarlierRevision is not null => $"Accept the earlier revision {EarlierRevision.Id}",
            PlacedWorkChange.Accept => "Accept the current revision",
            PlacedWorkChange.MovePlacement => "Move the placement out of this carrier",
            PlacedWorkChange.ChangeState when TargetState is not null => $"Change the work state to {TargetState}",
            PlacedWorkChange.ChangeState when State == "submitted" => "Change the work state from submitted, for example by accepting the current revision",
            _ => $"Change the work state from {State}",
        };
    }

    /// <summary>A candidate filter applies to both count bounds and any waiting work. Admission limits what counts toward the minimum.</summary>
    internal static (Verdict Verdict, IReadOnlyList<RecordEnvelope> Matches, IReadOnlyList<PlacedWorkBlocker> WaitingWork) Count(
        EstateModel model, JsonElement predicate, Func<RecordEnvelope, bool>? admit, DateTimeOffset? asOf = null,
        IReadOnlyCollection<RecordEnvelope>? within = null, Func<RecordEnvelope, bool>? filter = null, bool includeWaitingWork = false,
        bool legacyWorkOrderCutoff = false)
    {
        ArgumentNullException.ThrowIfNull(model);
        string? type = Text(predicate, "type");
        if (type is null || RecordTypeRegistry.Find(type) is null)
        {
            return (new Verdict("unknown", $"The predicate names no record type this build reads ({type ?? "none"}).", []), [], []);
        }

        string? state = Text(predicate, "state");
        (long min, long? max) = Bounds(predicate);
        List<(string Name, string Value)> fields = Fields(predicate);
        List<RecordEnvelope> candidates = Select(model, predicate, type, asOf, within, fields, filter);

        // A rule's admission judges the record of an act itself; a derived state rests on other records, the act's or not, so a
        // predicate that names one never holds under a rule (a reserved step's done predicates name no state: FlowContract).
        if (admit is not null && state is not null)
        {
            return (new Verdict("not-met", $"{DescribePredicate(predicate)}: a state rests on other records than those counted, so it cannot show whose act made it true.", candidates.Select(r => r.Reference).ToList()), [], []);
        }

        var read = new List<RecordEnvelope>(candidates);
        var matches = new List<RecordEnvelope>();
        var undecided = new List<(RecordEnvelope Record, string Why)>();
        var details = new List<string>();
        StateReader? states = state is null ? null : new(model, type, legacyWorkOrderCutoff);
        foreach (RecordEnvelope candidate in candidates)
        {
            if (states is null || state is null)
            {
                matches.Add(candidate);
                continue;
            }

            (Match match, IReadOnlyList<RecordEnvelope> basis, string? detail) = states.Matches(candidate, state);
            read.AddRange(basis);
            if (match == Match.Yes)
            {
                matches.Add(candidate);
                if (detail is not null)
                {
                    details.Add(detail);
                }
            }
            else if (match == Match.Undecided)
            {
                undecided.Add((candidate, detail ?? candidate.Id));
            }
        }

        // A rule's refusal lowers only what counts toward the minimum: every matching record still counts toward the maximum.
        List<RecordEnvelope> refused = admit is null ? [] : matches.Where(m => !admit(m)).ToList();
        List<RecordEnvelope> admitted = refused.Count == 0 ? matches : matches.Where(m => admit!(m)).ToList();
        long undecidedAdmitted = admit is null ? undecided.Count : undecided.Count(u => admit(u.Record));
        long known = admitted.Count;
        long possible = matches.Count + undecided.Count;
        string value = known >= min && (max is null || possible <= max) ? "met" : known + undecidedAdmitted < min || (max is not null && matches.Count > max) ? "not-met" : "unknown";
        var reason = new StringBuilder();
        reason.Append(DescribePredicate(predicate)).Append(": ").Append(Count(admitted, undecided.Count > 0));
        if (undecided.Count > 0)
        {
            reason.Append(", and ").Append(undecided.Count.ToString(CultureInfo.InvariantCulture)).Append(" more cannot be decided here (").Append(string.Join("; ", undecided.Select(u => u.Why))).Append(')');
        }

        if (refused.Count > 0)
        {
            reason.Append(", and ").Append(refused.Count.ToString(CultureInfo.InvariantCulture)).Append(refused.Count == 1 ? " more was" : " more were")
                .Append(" recorded by a principal who does not hold the act, which does not count (").Append(string.Join(", ", refused.Select(r => r.Id))).Append(')');
        }

        reason.Append("; ").Append(Bound(min, max)).Append('.');
        foreach (string detail in details)
        {
            reason.Append(' ').Append(detail).Append('.');
        }

        IReadOnlyList<RecordReference> references = read
            .GroupBy(r => r.Id, StringComparer.Ordinal).Select(g => g.First())
            .OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal)
            .Select(r => r.Reference).ToList();
        List<PlacedWorkBlocker> waiting = [];
        if (includeWaitingWork && value == "not-met" && type == "work-order" && fields.Any(f => f.Name == PlacementCarrier))
        {
            if (max is long limit && matches.Count > limit)
            {
                // All matches still count. A currently accepted match never becomes a waiting row.
                // Changing state cannot clear an unqualified maximum. Its matching orders must leave the carrier.
                StateReader workStates = states ?? new StateReader(model, type);
                PlacedWorkChange change = state switch
                {
                    null or "retired" => PlacedWorkChange.MovePlacement,
                    "accepted (earlier revision)" => PlacedWorkChange.Accept,
                    _ => PlacedWorkChange.ChangeState,
                };
                waiting.AddRange(matches.Select(order => (Order: order, State: workStates.WorkOrderState(order)))
                    .Where(work => work.State != "accepted")
                    .Select(work => new PlacedWorkBlocker(work.Order, work.State, change)));
            }
            else if (state is not null && states is not null && known < min)
            {
                // Use the same candidates and derived states as the verdict. For an earlier-acceptance minimum, status
                // identifies an exact earlier subject whose acceptance would put the order in that state.
                foreach (RecordEnvelope order in candidates)
                {
                    string derived = states.WorkOrderState(order);
                    PlacedWorkBlocker? blocker = (state, derived) switch
                    {
                        _ when derived == "accepted" || derived == state => null,
                        ("accepted", _) => new(order, derived, PlacedWorkChange.Accept, state),
                        ("accepted (earlier revision)", _) => EstateStatus.EarlierAcceptanceSubject(model, order) is { } earlier
                            ? new(order, derived, PlacedWorkChange.Accept, state, earlier) : null,
                        (_, not "accepted (earlier revision)") => new(order, derived, PlacedWorkChange.ChangeState, state),
                        _ => null,
                    };
                    if (blocker is not null)
                    {
                        waiting.Add(blocker);
                    }
                }
            }
        }

        return (new Verdict(value, reason.ToString(), references), admitted, waiting);
    }

    /// <summary>
    /// The records of a type a predicate counts among, oldest first: the current ones, or only those given, about its subject (any revision
    /// of it), of its product, with its fields, made at or before a time when one is given, and never a carrier among its own work.
    /// </summary>
    private static List<RecordEnvelope> Select(EstateModel model, JsonElement predicate, string type, DateTimeOffset? asOf,
        IReadOnlyCollection<RecordEnvelope>? within, List<(string Name, string Value)>? fields = null, Func<RecordEnvelope, bool>? filter = null)
    {
        string? subject = Text(predicate, "subject");
        string? subjectHash = Text(predicate, "subjectHash");
        string? product = Text(predicate, "product");
        fields ??= Fields(predicate);
        // A subject is followed across its revisions, as a product is: by the first record of its chain.
        string? subjectIdentity = subject is null ? null : LivingDocuments.ProductIdentity(model, subject);
        List<RecordEnvelope> candidates = (within is null ? model.Current(type) : within.Where(r => r.Type == type))
            .Where(r => subjectIdentity is null || (r.Subject is not null && LivingDocuments.ProductIdentity(model, r.Subject.Id) == subjectIdentity))
            .Where(r => subjectHash is null || r.Subject?.Hash == subjectHash)
            .Where(r => product is null || (type == "living-document" && LivingDocuments.NamesProduct(model, r, product)))
            .Where(r => fields.All(f => FieldString(r, f.Name) == f.Value))
            .Where(r => asOf is null || r.AtTime <= asOf)
            .DistinctBy(r => r.Id)
            .Where(r => filter is null || filter(r))
            .OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToList();

        // From 0.9.4 (OPS-22) an optional request is a possible todo and never holds a goal's evaluation: a predicate over requests counts none.
        if (type == "operator-request")
        {
            candidates.RemoveAll(r => OperatorRequests.IsOptional(model, r));
        }

        // A work order can itself be a carrier. A predicate over its placed work leaves the carrier out by its original identity.
        if (type == "work-order" && fields.FirstOrDefault(f => f.Name == PlacementCarrier).Value is string carrier)
        {
            string identity = LivingDocuments.ProductIdentity(model, carrier);
            candidates.RemoveAll(r => model.Chain(r)[0] == identity);
        }

        return candidates;
    }

    /// <summary>
    /// A body field's string value as a predicate compares it: a top-level field, or a dotted path into nested objects, such as
    /// placement.carrier, target.version or facts.version; null when it is absent or not a string. A record body never has a key with a
    /// dot in it, so a top-level field and a path never collide.
    /// </summary>
    public static string? FieldString(RecordEnvelope record, string name)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(name);
        if (EstateModel.BodyString(record, name) is string value)
        {
            return value;
        }

        string[] parts = name.Split('.');
        if (parts.Length is < 2 or > MaximumPathDepth || parts.Any(p => p.Length == 0))
        {
            return null;
        }

        JsonElement current = record.Body;
        foreach (string part in parts)
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(part, out current))
            {
                return null;
            }
        }

        return current.ValueKind == JsonValueKind.String ? current.GetString() : null;
    }

    /// <summary>The deepest dotted field path a predicate names.</summary>
    public const int MaximumPathDepth = 8;

    /// <summary>The field by which a predicate counts the work orders placed in a carrier, which never counts the carrier itself.</summary>
    private const string PlacementCarrier = "placement.carrier";

    /// <summary>A completion condition in words: what a record predicate counts and its bounds, or an evidence statement and its check.</summary>
    public static string Describe(JsonElement condition)
    {
        if (condition.ValueKind == JsonValueKind.Object && condition.TryGetProperty("record", out JsonElement predicate))
        {
            (long min, long? max) = Bounds(predicate);
            return $"{DescribePredicate(predicate)}: {Bound(min, max)}";
        }

        return Text(condition, "evidence") is string evidence ? $"{evidence} (shown by: {Text(condition, "check") ?? "not stated"})" : "an unreadable condition";
    }

    /// <summary>What a record predicate counts, in words: its type, subject, product, fields and state.</summary>
    public static string DescribePredicate(JsonElement predicate)
    {
        var text = new StringBuilder().Append(Text(predicate, "type") ?? "?").Append(" records");
        if (Text(predicate, "subject") is string subject)
        {
            text.Append(" about ").Append(subject);
        }

        if (Text(predicate, "product") is string product)
        {
            text.Append(" of product ").Append(product);
        }

        List<(string Name, string Value)> fields = Fields(predicate);
        if (fields.Count > 0)
        {
            text.Append(" with ").Append(string.Join(" and ", fields.Select(f => $"{f.Name} {f.Value}")));
        }

        if (Text(predicate, "state") is string state)
        {
            text.Append(" that are ").Append(state);
        }

        return text.ToString();
    }

    /// <summary>The bounds a predicate states: without either, at least one; a maximum alone leaves the minimum at zero.</summary>
    internal static (long Min, long? Max) Bounds(JsonElement predicate)
    {
        long? min = Number(predicate, "min");
        long? max = Number(predicate, "max");
        return (min ?? (max is null ? 1 : 0), max);
    }

    private static string Bound(long min, long? max) => (min, max) switch
    {
        (0, null) => "any number is allowed",
        (1, null) => "at least one is required",
        (_, null) => $"at least {min} are required",
        (0, 0) => "none is allowed",
        (0, _) => $"at most {max} {(max == 1 ? "is" : "are")} allowed",
        (_, _) when min == max => $"exactly {min} {(min == 1 ? "is" : "are")} required",
        _ => $"{min} to {max} are required",
    };

    private static string Count(List<RecordEnvelope> matches, bool forCertain)
    {
        string certainly = forCertain ? " for certain" : string.Empty;
        return matches.Count switch
        {
            0 => $"no current record matches{certainly}",
            1 => $"1 current record matches{certainly} ({matches[0].Id})",
            _ => $"{matches.Count.ToString(CultureInfo.InvariantCulture)} current records match{certainly} ({string.Join(", ", matches.Select(m => m.Id))})",
        };
    }

    private static List<(string Name, string Value)> Fields(JsonElement predicate) =>
        predicate.ValueKind == JsonValueKind.Object && predicate.TryGetProperty("fields", out JsonElement fields) && fields.ValueKind == JsonValueKind.Object
            ? fields.EnumerateObject().Select(f => (f.Name, f.Value.ValueKind == JsonValueKind.String ? f.Value.GetString() ?? string.Empty : f.Value.GetRawText())).ToList()
            : [];

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : null;

    private static RecordEnvelope? Newest(IEnumerable<RecordEnvelope> records) =>
        records.OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).LastOrDefault();

    /// <summary>
    /// The derived state of the records of one type, as status shows it, with the records each state rests on: a work order's latest
    /// status and acceptance; an ask's answering decisions; a living document's clearance and the records that made it due.
    /// </summary>
    private sealed class StateReader
    {
        private readonly EstateModel model;
        private readonly Dictionary<string, string> workOrders = new(StringComparer.Ordinal);
        private readonly Dictionary<string, LivingDocuments.State> documents = new(StringComparer.Ordinal);

        public StateReader(EstateModel model, string type, bool legacyWorkOrderCutoff = false)
        {
            this.model = model;
            if (type == "work-order")
            {
                foreach (EstateStatus.WorkItem item in EstateStatus.WorkItems(model, legacyWorkOrderCutoff))
                {
                    workOrders[item.Id] = item.Status;
                }
            }
            else if (type == "living-document")
            {
                foreach (LivingDocuments.State document in LivingDocuments.Derive(model))
                {
                    documents[document.Declaration.Id] = document;
                }
            }
        }

        public string WorkOrderState(RecordEnvelope order) => workOrders.GetValueOrDefault(order.Id) ?? "planned";

        public (Match Match, IReadOnlyList<RecordEnvelope> Basis, string? Detail) Matches(RecordEnvelope record, string state)
        {
            switch (record.Type)
            {
                case "work-order":
                {
                    IReadOnlyList<string> chain = model.Chain(record);
                    var basis = new List<RecordEnvelope>();
                    if (Newest(chain.SelectMany(id => model.About(id, "work-status"))) is RecordEnvelope status)
                    {
                        basis.Add(status);
                    }

                    if (Newest(chain.SelectMany(id => model.About(id, "acceptance")).Where(model.IsCurrent)) is RecordEnvelope acceptance)
                    {
                        basis.Add(acceptance);
                    }

                    // An acceptance of its result, as operator close records it, is read where it decides the state.
                    if (EstateStatus.StatusRecord(model, record) is { Type: "acceptance" } closing && !basis.Contains(closing))
                    {
                        basis.Add(closing);
                    }

                    string derived = WorkOrderState(record);
                    return (derived == state ? Match.Yes : Match.No, basis, null);
                }

                case "ask":
                {
                    (string derived, IReadOnlyList<RecordEnvelope> answers) = Asks.State(model, record);
                    return (derived == state ? Match.Yes : Match.No, answers, null);
                }

                case "living-document" when documents.TryGetValue(record.Id, out LivingDocuments.State? document):
                {
                    var basis = new List<RecordEnvelope>();
                    if (document.Clearance is not null)
                    {
                        basis.Add(document.Clearance);
                    }

                    basis.AddRange(document.Reasons.Where(r => r.Record is not null && model.ById.ContainsKey(r.Record)).Select(r => model.ById[r.Record!]));

                    // Due is certain once a trigger fired; current only when every trigger could be evaluated here.
                    bool decided = document.Due || (document.Unavailable.Count == 0 && document.Notes.Count == 0);
                    string? why = document.Unavailable.Count > 0
                        ? $"{document.Path} is unavailable, since it names {string.Join(", ", document.Unavailable)}, which no installed pack provides"
                        : document.Notes.Count > 0 ? $"{document.Path}: {string.Join("; ", document.Notes)}" : null;
                    if (!decided)
                    {
                        return (Match.Undecided, basis, why);
                    }

                    string derived = document.Due ? "due" : "current";
                    return (derived == state ? Match.Yes : Match.No, basis, derived == "due" && state == "due" ? document.Describe() : null);
                }

                default:
                    return (Match.No, [], null);
            }
        }
    }
}
