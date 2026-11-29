// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Events;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

/// <summary>The runtime keeps the occurrence and its delivery separate from the work it observes (WATCH-04).</summary>
public sealed class WindowReminderTests
{
    private static readonly EventFilter Due = new(Kinds: ["due"]);

    [Fact]
    public void ReconciliationKeepsTheOriginalWindowAndRequiresFreshReview()
    {
        using var fixture = new FlowFixture(FlowFixture.Timed(When("17:00", "PT1H", "PT15M"), reserved: true));
        fixture.Marked("PREPARED");
        string principal = fixture.Estate.OperatorId;
        string journalPath = Path.Join(fixture.Estate.Root, "test-journal");
        var clock = new ReminderClock(Utc("14:59:59"));
        AttentionNotice advance;
        string expiredCursor;
        int recordCount = fixture.Estate.Load().Records.Count;

        using (EstateService service = Open(fixture, journalPath, clock))
        {
            string before = service.AttentionGet(principal).EventsCursor!;
            Assert.Empty(Reminders(service, principal));
            clock.Now = Utc("15:00:00");
            service.DeriveEvents();
            EventEnvelope first = Assert.Single(service.Events(after: before, filter: Due).Events);
            Assert.Equal(("due", "reminder-advance", principal), (first.Kind, first.Subject.Type, first.To));
            Assert.DoesNotContain("16:00:00", JsonSerializer.Serialize(first, ProtocolJson.Options), StringComparison.Ordinal);
            Assert.Null(service.EventGet(first.Key, fixture.Estate.BuilderId));
            advance = Assert.Single(Reminders(service, principal));
            Assert.Equal(first.Key, advance.Reminder!.EventKey);
            Assert.Equal(["2026-10-16T15:00:00Z"], advance.Reminder.Attempts);
            expiredCursor = first.Cursor;
        }

        // The original delivery's receipt is unknown when the journal closes uncleanly, so reopening records another delivery
        // attempt for the same occurrence and event key. At no point is completion or permission inferred.
        using (var connection = new SqliteConnection("Data Source=" + Path.Combine(journalPath, EventJournal.FileName) + ";Pooling=False"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE meta SET value = '0' WHERE key = 'clean';";
            command.ExecuteNonQuery();
        }

        clock.Now = Utc("15:01:00");
        using (EstateService service = Open(fixture, journalPath, clock))
        {
            Assert.True(service.Events(after: expiredCursor, filter: Due).Reset);
            AttentionNotice repeated = Assert.Single(Reminders(service, principal));
            Assert.Equal(advance.Reminder!.Occurrence, repeated.Reminder!.Occurrence);
            Assert.Equal(advance.Reminder.EventKey, repeated.Reminder.EventKey);
            Assert.Equal(["2026-10-16T15:00:00Z", "2026-10-16T15:01:00Z"], repeated.Reminder.Attempts);
            AttentionAcknowledgeResponse acknowledged = service.AttentionAcknowledge(Ack(principal, repeated));
            Assert.True(acknowledged.Ok, acknowledged.Problem?.Message);
            Assert.Equal("reminder", acknowledged.Item!.State);
            Assert.Equal(recordCount, fixture.Estate.Load().Records.Count);

            // While the person has the original review open, the sponsor revises the goal's window. A follow-up naming the
            // older view conflicts. Reading the replacement opens no prompt and carries no acknowledgement or authority forward.
            fixture.Estate.SetClock(Utc("15:01:00"));
            var options = new JsonObject { ["when.timed"] = When("18:00", "PT1H").ToJsonString() };
            RecordEnvelope revised = fixture.Add("goal", fixture.GoalBody(options), supersedes: fixture.Goal.Id);
            Assert.Equal("conflict", service.AttentionAcknowledge(Ack(principal, repeated)).Problem?.Code);
            Assert.Empty(Reminders(service, principal));
            fixture.Add("goal-status", new JsonObject { ["status"] = "active", ["note"] = "Activate the revised window." }, subject: revised.Reference);
            recordCount += 2;

            // The runtime cannot observe the start while asleep. It catches up with just the missed alert, using the original window.
            clock.Now = Utc("18:06:00");
            string before = service.AttentionGet(principal).EventsCursor!;
            AttentionNotice missed = Assert.Single(Reminders(service, principal));
            Assert.Equal(("reminder-missed", "2026-10-16T17:00:00Z", "2026-10-16T18:00:00Z", "Europe/London"),
                (missed.Reminder!.Kind, missed.Reminder.Opening, missed.Reminder.Closing, missed.Reminder.Zone));
            Assert.NotEqual(advance.Reminder!.Occurrence, missed.Reminder.Occurrence);
            Assert.Equal(revised.ComputedHash, missed.Target?.Hash);
            clock.Now = clock.Now.AddMinutes(6);
            AttentionNotice observer = Assert.Single(service.AttentionGet(principal).Items,
                notice => notice.SubjectType == "observer" && notice.State == "silent");
            Assert.Contains("over the local network or relay", observer.Why, StringComparison.Ordinal);
            Assert.Empty(service.Events(after: before, filter: Due).Events);
            Assert.True(service.AttentionAcknowledge(Ack(principal, missed)).Ok);
            Assert.Equal("missed", Assert.Single(Reminders(service, principal)).State);
            Assert.Equal(recordCount, fixture.Estate.Load().Records.Count);
            Assert.DoesNotContain(fixture.Estate.Load().OfType("assignment"), row => FlowRuns.StepOf(row) is not null);
        }

        using EstateService clean = Open(fixture, journalPath, clock);
        AttentionNotice retained = Assert.Single(Reminders(clean, principal));
        Assert.Equal("acknowledged", retained.AttentionState);
        Assert.Single(retained.Reminder!.Attempts);
        Assert.Equal("missed", retained.State);
    }

    [Fact]
    public void QuietHoursReleaseAnOpeningReminderAtTheirStart()
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00")));
        string principal = fixture.Estate.OperatorId;
        var clock = new ReminderClock(Utc("15:44:00"));
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        WriteOutcome setting = service.CommunicationSet(new(principal, "person", new CommunicationValues
        {
            QuietHours = new("UTC", [new(["fri"], "15:45", "16:30")]),
        }, principal));
        Assert.True(setting.Ok, setting.Problem?.Message);
        string before = service.AttentionGet(principal).EventsCursor!;
        Assert.Empty(Reminders(service, principal));

        clock.Now = Utc("15:45:00");
        service.DeriveEvents();
        EventEnvelope opening = Assert.Single(service.Events(after: before, filter: Due).Events);
        Assert.Equal("reminder-start", opening.Subject.Type);
        Assert.Equal("2026-10-16T15:45:00Z", opening.At);
        AttentionNotice shown = Assert.Single(Reminders(service, principal));
        Assert.Equal("2026-10-16T16:00:00Z", shown.Reminder!.Opening);
        Assert.True(shown.Reminder.Deliverable);

        clock.Now = Utc("16:00:00");
        service.DeriveEvents();
        Assert.Empty(service.Events(after: opening.Cursor, filter: Due).Events);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AWindowSleptThroughIntoQuietHoursUsesTheActualDeliveryTime(bool closingInsideQuietHours, bool breakthrough)
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00")));
        string principal = fixture.Estate.OperatorId;
        var clock = new ReminderClock(Utc("15:30:00"));
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        QuietHoursWindow[] quietWindows = closingInsideQuietHours
            ? [new(["fri"], "16:30", "17:30"), new(["fri"], "17:40", "18:30")]
            : [new(["fri"], "17:30", "18:30")];
        WriteOutcome setting = service.CommunicationSet(new(principal, "person", new CommunicationValues
        {
            QuietHours = new("UTC", quietWindows, breakthrough ? ["blocked"] : []),
        }, principal));
        Assert.True(setting.Ok, setting.Problem?.Message);
        string before = service.AttentionGet(principal).EventsCursor!;
        clock.Now = Utc("17:45:00");
        service.DeriveEvents();

        if (!breakthrough)
        {
            Assert.Empty(service.Events(after: before, filter: Due).Events);
            AttentionNotice held = Assert.Single(Reminders(service, principal));
            Assert.Equal("missed", held.State);
            Assert.False(held.Reminder!.Deliverable);
            clock.Now = Utc("18:30:00");
            service.DeriveEvents();
        }

        EventEnvelope missed = Assert.Single(service.Events(after: before, filter: Due).Events);
        Assert.Equal("reminder-missed", missed.Subject.Type);
        Assert.Equal(breakthrough ? "2026-10-16T17:45:00Z" : "2026-10-16T18:30:00Z", missed.At);
        WindowReminder timing = Assert.Single(Reminders(service, principal)).Reminder!;
        Assert.Equal("2026-10-16T17:00:00Z", timing.Closing);
        Assert.True(timing.Deliverable);
    }

    [Theory]
    [InlineData(1, false, true)]
    [InlineData(2, false, false)]
    [InlineData(2, true, true)]
    public void CorrectionsAcrossClosingDoNotRepeatAGenuineMiss(int corrections, bool reopen, bool elapsedTimeObserved)
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00")));
        string principal = fixture.Estate.OperatorId;
        string journalPath = Path.Join(fixture.Estate.Root, "test-journal");
        var clock = new ReminderClock(Utc("16:30:00"));
        EventEnvelope missed;

        using (EstateService service = Open(fixture, journalPath, clock))
        {
            string before = service.AttentionGet(principal).EventsCursor!;
            if (elapsedTimeObserved) clock.Advance(TimeSpan.FromMinutes(30));
            else clock.Now = Utc("17:00:00");
            missed = Assert.Single(service.Events(after: before, filter: Due).Events);
            Assert.Equal(("raised", "reminder-missed"), (missed.Change, missed.Subject.Type));
            service.ObserveReminderRead(missed.Key, missed.Kind, missed.Subject.Type, "local-network");
            service.DeriveEvents();
            if (!reopen) CheckCorrections(service);
        }

        if (reopen)
        {
            clock.Now = Utc("16:59:59");
            using EstateService service = Open(fixture, journalPath, clock);
            CheckCorrections(service);
        }

        void CheckCorrections(EstateService service)
        {
            for (int correction = 0; correction < corrections; correction++)
            {
                clock.Now = Utc("16:59:59");
                Assert.DoesNotContain(Reminders(service, principal), item => item.State == "missed");
                clock.Advance(TimeSpan.FromSeconds(1));
                Assert.Equal(missed.Key, Assert.Single(Reminders(service, principal), item => item.State == "missed").Reminder!.EventKey);
                Assert.DoesNotContain(service.Events(after: missed.Cursor, filter: Due).Events, item => item.Subject.Type == "reminder-missed");
            }
        }
    }

    [Theory]
    [InlineData(60, false)]
    [InlineData(10, false)]
    [InlineData(60, true)]
    [InlineData(10, true)]
    public void AStableClockAfterSleepConfirmsTheMiss(int sleepMinutes, bool countsSleep)
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00")));
        string principal = fixture.Estate.OperatorId;
        TimeSpan sleep = TimeSpan.FromMinutes(sleepMinutes);
        var clock = new ReminderClock(Utc("12:00:00") - sleep, countsSleep ? Guid.NewGuid() : null);
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        string before = service.AttentionGet(principal).EventsCursor!;

        // The ordinary timestamp stops during sleep. Wake five hours before closing and then resume normal passes.
        clock.Sleep(sleep);
        service.DeriveEvents();
        clock.Advance(TimeSpan.FromHours(5) - TimeSpan.FromSeconds(5));
        service.DeriveEvents();
        clock.Advance(TimeSpan.FromSeconds(10));
        EventEnvelope missed = Assert.Single(service.Events(after: before, filter: Due).Events, item => item.Subject.Type == "reminder-missed");
        Assert.Equal(("raised", "2026-10-16T17:00:05Z"), (missed.Change, missed.At));

        clock.Now = Utc("16:59:59");
        Assert.DoesNotContain(Reminders(service, principal), item => item.State == "missed");
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(missed.Key, Assert.Single(Reminders(service, principal), item => item.State == "missed").Reminder!.EventKey);
        Assert.DoesNotContain(service.Events(after: missed.Cursor, filter: Due).Events, item => item.Subject.Type == "reminder-missed");
    }

    [Theory]
    [InlineData(5)]
    [InlineData(15)]
    public void ABackwardStepJustAfterWakingKeepsTheMissedAlert(int secondsAfterWaking)
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00")));
        string principal = fixture.Estate.OperatorId;
        var clock = new ReminderClock(Utc("16:00:00"), Guid.NewGuid());
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        string before = service.AttentionGet(principal).EventsCursor!;

        clock.Sleep(TimeSpan.FromMinutes(90));
        EventEnvelope missed = Assert.Single(MissedEvents(service, before));
        Assert.Equal(("raised", "2026-10-16T17:30:00Z"), (missed.Change, missed.At));
        bool confirmedAtWake = MissedClosingConfirmed(service);

        if (secondsAfterWaking > 10)
        {
            clock.Advance(TimeSpan.FromSeconds(10));
            service.DeriveEvents();
            secondsAfterWaking -= 10;
        }

        clock.Advance(TimeSpan.FromSeconds(secondsAfterWaking));
        clock.Now = Utc("16:59:58");
        service.DeriveEvents();
        Assert.Empty(MissedEvents(service, missed.Cursor));

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(missed.Key, Assert.Single(Reminders(service, principal), item => item.State == "missed").Reminder!.EventKey);
        Assert.Empty(MissedEvents(service, missed.Cursor));
        Assert.True(confirmedAtWake);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(120)]
    [InlineData(3600)]
    public void AForwardStepCorrectedBeforeClosingWithdrawsTheFalseMiss(int correctedAfterSeconds)
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00")));
        string principal = fixture.Estate.OperatorId;
        DateTimeOffset normalTime = Utc("15:00:00");
        var clock = new ReminderClock(normalTime, Guid.NewGuid());
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        string before = service.AttentionGet(principal).EventsCursor!;

        clock.Now = Utc("17:00:01");
        EventEnvelope premature = Assert.Single(MissedEvents(service, before));
        Assert.Equal(("raised", "2026-10-16T17:00:01Z"), (premature.Change, premature.At));

        for (int elapsed = 0; elapsed < correctedAfterSeconds; elapsed += 10)
        {
            clock.Advance(TimeSpan.FromSeconds(10));
            service.DeriveEvents();
        }

        clock.Now = normalTime.AddSeconds(correctedAfterSeconds);
        EventEnvelope cleared = Assert.Single(MissedEvents(service, premature.Cursor));
        Assert.Equal(("cleared", premature.Key, premature.Subject), (cleared.Change, cleared.Key, cleared.Subject));
        Assert.DoesNotContain(Reminders(service, principal), item => item.State == "missed");

        clock.Advance(Utc("16:59:59") - clock.Now);
        Assert.Empty(MissedEvents(service, cleared.Cursor));
        clock.Advance(TimeSpan.FromSeconds(1));
        EventEnvelope missed = Assert.Single(MissedEvents(service, cleared.Cursor));
        Assert.Equal(("raised", "2026-10-16T17:00:00Z", premature.Subject), (missed.Change, missed.At, missed.Subject));
        Assert.NotEqual(premature.Key, missed.Key);
        Assert.Equal(missed.Key, Assert.Single(Reminders(service, principal), item => item.State == "missed").Reminder!.EventKey);
        Assert.True(MissedClosingConfirmed(service));
    }

    [Fact]
    public void ASubsecondForwardStepLeavesTheMissProvisional()
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00")));
        string principal = fixture.Estate.OperatorId;
        DateTimeOffset closing = Utc("17:00:00");
        var clock = new ReminderClock(closing.AddMilliseconds(-500), Guid.NewGuid());
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        string before = service.AttentionGet(principal).EventsCursor!;

        clock.Now = closing;
        EventEnvelope premature = Assert.Single(MissedEvents(service, before));
        Assert.Equal("raised", premature.Change);
        Assert.False(MissedClosingConfirmed(service));

        clock.Advance(TimeSpan.FromMilliseconds(200));
        clock.Now = closing.AddMilliseconds(-300);
        EventEnvelope cleared = Assert.Single(MissedEvents(service, premature.Cursor));
        Assert.Equal(("cleared", premature.Key), (cleared.Change, cleared.Key));

        clock.Advance(TimeSpan.FromMilliseconds(300));
        EventEnvelope missed = Assert.Single(MissedEvents(service, cleared.Cursor));
        Assert.Equal(("raised", premature.Subject), (missed.Change, missed.Subject));
        Assert.NotEqual(premature.Key, missed.Key);
        Assert.True(MissedClosingConfirmed(service));
    }

    [Fact]
    public void AnUncorrectedForwardStepConfirmsItsSingleMissAtClosing()
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00")));
        string principal = fixture.Estate.OperatorId;
        var clock = new ReminderClock(Utc("15:00:00"), Guid.NewGuid());
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        string before = service.AttentionGet(principal).EventsCursor!;

        clock.Now = Utc("17:00:01");
        EventEnvelope missed = Assert.Single(MissedEvents(service, before));
        Assert.Equal("raised", missed.Change);
        Assert.False(MissedClosingConfirmed(service));

        clock.Advance(TimeSpan.FromSeconds(20));
        service.DeriveEvents();
        Assert.False(MissedClosingConfirmed(service));

        clock.Advance(TimeSpan.FromHours(2) - TimeSpan.FromSeconds(21));
        service.DeriveEvents();
        Assert.False(MissedClosingConfirmed(service));

        clock.Advance(TimeSpan.FromSeconds(1));
        service.DeriveEvents();
        Assert.True(MissedClosingConfirmed(service));
        Assert.Equal(missed.Key, Assert.Single(Reminders(service, principal), item => item.State == "missed").Reminder!.EventKey);
        Assert.Empty(MissedEvents(service, missed.Cursor));
    }

    [Fact]
    public void ElapsedClosingConfirmsTheMissDuringTheSamePassAsABackwardStep()
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00")));
        string principal = fixture.Estate.OperatorId;
        DateTimeOffset closing = Utc("17:00:00");
        var clock = new ReminderClock(closing.AddSeconds(-2), Guid.NewGuid());
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        string before = service.AttentionGet(principal).EventsCursor!;

        clock.Now = closing.AddSeconds(1);
        EventEnvelope provisional = Assert.Single(MissedEvents(service, before));
        Assert.Equal("raised", provisional.Change);
        Assert.False(MissedClosingConfirmed(service));

        clock.Advance(TimeSpan.FromSeconds(2));
        clock.Now = closing.AddMilliseconds(-100);
        Assert.Empty(MissedEvents(service, provisional.Cursor));
        Assert.True(MissedClosingConfirmed(service));

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(MissedEvents(service, provisional.Cursor));
        Assert.Equal(provisional.Key, Assert.Single(Reminders(service, principal), item => item.State == "missed").Reminder!.EventKey);
    }

    [Fact]
    public void StartingTheJournalLogsTheElapsedClockPathOnce()
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00")));
        var clock = new ReminderClock(Utc("15:00:00"));
        string journalPath = Path.Join(fixture.Estate.Root, "test-journal");
        using EstateService service = EstateService.Open(fixture.Estate.Root);
        var log = new List<string>();
        service.EnableEvents(journalPath, clock, EventJournal.DefaultCapacity, EventJournal.DefaultRetention, log.Add);
        service.DeriveEvents();
        service.EnableEvents(journalPath, clock, EventJournal.DefaultCapacity, EventJournal.DefaultRetention, log.Add);
        service.DeriveEvents();

        Assert.Equal("reminder elapsed clock uses wall time and monotonic time", Assert.Single(log));
    }

    [Fact]
    public void WindowsWithoutQueryInterruptTimeUsesTheSleepCountingTickCount()
    {
        int attempts = 0;
        SleepCountingClock.ElapsedClock clock = SleepCountingClock.SelectWindowsClock(() =>
        {
            attempts++;
            throw new EntryPointNotFoundException();
        }, () => TimeSpan.FromSeconds(42));

        Assert.Equal("GetTickCount64 (QueryInterruptTime unavailable)", clock.Name);
        Assert.Equal(TimeSpan.FromSeconds(42), clock.Read());
        Assert.Equal(TimeSpan.FromSeconds(42), clock.Read());
        Assert.Equal(1, attempts);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ARestartOnlyUsesAStoredClockComparisonFromItsOwnBoot(bool reboot, bool storedSample)
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00")));
        string principal = fixture.Estate.OperatorId;
        string journalPath = Path.Join(fixture.Estate.Root, "test-journal");
        DateTimeOffset normalTime = Utc("15:00:00");
        Guid boot = Guid.NewGuid();
        var clock = new ReminderClock(normalTime, boot, TimeSpan.FromHours(6));
        EventEnvelope premature;

        using (EstateService service = Open(fixture, journalPath, clock))
        {
            string before = service.AttentionGet(principal).EventsCursor!;
            clock.Now = Utc("17:00:01");
            premature = Assert.Single(MissedEvents(service, before));
            Assert.Equal("raised", premature.Change);
            Assert.False(MissedClosingConfirmed(service));
            if (!storedSample) service.Session.Live.SetMeta("reminders-clock:1", string.Empty);
        }

        // On reboot, the new uptime might already exceed the saved uptime.
        var restartedClock = new ReminderClock(clock.Now, reboot ? Guid.NewGuid() : boot,
            reboot ? TimeSpan.FromHours(7) : TimeSpan.FromHours(6));
        using EstateService restarted = Open(fixture, journalPath, restartedClock);
        restarted.DeriveEvents();
        restartedClock.Advance(TimeSpan.FromSeconds(20));
        restarted.DeriveEvents();
        bool freshComparison = reboot || !storedSample;
        Assert.Equal(freshComparison, MissedClosingConfirmed(restarted));

        restartedClock.Now = normalTime.AddSeconds(20);
        EventEnvelope[] later = MissedEvents(restarted, premature.Cursor);
        if (freshComparison)
        {
            Assert.Empty(later);
        }
        else
        {
            EventEnvelope cleared = Assert.Single(later);
            Assert.Equal(("cleared", premature.Key), (cleared.Change, cleared.Key));
        }
    }

    [Fact]
    public void ANewProcessDoesNotUseAnEarlierProvisionalClockForTheNextWindow()
    {
        using var fixture = new FlowFixture(FlowFixture.Timed(When("17:00"), reserved: true));
        fixture.Marked("PREPARED");
        string principal = fixture.Estate.OperatorId;
        string journalPath = Path.Join(fixture.Estate.Root, "test-journal");
        var oldClock = new ReminderClock(Utc("16:30:00"));
        EventEnvelope provisional;

        using (EstateService service = Open(fixture, journalPath, oldClock))
        {
            string before = service.AttentionGet(principal).EventsCursor!;
            oldClock.Now = Utc("17:00:05");
            provisional = Assert.Single(service.Events(after: before, filter: Due).Events, item => item.Subject.Type == "reminder-missed");

            // Reopen an earlier-format outbox that kept a monotonic sample with each provisional miss.
            JsonObject outbox = JsonNode.Parse(service.Session.Live.Meta("reminders:1")!)!.AsObject();
            JsonObject notices = Assert.Single(outbox).Value!["notices"]!.AsObject();
            JsonObject saved = Assert.Single(notices.Select(pair => pair.Value!.AsObject()), item => item["kind"]!.GetValue<string>() == "reminder-missed");
            saved["provisionalClock"] = new JsonObject { ["wallTime"] = "2026-10-16T16:30:00Z", ["timestamp"] = 0 };
            service.Session.Live.SetMeta("reminders:1", outbox.ToJsonString());
        }

        fixture.Estate.SetClock(Utc("17:15:00"));
        var options = new JsonObject { ["when.timed"] = When("18:00").ToJsonString() };
        RecordEnvelope revised = fixture.Add("goal", fixture.GoalBody(options), supersedes: fixture.Goal.Id);
        fixture.Add("goal-status", new JsonObject { ["status"] = "active", ["note"] = "Activate the revised window." }, subject: revised.Reference);

        var clock = new ReminderClock(Utc("18:00:05"));
        using EstateService restarted = Open(fixture, journalPath, clock);
        EventEnvelope missed = Assert.Single(restarted.Events(after: provisional.Cursor, filter: Due).Events, item => item.Subject.Type == "reminder-missed");
        Assert.Equal("raised", missed.Change);
        Assert.NotEqual(provisional.Subject, missed.Subject);

        clock.Now = Utc("17:59:59");
        restarted.DeriveEvents();
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(missed.Key, Assert.Single(Reminders(restarted, principal), item => item.State == "missed").Reminder!.EventKey);
        Assert.DoesNotContain(restarted.Events(after: missed.Cursor, filter: Due).Events, item => item.Subject.Type == "reminder-missed");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ACorrectedClockWithdrawsTheFalseMissAndTheActualMissAlertsAfterRestart(bool reopenWhileClockIsFast, bool correctInsideWindow)
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00", "PT1H")));
        string principal = fixture.Estate.OperatorId;
        string journalPath = Path.Join(fixture.Estate.Root, "test-journal");
        var clock = new ReminderClock(Utc("14:59:59"));
        EventEnvelope premature;
        string? correctedCursor = null;

        using (EstateService service = Open(fixture, journalPath, clock))
        {
            string before = service.AttentionGet(principal).EventsCursor!;
            clock.Now = Utc(correctInsideWindow ? "19:00:00" : "17:00:01");
            AttentionNotice shown = Assert.Single(Reminders(service, principal));
            Assert.Equal("missed", shown.State);
            Assert.True(shown.Reminder!.Deliverable);
            premature = Assert.Single(service.Events(after: before, filter: Due).Events);
            Assert.Equal("reminder-missed", premature.Subject.Type);
            Assert.True(service.RemoteNotificationReadable(premature, principal));
            service.ObserveReminderRead(premature.Key, premature.Kind, premature.Subject.Type, "local-network");
            Assert.True(service.AttentionAcknowledge(Ack(principal, shown)).Ok);

            if (!reopenWhileClockIsFast) correctedCursor = Correct(service);
        }

        if (correctedCursor is null)
        {
            using EstateService fast = Open(fixture, journalPath, clock);
            Assert.Equal(premature.Key, Assert.Single(Reminders(fast, principal), item => item.State == "missed").Reminder!.EventKey);
            correctedCursor = Correct(fast);
        }

        using EstateService reopened = Open(fixture, journalPath, clock);
        clock.Now = Utc("16:00:00");
        Assert.Contains(Reminders(reopened, principal), item => item.Reminder!.Kind == "reminder-start");
        clock.Now = Utc("17:00:00");
        AttentionNotice actual = Assert.Single(Reminders(reopened, principal), item => item.State == "missed");
        EventEnvelope missed = Assert.Single(reopened.Events(after: correctedCursor, filter: Due).Events,
            item => item.Subject.Type == "reminder-missed");
        Assert.Equal(("raised", "2026-10-16T17:00:00Z"), (missed.Change, missed.At));
        Assert.Equal(premature.Subject, missed.Subject);
        Assert.NotEqual(premature.Key, missed.Key);
        Assert.Equal(missed.Key, actual.Reminder!.EventKey);
        Assert.Equal("unacknowledged", actual.AttentionState);
        Assert.True(reopened.RemoteNotificationReadable(missed, principal));
        Assert.False(reopened.RemoteNotificationReadable(premature, principal));

        clock.Now = Utc("17:10:00");
        reopened.DeriveEvents();
        clock.Now = Utc("17:01:00");
        reopened.DeriveEvents();
        Assert.Empty(reopened.Events(after: missed.Cursor, filter: Due).Events);

        string Correct(EstateService service)
        {
            clock.Now = Utc(correctInsideWindow ? "16:59:59" : "15:30:00");
            Assert.DoesNotContain(Reminders(service, principal), item => item.State == "missed");
            Assert.False(service.RemoteNotificationReadable(premature, principal));
            EventEnvelope cleared = Assert.Single(service.Events(after: premature.Cursor, filter: Due).Events,
                item => item.Subject.Type == "reminder-missed");
            Assert.Equal(("cleared", "blocked", premature.Key), (cleared.Change, cleared.Category, cleared.Key));
            Assert.True(service.RemoteNotificationReadable(cleared, principal));
            return service.AttentionGet(principal).EventsCursor!;
        }
    }

    [Fact]
    public void ClockCorrectionBeforeTheGoalRevisionStillWithdrawsTheMissedAlert()
    {
        using var fixture = new FlowFixture(FlowFixture.Timed(When("17:00", "PT1H"), reserved: true));
        fixture.Marked("PREPARED");
        fixture.Estate.SetClock(Utc("15:30:00"));
        var options = new JsonObject { ["when.timed"] = When("18:00", "PT1H").ToJsonString() };
        RecordEnvelope revision = fixture.Add("goal", fixture.GoalBody(options), supersedes: fixture.Goal.Id);
        fixture.Add("goal-status", new JsonObject { ["status"] = "active", ["note"] = "Activate the revised window." }, subject: revision.Reference);

        string principal = fixture.Estate.OperatorId;
        string journalPath = Path.Join(fixture.Estate.Root, "test-journal");
        var clock = new ReminderClock(Utc("15:20:00"));
        EventEnvelope premature;
        EventEnvelope cleared;
        using (EstateService service = Open(fixture, journalPath, clock))
        {
            string before = service.AttentionGet(principal).EventsCursor!;
            clock.Now = Utc("18:00:01");
            AttentionNotice missed = Assert.Single(Reminders(service, principal));
            Assert.Equal(revision.ComputedHash, missed.Target?.Hash);
            premature = Assert.Single(service.Events(after: before, filter: Due).Events);
            Assert.Equal("reminder-missed", premature.Subject.Type);
            Assert.True(service.RemoteNotificationReadable(premature, principal));

            clock.Now = Utc("15:20:00");
            Assert.True(clock.Now < revision.AtTime);
            Assert.Empty(Reminders(service, principal));
            Assert.False(service.RemoteNotificationReadable(premature, principal));
            cleared = Assert.Single(service.Events(after: premature.Cursor, filter: Due).Events);
            Assert.Equal(("cleared", premature.Key), (cleared.Change, cleared.Key));
            Assert.True(service.RemoteNotificationReadable(cleared, principal));
        }

        using EstateService reopened = Open(fixture, journalPath, clock);
        Assert.Empty(reopened.Events(after: cleared.Cursor, filter: Due).Events);
        clock.Now = Utc("18:00:00");
        EventEnvelope actual = Assert.Single(reopened.Events(after: cleared.Cursor, filter: Due).Events);
        Assert.Equal(("raised", premature.Subject, "2026-10-16T18:00:00Z"), (actual.Change, actual.Subject, actual.At));
        Assert.NotEqual(premature.Key, actual.Key);
    }

    [Fact]
    public void AnAcknowledgedFalseMissHeldByQuietHoursCannotSuppressTheActualMiss()
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00")));
        string principal = fixture.Estate.OperatorId;
        var clock = new ReminderClock(Utc("15:30:00"));
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        WriteOutcome setting = service.CommunicationSet(new(principal, "person", new CommunicationValues
        {
            QuietHours = new("UTC", [new(["fri"], "17:00", "18:00")]),
        }, principal));
        Assert.True(setting.Ok, setting.Problem?.Message);
        string before = service.AttentionGet(principal).EventsCursor!;

        clock.Now = Utc("17:15:00");
        AttentionNotice held = Assert.Single(Reminders(service, principal));
        Assert.False(held.Reminder!.Deliverable);
        Assert.True(service.AttentionAcknowledge(Ack(principal, held)).Ok);

        clock.Now = Utc("15:30:00");
        Assert.Empty(Reminders(service, principal));
        clock.Now = Utc("18:00:00");
        EventEnvelope actual = Assert.Single(service.Events(after: before, filter: Due).Events);
        Assert.Equal("raised", actual.Change);
        Assert.NotEqual(held.Reminder.EventKey, actual.Key);
        Assert.Equal("unacknowledged", Assert.Single(Reminders(service, principal)).AttentionState);
    }

    [Fact]
    public void ErrorsSilenceOnlyTheRemindersWhoseOwnSourcesFail()
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00", "PT1H")));
        string principal = fixture.Estate.OperatorId;
        var clock = new ReminderClock(Utc("14:59:59"));
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        string before = service.AttentionGet(principal).EventsCursor!;
        fixture.Estate.WriteFile("records/decision/2026-10/unreadable.json", "{");
        Assert.True(fixture.Estate.Load().Findings.HasErrors);

        clock.Now = Utc("15:00:00");
        AttentionNotice stillShown = Assert.Single(Reminders(service, principal));
        EventEnvelope advance = Assert.Single(service.Events(after: before, filter: Due).Events);
        Assert.Equal(advance.Key, stillShown.Reminder!.EventKey);

        fixture.Estate.WriteFile(fixture.Goal.ExpectedPath, "{");
        clock.Now = Utc("16:00:00");
        Assert.Empty(Reminders(service, principal));
        Assert.Empty(service.Events(after: advance.Cursor, filter: Due).Events);
    }

    [Fact]
    public void ACountedGoalWithARecordErrorDoesNotRaiseReminders()
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00", "PT1H")), run: false);
        JsonObject body = fixture.GoalBody();
        body["unsupported"] = true;
        RecordEnvelope goal = fixture.Add("goal", body);
        fixture.Add("goal-status", new JsonObject { ["status"] = "active", ["note"] = "Activate the window." }, subject: goal.Reference);
        EstateModel model = fixture.Estate.Load();
        RecordEnvelope parsed = model.ById[goal.Id];
        Assert.True(model.Counts(parsed));
        Assert.Equal("active", GoalRules.Status(model, parsed));
        Assert.Contains(model.Findings, finding => finding.Severity == Severity.Error && finding.Code == "body.unknown-key"
            && finding.Location == goal.ExpectedPath + "#body.unsupported");

        string principal = fixture.Estate.OperatorId;
        var clock = new ReminderClock(Utc("14:59:59"));
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        string before = service.AttentionGet(principal).EventsCursor!;
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(Reminders(service, principal));
        Assert.Empty(service.Events(after: before, filter: Due).Events);
    }

    [Fact]
    public void TheOutboxDropsRetiredWindowsAndKeepsTheCurrentWindow()
    {
        using var fixture = new FlowFixture(FlowFixture.Timed(When("17:00", "PT1H"), reserved: true));
        fixture.Marked("PREPARED");
        string principal = fixture.Estate.OperatorId;
        string journalPath = Path.Join(fixture.Estate.Root, "test-journal");
        var clock = new ReminderClock(Utc("15:00:00"));
        string retiredOccurrence;

        using (EstateService service = Open(fixture, journalPath, clock))
        {
            retiredOccurrence = Assert.Single(Reminders(service, principal)).Reminder!.Occurrence;
            fixture.Estate.SetClock(Utc("15:30:00"));
            var options = new JsonObject { ["when.timed"] = When("18:30", "PT1H").ToJsonString() };
            RecordEnvelope revised = fixture.Add("goal", fixture.GoalBody(options), supersedes: fixture.Goal.Id);
            fixture.Add("goal-status", new JsonObject { ["status"] = "active", ["note"] = "Activate the revised window." }, subject: revised.Reference);
            clock.Now = Utc("17:15:00");
            service.DeriveEvents();
        }

        using EstateService reopened = Open(fixture, journalPath, clock);
        string currentOccurrence = Assert.Single(Reminders(reopened, principal), item => item.Reminder!.Kind == "reminder-advance").Reminder!.Occurrence;
        using JsonDocument outbox = JsonDocument.Parse(reopened.Session.Live.Meta("reminders:1")!);
        Assert.NotEqual(retiredOccurrence, currentOccurrence);
        Assert.Equal(currentOccurrence, Assert.Single(outbox.RootElement.EnumerateObject()).Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AClosedWindowKeepsItsDeliveredMissWhileTheGoalIsPaused(bool readPendingWhenPaused)
    {
        using var fixture = new FlowFixture(FlowFixture.Timed(When("17:00", "PT1H"), reserved: true));
        fixture.Marked("PREPARED");
        string principal = fixture.Estate.OperatorId;
        var clock = new ReminderClock(Utc("15:30:00"));
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        string before = service.AttentionGet(principal).EventsCursor!;

        clock.Advance(TimeSpan.FromMinutes(90));
        EventEnvelope missed = Assert.Single(service.Events(after: before, filter: Due).Events);
        Assert.Equal("reminder-missed", missed.Subject.Type);
        service.ObserveReminderRead(missed.Key, missed.Kind, missed.Subject.Type, "local-network");
        if (!readPendingWhenPaused) service.DeriveEvents();

        fixture.Estate.SetClock(Utc("17:31:00"));
        fixture.Add("goal-status", new JsonObject { ["status"] = "paused", ["note"] = "Pause the goal." }, subject: fixture.Goal.Reference);
        clock.Advance(TimeSpan.FromMinutes(32));
        AttentionResponse paused = service.AttentionGet(principal);
        Assert.DoesNotContain(paused.Items, item => item.Reminder is not null);
        Assert.Equal(missed.Key, Assert.Single(paused.RetainedMissedReminderKeys!));
        Assert.Empty(service.AttentionGet(fixture.Estate.BuilderId).RetainedMissedReminderKeys!);

        service.EventReadRule = (_, source) => source.Id != fixture.Goal.Id;
        Assert.Null(service.AttentionGet(principal).RetainedMissedReminderKeys);
        service.EventReadRule = null;

        fixture.Estate.SetClock(Utc("17:33:00"));
        fixture.Add("goal-status", new JsonObject { ["status"] = "active", ["note"] = "Resume the goal." }, subject: fixture.Goal.Reference);
        clock.Advance(TimeSpan.FromMinutes(8));
        AttentionResponse resumed = service.AttentionGet(principal);
        WindowReminder reminder = Assert.Single(resumed.Items, item => item.State == "missed").Reminder!;
        Assert.Equal(missed.Key, reminder.EventKey);
        Assert.Equal(missed.At, Assert.Single(reminder.Attempts));
        Assert.DoesNotContain(resumed.Items, item => item.SubjectType == "observer" && item.State == "silent");
        Assert.Empty(service.Events(after: missed.Cursor, filter: Due).Events);

        fixture.Estate.SetClock(Utc("17:41:00"));
        fixture.Add("goal", fixture.GoalBody(), supersedes: fixture.Goal.Id);
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Empty(service.AttentionGet(principal).RetainedMissedReminderKeys!);
    }

    [Fact]
    public void AnAcknowledgedReminderKeepsItsAcknowledgmentWhenItsSourceIsTemporarilyUnreadable()
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00", "PT1H")));
        string principal = fixture.Estate.OperatorId;
        var clock = new ReminderClock(Utc("15:00:00"));
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        AttentionNotice notice = Assert.Single(Reminders(service, principal));
        AttentionAcknowledgeResponse acknowledged = service.AttentionAcknowledge(Ack(principal, notice));
        Assert.True(acknowledged.Ok);
        Assert.NotNull(acknowledged.Item!.AcknowledgedAt);

        service.EventReadRule = (_, source) => source.Id != fixture.Goal.Id;
        Assert.Empty(Reminders(service, principal));
        service.EventReadRule = null;
        AttentionNotice restored = Assert.Single(Reminders(service, principal));
        Assert.Equal(notice.Revision, restored.Revision);
        Assert.Equal(acknowledged.Item.AcknowledgedAt, restored.AcknowledgedAt);
    }

    [Fact]
    public void AReminderCannotBeAcknowledgedWhileTheJournalIsUnavailable()
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00", "PT1H")));
        string principal = fixture.Estate.OperatorId;
        var clock = new ReminderClock(Utc("15:00:00"));
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        AttentionNotice notice = Assert.Single(Reminders(service, principal));
        service.EventPassStarting = () => throw new IOException("The journal cannot be inspected.");
        Assert.Equal("unavailable", service.AttentionAcknowledge(Ack(principal, notice)).Problem?.Code);
        service.EventPassStarting = null;
        Assert.Equal("unacknowledged", Assert.Single(Reminders(service, principal)).AttentionState);
    }

    [Fact]
    public void AProjectedMissedReminderCountsAsObservedOnlyWhenTheNetworkDeliveryWritesIt()
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00")));
        string principal = fixture.Estate.OperatorId;
        var clock = new ReminderClock(Utc("15:59:59"));
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        string before = service.AttentionGet(principal).EventsCursor!;
        clock.Now = Utc("17:00:00");
        service.DeriveEvents();

        const string profile = "local-network";
        EventSubscription subscription = Assert.IsType<EventSubscription>(service.OpenEvents(before, Due, principal, profile: profile).Subscription);
        EventEnvelope missed = Assert.Single(subscription.ReadForRemoteDelivery().Events);
        Assert.Equal("reminder-missed", missed.Subject.Type);
        Assert.True(service.RemoteNotificationReadable(missed, principal, profile: profile));

        clock.Now = Utc("17:06:00");
        Assert.Contains(service.AttentionGet(principal).Items, item => item.SubjectType == "observer" && item.State == "silent");

        service.ObserveReminderRead(missed.Key, missed.Kind, missed.Subject.Type, profile);
        service.DeriveEvents();
        Assert.DoesNotContain(service.AttentionGet(principal).Items, item => item.SubjectType == "observer" && item.State == "silent");
    }

    [Theory]
    [InlineData("local-network")]
    [InlineData("relay")]
    public void ReadingAttentionFromAPairedDeviceClearsTheSilentDeliveryObserver(string profile)
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00")));
        string principal = fixture.Estate.OperatorId;
        var clock = new ReminderClock(Utc("15:59:59"));
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        WriteOutcome created = service.DeviceCreate(new(principal, "Reminder fixture", "file", [profile]));
        Assert.True(created.Ok, created.Problem?.Message);
        string device = created.Written!.Id;
        fixture.Policies.Add("admission", new JsonObject { ["principal"] = principal, ["status"] = "admitted", ["note"] = "Fixture admission." },
            subject: fixture.Estate.Load().ById[device].Reference);
        DeviceStanding standing = Assert.IsType<DeviceStanding>(service.Standing(device));
        Assert.NotNull(service.AttentionGet(principal).EventsCursor);

        clock.Now = Utc("17:00:00");
        service.DeriveEvents();
        clock.Now = Utc("17:06:00");
        Assert.Contains(service.AttentionGet(principal).Items, item => item is { SubjectType: "observer", State: "silent" });

        using (service.ForDeviceRequest(standing.Identity, standing.PublicKey, profile))
            Assert.Single(service.AttentionGet(principal).Items, item => item.Reminder is { Kind: "reminder-missed", Deliverable: true });

        service.DeriveEvents();
        Assert.DoesNotContain(service.AttentionGet(principal).Items, item => item is { SubjectType: "observer", State: "silent" });
    }

    [Theory]
    [InlineData(false, "local-network")]
    [InlineData(true, "local-network")]
    [InlineData(false, "relay")]
    [InlineData(true, "relay")]
    public void ReadingAWithdrawalDoesNotObserveTheMissedReminder(bool subscriptionRead, string profile)
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00")));
        string principal = fixture.Estate.OperatorId;
        var clock = new ReminderClock(Utc("16:30:00"));
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        string before = service.AttentionGet(principal).EventsCursor!;
        // The withdrawal retires its event key, so the next derivation would discard an erroneous read mark.
        FieldInfo field = typeof(EstateService).GetField("remindersReadOverNetwork", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var pending = Assert.IsAssignableFrom<IReadOnlyDictionary<string, byte>>(field.GetValue(service));

        clock.Now = Utc("17:00:05");
        EventEnvelope missed = Assert.Single(service.Events(after: before, filter: Due).Events, item => item.Subject.Type == "reminder-missed");
        Assert.Equal("raised", Read(before, missed.Key).Change);
        Assert.Contains(missed.Key, pending.Keys);

        clock.Now = Utc("16:59:59");
        service.DeriveEvents();
        Assert.DoesNotContain(missed.Key, pending.Keys);
        EventEnvelope cleared = Read(missed.Cursor, missed.Key);
        Assert.Equal(("cleared", missed.Key), (cleared.Change, cleared.Key));
        Assert.DoesNotContain(missed.Key, pending.Keys);

        EventEnvelope Read(string after, string key)
        {
            if (!subscriptionRead) return Assert.IsType<EventEnvelope>(service.EventByKeyFor(key, principal, profile: profile).Event);
            EventSubscription subscription = Assert.IsType<EventSubscription>(service.OpenEvents(after, Due, principal, profile: profile).Subscription);
            return Assert.Single(subscription.Read().Events, item => item.Subject.Type == "reminder-missed");
        }
    }

    [Fact]
    public async Task TheRuntimeTicksWhileNobodyFollowsTheJournal()
    {
        using var fixture = new FlowFixture(FlowTimingRoutingTests.Song(When("17:00", "PT1H")));
        string principal = fixture.Estate.OperatorId;
        var clock = new ReminderClock(Utc("14:59:59"));
        using EstateService service = Open(fixture, Path.Join(fixture.Estate.Root, "test-journal"), clock);
        string before = service.AttentionGet(principal).EventsCursor!;
        var ticked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.EventsDerived = () => ticked.TrySetResult();
        clock.Now = Utc("15:00:00");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task pump = service.RunEventDerivationAsync(TimeSpan.FromMilliseconds(25), null, cancellation.Token);
        try
        {
            await ticked.Task.WaitAsync(TestTiming.HangTimeout, cancellation.Token);
        }
        finally
        {
            await cancellation.CancelAsync();
            await pump;
        }

        Assert.Single(service.Events(after: before, filter: Due).Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DatedDutyUsesItsExactScheduleAndCompletesOnlyWithEvidence(bool unrelatedError)
    {
        using var fixture = new PolicyFixture();
        RecordEnvelope credential = fixture.Add("credential-reference",
            DutyScheduleSourceTests.CredentialBody(fixture, date: "2026-10-17T16:00:00Z"));
        JsonObject body = DutyScheduleSourceTests.DateBody(fixture, credential, continuing: false);
        JsonObject parameters = RecurringDutyEvaluationTests.Parameters(body);
        parameters["graceDays"] = 1;
        parameters["schedule"]!["reminders"] = new JsonObject
        {
            ["zone"] = "Europe/London",
            ["remindBefore"] = new JsonArray("PT1H"),
        };
        RecordEnvelope policy = fixture.Policy(body);
        fixture.AssertValid();
        if (unrelatedError)
        {
            fixture.Estate.WriteFile("records/decision/2026-10/unreadable.json", "{");
            Assert.True(fixture.Estate.Load().Findings.HasErrors);
        }

        string principal = fixture.Estate.OperatorId;
        var clock = new ReminderClock(Utc("14:59:59"));
        using EstateService service = EstateService.Open(fixture.Estate.Root);
        service.EnableEvents(Path.Join(fixture.Estate.Root, "test-journal"), clock);
        string before = service.AttentionGet(principal).EventsCursor!;
        Assert.Empty(Reminders(service, principal));
        clock.Now = Utc("15:00:00");
        service.DeriveEvents();
        EventEnvelope advance = Assert.Single(service.Events(after: before, filter: Due).Events);
        Assert.Equal(policy.ComputedHash, advance.Sources[0].Hash);
        Assert.Equal(credential.ComputedHash, advance.Sources[1].Hash);
        AttentionNotice shown = Assert.Single(Reminders(service, principal));
        Assert.Equal("2026-10-16T16:00:00Z", shown.Reminder!.Opening);
        Assert.Equal("2026-10-17T16:00:00Z", shown.Reminder.Closing);
        Assert.True(service.AttentionAcknowledge(Ack(principal, shown)).Ok);

        clock.Now = clock.Now.AddDays(1).AddHours(2);
        service.DeriveEvents();
        EventEnvelope missed = Assert.Single(service.Events(after: advance.Cursor, filter: Due).Events);
        Assert.Equal("reminder-missed", missed.Subject.Type);
        Assert.Equal(advance.Subject.Id, missed.Subject.Id);
        Assert.Equal("unacknowledged", Assert.Single(Reminders(service, principal), item => item.State == "missed").AttentionState);
    }

    private static EventEnvelope[] MissedEvents(EstateService service, string after) =>
        [.. service.Events(after: after, filter: Due).Events.Where(item => item.Subject.Type == "reminder-missed")];

    private static bool MissedClosingConfirmed(EstateService service)
    {
        using JsonDocument outbox = JsonDocument.Parse(service.Session.Live.Meta("reminders:1")!);
        JsonElement notices = Assert.Single(outbox.RootElement.EnumerateObject()).Value.GetProperty("notices");
        JsonElement missed = Assert.Single(notices.EnumerateObject().Select(notice => notice.Value),
            notice => notice.GetProperty("kind").GetString() == "reminder-missed");
        return missed.GetProperty("closingConfirmed").GetBoolean();
    }

    private static AttentionAcknowledgeRequest Ack(string principal, AttentionNotice notice) =>
        new(principal, notice.Kind, notice.SubjectType, notice.SubjectId, notice.Revision);

    private static AttentionNotice[] Reminders(EstateService service, string principal) =>
        service.AttentionGet(principal).Items.Where(notice => notice.Reminder is not null).ToArray();

    private static EstateService Open(FlowFixture fixture, string directory, ReminderClock clock)
    {
        EstateService service = EstateService.Open(fixture.Estate.Root);
        service.EnableEvents(directory, clock);
        return service;
    }

    private static JsonObject When(string localTime, params string[] offsets) => new()
    {
        ["at"] = new JsonObject { ["time"] = "2026-10-16T" + localTime },
        ["zone"] = "Europe/London",
        ["deadline"] = "PT1H",
        ["remindBefore"] = new JsonArray([.. offsets.Select(offset => (JsonNode?)JsonValue.Create(offset))]),
    };

    private static DateTimeOffset Utc(string time) => DateTimeOffset.Parse("2026-10-16T" + time + "Z", CultureInfo.InvariantCulture);

    private sealed class ReminderClock(DateTimeOffset now, Guid? bootId = null, TimeSpan uptime = default) : TimeProvider, ISleepCountingClock
    {
        private long stamp;
        internal DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => stamp;
        public SleepCountingClockSample? GetSleepCountingSample() => bootId is null ? null : new(uptime, bootId);

        internal void Advance(TimeSpan elapsed)
        {
            Sleep(elapsed);
            stamp += elapsed.Ticks;
        }

        internal void Sleep(TimeSpan elapsed)
        {
            Now += elapsed;
            uptime += elapsed;
        }
    }
}
