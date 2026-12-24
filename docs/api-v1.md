# API version 1

From 0.8.4, the API also exposes `GET /v1/resources` and
`POST /v1/resources/read` for the MCP adapter. Both are reads with the existing
estate read permission; the POST has no signature, presence or write ledger.
The catalogue returns `ResourcesResponse`; retrieval accepts `ResourceRequest`
and returns exact base64 bytes, their SHA-256 and media type in `ResourceResponse`.
Typed refusals use HTTP 200 with `Problem` and no bytes. See the
[resource contract](mcp.md#resources-084) and
[API compatibility additions](api-compatibility-0.8.4.md#mcp-resources-mcp-02).

0.8.4 added `/v1/prompts`, `/v1/prompts/preferences`,
`/v1/prompts/copy` and `/v1/prompts/use`. [Saved prompts](prompts.md#api-and-sdk)
describes the requests, receipts, preference history and recorded uses.

Vericairn 0.8.0 adds policy and writing-exception reads under
`/v1/estate-policies` and `/v1/writing-exceptions`. [Inspecting estate policies](policies.md)
lists every route and SDK method, their asynchronous counterparts, explicit preview inputs,
typed duty evidence, signed writes and read-only inspection behavior.

Duty result submission preserves the complete `body.duties` array and requires `expected`, the current
attempt hash, at `POST /v1/work/result`. `POST /v1/work/review` takes `ResultReviewRequest`: `result`,
`by`, `body` and `expected`, the current result hash. It signs an ordinary result review with its exact
`read` evidence; it records no acceptance. `GET /v1/release-bases/{hash}` returns `ReleaseBasisResponse`
with the retained original basis, bytes and findings, or 404 for a missing or unsupported object. From
0.8.2 (FIX-51) the stored basis names its records, sources and objects by hash, and the response resolves
them to the same complete evidence; a basis whose reference no longer resolves exactly answers 404. From
0.8.2 (FIX-54) so does one whose records, signatures included, differ from those its record digest covers.
From 0.8.3 (FIX-58) both answer HTTP 200 with null `evidence` and a `release-basis-unavailable` problem
instead; see [release-basis diagnostics](#release-basis-diagnostics-083).
The SDK exposes `ReviewResult` and `ReleaseBasis`, their asynchronous counterparts and typed duty
and release-evidence values. See [policy and duty transport](policies.md) for the full surface map.

This guide describes Vericairn 0.9.6's API. The patch names the device a presence prompt asks on and lets an operation
that may write keep going while it progresses (FIX-204); [API compatibility for 0.9.6](api-compatibility-0.9.6.md) lists
its changes. In 0.9.5 the additions included public OAuth MCP, a relay profile for paired devices, reviewed interventions
and desktop tasks, and run exposure and reconciliation views. [API compatibility for 0.9.5](api-compatibility-0.9.5.md)
lists them. In 0.9.4, additions to `IEstateApi` and the daemon included presence leases for agent sessions,
`POST /v1/presence`, its heartbeat and release, and `GET /v1/presence` (ID-11); a standing agent's occurrences and outputs,
`GET /v1/goals/{id}/due` and `POST /v1/standing/outputs` (GOAL-07 and GOAL-08); a decision step's decision,
`POST /v1/goals/{id}/decide` (PROC-19); concurrent assignments, `GET /v1/overlaps` and `POST /v1/overlaps/preview` (CODE-73); the
operator's answers and reviewed acts, `GET` and `POST /v1/operator/answers` and `/v1/operator/act` (OPS-16 and OPS-24); automated
observers, `GET /v1/observers` and its `declare`, `report` and `withdraw` (OPS-20); and the timed stop drill, `POST /v1/runs/drill`
(OPS-21). Presence notices carry a presence session's terms, nonce and signatures (CODE-80), an upgrade states whether the
previous release can read the estate and records a restore point (FIX-145), and the communication settings carry availability
and quiet hours (GOAL-11). Each added `IEstateApi` member has a default implementation, so existing implementers stay
source-compatible, and [API compatibility for 0.9.4](api-compatibility-0.9.4.md) lists the changes. In 0.9.3 it added, in
`IEstateApi` and over the daemon's local socket, the presence notices of
operator actions, `POST /v1/presence/prompts` (FIX-124), and naming the estate's first authority,
`POST /v1/estate/first-authority` (CODE-72). `POST /v1/changes/merge` enqueues into a target branch's required merge
queue and `POST /v1/changes/observe` records the queue's outcome (CODE-71), with `checkStatus` `queued` and the
unfinished stage `merge-queued`; status and the goal reads add the work proposed for a goal that waits for its sponsor
(FIX-117); and a work order whose current result is accepted reads as accepted (FIX-128). New writes are refused with
`goal-status.verdict` (FIX-116), `operation.intent-kept` and `operation.target-kept` (FIX-109), `document.pin-content`
(FIX-120) and `body.timestamp` (FIX-114), and a release dispatches only from the device that signed its intent
(FIX-130). Each added `IEstateApi` member has a default implementation, so existing implementers stay
source-compatible, and [API compatibility for 0.9.3](api-compatibility-0.9.3.md) lists every change. In 0.9.2 it added, in
`IEstateApi` and over the daemon, the event journal: `GET /v1/events`,
as server-sent events or a long poll, `GET /v1/events/{key}` (WATCH-05) and `POST /v1/events/select` (MCP-05);
keyword search and search-selected context, `POST /v1/search`, `/search/index`, `/search/replay`,
`/context/prepare` and `/context/brief` (CONTEXT-02); security reports' `POST /v1/security-reports/poll` and
`/triage` (OPS-11); history checkpoints, `POST /v1/history/checkpoints` (OPS-07); and an operator action finished
after its merge, `GET` and `POST /v1/operator/unfinished` (FIX-89). The daemon serves the Model Context Protocol
at `/mcp` over Streamable HTTP (MCP-03), a run of a flow adds its position and stops to the goal reads (PROC-05,
PROC-06 and PROC-10), and records read as signed history decides (ID-05, ID-06 and FIX-108), each added
`IEstateApi` member with a default implementation; [API compatibility for 0.9.2](api-compatibility-0.9.2.md)
lists every change. 0.9.1 added, in `IEstateApi` and
over the daemon, `POST /v1/runs/prepare`, which prepares a run's workspace alone before the agent starts, and a
workspace setup command observed before a run's intent (FIX-86), and refusal of a new decision or revision dated
after its own record (FIX-87), each added member with a default implementation. 0.9.0 added, in `IEstateApi` and over
the daemon, records prepared by the
runtime and signed by a paired device or by that principal's presence device (REMOTE-03 and REMOTE-11),
the estate's basis for an answer (REMOTE-11), each principal's attention and its acknowledgment (REMOTE-02)
with policy and recurring-duty notices (POLICY-05), requested progress, its typed claim and its read
(WATCH-02 and WATCH-03), release lines, channels and cadence in submissions, upgrades and policy
responses (CODE-12, CODE-13 and CODE-14), the generated members an upgrade rewrites (FIX-83), and
settlement of a run whose observation is marked settled or whose supervising worker died (FIX-76 and
FIX-82), each added `IEstateApi` member with a default implementation. 0.8.4 added
the release-review brief and its assignment (CODE-09), the operator-request queue and its signed outcomes
(OPS-03), the publication documentation pass (DOCS-12), read-only MCP resources and saved-prompt prompts
(MCP-02), the `operator close` candidates and batch (OPS-02), the saved-prompt library (PROMPT-01),
worker-settlement recovery (FIX-65), a guided decision from an answered ask (CODE-10) and reserved
placeholder package versions (FIX-72), each `IEstateApi` member with a default implementation. 0.8.3 added
`POST /v1/work/new` (CODE-07), `POST /v1/releases/withdraw` and `POST /v1/work/{key}/move-plan` (CODE-08),
`POST /v1/releases/check` (FIX-55), the upgrade request's `from` and `clientBuild` fields (FIX-52) and a
diagnosable failure for a retained basis that cannot resolve (FIX-58), each described below. 0.8.2 added `POST /v1/estate-policies/hash` (FIX-45), `POST /v1/documents/pin`
(DOCS-07) and `POST /v1/packages/observe`, `/unlist` and `/deprecate` (DIST-02), with their SDK methods
and asynchronous counterparts, and over the daemon a record stored while its companion publication was
interrupted answers as stored, with its recovery problem beside it (FIX-39). 0.8.0 added policy and
writing-exception authoring, typed duty evidence, readable companions, checked repository changes and the
operator's signed record action. Every
`IEstateApi` operation has a cancellable asynchronous counterpart; the synchronous contracts remain.
See [client operations](client-operations.md) for deadlines, definite refusals and uncertain effects,
and API compatibility [for 0.8.0](api-compatibility-0.8.0.md), for the shared-value and option ownership changes, [for 0.8.2](api-compatibility-0.8.2.md), for the two interfaces that change, [for 0.8.3](api-compatibility-0.8.3.md), for the members 0.8.3 adds, [for 0.8.4](api-compatibility-0.8.4.md), for the members 0.8.4 adds, [for 0.9.0](api-compatibility-0.9.0.md), for the members 0.9.0 adds, [for 0.9.1](api-compatibility-0.9.1.md), for the members 0.9.1 adds, [for 0.9.2](api-compatibility-0.9.2.md), for the members and records changed in 0.9.2, [for 0.9.3](api-compatibility-0.9.3.md), for those changed in 0.9.3, and [for 0.9.4](api-compatibility-0.9.4.md), for its changes.
The runtime explicitly composes admission, dispatch and release coordination behind `EstateService`.
The API remains version 1; record format 3 supplies the schema and older-reader refusal boundary.
Installing a client does not upgrade an estate or adopt policies. The earlier export-restore,
record-publication, certificate and attention corrections remain. Release notices add no estate
API route and ordinary SDK calls do not initiate the daily release check.

One versioned API that every client uses. `Vericairn.Protocol` is its single definition: the operations
(`IEstateApi`), the request and response types, the `Problem` shape and the OpenAPI document
(`OpenApiDocument.Json`, served at `/openapi/v1.json`). The problem codes are those listed under Outcomes
and problems. The state language that clients present is the table in `Vericairn.Presentation`, which
tests hold to `docs/state-language.json` and to the runtime's own strings. `Vericairn.Runtime` implements
it once (`EstateService`); the daemon (`Vericairn.Daemon`) serves that implementation; the SDK
(`Vericairn.Sdk`) calls it; the CLI uses the daemon's when one serves the estate and embeds the runtime
otherwise. Authority is evaluated behind the API, never in front of it: a client presents and requests,
the runtime decides, and every response is what the runtime observed.

## The event stream (0.9.2)

From 0.9.2 (`WATCH-05`) a client hears what changed instead of polling. The daemon keeps one bounded,
ordered event journal per runtime, at most seven days and at most 100,000 events, as owner-only machine
state beside the live store. A record this runtime observes first, written through it or found after a
pull, raises a `record` event; a change in a derived state raises an `attention`, `ask`, `step`, `request`
or `run` event. The runtime derives each consumed state, one a listening reader's filter admits, again after
a write, at most once a second, and on a clock tick of ten seconds while a reader listens, which finds
time-based changes such as a step that falls due and overdue progress. On an estate whose derivation is slow
the passes are spaced further apart, so that they hold the runtime at most a fifth of the time; a state no
reader consumes keeps its last derivation, which the next one compares against, so nothing is lost. From 0.9.5 (WATCH-04), the daemon raises private `due` events for opted-in supervised windows
and dated duties, including missed-window alerts. The embedded runtime keeps no journal: its event reads answer the problem `unavailable`.

From 0.9.4 `presence` events are raised: `raised` when a session holding unsettled work lapses (or, for a step routing gave a live
session, when no attempt follows within five minutes), `changed` when the lapse ask is recorded, `cleared` when the lapse ends.
The subject is `{"type": "session", "id": "hmac-sha256:..."}`; the sources are the assignment and the ask; `to` is the principal
asked and the category is `incident`.

An event is a hint, never authority. Its envelope, `vericairn.event/1`, carries no body, title, summary,
path, secret or command:

| Field | Meaning |
|---|---|
| `format` | `vericairn.event/1` |
| `key` | A hash of the kind, subject, exact sources, state and principal concerned: stable when the same change is derived again |
| `cursor` | The opaque position after this event, sealed for the reader |
| `kind`, `change` | `record` with `written` or `found`; a derived kind with `raised`, `changed`, `acknowledged` or `cleared` |
| `at` | When this runtime observed the change |
| `subject` | `type`, `id` and, for a record, `hash`; a subject that is not a record, such as a finding or a flow step, is named by an opaque `hmac-sha256:` digest under a key this machine keeps, the same across epochs, so a reader cannot confirm a guessed path or command |
| `sources` | At most 16 records the change rests on, each by type, id and hash |
| `to` | The principal concerned, when one is |
| `category` | For attention, one of the six attention kinds: `decision-needed`, `blocked`, `uncertain-effect`, `failed-check`, `incident` or `information` |

A consumer reads the subject through its own checked read before it acts. Within one derivation pass a
record event comes before the derived events it causes, and derived changes to one subject collapse to the
last; record events never merge. Nothing orders events across runtimes.

`GET /v1/events` with `Accept: text/event-stream` answers with server-sent events: each message's `id` is
the cursor after it, its `event` the kind and its `data` the envelope. The opening message carries only the
`id` where the stream starts, and an `id`-only keep-alive follows every 15 seconds on a fixed schedule. An
event named `reset`, with data `{"reset":true,"cursor":...}`, means the cursor given could not be honored:
re-read the state you follow, then continue from its `id`. Without that header the same route is a long
poll: `EventsResponse` (`events`, `cursor`, `reset`, `problem`) as soon as an event is delivered, or after
`wait` seconds (0 to 25, by default 20) with no events. The query takes `after`, a cursor, and resumes there;
a reconnecting stream's `Last-Event-ID` header supersedes it; without either the read starts at the
journal's head. Filters narrow and never widen: `kind`, `type` (the subject's type, such as a record type),
`subject` (record ids; a goal matches its work orders, steps and runs), `to` and `category`, each repeatable
up to 32 values. An unknown kind or category, a malformed value or a `wait` outside its range answers 400.
`GET /v1/events/{key}` returns the newest event with that key that the reader may read, and 404 alike for
an unknown key, one the bound dropped and one the reader may not read. Delivery is at least once within
retention: after a reconnection an event can come again.

Each state read a stream complements returns `eventsCursor`, the journal's position as of that read sealed
for the reader: `GET /v1/status`, `/v1/progress`, `/v1/attention`, `/v1/asks` and `/v1/goals/{id}`. Read,
then follow from that cursor, and no change is missed. The cursor sits beside the status document on the
response. Status includes record-derived views and local exposure evidence as described under
[run exposure views](#run-exposure-views-095). A device's cursor is sealed for its own principal. On the local
socket an attention read's cursor is sealed for its `principal`, an asks read's for its `to` principal when
it names a known one, and the other reads' for the operator, the local socket's default reader. A journal
that cannot be read or derived never fails a state read: the read answers without `eventsCursor`, and
`GET /v1/events` answers 503 with the problem `unavailable` until the journal recovers.

A cursor seals the journal's epoch and the position with a key only this runtime holds, binds the reader's
principal and reveals no count: each sealing differs, even for one position. A cursor that is malformed,
sealed for another principal, from another epoch, older than what the journal keeps, or a reader too far
behind, answers `reset` and nothing else. A journal that is lost, unreadable or was not closed cleanly (a
crash, or a copy restored from a running machine) starts a new epoch, in which every older cursor answers
`reset`; a clean restart continues the epoch, and the mark that the journal is open is flushed to disk before
the runtime serves. A copy of a cleanly closed journal restored later is not detected: it continues its
epoch, and a client holding a cursor from after the copy can miss events it never sees again. After such a
restore, delete `events.db` beside the live store, so a new epoch starts and every cursor resets.

The stream authenticates as its profile does. On the local socket the operating-system user reads for the
principal named by `principal`, by default the operator, as attention does. On loopback, the local
network and the relay, the opening request is device-signed and reads only for its device's principal.
Naming another answers 401. A device-signed stream ends after 60 minutes to reconnect with a fresh signature. A device
holds at most four streams and long polls at once, all of one principal's devices eight, and all devices 16,
half of the daemon's 32 connections, below the design's ceiling of 64. The local socket's user holds at most
four, from the same pool while it has room and from two more slots kept for it alone, so paired devices can
never lock it out. One more answers 429. At delivery the
runtime checks that the device is still admitted with the key that opened the stream and still permitted
its profile, and that its principal is still known; otherwise the stream closes before the next event, so a
revocation closes a device's streams. Every event then passes the audience check: per-principal state, such
as attention and its acknowledgment, reaches only that principal, and the reader must be able to read the
subject and every source under the matching read's rule. Today an admitted principal reads every record, so
the per-principal rule is the one that withholds; narrower audiences, once built, bind events as they bind
reads. A withheld event is dropped, and no count, cursor, error or timing distinguishes it from none: a long
poll does not answer earlier for one, and a stream writes nothing for one.

The Unix socket or named pipe has its own 32-connection limit. The loopback and local-network listeners each have a separate
32-connection limit, and public HTTPS has its own connection and per-peer limits.

The SDK adds `Events(after, filter, principal, wait)` and `EventGet(key, principal)` to `IEstateApi`, each
with its asynchronous counterpart and a default implementation, and `VericairnClient.StreamEventsAsync`,
one stream's events, resets and cursors, and `WatchEventsAsync`, which reconnects from the newest cursor
when a stream ends or drops and stops at a refusal. [vericairn events watch](cli.md#vericairn-events-watch-092)
follows the stream on the command line. From 0.9.2 MCP sessions subscribe to resources and read `events_read` over
this journal (`MCP-05`, [The MCP server](mcp.md#subscriptions-and-notifications-092)).

From 0.9.5 (REMOTE-05), only waiting asks carry the `decision-needed` category in the event journal. Answering or withdrawing an ask still emits an `ask` change without a category. This applies to all consumers of the stream. Followers that filter on `decision-needed` see waiting asks, while followers that need closing changes can follow the `ask` kind without a category filter.

From 0.9.5 (REMOTE-05), a signed paired device can follow `GET /v1/events?delivery=remote` with `Accept:
text/event-stream` and at least one `category`. The runtime binds this subscription to the device's
principal, applies communication settings and quiet hours and confirms delivery mode with
`Vericairn-Event-Delivery: remote`. Notifications keep the content-free event envelope. During a quiet-hours
hold the stream uses a replay-safe checkpoint. A later breakthrough can arrive before the held event.
Continue from the latest stream cursor and deduplicate by event key and the opaque `occurrence` on Remote
event envelopes. A recurring key has a new occurrence and uses one slot for the person. Every following
device shares that admission while the daemon remembers it, even after the rolling allowance renews. Each
device receives live notices ahead of catch-up. Each catches up independently at up to 32 older occurrences
per second, keeping only the latest unresolved state for each notice, identified by its subject, kind and
category. An ask or operator request and its matching decision-needed Attention item share one notice on
streams that follow both kinds. An update or clearing can also identify its exact predecessor in older
retained history. Catch-up uses the device’s own rolling allowances and the same ask cap as live delivery.
Catch-up checks held lanes by category and processes up to 1,024 ready notices in a pass. The runtime reads
catch-up history in journal pages of up to 1,024 entries. The stream may replay an occurrence so the phone
can recover an alert it had not posted. The phone suppresses duplicate alerts using its receipts. The SDK's
`WatchRemoteNotificationsAsync` checks the delivery mode on each connection. A `remote-delivery` status
frame uses a boolean payload to report whether delivery settings are unavailable. A `remote-backlog` frame
reports `ordinary` and `breakthrough` totals. Its optional `catchUp` counts by category are included in
those totals and describe released history available in Attention. Its cursor is safe to resume after all
delivered or summarized notices the stream has advanced past. The stream sends both counts as zero when it
first has nothing held or summarized, including at the start of a stream with no backlog.

From 0.9.5 (REMOTE-05), a Remote delivery response reports the stream's authenticated path in `Vericairn-Event-Path` as `local-network` or `relay`. Older runtimes omit the header. The SDK exposes the path as `EventStreamItem.NotificationPath` on each item from that response.

A paired device on the local network or relay can check a queued notice with `GET /v1/events/{key}?occurrence=<token>`.
The reply returns that occurrence only while it is current and accessible to that device.

`POST /v1/events/select` (0.9.2) is the same read as a long poll, for a follower with many interests: its body,
`EventSelectRequest`, names `after`, `filter`, `principal` and `wait` as the query does, and up to 32 `selections`,
each a filter with an optional `since` cursor below which it passes nothing (a cursor that cannot be honored bounds
nothing). `EventSelectResponse` is `EventsResponse` with `selected`, for each event the indices of the selections
it passes. A selection only narrows: an event the audience check or the read's own filter withholds passes none,
and nothing tells it from none. It never streams. A device's read holds one of its own slots while it runs, as a long
poll does, with `429` when they are taken. On the local socket a read that waits holds one of four slots kept for MCP
servers, beside the command line's slots and reserve, and one that does not wait holds none. When those four are held,
a read waits until the one held longest has held its slot five seconds, which then answers at once with what it has,
and takes its place: one that waits out its own `wait` first answers with no event. An unknown kind or category, a
malformed filter, more than 32 selections or a `wait` outside 0 to 25 answers 400, a device naming another
principal 401, a runtime that keeps no journal 501 with the problem `no-journal`, and one briefly unable to read its
journal, or stopping, 503 with `unavailable`, which a follower retries.
[API compatibility for 0.9.2](api-compatibility-0.9.2.md#the-event-journal-and-the-api-stream-watch-05) lists
the additions.

## Presence leases (0.9.4)

`POST /v1/presence` registers an agent or service principal's session (`PresenceRegisterRequest`: `principal`, `label` without
machine paths and at most 100 characters, `roles` (at most 16), `capacity` (1 to 16, 1 by default) and `leaseSeconds` (30 to 900,
90 by default)) and answers `PresenceLeaseResponse` with `lease` (`lease`, `session`, `principal`, `label`, `roles`, `capacity`,
`leaseSeconds`, `heartbeatSeconds`, a third of the lease, `registeredAt`, `expiresAt`), `message` and `problem`. On the local socket
the caller names the principal; a device registers only its own (`401` for another). A person is refused (`refused`), and so are
bounds outside their limits; `unavailable` when the runtime keeps no presence (the embedded runtime) or holds its limit (eight live
sessions per principal, 64 per runtime).

`POST /v1/presence/{lease}/heartbeat` renews the lease and `DELETE /v1/presence/{lease}` releases it, each only for the principal
and device that registered it: a lease registered over the local socket answers only the local socket, one a device registered
only that device. Anything else, and a lease the runtime no longer keeps, answers `200` with problem `not-found`, and the transport
registers again. A heartbeat on a lapsed lease the runtime still keeps restores it. `GET /v1/presence?principal=` lists
`PresenceResponse`: each session's `session`, `principal`, `label`, `roles`, `capacity`, `state` (`live` or `lapsed`),
`registeredAt`, `renewedAt`, `expiresAt`, the open assignments it `holds` and the `asks` its lapse raised; never a lease identity.
These operations write no record and are not entered in the local-network write ledger.

## Presence prompts (0.9.3)

From 0.9.3 (FIX-124), `POST /v1/presence/prompts` reads the presence notices of operator actions on the runtime's machine:
`IEstateApi.PresencePrompts` and `PresencePromptsAsync`, which the SDK's `VericairnClient` and `CancellationBoundApi`
carry. Every signature the runtime makes with a key that needs its owner's presence is counted against the action that asks
for it. Its body, `PresencePromptsRequest`, names `after`, the position the reader holds (the runtime's newest when omitted),
and `wait`, 0 to 25 seconds to wait for a notice (0 by default). `PresencePromptsResponse` carries the `notices` after that
position, oldest first, and the `cursor` to continue from; a position newer than the runtime's, as after a restart, delivers
every notice it keeps (the newest 256). Each `PresenceNotice` has its `sequence`, its `kind`, the `action` (such as
`operator close` or `release submit 0.9.6`), the `count` of signatures announced so far, how many were `made`, its
`signatures` (each `PresenceSignature`: the record `type`, the `key` a person knows it by and the `purpose` signing it
authorizes), the `text` a client prints and, for a prompt, its `index` from 1. The kinds come in order: `announced` before the
first prompt, listing every record; `added` before signatures the action did not announce, with why; `revised` when the path
changed before the signatures not yet asked for, listing what remains; `prompt` at each, "Signature k of n" with what it
signs; and `finished` with how many were signed. The reason the key's own prompt shows, such as the macOS system dialog
through the `vericairn-enclave` helper, carries the same count and the record's type, key and purpose in one sentence of at
most 200 characters, with no secret or machine path. Notices are kept in memory and are never records. The route writes
nothing, is read over the local socket only (a device-signed request is refused with `401`), and is not exposed through MCP;
a `wait` outside 0 to 25 answers 400. A runtime of an earlier release has no such route, and a client then shows nothing.

From 0.9.4 an operator action that signs under a presence session raises its notices with a `session` object (`PresenceSessionNotice`).
`announced` carries the session's list before its check: `session.id` (the session's ULID, shared by its notices), `session.limitSeconds`,
`session.terms` (the terms' exact compact canonical text, `vericairn.presence-session/1`, which hold types, hashes, counts and fixed
values and never a record's bytes) and `session.descriptions` (the runtime's description of each entry by its index: `type`, `key`,
`purpose`, `changes`, and `flagged` where a review is by the harness that authored the work), which the terms do not cover; its `text`
lists each entry with its `changes:` line and `count` is the signatures the list covers. `session` carries `session.nonce`, the
helper's 16-byte nonce in base64url without padding, once the check is asked; `session.terms` is null there. Each signature under the
session is `signed`, with its `index`, "Signature k of up to n, under the session's check", `shortHash` (the first twelve hexadecimal
digits of the record's content hash) and `session.secondsLeft`; a renewal is `renewed`, with new terms and descriptions and
`session.reason`, why in words; `ended` gives `session.reason`: `closed`, `limit`, `lock`, `sleep`, `refusal`, `parent`, `input`,
`declined` or `silent`; and `finished` says how many checks the action took. A `prompt` of a record asked with its own check carries
`shortHash` too.

A client computes the fingerprint the system dialog shows itself, from `session.nonce` and the terms of the same session id: the first
60 bits of SHA-256 over the ASCII bytes `vericairn.presence-session/1`, one zero byte, the nonce's 16 bytes and the SHA-256 of the
terms' UTF-8 bytes, as twelve Crockford base32 characters in three groups of four. It does so only for terms it received in an earlier
read than the nonce's notice: terms that arrive with the nonce or after it get a warning in place of a fingerprint, so a runtime cannot
choose the list after it learns the nonce. Before it hands terms to the helper, the runtime waits up to two seconds until every client
that follows the notices has read them: each read with a wait under way, and each client whose waiting read ended within the last
second, until it reads again from where it stood; with no client following it does not wait. A client shows every string of the
runtime's as the runtime's: the command line and Workbench begin each line of a notice's `text`, each entry's description, the
runtime's name for the action where it differs from the terms' and a renewal's reason with `runtime:`, show control and format
characters escaped and a line break inside a field as `\n`, make each run of spaces one space, fold a long line to the terminal with
the mark on every row (the command line), and show a notice they cannot check (a session's kind without its
`session`, a list without its terms) whole that way, after a warning. `session` is null on a notice of no session, and an entry's
`changes` may be null. A client that predates these fields prints each notice's `text`, which still names the fingerprint the helper wrote; a
runtime that predates them raises FIX-124's notices. A refusal that ended a session appears in `GET /v1/attention` as a notice of
subject type `presence.outside-list`, kind `incident`, its subject id the refused record's content hash; it is kept in the runtime's
memory until the runtime restarts.

From 0.9.6 (FIX-204), a `prompt` notice carries `device`, the id of the admitted
device whose owner's presence it waits for, and `deviceName`, its recorded name when
it has one; both are null on every other notice.

## Automated observers (0.9.4)

From 0.9.4 (OPS-20), the automated observers declared on the runtime's machine. `GET /v1/observers` lists each with its kind,
interval, grace, latest report and state (`awaiting`, `observing`, `failed`, `not-observing` or `silent`) as of the runtime's clock,
and changes nothing. `declare` and `withdraw` are the operator's; `report` takes any principal of the estate and refuses an
undeclared observer. A device's request names its own principal in `by`. A refusal answers 200 with `ok` false and its `problem`
(`refused`, `denied`, `not-found` or `unavailable`). Nothing is recorded. A silent, failed or not-observing observer adds a
`failed check` to the operator's `AttentionGet`, subject type `observer`, which reaches the operator alone through the event
journal; status and progress JSON are unchanged.

## Network MCP at /mcp (0.9.2)

From 0.9.2 (`MCP-03`) the daemon serves the Model Context Protocol over Streamable HTTP at `/mcp` on its loopback and
local-network listeners, when the operator turned it on with `vericairn runtime configure --mcp on`; never on the local
socket. `/mcp` is not an operation of API version 1 and is not in the OpenAPI document: no route, request or response type
of the API is added or changed. Its requests are authenticated as the API's are, signed by one device with the profile's
request-signing scheme, freshness and replay protection, with a body limit of 1 MiB applied before authentication, and the device must be admitted, permitted
the profile and an agent's or a service's. Before authentication, its `Host` must name the listener's own address and port
(or `localhost` on loopback), and an `Origin` it names must be one the operator allowed.

Each tool call runs as its API operation for the requesting device. The daemon runs the operation's own route in its
process, with that route's binding and request scope and the service call behind it, as a request of that device; so a
call is refused exactly as the API refuses the same request from that device, a write rechecks the device's standing, key
and profile under the write lock, and on loopback as on the local network it is kept in `local-network-writes.jsonl`. A network tool
reaches only the operations its tools use: reads by GET (never the event routes), the POST reads `resources/read`,
`events/select` (from 0.9.2, for `events_read`; it never streams),
`releases/check` and `templates/render`, and the contributor writes `POST /v1/work/attempt`, `POST /v1/work/progress`,
`POST /v1/work/result`, `POST /v1/work/amend` and `POST /v1/documents/{id}/reviews`; never a machine-local one.

A network write's record is signed by the requesting device only, in two calls: the first prepares the record the
operation authors, by the same path `POST /v1/records/prepare` uses, and writes nothing; the second repeats the operation
with the plan and the device's signature, and the runtime re-authors the record from the request with the plan's id and
time, writes it only when it is the exact record the device signed, and writes nothing else. A plan is the device's own,
used once and good for ten minutes. From 0.9.2 a device holds at most 32 prepared records at once, through `/mcp` and
`POST /v1/records/prepare` alike. From 0.9.2 (`MCP-05`) the session's server stream carries its resource
notifications, derived from the event journal read for its device with the audience check above. The published endpoint (`DaemonEndpoint`) gains `mcp`, the path served, when it is on;
`vericairn runtime status` shows it. See [The MCP server](mcp.md#network-mcp-over-streamable-http-092) and
[API compatibility for 0.9.2](api-compatibility-0.9.2.md#network-mcp-over-streamable-http-mcp-03).

From 0.9.5, the public HTTPS listener serves `/mcp` under the stateless and session-based revisions, using
bearer access tokens. Discovery is through OAuth protected-resource and authorization-server metadata.
Client ID Metadata Documents are preferred, with dynamic registration
as a fallback. Authorization uses the code flow, S256 PKCE and resource binding at authorization and exchange. The authorization redirect
URI must match its registered value exactly, except that the port may vary for HTTP on the literal host `localhost`
(case-insensitive), `127.0.0.1` or `[::1]`. The token request must repeat the exact redirect URI used at authorization,
including the port. Success and any redirectable error carry the authorization server issuer in `iss`. The OAuth listener
serves no `/v1` operations. On the local socket, `POST /v1/runtime/mcp/authorize` issues an approval under an administrator's authority.
On consent, the runtime signs the admission with the issuing administrator's device key held on that runtime.
If the configured public listener failed to start, the operation returns `409` with the reason and remedy.

The public MCP token endpoint advertises only `none` for client authentication. When a Client ID Metadata Document supplies
`token_endpoint_auth_methods_supported`, the list must contain `none` and any method named by `token_endpoint_auth_method`.
A document that supplies only the singular field must declare `none`. Documents that omit both fields, name a
`client_secret` method or carry client secret fields are refused. Clients exchange authorization codes with S256 PKCE.
The token endpoint returns `invalid_client` for an `Authorization` header. When it sends a challenge, it uses fixed challenges
for known HTTP authentication schemes such as Basic, Bearer, Digest and Negotiate, and a fixed Basic challenge for an
unrecognized scheme. Without that header, a form with repeated keys returns `invalid_request`. A well-formed form with
a client secret or an assertion field returns `invalid_client`.
A Client ID Metadata Document defaults to the `authorization_code` grant. If it declares `grant_types`, the list must include
`authorization_code`. The runtime issues a refresh token only if the document declares `refresh_token`. A declared
`response_types` list must include `code`.

Other addresses in `127.0.0.0/8` are refused for HTTP callbacks. A metadata document whose redirects all use HTTP loopback
can omit `application_type`. Combining HTTP loopback and HTTPS redirects requires an explicit `native` application type.
Registered and requested redirect URIs must be ASCII. Punycode hostnames and percent-encoded paths are accepted when the
URI meets the other redirect rules. Redirect queries must omit `code`, `state`, `iss`, `error`, `error_description` and
`error_uri`, including case variants and percent-encoded spellings of those names. Consent shows the callback origin as
written in the redirect. For HTTP or HTTPS callbacks to loopback IP literals and reserved `localhost` names such as
`localhost.` and `app.localhost`, consent asks the user to confirm they started the client on their device. This includes
HTTPS callbacks with a trailing dot on an IPv4 loopback host.

Authorization errors before consent stay on the runtime's own page. The runtime shows a scope refusal on its own page and
consumes the proven approval code. Choosing Deny on the consent page shows a runtime page that names the client and callback
origin. The runtime sends `access_denied` to the current transaction's exact callback URI, including its port, only if you
choose Return to client. Deny frees the pending approval slot immediately. The return action expires with the original
browser transaction.

On approval, the runtime prepares the redirect, admits the device, saves any dynamic registration and stores the authorization
code before sending the redirect. An unused dynamic registration expires after one day. If a commit step fails, the runtime stops
approval and shows its own error page. If registration fails after a new admission, the runtime tries to revoke that device and
logs any refusal. A failure to send the redirect leaves the completed approval in place. An undelivered authorization code
expires at most five minutes after approval, or sooner if the authorization expires earlier. A newly admitted device
has no access or refresh token, and its authorization expires at the approved time. An administrator can find the device
with `vericairn mcp clients` and revoke it with `vericairn devices revoke <device>`. When its last access token expires, an
access-only authorization drops out of the local token families shown by `vericairn mcp clients`.

The modern MCP revision uses stateless POSTs, including on the public listener.
See [Network MCP](mcp.md#network-mcp-over-streamable-http-092) for the supported revisions.

## Release-basis diagnostics (0.8.3)

FIX-58 changes the failure response of `GET /v1/release-bases/{hash}`. An unknown hash or an
object without a supported basis format still answers HTTP 404, and both SDK methods return null.
A recognized basis that cannot resolve answers HTTP 200 with `ReleaseBasisResponse`: the requested
`hash`, `evidence: null` and `problem` with code `release-basis-unavailable`. A successful response
still carries complete `evidence` and omits `problem`. Callers must inspect the response before
using its evidence. No partial evidence is returned and the stored basis formats are unchanged.

Each `problem.findings` entry has a code, a reference in `location`, and an explanation in `message`:

| Code | Meaning |
| --- | --- |
| `release-basis.missing` | A retained object is missing, or a referenced record is absent or unreadable. |
| `release-basis.hash-mismatch` | Object bytes do not match their hash, or a record's type/content differs from its reference. |
| `release-basis.record-digest-mismatch` | The resolved record set, including signatures, differs from its retained digest. |
| `release-basis.invalid-reference` | A source or proof reference has an unsupported content hash. |
| `release-basis.invalid` | A recognized basis has missing or invalid evidence fields. |

Source locations name the repository, revision, relative file path and hash. Record locations name
the type, id and hash; object locations name the hash. A record-set mismatch names its aggregate
digest: that digest alone cannot identify which record's signatures changed. Every failed reference
is reported, including distinct file references to the same object. Sources already marked
unavailable at admission keep that historical state and do not become new resolution failures.
The CLI and MCP show these same findings; SDK synchronous, asynchronous and cancellation-bound
reads preserve the typed response. See [API compatibility for 0.8.3](api-compatibility-0.8.3.md#retained-release-basis-diagnostics-fix-58).

From 0.9.2 (FIX-95), retained bases have format `vericairn.release-basis/3`, and a file of a repository
read at an exact commit resolves from that repository's Git objects at the commit through a clone
registered on the serving machine. When none can supply it and no earlier copy is retained, its
`release-basis.missing` finding says so. See [API compatibility for 0.9.2](api-compatibility-0.9.2.md#a-release-basis-keeps-evidence-files-by-hash-fix-95).

From 0.9.4 (FIX-163), a basis whose serialization passes the 8 MiB object limit is retained as a split object: parts of
exactly 8 MiB, the last no longer, and a canonical root of format `vericairn.split-object/1` naming them in order with the
basis's length and SHA-256. `GET /v1/release-bases/{hash}` with the root's hash returns the same `ReleaseBasisResponse` as
for the basis held in one object, its `hash` the root's and its evidence of format `vericairn.release-basis/3`. Before it
reads any part, the reader refuses an object past the object limit, a root larger than any root of a basis within 256 MiB,
stating more than 256 MiB, naming a count of parts that does not follow from its length, or not canonical, each as
`release-basis.invalid` at `basis:<hash>`, and it measures every part: one missing is `release-basis.missing` and one of
another length than its place holds is `release-basis.invalid`, at `basis-part:<n>@<hash>`. Read parts whose bytes do not
match their hash are `release-basis.hash-mismatch` at their place, and parts that join to other bytes than the root's
digest are `release-basis.hash-mismatch` at `basis:<digest>`. A runtime before 0.9.4 answers HTTP 404 for a root.

## Work-order creation (0.8.3)

`POST /v1/work/new` takes `WorkNewRequest`, the API counterpart of `vericairn work new`:

```json
{"by":"<principal id>","key":"W-1","title":"Build the widget","intent":"Make a useful widget.","scope":["widget sources","widget tests"],"exitQuestion":"Does it work?","deliverables":["widget.txt"],"kind":"ordinary","after":[],"inputs":[]}
```

`kind` defaults to `ordinary`; `milestone` is the other valid value. `after` is an optional
list of work-order record ids, available from record format 2, and `inputs` is a list of
`type:id` strings, empty when omitted. `scope` and `deliverables` retain their item order.
The runtime converts these fields into a work-order body and calls the same writer as
`POST /v1/records`. It uses the same validation, refusal messages and author signing.
Missing required fields reach that validator; invalid fields are not silently repaired.

Success returns HTTP 200 with `WriteOutcome.Written` containing `path`, `id` and `hash`.
A validation refusal returns HTTP 422 with the existing problem and findings, and stores
no record. Device-authenticated requests must name their own principal in `by`.

The SDK exposes `WorkNew(request)` and `WorkNewAsync(request, cancellationToken)`;
`CancellationBoundApi` exposes both. [API compatibility for 0.8.3](api-compatibility-0.8.3.md)
lists the added interface members. This operation is new in 0.8.3 and is not
in 0.8.2.

From 0.9.4 `fromPossibility` names an open possibility to adopt: its draft work order supplies every field the request leaves out,
so only `by` is required of every request; the possibility joins the inputs, and its revision adopting the new work order is judged
with it and stored in the same batch. Its author, whoever raised it, and any agent tied to its standing agent (named by an
assignment of its work or by a revision of its role), is refused (`standing.own-output`). A held finding's work order carries
`disclosure: held`.

## Release planning (0.8.3)

| POST route | Request | Response |
| --- | --- | --- |
| `/v1/releases/withdraw` | `ReleaseWithdrawRequest`: release, by, expected, provider, reason, optional settings | `ReleaseResponse` |
| `/v1/work/{key}/move-plan` | `WorkMovePlanRequest`: by, expected, expectedWork, either to with expectedTarget or version | `WorkMovePlanResponse` |

Withdrawal records the candidate's withdrawn revision and its draft-deletion intent
without calling the provider. `expectedWork` maps the exact current revision id of
every planned member to its hash. The server compares complete membership and all
hashes, then validates the full batch before any write. Both routes return HTTP 200
with their typed result, including `problem` and its record-validation findings on a
refusal. Conflict and validation refusal carry no stored receipts. A storage
interruption can carry partial receipts and requires batch recovery before retrying.

`ReleaseObserveRequest.Withdrawal` optionally selects a deletion intent by id on the
existing `/v1/releases/observe` route. The operator must first record dispatch or
uncertainty under that original intent. Observation uses its retained provider and
destination; only observed absence settles it. The record format is unchanged.

## Checked repository changes (0.8.0)

| Route | Request | SDK method |
|---|---|---|
| `POST /v1/changes/push` | `ChangesPushRequest` | `ChangesPush` |
| `POST /v1/changes/open` | `ChangesOpenRequest` | `ChangesOpen` |
| `POST /v1/changes/merge` | `ChangesMergeRequest` | `ChangesMerge` |
| `POST /v1/changes/observe` | `ChangesObserveRequest` | `ChangesObserve` |

All four return `ChangeResponse` with the operation identity, state, record
references and any problem. `status` describes the external effect; `checkStatus`
separately describes the target branch's checks. A confirmed merge with pending
or failed target checks has `ok: false`. From 0.9.3 a merge into a target branch
that requires a merge queue answers `status` `dispatched` with `checkStatus`
`queued` while the change waits there, and `changes/observe` records the queue's
outcome against it. The runtime checks repository-write
authority, records intent before provider calls, and preserves uncertain outcomes.
No corresponding MCP tools are exposed. The [changes guide](changes.md) describes
the declared requirements, exact-head gate, scan and reconciliation rules.

On `POST /v1/changes/observe`, set `resume` to true and send the stopped operation id and the addressed
operator's `by`. The runtime requires the operator's rendered, verified-presence close of the exact
request and rechecks the original intent at dispatch. Instead of resuming, supply `cancel` with a
reason to record a cancellation. A cancellation dispatches nothing.

From 0.9.6 (FIX-204), a change stopped at its deadline before dispatch answers with
`status` `known-failure`, its `operation` and `problem.code` `operation.deadline`;
its message names the `reconciliation` its retry gives. An observation stopped at its
deadline before it observes the host answers `problem.code` `operation.deadline`,
saying whether it recorded the uncertain revision that observation records first for
an intent with no confirmed outcome. The daemon counts the deadline from the
request's arrival and stops a change only after it then makes no progress for
fifteen minutes.

## Required attention (0.7.3 addition)

Status and progress JSON add a compact `attention` array, independent of response
depth and recipient settings. Each item preserves the source type, id and complete
hash, subject, current state, recorded freshness, reason and inspection command.
It carries no envelope. Status attention reads records alone. From 0.9.5, status
also includes run exposure intervals and stops that depend on the serving runtime's
local evidence. Progress additionally includes
runtime-local worker concerns, labelled `Local worker observations`, as do human
status and Workbench. API, SDK, MCP and CLI machine reads share these projections;
record reads remain complete. [Required attention](required-attention.md) specifies
the fields, resolution rules, unknown cases and compatibility boundaries.

From 0.9.5, `GET /v1/attention` includes an optional `reminder` object for a supervised window.
It gives the occurrence, reminder kind, original UTC opening, closing and due instants, IANA
zone, stable event key, delivery eligibility and observed journal attempts. `due` events use the
subject types `reminder-advance`, `reminder-start` and `reminder-missed` and go to their intended
principal. A clock correction that withdraws a provisional miss clears that event key. A later
genuine miss keeps the window occurrence and uses a fresh event key. A confirmed miss keeps its
key through later clock corrections. When the runtime can judge which missed windows can return,
a checked Attention response includes `retainedMissedReminderKeys`. The list can include a key
while its notice is absent, such as during a goal pause. An empty list means the runtime retains
no missed-alert keys for that principal. The field is absent when there is no event cursor or a
retained missed alert has a subject or source that the principal cannot read. A client uses the
list to retire stored claims and keeps those claims if the field is absent. After a reset, read
Attention again and continue from its cursor. Acknowledgement compares the exact current notice
and changes only that principal's presentation state.

From 0.9.5, a delivered ask in `GET /v1/attention` and in its successful acknowledgement response includes
an optional `ask` object with `question` and `recommendation` from the exact ask revision. It includes
`queued` when more asks are waiting and `subject` when the ask has a subject label.

## Record publication and recovery (0.7.2)

Single and grouped writes judge the proposed estate, including content checks, before publishing any
new record. Validation failure publishes nothing. A single `EstateService` gate serializes judgment
through commit; it is not a cross-instance or cross-process writer lease. Route writes through one
runtime and do not overlap embedded commands, daemon startup or repository synchronization.
Grouped storage remains sequential and can be interrupted.

From 0.9.2 (FIX-99), every write also takes the working tree's exclusive write lock in `.vericairn/write-lock/`,
whatever the runtime's Vericairn home, from judgment until its records are stored. A second service instance or
process judges against the records the first stored, and is refused by the ordinary rules before it writes. One
that cannot take the lock within 30 seconds answers with a `conflict` problem (HTTP 409) naming the holder's
process id, host, home digest and the time it took the lock. The lock covers one working tree on one machine; it
does not coordinate clones or repository synchronization.

Status, check and reconciliation expose malformed, incomplete or unreadable local journals as
`batch.unreadable`, with a safe `batch-journal:<ULID>` or filename-digest identifier, never a machine
path or parser error. The journal is retained and retried. Its unknown contents hold all further record
writes with `reconcile-required`; reads, local configuration and interim live progress notes continue.
A readable interrupted batch instead reports `batch.incomplete` under its existing reconciliation rules.
The operator can restore readable journal data or inspect stored effects and preserve the damaged journal
outside the batches directory before retrying. Separate service reads can reconcile journals too;
[software.md](software.md#record-publication-and-local-recovery-072) states the single-service boundary.

Release submit takes a prepared exact `commit` for source checks and an `expected` current product hash;
both and an admitted signing device are required in format 3. Admission makes no provider call on refusal.
It reports built-in, document and policy objections together, re-evaluates after preparation and before dispatch,
and retains exact policy and duty bases in ordinary operation evidence. `policies` and `basisEvidence` remain
in the response on refusal. See [policy admission](policies.md). It claims
its operation identity before dispatch. A receiptless intent is uncertain, so observe and reconcile it
before retrying. Observation persists that uncertainty even when it subsequently waits for a run or
draft; the response can include the recorded operation. Observation checks the release repository's documents at the
actual build commit again before recording success or a candidate. Missing commits refuse with fetch guidance,
without substituting clone HEAD. Documents in other repositories use their own registered HEAD commits in both checks,
or the reviewed commit when HEAD is its ancestor. A refuse-level document whose repository has no clone registered on the
submitting machine refuses, unless the operator's signed, expiring grant of scope
`release-document-uncompared:<declaration>@<version>` to the submitting principal excepts it; the release evidence names that grant.
A warn-level document without a registered clone is reported as not compared.
Provider I/O runs outside the service gate; this is not distributed
exactly-once execution across independently running services.

## Release submission check (0.8.3)

`POST /v1/releases/check` accepts `ReleaseSubmitRequest` and returns `ReleaseResponse` with `check`.
It runs the same admission as submit at `commit` and `expected`, including the document gate's own
comparisons, policy holds, device availability and authority, provider settings, identity reconciliation,
registered-clone cleanliness, default-branch head and retained-object limits. It signs, records, retains
and dispatches nothing. The route is a read even though its inputs use POST: it needs no presence and
creates no write intent ledger. Normal connection authentication and principal binding still apply.
It is available over an authenticated local-network connection without invoking a release provider.

`ReleaseSubmitRequest.clientBuild` is the caller's full informational version, including source commit.
Format 3 requires it for check and submit and compares it exactly with the runtime build. The CLI and
Workbench supply their own identity. SDK and API callers supply theirs explicitly. A check returns HTTP
200 with `ok: true`, `status: checked`, or `ok: false`, `status: check-refused`; objections also appear in
`problem.findings`. `check` contains `commit`, `expected`, `clientBuild`, `runtimeBuild`, `basisBytes`, and
`objections`, each with `code`, `location`, `message` and `nextAction`. Neither `operation` nor
`basisEvidence` is created by a check. Sources and default-branch refs must already be available locally;
the operation never fetches or repairs them. It does not recover or close journals.

The SDK exposes `ReleaseCheck` and `ReleaseCheckAsync`; cancellation and transport failures are read
failures with no uncertain submitted effect. The dedicated route has no fallback to submit on older
runtimes. A passing response reserves nothing and grants no authority: actual submission repeats the
gate against its current inputs. See the [release guide](software.md#release-providers-and-the-products-release-profile).

## Concurrent assignments (0.9.4)

`GET /v1/overlaps` returns `OverlapResponse` (`text` and `json` of format `vericairn.overlaps/1`): the active assignments by repository
with their effective permitted paths and why each is active, and every overlap of two of them with its patterns, witnesses,
resolution and the concurrent-paths policies whose selection it meets. `?repository=<resource id or estate>` shows one repository's;
a repository that is none answers with `problem` in its JSON. `POST /v1/overlaps/preview` takes `OverlapPreviewRequest` (`brief`, the
draft brief, and optional `repository`) and returns the draft's overlaps with the active assignments, with `draft` in its JSON. Both
are reads: no signing key or write ledger is needed, and nothing is recorded. A preview's draft is first held to the checks a recorded
brief's fields pass (each `permittedChanges` and `excludedChanges` entry 1 to 2,000 characters, each exclusion a pattern, at most 20
distinct ids in `after`), and one that falls short answers with `problem` and is compared with nothing. `AssignRequest` gains optional `repository`, the
repository a brief with a path pattern changes when it names none. The SDK's `WorkOverlap`, `WorkOverlapPreview` and their
cancellable counterparts call them; the MCP read tool `work_overlap` reads the same view.

From 0.9.4 (POLICY-08), `GET /v1/estate-policies/kinds` lists `vericairn.estate/concurrent-paths`, version 1, with the selection
`repository`. Its findings carry a target of kind `pair`: `identity` is the two assignments' lineage identities joined by `+` in
ordinal order, `repository` the repository's identity and `record` null; `evidence` holds the two exact assignment revisions and
`anchor` the later assignment. Every finding of the kind has `releaseHold` false, at any level, and counts in no `holds`, so it never
objects to `POST /v1/releases/check` or `POST /v1/releases/submit`; a rule of another kind on the same policy holds as before.
`POST /v1/estate-policies/{key}/exceptions` accepts a target `{"kind": "pair", "assignments": [ref, ref]}` for such a rule, and
refuses it for any other. The write routes that record an assignment or an attempt (`POST /v1/work/assign`, `POST /v1/work/attempt`,
`POST /v1/records`) refuse work that leaves an unmet or unavailable pair under a refuse-level policy, with findings
`assignment.concurrent-paths` and `attempt.concurrent-paths` in the problem, and run admission (`POST /v1/runs`) refuses it with the
same text in its problem's message. No route, schema or SDK member is added or changed.

## Keyword search and search-selected context (0.9.2)

CONTEXT-02 adds five routes, each a read that writes no record: their input travels in a POST body because up to five
queries of 1,024 bytes do not fit a request line, and none takes a signing key or the local-network write ledger.

| Route | Operation | Request and response |
|---|---|---|
| `POST /v1/search` | `Search` | `SearchRequest` (`query`, optional `limit` 1 to 50, `allowStale`, `principal`, `method`) and `SearchResponse` |
| `POST /v1/search/index` | `SearchIndex` | `SearchIndexRequest` (`rebuild`) and `SearchIndexResponse` |
| `POST /v1/search/replay` | `SearchReplay` | `SearchReplayRequest` (`selection`, or `record` with optional `selectionHash`) and `SearchReplayResponse` |
| `POST /v1/context/prepare` | `Context(ContextRequest)` | `ContextRequest` (`workOrder`, `maxBytes`, up to five `search` queries, `principal`) and `ContextResponse` |
| `POST /v1/context/brief` | `BriefContext(BriefContextRequest)` | `BriefContextRequest` (the brief's fields, `search` and `principal`) and `BriefResponse`, or 404 for no such work order |

`SearchResponse` carries `text`, the `selection` (the canonical `vericairn.search-selection/1` record of the search, with its
own hash), the ranked `candidates`, `current` (false when answered stale), `more`, `completeness` (present only for a reader
that cannot read every segment: `Completeness cannot be confirmed.`, naming and counting nothing), `problem` and `trust`. Each
`SearchCandidate` gives its `rank`, `score` (BM25 from its own audience segment, times 10,000, rounded half away from zero),
`kind` (`record`, `document` or `knowledge`), `state`, `title`, `source` identity, `pin`, matched `fields`, `audience`, a
record's `key`, a `reason` for an excluded candidate or an index fault, and an `excerpt` of at most 320 bytes of the original,
labelled untrusted. Refusals answer HTTP 200 with a typed problem: `search-query-empty`, `search-query-oversize`,
`search-query-invalid`, `search-method-unavailable`, `search-index-unavailable`, `invalid`, or `denied` for a request device
that lost admission. Restricted and nonexistent sources answer alike. `SearchIndexResponse` leaves `indexBytes` and
`sourceBytes` null, and its text omits update counts, for a caller that cannot read every segment; `rebuild` is `denied` to a
device-signed request whose principal is not an operator. `SearchReplayResponse` replays at most 20 selections per request
and answers the rest, and any selection it cannot read, with an `unavailable` outcome.

A request's `principal` names who the search or package is for, and only narrows what the caller may read: a device-signed
request may name its own principal or none (`RequestScope` refuses another), and the local socket's caller reads the whole
estate as before. Without `search` or `principal`, `ContextRequest` and `BriefContextRequest` are the existing reads, and the
SDK sends them on the existing GET routes. `RunStartRequest` and `GoalStepRequest` add `search`, up to five queries for the
run's package. `IEstateApi` adds `Search`, `SearchIndex`, `SearchReplay`, `Context(ContextRequest)` and
`BriefContext(BriefContextRequest)`, each with a default implementation and a cancellable counterpart; `VericairnClient` and
`CancellationBoundApi` implement all ten. See [API compatibility for 0.9.2](api-compatibility-0.9.2.md#keyword-search-and-search-selected-context-context-02).

## Context artifacts (0.7.0 addition)

`GET /v1/context/work/{key}` (`Context`) computes and returns a
`vericairn.context/1` package. It authors no record and writes nothing.
`GET /v1/context/original/{pin}` (`ContextRead`) returns the pinned identity and
exact original bytes (base64 in JSON). The shell-safe `vc1_` pin is unpadded
base64url of canonical JSON containing the estate and source identity. A record
pin contains its id, canonical record hash, path and byte hash; a document pin
contains its path, revision record id and hash, and byte hash. Required document
pins also carry `history: "local"`, allowing retrieval from the estate's own Git
history. It is an identity, not authority, and requires no retained manifest.

The exact-original reader accepts `progress-note` pins reported as `claimPin` for the current interim claim on the progress
response and the worker run row's `requestedProgress`, including when the claim text is withheld. Replacing a claim
makes its earlier pin unavailable. A worker run row can also report `retainedSourcePins` for the public web originals
retained at settlement. The bytes are available only on the runtime that holds them and through an admitted bound run
whose read can be recorded.

Local stdio clients use `Vericairn-Mcp-Scope` to identify an MCP request when calling over the owner-only socket. This voluntary
marker invokes the serving rules and grants no identity, read authority or run binding. The daemon maps an MCP exposure refusal
to HTTP 403 with a `mcp.exposure` problem. MCP `resources/read` and `resources/subscribe` return JSON-RPC `-32602`
with the exposure refusal's message. Subscription checks reject operator-queue records before reading them. Without the
marker, same-user callers have ordinary local access. A retained public web original still requires an admitted binding.
The acting principal in a local stdio marker lets the tool registry see whether this machine holds its admitted ordinary device. The runtime supplies only control metadata when the device record is
withheld. Signing still uses the existing admission and device checks.

Both operations recheck the requesting device under the runtime gate. A reader
who loses access receives only `Completeness cannot be confirmed.` from the
context operation, without source metadata. Transport authentication can refuse
the request before the operation. Embedded/local-socket reads retain their OS
authority. The existing boundary is estate-wide; no per-source ACL is claimed.

Records are read from immutable record custody (the repository's `records/`,
or the live store for the local-only profile). Documents are read from normalized
`docs/` or `design/` working-tree paths, without following symbolic links, only
while their bytes match the pinned revision. With FIX-27 for 0.8.0, if a required original
is missing or differs, the registered Git adapter searches that exact path in
the history reachable from the estate repository's local refs. Only a regular file whose exact bytes
match the pinned SHA-256 hash is used; the runtime verifies the bytes again.
No fetch, checkout or repository write occurs. Shallow clones, missing or
unreadable history, an unavailable adapter, and history with no matching blob
refuse with guidance to restore the pinned bytes or use a complete local clone.
The lookup has a thirty-second deadline and a 64 MiB output limit per Git command;
exceeding either makes the historical original unavailable.
Required working-tree bytes that already match do not need history.
Optional documents retain their working-tree-only selection and retrieval,
including pins without the history marker. No object-store fallback, retained
manifest, newer revision or older revision with different bytes is substituted.
Unavailable required originals prevent a package with `context.original-unavailable`;
retrieval returns `original-unavailable`. The earlier manifest/source
route remains callable but returns unavailable after access checking; prepare
again for a self-contained pin. The SDK exposes both API v1 routes. No new record
type is introduced. Remote does not use them yet.

Briefs, preparation, hand-over and retrieval do not retain artifacts in the
estate repository or object store. At dispatch only, the worker retains the
complete machine brief in `context.json` and its human rendering in `brief.md`
in the run's existing local directory under the Vericairn home. Its exported
workspace brief remains git-ignored. These local files are not records, object
custody or an editable authority ledger. Context payloads are not object-store
objects and are not limited by that store's per-object limit.

The optional `maxBytes` query on context preparation is the admitted **context
input allocation**, separate from any run spending cap. Without an allocation,
only mandatory originals are inlined; named optional originals have withheld
entries with sizes and retrieval pins, even when they are small. Accounting
says `limit not set`, not that it fits a model. With an allocation, mandatory
originals remain complete and optional bodies are included deterministically
when they fit. The whole manifest, withheld entries and accounting
must fit too, or `context-over-budget` returns no package. `accounting.bytes`
measures the exact final canonical pretty UTF-8 payload including that report;
`remainingBytes` and `overageBytes` use the same count. The package sidecar pins
the payload hash and count; edits invalidate it. A counted serialization-padding
field is possible where decimal digit boundaries otherwise oscillate.

Tokens and model are explicitly unknown: no qualified local tokenizer is
available, no byte-to-token estimate is used, and no counting call uploads
content. Model fit and autonomous dispatch remain unqualified by this byte
measurement. The caller must resolve existing conversation, harness/tool
framing, model limits and reserves before budget-dependent dispatch. Transport
framing and provider-billed usage are separate unknowns, not zero. The MCP
`context_prepare` text and ordinary `context prepare` stdout are exactly this
measured payload; API/SDK JSON envelopes and `--json` sidecars are transport.

Context preparation and retrieval answer handled requests with HTTP 200 and a
`ContextResponse` or `ContextReadResponse`; callers must inspect `problem`.
`incomplete-context` means required source material is missing or invalid,
`context-over-budget` means the complete mandatory payload cannot fit.
Retrieval uses `original-unavailable` for a missing pinned original and
`invalid-context` for failed verification, always without returned bytes.
`invalid`, `not-found` and `denied` also appear in these response bodies;
transport authentication may instead reject the request with HTTP 401.

Selection includes mandatory working material and optional documents explicitly
named by the work, its inputs or governing decisions. The remaining catalogue
is outside the selection, with `vericairn context catalogue`,
`GET /v1/records?type=document-revision` and the equivalent `records_list` call
provided for listing its identities without reading bodies.

`GET /v1/context/work/{key}/brief` (`BriefContext`) is the agent-facing brief.
Its default is mandatory originals plus the withheld list; `maxBytes` can admit
optional bodies when they fit. It accepts the same recipient, assignment and
communication view queries as the human brief. MCP `work_brief` uses this route
and keeps COMMS-01's recipient and assignment arguments. Personal depth changes
only the measured Markdown presentation; canonical JSON and its context
identities remain independent of the recipient. The standalone
human `GET /v1/work/{key}/brief` and `work brief`, including its JSON form, keep
the full selected scope with no cap. Neither form imports unmentioned
catalogue bodies.

`GET /v1/work/{key}/brief` keeps its existing machine fields and human lead and
adds the package under `json.context`, including its withheld list and measured
payload. The complete machine brief has its own `json.accounting`; the additive
`jsonMeasurement` sidecar hashes and measures that entire canonical JSON. The
complete Markdown includes the resolved communication lead and section,
readable originals, the manifest and withheld list;
`markdownMeasurement` pins its exact UTF-8 bytes, including the accounting line
in the text. Neither human depth nor a change to the lead can silently reduce
the context contract. A context refusal appears as the additive `problem` and
does not yield a complete brief. Existing JSON fields retain their meaning.

## One owner

One daemon process owns one open estate's live state (its SQLite live store and its key custody on that
machine). Clients never open the live store; they call the daemon. The daemon publishes where it serves
in an endpoint file beside the live store:

```
<VericairnHome>/estates/<estate id>/<key>/daemon.json
```

where `<key>` is `local` for a local-only estate and otherwise the first 16 hexadecimal digits of the
SHA-256 of the root's full path, with `kind` (`unix` or `pipe`), `address`, `processId`, `startedAt`,
`root`, `api`, when served the `loopback` endpoint (`host`, `port`, `certificate`) and, from 0.6.0, when
served the `localNetwork` endpoint (`host`, `port`, `identity`, the runtime identity's fingerprint). A daemon
refuses to start while another answers for the same estate; a stale endpoint file or socket left by a
crashed daemon never blocks the next owner. The CLI follows the same rule on every estate command except
the four named at the end of Operations: it reads the endpoint file, checks that the daemon answers, and
otherwise opens the estate itself with the embedded runtime. Both routes use the same estate operations and
validation. The daemon also owns listeners, pairing exchanges and supervision that can continue after a client exits;
those do not survive a one-command embedded runtime. Status and progress include repository checks, and goal predicates
over living documents can read local covered paths, so equal records alone do not guarantee equal views when those
files, registered clones or installed contributions differ.

From 0.9.5 (FIX-180), the endpoint file also carries `vericairnHome`, the absolute path of the home the daemon opened. Older daemons omit this field. For an answering endpoint without the field, `vericairn runtime status` reports the home that contains the endpoint file. If the endpoint names a different home, the command exits with an error that names both homes.

## Transports

| Profile | Transport | Authentication |
|---|---|---|
| Local socket | A Unix domain socket in the user's runtime directory (`$XDG_RUNTIME_DIR/vericairn`, else `$TMPDIR/vericairn`, else `vericairn-<user>` below the system temporary directory), owner-only; a named pipe on Windows | Operating-system identity: only the same user reaches the socket |
| Loopback | TLS 1.2 only on `127.0.0.1` with an ephemeral port, pinned to the runtime certificate | Device-signed requests |
| Local network, from 0.6.0 | Mutual TLS 1.2 at the address and port the operator configured; off unless configured, and on a wildcard or public address only when the operator allows it | A paired device: a client certificate its device key issued, the runtime identity's proof on every connection, and device-signed requests bound to the estate and the runtime identity, under the device's permitted profiles |
| Relay, from 0.9.5 (REMOTE-07) | The paired client's mutual TLS connection to the runtime goes over the relay. The client tries the direct address first and can fall back when it has a usable ticket. | The runtime proves its identity to the paired client and authorizes the device for the relay profile. See [Pairing and connections on the command line](#pairing-and-connections-on-the-command-line). |
| Public HTTPS, from 0.9.5 (MCP-04) | HTTPS for OAuth metadata, authorization and `/mcp` | An OAuth bearer token for an admitted agent or service. This listener serves no `/v1` operations. |

On Windows the pipe is created by Kestrel's named-pipe transport with its default, `CurrentUserOnly`, and no
other pipe security. Its access list allows only the owner of the daemon's process token: the account that
started the daemon or, for a daemon run elevated, the owner Windows gives elevated processes (by default the
Administrators group), so that only administrators' elevated processes reach it.

The owner-only file modes described here are set on Unix. On Windows these configuration and connection files inherit
their directories' access controls; use a user-private state directory. Platform key stores have their own custody rules.

The runtime certificate is self-signed ECDSA P-256, valid 180 days, kept with its key as `runtime-certificate.p12`
beside the live store, in a file owner-only from the moment it is written and a directory the daemon makes
owner-only at every start, and presented on both TLS profiles. While a daemon presents it, its key is also in
memory on Linux, in a temporary keychain file in the user's owner-only temporary directory on macOS, whose TLS
takes keys from a keychain only, and in the user's key store on Windows, whose TLS uses no ephemeral key; the
daemon disposes of it when it stops, and a daemon that crashes may leave that file or stored key behind. It is
replaced when fewer than 30 days remain: at the next start and, from 0.6.0, by a running daemon, which checks
every hour; `vericairn runtime rotate` replaces it at once. A replacement writes the new file whole and publishes
the new fingerprint in the endpoint file. A loopback client pins the fingerprint the endpoint file names when it is
made, accepts that certificate and no other, and consults no trust store, so a loopback client made before a
rotation refuses the new certificate on its next connection and is made again from the endpoint file, as every
command makes its client. Paired devices on the local network pin the runtime identity instead (below), so a
rotation leaves them working.

**In 0.7.3 (FIX-21).** Before a loaded or replacement certificate is made
available to either TLS listener, its managed extensions are decoded on the loading thread. Concurrent first
handshakes therefore read complete usage values, including Server Authentication. When `DaemonOptions.Log`
is configured, server-side handshake exceptions are reported with only the exception type and message,
without exception stacks, inner exceptions, peer certificates or request data. This preparation and handshake
logging correct the first-use race present since 0.6.1. Other authentication, trust, network and
resource-limit failures can still reject a handshake; the change does not relax transport checks.

Loopback, like the local-network listener, accepts TLS 1.2 only. Offers limited to TLS 1.0, 1.1 or 1.3
are refused during the handshake, before any HTTP request is read.

A loopback request carries three headers: `Vericairn-Device` (the device record id), `Vericairn-Signed-At` (RFC
3339 UTC seconds) and `Vericairn-Signature` (base64url, 64 bytes). The signature is ECDSA P-256 over the SHA-256
of the line-feed-joined string `vericairn-request/1`, the upper-case method, the request target (path and query
exactly as sent), the signed-at time and the lower-case hex SHA-256 of the body (empty for no body). A JSON body
is UTF-8: one whose `Content-Type` names another charset is refused, and so is one that begins with a byte order
mark; any other body is taken as the bytes it is. The daemon accepts a signature only from a device that is
current and admitted now in the estate it serves, no more than five minutes old by its own clock when the request starts and
still when its body is in, and once within this runtime instance. From 0.6.1 authentication allows at most 30 seconds to
read the body after the device's header check, or the signature's remaining five-minute validity if shorter;
a request whose body has not arrived by that deadline is refused. It remembers each device's accepted signatures until five minutes
after their signing time, when they would be refused as stale anyway, refuses a signature already stale, and
forgets none sooner: a device with 10,000 in that window is refused until older ones lapse, so no flood, by that
device or another, and no body held back, makes room for a replay. It remembers a signature by its 64 bytes with
`s` replaced by the smaller of `s` and `n - s`, `n` being the order of the P-256 group, so neither another
base64url spelling of the same bytes nor the malleated twin `(r, n - s)`, which verifies just as well, passes for
a new signature; the device signing the same request again makes a new one, which is accepted.

On every device-authenticated profile, including the local-network identity proof, the signing time must also
be at or after the instant this runtime instance began accepting requests and no more than five seconds ahead of its clock.
A request signed before that cutoff is refused with `401` / `denied` and a message to **sign the request afresh**.
The cutoff retains its subsecond precision: rounding it down would admit a replay after a restart within the
same second. Startup publishes readiness after the next whole second, so clients using the existing timestamp
format can sign immediately. The replay cache remains in memory; with a nondecreasing runtime clock, a request
whose signing time predates the new instance cannot pass its cutoff. A signing time more than five seconds ahead is refused,
since a request signed ahead could be replayed after a restart before its signed time; the five seconds allow
for a client clock that runs a little fast, and bound that replay to a restart within them. Synchronize client
and runtime clocks: clients may lag by up to five minutes, but never past the startup cutoff; a client further
ahead must correct its clock and sign afresh. There is no clock-skew allowance across the startup cutoff.

Anything else is answered with `401` and a problem with code `denied`; revoking the device ends access from
the next request on, with no restart. From 0.6.1 loopback checks the headers' signing time and resolves the device's
current admitted standing before reading any body, as the local-network profile already does. From 0.9.2 that
standing comes from a model the runtime keeps for the estate's records as they are, and the records are read again
only when they change: a write by this runtime or another process, or a pull that changes the working tree. A
request that has proved nothing yet therefore never makes the runtime reload the estate, and for a repository-synced
estate whose records are unchanged it does not wait for the runtime's other operations. A revocation, key rotation
or profile withdrawal still counts from the next request. A local-network request without a client certificate is
refused before standing is read, with the same refusal as before. The body-bound
signature is verified only after the bounded body read; the headers alone do not prove possession of the key.
After reading, admission and freshness are checked again, and a loopback key rotation during the read refuses the
request. A failed header check takes the early-refusal path, with only the bounded discard described below.
An already authenticated request also loses its right to write: under
the estate's write lock, the runtime rechecks that the requesting device is current and admitted, not revoked,
and still holds the exact key that verified the request. A rename with the same key still passes; a rotation
requires signing afresh with the new key. Another admitted device of the same principal does not rescue the
request. This check covers single records, grouped records and object storage, and precedes key or upgrade
file changes and exports. A stop request is checked under the same lock before it is stored for the worker.
Writes completed before a revocation remain; the refused write produces nothing. Local-socket and embedded
operations continue to use the caller's operating-system authority.

The SDK signs each request when it sends it, including the identity proof on a new connection, with
`DeviceRequestSigner`, which uses the device key in this machine's custody. A copied request is refused as stale after
five minutes and as a repeat within the same runtime instance; the startup cutoff and five-second lead bound the
restart exception described above. A copied key file is useless where platform custody
holds the key.

Every HTTP refusal (status 400 or above) completes its response before cleanup: authentication, pairing,
request-size limits, binding and endpoint refusals all share this path. A refusal with an unread body sends
`Connection: close`; a fully read refusal retains its existing connection policy, including a runtime identity
proof refused after an ordinary certificate rotation. On the local socket, loopback and the local network,
the daemon discards at most 64 KiB of the unread body for at most ten seconds before returning. Connections
marked close then close. Discarded body bytes are never parsed as API content, bound, decoded or acted on,
and never extend a signature's validity. Cleanup cancels only a pending pipe read, preserving the transport and
the completed response. Closing Windows TCP with unread data can otherwise reset it and discard the response.
A peer that sends more than the discard bound, or keeps sending beyond its deadline, cannot require delivery
after that bounded close.

From 0.6.1 device-signed bodies on loopback and the local network are limited to 8 MiB (8,388,608 bytes), or Kestrel's
configured limit if smaller. Their reads have an absolute 30-second deadline from the header check, shortened to the
signature's remaining five-minute validity when less; received bytes do not restart it. Timeout returns `401` before
bounded discard and cancels only the pending pipe read. Local-socket bodies retain Kestrel's configured limit
(30,000,000 bytes by default); pairing hello and confirm remain limited to 16 KiB. A declared length above the limit is refused before reading; a streaming body is offered
to authentication or binding only within its limit. The original body reader remains available for discard
instead of becoming unreadable after a size-limit failure. Size refusals are `413`; cleanup does not raise the
parsing limit.

Loopback permits at most eight simultaneous body reads awaiting signature verification across all devices.
The slot is held through signature verification and released on every outcome, including a timeout, disconnect,
or size refusal. With all slots occupied, a further admitted-device request receives `503` with problem code
`refused` before any authentication body read; it follows the same completed-response and bounded-discard path.
There is no queue of waiting bodies. Clients may retry with a fresh signature when capacity is available.
Kestrel admits at most 32 simultaneous connections across all listeners, including handshakes and idle
connections. Excess connections close at the transport before TLS or HTTP; no HTTP response exists at that stage.

From 0.6.0 a device-signed request acts for its device's principal, on loopback as on the local network. When the
request an operation receives names the principal acting, in its `by` or `principal`, as records, assignments,
admissions, revocations, goals (including taking a step), work takeovers, releases, runs, new and recovery devices
and pairing codes do, that principal must be the device's own; a device renames and rotates only devices of its own principal; and stopping the daemon
or replacing its certificate or identity is an administrator's, the operator's or a principal's holding
`administer`. The runtime checks the request object the operation receives, after the body is bound, and never
reads the body a second time, so no encoding, spelling or repetition in the body makes the check and the
operation read different principals. Every served route has an explicit scope rule; a route or request type
it does not know is refused. Asks and next-step routing are read views: `to` selects whose asks to read and
`id` selects the goal, and neither makes that principal act or answers an ask. A work takeover is recorded
only by a person; its `contributor` selects the person receiving the assignment, never the actor. A refusal is `401` with
code `denied`. The local socket carries the operating system's identity of its caller instead, and acts for any
principal as before: the command line, Workbench and the MCP server reach the daemon there.

## The local-network profile

From 0.6.0 a runtime can serve paired devices on other machines over the local network. Nothing listens
beyond the local socket and loopback unless the operator configures an address: `vericairn runtime
configure --local-network <address:port>` keeps an IP address of the machine and a port (`192.168.1.20:7443`,
`[fe80::1]:7443`; port 0 asks for any free port, which only tests want) in `runtime.json` beside the live
store, owner-only, and the runtime listens there from its next start; `--local-network off` turns it off. The
address is one on a private network: loopback, `10/8`, `172.16/12`, `192.168/16`, link-local, or a unique local
IPv6 address (`fc00::/7`). A wildcard address (`0.0.0.0`, `::`), which listens on every interface, or one that
other networks may reach is refused unless the operator adds `--allow-public`, which `runtime.json` records as
`allowPublic`; a runtime whose settings name such an address without it, as when the file was edited by hand,
does not start. The address is machine configuration, never a record. Devices reach the runtime at that
explicit address; discovery is not built.

**The runtime identity.** A runtime that serves the local network has an identity of its own: a P-256 key
made in the strongest custody the machine offers, as a device key is (CNG on Windows, the Secure Enclave
through the helper on a Mac, the secret service on Linux where one runs, otherwise an owner-only file), never
asking for presence and never used by TLS. `runtime-identity.json` beside the live store names the key and
its custody, never the key. A device pins the identity's public key when it pairs; the endpoint file and
`vericairn runtime status` show its fingerprint. The identity outlives restarts and certificate rotations.
When a key in file, secret-service or CNG custody is no longer held, the runtime makes a new identity and
every paired device pairs again. From 0.9.5 (FIX-178), if the runtime cannot read a saved Secure Enclave
identity, it refuses startup and keeps the identity. To replace it, run
`vericairn runtime rotate --identity --replace-unreadable` and pair every device again.

**A connection.** The local network uses TLS 1.2 with ECDHE, ECDSA and AES-GCM. Its cipher suites are
`TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384` and `TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256`, in that order.
Windows uses the system's order, which puts these first. Android also takes no cipher-suite list from the
client, so the runtime's preference applies. From 0.9.5 (FIX-164), a Windows or Android client refuses a
handshake that negotiated a different suite before sending any request. A client must offer TLS 1.2.
The runtime presents its certificate and asks for a client certificate, which only the pairing
exchange may go without, and never resumes a TLS session. A paired device presents a certificate it issues for
its connections: a fresh P-256 key, valid one day and replaced in its last hour, signed ECDSA with SHA-256 by the
device's own key wherever that key is held. Its subject and issuer are `CN=vericairn device` for every device,
since TLS 1.2 shows certificates in clear: the device is named only inside the connection, by the requests it
signs, though whoever holds the estate's device records could still tell from the certificate's signature which
device's key issued it. The connection's key is held as the runtime certificate's is while presented: in memory
on Linux, in a temporary keychain file on macOS, in the user's key store on Windows, until the SDK disposes of it,
which it does when the credential that replaced it is replaced in turn.

TLS 1.2 is chosen because its certificates travel in clear, where Vericairn reads them before the platform's TLS
does. Neither side builds a peer's certificate chain online: revocation is checked nowhere and nothing is
downloaded. But a platform's TLS can evaluate a peer's certificate before any check the caller configures, as
macOS's does, asking the system's trust service, which fetches the issuer a certificate names; under TLS 1.3 the
certificate would be encrypted, out of reach. So the runtime and the SDK read each handshake while it travels in
clear and refuse, before this machine's TLS sees it, a certificate that names an address to fetch (authority or
subject information access, CRL distribution points, a freshest CRL), one that does not parse, a list of more than
one, and an offer to fetch certificates from addresses (`certificate_url`). The policy that downloads nothing
stays as well. When the server's screen refuses before TLS is established, it flushes a fatal TLS 1.2
`handshake_failure` alert before discarding at most 64 KiB of raw transport bytes for at most ten seconds.
That remainder bypasses both the certificate screen and the TLS engine; there is no HTTP request or response
at this stage. The listener also refuses a client's renegotiation, which would carry a new certificate inside the
encrypted channel, out of the screen's sight. What TLS 1.2 gives up against 1.3 is certificates hidden from whoever
watches the network, and one round trip on each new connection. The constant subject answers the first in part
only: the client certificate names no device, but its signature is the device key's and travels in clear too, so
whoever holds the estate's device records can tell which device connects.

Before any other request on a connection the device asks `GET /v1/runtime/identity?nonce=<32 random bytes,
base64url>`, signed as on loopback (`vericairn-request/1`), since nothing has yet proven which runtime answers,
and verifies the `RuntimeIdentityProof` it gets: the identity it pinned signed, ECDSA P-256 in IEEE P1363 form,
the SHA-256 of the line-feed-joined `vericairn-runtime-identity/1`, the estate's id, the fingerprint of the
certificate its own handshake showed (`sha256:` and hex), the fingerprint of its own client certificate on that
connection, and its nonce. The runtime gives a proof only over the local network, to a paired device whose
request it authenticated, for the connection that asked, and only while the certificate that connection began
under is the current one (`409` otherwise). A connection whose proof fails is closed with nothing else sent. A
certificate is therefore accepted only while the runtime identity signs it: rotating the certificate keeps
every paired device working, a replaced certificate is refused by every paired device, and a proof obtained on
one connection is worth nothing on another. The runtime keeps each connection in view from the moment it
accepts it, before TLS, so `vericairn runtime rotate --compromised` also closes connections still in their
handshake.

From 0.9.5 (FIX-186), a paired client can add `&clock=1` to the signed identity proof request with no body. Kestrel already
sends an HTTP `Date` header on every response. When the runtime has verified the paired device's TLS certificate and
refuses the request's signing time, it keeps a direct connection open after the `401`. It keeps a relayed connection
open only if it can include a refusal proof within its proof budget. The client can use the response's `Date` to sign
one fresh proof with a new nonce on the same stream. Over the relay, it first verifies the refusal proof against the
pinned runtime identity, both TLS certificates and the original nonce. The client uses a successful response's `Date`
to sign other requests only after verifying the proof against the pinned identity, both certificates and the proof's
nonce. The connection that supplies the clock sample can then carry the signed application requests.

**Every request.** Every request after the proof is device-signed with scheme `vericairn-request/2`: the same
three headers, at most five minutes of age and each signature accepted once in any of its forms, over the SHA-256 of
the line-feed-joined `vericairn-request/2`, the estate's id, the fingerprint of the runtime identity the device
paired with, and then the method, the request target, the signed-at time and the body's hash as on loopback. A
request signed for one runtime is refused by any other, even a runtime of the same estate on another machine,
which knows the same device. The startup cutoff and clock rule above apply here too: a signing time before
this instance began accepting requests, or more than five seconds ahead of its clock, is refused. Local-network clients must synchronize
their clocks; a slow client can be refused after a restart until its signing time reaches the cutoff. Until
the connection's client certificate verifies with the current key of the
device a request names, every refusal is the same one, so nobody learns from it whether a device exists, is
revoked or is permitted the profile. The runtime reads the device from the records at every request, when it
starts and again once its body is in, and refuses it unless it is current, admitted now and permitted
`local-network` in its device record's `profiles`, and unless the signature verifies with its key. A revoked
device is therefore refused at its next request, on a connection it already has open as well, and a request whose
body arrives after the revocation is refused too. Before an authenticated request writes, the runtime rechecks
its device under the estate's write lock: it must still be admitted, on the key that verified this request,
and permitted `local-network`. A revocation, rotation or profile withdrawal recorded between authentication
and the write therefore refuses that write with `401` / `denied`; the local-network ledger keeps its outcome
as failed. Disconnection alone revokes nothing. The device acts for its own principal, as on loopback.
What acts on the runtime's own machine is refused: `POST /v1/shutdown`,
`/v1/devices`, `/v1/devices/rename`, `/v1/devices/rotate`, `/v1/devices/recovery`, `/v1/estate/export`,
`/v1/pairings`, `/v1/runtime/certificate`, `/v1/releases/submit` and `/v1/releases/observe` (which use the
release provider's credentials on that machine), `/v1/objects`, `/v1/runs` and `/v1/goals/{id}/step`, which
launch coding agents there, and from 0.9.1 `/v1/runs/prepare`, which prepares a run's workspace there (stopping a
run is not refused); from 0.9.3 `/v1/presence/prompts`, which names what the person at that machine is asked to sign there, and `/v1/estate/first-authority`, which writes the estate's manifest there; `/v1/harness-qualifications`, which runs local
probes and accepts a local command override; applying an upgrade, though not its plan (`check`);
a record of type `device`; and any request that names a `recovery` key file. A refusal is `401` with a problem of code `denied`,
and the connection is closed. The daemon always runs as a production host, so no answer carries a stack trace.

A record a paired device asks for is authored by the device's principal and signed as every API write is: by
an admitted device of that principal whose key the runtime's machine holds; where there is none it is written
unsigned when the charter leaves signatures optional, and refused when the charter requires them. A paired
device's key signs its requests and its connection certificates, never the records the runtime writes, so a
record's signature names a device on the runtime's machine, not the paired device that asked for it. The runtime
refuses such a write when that device's every signature needs its owner's presence, rather than ask the person at
its machine to approve what someone elsewhere sent. It keeps each write a paired device asks for in
`local-network-writes.jsonl` beside the live store, an owner-only file it only appends to, outside the records,
where the device's revocation leaves it: before the write, its intent (when, which device, for which principal,
the operation), flushed to disk, and when that cannot be kept the write is refused with `503` and nothing is
written; after the write, its outcome under the same id, written with the record's id, hash and path (for a run's
stop, the run's id), or failed. When the runtime starts, it closes every intent left without an outcome as
interrupted, naming the records its principal wrote since, one of which that write may have produced. `vericairn
devices writes [<device>]` lists each write with its state.

From 0.9.5 (FIX-182), a direct local-network judgment that needs a presence signer returns the route's structured
`presence-required` problem in place of HTTP 401 `denied`. `WriteOutcome` routes such as `POST /v1/records`
return HTTP 422, and composite routes use their own response status and body. The runtime writes no record and
leaves local presence keys untouched. Use record preparation and signed submission with a verified presence signer
when the operation supports them. The preflight for other direct writes that would prompt at the runtime still
returns HTTP 401 `denied`.

From 0.9.0 (REMOTE-03) a paired device can also write a record **signed by its own key**, so the write rests on no
key of the runtime's machine and asks nobody there for presence. `POST /v1/records/prepare` (a `NewRecordRequest`
naming the device's own principal, with no `at` or `id`) fixes the record's id, time and form for the requesting
device, runs the same authoring checks as any write, and answers a `RecordPrepareResponse`: a plan, the record's id,
time and content hash, and its unsigned form for the person to review. It writes nothing, and only a device-signed
request can prepare. The device signs the record-signing digest of that hash and sends `POST /v1/records/signed`
(`SignedRecordRequest`: the plan and the signature). The runtime verifies the signature against the requesting
device's current key, writes the record with that device's signature after the usual validation, and keeps the
write in `local-network-writes.jsonl` like any other. A plan belongs to the device that prepared it, is used once
(a refused signature spends it), and lapses after ten minutes. Policy writes and duty evidence are not prepared:
they keep their expected-hash rules on the runtime's machine. `DeviceSignedRecords.WriteAsync` in the SDK prepares,
lets the caller review the exact record, signs and writes.
WATCH-01 and HANDOFF-01 do not implement or qualify Remote's signing, transport or run observation.

From 0.9.5 (FIX-186), `POST /v1/records/signed` returns `422` / `refused` if the prepared record's time is later than
the runtime's current time, for example after a clock correction during signing. This spends the plan and writes nothing.
The device must prepare the record again and sign the new plan. The same rule applies when a presence device signs.

### Records signed with presence (REMOTE-11)

From 0.9.0 a phone signs its decisions with its **presence device**, a second admitted device of the same principal whose every
signature needs its owner's presence, while its request device keeps signing requests unattended. The request device prepares
the record as above; the presence key signs its digest; and the request device sends `POST /v1/records/signed` naming the
presence device in `device`. The runtime accepts another signing device only when it is admitted now, belongs to the requesting
device's principal and is reported as presence `required` by the runtime. It verifies the signature with that device's current
key and writes the record with that device's signature. Naming a device of another principal is refused as `denied` before the service reads the
request; naming an unattended device, or a signature that does not verify, refuses the write and spends the plan. The write
ledger names the requesting device, and the record names the signing device. `DeviceSignedRecords.WriteWithPresenceAsync` in
the SDK prepares, lets the caller review the exact record, signs with the presence key, calls the caller once more after the
signature exists and before it leaves, and sends; a presence key that does not sign returns a `not-signed` problem with nothing
sent.

From 0.9.5 (REMOTE-12), the test for `required` uses the runtime's rechecked presence result. For an Android presence key
the runtime matches the original device's exact signed admission and verifies the retained `androidAttestation` evidence
against the device's current public key and the recorded challenge. It validates the historical chain at admission time and checks
revocation against a fresh Google status list before accepting an alternate device signature and when reporting presence
through `GET /v1/devices`. The status response may be cached for up to one day, subject to the freshness Google advertises.
Missing, unverifiable or revoked proof, or an unavailable fresh list, leaves the device `declared` and ineligible as an
alternate signer. A device still may sign its own prepared write under the first route above if that write is otherwise
authorized. Remote uses the alternate-signer route for its decisions, acceptances and reviewed acts.

From 0.9.5 (FIX-182), `POST /v1/records/prepare` accepts `signingDevice` to name the intended signer. An alternate
signer must be admitted to the same principal and reported with presence `required`. If preparation names a signer,
`POST /v1/records/signed` requires that signer's signature. If preparation omits the field and the requester cannot
sign a person's judgment, the runtime prepares an unsigned plan only if that person has another admitted device
with verified presence. Clients supply the alternate in `device` when submitting its signature. The runtime rechecks
the actual signer's current presence when it accepts the signature. Presence failures return `presence-required`
with the device id and a remedy. A requesting device can still sign its own prepared writes for operations whose
rules permit its custody.

A prepared rendered cut supplies `cutRendering`, `signingDevice` and the prepared record body's `renderedHash`.
Review the complete `cutRendering` on that device. The signed request echoes the reviewed `renderedHash`.
The runtime refuses an absent or mismatched acknowledgement and rechecks the exact material before recording.

A device-signed `decision` with a change set states a basis the device cannot observe, so the runtime observes it: when the
record is prepared and again when it is written, the change set's head must be the repository's head, it must pin no documents,
and no design document may have changed since its base, or the write is refused with nothing written. An answer that changes
design documents is recorded with `POST /v1/decisions/new`, which pins them.
Loopback does not check `profiles` yet, so devices recorded
before 0.6.0 with the default `embedded` keep their loopback access.

## Pairing

A device on another machine pairs with the runtime under an administrator's authority: the operator, or a
principal holding the `administer` scope, whose admitted device on the runtime's machine signs the
admission as `vericairn devices admit` signs it. The exchange is scheme `vericairn-pairing/1`.

1. On the runtime's machine the administrator asks for a code: `vericairn devices pair --principal <id> --by
   <administrator> [--profile <profile>]...` (`POST /v1/pairings`, refused over the local network, and over
   loopback unless the signing device is the administrator's own). The runtime checks the principal, the
   profiles (`local-network` unless others are named), the administrator's authority and that the admission
   can be signed here, and issues 16 characters of Crockford's base32 alphabet, shown in four groups of four,
   all of them secret: 80 bits from the system's cryptographic random generator, and nothing else, so no part
   of a code names it. A code works for ten minutes, pairs one device (with, from 0.9.0, that device's presence device, step 5) and is
   exhausted after five confirmations that do not match it; at most sixteen wait at once. The daemon keeps only the keys derived from a code, in memory,
   so a restart forgets every code. From 0.6.1 it also keeps the issuing device, that device's admission revision,
   and the operator-role revision or `administer` grant used to issue it. On loopback the issuer is the requesting
   device; on the local socket it is the admitted device selected to sign admissions for the administrator.
   The issuance log names that device and authority, never the code. Losing that device's admission or revoking or
   expiring the recorded authority invalidates the code and its open exchanges. A later readmission or restored
   grant does not revive it; another device or grant of the administrator cannot rescue it. A rename or key rotation
   that retains admission, or an authority revision that retains the role or scope without an expiry gap, does not
   invalidate it. Invalidated codes do not occupy a waiting-code slot. The code is shown once; the administrator gives it, with the address, to
   the person at the new device, who types it (case, hyphens and spaces do not matter, and I, L and O read as
   1, 1 and 0).
2. Each side derives two keys from the code with HKDF-SHA256 (RFC 5869): extract from the code's sixteen
   characters with the salt `vericairn-pairing/1`, and expand 32 bytes for the runtime (info
   `vericairn-pairing/1 runtime`) and 32 for the device (`vericairn-pairing/1 device`). The code itself never
   crosses the network.
3. The device sends `POST /v1/pairing/hello` with a 32-byte nonce and an HMAC-SHA256 under the device's key
   over the nonce and the fingerprint of the certificate its own handshake showed. From 0.9.0 it sets `presence` true when it
   will also present a presence device. A client that supports the presence rules from 0.9.5 adds optional `presenceAttestation: true` to its hello.
4. The runtime tries every code it holds against that MAC, with the certificate it presented on this
   connection; its MAC is exactly 32 bytes, refused unread otherwise, and a pairing message's body is read only
   as far as 16 KiB for parsing (`413` beyond), for hello and confirm alike. A MAC of the wrong length in
   either message is `422` before decoding it or processing its device. Refusals complete before bounded discard
   of any remainder, as above. A hello that proves none is refused alike, whatever was tried, and its
   connection is closed. An address that sends 50 such hellos within a minute is refused until its minute ends;
   an address is never forgotten while its minute runs, so while 1,024 addresses are counted a new one waits;
   and once 4,096 such hellos have come in all within a minute, every hello waits for the next, which bounds
   the work of trying codes. A code the hello proves is refused when it has expired, was used or has no
   attempts left, or its issuing device or authority no longer permits it. Otherwise the runtime answers a
   `PairingChallenge`: both nonces, the estate with its name, the runtime identity's public key, the
   fingerprint of the certificate it presented on this connection, the principal with its name and kind, the
   profiles, and the id, time and record format of the device record it will write, with an HMAC-SHA256 under
   the runtime's key over the hello and all of it. A runtime that supports those rules replies with `presenceAttestation: true` when the client announced it
   and the record format is at least 2. A runtime from 0.9.5 on offers `presenceRecord` only when the hello sets both capability
   flags and the principal and format allow a presence device. Clients from 0.9.0 through 0.9.4 receive a request-only
   exchange even when their hello asks for a presence device. None of it reaches anyone who has not proved the code. A
   hello uses none of the code's attempts; at most four exchanges of a code are open at once, and a further
   hello closes the oldest.
5. The device verifies that MAC and that the certificate named is the one its own handshake showed; only
   then does it make its key, in the strongest custody of its machine unless told otherwise, held under the
   record's id. It builds the device record exactly as the runtime will write it (the principal, its name and
   platform, its custody and presence, its public key, the profiles), signs the record's content hash with
   the new key, and sends `POST /v1/pairing/confirm` with its key, its descriptive identity and that signature,
   with an HMAC-SHA256 under the device's key over the challenge, the challenge's MAC and its own fields. When the challenge names a presence record and the client has a presence store, it makes that key and signs its own
   device record, prompting the owner once. It adds `presenceDevice` and `presenceSignature` to the confirmation. With
   `presenceAttestation: true` in the challenge, an Android client generates the key against the decoded runtime nonce
   and sends `presence: required` and `androidAttestation`, the leaf-first array of base64url DER certificates on the
   presence device. Its signed device body also contains `presenceVerification: android-key-attestation`. An iOS client
   sends `presence: declared` and omits the certificate array. If the presence key cannot be made or the owner declines
   the prompt, the client removes that key and pairs the request key alone.
6. The runtime refuses a confirmation of an exchange it did not open, of a code that expired, was used, lost its
   issuing device or authority, or has no attempts left meanwhile, and one whose MAC does not match, which ends the exchange and uses one of the
   code's five attempts; the last one closes every exchange of the code still open. It refuses a device name
   with control or formatting characters. It rebuilds the device record
   from its own challenge and the device's fields, verifies the signature with the key presented, writes the
   device record with that signature, the device's own, and then the admission by the administrator, signed
   by the administrator's admitted device; when the admission is refused the device record is removed again.
   The issuer's admission and recorded authority are rechecked under the estate write lock before either record
   is written, so revocation after confirmation validation still refuses both records with `401`. With a presence device, the runtime checks both device signatures and refuses reuse of the request key as the presence
   key. An Android presence claim must pass attestation verification before the runtime writes either device. The runtime
   verifies the path against the pinned Google attestation roots by public key, checks certificate status, matches the leaf
   to the new key and exchange nonce and checks the per-use hardware authorizations, boot state, app identity and patch
   metadata. For that key, the administrator's signed admission pins the exact device record and carries structured
   `androidAttestation` evidence. Ordinary device admission cannot supply the evidence. An iOS presence device is
   recorded as `declared`. The runtime validates both devices and their admissions together before storing them. A refused
   presence device records neither device. The admission identifies the code's issuing device and authority. The code is used up. It answers `PairingCompleted`, the device and
   admission ids and the record's hash, with the presence device's id, admission and hash when one was recorded, and an
   HMAC-SHA256 under the runtime's key over the whole exchange.

   New Android presence keys require signing certificates from the runtime release's Remote allowlist and an attested
   OS security patch no older than 12 calendar months at enrollment. The cutoff is measured from the runtime's UTC
   date, with an attested patch month taken as its first day. The runtime replies with `pairing.attestation-signer`
   for an unapproved signer or for the development signer when the client cannot sign the marker described below.
   It replies with `pairing.attestation-patch` for an older patch and includes the phone's attested patch month.

   A client that can sign a device record carrying the marker sends optional `developmentBuildRecords: true` in its
   hello. When it offers an eligible Android presence exchange, the runtime sends optional `developmentSignerSha256`
   in the challenge. The challenge transcript appends the `development-signer` label and digest when present. For that signer, the
   client includes `developmentBuild: true` in the presence device it signs. The runtime independently verifies
   the signer and records the marker on the device and in its signed `androidAttestation` admission evidence.

7. The device verifies that MAC and keeps the connection: the address, the estate, the runtime identity's
   public key, its device's id and public key, and any presence device's id and public key. A kept connection without a presence device adds one with a new code for the same principal
   (`RuntimeConnections.AddPresenceAsync`). This is a single-device exchange, with the same attestation or declaration
   rules for the presence key. An offer for another runtime identity, estate or principal is refused before key creation. A failure on the device removes the keys it made, and a
   failed or lost final confirmation does not prove that the runtime recorded nothing: it may already hold the
   device and admission. Inspect `devices list` on the runtime and revoke an unwanted admission before pairing again.
   Pairing again replaces this machine's earlier connections to the same
   estate that pin another runtime identity, which the runtime replaced, or that are for the same principal;
   their devices stay admitted until an administrator revokes them.

Each transcript is unambiguous: the scheme and a label (`hello`, `challenge`, `confirm` or `completed`), then
each field as a 4-byte big-endian length and its UTF-8 bytes, a list preceded by its count and an optional field
by a byte saying whether it is present; each later transcript contains the earlier one and its MAC. The presence device's
fields follow a `presence` label at the end of the challenge, confirmation and completion transcripts only when present, so
an exchange of one device keeps the transcript of earlier releases.
A true challenge capability appends a `presence-attestation` label to the challenge transcript. A confirmation
carrying an Android chain appends the `android-attestation` label followed by the certificate arrays for the primary
and secondary device, with an empty array for a device without attestation. The new labels are omitted from exchanges
with clients that do not use this capability. MACs are
compared in constant time, and a hello is tried against every code, so how long a refusal takes says nothing of
which code, if any, came close. Every primitive is a standard one in the platform's implementation: HKDF-SHA256,
HMAC-SHA256, ECDSA P-256 with SHA-256, TLS.

### Threat model

- Someone watching the network sees TLS traffic and the TLS 1.2 handshake's certificates, including their signatures,
  as described above; the pairing messages are encrypted.
- Someone between the device and the runtime who ends TLS with a certificate of their own cannot make the
  runtime's MAC name that certificate without the code, and the device's hello names the certificate the
  device saw, so the runtime finds no code for a hello relayed to it either. The device stops at step 5,
  before it makes a key, and nothing is recorded. A test runs such a relay.
- Whoever only reaches the pairing endpoint learns nothing of a waiting code: no MAC under a code's keys, no
  estate or principal name, and no difference between a code that waits and one that never existed. Whoever
  stands between, ending TLS, obtains one MAC under a key derived from the code, the hello's, and can test
  guesses against it offline: the exchange uses no password-authenticated key exchange, so the secret is long
  enough instead. Each guess succeeds with probability 2^-80, so even odds take some 2^79 guesses, each a
  chain of HMAC-SHA256 computations, beyond reach in a code's ten minutes; and a code once used or expired is
  worth nothing. Online guesses are bounded tighter still, by 50 failed hellos an address a minute and 4,096
  in all.
- Nobody without the code can use up its attempts: a hello that proves no code uses none, and only a
  confirmation of an exchange that a proving hello opened can. An address that floods hellos is refused a
  minute at a time, and enough addresses flooding together make every hello wait a minute: a denial of
  service, as using up a code is, after which the device pairs again. A few mistyped codes from behind a shared
  address refuse no other device there.
- Whoever learns a code before its device uses it can pair a key of their own in its place, once and within
  ten minutes. The genuine device is then refused as "used already", which names no device, and `vericairn
  devices list` shows the device that did pair; the administrator revokes it. A code is shown only to the
  person pairing.
- Whoever holds a copy of the runtime certificate and its key can end TLS as the runtime, but cannot prove to
  be it: the identity, which never enters TLS, signs a proof only for a paired device that authenticated over
  the local network, only for that connection's own client certificate and only under the current
  certificate, so a proof the holder obtains, over loopback or with a device of their own, verifies on no
  connection of another device. `vericairn runtime rotate --compromised` replaces the certificate and closes
  every open connection, handshakes under way included; from then on the runtime presents and proves only the
  new one. Tests have such a holder relay the runtime's genuine proofs, and ask for proofs as another device,
  and be refused. The certificate's key is in an owner-only file on the runtime's machine, where whoever acts
  as the runtime's user also reaches that user's keys in file custody.
- An identity whose key may have leaked is replaced with `vericairn runtime rotate --identity`, after which
  every paired device refuses the runtime until it pairs again. The identity's custody decides how hard its
  key is to copy, as a device key's custody does.
- A connection's key and certificate serve a day at most and are useless alone, since every request is also
  signed by the device key. The key is in memory on Linux; macOS and Windows hold it in a keychain file or the
  user's key store while it is used, so a crash may leave it on disk there. A device key in an owner-only file
  can be copied, which is why the strongest custody is the default; a lost or copied device is revoked and
  refused at its next request.
- A captured request is accepted once, within five minutes of its signing time, only over a connection whose
  certificate the device's key issued, and only by the runtime it was signed for; no flood makes the runtime
  forget a signature before it is stale, and a copy whose body is held back until then is refused. With a
  nondecreasing runtime clock, requests whose signing time predates the new instance's startup are refused.
  Signing times up to five seconds ahead are accepted, so a restart within that lead can admit a captured request
  again; the startup rule and its clock requirement above describe that bound.
- No certificate makes either side connect anywhere: the local network speaks TLS 1.2 only, so a certificate that
  names an address is refused in clear before the platform's TLS reads it, on every platform, and nothing a
  certificate names is fetched.
- A runtime listens beyond a private network only where the operator allowed it with `--allow-public`.

Clients initially pair over the local network. Later connections can use the paired relay path described above.
The [Remote guide](remote.md) describes client capabilities and qualification.

## Operations

| Method and path | Meaning |
|---|---|
| `GET /v1/health` | The daemon's identity: API and product version, estate, root, profile, record format, start time, process |
| `GET /v1/status` | Status text and canonical status JSON, including the findings of this copy's repository checks. From 0.9.2, when the estate has one, the JSON's `runs` gives each active, paused, budget-limited or blocked run of a flow, and from 0.9.4 each closed run whose goal is not yet accepted or ended, with its goal, pin, `asOf`, steps done, next steps and `stops`, and for a closed run its `closed`, and from 0.9.4 (PROC-18) `due`, each step whose timing gates its start with its due time, named, as the goal read gives it, derived as of the newest record so that the canonical document reads no clock; its `operatorRequests`, and the requests among its attention, are delivered as of that time, and `operatorRequests` adds `withdrawn` when a run's open request is not delivered. The text reads a run now ([stops](operator-guide.md#stops-and-their-surfaces-092)). From 0.9.3, when a goal whose plan says `sponsor-approves` has work orders proposed for it that wait for its sponsor's approval, the JSON's `proposals` gives each with its `goal`, `goalTitle`, `sponsor` (null when an operator approves, for a goal an agent or a service sponsors), `key`, `title`, `id`, `hash` and `by` ([goals](operator-guide.md#17-goals-predicates-and-evaluation)) |
| `POST /v1/status/observations` | Record a person's explicit observation of estate status (`EstateObserveRequest`); ordinary reads and agent claims never advance it. See [a person's last observation](#a-persons-last-observation). |
| `GET /v1/handoff[?maxBytes=<n>]` | Prepare a complete retained package from the records, or refuse missing sources and overflow (`HandoffResponse`). See [hand-over](#hand-over-handoff-01). |
| `POST /v1/resume` | Compare a retained `HandoffPackage` with current records (`ResumeResponse`). This POST is a read: no write-ledger entry, record or work dispatch. See [hand-over](#hand-over-handoff-01). |
| `GET /v1/handoff/desktop`, `POST /v1/handoff/desktop`, `POST /v1/handoff/desktop/open`, `POST /v1/handoff/desktop/remove` | From 0.9.5 (REMOTE-04): list a person's retained tasks with `principal`, or prepare a task at an exact subject revision for the admitted device's own principal. The preparation takes `by`, `requestId`, `subject`, `task`, `reason`, and optional `draft` and `evidence`. Repeating the same identity and content from the same device returns the original preparation. Opening and removal require proof from the same person's admitted device on the serving runtime's local socket. The opening observation identifies the device in `openedByDevice`. See [Desktop tasks](remote.md#desktop-tasks). |
| `GET /v1/progress` | The progress report, from 0.6.0 (`ProgressResponse`: the text `vericairn progress` prints, each record-derived line naming its sources; its canonical JSON, format `vericairn.progress/1`; and whether the check it shows found errors). Record-derived sections agree for the same records; repository-check findings also depend on local files. From 0.7.0, latest local agent claims and worker observations appear separately ([details](#agent-progress-claims-070-additive)). Its recorded sections: where the estate stands (the pin and the record format with the records that set them, and status's check); the work orders by the state status derives; each published release and what it contained, the release notes' derivation over the records after the publication before it up to its own, omitting superseded results and counting a current result as accepted work when a current acceptance pins its exact hash or its work order's current revision and hash (including another principal's results without accepting those result records; an earlier work-order revision's acceptance does not count); what comes next by release, which until goals plan releases is each release work order not yet accepted (a work order whose key begins with `REL-`) and the work orders it carries: from 0.9.4 (FIX-149) the current work orders placed in it (a work order whose `placement` names it as its release carrier, never the carrier itself), or, for a carrier in which none is placed, the work orders among its inputs, as before; the next eligible work, the planned work orders that nothing holds ([record-format-v2.md](record-format-v2.md#what-holds-a-work-order)); and what waits on the operator: the asks put to an operator and awaiting an answer, with their recommendations, and the acceptances only an operator gives (milestone work orders submitted, results awaiting review toward milestones not accepted, release candidates without an operator's acceptance of their exact hash, and goals ready for an operator's acceptance) From 0.9.4 (OPS-22) the JSON's `operator.possibleTodos` appears only when an optional request is open, and the text then ends with Possible todos. |
| `GET /v1/validate`, `GET /v1/check` | Findings of validation, and of validation plus the repository checks. `record.subject-stale` and `acceptance.unresolved` apply only while the referring record is current; superseded judgments retain historical integrity validation but no longer need reconsideration. A stale replacement is still flagged. |
| `GET /v1/records/{id}` | A record with its path, hash, whether it is current, and the whole envelope |
| `GET /v1/records?type=<type>` | The current records of one type, oldest first, each with its envelope; empty for a type with none |
| `POST /v1/records/prepare` | Prepare a record the requesting device will sign with its own key (`NewRecordRequest`, the device's own principal, no `at` or `id`); answers `RecordPrepareResponse` and writes nothing. |
| `POST /v1/records/signed` | Write a prepared record with the requesting device's signature (`SignedRecordRequest`), verified against that admitted device; nothing on the runtime's machine signs it. From 0.9.0 its `device` may name the signing device instead: another device of the requesting device's principal, admitted now, whose every signature needs its owner's presence (a phone's presence device). See [records signed with presence](#records-signed-with-presence-remote-11). |
| `POST /v1/records` | Author a record (`NewRecordRequest`): signed with the author's admitted device held on the runtime's machine. When none is held and the estate's policy leaves signatures optional (the default), unsigned authoring is available only where the record type permits it. Admissions from format 2 and the format-3 policy, duty and generated-declaration actions retain their mandatory signature rules. The proposed estate is validated before publication; refusal publishes no invalid record. From 0.9.4 the record write refuses a decision whose `answers` names a standing agent's ask, or the runtime's renewal, period-cap or failure-pause ask about a standing agent, when its author raised the standing agent's ask or is an agent tied to the standing agent, whatever `decidedBy` names (`standing.own-output`; `standing.output-now` when only records written after the decision tie the agent, so that a later roster or assignment write is never refused for a decision already recorded, which answers nothing from then on). An agent is tied when any assignment of the standing agent's work has named it as contributor, or any revision of its role has named it, read from the records whatever their dates; the principal whose goal step wrote a runtime ask is not refused for being its author. It refuses a possibility revision that adopts the possibility when its author wrote the possibility, whoever raised it (`standing.own-output`; `standing.output-now` for a possibility carrying only fields earlier releases wrote, whose adoptions already in an estate keep their reading). |
| `GET /v1/decisions`, `GET /v1/decisions/{id}` | Current decisions; one decision by the id of any revision |
| `GET /v1/decisions/basis[?base=<commit>]` | From 0.9.0 (REMOTE-11): the estate's current basis for an answer (`DecisionBasisResponse`): the repository's head commit, the base (the full local commit given, or the head), and every design document changed since the base, committed, staged, unstaged or untracked, with its current content hash; or an `unavailable` problem when the runtime has no repository source, the base is not a full local commit, or a design file is conflicted, deleted or unreadable. It reads the repository only and writes nothing; any admitted device may read it. `POST /v1/decisions/new` takes an empty `baseCommit` as this head. |
| `GET /v1/work/{key}/brief`, `GET /v1/work/{key}` | The brief of a work order; what an observer sees |
| `POST /v1/work/assign`, `attempt`, `result`, `amend` | Delegate, start, submit, request an amendment From 0.9.4 (ID-11) an attempt on an assignment that does not hold its step, and a progress claim or result on an attempt of one, is refused whatever time it states (`refused`, naming the assignment that holds the step). Only a person's act moves a step to another principal; an assignment an agent or a service would record of a held step is refused. An assignment that does not hold its step and has no acceptance has the state `displaced` in status. |
| `POST /v1/work/progress` | Publish the contributor's latest claim on its own attempt (`WorkProgressRequest` / `WorkProgressResponse`); active notes stay local and a completed phase is recorded once. See [agent progress claims](#agent-progress-claims-070-additive). |
| `POST /v1/work/takeover` | Hand a step an agent holds over to a person, from 0.6.0 (`TakeoverRequest`: the agent's assignment, by, and optionally the person who takes it over, the recording principal when omitted, and a note). Refused, before anything is recorded, unless the assignment is an agent's and still holds its work order, which is neither accepted nor retired, the person is a person, and the recording principal is a person too: the one taking the step over, the sponsor of a goal the step belongs to, or an operator; an agent never records a hand-over, whatever scope it holds, and the records refuse one it writes by any route (`assignment.handover`). The hand-over is a record: a new assignment of the work order to the person, carrying the agent's brief with the agent's assignment among its sources, which holds the step from then on. Every run of the agent's assignment still in flight is asked to stop, as `POST /v1/runs/{id}/stop` asks it. A new run on the old assignment is refused before intent, whether named explicitly or supplied by routing; nothing is recorded or charged. Returns a `TakeoverResponse` (message, ok, the assignment written, each stop's `RunStopResponse`, problem) |
| `GET /v1/devices`, `POST /v1/devices`, `POST /v1/devices/admit`, `POST /v1/devices/revoke`, `POST /v1/devices/rename`, `POST /v1/devices/rotate`, `POST /v1/devices/recovery` | Devices and admission; a device is created, renamed and rotated on the machine that holds its key, and the operator's recovery device is made there and its key written once for offline keeping. Admit and revoke accept the recovery key's path and passphrase. From 0.6.0 each `DeviceRow` gives the device's permitted `profiles`; a device on another machine is recorded by pairing. From 0.9.2, in an estate that has adopted history checkpoints, a revocation and a rotation are stored after their closing, which the outcome's `checkpoint` names with trigger `closing`, and are refused when it cannot be written. From 0.9.5, `DeviceRow` includes `developmentBuild: true` for a verified Android presence enrollment from a Remote app signed with the approved development signing key. For earlier verified enrollments the runtime can derive the value from the signed admission evidence while the original attested key remains current. Other rows omit the member. `POST /v1/devices` accepts optional `purpose: "run"` for an agent's run device in a format-3 estate. Run devices use the embedded or local-socket connectivity profile. Device admission remains a separate operation. |
| `GET /v1/devices/{id}/revocation-reach` | From 0.9.5 (ID-17), the serving daemon's observations of a device's revocations. See [Revocation reach](#revocation-reach-095). |
| `GET /v1/releases`, `POST /v1/estate/upgrade` | Release records; plan (`check`) or apply an upgrade to a published release (applying is refused over the local network). From 0.9.2, in an estate that has adopted history checkpoints, an applied upgrade writes one with trigger `upgrade` with its migration and names it, or why none was, in `checkpoint` |
| `POST /v1/history/checkpoints` | From 0.9.2 (OPS-07): write a history checkpoint now, trigger `manual`, in an estate that has adopted them, or with `adopt` the estate's adoption checkpoint, anchoring the unsigned records that count (`HistoryCheckpointRequest`: by, adopt, check, expectPlan; `HistoryCheckpointResponse`). With `check` it signs and writes nothing and lists what it would witness and anchor, the commits that added those records and their dates, records signed by revoked devices, records that read otherwise at their own time (`authorityChanges`, advisory: `planHash` does not cover it, and adoption computes it again), record files deleted in history and record files no commit holds, with the `planHash` of the anchored set, which an adoption that anchors anything names in `expectPlan`. Adoption is refused for any principal but the root operator or a person holding `administer`, over the local network, and while the machine's memory holds a checkpoint the copy no longer holds; a refusal is a `Problem` with status 409. See [history checkpoints](operator-guide.md#history-checkpoints-092) From 0.9.4 (ID-14), `HistoryCheckpointResponse` adds `byRemovedRoles`, for adoption: the records by a person whose principal record no longer gives a role it gave at the record's time, each a `HistoryRecordItem` whose `note` names the roles removed since. It is advisory, as `authorityChanges` is, and `planHash` does not cover it. An older client ignores the member. |
| `POST /v1/estate/first-authority` | From 0.9.3 (CODE-72): list the self-admissions that could be the estate's first authority, or name one of the root operator's own devices in the manifest's `firstAuthority` (`FirstAuthorityRequest`: by, device, admission, check, expectPlan; `FirstAuthorityResponse`). Without device or admission it lists every candidate with its evidence (`FirstAuthorityCandidate`: the admission, its device's name, platform, custody, presence and principal, whether it is nameable and why not, whether the manifest names it and the estate reads it, and, judged as the first authority, whether history checkpoints witnessed it first, whether its device stands revoked, how many devices it admits and how many records its device signed, and whether its signature verifies, with the finding when it does not) and writes nothing. With one and `check` it gives the `change` and its `planHash`, which binds the manifest's bytes and everything the response shows; without `check`, it writes only `firstAuthority`, refused unless `by` is the root operator and `expectPlan` that hash, and returns in `remaining` the errors about the root of trust, such as the `signature.self-admission` of each other self-admission whose signature verifies, which it never removes, and every error on the admission named; a forged self-admission, whose signature does not verify, reads `signature.invalid`, which `vericairn estate check` reports and `remaining` does not list. Refused, as a `Problem` with status 409, while the manifest does not parse without findings, for a device that is no candidate or a self-admission whose signature does not verify, where the first authority already works, where the copy reads unsettled and where history checkpoints witness a candidate first. Machine-local: refused for every device-signed request and over the local network. See [the command](cli.md#vericairn-estate-first-authority-093) |
| `GET /v1/documents` | The declared living documents (`DocumentRow`: path, repository, declaration, title, state current, due or unavailable, level, reasons, latest clearance, unavailable contributions, notes) |
| `GET /v1/companions` | In 0.8.0: installed readable coverage, generator contracts, exact record and manifest snapshots, and current declared destinations (`CompanionsResponse`). Possible destinations are not adoption. |
| `GET /v1/companions/render` | Render one permitted explicit revision or collection snapshot (`CompanionRequest` query; `CompanionResponse`). The runtime resolves device and source access before generating. |
| `GET /v1/companions/sources` | Inspect the identical permitted source selection without generating (`CompanionRequest` query; `CompanionResponse` with no text or rendition hash). |
| `GET /v1/companions/compare` | Compare fresh generated bytes and complete membership for a declaration (`CompanionCompareRequest` query; `CompanionComparison`). Writes no output, pin, journal or clearance. |
| `POST /v1/documents/{id}/reviews` | Review a living document by its declaration (`DocumentReviewRequest`: by, outcome, summary, findings, commit, and from 0.6.0 independence). The runtime reads the content, records its hash, the covered paths' identity and the triggers the review answers, records the reviewer's independence and runs the declared checks; a failed check, or the declaration's `clearedBy`, refuses a clearance. An estate file's revisions decide its reviewer's independence, and a stated one that differs is refused; for a document of another repository the runtime records the one stated, or without one `self` for a principal with the builder role and otherwise its judgement from the estate's records ([record-format-v2.md](record-format-v2.md#living-documents-due)). Returns a `WriteOutcome`. |
| `GET /v1/goals`, `GET /v1/goals/{id}` | The current goals (`GoalRow`: id, hash, title, status, sponsor and the sponsor's name), and one goal by the id of any of its revisions (`GoalResponse`: the text `vericairn goal show` prints and its canonical JSON (living-document predicates also depend on the content and contributions available here): the goal's record and revision, its sponsor, its status, `proposed` before any status and `achieved` once accepted, the budget its activation grants unit by unit, each condition's verdict, `met`, `not-met` or `unknown`, with its reason and the records it read, beside the current evaluation's verdict, the evaluation, the steps, who accepts it, whether it is ready for acceptance and what stands in the way, and its acceptance; from 0.9.2, for a run of a flow, `flow`: its exact pin and chain, whether it resolves here, its work order, configuration with each value's source, `until`, whether it is complete, the next step instances, and each step instance (`key`, `instance`) with its state, `done`, `next`, `blocked`, `stale`, `in-review`, `stopped` or `off`, and from 0.9.4 `unsettled` in a closed run, its reasons, principal, assignment, result, review, outputs, its items each with its state (`satisfied`, `missing`, `unproven`, `unverified`, `in-review`, `stale` or `off`), reasons, hash, producing record, producer, review and evidence, and its inputs as now and as pinned, derived from the records alone ([API compatibility](api-compatibility-0.9.2.md)); from PROC-06, the run's `stops`, each with its kind, the step, who it waits on, why, its delivery, the record that delivers it and, for a reserved step that is next, its `command`, and each step instance's `stop` and `command`); from 0.9.4, the status `closed` once its run is closed, and for a closed run the flow's `closed`: the closing goal-status's `record`, `by`, `byName`, `at`, `note` and `unsettled`, each named step's `key`, `instance`, `reason` and its `state` now; from 0.9.3, when its plan says `sponsor-approves`, `proposed`: each work order proposed for it that waits for its sponsor's approval, with its `key`, `id`, `hash`, `title`, `by`, `byName` and the `approve` command). An id that names no goal is answered 404 |
| `GET /v1/asks`, `GET /v1/asks?to=<principal>` | What waits on a principal, or on every principal, from 0.6.0 (`AsksResponse`: the text `vericairn ask` prints and its canonical JSON, format `vericairn.asks/1`, the same on every machine for the same records). For each principal with an ask still open or notified: its waiting asks oldest first, at most three in one delivery (`delivered`, each with its position, its recommendation first, the question, the consequence of leaving it unanswered, its options, its goal and its subject) and the rest waiting in order behind them (`queued`, by id and position). An answered or withdrawn ask waits on no one. Reading it answers nothing: an ask is answered by a decision of the principal it is put to that names it in its `answers`, and no MCP tool records one |
| `GET /v1/goals/{id}/next` | A goal's steps routed from the runtime's machine, from 0.6.0 (`NextResponse`: the text `vericairn goal next` prints and its canonical JSON, format `vericairn.next/1`): the goal's ledger and why a new run of it would be fenced; each step of its work with the state status derives, what holds each planned one, and for each eligible one its route, the principal its role's roster reaches or why none is available ([record-format-v2.md](record-format-v2.md#routing-a-goals-steps)), with every candidate and why it is or is not available, whether the goal's budget allows the step now, and for an agent the custody guard on the runtime's machine; the step that comes next, the first eligible one whose route acts; and the goal's asks. From 0.9.2, for a run of a flow, `flow` gives its position and `steps` are its step instances (`key`, `instance`, `kind`, `status` with the derived state, `role`, `reasons`), each ready work or review step with its route by the step's role from that step's own assignments and asks; `next` names a step instance as `key` or `key[instance]`. From PROC-06 a reserved step that is next has the route `request`, `requested` or `closed`, a route to a person three of the run's stops already reach is `queued`, and a route names its operator request in `request`. It reads that machine's launchers and keys, so it is a view of that machine's ability to carry the work. Reading it records and starts nothing; an id that names no goal is answered 404 |
| `GET /v1/goals/{id}/due` | From 0.9.4: answers `GoalDueResponse {text, json}`: a standing agent's occurrences as of `asOf`, an optional UTC time, or the runtime's clock, in format `vericairn.due/1`: `goal`, `asOf`, `state` (`active`, `paused`, `lapsed`, `held`, `unavailable`, `stopped`, or the goal's status), `reason`, `flow` (`id`, `version`, `hash`, `step`, `role`), `until`, `runsOn`, `next`, `counts`, `period` (`unit`, `every`, `start`, `end`, `currency`, `caps`, `spent`, `reached`), `concurrency`, `failures`, `standing: true`, `triggers` (each `key`, `kind`, `revision`, `next`) and `occurrences` (each `key`, `trigger`, `kind`, `revision`, `item`, `dueAt`, `state`, `reason`, `assignment`, `run`, `result`, `records`). A goal that is not a standing agent answers `standing: false` with `problem`; an unknown goal is 404. It records nothing. The SDK's `GoalDue(goal, asOf)` and `GoalDueAsync`. From 0.9.4, while the goal's own record is left unread by a duplicate identifier, the route answers 200 with the problem form (`standing: false`, `problem` saying the state and counts are not established and naming `record.duplicate-id`), where it answered 404. |
| `POST /v1/standing/outputs` | From 0.9.4: records one output of a standing agent's occurrence: `{by, assignment, kind, body}`, `kind` `possibility`, `ask` or `publication`. `by` is the contributor of the assignment carrying the occurrence; the runtime adds `raisedBy` (the goal, the occurrence, the assignment and the contributor's run in flight), a possibility's open disposition and an ask's goal and state, and refuses a body field outside the kind's own. Returns the `WriteOutcome` of the possibility, ask or operator request. |
| `POST /v1/goals/{id}/step` | Take an active goal's next step, one at a time, from 0.6.0 (`GoalStepRequest`: by, and for an agent's step the repository, the launcher's settings, wallMinutes, branch and base): the first eligible step whose route acts, as `GET /v1/goals/{id}/next` routes it from the runtime's machine. Refused over the local network because it runs the worker on this machine; on loopback `by` must be the signing device's principal. A step is taken by an operator, by the goal's sponsor when the sponsor is a person, or by a principal holding `local-engineering`, which is how the builder dispatches agents under the operator's authority; anyone else is refused before anything is recorded. An agent's step goes on with the assignment that holds it, or, when none does, routing signs an assignment to the agent, marked `routedWith: run`, and stores it only with the run's intent, after the worker's whole preflight, the two judged together, their content checks included, before either is stored, under a journal on the runtime's machine; an assignment whose run's intent was not stored holds nothing of its step, and `GET /v1/reconcile` reports such a batch as `batch.incomplete` until the step is held again or is no longer planned: a refusal of that preflight (no repository or an unknown one, a cap under one wall minute, a setting the launcher does not take, the custody guard when any person's key can sign on the machine without its owner's presence, even with a custody exception, the goal's budget, the launcher's verification, the workspace's preparation) records nothing, the assignment included. A harness that cannot start after the intent is recorded leaves the assignment and the run, recorded as a known failure that spent nothing. A person's step, or a reserved one routed to a person who holds it, is assigned to that person and asked of them, the assignment (marked `routedWith: ask`) and the ask naming it stored the same way; a step no principal is available for is asked of who decides for the goal and assigned to no one. Every routed brief prohibits the reserved actions unless a grant in force covers one, and names the grant that lets its principal carry a reserved step. Every ask states its recommendation and the consequence of leaving it unanswered, and its subject is the work order. With every eligible step held it records nothing and says what holds each. It activates, funds, accepts and answers nothing. Returns a `GoalStepResponse` (goal, outcome `run`, `ask` or `none`, message, ok, the step's key, its route, the principal reached, the assignment and the ask written, the `RunResponse`, problem). From 0.9.2, a run of a flow moves one step of its flow: the first work or review step, in the flow's order, whose route acts by the step's role; its assignment names the step (`step`: key, instance and the inputs its brief pins by hash), `step` in the response is the step instance, a reserved step and the other kinds of step are never dispatched, a step with no available principal is reported rather than asked, and a run whose flow does not resolve on the runtime's machine is refused before anything is recorded. From PROC-06 a reserved step that is next is put to the operator as an operator request carrying its exact command, computed then from the records, with outcome `request` and `request` naming the record; nothing is dispatched, and the request grants nothing From 0.9.4 `GoalActionRequest` adds optional `stopRuns`: with a pause, each run of the goal in flight is asked to stop, and a standing agent's stop always asks them and retires its work order; the response's `notices` report each stop and the retirement. `GoalStepRequest` adds optional `occurrence`, the key of a standing agent's occurrence to carry or `request`, and `now`, the UTC time its triggers are evaluated at, never later than the runtime's clock. For a standing agent the step's `step` in the response is the occurrence's key; a deferral by a period cap answers `outcome: ask` with route `attention` once in the period. From 0.9.4 (PROC-19) a run's decision step whose rule decides it, or whose missed deadline takes its default, routes as `rule`: the step records that decision as an observation of kind `flow-decision`, signed by the acting principal, and answers with the outcome `decided` and the record in `GoalStepResponse.decision`; it dispatches nothing. Under a rule then the role, a round in which no rule held routes as `rule` too: the step records that (the rule `none`, no path) with the same outcome, and the next call routes the step to its role. From 0.9.4 (GOAL-11) a route's `candidates` carry `awayUntil` for an away person and `session` for an agent reached through a live session, and a route through a session carries `session`. `POST /v1/goals/{id}/step` answers outcome `session` when it gave the step to a live session (its assignment has `routedWith: session`). `TakeoverRequest` adds `basis`, the lapse ask the hand-over answers, required when `contributor` is not a person; `contributor` may then be any principal the roster names for the step's role. The basis must be the presence sweep's standing lapse ask about the assignment taken over (signed by that assignment's author, open, neither withdrawn nor answered), and the lapse must still stand: a renewed session keeps its step. From 0.9.4 (FIX-159) the step, and the changes routes, answer `refused` while the estate reports an error, naming the finding. |
| `POST /v1/goals/{id}/step/check` | Preview the next step of a flow run, including its possible assignment's permitted paths. Returns `GoalStepResponse`. |
| `POST /v1/goals` | Propose a goal, or a revision of one (`GoalProposeRequest`: by, the goal record's `body`, `supersedes` naming the current revision): a proposal authorizes and funds nothing, and a revision starts again from `proposed`. Anyone may propose a new goal; a revision is refused, before anything is written, unless its author is the sponsor of the revision it supersedes, a person, or an operator when an agent sponsors that goal (decision 01M50A8KHJT1MSSS84KZKHKRHB); anyone else proposes the change as an ask to the sponsor. Returns a `WriteOutcome` |
| `POST /v1/goals/check` | Preview a goal proposal's exposure and reachable draft steps. See [Goal proposal exposure preview](#goal-proposal-exposure-preview-095). |
| `POST /v1/goals/{id}/activate`, `pause`, `resume`, `stop` | A goal's lifecycle (`GoalActionRequest`: by, an optional note): activate a proposed goal, or resume a paused, budget-limited or blocked one, which grants its budget; pause an active goal; stop a goal that has not ended, which records it abandoned. Activation and resumption are by who decides for the goal: its sponsor, a person holding the operator role or a grant of `spending`, or an operator when an agent sponsors it. Pausing and stopping are also available to the sponsor when the sponsor is an agent; an agent never activates a goal. Each is refused out of order, and after the goal ended or was achieved; from 0.9.4, once its run was closed, only stopping is accepted. Returns a `WriteOutcome` |
| `POST /v1/goals/{id}/evaluate` | Record the evaluation of a goal's current revision (`GoalEvaluateRequest`: by, summary, `verdicts`, each a `GoalVerdict` of the condition's position from 1, the verdict `met`, `not-yet` or `impossible`, the reason and the ids of the records read). The runtime gives each record predicate its own verdict with the records it read and refuses an evaluator's verdict that contradicts it, except `impossible` for one it does not find met; each evidence statement needs the evaluator's verdict, and one found met names the records read. Refused for a principal that authored one of the goal's steps. Returns a `WriteOutcome` |
| `POST /v1/goals/{id}/accept` | Accept a goal's current revision, relying on its current evaluation (`GoalAcceptRequest`: by, statement). Refused, with every reason at once and before anything is written, unless the principal is the one who accepts it (decision 01M507XV4VBFYWMRN8WCXMXHX4: its sponsor when the sponsor is a person, or the principal the sponsor delegated an ordinary goal's acceptance to while it holds the `accept-work` scope; an operator, only an operator, when an agent sponsors it), the goal was activated and has not ended, its current evaluation finds every condition met and is not the principal's, the principal authored none of its steps, and every record predicate holds now. From 0.9.4 the request may add `reason` and `stepReasons` (each a `GoalStepReason`: `step`, as a key or `key[instance]`, and `reason`): the acceptance then also closes the goal's run as `POST /v1/goals/{id}/close` does, refused with every reason of either at once, and the goal-status of `closed` and the acceptance are judged together and stored as one batch. Returns a `WriteOutcome`, its record the acceptance |
| `POST /v1/goals/{id}/close` | From 0.9.4: close a goal's run that will never complete (`GoalCloseRequest`: by, `reason` for every unsettled step that `stepReasons` gives none, and `stepReasons`, each a `GoalStepReason` of the step, as a key or `key[instance]`, and its reason). Records a signed goal-status of `closed` whose `unsettled` names each step instance neither done nor off, with its reason. Refused, with every reason at once and before anything is written, unless the principal is who decides for the goal and a person (its sponsor when a person, an operator when an agent or a service sponsors it; an agent is always refused), the goal is a run whose flow resolves on the runtime's machine, it was activated, has not ended and was not closed before, the run has an unsettled step, every unsettled step has a reason, and each step reason names one of them once. The run then reads closed in the goal reads, status and progress, each named step `unsettled`, never `done`; the goal is neither accepted nor abandoned, and may still be accepted, or stopped, but not resumed. An achieved goal's run may be closed too, to record why it did not complete. Returns a `WriteOutcome` |
| `POST /v1/goals/{id}/decide` | From 0.9.4: record the decision of a run's decision step (`GoalDecideRequest`: by, `step` as its key, `paths`, `reasons` and `evidence`, each a record id or `type:id`). The principal holding the step's current assignment, the person or the agent its role reached through goal step, records an attempt, unless it has one open on the assignment, and a completed result whose `decision` names the paths, the reasons and the evidence pinned at its current hash, signed by its own device and stored together; under a rule then the role, a round whose kind is not on record yet gets, first in the same batch, the `flow-decision` observation recording that no rule held. Refused, with every reason at once and before anything is written, unless the goal is an active run whose flow resolves on the runtime's machine, the step is a decision step whose role decides its transition in the run's configuration and waits on its decider (not decided by its rule, nor already decided in the round), the principal holds the step's current assignment for the round, a decision only a person makes is a person's, the paths are declared and several are taken only where the flow allows and none of them goes back, ends the run or hands it to another flow, no path would turn off a step an estate policy requires or a required reserved step (`flow.decision-protected`, naming the step), the reasons are not blank and each evidence record exists. It dispatches nothing and performs nothing reserved. Returns a `WriteOutcome`, its record the result |
| `GET /v1/providers` | The provider and adapter implementations available to the runtime on its machine (`ProviderRow`: provider, kind release or source, and from 0.6.0 launcher or workspace, implementation, contract, status, operations, limitations, declared settings with defaults, the destination setting, the served locations). Being available selects nothing. |
| `GET /v1/launchers` | The registered coding-agent launchers, providers of `vericairn.launcher.agent/1`, as `ProviderRow`s of kind launcher. Registration is not dispatch admission: RUN-01 requires explicit configuration and a complete inventory; generic dispatch is refused. |
| `POST /v1/harness-qualifications` | Qualify an exact native harness using local probes (`HarnessQualifyRequest`: launcher, by, optional settings); returns `WriteOutcome`. Machine-local: paired local-network devices are refused before probes or writes. Only a human operator or human with an explicit `qualify` grant may author it. See [harness qualification](#harness-qualification-run-03). From 0.9.4 (CODE-82), a qualification in a format-3 estate also records `reach`, the outcome of a marker file and a loopback test host read by a probe in the harness's place. The request and response are unchanged. |
| `POST /v1/runs` | Start a coding agent's run on an assignment (`RunStartRequest`: assignment, launcher, agent, by, repository, and optionally goal, branch, base, wallMinutes and the launcher's settings), the worker contract `vericairn.worker/1` ([software.md](software.md#coding-agents-the-worker-and-its-launchers)). Refused over the local network, and, before anything is recorded, when the agent is not the assignment's contributor or has no admitted device whose key the runtime's machine holds, when the recording principal is neither the operator, nor holds `local-engineering`, nor is the sponsor of the goal the run is charged to when the sponsor is a person (from 0.6.0), when the work belongs to no active goal or the goal's budget does not allow the run, when the custody guard cannot establish that every person's key available to the worker is safe from unattended signing (the refusal names the cause), even with a custody exception. The guard runs before workspace preparation, at intent and immediately before launch. A custody refusal at the last check records a `canceled` run that is neither in flight nor charged. The request is also refused when the launcher cannot run (Codex's goals feature is verified first), or when the workspace cannot be prepared. Otherwise the workspace is prepared, the intent recorded with the run's cap, and the harness launched; the response returns once it started, and the runtime observes and settles the run. From 0.9.1, a workspace setup command configured on the runtime's machine for the launcher or the repository runs in the workspace before the intent: its failure or timeout refuses with its status, exit code and duration and nothing recorded, a new link or a change outside the assignment's permitted changes after it refuses naming the path, and its success adds its status, exit code and duration, never its command or output, to the intent's evidence. From 0.9.2 it runs with the environment a harness receives, without credential or loader variables, plus only the variables its configuration names. Returns a `RunResponse` (run, status, message, ok, the operation revision, the cap, the workspace, problem). From 0.6.0 |
| `POST /v1/runs/prepare` | From 0.9.1: prepare a run's workspace alone, so that a person can install dependencies there before the agent starts (`RunStartRequest`, as for `POST /v1/runs`). Refused over the local network, and with every refusal `POST /v1/runs` makes before anything is recorded, except that the launcher's feature probes do not run. Otherwise the workspace is prepared and registered on the runtime's machine with the brief exported, and a checkpoint of it kept there, outside the workspace; no setup command, record or dispatch. Returns a `RunResponse` with status `prepared` and the workspace's location in `workspace`. A later `POST /v1/runs` of the same assignment and branch takes the workspace up and, before its intent, refuses naming the path when something there changed outside the assignment's permitted changes or a new link appeared since; see [software.md](software.md#coding-agents-the-worker-and-its-launchers) and [API compatibility for 0.9.1](api-compatibility-0.9.1.md). |
| `GET /v1/runs` | The agent runs (`RunsResponse`): each run (`RunRow`: run, identity, launcher, agent, assignment, goal, workspace, status, cap, usage once settled, what it is charged, a stop's facts, its last heartbeat here, whether a worker here observes it now, whether its launcher is generic, optional event-stream `liveness` and settled workspace `scope`), and the ledger of every goal with a run or active now (`LedgerRow`: each charged unit's budget, spend and remainder, the runs in flight, the concurrency, the attempts per step, and why a new run would be fenced). From 0.6.0 |
| `POST /v1/runs/{id}/stop` | Ask a run to stop (`RunStopRequest`: by, reason, graceSeconds) and report what was observed (`RunStopResponse`: run, state, message, ok, stop): the request, its transmission to the harness, the harness's acknowledgment, an escalation after the grace period and the observed containment are separate facts in `stop`, and `state` is the furthest one observed. A stop that is not observed is reported as `requested`; from 0.9.0, when the run's supervising worker process and its harness's boundary are gone and nothing was observed for longer than its stall limit, the stop also settles the run as exited without observation (`known-failure`), and `message` says so. On every profile, refused unless `by` is an operator, decides for the run's goal (its sponsor, or an operator for a goal an agent sponsors) or started the run. The main observation wait is capped at 30 seconds, whatever grace the request names, with a bounded settlement wait after exit; the response reports what is observed so far, and clients poll for later facts. From 0.6.0 |
| `POST /v1/runs/reconcile` | Preview or reconcile the exact batch of settled but still-open reading runs. See [Run exposure views](#run-exposure-views-095). |
| `POST /v1/runs/{id}/settle` | Retry an exited run's unrecorded settlement from its retained local observation (`RunSettleRequest`: by, and from 0.9.0 optionally recordsChecked, which confirms no branch or copy of the estate holds a settlement and is required when the observation is already marked settled while the records hold none; see [API compatibility for 0.9.0](api-compatibility-0.9.0.md)), using the same authority as stopping it. Returns `RunSettleResponse` (run, status, message, ok, operation, problem). Charges observed usage and releases the branch on success; refuses in-flight or already settled runs, reports `no-observation` on a machine that did not supervise the run, and reports a missing, unreadable or inconsistent observation in its own run directory as unresolved. The runtime also attempts recovery when it starts. From 0.8.4. |
| `POST /v1/runs/drill` | From 0.9.4 (OPS-21), the timed stop drill (`StopDrillRequest`; `StopDrillResponse`). The runtime's worker starts a scratch run that ignores the stop it is sent, asks it to stop as `POST /v1/runs/{id}/stop` does with the request's `graceSeconds` (the worker's default when null, 0 to 3600), and records the milliseconds from the stop to the observed containment and to the scratch run's last write as a `stop-drill` verification of the estate signed by the acting principal's admitted device held on the runtime's machine. `passed` is false when containment did not come within `limitSeconds` (60 when null, 1 to 3600); the drill then escalates the stop itself, and the failed verification is required attention. A refusal answers `ok` false with its `problem` (`refused`, `denied` or `unavailable`) and starts nothing; while the estate reports an error, the refusal names each finding, as a run's admission does. A device's request over the local network is refused: the drill is run over the local socket on the runtime's machine. |
| `POST /v1/presence/prompts` | From 0.9.3: the presence notices of operator actions on this machine after a position, as a long poll of up to 25 seconds (`PresencePromptsRequest`, `PresencePromptsResponse`); local socket only, writes nothing ([presence prompts](#presence-prompts-093)) |
| `GET /v1/observers` | From 0.9.4 (OPS-20): the automated observers declared on the runtime's machine (`ObserversResponse`); see [automated observers](#automated-observers-094) |
| `POST /v1/observers/declare` | From 0.9.4 (OPS-20): declare an observer (`ObserverDeclareRequest`; `ObserversResponse`) |
| `POST /v1/observers/report` | From 0.9.4 (OPS-20): report an observer's run (`ObserverReportRequest`; `ObserversResponse`) |
| `POST /v1/observers/withdraw` | From 0.9.4 (OPS-20): withdraw an observer (`ObserverWithdrawRequest`; `ObserversResponse`) |
| `POST /v1/releases/check` | Read-only submission admission at the exact commit and product hash, from 0.8.3. Returns `ReleaseResponse.check` with all objections and next actions; no presence, intent, signing, retention or dispatch. |
| `POST /v1/releases/submit` | Submit a release as intent before effect, on the runtime's machine (refused over the local network, as observing is, since both use the provider's credentials there): the provider is the request's `provider`, else the one the product record declares (neither is refused; a provider with no implementation on the runtime's machine is refused, never replaced); the settings are the provider's defaults, then the product's declared settings, then the request's `settings` (and `repository`, `ref`, `workflow`, kept from 0.3.1 as settings of those names). The operation record is written, then the build is dispatched; nothing is published. Before any intent, the product's living documents can refuse it ([software.md](software.md#release-providers-and-the-products-release-profile), step 1). Returns a `ReleaseResponse`. |
| `POST /v1/releases/observe` | Observe a release's run, draft and publication through the provider its operation records and record what settled: the operation revision, the candidate release with every artifact classified by the product's profile (or the generic rule), and later the observed publication; or cancel an intent that had no effect. The operation is found by `provider` and `repository` (the destination), by `product` and `version`, or by a destination one current operation alone matches. Returns a `ReleaseResponse`. |
| `POST /v1/estate/export` | Write a verified export to a path on the runtime's machine; no keys or authority travel with it. From 0.6.0 a device-signed export names its device's principal as `by`, which must be an operator or hold the `administer` scope; over the local network it is refused |
| `GET /v1/reconcile`, `GET /v1/recover/inspect` | Reconcile tasks left by diverged copies and, from 0.6.0, `batch.incomplete`: records the runtime began storing together on its machine and stopped storing part-way, naming what was stored and what was not; what this copy holds |
| `GET /v1/objects`, `POST /v1/objects`, `GET /v1/objects/{hash}`, `GET /v1/objects/verify` | Content-addressed objects: list, store bytes (refused over the local network), verified bytes, verify all |
| `POST /v1/shutdown` | Ask the daemon to stop; closing a client never stops it |
| `POST /v1/pairings` | From 0.6.0, issue a pairing code (`PairingIssueRequest`: principal, by, profiles) under an administrator's authority, on the runtime's machine only. Returns `PairingIssued`: the code, the principal and its name, the profiles, the expiry, the attempts, the address and the runtime identity's fingerprint; 409 when the runtime serves no local-network profile or sixteen codes wait, 422 when refused |
| `POST /v1/pairing/hello`, `POST /v1/pairing/confirm` | From 0.6.0, the pairing exchange (`PairingHello`, `PairingChallenge`, `PairingConfirm`, `PairingCompleted`), over the local network only and without a device credential, since the code authenticates it |
| `GET /v1/relay/ticket` | Refresh the paired device's ticket for the relay profile. |
| `GET /v1/runtime/identity?nonce=<nonce>` | From 0.6.0 over the local-network profile and from 0.9.5 (REMOTE-07) over the relay profile. Returns the runtime identity's proof for a paired device's nonce, bound to this connection's runtime and client certificates (`RuntimeIdentityProof`). Returns 404 on other profiles, 409 on a connection whose runtime certificate has since been replaced, and 429 (`unavailable`) when an identity proof limit is reached. |
| `POST /v1/runtime/certificate` | From 0.6.0, replace the runtime certificate now (`CertificateRotateRequest`: compromised, reason, identity), on the runtime's machine only. Returns `CertificateRotated`: the new and the replaced fingerprints, the new expiry, whether open connections were closed and how many, and the new identity's fingerprint when it was replaced; 409 when the daemon serves no TLS profile |
| `POST /v1/runtime/mcp/authorize` | Issue an administrator's approval code for an OAuth MCP token device. Local socket only. |

From 0.9.5, a device authenticates a `GET /v1/relay/ticket` to obtain a fresh ticket for its own admitted identity. A device that understands relay tickets can request one in the pairing hello. The pairing completion authenticates the returned relay URL and first ticket with its existing transcript MAC. Tickets expire in at most 24 hours. Relayed operations require the relay profile and use the same signed requests, principal checks and machine-local refusals as local-network operations.

Pairing, relay tickets, the identity proof, certificate rotation and public MCP authorization require a
running daemon. With no daemon answering, `vericairn devices pair` refuses and `vericairn runtime rotate`
replaces the certificate file for the next start.

### Goal paths, step checks and reviewed interventions

From 0.9.5 (FIX-166), the goal proposal body may provide repository-relative worker patterns in `plan.flow.paths`. The
runtime combines that list with the step's `paths` and explicit `path:` entries in the run's work-order scope. Each supplied
list limits the routed assignment's `brief.permittedChanges`. Proposing or activating a goal refuses with
`flow.permitted-paths` when its agent work step would have no permitted path pattern. For a flow run, `POST /v1/goals/{id}/step/check`
previews the next step and `GoalStepResponse.permittedChanges` carries the patterns for its routed assignment. The preview
signs, records and dispatches nothing. The SDK sends `GoalStepRequest.Check` to this preview route through its existing goal
step methods. An older runtime returns HTTP 404 for the preview route.
A stored run with a path refusal shows it in the goal view's `flow.pathRefusals` and in status's `flowPathRefusals`, which
also supplies the refusal shown in Workbench and Remote.

From 0.9.5 (FIX-179), a standing goal proposal can set `plan.standing.paths` to repository-relative patterns. The occurrence's
assignment brief derives `permittedChanges` using those patterns, the flow step's `paths` and the named work order revision's
explicit `path:` entries, with each source limiting the result. Proposal, activation, resume and dispatch to an agent refuse
with `flow.permitted-paths` when no interpretable pattern fits. Run admission checks held assignments against the step's
current bounds. Path refusals appear in `standing.pathRefusals` in the goal view and the `/next` response, in `pathRefusals`
in the `/due` response, and in `standingAgents[].pathRefusals` in status. The `/next` response can also report a held assignment
that no longer fits.

The step check response can include the draft brief, exposure facts and a basis identifying roster, grants,
source revisions, target head and configuration. Sending the same basis with a step request compares
dependencies before writing or dispatching. The check endpoint signs, records and dispatches nothing.

From 0.9.5 (REMOTE-04), an active goal read returns `activeStatusHash`. A reviewed pause may supply that value as
`expectedActiveStatusHash` and use the exact goal revision's id. A run read returns each run's `operationHash`. A reviewed
stop may supply that value as `expectedOperationHash` and use the exact run id. The runtime refuses when the reviewed basis
changed before the write. `RunRow.operationRevision` identifies the exact operation record. A reviewed containment can
also pin the earlier stop by its reason and tighten its grace.

Remote uses `POST /v1/records/prepare` and `POST /v1/records/signed` for interventions in record format 3. The signed
`goal-status` pause carries the reviewed `activeStatusHash`. A `run-stop-request` pins the exact operation and names the run,
cancellation or containment, and the original request identity. The worker's stop facts are observed separately.
A reviewed intervention requires the person's admitted device with verified per-signature presence. The generic
`POST /v1/records` route refuses `run-stop-request`. The signed-record path refuses a second stop record for the same
author, run, action and request identity.

Desktop handoffs retain the preparing device in `preparedByDevice`. Responses include any observed opening and the subject state when available.

Restore, `recover compare`, `docs notes` and repairing `docs regenerate` do not go through the API. Restore
creates another copy. The other three load this copy (and, for compare, the other copy too) directly
from its files and live store, even while a daemon serves it.

A bound MCP server supplies the `Vericairn-Run-Mcp` header on local-socket requests. The health response
includes `boundRun` with the authenticated run ULID. `mcp.binding` means the binding is invalid or ended, or
the route is unavailable to a bound server. `mcp.record-reach` means a route, record or pin falls outside
the bound brief. `operation.triage-scope` means a requested operation exceeds triage's read-only scope and
dedicated triage-record write.

The local-socket filter passes estate-reach work review, goal proposal, activation and step, and prompt
save, use, copy and preferences to the service's ordinary authorization checks. Brief reach and triage
continue to restrict their respective calls. Harness qualification accepts optional `requireConfinement`,
which refuses for shipped launchers in 0.9.5. Ordinary qualification can retain the per-channel diagnostic
observations.

From 0.8.0, `docs regenerate --compare` uses the companion
comparison route. All four companion operations have synchronous and asynchronous
SDK methods with normal deadlines and cancellation. Only Internal source projections
are supported; requested audience is never authorization. Unsupported scopes and
local-only inspectors return unavailable without source metadata. A retained source
requires its exact commit, and a collection its explicit snapshot. See
[readable companions](readable-companions.md#surface-contract-and-access) for query
fields, currentness, completeness and all surface mappings.

From 0.9.5 (READ-05), `GET /v1/companions/render` includes optional `page` metadata for renditions whose generator reports
page boundaries. `number` is the one-based page and `total` is the number of pages. For a collection page, `items` lists
the permitted record rows rendered on that page in the same order. Each row gives `revision`, `hash`, `recordType` and
`title`. For a single-item page, `items` is an empty array. A sources-only response omits `page`.

## Run exposure views (0.9.5)

`GET /v1/status` adds three members to the status document:

- `agentRuns` gives an open interval's run id, recorded status, goal, assignment, installation id, recorded admission
  exposure summary and audit signals. `?runHistory=true` includes closed intervals. The summaries come from the
  signed records. Default membership uses this runtime's supervision and reconciliation evidence.
- `readingRunsByMachine` groups open reading intervals by `machine` and lists their run ids in `runs`. A null machine
  means unknown. Membership also uses this runtime's local run markers and supervision evidence. Clones may differ.
- `exposureStops` gives the exact `operation` and `request` references, `action`, `code`, `reason` and recorded
  `exposure`. The request pins a format-3 operation intent whose exposure verdict is `stop`. The stop clears after
  the addressed operator records a valid completion of the exact request or a valid terminal operation revision.
  Either change requires verified presence, an authentic signature and a clean origin observed by the serving runtime.
  The same checks govern a revision of the displayed request. Revisions that fail these checks leave the stop visible.
  When duplicate identifiers leave either record line unreadable, the stop keeps the exact original references, sets
  `exposure` to null and reports the conflict in `reason`. The runtime considers a close or terminal revision once it
  can read both lines again.

The remaining record-derived status sections are portable for the same records and repository checks. In full-history
mode the run rows are also record-derived. `statusHash` continues to hash the base record-derived status document.
`StatusResponse.exposureRefusals`, beside `json`, carries up to 20 local observations of refused launches. Each gives
`at`, `goal`, `assignment`, `step`, `code`, `reason` and diagnostic `facts` with sources. These observations do not
record a run.

`GET /v1/runs` carries the same `readingRunsByMachine`, `exposureStops` and `exposureRefusals` on `RunsResponse`.
`RunRow.machine` reads the format-3 agent-run intent's signed `target.machine`, when present. It is an opaque
installation identifier of 32 hexadecimal digits, for display. `LedgerRow.refusals` gives a `code` and `reason` for
each current fence. `fenced` continues to carry the reasons in words.

`GET /v1/goals/{id}/next` adds `json.runCards` when cards exist. It previews steps with a current route to act and
shows the latest recorded run for each linked step. A run card carries its ledger `state`, `machine` and
`openReading`. A terminal state can still have an open exposure interval. A launch preview without a selected
repository and configuration is `unprobed`. Use `goal step --check` for preflight with those inputs.

The `exposure` object in a card gives the verdict, counts by kind (`factCounts`), `factCount` in total, up to four
example facts per kind, hand-offs and labels. Request `?exposureStep=<step-or-run-id>&exposureOffset=<n>` for one
card's complete facts, up to 100 per page. Start at offset zero and follow `nextFactOffset` until it is absent. A
step key selects its actionable preview, or its latest recorded run. A run id selects that exact run.

Use `POST /v1/runs/reconcile` with an optional `by` to preview eligible settlements with their exit
observations, `observedBy` and process `liveness`. The response reports `openRuns`, including runs outside
the eligible batch. Over the runtime's local socket, supply all exact `settlements` from the preview to
reconcile them with one verified presence check. Authenticate as a paired request device to supply those
pins and the same person's verified `presenceDevice`, then sign the returned `prepared` observation on that
device and submit it to POST `/v1/records/signed`. Use an admitted presence device created without pairing
using `vericairn devices create` on the runtime's Mac with the Secure Enclave helper after the runs started
and unlisted by every open unconfined run. SDK callers can preview with `RunReconcileAsync` and sign with
`DeviceSignedRecords.ReconcileRunsWithPresenceAsync`. The paired client can use the same presence device to
sign an individual operation revision with `DeviceSignedRecords.WriteWithPresenceAsync`. On Linux and
Windows, `vericairn devices create` cannot create a presence device. The runtime accepts verified Android
presence signatures through the SDK for both reconciliation paths.

See [Review a hand-off](holds-reads-sends.md#review-a-hand-off) for the complete operation and device requirements.

## Worker run observations

Before a native run, configure model and effort defaults on the runtime's machine with
`vericairn worker configure --launcher codex --model <model> --effort <effort>` (or `claude-code`).
FIX-18 adds `max` to Codex's advertised native efforts for 0.7.2, including API run admission; the harness
validates model/effort support at launch, and an observed nonzero exit is recorded as `known-failure`.
The stock CLI and daemon read that machine's configuration for each run and agent goal step. Missing or
invalid configuration refuses before intent; explicit API run choices cannot replace it. Optional allowlists
narrow choices without widening the qualified inventory. See [explicit execution](#explicit-agent-run-execution-run-01-070)
for the local configuration boundary and the recorded execution snapshot.

The runtime also rereads the machine-local workspace root set by
`vericairn worker configure --workspaces <absolute-directory>`. This CLI setting has no HTTP or MCP route
and applies to every launcher. The default location is unchanged; a configured root places new workspaces
at `<root>/<estate>/<branch-slug>`. Invalid roots refuse before intent. A root changed after intent refuses
dispatch and settles as an uncharged known failure. Workspace paths never enter records. See the
[software guide](software.md#explicit-execution-and-environment-admission-run-01-070) for root validation
and reuse of an existing branch workspace. In 0.7.3, FIX-19 uses independent workspace repositories,
with only their own `.git` added to Codex's writable roots and guarded branch retention after settlement.
The seventh live Codex run committed on macOS; this does not qualify other platforms. Transfer failure
is a local worker warning, without rewriting the settlement. Legacy linked worktrees require explicit cleanup.
Choose a root outside a home holding `.claude`, `.codex`, `.agents` or `.mcp.json`; the root and its ancestors
cannot contain these markers. Codex separately inspects the user's own `~/.agents`, so moving a workspace
does not admit user skills or other customization there. An empty ordinary directory or recognized instruction
files alone are allowed by that native scan; use a worker account without the discovery root for native runs.

Every run's assignment is checked against its work order's current holder before preparation and again
before intent. An assignment displaced by hand-over is refused on `POST /v1/runs` as well as routed goal
steps, without an intent or budget charge. No request or response field changes.

Settlement withdraws the run's still-waiting process attention asks, preserving the questions and
observations and pinning each withdrawal to the exact settlement. Already answered asks stay answered;
closed asks no longer produce stale-subject warnings. `attempt-missing` and `scope-settlement` asks
are created with the settlement and remain open for review at that exact revision and hash. The
settlement, new review asks and withdrawals are validated together and journaled; storage can still
be interrupted. This is withdrawal of obsolete process attention, not an answer or work acceptance.
FIX-12's credential scan still exempts only validated device `body.publicKey` and envelope
`signatures[].signature` values; other fields, signature verification and machine-path checks remain.

A goal's pause or stop changes its recorded lifecycle and prevents new runs; it does not signal runs already in
flight. Use `vericairn worker stop <run> --by <principal>` for each run that must stop, then inspect `worker runs` for
observed containment. In 0.8.3 `limits.deadline` (including `goal propose --deadline`) and `limits.consecutiveFailures`
are stored and validated but not enforced by routing or the worker. The worker enforces its run thresholds and
`stallSeconds`; operators must act on deadlines and consecutive failures themselves. From 0.9.2, `goal next` and `goal step` hold a run of a flow once it reaches `limits.consecutiveFailures`
(PROC-10); a direct `worker run` is not held by it, and `limits.deadline` is still not enforced.

`RunStart` authors the run as its supplied recording caller. Every physical launch needs a new `agent-run` intent and
fresh budget admission. A settled identity cannot reopen, change status or acquire another dispatch timestamp; its
target and cap stay pinned to the intent. Every record newly reserving allowance is checked for budget admission.
From 0.6.1 all previously recorded settlement facts stay unchanged, including usage, scope and containment; the
ledger takes usage from the first settlement. Evidence may only be appended, and missing stop facts or optional
fields may be added only under the existing record and chronology rules, without granting a new status transition.
Before admission the worker refuses linked `.vericairn` metadata and exports files without following links.

Codex and Claude Code receive fresh configuration directories containing only their approved harness login. Codex
uses the canonical workspace path for project trust and verifies the effective MCP list: merged ambient servers or
changed transport settings refuse launch. Claude Code excludes user, project and local setting sources, disables hooks
and enables no plugins, alongside strict MCP configuration. Detected managed settings and known organization logins
refuse launch; remote or undetected managed policy is not qualified and managed accounts are unsupported. A
configuration refusal after intent but before process launch settles as an uncharged known failure. These controls
do not isolate same-user files or keychains. The seven live Codex runs include FIX-19's successful macOS
commit and qualify only the reported path, not other accounts, versions or platforms, or Claude Code live sign-in. See
[software.md](software.md#native-inventory-qualification-run-02-and-run-03) for those observations and
[the configuration limits](software.md#harness-configuration-and-workspace-exports).

A state or dispatch write failure after launch keeps the allowance reserved. The worker retries state writes and
recovers an observed dispatch before recording settlement; an unavailable recovery leaves the intent in flight. An
uncertain response is not proof that no process was created. `ok` means a launch was observed and supervision
established; `status` may still be `not-started` if the dispatch record could not be persisted. The response explains
this case.

New intents state `target.capMode: "soft"` and record their native controls and thresholds in evidence. The full cap
is reserved, while operational thresholds leave grace plus a heartbeat of wall headroom and ten percent of
token/currency headroom for usage in flight. Native controls can overshoot and unsupported units are explicitly soft;
the ledger's remainder can therefore become negative. Elapsed wall usage and stop grace use a monotonic clock.
Malformed, incomplete or overflowing token usage, including an unfinished turn, leaves the token unit unreported and
charged at its cap.

`GET /v1/runs` adds two optional observations to each `RunRow`:

- `liveness`: `stallSeconds`, `lastEventAt`, optional `attentionAt`, `attention` (ask id) and `stoppedAt`. The worker
  observes stdout events with a monotonic clock. The launcher default is 600 seconds, changed by its `stall-seconds`
  setting (1–86400), then overridden by the current roster's `limits.stallSeconds` and finally the goal's. The goal and roster are read again when the intent pins the limit. One limit of silence raises an attention
  ask; twice the limit stops and contains the run. Events reset silence but never erase attention. An in-flight row
  reads local observations; settlement records them in the operation.

- `scope`: `changed`, `outsideCount`, `outside`
  and optional `problem`. Settlement compares file inventories before launch and after boundary exit against
  repository-relative paths/globs in `brief.permittedChanges`. The inventory reads the physical workspace independently
  of Git configuration and verifies its root identity against the launch baseline. From 0.6.1 it also compares the run
  branch's head and every commit reachable from it but not from the prepared baseline commit against that baseline,
  including merged side branches. All changed paths count, including changes restored in the worktree or a later
  commit. The pinned original object/reference directory is read through isolated Git metadata that loads no
  agent-writable configuration, replacement refs, grafts, attributes or external diff drivers. Renamed, deleted,
  and non-ignored untracked changes count. FIX-26 excludes ignored untracked output before content reads and
  omits the worker's untracked brief files from comparison; tracked files still count even when ignored. A complete committed audit remains
  available for guarded branch retention when the file inventory is incomplete. Missing history, non-regular files
  or references, an unavailable helper or a deadline mark the audit incomplete;
  each inventory and the pattern comparison have a 30-second deadline, with bounded helper cleanup. Outside changes or
  incomplete audit are flagged in the observed summary. At most 1000 outside names are listed; unsafe names are hashed.
  Committed history shares the settlement inventory's deadline, with at most 10,000 new commits and 100,000 distinct
  committed paths and bounded metadata and Git output reads. With `problem` present, counts can be partial and zero
  outside paths does not mean clean. Git administration itself, changes outside the workspace, uncommitted changes
  reverted before settlement and commits no longer reachable from the run branch are excluded. This is an observation, not
  attribution, acceptance or a filesystem sandbox.

A stop's acknowledgment and escalation follow transmission; containment follows all prior facts and does not follow
`observed.at`. Stop facts remain unchanged across revisions. Transmission is timestamped after delivery attempts
finish, rather than at an earlier heartbeat. Windows transmission creates the stop file; POSIX also attempts SIGTERM
to the owned process group. The stop endpoint's bounded wait can return before containment; clients poll
`GET /v1/runs` for later observations. Containment requires a successful inventory showing the whole Windows Job
Object or POSIX process group exited, not just the root process. Failed inventories and escalations are retried without
claiming containment or a kill. POSIX group signals require the unreaped leader's ownership. A lost observer leaves
the reservation in flight while a detached lifecycle owner retains native cleanup responsibility. From 0.9.0, once the
recorded worker process and the harness's boundary are gone and nothing was observed for longer than the stall limit,
a stop, a settle request or the runtime's start settles the run as exited without observation, charged the usage observed
up to its last heartbeat, each unit at most its cap, and its cap in each unit not observed. POSIX group/session
escape and worker crash are not contained; PID 1 and auto-reaping hosts refuse launch. Windows job assignment has a
creation gap before the job owns the suspended child. See [platform limits](software.md#launch-accounting-and-containment).

## Goal proposal exposure preview (0.9.5)

`POST /v1/goals/check` accepts the proposal's `by`, `body` and optional `supersedes`, plus the intended
`repository`, `branch`, `base` and `configuration` when known. Its response contains the input exposure and
step check reports for reachable draft steps. These previews have no dispatch basis. The operation signs,
records and dispatches nothing. SDK callers use `GoalProposeCheck` or `GoalProposeCheckAsync`.

## Outcomes and problems

A write answers with a `WriteOutcome`. A non-null `written` (path, id, hash) means the record was
stored and the daemon answers HTTP `200`. If companion publication was interrupted after storage,
the response also carries a `reconcile-required` problem. The SDK preserves both fields, including
the recovery action; `Ok` is false for this response because required companion publication did not
complete. Retain the receipt, reconcile the pending companion outputs under the original batch
identity, and never resubmit the stored record. A genuine refusal has `written: null` and keeps its
existing HTTP status. A problem has a stable `code`, a `message` that names the permitted next action,
and `findings` when a record was rejected:

| Code | Meaning | HTTP |
|---|---|---|
| `rejected` | The estate would be invalid with this record; the findings say why; nothing was written | 422 |
| `refused` | Malformed input, an unknown type, no admitted device key on this machine where the estate requires signatures (or where the record type independently requires a signature), or a limit; from 0.6.0 also a run's stop asked by a principal who may not stop it, and a local-network write whose paired device the runtime cannot keep; with FIX-09, a loopback request when all eight slots for body reads awaiting signature verification are occupied | 422 (409 for upgrade and export, for a pairing code when no local-network profile is served or sixteen codes wait, and for a rotation without TLS; 413 for an object above the size limit, a request above the HTTP body limit or a pairing message above 16 KiB; 503 for a local-network write whose paired device cannot be kept or full loopback authentication capacity) |
| `not-found` | The subject named does not exist | 404 |
| `invalid` | The estate has errors and the operation needs a valid estate (upgrade), or an export request lacks its output path or names a malformed exporter | 409 |
| `denied` | A loopback request without a valid signature by a device admitted now; from 0.6.0 also a device-signed request naming a principal other than its device's, or stopping the daemon or replacing its certificate without an administrator's authority; a local-network request over a connection whose client certificate the device's key did not issue (one refusal, whatever the device), from a device revoked, not admitted or not permitted that profile, acting on the runtime's own machine, or whose direct write outside the judgment routes would be signed here by a device that needs its owner's presence; a JSON body in another charset than UTF-8 or with a byte order mark; a signing time before this runtime instance started accepting requests or more than five seconds ahead of its clock; a body that arrives after its signature is stale, or after its device was revoked; a write whose requesting device lost admission, rotated its key or lost its required profile before the estate write lock was taken; and a pairing hello that proves no code, or a code expired, used or out of attempts, or a confirmation that does not match | 401 |
| `presence-required` | The judgment needs an admitted signing device with verified presence, or a direct local-network judgment cannot ask the runtime's local key for presence. The problem names the device or principal and the next action. Nothing was written | 422 on `WriteOutcome` routes, otherwise inside the route's own response |
| `provider` | Observing a release, the provider refused or could not say what happened; a receiptless intent may already have been revised to uncertain before that provider call. Starting a run, the harness could not be started, and the run is recorded as a known failure that spent nothing | 200, inside the `ReleaseResponse` or the `RunResponse` |
| `reconcile-required` | With `written`, the record was stored but companion publication stopped; the batch journal retains pending outputs. Reopen the estate or run `docs regenerate` to recover those outputs without repeating the record write. Without `written`, an unreadable local batch journal or unresolved generated outputs hold further record writes until reconciliation; reads remain available | 200 with `written`; 422 without `written` on `WriteOutcome` routes; inside the response on composite routes |
| `closing-stored` | From 0.9.2 (OPS-07), in an estate that has adopted history checkpoints: a revocation, key rotation or narrowing grant revision was not written, and the closing stored just before it in the same batch could not be removed again, so it stays and closes; `written` is null and `checkpoint` names the stored closing. Writing the act again by the same author uses that closing: the act is stored alone after it | 422 |
| `conflict` | From COMMS-01, the communication scope changed since the expected hash, or has divergent current revisions; refresh and reconcile before submitting. From 0.9.2 (FIX-99), also another writer held the working tree's write lock past the 30-second wait; the message names the holder, and nothing was written | 409 |

From 0.9.4 (CODE-73), a `WriteOutcome` may carry `notices`, sentences reported beside the record: the overlaps of an assignment it
recorded, or of the assignment an attempt is on, with the active assignments, and the write boundary's warning for a completed result
whose brief holds a path pattern and that the records alone show keeps its assignment active: one that names no change, or a change
in another repository, with the same commit as base and head, or for an older brief that names no repository. `RunResponse` carries the overlaps run admission found in its own `notices`, and `GoalStepResponse` the overlaps
of the step's new assignment and the `after` routing recorded, with the outcome `assigned` for an agent's step recorded to run after an
earlier assignment. Each is absent when there is none. New refusals are `rejected` with the findings `assignment.repository-required`,
`assignment.narrowing-in-flight` and `attempt.after`; a run's wait is `refused` inside its `RunResponse`.

From 0.9.4, while the estate leaves a record unread, every route that signs a record, a checkpoint or a pairing code answers 422 with
code `refused`, its findings the `record.duplicate-id` (or `record.duplicate-unsettled`) errors, before anything is signed; and
`POST /v1/releases/submit`, `POST /v1/runs`, `POST /v1/runs/prepare` and `POST /v1/goals/{id}/step` (for a standing agent) answer as
before with their response's `problem`, code `refused`, naming those errors, before any presence prompt, checkpoint, workspace, record
or provider call. Those four do the same while the estate reports any other error, a release's findings also carrying the submission
check's objections.

The release routes (`POST /v1/releases/check`, `POST /v1/releases/submit` and `POST /v1/releases/observe`) answer every request
they handle with 200 and a `ReleaseResponse`: `ok` says whether the request advanced as asked or there
is nothing to record yet, and a refusal is its `problem`, not an HTTP status. The run routes (`POST
/v1/runs` and `POST /v1/runs/{id}/stop`, from 0.6.0) answer the same way, with a `RunResponse` or a
`RunStopResponse`; a run that is not found is a `problem` with code `not-found` inside. So do the step and the
hand-over (`POST /v1/goals/{id}/step` and `POST /v1/work/takeover`, from 0.6.0), with a `GoalStepResponse` or a
`TakeoverResponse`. Other reads of a missing subject answer 404 with an empty body; the context responses above carry their own problem.

For record writes, HTTP `200` confirms storage even when companion recovery remains; clients must inspect both fields. The CLI keeps the embedded path's receipt on standard output (the same `path`, `id`, `hash` object with `--json`), recovery diagnostic on standard error and exit code `2`. Workbench retains the written identity beside the recovery action. MCP keeps the structured `written` and `problem` response and `isError: true` while recovery remains; that flag does not mean the record was refused. See [client outcomes](cli-client-outcomes.md).

Otherwise exit status and HTTP status report whether the operation itself completed, except on the release, run, goal-step, takeover, context and hand-over/resume routes, which answer the requests they handle with `200` and carry a refusal in the body's `problem`; the observed state is
in the body, and partial, pending and changed-target states are never flattened into success.

## The runtime command family

| Command | Does |
|---|---|
| `vericairn runtime serve` | Serve the estate in this process until Ctrl+C or `runtime stop`; refuses when a daemon already serves it; `--no-loopback` disables loopback TLS; a configured local-network listener still serves; `--detached` writes the daemon's output to `daemon.log` beside the live store instead of the standard streams, which is how `runtime start` runs it |
| `vericairn runtime start` | Start a daemon in the background and wait until it answers; the daemon writes to `daemon.log` beside the estate's live store, and one that stops before serving is reported with what it wrote there and where the log is |
| `vericairn runtime stop` | Ask the daemon to stop and wait until it has |
| `vericairn runtime status` | Whether a daemon serves the estate and where (the local socket, loopback, and the local network with the runtime identity's fingerprint), or whether commands run the embedded runtime; and the local-network address configured. From 0.9.2 (OPS-05), also the serving daemon's release, from `GET /v1/health`, against the estate's pin, with a mismatch line and the commands that settle it while they differ; and (MCP-03) `/mcp` while the daemon serves network MCP, or that it is configured on for the next start |
| `vericairn runtime install [--plan]` | Install the daemon as a per-user service that starts at login and restarts after failure: a launchd agent (`~/Library/LaunchAgents`), a systemd user unit (`~/.config/systemd/user`) or a Task Scheduler logon task; `--plan` shows the unit and the commands without installing |
| `vericairn runtime uninstall` | Remove that service |
| `vericairn runtime configure [--local-network <address:port>\|off] [--allow-public] [--mcp on\|off] [--mcp-origin <origin>]` | From 0.6.0, the address the local-network profile listens on from the runtime's next start, or off; without options, the configuration. A wildcard address, or one other networks may reach, needs `--allow-public`. From 0.9.2 (MCP-03), `--mcp` serves network MCP at `/mcp` on the loopback and local-network listeners from the next start, and `--mcp-origin` names the origins a request to it may carry (repeatable, replacing the list; `none` empties it). Kept in `runtime.json` beside the live store |
| `vericairn runtime rotate [--compromised] [--identity [--replace-unreadable]] [--reason <text>]` | From 0.6.0, replace the runtime certificate now: through the daemon when one serves the estate, otherwise in the file the next start serves. `--compromised` also closes every open connection; `--identity` also replaces the runtime identity, and every paired device pairs again. From 0.9.5 (FIX-178), `--identity --replace-unreadable`, with the runtime stopped, replaces a saved identity that cannot be read here, keeping the replaced record beside it. |

The service unit lives in the user's own configuration and names this machine's paths, because a service
manager needs them; nothing of it enters a repository.

## Pairing and connections on the command line

| Command | Does |
|---|---|
| `vericairn devices pair --principal <id> --by <administrator> [--profile <profile>]...` | On the runtime's machine, with the runtime serving the local-network profile: issue a pairing code and show it once, with its expiry, its attempts, the runtime identity's fingerprint and the command to run on the new device |
| `vericairn devices writes [<device>]` | On the runtime's machine: what paired devices wrote over the local network, when, which device, for which principal, the operation and the record it produced, from `local-network-writes.jsonl` beside the live store. From 0.9.2 (MCP-03), also network MCP writes on loopback |
| `vericairn connections add <address> --code <code> --name <name> [--custody <custody>] [--presence true\|false]` | On the new device: pair with the runtime at the address, keep the connection, check it, and name the earlier connections to the same estate it replaced |
| `vericairn connections list` | Check every connection now and show its state |
| `vericairn connections remove <id>` | Forget a connection on this machine; the device stays admitted until an administrator revokes it, and its key stays in this machine's custody |

Connections are kept for the user under the Vericairn home (`connections/<id>.json`, owner-only), never in a
repository. Their states are the state language's connection vocabulary: `connecting` while a check waits for
its first answer (the SDK reports it; a command shows where the check ended), `current` when the runtime
proved the paired identity, accepted the device and answered every read, `partial` when it proved its
identity and answered only some reads, `denied` when it refused the device, `cached` when nothing answered but
an earlier check was current, shown with when, and `unavailable` otherwise. A connection proves nothing about
the state of workers.

From 0.9.5 (REMOTE-07), paired connection checks try the direct path first and may fall back to the relay. `connections list`
shows the path beside the state, and its JSON output gives `path` as `direct` or `relayed` when known. A relay check is
`unavailable` when it cannot authenticate the paired runtime. Only an authenticated refusal from that runtime is `denied`.
The runtime signs a refusal proof only for a client certificate issued by a recorded device key, including a revoked device's
key. It limits identity proofs per device, per peer address and across the runtime. One peer allowance covers one IPv4 address
(including its IPv4-mapped form), one IPv6 `/64`, or all relayed streams together.
If a direct peer answers the proof request with HTTP 429, the client tries the relay when it has a usable ticket. Without a
usable relay route, it reports the rate limit and says to wait a few seconds and retry. An HTTP 429 during relayed proof uses
the fixed message that the relayed connection did not reach the paired runtime.
An unproven 401 on the direct path appears as `unavailable`, or `cached` when a prior check was current. The message says
the device may be revoked or the runtime may need an upgrade to 0.9.5 or later. The local-network authorization rules apply
to relayed requests. An SDK client opened for a local-network connection keeps `Transport` as `local-network` throughout
its lifetime. Its `ConnectionPath` reports `direct` or `relayed` once it has used a path.
When opening a relay stream, an existing SDK client can use a newer ticket kept by a connection check.
If the check times out waiting for the kept connections lock, its observation says that it could not save the result
or any renewed ticket.

## The SDK

Vericairn 0.8.0 adds `GET /v1/operator/actions` and
`VericairnClient.OperatorActions(recipient, assignment, view)`, returning `OperatorActionsResponse`
(`text`, `json`, `hasErrors`). This read shows every recorded operator ask, pending operator
acceptance and waiting reserved action, with reasons, dependencies and exact commands. The existing
communication query parameters select presentation, defaulting to the root operator; they never
filter the canonical queue. Record errors suppress authoring commands. The complete contract and
required-input bodies are described in [Operator actions](operator-actions.md). There is no MCP tool
for this surface.

Before applying an upgrade, call `UpgradeAsync` (or `Upgrade`) with an `UpgradeRequest` whose `Check` is true.
Read the return steps for any uncommitted-work warning. This check writes nothing. The applied answer repeats
the warning. A repository-synced Git estate must have its current manifest and pinned release observation committed.

In a .NET 10 project, install the Community SDK with:

```sh
dotnet add package Vericairn
```

The `Vericairn` package brings `Vericairn.Sdk`, whose namespace and assembly stay unchanged, along with
`Vericairn.Protocol` and `Vericairn.Records`. Records is required by public SDK types such as
`DeviceRequestSigner` and `PairingOptions.KeyStore`. The front door adds no assembly; keeping the SDK's
existing package identity avoids duplicating its types. `Vericairn.Runtime` and `Vericairn.Daemon` remain
separate packages for embedded implementations and daemon hosts, and `Vericairn.Mcp` remains the protocol
adapter for MCP hosts. Daemon hosts also need the ASP.NET Core shared framework. None contains Pro code.

Install and start the command line for a local estate with:

```sh
dotnet tool install --global dotnet-vc
dotnet vc doctor
dotnet vc --estate <estate root> runtime start
```

The command tables in this guide also show the archive spelling, `vericairn ...`; a NuGet installation
uses `dotnet vc ...` with the same arguments. See the [installation guide](install.md) for local tool
manifests and self-contained archives.

`new VericairnClient(endpoint)` connects over the local socket; `VericairnClient.Loopback(endpoint, signer)`
connects over pinned loopback TLS and signs every request with the signer, which `DeviceRequestSigner.Find`
builds from a device key held on this machine. `VericairnClient.IsAlive(endpoint)` says whether a daemon
answers. The client implements `IEstateApi`, so code written against the interface runs unchanged against
the embedded `EstateService`. From 0.6.0 it also has `Launchers()`, `RunStart(request)`, `Runs()` and
`RunStop(run, request)`, the worker's operations; with the daemon, a run started through it goes on after
the request returns, and a client's absence never stops it. `GoalNext(goal)` reads a goal's steps routed from the
daemon's machine, and `Asks(principal)` what waits on a principal, or on every principal when it is null;
`GoalStep(goal, request)` takes a goal's next step, and `WorkTakeover(request)` hands a step an agent holds over to a
person.

From 0.6.0, `VericairnClient.LocalNetwork(connection, signer)` connects to a paired runtime over the local
network. `RuntimeConnections` keeps this machine's connections: `Add` pairs and keeps one, `List`, `Find` and
`Remove` manage them, `Probe` checks one (reporting `connecting` first, then the state it came to) and
`Connect` returns a client for one. `RuntimePairing.Pair` is the device's side of the exchange alone, and
`LocalNetworkCredential` issues a connection's client certificate with a device key; its `KeyStorage` says
where each platform's TLS holds the connection's key, and a `TimeProvider` may drive its renewal. The client
signs every local-network request after the identity proof with `vericairn-request/2`, for the estate and the
identity it pinned. `TlsScreenStream`, which the SDK and the runtime put under their local-network TLS, refuses a
peer certificate that names an address to fetch before the platform's TLS reads it; its `Protocols` (TLS 1.2)
and `CipherSuites` define the local-network TLS policy. From 0.9.5 (FIX-164) `CipherSuites` is null on Android as on Windows, and a TLS setup failure while pairing or connecting over
the local network is the `AuthenticationException` of a refused handshake, which `RuntimePairing` and the local-network client
report as they report a refused handshake, never another exception.

No SDK client follows an
HTTP redirect. On the runtime's machine `IssuePairing` asks for a code and `RotateCertificate` replaces the
certificate; `RuntimeIdentity(nonce)` asks for a proof, which a runtime gives over the local network or the relay.
`ConnectionStates` names the states. A refusal while a local-network connection is set up surfaces as an
`HttpRequestException` whose inner `RuntimeConnectionException` says `denied` or `unavailable`.

From 0.9.4 (PROC-19) `IEstateApi.GoalDecide` and `GoalDecideAsync`, with default implementations that refuse as unsupported;
`GoalDecideRequest`; `GoalStepResponse.Decision`; `VericairnClient.GoalDecide` and `GoalDecideAsync`; `CancellationBoundApi.GoalDecide` and
`GoalDecideAsync`.

## Operator answers, acts and possible todos (0.9.4)

Beside `GET /v1/operator/close` and `POST /v1/operator/close` ([operator actions](operator-actions.md)):

- `GET /v1/operator/answers` (optional `to`, an operator's id): from 0.9.4, `OperatorAnswerCandidatesResponse` with `items`, `ok`
  and `problem`. Each `OperatorAnswerItem` carries `ask` (`id`, `hash`), `to`, `recommendation`, `recommendationHash` (SHA-256 of
  the recommendation as UTF-8), `question`, `consequence`, `options` and `state`. Reading answers nothing. A device may read it.
- `POST /v1/operator/answers`: from 0.9.4, `OperatorAnswerRequest` (`by`, `selection` of `{ask: {id, hash}, recommendation}`,
  optional `all`, default `false`, and `stake`, default `low`) returns `OperatorAnswerResponse` (`act`, `written`, `ok`,
  `problem`), HTTP 200 including refusals. A changed ask or recommendation, a changed membership with `all`, an agent or anyone
  but the operator the asks are put to refuses the whole act with no decision (`conflict`, `denied` or `refused`); an interrupted
  store returns receipts with `reconcile-required`. An authenticated device acts only for its own principal. Not an MCP tool.
- `GET /v1/operator/act` (optional `by`, an operator's id; the root operator when omitted): from 0.9.4, `OperatorActListResponse` with
  `by`, `items`, `ok` and `problem`. Each `OperatorActItem` carries `id`, `kind` (`close`, `answer`, `goal-acceptance`,
  `release-acceptance`, `milestone-acceptance`, `milestone-result-acceptance` or `request`), `by`, `title`, `records` (what its
  signature records), `recordType`, `subjectType`, `subject` (`id`, `hash`), `basis` (each `id`, `hash`), `self`, `dismissable`,
  `reviews` (each `id`, `hash`, `by`, `outcome`, `independence`, `subjectHash`), and for an answer `question`, `recommendation` and
  `recommendationHash`. A release candidate, milestone or milestone result is listed only when its exact revision has at least one
  current review and every current review of it passes, a result completed. An agent's listing is refused (`denied`). Reading signs nothing.
- `POST /v1/operator/act`: from 0.9.4, `OperatorActRequest` (`by`; `choices`, each `{item, choice, subject, basis, recommendationHash?,
  reason?}` with `choice` `sign`, `wait` or `dismiss`, a dismissal carrying the reason; optional `all`, default `false`, which requires
  the choices to cover every ready item; `stake`, default `low`) returns `OperatorActResponse` (`act`, `written` of `{item, choice,
  record}`, `ok`, `problem`), HTTP 200 including refusals. A changed or no longer ready item, a changed list with `all`, a dismissal of
  an item that is not a request, an agent or anyone but the acting operator refuses the whole act with no record; an interrupted store
  returns receipts with `reconcile-required`. An authenticated device acts only for its own principal. Not an MCP tool.

For `GET /v1/operator/requests` and `GET /v1/operator/actions` (OPS-22):

- From 0.9.4 the request queue's JSON (`vericairn.operator-requests/1`, and status's `operatorRequests`) carries `optional`, the open
  optional requests in original order, each as a delivered item with `guide`, only when one exists; `waiting`, `delivered` and
  `queued` count none of them.
- From 0.9.4 `vericairn.operator-actions/1` carries `possibleTodos`, only when one exists: each optional request as a request item
  with `guide` and `commands` (`fetch`, and `done` and `dismiss` while the estate has no record errors). No item of `items` is an
  optional request.
- `POST /v1/operator/requests` and `POST /v1/records` refuse, from 0.9.4, a request pinning a file the estate's objects do not hold,
  with `refused` and the missing names and hashes.

## Revocation reach (0.9.5)

From 0.9.5 (ID-17), the revocation's write outcome may also carry `revocationReach`. Each entry gives the observer's `kind`
(`runtime` or `server`), `identity`, own clock time `at` and `evidence`. The writing process identifies itself with `written`.
A daemon that handled the API write identifies its journal epoch with `write-served`, matching the identity used for retained
observations from that journal. The evidence refers to the outcome's exact `written` record.

`GET /v1/devices/{id}/revocation-reach` reports what the responding daemon observes for a device identity or revision id.
The local socket uses its operating-system user boundary. A network client signs as an operator or a principal with
`administer` scope. The response has `device` (the stable device id), `revocations` and an optional `journalProblem`.
An unknown device returns `404`. Each revocation has `id`, `hash`, the record's claimed `at` and `revokedAt`, `counts`,
`current` and `observations`. For each exact version it reads, the daemon reports `record-read` for its process and
`server-read` for its current journal epoch, plus `journal-found` or `journal-written` for matching retained events.
Use `counts` and `current` to judge the record's standing. The API read writes nothing. The SDK exposes
`DeviceRevocationReach` and `DeviceRevocationReachAsync`.

## Changes visible to scripts

From 0.6.0, `GET /v1/devices` and `vericairn devices list --json` give each device's `profiles`; `vericairn
runtime status --json` adds `localNetwork`, the address configured, and its `daemon` carries the
`localNetwork` endpoint when one is served, as the endpoint file does. A loopback request signed by a device
whose principal is not the one the request names as acting is refused. Sign a device-authenticated request with a device of the principal it acts for.

`vericairn estate upgrade --json` prints the plan with camel-case names (`fromPin`, `toPin`, `fromFormat`,
`toFormat`, `migrations`, `release`, `artifacts`, `applied`, `migration`, `anchored`), the same shape the
API returns. `anchored`, new in 0.5.2, lists the admissions recorded without a signature that the move to
record format 2 anchors, and is `null` otherwise.

From 0.8.3, the existing upgrade request also accepts `from` (a downloaded
release directory on the runtime's machine) and `clientBuild` (the invoking full informational version).
When no Vericairn release of the requested version is recorded, the runtime verifies the published
Vericairn dependency and platform archive before authoring a `vericairn-release` observation with the
migration. The target, client and runtime build identities must agree. The response's `release` may
identify that observation; its other fields retain their shape. `check: true` writes nothing.
The path is input only and is never recorded. Offline inputs include saved release/tag responses,
`SHA256SUMS` and the platform archive; see [installation](install.md#offline-inputs).

From 0.9.2 (OPS-05), the upgrade request and response are unchanged, and the command line adds a runtime step after an
applied upgrade: a daemon serving the estate on this machine whose `GET /v1/health` release is older than the new pin is
asked to stop with `POST /v1/shutdown`, and the pinned release's daemon is started in its place when the command line is
that release's build. `vericairn estate upgrade --json` then adds `runtime` (`outcome`, `served`, `started`, `done`,
`warning`), and `vericairn runtime status --json` adds `servingRelease`, `pin`, `pinnedRelease` and `mismatch`; see
[API compatibility for 0.9.2](api-compatibility-0.9.2.md#an-upgrade-replaces-an-older-runtime-ops-05).

From 0.9.4 (FIX-145), `UpgradeRequest` adds `oneWay` (default false), the explicit confirmation of a one-way upgrade; without it a
one-way upgrade answers the problem `one-way` and changes nothing. `UpgradeResponse` adds `return`: `previousPin`, `readability`
(`readable`, `one-way` or `unconfirmed`), `oneWay`, `reasons`, `steps` (the way back with the runtime's paths, or for a check what
applying will do) and, once applied, `restorePoint` (`id`, `createdAt`, `commit`, `clean`, `directory`, `stateHash`, `files`).

From 0.9.7 (FIX-252), call `POST /v1/estate/upgrade` with `check: true` before applying. It writes nothing and
reports the warning about uncommitted changes in the return steps. The applied answer repeats the warning. In a
repository-synced Git estate, both calls refuse the upgrade while the current manifest or the release observation it
names is uncommitted, or when Git cannot read them. Other uncommitted files are covered by the warning. The request shape
is unchanged. `restorePoint` adds `workingTree`: `clean`, `uncommitted-changes` or `not-checked`, or null without a commit.
Its `clean` is true only when the working tree was seen to be clean.

From 0.9.4 canonical status and the progress JSON add `standingAgents` while the estate has one: each standing agent's summary as of the
estate's newest record, the fields of `vericairn.due/1` without `triggers` and `occurrences`.

From 0.9.4 (PROC-19) a step with a decision transition carries `decision` in the run's position (`state`, `decider`, `paths`,
`decidedBy`, `by`, `byName`, `record`, `reasons`, `evidence`, `at`, `since`, `review`, `taken` and `rule`), and each run in
canonical status gains `decisions`, each named. Required attention gains the kind `loop`, a decision taking a path back past its
limit, and the next-eligible routes gain the state `rule`.

From 0.9.4 `Scopes.Dispatch` (`dispatch`) is a known scope name in the Records package, and `Scopes.Known` lists it. An authority
record of that scope stays within record format 3, with no new field: an older reader reports its bound as errors (`body.enum`,
`authority.bounds`) and a dispatcher's assignment as `assignment.author`, so readers upgrade before an estate grants dispatch.

## Agent progress claims (0.7.0, additive)

`POST /v1/work/progress` accepts `{attempt, by, phase, note, completed?}`. The default `completed` is false. It returns `WorkProgressResponse` with `claim`, optional `written`, `problem`, and `ok`; refusals are in the response. Only the attempt's contributor may submit. A phase completion is idempotent for the same note and cannot be revised or reopened. Other submissions after the attempt's result are refused.

From 0.9.5, a withheld MCP completion also requires the retry to use the bound run, unbound stdio session or authenticated
network device that wrote it. An identical retry returns the original record. A caller outside that write's scope receives
`mcp.exposure` and can use a new phase to report further progress.

For a paired device, the local-network write ledger records successful interim notes without a record identity,
completed phases with the returned record id, hash and path, and refusals as failed. Hand-over and resume remain
reads and add no write-ledger entry.

`GET /v1/progress` adds `json.agentClaims`, the latest claim per attempt: `attempt`, `by`, `phase`, `note`, `at`, `completed`, and optional `record`. Its text and Workbench show the same labelled claims. Interim notes are local live state and are not worker observations; recorded completions provide the fallback on another machine. These additions do not change any existing field.

`GET /v1/runs` adds optional `signals` on each `RunRow`: worker observations with `code`, `severity`, `at`, `summary`, optional `fingerprint`, `count` and `attention`. The same observations are retained in the settled run record. No raw invocation input is exposed in these fields. FIX-18 adds the `attempt-missing` warning at settlement
when the agent recorded no new attempt on its exact assignment during the run. It is also retained in
operation evidence and shown by CLI settlement and `worker runs`, with a compact reference in status attention, without changing `observed-success`
or CLI exit-code semantics.

From 0.7.2, FIX-18 adds `scope-read`, a warning for a classified read outside the run's workspace; it raises
attention without requesting a stop. Reads inside the workspace do not require change permission.
Confidently identified write targets outside the workspace and launch-supplied temporary directory retain critical
`scope` signals. Outside-looking operands of unclassified invocations and opaque code produce `audit-unverified`
warnings, without a stop. Changes inside the workspace are checked against the brief at settlement. Network detections warn, while recognized credential
detections remain critical for reads and writes. Run admission refuses a brief with no
interpretable repository-relative `permittedChanges` pattern, explaining forms such as `path:NOTES.md`;
prose can remain beside a pattern. No request or response fields change.

**In 0.7.3 (FIX-20).** The audit recognizes the Vericairn home's credential
stores, `gh auth token`, `gh auth status --show-token`, `git credential fill`, Git credential-helper `get`
and more outside-write forms, including literal targets in interpreter code. Recognized credentials and
outside writes request a stop; events can arrive after execution, so this is not an enforcement boundary.
Interpreter input retains `audit-unverified` alongside any independently recognized critical signal; a warning
alone does not request a stop. Null-device output is exempt from outside-write classification. These changes
reuse the existing signal codes and API fields. [Command observations](software.md#command-observations-070)
lists the recognized forms and remaining limits; observation is not credential isolation.

Rate signals describe the observed sample, launcher reference, historical median, multiplier and reported tokens against the cap. Loop signals include the triggering occurrence count and an input fingerprint. Neither signal is derived from `work_progress` claims.

`GET /v1/progress` also adds `json.runSignals`: entries with `run`, `status` and `signals`. Its text labels these worker observations separately from `agentClaims`. Each process signal's `attention` names an ask about the original run intent; `attempt-missing` and `scope-settlement` name review asks pinned to the exact settlement. A missing id means attention recording is pending, not that the signal is absent. Critical signals use the existing run stop representation; the reservation is held until observed containment and settlement.

A goal's existing proposal/revision body and the generic roster record endpoint accept `limits.watch` partial threshold overrides; roster limits also accept `stallSeconds`. The resolved order is launcher, current roster revision, then goal, as described in [the software guide](software.md#recorded-watching-settings-070). Invalid merged loop limits refuse run start before an intent or harness launch. The run operation's immutable target includes `watch` (JSON encoded as a string), optional `watchRoster` (the roster revision), and `watchHistoryTokensPerMinute`. No new run-request override bypasses these recorded limits.

Watching observes the process boundary on the worker's machine. Remote execution and observation are not built or qualified by these additions.

## Hand-over (HANDOFF-01)

`GET /v1/handoff[?maxBytes=<positive integer>]` is additive to API v1. The SDK's
`Handoff(long? maxBytes = null)` returns `HandoffResponse`: `text`, `package`,
`problem` and the additive `textMeasurement`. A refusal returns HTTP 200 with `package: null` and a problem naming
all missing or invalid sources; clients must inspect `problem`. This read authors
no record and dispatches no work.

The package is a `vericairn.handoff/1` payload with a sidecar `hash` and `bytes`.
That discriminator and the original resume fields remain for API v1 compatibility;
`contextFormat: vericairn.context/1` identifies the shared context content contract.
Its manifest, source custody, derivative identities, withheld list and accounting
are assembled by the same implementation as work context. New resumes validate
the shared manifest and accounting as well as the retained originals; earlier
`vericairn.handoff/1` baselines remain readable.
The hash and byte count measure the payload's canonical pretty UTF-8 serialization, including all
originals, source identities, derived presentation, accounting and framing;
they exclude the sidecar and the separately rendered response text.
The human text is independently measured and hashed by `textMeasurement`,
including its accounting line. `maxBytes` governs the canonical payload; it is
not a fit claim for the alternate human rendering or a model's hidden framing.
The pin, record format, latest recorded timestamp and observed state come from the same
record snapshot. No wall-clock timestamp is mistaken for a human observation.
Selection is deterministic: all records held by this copy, including superseded
records, sorted by id. Every original has its exact record hash, retained byte
hash and byte count, base64 content, repository-relative path, exact-id CLI
retrieval command and API link. Record content hashes and retained byte hashes
are different identities. Originals remain separate from the generated view;
synthesis is off. Goals, work, assignments, results, runs, decisions, asks,
recorded observations and next steps remain inspectable in full.

`withheld` is empty for this full-record selection. Source-file contents and
output objects are explicitly outside its scope; it does not certify their
availability for a dependent action. Without a cap it reports **limit not set**;
tokens and model fit are unknown. `maxBytes` refuses the entire hand-over if it
does not fit, including mandatory originals and manifest overhead. It never
silently truncates, substitutes a summary or claims fit to a model context.
Malformed, missing or conflicting records and incomplete local record batches
refuse a package with every finding. A self-contained package can be retained
by the caller. Preparing it writes nothing: no objects, records, status ledger
or authority are stored.
From 0.9.0, [Remote](remote.md#policy-conditions-and-recurring-duties) reads it only to prepare a policy or duty
condition's desktop handoff.

`POST /v1/resume` accepts the retained `HandoffPackage` itself (`hash`, `bytes`,
`payload`). The SDK operation is `ResumeHandoff(package)`. Despite its POST body,
this is a read: signed requests use their ordinary read access and create no
write-ledger entry, signature or record. `ResumeResponse` contains `text`, `json`,
`hasErrors` and `problem`. An invalid, truncated, changed or foreign baseline
returns HTTP 200 with an `invalid-handoff` problem and no comparison. The hash is
an integrity check, not a signature or proof of who generated the artifact.
Existing request body limits still apply; large packages can be compared through
the embedded runtime or local socket within that transport's limit.

A successful `vericairn.resume/1` comparison lists every added record (including
backdated arrivals and intermediate revisions), every new supersession edge,
missing originals, records changed in place or moved (with their previous path), the complete pin before and after
(including artifact hashes and record format), and every observed-state change
with before/after values. Changed arrays are kept whole. Invalid current records
remain visible through findings and source changes; their derived state is
explicitly unavailable and `hasErrors` is true. Missing and replaced originals
also set `hasErrors`. A missing record is not assumed to have been superseded.
An already-open runtime can compare even when the current pin becomes unreadable:
the pin's `after` is null and findings name the problem. An interrupted record
batch is incomplete for both hand-over and resume, with every missing record named.
Even an unchanged view says **the world may have moved**. Reading a resume never
starts work, retries an effect, imports records or accepts a result; the old
package grants nothing and current authority must be re-established.

## A person's last observation

`GET /v1/status` adds `json.lastObservedByPerson`: null when no explicit estate
observation is recorded, otherwise `at` (the observation's `asOf`), `by`, `name`,
`record`, `hash`, `subject`, `subjectHash` and the observation's `facts`. The text
also names the timestamp and its source. This is derived from records on every
copy; GET status, hand-over and resume never advance it. Repository observations
by automation do not count as a person viewing the estate.

`POST /v1/status/observations` accepts `EstateObserveRequest` (`by`) and returns a
`WriteOutcome`. The SDK operation is `ObserveEstate(request)`. Only a human may
observe, device-signed requests act for their own principal, and the usual
signing and admission rules apply. The runtime generates the time, exact estate
subject and hashes of the pre-write record set, full pin and status. It records
an `observation` with kind `estate`, requiring record format 2 or later; format 1 is
refused with an explicit-upgrade instruction. This is an attributable observation
of recorded status, not evidence of live external health or acceptance.

## Communication settings (COMMS-01)

These additive API v1 operations require a COMMS-01-capable runtime:

| Operation | Meaning |
|---|---|
| `GET /v1/communication` | Effective values, their sources, all scoped revisions, conflicts, observation time and revision-set hash. Optional `recipient` and `assignment` select the personal scope. Optional `progress`, `status`, `decision`, `result`, `handoff` are one-view overrides only. |
| `POST /v1/communication` | Replace the complete values of a scope; `values: {}` resets it to inheritance. |
| `POST /v1/communication/delegations` | The recipient explicitly grants or revokes changes to one personal scope. |

A write names `by` (the actual author), `scope`, `recipient` (except estate
defaults), `assignment` (assignment scope only), and `expected` (the prior
record's hash, omitted only for a first setting). A setting also supplies
`values`, optional `authority` (an explicit delegation record) and optional
`basis` (an existing decision). The runtime pins authority and basis hashes.
A delegation instead supplies `grantee`, `status` (`active` or `revoked`) and an
optional `expires` timestamp. A stale or divergent edit returns HTTP 409 with
problem code `conflict`; refresh and reconcile rather than silently retrying.
Signed requests bind `by` to the authenticated device's principal.

Each returned revision includes its exact setting hash and actual author,
plus `authority`/`authorityHash` and `basis`/`basisHash` when present. A brief
refuses to apply an override belonging to another work order; its Markdown
labels that configuration unavailable while retaining complete content.

The SDK exposes `Communication`, `CommunicationSet` and
`CommunicationDelegate`. Existing API implementations inherit explicit
unsupported responses for these new methods. An older HTTP runtime's 404 on
the read becomes an unavailable profile, never a claim that defaults were
applied. Unknown recipients, assignments and unsupported values are labeled
unavailable. Missing personal records use the stated defaults. Reads author
nothing. Existing canonical status, progress, brief and record JSON do not
vary with any recipient or one-view selection. From 0.9.0, [Remote](remote.md#what-this-build-does) reads
the person's profile to show their settings, read-only.

`GET /v1/work/{key}/brief` additionally accepts the same optional recipient,
assignment and five one-view parameters. The SDK method is `BriefFor`.
Its Markdown carries the effective profile, source revisions and freshness;
its canonical `json` member is unchanged and its original obligations remain
complete. This is presentation input, never authority for an extra effect.

Unknown fields in communication write requests or their `values` are rejected
instead of being silently ignored. Invalid imported configuration is reported
as unavailable; conflicts keep all competing source identities. Generic record
writes cannot bypass current delegation checks by supplying an earlier `at`.
The existing reconciliation operation allows the recipient to resolve their
own communication branches, including independent first profiles at one scope;
an administrator cannot choose another person's preference.

From 0.9.4 (GOAL-11) `values` may carry `availability` (`state` `available` or `away`, `until`, `from`) and `quietHours` (`zone`,
`windows` of `days`, `start`, `end`, and `breakthrough`), on a person's own scope at record format 3 only; elsewhere the write is
refused. The profile adds `availability`, `quietHours` and `availabilityNow` (`away`, `awayUntil`, `quiet`, `quietUntil`) when the
person declares either.

## Explicit agent-run execution (RUN-01, 0.7.0)

API v1 adds optional fields to `RunStartRequest` and to an agent's `GoalStepRequest`:

| Field | Meaning |
| --- | --- |
| `configuration` | Named local launcher configuration; an unknown name refuses the run. |
| `execution` | Explicit choice object: optional `model`, `effort`, `provider`, `destination`, `dataBoundary`, `adapter`. Values are portable identities. |
| `allocation` | Optional nonnegative safe-integer `inputTokens` and `outputTokens`; their sum cannot exceed the run's token reservation when present. Optional positive safe-integer `maxBytes` bounds the CONTEXT-01 payload independently. Omitted token counts stay unknown. |
| `contextPackage` | Optional expected `sha256:` identity of the context assembled for this run. A mismatch refuses before intent; omission still records the actual package hash. |

`ProviderRow.execution` describes a launcher's `scopes`, native `efforts`, `providers`, `destinations`,
`dataBoundaries`, `providerDefault` and `closedEnvironment` capabilities. It is absent for other provider
kinds. `RunRow.execution` exposes the immutable intent snapshot and `RunRow.executionObserved` exposes
settled actual reports, discrepancies and unknowns. Both are absent on older runs with no such record;
absence is not an inferred choice. FIX-18 reads Codex's run-owned rollout after exit to observe model
and effort; missing or unreadable rollout facts stay unknown, and mismatches remain in `discrepancies`.
The OpenAPI document includes these additive properties.

Selection precedence is launcher configuration, roster and its role, goal and its role, assignment, then
explicit run choices. Every contributing record id and exact hash is retained, together with overwritten
choices. Restrictions accumulate across all scopes. Neither API override nor goal role replacement can
remove a required model/effort, exact revision pin, permitted provider/destination, data boundary or cost
bound. Missing required choices, unsupported native effort, an unknown revision under an exact pin, an
unexpected component, undeclared route or incomplete inventory returns a refused `RunResponse` before
an intent or routed assignment is stored. The same state is rechecked before dispatch. There is no silent
fallback to the harness's environment. `provider-default` is explicitly requested and only allowed when
declared; it never claims a known effort. `not-supported` requires a declared absence of effort control.

The stock runtime reads native launcher defaults and optional model/effort allowlists from owner-only
`worker/<launcher>.json` files under its user's `VericairnHome` for each run, including an agent goal step.
Set or show them on that machine with `vericairn worker configure --launcher codex` (setting also requires
`--model` and `--effort`; repeated `--allow-model` and `--allow-effort` narrow the allowed choices).
This local CLI operation has no HTTP route and runs no probes. No restart is required. Missing
configuration refuses before intent and names the setup command; API overrides cannot replace it or
escape its allowlists. Native environment policy derives only from the inventory admitted by the shipped
baseline or an exact current harness qualification; local configuration cannot add tools, servers,
variables or routes. Configuration is per machine and is never recorded in the estate. Files contain portable
choice identities only. Reads and writes are refused if the Vericairn home is inside a Git repository or estate.
If the user's home directory is a repository, set `VERICAIRN_HOME` to a directory outside all repositories and
estates for both the CLI and daemon before starting them. The run intent records the selected portable choices
and configuration identity, not the local file or its location.

`POST /v1/harness-qualifications` is machine-local: a paired local-network device receives `401` / `denied`
before any probe or record write, even when it acts for an authorized human. Local socket and signed
loopback requests remain available under the existing human qualification authority checks. Qualification
does not launch an agent. The worker configuration command adds no API route.

The intent records configuration identity, requested choices, provenance, resolved revision, harness
version, role, disabled Adapter, environment policy and admitted inventory, allocation and package identity.
`execution.contextPackage` identifies the CONTEXT-01 payload retained inside the run's local `context.json`.
`execution.allocation.context` copies its accounting's `units: bytes`, exact `bytes` and `maxBytes`
(null when no byte limit was set). This describes the canonical payload, not the complete human brief,
model tokens, provider framing or a model-fit claim. The complete context and rendered brief remain in
local run custody; no context objects are added to the estate. The CLI accepts the byte bound as
`--context-bytes` for both `worker run` and `goal step`.
The inventory uses portable ids and hashes, environment-variable names, dependency ids and logical routes;
secret values and machine paths are never returned in these fields. Settlement adds reports of actual
model/revision, effort, provider, destination, harness version, tools and complete inventory hash when the
harness supplies them. Missing fields stay unknown. Differences reported while the harness runs are preserved and signal WATCH-01 through
`execution`; a tool invocation outside the admitted inventory signals `tool-inventory`. Both are critical
and use the existing attention/stop behavior. No original command audit is filtered.

Codex and Claude Code qualify only for the exact versions and isolation evidence documented in the
[software guide](software.md#native-inventory-qualification-run-02-and-run-03). A different exact version requires a current human qualification with matching local probes;
the generic launcher and versions without such admission refuse. Automated contract tests use stand-ins; the software guide
records all seven live Codex observations and their limits, including FIX-19's successful macOS commit
and guarded branch retention for 0.7.3.
The local efficiency adapter is built, disabled by default and refused unless the operator's `efficiency-adapter` worker setting admits `local-lossless` and the launcher. 0.9.0's release security review covers it. See [the representation, routing and measurement contract](efficiency-adapter.md).
These execution additions preserve API v1, existing authority checks and local-only dispatch. The original execution fields are available from record format 2 and remain available at format 3; the local adapter selection, address and measurements require format 3.
See [the software guide](software.md#explicit-execution-and-environment-admission-run-01-070).

From 0.9.4 (RUN-04), the intent of a run whose brief permits retrieval carries `execution.retrieval: "public"`, and its settlement
`sourcesObserved`. The run endpoints' requests and responses are unchanged; a refusal by the check before retrieval is an ordinary
run refusal with every reason in its message.

## Harness qualification (RUN-03)

`POST /v1/harness-qualifications` and the SDK's `QualifyHarness(request)` run the native launcher's probes
without starting an agent or MCP server, then author a signed `harness-qualification`, available from format 2. The request names
`launcher` (`codex` or `claude-code`), `by` and optional launcher `settings`. A human operator or a human
with the operator's explicit `qualify` grant may request it; agents and services may not. The actual author
and admitted signing device belong to the resulting record. A refused `WriteOutcome` uses the ordinary
write outcome mapping; authentication can refuse before the operation.

The six digests cover version, flags, tools, configuration, login boundary and MCP configuration. No raw
probe output or credentials enter the record. A non-baseline run must match a current unrevoked qualification
before intent and again before dispatch; its immutable `execution.harnessAdmission` pins the exact record
and hash. A baseline admission records `kind: baseline` and the probe digests instead. Revocation supersedes
the qualification, preserving launcher, version and probes; requalification is a new record. This is separate
from release/platform `qualification` and the MCP orientation matrix. It proves neither live inference nor
work acceptance; see [the format rules](record-format-v2.md#harness-qualifications-run-03).

Qualification is machine-local. A paired local-network device receives `401` with problem code `denied`
before probes or record writes, even when acting for an authorized human or supplying a local `command`
override. The local socket and signed loopback retain the existing human authority checks. A qualification
record can be used on another machine only when that machine's exact local probe digests match; the record
does not permit network-triggered probes. A phone paired with [Remote](remote.md) is such a local-network device.

## Templates and section evidence (0.8.4)

| Route | Contract |
| --- | --- |
| `GET /v1/templates` | `TemplatesResponse` with available exact pins and complete definitions. Retired versions remain resolvable by existing instances. |
| `POST /v1/documents/new` | `DocumentNewRequest` with by, exact template pin, path, title, optional options/scope/overrides and level; `DocumentNewResponse` preserves declaration receipt, content hash and any problem. |
| `POST /v1/documents/adopt` | `DocumentAdoptRequest` with by, exact template pin, path, expectedContentHash, optional expectedDeclaration/title/options/scope/overrides/level/preview/includeRegions; `DocumentAdoptResponse` preserves original content identity, exact proposal, migration evidence and stored declaration/pin receipts. |
| `GET /v1/documents/{id}/sections` | `DocumentSectionsResponse` with every derived section state and evidence; optional `commit`. |
| `GET /v1/documents/{id}/sections/{section}/brief` | `SectionBriefResponse` with complete measured context; optional `commit` and positive `maxBytes`. |

These routes return HTTP 200 with structured problems for refusals; callers
inspect `Problem`, and creation or adoption's `Ok`. Adoption preview leaves `Ok`
false and has no receipts; a successful preview has no problem. `{id}` may select a declaration or an
escaped estate document path. `DocumentReviewRequest` gains optional `Sections`
without changing its constructor; the existing review route receives
`[{id, outcome, fidelity, judgments?}]`. A judgment is
`{rule, verdict, summary, evidence}`. The runtime binds evidence and runs checks;
a client cannot manufacture passing results or clear siblings by omission.
SDK and cancellation wrappers expose synchronous and asynchronous equivalents.
The existing pin request gains optional `renderTemplate` (default false) to
refresh declared template regions and pin their output together. See the
[adoption workflow](templates.md#adopt-an-existing-estate-document) for exact
defaults, preparatory markers, independent migration review and recovery.
See [Templates](templates.md) and [API compatibility](api-compatibility-0.8.4.md).
