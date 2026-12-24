// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Model;

namespace Vericairn.Records.Estate;

/// <summary>
/// What <c>vericairn docs notes</c>, published-release progress, and the runtime documentation pass derive for a release.
/// Work follows the release plan when the record format supports placement. Decisions and other dated context use the window.
/// A publication bounds its window and selects the work standing at its place in the declared record order.
/// Its rows count acceptances that stood at publication or stand at the current reading.
/// Older record formats also select work from that window. Accepted work is grouped under its latest accepted result.
/// </summary>
public static class ReleaseContents
{
    /// <summary>A standing result whose exact revision or work order is accepted.</summary>
    /// <param name="Result">The result.</param>
    /// <param name="Acceptance">The earliest qualifying exact result or work-order acceptance, preferring exact result evidence and then evidence that stood at publication.</param>
    /// <param name="Order">For a publication, the work-order revision covered by the acceptance. Otherwise, the selected revision of the work order. Null when the order is unavailable.</param>
    public sealed record Accepted(RecordEnvelope Result, RecordEnvelope Acceptance, RecordEnvelope? Order);

    /// <summary>Results for the release, and the work orders placed in its plan when the record format supports placement.</summary>
    internal sealed record Work(IReadOnlyList<Accepted> Accepted, IReadOnlyList<(RecordEnvelope Result, RecordEnvelope? Order)> NotAccepted,
        IReadOnlyList<RecordEnvelope>? PlacedOrders);

    /// <summary>A published release and its window of dated records.</summary>
    /// <param name="Release">The published release record.</param>
    /// <param name="Previous">The publication before it of the same product, where its window begins; null for the product's first, whose window begins with the estate.</param>
    /// <param name="Window">The records of its window, by time and then by identifier.</param>
    public sealed record Published(RecordEnvelope Release, RecordEnvelope? Previous, IReadOnlyList<RecordEnvelope> Window);

    /// <summary>
    /// The records dated after <paramref name="after"/> and up to <paramref name="upTo"/>, by time and then by identifier; with no
    /// beginning, every record up to the end.
    /// </summary>
    public static IReadOnlyList<RecordEnvelope> Window(EstateModel model, string? after, string upTo) =>
        Window(model, after, upTo, null, null);

    internal static IReadOnlyList<RecordEnvelope> Window(EstateModel model, string? after, string upTo,
        RecordEnvelope? previous, RecordEnvelope? publication)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(upTo);
        return model.CountingRecords
            .Where(r => (previous is null ? after is null || string.CompareOrdinal(r.At, after) > 0 : GoalRules.Before(previous, r))
                && (publication is null ? string.CompareOrdinal(r.At, upTo) <= 0 : !GoalRules.Before(publication, r)))
            .OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The revisions in a window that were current at its inclusive end, preserving the window's order. A successor dated
    /// after that end does not replace an entry. Use the unfiltered window for sections that list revision history, and
    /// <see cref="Results"/> for work classified by current acceptances. <see cref="EstateModel.Chain"/> names an entry's
    /// earlier revisions, including those before the window.
    /// </summary>
    public static IReadOnlyList<RecordEnvelope> CurrentRevisions(EstateModel model, IReadOnlyList<RecordEnvelope> window, string upTo)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(upTo);
        return window.Where(r => KeepsRevisionAt(model, r, upTo)).ToList();
    }

    // The kept successor still bounds context such as decisions and document revisions.
    private static bool KeepsRevisionAt(EstateModel model, RecordEnvelope record, string upTo, RecordEnvelope? publication = null) =>
        !model.SupersededBy.TryGetValue(record.Id, out string? next) ||
        !model.ById.TryGetValue(next, out RecordEnvelope? successor) ||
        (publication is null ? string.CompareOrdinal(successor.At, upTo) > 0 : GoalRules.Before(publication, successor));

    internal static IReadOnlyList<RecordEnvelope> CurrentRevisions(EstateModel model, IReadOnlyList<RecordEnvelope> window,
        string upTo, RecordEnvelope? publication) =>
        publication is null ? CurrentRevisions(model, window, upTo)
            : window.Where(r => r.Type is "acceptance" or "work-order" or "result"
                ? model.IsCurrentAt(r, publication) : KeepsRevisionAt(model, r, upTo, publication)).ToList();

    /// <summary>
    /// One accepted entry per work order in the window, naming its latest accepted current result by time and then identifier.
    /// Earlier results belong to that work's history. Other current results, including later claims not yet accepted, remain separate.
    /// </summary>
    public static (IReadOnlyList<Accepted> Accepted, IReadOnlyList<RecordEnvelope> NotAccepted) Results(EstateModel model, IReadOnlyList<RecordEnvelope> window)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(window);
        var (accepted, notAccepted) = ClassifyResults(model, WindowResults(model, window, null), null);
        return (accepted, notAccepted.Select(r => r.Result).ToList());
    }

    /// <summary>
    /// Select work by product, version, and carrier as of the release cutoff. A placed result recorded by the cutoff can
    /// predate the window. Older record formats have no typed placement and use the historical window selection.
    /// </summary>
    internal static Work WorkFor(EstateModel model, IReadOnlyList<RecordEnvelope> window, string? product, string version,
        string upTo, long recordFormat, RecordEnvelope? publication)
    {
        if (recordFormat < 3)
        {
            var (accepted, notAccepted) = ClassifyResults(model, WindowResults(model, window, publication), publication);
            return new(accepted, notAccepted, null);
        }

        if (product is null) return new([], [], []);
        string identity = LivingDocuments.ProductIdentity(model, product);
        bool Matches(RecordEnvelope order, string field) =>
            GoalPredicates.FieldString(order, field + ".version") == version
            && GoalPredicates.FieldString(order, field + ".product") is string id
            && LivingDocuments.ProductIdentity(model, id) == identity;

        IReadOnlyList<RecordEnvelope> orders = publication is null
            ? CurrentRevisions(model, model.OfType("work-order").Where(r => model.Counts(r) && string.CompareOrdinal(r.At, upTo) <= 0).ToList(), upTo)
            : StandingOrders(model, publication);
        var carriers = orders.Where(o => Matches(o, "releasePlan")).Select(o => model.Chain(o)[0]).ToHashSet(StringComparer.Ordinal);
        if (carriers.Count == 0) return new([], [], []);

        var placed = new List<RecordEnvelope>();
        var byRevision = new Dictionary<string, RecordEnvelope>(StringComparer.Ordinal);
        foreach (RecordEnvelope order in orders.OrderBy(o => o.At, StringComparer.Ordinal).ThenBy(o => o.Id, StringComparer.Ordinal))
        {
            if (GoalPredicates.FieldString(order, "placement.kind") != "release" || !Matches(order, "placement")
                || GoalPredicates.FieldString(order, "placement.carrier") is not string carrier) continue;
            string carrierIdentity = LivingDocuments.ProductIdentity(model, carrier);
            IReadOnlyList<string> revisions = model.Chain(order);
            if (!carriers.Contains(carrierIdentity) || carrierIdentity == revisions[0]) continue;
            placed.Add(order);
            foreach (string revision in revisions)
                byRevision.TryAdd(revision, order);
        }

        var results = model.OfType("result").Where(r => model.IsCurrentAt(r, publication) && string.CompareOrdinal(r.At, upTo) <= 0)
            .OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal)
            .Select(r => (Result: r, Order: OrderOf(model, r) is { } order ? byRevision.GetValueOrDefault(order.Id) : null))
            .Where(r => r.Order is not null);
        var (placedAccepted, placedNotAccepted) = ClassifyResults(model, results, publication);
        return new(placedAccepted, placedNotAccepted, placed);
    }

    private static IReadOnlyList<RecordEnvelope> StandingOrders(EstateModel model, RecordEnvelope publication) =>
        [.. StandingOrderRevisions(model, model.OfType("work-order"), publication)
            .GroupBy(r => model.Chain(r)[0], StringComparer.Ordinal).Select(g => g.Last())];

    private static IEnumerable<RecordEnvelope> StandingOrderRevisions(EstateModel model, IEnumerable<RecordEnvelope> revisions,
        RecordEnvelope cutoff) =>
        revisions.Where(r => model.IsCurrentAt(r, cutoff))
            .OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal);

    private static IEnumerable<(RecordEnvelope Result, RecordEnvelope? Order)> WindowResults(EstateModel model,
        IReadOnlyList<RecordEnvelope> window, RecordEnvelope? publication)
    {
        Dictionary<string, RecordEnvelope>? historical = publication is null ? null
            : StandingOrders(model, publication).ToDictionary(r => model.Chain(r)[0], StringComparer.Ordinal);
        foreach (RecordEnvelope result in window.Where(r => r.Type == "result" && model.IsCurrentAt(r, publication)))
        {
            RecordEnvelope? pinned = OrderOf(model, result);
            RecordEnvelope? order = pinned is null ? null : historical is null
                ? model.Latest(pinned) : historical.GetValueOrDefault(model.Chain(pinned)[0]);
            yield return (result, order);
        }
    }

    private static (IReadOnlyList<Accepted> Accepted, IReadOnlyList<(RecordEnvelope Result, RecordEnvelope? Order)> NotAccepted) ClassifyResults(
        EstateModel model, IEnumerable<(RecordEnvelope Result, RecordEnvelope? Order)> results, RecordEnvelope? publication)
    {
        var currentAcceptances = new Dictionary<(string Id, string? Hash), RecordEnvelope>();
        var publishedAcceptances = new Dictionary<(string Id, string? Hash), RecordEnvelope>();
        foreach (RecordEnvelope acceptance in model.OfType("acceptance")
            .Where(a => a.Subject is { Type: "result" or "work-order" })
            .OrderBy(a => a.At, StringComparer.Ordinal).ThenBy(a => a.Id, StringComparer.Ordinal))
        {
            var subject = (acceptance.Subject!.Id, acceptance.Subject.Hash);
            if (model.IsCurrent(acceptance)) currentAcceptances.TryAdd(subject, acceptance);
            if (publication is not null && model.IsCurrentAt(acceptance, publication))
                publishedAcceptances.TryAdd(subject, acceptance);
        }

        var accepted = new List<(Accepted Work, string Key)>();
        var notAccepted = new List<(RecordEnvelope Result, RecordEnvelope? Order)>();
        ILookup<string, RecordEnvelope>? orderRevisions = null;
        foreach ((RecordEnvelope result, RecordEnvelope? order) in results)
        {
            string key = order?.Id ?? result.Id;
            RecordEnvelope? current = order is null ? null : model.Latest(order);
            var resultPin = (result.Id, result.ComputedHash);
            RecordEnvelope? historicalExact = publishedAcceptances.GetValueOrDefault(resultPin);
            if ((historicalExact ?? currentAcceptances.GetValueOrDefault(resultPin)) is { } exact)
            {
                RecordEnvelope? covered = order;
                if (publication is not null && (order ?? OrderOf(model, result)) is { } lineage)
                {
                    // A later reconciliation can keep a different sibling from the one standing at acceptance.
                    orderRevisions ??= model.OfType("work-order").ToLookup(r => model.Chain(r)[0], StringComparer.Ordinal);
                    covered = StandingOrderRevisions(model, orderRevisions[model.Chain(lineage)[0]], exact).LastOrDefault();
                }
                accepted.Add((new Accepted(result, exact, covered), key));
            }
            else if (order is not null && publishedAcceptances.TryGetValue((order.Id, order.ComputedHash), out RecordEnvelope? historicalOrder))
            {
                accepted.Add((new Accepted(result, historicalOrder, order), key));
            }
            else if (current is not null && model.IsCurrent(current)
                && currentAcceptances.TryGetValue((current.Id, current.ComputedHash), out RecordEnvelope? currentOrder))
            {
                accepted.Add((new Accepted(result, currentOrder, publication is null ? order : current), key));
            }
            else
            {
                notAccepted.Add((result, order));
            }
        }

        var grouped = accepted.GroupBy(a => a.Key, StringComparer.Ordinal)
            .Select(g => g.OrderBy(a => a.Work.Result.At, StringComparer.Ordinal).ThenBy(a => a.Work.Result.Id, StringComparer.Ordinal).Last())
            .OrderBy(a => a.Work.Result.At, StringComparer.Ordinal).ThenBy(a => a.Work.Result.Id, StringComparer.Ordinal).ToList();
        Dictionary<string, RecordEnvelope> latestAccepted = grouped.ToDictionary(a => a.Key, a => a.Work.Result, StringComparer.Ordinal);
        notAccepted.RemoveAll(r => r.Order is not null && latestAccepted.TryGetValue(r.Order.Id, out RecordEnvelope? latest) &&
            (string.CompareOrdinal(r.Result.At, latest.At) < 0 || (r.Result.At == latest.At && string.CompareOrdinal(r.Result.Id, latest.Id) < 0)));
        return (grouped.Select(a => a.Work).ToList(), publication is null
            ? notAccepted.Select(r => (r.Result, OrderOf(model, r.Result))).ToList()
            : notAccepted);
    }

    /// <summary>The work order a result is toward, following its attempt and that attempt's assignment, at the revision they name; null when the chain is broken.</summary>
    public static RecordEnvelope? OrderOf(EstateModel model, RecordEnvelope result)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(result);
        RecordEnvelope? attempt = result.Subject is null ? null : model.ById.GetValueOrDefault(result.Subject.Id);
        RecordEnvelope? assignment = attempt?.Subject is null ? null : model.ById.GetValueOrDefault(attempt.Subject.Id);
        return assignment?.Subject is null ? null : model.ById.GetValueOrDefault(assignment.Subject.Id);
    }

    /// <summary>
    /// Every current published release, by product and then by the time of its publication record, with its window: from the publication
    /// before it of the same product (any revision of the product record) up to its own, which is where <c>vericairn docs notes</c>
    /// begins when no documentation set of the earlier release is beside the notes. A product's first window begins with the estate.
    /// </summary>
    public static IReadOnlyList<Published> PublishedReleases(EstateModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var releases = new List<Published>();
        foreach (IGrouping<string, RecordEnvelope> product in model.Current("release")
            .Where(r => EstateModel.BodyString(r, "status") == "published")
            .GroupBy(r => r.Subject is null ? string.Empty : LivingDocuments.ProductIdentity(model, r.Subject.Id), StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            RecordEnvelope? previous = null;
            foreach (RecordEnvelope release in product.OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal))
            {
                releases.Add(new Published(release, previous, Window(model, previous?.At, release.At, previous, release)));
                previous = release;
            }
        }

        return releases;
    }
}
