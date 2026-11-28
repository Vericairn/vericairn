// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;

namespace Vericairn.Daemon;

/// <summary>The runtime's bounded notification projection of one authenticated Remote event subscription.</summary>
internal sealed class RemoteEventDelivery(RemoteNoticeRate? sharedRate = null)
{
    private const int MaxSubjects = 512;
    private const int MaxAsks = 3;
    private static readonly TimeSpan AskDeliveryGap = TimeSpan.FromSeconds(1);
    private readonly Dictionary<(string Type, string Id, string Category), PendingNotice> waiting = [];
    private readonly RemoteNoticeRate rate = sharedRate ?? new();

    private DateTimeOffset nextAskDelivery;
    private DateTimeOffset nextBreakthroughSummary;
    private DateTimeOffset nextOrdinarySummary;
    private long sequence;

    internal bool Holding => waiting.Count > 0;

    internal DateTimeOffset? NextDelivery { get; private set; }

    internal RemoteNotificationBacklog? Summary { get; private set; }

    internal IReadOnlyList<EventEnvelope> Advance(
        IReadOnlyList<EventEnvelope> arrivals, CommunicationProfile profile, DateTimeOffset now, Func<EventEnvelope, bool> readable)
    {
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

        var due = new List<EventEnvelope>();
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

            // A due event is raised at the reminder's own scheduled delivery time.
            DateTimeOffset at = item.Kind == "due" ? now : AvailabilityRules.DeliverAt(profile.QuietHours, item.Category!, now);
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

            if (rate.Admit(profile.Recipient!, pending.Key, (item.Key, item.Occurrence ?? item.At), breakthrough, now, out bool rateLimited) is DateTimeOffset retryAt)
            {
                if (rateLimited) (breakthrough ? limitedBreakthroughs : limitedOrdinary).Add(pending.Key);
                WakeAt(retryAt);
                continue;
            }

            waiting.Remove(pending.Key);
            if (ask && ++asks == MaxAsks) nextAskDelivery = now + AskDeliveryGap;
            due.Add(item);
        }

        // Keep asks even when the pending queue fills. Trim lower priority notices first, newest first within the same rank.
        if (waiting.Count > MaxSubjects)
        {
            foreach (var excess in waiting.Where(p => !IsAsk(p.Value.Envelope))
                .OrderByDescending(p => CategoryPriority(p.Value.Envelope)).ThenBy(p => p.Value.HasDeliveredState)
                .ThenByDescending(p => p.Value.Sequence).Take(waiting.Count - MaxSubjects).ToArray())
            {
                waiting.Remove(excess.Key);
            }
        }

        int ordinary = Summarize(limitedOrdinary, now, ref nextOrdinarySummary);
        int breakthroughCount = Summarize(limitedBreakthroughs, now, ref nextBreakthroughSummary);
        if (ordinary > 0 || breakthroughCount > 0)
            Summary = new(ordinary, breakthroughCount);

        return due;
    }

    private int Summarize(List<(string Type, string Id, string Category)> limited, DateTimeOffset now, ref DateTimeOffset nextSummary)
    {
        if (now < nextSummary) return 0;
        int count = limited.Count(waiting.ContainsKey);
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


// A recipient's streams share two rolling allowances. Replaying one journal occurrence to another device shares its slot.
internal sealed class RemoteNoticeRate
{
    internal const int NoticesPerWindow = EventVocabulary.RemoteNoticesPerWindow;
    private const int MaxPeople = 512;
    internal const int BreakthroughsPerWindow = EventVocabulary.RemoteBreakthroughNoticesPerWindow;
    internal static readonly TimeSpan Window = EventVocabulary.RemoteNoticeWindow;
    private readonly Dictionary<string, List<DeliveredNotice>> people = new(StringComparer.Ordinal);

    internal bool HasDeliveredState(string person, (string Type, string Id, string Category) subject, DateTimeOffset now)
    {
        lock (people)
        {
            return people.TryGetValue(person, out List<DeliveredNotice>? deliveries) &&
                deliveries.Any(notice => notice.Subject == subject && notice.Until > now);
        }
    }

    internal DateTimeOffset? Admit(string person, (string Type, string Id, string Category) subject, (string Key, string Id) occurrence,
        bool breakthrough, DateTimeOffset now, out bool rateLimited)
    {
        rateLimited = false;
        lock (people)
        {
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
                if (delivered.Occurrence == occurrence)
                    return null;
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

            deliveries.Add(new(subject, occurrence, breakthrough, now + Window));
            return null;
        }
    }

    private sealed record DeliveredNotice((string Type, string Id, string Category) Subject, (string Key, string Id) Occurrence, bool Breakthrough, DateTimeOffset Until);
}
