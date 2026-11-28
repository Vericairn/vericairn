# WATCH-04: Persistent reminders for supervised windows

## docs/operator-guide.md

### In "25. Current required attention", after the paragraph beginning "Canonical status JSON derives attention"

> From 0.9.5 (WATCH-04), the daemon's live UTC clock drives reminders for opted-in supervised
> windows and dated duties. Human status and the recipient's attention show the exact schedule
> revision, time zone, original UTC window, and the attempted deliveries. Acknowledgement marks
> the reminder for that principal. Completion still requires the work's normal evidence. A
> scheduled reminder due during quiet hours is raised at the start of that window. Each reminder
> keeps its own occurrence key and category. Reminders share the ordinary or breakthrough
> allowance for their category. Pending reminders are kept ahead of other information, and
> Remote's delivery summary counts reminders held by either allowance. Current reminders
> remain visible in Attention when phone alerts reach the limit.
> [Events and presence](events-and-presence.md#persistent-reminders) explains the schedule and
> walks through reconciliation after an uncertain delivery and a missed window.

## docs/limitations-and-platforms.md

### In "Event journal limits (0.9.2)", after the paragraph beginning "The daemon's event journal"

> From 0.9.5, opted-in supervised-window reminders keep delivery attempts in the daemon's
> owner-only live store. On waking after a window closes, the daemon raises the missed alert
> with the original timing. Remote needs an admitted connection and local notification permission
> to announce an alert. A journal append and a signed network read each describe a runtime
> observation. Remote's rate limit also applies when it recovers current reminders after a
> stream reset. The work's completion requires its own evidence.

## docs/api-v1.md

### In "Required attention (0.7.3 addition)", after the first paragraph

> From 0.9.5, `GET /v1/attention` includes an optional `reminder` object for a supervised window.
> It gives the occurrence, reminder kind, original UTC opening, closing and due instants, IANA
> zone, stable event key, delivery eligibility and observed journal attempts. `due` events use the
> subject types `reminder-advance`, `reminder-start` and `reminder-missed` and go to their intended
> principal. After a reset, read attention again and continue from its cursor. Acknowledgement is
> a comparison against the exact current notice and changes only that principal's presentation state.

## docs/api-compatibility-0.9.5.md

### In "API v1", add an entry for WATCH-04

> `AttentionNotice.reminder` is optional and appears only for persistent live-clock reminders.
> `due` events use the existing event envelope and audience check. The canonical status JSON
> retains its record-derived time basis.
