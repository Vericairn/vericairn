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
            bool breakthrough = IsBreakthrough(profile, category);
            bool hasDeliveredState = rate.HasDeliveredState(profile.Recipient!, subject, now);
            if (waiting.TryGetValue(subject, out PendingNotice? earlier))
            {
                if (!IsAsk(earlier.Envelope) || IsAsk(envelope))
                    waiting[subject] = new(envelope, earlier.HasDeliveredState || hasDeliveredState, earlier.Sequence);
            }
            else if (waiting.Count < MaxSubjects || breakthrough || hasDeliveredState)
            {
                // Breakthrough and coalesced updates have room even when new subjects fill the queue.
                waiting.Add(subject, new(envelope, hasDeliveredState, sequence++));
            }
        }

        var due = new List<EventEnvelope>();
        NextDelivery = null;
        Summary = null;
        var limitedBreakthroughs = new List<(string Type, string Id, string Category)>();
        int asks = 0;
        var pendingNotices = waiting.OrderByDescending(p => Priority(profile, p.Value)).ThenBy(p => p.Value.Sequence).ToArray();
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

            if (rate.Admit(profile.Recipient!, pending.Key, item.Key, breakthrough, now, out bool rateLimited) is DateTimeOffset retryAt)
            {
                if (rateLimited && breakthrough) limitedBreakthroughs.Add(pending.Key);
                WakeAt(retryAt);
                continue;
            }

            waiting.Remove(pending.Key);
            if (ask && ++asks == MaxAsks) nextAskDelivery = now + AskDeliveryGap;
            due.Add(item);
        }

        // An ask burst or a coalesced update can briefly exceed the queue bound during this pass.
        if (waiting.Count > MaxSubjects)
        {
            foreach (var excess in pendingNotices.Where(p => waiting.ContainsKey(p.Key)).Skip(MaxSubjects))
                waiting.Remove(excess.Key);
        }

        if (now >= nextBreakthroughSummary)
        {
            int count = limitedBreakthroughs.Count(waiting.ContainsKey);
            if (count > 0)
            {
                Summary = new(0, count);
                nextBreakthroughSummary = now + RemoteNoticeRate.Window;
            }
        }

        return due;
    }

    private void WakeAt(DateTimeOffset at)
    {
        if (NextDelivery is null || at < NextDelivery.Value) NextDelivery = at;
    }

    private static bool IsBreakthrough(CommunicationProfile profile, string category) =>
        (profile.QuietHours?.Breakthrough ?? AvailabilityRules.DefaultBreakthrough).Contains(category, StringComparer.Ordinal);

    private static int Priority(CommunicationProfile profile, PendingNotice notice) =>
        IsBreakthrough(profile, notice.Envelope.Category!) ? 2 : notice.HasDeliveredState ? 1 : 0;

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


// One rolling window per recipient. Streams to the same person share the budget, and a second device may
// receive the same notice without using another slot. Saturated windows postpone every new subject alike.
internal sealed class RemoteNoticeRate
{
    internal const int NoticesPerWindow = 12;
    private const int MaxPeople = 512;
    internal const int BreakthroughsPerWindow = 60;
    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(2);
    private readonly Dictionary<string, List<DeliveredNotice>> people = new(StringComparer.Ordinal);

    internal bool HasDeliveredState(string person, (string Type, string Id, string Category) subject, DateTimeOffset now)
    {
        lock (people)
        {
            return people.TryGetValue(person, out List<DeliveredNotice>? deliveries) &&
                deliveries.Any(notice => notice.Subject == subject && notice.Until > now);
        }
    }

    internal DateTimeOffset? Admit(string person, (string Type, string Id, string Category) subject, string eventKey,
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
                if (delivered.EventKey == eventKey)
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

            deliveries.Add(new(subject, eventKey, breakthrough, now + Window));
            return null;
        }
    }

    private sealed record DeliveredNotice((string Type, string Id, string Category) Subject, string EventKey, bool Breakthrough, DateTimeOffset Until);
}
