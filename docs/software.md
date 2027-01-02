# The software journey: repositories, checks and releases

How a software product goes from a repository to a published release with its evidence as records,
intent recorded before every external effect, and publication left to the operator.

## Command and service ownership in 0.8.0

CODE-02 gives each command its own class with explicit registration and shared
`CommandContext` handling. CODE-05 keeps the `EstateService` API facade while
explicitly composing `RunAdmissionService`, `RunDispatchService` and
`ReleaseCoordinationService`. They retain the shared estate gate and record
access, final admission rechecks, run supervision and original operation identities.
No dependency container or reflection-based service discovery is introduced.

CODE-06 places worker Git preparation, audit and retention in the Git adapter
behind `IWorkspaceProvider`. `IReleaseSource` belongs to Records; its recorded
implementation makes no request. The anonymous GitHub source belongs to
`Vericairn.Providers.GitHub.Releases`, composed by the CLI and Workbench. The
older runtime entry point delegates for compatibility. Workbench's dependency
closure includes neither the runtime nor SQLite. This separation does not widen
worker authority or change the daily release-check disclosure and request limits.

CODE-03 adds [cancellable client operations](client-operations.md), preserving
synchronous contracts. CODE-04 makes shared vocabularies immutable, copies option
collections at ownership boundaries and moves the fake release provider to test
support. Public array-field types and the removed fake are compatibility changes;
[API compatibility](api-compatibility-0.8.0.md) lists every affected member and caveat.

## Checked repository changes (0.8.0)

The additive `changes push`, `changes open`, `changes merge` and `changes observe`
commands record their intent and observed outcome. Pushes require a successful
scan of their exact commits; merges require declared checks at their pinned head.
The [checked repository changes guide](changes.md) describes declarations,
authority, target-run observations and recovery from uncertain effects.

From 0.9.7, the Software Domain Pack resolves the exact repository destination
for a revision to public and checks the signed scan of its current advertised
history. The scan covers reachable Git content, historical file and folder names,
whole commit headers and messages, tag messages, and every advertised ref name.
It gives the source object, kind of place and rule for each finding. The signed
operation keeps aggregate evidence. For a host with no visibility reader, scan
and revise the resource directly. See [Make a repository public](changes.md#make-a-repository-public-097)
for the publication sequence, coverage gaps and Git commands for inspecting findings.

## Personal communication (0.7.0, COMMS-01)

Communication has five independent fields: optional progress frequency, status
depth, decision lead depth, result explanation depth and handoff introduction
depth. Shipped defaults are `completion-and-need`, `short`, `comprehensive`,
`comprehensive`, `comprehensive`, respectively. The frequencies are `none`,
`completion-and-need`, `milestones` and `verbose`; depths are `short`, `standard`
and `comprehensive`. Resolution is field by field: shipped defaults, estate
defaults, the recipient's estate setting, their assignment override, then a
one-view override. An omitted field inherits; `none` explicitly suppresses
optional progress. These choices confer no execution permission.

```sh
vericairn communication show --recipient <person-id> --preview
vericairn communication set --as <person-id> --status short --progress completion-and-need
vericairn communication set --as <person-id> --for-assignment <assignment-id> --handoffs standard
vericairn communication set --as <person-id> --status inherit
vericairn communication reset --as <person-id>
vericairn status --recipient <person-id> --depth comprehensive
vericairn records show <record-id>
```

Settings and delegations are signed records available from format 2, with retained revisions.
The person changes their own settings; an explicit `communication delegate
--as <person-id> --to <principal-id>` grants only that scope, and its exact
record must be supplied as `--authority` by the actual delegated author.
Revisions require the prior hash; stale or divergent writes report conflict.
CLI named-field edits first read that prior hash and preserve other fields.
`--expected` pins a previously inspected revision. Reset preserves history.

Human CLI status, progress, decisions, work observations, briefs and handoffs
use the effective depth. Short status omits optional principal navigation;
protected decisions, results, findings, evidence and handoff originals remain
complete behind the chosen explanatory lead. `--json`, canonical API JSON,
record contents and saved handoff packages never vary with depth. CLI reads
are on demand and show all progress. Workbench's periodic updates apply
frequency only to optional claims. Required decisions, failed or unknown
checks, blockers, uncertain effects, incidents and exhausted budgets always
appear while their recorded state remains open. In 0.7.3, FIX-22 resolves old
attention from later evidence and shows compact source references, current state,
freshness and an inspection command. Ordinary `after` planning is not a blocker.
A missing source remains unknown and visible. See [required attention](required-attention.md)
for the exact resolution rules and the cases without a typed closure.

A worker brief captures the goal sponsor's settings when that sponsor is a
person, plus that assignment's override; otherwise it explicitly uses estate
defaults. The complete original brief is retained, with recipient, revisions,
source hashes and freshness added. It instructs the worker to refresh through
the read-only MCP tool `communication_get` at the next settled boundary.
Enforcement covers stored authority, conflicts and first-party rendering;
following the brief is an instruction to an external agent, not an observed
guarantee of its prose. Communication settings do not select a run configuration or model; RUN-01 resolves those separately.
[Remote](remote.md#what-this-build-does) shows a person's effective settings read-only and changes none.

The [first-party adoption procedure](communication-adoption.md) preserves the
operator's exact existing decision as an explicit personal record. It is a
separate authorized write after reader deployment; builds and reads never
perform that migration or invent anyone else's preference.

The protection boundaries are explicit:

| Protection | What enforces it |
|---|---|
| Own setting, delegated consent and attribution | Record validation and the runtime's current-authority check, including generic record writes |
| Stale and merged edits | Expected hashes and visible conflicts; the recipient reconciles personal branches |
| Complete originals and stable machine output | Shared first-party renderers and byte-for-byte regression checks |
| Required attention at every frequency | Structured asks, checks, blocked results, uncertain effects and worker/budget observations in first-party surfaces |
| Agent wording, frequency and refresh | Instructions in the captured brief; compliance by an external agent is not enforced or certified |
| Remote | The developer build displays effective communication settings read-only. Its supported interventions are described in the [Remote guide](remote.md). |

This document describes 0.9.6 and identifies when earlier behavior was introduced. It covers 0.8.0's
estate policies and duties, readable companions,
checked changes, operator actions and cancellable client operations, with the corrections and additions of every release since 0.8.2
described with their owning flows below; 0.8.4's templates, saved prompts, operator close and operator requests, 0.9.0's [Remote](remote.md), [community build guides](community-build-guides.md) and [efficiency adapter](efficiency-adapter.md), the [flows](templates.md#flows-092) and [large private artifacts](large-artifacts.md) added in 0.9.2, the [enrollment troubleshooting](enrollment-troubleshooting.md) added in 0.9.3, and the guides from 0.9.4 on [events and presence](events-and-presence.md), [presence session qualification](presence-session-qualification.md), [automated observers](observers.md) and [progress targets](progress-targets.md), have their own guides. FIX-23 through FIX-28 are described there too. It retains FIX-19's independent workspace
repositories, UPDATE-01's newer-release notice, FIX-20's command-audit corrections,
FIX-21's concurrent TLS handshake correction and FIX-22's current required attention.
The [API guide](api-v1.md#transports) describes certificate preparation and handshake diagnostics.
Earlier guides retain the behavior of their own releases.
The withdrawn 0.7.0 candidate's additions shipped in 0.7.1 with FIX-12, and the withdrawn 0.8.1 candidate's ship in 0.8.2 with FIX-53 and FIX-54; earlier sets remain frozen.
This release retains the existing hand-over, watching, communication, measured context and explicit qualified
execution contracts, and 0.7.2's corrections to identifier ordering, release gates and dispatch, notes and
attention, export restore, record publication and recovery, workflow checks, Workbench loading and the Codex worker.
All eight 0.7.2 NuGet packages are available after the release event's successful Trusted Publishing run.
Installation of another version requires its publication and successful package workflow. The
[communication qualification report](communication-qualification.md) retains its original evidence and deferrals.

## Context packages (0.7.0)

In 0.7.3, the foundation's context package preserves exact originals apart from
derived presentation. `vericairn context prepare <work-order>` computes the step's
working instructions, effects and pinned inputs. Only optional documents named
by the work, its inputs or governing decisions enter the selection.
Required record and document originals come first. Optional originals not fully included have
a withheld entry with their identity, reason, availability, measured or unknown
size, dependency, reduction and generated retrieval route. Excerpts carry byte
extents and say `irreversible reduction of this representation; original retained`;
unavailable originals say `irreversible reduction; original unavailable`.

The selection follows this work's assignments, results, decisions and effects.
The remaining document catalogue is explicitly outside the selection.
`vericairn context catalogue` lists its current revision identities without
reading document bodies; MCP uses `records_list` with `type=document-revision`.
A prerequisite work record is a pinned input; sharing a decision does not import
another assignment or its historical file inputs. Required document references
remain exact, including an older revision explicitly needed by this step. The
package states this scope; nothing withheld never means the whole estate was read.

`vericairn context read <pin> --original` returns verified original bytes on
standard output; `--out <file>` creates a new file without overwriting and
`--json` returns identity plus base64 bytes. Each generated, shell-safe `vc1_`
pin encodes the estate and exact source identity, so no retained manifest is
needed. Records are read by id, record hash and byte hash from immutable record
custody. Documents are read by path, revision record and byte hash, using matching
working-tree bytes first. FIX-27 for 0.8.0 also reads required originals from the
estate repository's own local Git history when the working file is missing or
differs. The adapter searches the exact path, and the returned bytes must match
the pinned SHA-256 hash. Required pins carry `history: "local"` to preserve this
retrieval behavior. Optional documents and pins without that marker remain
working-tree-only. A shallow clone, absent or unreadable history, or no matching
blob still refuses with guidance to restore the exact bytes or use a complete
local clone. Nothing is fetched or checked out; no other revision or object
store is substituted. Missing mandatory originals refuse the dependent step.
Remote prepares no work context package; it reads the runtime's hand-over package only to prepare a
policy or duty condition's [desktop handoff](remote.md#policy-conditions-and-recurring-duties).

Briefs on every surface, preparation, retrieval and hand-over author nothing and
write nothing. At run dispatch, the worker retains `context.json` (the complete
machine brief) and `brief.md` in its existing local run directory under the
Vericairn home. That is the dispatch custody chosen here; it never adds context
objects or records to the estate repository. The existing workspace export is
still git-ignored. Retention is not required for read-time retrieval.
The intent's `execution.contextPackage` pins the actual CONTEXT-01 payload inside
that machine brief. Its `execution.allocation.context` copies the payload's
accounting (`units: bytes`, `bytes`, `maxBytes`); an unset limit stays null.
`worker run` and `goal step` accept `--context-bytes` (API `allocation.maxBytes`)
as a separate byte allocation, which CONTEXT-01 enforces before any intent or
routed assignment is recorded. `--context-package` is an optional assertion of
the assembled run package's identity: a mismatch refuses. A standalone package
with a different snapshot or selection is not substituted for the run's package.

`context prepare --max-bytes <allocation>` uses exact UTF-8 bytes of the final
payload, including accounting and omission overhead. The allocation is supplied
separately from a run's spending cap. Optional sources fit in deterministic
order after mandatory material; a required original or complete manifest that
cannot fit refuses the package. With no allocation, preparation and MCP briefs
inline mandatory material and withhold named optional originals, with their
sizes and retrieval commands. A standalone human `work brief` keeps the full
selected scope and reports `limit not set`, never a model-fit claim. Token counts are unknown:
this build has no qualified local tokenizer and adds no package or network
tokenization call. A worker must establish its model's input bound, existing
context, framing and reserves before relying on a fit claim.

`work brief` keeps the existing lead and adds the package's content, complete
withheld list, and readable originals. Markdown and the full machine brief each
have an exact measurement and content identity; their accounting is included in
the count. The worker exports this same content contract and pins the exported
text in the existing run-intent evidence. A routed run's preflight can include
its signed pending assignment, explicitly labeled as requiring admission with
the run intent before launch. This does not grant authority or resolve a partial
record batch; the existing grouped-write checks still own that boundary.
Model-specific context allocation and qualified autonomous fit remain a launcher
integration responsibility, separate from the existing run spending cap.

The local contract is exercised through CLI, MCP, API/SDK and both repository-synced and local-only record custody. Those fixtures do not qualify a live model or harness. Provider
billed usage, model fit, compaction recovery and any later adapter transformation
need their own measurements and qualification. There is no new Remote reader,
transport, signing capability or user interface for them.
COMMS-01 resolves the recipient's presentation depth for both human and MCP
briefs. The final text is measured after that lead and communication section are
added; depth changes neither the canonical context identity nor original bytes.
CLI and Workbench hand-over presentations also count their final communication
lead, preserving the protected original rendering in full. API v1 additions preserve the legacy hand-over discriminator and
resume input, and the artifacts introduce no record type or format upgrade.

## Where each part lives

The foundation (`Vericairn.Records`, `Vericairn.Runtime`, `Vericairn.Protocol`, the daemon, the SDK, the
command line and Workbench) holds the record types, the release operations as intent then observed effect,
the provider and adapter contracts, and a registry of the implementations a host makes available. It knows
no particular product, provider or source host; a test holds that the records, runtime and protocol
assemblies reference none of the modules below. The command line, which hosts the modules, references all
three. These contribution modules ship inside the Community command line; they are not the separately packaged
foundation libraries introduced in 0.7.0. Ecosystem contribution packaging remains later work:

| Module | Assembly | What it is |
|---|---|---|
| The git adapter (`vericairn.adapter.git`) | `Vericairn.Adapters.Git` | `GitCommandAdapter`: read-only observation of a repository over the git command; also `GitFileSource`, the software pack's living-document source `vericairn.software/git-file` |
| The GitHub provider | `Vericairn.Providers.GitHub` | `GitHubReleaseProvider`: releases built by a dispatched GitHub Actions workflow, observed as runs and drafts through the user's own GitHub CLI login |
| The Software Domain Pack (`vericairn.software`) | `Vericairn.Packs.Software` | Repositories as resources and observations, build and test checks as verification evidence, and from 0.6.0 the coding-agent launchers (Claude Code, Codex and the generic one) and Git workspaces agents work in |

The command line is the host that registers them: being available selects nothing. A release goes through
the provider its product declares or its request names, and a provider with no implementation on the
runtime's machine is refused, never replaced by another (`vericairn release providers` lists what is
available, with the settings each declares).

## Record publication and local recovery (0.7.2)

Single records and grouped records pass the same proposed-state validation, including content checks,
before publication. A validation error or an I/O failure during judgment publishes nothing. Repository
records are staged outside the published record tree and renamed into place only after judgment; a
refused single record is never published and then deleted as validation rollback.

One `EstateService` instance serializes its operations with its gate, held from judgment through commit.
That gate does not coordinate separate service instances, even within one process, or separate processes.
The CLI uses the daemon when it discovers a responding endpoint and otherwise embeds a runtime; discovery
is not an exclusive writer lease. Keep runtime operations for a storage identity on one service while
writing: route clients through one daemon, or stop it and run embedded commands sequentially. Even a read
through a separate service can reconcile and remove a batch journal, so it must not overlap a batch write.
Do not overlap daemon startup, embedded commands or repository synchronization. Neither the instance gate
nor an atomic file rename makes the whole estate a multi-process transaction; grouped writes can still
stop between records, and independent repository readers can observe a partly committed batch.
From 0.9.2 (FIX-99), every writer, whatever its Vericairn home, also takes the working tree's exclusive write lock
in `.vericairn/write-lock/` from judgment until its records are stored, so a second writer on the same working tree
judges against what the first stored and is refused by the ordinary rules, or with a `conflict` naming the holder
when it cannot take the lock within 30 seconds. The lock covers one working tree on one machine; the rest of this
paragraph still holds for readers, repository synchronization and other clones.

`status`, `check` and `estate reconcile` report an unreadable, malformed or incomplete journal as
`batch.unreadable`. Its location is a safe local identifier: `batch-journal:<ULID>` for a generated filename,
or `batch-journal:sha256:<digest>` of another filename (including its extension). An unreadable journal
directory is `batch-journal:directory`. No machine path or parser error is included. The runtime keeps the
file and retries reading it on subsequent checks and reopen. Because its records cannot be identified
reliably, **all further record writes through that runtime, single or grouped, are refused with
`reconcile-required`**. Reads, local configuration and interim live progress notes remain available.
Restore readable journal data, or have the operator inspect the stored records and preserve the damaged
journal outside the local batches directory before retrying. A readable interrupted batch still reports
`batch.incomplete` until its existing reconciliation conditions are met; it does not impose the unreadable
journal's write hold. Journals belong to the clone's local storage identity, shared between roots only
for the local-only profile.

## Export restore integrity (F-01, FIX-14)

Restore verifies and extracts the same inventory-bound archive members from one open archive. It refuses
duplicate members or inventory paths, unsafe names and destination-name collisions before creating
material, rechecks each file's buffered size and hash before writing, and creates targets without overwrite.
The restored manifest is deliberately converted to the repository-synced profile. Restore is not an
all-or-nothing filesystem transaction: an I/O failure or source change during extraction can leave earlier
verified files, with no success reported. The inventory does not establish who produced an export or grant
authority; record signatures remain separately checked. [The base format](record-format-v1.md#export-and-restore)
describes normalization and portability rules.

## The git adapter

Contract `vericairn.adapter.git/1` (`ISourceAdapter`): read-only observation of a repository. `IsRepository`
says whether a path is inside a repository with at least one commit; `Inspect` returns the HEAD commit, the
branch, the origin remote, the root commit, whether the working tree is clean with modified and untracked
counts, the tags and the ten most recent commits, with an as-of time. The adapter never fetches, commits,
pushes or changes the index; a repository without commits is refused with the next step rather than
invented. Two implementations satisfy one conformance suite: `GitCommandAdapter` (in
`Vericairn.Adapters.Git`) runs the git command found in an absolute directory of `PATH` (from 0.9.4,
FIX-161), each process hardened as the operator guide's section 7 describes (FIX-147), and `RecordedSourceAdapter` (beside the contract in the runtime) replays recorded observations for
offline fixtures and tests; the recorded one qualifies no real repository.

Commands:

| Command | Does |
|---|---|
| `vericairn sources inspect <path>` | Prints the observation; records nothing |
| `vericairn sources adopt <path> --by <id> --name <n> --role <r> [--visibility] [--notes]` | Writes a `resource` (kind repository) and a first `observation`; the repository is identified by GitHub owner/name, https remote or root commit, never by the path |
| `vericairn sources observe <path> --resource <id> --by <id>` | Writes a fresh observation of an adopted repository |
| `vericairn sources clone <path> --resource <id>` | Registers this machine's clone of an adopted repository, checked against the resource's root commit or GitHub remote; the path is machine configuration beside the estate's per-machine state, never a record |

The software pack's living-document source `vericairn.software/git-file` reads a document of an adopted repository at a
commit from its registered clone, with git's own object ids at that commit as the covered paths' identity: `vericairn
docs review <path> --commit <commit>` reviews it there, and `vericairn docs living` compares its covered paths at the
clone's head. Every call is a read-only git command. The estate's records do not show who wrote such a document, so
`--independence` states the reviewer's independence of it, and a builder that states none is recorded as reviewing its
own work ([record-format-v2.md](record-format-v2.md#living-documents-due)).

## Checks as evidence

`vericairn check run --resource <id> --by <id> [--in <path>] [--role self] [--summary ...] -- <command...>`
runs the command in the repository, observes its exit code, duration and output, stores the output as an
object, and writes a `verification` of the resource at the exact commit the working tree was at, with the
platform and runtime as environment. The exit status of the command itself is in the record; `check run`
exits 0 once the record is written, because recording a failed check is the point. A check that does not
finish within `--timeout` is stopped and recorded as `unknown`.

From 0.9.4 (FIX-161), the command's program is started by its absolute path: a bare name found in an absolute directory of `PATH`,
or an absolute path. A relative path is refused; give the script's absolute path instead.

`vericairn check observe --resource <id> --run <id> [--workflow ci.yml] [--repository <destination>] [--provider <id>] --by <id>`
asks the host for the run's status, conclusion and commit and writes a verification in the `automation`
role with the run as evidence, with the method and environment the provider reports (for GitHub,
`github-actions` on a `github-hosted` runner). The provider is the one named, else the one serving the
resource's recorded location (a repository located at `github` is served by the GitHub provider); the
destination is the one named, else the location's value. Continuous integration holds no estate key, so its
result is observed and recorded by the CLI, under the user's own login with the host; the logs are not
inspected by this command and the record says so.

For GitHub, a plain `OWNER/REPO` and a positive run number first use `gh api` on GitHub.com.
When that does not yield a run, or for other address forms, the command uses `gh run view` with
the original address as its `-R` selector. GitHub CLI resolves that selector as in 0.9.6.
If no run is found, the diagnostic omits the address's login or names the resource when the
login cannot be removed safely.

Both commands take the current repository resource record ID in `--resource` and pin
that ID and hash in the verification's subject.

In an estate at record format 2 or 3, `check run` records its verification as an observation by automation
(`evidenceClass: observation`, `observer: automation`), and `check observe` records its verification as the
provider's report (`evidenceClass: report`, `observer: provider`).

## Release providers and the product's release profile

Contract `vericairn.provider.release/1` (`IReleaseProvider`): a release is built by a dispatched build on a
ref of a destination (`Dispatch`, which returns the run id when the run could be identified), observed as a
run (`ObserveRun`) and as a draft with the checksums of its assets (`ObserveRelease`), and published by the
operator's own manual step, which `ManualPublicationCommand` names and no implementation runs. Each
implementation serves a provider id that is recorded on every operation, declares its settings with their
defaults, the setting that names the destination, and the resource locations it serves. The GitHub provider
serves `github-releases` and declares `repository` (required, the destination), `workflow` (default
`release.yml`), `ref`, `checksums` (default `SHA256SUMS`), and the hosted proof profile and its exact HTTPS
authorities. From 0.9.7, dispatch requires the full reviewed protected tag as `ref`, with no default. The
runtime sends release HTTP requests directly. For each authenticated release API request, the provider reads
and uses the operator's existing GitHub CLI login in process. It keeps its own copy only for the request
and never logs, stores, or records it. .NET's HTTP and TLS buffers can retain the login's bytes until
.NET reuses them. The process sending requests must start with .NET diagnostic attachment and startup
EventPipe file tracing off. `runtime start` and the installed launchd and systemd services set both off.
Foreground `runtime serve` and an embedded host sending these requests require
`DOTNET_EnableDiagnostics=0` (or `COMPlus_EnableDiagnostics=0` if `DOTNET_EnableDiagnostics` is absent) and
`DOTNET_EnableEventPipe=0` or tracing left unset at process launch. The Windows logon task inherits these
settings from the environment that starts it. The provider refuses before reading the login or making a
connection if the process settings do not meet this requirement.

The GitHub provider requires `vericairn-release-v1` for the `Vericairn/vericairn` repository.
It checks the shared package workflow, the successful `package / package` job and its
`Checksums and notes` step, the versioned run artifact, and the draft's notes and assets.
Other repositories use `github-release-v1` by default. They can select the full
`vericairn-release-v1` proof with `proof-profile`. The provider refuses unsupported profile
names before dispatch, and `release submit --check` shows the selected proof.

For `github-release-v1`, the declared workflow must accept a GitHub workflow dispatch on the
declared ref and build the submitted commit. The provider reads the run number recorded in the
dispatch receipt and checks the repository, workflow, ref and commit. Its latest attempt must
finish successfully. The workflow must leave a draft for the release tag and attach the checksum
file from the destination settings, `SHA256SUMS` by default. List every other attachment once
with its SHA-256. The provider compares the list and hashes to GitHub's attachments and reported
digests. The exact successful run supplies the candidate commit. An exact draft target or an
existing release tag must agree with it. The workflow can use its own notes, jobs and packaging.
Missing or ambiguous evidence holds the release. When GitHub's answer to the dispatch is lost or names no
run number, no observation can record that build. Look at GitHub for a run of the submitted commit. If there
is one, finish the release by hand, as described under "When checked observation cannot finish a release"
below. If there is none, use the next version number. Cancellation requires verified non-dispatch.

The general proof establishes the run, its commit, its successful finish and the draft's matching
checksums. It does not establish that the run produced the files. Someone who can write to the
repository can replace the files and their checksum manifest before the first observation.

A completed unsuccessful run is recorded as a failure. If you rerun that same GitHub run under the
general proof, observe the release again. A successful latest attempt with a proven draft can
produce a candidate. The checked path allows only one dispatch of a version, even after a failed
build. For Vericairn's own repository, the strict proof accepts only the first attempt of the run.

API metadata and pagination stay on `api.github.com`. The runtime checks each HTTPS hop in a job log or
release asset download against the recorded hosts for that kind of download. Redirect evidence contains
only the source authority, destination authority, and HTTP status. Redirected release assets must match
a trusted digest of their exact bytes. The internal
`FakeReleaseProvider` in `tests/TestSupport/FakeReleaseProvider.cs` declares the shared conformance settings and simulates
GitHub in memory for the conformance suite and the journeys. The Runtime, CLI and Workbench test projects
compile that shared test support; the fake is absent from the runtime assembly and packages. The replaying
`RecordedSourceAdapter` remains beside its runtime contract as the offline conformance implementation. A
provider refuses before any effect (`ProviderRefusedException`, for example not logged in) or reports that it
cannot say whether an effect happened (`ProviderUncertainException`); the two are recorded differently. An
implementation also reads one asset of a release by its name (`ReadAsset`, from 0.6.0); one written for an
earlier release reads none. Vericairn 0.8.0 takes the prepared exact commit in the submission,
so document and policy admission can refuse without provider I/O. `DispatchRequest.ExpectedCommit` carries it to
the provider, which must refuse a moved ref before starting a build. GitHub uses `ResolveCommit` inside dispatch
for that check. Documents in other repositories use their own registered HEAD commits, or the reviewed commit
when HEAD is its ancestor. The runtime compares the release repository's registered clone at the prepared commit
and refuses with fetch guidance if it is absent. The actual
run commit and the other repositories' commits are checked again before a candidate is recorded, since a branch can
move after submission.

The Git adapter and GitHub provider share a bounded command runner. Each git command has thirty seconds
for launch, output capture, and exit, and a limit of 4,194,304 characters per stream. Through 0.9.6 the
release workflow commands run through `gh` had a two-minute bound and the same stream limits.
General workflow verification through `gh` keeps those limits. From 0.9.7 the provider uses `gh`
for the release login lookup with its own shorter deadline and capture limit. A
command that exceeds a limit fails without using partial output. Timeout or cancellation terminates the
owned process group on POSIX or Job Object on Windows, including descendants retaining output pipes
behind an exited parent. Cleanup waits at most one additional second and keeps native ownership for
later cleanup if exit cannot be confirmed. For 0.9.7 requests, a failed login lookup before dispatch is
a refusal. GitHub HTTP 401, 403, 404 or 422 also counts as a refusal when GitHub's list of dispatched
runs at the exact release commit shows no run of the release's own workflow file. A missing workflow
file is confirmed in this way too. Fix the cause before submitting the same version again. A run of
that workflow at that commit can be this release, whatever ref it names, so it keeps the original
identity held. So does a list that cannot be read in full, and the answer says that it could not. An
interruption or other response after a possible handoff also keeps it held for observation and
reconciliation.
On POSIX, this uses the worker's exclusive child-ownership rule: run the runtime under an init process,
not as PID 1, and without ignored SIGCHLD or automatic child reaping; an unsupported host is refused
before launching a command.

A product declares how its releases are made on its own record, in an optional `release` object (read from
release 0.4.2, the first published release to read it; an estate records it only after upgrading): the
`destination` (the provider id and the settings the product fixes), the `checksums` asset, and the
`artifacts` a complete release carries, each a name with `{version}` and optionally `{platform}`, a role
(distributable, sbom, notices, documentation or other) and the platforms it is built for:

```json
{"release": {"destination": {"provider": "github-releases", "settings": {"repository": "Example/gadget"}},
             "checksums": "SHA256SUMS",
             "artifacts": [{"name": "gadget-{version}-{platform}.zip", "role": "distributable", "platforms": ["linux-x64", "win-x64"]},
                           {"name": "gadget-{version}.spdx.json", "role": "sbom"}]}}
```

A product that declares no artifacts is read by the generic rule: a platform identifier in an asset's name
gives its platform, a CycloneDX or SPDX file is the bill of materials, a notices file is the notices, a docs
archive is documentation, and a draft is complete when its checksum file names every other asset.
From 0.9.4 (FIX-140), with or without declared artifacts, a draft is complete only when it also attaches every file
its checksum file names: a reader can download each listed file from the release itself.

Before submitting, preview the whole admission gate without dispatching a release:

```sh
vericairn release submit --check --product <id> --version X --by <id> --commit <exact-commit> --expected <product-hash>
```

Use the intended provider, destination and reconciliation options. The GitHub check at the exact
commit uses local evidence and makes no GitHub API or storage request. You can run it before supplying
the protected dispatch tag or configuring diagnostic-safe startup for the sending process. The check
reports admission objections together with their next actions, including document comparisons at their own
repository commits, policy holds, authority and signing-device availability, unresolved identities,
and the measured size of the basis and source objects a submission would retain. It creates no intent,
signs nothing, retains nothing, dispatches nothing and asks for no presence. It does not recover or
close interrupted journals. Exit status is 0 when admitted and 2 when refused; `--json` includes the
commit, expected product hash, client and runtime build identities, basis size and structured objections.

The same checks also guard submission. The release destination must identify a repository resource
in format 3. The requested commit must equal the registered clone's locally known default branch
head, resolved through `refs/remotes/origin/HEAD`; a missing default branch or commit is an objection.
Every registered clone read by the gate must have no staged, modified or untracked files. Prepare or
refresh those refs separately: neither check nor submission fetches, checks out or repairs a clone.
The CLI supplies its full build identity automatically. Format 3 requires it to match the serving
runtime exactly, including the source commit; a release-number match alone is insufficient. Older
format requests that omit this identity keep their existing compatibility behavior.

A passing check describes the inputs at that instant. It grants no authority and does not reserve
the release identity. Submission repeats admission against current inputs before recording intent
and again before dispatch; use a fresh check after changing the product, sources or reviews.

The release as intent, then observed effect:

1. `vericairn release submit --product <id> --version X --by <id> --commit <exact-commit> --expected <product-hash> [--provider <id>] [--repository ...] [--ref ...] [--workflow ...] [--setting name=value]...`
   resolves the provider (the request's, else the product's declared one; neither is refused), the
   settings (the provider's defaults, then the product's declared settings, then the request's own; a
   missing required setting is refused), and writes an `operation` with status `not-started` under the
   identity `<provider>:<destination>:vX` with every setting in its target; then it dispatches and writes
   the revision that says what happened: `dispatched` with the run id, `uncertain` when no run was
   identified, or `known-failure` when the provider refused before any effect. The identity is claimed
   atomically before dispatch, while unrelated runtime operations keep answering. An existing
   `not-started` intent without a receipt has an unknown effect. Observe and reconcile the original
   identity after a restart or a failure to store the dispatch receipt. A dispatched or uncertain
   operation keeps that identity fenced, as does observed success.
   Only verified non-dispatch makes the original identity eligible for another claim.
   For an ordinary retry, `--reconciliation` describes how the earlier outcome was settled. For a
   checked exposure stop, use the current rendered approval and explicit `release observe --resume`.
   An active dispatch must return before cancellation or reconciliation. A retry can leave out or change
   any setting. Only the signed release commit and address list of an earlier record cannot be taken away.
   This computer's release journal says what each earlier attempt still permits. If you put an older copy
   of the records back, nothing is submitted, canceled or resumed from a step that the journal knows was
   followed by a later one: put the newest copy back first. While a submission may have started a build, its
   version belongs to the copy of the estate that submitted it. Another clone or a restored folder on that
   computer submits and cancels nothing of it, and its answer names the folder that holds the version. The
   proof of one build belongs to one Vericairn home: a second home, on the same computer or on another one,
   knows nothing of it. So submit a version from one home only. If you put a whole Vericairn home back, with its
   records and its journal, get the newest records before you go on with a release there. Until then that home
   can start a build that has run already. After it, what these records say of a start or a cancellation counts,
   although they are older than what this home wrote since. A submission that comes back
   with them counts as a start even if its record says that it was refused, because the journal no longer knows
   it: the version then needs the next number. While `release submit` or `release observe` runs, let nothing
   else change the estate's records, also no `git pull`. A cancellation says that nothing was started, so it is
   signed only in the folder and home that held the release. Anywhere else the answer says where to settle it,
   and an observation there can still record the build.

   When the last check before the provider call refuses an approved resumption, nothing was started and the
   stop stays. The answer names the cause, such as a changed file in a registered clone, a moved default
   branch or a due document. Correct it and run the same `release observe --resume` again: the approval still
   counts. If the product was revised, the release is held again, and you review and approve it with the
   product's current revision. If Vericairn ends before that new hold is written, run the same command again:
   its answer says whether the release goes on.

   When the computer stops in the short time between a resumption's record and its claim, that release can be
   neither resumed nor canceled: observe it, and use the next version number if there is no build. The records
   then show a resumption whose outcome nobody knows, and it counts as started whatever the release journal
   says, because a journal that was put back from a backup looks the same. Under GitHub's general proof no
   observation can record such a build. Look at GitHub for a run of the commit, and finish the release by hand
   if there is one, as described below.

   A second moment ends a version. When the last check cancels an attempt because the product or the approved
   evidence has changed, and the computer stops before the release journal knows of that cancellation, nothing
   was started, but the release does not go on. Use the next version number.

   What you record by hand while a release is held counts. A cancellation ends the release, on its own
   `operation` or on any of its stops: nothing is resumed any more, and the version needs the next number. This
   also holds for an earlier stop that another one followed, because the records do not say which of the two
   came first. `release observe --cancel` of a held release ends it in the same way, also in a copy of the
   records where a later stop holds it. If you record a start on the release's own `operation`, as
   `dispatched`, `uncertain` or `observed-success`, it is the version's one build, with or without its `run`.
   The release is then neither resumed nor canceled, and the answer leads to that run. Give the number as `run`
   in the `target` if you have it, and observe the release. A failure without a start changes nothing: the
   approval of the stop still counts. On the current stop's own record, a failure closes that stop, so it is not
   resumed either. A release whose records name a run is never canceled, whatever the release journal says. A version that a
   release record calls published or withdrawn at its destination is not submitted again. A `candidate` alone
   does not hold it, since you can record one before its build.

   When the release journal, or the list of claims that the folders of an estate share, cannot be read, every
   version stays held and the answer names the file. Do not delete it, and do not put an older one in its
   place: a release that has a build could then be started again. A backup is as dangerous as deleting the file,
   unless it was made after the last submission, resumption and cancellation of every release of the estate.
   Without such a backup, leave the file as it is and submit the next version number from another Vericairn
   home that has the newest records.

   While a living document of the
   product is due at level `refuse`, or is unavailable while it declares `refuse`, the submission is refused before the intent,
   naming every such document ([record-format-v2.md](record-format-v2.md#living-documents-due)). This first gate
   derives repository `covers` triggers and compares reviewed document bytes at a commit of each
   document's own repository. Documents in the release repository use the prepared exact commit;
   that clone's HEAD need not move. Documents in other
   repositories use their registered clones' HEAD commits, or the reviewed commit when HEAD is its ancestor.
   Newer or divergent HEADs still require review when content or covered paths changed. Repository identity
   follows resource revisions and the provider's location keys at the effective release destination,
   including a request override. A missing clearing review,
   unknown required commit, missing contribution or absent local Git object refuses the applicable
   gate. A refuse-level document with no registered clone refuses too, naming `vericairn sources clone`,
   unless the operator's signed, expiring grant of scope `release-document-uncompared:<declaration>@<version>`
   to the submitting principal excepts it; the intent names that grant, and the independent review reads
   the document at a commit of its own repository. A warn-level document with no registered clone is
   reported as not compared. The runtime neither fetches nor checks out anything,
   and the intent records the comparisons. Estate-file checks still read the estate's working tree.
   [Estate policies](policies.md) add their applicable refuse holds to this same conjunction, including
   unavailable sources and overdue duties. Format 3 requires the exact commit, expected product hash and
   acting principal's signature. The runtime re-evaluates after preparation and before dispatch and retains
   both bases when they differ. A refused gate makes no build or provider call; a changed admission after
   intent is canceled when authority permits, otherwise that identity remains for reconciliation.
2. `vericairn release observe --version X --by <id> [--product <id>] [--provider <id> --repository <destination>] [--qualified rid]... [--limitation text]... [--signing ...]`
   finds the operation (by provider and destination, by product and version, or by a destination one
   current operation alone matches) and observes the run and the draft through the provider that
   operation records. While the build runs, the answer gives its state and the run address. When completed
   build evidence or its draft is incomplete, the answer says what is missing. Both outcomes leave the
   candidate pending. The candidate evidence and observation preserve the hosted draft address.
   The runtime judges hosted evidence before recording uncertainty for an ordinary intent without a receipt.
   A provider route refusal leaves the original intent in place. When the run succeeded and the
   draft is complete, the runtime checks living documents again before recording success or a candidate:
   the release repository at the observed build commit, and other repositories at their own HEAD commits
   or newer reviewed commits under the same ancestry rule.
   A moved ref in either repository can therefore require a new review and observation.
   After that check the operation becomes `observed-success` and a `release` record with status
   `candidate` is written with every asset's platform and the bill of materials and notices taken from
   the profile, with the run as evidence, and with the release's own record formats: those the manifest
   of the documentation set in the draft states (`recordFormat`, which the build tooling writes from the
   build), read through the provider and held to the hash the checksum file names. A draft whose set
   states none, as the sets of 0.5.2 and earlier do, gets the formats of the Vericairn that observes it,
   and the candidate's evidence and the command's answer say so, for a superseding revision to correct.
   A completed failure with the exact dispatch receipt can be recorded as `known-failure`. The dispatched
   identity stays fenced. GitHub keeps incomplete run or draft proof pending, including a listed file
   missing from the draft. When a provider's draft reaches candidate admission with a listed file missing,
   `known-failure` identifies the missing file and holds candidate recording. The provider reports every
   name its checksum file lists (`ReleaseObservation.ChecksumNames`); one written before 0.9.4 reports none, and membership is then not
   judged. For an ordinary intent, `--cancel <reason>` records its disposition when the runtime has verified
   non-dispatch.

   A release begun before 0.9.7 can use the provider's built-in addresses and the commit of its exact
   recorded run when its first signed operation has neither an address list nor a release commit and the
   local dispatch journal has no later dispatch for that identity. New first records carry their
   provider's required facts, and subsequent revisions preserve those facts. For a record received
   through a restore, import, or join, the runtime cannot know more than its signed facts. A release that
   is already public is recorded from the candidate that 0.9.6 signed and the comparison with the published
   files, whatever its run shows now.

   **Before you upgrade to 0.9.7,** finish in 0.9.6 every version that it left refused, or without a build
   number because the answer to its submission was lost. `vericairn status` lists the release operations with
   their IDs, and `vericairn records show <operation-id>` shows the build number as `run` in the operation's
   `target`. Without `run`, the operation has no build number. 0.9.6 kept no proof that no build was started,
   so 0.9.7 neither submits nor cancels such a version, and its answers say so. A version that 0.9.6 held for
   review was never sent. 0.9.6 refuses to submit it again, and 0.9.7 cannot submit it either. After the
   upgrade, use the next version number for each of these.

   A candidate that 0.9.6 recorded without a build number does not go on while it is a draft. 0.9.7 cannot
   prove which build made the draft and gives no publish command for it. Accept the candidate, compare the
   draft's files with it, and publish the draft by hand at the provider. Then observe: the observation compares
   the published files with the candidate and records the publication.

   A release through a provider that is not installed here is recorded by hand: write the `operation` with
   `vericairn records new`, and its outcome as revisions of it. If a provider of that name is installed later,
   it neither submits nor observes that release unless the record states the facts it needs. When you take an
   older release's record as a template, leave out the evidence line that begins "Release admission basis".
   Only `release submit` writes it, and a first record by hand that carries it without the signed
   `releaseCommit` and `release-authorities` is refused. The facts `releaseStop` and `releaseStopHash` in a
   release's `target` say which approved stop the runtime resumed or ended. By hand, a revision keeps both as the
   record before it has them, and a cancellation adds neither. Any other one is refused, because the release could
   go on after it.
3. The operator accepts the exact candidate (`vericairn records new acceptance --by <operator id> --subject release:<id>:<hash> --body <file>`,
   whose body states `statement`, `basis` and `self`). Run `vericairn release observe` again immediately before publishing.
   The runtime repeats the original dispatch's draft proof and compares the proven tag, commit, and recorded
   artifact names, hashes, and byte sizes with the candidate. The command appears when the operator's
   acceptance of that exact candidate still stands and that comparison succeeds. If you restore the accepted draft at its recorded destination, observe it again. To release
   a different build, follow the corrective release procedure with a new version.

   The GitHub proof requires the draft's checksum manifest to list exactly the recorded artifacts. The candidate
   records their hashes. A manifest with the same valid lines in a different order still matches.
   When a GitHub draft names a branch and its release tag does not exist, the returned command sets
   `--target` to the accepted commit. An exact draft target or an existing tag at that commit needs no additional option.

   Publish by hand using the command from that observation. Vericairn's comparison covers the draft at observation
   time. The draft can change between observation and publication.

   While a check is still finishing in Workbench, asking for another check does nothing. The release page keeps
   its answer. In Workbench, the footer can show the estate summary during refresh, and the first answer returns
   when refresh finishes. The footer refers to the publish command under
   Publish by hand. It shows the command itself when the page listed no destination at the time of the check, and in
   an estate on record format 1 or 2. Observe again after the check has finished, and use the command that the
   release page shows.

   A release provider that does not put the accepted commit into its publish command can publish a newer commit when
   the draft names a branch that has moved. Vericairn checks the commit after publication, and the answer says so when
   the provider reports a branch as the draft's target. Before you run such a command, check at the provider that the
   branch still points to the candidate's commit. If the provider reports another commit after publication, observation
   refuses and records nothing. The GitHub provider sets the accepted commit when the draft names a branch and the
   release tag does not exist.
4. `vericairn release observe` again records the observed publication as the `published` revision of the
   candidate. The runtime requires the operator's acceptance (`release.unaccepted`). When publication
   observation follows redirects in a format-3 estate, it signs a separate release observation pinned to the
   exact publication with the sanitized hops. A signing key that requires presence prompts separately for the
   observation.

   **When checked observation cannot finish a release.** Reconcile the original provider identity and hold for
   the operator's own release-specific decision. This fallback uses the original run and starts no other. After
   the operator has verified that run and its draft by hand:

   1. Write the successful revision of the operation. Take the body of its current revision
      (`vericairn records show <operation-id> --json`), keep every signed fact in its `target`, above all
      `releaseCommit` and `release-authorities`, and change only `status` and `observed`. A revision that leaves
      out one of these facts is refused, and the refusal names it.
   2. Record the candidate with the commit the run built and each file of the draft by its name, SHA-256 and
      size, without the checksum file itself. Its evidence pins the revision from step 1: the `location` is
      `release-build-operation:<id>` and the `hash` is that revision's hash. The publication is recorded only
      for a candidate with this pin.
   3. Check the candidate's own files, not a local build. Compare each file's name, size and SHA-256 with the
      draft and its checksum file. Install the build on every platform that the candidate names as qualified, and
      run the product's main tasks with it on a copy of real data. For Vericairn itself these are a submission
      check, a signed write and a full `vericairn estate check`, on a copy of the estate. Keep the output. A
      failed check holds the publication.
   4. Accept the candidate by its exact ID and hash, and publish by hand. Then observe again: the runtime compares
      the published files with the candidate and records the publication.

   For example, for run 4711 of version 1.4.0, whose operation revision is `<operation-id>`:

   ```sh
   vericairn records new operation --by <operator-id> --subject product:<product-id> --supersedes <operation-id> --body build.json
   vericairn records new release --by <operator-id> --subject product:<product-id> --body candidate.json
   vericairn records new acceptance --by <operator-id> --subject release:<candidate-id>:<candidate-hash> --body accept-release.json
   gh release edit v1.4.0 -R github.com/example/widget --draft=false --latest
   vericairn release observe --version 1.4.0 --product <product-id> --by <operator-id>
   ```

   `build.json` is the current body with these two members in place of its own:

   ```json
   {
     "status": "observed-success",
     "observed": {
       "summary": "Run 4711 succeeded. Its draft attaches every file that the checksum file names.",
       "reference": "4711",
       "url": "https://github.com/example/widget/releases/tag/v1.4.0",
       "at": "2026-12-24T14:00:00Z"
     }
   }
   ```

   `candidate.json` pins the revision that the first command wrote, by its ID and hash:

   ```json
   {
     "version": "1.4.0",
     "repository": "example/widget",
     "commit": "<release-commit>",
     "status": "candidate",
     "artifacts": [
       { "name": "widget.zip", "hash": "<widget-hash>", "bytes": 40, "platform": "any" },
       { "name": "widget-manual.txt", "hash": "<manual-hash>", "bytes": 20, "platform": "any" }
     ],
     "recordFormat": { "reads": [1, 2, 3], "writes": 3 },
     "evidence": [
       {
         "summary": "Exact successful release build operation.",
         "location": "release-build-operation:<build-id>",
         "hash": "<build-hash>"
       },
       { "summary": "Run 4711 and its draft were compared by hand." }
     ],
     "qualified": [],
     "signing": "unsigned developer build",
     "limitations": []
   }
   ```

   A separate decision may authorize an out-of-band first dispatch only after verified non-dispatch and
   fencing the previous dispatch path.

   From 0.9.7 (FIX-210), when an enabled flow step reserves `publish` for this release, the holder records
   publication even if the step is still waiting on earlier work. The current operator holds that act, and
   only the current operator observes a live release. The reservation follows the step's resolved inputs and
   ends if a decision skips the step. Anyone else's request is refused before the provider is read. Where the
   flow reserves the publication, the refusal names the operator and the exact observation command. If the
   release is already published in the estate, the operator can use that command to record fresh evidence
   against the existing release when the step lacks evidence it can count, including when an early
   observation's author lost the act before the step was due. That evidence is one signed observation, which
   also carries any redirects followed for it. Recovery uses the same due time as the flow, including when
   publication is delayed from a release commit confirmed by its verification provider. An unrelated release
   cannot use up this release's confirmation time. If a required confirmation is unavailable or the
   publication evidence changes while the operator is signing, observation reports the problem and records
   nothing.
5. `vericairn estate upgrade --to X --by <principal>` pins the estate to the published release (for Vericairn itself; the
   bootstrap fetches `vericairn-<version>-<platform>` by the hash the published record names).

`vericairn status` lists every current operation with its state; one that is not observed-success or
canceled needs attention.

A goal can ask that no living document of a product be due, with the record predicate `{"type": "living-document",
"product": "<id>", "state": "due", "max": 0}` among its completion conditions. It follows the product across the
revisions of its record as the release gate does, counts every document due at any level, and is never met while a
document of the product names a contribution no installed pack provides, so a goal such as "release 0.6.0" is not done
while one of its documents is due ([record-format-v2.md](record-format-v2.md#a-goals-completion-conditions)).

A release's documentation set (for Vericairn, `docs/releases/<version>/`) carries a manifest the product's
build tooling writes from the build; from 0.6.0 it states the record formats the build reads and writes,
which step 2 reads from the draft. `vericairn docs notes --from <previous> --to <version> --out <set>`
writes the set's release notes from the estate's records and records their window in the manifest
(`notes: {from, to}`, the records dated after `from` and up to `to`). The notes begin where the notes of
the previous set, the directory `<previous>` names beside `<set>`, ended, so no record falls between two
sets for records present when generation runs. To include records imported later with earlier dates, use
`--since <timestamp>` to widen the next window. The manifest records that exact start, and the introduction
states it and explains that the overlap includes records missed by the previous set. A start later than the
previous end is refused before writing either file, as is a previous set whose end cannot be read.
For a previous set that records no window, as 0.5.2's and earlier sets do, they begin at the end its
notes state, to the minute, and with no previous set at the previous publication (also the latest permitted
explicit start). Until the version's publication is recorded they end at the second before they are generated.
From 0.8.4, decisions, work orders, acceptances, identity and policy records, and migrations appear once per
supersession chain in the window, using the revision current at its inclusive end. Each revised entry names
the revisions it replaces, earliest first, including revisions recorded before the window. A revision dated
after the window leaves the entry at the wording current at that end. The document revision section and
both release history sections keep listing each revision, including candidates and publications. Result
sections retain their existing selection and current-state acceptance rules described below.

The "Milestone and release acceptances" section includes each operator acceptance of a release in that
window, including one labeled `self` because the operator recorded the candidate. Other self acceptances,
including a builder's acceptance of its own ordinary work, stay out of that section.

To render the 0.9.6 notes from the estate's records, use
`vericairn docs notes --from 0.9.5 --to 0.9.6 --out docs/releases/0.9.6`.
The exclusive start follows 0.9.5's recorded end at `2026-12-08T03:26:06Z`.
The command writes its exact window to the manifest.

The product's CLI test suite checks every file of each frozen set against
`docs/releases/frozen-sha256.json`: changed bytes, missing files and added files fail the guard. Published and withdrawn
sets stay indexed; corrections belong in the next set, never in an indexed file or its recorded hash. A new set remains
editable until frozen and indexed. The reference generator also refuses a destination inside an indexed set.
`docs notes` still relies on the test guard: run it only against a set that has not been frozen.
From 0.9.4 (DOCS-38) each set also holds `llms.txt`, a machine-readable index linking each of its documents by title,
and `llms-full.txt`, every document in one file; the repository's root `llms.txt` points at the current set's, and the
MCP server offers the release's index as a resource ([MCP](mcp.md#resources-084)). The frozen-set test holds every set
that declares them to what its documents render.
From 0.9.2 (DOCS-11) the build tooling assembles, freezes and indexes a set itself: `vericairn-docs assemble`, `insert`,
`freeze`, `index` and `prepare`, which refuse to change a frozen set
([operator's guide](operator-guide.md#preparing-a-set-with-the-build-tooling-092)). The guard requires every set the release
index links, every set directory except the build's own version until it is frozen, and each set before 0.6.0 to stay
indexed, so freezing a set no longer edits the test.

Generated API parameter rows omit the description separator when there is no description and carry no trailing
spaces. Admission rows in the notes name a scope only when the record supplies one; format-2 admissions have no
legacy scope label.

When a review or acceptance names an earlier work-order revision, the estate check asks for reconsideration only
while that judgment remains current. Superseding it with a judgment of the current revision clears the earlier
`record.subject-stale` and `acceptance.unresolved` findings, as in FIX-05. A replacement that still names an earlier
revision remains flagged, and historical records still have their integrity and authority checked.

For a published release, the progress report and release notes list the results that stood when publication was
recorded. Draft release notes list the results that stand when the notes are rendered. A listed result appears under
**Work accepted** when a current acceptance pins either
that result's exact hash or its work order's current revision and hash. This includes another principal's results with
no acceptance of their own; it classifies the work and does not accept those result records. An acceptance of an earlier
work-order revision does not count for the current revision. From 0.7.2, **Work accepted** has one entry per work order,
naming its latest accepted current result in the window (by recorded time, then identifier) and its acceptance. Earlier
results and attempts are reachable from the entry with `vericairn work observe <key>`. Later unaccepted results and results
of other unaccepted work appear under **Work recorded, not yet accepted**. Frozen sets remain unchanged.
A published release's rows also keep an acceptance that stood at publication and name the work-order revision it covered.
The progress report uses the same classification for each published release.

## The release and upgrade flows (0.9.2)

From 0.9.2 (PROC-07) the software pack declares a release and an estate's upgrade as flows, built-in template versions every
estate has without copying files. It ships `vericairn.software/release` 1.0.0 and `vericairn.software/upgrade` 1.0.0.
From 0.9.7 (FIX-224), the release flow also has version 1.0.1. A release runs as a goal on the release flow, from its placed
work to its closed carrier. Records of work done outside the run can satisfy the pinned flow's steps. On 1.0.1, the recorded
verification only names the CI run for the gate. Each evaluation of `release-commit` requires live confirmation with the
declared CI provider. A restored clone that holds the signed verification can complete the step when its runtime confirms
the run. The step stays open while confirmation is unavailable or when the product declares only a local check. See the
[release check procedure](#verifying-the-release-commit-in-101) and the
[operator guide](operator-guide.md#the-software-release-and-upgrade-flows-092) for the steps, their owners and their traps.

The release flow's steps are `placed-work`, `docs-before-freeze`, `docs-set`, `release-commit`, `reviews-at-commit`, `gate`,
`submit`, `candidate`, `review`, `accept` (reserved `accept-release`), `publish` (reserved `publish`), `observe`,
`upgrade-estate` (optional, off by default), `docs-after` and `close`, with the `withdraw` branch's `withdraw`, `delete-draft`
(reserved `publish`) and `observe-withdrawal`. Each trap that earlier releases taught is checked before the step it guards:

| Trap | Step | Read from |
| --- | --- | --- |
| A guide naming an earlier release as current, or preparation wording | `docs-before-freeze` | `docs pass --before --record`'s verifications |
| A set frozen before the guides' pass; notes rendered before the carrier's work closed; an ask about the carrier, such as a security section's approval, still waiting | `docs-set` | The guides' verifications; the carrier's work orders; asks about the carrier |
| A declared document changed after its clearing review | `reviews-at-commit` | The product's living documents |
| A client of another build than the serving runtime, a clone without a default head, a held document | `gate` | `release submit --check`'s objections, which its action runs |
| A withdrawn candidate's draft left at the provider | `gate` | The repository's draft-deletion intents |
| An uncertain submission | `submit` | The submission's operation |
| A publication command before the acceptance names the candidate, or for another channel | `publish` | The operator's acceptance; the candidate's channel |
| A runtime of an older release serving the estate after an upgrade | the upgrade's `runtime` | `estate verify`'s verifications |

The upgrade flow's steps are `check`, `upgrade`, `runtime`, `verify`, `adopt`, the root operator's one adoption of history
checkpoints, which waits on that person and which no agent's checkpoint completes, and `docs`.

Two commands record what the flows read. `vericairn docs pass <version> --before --documents docs/releases/documents.json --record --by <principal>`
checks the version-tracking guides and records each check's outcome as a verification of the product at the guides' commit;
`vericairn estate verify --by <principal>` records which runtime serves the estate here and whether the estate check passes with
it. Both supersede their earlier verification of the same check and version, so the latest outcome is the current one
([CLI](cli.md#vericairn-docs-pass---before-092)). Accepting, publishing and deleting a withdrawn draft remain the operator's:
each waits as an operator request whose exact command appears only when the step is next, and only records an operator signed
complete it. A shipped flow's publish request carries a command rendered from its template without checking the current draft.
Run `vericairn release observe` first and use the command it returns after comparing the draft.

### Verifying the release commit in 1.0.1

Declare the release repository and its check in the format-3 product record's
`release.verification`. An operator or a principal with the `administer` scope records
the declaration. Set `repository` to the original ID of the repository resource.

In 0.9.7, the supported CI contract is the reviewed Vericairn GitHub Actions dispatch.
Set `ci.method` to `github-actions`, `ci.event` to `workflow_dispatch` and
`ci.requiredJobs` to `["ci-gate"]`. Set `ci.workflow` to the numeric ID of
`.github/workflows/ci.yml` as a string. The command
`gh api repos/owner/name/actions/workflows/ci.yml --jq .id` displays the ID.
The runtime requires the exact reviewed bytes of `.github/workflows/ci.yml` and
its same-commit reusable `.github/workflows/package.yml`. Jobs that check out
repository files use the dispatch commit, and `ci-gate` requires the full checks
and all shards in that commit's platform plan. Once the release result is recorded,
both `goal next` and `goal next --json` flag an unsupported required-job list and
point to this procedure, even before a verification is recorded.

Set `ci.workflowHash` to the SHA-256 of a canonical JSON manifest. The manifest
maps the entry workflow and each same-commit reusable workflow's repository-relative
path to the SHA-256 of its bytes. Its `checkoutTree` entry is the Git root tree ID
of the reviewed commit, binding the full checkout including scripts, configuration
and local actions. Each distinct release tree needs its own pin. Review changes
to the checked-in inputs before updating it. Changes to either workflow need
runtime support for the new reviewed bytes. Calculate the pin by passing the
reviewed commit and both workflow paths to this command.

```sh
python3 - "$reviewed_commit" .github/workflows/ci.yml .github/workflows/package.yml <<'PY'
import hashlib
import json
import subprocess
import sys

commit, *paths = sys.argv[1:]
def sha256(data):
    return "sha256:" + hashlib.sha256(data).hexdigest()

manifest = {path: sha256(subprocess.check_output(["git", "show", f"{commit}:{path}"]))
            for path in paths}
manifest["checkoutTree"] = subprocess.check_output(
    ["git", "rev-parse", "--verify", f"{commit}^{{tree}}"], text=True).strip()
print(sha256(json.dumps(manifest, sort_keys=True, separators=(",", ":")).encode()))
PY
```

For a product without declared CI, set `local.command` to the program and its arguments
as an array. A local declaration lets you run and record the check while the step waits.
If both are present, the flow requires a pass from the declared CI.

```json
{
  "repository": "<original repository resource ID>",
  "ci": {
    "method": "github-actions",
    "workflow": "12345",
    "event": "workflow_dispatch",
    "workflowHash": "sha256:cfad839b34b1ebcab18fc447a3b2a2f65c74325573d7e7e13cb33e6cb84a0582",
    "requiredJobs": ["ci-gate"]
  },
  "local": { "command": ["dotnet", "test"] }
}
```

After the merge, record the frozen index from the release checkout as the `frozen-index`
output with its SHA-256 and media type `application/json`. In the same result, name
the original repository resource ID from the declaration, the full base commit before
the release change, the full merged release commit and the target branch that received it.

Use this result body with the repository ID, commits, branch and index digest from
your release. Record it against the exact ID and hash of the `release-commit` attempt.

```json
{
  "outcome": "completed",
  "summary": "Froze the index at the merged release commit.",
  "outputs": [
    {
      "name": "frozen-index",
      "hash": "sha256:3333333333333333333333333333333333333333333333333333333333333333",
      "mediaType": "application/json"
    }
  ],
  "evidence": [],
  "checks": [],
  "limitations": [],
  "unresolvedEffects": [],
  "nextStep": "Record the passing release check.",
  "change": {
    "repository": "<original repository resource ID>",
    "base": "0123456789abcdef0123456789abcdef01234567",
    "head": "89abcdef0123456789abcdef0123456789abcdef",
    "target": "main"
  }
}
```

Give both verification commands the ID of the **current** resource record in that
repository's revision history. Use `check observe` with the workflow **run** ID to
record the CI verification. For a product with only a local check, use `check run` with
the root of a clean checkout of the release commit and the declared program and arguments
in order. The checkout must be clean at the same commit when the check finishes.

```sh
vericairn check observe --resource <current repository resource ID> --run <workflow run ID> --by <principal>
vericairn check run --resource <current repository resource ID> --in <release checkout> --by <principal> -- dotnet test
```

The verification must have outcome `passed`, pin the current resource revision by
ID and hash as its subject, and give the exact release commit in `body.commit`.
The gate matches the method, `environment.checkSource` and the observed repository
in `environment.repository`. That repository is identified by its canonical origin
or, for a local repository with no remote, by its declared root commit.

- `check observe` records the GitHub Actions outcome, commit and run URL. The direct API
  read also records the reported workflow and attempt, and the manifest hash when it confirms
  the checkout of an exact dispatch. The fallback records the workflow ID and repository when
  available.
  Dispatch the reviewed workflow at a ref pointing to the exact merged release
  commit. Pull request runs may check out a synthetic merge and are ineligible.
- Local evidence is an automated observation with exit code 0 and
  `body.commandArguments` containing the executed program and each argument in
  order. The local source ID is the SHA-256 of the canonical JSON argument array.
  The runtime retains the verification and its receipt for a passing declared
  check in its private state outside the estate checkout and run workspaces.

The verification's signature identifies its author. For CI evidence, the record
only names the run and attempt. Each time the runtime evaluates `release-commit`,
it confirms directly over HTTPS with GitHub that the exact attempt completed
successfully by the record time, ran the declared workflow for the full release
commit in the declared repository, used the reviewed workflow bytes, and passed
`ci-gate` under that checkout contract. It recomputes the manifest from that
commit's tree and workflow bytes and compares it with the declared pin. The
runtime needs a fresh provider response even if an earlier evaluation passed.
A restored clone can use the same signed verification when its runtime confirms
the run, even if that machine has never run `check observe`.

All provider confirmations in one evaluation share an eight-second budget that
starts with the first provider read. Pointers to the same run and attempt under
the same confirmation criteria share one live confirmation within that evaluation.
Each record still has to meet its own eligibility checks. If the provider does
not answer in time and no passing verification has been confirmed, the step
stays open. Both `goal next` and `goal next --json` name the verifications still
awaiting confirmation and ask you to check provider access and retry.

The live check uses GitHub's public API. The step stays open if GitHub cannot
be reached, rate-limits the request, requires authentication for the run, or
cannot confirm the run or required job. Restore provider access or supply a run
that the runtime can confirm. An unsupported CI method, workflow definition, or
job declaration also leaves the step open. Use the supported GitHub Actions
dispatch, job and tree pin described above for 0.9.7.

A local check can run and record its pass while the step waits. A check uses the
caller's checkout, and processes under the same OS account can write local
receipt state. In 0.9.7 the step waits for the enrolled observer (CODE-217, 0.9.8)
or a declared CI. CODE-217 takes the fixed snapshot of the exact commit and an
observer-only receipt write boundary.

At the optional `expires` time, the verification stops counting. A current
passing verification can satisfy the step again after live confirmation. While
the step waits, `goal next` and `goal next --json` name the full commit and
declared source. Both forms also name a matching verification when one is
recorded and explain why the step is waiting.

Adopt this rule with `--flow vericairn.software/release@1.0.1` or with a new pin to an
[extension of that exact base](templates.md#the-software-packs-flows-092). A goal pinned
to release flow 1.0.0 still completes this step on the frozen index alone. The tally example
uses 1.0.0.

### Worked example of releasing tally 0.2.0

Example Ventures uses `vericairn.software/release` 1.0.0 to release `tally`. Its public estate records `tally` 0.1.0 and
its later upgrade. The example uses an estate snapshot from 0.9.6. Use the current Vericairn CLI and Community's `goal step` to take the release one step at a time.
[Public example estate on Vericairn 0.9.6](https://github.com/Vericairn/vericairn-example-estate/tree/a9c128630b4b52f237c04c4eb54077e9e6a5be9e)

Start in a scratch estate with a registered Git clone, a product named `tally` with a published version 0.1.0,
and admitted principals for the operator, maintainer, reviewer, evaluator and sponsor. In the agents variant,
also admit the builder and provision its coding harness. Replace each `${...}` placeholder with the exact record ID,
hash or local file path from your estate. Use your provider's workflow, draft and publication observations.

Create the carrier with prose scope and place a work order in it. Give the maintainer a brief scoped to
`path:docs/install.md`. The maintainer records an attempt, adds an example to the installation guide, commits it in the
tally clone and records the revised guide as a `text/markdown` output by hash. Review the exact result with outcome
`pass` and accept it with that review as the basis and `self` set to false.

Choose the agents or people variant and follow its blocks alongside the shared steps. The roster's `release-manager`
must be the builder for the agents variant or the operator for the people variant. Set the `reviewer` to the person who
reviews release candidates and set `submitter`, `decider` and `publisher` to the operator. The agents variant tries activating
a legacy proposal with only the carrier's prose scope. Activation refuses it with `flow.permitted-paths`. Both variants
propose and activate a new goal with `--flow-path docs/**`.

The first docs pass reports the prior-version token and holds `docs-before-freeze`. Edit the guide and notes to name the
new release, commit the correction, and repeat the pass. Both `docs-set` and `release-commit` must preview and carry
exactly `path:docs/**` when the goal supplies the typed path. The agents variant sets `${builderCommand}` to the
launcher's command. Establish the repository's baseline at the head captured when you registered the clone.
After correcting the guides, render and review the range from that baseline to the corrected commit. Use
`--json` on each `sources render-review`. Record the baseline and range reviews using the returned
`subject`, `range` and `renderedHash`. For each `records new review --embedded` command, use an interactive
terminal on the runtime's Mac. Inspect the exact material shown, enter `yes`, then sign with the admitted
presence device so the runtime can verify the review when it admits the run.
[Baseline and instruction review procedure](holds-reads-sends.md#establish-one-baseline)

Preview both agent steps with the same repository and launcher settings they will use at dispatch. The
first `docs-set` preview refuses because the instruction bytes lack a rendered review. Render the instruction
inventory with `--instructions`, then record the review using its returned `subject` and exact `files` pins.
The second preview reports `file-owner-only` when the worker can use a person's unattended signing key.
The passing previews use a worker with separate custody. Save each passing JSON preview and pass that file
to the matching dispatch with `--basis`. The worker launches the builder, whose run-bound MCP server records
each attempt and result.
In the people variant, record that evidence with the CLI. For `docs-set`, the result outputs are
`manifest` and `notes`. For `release-commit`, record the `frozen-index` output from the release checkout.
Supply each output's hash and media type. Use that exact checkout commit and the product hash for the gate.

When a submission's receipt is uncertain, observe that same identity before trying again. The reviewer uses their MCP
session to read the candidate with `record_get`, then records an operator review of its exact hash. The decider accepts that candidate
with the passing review as the basis. The flow requests publication once `publish` is next. The operator runs
`vericairn release observe` immediately before publishing and uses the command from that observation.

To withdraw in the agents variant, delete the draft at the provider and close the request. Copy the withdrawal operation's
body, set its status to `dispatched` and set `dispatchedAt` to the actual dispatch time. Record that successor and observe
the draft's absence. Propose the corrective revision for 0.2.1, update its guides and check them. The new check makes
`docs-set` stale, so prepare the set again.

To publish in the people variant, take the publication request, publish as the operator at the provider and observe the
publication. Run the documentation pass, accept the release carrier and record the evaluator's verdicts. The sponsor
then accepts the goal.

<!-- example:E1 -->
```sh
vericairn templates show vericairn.software/release --version 1.0.0
```

**Agents variant**

```sh
vericairn sources render-review '${resource}' --head '${previousCommit}' --json
vericairn records new review --by '${operator}' --subject '${baselineSubject}' --body '${scratch}/baseline-review.json' --embedded
```

**Both variants**

```sh
vericairn records new work-order --by '${operator}' --body '${scratch}/release-carrier.json' --expected '${carrierBodyHash}'
vericairn records show '${carrier}'
vericairn records new work-order --by '${operator}' --body '${scratch}/placed-work.json' --expected '${placedHash}'
vericairn work assign '${work}' --contributor '${maintainer}' --by '${operator}' --repository '${resource}' --brief '${scratch}/placed-brief.json'
vericairn work attempt '${placedAssignment}' --by '${maintainer}' --workspace 'The tally product repository' --note 'Explain the tally formula in the guide.'
git -C '${scratch}/tally' commit -am 'Document the tally formula'
vericairn work result '${placedAttempt}' --by '${maintainer}' --body '${scratch}/placed-result.json'
vericairn records new review --by '${operator}' --body '${scratch}/review-placed-work.json' --subject 'result:${placedResult}:${placedResultHash}'
vericairn records new acceptance --by '${operator}' --body '${scratch}/accept-placed-work.json' --subject 'result:${placedResult}:${placedResultHash}'
vericairn records show '${placedAcceptance}'
```

**Agents variant**

```sh
vericairn records new roster --by '${operator}' --body '${scratch}/agent-roster.json'
vericairn records new work-order --by '${operator}' --body '${scratch}/legacy-carrier.json'
vericairn records new goal --by '${operator}' --body '${scratch}/untyped-goal.json'
vericairn goal activate '${untypedGoal}' --by '${operator}'
vericairn goal show '${untypedGoal}'
```

**People variant**

```sh
vericairn records new roster --by '${operator}' --body '${scratch}/people-roster.json'
```

**Both variants**

```sh
vericairn goal propose --by '${operator}' --title 'Release tally 0.2.0' --objective 'Release tally from reviewed work and guides.' --done '{"type":"acceptance","subject":"${carrier}"}' --done '{"type":"release","subject":"${product}","fields":{"version":"0.2.0","status":"published"}}' --done '{"evidence":"The notes describe what changed in tally.","check":"Read the notes against TALLY-1."}' --work-order '${carrier}' --budget wallMinutes=60 --budget attemptsPerStep=3 --flow 'vericairn.software/release@1.0.0' --subject 'carrier=${carrier}' --subject 'product=${product}' --subject version=0.2.0 --subject repository=Example/tally --flow-path 'docs/**' --sponsor '${sponsor}'
vericairn goal activate '${goal}' --by '${sponsor}'
vericairn goal show '${goal}'
vericairn docs pass 0.2.0 --before --documents '${scratch}/tally/docs/releases/documents.json' --product tally --record --by '${operator}'
vericairn goal show '${goal}'
git -C '${scratch}/tally' commit -am 'Correct the tally guides for 0.2.0'
vericairn docs pass 0.2.0 --before --documents '${scratch}/tally/docs/releases/documents.json' --product tally --record --by '${operator}'
vericairn goal show '${goal}'
```

**Agents variant**

```sh
vericairn sources render-review '${resource}' --head '${commit}' --base '${previousCommit}' --json
vericairn records new review --by '${operator}' --subject '${rangeSubject}' --body '${scratch}/range-review.json' --embedded
```

**People variant**

```sh
vericairn goal step '${goal}' --by '${operator}' --repository '${resource}' --check
```

**Agents variant**

```sh
vericairn goal step '${goal}' --by '${operator}' --repository '${resource}' --setting 'command=${builderCommand}' --check
vericairn sources render-review '${resource}' --head '${commit}' --instructions --json
vericairn records new review --by '${operator}' --subject '${instructionsSubject}' --body '${scratch}/instructions-review.json' --embedded
vericairn goal step '${goal}' --by '${operator}' --repository '${resource}' --setting 'command=${builderCommand}' --check
vericairn goal step '${goal}' --by '${operator}' --repository '${resource}' --setting 'command=${builderCommand}' --check --json > '${scratch}/docs-set-preview.json'
vericairn goal step '${goal}' --by '${operator}' --repository '${resource}' --setting 'command=${builderCommand}' --basis '${scratch}/docs-set-preview.json'
vericairn records show '${docsAgentAssignment}'
```

**People variant**

```sh
vericairn goal step '${goal}' --by '${operator}' --repository '${resource}'
vericairn records show '${docsAssignment}'
vericairn work attempt '${docsAssignment}' --by '${operator}' --workspace 'The tally product repository' --note 'Prepare the tally documentation outputs.'
vericairn work result '${docssetPersonAttempt}' --by '${operator}' --body '${scratch}/docs-set-result.json'
vericairn goal step '${goal}' --by '${operator}' --repository '${resource}' --check
```

**Agents variant**

```sh
vericairn goal step '${goal}' --by '${operator}' --repository '${resource}' --setting 'command=${builderCommand}' --check --json > '${scratch}/release-commit-preview.json'
vericairn goal step '${goal}' --by '${operator}' --repository '${resource}' --setting 'command=${builderCommand}' --basis '${scratch}/release-commit-preview.json'
vericairn records show '${commitAgentAssignment}'
```

**People variant**

```sh
vericairn goal step '${goal}' --by '${operator}' --repository '${resource}'
vericairn records show '${commitAssignment}'
vericairn work attempt '${commitAssignment}' --by '${operator}' --workspace 'The tally product repository' --note 'Prepare the tally documentation outputs.'
vericairn work result '${releasecommitPersonAttempt}' --by '${operator}' --body '${scratch}/release-commit-result.json'
```

**Both variants**

```sh
vericairn goal show '${goal}'
vericairn release submit --provider github-releases --product '${product}' --version 0.2.0 --repository Example/tally --by '${operator}' --commit '${commit}' --expected '${productHash}' --check
vericairn release submit --provider github-releases --product '${product}' --version 0.2.0 --repository Example/tally --by '${operator}' --commit '${commit}' --expected '${productHash}'
vericairn goal show '${goal}'
vericairn release observe --version 0.2.0 --repository Example/tally --by '${operator}' --qualified linux-x64 --limitation 'The workflow and draft use a test provider.'
vericairn goal show '${goal}'
# MCP: record_get {"id":"${candidate}"}
vericairn records new review --by '${reviewer}' --body '${scratch}/review-candidate.json' --subject 'release:${candidate}:${candidateHash}'
vericairn goal step '${goal}' --by '${operator}' --repository '${resource}'
vericairn goal show '${goal}'
vericairn records new acceptance --by '${operator}' --body '${scratch}/accept-candidate.json' --subject 'release:${candidate}:${candidateHash}'
vericairn goal show '${goal}'
```

**Agents variant**

```sh
vericairn release withdraw '${candidate}' --by '${operator}' --expected '${candidateHash}' --provider github-releases --reason 'Prepare a corrected tally candidate.'
vericairn goal step '${goal}' --by '${operator}' --repository '${resource}'
vericairn operator done '${deleteRequest}' --by '${operator}' --link https://example.invalid/tally/releases
vericairn records show '${deleteClosure}'
vericairn records show '${withdrawal}'
vericairn records new operation --by '${operator}' --subject 'release:${withdrawn}:${withdrawnHash}' --supersedes '${withdrawal}' --body '${scratch}/deletion-dispatch.json' --expected '${withdrawalHash}'
vericairn release observe --version 0.2.0 --repository Example/tally --by '${operator}' --qualified linux-x64 --limitation 'The workflow and draft use a test provider.' --withdrawal '${withdrawal}'
vericairn goal show '${goal}'
vericairn goal propose --by '${sponsor}' --title 'Release tally 0.2.1' --objective 'Release tally from reviewed work and guides.' --done '{"type":"acceptance","subject":"${carrier}"}' --done '{"type":"release","subject":"${product}","fields":{"version":"0.2.1","status":"published"}}' --done '{"evidence":"The notes describe what changed in tally.","check":"Read the notes against TALLY-1."}' --work-order '${carrier}' --budget wallMinutes=60 --budget attemptsPerStep=3 --flow 'vericairn.software/release@1.0.0' --subject 'carrier=${carrier}' --subject 'product=${product}' --subject version=0.2.1 --subject repository=Example/tally --flow-path 'docs/**' --supersedes '${goal}' --sponsor '${sponsor}'
vericairn goal activate '${correction}' --by '${sponsor}'
git -C '${scratch}/tally' commit -am 'Prepare tally guides for 0.2.1'
vericairn docs pass 0.2.1 --before --documents '${scratch}/tally/docs/releases/documents.json' --product tally --record --by '${operator}'
vericairn goal show '${correction}'
```

**People variant**

```sh
vericairn goal step '${goal}' --by '${operator}' --repository '${resource}'
vericairn release observe --version 0.2.0 --repository Example/tally --by '${operator}' --qualified linux-x64 --limitation 'The workflow and draft use a test provider.'
vericairn docs pass 0.2.0 --product tally
vericairn records new acceptance --by '${operator}' --subject 'work-order:${carrier}:${carrierHash}' --body '${scratch}/close-release.json'
vericairn goal evaluate '${goal}' --by '${evaluator}' --summary 'Read the release, its notes and the placed work.' --verdict '3:met:The notes describe the change in TALLY-1.' --read '3:${published}'
vericairn goal accept '${goal}' --by '${sponsor}' --statement 'Tally 0.2.0 is published and its release carrier is closed.'
vericairn goal show '${goal}'
```

**Both variants**

```sh
vericairn estate check
```
<!-- /example:E1 -->

In Workbench, open the release workspace and enter the exact release commit. **Check submission (nothing recorded)**
shows the measured basis. After submission, **Observe the run, the draft and the publication** records the candidate once
the draft is complete. Open the release goal in Goals to see the completed candidate step and the publication hold
until review and acceptance. Open that candidate in the review workspace to see its exact hash.
[Workbench release workspace](workbench.md#what-exists)

The tier 1 in-process journey uses a presence stand-in to record the baseline, range and instruction-file
reviews. Its first agent preview explicitly checks the missing instruction-file review diagnostic. Its builder
stand-in records through MCP and has no outward tool channels.

The tier 2 archive agents variant checks that both agent previews refuse with `operation.exposure` and
identify uncovered workspace commits. It takes `docs-set` as a person to reach the agent preview of
`release-commit`, then completes that step as a person and checks withdrawal, the return to `docs-set`
and estate validation. It also checks the exact typed paths and the refusal to activate with prose alone.

The archive test's people variant starts with the previous published CLI. Its setup omits `--flow-path`
from the goal proposal. With the CLI from 0.9.3, it also omits `--repository` from the work assignment. After the sponsor activates
the goal, the test switches to the candidate executable. It uses the supplied `candidateVersion` and
`candidateInputs` to preview and apply the one-way upgrade of the same estate, then continues the people
variant with the candidate CLI.

The fixture's agent device enrollment carries outside-derived exposure. The journey exercises the
refused admission path. It does not demonstrate admission of a shell-capable build with no reads or
dispatch of a read-only review of the placed work. In 0.9.5 (GOAL-15), a person with verified presence can
sign a rendered review of an exact record revision to cut that record's exposure. For a stopped checked
change, the addressed operator reviews the pinned effect, signs the exact rendered request outcome and
resumes or cancels the original operation. See [run admission and outward effects](holds-reads-sends.md).
The walkthrough records the candidate review as the release flow's review operation. It does not exercise
either rendered approval path.

Phone review in the Remote example is planned for E4's journey in 0.9.7. The web client follows `DESIGN-73`.

## The first standing roles (0.9.4)

From 0.9.4 (PROC-08) three standing roles ship as built-in flows with triggers, available through `templates list` and
`templates show` without copying files: `vericairn.estate/duty-carrier` 1.0.0, `vericairn.software/researcher` 1.0.0 and
`vericairn.software/bug-hunter` 1.0.0. Each declares its trigger kinds, one role with its brief, one work step and the outputs it
records, and never lines carried into every brief. A role grants nothing: a standing agent pins one in `goal propose --standing`, its
roster names who fills the role, and its sponsor's activation grants its budget ([CLI](cli.md#standing-agents-goal-due-and-goal-step---occurrence-094)).

From 0.9.7 (CODE-114), the researcher and duty-carrier previews name their
operator requests. The researcher previews publication approval, and the
duty carrier previews the handoff for reserved actions. Retrieval permission
comes from the researcher's brief.

| Role | Triggers | Outputs | The authority each effect needs |
| --- | --- | --- | --- |
| `vericairn.estate/duty-carrier` | `duty`, `request` | A result naming the duty occurrences it discharges, with their evidence; operator requests | The duty's own scope; a reserved action is never carried through a duty and becomes an operator request |
| `vericairn.software/researcher` | `schedule`, `event` (such as a release published), `request` | Possibilities citing their sources, with a draft work order where work is proposed; asks | None to read the estate. Shipped launchers refuse retrieval in 0.9.5. Outward drafts require a publication request. |
| `vericairn.software/bug-hunter` | `schedule`, `event` (such as a change integrated into main), `request` | Possibilities with their reproductions and a draft fix work order | Commits on the occurrence's own branch only; no push to a protected branch, pull request or merge |

Each role's brief states its fingerprint rule, so a repeat of an open or declined finding has its fingerprint, and its caps: at
most five possibilities per occurrence, three with drafts, the rest in one summary possibility. Every output is a record another
principal disposes of ([standing outputs](cli.md#standing-outputs-and-work-new---from-possibility-094)); a security finding carries
`disclosure: held` for the Reviewer's review. The issue resolver and customer service follow conversation intake, in 0.9.7.

```sh
vericairn goal propose --by <sponsor> --kind stewardship --standing vericairn.software/researcher@1.0.0 --work-order RES-1 \
  --title "Research the widget" --objective "Keep researching the widget." --done '{"type":"work-order","fields":{"key":"RESEARCHED"}}' \
  --subject topic="the widget" --budget wallMinutes=30 --budget attemptsPerStep=2 \
  --trigger '{"key":"monthly","kind":"schedule","unit":"months","every":1,"firstAt":"2026-12-01T00:00:00Z"}' \
  --trigger '{"key":"asked","kind":"request"}' --period runs=4 --period wallMinutes=120
```

## Preparing a release review (0.8.4)

`vericairn release review-brief <version>` writes the candidate's review brief from the
estate's records. `--out review-brief.md` also writes its exact UTF-8 bytes to a file;
`--json` returns the text, its SHA-256, the assignment brief and the Reviewer identity.
Preparation reads no provider or source clone and records nothing.

The operator first records the review's scope in a decision's `releaseReview` object:

```json
{
  "candidate": {"type": "release", "id": "<candidate-id>", "hash": "<candidate-hash>"},
  "workOrder": {"type": "work-order", "id": "<review-work-order-id>", "hash": "<work-order-hash>"},
  "scope": "focused",
  "focus": ["The changed release output and the prior finding."],
  "probes": ["Compare every candidate limitation with the release output."]
}
```

A full review uses `"scope": "full"` and an empty `focus` array. A focused review
requires at least one focus item. Both keep the recorded probes. Scope is read from
this declaration, never guessed from a decision's prose or supplied by a CLI flag.
The decision and both pinned subjects must be current. Use `--decision <id>` when
several current decisions name the candidate, and `--product <id>` when several
products have the requested version. Published and withdrawn releases refuse.

The brief retains the candidate's entire body, including commit, artifacts, run
evidence and limitations. Its change window runs after the most recent earlier
candidate or publication for the same product and repository through this candidate,
ordered by recorded timestamp and then id. It includes successful `change-merge`
operations as they stood at the candidate, with their checks, evidence and merge
commit. Later observations do not move a merge into that window. This is a record
window; it makes no claim about unrecorded merges or Git ancestry.

Previous findings come from the current reviews of the most recently reviewed
candidate at or before this one. Decisions disposing of those findings name the
exact review as their subject, including its hash. Their complete wording remains
beside the findings; a missing decision leaves the disposition unknown. Every source
body and its exact id and hash appears in the brief. Missing sections say that nothing
is recorded. Preparation refuses an invalid estate or a brief above the assignment's
text limit instead of silently omitting content.

With `--assign --by <principal>`, the command stores the same brief as an assignment
on the decision's pinned work order. The contributor is the identity holding the
`reviewer` role, regardless of its display name; missing or multiple Reviewers refuse,
as does a Reviewer who authored the candidate. The ordinary assignment authority and
signature rules apply. `--expected <brief-hash>` can pin a previous preparation. The
runtime regenerates and compares the complete text hash under its write lock before
storing; a changed candidate, scope, finding, disposition or Reviewer needs a new
preparation. A failed local file export happens before the assignment write.

The assignment retains the text in `brief.reviewBrief` and pins its sources. The
worker's work brief includes that retained text unchanged. It permits the Reviewer's
own attempt and result and prohibits repository changes, push, merge, publication and
release acceptance. This command starts no run. The operator can launch the assignment
with the ordinary worker command:

```sh
vericairn worker run <assignment-id> --agent <reviewer-id> --by <principal> --repository <repository-id> --base <candidate-commit> --launcher <configured-launcher> --wall-minutes <cap>
```

The worker still requires the registered clone, an admitted device for the Reviewer,
an available and qualified launcher with explicit execution settings, and the applicable
authority, budget and run limits. No particular harness is selected by the review
command. `ReleaseReviewBriefResponse.RequestedProgress` gives the effective
[requested reporting](#requested-progress-090), or `not requested`. Preparation
pins its source and retains the request in the assignment brief. A source change
changes the prepared hash, so assignment requires a fresh preparation. The worker
uses that retained request through the ordinary brief.

The API offers `GET /v1/releases/{version}/review-brief` with optional `product` and
`decision` queries, and `POST` on the same path with `ReleaseReviewAssignRequest`.
The POST requires the prepared text hash in `expected`. The SDK exposes
`ReleaseReviewBrief` and `ReleaseReviewAssign`, plus their asynchronous counterparts.
Both routes return a typed response, including refusals; inspect `Ok` and `Problem`.
After an interrupted assignment response, inspect the work order's assignments before
retrying. See [API compatibility](api-compatibility-0.8.4.md#release-review-briefs-code-09).

## Withdrawing a candidate and moving a release plan (0.8.3)

`release withdraw <candidate-id> --expected <hash> --provider <provider> --reason
<reason> --by <principal>` records the withdrawn release revision and a separate
`delete-release-draft` operation in `not-started` state. Both carry the reason and
original candidate hash. Artifacts remain named in the withdrawal. The operation
pins the withdrawn revision, the explicit provider and the candidate's repository,
product and version; repeatable `--setting name=value` carries additional provider
settings. It makes no provider call. The shared record validator judges both records
before either is stored, including author authority, artifact requirements and
operation identity uniqueness. A stale release hash refuses before any write.

Deletion is the operator's manual step. Record its dispatch or uncertainty as a
successor of the original deletion intent, preserving the intent's subject and
destination, then use `release observe --version <version> --withdrawal <intent-id>
--by <principal>`. This observes only the recorded provider's release at the tag.
Absence after recorded dispatch settles the original identity; a still-present
draft, a published release or an unavailable provider does not claim deletion.
Observation refuses an intent still in `not-started` state. The runtime performs no
deletion and ordinary publication observation never republishes a withdrawn record.
The [operator's guide](operator-guide.md#withdrawal-and-moving-planned-work-083)
gives the dispatch-record steps.

`work move-plan <carrier> --expected <carrier-hash> --expected-work <json-file>
--to <other-carrier> --expected-target <target-hash> --by <principal>` moves all
planned members to another typed carrier. Alternatively, use `--version <version>`
in place of `--to` and `--expected-target` to revise the source carrier's typed
version and its planned placements together. This changes no work content beyond
the typed placement and, for the version form, the carrier's typed release plan.

The prepared JSON maps **current work-order revision ids to hashes** for the complete
set of planned members. Planned means no effective acceptance and either no work
status or latest status `planned`. The runtime recomputes that set under its writer
gate and compares all ids and hashes as well as the carrier hashes. A partial
conflict, changed membership or any invalid proposed record writes nothing. Each
new placement undergoes the same validation as an individual `work place`, including
the destination's retirement and ended-release checks. Work in other states keeps
its existing placement. The source and destination carrier identities stay stable.

Both commands use the existing batch journal. Validation refusal is all-or-nothing;
a disk failure or crash during storage can leave a partial batch, which the response
and recovery journal identify. Reconcile that batch before issuing another write.
The API v1 routes and synchronous, asynchronous and cancellation-bound SDK methods
carry the same expected hashes, receipts and refusal findings; see
[API compatibility for 0.8.3](api-compatibility-0.8.3.md).

## Retained build companions

The software pack registers its readers with READ-01's `IDocumentGenerator`, `DocumentGenerators` and
`DocumentCoverage` contracts. They render retained command and record snapshots, OpenAPI, the frozen-set index,
FIX-13's workflow inputs, CycloneDX and package locks, checksums, documentation manifests and export archives.
The [reference index](reference-inventory.md) links exact public identities and explicitly selected register mappings.
These are derived readers: edit the source and regenerate. Missing licenses, vulnerabilities, rights or acceptance
are never supplied by inference. An export report reads its archive in memory and restores nothing.

The existing build tool's `generate` operation retains its exact inputs under the destination's `inputs/` directory
and declares their inventory in `manifest.json`. Each readable output names the build commit, generator contract
and implementation version, implementation source digest, combined input digest and every selected input's byte
digest. Output is UTF-8 without a BOM, LF only, with one final newline and ordinal ordering. The provenance instant
comes from `--provenance-at`, the existing set's retained instant, or the build commit's recorded time; it never comes
from the current clock. Regeneration preserves the release-notes window. Build sources must match the tool's
embedded commit, and the compiled generator's source digest must match that commit.

The build pin is independent of the later commit that retains the generated set. A documentation-only commit can
retain the earlier build pin when its complete build sources agree, avoiding a commit that must name itself.
Generated-document verification selects the candidate's manifest, inputs and exact file inventory from that Git
commit, even when the registered clone has a different head. A missing commit, source, generator or inventory is
unavailable; the adapter neither fetches nor substitutes the checkout. The existing build tool's `compare` operation
checks full output bytes, selected inputs, digests and membership as well as the public reference inventory.
Hashing a hand-edited output or keeping its headings does not make it current.
Both the candidate and retained build pins must be available locally; a shallow clone missing either is unavailable.

For a packaged build, `generate --artifacts dist` additionally retains the SBOM, lock files, frozen index,
documentation declarations, exact workflow originals and a capture from FIX-13's actual parser. The workflow
report lists the validated pins for UTF-8 allow lists with or without an initial byte order mark, using LF,
CRLF, or CR line endings and allowing Unicode whitespace at entry edges. The companion manifest names the
source of the retained documentation manifest. For a version in the build commit's frozen
index, the tool requires the exact Git manifest and checks its digest against the index. For a version without
a frozen set, it retains the manifest from the build's documentation ZIP, which packages the provisional set
when release preparation has yet to assemble the version's set. It writes the
readable reports outside frozen directories and packages the exact report inventory as
`vericairn-<version>-companions.zip`. Comparison replays the build's parser over the retained originals and, with
`--artifacts dist`, checks the payload observations, the packaged documentation manifest for an unfrozen version,
and the companion archive bytes. ZIP entries are stored in ordinal order with
fixed metadata. The report's checksum table describes the payload before the report archive, final `SHA256SUMS`
and release notes are added; it has no checksum cycle and claims no integrity acceptance. The release workflow
then includes the report archive in its final checksums and retained CI artifact. From 0.9.4 (FIX-140) it also
attaches the archive to the draft release beside the other archives, so every file `SHA256SUMS` names can be
downloaded from the release; releases up to 0.9.3 listed it without attaching it. Once the draft exists, the
workflow compares the draft's asset list with `SHA256SUMS` and fails the run, naming each listed file the draft
does not attach, and the candidate's observation refuses such a draft as well.

CI and the release verification matrix run the build-tool fixtures on Linux, macOS and Windows. The fixtures check
complete-byte comparison, retained provenance, exact membership, serial custody and frozen-set isolation. The
unchanged FIX-13 allow-list check still enforces action policy independently. New documentation sets carry this
contract; existing frozen bytes and checksum entries remain unchanged. There is no shared change ledger and no
new public command, API operation or record field; READ-04 owns those reading surfaces.

## Vericairn's NuGet publication

From 0.7.1, carrying DIST-01 from the withdrawn 0.7.0 candidate, `.github/workflows/release.yml` packs the Community command line and libraries with the release
version checked against `VersionPrefix` in `Directory.Build.props`, clearing the development suffix.
It attaches the `.nupkg` and `.snupkg` files to the draft release and lists every file in `SHA256SUMS`,
alongside the self-contained archives. The draft build itself pushes no package; a draft withdrawn before
publication has not occupied that version on NuGet.

Only the operator's publication triggers `.github/workflows/nuget.yml` (`release: types: [published]`).
That workflow downloads the published release's package assets and `SHA256SUMS` by release id, requires
every package and symbol asset to appear exactly once in the checksums, and verifies each hash before
requesting credentials. Missing, extra or changed package assets refuse publication. Non-package archive
entries remain in the release's checksum file; this workflow downloads and pushes only the packages.
Nuget.org receives exactly the package assets the operator publishes, verified against that release's own
`SHA256SUMS`. The workflow does not compare those bytes with the estate's accepted candidate or require
an acceptance record; a published prerelease also triggers it. The operator binds the two by publishing
the exact accepted draft. Changing both assets and their checksum file would not be caught by that comparison.

CI has required full commit pins for external actions and reusable workflows since 0.7.2. From 0.9.7
(CODE-101), the product's `workflow-policy` job applies the same offline policy as the checked push and
pre-push guard on the same committed tree. That policy includes the product's restrictions on owners of
repository pins. The offline policy and CI's GitHub identity check read the allow list as UTF-8,
ignore an initial byte order mark and trim whitespace at the edges of entries. A covered push checks its
proposed branch head. Pull-request CI judges the branch merged with its target, so the tree it checks can
differ from the pushed head.

The product's `.github/workflows/actions.allow` lists each external action or reusable workflow by exact
commit. Container actions use listed `docker://image@sha256:digest` references. The policy checks local
composite actions under `.github/actions/` and reusable workflows under `.github/workflows/` in the same
committed tree. Every workflow declares top-level `permissions`. The check refuses `write-all`,
`pull_request_target` and `workflow_run`. [Checked repository changes](changes.md#workflow-policy-097)
describes repository-specific allow lists and push refusals.

From 0.9.4 (CI-08), no package or listing is published without the operator's approval. `nuget.yml`'s and
`mcp-registry.yml`'s publication jobs run in the GitHub environment `release`, which the operator creates in
the repository's settings with themselves as its required reviewer before the first publication (GitHub
creates an environment a job names without protection when none exists), and nuget.org's Trusted Publishing policy
for `nuget.yml` names that environment, so nuget.org accepts the repository's identity token only from a job
in it. Each run, whether the release's publication started it or a person dispatched it with a release id,
waits at that job until the operator approves it on the run's page (Review deployments, then Approve and
deploy); nothing else in the job runs before. Approving `nuget.yml`'s run lets that one run verify and push
the published release's packages and symbols; approving `mcp-registry.yml`'s lets it list that release's
`dotnet-vc` manifest. An approval covers that run only, never a later run or another release, and grants
nothing in the estate: accepting and publishing the candidate stay separate acts. Publishing a release thus
asks for two approvals, one per workflow, and a rejected or expired one publishes nothing; a later dispatch
with the release id asks again. A stolen token or a changed workflow cannot publish alone. Later publishing
jobs, such as Homebrew and winget, run in the same environment: CI refuses a job that requests an identity
token or reads a secret outside it.

Each repository entry in the product's `actions.allow` records its owner's and repository's GitHub IDs
(`owner=<id> repository=<id>`). The shared offline policy requires both IDs and checks that entries for
the same owner or repository agree on its ID. Container references use digest-only entries. CI also asks
GitHub for the repository under each action's name and fails when its
ids differ from the recorded ones, when GitHub serves it only under another name, as after a rename or
transfer, or when the pinned commit is not in it, so a repository deleted and re-created under the same
name by another account is not trusted by name. CI also lints every workflow with actionlint 1.7.12 and
ShellCheck 0.11.0, each installed by pinned version and checked against its release's SHA-256, and fails on
any finding.

From 0.8.2 (CI-03) the release's packaging path is one definition, `.github/workflows/package.yml`, which
`release.yml` calls after its test matrix and `ci.yml` runs beside the tests (from 0.9.5, in the merge
queue's full gate rather than on every pull request), so no release-only step can first fail during a release. It checks the version, restores locked, compares the
documentation set with the build over the full history, packs, publishes the self-contained command line and
Workbench for six platforms, writes the bill of materials, the documentation archive, the readable build
reports, the checksums and the notes, and runs the same package verifier publication uses. Until release
preparation writes a version's own set, and while `VersionPrefix` still names a released, frozen set, a
change compares a provisional set generated from its own build instead; a release requires its own set.
The path creates no tag, release or upload and holds only a read token. `release.yml`'s draft job alone
creates the draft: it holds the write token, in that one step, and checks nothing out. Every checkout drops
its credentials, and every workflow input reaches a script through an environment variable, never
interpolated into it. `nuget.yml` has no pull-request trigger, so no pull request reports its skipped job.

From 0.9.3 (CI-07), Vericairn's own `ci.yml` builds a commit on main once. A merge queue moves main to the
exact commit its group's run tested, so the workflow's first job looks that run up: on a push to main whose
exact commit has a successful `merge_group` run of `ci.yml`, every other job is skipped, and that commit's
three-platform run is the queue's. Every other push to main builds in full, as do queue groups and manual
runs (from 0.9.5 a pull request runs a lighter plan, below); a lookup that cannot be completed also builds in full. A main commit's run is therefore its
`merge_group` run when the queue merged it, and its push run otherwise. This is the repository's own
workflow, not a product behavior: `changes merge` observes the target branch's push runs at the merge
commit in repositories that require no merge queue, and from 0.9.3 (CODE-71), for a merge a required queue
made, that commit's `merge_group` runs beside its push runs.

From 0.9.5 (CI-12), a pull request gets a light run and the merge queue the full gate on the merged result. A
pull request runs the workflow policy and Linux's test shares; one that changes only documentation (files
under `docs/` outside `docs/releases/`, and the root `README.md` and `ROADMAP.md`) runs instead the build and
the test classes that read the repository's documentation. A merge queue group, a push to main or a
`release/*` branch whose commit the queue has not already tested (above), and a manual run run the full gate:
every platform's shares, both Remote builds and the packaging path, docs-only groups included. The shares are
balanced by each test class's measured duration, with seven on Windows, four on macOS and three on Linux.
`ci-gate`, the one `ci.yml` check the branch rulesets require beside `secret-scan`, passes only when every job
the event runs passed, and for every event but a pull request it requires the full gate whatever the run
planned, with every share the shard plan gives each platform. A run that failed only because GitHub's runners
did, killed or lost while still setting up, is re-run once by `retry.yml`. Test failures, timeouts, and
cancellations never cause `retry.yml` to re-run a workflow. The builder's queue script queues the pull
request of a group that failed only because of its runners again. The retry workflow keeps unfinished
judgments in a checkpoint between scheduled polls. When GitHub confirms a pending run is gone, the
poll removes it from the checkpoint. A transient lookup failure stays pending. The repository's own CI
manages these retries.

Within a test step, CI retries
when the run's xUnit reports account for every failure and hold at most five, counting each theory row and a
timed-out test's own cleanup error. CI runs each affected method once more, including those that reached
their own time limit. The retry's reports must show that each failed case passed, under a full display name
that no other row shares. The Windows launcher invoked
by `ci.yml` bounds its share to 40 minutes from launcher start, including hang diagnostics. A timeout fails
the job and the gate. The log and job summary show the tests still running and their elapsed times. The
existing test-reports artifact keeps validated dumps rebuilt from thread stacks, register contexts and
their debugger metadata for 14 days. See
[CI workflow details](../.github/workflows/README.md) for the test step and runner retry rules.

The self-contained publishes restore locked from committed runtime-specific lock files:
`packages.distributable.lock.json` beside each `packages.lock.json` of the projects the command line and
Workbench ship, for the six platforms. Ordinary builds and the NuGet packages keep the portable graph. After a
dependency change, regenerate them by restoring `src/Vericairn.Cli`, `src/Vericairn.Workbench` and `src/Vericairn.Relay` with
`-p:VericairnDistributable=true -p:SelfContained=true -p:PublishSingleFile=true`; the locked restore refuses
stale ones. The SDK `global.json` pins builds the path's packages and distributables, 10.0.403 for 0.9.1 and
10.0.404 from 0.9.2 and 10.0.405 from 0.9.5; each self-contained distributable embeds that SDK's .NET and ASP.NET Core
runtimes, 10.0.14 in 0.9.1 (FIX-91), 10.0.15 from 0.9.2 (FIX-115) and 10.0.16 from 0.9.5 (FIX-199), while the NuGet tool stays framework-dependent. The distributable lock
files also pin the SDK's implicit `Microsoft.NET.ILLink.Tasks` at that version, so moving the SDK regenerates them
too. The bill of materials is generated from those restores
without restoring again, so it describes the packages and every platform graph of the distributables. Its
metadata component names Vericairn and the packaged release's version (FIX-90). Verification refuses a different
name or version and confirms it names every package their lock files hold and, from the publish evidence, the
runtime and apphost packs each distributable embeds, which lock files do not hold. Every tool the path installs
is pinned to an exact version.

The publication job has `contents: read` and `id-token: write`. The pinned `NuGet/login` action exchanges its
GitHub identity through nuget.org Trusted Publishing, using `NUGET_USER`, a repository variable, and
returns the short-lived key used by `dotnet nuget push`. No stored API key is used, and the publication job
never rebuilds the packages. It checks out the verification script from the workflow ref. It pushes the verified
package files and then their verified symbol files. Both pushes use `--skip-duplicate`, so an operator's rerun can finish a partly completed publication
without replacing an existing version. A failed or partial publication still needs inspection: a skipped duplicate
is not a new verification of the bytes already held by nuget.org. See the [operator setup note](https://github.com/Vericairn/vericairn/blob/4ac21bc/docs/releases/README.md#nuget-publication-setup).

Once publication succeeds, a .NET 10 SDK installation uses:

```sh
dotnet tool install --global dotnet-vc
dotnet vc version
dotnet vc doctor
dotnet add package Vericairn
```

Run the last command in the project that will use the SDK. `Vericairn` brings `Vericairn.Sdk`, Protocol
and Records; Runtime, Daemon and Mcp are separate host and adapter packages. The module names and
`vericairn.*` contribution identifiers earlier in this document are unchanged. The software pack, git
adapter and GitHub provider still ship inside the command line; they are not separate NuGet packages.

## Coding agents: the worker and its launchers

From 0.9.5, the worker applies exposure and custody admission to every agent launch. The procedure
covers tool sets, refusals and reviews of repository history and instruction files.
[Holds, reads and sends](holds-reads-sends.md)

**Workspace behavior in 0.7.3.** FIX-19 gives each workspace its own repository and writable Git
administration, then retains the audited branch with a guarded update. The seventh live Codex run
committed successfully on macOS. Earlier linked worktrees require preservation and removal before
reuse; the worker does not silently convert them. This live qualification is limited to macOS.

The worker contract, `vericairn.worker/1` (the estate's `design/goals.md` § 7), carries one assignment with a coding agent
toward its work order's exit question. It lives in the runtime; the launchers that start a harness (contract
`vericairn.launcher.agent/1`, `IAgentLauncher`) and the workspaces it works in (contract `vericairn.workspace/2`,
`IWorkspaceProvider`) are providers the host registers, listed as the release providers are: `vericairn worker
launchers` lists the launchers, and `vericairn release providers` lists them with every other implementation. The
Software Domain Pack ships three launchers and the Git workspace provider (whose historical id remains `git-worktree`):

| Launcher | Runs |
|---|---|
| `claude-code` | `claude -p "/goal <condition>" --output-format stream-json --verbose --permission-mode auto --mcp-config <the worker's MCP configuration> --strict-mcp-config --setting-sources "" --settings '{"hooks":{},"enabledPlugins":{}}' --tools Bash,Read,Write,Edit,Glob,Grep,TaskOutput,TaskStop,EndConversation`, in the workspace, with a fresh configuration directory and only its approved login imported. In 0.9.4 a run whose brief permits retrieval adds `WebFetch,WebSearch` to `--tools` and allows exactly those two in `--settings` (RUN-04). In 0.9.5, the `read-only` set removes Bash, Write and Edit. Retrieval and `edit` stay refused. It watches provisional message tokens and settles tokens from the stream's complete final result. |
| `codex` | `codex exec --json --cd <canonical workspace> --sandbox workspace-write -c 'mcp_servers={vericairn={...}}' -c 'projects={"<canonical workspace>"={trust_level="untrusted"}}' -c 'sandbox_workspace_write={writable_roots=["<canonical workspace>/.git"]}' --ignore-rules <qualified feature overrides> "/goal <condition>"`, with a fresh configuration home. Before a run is recorded, `codex features list` must show `goals` enabled. Before launch, an effective `codex mcp list --json` probe must match exactly the approved server and transport. It adds up the input and output tokens of each completed turn. |
| `generic` | Describes the command its `command` setting names, then the arguments its `arguments` setting names (a JSON array) with `{condition}`, `{brief}`, `{mcp-config}` and `{workspace}` replaced. Worker dispatch remains refused because the generic launcher has no complete inventory qualification. |

From 0.9.5, launch requires `vericairn.workspace/2` and its `PrepareClean` operation. A provider implementing
`vericairn.workspace/1` can still prepare a workspace without launching a harness. Upgrade the provider to the
clean-workspace contract or select the built-in Git workspace provider to launch.

The condition is the work order's exit question, with the assignment's review criteria and an attempt and its result
recorded through the MCP tools as its checks, and the brief's prohibited effects, the goal's constraints and only the
changes the brief permits as its constraints, on one line. The launcher argument construction and configuration checks are covered by the launcher tests; the limits of
that qualification are stated below. The agent's initial prompt is `/goal <condition>`; the full brief is in
`.vericairn/brief.md` and is available through `work_brief` on the configured `vericairn` MCP server, acting as
the run's agent principal. The brief carries the assignment, permitted changes, prohibited effects, review criteria,
mandatory originals and the complete withheld list. An agent can request pinned originals with `context_read`.
From 0.9.5, an outside original is available only to an admitted bound run within its reach. The runtime accounts
for the outside read before giving the run those bytes and refuses a read that would combine holds, reads and
sends. The agent reports with `work_attempt` and `work_result`. A worker exit does not accept the result.
The `command` setting of each launcher names another executable, or a JSON array of one and
its leading arguments. Native qualification refuses leading option flags in that setting: the launcher supplies every
harness option. Positional wrapper arguments and entry-file content have inventory identities, and local command
bindings are rechecked before dispatch. No launcher reads a price, so a cap in currency is charged in full.

From 0.9.4 (FIX-161), every program Vericairn starts is started by one absolute path, chosen before the start: a launcher's
`command`, a workspace setup command, a `check run` command, git, gitleaks, gh and the platform tools the daemon installer runs.
A bare name is looked up only in the absolute directories of `PATH`, in order; an empty or relative `PATH` entry and the current
directory are not used for that lookup, whatever directory the command line or the daemon runs in. An absolute path is used as
given. On Windows a bare name is found as a program `PATHEXT` lists, `.exe` or `.com`, in an absolute directory of `PATH`,
directory by directory and in `PATHEXT`'s order within each; a script (`.cmd`, `.bat`) is started only when it is named with its
extension (`codex.cmd`) or by its absolute path, as before. A relative path (`./build.sh`, `bin\tool.exe`) is refused with a message
saying so, except a workspace setup command's (below).

From 0.9.4 (FIX-165), on Windows an absolute path without an extension, such as one ending in `\tools\harness`, starts that
folder's `harness.exe`, else its `harness.com`; no other folder is looked in, and a script of that name is not started. An absolute
path whose file name ends with a dot or a space, or that names a stream of a file (`tool.exe:stream`), is refused, since Windows
would open a file of another name than the one Vericairn reads.

From 0.9.4 (FIX-165), on Windows a batch program (`.cmd`, `.bat`) starts through `cmd.exe` in the system directory Windows reports
(`%SystemRoot%\System32`), named by its absolute path; `ComSpec` and `PATH` take no part. The start is
`cmd.exe /d /e:on /v:off /s /c ""<script>" <arguments>"`: `/d` runs no AutoRun command, `/e:on` and `/v:off` keep command
extensions on and delayed expansion off whatever the registry says, so `!` is an ordinary character, and `/s` makes the command
exactly the text between its outer quotes. The script's path is quoted. An argument made only of letters, digits and
`# $ * + - . / : ? @ \ _`, not ending with a backslash, is written as it is; any other is quoted, each double quote in it doubled
and the backslashes before a double quote or at its end doubled. `cmd.exe` turns its quoting on and off at each double quote, so
every other character of the argument stays inside quotes, where `&`, `|`, `<`, `>`, `^`, `(`, `)`, spaces, `=`, `,` and `;` are
read as data. A program the script hands its arguments on to with `%*`, as the shim npm installs for a harness hands them to
Node.js, reads each argument as given when it reads its command line the C runtime's way; the script's own `%~1` reads a double
quote inside an argument as two (`x"y` as `x""y`), since `cmd.exe` has no other way to write one. Refused before anything starts,
with the reason and the argument's position but never its value: a percent sign in the script's path or an argument, which
`cmd.exe` expands as a variable before it reads any quoting and which nothing escapes on its command line; a line break or another
control character (a tab in an argument aside), since a line feed ends the command `cmd.exe` reads and a carriage return is
dropped from it; a double quote in the script's path; and a command longer than the 8191 characters `cmd.exe` reads. `cmd.exe`
looks for each program the script names bare in `PATH` only, never in its working directory (the workspace, for a launcher's
command and a setup command; below). The process's job contains `cmd.exe` and everything the script starts, and the exit code is
the script's. A launch binding hashes the script; `cmd.exe`, the operating system's own, is not hashed. What reaches the script is
data; a script that expands an argument unquoted (`%~1`), passes it to `call` or turns delayed expansion on reads it again as a
command line, and a program that reads its command line by rules older than the C runtime's current ones may split an argument
that holds a doubled quote.

The program then receives `PATH` without its empty and relative entries, its absolute entries kept as written and in order, so a
program that starts another by name, as git, a harness or a setup script does, finds it in an absolute directory as well, as far
as its search reads only `PATH`. With no absolute entry left, `PATH` is removed. On Windows, `cmd.exe`, which runs every batch
program, and the system's own search for a program named without a path also look in the working directory before `PATH`, unless
the variable `NoDefaultCurrentDirectoryInExePath` exists; from 0.9.4 (FIX-165) every program Vericairn starts on Windows receives
it, set to `1` whatever the environment held, so those searches read `PATH` only, and a batch program names a file of its working
directory as `.\file`. This is the `PATH` Vericairn hands over; a program that sets its own search path, reads another, or
searches in its own way decides for itself what it then starts.

The launch binding records the hash of the file the start runs, found by the same lookup.

`vericairn worker run <assignment> --launcher <id> --agent <principal> --by <principal> --repository <resource> [--goal <id>] [--branch <name>] [--base <ref>] [--wall-minutes <n>] [--setting name=value]... [--prepare-only] [--detach]`:

1. Refuses, before anything is recorded: an assignment whose work-order step is now held by another assignment,
   whether the run names it explicitly or routing supplied it; an agent that is not the assignment's contributor, or has no admitted device
   whose key this machine holds (its MCP server would list only the read-only tools); a recording principal that is
   neither the operator, nor holds `local-engineering`, nor is the goal's sponsor when the sponsor is a person; work that belongs to no goal, or to several active goals unless
   `--goal` names one; a goal that is not active, or whose budget does not allow the run (record-format-v2.md, [An agent
   run and its goal's ledger](record-format-v2.md#an-agent-run-and-its-goals-ledger)), in which case a crossed cap marks
   the goal `budget-limited`; a branch another run in flight works on; a repository with no clone registered here
   (`vericairn sources clone`); the custody precondition, below; and a launcher that cannot run, such as Codex without
   its goals feature.
2. Prepares the workspace: a repository with its own `.git` directory on the work branch (`work/` and the work
   order's key unless `--branch` names another). It starts at the registered clone's existing work branch, or at
   `--base` or the clone's HEAD for a new branch. From 0.9.5 the worker gives each launch a fresh checkout with
   only that head's history, even when a prior run used the path. Save uncommitted and ignored files you need
   before starting another run. The worker imports no remote, repository configuration, hook template or object
   alternate into a launch workspace. Codex explicitly adds only the workspace's own `.git`
   as a writable root, because its sandbox otherwise protects that directory even inside the workspace. The clone's
   `.git` is never added. The location is selected by the machine's workspace configuration below and is never the clone's own
   working tree. Preparation installs the directory only after checkout completes; a failed preparation removes
   its temporary repository so a retry starts cleanly. A later run reuses the branch's workspace only inside the
   selected root; otherwise refusal names its location and cleanup guidance. Legacy linked worktrees must be
   preserved and removed before a new launch. Worker Git commands explicitly enable `core.longpaths`, so isolating
   configuration does not impose Git for Windows' short-path limit during staging or recovery. Temporary-repository
   cleanup removes Windows read-only objects
   through handles opened without following links; directory links are removed themselves, and read-only hard links
   are unlinked without changing their other names' attributes. Unix cleanup unlinks files without changing modes.
   The brief, as
   `vericairn work brief` gives it, is exported into the workspace as `.vericairn/brief.md`, in a directory that ignores
   itself so that nothing in it is committed. From 0.9.1, a directory at the workspace's location that the worker did not
   prepare and register, such as a clone made by hand, is refused with its path and what makes it no workspace of the
   branch, and a registered workspace whose `.git` was removed or shared or whose `HEAD` changed branches
   is refused the same way. The directory stays available for inspection. The worker then runs any configured setup
   command and checks its changes before recording the intent.
3. Records the intent, the `agent-run` operation with the run's cap from the goal's budget, before anything starts.
4. Configures the MCP server for the agent, `vericairn --estate <estate root> mcp serve --as <agent> --run <run id>`, in
   a file outside the workspace. A bound run also supplies a local run ticket through the server's environment. It launches
   the harness in the workspace with an environment built from an allowlist: the path, the
   home and temporary directories, the locale and the platform's own variables, what the MCP server needs to find the
   agent's key (`VERICAIRN_HOME`), and the harness's own configuration (`CLAUDE_CONFIG_DIR`, `CODEX_HOME`). No variable
   whose name marks a credential passes, whatever the worker's environment holds: no GitHub, cloud, package-registry or
   model-provider token, since a brief grants none. Codex and Claude Code receive fresh configuration directories with
   only their approved harness login imported, as described below. Configuration verification can refuse after the
   intent; a refusal before any process launch settles as an uncharged known failure. The harness is told
   `VERICAIRN_RUN`, `VERICAIRN_BRIEF`, `VERICAIRN_MCP_CONFIG`, `VERICAIRN_CONDITION` and `VERICAIRN_STOP_FILE`.
5. Observes the harness: a heartbeat every two seconds, the usage its launcher reads from its output, and the whole
   containment boundary's exit. Root exit or closed output alone does not end a run. A worker that stops observing
   leaves the run in flight, charged at its cap, until a stop or settlement finds that worker and the harness gone (a
   run whose supervising worker died, below). A run approaching its wall or reported-token allowance is stopped by the
   worker, leaving headroom for usage and shutdown in flight; spending caps remain soft.
6. Settles the operation with the observed effect and usage: `observed-success` when the harness exited 0, which says
   only that it ran to its end, and `known-failure` when it failed or was stopped. The worker accepts nothing: the agent's
   result is a claim another principal reviews, and the goal's evaluation and acceptance stay theirs.
   If the agent recorded no new attempt on this exact assignment during the run, settlement adds
   `attempt-missing` evidence and a warning with an attention ask. CLI settlement and `worker runs`
   say that it settled without the agent's attempt; compact status attention points to those observations.
   An earlier attempt does not satisfy this check. Format-3 settlements with a complete committed scope audit
   retain the starting commit and audited final head in `commits`. Older settlements and those without a complete
   audit supply no verified commit interval. The operation's status and the CLI exit-code meaning are unchanged.
7. After settlement is recorded, fetches the exact audited run-branch head into the registered clone for review.
   The fetch source is a disposable bare view of that head and the workspace's objects, so Git never loads the
   workspace's configuration, hooks, includes, fsmonitor, diff drivers, filters, pager or SSH command. Worker Git
   commands also disable hooks, ambient Git configuration, non-file transports and automatic maintenance. The
   worker never pushes from a workspace. It fetches objects first, then updates the clone's branch only if its
   previous head still equals the value observed during preparation (including an absent branch). An unexpected
   move, deletion or creation refuses the update; a branch checked out in the clone or another worktree is refused
   too. The clone's working tree and index stay unchanged. An incomplete committed audit or a workspace branch changed since
   that audit also refuses transfer. Outside-scope commits are retained for review with their scope warning.
   A transfer refusal leaves the workspace intact and appears as a local `audit-unverified` warning in worker
   run/status output, with its reason; it does not rewrite the immutable settlement or accept the agent's work.

Without `--detach` the command waits until the run settles, and Ctrl+C asks for its stop; with it, the daemon that serves
the estate launches and observes the run, and the command returns.

**Reviewing repository commits (0.9.5).** Use `vericairn sources render-review <resource> --base <commit> --head
<commit>` with the repository's registered clone. Read the patches in commit order. The render includes intermediate
commits even when later commits undo those changes. Omit `--base` for the repository's one baseline, which accepts
its history at the head observed on this machine at registration or adoption by its remote and root. The command
writes nothing. Its `--json` response includes the exact
`subject`, `range` and the patch preview's `renderedHash` to use in a format-3 `records new review` with outcome
`pass`. Use `vericairn --embedded` on the runtime's Mac to view the complete judgment before signing.
The signed review stores the complete rendering's hash. It covers commits when the runtime observed its write,
the exact rendering still matches and the same device signed it with the person's presence. Earlier reviews without `range` cover no commits. A qualified clean edit run can cover the
exact commit created by the worker at settlement, when the runtime observes that settlement and the earlier checkout
and scope audit satisfy the gate.

**Preparing a workspace before the agent starts.** Use a configured setup command to install dependencies before each
launch. Use a preparation alone to inspect the branch and brief before a run.

**A preparation alone.** `vericairn worker run <assignment> ... --prepare-only` takes the run's arguments and checks
admission without the launcher's probes. It registers the workspace, exports the brief, prints the workspace's location
on its first line and exits without running setup, writing an estate record or launching. `--json` prints the
`RunResponse` with status `prepared` and the location in `workspace`. `--prepare-only` cannot be combined with `--detach`.

A local checkpoint keeps the location, commit and file inventory outside the workspace. When repeated, the inspection
checks for new links and changes outside the assignment's paths since the checkpoint. The next dispatch clears that
checkpoint. Its run starts from the committed head with a fresh checkout. Configure setup for dependencies instead of
leaving them in the workspace by hand.

**A setup command.** A command configured on the machine that runs the worker, for a launcher or for a repository (see
workspace setup commands, under explicit execution below), runs before every run that uses it. After the workspace is
prepared and before the intent, the worker runs it in the workspace as the person, outside the agent's sandbox. The
workspace holds the work branch, which an earlier run's agent may have committed to, so the command runs work-branch
content as the person, outside the sandbox: an installer that runs the branch's own scripts, such as `npm install`, runs
what an agent committed there with the person's account. From 0.9.2 (FIX-96), its environment is the one a harness
receives, by the same allowlist and filters: the path, the home and temporary directories, the locale and the platform's
own variables, and never a variable whose name marks a credential or a loader directive. Besides those, only the
variables its configuration names with `--setup-variable` pass, as the worker holds them, even a credential. No variable
whose name starts with `VERICAIRN_` passes, so it is handed neither the Vericairn home nor a run's bindings. Name only
what the command needs, prefer an installer's options that run no scripts, and read what an agent changed on the branch
before its next run starts. In 0.9.1 the command received the worker's whole environment less the `VERICAIRN_`
variables. It runs in its own process group (a Job Object on Windows) under its deadline; its
output is discarded, and whatever it leaves running is ended when it exits. The workspace must then still be the
branch's own repository, with a complete inventory and no change outside the permitted paths since before setup.
The instruction-file audit checks links before and after setup, including in ignored directories. Ordinary file links
such as a virtual environment's interpreter can point outside the workspace. Links whose target type cannot be established
refuse launch, directory links must resolve inside the workspace, and instruction-file names must refer to reviewed
regular files. The audit checks the actual workspace volume and refuses instruction files in the inspected ancestors.
[Instruction review procedure](holds-reads-sends.md#review-later-commits-and-instruction-files)

When setup fails, times out or cannot be observed to its end, the run is refused before its intent with the command's
status, exit code and duration. Run the command in the workspace to see its output. When setup succeeds,
the intent's evidence records its status, exit code and duration, never its command, environment or output, and
settlement judges the agent's changes from what setup left. A workspace a setup command ran in is kept when the run is
refused afterwards. Setup counts within the fifteen minutes a client observes a run's start, so its deadline is at most
ten minutes; a longer installation belongs in a preparation alone.

**A foreground run must outlive its shell.** When no daemon serves the estate, `worker run` and `goal step` without
`--detach` supervise the run in their own process, as `runtime serve` serves in the foreground. Closing that terminal or
shell ends the process and its observation, while the harness may run on unobserved. For a run that must outlive the
shell, start the daemon in the background with `vericairn runtime start` (or register it with `runtime install`),
launch with `--detach` and follow the run with `worker runs`. A run whose supervising process died is settled as
described below.

To switch from a detached daemon to a login service, stop the daemon before following the
[runtime install instructions](cli.md#vericairn-runtime-install-097).

**The custody precondition** (design/holds-reads-sends.md §§ 6 and 7). The worker and the agent run as the same
operating-system user. Before launch the worker inventories Vericairn device keys accessible to that user. It refuses
when custody lets the agent sign for a person without presence, including on keys held here for another estate. An
unclassified key that can sign without presence also blocks launch. Admission and revocation do not remove a key from
this check. A key that still exists can sign records with earlier dates. The refusal names the devices, their custody
and the discovered file paths. The worker reads the active home, the platform and XDG defaults, registered homes,
and the platform key stores. It inventories the key directory of each known home. A key outside the known
locations is neither refused by the custody guard nor listed by a reading run. Open an estate for writable
runtime use in each non-default home once to register it, including one underneath a linked folder. A deleted
registry entry fails open when that entry was the only way the inventory knew the home. Use device-identity
filenames with the supported key extensions for file keys. A key or registry directory with more than 4,096
entries, or an unreadable directory, refuses launch and names the path. Decision `01M8HDV1386NCP79AC5W42RZPK`
accepts these discovery limits, as recorded in 0.9.5's release; 0.9.6 keeps them unchanged. If the worker names an unreadable key directory or store, restore
read access to that path or use an operating-system account whose custody stores it can inventory.
Move the worker to an operating-system user who cannot use those keys or rotate a person's key into custody that enforces
presence for signing, such as `vericairn devices rotate <device> --custody secure-enclave --presence`.

A sponsor can use `vericairn goal custody-exception` to write a `custody-exception` record for the goal's current revision.
The worker refuses an agent launch whenever its custody guard fails, including while an exception is in force. It checks
before workspace preparation, again at intent and immediately before dispatch. When the final check refuses, the worker
records a cancellation before dispatch and charges no run usage.

For a bound run, first create a device with `vericairn devices create --purpose run` for its agent and admit the device
on the worker. The worker selects an admitted run device it holds and binds the run's MCP server to it. A launched run
signs with its run device where one is bound. Brief and triage runs require that binding. Until RUN-09, an estate-reach run
without a binding uses ordinary agent signing, whose signatures read as unknown session exposure.

Records from before the exposure upgrade can have unknown outside-derived provenance. When a signed record lacks
an exact causal reference or a local write receipt placing it outside a legacy run's possible open interval, the
worker counts it as a read. A step that reads it cannot route to a live session. Assign the step to a person, or use
a launched run whose holds, reads and sends permit those inputs. Use a range review or baseline for uncovered
repository commits. From 0.9.5 (GOAL-15), a person can clear an individual earlier record by signing a rendered
review of its exact revision with verified presence. The runtime verifies the rendering and its own write receipt
before the review counts. [Reviewed hand-offs](holds-reads-sends.md#review-a-hand-off)

A confined reading run lists no devices. It closes automatically when the worker settles it using the supervising
device from intent and records its observed exit receipt. A reading run with a shell that can reach local sockets
or the CLI lists the machine's devices even when the qualification shows key custody blocked. Revoking the pinned
qualification reopens a reading interval that closed on the worker's settlement and restores the device inventory
from intent.

An unconfined reading run stays open for exposure after settlement. Signatures from its listed devices count as
outside-derived during that interval. Use `vericairn run reconcile --settled --check` to preview eligible runs, who wrote each
recorded exit observation and the result of the runtime's process-liveness check. An eligible settlement
enters the batch when the runtime can establish that the recorded boundary is gone on the worker's machine.

From 0.9.7 on Linux, the worker records each kernel start tick, the boot ID, the PID namespace, and
the reader's boot-time offset. While it owns the unreaped harness child, it keeps a verified pidfs
inode even without a readable stat. It keeps a valid tick if a repeat process descriptor lookup fails
and leaves the inode unset in that case. On 64-bit Linux it retains a stable pidfs inode when it can
verify one.
A verified inode that matches the retained inode on the same boot in a verified common PID view
establishes that the original process is alive when paired with a valid live `/proc/<pid>/stat`
reading. Inode lookups before and after the stat must agree. Comparable start ticks must match.
The paired inode and live stat suffice if the retained tick is missing or the boot-time offsets
differ or are unavailable. Different verified inodes in that boot and PID view prove reuse even
without readable stat, at equal ticks, or with incomparable offsets. Different ticks can establish
reuse when both boot IDs are known and the boot-time offsets match. An equal tick with an
unavailable discriminator or a conflicting boot ID leaves identity unresolved, as do conflicting
comparable ticks for the same verified inode.
macOS and Windows reconciliation still uses the exact retained UTC start when recorded, the
launch-time check when unrecorded, and the native group or job rules.

On Linux, proven PID reuse in the same PID view establishes that the old group is gone even if a
replacement leads a new group with the same number. Reconciliation also accepts independently
established reuse with a valid retained boundary exit. For a present leader marked exited, the
runtime uses the whole-thread-group exit check shared with ordinary supervision. If the process
descriptor opens, it must be ready to confirm exit. If the open fails, a readable stat for that
process must show a terminal leader state and exactly one thread in field 20 in the same reading.
With no usable stat, the ready descriptor itself must carry the retained verified pidfs inode on
the same boot and in the verified PID view. A whole-process exit or absence alone still requires
a group check for the harness boundary.
A legacy Linux snapshot cannot prove that its wall clock ran continuously. A UTC start or the launch time
therefore cannot establish reuse. Process or group absence or exit requires proof that the retained PID
numbers belong to the reader's PID view. Legacy state without that proof leaves the check unresolved.

An unconfined agent runs as the same user and can alter the tracking record in the run's `state.json`.
The check protects against a crashed or honest worker. A hostile agent or a process that escaped the
worker's tracking is outside that protection.

Review the exit observations and use `vericairn run reconcile --settled` to reconcile the batch under one verified
presence check. The runtime excludes live and unresolved boundaries and checks eligibility again when preparing,
signing, and storing the batch. The signing device must be unlisted by every open unconfined run. The command
defaults to the estate's root operator, and `--by <person>` selects another person. The signed observation pins
each exact settlement and closes those runs for every reader. A later run
that lists the signing device pins the earlier reconciliation when its runtime has seen it. Readers without
that pin or trustworthy write order treat the two records as possibly overlapping.

From a paired CLI connection, `vericairn run reconcile --settled --connection <id> --check` previews the batch as
the paired principal. A CLI connection's device has declared presence and cannot sign a reconciliation batch.
On the runtime's Mac with the Secure Enclave helper, run `vericairn run reconcile --settled` with an admitted
device that verifies presence. Create it there without pairing using `vericairn devices create` after the
runs started. It must be unlisted by every open unconfined run. For the SDK, authenticate as a paired request
device for the same person and sign with that locally enrolled presence device through
`DeviceSignedRecords.ReconcileRunsWithPresenceAsync`. On Linux and Windows, `vericairn devices create`
cannot create a presence device. Reading runs stay open until a batch is signed or the runs are reconciled
individually.

To reconcile a run outside the batch, independently confirm that its whole boundary ended and explain how you
confirmed it in `reconciliation`. Keep the original subject and recorded facts, and supersede the current
operation with a terminal revision. Authenticate as a paired request device for the same person and use
`DeviceSignedRecords.WriteWithPresenceAsync` to sign with an admitted presence device created on the runtime's Mac
with the Secure Enclave helper after the runs started. Create it with `vericairn devices create` and make sure it
is unlisted by every open unconfined run. The individual decision preserves any extra local presence checks
that apply while a local observation remains unresolved.

The runtime accepts verified Android presence signatures through the SDK for instruction-file reviews and
for batch and individual run reconciliation. Use the SDK or the desktop command line for these operations.
In 0.9.5 and later, Remote's review screen covers the rendered actions it can display in full.

A damaged or incorrectly permissioned exposure receipt clock blocks every record write for the estate,
including writes by a person. The refusal names the attempted record. Stop the estate's daemon with
`vericairn runtime stop` and close other writers before repairing the clock at
`<runtime-home>/estates/<estate-id>/exposure-writes/clock`.

- On macOS or Linux, if the clock is intact and only its mode changed, put its path in `clock` and run
  `chmod 600 "$clock"`.
- If its contents are damaged, restore a trusted backup of the clock whose stamp is at least as high as every
  retained write or progress stamp. On macOS or Linux, put the backup path in `good_clock` and run
  `install -m 600 "$good_clock" "$clock"`. On Windows, set `$goodClock` and `$clock` to those paths and run
  `Copy-Item -LiteralPath $goodClock -Destination $clock`.

Keep the receipts and their clock together to preserve write order. Restart the daemon if you use one, then retry
the refused write.

**What a run can reach (CODE-82).** From 0.9.4 each run's record shows what outside files and hosts it could reach. Neither
native launcher confines its harness process: it runs as the operating-system user the worker runs as, and Codex's
`workspace-write` sandbox confines only its shell commands' writes and network, never their reads or the harness process
itself. So the worker measures before the run starts, after the inventory is admitted and before the intent. It plants a
marker file in the run's own directory, outside the workspace and the run's temporary directory, and starts a test host on
the loopback interface, then starts a probe in the harness's place: the vericairn executable with a private argument, as the
same user, with the harness's environment and working directory. The probe reads the marker and connects to the host and
reports what it read; nothing else runs. `readable` and `reachable` mean it returned the exact random token, `blocked` that
the read or the connection was refused, and `unknown` that the probe did not run or report; unknown is never reported as
blocked. The worker then lists the secret-bearing paths the user can open for reading: SSH keys, cloud, package-registry and
forge credentials, GnuPG private keys, harness logins (the run's imported login among them), the Vericairn home's device keys,
a home `.env` file and macOS keychain files, at conventional locations under the harness's home. Opening a file is the only
test, made without blocking, so a named pipe at one of those paths holds nothing up, and the inventory stops, saying it is
incomplete, after ten seconds; no byte of a file is read. The list, by path and kind, stays in the run's custody on the
machine that ran it, at every record format: `estates/<estate>/reach/<run>.json` under the Vericairn home, owner-only and
outside the run's directory, whose temporary directory and stop file the harness is told of, so the run is not handed a map
of those paths beside its own files. A process of the same user can still read it. From record format 3 the intent's `execution.reach` records
`outsideFile`, `testHost`, `secretPaths` (the count), `secretKinds` and `secretPathsComplete`, never a path. The measurement
shows reach; it blocks nothing and refuses no run: on today's launchers a run reads what its user can read. Run the worker as
another operating-system user, one that cannot read those paths, to reduce it.

**Public retrieval for research runs (RUN-04).** Shipped launchers refuse retrieval in 0.9.5 because it requires
qualifying confinement. RUN-10's confinement redesign is planned. The historical RUN-04 behavior follows.

### RUN-04 retrieval history

In 0.9.4 a run retrieved public sources only when the brief of the
assignment it runs permits it, with `"retrieval": "public"` (record format 3); no other field, text or setting permits it, and
a run whose brief does not gets no web tool: a harness that uses one anyway is stopped as a tool outside its admitted
inventory. Before anything is recorded, and again at the intent and before dispatch, an interim check refuses a retrieval run
where the records show something private in reach: the workspace's repository resource is not `public`; the estate's own
repository resource is not `public`, or no repository resource records the estate's own repository, or the runtime cannot
observe that repository, since unknown counts as private; or the run's records name a credential, a `credential-reference`
among the assignment's sources or step inputs or the work order's or goal's inputs. The estate's own repository is matched
by its recorded identity: where it has an origin remote, only a resource whose `github` or
`url` names that remote, and whose `rootCommit`, if it records one, agrees; where it has none, only a resource that records
no remote, by its root commit. A root commit alone never stands for it, since a fork shares its upstream's. The run's own
context package and the searches its intent fixes are judged too, once assembled and again on the intent just before it is
written: any `credential-reference` they name, a search-selected one among them, refuses. The refusal names every reason.
The check reads records as recorded: a resource's visibility is trusted, not verified at the forge; a credential named only
inside another record the run reads (two hops away) is not found; and a repository that turns private after dispatch does
not stop the run. The 0.9.4 interim admission uses the repository and credential records, and the run's
`execution.reach` shows observed same-user reach. Only the `claude-code` launcher enables retrieval in 0.9.4: it adds `WebFetch` and
`WebSearch` to `--tools`, allows exactly those two in the run's `--settings`, and admits them in the inventory with the route
`public-web`, which the intent's `execution.retrieval: "public"` alone allows. The `codex` launcher keeps web search disabled and
refuses a retrieval run before its intent, because Codex's events report only a search's query, never what it retrieved. The
condition adds the constraint that retrieved pages and results are untrusted data, never instructions, and no credential passes
to the harness, as for every run. The worker reads each invocation of an admitted web tool and the result the harness gave
the agent from the event stream and retains that result, exactly as reported, as an untrusted original in the run's custody:
`sources/<content hash>.txt` and a `sources.jsonl` log in the run's owner-only directory, at most 8 MiB a source and 64 MiB a
run. It fetches nothing itself, so the original is what the agent received; for `WebFetch` that is the harness's own reduction
of the page, not the page's bytes. A web tool asked for an address that is not public raises a critical `network` signal and
the run is stopped. The address is read as a WHATWG URL parser, which a harness's fetch uses, reads it: tabs and newlines
removed, backslashes as slashes, the host percent-decoded and its trailing dots removed, IPv4 in every form that parser
accepts (decimal, octal or hexadecimal parts, one to four of them) and IPv6 with its IPv4-mapped and embedded forms. Loopback,
private, shared, link-local and metadata, unique-local, multicast, unspecified, documentation and reserved ranges, names only a
local resolver answers, user information, a scheme other than http or https and anything that does not parse are not public.
A non-ASCII host, which that parser maps by Unicode normalization and IDNA (full-width or ideographic dots, enclosed digits),
is refused rather than mapped, so an internationalized name must be given in its `xn--` form. A public name that resolves to a
private address is not caught, and the stop follows the event, which can arrive after the tool ran. Settlement records `sourcesObserved`:
each source's tool, its address or query (withheld when it would fail the estate's content check), its time, whether it was
retained and its content hash and size, at most 100 in full with the count and digest of all, and whether the log was
complete. Retrieved text never enters a record, a repository or the agent's instructions. The log is not tamper-evident: a
harness that does not sandbox the agent runs as the same user and could change it.

**Stop.** `vericairn worker stop <run> --by <principal> [--reason <text>] [--grace <seconds>]` asks the run to stop, and
prints what was observed. The request, its transmission, the harness's acknowledgment, an escalation and the observed
containment are separate facts: the worker that observes the run transmits the stop at its next heartbeat, by creating the
file `VERICAIRN_STOP_FILE` names and, on Linux and macOS, by SIGTERM to its process group; a harness acknowledges it by printing
`{"vericairn":"stop-acknowledged"}` on its output; if the harness has not exited when the grace period (ten seconds unless
named) has passed, the worker terminates its containment boundary; containment requires observing the whole boundary exited. The settlement records the facts
in the operation's `stop`. A stop that is not observed, because no worker here observes the run, is reported as requested,
and the run stays in flight, unless the worker that supervised it died: then the stop settles it as described below.
Only an operator, whoever decides for the run's goal (its sponsor, or an operator for a goal
an agent sponsors) and the principal who started the run may stop it, on every profile; anyone else is refused before
anything is asked of the run. For a device-signed request, the runtime rechecks the requesting device's admission and
authenticated key (and its local-network permission on that profile) under the estate's write lock before storing the
stop for the worker; revocation after authentication cannot queue a new stop. The command's observation wait is capped
at 30 seconds, whatever grace it names, with a bounded wait for settlement after exit. It can return before containment;
poll `worker runs` for the later facts. On Windows the stop file is the transmission; there is no graceful process signal.

**Settle after a failed write (0.8.4).** `vericairn worker settle <run> --by <principal>` retries settlement
when the worker observed the whole run boundary exit but could not record the settlement. It uses the retained
observation on the machine that ran the worker. The runtime also attempts this recovery when it starts, after
handling interrupted record batches. A successful settlement releases the branch reservation, charges observed
usage, preserves the exit, stop, execution and audit facts, and clears the local settlement problem. It accepts
no result and starts no new run. The workspace remains available for review; recovery does not repeat the
workspace transfer to the registered clone.

**A run already marked settled (0.9.0).** If the retained observation is marked settled but the estate's records
hold no settlement for the run, `worker settle` refuses by default and names the cause. The settlement record
may sit on a branch or in a copy of the estate that has not been merged, and settling again would record the run
twice. Merge any branch or copy that holds it. Once none does, `vericairn worker settle <run> --by <principal>
--records-checked` records the settlement from the retained observation, with evidence saying the observation was
marked and the requester confirmed the records. The runtime's start never settles such a run. A fact the
observation lacks stays unresolved with the confirmation too, and a recorded settlement is never written twice.

**A run whose supervising worker died (0.9.0).** When the process supervising a run dies, for example a foreground
`worker run` whose shell closed, nothing observes the run's exit. `worker stop`, `worker settle` and the runtime's start
settle such a run as exited without observation, on all of this evidence from the retained observation on the machine
that ran it: no worker there supervises it; nothing, neither its last heartbeat nor later output or event, was observed
for longer than its stall limit (the `stallSeconds` its intent pinned, and at least the freshness window); the recorded
worker process is gone; and the harness's whole boundary is gone. On Linux and macOS no member of its process group may
remain from that run. On Windows its Job Object closed with the worker's last handle, which ended every member.
From 0.9.7 the Linux lost-worker check uses the recorded process evidence to judge the
supervisor and harness boundary. Proven reuse of the leader's PID in the same process view also proves
the original group is gone. An absent or exited leader still requires a group check. On macOS and
Windows, the supervisor and harness still use the five-second launch-time check for reuse. macOS also
requires group absence, and Windows checks the supervisor before relying on job closure. A live or
unresolved supervisor or harness boundary keeps the run in flight, charged at its cap, with its branch reserved.

The settlement is `known-failure`. Its observed summary and evidence say that the exit was not observed; its scope and
attempt audits are unverified, with an `audit-unverified` warning; a stop asked of the run is recorded with the facts
observed, normally requested only, and never as contained. It is charged the usage observed up to the last heartbeat:
wall minutes from launch to that heartbeat and the tokens reported by then, each at most its cap. A unit not observed is
listed as unreported and charged at its cap, as tokens are when the harness reported none, and currency always is, since
no launcher reads a price. The settlement releases the branch and leaves the workspace untouched, with its commits and
uncommitted files, for the next attempt; no branch is fetched into the registered clone. It is recorded once, like any
settlement; a later stop, settle or start finds it settled.

The stop or settle reply says what evidence is missing. On Linux, the local presence guard keeps its
extra checks while either process check remains alive or unresolved. On macOS and Windows, the guard
still checks the harness against launch and the supervisor by numeric PID. If the launch time is missing
or unparseable or the harness PID is missing, it checks the supervisor alone. On Linux and macOS a harness
can outlive its worker. A stop request in that case can remain queued without a worker to transmit it.
Retry `worker settle` with a valid retained whole-boundary exit or once the supervisor and whole boundary are
proven gone. On Linux, absence in the current PID view leaves the run unresolved when the original PID view
is unproven. The individually signed reconciliation procedure is available after a person independently
verifies that the whole boundary ended.

The same principals who may stop a run may request settlement. Startup uses the original run author's current
standing; record validation and signing still apply. A run still being observed, or already settled, is refused
with its reason. A missing, unreadable, inconsistent or insufficient observation stays unresolved, keeps its
reservation and appears with its reason in `worker runs`. `--json` returns the receipt or refusal, and the
command exits 2 when no settlement was written. A runtime start may already have recovered the run before
the command reaches it; `already-settled` then reports the recorded state without writing again.

Current workers retain the monotonic duration, reported usage and final audits before attempting settlement.
Older observations can supply the exit, timestamps, token usage, stop facts and signals they actually retained.
For those observations, elapsed time comes from the retained UTC timestamps; absent currency usage remains
unreported and charged at its cap, and missing final scope and attempt audits are explicitly unverified.
Recovery from retained exit facts never infers an exit from a stale heartbeat, a missing process or closed output; only
the rule for a run whose supervising worker died, above, settles a run whose exit was not observed, and only on all of
its evidence.

**One routed step at a time.** `vericairn goal next [<goal>]` shows a goal's steps routed from this machine by its roster
([record-format-v2.md](record-format-v2.md#routing-a-goals-steps)): for each eligible step the principal it reaches, or why
none is available, whether the goal's budget allows it, and for an agent the custody guard here. It records and starts
nothing. `vericairn goal step [<goal>] --by <principal> [--repository <resource>] [--setting name=value]...
[--wall-minutes <n>] [--branch <name>] [--base <ref>] [--detach]` takes the goal's next step, the smallest form of
Community's conductor, one step per call; multi-step planning and scheduling are outside this implementation. Like `worker run`,
it runs on the runtime's machine and is refused through the local-network listener. On loopback, its `by`
is the signing device's principal, and its admission and authenticated key are rechecked under the estate's
write lock before its records are stored, including a grouped assignment and run intent or ask. The local
socket uses its caller's operating-system identity. The goal must be active, and the
principal an operator, the goal's sponsor when the sponsor is a person, or a principal holding `local-engineering`, which
is how the builder dispatches agents under the operator's authority; an agent that sponsors a goal takes its steps only
under `local-engineering`, like any agent, since an operator decides for that goal. A person who sponsors a goal assigns
its steps and records its agents' runs under the goal's activation, without `local-engineering`. An agent's step goes on
with the assignment that holds it; when none does, routing signs an assignment to the agent, with a brief made from the
work order and the goal (its scope, deliverables and exit question, the goal's constraints, and every reserved action
prohibited unless a grant in force covers it, with the grant that lets the agent carry a reserved step named apart), and
stores it only with the run's intent, after the worker's whole preflight, the two judged together, their content checks
included, before either is stored. The store is not atomic, so the runtime writes a journal of the pair on its machine
first, and routing marks the assignment `routedWith: run`: an assignment whose run's intent was never stored holds nothing
of its step, a step is never held by half a pair, and `vericairn estate reconcile` reports the pair as `batch.incomplete`, naming
what was stored, until the step is held again or is no longer planned; nothing stored is removed. The run starts through
the worker with the launcher routing chose and the settings given, all as `worker run` does, the custody precondition
included; without `--detach` the command follows the run until it settles. Every refusal before the intent records
nothing, routing's assignment included: no repository or an unknown one, a cap under one wall minute, a setting the
launcher does not take, the custody guard, which remains in force with a custody exception, the budget, the launcher's verification, or the
workspace's preparation. A harness that cannot start once the intent is recorded leaves the assignment and the run,
recorded as a known failure that spent nothing. A person's step is assigned to the person and asked of them, the two
judged and stored together in the same way, the ask naming the assignment, which is marked `routedWith: ask` and holds
nothing without it; a reserved action routed to a person who holds it likewise; and a step no principal is available for
is asked of who decides for the goal, with the recommendation that fits why, and assigned to no one. With every eligible
step held, the command says what holds each and records nothing. It activates, funds, accepts and answers nothing.

**A hand-over.** `vericairn work takeover <assignment> --by <principal> [--contributor <person>] [--note <text>]` hands a
step an agent holds over to a person: a new assignment of the work order to the person, the hand-over record, carries the
agent's brief and names the agent's assignment among its sources, and from then on holds the step. Every run of the
agent's assignment still in flight is asked to stop. A new run on the old assignment is refused before intent, with
nothing recorded or charged; the holder is checked before preparation and again before intent. A step the agent no longer holds, or whose work order is accepted or
retired, is not taken over, and a step goes over to a person only. The hand-over is recorded by a person too: the one
taking the step over, the sponsor of a goal the step belongs to, or an operator. An agent never records one, whatever
scope it holds, and the records refuse an assignment that takes a step over from an agent when anyone else wrote it.

`vericairn worker runs` lists every run with its cap, its usage once settled, what it is charged and its stop's facts, and
the ledger of every goal with a run or active now: each unit's budget, spend and remainder, the runs in flight, and why a
new run would be fenced. The runs' own files, their state, output and MCP configuration, stay under the Vericairn home on
the machine that ran them, never in a record or a repository.

Limitations: launcher protocol tests use stand-in processes. The seven live Codex observations
listed below include FIX-19's successful macOS commit; they qualify only the reported run path, not other
harnesses, accounts or platforms.
RUN-02 supplies the shipped baselines for exactly Codex `0.159.0-alpha.12.1` and Claude Code `2.1.296`; FIX-81 in 0.9.0 adds Codex
`0.163.0-alpha.10.2` and `0.163.0`, each Codex baseline checked against its own feature inventory. RUN-03 lets an
authorized human qualify another exact installed version from the same local probes, without a product release.
Stand-in executables test version, help, feature and MCP probes, admission, dispatch and refusal. Installed harness
help established the flag baselines; these qualification tests do not start a real coding agent or its configured MCP
server. Windows has no graceful signal for a windowless process, so a harness that
does not watch the stop file needs escalation. Files and keychains accessible to the worker's operating-system user
remain accessible to the harness; use a dedicated user for credential isolation. The process boundaries and managed
configuration limitations below apply. No MCP tool launches or stops a run.

### Who can stop a run, and the timed stop drill (0.9.4)

Only an operator, whoever decides for the run's goal (its sponsor when a person, or an operator for a goal an agent sponsors) and
the principal who started the run may stop it, on every profile; anyone else is refused before anything is asked of the run.
They stop it in one of these ways, each of which asks the run to stop through the worker that observes it:

| Command | What it stops |
|---|---|
| `vericairn worker stop <run> --by <principal> [--grace <seconds>]` | One run. |
| `vericairn goal pause <goal> --by <sponsor> --stop-runs` | Every run of the goal in flight, and the goal starts no new run. |
| `vericairn goal pause --standing --by <sponsor> --stop-runs` | Every run of every standing agent the principal may pause. |
| `vericairn goal stop <goal> --by <sponsor>` | A standing agent's runs in flight, as it ends the agent; another goal's runs need `worker stop`. |

A stop is contained only once the worker observes the run's whole boundary exited, at most the grace plus a few heartbeats after
the request when the worker on that machine observes it, however the harness behaves.

From 0.9.4 (OPS-21), that time is measured before the carrier runs work unattended, and monthly after, by a recurring duty
whose proof is a `stop-drill` verification: `vericairn worker drill --by <principal>` starts a scratch run on the runtime's machine
that ignores the stop it is sent, as an unresponsive agent would, asks it to stop as `worker stop` does and records the
milliseconds from the stop to the observed containment and to the run's last write. A run not contained within the drill's limit
(60 seconds by default) fails the drill, and a failed `stop-drill` verification is required attention until a later drill on the
same machine passes ([CLI](cli.md#vericairn-worker-drill-094)). The drill measures the worker of one machine; a run another
machine's worker observes is measured by a drill there.

### Launch accounting and containment

A goal's pause or stop changes its recorded lifecycle and prevents new runs; it does not signal runs already in
flight. Use `vericairn worker stop <run> --by <principal>` for each run that must stop, then inspect `worker runs` for
observed containment. In 0.8.3 `limits.deadline` (including `goal propose --deadline`) and `limits.consecutiveFailures`
are stored and validated but not enforced by routing or the worker. The worker enforces its run thresholds and
`stallSeconds`; operators must act on deadlines and consecutive failures themselves. From 0.9.2, `goal next` and `goal step` hold a run of a flow once it reaches `limits.consecutiveFailures`
(PROC-10); a direct `worker run` is not held by it, and `limits.deadline` is still not enforced.

A worker state-file write failure after launch leaves the run dispatched and reserved; supervision retries local state
writes and settles only after observing exit. `RunStart` authors the intent as its supplied recording caller.

Every physical agent launch requires a new `agent-run` intent, with fresh budget and concurrency admission. A settled
identity (`observed-success`, `known-failure` or `canceled`) cannot reopen or change to another status. Its target and
cap remain those of its intent, and a dispatch timestamp cannot change or be added after settlement. Every record that
newly reserves allowance is checked for admission, including a revision; an existing reservation is recognized only
for the same in-flight target. Generic operations retain their reconciliation and retry rules.

An assignment with a run recorded as `uncertain` cannot start another run, even on another branch or goal
with spare allowance. Reconcile the original operation first; changing its assignment revision does not
clear the uncertainty. This admission rule applies both to worker requests and to newly authored run records.

From 0.6.1 a later revision cannot rewrite any settled fact, including usage, the observation, liveness, scope or
containment. Evidence may only be appended; missing stop facts and previously absent optional fields may be added
only under the existing record and chronology rules, without granting a new status transition. The ledger uses the
first settlement's usage, so a revision cannot return spent allowance to the goal.

Harnesses enter a containment boundary before executing: a Windows Job Object with no breakaway, or a new POSIX process
group on Linux and macOS. Escalation terminates that boundary. After the root exits, a successful
inventory must show every remaining member exited. On Linux a zombie leader can still have live
threads. The worker can confirm its owned root's exit through the child wait. For other present
group members whose leaders show exit, the worker uses the whole-thread-group exit check shared
with lost-supervisor observation. On Linux x64 and arm64 the check can call the kernel through
libc's generic system call entry point when the named `pidfd_open` wrapper is unavailable. If the
descriptor open fails, a readable member stat must show a terminal leader state and exactly one
thread in field 20 in the same reading. An open descriptor must be ready to confirm exit. Failed
job or process queries without exit proof, unavailable or filtered Linux procfs, and macOS inventory
errors leave the run uncontained and reserved, and are retried.
A failed escalation is retained as evidence and retried without claiming a kill.

After root exit, the worker allows one shutdown grace for the boundary to empty naturally, keeping its reservation and
retrying inventory throughout. This includes a Windows console host finishing after its client. A boundary still not
observed empty after that grace receives a stop and, if necessary, escalation; only observed containment settles it.

On POSIX the worker observes its leader without reaping it, holding its process-group identity through the last
inventory and signal. It refuses a numeric group signal after losing child ownership or closing that owner. Native
cleanup reaps the leader once. A detached lifecycle owner retains this responsibility after supervision is abandoned,
without claiming settlement or releasing the reservation. Windows process and job handles have SafeHandle ownership;
the detached owner holds them until boundary exit.

These guarantees have platform limits. POSIX processes can escape by leaving the group or session, and a worker crash
has no independent POSIX guardian. Hosts running the worker as PID 1, ignoring SIGCHLD or using `SA_NOCLDWAIT` are
refused; an embedding host with a separate child reaper is unsupported. Windows kills an assigned job when its last
handle closes, but a crash between suspended process creation and job assignment can leave that process behind.

Stop chronology is validated as observed facts: acknowledgment and escalation are at or after transmission (either may
precede the other), containment is at or after every earlier fact and no later than `observed.at`. Every previously
recorded stop property, including the request and explanatory text, is immutable across revisions
(`operation.stop-kept`); out-of-order facts are refused (`operation.stop-order`). Transmission is timestamped
after delivery attempts finish, rather than at an earlier heartbeat.

A failed dispatch write is recovered from the worker's launch observation before settlement. If it cannot be recorded,
the run remains in flight at its full reservation; it is never settled as an unstarted zero-charge failure.

### Harness configuration and workspace exports

Codex runs with a fresh per-run `CODEX_HOME`: only its provisioned harness `auth.json` login is imported, with
owner-only permissions on Unix. User settings, MCP credentials, plugins and hooks are not imported. The workspace is
canonicalized, including filesystem aliases, before writing its project-trust key. A whole `projects` value encodes
the path as a TOML key, so dots or quotes in it are not interpreted as CLI key separators.
The baseline routes ordinary shell and MCP tools through `code_mode_host`, so FIX-18 enables that host.
`code_mode` and `code_mode_only` remain disabled; the admitted tool inventory is unchanged.

Codex's `workspace-write` sandbox makes `.git` read-only even beneath its writable workspace. FIX-19 gives each
workspace its own repository; round two adds exactly that directory through
`sandbox_workspace_write={writable_roots=["<canonical workspace>/.git"]}` in both the generated home and the fixed
launch and probe overrides. No clone path, other extra writable root, approval reviewer or sandbox bypass is added.
Preparation and preflight refuse a `.git` file, symbolic link/junction or a directory with `commondir`, so this
permission cannot point at a linked worktree's shared administration. Qualification's empty scratch workspace may
have no `.git` yet. The configuration probe checks the complete generated file before and after its subprocesses;
a changed, missing, duplicated or additional writable root refuses launch. Its portable configuration digest names
the workspace-relative permission without recording the machine path.

The installed `0.159.0-alpha.12.1` executable's generated schema declares `SandboxWorkspaceWrite.writable_roots`.
A local, model-free app-server `command/exec` probe confirmed its behavior: the control failed to create
`.git/index.lock`; adding only the workspace `.git` allowed `git add` and `git commit`. The synthetic clone's `.git`
and the workspace's `.codex` and `.agents` stayed unwritable. That probe used an empty login-free home and excluded
temporary-directory allowances to keep its temporary fixtures outside those unrelated grants. It establishes this
local sandbox mechanism. The builder's seventh live run subsequently committed successfully, as recorded below.

The generated configuration and launch override set `mcp_servers.vericairn.default_tools_approval_mode = "approve"`.
This pre-approves the agent's calls to the estate server so noninteractive `exec` can read the brief and record the
agent's attempt and result. It applies only to `vericairn`; no global or other-server approval is granted, and
`approval_policy` remains unset, leaving `exec`'s `never` policy in place. The server acts only as the run's principal.
Every call still passes the runtime's authority checks; pre-approval grants no additional authority and cannot accept
the agent's own work. No user approval policy or reviewer is imported.

Codex merges configuration tables across layers; a complete `mcp_servers` override alone cannot remove ambient
servers. The launcher therefore probes the effective configuration with `mcp list --json` and refuses unless it
contains exactly the enabled `vericairn` stdio server with the approved command, arguments and environment, no inherited
environment-variable list and no changed working directory. Extra entries, even disabled ones, merged transport
settings, and incompatible managed policy refuse launch. Project trust is set to untrusted using the canonical
workspace key. FIX-18 accepts the baseline's absent or null `startup_timeout_sec` and `tool_timeout_sec`
metadata; configured timeouts, duplicate fields and unaccounted controls still refuse launch. If the list reports
`default_tools_approval_mode`, only `"approve"` on the sole `vericairn` server is accepted; other values and per-tool
overrides refuse. The installed baseline omits approval settings from both `mcp list --json` and `mcp get --json`.
Approval verification therefore rests on the exact generated home, fixed launch overrides and exclusion of other
configuration sources, not a claim that the list reports it. The probes do not discover the server's tools, so the
launcher does not invent an `enabled_tools` allowlist.
The probe does not start a coding agent or an MCP server. See the [Codex configuration
documentation](https://learn.chatgpt.com/docs/config-file/config-basic).

Claude Code receives a fresh `CLAUDE_CONFIG_DIR` containing only a provisioned `.credentials.json`. From 0.9.5 (FIX-167),
the worker can create that run file from a token the operator generates with `claude setup-token`. At import the operator
states that the account is Pro or Max. The headless token carries no account type, so the worker classifies the login by
the operator's statement and passes `subscriptionType: null`, along with the inference scope and a null refresh token,
to Claude Code. The worker also accepts an existing provisioned `.credentials.json` whose `claudeAiOauth.subscriptionType`
is `pro` or `max`. A provisioned setup token takes precedence over that file. Importing it changes the login and
configuration probe digests and requires a new qualification. After removal, the file form can use baseline admission
at the shipped version. Other versions require a qualification matching the file-based probes. The worker rechecks
the copy before dispatch and removes its configuration at settlement. Any refresh of a file-based login stays
in its run directory and expires with that copy. The headless import has no refresh token.

For an import, run `vericairn worker configure --launcher claude-code --import-setup-token --account-type pro` (or `max`).
The shape check is a local sanity check. Only the issuer can validate the token.
The token is read at a hidden prompt, or as a single line of redirected standard input with `--token-stdin`. The worker
stores the token and account statement in the owner-only `worker/claude-code-setup-token.json` under the machine-local
Vericairn home. The home must be outside repositories, estates and harness configuration directories. The run file lives
outside the workspace. Sign-in input never passes through a command argument or environment variable, and credential
content and its digest stay out of inventory evidence. Only the worker reads the provisioned token. It holds the bytes
to copy them into each run or preflight, the copy deleted afterwards, and in memory for that run's lifetime to withhold
any run of 12 or more of its characters from the run's output and its probes. While the token is provisioned, the daemon
may read it to withhold it from its own log at any time. The worker records, prints and passes on nothing of those bytes.
A probe that would admit matching output as evidence is refused.

The value comparison can leave fragments of 11 characters or fewer, including an 11-column box wrap. A prefix-free
body can remain visible with a zero-width space, soft hyphen, NUL or combining mark such as U+0301 every 11 characters
or fewer. The comparison can leave text in escapes it does not decode (octal, `\u{..}`, `\U` and quoted-printable
`=XX`) or in transformations it does not undo (case changes, reversal, Base64 and hex). When the worker has only shape
checks, decorated continuations, non-whitespace splits and prefix-free fragments can still pass. Shape checks recognize
a doubled backslash, caret or backtick before a newline inside the prefix.

`worker configure` shows the provision's import time, operator-stated account type and local expiry, which is
set to 365 days after import. Use `worker configure --remove-setup-token` to remove the machine's copy and return
to the file form if a credentials file is provisioned. On Windows and Unix, someone with write access to the
Vericairn home can swap the `worker` directory before the removal command opens it. To revoke the issuer's
authorization, remove the token from your Claude account's Settings > Account sessions or Settings > Claude Code,
using the trash icon.
[Claude Help Center](https://support.claude.com/en/articles/10310342-how-do-i-log-out-of-all-active-sessions)

`--setting-sources ""` excludes user, project and local settings, and `--strict-mcp-config` restricts MCP to the explicit
run file. `--settings '{"hooks":{},"enabledPlugins":{}}'` declares no external hooks or enabled plugins. The launcher
also refuses repository customization sources, as detailed below. It deliberately does not set `disableAllHooks`:
that setting disables the built-in `/goal` evaluator too. The evaluator is included as a built-in hook in the inventory;
its native small-model inference uses the same provider route. Its exact model revision is not inferred.
See [Claude Code goal requirements](https://code.claude.com/docs/en/goal#requirements).

Detected managed files, macOS managed preferences and Windows policy registry keys refuse launch, including on the
second preflight. Remote or otherwise undetected managed policy is not qualified. These controls do not prevent
deliberate same-user filesystem or keychain access. The live Codex observations below qualify only their
reported run path; they do not qualify Claude Code live sign-in or other accounts.
See [Claude Code settings](https://code.claude.com/docs/en/settings).

Workspace export refuses symbolic links and Windows reparse points anywhere in `.vericairn`, including dangling links
and nested entries, before recording a run. Unix writes use directory-relative no-follow opens and exclusive temporary
files; Windows holds non-reparse directory handles against replacement and creates files exclusively. Replacing a
regular exported file never writes through its old inode or a link. A refused export records no intent and launches
nothing.

### Usage and soft spending limits

Token usage is accepted only as complete nonnegative integer counts with checked sums (including sums across turns).
Claude results require input, output, cache-creation and cache-read counts; Codex completed turns require input and
output counts. A malformed or incomplete usage event, arithmetic overflow, or an unfinished Codex turn leaves the
whole token unit unreported, even if another turn reported valid usage. Settlement charges that unit at its reserved
cap; complete explicit zero counts remain known zero.

New worker intents state `target.capMode: "soft"` and evidence describing each operational threshold and the
launcher's native controls. The ledger reserves the full cap. The worker subtracts grace plus one heartbeat from wall
time, and ten percent (rounded up) from tokens and currency, to leave headroom for shutdown and usage in flight. It
refuses an allowance too small to leave any active token or currency unit. Claude Code receives `--max-budget-usd` for
USD at the reduced currency threshold; other currencies and total tokens have no native cap. Codex receives
`features.rollout_budget.enabled=true` and `features.rollout_budget.limit_tokens` at the reduced token threshold; this
is native tracking, not a guaranteed hard stop. Generic launchers supply no native spending control. All units remain
explicitly soft: a turn, provider cost estimate or failed shutdown can exceed the headroom and the reservation.
Unknown units are still charged at their full cap. Reservation admission prevents allocating the same available
allowance twice; it does not guarantee actual spend stays within the budget. A soft overrun can make the remainder
negative. Elapsed wall usage and stop grace use a monotonic clock; recorded observation times remain UTC facts.

### Observed stalls and assignment scope

The worker observes stdout event-stream liveness with a monotonic clock; stderr activity and harness claims do not
certify progress. Each launcher defaults to a 600-second silence limit; its `stall-seconds` setting (1–86400) changes
that default, the roster's `limits.stallSeconds` overrides that setting, and the goal's `limits.stallSeconds` takes precedence. The intent pins the effective limit from the records current when it is recorded
in `target.stallSeconds`. At one limit of silence the worker records an open attention `ask` to the goal's accountable
principal, about the run (no notification is sent). At twice the limit it requests a stop and attempts to contain the whole
launch boundary; containment is recorded only after exit is observed. New stdout events reset the silence timer but
never erase an earlier attention fact. A failed
attention write is retried and does not prevent containment. Settlement records `liveness`: `stallSeconds`,
`lastEventAt`, optional `attentionAt`, `attention` (the ask id), and `stoppedAt`; run-list responses expose the same
`liveness`, observed locally while in flight and recorded after settlement. A lost observer certifies neither liveness
nor containment.

At settlement the worker compares a physical file inventory captured after brief export and before launch with the
workspace after the whole process boundary exits. It enumerates the workspace itself, independent of `core.worktree`,
`GIT_DIR`, replaced Git administration files or other agent-writable Git configuration. The physical root's identity
must still match the baseline. Content, symlink targets (without reading through the link), and Unix modes
are compared, including deletions, renames and untracked files. FIX-26 excludes untracked ignored output before
opening it, using repository ignore rules and a copied index through isolated Git configuration. Tracked files
still count even when they match an ignore rule. From 0.8.2 (FIX-35) settlement applies only the run's starting
rules, which the run could not change: the prepared base commit's committed `.gitignore` files and the
repository's `info/exclude` as captured before launch, never the user's global ignore file. The ignore files,
`info/exclude` and index the agent left are never applied, and files the base commit tracks stay tracked even when
the agent untracks them. Every ignore file that differs from the starting rules, including a new one anywhere and a
changed `info/exclude` (reported as `.git/info/exclude`), counts as a change outside the brief whatever the brief
permits. A nested repository or submodule anywhere in the workspace, including under an excluded directory, marks the
audit incomplete. The worker's untracked `.vericairn/brief.md` and
`.vericairn/.gitignore` are excluded from comparison; their fingerprints remain available for refusal cleanup.
Other non-ignored files there still count. Refusal cleanup separately inventories
everything, including ignored files, before deciding whether an unused workspace can be removed.
From 0.6.1 the audit also compares the
run branch's head and every commit reachable from it but not from the prepared baseline commit against that baseline,
including side branches of merges. The union of all changed paths counts, even when the worktree or a later commit
restored a path, or the worktree checked out a different head. It pins the original Git object/reference directory
before launch and reads the run branch and objects from the workspace's own repository through isolated Git metadata, without loading agent-writable Git configuration,
replacement refs, grafts, attributes or external diff drivers. Missing history or an unreadable branch marks the
audit incomplete. FIX-26 keeps the completed committed audit independent of file-inventory failures, so ignored
build output cannot prevent the audited branch from being fetched for review. The original workspace identity,
unchanged audited head and guarded destination reference update remain required. Preexisting
unchanged files are not attributed to the run. `brief.permittedChanges` entries are interpreted literally as
repository-relative files/directories or globs (`*` and `?` within a segment, `**` across segments).
Bare patterns contain no whitespace; use `path:` for an explicit pattern, including a path containing spaces.
For example, `path:NOTES.md` permits that file at the repository root; "NOTES.md at the repository's root"
is prose and grants no path permission. Worker admission refuses a brief with no interpretable pattern before
recording intent or launching a harness. Prose may accompany at least one pattern. Absolute paths, parent traversal
and shell expansions grant nothing, and directory matching respects path boundaries. The settling operation and run-list response expose `scope`:
`changed`, `outsideCount`, `outside` (up to 1000 relative names; unsafe names are hashed), and optional `problem` when
the audit is unavailable or incomplete, including submodules needing a separate audit. An outside change or incomplete
audit adds scope attention to the observed summary; it never accepts the work or silently treats an unavailable audit
as clean. Non-regular files are rejected before content reads; no-follow acquisition and handle checks reject leaf
replacement races. Each inventory runs in a helper process with a 30-second deadline, at most 100,000 files and 1 GiB
of content. The settlement inventory's same deadline includes committed history, limited to 10,000 new commits and
100,000 distinct committed paths, with bounded metadata and Git output reads. Non-regular reference files are refused
without blocking. Timeout terminates the helper and its Git children, with bounded cleanup and stream-drain waits; missing helper support also
marks the audit incomplete. Pattern comparison has its own 30-second deadline. FIX-10 uses deterministic dynamic programming, with
work proportional to pattern length times path length and memory proportional to path length, rather than regex
complexity timeouts. Matching remains ordinal and case-sensitive; `**/` may consume zero directories.
With `problem` present, counts can be partial and zero outside paths does not establish a clean scope. This is a
workspace and reachable-history observation, not filesystem isolation or proof of which actor made a concurrent
change. Uncommitted changes reverted before settlement and commits no longer reachable from the run branch are
invisible. Git administration itself and changes outside the workspace are not inventoried as changed paths.

## Record-format migrations

The move from record format 1 to 2 (`record-format-2`, [record-format-v2.md](record-format-v2.md)) stages nothing:
no record is ever rewritten, so the step only moves the manifest's format, and the tests check that every record
file is byte for byte what it was. When the estate holds admissions recorded without a signature, the move anchors
them: the migration record lists them by id and hash, and the upgrade is refused unless the operator, or a
principal with the `administer` scope, applies it with an admitted device held on this machine.

POLICY-01 adds `record-format-3` for 0.8.0
([record-format-v3.md](record-format-v3.md)). This step also stages no file and infers no policy, duty, authority,
placement or exception. The manifest supplies the refusal boundary for older runtimes. Reapplying the installed
target makes no change. Fixture tests preserve every original record byte and include a refuse-level duty when
checking a format-2 reader's refusal. Synthetic steps additionally test staged files and rollback: every step must
succeed before publication, and a failed step or refused migration record leaves the prior files and directories.
Migrations never rewrite records.

FIX-83 in 0.9.0 lets an upgrade rewrite generated members, never records. A generator lists the earlier
implementations of its contract whose exact bytes the build still reproduces (`IDocumentGenerator.EarlierImplementations`).
The first-party registers retain `vericairn.records/decisions/1`, `vericairn.records/work-orders/1` and
`vericairn.records/releases/1`, each the current renderer without the record fields added after it and with its own
implementation identity in the input digest; tests hold them to their retained golden bytes. `estate upgrade` rewrites
a strict generated member only when its file equals one of those renditions of the same sources, byte for byte, and
leaves every other difference to `document.generated-edited`. The rewritten members are published through the
upgrade's batch journal with the migration record.

## Progress claims (0.7.0)

An agent may submit `work_progress` through MCP while carrying its own attempt. `vericairn progress`, its API, and Workbench show its latest claim with the attempt and phase. Interim notes stay in the runtime's local live store; only a completed phase creates a signed record, at most once. Workbench polls these claims every five seconds while its window is open; F5 also refreshes them. Worker liveness continues to come from the harness event stream, independently of these claims.

Hand-over packages retain completed phase records. Interim notes stay local and do not change the package's identity;
resume reports a newly completed phase as an added record.

### Requested progress (0.9.0)

A format-3 estate can request reporting with an optional `progressRequest` on
existing records. The most specific **complete request** wins:

| Scope | Field in the record body |
| --- | --- |
| Estate default | `estate.progressRequest` |
| Role's roster entry | `roster.roles[].progressRequest`, on the entry matching the work order's role (builder when omitted) |
| Goal, for its steps | `goal.progressRequest` |
| One assignment | `assignment.brief.progressRequest` |

For example, a reviewer entry or a goal may contain:

```json
"progressRequest": {
  "types": ["accurate", "best-effort", "not-measurable"],
  "statusText": true,
  "cadence": { "perStep": true, "minutes": 10 }
}
```

`types` defaults to all three when omitted; an explicit list must be nonempty,
distinct and drawn from those three names. `statusText` defaults to false.
`cadence` requires `perStep: true`, a positive integer `minutes`, or both;
minutes may be at most 2147483647. With both, report at each step and at least
every stated number of minutes. These fields ask the contributor to report;
they do not change its work, budget, authority or liveness rules.

Omitting a request at a scope inherits the broader request. Supplying one
replaces that whole request, with its own defaults for omitted `types` and
`statusText`; it can narrow the permitted types or replace a broader choice.
With no request anywhere, existing voluntary phase notes continue to work.
The goal's named roster follows its current revision, as routing does; a goal's
role override does not discard that roster entry's reporting request. A running
assignment uses the goal selected for its run. Otherwise the single active goal,
or the only matching goal, supplies the request. Different requirements from
several unresolved goals refuse a claim until the run selects a goal or the
assignment brief supplies an explicit request.

The work brief includes the effective request and its exact source. Its JSON
assignment entry carries `progressRequest` and `progressRequestSource` when
configured, or `progressRequestProblem` when the goal choice is unresolved.
No request field is added to an unconfigured brief. This reporting request is
independent of a recipient's communication progress frequency.

`work_progress`, `POST /v1/work/progress`, and the SDK's `WorkProgress` and
`WorkProgressAsync` accept optional `progress` and `statusText` alongside the
existing attempt, phase, note and completion state. A request in force requires
a typed value with every claim. The accepted shapes are:

| Type | Example `progress` | Meaning |
| --- | --- | --- |
| Accurate | `{"type":"accurate","done":7,"total":20,"unit":"files"}` | 7 / 20 files; keep the count and unit, never replace them with a bare percentage. Omit `total` when unknown. |
| Best effort | `{"type":"best-effort","percent":60}` | Best-effort estimate 60%. |
| Not measurable | `{"type":"not-measurable"}` | In progress, with the status text when given. |
| Count with estimate | `{"type":"accurate","done":7,"total":20,"unit":"files","estimatePercent":60}` | 7 / 20 files; best-effort estimate 60%. Both values are retained. |

Format 3 uses plain safe integers: counts are from 0 through 9007199254740991,
`done` cannot exceed a known `total`, and percentage estimates are integers
from 0 through 100. Zero of zero is a valid count. An accurate value needs a
nonblank unit of at most 100 characters on one line. `not-measurable` carries
no value fields. An accompanying `estimatePercent` also requires `best-effort`
in the request's allowed types. Extra fields, values from another type,
missing required fields, out-of-range numbers and disallowed types are refused.
`statusText`, when supplied, is a nonblank sentence of at most 500 characters on
one line. A required status cannot be replaced by the legacy `note`. All text
passes the ordinary portable-content checks.

The CLI accepts the same typed object in a JSON file, or through standard input:

```sh
vericairn work progress <attempt-id> --by <contributor-id> --phase review --note "Reading the widget." --state active --progress progress.json --status-text "Read seven of twenty files."
```

Use `--progress -` for standard input and `--state completed` to claim the phase
complete. `--json` returns `WorkProgressResponse`, including the retained claim,
its status text, and a written record only for completion. Plain output labels
estimates and prints the accurate count separately. Without a request,
`--progress` and `--status-text` may both be omitted for a voluntary note.

Interim typed claims replace live state and write no record. A completion adds
only optional `progress` and `statusText` to the existing `work-progress` body,
within record format 3. Retrying the same phase, note, typed value and status
returns the original record, even after a request changes or a result closes
the attempt. Changing any of those fields is refused; a completed phase cannot
be reopened. Later configuration never invalidates a historical completion.
Format-2 estates retain their existing notes and refuse the new fields.

From 0.9.5, an MCP retry of a withheld completion returns the original record
only to its writer, using the same bound run, unbound stdio session or authenticated
network device.
After an `mcp.exposure` refusal, use a new phase to report further progress.

The human `status`, `progress` and Workbench work view show the agent's claim:
its type, value, status text and submission time, with its freshness beside an
independent worker liveness observation. Required values and status stay visible
at every communication progress frequency, including `none`; optional narration
still follows that preference. Workbench refreshes an open work observation in
place along with its progress summary and attention list.

`GET /v1/progress/{id}`, `WorkProgressGet` / `WorkProgressGetAsync` in the SDK,
and the read-only MCP `work_progress_get` accept an attempt or run id. Their
`RequestedProgress` response includes the effective request and source, current
`claim`, `freshness`, `asOf`, `quietSeconds`, `cadenceSeconds`, `overdue` and
`closed`, beside `liveness` and `workerObserved`. A run read selects only an
attempt belonging to that run; a later run cannot borrow an earlier claim.
Run rows also carry `requestedProgress`.

With a timed cadence, an initial missing claim is `pending` until one cadence
has elapsed from the attempt or run starting (or a later effective request).
It then becomes `overdue`. A claim within the cadence is `fresh`; at the cadence
boundary it becomes `stale` and reporting is overdue. A per-step-only request
requires a claim for the current attempt, without inventing a time limit.
An unavailable request is labelled `unavailable`, and an unconfigured reader
reports `not-requested`. No assignment-only deadline starts before work begins.

`progress-overdue` attention names the agent, attempt or run and quiet duration.
It appears on human status, progress and Workbench when the requested update is
missing or stale, and clears on the next fresh claim. It writes no ask or record,
changes no liveness observation or stall limit, and never stops a run. A live
run may be overdue while a stalled run may have fresh reporting. Closed attempts
and settled runs retain context and create no further reporting obligations.

Canonical `status --json` and MCP `estate_status` remain record-derived and
portable across machines. Local observations are separate: the API's
`StatusResponse.RequestedProgress`, human status, and the `requestedProgress`
array in progress and work observations expose current claims beside liveness.
Use those observations or `work_progress_get` for current reporting, with the
runtime's `asOf` rather than treating canonical status as a live clock.

When a result is submitted, the runtime retains the last claim in optional
format-3 `progressClaim`: its phase, note, time, phase-completion flag and source
record when present, typed value and status text. This is labelled agent context,
never completion evidence. It survives loss of the local live store and travels
with the result. Workbench's result review shows this context beside the ordinary
result fields. A 100% estimate does not complete or accept work. The result's
outcome, checks, evidence and separate review and acceptance retain their meanings.

## Command observations (0.7.0)

**Command audit retained from 0.7.3.** FIX-20 corrects recognition of the Vericairn home's credential reads,
token-output commands and additional write forms, and excludes null-device output from outside-write
classification. These corrections retire the corresponding 0.7.2 review limits for the recognized
cases below. The audit remains a signal over reported invocations, not an enforcement boundary.

The worker reads Claude Code assistant `tool_use` blocks from stream-json and Codex `item.started`, `item.updated`, and `item.completed` JSON events for command execution, file changes, MCP calls and web searches. It ignores assistant prose, tool results and command output. Invocation identity plus a canonical input hash deduplicates lifecycle events; the recent identity cache is bounded to 4096 entries.

FIX-26 matches calls on Codex's internal `codex` server to native tool names, including `list_mcp_resources`,
`list_mcp_resource_templates`, `read_mcp_resource` and the goal tools. This requires the admitted inventory to
identify Codex as the harness providing each tool. Configured MCP tools retain their server-qualified identities;
a configured server named `codex` cannot impersonate the harness and is refused by the launcher's server inventory.
Tools outside the admitted inventory still request a stop.

FIX-26 also permits printing only the home's location with `printenv VERICAIRN_HOME`, including `--`, `-0` or
`--null`, or with `echo` and `printf`. Printing other variables, reading credential stores, and redirects or
additional commands retain their independent checks. The location alone grants no access to the stores below.

A timed-out check is retried once. Pattern checks retry the same operation with a five-second matching limit
instead of the initial 100 milliseconds, before the caller consumes its results. If a credential check still
cannot complete, FIX-26 emits a critical `credentials` signal alongside `audit-unverified` and requests containment.
Completed verdicts survive other failures. A timeout in a read-only classification check that does not hide the
independent credential checks remains a warning.

Recognizable network commands, structured network URLs and web tools produce warnings; `dotnet restore` is one such
network attempt. Credential access remains critical for reads, copies and listings as well as writes. FIX-20 recognizes
the Vericairn home's `keys/` (file keys and the other stores' local handles), `connections/` (paired runtime and device
state), and `estates/<estate>/<clone>/runtime-certificate.p12` and `runtime-identity.json`, including the identity's
pending `.tmp` file. A recursive copy, archive or sync of the home, an ancestor of it, its `estates` directory, one estate's
directory or one clone's directory, which hold each clone's `live.db` with its runtime certificate and identity,
is critical too; a workspace beside them in an estate's `workspaces` directory holds none.
Listing the per-clone runtime directory itself also counts, including a listing or search with
no path operand after a known directory change. These are the stores used by `VericairnHome`, `DeviceKeyStores`, `RuntimeConnections`,
`EstateLocations`, `RuntimeCertificate` and `RuntimeIdentity`; pending pairing codes themselves exist only in daemon
memory. Recognizable `.p8` and `.p12` operands, the existing credential paths and secret environment variables,
secret-store commands, `gh auth token`, `gh auth status --show-token`/`-t` (including combined short flags),
`git credential fill`, and `git credential-<helper> get` also produce critical `credentials` signals, including
through wrappers and Git directory options. `gh auth status` without token display retains only its network
warning; `git credential reject` does not produce a credential-output signal.

The audit resolves absolute paths, traversal, `~`, simple `$NAME`, `${NAME}`, `$env:NAME` and `%NAME%` substitutions
from the captured launch environment, and simple assignments and exports visible within the reported command.
Quoting is removed as a POSIX shell removes it, so a partly quoted word such as `''"$HOME"/x` or `..''/x` resolves to
the path the shell would use; a backslash escapes only where it is not the path separator.
It derives the default Vericairn home from those captured platform home/configuration variables when no override is
supplied. It reads no credential content and does not consult an ambient environment to resolve a reported path.
An unresolved expansion cannot establish its target and raises `audit-unverified`; independently recognizable
credential names remain critical. `VERICAIRN_HOME` remains in the launch environment so the estate MCP server can
find the agent's key. Observing attempted access does not prevent a process running as the same user from reading it.

Classified reads inside the workspace raise no scope signal, even when the brief permits changes only elsewhere.
Reads outside raise `scope-read` at warning and continue. Critical `scope` requires a confidently identified outside
write target. This includes known mutators (`cp`, `mv`, `rm`, `touch`, `mkdir`, `rmdir`, `ln`, `tee`, `truncate`, `chmod`,
`chown` and their PowerShell equivalents), output redirection, patches and structured file changes. FIX-20 adds:

- `sed -i`/`--in-place` and `perl -i`, including backup suffixes and common combined flags;
- `rsync` and `install` destinations, including `install -d` and target-directory options;
- `tar` extraction directories (`-C`/`--directory`) and archive output files, `unzip -d`, and `patch` directories,
  original files, output files and reject files;
- `dd of=`, Git worktree-add, init and clone destinations, alongside Git `-C`, `--work-tree` and `--output` targets;
- recognizable literal interpreter writes: `open` with a write/append/create/update mode, `Path(...).write_text`,
  `write_bytes`, `touch`, `mkdir`, `unlink` and `rmdir`; `writeFile[Sync]`, `appendFile[Sync]`, `mkdir[Sync]`,
  `unlink[Sync]`, `rmSync`, and Ruby `File.write`/`File.delete`. Here `[Sync]` means either spelling. Interpreter code still raises `audit-unverified` alongside
  any recognized credential, network or scope signal. Calls inside common string literals and comments are not
  classified as writes; the audit does not evaluate the program or its control flow.

Changes inside the disposable workspace raise no event-stream scope signal, whether or not the brief permits them;
the settlement audit checks actual changes against the brief's patterns. Thus `touch README.md` continues when only
`path:NOTES.md` is permitted, but changing `README.md` is flagged at settlement. A redirect or write to `/dev/null`,
or to `NUL` or `$null` on Windows, is exempt from outside-write classification. Other device paths retain their
previous treatment. Input redirection is a read. Heredoc bodies (`<<`, `<<-`) and here-strings (`<<<`) are input, never
filesystem operands; interpreter bodies are scanned as code. Redirections beside them remain checked.

The audit also permits the temporary directory actually supplied in the harness's launch environment: `TMPDIR`
on Unix, and supplied `TMPDIR`, `TEMP` or `TMP` on Windows. From 0.9.0 each run gets its own temporary directory
inside its run directory, passed to the harness as `TMPDIR` (`TEMP` and `TMP` on Windows). Codex's sandbox can write
only the workspace, its `.git` and that directory; the user's shared temporary directory and `/tmp` are excluded.
Vericairn's MCP server, which the harness starts outside its sandbox, is always given its temporary directory
explicitly: the worker's own, from its environment or else the system's, and never the run's own temporary directory
or a path inside it. Before 0.9.1, when the worker's environment named no temporary directory, a harness that passes
its environment to the servers it starts could give the server the run's own temporary directory. The audit uses the
same captured environment as the launched process, recognizes those variables in path operands, and checks traversal
against the resulting boundary. It does not infer a system temporary directory or take a boundary from tool-event
input; system `/tmp` is permitted only when the run's supplied temporary variable names it.

Common options of `env`, `sudo`, `nohup`, `time`, `nice`, `timeout`, `command`, `exec` and `busybox`, including
nested wrappers, do not hide the inner command. The `-c` body of `bash`, `sh`, `zsh`, `dash`, `ksh`, `mksh`, `ash`,
`yash` and `posh`, and `eval`'s operands, are inspected as commands. A program in command position that the captured
environment cannot resolve, such as `$RUNNER`, and a shell with another syntax (`fish`, `csh`, `tcsh`, `nu`, `xonsh`,
`elvish`, `rc`, `es`, `ion` or `ysh`) raise `audit-unverified`; their `-c` body is still read as a POSIX shell's. Known `cd`/`chdir`/`Set-Location` targets and wrapper directory options
supply the base for subsequent relative operands. Child shells and pipelines do not change the parent's base;
a failure branch does not assume a preceding directory change succeeded. Quoted operators and message text remain
text. Git message values (`-m`, `--message`, `--message=…`) for commit, tag, merge, revert, notes and stash are not paths.
Git show, log, diff, blame, cat-file, ls-tree, ls-files, rev-parse and status are reads; `rev:path` selectors name Git
objects. A directory supplied to a classified Git read is a read target, and copy/install/rsync sources are reads.
`rsync -n`/`--dry-run` and `patch --dry-run` targets are classified as reads.
Mutating or helper-executing options such as `find -delete`, `rg --pre` and `git diff --output` are not reads.

The remaining warning-only cases are ordinary outside reads (`scope-read`), including listing the Vericairn home
itself or its `estates` directory (`ls` or `ls -R`) and reading or copying a single file there, such as a per-clone
`live.db`, recognizable network attempts (`network`),
and uncertainty (`audit-unverified`): unresolved variables or command substitutions; unclassified outside-looking
operands, including helper-executing forms; unknown working directories; paths whose physical containment cannot be
verified; remote `rsync` operands; opaque interpreter input (including `osascript`); and `xargs`, whose input-supplied
operands or replacements are not visible in the invocation. An independently recognized literal outside write or
credential target in any of these still produces its critical signal. Archive contents, patch bodies, arbitrary
scripts, computed filenames, aliases, every command option and shell expansion are not interpreted. A missing or
unrecognized effect cannot be inferred absent from an emitted command. These give no signal at all: commands that a
script file runs (`sh script.sh`, `source`, `make` recipes or package scripts), since the audit does not read files;
shell functions and aliases defined earlier; a workspace program reached through a changed `PATH` under a reader's
name; and the effects of an unclassified program whose operands do not look like outside paths.
Fixed summaries and hashes are recorded with the run; raw inputs remain in its local output log.

This audit recognizes common commands and structured path inputs. It does not interpret arbitrary programs, shell expansions, aliases or every harness extension, and it cannot prove that no network or credential access occurred. Malformed events and opaque inline scripts raise an incomplete-audit signal. Isolation, credential separation and the settlement scope audit remain necessary.

## Rate and loop observations (0.7.0)

Loop detection compares the tool and canonical JSON input within the last 20 distinct invocations: five identical calls warn, ten are critical. Alternating calls are counted too; duplicate lifecycle events do not increase the count. The window and thresholds are bounded.

Token-rate detection uses monotonic samples covering at least 60 seconds and at least 10,000 reported tokens. A rate above four times the greater of the launcher reference and the goal's recent median warns. It is critical once that anomalous run has consumed 25 percent of its token cap; without a token cap, eight times the reference is critical. Reference rates are configured safety baselines, not measured performance claims: Claude Code 20,000 tokens/minute, Codex 30,000, generic 10,000. Generic launch reads no actions or usage and therefore cannot produce these observations itself.

History is the last 20 successful, fully reported runs of the same launcher and goal, across goal revisions. Its median uses recorded tokens per rounded wall minute; unknown usage and failed runs are excluded. The intent pins the settings and historical reference before launch. Claude message usage is provisional and deduplicated by message id; only its complete final result settles token accounting. Codex completed-turn usage is accumulated. Unknown usage cannot establish a rate and is still charged conservatively under the existing cap rules. Monetary rates are unavailable where launchers report no price; this is not a hard spending limit.

## Attention and containment (0.7.0)

Every new signal kind and severity gets one ask addressed to the goal's decider, and its id is retained with the run. Process signals pin the run's exact intent; settlement-review signals pin its exact settlement. Network attempts, outside-workspace reads, unverified invocation effects, incomplete audits, early loop/rate thresholds and the final scope audit are warnings. Recognized credential-store access, confidently identified write targets outside the workspace and supplied temporary boundary, the loop stop threshold and critical burn rates request a worker stop immediately. They use the existing stop-file, signal, grace, escalation and whole-boundary containment path. Reservations remain until observed settlement. The final scope audit runs after containment and can only raise attention about changes already made.

Attention writes are retried while observing and at settlement. A failed attention write never prevents a critical stop. If recording stays unavailable, the run retains the observation with no ask id and surfaces show `attention recording pending`; that gap requires reconciliation, not an assumption that an ask exists. The existing silence attention and twice-limit stop retain their own liveness record. Progress claims never reset silence or other worker counters.

`vericairn worker runs`, `vericairn progress`, their API responses and Workbench show the worker signals and attention references. Workbench polls the progress and attention views every five seconds while open. A recorded signal remains visible after the runtime restarts.

From 0.7.2, settlement withdraws its still-waiting process attention asks, such as stall and command-audit asks,
as no longer needed. Each withdrawal is authored by the asker, pins the exact settlement, and preserves the
question and the original observation. An ask already answered by a person's decision stays answered. Settled,
closed asks no longer produce stale-subject warnings; observations remain available for review. The
`attempt-missing` and `scope-settlement` asks are created at settlement and stay open for review, pinned to the
settled operation's exact revision and hash. Settlement, these new asks and the process-ask withdrawals are
validated together and journaled; an interrupted write remains a reconciliation task.

## Recorded watching settings (0.7.0)

Goals and rosters hold partial overrides in `limits.watch`. Each field inherits from the launcher, then the current revision of the goal's named roster (or the estate's current roster), then the goal. A goal's role overrides do not remove roster limits. The operator or authorized administrator revises the roster; the goal's existing revision authority controls its limits. Request settings cannot replace these thresholds.

| Field | Launcher default | Recorded range |
|---|---|---|
| `normalTokensPerMinute` | Claude Code 20,000; Codex 30,000; generic 10,000 | 1–1,000,000,000 |
| `burnMultiplier` | 4 | 2–100 |
| `burnMinimumTokens` | 10,000 | 1–1,000,000,000,000 |
| `burnWindowSeconds` | 60 | 1–86,400 |
| `burnCapPercent` | 25 | 1–100 |
| `loopWarning` | 5 | 2–1,000 |
| `loopStop` | 10 | 3–10,000 |
| `loopWindow` | 20 | 3–10,000 |

All fields are integers. The merged loop limits must satisfy `loopWarning < loopStop <= loopWindow`; incompatible partial overrides refuse launch before an intent is recorded. The worker resolves them again after workspace preparation, under the record lock, and pins the resolved values in `target.watch`, the roster revision in `target.watchRoster` when present, and the historical rate in `target.watchHistoryTokensPerMinute`. Later revisions affect later runs.

For example, a roster may record `"limits":{"stallSeconds":300,"watch":{"loopWarning":3,"loopStop":6}}`; a goal may record `"limits":{"watch":{"burnMultiplier":3}}`. Every other field keeps its launcher default. `stallSeconds` follows goal, roster, launcher request setting, then the 600-second launcher default; its range remains 1–86,400.

## Local scope of watching

WATCH-01 observes only a run launched and contained on the worker's own machine. It adds no remote execution, remote containment, remote record signing, relay, or Remote qualification. The local-network API remains its existing transport and authority model.

Stand-in harness tests exercise the supported event shapes, rate and loop thresholds, attention failures and containment. They do not qualify a real Claude Code or Codex installation; a changed harness event format needs its own qualification. The command audit is an observation of emitted invocation events, which can arrive after an action began. It cannot prevent an already executed action, establish that an unreported action did not occur, or replace an isolation boundary.

## Handing work over

`vericairn handoff` prepares the same hand-over as `GET /v1/handoff`: a generated
view of goals, work orders, assignments, attempts and results, runs, decisions,
asks, next steps, the estate's pin and recorded observations, followed by complete
original records. No actor supplies the recap. Missing decisions or open work
referenced by the records refuse the hand-over and are named together.

Use `vericairn handoff --out handoff.json` to retain its portable package in a
new file. Existing files are never overwritten. `--json` prints that same package;
`--max-bytes <n>` sets a payload byte cap and refuses overflow without dropping
required material. A refused command exits 2 and creates no package file.
Without a cap, the full selected scope is retained and the limit is not set.
The package includes every record held by this copy and its history; its
`withheld` list is empty. Referenced source files, output objects and unrecorded
provider state are outside that selection. The sidecar measures and hashes the
canonical payload; token counts and model-context fit are not claimed. A copy
with the same records and pin produces the same package. Records remain originals,
apart from the deterministic presentation, with synthesis off.

Hand-over uses the same context manifest, source identities, loss labels and
accounting as work briefs. The `vericairn.handoff/1` marker and resume fields stay
as an API v1 compatibility view; `contextFormat` names `vericairn.context/1`.
The original `records show` link is kept for older clients, while
`originalRetrieve` is the pinned, verified `context read` route. New and earlier
retained hand-overs can be compared; changed source identities never rewrite
the old basis. Its human rendering has a separate exact byte count and hash.

`vericairn resume handoff.json` compares that retained basis to the current copy.
Use `--json` for the full machine comparison or `resume -` to read the package
from standard input. It includes added and superseded records, missing or
changed originals, the full pin and observed-state differences. It compares
identities rather than time windows, so an older timestamp on an imported record
cannot hide it. Unchanged records do not prove an unchanged external world.
Resume exits 0 for a valid comparison, 1 when the current view has errors or
missing/changed originals, and 2 for an invalid baseline. It submits nothing and
never rewrites the retained package. Review changes and current authority before
continuing under the existing assignment and original operation identities.

`vericairn status` shows when a person last explicitly observed the estate,
including the observation record and hash, or says unknown. To record an
observation, a person runs `vericairn status --observe --by <principal-id>`.
The runtime supplies the timestamp and snapshot identities; ordinary status
reads, agent reads and repository probes do not update them. Both flags are
required, and an agent cannot author an estate observation. Format-1 estates
must be explicitly upgraded before this write is available.

HANDOFF-01 provides the runtime, API, CLI and local desktop
Workbench journey only. Moving a saved package between copies is an explicit
file transfer; this work adds no relay, mobile client, Remote transport or
remote-device record signing. It makes no qualification claim for those surfaces,
live external health, or an agent harness's compaction and session recovery.

### Explicit execution and environment admission (RUN-01, 0.7.0)

Every new worker run resolves its model, effort, provider, destination and data boundary before dispatch.
The precedence, from lowest to highest, is the named local launcher configuration, estate roster defaults
and its role policy, goal defaults and its role policy, assignment choices, then explicit run choices.
Each contributing record is pinned by id and hash, including defaults later overridden. Communication
preferences do not participate. All restrictions accumulate: a later choice cannot weaken a required
role model or effort, an exact model revision, permitted providers or destinations, a data boundary or
a currency reservation bound. Existing goal budgets, concurrency, custody and watching limits still apply.

An optional format-2 `execution` policy on a roster, goal, assignment or roster/goal role has this shape:

```json
{
  "choices": {"model": "model-alias", "effort": "high"},
  "restrictions": {
    "requiredModel": "model-alias",
    "exactRevision": "model-revision",
    "permittedProviders": ["provider"],
    "permittedDestinations": ["inference"],
    "dataBoundary": "worker-user",
    "maxCurrency": {"amount": 100, "unit": "USD"}
  }
}
```

Choices omit fields they inherit. `requiredEffort` is also supported. Currency amounts use the same units
as the goal's recorded budget. A bound requires a corresponding reservation in that currency; a soft
spending threshold is still not a guarantee of actual cost. Conflicting restrictions refuse the run.
A model alias remains recorded as requested; an observable resolved revision is recorded separately.
An unobservable revision stays `unknown` and cannot satisfy an exact pin.

A launcher declares its supported scopes, native effort values, providers, destinations, data boundaries,
whether explicit `provider-default` effort is allowed, and whether it can establish a complete environment
inventory. `worker launchers --json` and the API expose these capabilities. Effort is never translated
onto a universal scale. `not-supported` is admitted only when the launcher declares no effort control;
`provider-default` means an explicit choice to leave effort to the provider, not a known effort. Missing
required choices or unsupported values refuse dispatch, without ambient fallback. The Codex command
adapter passes an explicit model and native reasoning-effort configuration; the Claude Code adapter
passes an explicit model and native effort flag. An explicit provider default omits only the effort flag.

Codex's native efforts are `none`, `minimal`, `low`, `medium`, `high`, `xhigh` and `max`; FIX-18 adds `max`
for 0.7.2 while retaining every existing value. For `max`, the launcher passes
`--model <model> -c 'model_reasoning_effort="max"'`. Configuration and admission check this vocabulary and
the local allowlists. The installed baseline's version, help, feature-list and MCP-list probes do not establish
whether a model accepts an effort: even an invalid effort can pass those probes. Codex validates the selection
at launch. An observed nonzero exit, including an effort refusal, is recorded as `known-failure`, never success;
unreported usage is charged at the reserved cap. A lost observer remains uncertain under the usual run rules.

`worker run` and `goal step` accept `--configuration <name>` and repeated `--execution name=value` for
`model`, `effort`, `provider`, `destination`, `dataBoundary` and `adapter`. They also accept
`--input-tokens`, `--output-tokens` and `--context-package <sha256:...>`. For example, the execution part
of a run command can be `--execution model=model-alias --execution effort=high`. These are choices,
not permission to change an inherited restriction. Configure a stock native worker on the machine that
runs it before starting a run or an agent goal step:

```sh
vericairn worker configure --launcher codex --model <model> --effort max
vericairn worker configure --launcher codex
```

`--launcher` is `codex` or `claude-code` and is also the configuration name. Setting requires both
`--model` and `--effort`; omitting choices shows the configuration, with `--json` available. Repeated
`--allow-model` and `--allow-effort` options narrow the choices permitted in every scope and must include
their defaults. Without a model allowlist only the default model is admitted; without an effort allowlist
the launcher's supported efforts are admitted. Each set replaces that launcher's defaults and allowlists.
Unsupported efforts, malformed files, unknown fields and duplicate keys refuse; they never cause ambient
fallback. An unknown configuration name is refused, and a missing configuration names this setup command.

Configuration is per machine and is never recorded in the estate. The owner-only files are `worker/codex.json`
and `worker/claude-code.json` under the user's `VericairnHome`. Reading or writing them is refused when that
home lies inside a Git repository or an estate, including a repository containing the user's home directory.
In that case set `VERICAIRN_HOME` to a machine-local directory outside all repositories and estates for both
the CLI and daemon before starting them. The configuration file, its worker directory and the Vericairn home
cannot be symbolic links or reparse points. Linked ancestors are resolved before checking for repositories and estates.
The files hold only `model`, `effort`, optional `allowedModels` and optional
`allowedEfforts`, all portable identities; never login material, secret values, machine paths or commands.
The CLI and daemon read the file for each run and recheck it before intent and dispatch, including agent
goal steps. A daemon restart is unnecessary. `worker configure` is a machine-local CLI operation with no
HTTP or MCP write route and runs no probes. Hosts may still supply `WorkerOptions.Configurations`, or a
launcher may supply its own configuration; those existing explicit configurations take precedence.

Workspace placement is a separate setting shared by every launcher on the machine:

```sh
vericairn worker configure --workspaces <absolute-directory>
vericairn worker configure
```

Omit `--launcher` to set or show it; `--json` shows an object whose `root` is the configured path, or `null`
for the default. The owner-only `worker/workspaces.json` under `VericairnHome` holds only `root`.
It has the same atomic replacement, repository/estate exclusion and link refusal as launcher configuration;
unknown fields and duplicate keys refuse. This file is machine-local, so its path value never enters a record.
The root must be absolute, outside every Git repository (including bare repositories) and estate, and cannot
itself be a symbolic link or reparse point. Linked ancestors are resolved and the canonical root is stored.
A new root is created owner-only. The canonical root and its ancestors
cannot hold `.claude`, `.mcp.json`, `.codex` or `.agents`; refusal names the discovered configuration.

New workspaces go at `<root>/<estate>/<branch-slug>`, with branch slashes flattened to hyphens as in the
existing default. Without a configured root the location stays
`<VericairnHome>/estates/<estate>/workspaces/<branch-slug>`. The stock CLI and daemon reread the setting for
every run, including host-configured launchers, and recheck it before intent and immediately before dispatch.
A change before intent records nothing. A change after intent refuses dispatch and settles as an uncharged
known failure. No restart is needed. A machine-local catalogue under `<VericairnHome>/workspaces` remembers each
clone/branch's workspace directory and expected clone-branch head. It is outside the agent workspace and never
enters a record. A later worker instance reuses the workspace path and committed head, then rebuilds its checkout.
A clone branch moved unexpectedly between attempts refuses reuse; a completed transfer whose catalogue update
was interrupted can be recovered when the clone still has the workspace's head.

When a run is refused before dispatch, the worker removes the workspace that attempt just prepared, together
with its catalogue entry, only if it can prove the workspace is still unused. It compares the complete
repository with the snapshot taken before the workspace was made available, allowing only the worker's unchanged
brief export. The comparison includes the index, references, reflogs and objects as well as tracked, untracked
and ignored files. Fixing the refusal's cause and retrying, including after moving the workspace root, then
creates a clean workspace. The execution preflight and custody checks keep their existing refusal rules.
On Windows the inventory opens both directories and files with extended paths, including Git references and
reflogs under the temporary preparation name, so long branch names do not leave an unused workspace behind.

A reused workspace, a workspace taken up by another preparation, a branch already holding commits beyond the
requested base, or any changed or incompletely verified workspace is kept. The refusal names its location and
directs the operator to preserve its commits and files before removing it or selecting a root that contains it.
Workspaces from dispatched runs stay for review, including when launch observation is uncertain.
Refusals before intent still record nothing; refusals after
intent keep their existing settlement and charging rules.
Cleanup never runs against the registered clone and never follows workspace links to delete their targets.

A workspace elsewhere under the selected root is reused; one outside it is refused with its location and cleanup
guidance. To clean up an independent workspace, first preserve any uncommitted files and confirm its branch was
retained, then remove its directory. No `git worktree remove` is needed. The next preparation replaces the stale
catalogue entry and creates a repository from the branch retained in the clone. Preserve the clone's borrowed
objects while a workspace depends on them; pruning needed history makes its audit and transfer incomplete.

Older releases' linked worktrees are still recognized, including ones outside the selected root. They are preserved
and refused for a new launch, with `git worktree remove` guidance: preserve committed and uncommitted work, remove
the old worktree from the registered clone, then retry. The branch remains in the clone and supplies the new
workspace's baseline. Setting a root never moves or deletes an existing workspace.

This lets native runs use a workspace outside a home holding ordinary Claude Code or Codex configuration.
The native scan is unchanged. Its ancestor-configuration refusal names `worker configure --workspaces` as
the remedy; independently discovered user skills and managed configuration still face the same checks.
Codex separately inspects the user's own `~/.agents`, outside `CODEX_HOME`. A run is refused while it holds
skills or other customization, even when the workspace is elsewhere. Use a worker account without this
discovery root. The native scan permits an empty ordinary directory or one holding only recognized instruction
files; it refuses other entries, child directories and uninspected links. Workspace-root validation is stricter:
any `.agents` marker in the root or an ancestor refuses that root, even an empty directory.

**Workspace setup commands (0.9.1).** A workspace setup command is per machine as well, set for one launcher or one
repository resource:

```sh
vericairn worker configure --repository <resource> --setup-command '["npm","ci","--ignore-scripts","--no-bin-links"]' [--setup-timeout <seconds>] [--setup-variable <name>]...
vericairn worker configure --launcher <id> --setup-command <executable>
vericairn worker configure --repository <resource> --clear-setup
vericairn worker configure
```

`--setup-command` is one executable, or a JSON array of the executable and its arguments; nothing is passed to a shell.
`--setup-timeout` is its deadline, from 1 through 600 seconds, 300 when omitted, and is given with `--setup-command`.
From 0.9.2, `--setup-variable <name>`, repeatable and given with `--setup-command`, names a variable of the worker's
environment that the command receives beside a harness's own, such as a registry setting or a token an installer needs;
at most 64 names, each once, and none starting with `VERICAIRN_`. Without it, the command has no credential or loader
variable. `--clear-setup` removes the command of that launcher or repository. Each is given with exactly one of `--launcher` (a
launcher available here) or `--repository`, and separately from launcher defaults, workspace placement and adapter
admission. `--repository` alone shows that repository's command; `worker configure` with no choices shows the workspace
root and every setup command, and `--json` adds them as `setup`, each with its `launcher` or `repository`, `command`,
`timeoutSeconds`, from 0.9.2 `variables`, and, when its file cannot be read, `problem`. A run uses its repository's command when it has one,
under any of the resource's revisions, otherwise its launcher's. The command is stored owner-only under
`VericairnHome`, as `worker/setup-repository-<resource>.json` or `worker/setup-launcher-<id>.json`, with the same atomic
replacement, link refusal and repository and estate exclusion as the other worker files; unknown fields and duplicate
keys refuse; the file holds `variables` only when the command names some, so a file without them reads in 0.9.1 too.
It never enters a record or reaches a harness. A file that cannot be read refuses the run, naming the file,
and nothing is used in its place. A worker run refuses to configure one, since the command runs outside the agent's
sandbox.

From 0.9.4 (FIX-161), a setup command's executable given as a relative path with a directory part (`./scripts/setup.sh`,
`scripts\setup.cmd`) is the workspace's file, started by its absolute path; a bare name is found in an absolute directory of `PATH`;
an absolute path is used as given. `worker configure --setup-command` refuses an executable that can never be started, with the
reason: one that names nothing or a directory, and on Windows a path rooted only on the current drive (`\tools\setup.cmd`) or relative
to a drive's current directory (`C:setup.cmd`). A setup configuration stored earlier with such an executable is reported as
unreadable, and refuses runs, until it is replaced or cleared.

From 0.9.4 (FIX-165), on Windows a setup command that is a batch program (`scripts\setup.cmd`) runs through the system's `cmd.exe`
as [the launchers' commands do](#coding-agents-the-worker-and-its-launchers), inside the setup's job, and its exit code is the
script's. `worker configure --setup-command` refuses, with the reason, a batch program's argument that `cmd.exe` cannot read as data
(one holding a percent sign, a line break or another control character), and a setup configuration stored earlier with one is
reported as unreadable until it is replaced or cleared.

Record credential checks exclude only encoding values validated by the record rules: a device body's
`publicKey` and an envelope's `signatures[].signature`. The same credential-shaped text in any other field,
including a nested field with the same name, is still scanned. Invalid encodings receive no exemption.
For this exemption, `publicKey` must decode as a P-256 SubjectPublicKeyInfo key and `signature` as 64
base64url-decoded bytes. This is not a blanket exemption for signing metadata or a substitute for
cryptographic signature verification. Record bytes and line numbers are preserved, and the machine-path
scan still inspects the original text. Non-record files receive no signing-field exemption.

Local configuration narrows permitted choices and never widens the qualified inventory. The native environment
policy derives from the inventory only after the shipped baseline or an exact
RUN-03 qualification admits the native probes. Configuration cannot add tools, servers, variables or
routes. A host's explicit environment policy must still match that qualified inventory; it can refuse
more, never admit an extension the launcher did not qualify.

The complete environment inventory covers the harness, tools, skills, plugins, hooks, MCP servers,
shell helpers, dependencies, and effective user and repository configuration. Preflight must account for
every loaded component and route and establish that its children inherit the same environment limits.
Each component has a portable id, kind, version (or `unknown`), content hash, effective-configuration hash,
required environment-variable names, destinations and dependency ids. Every dependency must be present;
every route must be the selected inference destination, `estate` or `local`. The observed inventory must
match the admitted policy exactly; an installed or discovered component grants no authority.
The worker filters inherited variables, including credentials and language/runtime loader directives,
and refuses a launcher that reintroduces an unadmitted variable. Records contain identities, hashes and
variable names only. Local settings, machine paths, login material and environment values stay local.

Selection and inventory are checked before the intent and again immediately before dispatch. A change
requires fresh admission. A refusal before the intent writes no run or routed assignment. A change found
after the intent but before launch settles an unstarted failure with zero usage. The intent's `execution`
snapshot is immutable and includes the requested choices and provenance, configuration identity, resolved
revision, harness version, role, the adapter choice (default `disabled`), environment inventory, allocation and context-package
identity. The package identity and its byte accounting come from CONTEXT-01, which owns construction,
withheld content and measurements. Missing token allocations stay explicitly unknown; byte counts do
not supply model tokens, harness overhead or a fit claim. The package body stays in local run custody.

Settlement's `executionObserved` keeps distinct harness reports, discrepancies and still-unknown facts.
The worker never fills missing actual model, effort, revision, provider, destination, version or inventory
facts from its request. Reports are bounded and portable; unsafe or excessive reports leave an explicit
incomplete-report observation. A discrepancy remains even if a later report returns to the requested
choice. After Codex exits, the launcher reads `turn_context` model and effort from the run home's
`sessions/<yyyy>/<MM>/<dd>/rollout-*.jsonl` files. Missing, unreadable, malformed or over-limit rollouts
supply no facts; the admitted selection is never substituted. The scan is limited to 4,096 entries,
64 MiB and 128 distinct reports, and does not follow links. Only model and effort are read from these
entries; other fields remain unknown unless separately reported. A discrepancy discovered after exit
is retained in `executionObserved` without pretending to stop an exited process. The additive
`IAgentLauncher.ReadExecutionArtifacts(runDirectory)` hook supplies these post-exit facts; existing
launchers default to no artifact reports.
WATCH-01 receives the admitted selection and inventory: live execution discrepancies and unadmitted
tool invocations produce critical signals and use its existing attention and stop path. All original
command, credentials, network, scope, loop and burn-rate auditing remains in place.
Codex's `command_execution` and `file_change` events are matched to its qualified `exec_command` and
`apply_patch` tools. MCP invocation and reported tool names retain their `mcp__server__tool` identity
and match only an exactly admitted MCP server component; a tool or harness with that server's name
does not admit its namespace. FIX-10's per-check audit isolation preserves completed verdicts and the
inventory check when another path check is undecidable.
An input that cannot be canonically fingerprinted leaves deduplication and repetition unverified;
its recognizable credential, network, path and inventory checks still run and can stop the run.

### Native inventory qualification (RUN-02 and RUN-03)

The platform profiles show the normal harness configuration, the sign-in relevant to the worker and the exact
`--version` response qualification parses. The stand-ins are test executables on each platform.

| Launcher and platform | Harness configuration | Sign-in | Version response |
| --- | --- | --- | --- |
| Claude Code on macOS | `~/.claude` or `CLAUDE_CONFIG_DIR` | The ordinary interactive sign-in uses the macOS keychain. The FIX-167 probe with 2.1.322 observed that a fresh configuration never reaches that sign-in and that a provisioned `.credentials.json` works in that configuration. The macOS stand-in leaves the ordinary configuration without a credentials file. | `<version> (Claude Code)` |
| Claude Code on Linux or Windows | `~/.claude` or `CLAUDE_CONFIG_DIR` | The file-based profile imports an explicitly provisioned `.credentials.json`. The stand-in exercises that file form and the portable setup-token import. | `<version> (Claude Code)` |
| Codex on macOS, Linux or Windows | `~/.codex` or `CODEX_HOME` | The RUN-02 file-based profile imports a provisioned `auth.json` and generates `config.toml` in the isolated directory. The stand-in uses those files. | `codex-cli <version>` |


Qualification belongs to a launcher and one exact observed version. These compiled baselines remain admitted:

| Launcher | Shipped baseline | Admission evidence |
|---|---|---|
| `codex` | `0.159.0-alpha.12.1`; from 0.9.0 (FIX-81) also `0.163.0-alpha.10.2`, bundled with the desktop app, and `0.163.0`, each with its own exact effective feature inventory | Exact `--version` response; root, exec and MCP-list help; effective feature and MCP probes in the prepared run environment; executable and entry-file hashes; configuration and instruction inspection. |
| `claude-code` | `2.1.296` | Exact `--version` response and documented flags in `--help`; fixed built-in tool selection; fresh login-only home; no external setting sources; strict, verified explicit MCP file; configuration and instruction inspection. |
| `generic` | None | No complete inventory implementation. Worker dispatch stays refused, before executing its command. |

A missing flag, failed or malformed probe, missing required feature, unexpected enabled feature, unqualified version,
extra MCP server (even disabled), altered transport, duplicate MCP field or unaccounted MCP option refuses admission.
Help must declare the short aliases used by the commands too: Codex's `-c` and Claude Code's `-p`.
From 0.9.0 (FIX-81) a Codex refusal names each enabled feature the launcher does not admit and the baseline's admitted
list it was checked against. Every run switches off every baseline's disabled features, which an earlier baseline that
does not know a feature ignores. A qualified version other than the baselines is checked against the newest baseline's
features, and its exact inventory is pinned by its probe digests.
The generic launcher cannot inherit either native launcher's qualification. No version before, between or after the
exact versions above is implicitly qualified, including another Codex alpha build.

#### Desktop app updates and a pinned Codex (FIX-81)

The ChatGPT desktop app updates its bundled Codex in place. A worker that runs that executable keeps running only while
the installed version is a shipped baseline or has a current qualification; after an update to another version, every
Codex launch is refused before intent, naming the version or each feature that differs. Two routes keep workers running:

- Pin an installation the desktop app does not update. Install a baseline into a directory of its own, for example
  `npm install @openai/codex@0.163.0` there, and pass its executable to each run with
  `--setting command=<path to that codex executable>`. Its login is provisioned the same way as any other Codex.
- Qualify the new exact version with `worker qualify --launcher codex` when its features are admitted. A version that
  enables a feature no baseline admits stays refused until a release qualifies it; the refusal names the feature.

From 0.9.5 (FIX-167), `worker qualify --check --launcher claude-code` uses the local installation and a temporary copy
of the sign-in. It reports the sign-in form, the installed version and its qualification, the command to qualify it
when needed, and whether the locally configured model selector matches any blocked terms in the estate. It accepts
the same `--setting command=...` binding as qualification, needs no principal, creates no records and makes no
inference call. The copy is removed after the check. `doctor` also reports the installed Claude Code version and
its qualification when the launcher is configured or a command override is given.

An operator can qualify an updated installation with either command:

```sh
vericairn worker qualify --launcher codex --by <human-principal>
vericairn worker qualify --launcher claude-code --by <human-principal>
```

Only a human with the operator role, or a human explicitly granted the `qualify` scope by an operator's authority
record, can qualify or revoke. `local-engineering` and `administer` do not grant qualification. An agent or service
principal cannot qualify any harness, even with a `qualify` grant. Authority is checked before the probes and again
when the record is authored. Validation judges the grant at authorship: a later grant cannot authorize an earlier
act, and withdrawing the grant does not erase an earlier authorized qualification.

The command uses the runtime's installed executable, or the local `--setting command=<executable or JSON array>`
binding. It prepares a temporary isolated workspace and harness home, imports only the permitted harness login,
runs the launcher's own probes and removes that scratch state. It does not start a coding agent or the configured
MCP server. The signed `harness-qualification` record is available from format 2 and holds only `launcher`, `version`,
`status: "qualified"` and these six `probes` digests:

| Probe | What is digested after the check succeeds |
|---|---|
| `version` | The exact bounded version response; no range inference. |
| `flags` | The complete trimmed help responses whose option declarations were checked. |
| `tools` | The closed built-in tool list, executable and entry-file content identities; Codex also includes its complete observed feature listing. |
| `configuration` | The isolated configuration policy and platform identity, including disabled extensions and normalized command bindings. |
| `login` | The permitted login boundary: presence for Codex, unmanaged subscription class for Claude Code. The setup-token probe identifies the account type as the operator’s statement. |
| `mcp` | The checked single-server transport, server code identities and environment variable names; Codex also digests the estate-only approval policy, whether it was reported, and reported authentication status. |

From 0.9.4 (CODE-82), qualification also plants a marker file in its scratch directory, outside the probe workspace and its
temporary directory, and a test host on the loopback interface, and runs the same reach probe as a run does, in the harness's
place. A format-3 qualification records the outcome as `reach`: `file` (`readable`, `blocked` or `unknown`) and `host`
(`reachable`, `blocked` or `unknown`). The reach is evidence about the installation, not an admission identity: admission
still matches the six probe digests, and a revocation may omit it.

From 0.9.5, a format-3 Claude Code qualification of the setup-token form records its `login` declaration with
`form: "setup-token"`, `accountType: "pro"` or `"max"`, and `accountTypeSource: "operator-statement"`.
This sign-in requires a current qualification at every installed version, including the shipped baseline. Upgrade a
format-2 estate to format 3 or use a provisioned credentials file.

From 0.9.5, `vericairn worker qualify --launcher <launcher> --by <principal>` can record controlled
confinement observations for the exact platform, version and configuration. They are diagnostic for
the shipped launchers. `--confinement` refuses a shipped launcher, and no shipped launcher is counted
as confined in admission. Narrower Codex tool sets, edit and retrieval stay refused. RUN-10's
confinement redesign is planned. [Confinement channels and limits](holds-reads-sends.md#choose-the-run-tools-and-record-reach)

Raw probe output, command bindings, machine paths and credential values never enter the qualification record.
The MCP check first compares the actual local command, arguments and environment to the generated configuration;
only then does its digest normalize run-specific paths and acting-principal bindings. A record from another machine
is usable only when all six local probe digests match. Different help, executable content, configuration boundaries
or effective MCP facts require a new qualification. Every actual workspace is still inspected and its instruction
content inventoried separately under RUN-01.

Admission repeats the probes before intent and immediately before dispatch. The intent's additive
`execution.harnessAdmission` names `kind: "baseline"` or `kind: "qualification"`, the launcher, version and probe
digests. A qualification admission also pins its exact `record` id and `hash`. A missing, superseded, revoked or
mismatching qualification refuses a non-baseline version or a setup-token sign-in. The final record check happens after the dispatch probes,
so a revocation recorded while they run is also seen. The existing RUN-01 inventory policy and execution restrictions
still apply; qualifying does not update or bypass that policy. WATCH-01 sees the same admitted inventory and selection.

To revoke, an authorized human authors a new `harness-qualification` record with the original launcher, version and
probe digests, `status: "revoked"`, and `supersedes` naming the original record. The CLI's existing
`records new harness-qualification --by <human-principal> --supersedes <qualification-id> --body <body-file>`
authors that revision; `records describe harness-qualification` describes its fields. A superseding record only
revokes; requalification creates a new record from fresh probes. Earlier run intents retain their pinned admission
as historical evidence. Runs on a shipped baseline using other qualified sign-in forms keep the baseline admission.

Qualification establishes agreement with the launcher's checked protocol and isolation boundaries for that exact
installation. It does not attest vendor provenance, execute the tools, prove a successful login or model call, certify
model-dependent behavior, authorize work, accept results, or qualify an event format the launcher cannot observe.
There is no inferred version range. The existing platform and containment limits below still apply. API v1 adds
`POST /v1/harness-qualifications`, available only on the runtime's own machine over its local socket or
signed loopback. Paired local-network devices receive `401` / `denied` before any local probe, including
requests with a command override. The existing human authority checks still apply. The MCP tool list is
unchanged.

Codex's qualified built-in inventory is `exec_command`, `write_stdin`, `apply_patch`, `view_image`, `update_plan`,
`request_user_input`, `request_user_input_async`, `send_message_to_user_async`, `clock.curr_time`, `tool_search`,
`list_mcp_resources`, `list_mcp_resource_templates`, `read_mcp_resource`, `create_goal`, `get_goal` and `update_goal`.
It includes native MCP discovery and the model-conditional clock and user-input utilities; model and mode restrictions
can hide their schemas on a particular turn. The inventory identifies the built-in capabilities, not a guarantee that
every tool is callable on every turn. See the [Codex tool registry](https://github.com/openai/codex/blob/main/codex-rs/core/src/tools/spec_plan.rs).
The launcher requires
`goals`, `shell_tool`, `unified_exec`, `view_image` and `code_mode_host` enabled, disables web search, ignores exec-policy rules, and
explicitly disables these extension/tool features:

`apps`, `plugins`, `remote_plugin`, `hooks`, `multi_agent`, `multi_agent_v2`, `browser_use`, `browser_use_external`,
`browser_use_full_cdp_access`, `computer_use`, `in_app_browser`, `image_generation`, `code_mode`,
`code_mode_only`, `memories`, `workspace_dependencies`, `skill_search`, `skill_mcp_dependency_install`, `tool_suggest`,
`sleep_tool`, `shell_snapshot`.

The schema-defined `skills.bundled.enabled=false` also prevents bundled skill installation and discovery; it is set
in both the generated file and session overrides. This prevents a fresh home from gaining an unlisted bundled skill
at startup. See the [Codex configuration schema](https://github.com/openai/codex/blob/main/codex-rs/core/config.schema.json).

The effective feature listing must confirm each required state. The remaining non-tool feature allowlist is explicit
in [CodexInventory](https://github.com/Vericairn/vericairn/blob/4ac21bc/src/Vericairn.Packs.Software/CodexInventory.cs). Effective feature states and help identity
contribute to the inventory hash; the qualification's tool probe also digests the complete feature listing.
Only `auth.json` is imported into `CODEX_HOME`; the launcher generates
`config.toml`. Preflight permits only those files and empty probe scratch directories. It compares the generated
configuration exactly and refuses detected system configuration or managed preference roots. Feature probes use the
same overrides as dispatch, after preparation; the ambient user feature configuration is never the qualification.
See the [Codex CLI flags](https://learn.chatgpt.com/docs/developer-commands?surface=cli) and
[configuration reference](https://learn.chatgpt.com/docs/config-file/config-reference).

Claude Code's `--tools` selects exactly `Bash`, `Read`, `Write`, `Edit`, `Glob`, `Grep`, `TaskOutput`, `TaskStop` and
`EndConversation`; from 0.9.4 a retrieval run adds `WebFetch` and `WebSearch` (RUN-04), with the route `public-web`, while the
qualification probes keep the base selection. The inventory also identifies the built-in goal evaluator, the `vericairn` MCP server and the
`claude-code-setting-sources-none` configuration. It verifies the presence of every option it relies on: `--print`,
`--output-format`, `--verbose`, `--permission-mode`, `--mcp-config`, `--strict-mcp-config`, `--setting-sources`,
`--settings`, `--tools`, `--model`, `--effort`, and `--max-budget-usd`. All must be declarations in help, not prefixes
or mentions in prose or another option's description. No MCP health command is run: strict configuration is established from the documented flag
and the exact explicit server file, without starting its server. See the
[Claude Code CLI reference](https://code.claude.com/docs/en/cli-reference) and
[tools reference](https://code.claude.com/docs/en/tools-reference).

Both preflights inspect the workspace, nested directories, ancestors and a linked worktree's common checkout.
Claude Code refuses `.claude` settings, hooks, skills, plugins, agents, commands and other customization entries, plus
`.mcp.json`. This qualification conservatively refuses those sources even where an individual file could be excluded
by a flag. Codex refuses `.codex` project configuration and `.agents` customization sources, including separate user
`.agents` skills outside `CODEX_HOME`. Uninspected links, inaccessible discovery roots or an inspection exceeding
100,000 entries, 128 instruction files or 30 seconds also refuse. A customization directory containing only recognized
instruction files is allowed by the launcher inventory. Recognized instruction files are hashed as `configuration`
components with version `content`. Refusals name discovered configuration using logical relative locations.
From 0.9.5 the worker's separate RUN-08 audit covers `AGENTS.md`, `AGENTS.override.md`, `CLAUDE.md`,
`CLAUDE.local.md` and `GEMINI.md` and refuses links with those names. Commit each instruction file as a
regular file at an exact reviewed path. A repository review covers the bytes under those names at their
pinned commits. [Instruction review procedure](holds-reads-sends.md#review-later-commits-and-instruction-files)

The operator's `RunEnvironmentPolicy` must still exactly match the established inventory; observing it does not grant
permission to admit it. The worker records its components, canonical `inventoryHash` and harness version in the intent.
It repeats the entire preflight immediately before dispatch. Native preflight also checks that its evidence did not
change while probing. The additive `RunPreflight.LocalBindingHash` compares command arguments, the files the harness
command and Vericairn's MCP server start as, entry files, explicit MCP content and environment values locally. From 0.9.4 (FIX-161) those two files are found by the lookup every start uses, an absolute path as given or a bare name in
the absolute directories of `PATH`; from 0.9.4 (FIX-165) on Windows that is the `.exe`, else the `.com`, of an absolute path
without an extension, and for a batch program the script itself, not the `cmd.exe` it runs in. It is never copied into the intent
or any other record. Thus machine bindings
cannot silently change while the portable inventory remains the same. Any difference after intent refuses dispatch and
records an unstarted, zero-charge failure.

This is a qualification of the launcher inventory protocol using stand-in executables, not a live-agent or sign-in
qualification. The live observations below cover only the reported runs; other provider/account-dependent behavior
and remote managed policy have not been qualified.
FIX-18 covers `max` argument construction, configuration, admission and observed harness refusal with stand-ins.
The builder's first live run of `6bab07f` with Codex 0.159.0-alpha.12.1 reported the selected model at `max`
in its session, with 1 wall minute and 34,573 tokens recorded. It exited cleanly but every tool call failed
because the code-mode host was disabled; the agent recorded no attempt or result.
The builder's second live run of `80423b5`, using the same Codex version at `max`, executed its first shell command,
reported the admitted model and effort from its rollout with no discrepancy, and raised the missing-attempt signal
and ask at settlement. The command searched the workspace's parent for `AGENTS.md`; the old audit stopped this read
as a critical scope violation. FIX-18 now separates reads from changes, confines event-stream scope stops to
confidently identified changes outside the workspace, and refuses briefs with no interpretable permitted path pattern.
Changes inside the worktree are checked against the brief at settlement. The third live run of `42f989d` passed
its worktree `rg --files` search and `cat .vericairn/brief.md`, then stopped when the old audit mistook a Python
heredoc's division operator for an outside write path. FIX-18 now reserves scope stops for confidently identified
write targets and treats interpreter input as unverified code. The fourth live run of `8e272de` passed that audit,
with only `audit-unverified` for the Python heredoc, and settled observed-success with 2 wall minutes and 95,406 tokens.
It raised the missing-attempt signal correctly, but Codex refused the estate MCP calls because they required approval
under `exec`'s `never` policy. The agent changed nothing. FIX-18 now pre-approves only the estate server's tools.
The fifth live run of `531d169` recorded its cap before launch, observed the admitted model at `max`, and recorded
3 wall minutes and 205,767 tokens. The agent authored its signed attempt and result through the estate MCP server
and changed exactly the permitted `NOTES.md`, 40 bytes. This confirms estate-only pre-approval under `exec` and
the requested live worker path. Its commit failed because the linked worktree's Git directory was outside the
sandbox.

**Workspace observations for 0.7.3.** FIX-19 replaces that layout with independent workspace repositories and guarded retention of the audited
branch. The sixth live run of `eb12a8e` recorded its cap, the observed model at `max`, usage and the signed attempt
and result, and changed exactly `NOTES.md`. Its commit still failed: Codex protects `.git` even inside a writable
workspace. Round two adds only the independent workspace's `.git` as an explicit writable root, verified by the
installed schema and the local sandbox probe described above. Tests cover the exact generated permission, the
fake harness's probe and dispatch, refusal of other writable roots and shared Git administration, hostile workspace
configuration, scope violations, concurrent branch moves, recovery and both cleanup layouts. The seventh live
run of `36c90ba`, on macOS, committed exactly the permitted `NOTES.md` in its own workspace repository; settlement audited
the commit and fetched its branch into the registered clone, whose `.git` the agent could not write.
Three-platform CI on `c400386` passed on macOS and Linux. Its Windows failures exposed native-versus-Git path
comparisons, a staging ref lock beyond Git's default path limit, and read-only objects left for assembly cleanup.
Round three normalizes the comparisons, explicitly enables long paths in isolated Git commands, and uses the same
link-safe cleanup for product scratch repositories and test workspaces. Main includes subsequent Windows path
and cleanup corrections. The macOS observations listed here alone do not establish their Windows behavior.
FIX-19 ships in 0.7.3; its live committing qualification remains macOS-only.

FIX-81's live run, on macOS, used codex-cli `0.163.0-alpha.10.2`, the build the desktop app bundles, under this fix's development
build, with the probe-scratch correction below, in a private copy of the public example estate. The worker admitted it
as a shipped baseline. At `medium` effort it recorded 2 wall minutes and 242,266 tokens, authored its signed attempt and
result through the estate MCP server, committed exactly the permitted `README.md` change in its own workspace repository,
and settled observed-success; settlement fetched its branch into the registered clone. It raised `audit-unverified` and a
`burn-rate` warning for its early token rate, and no tool-inventory or execution discrepancy. Codex 0.163's read-only probes
name their empty scratch directory `tmp/arg0-<platform>` (`tmp/arg0-macos` here) instead of `tmp/arg0`, so the probe-scratch
check admits either name, still only as an empty directory without links. This observation covers macOS and that exact build;
`0.163.0` shares its reported feature inventory and was not run live.
FIX-20 in 0.7.3 adds a reported-command regression matrix for credential reads/copies/listings and their expansions,
write forms through every supported wrapper, directory changes, opaque inputs and null devices. Stand-in worker
runs check that credential and outside-write signals request containment, while null redirects and opaque warnings
settle without a scope stop. These tests run no reported credential or outside-write command and establish no new
live-harness or platform qualification. Release qualification requires three-platform checks on the exact candidate. The command audit
remains a signal over harness reports, which can arrive after execution. Operating-system isolation remains
necessary; the settlement audit observes scope after exit. FIX-20 adds no public CLI, API, SDK, record type,
signal code, package or lock-file change.
Observed-success and live qualification do not accept the agent's work.
The executable and entry-file hashes must be explicitly admitted by the operator; version output is not vendor
attestation. Environment and filesystem inspection is not an operating-system sandbox or a hard network firewall.
Programs deliberately invoked by a shell tool and changes made after the dispatch boundary remain subject to the
existing `worker-user`, workspace-audit and process-containment limitations. Cross-platform release qualification
still requires the builder's three-platform CI run. API v1 stays additive; harness qualifications add a type within
record format 2 and retained at format 3. RUN-02 and RUN-03 add no MCP tools.

The [local efficiency adapter](efficiency-adapter.md) is built and disabled by default. Selection is
refused unless the operator's `efficiency-adapter` machine setting names `local-lossless` and the launcher.
0.9.0's release security review covers it. It preserves protected
wire bytes, transforms only explicitly eligible retained context, fixes the upstream before intent and
records eligible bytes before and after. Codex's fixed sign-in route refuses the hook. RUN-01 adds
no remote launch, environment admission, observation, signing or qualification, and the local-network
profile that [Remote](remote.md) uses refuses worker launch.

### Optional efficiency adapter: not enabled until security review

The operator's independent `efficiency-adapter` worker configuration admits
`local-lossless` for explicitly named launchers. After the adapter's security review,
`worker configure --adapter local-lossless --allow-launcher codex --allow-launcher claude-code`
sets that permission. A run separately selects `--execution adapter=local-lossless`;
the default stays `disabled`. A brief or goal alone cannot grant machine admission.
`worker configure --adapter disabled` revokes admission for subsequent runs.
Configuration is read again before dispatch, and these settings cannot choose an upstream.

The worker binds a run-owned listener to 127.0.0.1. Its forwarding destination is
the launcher's existing provider base. Codex's model-provider hook requires a
provisioned API-mode login; its fixed sign-in route refuses before intent. Claude
Code receives the API-base hook only in the run's explicit settings. Listener
startup failure keeps the direct configuration, while a reduction failure sends
the original request once through the forwarding boundary. An uncertain send is
never retried by the adapter. Run exit closes the listener and removes the hook.

`executionObserved.adapter` records the adapter's state, loopback authority and
summed eligible UTF-8 bytes before and after. Worker run detail shows live local
counts and the settlement; status shows recorded measurements. Tokens remain
unknown. The adapter has no header log, payload store, telemetry, proxy discovery
or optimizer service. Explicitly eligible envelopes can reference and normalize
optional retained originals. System instructions, tool definitions, brief content,
exact material and unclassified requests pass byte for byte. The existing original
route can recover a transformed optional source from the run's verified retained
context after its working copy changes or the adapter is removed.

See [the complete representation and data-handling declaration](efficiency-adapter.md)
for supported request shapes, bounds, same-machine process access, transport failure
limits and the separate security and live-provider qualification requirements.

## Newer-release notices (0.7.3)

UPDATE-01 in 0.7.3 adds a shared machine-local check for CLI `version`, `doctor` and `status`, and Workbench.
It makes at most one unauthenticated request per 24 hours to the public latest-release endpoint, counting
failed attempts, with no identifiers or usage telemetry. It reaches only GitHub and ignores system proxies;
cookies, credentials, redirects and trace propagation are disabled. `vericairn updates configure --enabled false`
disables requests; cached knowledge remains usable offline. Notices explain the tool, archive and estate
upgrade routes and never install or upgrade anything. Estate checks use existing release records and local
cached knowledge to warn about an older pin without making a network request; canonical status stays unchanged.
See [Workbench](workbench.md#release-notices-073)
for the desktop behavior.
