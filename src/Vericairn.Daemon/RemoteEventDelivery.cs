// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Runtime.Events;

namespace Vericairn.Daemon;

/// <summary>The runtime's bounded notification projection of one authenticated Remote event subscription.</summary>
internal sealed class RemoteEventDelivery(RemoteNoticeRate? sharedRate = null, string device = "") : IDisposable
{
    private const int MaxPendingNotices = 512;
    private const int MaxPendingAsks = 512;
    private const int MaxAsks = 3;
    internal const int CatchUpPerPass = 32;
    internal static readonly TimeSpan CatchUpGap = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan AskDeliveryGap = TimeSpan.FromSeconds(1);
    private readonly Dictionary<(string Type, string Id, string Category), PendingNotice> waiting = [];
    private readonly Queue<EventEnvelope> catchUp = new();
    private readonly RemoteNoticeRate rate = sharedRate ?? new();

    private string? livePerson;
    private DateTimeOffset nextAskDelivery;
    private DateTimeOffset nextCatchUpAskDelivery;
    private DateTimeOffset nextBreakthroughSummary;
    private DateTimeOffset nextOrdinarySummary;
    private int overflowedOrdinaryAsks;
    private int overflowedBreakthroughAsks;
    private long sequence;

    internal bool Holding => waiting.Count > 0 || catchUp.Count > 0;

    internal DateTimeOffset? NextDelivery { get; private set; }

    internal RemoteNotificationBacklog? Summary { get; private set; }

    internal void FollowLive(string person)
    {
        if (livePerson is not null) return;
        rate.FollowLive(person, device);
        livePerson = person;
    }

    public void Dispose()
    {
        if (livePerson is not string person) return;
        rate.StopFollowingLive(person, device);
        livePerson = null;
    }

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

            (string Type, string Id, string Category) subject = envelope.Kind == "due"
                ? ("due", envelope.Key, category)
                : (envelope.Subject.Type, envelope.Subject.Id, category);
            if (envelope.Change is "cleared" or "acknowledged")
            {
                waiting.Remove(subject);
                // A corrected miss withdraws the existing phone row without spending an alert slot.
                if (envelope is { Kind: "due", Change: "cleared", Subject.Type: "reminder-missed" } && readable(envelope))
                    due.Add(envelope);
                continue;
            }

            if (envelope.Change is not ("raised" or "changed"))
                continue;

            if (rate.IsAdmitted(envelope, historical ? null : now - CatchUpGap))
            {
                // Keep each admitted occurrence, even when several refer to the same subject.
                // The journal bounds this queue, including when the stream continues while catching up.
                if (catchUp.Count == EventJournal.DefaultCapacity) catchUp.Dequeue();
                catchUp.Enqueue(envelope);
                continue;
            }

            // Two projections of the same ask concern the same subject. The ask and request projections preserve the cap even
            // when an attention item for that subject arrives in the same pass.
            bool hasDeliveredState = rate.HasDeliveredState(profile.Recipient!, subject, now);
            if (waiting.TryGetValue(subject, out PendingNotice? earlier))
            {
                if (!IsAsk(earlier.Envelope) || IsAsk(envelope))
                    waiting[subject] = new(envelope, earlier.HasDeliveredState || hasDeliveredState, earlier.Sequence, historical);
            }
            else
            {
                waiting.Add(subject, new(envelope, hasDeliveredState, sequence++, historical));
            }
        }

        NextDelivery = null;
        Summary = null;
        var limitedBreakthroughs = new List<(string Type, string Id, string Category)>();
        var limitedOrdinary = new List<(string Type, string Id, string Category)>();
        int asks = 0;
        var pendingNotices = waiting.OrderByDescending(p => IsBreakthrough(profile, p.Key.Category))
            .ThenBy(p => IsBreakthrough(profile, p.Key.Category) ? 0 : CategoryPriority(p.Value.Envelope))
            .ThenByDescending(p => p.Value.HasDeliveredState)
            .ThenBy(p => p.Value.Sequence).ToArray();
        foreach (var pending in pendingNotices.Where(p => !p.Value.Historical))
            DeliverPending(pending);

        for (int remaining = catchUp.Count; remaining > 0; remaining--)
        {
            EventEnvelope replay = catchUp.Peek();
            bool breakthrough = IsBreakthrough(profile, replay.Category!);
            if (!breakthrough && !ProgressAllowed(replay, profile))
            {
                catchUp.Dequeue();
                continue;
            }

            bool ask = IsAsk(replay);
            DateTimeOffset at = DeliveryTime(replay, ask, historical: true);
            if (at > now || profile.Unavailable is not null && !breakthrough)
            {
                if (at > now) WakeAt(at);
                catchUp.Enqueue(catchUp.Dequeue());
                continue;
            }

            if (!readable(replay))
            {
                catchUp.Dequeue();
                continue;
            }

            if (rate.TakeCatchUp(profile.Recipient!, device, now) is DateTimeOffset retryAt)
            {
                WakeAt(retryAt);
                break;
            }
            catchUp.Dequeue();
            Delivered(replay, ask, historical: true);
        }

        foreach (var pending in pendingNotices.Where(p => p.Value.Historical))
            DeliverPending(pending);

        TrimWaiting(profile);
        int ordinary = Summarize(limitedOrdinary, now, ref nextOrdinarySummary, ref overflowedOrdinaryAsks,
            profile.Unavailable is null && AvailabilityRules.DeliverAt(profile.QuietHours, "decision-needed", now) <= now);
        int breakthroughCount = Summarize(limitedBreakthroughs, now, ref nextBreakthroughSummary, ref overflowedBreakthroughAsks,
            includeOverflow: true);
        if (ordinary > 0 || breakthroughCount > 0)
            Summary = new(ordinary, breakthroughCount);

        return due;

        DateTimeOffset DeliveryTime(EventEnvelope item, bool ask, bool historical)
        {
            // A missed reminder can be held or replayed into a different quiet-hours window.
            bool scheduledAtQuietStart = item.Kind == "due" && item.Subject.Type != "reminder-missed";
            DateTimeOffset at = scheduledAtQuietStart ? now : AvailabilityRules.DeliverAt(profile.QuietHours, item.Category!, now);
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

        void DeliverPending(KeyValuePair<(string Type, string Id, string Category), PendingNotice> pending)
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
            DateTimeOffset at = DeliveryTime(item, ask, pending.Value.Historical);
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

            if (rate.Admit(profile.Recipient!, device, pending.Key, item, breakthrough, ask, pending.Value.Historical, now,
                out bool rateLimited) is DateTimeOffset retryAt)
            {
                if (rateLimited) (breakthrough ? limitedBreakthroughs : limitedOrdinary).Add(pending.Key);
                WakeAt(retryAt);
                return;
            }

            waiting.Remove(pending.Key);
            Delivered(item, ask, pending.Value.Historical);
        }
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

    private int Summarize(List<(string Type, string Id, string Category)> limited, DateTimeOffset now,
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

    private static int CategoryPriority(EventEnvelope item) => item.Category switch
    {
        "decision-needed" => 0,
        "incident" => 1,
        "uncertain-effect" => 2,
        "failed-check" => 3,
        "blocked" => 4,
        _ => item.Kind == "due" ? 5 : 6,
    };

    private sealed record PendingNotice(EventEnvelope Envelope, bool HasDeliveredState, long Sequence, bool Historical);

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
    private readonly Dictionary<(string Person, string Device), (DateTimeOffset Until, int Count)> catchUpPasses = [];

    private readonly Dictionary<(string Person, string Device), int> liveDevices = [];

    internal void FollowLive(string person, string device)
    {
        lock (people)
        {
            var key = (person, device);
            liveDevices[key] = liveDevices.GetValueOrDefault(key) + 1;
        }
    }

    internal void StopFollowingLive(string person, string device)
    {
        lock (people)
        {
            var key = (person, device);
            if (liveDevices[key] == 1) liveDevices.Remove(key);
            else liveDevices[key]--;
        }
    }

    internal bool IsAdmitted(EventEnvelope occurrence, DateTimeOffset? admittedBy = null)
    {
        lock (people)
        {
            return admittedOccurrences.TryGetValue(Identity(occurrence), out DateTimeOffset at) && (admittedBy is null || at <= admittedBy);
        }
    }

    private static (string Person, string Key, string Id) Identity(EventEnvelope occurrence)
        => (occurrence.To!, occurrence.Key, occurrence.Occurrence ?? occurrence.At);

    internal DateTimeOffset? TakeCatchUp(string person, string device, DateTimeOffset now)
    {
        lock (people)
        {
            var key = (person, device);
            DateTimeOffset? retryAt = CatchUpRetryAt(key, now);
            if (retryAt is null) CountCatchUp(key, now);
            return retryAt;
        }
    }

    private DateTimeOffset? CatchUpRetryAt((string Person, string Device) key, DateTimeOffset now)
    {
        if (catchUpPasses.TryGetValue(key, out var pass) && pass.Until > now)
            return pass.Count >= RemoteEventDelivery.CatchUpPerPass ? pass.Until : null;
        return catchUpPasses.Count >= MaxPeople && catchUpPasses.Values.All(p => p.Until > now)
            ? catchUpPasses.Values.Min(p => p.Until)
            : null;
    }

    private void CountCatchUp((string Person, string Device) key, DateTimeOffset now)
    {
        if (catchUpPasses.TryGetValue(key, out var pass) && pass.Until > now)
        {
            catchUpPasses[key] = (pass.Until, pass.Count + 1);
            return;
        }

        if (catchUpPasses.Count >= MaxPeople)
        {
            foreach (var expired in catchUpPasses.Where(p => p.Value.Until <= now).Select(p => p.Key).ToArray())
                catchUpPasses.Remove(expired);
        }
        catchUpPasses[key] = (now + RemoteEventDelivery.CatchUpGap, 1);
    }

    internal bool HasDeliveredState(string person, (string Type, string Id, string Category) subject, DateTimeOffset now)
    {
        lock (people)
        {
            return people.TryGetValue(person, out List<DeliveredNotice>? deliveries) &&
                deliveries.Any(notice => notice.Subject == subject && notice.Until > now);
        }
    }

    internal DateTimeOffset? Admit(string person, string device, (string Type, string Id, string Category) subject, EventEnvelope occurrence,
        bool breakthrough, bool ask, bool historical, DateTimeOffset now, out bool rateLimited)
    {
        rateLimited = false;
        lock (people)
        {
            var deviceKey = (person, device);
            if (historical && CatchUpRetryAt(deviceKey, now) is DateTimeOffset catchUpAt)
                return catchUpAt;

            var replay = Identity(occurrence);
            if (admittedOccurrences.ContainsKey(replay))
            {
                if (historical) CountCatchUp(deviceKey, now);
                return null;
            }

            // An occurrence still awaiting its first admission must leave the live device's allowance available.
            // It can receive the shared admission as soon as the live device admits it.
            if (historical && liveDevices.Keys.Any(key => key.Person == person && key.Device != device))
                return now + RemoteEventDelivery.CatchUpGap;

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
            admittedOccurrences.Add(replay, now);
            admittedOrder.Enqueue(replay);
            if (historical) CountCatchUp(deviceKey, now);
            if (admittedOrder.Count > EventJournal.DefaultCapacity)
                admittedOccurrences.Remove(admittedOrder.Dequeue());
            return null;
        }
    }

    private sealed record DeliveredNotice((string Type, string Id, string Category) Subject, bool Breakthrough, bool Ask, DateTimeOffset Until);
}
