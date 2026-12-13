// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Model;

namespace Vericairn.Records.Estate;

/// <summary>
/// What <c>vericairn docs notes</c>, published-release progress, and the runtime documentation pass derive for a release.
/// Work follows the release plan when the record format supports placement. Decisions and other dated context use the window,
/// which holds records dated after its beginning and up to its end. Older record formats also select work from that window.
/// Superseded results are omitted and accepted work is grouped under its latest accepted result.
/// </summary>
public static class ReleaseContents
{
    /// <summary>A current result whose exact revision or current work order is accepted.</summary>
    /// <param name="Result">The result.</param>
    /// <param name="Acceptance">The earliest current acceptance of its exact revision, or otherwise of its work order's current revision.</param>
    /// <param name="Order">The current revision of the work order it is toward; null when its attempt and assignment chain is broken.</param>
    public sealed record Accepted(RecordEnvelope Result, RecordEnvelope Acceptance, RecordEnvelope? Order);

    /// <summary>Results for the release, and the work orders placed in its plan when the record format supports placement.</summary>
    internal sealed record Work(IReadOnlyList<Accepted> Accepted, IReadOnlyList<RecordEnvelope> NotAccepted, IReadOnlyList<RecordEnvelope>? PlacedOrders);

    /// <summary>A published release and its window of dated records.</summary>
    /// <param name="Release">The published release record.</param>
    /// <param name="Previous">The publication before it of the same product, where its window begins; null for the product's first, whose window begins with the estate.</param>
    /// <param name="Window">The records of its window, by time and then by identifier.</param>
    public sealed record Published(RecordEnvelope Release, RecordEnvelope? Previous, IReadOnlyList<RecordEnvelope> Window);

    /// <summary>
    /// The records dated after <paramref name="after"/> and up to <paramref name="upTo"/>, by time and then by identifier; with no
    /// beginning, every record up to the end.
    /// </summary>
    public static IReadOnlyList<RecordEnvelope> Window(EstateModel model, string? after, string upTo)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(upTo);
        return model.CountingRecords
            .Where(r => (after is null || string.CompareOrdinal(r.At, after) > 0) && string.CompareOrdinal(r.At, upTo) <= 0)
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
        return window.Where(r => !model.SupersededBy.TryGetValue(r.Id, out string? next) ||
            !model.ById.TryGetValue(next, out RecordEnvelope? successor) || string.CompareOrdinal(successor.At, upTo) > 0).ToList();
    }

    /// <summary>
    /// One accepted entry per work order in the window, naming its latest accepted current result by time and then identifier.
    /// Earlier results belong to that work's history. Other current results, including later claims not yet accepted, remain separate.
    /// </summary>
    public static (IReadOnlyList<Accepted> Accepted, IReadOnlyList<RecordEnvelope> NotAccepted) Results(EstateModel model, IReadOnlyList<RecordEnvelope> window)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(window);
        return ClassifyResults(model, window.Where(r => r.Type == "result" && model.IsCurrent(r))
            .Select(r => (r, OrderOf(model, r) is { } order ? model.Latest(order) : null)));
    }

    /// <summary>
    /// Select work by product, version, and carrier as of the release cutoff. A placed result recorded by the cutoff can
    /// predate the window. Older record formats have no typed placement and use the historical window selection.
    /// </summary>
    internal static Work WorkFor(EstateModel model, IReadOnlyList<RecordEnvelope> window, string? product, string version, string upTo, long recordFormat)
    {
        if (recordFormat < 3)
        {
            var (accepted, notAccepted) = Results(model, window);
            return new(accepted, notAccepted, null);
        }

        if (product is null) return new([], [], []);
        string identity = LivingDocuments.ProductIdentity(model, product);
        bool Matches(RecordEnvelope order, string field) =>
            GoalPredicates.FieldString(order, field + ".version") == version
            && GoalPredicates.FieldString(order, field + ".product") is string id
            && LivingDocuments.ProductIdentity(model, id) == identity;

        var orders = CurrentRevisions(model,
            model.CountingRecords.Where(r => r.Type == "work-order" && string.CompareOrdinal(r.At, upTo) <= 0).ToList(), upTo);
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

        var results = model.Current("result").Where(r => string.CompareOrdinal(r.At, upTo) <= 0)
            .OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal)
            .Select(r => (Result: r, Order: OrderOf(model, r) is { } order ? byRevision.GetValueOrDefault(order.Id) : null))
            .Where(r => r.Order is not null);
        var (placedAccepted, placedNotAccepted) = ClassifyResults(model, results);
        return new(placedAccepted, placedNotAccepted, placed);
    }

    private static (IReadOnlyList<Accepted> Accepted, IReadOnlyList<RecordEnvelope> NotAccepted) ClassifyResults(EstateModel model,
        IEnumerable<(RecordEnvelope Result, RecordEnvelope? Order)> results)
    {
        var acceptances = new Dictionary<(string Id, string? Hash), RecordEnvelope>();
        foreach (RecordEnvelope acceptance in model.Current("acceptance").Where(a => a.Subject is { Type: "result" or "work-order" }).OrderBy(a => a.At, StringComparer.Ordinal).ThenBy(a => a.Id, StringComparer.Ordinal))
        {
            acceptances.TryAdd((acceptance.Subject!.Id, acceptance.Subject.Hash), acceptance);
        }

        var accepted = new List<Accepted>();
        var notAccepted = new List<(RecordEnvelope Result, RecordEnvelope? Order)>();
        foreach ((RecordEnvelope result, RecordEnvelope? order) in results)
        {
            RecordEnvelope? current = order is null ? null : model.Latest(order);
            if (acceptances.TryGetValue((result.Id, result.ComputedHash), out RecordEnvelope? acceptance) ||
                (current is not null && acceptances.TryGetValue((current.Id, current.ComputedHash), out acceptance)))
            {
                accepted.Add(new Accepted(result, acceptance, order));
            }
            else
            {
                notAccepted.Add((result, order));
            }
        }

        List<Accepted> grouped = accepted.GroupBy(a => a.Order?.Id ?? a.Result.Id, StringComparer.Ordinal)
            .Select(g => g.OrderBy(a => a.Result.At, StringComparer.Ordinal).ThenBy(a => a.Result.Id, StringComparer.Ordinal).Last())
            .OrderBy(a => a.Result.At, StringComparer.Ordinal).ThenBy(a => a.Result.Id, StringComparer.Ordinal).ToList();
        Dictionary<string, RecordEnvelope> latestAccepted = grouped.Where(a => a.Order is not null).ToDictionary(a => a.Order!.Id, a => a.Result, StringComparer.Ordinal);
        notAccepted.RemoveAll(r => r.Order is not null && latestAccepted.TryGetValue(r.Order.Id, out RecordEnvelope? latest) &&
            (string.CompareOrdinal(r.Result.At, latest.At) < 0 || (r.Result.At == latest.At && string.CompareOrdinal(r.Result.Id, latest.Id) < 0)));
        return (grouped, notAccepted.Select(r => r.Result).ToList());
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
                releases.Add(new Published(release, previous, Window(model, previous?.At, release.At)));
                previous = release;
            }
        }

        return releases;
    }
}
