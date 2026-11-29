# WATCH-04: Persistent reminders for supervised windows

## docs/operator-guide.md

### In "25. Current required attention", after the paragraph beginning "Canonical status JSON derives attention"

> From 0.9.5 (WATCH-04), the daemon's live UTC clock drives reminders for opted-in supervised
> windows and dated duties. Human status shows each reminder's text, original UTC window and
> scheduled zone. The Attention API shows the exact schedule revision, delivery attempts and
> the recipient's acknowledgement. Completion still requires the work's normal evidence. An
> advance or opening reminder scheduled inside quiet hours is raised at their start. A missed
> reminder waits until quiet hours end, including when the daemon wakes during quiet hours
> after closing, unless its category is set to break through. The runtime and phone apply
> ordinary and breakthrough allowances. The phone gives missed and blocked reminders priority
> over information when catching up and keeps the newest within each priority. When its allowance
> is full, the phone saves queued alerts before advancing its checkpoint. It rechecks each queued
> notice or reminder before posting it. If the runtime is briefly unreachable, the phone keeps
> the alert queued and retries the check. A runtime refusal ends the watch and shows its message.
> A source record with an error suppresses the reminders that depend on it. A missing charter
> suppresses all reminders.
> [Events and presence](events-and-presence.md#persistent-reminders) explains the schedule and
> walks through reconciliation after an uncertain delivery and a missed window.

## docs/limitations-and-platforms.md

### In "Goals, routing and asks", replace the list item beginning "Quiet hours (0.9.4) are evaluated" with

> - Quiet hours (0.9.4) are evaluated in the person's IANA zone with this machine's time-zone data.
>   A zone this machine does not know holds nothing. From 0.9.5, quiet hours apply to
>   Remote's paired notifications and supervised-window reminders.

### In "Event journal limits (0.9.2)", after the paragraph beginning "The daemon's event journal"

> From 0.9.5, opted-in supervised-window reminders keep delivery attempts in the daemon's
> owner-only live store. On waking after a window closes, the daemon raises the missed alert with
> the original timing and applies current quiet hours. A clock that counts sleep confirms closing
> on waking. After a forward clock step, a miss stays provisional until elapsed time from the last
> agreement reaches closing. A correction back across closing before then withdraws it. If elapsed
> time reaches closing on the same pass as a backward wall-clock step, the daemon confirms the
> existing miss. A reboot or restart without a usable stored sample starts a fresh comparison. If
> the system denies the boot identity read, the elapsed clock works within one daemon process, and
> a restart starts a fresh comparison. The daemon logs the clock it uses at startup. Windows uses `GetTickCount64`
> when `QueryInterruptTime` is unavailable. On platforms without a clock that counts sleep,
> closing is confirmed once wall time and monotonic time advance together again.
> An already posted system alert can remain on the phone. A confirmed miss keeps its key through
> later clock corrections.
> An error on a required source record withholds its dependent windows. A missing charter
> withholds all reminders. The daemon can report a miss while a record that would settle the
> window is unreadable.
> Remote needs an admitted connection and local notification permission to announce an alert.
> A journal append and a signed read over the local network or relay each describe a runtime observation.
> The silent-delivery observer names both paired paths when it reports a missed alert after five minutes without a signed read.
> Remote queues live alerts that reach a full phone allowance and rechecks them when slots become available.
> The retained queue can resume after the phone restarts. Remote also applies the allowance when it recovers current reminders
> after a stream reset.

## docs/api-v1.md

### In "The event stream (0.9.2)", in the opening paragraph, replace the sentence beginning "`due` is reserved for reminders" with

> From 0.9.5 (WATCH-04), the daemon raises private `due` events for opted-in supervised windows
> and dated duties, including missed-window alerts.

### In "The event stream (0.9.2)", after the paragraph beginning "The SDK adds"

> A paired device on the local network or relay can check a queued notice with `GET /v1/events/{key}?occurrence=<token>`.
> The reply returns that occurrence only while it is current and accessible to that device.

### In "Required attention (0.7.3 addition)", after the first paragraph

> From 0.9.5, `GET /v1/attention` includes an optional `reminder` object for a supervised window.
> It gives the occurrence, reminder kind, original UTC opening, closing and due instants, IANA
> zone, stable event key, delivery eligibility and observed journal attempts. `due` events use the
> subject types `reminder-advance`, `reminder-start` and `reminder-missed` and go to their intended
> principal. A clock correction that withdraws a provisional miss clears that event key. A later
> genuine miss keeps the window occurrence and uses a fresh event key. A confirmed miss keeps its
> key through later clock corrections. When the runtime can judge which missed windows can return,
> a checked Attention response includes `retainedMissedReminderKeys`. The list can include a key
> while its notice is absent, such as during a goal pause. An empty list means the runtime retains
> no missed-alert keys for that principal. The field is absent when there is no event cursor or a
> retained missed alert has a subject or source that the principal cannot read. A client uses the
> list to retire stored claims and keeps those claims if the field is absent. After a reset, read
> Attention again and continue from its cursor. Acknowledgement compares the exact current notice
> and changes only that principal's presentation state.

## docs/api-compatibility-0.9.5.md

### In "API v1", add an entry for WATCH-04

> `AttentionNotice.reminder` is optional and appears only for persistent live-clock reminders.
> `AttentionResponse.retainedMissedReminderKeys` is optional and supports pruning local missed-alert claims.
> `due` events use the existing event envelope and audience check. The canonical status JSON
> retains its record-derived time basis. A paired device can recheck the optional
> `occurrence` from the Remote event envelope on the existing event-by-key read.
