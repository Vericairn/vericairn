# API compatibility in 0.9.5

API version 1 remains the shared contract for the embedded runtime, daemon and SDK.
[API version 1](api-v1.md) describes the requests and behavior. Upgrade estate readers before sharing
records that use the new fields and record types below.

## Operations and OpenAPI

`IEstateApi` has 179 synchronous operations, including overloads, up from 170 in 0.9.4. Each has a
cancellable counterpart. The additions have default implementations. They are the `Status` and `GoalNext`
exposure overloads (CODE-86), `DeviceRevocationReach` (ID-17), `GoalProposeCheck` (GOAL-15), `RunReconcile`
(RUN-06), and `DesktopHandoffs`, `PrepareDesktopHandoff`, `OpenDesktopHandoff` and `RemoveDesktopHandoff` (REMOTE-04).
Existing interface signatures stay available.

The OpenAPI document has 184 operations and 229 schemas, up from 175 and 210. The new operations are:

| Operations | Change |
|---|---|
| `GET /v1/devices/{id}/revocation-reach` | ID-17 |
| `POST /v1/goals/check` | GOAL-15 |
| `POST /v1/goals/{id}/step/check` | FIX-166 |
| `POST /v1/runs/reconcile` | RUN-06 |
| `GET /v1/handoff/desktop`, `POST /v1/handoff/desktop`, `POST /v1/handoff/desktop/open` and `POST /v1/handoff/desktop/remove` | REMOTE-04 |
| `POST /v1/runtime/mcp/authorize` | MCP-04 |

Pairing, certificate and relay-ticket administration are daemon operations. See the
[API guide](api-v1.md#operations) for their availability, and
[Network MCP](mcp.md#network-mcp-over-streamable-http-092) for the separate MCP transport.

## Holds, reads and sends record additions (DOCS-43)

Format 3 adds signed worker installation labels, run reconciliation, instruction reviews, read
observations, bound write evidence and typed flow inputs. An outward-effect intent can carry an
exposure stop and an exact operator request can name it. GOAL-15 enforces exposure stops and adds exact rendered reviews for individual cuts and outward-effect approvals.
[Format 3 exposure fields](record-format-v3.md#holds-reads-and-sends-095).

A format 3 qualification's confinement digest binds the recorded launcher, version and all six probe digests
to the platform, channel and key-custody outcomes, any observed evidence and the diagnostic limitation when
present. The optional setup-token sign-in declaration is validated separately.

From 0.9.5 a worker with a readable installation id signs it in `target.machine` on an agent-run intent. It identifies
the installation without a machine name or path. An older intent or a worker without a usable id appears under
Machine unknown.

A format-3 outward-effect operation can record its exposure at intent, with a verdict of `pass` or `stop`.
An operator request for an exposure stop pins the exact operation intent.

An agent-run settlement, including a stopped run, can carry `writtenObserved` with the bound server's count and up to 1,000
distinct exact record references. An unreadable or incomplete log reports `complete: false` and lists only verified references.
The `outside-read` and `private-read` signal codes report the server's observed reads. Older readers refuse these additions.
An operation carrying `sourcesObserved` is an outside original for exposure decisions.

Flow template step inputs from a step output accept `projection` with the value `path`, `outcome`, `disposition` or `measure`.
Only `measure` takes `measures`, with one to eight unique fields, each declaring `field`, `min` and `max` for its integer value.
An assignment's step inputs name the `projection` in place of a record pin. The runtime derives the values when it serves the step.

## Run admission and reconciliation (RUN-06)

Optional format-3 additions cover credential access, exposure, repository range reviews and settlement commits. `device.purpose` gains `run` in format 3. Records written before these additions remain valid. The generic record reader uses `vericairn.records/readers/13`, with fresh golden renditions and all earlier versions retained.
The format-3 `run-reconciliation` observation pins the estate charter and lists exact terminal operation revisions in `facts.settlements`. The runtime checks the recorded processes' liveness before preparing or signing the batch. Readers verify the exact pins, human signature and verified presence, and that no open unconfined run listed the signing device when the observation was signed.

## Run devices and execution restrictions (RUN-07)

A format-3 estate can create an agent device with `purpose: "run"` for a bound worker. The runtime
recognizes the `Vericairn-Run-Mcp` local-socket request header and reports a bound run in health.
Execution policies can restrict `toolSet` and `recordReach`. Optional `requireConfinement` in a
harness qualification requires confinement evidence. The shipped launchers refuse that requirement.

## Repository instruction-file reviews (RUN-08)

A format-3 review of a repository resource can carry `files`, an array of exact `path`, SHA-256 `hash` and Git `commit` pins. The `independent-person` review label is available for instruction-file reviews. A review that also carries a commit `range` must use a label valid for that range. An instruction review request can pin the migration that introduced the requirement. Older readers refuse these additions.

The generic record reader advances to `vericairn.records/readers/14`. It describes the `independent-person` label in review renditions and renders the instruction-file pins when recorded. Earlier golden renditions are retained.

## Rendered cuts and outward-effect approvals (GOAL-15)

Format 3 adds optional `renderedHash` on supported signed records. Earlier signed records remain valid.
`RecordPrepared` may carry the exact `cutRendering` and its `signingDevice`. The signed submission must
acknowledge that digest. The runtime rechecks the exact material before accepting a signature.

`ChangesObserveRequest` can resume or cancel a stopped change at its original intent. Resumption
requires the addressed operator's verified-presence approval of the rendered request, and the runtime
checks the original basis again before dispatch. Cancellation records the outcome without dispatch.
See [Holds, reads and sends](holds-reads-sends.md) for supported actions and required evidence.

## Flow paths and the step preview (FIX-166)

`GoalStepRequest.Check` and `GoalStepResponse.PermittedChanges` are additive. The SDK uses the new
`POST /v1/goals/{id}/step/check` route when `Check` is set.
From 0.9.5, a flow run with an agent work step lacking a permitted path is refused at proposal or activation with
`flow.permitted-paths`. A stored run's path refusals appear in its goal view and status when present.

## Standing occurrences use typed permitted paths (FIX-179)

From 0.9.5 (FIX-179), proposing, activating or resuming a standing goal is refused with `flow.permitted-paths` if an agent
work step would receive no permitted path pattern. Earlier builds accepted such goals. An already active goal relying only
on prose scope is refused with the same code when its next step would dispatch to an agent. Inspect `goal show` for the warning
before taking that step. Add compatible typed paths to the flow step or goal, or revise the goal to name an order revision
with explicit `path:` entries.

`plan.standing.paths` is a new goal plan key. Released standing-goal readers such as 0.9.4 report an estate validation error
for a record containing it and refuse to take goal steps while that error remains. Upgrade readers before recording a goal
with this key.

## Claude Code uses a provisioned setup-token sign-in (FIX-167)

FIX-167 adds the optional `login` declaration to format-3 `harness-qualification` records for Claude Code setup-token
sign-in. Readers before 0.9.5 refuse records carrying this field. Upgrade readers before recording or sharing a
setup-token qualification.

## The merge queue's removal reasons as GitHub sends them (FIX-173)

No route, interface member, protocol type, record type or field changes, and no public member is added or changed. Behavior:
`GitHubPullRequestProvider.ObserveQueue` (`Vericairn.Providers.GitHub`) reads a removal whose reason is `failed_checks`, the word
GitHub's timeline records for failed checks, as `failed`, where it read `removed`; and one whose reason is `merged`, `MERGE` or
`ALREADY_MERGED`, which GitHub records when its queue merges the pull request, as `absent`, keeping its `Reason` and `RemovedAt`,
where it read `removed`. `MergeQueueObservation`'s `absent` (`Vericairn.Runtime`) covers such a removal: the host reports no
removal that took the pull request out unmerged. A pull-request observation may now record the target fact `queue` as `absent`
beside `queueReason` and `queueRemovedAt`. `changes observe` settles a queued merge removed for failed checks as the queue's
failure, and leaves one the queue merged `uncertain` until its pull request reads merged, where a pull request that did not read
merged yet settled it as a `known-failure`.

## The runtime service carries its Vericairn home (FIX-180)

From 0.9.5 (FIX-180), `runtime uninstall --json` returns `uninstalled` as an array of the service labels removed. It is empty when nothing was removed. In 0.9.4, the field was a string naming the service label.

New service labels append a SHA-256 hash of the canonical Vericairn home path to the estate-based label. Scripts can read the label from `runtime install --plan --json` or the `installed` field of `runtime install --json`.

The service plan, daemon endpoint file, and `runtime status --json` add `vericairnHome`. It is the absolute home path. Status uses the home that contains the endpoint file when an older daemon omits the field, and returns null when no daemon answers.

`runtime status` exits with status 2 and names both homes when an answering endpoint reports a different home. `runtime install` refuses to install on the default home while that estate's legacy service is present, and names the legacy label to uninstall.

## Reviewed writes and verified presence (FIX-182)

FIX-182 adds optional `signingDevice` to `NewRecordRequest` for record preparation. Clients can use it to bind the
plan to a separate presence signer. `DeviceSignedRecords.WriteWithPresenceAsync` supplies the field. Older clients
can still name the alternate in `device` when submitting the signature if the person has an admitted verified
presence device when preparation runs. Existing decisions and acceptances retain their original signature and validation rules.
A previously valid decision signed by a declared key still answers its ask, and a previously valid acceptance still
contributes to the accepted state of its subject.

Direct local-network judgments that need a presence signer now return the route's structured `presence-required`
problem instead of HTTP 401 `denied`. For example, `POST /v1/records` returns HTTP 422 and the SDK returns a
`WriteOutcome` with `written` null and `problem.code` set to `presence-required`.

An agent's decision now returns `presence-required` whenever a presence trigger applies. This includes signed
loopback requests in estates with no charter presence rule, which could write the decision before 0.9.5.
The person records the decision using their presence device.

## Delivered ask preview (FIX-187)

`Vericairn.Protocol` adds the public `AskAttentionPreview` type and the optional `AttentionNotice.Ask`
property. The `ask` field carries the delivered ask's question and recommendation, with optional
queue count and subject fields. Other notices and responses from older runtimes omit the field.

## Export entry-mode diagnostics (FIX-188)

When an export inventory has a present `mode` of any JSON type other than string, including `null`,
`EstateExport.Verify` and `vericairn estate restore --json` report `export.format` at `export/inventory.json`.
In 0.9.3 and 0.9.4 those values gave `export.entry-mode` at the member path. Unsupported strings still give
`export.entry-mode` at the member path, and entries without a mode still restore as before.

## Device revocation observations (ID-17)

The additive ID-17 `GET /v1/devices/{id}/revocation-reach` read and the SDK's `DeviceRevocationReach` and `DeviceRevocationReachAsync` report exact revocation observations from the responding runtime and its journal. The signed network read requires an operator or `administer` authority.

## Companion pages (READ-05)

READ-05 adds the optional `CompanionResponse.Page` property to expose paging and exact item navigation for supported
renditions. Clients can use `CompanionPage` and `CompanionPageItem` when the runtime supplies them.

## Reviewed interventions and desktop handoffs (REMOTE-04)

REMOTE-04 adds revision checks to the existing pause and run-stop operations, via optional fields on `GoalResponse`,
`GoalActionRequest`, `RunRow` and `RunStopRequest`. Existing callers can omit the new request fields. The four
desktop-handoff operations and their SDK equivalents retain and read a person's desktop tasks on the serving runtime.
Phone-signed interventions use the existing signed-record routes with the format-3 `run-stop-request` type and optional
`goal-status.activeStatusHash` field.

## Remote notification streams (REMOTE-05)

- The optional `Vericairn-Event-Path` response header on `GET /v1/events?delivery=remote` reports the authenticated path as
  `local-network` or `relay`. Older runtimes omit it. `EventVocabulary.RemotePathHeader` names the header, and the nullable
  `EventStreamItem.NotificationPath` property exposes its value for each item from that response.
- `VericairnClient.WatchRemoteNotificationsAsync` follows runtime-selected notifications for the paired device's principal.
  `EventStreamItem.DeliveryUnavailable` reports when delivery settings are unavailable.
  `EventStreamItem.NotificationBacklog` exposes a `RemoteNotificationBacklog` with ordinary and breakthrough totals and
  optional catch-up counts by category.

## Relay tickets and local-network proofs (REMOTE-06, REMOTE-07)

A capable paired client can request a relay ticket during local pairing. The completion authenticates
the returned URL and ticket with the existing transcript MAC. An admitted relay device can renew its
ticket with `GET /v1/relay/ticket`. The paired client and runtime still authenticate each other and
use signed requests end to end over the relay. A ticket expires in at most 24 hours.

`GET /v1/runtime/identity?nonce=<nonce>` also serves the relay profile. `RuntimeIdentityProof`
binds the current connection's certificates and nonce. From FIX-186, a device can request a runtime
clock sample with `clock=1`. The client uses the sample after it verifies the proof. A prepared record
whose time has moved into the runtime's future is refused on signed submission and needs a new preparation.

## Paired connections through a relay (REMOTE-07)

- Paired SDK async operations in 0.9.5 raise `ClientUnavailableException` where 0.9.4 raised `ClientRefusedException` if a
  local-network peer fails TLS screening, a peer answers without proving the paired identity, or the identity proof request
  receives HTTP 429. `OutcomeUnknown` is false when connection setup fails before dispatching the operation.
- `VericairnClient.Transport` identifies the transport selected at construction. For a local-network client it stays
  `local-network` for the client's lifetime. The new `VericairnClient.ConnectionPath` property reports `direct` or `relayed`
  after the client uses a path and is null before a path is known.

## TLS screening on Android and Windows (FIX-164)

`TlsScreenStream.CipherSuites` is null on Android from 0.9.5 (FIX-164), as on Windows; no public signature changes. A TLS setup
failure while pairing or connecting over the local network is an `AuthenticationException` where another exception, such as
`NotSupportedException`, could reach the caller before. A Windows or Android client refuses, with an `AuthenticationException`
before any request, a handshake that ended on a suite outside the local network's list; a Windows client accepted any before.

## Verified Android presence at pairing (REMOTE-12)

REMOTE-12 adds optional `presenceAttestation` to `PairingHello` and `PairingChallenge`, and `androidAttestation` to
`PairingDevice`. `IAttestedDeviceKeyStore` supplies the platform evidence for a newly generated key. The runtime offers
only a request key to a 0.9.0–0.9.4 client, even when its hello asks for a presence device. Update the client to pair a new
presence key. Device lists may report `declared`. In record formats 2 and 3, `presence: declared`,
`presenceVerification: android-key-attestation` and an admission's `androidAttestation` evidence are understood by readers
from 0.9.5. Earlier readers refuse records carrying these additions. Upgrade readers before pairing devices that use them.

## Android presence signer and patch policy (FIX-183)

FIX-183 adds the pairing refusals `pairing.attestation-signer` and `pairing.attestation-patch`. The latter
includes the phone's attested OS patch month. The allowlist and 12-month cutoff apply at new Android presence
enrollment. Previously verified Android devices retain their enrollment under the earlier policy.

In record formats 2 and 3, `developmentBuild: true` on the device body and in the admission's
`androidAttestation` evidence marks verified enrollments that include the approved development signing key. The
field is omitted for enrollments using only the release signing key and for previously enrolled devices. Older
readers that do not know the field refuse records carrying it. `GET /v1/devices` and `devices list --json` return
optional `developmentBuild`.
Status JSON returns optional `developmentBuildDevices` with the identities and names of currently admitted
devices with the marker. The runtime can also derive the display marker for earlier verified enrollments from
their signed attestation evidence. Record validation reports `device.development-build` for an invalid device
marker and `admission.attestation-development-build` when the admission marker is invalid or disagrees with the
device record.

The optional pairing hello member `developmentBuildRecords` and challenge member `developmentSignerSha256`
enable the signed marker on new enrollments using the development signing key. The runtime returns
`pairing.attestation-signer` when the attestation identifies the development signer and the client did not
advertise support for the marker. The challenge transcript is unchanged when the digest is absent.

In `vericairn devices list --json`, `presence` and `purpose` now follow `admission` and `heldHere`. The optional
`developmentBuild` member appears last.

## Live-clock reminders (WATCH-04)

`AttentionNotice.reminder` is optional and appears only for persistent live-clock reminders.
`AttentionResponse.retainedMissedReminderKeys` is optional and supports pruning local missed-alert claims.
`due` events use the existing event envelope and audience check. The canonical status JSON
retains its record-derived time basis. A paired device can recheck the optional
`occurrence` from the Remote event envelope on the existing event-by-key read.

## OAuth token mode (MCP-04)

MCP-04 adds the local-socket authorization operation `POST /v1/runtime/mcp/authorize`. In the daemon's published endpoint,
`publicMcp` holds the listener details while serving and is `null` otherwise. `publicMcpFailure` holds a reason and remedy
when startup fails and is omitted otherwise.
The OAuth listener is a separate surface. Record format 3 gains the exclusive, unattended `token` device profile for an
agent or service. Its device purpose is `signing`. No records carry an approval code, authorization code or bearer credential.

## Public MCP through a relay gateway (REMOTE-10)

An owner's relay can forward public HTTPS and TLS-ALPN-01 to the runtime's stable registered name.
The owner's runtime serves OAuth and retains the TLS certificate key. See the
[public MCP gateway configuration](cli.md#public-mcp-through-a-relay-gateway-095).

## Stateless MCP (MCP-06)

MCP `2026-07-28` results carry `resultType`. Discovery, lists and resource reads carry private, zero-TTL cache metadata. Modern HTTP POSTs carry version, method and any required name header. They must explicitly accept both JSON and SSE or receive `406`. They create no MCP session. GET and DELETE naming `2026-07-28`, or carrying neither a version nor a session ID, receive `405` with `Allow: POST`. The earlier revision retains its initialization, session and result shapes.

## Reader and runtime versions

The generic reader advances from `vericairn.records/readers/12` to
`vericairn.records/readers/14` through RUN-06 and RUN-08. The generator id
`vericairn.records/items` and contract version 1 are unchanged.

The build uses .NET SDK 10.0.405. The self-contained archives embed the .NET and ASP.NET Core 10.0.16 runtimes
from the December 8, 2026 security release (FIX-199). The packages continue to target `net10.0`.
