# Run an estate under the holds, reads and sends rule

From 0.9.5, the worker checks what an agent run **holds**, what outside text it **reads** and where it can
**send**. It refuses when the run can send and its exposure includes both holds and reads. It makes that decision
from records, workspace history and launcher qualifications. An unknown fact counts as present. Estate policies
can narrow tools and record reach. A grant or custody exception cannot waive this rule.

## Read the evidence

| Fact | Sources the worker checks |
| --- | --- |
| **Holds** | A private or unresolved workspace or estate repository, private inputs and record reach, credentials named by the brief or reserved step, browser sign-in, and same-user file and key reach where exact-version confinement is unproved. A read-only credential still counts as held. |
| **Reads** | Pinned conversation, retained web and exchange text, inputs from exposed or unknown writers, outside-derived records or retained text on disk within reach, uncovered Git commits, web tools and browser tools. An unknown repository or history is counted. |
| **Sends** | Web or browser tools, an unconfined shell, a credential with write or unspecified access, and a flow effect's own route in a step preview. The inference route remains governed by execution policy. |

The worker follows exact record pins, step inputs and producing assignments, including review findings returned to
an author. It takes the union of holds and reads that reach a step through those inputs. A cycle adds each source
only once. The receiving step's own tools and credentials supply its sends. An unresolved pin counts as both a hold
and a read. An unresolved credential named for use also counts as a send. Dependency restores and outside text in
unregistered clones, caches or downloads appear as an exposure label. The worker does not inventory their bytes.
Complete accounting across sub-flows, path transitions, and browser and store routes is **planned**.

A run without confined file reads can reach what the worker's operating-system user can read, including the estate
clone, other clones, private state and harness sign-ins. The worker counts outside originals and outside-derived
records on disk for that run. It also checks retained public-web originals and outside-derived progress claims
within unconfined reach. A workspace in the estate repository counts its outside-derived records even with
confined reads or brief MCP reach. A sparse checkout leaves Git objects in reach. The worker starts each
launch from its branch's committed head in an isolated checkout and runs the configured setup again. Preserve
earlier uncommitted work before restarting. Estate-source folder snapshots and separate operating-system
identities for reading runs are **planned**.

An unconfined reading run stays open from intent until a person reconciles it, even after worker settlement.
Its intent lists device identities from the machine's inventory, including people's keys and keys of other estates.
Key custody evidence alone leaves the machine's devices listed if the run can reach a local socket or start the
CLI. A write observed from a listed device during the interval is outside-derived and cannot cut a hand-off.
Revoking a qualification can reopen a reading interval and restores the intent's machine inventory from the
start of the run. The runtime keeps positive write-time evidence by exact record hash and derives it again on reads.

The inventory checks the active home, platform and XDG defaults, registered homes and native key stores.
Open an estate for writable runtime use in each non-default home to register it, including a home beneath a linked
folder. A key can escape inventory if the registry loses its only entry for that home. An unknown unattended
key from another estate needs classification through a device rotation there. A key or registry directory with
more than 4,096 entries, an unreadable known directory or an unreadable native store refuses launch and names
the path or store. Restore access or use an operating-system account whose custody the worker can inventory.

Any session the runtime did not launch has unknown exposure, including ordinary stdio and signed or OAuth
MCP connections.
Its MCP writes and an agent's writes outside a bound run count as outside-derived. For a person's or service's MCP
session, that provenance lives in this runtime's live store under `mcp-session-write:<id>:<hash>` and in its
local write receipt. The signed record carries no session marker. Other runtimes can independently derive
an agent's unbound origin.
The local MCP bridge supplies the voluntary `Vericairn-Mcp-Scope` marker to request the session rules. The header
identifies the request as MCP and conveys no authority or proof of a run binding. A same-user caller can omit it.
The local SDK can keep an opaque session marker for exact readback of that session's own attempts. Over
network MCP, exact attempt readback checks the requesting device and the recorded signature.

General MCP lists, searches and derived views use the caller's visible records. Status, check, progress, policies,
documents, events, goal lists and details, goal progress, goal due, release submission checks and release bases
omit or mark withheld evidence. A release basis with withheld evidence reports `withheld: true`. An exact
withheld subject can refuse. Events can still report visible identities and generated state. A session can read
its own observed attempt by exact id and can read its work order's brief with any withheld material named.

A brief or context package lists each withheld original in its selection by exact reference and pin. This includes
withheld related records, envelope links, prepared-run device references and explicitly named optional sources.
Any withheld original leaves the selection incomplete. A withheld record's body cannot select further records or
documents. When the original is a withheld document revision, its entry names only the revision record and its
pin. That pin retrieves the record, and the package provides no pin for the document bytes. Template rendering
uses `contextPins` for permitted originals and identifies withheld reachable originals. A bound server's own
device remains visible as typed identity and admission metadata for tool authorization when its authored device
record is withheld.

A launched run can read an allowed exact context pin subject to its binding and exposure. The runtime accounts
for outside and private reads before serving them, including private material that a run reads through a list.
The run's own observed writes remain addressable under its brief. A request for outside words that a session
cannot receive, or that would bring a run to holds, reads and sends, returns `mcp.exposure`. A direct record
read refused on the marked local MCP path answers HTTP 403. The context read carries its refusal in the
response's problem field.

## Preview and act on a refusal

The worker checks the device custody available to its operating-system user, including keys for other estates.
A person's unattended signing key, an unclassified unattended key or an inventory it cannot verify can refuse a
launch. Move the worker to an operating-system account without that key, or move the person's key into supported
custody that enforces presence. The worker rechecks custody at intent and before dispatch. A sponsor's custody
exception leaves the launch guard in force.

1. Use `goal propose --check` with the proposal and intended repository to inspect the input verdict and
   reachable steps before writing a goal. Run `vericairn goal step <goal> --by <principal> --check` with the
   repository, branch and launcher choices the
   dispatch will use. It presents routing, the proposed brief, sourced exposure, reviewed hand-offs, labels,
   verdict and any unprobed evidence. It applies the same signed Git configuration review checks as launch.
   A refusal exits nonzero. The check signs, records and dispatches nothing.
2. With `vericairn --json goal step ... --check`, save the report and pass it as `--basis <file>` to `goal step`
   with the same choices and without `--check`. The basis covers routing, grants, revisions, the target head and
   configuration. The dispatch rechecks it before acting. Launch also rechecks current exposure at intent and
   immediately before dispatch. If the basis changes, preview again. A reading step cannot route to a live session.
3. Inspect Workbench's **Goals** run cards, also available in `goal next --json`. Steps that can still run get a
   sample of up to four exposure facts per kind with full counts. A launched route without the intended repository and
   configuration shows an unprobed verdict. Use `goal step --check` for the complete preflight. To page through
   all facts of one step or recorded run, run `vericairn --json goal next <goal> --exposure-step <step-key-or-run-id>`
   and use `--exposure-offset` with the returned `nextFactOffset`. The default cards show the latest recorded run
   per step with its state, exposure and audit signals. A terminal run can still have an open reading interval.
   Use `vericairn --json worker runs` for all recorded admission facts and hand-offs.
4. Read `status` or `worker runs` for open reading intervals by worker installation, recent local refusals and
   recorded exposure stops. Use `status --run-history` to include historical run exposure. Older runs can have
   an unknown installation and unavailable admission evidence. Whether an interval is open can depend on this
   runtime's retained exit observations and read markers. Workbench and Remote use the same open intervals.
   Remote shows the stop's exact operation and request when available and reports a stop it cannot render. The
   addressed operator can clear a recorded stop with an authentic, verified-presence close of the exact request
   or a valid terminal operation revision with clean locally observed origin. Divergent or unreadable record
   lines leave the stop visible. Duplicate identifiers can leave the facts unavailable while the original
   request and operation references remain visible. Reconcile both lines before recording a close or terminal
   revision. For a stopped checked push, pull request opening or merge, have the addressed operator review
   the exact request and sign `vericairn operator done <request-revision> --by <operator-id>` with verified
   presence on the runtime that will dispatch. Then use
   `vericairn changes observe --operation <stopped-operation> --by <operator-id> --resume`.
   The runtime rechecks the pinned intent and applies the usual scan and merge gates, including a current
   range review when required. To abandon the intent, use
   `vericairn changes observe --operation <stopped-operation> --by <operator-id> --cancel "<reason>"`.

| Refusal | What to do |
| --- | --- |
| `operation.exposure` | The combination is present, or a named repository instruction file lacks its passing human review. Inspect each source. Cover uncovered commits with a repository range review or baseline, remove outside inputs or sending tools the run can do without, remove write credentials, or use qualified confinement. Where instruction bytes are the cause, render and review them before retrying. |
| `operation.exposure-unknown` | An exposure category depends on unknown evidence, the instruction inventory cannot be verified, the checkout or basis changed, or the required qualification or run binding is unavailable. Resolve the named source or scope, repair and register the clone, admit a run device where required, or preview the changed basis again. A missing fact remains counted. |
| `operation.triage-scope` | Give the triage run a public workspace, a bound run device and read-only tools. Remove credentials, retrieval and outward effects. Choose a launcher with a usable shell-less read-only set. |
| `mcp.exposure` | A session requested outside text, or a bound run would add a read or hold that would put all three facts in its exposure. Use an admitted run with permitted scope and the exact context pin. |

A workspace provider without the required Git history and instruction inspection methods returns
`operation.workspace-contract`. Select the built-in Git provider or upgrade the adapter to
`vericairn.workspace/2` with both instruction checks. Other admission gates, including custody, still apply.

A public estate push checks the range it carries and refuses when it contains outside-derived or unverified
records. Keep the refused records out of the published range. In 0.9.5 the runtime records exposure at intent
and stops checked pushes, pull request openings and merges, release dispatch, package intents, and progress
refreshes and comments when they hold private material and read outside text. The exposure stop applies in
every operating mode. 0.9.6 has no autonomy setting. A direct Git or provider operation is outside these
runtime checks.

Conversation provider writes are planned in OPS-10, advisory publication in CODE-67, CODE-68 and PROC-17,
exchange exports in CODE-48 and PROC-13, flow effects in GOAL-10, live-store applies and restores in CODE-64,
and scheduled-post arming in DIST-22 and PROC-15. Custody storage and neutral public titles for outside-derived
text are planned in CODE-25 with conversation intake.

## Choose the run tools and record reach

Set `toolSet` and `recordReach` under the execution policy's `restrictions`. The runtime intersects restrictions
from configuration, goal and assignment. Combining `edit` with `retrieval` yields `read-only`.

| Tool set | Required boundary |
| --- | --- |
| `standard` | The selected launcher's qualified ordinary inventory. An unconfined command channel counts as sending. |
| `read-only` | File reads and searches. Claude Code removes Bash, Write and Edit. Codex keeps a command tool, so its narrower sets require confinement and are refused in 0.9.5. |
| `edit` | Adds file writes to the read-only set. It requires verified write confinement and is refused on both shipped launchers in 0.9.5. |
| `retrieval` | Adds permitted web retrieval, which counts as reads and sends. The exact brief must authorize it. The shipped launchers refuse this set in 0.9.5. |

| Record reach | What it can serve |
| --- | --- |
| `estate` | Ordinary allowed estate views, subject to the outside-text withholding rule. |
| `brief` | The retained brief, its exact pins and projections, and the run's observed writes. It requires a bound run device. |

Create a dedicated agent device with `devices create --purpose run` using the embedded or local-socket profile,
then admit it separately. The worker associates its owner-only MCP ticket with the run, principal and device.
The local bridge authenticates with the `Vericairn-Run-Mcp` header. Its health response identifies the verified
`boundRun`. Supplying only a run id leaves an ordinary session. The binding stops serving at exit or settlement.
A bound server cannot subscribe to resources or use operator-only tools. An invalid or ended binding gives
`mcp.binding`. An operation outside the run's brief reach gives `mcp.record-reach`. Settlement and reconciliation
remove the ticket after the terminal write. A same-user process with read access to the ticket can present it.

The runtime attributes bound writes only when the named principal and signing device match. Terminal settlements,
including cancellations, carry a capped exact write list and a count when observed. A damaged or unreadable
write log reports `writtenObserved.complete: false`. Outside and private reads show up as `outside-read` and
`private-read` signals. An estate-reach run without a binding uses ordinary agent signing, whose writes have
unknown session exposure. Requiring a run device for estate reach and unattended device issuance and admission
are **planned**.

A triager assignment or a step pinning a conversation observation is narrowed to triage where the routing records
identify it. Its built launch gate requires a public workspace, a bound run device, read-only tools and no
credentials, retrieval or sends. In people mode a person handles triage. Conversation and reporter-reply triage
intake, its `triage_record` write and reply draft custody are **planned in CODE-25 to CODE-27**. Read-only tokens
are **planned for 0.9.8 (ID-18)**. The provider will request a read-only installation token scoped to the item's
repository, hold it inside the provider call, and refuse provider writes.

Use `vericairn worker qualify --launcher <launcher> --by <principal>` to run the reach and confinement probes
supported by the launcher. The confinement probe observes reads and writes beyond the workspace and run
temporary directory, local sockets or named pipes, starting the Vericairn CLI, a worker-owned loopback listener
and platform key custody. It exercises built-in file tools as well as the launcher's command boundary using a
deterministic local responder. It uses disposable key-custody canaries for the applicable platform's key folder,
macOS Keychain and Secure Enclave, Windows CNG or Linux Secret Service.

A denial counts as blocked when the controls reach the same canary before and after the confined attempt.
Missing or ambiguous observations stay unknown. An ordinary qualification can record reachable or unknown
channels and the launcher remains unconfined. Add `--confinement` to require every channel to be observed blocked.
The refusal names the channels it could not establish. Claude Code's current probe cannot exercise its Bash
boundary on Windows, so its confinement check refuses on that platform.

The probe digests bind observations to the exact launcher version, platform and configuration. In 0.9.5 the native
Claude Code and Codex launchers offer diagnostics only. `--confinement` refuses for either launcher.
No shipped launcher receives confinement credit even when a diagnostic channel reports blocked. Each channel probes one
fixture, and the probe trusts the exact harness binary to relay its output. The probes have been exercised with
test stand-ins. OPS-25's live observations are diagnostics. A confinement redesign is **planned in RUN-10**.
The admission path for an eligible adapter requires a matching qualification and can repeat a fresh local
observation in the prepared launch boundary. An instruction-file refusal comes before any such probe.

The worker's retrieval path has a public-web allowance for an eligible adapter. Nonpublic tool URLs and
network activity outside the allowance remain critical. The URL observation does not resolve DNS or follow
redirects. On a run relying on confinement, a network, scope-read or
credential signal stops the run and leaves the qualification unverified until a newer qualifying probe. Retrieved
text is outside text. A settlement retains source metadata and hashes. The original bytes stay in run custody
and may be retrieved only by exact pin through a bound run, even on an otherwise ordinary local API request.
Use `worker runs --json` to find `retainedSourcePins` in a settlement's row. For an interim work-progress
claim, the progress read supplies a `claimPin` even when it withholds the claim's text. A context pin gives the
identity and byte hash of an original. Pass it to `context_read` on the bound MCP server. The runtime checks
reach, exposure and availability before serving it. A changed interim claim or missing retained bytes cannot
satisfy an earlier pin.

## Review a hand-off

A reviewed hand-off in 0.9.5 covers a repository range or passes a declared typed projection. Reviewed
instruction files have their own exact-byte gate. For commit coverage, a cut is a passing review of the exact
repository revision and canonical rendering, signed by a person with an admitted device that verifies presence.
The runtime that uses the cut keeps a local write receipt for the exact signed record. Exact record references
and local write order can show that the review fell outside a reading run's open interval. The receipt works
with the embedded runtime and outlives the event journal.
Imported reviews without local write evidence, agent reviews and reviews signed with unattended keys cannot cut.
Changing the reviewed bytes or range requires a new review. A damaged receipt clock blocks all estate record
writes. The refusal identifies the attempted record. Stop writers and follow the receipt-clock repair
procedure before retrying. [Worker and launcher guide](software.md#coding-agents-the-worker-and-its-launchers)

A reading interval closes automatically only when the pinned qualification verifies blocked machine key custody
and the intent establishes that local signing is out of reach. Local signing is blocked when the qualification
blocks sockets and the CLI, or the admission facts from that qualification show same-user file reach absent
under the admitted tools. The runtime also needs the worker's local receipt of the observed exit for that intent.
The terminal revision must use the same authentic supervising device signatures as the intent. Those devices
must be unlisted and distinct from the run device. No shipped launcher can satisfy these conditions in 0.9.5.
Reconcile the reading interval after settlement.

A legacy run recorded before 0.9.5 can lack an exposure record and a device inventory. While it is
unreconciled, any signing device can fall within its possible read interval, so a later instruction review
cannot count. Reconcile the ended run, then record a fresh review from a session with clean provenance.
If the order of an earlier signed record relative to a legacy interval remains unknown, its provenance
continues to count as outside-derived. Steps reading those records can go to a person or an admitted run
with the right restrictions. Range reviews and a baseline cover repository commits. In 0.9.5 a person can
also cut an individual record by signing a rendered review of its exact revision with verified presence.

Use `worker runs` to check for open reading intervals. If the harness is still active, use
`worker stop <run> --by <principal>` and wait for settlement. `worker settle <run> --by <principal>` can recover
an unrecorded settlement from a retained exit observation.

Preview the eligible batch on the worker's runtime. Review the exact terminal revisions, exit observation
authors, liveness results and open count.

```sh
vericairn run reconcile --settled --check
vericairn run reconcile --settled --connection <connection-id> --check
```

The first command previews locally. A paired CLI connection can preview remotely. The runtime accepts an
eligible settlement regardless of its author once it establishes that the recorded boundary is gone on
the worker's machine. From 0.9.7 on Linux, the worker records the kernel start tick, boot ID, PID
namespace, and reader's boot-time offset. The worker keeps a verified pidfs inode for the
unreaped harness child it owns even without a readable stat. It keeps a valid tick if a repeat
descriptor lookup fails and leaves the inode unset in that case. On 64-bit Linux it retains a
stable pidfs inode when it can verify one. A verified inode that matches the retained inode on
the same boot in a verified common PID view establishes that the original process is alive when
paired with a valid live `/proc/<pid>/stat` reading. Inode lookups before and after the stat must
agree. Comparable start ticks must match. The paired inode and live stat suffice if the retained
tick is missing or the boot-time offsets differ or are unavailable. Different verified inodes in
that boot and PID view prove reuse even without readable stat, at equal ticks, or with incomparable
offsets. Different ticks can establish reuse when both boot IDs are known and the boot-time offsets
match. Equal ticks with an unavailable discriminator or a conflicting boot ID leave identity
unresolved, as do conflicting comparable ticks for the same verified inode. macOS and Windows
reconciliation still uses the exact retained UTC start when recorded, the launch-time check when
unrecorded, and the native group or job rules.

Proven Linux PID reuse in the same PID view establishes that the original group is gone.
Reconciliation also uses a valid retained boundary exit together with independently established
reuse. Lost-supervisor observation and ordinary supervision share a whole-thread-group exit check
for present processes whose leaders show exit. On Linux x64 and arm64 it can call the kernel
through libc's generic system call entry point when the named `pidfd_open` wrapper is unavailable.
If the descriptor open fails, a readable stat for that process must show a terminal leader state
and exactly one thread in field 20 in the same reading. An open descriptor must be ready to
confirm exit. With no usable stat, the ready descriptor itself must carry the retained verified
pidfs inode on the same boot and in the verified PID view. Ordinary supervision still uses the
child wait for its owned root. A whole-process exit or absence alone still requires a group check.
A legacy Linux snapshot cannot prove that its wall clock ran continuously. A UTC start or the launch
time therefore cannot establish reuse. Process or group absence or exit requires proof that the
retained PID numbers belong to the reader's PID view. Legacy state without that proof leaves the check
unresolved. A process that escaped tracking is outside the check, and a hostile same-user process
can change the worker's `state.json`. A live or unresolved boundary stays out of the batch.

On macOS and Windows, lost-observation recovery still applies the five-second launch-time check
to the supervisor and harness. macOS checks for group absence, and Windows checks the supervisor
before relying on job closure. The local presence guard uses the launch-time check for the harness
and numeric liveness for the supervisor. If the launch time is missing or unparseable or the
harness PID is missing, the guard checks the supervisor alone.

In 0.9.5, sign on the runtime's Mac with the Secure Enclave helper. Create the person's presence-required
device there without pairing, after the runs started, and have it admitted. Confirm that every open
unconfined reading run leaves that device unlisted, then sign the batch over the local socket. If signing
returns `run.reconcile-device`, check that the person's signing device has verified presence, is admitted
and is unlisted by every open unconfined run.

```sh
vericairn devices create --principal <person-id> --name "Run reconciliation" --custody secure-enclave --presence
vericairn devices admit <new-device-id> --by <operator-id> --note "Sign run reconciliation with presence."
vericairn run reconcile --settled --by <person-id>
```

The runtime repeats the liveness check around signing. One verified-presence signature closes the pinned runs
for every reader, including readers without this runtime's receipts or write stamps. Later intents preserve
earlier closures with exact hand-off pins. An unrelated device listing whose order a reader cannot establish
can still overlap the closure.

For a paired SDK client, authenticate as a request device for the same person. Use `RunReconcileAsync` to
preview and `DeviceSignedRecords.ReconcileRunsWithPresenceAsync` to sign with the presence device enrolled
on the Mac. At the API boundary, POST to `/v1/runs/reconcile` with the exact `settlements` and
`presenceDevice` and submit the signed preparation to `POST /v1/records/signed`. An ordinary paired CLI
connection declares presence and cannot sign the batch.

When automatic process evidence remains unresolved, independently confirm that the whole boundary exited.
Through a paired request device for the same person, use `DeviceSignedRecords.WriteWithPresenceAsync` with
that same locally enrolled Mac presence device to supersede the current operation with a terminal revision.
Keep the exact subject and recorded facts, and explain how you verified exit in `reconciliation`. This
individual decision preserves any extra local presence checks that apply while a local observation remains
unresolved.

The runtime also accepts verified Android presence signatures on batch and individual reconciliations
through the SDK, subject to the same checks on the signer and open runs. Use the SDK or the desktop command line
for run reconciliation and instruction-file review.
On Linux and Windows, `devices create` cannot create a verified-presence device.

### Establish one baseline

A baseline accepts a repository's history through the exact head observed at registration or at the release upgrade
that introduces exposure admission. Use the repository's current resource id and a clone registered on the
runtime's machine. Adopted repository history reads until covered, just as other uncovered history does.
A setup plan and an agent review supply no baseline.

```sh
vericairn --json sources render-review <resource-id> --head <head-commit>
```

If you do not know the captured head, start with the clone's current full commit id from
`git -C <registered-clone> rev-parse HEAD`. If it differs, the refusal names the captured commit.
Repeat the command with that commit as `--head`.

A machine can cut a baseline only if it captured the head. A clone registered before 0.9.5 can lack a
capture if its machine received the upgraded estate by sync. For an already registered clone with no
capture, 0.9.6 provides no way to establish the baseline on that machine. Use a runtime that captured
the head for work that needs the baseline, and record the review there. The review needs local write
evidence, so syncing it cannot clear the history on the machine that lacks the capture. A `--base`
range review leaves the base and its ancestors uncovered by that review.

The output includes the `subject`, `range`, canonical `rendering` and `renderedHash`. The baseline range has
`head` and `root`, plus the normalized `remote` when the resource has one. Record a passing review using those
exact values. Use `operator` for an operator reviewing another author's resource or `self` for the person who
authored the resource, subject to the estate's signing authority. For example, after inspecting the rendering,
save a body like this as `review.json`, inserting the exact values from the output.

```json
{
  "independence": "operator",
  "outcome": "pass",
  "summary": "Accept the repository history through the rendered head.",
  "findings": [],
  "range": { "head": "<head-commit>", "root": "<root-commit>", "remote": "<rendered-remote>" },
  "renderedHash": "<rendered-sha256>"
}
```

Omit `remote` for a local repository when the rendered range omits it.

```sh
vericairn records new review --by <person-id> --subject <rendered-subject> --body review.json
```

The baseline is bound to root and origin. Re-registering the repository cannot widen the observed head or establish
a second baseline. Record the explicit review to accept it.

### Review later commits and instruction files

After the baseline, render a range with `vericairn --json sources render-review <resource-id> --base <base-commit>
--head <head-commit>`. Inspect each commit's patch, including material added and removed within the range. Use the
same passing-review procedure with the returned `range` and `renderedHash`. Sign through the runtime that
will use the review, with a verified-presence Mac device after checking that no unconfined reading run remains
open on that machine. Phone rendering of commit ranges is **planned**.

The range covers commits reachable from the head outside the base's ancestry. Commits arriving through
unreviewed pushes, merges, sessions or other agent runs remain reads until covered. The worker can give
credit to the exact commit it creates at settlement for a qualified clean edit run. The run reads nothing,
has no sends of its own, and has qualified confined reads. Scope audit, prepared head and the local settlement
observation must qualify. Commits already in the workspace need their own evidence. No shipped launcher in
0.9.6 can qualify for this path.

Review the repository's instruction files separately. The gate recognizes `AGENTS.md`, `AGENTS.override.md`,
`CLAUDE.md`, `CLAUDE.local.md` and `GEMINI.md` by leaf name at any depth. It applies Unicode normalization,
compatibility and case folding. For example, `AGENTſ.md` uses a long s and can open as `AGENTS.md` on APFS.
The worker checks the names the actual workspace volume opens. A referenced file with a recognized name
needs its own review. Harness-specific imports and additional names are outside this inventory.

Run `vericairn sources render-review <resource-id> --head <head-commit> --instructions` to read the quoted
file text. Repeat with `--json` for the exact current resource `subject` and `files` pins. The JSON rendition
includes the original bytes in base64. Copy the pins into a passing review with the usual
`summary` and `findings`. Sign with verified presence and clean write provenance. Choose `operator`, `self`
for an operator who authored any revision of the resource, or `independent-person` for a person who is neither
an operator nor an author of any revision of the resource. A review with `independent-person` cannot carry a
range. On the Mac, use the same `records new review` command as for a range with a body containing `files`.
A new resource revision, instruction path or changed bytes requires a review that covers it.

The runtime accepts a verified Android presence signature on an instruction-file review submitted through
the SDK. It checks the signature and records the review's origin when it accepts the record. Use the SDK or the
desktop command line for instruction-file review and run reconciliation.

The reviewed commit must be in the workspace branch's verified ancestry. Admission refuses when it cannot
audit that ancestry. The inventory requires regular Git blobs. It refuses instruction links, directory links
that escape the workspace, and links whose target type is uncertain, including in ignored directories. An
ordinary file link may point outside the workspace. Admission also refuses instruction files in the workspace
parent or its ancestors through the Vericairn home, or to the filesystem root for a workspace outside that
home. Use an auditable directory chain. Admission rechecks the prepared inventory before setup, after setup,
before intent and before dispatch. The limits are
100,000 tree entries including directories, 128 instruction files, 400 characters per reviewed path, 1 MiB per
instruction file and 8 MiB in total. Correct the path, link, folded-name collision or setup command named in the
refusal. Where checkout conversions change reviewed bytes, remove the conversion from `.gitattributes`
and commit the repair. External workspace providers need both instruction inventory and prepared-check support.

For a format-2 estate, preview `vericairn estate upgrade --to 0.9.6 --check` with the target command line and
apply with `vericairn estate upgrade --to 0.9.6 --by <operator-id>` and add `--one-way` if
the plan requires it. Inspect the single upgrade request covering the committed HEADs of the registered clones.
The migration author signs the first request, including on resumption and for an empty inventory. The runtime
verifies the initial inventory against those committed HEADs. Replacing it requires the migration author's
signature from an admitted presence-required device. Repair any unavailable clone or unreadable entry before
replacing it with exact pins.

Close the request on the runtime that can verify the reviews' local origin. It checks that each registered
clone's current committed HEAD has exactly the listed instruction paths and the same bytes as their verified
pins. An unrelated commit or a branch switch with identical paths and bytes leaves the request closable.
If any file was added, changed, renamed, linked or removed, correct the named problem, keep the original pins
and reviews for unchanged files, update the inventory under verified presence, and review the changed or new
files. Use an empty entry for a clone that now has no instruction files. Write the corrected request body
with the original migration subject.

```sh
vericairn records new operator-request --supersedes <request-revision> --by <migration-author> \
  --subject <migration-pin> --body <file>
```

When every pin has an eligible passing review and the inventories match, the addressed operator can record
`vericairn operator done <request-revision> --by <operator-id>`. If the queue reports a missing local review
receipt, close on the runtime that accepted that review or sign a fresh review here. Other readers can validate
the signed closure from the exact request and reviews without those receipts. A different branch still needs
reviews whose pinned commits satisfy that branch's ancestry check.

### Pass typed values through a flow

Set `projection` on the receiving step's flow input and supply `measures` for the `measure` form. The exact
assignment step input must match the declaration. The runtime derives the typed value for the brief, rechecks the
projection when it records intent and leaves the original out of that input's exposure edges. The projection carries
no free text or authority to open the original.

| Projection | Values passed |
| --- | --- |
| `path` | The one declared transition path taken by a decision step. |
| `outcome` | A verification's enumerated outcome, declared output name and subject hash. |
| `disposition` | The declared disposition of a security triage observation, its id and hash. Conversation-triage dispositions are **planned**. |
| `measure` | Up to eight named integers within their declared ranges, with the observation's hash. |

Reasons, summaries, evidence and agent-chosen references do not pass. A projection id or hash gives no context
pin. If the producer cannot supply the declared typed value, fix the input or its declaration before continuing.
For an outside-derived goal proposal or revision, the runtime allocates ordinal names for new `each` entries
in list order, such as `item-1` and `item-2`. This includes MCP and run-originated goal writes, and people's
writes from a device listed by an open reading run. New instance names are slugs of up to
24 characters. Stored names of up to 100 characters remain readable, a revision can retain them, and existing
assignment bindings survive.

In 0.9.5 the runtime binds rendered reviews, decisions, adoptions, acceptances and stop approvals to
`renderedHash`. It compares the rendering at use and checks its own journal for the review and signature.
Remote displays cuts whose material it can render in full. Both desktop and Remote visibly escape invisible
format characters in the rendering. Ordinary decisions still count as answers. An unrendered answer to an
exposed ask carries the ask's outside exposure, including when the decision predates the upgrade.

## Operate before a launcher qualifies

Check the run's facts and choose a scope that clears the actual refusal. In a private estate, a reading run with
an unconfined shell holds and can send, so the worker refuses it. A shell-less read-only analysis can run where
its other requirements are met. Use people for work the worker cannot admit. In people-only mode a person takes
the steps and the worker launches no agent. The same worker admission applies in people-and-agents and agents
modes.

For repository history, plan on human baselines and exact range reviews. A work order or brief from an unlaunched
agent session remains a read when a run pins it. The checked-change exposure stop applies under grants in
every mode. The public-estate push guard and run admission apply independently. Treating every unlaunched
human session's non-MCP writes as outside-derived is planned. The supported repository review uses the presence
and durable local write evidence described above.

The first-party estate's move to launched runs for outward work, isolated read-only outside intake, and live
launcher qualification is planned in OPS-25. A person can already cut the exact session-written work order
or brief for subsequent eligible work. The [living-document
pass](living-documents.md#holds-reads-and-sends-095) keeps these guide claims tied to the release's evidence.
