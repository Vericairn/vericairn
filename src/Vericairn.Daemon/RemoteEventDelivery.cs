// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Runtime.Events;

namespace Vericairn.Daemon;

/// <summary>The runtime's bounded notification projection of one authenticated Remote event subscription.</summary>
internal sealed class RemoteEventDelivery(RemoteNoticeRate? sharedRate = null, string device = "")
{
    private const int MaxPendingNotices = 512;
    private const int MaxPendingAsks = 512;
    private const int MaxAsks = 3;
    internal const int CatchUpPerPass = 32;
    internal const int CatchUpWorkPerPass = 1_024;
    internal static readonly TimeSpan CatchUpGap = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan AskDeliveryGap = TimeSpan.FromSeconds(1);
    private readonly Dictionary<RemoteNoticeIdentity, PendingNotice> waiting = [];
    private readonly Dictionary<CatchUpLane, LinkedList<PendingCatchUp>> catchUpLanes = [];
    private readonly Dictionary<RemoteNoticeIdentity, LinkedListNode<PendingCatchUp>> catchUpByNotice = [];
    private Dictionary<string, int> catchUpOverflow = new(StringComparer.Ordinal);
    private int catchUpOrdinary;
    private int catchUpBreakthrough;
    private readonly RemoteNoticeRate rate = sharedRate ?? new();

    private DateTimeOffset nextAskDelivery;
    private DateTimeOffset nextCatchUpAskDelivery;
    private DateTimeOffset nextBreakthroughSummary;
    private DateTimeOffset nextOrdinarySummary;
    private int overflowedOrdinaryAsks;
    private int overflowedBreakthroughAsks;
    private long sequence;

    internal bool Holding => waiting.Count > 0 || catchUpByNotice.Count > 0;

    internal DateTimeOffset? NextDelivery { get; private set; }

    internal RemoteNotificationBacklog? Summary { get; private set; }

    internal IReadOnlyList<EventEnvelope> Advance(
        IReadOnlyList<EventEnvelope> arrivals, CommunicationProfile profile, DateTimeOffset now, Func<EventEnvelope, bool> readable, int catchUpCount = 0)
    {
        var due = new List<EventEnvelope>();
        for (int i = 0; i < arrivals.Count; i++)
        {
            EventEnvelope envelope = arrivals[i];
            bool historical = i < catchUpCount;
            if (envelope.To != profile.Recipient || envelope.Category is not string category || !EventVocabulary.Categories.Contains(category))
                continue;

            bool update = envelope.Change is "raised" or "changed";
            bool resolved = envelope.Change is "cleared" or "acknowledged";
            if (!update && !resolved)
                continue;

            var notice = RemoteNoticeIdentity.Of(envelope);
            if (catchUpByNotice.TryGetValue(notice, out var superseded))
                RemoveCatchUp(superseded);

            if (RemoteNoticeIdentity.LegacyPredecessorOf(envelope) is { } predecessor)
            {
                if (catchUpByNotice.TryGetValue(predecessor.Identity, out var replay) && replay.Value.Envelope.Key == predecessor.Key)
                    RemoveCatchUp(replay);
                if (waiting.TryGetValue(predecessor.Identity, out PendingNotice? pending) && pending.Envelope.Key == predecessor.Key)
                    waiting.Remove(predecessor.Identity);
            }

            if (resolved)
            {
                waiting.Remove(notice);
                // A corrected miss withdraws the existing phone row without spending an alert slot.
                if (envelope is { Kind: "due", Change: "cleared", Subject.Type: "reminder-missed" } && readable(envelope))
                    due.Add(envelope);
                continue;
            }

            if (historical || rate.IsAdmitted(envelope, now - CatchUpGap))
            {
                waiting.Remove(notice);

                AddCatchUp(notice, envelope);
                continue;
            }

            bool hasDeliveredState = rate.HasDeliveredState(profile.Recipient!, notice, now);
            if (waiting.TryGetValue(notice, out PendingNotice? earlier))
                waiting[notice] = new(envelope, earlier.HasDeliveredState || hasDeliveredState, earlier.Sequence);
            else
                waiting.Add(notice, new(envelope, hasDeliveredState, sequence++));
        }

        NextDelivery = null;
        Summary = null;
        var limitedBreakthroughs = new List<RemoteNoticeIdentity>();
        var limitedOrdinary = new List<RemoteNoticeIdentity>();
        int asks = 0;
        var pendingNotices = waiting.OrderByDescending(p => IsBreakthrough(profile, p.Key.Category))
            .ThenBy(p => IsBreakthrough(profile, p.Key.Category) ? 0 : CategoryPriority(p.Value.Envelope))
            .ThenByDescending(p => p.Value.HasDeliveredState)
            .ThenBy(p => p.Value.Sequence).ToArray();
        foreach (var pending in pendingNotices)
            DeliverPending(pending);

        // Every item in a lane has the same quiet-hours, availability and ask rules. Inspect only its head until ready.
        var ready = new PriorityQueue<LinkedList<PendingCatchUp>, (int Lane, int Priority, long Sequence)>();
        foreach (LinkedList<PendingCatchUp> lane in catchUpLanes.Values)
            OfferCatchUp(lane);

        bool moreCatchUp = false;
        int examined = 0;
        while (ready.TryDequeue(out var lane, out _))
        {
            if (examined == CatchUpWorkPerPass)
            {
                moreCatchUp = true;
                WakeAt(now);
                break;
            }

            LinkedListNode<PendingCatchUp> next = lane.First!;
            EventEnvelope replay = next.Value.Envelope;
            bool breakthrough = IsBreakthrough(profile, replay.Category!);
            bool ask = IsAsk(replay);
            if (!breakthrough && !ProgressAllowed(replay, profile))
            {
                examined++;
                RemoveCatchUp(next);
                OfferCatchUp(lane);
                continue;
            }

            DateTimeOffset at = DeliveryTime(replay, ask, historical: true);
            if (at > now)
            {
                WakeAt(at);
                continue;
            }

            examined++;
            if (!readable(replay))
            {
                RemoveCatchUp(next);
                OfferCatchUp(lane);
                continue;
            }

            if (rate.AdmitCatchUp(profile.Recipient!, device, replay, breakthrough, ask, now, out bool summarize) is DateTimeOffset retryAt)
            {
                moreCatchUp = true;
                WakeAt(retryAt);
                break;
            }
            RemoveCatchUp(next);
            if (summarize)
            {
                string category = replay.Category!;
                catchUpOverflow[category] = catchUpOverflow.GetValueOrDefault(category) + 1;
                if (breakthrough) catchUpBreakthrough++;
                else catchUpOrdinary++;
            }
            else
            {
                Delivered(replay, ask, historical: true);
            }
            OfferCatchUp(lane);
        }

        TrimWaiting(profile);
        int ordinary = Summarize(limitedOrdinary, now, ref nextOrdinarySummary, ref overflowedOrdinaryAsks,
            profile.Unavailable is null && AvailabilityRules.DeliverAt(profile.QuietHours, "decision-needed", now) <= now);
        int breakthroughCount = Summarize(limitedBreakthroughs, now, ref nextBreakthroughSummary, ref overflowedBreakthroughAsks,
            includeOverflow: true);
        if (!moreCatchUp && catchUpOverflow.Count > 0)
        {
            Summary = new(ordinary + catchUpOrdinary, breakthroughCount + catchUpBreakthrough) { CatchUp = catchUpOverflow };
            catchUpOverflow = new(StringComparer.Ordinal);
            catchUpOrdinary = 0;
            catchUpBreakthrough = 0;
        }
        else if (ordinary > 0 || breakthroughCount > 0)
        {
            Summary = new(ordinary, breakthroughCount);
        }

        return due;

        void OfferCatchUp(LinkedList<PendingCatchUp> lane)
        {
            if (lane.First is not { } first) return;
            EventEnvelope item = first.Value.Envelope;
            bool breakthrough = IsBreakthrough(profile, item.Category!);
            if (breakthrough || ProgressAllowed(item, profile))
            {
                if (profile.Unavailable is not null && !breakthrough) return;
                DateTimeOffset at = DeliveryTime(item, IsAsk(item), historical: true);
                if (at > now)
                {
                    WakeAt(at);
                    return;
                }
            }
            ready.Enqueue(lane, (breakthrough ? 0 : 1, breakthrough ? 0 : CategoryPriority(item), first.Value.Sequence));
        }

        DateTimeOffset DeliveryTime(EventEnvelope item, bool ask, bool historical)
        {
            // A missed reminder can be held or replayed into a different quiet-hours window.
            DateTimeOffset at = ScheduledAtQuietStart(item) ? now : AvailabilityRules.DeliverAt(profile.QuietHours, item.Category!, now);
            if (!ask) return at;
            DateTimeOffset askAt = asks >= MaxAsks ? now + AskDeliveryGap : historical ? nextCatchUpAskDelivery : nextAskDelivery;
            return askAt > at ? askAt : at;
        }

        void Delivered(EventEnvelope item, bool ask, bool historical)
        {
            if (ask && ++asks == MaxAsks)
            {
                if (historical) nextCatchUpAskDelivery = now + AskDeliveryGap;
                else nextAskDelivery = now + AskDeliveryGap;
            }
            due.Add(item);
        }

        void DeliverPending(KeyValuePair<RemoteNoticeIdentity, PendingNotice> pending)
        {
            EventEnvelope item = pending.Value.Envelope;
            bool breakthrough = IsBreakthrough(profile, item.Category!);
            if (profile.Unavailable is not null && !breakthrough)
                return;
            if (!breakthrough && !ProgressAllowed(item, profile))
            {
                waiting.Remove(pending.Key);
                return;
            }

            bool ask = IsAsk(item);
            DateTimeOffset at = DeliveryTime(item, ask, historical: false);
            if (at > now)
            {
                WakeAt(at);
                return;
            }

            if (!readable(item))
            {
                waiting.Remove(pending.Key);
                return;
            }

            if (rate.Admit(profile.Recipient!, pending.Key, item, breakthrough, ask, now,
                out bool rateLimited) is DateTimeOffset retryAt)
            {
                if (rateLimited) (breakthrough ? limitedBreakthroughs : limitedOrdinary).Add(pending.Key);
                WakeAt(retryAt);
                return;
            }

            waiting.Remove(pending.Key);
            Delivered(item, ask, historical: false);
        }
    }

    private void AddCatchUp(RemoteNoticeIdentity notice, EventEnvelope envelope)
    {
        // The retained journal is the upper bound, even if delivery settings stay unavailable across many arrivals.
        if (catchUpByNotice.Count == EventJournal.DefaultCapacity)
        {
            LinkedList<PendingCatchUp> oldest = catchUpLanes.Values.MinBy(lane => lane.First!.Value.Sequence)!;
            RemoveCatchUp(oldest.First!);
        }

        CatchUpLane key = CatchUpLane.Of(envelope);
        if (!catchUpLanes.TryGetValue(key, out var lane))
            catchUpLanes.Add(key, lane = new());
        catchUpByNotice.Add(notice, lane.AddLast(new PendingCatchUp(envelope, key, sequence++)));
    }

    private void RemoveCatchUp(LinkedListNode<PendingCatchUp> node)
    {
        catchUpByNotice.Remove(RemoteNoticeIdentity.Of(node.Value.Envelope));
        LinkedList<PendingCatchUp> lane = node.List!;
        lane.Remove(node);
        if (lane.Count == 0) catchUpLanes.Remove(node.Value.Lane);
    }

    private void TrimWaiting(CommunicationProfile profile)
    {
        if (waiting.Count <= Math.Min(MaxPendingNotices, MaxPendingAsks)) return;

        foreach (var lane in waiting.Where(p => !IsAsk(p.Value.Envelope)).ToArray()
            .GroupBy(p => IsBreakthrough(profile, p.Key.Category)))
        {
            foreach (var excess in lane.OrderByDescending(p => p.Value.HasDeliveredState)
                .ThenBy(p => CategoryPriority(p.Value.Envelope)).ThenBy(p => p.Value.Sequence).Skip(MaxPendingNotices))
                waiting.Remove(excess.Key);
        }

        foreach (var excess in waiting.Where(p => IsAsk(p.Value.Envelope)).OrderByDescending(p => p.Value.Sequence)
            .Skip(MaxPendingAsks).ToArray())
        {
            waiting.Remove(excess.Key);
            if (IsBreakthrough(profile, excess.Key.Category)) overflowedBreakthroughAsks++;
            else overflowedOrdinaryAsks++;
        }
    }

    private int Summarize(List<RemoteNoticeIdentity> limited, DateTimeOffset now,
        ref DateTimeOffset nextSummary, ref int overflowedAsks, bool includeOverflow)
    {
        if (now < nextSummary) return 0;
        int count = limited.Count(waiting.ContainsKey);
        if (includeOverflow)
        {
            count += overflowedAsks;
            overflowedAsks = 0;
        }
        if (count > 0) nextSummary = now + RemoteNoticeRate.Window;
        return count;
    }

    private void WakeAt(DateTimeOffset at)
    {
        if (NextDelivery is null || at < NextDelivery.Value) NextDelivery = at;
    }

    private static bool IsBreakthrough(CommunicationProfile profile, string category) =>
        (profile.QuietHours?.Breakthrough ?? AvailabilityRules.DefaultBreakthrough).Contains(category, StringComparer.Ordinal);

    private static bool ScheduledAtQuietStart(EventEnvelope item) =>
        item.Kind == "due" && item.Subject.Type != "reminder-missed";

    private static int CategoryPriority(EventEnvelope item) => item.Category switch
    {
        "decision-needed" => 0,
        "incident" => 1,
        "uncertain-effect" => 2,
        "failed-check" => 3,
        "blocked" => 4,
        _ => item.Kind == "due" ? 5 : 6,
    };

    private readonly record struct CatchUpLane(string Category, bool Scheduled, bool Ask, string? Progress)
    {
        internal static CatchUpLane Of(EventEnvelope item) => new(item.Category!,
            ScheduledAtQuietStart(item), IsAsk(item),
            item.Category == "information" && item.Kind is "step" or "run" or "presence" ? item.Kind : null);
    }

    private sealed record PendingCatchUp(EventEnvelope Envelope, CatchUpLane Lane, long Sequence);

    private sealed record PendingNotice(EventEnvelope Envelope, bool HasDeliveredState, long Sequence);

    private static bool IsAsk(EventEnvelope item) =>
        item.Kind is "ask" or "request" || item.Subject.Type is "ask" or "operator-request";

    private static bool ProgressAllowed(EventEnvelope item, CommunicationProfile profile) =>
        item is not { Category: "information", Kind: "step" or "run" or "presence" } ||
        profile.Fields.TryGetValue("progress", out CommunicationValue? progress) && progress.Value switch
        {
            "verbose" or "milestones" => true,
            "completion-and-need" => item.Kind == "run",
            _ => false,
        };
}


// A person's devices share admission, while each device has its own catch-up pace.
internal sealed class RemoteNoticeRate
{
    internal const int NoticesPerWindow = EventVocabulary.RemoteNoticesPerWindow;
    private const int MaxPeople = 512;
    internal const int BreakthroughsPerWindow = EventVocabulary.RemoteBreakthroughNoticesPerWindow;
    internal static readonly TimeSpan Window = EventVocabulary.RemoteNoticeWindow;
    private readonly Dictionary<string, List<DeliveredNotice>> people = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Person, string Key, string Id), DateTimeOffset> admittedOccurrences = [];
    private readonly Queue<(string Person, string Key, string Id)> admittedOrder = new();
    private readonly Dictionary<(string Person, string Device), CatchUpAllowance> catchUp = [];

    internal bool IsAdmitted(EventEnvelope occurrence, DateTimeOffset? admittedBy = null)
    {
        lock (people)
        {
            return admittedOccurrences.TryGetValue(Identity(occurrence), out DateTimeOffset at) && (admittedBy is null || at <= admittedBy);
        }
    }

    private static (string Person, string Key, string Id) Identity(EventEnvelope occurrence)
        => (occurrence.To!, occurrence.Key, occurrence.Occurrence ?? occurrence.At);

    internal DateTimeOffset? AdmitCatchUp(string person, string device, EventEnvelope occurrence, bool breakthrough, bool ask,
        DateTimeOffset now, out bool summarize)
    {
        lock (people)
        {
            summarize = false;
            var key = (person, device);
            if (!catchUp.TryGetValue(key, out CatchUpAllowance? allowance))
            {
                foreach (var expired in catchUp.Where(p => p.Value.Expires <= now).Select(p => p.Key).ToArray())
                    catchUp.Remove(expired);
                catchUp.Add(key, allowance = new());
            }

            var identity = Identity(occurrence);
            allowance.Deliveries.RemoveAll(notice => notice.Until <= now);
            bool replay = allowance.Deliveries.Any(notice => notice.Identity == identity);
            if (!replay)
            {
                int limit = breakthrough ? BreakthroughsPerWindow : NoticesPerWindow;
                int spent = 0;
                int asksSpent = 0;
                foreach (CatchUpAdmission notice in allowance.Deliveries)
                {
                    if (notice.Breakthrough != breakthrough) continue;
                    spent++;
                    if (notice.Ask) asksSpent++;
                }

                if (spent >= limit || ask && asksSpent >= limit - 1)
                {
                    summarize = true;
                    return null;
                }
            }

            if (allowance.PassUntil <= now)
            {
                allowance.PassUntil = now + RemoteEventDelivery.CatchUpGap;
                allowance.PassCount = 0;
            }
            if (allowance.PassCount >= RemoteEventDelivery.CatchUpPerPass)
                return allowance.PassUntil;

            allowance.PassCount++;
            if (!replay)
            {
                allowance.Expires = now + Window;
                allowance.Deliveries.Add(new(identity, breakthrough, ask, allowance.Expires));
            }
            RememberAdmission(identity, now);
            return null;
        }
    }

    internal bool HasDeliveredState(string person, RemoteNoticeIdentity subject, DateTimeOffset now)
    {
        lock (people)
        {
            return people.TryGetValue(person, out List<DeliveredNotice>? deliveries) &&
                deliveries.Any(notice => notice.Subject == subject && notice.Until > now);
        }
    }

    internal DateTimeOffset? Admit(string person, RemoteNoticeIdentity subject, EventEnvelope occurrence,
        bool breakthrough, bool ask, DateTimeOffset now, out bool rateLimited)
    {
        rateLimited = false;
        lock (people)
        {
            var replay = Identity(occurrence);
            if (admittedOccurrences.ContainsKey(replay)) return null;

            if (!people.TryGetValue(person, out List<DeliveredNotice>? deliveries))
            {
                if (people.Count == MaxPeople)
                {
                    foreach (string expired in people.Where(p => p.Value.All(notice => notice.Until <= now)).Select(p => p.Key).ToArray())
                        people.Remove(expired);
                    if (people.Count == MaxPeople)
                    {
                        rateLimited = true;
                        return people.Values.Min(p => p.Max(notice => notice.Until));
                    }
                }

                people.Add(person, deliveries = []);
            }

            deliveries.RemoveAll(notice => notice.Until <= now);
            foreach (DeliveredNotice delivered in deliveries)
            {
                if (delivered.Subject == subject)
                    return delivered.Until;
            }

            int allowance = breakthrough ? BreakthroughsPerWindow : NoticesPerWindow;
            var inAllowance = deliveries.Where(notice => notice.Breakthrough == breakthrough);
            if (inAllowance.Count() >= allowance)
            {
                rateLimited = true;
                return inAllowance.Min(notice => notice.Until);
            }

            // Even a continuous stream of asks leaves a slot for the person's other notices in this allowance.
            if (ask && inAllowance.Count(notice => notice.Ask) >= allowance - 1)
            {
                rateLimited = true;
                return inAllowance.Where(notice => notice.Ask).Min(notice => notice.Until);
            }

            deliveries.Add(new(subject, breakthrough, ask, now + Window));
            RememberAdmission(replay, now);
            return null;
        }
    }

    private void RememberAdmission((string Person, string Key, string Id) occurrence, DateTimeOffset now)
    {
        if (!admittedOccurrences.TryAdd(occurrence, now)) return;
        admittedOrder.Enqueue(occurrence);
        if (admittedOrder.Count > EventJournal.DefaultCapacity)
            admittedOccurrences.Remove(admittedOrder.Dequeue());
    }

    private sealed class CatchUpAllowance
    {
        internal List<CatchUpAdmission> Deliveries { get; } = [];
        internal DateTimeOffset Expires { get; set; }
        internal DateTimeOffset PassUntil { get; set; }
        internal int PassCount { get; set; }
    }

    private sealed record CatchUpAdmission((string Person, string Key, string Id) Identity, bool Breakthrough, bool Ask, DateTimeOffset Until);

    private sealed record DeliveredNotice(RemoteNoticeIdentity Subject, bool Breakthrough, bool Ask, DateTimeOffset Until);
}
