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
    private static readonly TimeSpan AskDeliveryGap = TimeSpan.FromSeconds(1);
    private readonly Dictionary<(string Type, string Id, string Category), PendingNotice> waiting = [];
    private readonly RemoteNoticeRate rate = sharedRate ?? new();

    private DateTimeOffset nextAskDelivery;
    private DateTimeOffset nextBreakthroughSummary;
    private DateTimeOffset nextOrdinarySummary;
    private int overflowedOrdinaryAsks;
    private int overflowedBreakthroughAsks;
    private long sequence;

    internal bool Holding => waiting.Count > 0;

    internal DateTimeOffset? NextDelivery { get; private set; }

    internal RemoteNotificationBacklog? Summary { get; private set; }

    internal IReadOnlyList<EventEnvelope> Advance(
        IReadOnlyList<EventEnvelope> arrivals, CommunicationProfile profile, DateTimeOffset now, Func<EventEnvelope, bool> readable)
    {
        var due = new List<EventEnvelope>();
        foreach (EventEnvelope envelope in arrivals)
        {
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

            // Two projections of the same ask concern the same subject. The ask and request projections preserve the cap even
            // when an attention item for that subject arrives in the same pass.
            bool hasDeliveredState = rate.HasDeliveredState(profile.Recipient!, subject, now);
            if (waiting.TryGetValue(subject, out PendingNotice? earlier))
            {
                if (!IsAsk(earlier.Envelope) || IsAsk(envelope))
                    waiting[subject] = new(envelope, earlier.HasDeliveredState || hasDeliveredState, earlier.Sequence);
            }
            else
            {
                waiting.Add(subject, new(envelope, hasDeliveredState, sequence++));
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
        foreach (var pending in pendingNotices)
        {
            EventEnvelope item = pending.Value.Envelope;
            bool breakthrough = IsBreakthrough(profile, item.Category!);
            if (profile.Unavailable is not null && !breakthrough)
                continue;
            if (!breakthrough && !ProgressAllowed(item, profile))
            {
                waiting.Remove(pending.Key);
                continue;
            }

            // Advance and opening reminders can be scheduled for the start of quiet hours. A missed
            // reminder can be replayed or rate-held into a different quiet window, so recheck that hold.
            bool scheduledAtQuietStart = item.Kind == "due" && item.Subject.Type != "reminder-missed";
            DateTimeOffset at = scheduledAtQuietStart ? now : AvailabilityRules.DeliverAt(profile.QuietHours, item.Category!, now);
            bool ask = IsAsk(item);
            if (ask && nextAskDelivery > at) at = nextAskDelivery;
            if (at > now)
            {
                WakeAt(at);
                continue;
            }

            if (!readable(item))
            {
                waiting.Remove(pending.Key);
                continue;
            }

            if (rate.Admit(profile.Recipient!, device, pending.Key, (item.Key, item.Occurrence ?? item.At), breakthrough, ask, now, out bool rateLimited) is DateTimeOffset retryAt)
            {
                if (rateLimited) (breakthrough ? limitedBreakthroughs : limitedOrdinary).Add(pending.Key);
                WakeAt(retryAt);
                continue;
            }

            waiting.Remove(pending.Key);
            if (ask && ++asks == MaxAsks) nextAskDelivery = now + AskDeliveryGap;
            due.Add(item);
        }

        TrimWaiting(profile);
        int ordinary = Summarize(limitedOrdinary, now, ref nextOrdinarySummary, ref overflowedOrdinaryAsks,
            profile.Unavailable is null && AvailabilityRules.DeliverAt(profile.QuietHours, "decision-needed", now) <= now);
        int breakthroughCount = Summarize(limitedBreakthroughs, now, ref nextBreakthroughSummary, ref overflowedBreakthroughAsks,
            includeOverflow: true);
        if (ordinary > 0 || breakthroughCount > 0)
            Summary = new(ordinary, breakthroughCount);

        return due;
    }

    internal void ConfirmDelivered(IReadOnlyList<EventEnvelope> notices) => rate.ConfirmDelivered(device, notices);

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


// A recipient's devices share two rolling allowances. A replay to the same device can reuse its admission.
internal sealed class RemoteNoticeRate
{
    internal const int NoticesPerWindow = EventVocabulary.RemoteNoticesPerWindow;
    private const int MaxPeople = 512;
    internal const int BreakthroughsPerWindow = EventVocabulary.RemoteBreakthroughNoticesPerWindow;
    internal static readonly TimeSpan Window = EventVocabulary.RemoteNoticeWindow;
    private readonly Dictionary<string, List<DeliveredNotice>> people = new(StringComparer.Ordinal);
    // An occurrence identifies one journal position across all streams. Keep a journal's worth of device admissions
    // independently of the rolling windows so resuming the same device does not consume fresh slots.
    private readonly HashSet<(string Person, string Device, string Key, string Id)> admittedOccurrences = [];
    private readonly Queue<(string Person, string Device, string Key, string Id)> admittedOrder = new();

    internal bool HasDeliveredState(string person, (string Type, string Id, string Category) subject, DateTimeOffset now)
    {
        lock (people)
        {
            return people.TryGetValue(person, out List<DeliveredNotice>? deliveries) &&
                deliveries.Any(notice => notice.Subject == subject && notice.Until > now);
        }
    }

    internal DateTimeOffset? Admit(string person, string device, (string Type, string Id, string Category) subject, (string Key, string Id) occurrence,
        bool breakthrough, bool ask, DateTimeOffset now, out bool rateLimited)
    {
        rateLimited = false;
        lock (people)
        {
            var replay = (person, device, occurrence.Key, occurrence.Id);
            if (admittedOccurrences.Contains(replay))
                return null;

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
            return null;
        }
    }

    internal void ConfirmDelivered(string device, IReadOnlyList<EventEnvelope> notices)
    {
        lock (people)
        {
            foreach (EventEnvelope notice in notices)
            {
                if (notice.To is null || notice.Change is not ("raised" or "changed")) continue;
                var replay = (notice.To, device, notice.Key, notice.Occurrence ?? notice.At);
                if (!admittedOccurrences.Add(replay)) continue;
                admittedOrder.Enqueue(replay);
                if (admittedOrder.Count > EventJournal.DefaultCapacity)
                    admittedOccurrences.Remove(admittedOrder.Dequeue());
            }
        }
    }

    private sealed record DeliveredNotice((string Type, string Id, string Category) Subject, bool Breakthrough, bool Ask, DateTimeOffset Until);
}
