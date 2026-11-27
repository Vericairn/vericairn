// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;

namespace Vericairn.Daemon;

/// <summary>The runtime's bounded notification projection of one authenticated Remote event subscription.</summary>
internal sealed class RemoteEventDelivery
{
    private static readonly TimeSpan Coalescing = TimeSpan.FromMinutes(2);
    private const int MaxSubjects = 512;
    private const int MaxAsks = 3;
    private static readonly TimeSpan AskDeliveryGap = TimeSpan.FromSeconds(1);
    private readonly Dictionary<(string Type, string Id, string Category), EventEnvelope> waiting = [];
    private readonly Dictionary<(string Type, string Id, string Category), DateTimeOffset> recentlyDelivered = [];

    private DateTimeOffset nextAskDelivery;

    internal bool Holding => waiting.Count > 0;

    internal DateTimeOffset? NextDelivery { get; private set; }

    internal IReadOnlyList<EventEnvelope> Advance(
        IReadOnlyList<EventEnvelope> arrivals, CommunicationProfile profile, DateTimeOffset now, Func<EventEnvelope, bool> readable)
    {
        foreach (var expired in recentlyDelivered.Where(item => item.Value <= now).Select(item => item.Key).ToArray())
            recentlyDelivered.Remove(expired);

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
            if (waiting.TryGetValue(subject, out EventEnvelope? earlier))
            {
                if (!IsAsk(earlier) || IsAsk(envelope)) waiting[subject] = envelope;
            }
            else if (waiting.Count < MaxSubjects)
            {
                waiting.Add(subject, envelope);
            }
        }

        var due = new List<EventEnvelope>();
        NextDelivery = null;
        int asks = 0;
        foreach (var pending in waiting.ToArray())
        {
            EventEnvelope item = pending.Value;
            bool breakthrough = (profile.QuietHours?.Breakthrough ?? AvailabilityRules.DefaultBreakthrough).Contains(item.Category!, StringComparer.Ordinal);
            if (profile.Unavailable is not null && !breakthrough)
                continue;
            if (!breakthrough && !ProgressAllowed(item, profile))
            {
                waiting.Remove(pending.Key);
                continue;
            }

            // A due event is raised at the reminder's own scheduled delivery time.
            DateTimeOffset at = item.Kind == "due" ? now : AvailabilityRules.DeliverAt(profile.QuietHours, item.Category!, now);
            if (recentlyDelivered.TryGetValue(pending.Key, out DateTimeOffset coalescedUntil) && coalescedUntil > at)
                at = coalescedUntil;
            bool ask = IsAsk(item);
            if (ask && nextAskDelivery > at) at = nextAskDelivery;
            if (at > now)
            {
                if (NextDelivery is null || at < NextDelivery.Value) NextDelivery = at;
                continue;
            }

            waiting.Remove(pending.Key);
            if (!readable(item)) continue;

            if (ask && ++asks == MaxAsks) nextAskDelivery = now + AskDeliveryGap;
            due.Add(item);
            if (recentlyDelivered.Count < MaxSubjects)
                recentlyDelivered[pending.Key] = now + Coalescing;
        }

        return due;
    }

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
