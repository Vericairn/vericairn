# REMOTE-05: Local-network phone notifications and shared-device sign-out

## docs/operator-guide.md

### In "19. Pairing, local-network connections and revocation", after the paragraph beginning "Revocation is checked"

> From 0.9.5 (REMOTE-05), Remote follows notifications for the selected paired account over the local network. Open **Preferences and access** to turn them on, choose attention categories and choose whether the in-app notice shows a category. The phone's system alert uses a fixed message. Tapping an alert checks the event through the account that received it. Remote keeps each account's stream checkpoint on the phone so a preference save, account switch or app restart can resume held notices. Dismissing it in Remote changes only the phone's list. The runtime uses the person's communication settings, coalesces updates to each subject and category within two minutes, delivers the latest pending state when the two minutes end, keeps at most three open asks in a delivery and releases held notices together after quiet hours. The runtime admits up to 12 ordinary notices per person in a rolling two-minute window, shared across their devices. Decision-needed, incident, uncertain-effect, failed-check and blocked notices go ahead of information in the ordinary allowance. At its limit, Remote shows one summary per two minutes with the number of readable notices waiting in that stream. The runtime keeps up to 512 pending subjects and categories per stream, trimming information first and always retaining open asks. Trimmed notices remain visible in Attention. Breakthrough categories pass through quiet hours immediately for the first notice about a subject. They use the same coalescing window and a separate rolling allowance of 60 notices per person every two minutes, shared across devices. At the breakthrough limit, Remote shows one summary per two minutes with the number of readable notices waiting in that stream. Incident notices break through by default. An unreadable personal setting leaves that person without quiet hours. If delivery settings as a whole are unavailable, Remote shows that state and breakthrough notices can still arrive.
>
> **Preferences and access** lists the selected person’s devices and their admission standing. Select a device and describe the change to record an ask for the estate administrator. An administrator applies access changes on the runtime.
>
> Select a paired estate and account in the Remote header and refresh it before relying on its views. For a shared phone, review **Sign out of this phone** before handing it over. This clears the phone’s connections, notification preferences and alerts, local cache, drafts and all request and presence keys in Remote’s key store, including keys from previous pairings. Device admissions, outstanding requests and history remain on the estate. Remote work continues. For a lost or retired phone, an administrator revokes both its request and presence devices. Pair a replacement with a new code.

## docs/limitations-and-platforms.md

### In "Pairing and the local-network profile", after the opening paragraph

> From 0.9.5 (REMOTE-05), Remote delivers best-effort notifications while the app can follow the direct local-network stream. The phone's operating system can restrict delivery when the app is suspended or when permission is withheld. Refresh Attention for current state when returning to Remote. Relay wakes require REMOTE-08.

## docs/api-v1.md

### In "The event stream (0.9.2)", after the paragraph beginning "The SDK adds"

> From 0.9.5 (REMOTE-05), only waiting asks carry the `decision-needed` category in the event journal. Answering or withdrawing an ask still emits an `ask` change without a category. This applies to all consumers of the stream. Followers that filter on `decision-needed` see waiting asks, while followers that need closing changes can follow the `ask` kind without a category filter.
>
> From 0.9.5 (REMOTE-05), a signed local-network device can follow `GET /v1/events?delivery=remote` with `Accept: text/event-stream` and at least one `category`. The runtime binds this subscription to the device's principal, applies communication settings and quiet hours and confirms delivery mode with `Vericairn-Event-Delivery: remote`. Notifications keep the content-free event envelope. During a quiet-hours hold the stream uses a replay-safe checkpoint; a later breakthrough can arrive before the held event. Continue from the latest stream cursor and deduplicate by event key. The SDK's `WatchRemoteNotificationsAsync` checks the delivery mode on each connection. A `remote-delivery` status frame uses a boolean payload to report whether delivery settings are unavailable. A `remote-backlog` frame reports rate-held counts as `ordinary` and `breakthrough`, with the same safe checkpoint as the event frames.
