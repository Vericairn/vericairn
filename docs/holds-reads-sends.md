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

The worker follows record pins and producing assignments, including review findings returned to an author. Holds
and reads pass along those edges until a qualifying hand-off. At a join it takes the union. Revisiting an already
followed source adds nothing, even along a cycle. The worker labels dependency restores and outside text that no
record inventories. Complete exposure accounting across sub-flows, path transitions, and browser and store
routes is **planned**.

A run without confined file reads can reach what the worker's operating-system user can read. In an estate clone,
that includes outside-derived records even when the agent's MCP server has brief reach. A sparse checkout leaves
Git objects in reach. The worker starts each launch from its branch's committed head in an isolated checkout and
runs the configured setup again. Preserve earlier uncommitted work before restarting. Estate-source folder
snapshots and separate operating-system identities for reading runs are **planned**.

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

Any session the runtime did not launch, including ordinary stdio and signed MCP sessions, has unknown exposure.
Its MCP writes and an agent's writes outside a bound run count as outside-derived. For a person's or service's MCP
session, that provenance lives in this runtime's live store under `mcp-session-write:<id>:<hash>` and in its
local write receipt. It does not travel with the signed record. Other runtimes can independently derive an agent's unbound origin.
The local MCP bridge supplies the voluntary `Vericairn-Mcp-Scope` marker to request the session rules. The header
identifies the request as MCP and conveys no authority or proof of a run binding. A same-user caller can omit it.
The local SDK can keep an opaque session marker for exact readback of that session's own attempts. Token
transport integration is **planned**.

General MCP lists, searches and composed views withhold outside-derived records and omit information that
depends on them. Status, check, progress, policies, documents and events remain readable after an outside-derived
record is written. Events can still report visible identities and generated state. A session can read its own
observed attempt by exact id and its work order's brief when that brief needs no outside original. An exact
composed view can refuse when its required source is withheld, for example when a document section selects an
outside-derived record or a companion renders an outside original. MCP goal detail, standing goal due,
release check and release basis can still refuse when the estate contains an outside-derived record. Use the
filtered common views for orientation and an exact authorized pin when the run needs the original. A bound
server's own device remains visible as typed identity and admission metadata for tool authorization when the
authored device record is withheld.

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

1. Run `vericairn goal step <goal> --by <principal> --check` with the repository, branch and launcher choices the
   dispatch will use. It presents routing, the proposed brief, sourced exposure, reviewed hand-offs, labels,
   verdict and any unprobed evidence. It applies the same signed Git configuration review checks as launch.
   A refusal exits nonzero. The check signs, records and dispatches nothing.
2. With `--json`, save the report and pass it back as `--basis <file>` to `goal step` with the same choices and
   without `--check`. The worker rechecks the basis and admission at intent and before dispatch. A change may
   require a new preview. A reading step is fenced from the live-session route.
3. Inspect Workbench's **Goals** run cards, also available in `goal next --json`. Steps that can still run get a
   sample of up to four exposure facts per kind with full counts. A launched route without the intended repository and
   configuration shows an unprobed verdict. Use `goal step --check` for the complete preflight. To page through
   all facts of one step or recorded run, run `vericairn --json goal next <goal> --exposure-step <step-key-or-run-id>`
   and use `--exposure-offset` with the returned `nextFactOffset`. The default cards show the latest recorded run
   per step with its state, exposure and audit signals. A terminal run can still have an open reading interval.
4. Read `status` or `worker runs` for open reading intervals by worker installation, recent local refusals and
   recorded exposure stops. Use `status --run-history` to include historical run exposure. Older runs can have
   an unknown installation and unavailable admission evidence. Whether an interval is open can depend on this
   runtime's retained exit observations and read markers. Workbench and Remote use the same open intervals.
   Remote shows the stop's exact operation and request when available, and reports a stop it cannot render. An
   authentic closure by an authorized person who meets the cutting-review conditions can clear the display.
   Approval of a rendered exposure stop remains **planned**.

| Refusal | What to do |
| --- | --- |
| `operation.exposure` | The combination is present, or a named repository instruction file lacks its passing human review. Inspect each source. Cover uncovered commits with a repository range review or baseline, remove outside inputs or sending tools the run can do without, remove write credentials, or use qualified confinement. Where instruction bytes are the cause, render and review them before retrying. |
| `operation.exposure-unknown` | A controlling source is unknown, an instruction inventory could not be verified, or the required qualification or run binding is missing. Resolve the named repository, source, visibility, instruction files, credential access, exact-version qualification or bound run device. A missing fact remains counted. |
| `operation.triage-scope` | Give the triage run a public workspace, a usable run device, read-only tools and no credential, web tool or outward effect. Select a launcher able to enforce that inventory. |
| `mcp.exposure` | A session requested outside text, or a bound run would add a read or hold that would put all three facts in its exposure. Use an admitted run with permitted scope and the exact context pin. |

A public estate push checks the range it carries and refuses when it contains outside-derived or unverified
records. Keep the refused records out of the published range. Cutting individual outside-derived records and
the general human approval to release an outward stop are **planned**. Exposure charging
and a rendered human stop are **planned in GOAL-15** for all outward effects, including checked open and merge,
posts, labels, advisories, releases, packages, store actions, exchange exports, scheduled posts and progress
updates. A report in `goal propose` is also **planned in GOAL-15**. Custody storage and neutral public titles for
outside-derived text are **planned in CODE-25** with conversation intake. A direct Git or provider operation is
outside these runtime checks.

## Choose the run tools and record reach

Set `toolSet` and `recordReach` under the execution policy's `restrictions`. The runtime intersects restrictions
from configuration, goal and assignment. Combining `edit` with `retrieval` yields `read-only`.

| Tool set | Required boundary |
| --- | --- |
| `standard` | The selected launcher's qualified ordinary inventory. An unconfined command channel counts as sending. |
| `read-only` | File reads and searches. Claude Code removes Bash, Write and Edit. A launcher that keeps its shell, including Codex, requires proven command and file confinement to use this narrower set. |
| `edit` | Adds file writes to the read-only set. It requires a write confinement qualification. |
| `retrieval` | Adds permitted web retrieval, which counts as reads and sends. The exact assignment brief must authorize it. |

| Record reach | What it can serve |
| --- | --- |
| `estate` | Ordinary allowed estate views, subject to the outside-text withholding rule. |
| `brief` | The retained brief, its exact pins and projections, and the run's observed writes. It requires a bound run device. |

Create a dedicated agent device with `devices create --purpose run` using the embedded or local-socket profile,
then admit it separately. The worker associates its owner-only MCP ticket with the run, principal and device.
The local bridge authenticates with the `Vericairn-Run-Mcp` header. Its health response identifies the verified
`boundRun`. Supplying only a run id leaves an ordinary session. The binding stops serving at exit or settlement.
Settlement and reconciliation remove the ticket after the terminal write. A same-user process with read access
to the ticket can present it.

The runtime attributes bound writes only when the named principal and signing device match. Terminal settlements,
including cancellations, carry a capped exact write list and a count when observed. A damaged or unreadable
write log reports `writtenObserved.complete: false`. Outside and private reads show up as `outside-read` and
`private-read` signals. An estate-reach run without a binding uses ordinary agent signing, whose writes have unknown session
exposure. Requiring a run device for estate reach and unattended device issuance and admission are **planned**.

A triager assignment or a step pinning a conversation observation is narrowed to triage where the routing records
identify it. Its built launch gate requires a public workspace, a bound run device, read-only tools and no
credentials, retrieval or sends. In people mode a person handles triage. Conversation and reporter-reply triage
intake, its `triage_record` write and reply draft custody are **planned in CODE-25 to CODE-27**. Read-only tokens
are **planned for 0.9.6 (ID-18)**. The provider will request a read-only installation token scoped to the item's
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

The probe digests bind the evidence to the exact launcher version, platform and configuration. Admission
repeats a fresh local observation for a matching native qualification in the prepared launch boundary.
An instruction-file refusal is returned before the worker runs a confinement probe. The probes have been
exercised with test stand-ins. Live qualification of installed launchers on macOS, Linux and Windows, with
independent review, is **planned in OPS-25**.

An admitted `retrieval` run may use its public-web allowance on public sources. Nonpublic addresses and network
activity outside the allowance remain critical. On a run relying on confinement, a network, scope-read or
credential signal stops the run and leaves the qualification unverified until a newer qualifying probe. Retrieved
text is outside text. A settlement retains source metadata and hashes. The original bytes stay in run custody
and may be retrieved only by exact pin through a bound run, even on an otherwise ordinary local API request.
Use `worker runs --json` to find `retainedSourcePins` in a settlement's row. For an interim work-progress
claim, the progress read supplies a `claimPin` even when it withholds the claim's text. A context pin gives the
identity and byte hash of an original. Pass it to `context_read` on the bound MCP server. The runtime checks
reach, exposure and availability before serving it. A changed interim claim or missing retained bytes cannot
satisfy an earlier pin.

## Review a hand-off

For commit coverage, a cut is a passing review of the exact repository revision and canonical rendering, signed by
a person with an admitted device that verifies presence. The runtime that uses the cut keeps a local write receipt
for the exact signed record. Exact record references and local write order can show that the review fell outside
a reading run's open interval. The receipt works with the embedded runtime and outlives the event journal.
Imported reviews without local write evidence, agent reviews and reviews signed with unattended keys cannot cut.
Changing the reviewed bytes or range requires a new review. A damaged receipt clock blocks all estate record
writes. Stop writers and follow the [receipt-clock repair procedure](software.md#coding-agents-the-worker-and-its-launchers)
before retrying. The refusal identifies the attempted record.

A reading interval closes automatically only when the pinned qualification verifies blocked machine key custody
and the intent establishes that local signing is out of reach. Local signing is blocked when the qualification
blocks sockets and the CLI, or the admission facts from that qualification show same-user file reach absent
under the admitted tools. The runtime also needs the worker's local receipt of the observed exit for that intent.
The terminal revision must use the same authentic supervising device signatures as the intent. Those devices
must be unlisted and distinct from the run device. A terminal revision alone leaves an unconfined reading
interval open.

A legacy run recorded before 0.9.5 can lack an exposure record and a device inventory. While it is
unreconciled, any signing device can fall within its possible read interval, so a later instruction review
cannot count. Reconcile the ended run, then record a fresh review from a session with clean provenance.
If the order of an earlier signed record relative to a legacy interval remains unknown, its provenance
continues to count as outside-derived. Steps reading those records can go to a person or an admitted run
with the right restrictions. Range reviews and a baseline cover repository commits. Individual record cuts
are **planned in GOAL-15**.

Use `worker runs` to check for open reading intervals. If the harness is still active, use
`worker stop <run> --by <principal>` and wait for settlement. `worker settle <run> --by <principal>` can recover
an unrecorded settlement from a retained exit observation.

Use `vericairn run reconcile --settled --check` on the worker's machine to preview the eligible batch. The
preview shows the exact terminal revisions, the author of each exit observation, process liveness and the
total open count. The runtime checks the worker-recorded process identities and start times. It can use an
eligible terminal revision regardless of who wrote it. Older runs qualify when their retained process
observations suffice. A process that escaped the worker's tracking is outside the liveness check.

Confirm the exit observations, then use `vericairn run reconcile --settled` over the local socket. The
runtime repeats the liveness check around signing. One admitted person's verified-presence signature covers
the exact batch. Their device must be unlisted by every open unconfined reading run. The signed observation
closes the pinned runs for every reader, including readers without the worker's local receipts or write stamps.
Later intents preserve earlier closures with exact hand-off pins. An unrelated device listing whose order a
reader cannot establish can still overlap the closure.

A paired client can preview with `vericairn run reconcile --settled --connection <id> --check` and prepare the
batch with `vericairn --json run reconcile --settled --connection <id>`. A verified Android presence device
can sign the prepared observation and submit it through the [paired-device API](remote.md#keys-and-custody).
iOS declares presence and cannot sign this batch. SDK clients use `RunReconcileAsync` and
`DeviceSignedRecords.ReconcileRunsWithPresenceAsync`. At the API boundary, POST to `/v1/runs/reconcile` to
preview, then prepare with the exact `settlements` and `presenceDevice`. Sign the returned `prepared` record
on the phone and submit it through `POST /v1/records/signed`. The runtime rechecks the batch and device.

If the runtime cannot establish that the recorded processes are gone, confirm the harness exited and reconcile
the run individually. From an unlisted verified-presence device, use
`records new operation --by <person> --body <file> --subject <subject> --supersedes <current-revision>`.
Keep the original subject and facts. Explain how you confirmed the exit in `reconciliation`. A paired Android
presence device can sign that revision through `DeviceSignedRecords.WriteWithPresenceAsync`. Sign repository
range reviews through the runtime that will use them with a verified-presence device clear of open exposure.
The verified Android path for instruction-file reviews is described below. Phone rendering of ranges and
general exposure stop approvals remains **planned**. Windows presence is **planned in ID-03**.

### Establish one baseline

A baseline accepts a repository's history through the exact head observed at registration or at the release upgrade
that introduces exposure admission. Use the repository's current resource id and a clone registered on the runtime's machine. Adopted
repository history reads until covered, just as other uncovered history does. A setup plan and an agent review
supply no baseline.

```sh
vericairn --json sources render-review <resource-id> --head <head-commit>
```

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
same passing-review procedure with the returned `range` and `renderedHash`. That review covers only the commits
reachable from the head that are outside the base's ancestry. Commits arriving through unreviewed pushes, merges,
sessions or other agent runs remain reads until covered. A qualified clean edit run reads nothing, has no sends of
its own, and has qualified confined reads. The worker can cover the exact commit it creates for that run when the
scope audit, prepared head and local settlement observation qualify. Commits already present in the workspace
need their own evidence.

Review the repository's instruction files separately. The gate recognizes `AGENTS.md`, `AGENTS.override.md`,
`CLAUDE.md`, `CLAUDE.local.md` and `GEMINI.md` by leaf name at any depth. It applies Unicode normalization,
compatibility and case folding. For example, `AGENTſ.md` uses a long s and can open as `AGENTS.md` on APFS.
The worker checks the names the actual workspace volume opens. A referenced file with a recognized name
needs its own review. Harness-specific imports and additional names are outside this inventory.

Run `vericairn --json sources render-review <resource-id> --head <head-commit> --instructions` and inspect the
rendering. Use the exact current resource `subject` and `files` pins in a passing review with the usual
`summary` and `findings`. Sign with verified presence and clean write provenance. Choose `operator`, `self`
for an operator who authored the current resource revision, or `independent-person` for a person who is neither
an operator nor an author of any revision of the resource. A review with `independent-person` cannot carry a
range. A new resource revision, instruction path or changed bytes requires a review that covers it.

A verified Android phone can sign the review on its own presence key. Inspect the same rendering and have a
paired client show the prepared review and its exact pins, then sign and submit with
`DeviceSignedRecords.WriteWithPresenceAsync`. The runtime verifies the phone's Android key attestation
and records the review's origin when it accepts the record. A review recorded this way can settle the upgrade
request. A Mac can sign through the runtime from a verified-presence device clear of open exposure.

The reviewed commit must be in the workspace branch's verified ancestry. Admission rechecks prepared bytes
before setup, after setup, before intent and before dispatch. The inventory requires regular Git blobs, paths
that can be represented safely and no Unicode-folded path collisions. Limits are 100,000 tree entries,
128 instruction files, 1 MiB per instruction file and 8 MiB in total. Repair the source named in any refusal.
Where checkout conversions change reviewed bytes, remove the instruction file's conversion from `.gitattributes`
and commit the repair. External workspace providers need both instruction inventory and prepared-check support.

For a format-2 estate, preview `vericairn estate upgrade --to 0.9.5 --check` with the target command line and
apply as operator. Inspect the single instruction review request for each registered clone's committed HEAD.
The migration author signs the first request, including recovery on resumption and an empty inventory. Replacing
the inventory requires that author's signature from an admitted presence-required device. Repair any unavailable
clone or unreadable entry before replacing its inventory line with the exact pins.

When every listed pin has a passing review, the addressed operator can record
`vericairn operator done <request-revision> --by <operator-id>` using the runtime that can verify the reviews'
origin. Readers can validate the resulting signed closure from the exact request and review records without
the original runtime's receipts. Estate checks can recognize an exact signed review on a machine without
receipts. Admission still verifies the reviews' origin. Another branch may need its own review after the
upgrade request closes.

### Pass typed values through a flow

Set `projection` on the receiving step's flow input and supply `measures` for the `measure` form. The exact
assignment step input must match the declaration. The runtime derives the typed value for the brief, rechecks the
projection when it records intent and leaves the original out of that input's exposure edges. The projection carries
no free text or authority to open the original.

| Projection | Values passed |
| --- | --- |
| `path` | One declared path selected by the producer. |
| `outcome` | A verification's enumerated outcome, declared output name and subject hash. |
| `disposition` | The declared disposition of a security triage observation, its id and hash. Conversation-triage dispositions are **planned**. |
| `measure` | Up to eight named integers within their declared ranges, with the observation's hash. |

Reasons, summaries, evidence and agent-chosen references do not pass. A projection id or hash gives no context
pin. If the producer cannot supply the declared typed value, fix the input or its declaration before continuing.
When a bound MCP run with an admitted or observed outside read supplies new `each` list names in a goal
proposal or revision, the runtime records the names as `item-1`, `item-2` and so on in list order. Existing
recorded names and their assignment bindings survive upgrade regardless of the goal's author. Rendered cuts of
ordinary records, decisions, adoptions, acceptances and stop approvals are **planned in GOAL-15**. An ordinary
review can still count for its own gate.

## Operate before a launcher qualifies

Check the run's facts and choose a scope that clears the actual refusal. In a private estate, a reading run with
an unconfined shell holds and can send, so the worker refuses it. A shell-less read-only analysis can run where
its other requirements are met. Use people for work the worker cannot admit. In people-only mode a person takes
the steps and the worker launches no agent. The same worker admission applies in people-and-agents and agents
modes.

For repository history, plan on human baselines and exact range reviews. A work order or brief from an unlaunched
agent session remains a read when a run pins it. A full stop for agent pushes and merges in every mode until
confined reads qualify is **planned in GOAL-15 and related checked-change work**. Grant-based dispatch of
qualified clean runs' observed commits will follow. The current public-estate push guard and run admission apply
independently. Treating every unlaunched human session's non-MCP writes as outside-derived is **planned**.
The supported repository review uses the presence and durable local write evidence described above.

The first-party estate's move to launched runs for outward work, isolated read-only outside intake, and live
launcher qualification is **planned in OPS-25**. Once general record cuts are built, a person can review the exact
session-written work order or brief once for subsequent eligible work. Until those pieces land, use the existing
people workflow and the shipped checks above. The [living-document
pass](living-documents.md#holds-reads-and-sends-095) keeps these guide claims tied to the release's evidence.
