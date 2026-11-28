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
> over information when catching up and keeps the newest within each priority. Current reminders
> remain visible in Attention when phone alerts reach the limit.
> [Events and presence](events-and-presence.md#persistent-reminders) explains the schedule and
> walks through reconciliation after an uncertain delivery and a missed window.

## docs/limitations-and-platforms.md

### In "Goals, routing and asks", replace the list item beginning "Quiet hours (0.9.4)"

> Quiet hours are evaluated in the person's IANA zone with this machine's time-zone data.
> A zone this machine does not know holds nothing. From 0.9.5, quiet hours apply to
> Remote's local-network notifications and supervised-window reminders.

### In "Event journal limits (0.9.2)", after the paragraph beginning "The daemon's event journal"

> From 0.9.5, opted-in supervised-window reminders keep delivery attempts in the daemon's
> owner-only live store while the window is current. On waking after a window closes, the daemon
> raises the missed alert with the original timing and applies current quiet hours. If the clock
> is corrected to before closing, the daemon withdraws the miss. A system alert already posted
> can remain on the phone. An unattended window that actually closes raises a fresh alert.
> Remote needs an admitted connection and local notification permission to announce an alert.
> A journal append and a signed network read each describe a runtime observation. The phone's
> alert window is 100 milliseconds shorter than the runtime's two-minute window. The phone
> also applies its allowance when it recovers current reminders after a stream reset.

## docs/api-v1.md

### In "The event stream (0.9.2)", replace the sentence beginning "`due` is reserved for reminders"

> From 0.9.5 (WATCH-04), the daemon raises private `due` events for supervised-window reminders
> and missed-window alerts.

### In "Required attention (0.7.3 addition)", after the first paragraph

> From 0.9.5, `GET /v1/attention` includes an optional `reminder` object for a supervised window.
> It gives the occurrence, reminder kind, original UTC opening, closing and due instants, IANA
> zone, stable event key, delivery eligibility and observed journal attempts. `due` events use the
> subject types `reminder-advance`, `reminder-start` and `reminder-missed` and go to their intended
> principal. A clock correction that invalidates a missed-window alert clears its event key.
> A later genuine miss keeps the window occurrence and uses a new event key. After a reset, read
> attention again and continue from its cursor. Acknowledgement compares the exact current notice
> and changes only that principal's presentation state.

## docs/api-compatibility-0.9.5.md

### In "API v1", add an entry for WATCH-04

> `AttentionNotice.reminder` is optional and appears only for persistent live-clock reminders.
> `due` events use the existing event envelope and audience check. The canonical status JSON
> retains its record-derived time basis.
