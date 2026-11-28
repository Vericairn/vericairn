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
record inventories. Complete exposure accounting across sub-flows, path transitions, browser and store routes, and
progress notes is **planned**.

A run without confined file reads can reach what the worker's operating-system user can read. In an estate clone,
that includes outside-derived records even when the agent's MCP server has brief reach. A sparse checkout leaves
Git objects in reach. The worker starts each launch from its branch's committed head in an isolated checkout and
runs the configured setup again. Preserve earlier uncommitted work before restarting. Estate-source folder
snapshots and separate operating-system identities for reading runs are **planned**.

An unconfined reading run stays open from intent until a person reconciles it, even after worker settlement.
Its intent lists device identities from the machine's inventory, including people's keys and keys of other estates.
A write observed from a listed device during that interval is outside-derived and cannot cut a hand-off. A
qualification later judged unverified counts the affected run's machine reach from intent. The runtime keeps
positive write-time evidence by exact record hash and derives it again on reads.

The inventory checks the active home, platform and XDG defaults, registered homes and native key stores.
It can miss a non-default home that this release has never opened for writing, including one beneath a linked
folder. Open an estate for writable runtime use in each such home once to register it. An unknown unattended key
from another estate needs classification through a device rotation there. An unreadable known key directory or
native store refuses launch and names the path or store. Restore access or use an operating-system account whose
custody the worker can inventory.

Any session the runtime did not launch, including ordinary stdio and signed MCP sessions, has unknown exposure.
Its MCP writes and an agent's writes outside a bound run count as outside-derived. MCP withholds outside text and
related composed views from sessions, and withholds outside-derived records, notes and originals from general run
lists and searches. A launched run can read an allowed exact context pin subject to its binding and exposure. The
runtime accounts for outside and private pinned reads before serving the original. A run's own observed writes
remain addressable under its brief. Enforcing this same rule on the token MCP transport is **planned** as
integration work.

## Preview and act on a refusal

The worker checks the device custody available to its operating-system user, including keys for other estates.
A person's unattended signing key, an unclassified unattended key or an inventory it cannot verify can refuse a
launch. Move the worker to an operating-system account without that key, or move the person's key into supported
custody that enforces presence. The worker rechecks custody at intent and before dispatch. A sponsor's custody
exception leaves the launch guard in force.

1. Run `vericairn goal step <goal> --by <principal> --check` with the repository, branch and launcher choices the
   dispatch will use. It presents routing, the proposed brief, sourced exposure, reviewed hand-offs, labels,
   verdict and any unprobed evidence. A refusal exits nonzero. The check signs, records and dispatches nothing.
2. With `--json`, save the report and pass it back as `--basis <file>` to `goal step` with the same choices and
   without `--check`. The worker rechecks the basis and admission at intent and before dispatch. A change may
   require a new preview. A reading step is fenced from the live-session route.
3. Inspect Workbench's **Goals** run card for the step's sources, unknowns and verdict. The card has incomplete
   workspace evidence until a check with the intended repository and configuration. Recorded runs show intent
   exposure and settlement signals. `status` and `worker runs` show open reading runs by worker installation,
   recent local refusals and recorded exposure stops. Older runs may have unknown installation or unavailable
   exposure. Remote displays recorded exposure stops with their exact operation and request. The card has no
   approval action.

| Refusal | What to do |
| --- | --- |
| `operation.exposure` | The combination is present, or a named repository instruction file lacks its passing human review. Inspect each source. Cover uncovered commits with a repository range review or baseline, remove outside inputs or sending tools the run can do without, remove write credentials, or use qualified confinement. Where instruction bytes are the cause, render and review them before retrying. |
| `operation.exposure-unknown` | A controlling source is unknown, an instruction inventory could not be verified, or the required qualification or run binding is missing. Resolve the named repository, source, visibility, instruction files, credential access, exact-version qualification or bound run device. A missing fact remains counted. |
| `operation.triage-scope` | Give the triage run a public workspace, a usable run device, read-only tools and no credential, web tool or outward effect. Select a launcher able to enforce that inventory. |
| `mcp.exposure` | A session requested outside text, a view would expose it, or a bound run would add a read or hold it cannot combine with its sends. Use an admitted run with permitted scope and an exact context pin. |

A public estate push checks the range it carries and refuses when it contains outside-derived or unverified
records. Have a person inspect the exact contents and keep outside free text out of publication. Exposure charging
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

Create a dedicated agent device with `devices create --purpose run` and admit it separately. The worker associates
its owner-only MCP capability with the run, principal and device. A binding stops serving at exit or settlement.
Supplying only a run id leaves an ordinary session. The runtime attributes writes to the binding only when the
named principal and signing device match. The run's settlement retains a capped list and a count of observed
writes. Estate-reach runs can still use ordinary agent devices, whose writes carry unknown session exposure.
Requiring a run device for estate reach and authorizing unattended issuance and admission are **planned**. The
retained capability stays within the same-user boundary.

A triager assignment or a step pinning a conversation observation is narrowed to triage where the routing records
identify it. Its built launch gate requires a public workspace, a bound run device, read-only tools and no
credentials, retrieval or sends. In people mode a person handles triage. Conversation and reporter-reply triage
intake, its `triage_record` write and reply draft custody are **planned in CODE-25 to CODE-27**. Read-only tokens
are **planned for 0.9.6 (ID-18)**. The provider will request a read-only installation token scoped to the item's
repository, hold it inside the provider call, and refuse provider writes.

Confinement evidence covers the exact launcher version and platform, reads and writes outside the workspace and
run temporary directory, local sockets, starting the CLI, network and machine key custody. A usable or unknown key
path makes the evidence insufficient. On a run relying on confinement, network, scope-read or credential signals
stop the run and make that qualification unverified until a newer qualifying probe. Live native confinement
qualification on macOS, Linux and Windows is **planned in OPS-25**. A stock inventory or a write sandbox on its
own does not qualify confined reads.

## Review a hand-off

For commit coverage, a cut is a passing review of the exact repository revision and canonical rendering, signed by
a person with an admitted device that verifies presence. The runtime that uses the cut keeps a local write receipt
for the exact signed record. Exact record references and local write order can show that the review fell outside
a reading run's open interval. The receipt works with the embedded runtime and outlives the event journal.
Imported reviews without local write evidence, agent reviews and reviews signed with unattended keys cannot cut.
Changing the reviewed bytes or range requires a new review. A damaged receipt clock blocks all estate record
writes. Stop writers and follow the [receipt-clock repair procedure](software.md#coding-agents-the-worker-and-its-launchers)
before retrying. The refusal identifies the attempted record.

A reading interval closes automatically only when the qualification pinned at intent keeps machine keys out of
reach, and the worker's settlement uses its original signing device with the local receipt of the observed exit.
The worker omits the protected supervising device from the listed devices. A person can reconcile unconfined runs
from an unlisted device with verified presence, including on a runtime that reads synced terminal operations.

A legacy run recorded without exposure has unknown device reach. When the order of an earlier signed record
cannot be established against its possible open interval, the record is unknown outside-derived. A step that reads
it cannot route to a live session. Assign the step to a person or launch it with restrictions that admit its reads.
Range reviews and a baseline are available for repository commit coverage. Individual record cuts are planned in
GOAL-15.

Use `worker runs` to check for open reading intervals. If the harness is still active, use
`worker stop <run> --by <principal>` and wait for settlement. `worker settle <run> --by <principal>` can recover
an unrecorded settlement from a retained exit observation.

For settled runs, use `vericairn run reconcile --settled` on an unlisted device with verified presence, such as a
Mac Secure Enclave device. Review the exit observations and reconcile the complete list with one presence check.
Add `--check` to preview. For a run with no recorded exit, confirm that the harness ended and use
`records new operation --by <person> --body <file> --subject <subject> --supersedes <current-revision>`
from an unlisted verified-presence device. Keep the original subject and recorded facts, and explain the
confirmation in `reconciliation`. Then render the exact repository subject through the runtime that will use
the cut and sign the review with presence.

A phone's [Remote presence key](remote.md#keys-and-custody) can sign rendered actions that Remote supports. Phone
rendering and signing of exposure cuts, including repository ranges and stop approvals, are **planned**. An
exposure stop observation or an ordinary phone decision does not establish that cut in this build. Use the Mac
procedure for a supported repository cut when the phone cannot render the payload. Windows custody without
required presence cannot sign a cut. Windows presence is **planned in ID-03**.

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

Review the repository's instruction files separately. The gate refuses missing or changed bytes before an agent
run. Run `vericairn --json sources render-review <resource-id> --head <head-commit> --instructions` and inspect
the rendering. Use the exact `subject` and `files` pins in a passing review with the usual `summary` and
`findings`. Choose `operator`, `self` for an operator who authored the resource, or `independent-person` for a
person who is neither an operator nor that resource's author. A new path or changed bytes require review. After
upgrade, inspect the instruction review request. The queue shows its pins settled once they are reviewed. Close
the request as operator.

### Pass typed values through a flow

Declare a projection on the receiving step's flow input. The runtime derives the value, replaces the producing
input record in the brief, and carries no free text or authority to open the original.

| Projection | Values passed |
| --- | --- |
| `path` | One declared path selected by the producer. |
| `outcome` | A verification's enumerated outcome, declared output name and subject hash. |
| `disposition` | The declared disposition of a security triage observation, its id and hash. Conversation-triage dispositions are **planned**. |
| `measure` | Up to eight named integers within their declared ranges, with the observation's hash. |

Reasons, summaries, evidence and agent-chosen references do not pass. A projection id or hash gives no context
pin. If the producer cannot supply the declared typed value, fix the input or its declaration before continuing.
Ordinal names for every reading `each` instance are **planned**. Rendered cuts of ordinary records, decisions,
adoptions, acceptances and stop approvals are **planned in GOAL-15**. An ordinary review can still count for its
own gate.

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
