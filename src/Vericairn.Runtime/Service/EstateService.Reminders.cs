// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Types;
using Vericairn.Runtime.Events;
using Vericairn.Runtime.Policies;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private const string ReminderMetaKey = "reminders:1";
    private const string ReminderClockMetaKey = "reminders-clock:1";
    private const string ReminderAdvance = "reminder-advance";
    private const string ReminderStart = "reminder-start";
    private const string ReminderMissed = "reminder-missed";
    private static readonly TimeSpan ReminderDeliveryGrace = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ReminderClockTolerance = TimeSpan.FromSeconds(1);
    // Windows interrupt time has system-tick precision. Allow the UTC and elapsed samples that much skew.
    private static readonly TimeSpan SleepCountingClockTolerance = TimeSpan.FromMilliseconds(20);
    private readonly ConcurrentDictionary<string, byte> remindersReadOverNetwork = new(StringComparer.Ordinal);
    private ReminderClockSample? reminderClockSample;
    private ReminderSleepAnchor? reminderSleepAnchor;
    private bool reminderSleepAnchorStored;

    internal void ObserveReminderRead(string key, string kind, string subjectType, string? profile)
    {
        if (kind == "due" && subjectType == ReminderMissed && PairedReminderProfile(profile) &&
            remindersReadOverNetwork.TryAdd(key, 0))
            MarkEventsDirty();
    }

    private static bool PairedReminderProfile(string? profile) => profile is "local-network" or "relay";

    private void ObserveReminderAttentionRead(AttentionResponse attention)
    {
        foreach (AttentionNotice notice in attention.Items)
        {
            if (notice.Reminder is { Deliverable: true, Kind: ReminderMissed } reminder &&
                remindersReadOverNetwork.TryAdd(reminder.EventKey, 0))
                MarkEventsDirty();
        }
    }

    private sealed record ReminderWindow(string Occurrence, string To, string Title, DateTimeOffset Opening, DateTimeOffset Closing,
        string Zone, DateTimeOffset Ready, DateTimeOffset? Taken, IReadOnlyList<TimeSpan> Offsets, IReadOnlyList<EventReference> Sources,
        IReadOnlyList<string> Related, string? DutyRule = null);

    private sealed record ReminderAttempt(string Epoch, DateTimeOffset ObservedAt, bool Committed = false);

    private sealed record ReminderClockSample(DateTimeOffset WallTime, long Timestamp, DateTimeOffset ConfirmedTime);

    private sealed record ReminderSleepAnchor(DateTimeOffset WallTime, TimeSpan Uptime, Guid? BootId);

    private sealed record ReminderNotice(string Kind, DateTimeOffset Due, List<ReminderAttempt> Attempts, bool NetworkRead = false,
        int Generation = 0, bool ClosingConfirmed = false)
    {
        internal string Name => Kind + "/" + Due.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) +
            (Generation == 0 ? string.Empty : "/" + Generation.ToString(CultureInfo.InvariantCulture));

        internal string Category => Kind == ReminderMissed ? "blocked" : "information";
    }

    // This outbox lives beside the journal in the estate's owner-only live store, and survives a journal epoch reset. Delivery
    // attempts can therefore share one stable occurrence and event key even when an unclean restart makes delivery uncertain.
    private sealed record KeptWindow(ReminderWindow Window, Dictionary<string, ReminderNotice> Notices, bool Active = true,
        int MissedGeneration = 0, string? Withdrawal = null);

    private Dictionary<string, KeptWindow> ReadReminders() =>
        session.Live.Meta(ReminderMetaKey) is string kept
            ? JsonSerializer.Deserialize<Dictionary<string, KeptWindow>>(kept, ProtocolJson.Options) ?? []
            : [];

    private static IEnumerable<ReminderWindow> FlowReminderWindows(EstateModel model, DateTimeOffset now, string estateOperator, IReadOnlySet<string> errors)
    {
        foreach (RecordEnvelope goal in model.Current("goal").Where(FlowRuns.IsRun))
        {
            if (!ReminderGoalCurrent(model, goal, errors) || goal.AtTime > now) continue;

            (FlowDefinition? flow, _) = FlowRuns.Resolve(model, goal);
            if (flow is null) continue;
            FlowRuns.Configuration config = FlowRuns.Configure(model, goal, flow);
            if (!flow.Steps.Any(step => config.Timing(step).RemindBefore is not null)) continue;

            FlowPosition.Position position = FlowPosition.Derive(model, goal, now, deliver: false);
            string root = model.Chain(goal)[0];

            foreach (FlowPosition.StepInstance step in position.Steps)
            {
                if (step.ReminderDue is not { At: DateTimeOffset opening, ReminderEnd: DateTimeOffset closing, ReminderReadyAt: DateTimeOffset ready } due
                    || closing <= opening || config.Timing(step.Step).RemindBefore is not { } offsets)
                {
                    continue;
                }

                // The step, run revision, resolved flow, configuration records and time source pin this window. A change to any
                // input can never authorize an older review or keep that review's acknowledgment on a replacement window.
                string zone = due.Zone;
                RecordEnvelope? from = due.From;
                RecordEnvelope? timing = config.Values.GetValueOrDefault(FlowTiming.WhenOption + step.Step.Key)?.Record;
                RecordEnvelope? zoneSetting = config.Values.GetValueOrDefault(FlowTiming.ZoneOption)?.Record;
                RecordEnvelope[] pins = [.. new[] { goal, from, timing, zoneSetting }.OfType<RecordEnvelope>().DistinctBy(record => record.Id)];
                if (pins.Any(record => !ReminderRecordUsable(model, record, errors))) continue;
                string key = Digest(JsonSerializer.Serialize(new
                {
                    kind = "step", step = step.Name, flow = flow.Pin.Hash, zone, opening, closing,
                    sources = pins.Select(record => record.ComputedHash),
                }, ProtocolJson.Options));
                // For a reserved act, a request or assignment merely waits for the person. Only the resulting record settles it.
                DateTimeOffset? taken = step.Step.Reserved is not null ? step.DoneAt : step.Assignment?.AtTime ?? step.DoneAt;
                string recipient = step.Step.Reserved is null ? GoalRules.AccepterOf(model, goal).Principal ?? estateOperator : estateOperator;
                yield return new(key, recipient, step.Step.Title, opening, closing, zone, ready > goal.AtTime ? ready : goal.AtTime,
                    taken, offsets, [.. pins.Select(record => new EventReference(record.Type, record.Id, record.ComputedHash))], [root, goal.Id]);
            }
        }
    }

    private IEnumerable<ReminderWindow> DutyReminderWindows(EstateModel model, DateTimeOffset now, string estateOperator, IReadOnlySet<string> errors)
    {
        var schedules = model.Current("estate-policy").Where(policy => EstateModel.BodyString(policy, "state") == "active" &&
                ReminderRecordUsable(model, policy, errors))
            .SelectMany(policy => PolicyRecords.Items(PolicyRecords.Property(policy.Body, "rules")).Where(DutyRecords.IsDuty)
                .Select(rule => (Policy: policy, Rule: rule, Reminders: PolicyRecords.Property(
                    PolicyRecords.Property(PolicyRecords.Property(rule, "parameters"), "schedule"), "reminders"))))
            .Where(selection => selection.Reminders.ValueKind == JsonValueKind.Object).ToArray();
        if (schedules.Length == 0) yield break;

        PolicyBasis basis = PolicySnapshot(model, PolicySources.Registry(), RecordParser.FormatTimestamp(now), preview: true);
        foreach (var (policy, rule, reminders) in schedules)
        {
            if (FlowTiming.ReminderOffsets(reminders) is not { } offsets || PolicyRecords.Text(reminders, "zone") is not { } zone) continue;
            var context = new PolicyRuleContext(basis, policy, rule);
            RecordEnvelope origin = DutyRecords.Origin(model, policy, context.Key);
            if (origin.AtTime > now || !ReminderRecordUsable(model, origin, errors)) continue;
            DutyOccurrence? occurrence;
            PolicyFinding? evaluated;
            try
            {
                occurrence = RecurringDuty.Occurrences(context).SingleOrDefault(item => item.Origin.Id == origin.Id);
                evaluated = occurrence is null ? null : new DutyProofEvaluation(context).Finding(occurrence);
            }
            catch (Exception exception) when (exception is PolicyInputException or PolicyParameterException)
            {
                continue;
            }

            if (occurrence is null || evaluated is not { Verdict: not "unavailable", Duty: { EndedReason: null } duty }
                || DutyRecords.Time(duty.DueAt) is not DateTimeOffset opening || DutyRecords.Time(duty.Deadline) is not DateTimeOffset closing
                || DutyRecords.Time(EstateModel.BodyString(origin, "startsAt")) is not DateTimeOffset activation || closing <= opening)
            {
                continue;
            }

            string identity = model.Chain(policy)[0];
            string key = PolicyBasis.Hash(new { kind = "duty", origin.ComputedHash, context.Key, duty.SubjectIdentity, duty.Occurrence, zone, opening, closing });
            var source = new EventReference(origin.Type, origin.Id, origin.ComputedHash);
            RecordEnvelope declaredSubject = RecurringDuty.Subject(model, occurrence.Parameters);
            if (!ReminderRecordUsable(model, declaredSubject, errors) ||
                evaluated.Evidence.Any(reference => !ReminderSourceUsable(model, reference.Id, reference.Hash, errors)))
                continue;
            var subject = new EventReference(declaredSubject.Type, declaredSubject.Id, declaredSubject.ComputedHash);
            yield return new(key, estateOperator, EstateModel.BodyString(policy, "title") ?? context.Key, opening, closing, zone,
                activation, DutyRecords.Time(duty.CompletedAt), offsets, [source, subject], [identity, origin.Id, subject.Id], context.Key);
        }
    }

    private (DateTimeOffset ConfirmedTime, bool ElapsedObserved) ObserveReminderClock(DateTimeOffset now, long clockStamp)
    {
        DateTimeOffset confirmedTime = now;
        bool elapsedObserved = false;
        if (reminderClockSample is { } sample && clockStamp >= sample.Timestamp)
        {
            TimeSpan elapsed = eventClock.GetElapsedTime(sample.Timestamp, clockStamp);
            elapsedObserved = elapsed >= ReminderClockTolerance;
            DateTimeOffset projected = sample.ConfirmedTime + elapsed;
            if (now > projected && (now - sample.WallTime - elapsed).Duration() > ReminderClockTolerance)
            {
                // Keep the elapsed-time estimate on this pass, and measure recovery from the new wall time.
                confirmedTime = projected;
            }
            else if (!elapsedObserved && (now >= sample.WallTime || now > projected))
            {
                // Accumulate a full observation interval, including brief corrections that are still ahead of the estimate.
                return (sample.ConfirmedTime < sample.WallTime && projected < now ? projected : now, false);
            }
        }

        reminderClockSample = new(now, clockStamp, confirmedTime);
        return (confirmedTime, elapsedObserved);
    }

    private (DateTimeOffset ConfirmedTime, bool ElapsedObserved) ObserveSleepCountingReminderClock(DateTimeOffset now, SleepCountingClockSample sample)
    {
        if (reminderSleepAnchor is null && session.Live.Meta(ReminderClockMetaKey) is { Length: > 0 } saved)
        {
            reminderSleepAnchorStored = true;
            try
            {
                ReminderSleepAnchor? stored = JsonSerializer.Deserialize<ReminderSleepAnchor>(saved, ProtocolJson.Options);
                if (stored is { BootId: Guid boot, WallTime: var wall, Uptime: var uptime } &&
                    boot != Guid.Empty && boot == sample.BootId && wall != default && uptime >= TimeSpan.Zero)
                    reminderSleepAnchor = stored;
            }
            catch (JsonException)
            {
                // This clock comparison is only useful when its original sample can be read.
            }
        }

        DateTimeOffset projected = now;
        bool elapsedObserved = false;
        if (reminderSleepAnchor is { } anchor && anchor.BootId == sample.BootId && sample.Uptime >= anchor.Uptime &&
            sample.Uptime - anchor.Uptime <= DateTimeOffset.MaxValue - anchor.WallTime)
        {
            TimeSpan elapsed = sample.Uptime - anchor.Uptime;
            elapsedObserved = elapsed > TimeSpan.Zero;
            projected = anchor.WallTime.ToUniversalTime() + elapsed;
            if (now - projected > SleepCountingClockTolerance)
            {
                // Keep the last agreement while wall time stays ahead. Only a gap needs a durable anchor.
                if (!reminderSleepAnchorStored && anchor.BootId is Guid boot && boot != Guid.Empty)
                {
                    session.Live.SetMeta(ReminderClockMetaKey, JsonSerializer.Serialize(anchor, ProtocolJson.Options));
                    reminderSleepAnchorStored = true;
                }

                return (projected, elapsedObserved);
            }
        }

        if (reminderSleepAnchorStored)
        {
            session.Live.SetMeta(ReminderClockMetaKey, string.Empty);
            reminderSleepAnchorStored = false;
        }

        reminderSleepAnchor = new(now, sample.Uptime, sample.BootId);
        // A backward correction can land before a closing already reached by elapsed time on this pass.
        return (projected > now ? projected : now, elapsedObserved);
    }

    private (List<PendingEvent> Pending, Action Committed) ReminderEvents(EstateModel model, DateTimeOffset now, long clockStamp,
        SleepCountingClockSample? sleepSample, EventJournal events)
    {
        if (model.CurrentEstate is not { } charter || EstateModel.BodyString(charter, "operator") is not { } estateOperator) return ([], static () => { });

        HashSet<string> errors = ReminderRecordErrors(model);
        var windows = FlowReminderWindows(model, now, estateOperator, errors).Concat(DutyReminderWindows(model, now, estateOperator, errors))
            .ToDictionary(window => window.Occurrence, StringComparer.Ordinal);
        Dictionary<string, KeptWindow> kept = ReadReminders();
        (DateTimeOffset confirmedTime, bool elapsedObserved) = sleepSample is { } sample
            ? ObserveSleepCountingReminderClock(now, sample)
            : ObserveReminderClock(now, clockStamp);
        var pending = new List<PendingEvent>();
        var attempted = new List<ReminderNotice>();
        var withdrawn = new List<string>();
        var networkReads = remindersReadOverNetwork.Keys.ToHashSet(StringComparer.Ordinal);
        var changed = false;

        foreach (KeptWindow original in kept.Values.ToArray())
        {
            KeptWindow state = original;
            ReminderWindow window = state.Window;
            foreach (ReminderNotice notice in state.Notices.Values.Where(notice => !notice.NetworkRead).ToArray())
            {
                EventItem item = ReminderItem(window, notice);
                if (!networkReads.Contains(item.Key(item.State))) continue;
                state.Notices[notice.Name] = notice with { NetworkRead = true };
                changed = true;
            }

            // Elapsed time can confirm a provisional miss even if the wall clock went back across closing in this pass.
            bool reachedClosing = sleepSample is not null && elapsedObserved && confirmedTime >= window.Closing;
            if (reachedClosing || now < window.Closing)
            {
                var premature = new ReminderNotice(ReminderMissed, window.Closing, [], Generation: state.MissedGeneration);
                if (state.Notices.TryGetValue(premature.Name, out ReminderNotice? prior) && !prior.ClosingConfirmed)
                {
                    if (reachedClosing)
                    {
                        state.Notices[premature.Name] = prior with { ClosingConfirmed = true };
                        changed = true;
                    }
                    else if (sleepSample is not null || now <= confirmedTime || now < window.Opening ||
                        prior.Attempts.Count == 0 || prior.Attempts[0].ObservedAt - window.Closing > ReminderClockTolerance)
                    {
                        state.Notices.Remove(premature.Name);
                        state = state with
                        {
                            MissedGeneration = state.MissedGeneration + 1,
                            Withdrawal = state.Withdrawal ?? (prior.Attempts.Count == 0 ? null : prior.Name),
                        };
                        kept[window.Occurrence] = state;
                        changed = true;
                    }
                }
            }

            if (state.Withdrawal is { } withdrawal)
            {
                EventItem item = ReminderItem(window, new(ReminderMissed, window.Closing, []));
                string key = item.Key(withdrawal);
                if (!events.WithKey(key, 64).Any(entry => entry.Change == "cleared"))
                    pending.Add(new(key, item.Kind, "cleared", item.Subject, item.Sources, item.To, item.Category, item.Private, item.Related));
                withdrawn.Add(window.Occurrence);
            }

            if (windows.ContainsKey(window.Occurrence)) continue;

            // A paused goal can resume the same window after closing. Keep its delivery and read together
            // until the window retires, including a read received just before the pause was observed.
            if (state.Withdrawal is null && (state.Notices.Count == 0 && state.MissedGeneration == 0 ||
                now >= window.Closing && ReminderWindowRetired(model, window, errors)))
            {
                kept.Remove(window.Occurrence);
                changed = true;
            }
            else if (state.Active)
            {
                kept[window.Occurrence] = state with { Active = false };
                changed = true;
            }
        }

        var quietHours = new Dictionary<string, QuietHoursSetting?>(StringComparer.Ordinal);
        var acknowledgments = new Dictionary<string, Dictionary<string, AttentionAcknowledgment>>(StringComparer.Ordinal);
        foreach (ReminderWindow window in windows.Values.OrderBy(window => window.Opening).ThenBy(window => window.Occurrence, StringComparer.Ordinal))
        {
            bool alreadyTaken = window.Taken is DateTimeOffset taken && taken <= now;
            bool missed = now >= window.Closing && (!alreadyTaken || window.Taken > window.Closing ||
                (window.DutyRule is null && window.Taken == window.Closing));
            if (!kept.TryGetValue(window.Occurrence, out KeptWindow? state))
            {
                state = new(window, []);
                kept.Add(window.Occurrence, state);
                changed = true;
            }
            else if (!state.Active || state.Window.Taken != window.Taken || state.Window.Title != window.Title)
            {
                state = state with { Window = window, Active = true };
                kept[window.Occurrence] = state;
                changed = true;
            }

            if (!quietHours.TryGetValue(window.To, out QuietHoursSetting? quiet))
            {
                quiet = RemoteCommunication(window.To).QuietHours;
                quietHours.Add(window.To, quiet);
            }

            if (!acknowledgments.TryGetValue(window.To, out Dictionary<string, AttentionAcknowledgment>? seen))
            {
                seen = ReadAcknowledgments(window.To);
                acknowledgments.Add(window.To, seen);
            }

            if (missed)
            {
                Notice(ReminderMissed, window.Closing, AvailabilityRules.DeliverAt(quiet, "blocked", now));
            }
            else if (!alreadyTaken && now < window.Closing)
            {
                if (now < window.Opening)
                {
                    foreach (TimeSpan offset in window.Offsets.Where(offset => window.Opening.UtcTicks >= offset.Ticks))
                    {
                        DateTimeOffset due = window.Opening - offset;
                        Notice(ReminderAdvance, due, AvailabilityRules.ReminderAt(quiet, due));
                    }
                }

                Notice(ReminderStart, window.Opening, AvailabilityRules.ReminderAt(quiet, window.Opening));
            }

            void Notice(string kind, DateTimeOffset due, DateTimeOffset deliverAt)
            {
                if (kind != ReminderMissed && now < (deliverAt > window.Ready ? deliverAt : window.Ready)) return;

                bool closingConfirmed = kind == ReminderMissed && confirmedTime >= window.Closing;
                var notice = new ReminderNotice(kind, due, [], Generation: kind == ReminderMissed ? state.MissedGeneration : 0,
                    ClosingConfirmed: closingConfirmed);
                if (!state.Notices.TryAdd(notice.Name, notice))
                {
                    notice = state.Notices[notice.Name];
                    // A fresh wall-clock reading after restart is enough for new misses. Existing provisional misses
                    // still need elapsed-time evidence before they can survive a correction.
                    if (closingConfirmed && elapsedObserved && !notice.ClosingConfirmed)
                    {
                        notice = notice with { ClosingConfirmed = true };
                        state.Notices[notice.Name] = notice;
                        changed = true;
                    }
                }
                else
                {
                    changed = true;
                }

                if (now < deliverAt || seen.ContainsKey(ReminderAttentionKey(window, notice))) return;

                EventItem item = ReminderItem(window, notice);
                string key = item.Key(item.State);
                // Journal commit can fail after the outbox has already recorded its intended delivery. Check for the
                // key before appending again so a recovery in the same epoch can finish that very attempt.
                if (notice.Attempts.LastOrDefault() is not { } latest || latest.Epoch != events.Epoch)
                {
                    notice.Attempts.Add(new(events.Epoch, now));
                    changed = true;
                }
                else if (latest.Committed)
                {
                    return;
                }

                attempted.Add(notice);
                if (events.WithKey(key, 1).Count != 0) return;

                pending.Add(new(key, item.Kind, "raised", item.Subject, item.Sources, item.To, item.Category, item.Private, item.Related));
            }
        }

        if (changed) Save();
        foreach (string read in networkReads) remindersReadOverNetwork.TryRemove(read, out _);
        return (pending, MarkCommitted);

        void Save() => session.Live.SetMeta(ReminderMetaKey, JsonSerializer.Serialize(kept, ProtocolJson.Options));

        void MarkCommitted()
        {
            if (attempted.Count == 0 && withdrawn.Count == 0) return;
            foreach (string occurrence in withdrawn)
                kept[occurrence] = kept[occurrence] with { Withdrawal = null };
            foreach (ReminderNotice notice in attempted)
                notice.Attempts[^1] = notice.Attempts[^1] with { Committed = true };
            Save();
        }
    }

    private static EventItem ReminderItem(ReminderWindow window, ReminderNotice notice) =>
        new("due", new EventReference(notice.Kind, window.Occurrence), window.Sources, notice.Name, window.To, notice.Category, true, window.Related);

    private static string ReminderNoticeId(ReminderWindow window, ReminderNotice notice) =>
        Digest(window.Occurrence + "\n" + notice.Name);

    private static string ReminderAttentionKey(ReminderWindow window, ReminderNotice notice) =>
        $"{ReminderAttentionKind(notice)}:reminder:{ReminderNoticeId(window, notice)}";

    private static string ReminderAttentionKind(ReminderNotice notice) => notice.Kind == ReminderMissed ? "blocker" : "information";

    private static HashSet<string> ReminderRecordErrors(EstateModel model) =>
        model.Findings.Where(finding => finding.Severity == Severity.Error)
            .Select(finding => finding.Location.Split('#', 2)[0]).ToHashSet(StringComparer.Ordinal);

    private static bool ReminderRecordUsable(EstateModel model, RecordEnvelope record, IReadOnlySet<string> errors) =>
        model.Counts(record) && !errors.Contains(record.ExpectedPath);

    private static bool ReminderSourceUsable(EstateModel model, string id, string? hash, IReadOnlySet<string> errors) =>
        model.ById.TryGetValue(id, out RecordEnvelope? record) && record.ComputedHash == hash && ReminderRecordUsable(model, record, errors);

    private static bool ReminderSourcesUsable(EstateModel model, ReminderWindow window, IReadOnlySet<string> errors) =>
        window.Sources.Count > 0 && window.Sources.All(source => ReminderSourceUsable(model, source.Id, source.Hash, errors));

    private static bool ReminderWindowRetired(EstateModel model, ReminderWindow window, IReadOnlySet<string> errors)
    {
        if (!ReminderSourcesUsable(model, window, errors)) return false;
        RecordEnvelope basis = model.ById[window.Sources[0].Id];
        if (basis.Type != "goal") return true;
        RecordEnvelope current = model.Latest(basis);
        if (current.Id != basis.Id) return ReminderRecordUsable(model, current, errors);
        IReadOnlyList<RecordEnvelope> statuses = GoalRules.Statuses(model, basis);
        return statuses.Count > 0 && ReminderRecordUsable(model, statuses[^1], errors) &&
            GoalRules.Status(model, basis) is "closed" or "abandoned" or "impossible" or "achieved";
    }

    private List<string>? RetainedMissedReminderKeys(string principal)
    {
        var keys = new List<string>();
        foreach (KeptWindow kept in ReadReminders().Values.Where(kept => kept.Window.To == principal))
        {
            ReminderWindow window = kept.Window;
            foreach (ReminderNotice notice in kept.Notices.Values.Where(notice => notice.Kind == ReminderMissed))
            {
                EventItem item = ReminderItem(window, notice);
                // An unreadable source makes omission inconclusive. Neither disclose the key nor attest to retirement.
                if (!CanReadEventReference(principal, item.Subject) || !window.Sources.All(source => CanReadEventReference(principal, source)))
                    return null;
                keys.Add(item.Key(item.State));
            }
        }
        return keys;
    }

    private static bool ReminderGoalCurrent(EstateModel model, RecordEnvelope goal, IReadOnlySet<string> errors)
    {
        if (!ReminderRecordUsable(model, goal, errors) || !model.IsCurrent(goal) || GoalRules.Status(model, goal) != "active")
            return false;
        IReadOnlyList<RecordEnvelope> statuses = GoalRules.Statuses(model, goal);
        return statuses.Count > 0 && ReminderRecordUsable(model, statuses[^1], errors);
    }

    private static bool ReminderSourceCurrent(EstateModel model, ReminderWindow window, IReadOnlySet<string> errors)
    {
        if (!ReminderSourcesUsable(model, window, errors)) return false;
        RecordEnvelope basis = model.ById[window.Sources[0].Id];
        if (basis.Type == "goal") return ReminderGoalCurrent(model, basis, errors);
        if (basis.Type != "estate-policy") return false;
        RecordEnvelope policy = model.Latest(basis);
        return ReminderRecordUsable(model, policy, errors) && EstateModel.BodyString(policy, "state") == "active" && DutyRecords.IsDuty(DutyRecords.Rule(policy, window.DutyRule)) &&
            DutyRecords.Origin(model, policy, window.DutyRule).Id == basis.Id;
    }

    private bool MissedReminderReadable(EstateModel model, JournalEntry entry) =>
        entry.Change == "raised" && ReadReminders().GetValueOrDefault(entry.Subject.Id) is { Active: true } state &&
        eventClock.GetUtcNow() >= state.Window.Closing && ReminderSourceCurrent(model, state.Window, ReminderRecordErrors(model)) &&
        state.Notices.Values.Any(notice => notice.Kind == ReminderMissed && ReminderItem(state.Window, notice).Key(notice.Name) == entry.Key);

    private IEnumerable<AttentionNotice> ReminderAttention(EstateModel model, string principal)
    {
        if (journal is null) yield break;
        HashSet<string> errors = ReminderRecordErrors(model);
        DateTimeOffset now = eventClock.GetUtcNow();
        foreach (KeptWindow state in ReadReminders().Values)
        {
            ReminderWindow window = state.Window;
            if (!state.Active || window.To != principal || !ReminderSourceCurrent(model, window, errors)) continue;
            foreach (ReminderNotice notice in state.Notices.Values)
            {
                if (notice.Kind == ReminderMissed && now < window.Closing) continue;
                EventItem item = ReminderItem(window, notice);
                if (!CanReadEventReference(principal, item.Subject) || !window.Sources.All(source => CanReadEventReference(principal, source)))
                    continue;

                string opening = RecordParser.FormatTimestamp(window.Opening);
                string closing = RecordParser.FormatTimestamp(window.Closing);
                string due = RecordParser.FormatTimestamp(notice.Due);
                string id = ReminderNoticeId(window, notice);
                string caption = notice.Kind switch
                {
                    ReminderAdvance => "Upcoming supervised window",
                    ReminderStart => "Supervised window opens",
                    _ => "Supervised window missed",
                };
                yield return new(ReminderAttentionKind(notice), window.Title, $"{caption} at {opening} through {closing} (UTC, scheduled in {window.Zone}).",
                    notice.Kind == ReminderMissed ? "missed" : window.Taken is null ? "reminder" : "taken", due,
                    "Refresh the exact current revision before reviewing or acting.", "reminder", id, id)
                {
                    Target = window.Sources.Count > 0 ? new(window.Sources[0].Type, window.Sources[0].Id, window.Sources[0].Hash) : null,
                    Reminder = new(window.Occurrence, notice.Kind, opening, closing, window.Zone, due, item.Key(item.State),
                        notice.Attempts.Count > 0 &&
                            (notice.Kind == ReminderMissed || window.Taken is null && now < (notice.Kind == ReminderAdvance ? window.Opening : window.Closing)),
                        [.. notice.Attempts.Select(attempt => RecordParser.FormatTimestamp(attempt.ObservedAt))]),
                };

                if (notice.Kind == ReminderMissed && !notice.NetworkRead && notice.Attempts.FirstOrDefault() is { Committed: true } first
                    && first.ObservedAt + ReminderDeliveryGrace <= now)
                {
                    yield return new("failed check", "Observer for supervised window notifications",
                        "The event journal has kept a missed-window alert for at least five minutes without a signed read of the alert over the local network or relay.",
                        "silent", RecordParser.FormatTimestamp(first.ObservedAt),
                        "Check the paired phone and its notification connection. Inspect the original window in attention.", "observer", id, id);
                }
            }
        }
    }
}
