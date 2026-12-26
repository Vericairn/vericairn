# The operator's guide, Vericairn 0.9.6

This guide walks the journeys an operator and the agents working for them perform with the 0.9.6 command line, Workbench and the MCP server. Commands, API operations and record bodies are generated in `cli-reference.md`, `api-reference.md` and `record-reference.md`; the format rules are in `record-format-v1.md`, `record-format-v2.md` and `record-format-v3.md`, related by `record-format.md`. Commands below assume you are inside the estate directory or pass `--estate <path>`; `--json` selects machine-readable output. With the NuGet tool, use `dotnet vc` wherever an example says `vericairn`. Sections 2 to 12 cover established journeys; sections 13 to 16 cover Workbench, MCP and documents; sections 17 to 19 cover goals, the configured worker and pairing. Sections 20 to 23 cover measured context, hand-over, communication and watching; sections 24 and 25 cover release notices and current attention. Sections 26 to 29 cover policies, readable companions, checked changes and client interruption; sections 30 and 31 cover durable operator requests and the support bundle.

0.9.6 is a patch release; it follows 0.9.5. A checked change or an operator action keeps going while it progresses and stops only at a safe
point, and a presence prompt names the device that asks (FIX-204); one command reads each pinned commit of a registered clone
once (FIX-212); and the Windows bootstrap unpacks a release without `unzip` (FIX-213).
From 0.9.5 the runtime checks what an agent run can hold, read and send before launch. It checks exact repository configuration
and instruction-file reviews, and a goal preview gives the basis for dispatch. A person can review and sign exact rendered
material, and checked outward effects can stop at intent for the operator. Remote adds paired relay connections, notifications
and reminders, approved Android presence, interventions and handoffs to Workbench. Network MCP serves signed connections and
a separate HTTPS OAuth listener, with optional forwarding through a self-run relay gateway. See [Holds, reads and sends](holds-reads-sends.md),
[Remote](remote.md), [The MCP server](mcp.md) and the compatibility notes for [0.9.5](api-compatibility-0.9.5.md) and
[0.9.6](api-compatibility-0.9.6.md).
The 0.9.6 archives are built with SDK 10.0.405 and embed the .NET and ASP.NET Core 10.0.16 runtimes from the
December 8, 2026 security release (FIX-199).

## Earlier releases

0.9.4 is the release after 0.9.3. It readies an estate for work that goes on between the commands a person runs. A
standing agent carries each occurrence its triggers make due, within its caps, and every output it raises lands as a
possibility, question or publication request that another principal disposes of; the duty carrier, researcher and bug
hunter ship as built-in standing roles (GOAL-07, GOAL-08 and PROC-08, with FIX-155). A flow's step takes its timing and a
decision among named paths (PROC-18 and PROC-19). Concurrent assignments are compared by their permitted paths, and a
concurrent-paths policy holds an unresolved overlap (CODE-73 and POLICY-08). The daemon keeps presence leases for agent
sessions, with a person's availability and quiet hours and a hand-over when a session lapses (ID-11, GOAL-11 and
DOCS-25); the dispatcher's scope and role closings are recorded and checked (ID-07 and ID-14); and a run's record shows
what it could reach, with public retrieval for research runs (CODE-82 and RUN-04). An operator action may ask one
presence check for a list of signatures it announces first (ID-15, ID-16, CODE-80 and DOCS-37), the operator answers
asks with their recommendations and signs every ready item in one reviewed act (OPS-16 and OPS-24), optional requests
become possible todos (OPS-22), an observer that stops reporting becomes attention (OPS-20), a timed stop drill measures
stopping a run (OPS-21), progress is kept at a target such as a GitHub discussion (WATCH-06), and an upgrade has a
restore point and a stated way back (FIX-145). Status and the other reads judge the estate once per command (FIX-136,
FIX-148 and FIX-152), progress counts a release's placed work (FIX-149), an acceptance of a work order's current revision
accepts its current result (FIX-141), export and restore carry the owner's agent instruction files, which the estate
check reads for hooks, automatic approvals and secret-like values (FIX-135 and FIX-139), the held guides take their
changes as fragments (OPS-17), each documentation set carries `llms.txt` and `llms-full.txt` (DOCS-38), and MCP tools
carry behavior annotations (MCP-07), with CODE-81, FIX-134, FIX-137, FIX-138, FIX-140, FIX-142 to FIX-144, FIX-146,
FIX-150, FIX-154, FIX-156, FIX-157, FIX-159, CI-08, CI-09, DOCS-35, DOCS-41, DOCS-45, DOCS-46 and DOCS-48. It runs git on
a repository it did not create without letting that repository's configuration start a program (FIX-147), gives the
secret scan of a checked push only the inputs it writes itself (FIX-160) and starts every program by its resolved
absolute path (FIX-161), as its release notes' Security section describes. Its distributables used SDK 10.0.404 and embedded the
.NET and ASP.NET Core 10.0.15 runtimes.
In 0.9.3 Vericairn corrected what the estates reported in 0.9.2 and readied the release flow for the next release.
Export and restore kept each file's executable mode (FIX-112), a timestamp in the wrong form was refused with the form
required (FIX-114), `doctor --json` returned one documented result and every command that takes `--json` wrote JSON
(FIX-119), document reviews, pins and checks said what they declare, need and found (FIX-113, FIX-120 and FIX-122), an
operation kept its intent and target in every revision (FIX-109), a goal was recorded impossible only after its
evaluator's verdict (FIX-116), and work proposed for a goal waited for its sponsor's approval (FIX-117). Every operator
action announced and counted its presence prompts (FIX-124), release steps signed only what they store (FIX-130), and
the work-order key check, key closings and admissions were judged in near-linear time (FIX-107, FIX-121 and FIX-131). A
change merged through a required merge queue with its outcome recorded (CODE-71), an operator action's push and merge
trail reached the estate (FIX-126), and a work order whose current result is accepted read as accepted (FIX-128), with
FIX-125 and FIX-127, so a release could run on its declared flow. `vericairn estate first-authority` named an estate's
first authority (CODE-72), guides covered enrollment's presence prompts and a cold recovery's inventories (DOCS-33 and
DOCS-32), an estate's root could hold its owner's agent instruction files (CODE-70), and main's push run skipped a
commit the merge queue already tested (CI-07), with FIX-118 and FIX-133. It read a key only in the form Vericairn makes
(FIX-132), as its release notes' Security section describes. Earlier published releases, and the withdrawn candidates
0.5.0, 0.5.1, 0.6.0, 0.7.0 and 0.8.1, are recorded in their own frozen sets.
## Record formats and starting workflows

0.9.6 reads record formats 1, 2 and 3 and writes the estate's own format, at most 3. An estate at format 3
upgrades from 0.8.0, 0.8.2, 0.8.3, 0.8.4, 0.9.0, 0.9.1, 0.9.2, 0.9.3, 0.9.4 or 0.9.5 without changing its format. The format-3 upgrade
from 0.7.3 preserves historical records and requires explicit adoption afterwards. Earlier features and corrections remain.

NuGet availability follows publication and a successful package workflow. The remaining limits are in
`limitations-and-platforms.md`.

For a complete starting workflow, choose [people only](people-only.md),
[people and agents](people-and-agents.md), or [agents only](agents-only.md).
Each guide covers setup, the daily loop, roles, review and acceptance, with a local worked example
and an explicit account of what stays with a person. Agents-only use today delegates ordinary work;
a person still accepts releases, publishes, spends and holds credentials. The same authority rules apply in each mode.

## 1. What you are working with

An estate is a directory of records: one JSON file per record under `records/<type>/<year-month>/<id>.json`, in canonical form, named by a time-ordered id, carrying a content hash and, when authored with an admitted device, a signature. The charter initially permits unsigned records; admission from format 2 has its own mandatory signature rules (section 3). Records are never edited or deleted; a change is a new record that supersedes the old one, and the current state is derived from the whole. `vericairn status` renders that state; `vericairn estate check` validates every record and the repository's cleanliness (no absolute machine paths, no credential-looking values, nothing where it should not be). A repository-synced estate keeps the records in git, which makes every clone a complete, verifiable replica; the runtime keeps a live store per machine beside it for speed, never committed.

FIX-13 makes generated identifiers increase within one process, including across threads and repeated
or backward clock readings. It does not order independent processes or explicitly supplied ids. Exact
hash-pinned acceptance establishes that the accepter saw the result; other judgments use recorded time
and a deterministic id tie-break. Historical record bytes remain unchanged.

FIX-12 exempts validated device `body.publicKey` and envelope `signatures[].signature` values from credential-pattern matching. The key must decode as a P-256 SubjectPublicKeyInfo key and the signature as 64 bytes in base64url encoding. Other fields, including nested fields with the same names, invalid encodings and non-record files remain scanned. This exemption does not skip cryptographic signature verification, change record bytes or suppress the machine-path scan.

The people and programs that write records are principals: the root operator (a human), builders and contributors (agents or humans), reviewers, services. A principal writes from a device whose key it holds; an admitted device signs every record it authors. Work is organized as work orders with an exit question, delegated by assignments under a brief, carried out in attempts that end in results, judged by reviews and closed by acceptances. Consequential records pin the exact hash of what they judge, so an acceptance stays attached to the revision judged. A superseded subject produces an unresolved-acceptance warning; the acceptance does not silently move to its replacement.

Three clients share one runtime. The command line is what this guide shows first; Workbench (section 13) is the desktop over the same API and the same state language, so a state reads the same on both; the MCP server (section 14) gives a coding agent the same reads and the narrow writes an agent is meant to have. The runtime, embedded in a command or serving as the daemon, is the only place authority is evaluated and the only thing that signs.

## 2. Create an estate

From 0.8.3, `estate init` uses the running build's exact source commit, as reported by
`vericairn --version`, when `--commit` is omitted. Earlier releases require `--commit`. To run the example in 0.8.2, add
`--commit e000a12ea980a4ac0c7e7a127a714f6423e27d7f` to the command below.

```sh
mkdir my-estate && cd my-estate && git init -b main
git config user.name "Your Name"
git config user.email "you@example.invalid"
vericairn estate init --name "My Venture" --slug my-venture --purpose "What this estate exists to do." \
  --operator-name "Your Name" --organization "Your Organization"
vericairn status
git add -A && git commit -m "Estate online"
```

Use `--commit <40-hex-commit>` to pin a different Vericairn source commit. A development build
without a recorded commit requires this option; omitting it refuses before any manifest or records
are written. The default comes from the build's version metadata, so the estate's Git history does
not choose the pin.

`estate init` writes two records and the manifest, which validate together: the operator principal (you), the charter (name, purpose, operator, policies: `signatures: optional` at first) and the estate manifest, which is a file of the repository rather than a record. It prints your principal id. Keep that id; every record you author names it with `--by`. The manifest pins the Vericairn source commit for the estate's bootstrap; the ordinary way to run the tool against the estate is the binary you installed with `--estate`, and the verified upgrade in section 9 can later move that source pin to a published release. `--profile local-only` keeps the records in this machine's live store instead of files; the default, `repository-synced`, is the profile the first-party estate uses. A new estate starts at record format 3, the newest format 0.9.6 writes, which the manifest's `recordFormat` states; an estate begun under an earlier release moves to it by the upgrade of section 9.

Expected observation: `status` shows the estate's name, the operator principal, no work orders yet, and `estate check` reports `2 records: 0 errors, 0 warnings`. The manifest is not a third record.

Before the first commit, a clone with signed history can report `INFO history.rolled-back` with `Unavailable: this clone has no main line`. The check needs a committed main line to compare with the machine's remembered checkpoint. Set the repository-local Git identity shown above before the first commit, using the name and address you want Git to record.

The product README's quick start shows how to install the NuGet tool, create an estate and see its status.
Its links point to the guide sections for the published release it names.

From 0.8.4, both forms of `estate init` also write `bootstrap` and `bootstrap.ps1` at the estate root.
These are the first-party copies embedded in the installed command line, whose source of truth is
`src/Vericairn.Cli/Bootstrap/` in the product repository. Both have LF line endings, and `bootstrap`
is executable on Linux and macOS, and both commands keep them LF on every checkout by adding
`bootstrap text eol=lf` and `bootstrap.ps1 text eol=lf` to `.gitattributes` when those lines are missing.
From 0.9.0 they also add `* text=auto eol=lf`, `*.json text eol=lf` and `*.md text eol=lf`, so a clone made
where Git converts line endings, Git for Windows' default, keeps every record, object and document LF and
its hashes intact, and they add `.vericairn/` to `.gitignore` for the bootstrap's local downloads. Commit
the scripts, `.gitattributes` and `.gitignore` with the estate. An estate made before 0.9.0 gets the lines
from `vericairn estate bootstrap`; renormalize it once afterwards (`git add --renormalize .`, then commit). A fresh estate or clone can run `./bootstrap estate check`
on Linux and macOS, or `./bootstrap.ps1 estate check` in Windows PowerShell 5.1 or PowerShell 7.
The scripts use the manifest's source or release pin; [Route A](install.md#1-route-a-as-part-of-an-estate-through-its-bootstrap)
describes the prerequisites and cold start.

From 0.9.6 (FIX-213), `./bootstrap estate check` also runs from Git Bash on Windows when the
estate pins a release. After verifying the archive against the manifest hash, `bootstrap` uses
`unzip` if available, then Windows' System32 `tar.exe` or Windows PowerShell's `Expand-Archive`.
When upgrading an existing estate to 0.9.6 or later, refresh its committed `bootstrap` with
`vericairn estate bootstrap --force` from the new command line and commit the refreshed script
so fresh clones get the fallback.

An existing estate obtains or refreshes the copies from an installed command line from 0.8.4 or later:

```sh
vericairn estate bootstrap
```

The command reports `written` for a new or replaced copy and `unchanged` for identical bytes, and
restores executable permission on the POSIX script. It checks both destinations before writing.
It is also the repair for a copy that `estate restore` from a release before 0.9.3 wrote, which
leaves `bootstrap` without its executable permission ([section 10](#10-export-restore-recovery-and-divergence)).
A differing copy refuses the operation; preserve any customizations, then use
`vericairn estate bootstrap --force` to replace it. A link or directory must be moved aside first,
even with `--force`. Refreshing the scripts keeps the estate's records and manifest pin in place.
Initialization also refuses an existing differing copy before creating the estate; keep a copy of
any customizations and move the file aside before retrying initialization.

Both commands name the two scripts, `.gitattributes` and, from 0.9.0, `.gitignore` in their receipt. Human output adds lines such as
`written   bootstrap`, `written   bootstrap.ps1`, `written   .gitattributes` and `written   .gitignore`; `--json` adds a `bootstrap`
array of `path` and `status` objects.

Vericairn also offers opt-in `estate init --release`. Run the published target release's own command line,
adding `--release` to the command above. It verifies the
GitHub release, tag commit, `SHA256SUMS` and the current platform archive before creating anything.
It writes three records: operator, charter and a `vericairn-release` observation. The manifest starts
in release mode and pins that observation by hash. It creates no product or product release record.
`--profile local-only` works the same way. A different repository or commit override is refused with
`--release`; omit `--release` to retain ordinary offline source initialization. `--from <download-directory>` supplies downloaded
publication evidence and archive bytes for offline verification; see [offline inputs](install.md#offline-inputs).

From 0.8.4, successful `estate init --release` also prints the observation's receipt after the operator,
estate and manifest lines:

```text
release   <observation id>  records/observation/<YYYY-MM>/<observation id>.json  sha256:<hash>
```

With `--json`, the existing `operator`, `estate` and `manifest` fields are joined by a `release` object:

```json
{
  "operator": "<operator id>",
  "estate": "<estate id>",
  "manifest": "estate/manifest.json",
  "release": {
    "path": "records/observation/<YYYY-MM>/<observation id>.json",
    "id": "<observation id>",
    "hash": "sha256:<hash>"
  },
  "bootstrap": [
    { "path": "bootstrap", "status": "written" },
    { "path": "bootstrap.ps1", "status": "written" },
    { "path": ".gitattributes", "status": "written" }
  ]
}
```

The receipt identifies the exact observation pinned by the manifest in either storage profile. Its
path is the record's portable path; with `local-only`, the record stays in the live store. Without
`--release`, both output formats include the bootstrap files and omit the release receipt.

Optional charter signatures do not waive record-specific requirements. Policy and writing changes,
duty results/reviews, strict generated declarations and the operator one-step action still require
their admitted signatures and exact authority.

## 3. Principals, devices and admission

A device is a key on one machine acting for one principal. Begin with your own: create a device for the operator principal on your machine and admit it.

```sh
vericairn devices create --principal <operator id> --name "Jason's workstation"
vericairn devices admit <device id> --by <operator id> --note "The operator's workstation."
```

That admission, signed by the device it admits, is the estate's first authority: the root operator's first device admitting itself. It is accepted once in an estate's history. At record format 2 or 3 every other admission, and every revocation, counts only when signed by an already admitted device, whatever the charter's signature policy, or when an operator's signed migration to format 2 anchored an existing unsigned admission (section 9), or, from 0.9.2, when an anchoring history checkpoint lists it ([history checkpoints](#history-checkpoints-092)). A refused admission explains which admitted device or recovery key could sign it.

From 0.9.2, every admission and revocation is judged from that first authority outward: one counts only when the device that signed it was admitted, at that time, through admissions that count in turn, only when its signature verifies, and only when its author may admit then: you, another operator, or a person you granted `administer`, read from your principal records and grants as they stood at the admission's time, as every other rule reads them, and not through a grant a closing closed before it. A person you granted `administer` must be described as a person by a principal record that is signed or that a checkpoint anchored. A record written later restores no earlier admission. The judgment is the same whatever order the records are read in and whichever was written first; of two devices admitted at the same remove from the first authority that revoke each other as of before either revocation, neither revocation counts. A revocation that would unseat what its own signature or its author's authority rests on, such as one stated as of a time before the admission of the device that signs it, counts for nothing and revokes nothing. An admission that does not count admits and revokes nothing and is reported with its finding, such as `signature.unadmitted`, `signature.invalid`, `admission.author` or `admission.unseats-support`. The root operator is read from the charter your estate's manifest names, which is the charter `estate init` wrote, and the first authority from the admission the manifest names as `firstAuthority`: the runtime writes it when your first device admits itself, and an upgrade to 0.9.2 or later writes it for an estate whose manifest names none. A second charter that supersedes nothing, or a second device admitting itself for you, takes the place of neither, whatever date it states; one that comes with history checkpoints of its own leaves the copy unsettled, with no record counting, until it is removed. When the manifest names no first authority and the estate holds more than one such self-admission, the estate check reports `manifest.first-authority`, listing each with its device, and no device's admission counts until you name yours in the manifest. From 0.9.3 you name it with `vericairn estate first-authority` rather than by editing the manifest ([the command](cli.md#vericairn-estate-first-authority-093)): without options it lists every self-admission with its evidence, the device's custody and presence, whether that device stands revoked, how many devices rest on it and how many records it signed; with `--device` or `--admission` and `--check` it shows the change to `estate/manifest.json` and a plan hash; with `--expect-plan <plan> --by <operator id>` it writes it. It names only one of your own devices whose self-admission's signature verifies under that device's key, never an agent's, another person's or a recovery device, nor a self-admission whose signature does not verify, which anyone able to add a file can write; a revoked device stays nameable, since your first device is the root revoked or not. It lists and names nothing while `estate/manifest.json` does not read cleanly. It refuses when the estate's first authority already works, named by the manifest or settled by adopted history, when the copy reads unsettled, and when history checkpoints witness a self-admission first when it is read as the first authority, since such history could have come into the copy with it: compare the copy with a head you know first (`vericairn estate check --expect <checkpoint>`). Nothing signs the manifest, so the command is yours at the runtime's machine, as the hand edit was; no device-signed request reaches it. Naming it makes your devices' admissions count again, but every other self-admission still reads `signature.self-admission`, an error, which the command lists and never removes, so `vericairn estate upgrade`, which refuses any estate with errors, proceeds only once you have also removed those records from the copy. The manifest is a plain file that nothing signs: until your estate adopts history checkpoints, someone who can edit both your records and `estate/manifest.json` in a copy can point it at another charter or first authority. Adopting checkpoints narrows that: from adoption on, a manifest naming another charter or first authority than the ones your checkpoints witnessed leaves the copy unsettled (`history.root-ambiguous`, `history.manifest-root`) instead of moving either, whether it names another charter, another first authority or both. This is one more reason to adopt checkpoints soon after upgrading to 0.9.2 or later.

From 0.9.4 (FIX-134), the first authority counts only when its own signature verifies: read as the first authority, its content
has the hash its envelope declares, and every signature on it verifies as the estate verifies every signature, under its device's
key at its stated time and by a device of its author. A self-admission whose signature names your device without verifying under
its key is one anyone able to add a file can write. When the manifest names such an admission, or it is the only one and the
manifest names none, the estate reads no first authority: `vericairn estate check` reports `manifest.first-authority` naming it
and why its signature fails, no admission counts, and nothing signed under it counts, until the manifest names a self-admission
that verifies. `vericairn estate first-authority` lists each candidate with whether its signature verifies and names the one that
does; it never names one that does not. Before 0.9.4 such an admission was read as the first authority, flagged only by its own
`signature.invalid`.

Add a principal for a builder agent (or a second human) with a record, create its device on the machine it works from, and admit it from yours:

```sh
vericairn records new principal --by <operator id> --body builder.json
vericairn devices create --principal <builder id> --name "Builder on the workstation"
vericairn devices admit <builder device id> --by <operator id> --note "Why this device may author records."
vericairn devices list
```

with `builder.json`:

```json
{"kind": "agent", "name": "Builder", "roles": ["builder"], "agent": {"vendor": "OpenAI", "product": "Codex"}}
```

`agent.product` names the harness the agent runs in, as a launcher routes to it: routing matches it to a launcher's harness name or id, ignoring case, so `Codex` or `codex` for the codex launcher and `Claude Code` or `claude-code` for claude-code. From 0.8.4, `records new principal` still records an agent whose product matches no installed launcher, and warns with the accepted values, since `goal next` would report that agent unavailable until a signed revision names one.

`devices create` generates the key, records the device signed by its own key, and proves possession of that key. Once admitted, the device can sign records that principal authors from this machine. `devices admit` records the admission; `devices revoke <device> --by --reason` ends it from now on, leaving earlier records attributable; in an estate that has adopted history checkpoints the revocation carries a closing, from which on what the device signs, other than its own revocation, counts only when the closing witnesses it or an anchor lists it, whatever date it states ([closings](#closings-and-authority-at-a-records-time-092)). `devices list` shows each device by its identity with its current name, custody, presence, admission and whether its key is held here.

From 0.9.5 (ID-17), run `vericairn devices reach <device> --since <time>` to inspect available signatures by a suspected device, including superseded records and earlier keys. The cutoff is inclusive. A record is listed unless a counting checkpoint signed by another device witnesses its exact id and hash before the cutoff. A checkpoint can witness the version in its own inventory or through checkpoints it follows by hash. Checkpoints signed by any revision of the suspected device supply no cutoff evidence.

The text and JSON reports label each row by its evidence. **Witnessed after the cutoff** (`witnessed-after-cutoff`) means the first qualifying checkpoint is dated at or after the cutoff. **Unwitnessed** (`unwitnessed`) includes a backdated record with no qualifying checkpoint, or a row drawn only from the presence ledger with no qualifying witness. **Listed on the record's own claimed time** (`claimed-time`) means the record claims a time at or after the cutoff and has no qualifying witness. **Signed after the cutoff by this machine's ledger** (`ledger-time`) means an independent checkpoint witnessed the content before the cutoff, but this machine logged the device's signing at or after it; a checkpoint pins content, not signatures. The record and checkpoint times are their authors' claims. The presence ledger gives this machine's logged signing time and the session's announced list where available. The report also shows when a record is outside the witnessed history of a signed device closing dated at or after the cutoff. Older records can arrive from another copy after a closing.

`devices revoke` reports the writing runtime process and the server that handled the write, where applicable. `devices reach` asks a serving daemon for the revocations it sees and for its observations. A live answer identifies the daemon by its current journal epoch, even when the journal has no retained event for that record. Without a daemon, the embedded runtime reads this copy and the local journal snapshot. A revocation's stated record and effective times come from its author. Observation times come from the observer's clock. Absence of an observation leaves that observer's status unknown. An authorized client can query another serving daemon through the API or SDK. See [Devices reach](cli.md#vericairn-devices-reach-095) for the JSON form.

**Custody.** A new device gets the platform default unless `--custody` names one: `cng`, the platform key store, on Windows; `secure-enclave` on a Mac with a Secure Enclave and the `vericairn-enclave` helper beside the command line, where the key is generated inside the enclave and kept as an enclave-wrapped blob that signs nothing on any other Mac; `secret-service` on Linux where a secret service runs and `secret-tool` is installed; otherwise `file`, a file in per-user state. Unix file permissions are owner-only; Windows files inherit their directory ACLs. In an estate still at record format 1 the default is the strongest custody format 1 can name, and the Secure Enclave and presence wait for the upgrade to format 2 (section 9).

In a Windows public-key OpenSSH session, `devices create --custody file` works
when the CNG user store is unavailable. See [Windows public-key OpenSSH sessions](limitations-and-platforms.md#windows-public-key-openssh-sessions).
Each custody's strength is recorded with it: a key in an owner-only file can be used by any process of the same operating-system user, a secret-service key is readable by them while the keyring is unlocked, and CNG and Secure Enclave keys cannot be exported.

From 0.9.5 (FIX-169), the `vericairn-enclave` helper and the command line come from the same release archive, and the command line
checks that before it signs. Before its first signature with a Secure Enclave key, and before it makes one, it asks the helper for its
version and the commands it serves (`vericairn-enclave version`). A helper that serves no `sign-record`, or whose version is older than
the helper version the command line was built with, is refused before anything is signed or asked of you: the refusal names the
helper's version, the command line's and the helper version it needs, says that the helper comes from the same release archive as the
command line, and ends "Nothing was signed." A helper from before 0.9.5 answers with its usage line instead of a version; one that also
lacks `sign-record` comes from a release before 0.9.4. Up to 0.9.4 a command line beside an older helper failed every Secure Enclave
signature with `the device's key store refused to sign, InvalidOperationException` and wrote nothing. On a Mac, `vericairn doctor`
prints a `helper` line after `enclave`, and `doctor --json` a `helper` probe: the helper's version beside the command line's and the
helper version it expects, flagged `mismatch` when the helper is older, newer or lacks a command. A helper that is beside the command
line but cannot be started, such as one without execute permission, is refused the same way, as one that did not answer, and
`devices create` refuses before it makes a key rather than taking another custody. To recover, put the `vericairn-enclave` from the
archive the command line came from beside it and run the command again; keys stay where they are.

From 0.9.5 (FIX-175), a present macOS helper must complete its availability check. A failure to start, an unexpected exit,
a signal or a timeout makes `devices create` refuse before making a key. Exit 3 means no Secure Enclave is available to the
process. A Mac with that result or with no helper uses file custody by default. `doctor` marks an unusable Secure Enclave
default as unavailable. The daemon refuses to start if the helper fails while it reads its held Secure Enclave identity.
It preserves the key and identity file, so paired devices keep their pin. Put the helper from this command line's release
archive beside it and retry. The refusal omits the helper's path.

**Presence.** A person's device needs its owner's presence wherever its custody enforces it, which on a desktop only Secure Enclave
custody does (Touch ID or the login password); `--presence false` declines it. Each signature with such a key is covered by a
presence check at the key's machine: up to 0.9.3 its own, one prompt for every signature; from 0.9.4 its own or a presence session's,
one check over a list of an operator action's signatures that the action announces before the check
([presence sessions](#presence-sessions-094)). An agent's or service's device signs unattended. A Windows device states presence `none`. Nothing binds a presence key to Vericairn's helper: a program running as you can use the key
itself, so refuse a dialog you did not expect. Tests without an interactive desktop do not qualify the presence prompt; consult the
estate's platform qualifications for observations on the intended machine.

A paired phone's request key has presence `none` and signs authorized requests without a prompt. From 0.9.5, the runtime
recognizes an Android presence device as `required` when it can verify the key's retained attestation and certificate status.
All iPhone and iPad presence keys are `declared`, as are earlier Android presence keys without verified attestation.
A pairing before 0.9.5 took other stated presence custody on the device's word, so devices admitted that way are also
`declared`. Those phones retain request access. See [Remote signing limits](limitations-and-platforms.md#remote-accessibility-and-signing)
for signing options.

To replace an older Android pairing, update Remote and run
`vericairn devices pair --principal <principal> --by <administrator>` on the runtime for the same principal. On the Remote
home screen, choose **Add**, enter the same address and the new code, and pair. On the runtime, use `vericairn devices list`
to confirm the new presence device is `required`, then revoke both old device ids. A phone with only a request key can
instead use **Add presence key** inside a decision with a new code. Remote builds from 0.9.0 through 0.9.4 can still pair a request key with a runtime from 0.9.5 on. See [Remote pairing and custody](remote.md#pairing-a-phone).

From 0.9.5 (FIX-182), the runtime checks verified presence on a person's decision, acceptance or reviewed act when
the charter sets `policies.presence` to `per-signature` or `per-action`, the request is authenticated by a device
signature, or the local signing device is a phone, was paired, or declares presence. A person's flow decision
recorded as a step result follows the same rule. A pause pinned to the active goal status and a reviewed run-stop
request always require verified presence.

If a presence trigger applies to an agent's decision, the person records it using their presence device. An agent
can still accept ordinary work under the estate's acceptance policy, including self-acceptance when the estate
grants `self-accept-ordinary-work`. If a person's write returns `presence-required`, review and sign with an admitted
device reported as `required`. Use a desktop presence device or pair an eligible Android phone again and confirm
its presence in the device list.

**Rename and rotate.** From record format 2 a device keeps its identity, its first record, across renames and key rotations, made on the machine that holds its key:

```sh
vericairn devices rename <device> --name "A better name"
vericairn devices rotate <device>
vericairn devices rotate <device> --custody secure-enclave
```

A rotation makes the new key beside the old one, records a revision signed by the previous key, which proves continuity, and by the new key, which proves possession, and only then lets the new key take the old one's place, so a refused rotation leaves the device as it was. Records signed before it stay valid, and the replaced key signs nothing dated after it; in an estate that has adopted history checkpoints the rotation carries a closing, from which on a record signed with the replaced key, other than the rotation, counts only when the closing witnesses it or an anchor lists it, whatever date it states ([closings](#closings-and-authority-at-a-records-time-092)). Moving a key into other custody, from a file into the Secure Enclave for example, is a rotation with `--custody`; the new key keeps the device's presence where the new custody enforces it, and `--presence` sets it. A key that may have leaked is revoked by an administrator, not only rotated.

**Emergency access.** Make the operator's recovery device on a machine that holds your admitted device:

```sh
vericairn devices recovery --principal <operator id> --name "Recovery key, kept in the safe" --output <a new file outside the estate>
```

You type a passphrase of at least twelve characters, or pass it on the first line of standard input with `--passphrase-stdin`. The key is made in memory and written once, encrypted, to the new file, with owner-only permissions on Unix (inherited directory ACLs on Windows), and no key store ever holds it; your admitted device admits the recovery device at once. In 0.9.5 the command prints only the recovery device record; `git status` shows the admission it also wrote. Move the file off the machine. When every other device of yours is lost, `vericairn devices admit <new device> --by <operator id> --note "..." --recovery <file>` admits a replacement and `vericairn devices revoke <lost device> --by <operator id> --reason "..." --recovery <file>` revokes a lost one, each opening the key in memory with its passphrase. A recovery device signs only device records, admissions and revocations, and, in an estate that has adopted history checkpoints, the closing written with a revocation it signs; each admission, revocation or closing it signs shows in `status` and `estate check` as unreviewed (`recovery.unreviewed`) until you record a review of that exact record from another device, with `independence` set to `self` since you authored it ([section 10](#10-export-restore-recovery-and-divergence) shows the command). A recovery device is never the estate's first authority. Losing every device without one leaves the estate readable and its history verifiable, but signed authoring and new admissions require an admitted signing key. An optional-signature charter can still permit unsigned records; it does not restore admission authority.

**Requiring signatures.** To make signing mandatory, revise the charter so that `policies.signatures` is `required`: author a new estate record that supersedes the current one (`records new estate --by <operator id> --supersedes <current estate record id> --body charter.json`) with the same name, slug, purpose, operator and record format and the new policy. From then on a record without a signature from an admitted device is refused, and a clone without a key is read-only. A record's date is what its author wrote, so the policy binds the records dated after the charter revision: an unsigned record dated earlier is read under the earlier policy, which from record format 2 no longer reaches admissions (above), until the estate adopts history checkpoints (below). Do this only after your own device is admitted. Once signatures are required, a later charter revision counts only when the root operator, the operator the estate's first charter names, signs it from an admitted device. Any other revision is reported as a `signature.charter` error and changes nothing, and a revision that names another operator is refused (`estate.operator`).

**What an author's id establishes.** From 0.9.2, a new record's `--by` must name a principal the estate holds when the record is written, whatever time `--at` gives the record. An id that names no record, or a record of another type such as the charter, is refused (`record.author`) on every write surface. Records already in the estate keep their reading; `estate check` and `records validate` report each unresolved author as information. Under optional signatures an unsigned record's author is still a claim: it names a known principal, and records that carry authority check that principal's roles and scopes, and only principal and authority records their authors may write give those roles and scopes: a principal never writes its own record other than the root operator, and only an operator gives the operator role, but anyone who can add records to a copy can claim any principal. Only a signature from that principal's admitted device authenticates authorship, and required signatures make it mandatory.

Rules the tool enforces here: only the root operator or a principal granted `administer` may author a principal record; a device record is signed by its own key to prove possession, and each later revision by the device in the name of its identity. An admission is authored by the operator or under `administer` authority, is signed in record format 2, and stays in force across the device's renames and rotations. A format-2 admission has no `scope` field. An agent principal that records operations and releases needs an authority with the `local-engineering` scope (section 4).

### Presence prompts, announced and counted (0.9.3)

Up to 0.9.3 a device that needs its owner's presence asks once for every record it signs. From 0.9.4 an operator action may instead
ask one check for a list of its signatures it announces first, a presence session ([presence sessions](#presence-sessions-094)), where
the release build's helper and your macOS version allow it; everything below holds for each signature that keeps its own check.
From 0.9.3 (FIX-124), an operator action, a release step or a single write that signs with such a device announces every record it will
sign before the first prompt, each with its type, the key you know it by and what signing it authorizes. At each prompt the command
line prints `Signature k of n: <what it signs>` on standard error, from 0.9.4 followed by the record's short hash, the first twelve
hexadecimal digits of its content hash; Workbench writes the same line to its status and activity log. From 0.9.4 every such line,
since its words are the runtime's, begins with `runtime:` (and Workbench shows it in a style of its own), with control characters
shown escaped and runs of spaces made one space; the command line folds a line longer than the terminal (80 columns when its output
goes to a file or a pipe) into rows that each begin with `runtime:`, so no soft wrap starts a row of the runtime's words without the
mark, and it cannot pass for a line the command line or Workbench derived itself. The system dialog's reason,
which the `vericairn-enclave` helper passes to macOS, says the same in one bounded sentence that carries no secret or machine path.
From 0.9.4 the helper reads the record before it signs it and opens the dialog's text with its own label,
`sign Vericairn record <type> <short hash>:`, before the action's sentence; a digest it cannot read as a record, such as a request's,
opens with `sign an unread Vericairn digest:`. When the action ends it says how many it signed (`runtime: Signed 4 of 4.`). A command that signs
nothing with presence prints nothing of this.

From 0.9.6 (FIX-204), the first prompt on a device names that device, as the
runtime's words, and the command says it is waiting for the person's presence
there. A prompt can be slow to appear: the command keeps waiting while the prompt
is open, up to five minutes for each signature, the device's own wait, and while
the action keeps reporting progress. It no longer stops at a fixed six minutes, as
it did at signature 10 of a long operator action. Once the action has written a
record, the command waits for its answer, up to a ceiling of two hours. Before the
action writes any record, the command stops waiting after its deadline and then
fifteen minutes in which the action reported no progress, and the action then
writes nothing. The command says so, names itself and the step it stopped in, and
says the action resumes with the same command, which is true of `operator act`,
`close`, `answer`, `record`, `finish` and `done` alike. With `--json` that result
has `status` and `problem.code` `stopped-before-writing` and `outcomeUnknown` false.

From 0.9.5 (FIX-158), a single-record write such as `records new` or `work assign` checks the body's fields, types, lengths and
record-specific rules, the subject rules the record alone decides (whether it has one, its type and its pinned hash) and its own
bytes with the estate check's content scan, before asking the signing device. Such an error is reported without a presence
prompt. After signing, the runtime checks references and rules that depend on other records or signatures against the current
estate under the write lock, before storing the record. For example, the runtime reports `product.changes` under the lock
when a product's checked-changes declaration names a service or another non-repository resource. For a batch write, the
content scan under that lock reports the findings from all its proposed records together.

The count stays true for what the action signs. When it must sign more than it announced, for example observing a pull request
again because its checks are still running, it announces the addition, with why, before the first of the added prompts. When its
path changes before the prompts it has not yet asked for, it announces the new remainder. When it stops part way, by a refusal,
a declined prompt or a failure, its last line says how many of the announced signatures it made, and a prompt that was declined
is named as not made. Standard output keeps the command's own answer, so `--json` output stays one JSON document. The runtime
that signs keeps these notices in memory for the clients on its machine (`POST /v1/presence/prompts`, local socket only); they
are never records, and a daemon of an older release shows none.

With a device that needs presence, the release and acceptance steps ask for these prompts, in this order. From 0.9.3 (FIX-130),
a release step asks only for signatures it stores, at every record format. Where a signed record precedes the effect, as the
intent precedes the dispatch, that record's signature proves the device can sign, and no trial signature is made; each piece of
release evidence is signed once, as it is written. Before the dispatch the runtime checks, without signing, that the device that
signed the intent is still the submitting principal's admitted device whose key is held on this machine. A device revoked, or
whose key is no longer held here, dispatches no build, and neither does another device of the principal that signed nothing in the
submission; the intent then stays unsettled for you to reconcile, and nothing more is asked.

| Step (release flow step) | One check per signature (up to 0.9.3, and every setting, build and macOS version without sessions) | With presence sessions (0.9.4) |
| --- | --- | --- |
| `release submit` (`submit`) | 3 in an estate that has adopted history checkpoints: the release gate's history checkpoint, the intent and the dispatch receipt. One fewer before adoption (no checkpoint). An admission that changes before dispatch replaces the receipt with the intent's cancellation, 3 in all, or records the reserved intent again first, 4 in all; when no device here may sign the cancellation, it asks for nothing more. | 1 for the list of the checkpoint and the release build's records, bound to the provider, the release's repository, the version, the product, the commit and the workflow its dispatch names. A submission whose ref is no commit, or whose workflow is outside letters, digits and `._/-` (at most 100 characters), keeps one check per signature. |
| `release observe` of a finished build (`candidate`) | 2: the operation's revision, then the candidate. The revision alone when the build failed or a candidate is already recorded. An intent without a receipt is recorded as uncertain first (1 more, 3 in all), and is announced with the rest; while the build still runs, the observation signs that alone. | 1 where it signs two or more; a single signature keeps its own check. |
| `release observe` of the publication (`publish`) | 1: the published revision. | 1, its own. |
| `release observe --cancel` | 1: the intent's cancellation. | 1, its own. |
| `release observe --withdrawal` | 1: the withdrawn draft's observed absence, recorded under its deletion intent. | 1, its own. |
| The operator's acceptance of a candidate or of finished work (`accept`, `close`) with `records new` or Workbench | 1. | 1: a single write is never a session. |
| The same acceptance with `operator record` | 22 for a new action: the record, 6 for the push (its intent, its dispatch, the 3 records of observing the pushed branch and its outcome), 3 for the opening, 3 for the first observation of the pull request's checks, and 9 for the merge (its intent, 3 for observing the pull request, its dispatch, its outcome and 3 for observing the target branch's run at the merge commit). Each further observation while the checks or that run are still running adds 3, announced before it asks. A resumed action leaves out what its records show done; finishing an earlier merged action first adds 3. | 1 in the best case, when the action finishes within the session's limit: the record by exact hash, and its branch's push, opening, observations and merge by kind. It waits up to 120 seconds by default for each of its two check phases, so on a real repository it usually renews once or twice, each renewal announced with what remains (inferred from those bounds, not measured). |
| `operator close` (`close`) | 1 per selected step's acceptance. | 1 per list of up to 16 acceptances, each list announced just before its own check; 1 per acceptance while an agent run this machine's worker started is unsettled under your user. |
| `operator act --ready` | 1 per chosen record. | 1 per list of up to 16 chosen records, the dialog naming `operator act`. |
| `operator unfinished --finish` | 3 per observation of the target branch's run. | 1 for its observations, and 1 more for each renewal beyond the repetitions its wait allows. |
| `goal activate`, `goal accept` | 1 each. | 1 each. |
| `goal step` | 2 for a person's step (the assignment and the ask) or an agent's step routed now (the assignment and the run's intent); 1 for an ask alone. | 1 for a person's step (its assignment and ask, by exact hash); 2 for an agent's step, whose run's intent the worker writes after its preflight; 1 for an ask alone. |
| `decisions new` from an ask, `docs pass assign`, `work move-plan` | 1 per record. | 1 per list of up to 16 records you judge, where the action signs two or more. |
| `changes push`, `open`, `merge`, `observe` | 6 for a push (its intent, its dispatch, the 3 records of observing the pushed branch and its outcome), 3 for an opening, 9 for a merge (its observations included), 3 for an observation. | 1 per command's list, renewed before an effect when fewer than three minutes of the session remain and the session's limit is at least three minutes; with a shorter limit the effect is dispatched under the session and its receipt signed under a renewal. |

Any other write asks once for its record, and once more for a history checkpoint or closing it carries, such as a charter
revision's, with or without sessions; the interval checkpoint is never asked of a person's device that needs presence
([history checkpoints](#history-checkpoints-092)). Until a release build's signed helper has qualified your macOS version, the
second column is what you see on every Mac.

When a prompt expires, is refused or the command times out while you enroll a device, [enrollment troubleshooting](enrollment-troubleshooting.md)
tells those endings apart from what the command prints, and reconciles from what the estate holds without replaying the
enrollment: an authenticated prompt is no receipt, and only the stored record says what happened.

From 0.9.4 (DOCS-45), when a signed command fails at once, before any dialog appears, as one run from a sandboxed agent process,
a container or a remote shell can, [a signed command that fails at once](enrollment-troubleshooting.md#a-signed-command-that-fails-at-once-094)
tells a capability unavailable to that process apart from a missing `vericairn-enclave` helper and from a refused or expired
prompt, by what the command printed, whether a dialog appeared and `vericairn doctor`'s `enclave` line run from the same context.
A working `status` or a device that reads `heldHere` does not qualify a process to sign. Keep the failed command and its output,
inspect and reconcile before anything runs again, and make any authorized retry once, from a context where `doctor` reports the
enclave available.

#### Presence sessions (0.9.4)

**The guarantee.** From 0.9.4 each signature with a presence key is covered by a presence check at its key's machine: its own, or a
presence session's whose announced list, shown before the check, names it by exact hash or by kind. Records you judge (acceptances,
reviews, decisions, asks, assignments, document revisions and reviews, work orders and work statuses, operator requests and their
closes, a withdrawn release) are named by exact hash, at most 16 to a check. Acts on the root of trust and on policy keep their own
check. Per-signature presence stays available, to the device's owner and to the estate. What was already true stays true: nothing binds
a presence key to the helper's code, so code running as you can use the key after one approval of a dialog it wrote, and refusing a
dialog you did not expect is the control against it, with sessions as without them. Binding the key to the release helper's code
identity is future work. The residual risks are listed in [limitations and platforms](limitations-and-platforms.md#key-custody-and-records).

| | Up to 0.9.3 (FIX-124 and FIX-130), and every signature that keeps its own check | With presence sessions |
| --- | --- | --- |
| Checks | One per signature; one prompt never covers two signatures | One per announced list of at most 128 signatures and 16 exact entries, for one action and at most 300 seconds, with the release helper on a qualified macOS release; one per signature where the owner or the estate asks |
| What one check allows a caller of the release helper | One signature over a digest the helper cannot read | Signatures only on records the helper reads and matches to the list |
| Whom the helper's checks bind | A caller of the release helper gets one signature per prompt | A caller of the release helper, such as a runtime with a defect or a confined compromise, signs only listed records |
| A record you judge | Signed after a prompt that names it in the runtime's words | Listed by its type and exact hash before the check, 16 at most to a check, each alone while the runtime's own unattended agent runs are under way |
| A record written later | Each signed after its own prompt, named in the runtime's words | Signed under the check when its kind, fixed fields, identity, references, status, count and time match a kind entry of the closed set |
| Acts on the root of trust and on policy | One check each | Unchanged, as is every type outside the allow-list |
| The dialog's text | The runtime's sentence | The helper's: fingerprint, action, count and limit, then the breakdown; a per-signature prompt begins with the helper's label |
| Arbitrary code running as you | It can load the key blob itself, write any dialog text and, after one approval, sign any digest without limit; the only control is refusing a dialog you did not expect | Unchanged |
| Another process during a session | Its own prompt | Its own prompt; the helper's context is not exported and is reached only through the runtime's pipes (qualified) |

**Where sessions apply.** A session opens only for a person's device whose key is in the Mac's Secure Enclave with presence required;
only for a command the command line runs on its own embedded runtime or sends to the daemon over its local socket (a request from any
other profile, a paired device or MCP never opens one); only with the release build's own helper, signed with Vericairn's Developer ID
and the hardened runtime and checked before each session, on a macOS major version that release lists as qualified; and only for the
actions `operator close`, `operator record`, `operator unfinished --finish`, `changes push`, `open`, `merge` and `observe`,
`release submit`, `release observe`, `release withdraw`, `decisions new` (a decision from an ask), `docs pass assign`,
`work move-plan` and `goal step`, when the action signs two or more records the list admits; a single signature keeps its own check.
`goal step` lists a step routed to a person: its assignment and its ask, both by exact hash, under one check; every other route keeps
one check per signature: an agent's assignment and its run's intent, which the worker writes only after its preflight; a rule's
decision, a flow-decision observation; and the single write of a sponsor's ask, an attention ask or an operator request. `goal decide`
is not an action of the list, so its records each keep their own check. The Developer ID signing is planned with `DIST-21`, and a
release lists a macOS version only once its candidate's signed helper passes the
[qualification](presence-session-qualification.md) on it. As in 0.9.4, the archives, the `dotnet-vc` tool and builds from source
lack the Developer ID team identifier in their build metadata. `vericairn doctor` calls them development builds on its `presence`
line. They keep one presence check per signature and honor `VERICAIRN_ENCLAVE_HELPER`. A build carrying the team identifier uses the
helper beside the command line and needs a qualified macOS version to open sessions. `vericairn doctor` prints a `presence` line saying whether sessions can open and, when they cannot, why.

From 0.9.4, `operator act --ready` signs its chosen records under the session action `operator act` (decision
`01M8001M0T9XRGF7SKHW3B45KF`): up to 16 records by exact hash to a check, a list for each 16. `operator answer` signs under
`decision from ask`.

**What one check covers.** Before the check the action prints its list on standard error: each record it holds now by its type and the
first twelve digits of its exact hash, each record its mechanics write later by kind (push, opening, merge, observation, release build,
release record, the release gate's checkpoint) with the branch, pull request or version it is bound to and how many, and under every
entry what that record changes. An acceptance whose basis holds a review by the same agent harness that authored the work, or such a
review itself, is flagged; a harness is read as routing reads an agent's product, so its name and its launcher's id (or the id's form of
its name) are one harness. A release build is bound to the provider, the release's repository, the version, the product, the commit it
builds and the workflow its dispatch names (its `workflow` setting, which the GitHub release provider defaults to `release.yml`), and the
helper signs no dispatch record whose workflow differs. The command line and Workbench read the list from the terms the runtime hands
the helper: they name the action as the terms name it, count the list and summarize each entry themselves, with the recorded records a
kind entry may supersede or observe, and show every word of the runtime's (its description of each entry and what it changes, its own
name for the action where that differs, a renewal's reason) on lines that begin with `runtime:`, with control characters shown escaped,
since only the terms are what the helper enforces. Row by row, a line without that mark is one the command line or Workbench derived
itself: the command line folds each line of the runtime's to the terminal's width, with the mark on every row, and a notice it cannot
check is shown whole as the runtime's, after a warning. A problem the runtime reports to a command whose action asks for presence is
shown the same way. At most 16 records you judge share one check, so `operator close` of more
steps announces a list for each 16, each just before its own check. While an agent run this machine's worker started is unsettled under
your own operating-system user, each judgment asks its own check and only the mechanics share one. Acts on the root of trust and on
policy (the charter, principals, devices, admissions, grants, policies, migrations, goals and the history checkpoints other than the
release gate's) always ask their own check, as does every type and action not on the allow-list, a single signature, a phone, and every
request from another device or over MCP.

**The check.** The next line is the command line's own, naming the action as the terms do: `Presence check for <action>: the system
dialog should show fingerprint XXXX-XXXX-XXXX, computed here from the list above and the check's nonce`. The fingerprint is computed by the command line (or Workbench,
in its status line) from the list's terms and the helper's nonce, and only for a list it received before the nonce; if the list reached
it only with the nonce or after it, it prints a warning in place of a fingerprint, and then you decline the dialog unless you asked for
exactly this action. The dialog's text is the helper's own, beginning `open Vericairn session` with the fingerprint, the action, the
count and the limit, then the breakdown. Approve it only when the fingerprints match and the list is what you asked for. Where the
command line runs the runtime in its own process, as it does when no daemon serves the estate, the list it prints is computed in the
same process, so the dialog's own text is what stands apart from it.

**Each signature.** Each signature then prints the runtime's line, `runtime: Signature k of up to n, under the session's check: <what it
signs> (<short hash>)`, and, when its short hash is an exact entry's, the command line's own line naming that entry of the list; for a
record written after the check, the short hash is an audit trail, not something to compare before approving. The end says how many
checks the action took (`runtime: Signed 22 of 22 with one presence check.`).

**The limit and renewals.** A session lasts at most 300 seconds from the check, or the shorter limit the device's owner sets, never under
60, and ends when the action ends, the screen locks, the user session switches or the Mac sleeps. Anything the list does not cover asks
again: the command line shows `<action> renews its presence session and asks once more` with the remaining list read from its new
terms and the runtime's reason on a `runtime:` line, and asks one more check; so does a session that ended that way, or reached its
limit, before the action is done, so a lock during a wait for checks asks again rather than stopping the action. Before a record that
dispatches a push, an opening, a merge or a release build, a session with fewer seconds left than the effect's two-minute bound and a
minute, three minutes, is renewed first, when a fresh session's limit is at least those three minutes; under a shorter limit, such as
the 120 seconds of `--limit 120` below, the effect is dispatched under the current session and its receipt or outcome is signed under a
renewal, as one check per signature would sign it, so no renewal repeats without progress. A renewal you do not answer within 300
seconds dispatches nothing, and the intent stays as recorded, to be observed before any retry. A declined or unanswered check signs nothing
and the action stops, as a declined prompt stops it; it never falls back to asking once per signature. One check for a whole
`operator record` is the best case; with its checks waiting their default 120 seconds per phase it usually renews once or twice.

**The stricter setting.** One check per signature stays available at two levels, and the stricter wins. The estate's charter may set
`policies.presence` to `per-signature` (record format 3; releases before 0.9.4 refuse the field, so set it once every writer has
upgraded), for every person's device in the estate; under required signatures only a charter revision the root operator signs changes
it. The device's owner may ask the same on the machine holding the key, and may shorten the session's limit:

```sh
vericairn devices presence <device> --per-signature
vericairn devices presence <device> --per-action --limit 120
vericairn devices presence <device>
```

The setting is kept owner-only in `presence.json` under the Vericairn home, never in a record; without a choice the command shows it
with the charter's. A setting that cannot be read, a Vericairn home that cannot be searched included, and a charter value that is
neither `per-signature` nor `per-action` each count as per-signature, and `devices presence` refuses to write over a settings file
that cannot be read, saying which file it is: repair it, or remove it to return every device on the machine to the default and set
each again. Neither setting is enforced by the hardware: a process of your
operating-system user can change the machine's setting. Under per-signature presence everything is as it was up to 0.9.3, with the helper's
label at each prompt.

**When the helper refuses.** If the helper refuses a record the runtime's own checks admitted, nothing is signed, the session ends, the
action stops and attention `presence.outside-list` names the record's type, key and hash: a defect or an attack, to inspect before
running the action again.

**The ledger.** `vericairn devices sessions [<device>]` lists the sessions this machine's runtime opened or tried to open for the
estate, from `presence-sessions.jsonl` beside the estate's live store: each session's action, device, terms, nonce and fingerprint,
when and why it opened and ended, the records signed under it by id and hash, and each refusal. It is owner-only machine state, a
diagnostic that a process of your operating-system user could alter; it is never a record, and no export or support bundle carries
it.

### History checkpoints (0.9.2)

A history checkpoint is a signed record listing, by path and hash, the records your estate holds and naming the checkpoints it follows ([record format 3](record-format-v3.md#history-checkpoints-092)). What a checkpoint that counts witnesses cannot be removed or altered unnoticed, and it closes the backdating route that required signatures alone leave open. Four things change once an estate holds a counting checkpoint, which is what adopting checkpoints means:

- **Backdating counts for nothing.** While the charter requires signatures, an unsigned record counts only when an anchoring checkpoint lists its exact id and hash, whatever date it states; otherwise it is `history.unanchored`, or `signature.required` when dated after the charter revision, and it grants nothing. Only you, the root operator, or a person holding `administer` anchor, never an agent, from a device whose own admission rests on signatures. The adoption checkpoint, an estate's first, is yours or an administrator's (another author's counts for nothing, `history.adoption-author`) and anchors the unsigned records already present. In an estate that has adopted under optional signatures, a charter revision to `required` by you or a person holding `administer` writes, in the same step, a checkpoint anchoring the unsigned records that count before it (0.9.2); the runtime refuses any other revision that would leave one of them counting for nothing.
- **Removing or altering a witnessed record is an error on every copy.** A witnessed record that is absent is `history.removed`, one with other bytes, or listed with two hashes, is `history.altered`, and a missing checkpoint or inventory object is `history.checkpoint-missing`. Each names the path and the witnessing checkpoint, leads `status`, and holds release submission. Restore the file from any clone or the repository's history; its bytes are verified against the listed hash. For a record that had to go, such as one carrying a leaked secret, you or a person holding `administer` acknowledge the removal with a reason in an anchoring checkpoint's `removed` list.
- **What does not count grants nothing.** A record that does not count is kept and reported, and no rule that admits, authorizes, accepts, clears or holds reads it: not a grant, a role, an acceptance, an answer, a clearance or a hold. This holds in every estate from 0.9.2, for records failing the signature policy and records whose signature does not verify.
- **Witnessed history confirms the first charter and the first authority.** After adoption, your checkpoints witness the charter and first authority your manifest names, and nothing else can take their place. `history.root-ambiguous` means this copy holds counting checkpoints, read under another charter or with another first authority, that witness that one first; `history.manifest-root` beside it means the manifest's own charter or first authority is not witnessed. No record counts until it is settled, and neither finding names an id to restore: compare the copy with a head you know (`vericairn estate check --expect <checkpoint>`), then remove the history that does not belong, or restore the manifest if it was edited.

Witnessing grants nothing, so any admitted device, an agent's included, may sign a checkpoint without anchors or removals. Checkpoints that two clones write after the same head both stay heads after git merges them, and the next checkpoint names both. `status --json` shows `history`: whether the estate has adopted checkpoints, its heads, how many records they witness, the unwitnessed tail and any standing problem, the same on every copy. A fresh machine cannot tell from the records whether the newest checkpoints were removed with the records after them, so check a new copy against a head known elsewhere, named by its id or its full `sha256:` hash: `vericairn estate check --expect <checkpoint>`, or `./bootstrap --expect <checkpoint>` ([CLI](cli.md#vericairn-estate-check---expect-092)). `estate check` also warns `history.deleted-in-git` for record files deleted in the clone's history that no checkpoint witnessed, and says when a shallow clone cannot list them.

**What a removal leaves, and what anchors decide.** A witnessed record that is removed is absent, and every rule reads the copy without it: a removed revocation leaves its device admitted on that copy, bounded only by a closing of the device or of its key ([closings](#closings-and-authority-at-a-records-time-092)). So while `history.removed` stands the runtime refuses every write that would leave it standing, and release submission waits. Acknowledging the removal settles the error and decides nothing else: it lists the witnessed version's id and hash with a reason, the estate reads on without the record, and a record under that id, written again or present with other bytes, is part of the unwitnessed tail and counts by its own rules until a checkpoint lists it. An anchor, likewise, exempts the exact bytes it lists from the signature requirement, from a closing's refusal except for a device revision, and from `history.altered` when only authors who may not anchor list other bytes for that id; every other rule still judges them, so an unsigned checkpoint, policy record or device revision, or an unsigned revision of a required charter, counts for nothing anchored or not. It authenticates nothing: the record's author is still the claim its `by` makes, checked against that principal's roles and grants as any author's is, and its date is read as any counting record's. A device revision a closing refused changes no key or name, anchored or not. The runtime refuses an anchor of bytes not present, of a signed record no closing refuses or of a device revision a closing refused, and an acknowledgement of a record present with the listed hash or of a version no head witnesses. Anchors you add by hand, and acknowledgements, go in a checkpoint of yours written with `records new history-checkpoint`, which the runtime checks as it checks every checkpoint ([record format 3](record-format-v3.md#history-checkpoints-092)).

**Acknowledging a deletion no checkpoint witnessed (0.9.5).** The root operator can acknowledge a Git deletion in a
repository-synced estate that has adopted history checkpoints. Upgrade every participating reader to 0.9.5 or later before
writing the acknowledgment. Use a complete clone whose local main line contains the deletion.

1. Run `vericairn estate check` and use the full commit and path from `history.deleted-in-git`. If the check names a merge,
   you may name the branch's deleting commit when the merge reaches it through a parent that already lacks the path and both
   commits show the same record id and content hash deleted at that path, and no commit between them adds the path back. A
   record restored after the acknowledged deletion and deleted again, in a merge or not, is a new deletion and warns.
2. Read the deleted record from a parent of the commit you chose that still held the file. Use
   `git show '<parent>:<record path>'` to save a copy outside `records/`. Read its `id` and use its verified content `hash`, the
   value computed by `vericairn records hash <file>`. The file must parse as a record and its declared hash must agree with the
   computed hash. In the new body, set `trigger` to `manual` and add a `removed` entry with the `id`, `hash`, full `commit` and
   a non-blank `reason`. Sort multiple entries by id.
3. Run `vericairn estate checkpoint --check --json` to get the current `heads`, in full, and the expected counts. Put the
   heads' `{id, hash}` pins in `previous`, sorted by id. Read the inventories of those heads and their predecessors to find
   what they still witness after acknowledged witnessed removals. For each present record the heads do not witness, write a
   line with its path relative to `records/`, a space and its content hash. Sort by record id, use UTF-8 and end each line
   with a line feed. Split at line boundaries to keep each inventory object at most 8 MiB. Store each object as
   `objects/<lowercase SHA-256 hex>` and list its `sha256:<hex>` hash in `inventory`, in line order. Use `[]` if there are no
   new records to witness.
4. Combine the records still witnessed by the previous heads with the new inventory, one `{hash, id}` pair per record. Set
   `records` to the number of pairs and `recordSetHash` to `sha256:<hex>` of the canonical UTF-8 JSON array of those pairs,
   sorted by id, with keys in `hash`, `id` order and no whitespace or final newline. The deleted record contributes no pair.
   See the [checkpoint entry format](record-format-v3.md#history-checkpoints-092).
5. Write the body with `vericairn records new history-checkpoint --by <root operator> --body <checkpoint-body.json>` and sign
   with an admitted device that requires your presence. Run `vericairn estate check` again. It reports `history.deleted-in-git`
   as acknowledged, naming the commit it found and the acknowledging checkpoint. It also names the checkpoint's commit if
   it differs. An entry without the root operator's required presence signature is reported as `history.git-removal-author`.
   Other unwitnessed deletions still warn, including a later separate deletion after restoring the same record.

**Adopting checkpoints.** A new estate adopts at birth: when your first device admits itself (`devices admit <device id> --by <operator id>`, the estate's first authority) while the estate holds nothing but what `estate init` wrote, the runtime writes the adoption checkpoint in the same step, signed by that device. It witnesses those records and anchors the ones `estate init` wrote without a signature, your principal, the charter and any release observation, and `devices admit` prints it after the admission, marked `(history checkpoint, trigger adoption)`. An estate that already holds other records adopts as your explicit step after its upgrade to 0.9.2 or later: read what adoption would witness and anchor, then sign it once.

```sh
vericairn estate checkpoint --adopt --check
vericairn estate checkpoint --adopt --expect-plan <plan> --by <operator id>
```

The check lists how many records adoption witnesses, every record present; each unsigned record it anchors, the unsigned records that count today, with its type, date, path, the commit that added it and that commit's date; the unsigned records that count for nothing today and stay so; records signed by a device revoked now; records that read otherwise when roles and grants are read at each record's own time, as records written after adoption are, each with what differs, since adoption keeps for every record it witnesses the reading it has at adoption (this list is advisory: the plan hash does not cover it, and adoption computes it again, so the list the adoption returns can differ from the check's); record files deleted in the repository's history, which no checkpoint can witness; and record files no commit holds yet. A `NOTE` points out an anchored record dated more than a day before the commit that added it, a file no commit holds, and an admission the format-2 migration already anchored, which adoption lists again. In a shallow clone, or outside a git repository, it says what it cannot list. The check ends with `plan: sha256:<hash>`, the hash of the set it would anchor: the adoption names it with `--expect-plan`, which is required when anything is anchored, and is refused when the set changed since the check, so what you sign is what you read. Adoption anchors only what counts today, so it changes no reading and admits nothing new. Only you or a person holding `administer` through a grant that rests on signatures signs it, and an agent is refused before anything is signed. While this clone's memory holds a checkpoint the copy no longer holds, both the check and the adoption are refused: the copy may have been rewritten, and adopting it would anchor what the rewrite left (below). Until it counts, `operator list` shows "Adopt history checkpoints" under what waits on you in an estate pinned to 0.9.2 or later, with these two commands. The upgrade flow's `adopt` step waits on you too, and points to that item rather than repeating them ([the upgrade flow](#the-software-release-and-upgrade-flows-092)). One adoption checkpoint anchors up to about 9,000 unsigned records within the 1 MiB record limit; the first-party estate's adoption anchors 147.

**Checkpoints the runtime writes.** Once the estate has adopted, the runtime writes a checkpoint by itself, signed by the device then writing and in the same batch as the act: at every estate upgrade (trigger `upgrade`), at every release submission, before its own admission check (trigger `release`; `release submit --check` writes none), after every charter revision (trigger `charter`), and once the unwitnessed tail holds 500 records or its oldest record is 24 hours old (trigger `interval`), on the next write this machine signs for its author. A person's device that needs presence is never asked for an interval checkpoint: the next write by an agent, a service or a person without presence carries it, so an estate of people only relies on the other triggers. A command that writes one prints it after its record, marked `(history checkpoint, trigger <trigger>)`. A checkpoint that cannot be written, for example because no admitted device of the author is held here, never blocks the act: the record is written alone and a warning says why. A release submission is the exception, since the release gate writes its checkpoint first: it is refused with `history.checkpoint`, saying why. So is an act a closing precedes (below). Triggers never acknowledge a removal, and only one anchors: the checkpoint of a charter revision that moves to required signatures, written for you or a person holding `administer`, anchors the unsigned records that count before it, so the revision changes no reading. An agent's device never anchors. `vericairn estate checkpoint --by <principal>` writes one now, with trigger `manual`, and `--check` shows what it would witness ([CLI](cli.md#vericairn-estate-checkpoint-092)). Before adoption no trigger writes one. A revocation, a key rotation and a narrowing grant revision carry their closing in the same batch ([closings](#closings-and-authority-at-a-records-time-092)).

**The history line.** `status` shows, after the pinned release, a line such as `History: adopted · head 9f86d081884c7d65 · 5,140 witnessed · tail 12 · no problems`, or `History: not adopted · no heads · 0 witnessed · tail 5,140 · no problems`, with each standing problem after it. Workbench's home and Remote's home show the same line from the same canonical status. The sixteen hexadecimal digits name the head to `estate check --expect` on a fresh machine.

**What each machine remembers.** Each machine remembers, beside the clone's live store under your Vericairn home and never in the estate, the newest checkpoint it verified and the main-line commit that held it; the main line is the local branch your origin's `HEAD` names, else `main`, else `master`. `estate check` keeps it current and warns `history.rolled-back` when the main line no longer holds that checkpoint, as after a history rewrite that removed the newest checkpoints together with the records after them; checking out another branch warns nothing, since a branch is judged through the main line. The memory moves forward only to a head that follows the checkpoint it remembers. While the main line no longer holds that checkpoint, or the copy has not adopted, no release is submitted from this clone (`history.rolled-back`), and while the copy no longer holds it, adoption and its check are refused. A passed `estate check --expect` is remembered too, by the checkpoint it named, and a checkpoint it finds that the main line holds replaces what the machine remembered: after a rewrite you intended, check against a head the main line holds. The memory is kept by the clone's directory: a clone in another directory, or another machine, remembers nothing, which is why `--expect` exists, while a fresh clone into the same directory keeps what the earlier one remembered; an unreadable memory is a warning of `estate check`. An estate that holds no checkpoint, such as the first-party estate before it adopts, reads exactly as before.

### Closings and authority at a record's time (0.9.2)

A record's date is what its author wrote, so in an estate that has adopted checkpoints a date no longer decides what a revoked device, a replaced key or a narrowed grant can still account for: the checkpoint order does ([record format 3](record-format-v3.md#closings-and-authority-at-a-records-time-092)). When you revoke a device, rotate a key or narrow a grant, the runtime first writes a closing, in the same batch as the act: a checkpoint with `trigger` `closing` and `closes` naming the device, the device revision whose key is replaced, or the grant revision being narrowed. `devices revoke`, `devices rotate` and a grant revision through `records new authority --supersedes` print it after the act, marked `(history checkpoint, trigger closing)`. The key that performs the act signs its closing. You or another operator sign a device's closing, or a person holding `administer` does, or an operator's recovery device, which signs the closing before a revocation it signs and no other checkpoint; a device signs the closing of its own key; an operator signs a grant's, and it closes the revision it names and every earlier revision of that grant. A grant revision narrows, and carries a closing, when it names another grantee, drops a scope, reserves another action, adds a condition, adds or shortens an expiry, or changes a policy scope's bounds in any way; one that only keeps or widens the grant carries none. It is compared with the revision it replaces, which its closing names: the one it supersedes, or, written on top of one that does not count, the nearest revision below it that counts. A signer's operator role or `administer` grant must stand at the closing's time and still stand: a later narrowing, or a closing before it of that grant, takes the power away, as it takes away anchoring. That is read against the closings before it in checkpoint order, never against the closing itself, and your adoption checkpoint against the closings that act. Another author's closing is `history.closing-author` and closes nothing.

In an estate that has adopted, an act is refused, and nothing is written, when its closing cannot be written, for example because no device of the act's author is held on this machine, or when the closing would close nothing, as when an agent holding `administer` revokes a device. An act signed elsewhere is refused too: a record presigned on your phone or signed by a device-signed request cannot carry a closing, so revoke, rotate or narrow on a machine that holds a device of one who may perform the act, or revoke with your recovery key. `operator record` cannot carry one either, since it carries one signed record through a checked merge: it refuses these acts and names the command that writes them ([operator actions](operator-actions.md)). An estate that has not adopted writes these acts as before, without a closing.

An act is refused as well when it states a time, as `records new --at` can, more than five minutes before the newest record its closing would witness or before the head checkpoint: its closing is dated no later than the act and would be dated before what it lists. Write it at the present time. A device revoking itself states a `revokedAt` at or after its closing, which is dated at the act's time, since from the closing on its signature counts only on its own revocation from then on; one stated earlier is refused, so revoke the device as of an earlier time from another of your devices or with your recovery key.

**A batch that stops between the closing and the act.** If storing the act fails after its closing was stored, for example because the disk refused the write, the runtime removes the closing again when it can do so cleanly, and the command fails with nothing written: run it again. When the closing cannot be removed, or a process stopped between the two writes, the closing stays and closes. The command prints it, marked `(history checkpoint, trigger closing)`, and fails with code `closing-stored`, saying that writing the act again uses the stored closing; `estate check` warns `history.closing-unfollowed`, and `status` and `estate reconcile` show the batch as a task. Run the same command again, as the same author: the act is written after the stored closing, alone, with a warning naming that closing, and no new closing, which a closed key could not sign. So an operator whose only device was rotating its key or revoking itself finishes the act by running the command again. A key rotation can be settled the other way too: revoke the device instead, as an operator or a person holding `administer`, which retires the closed key with it, as you would when the key may have leaked (below); the task and the warning end once the device is revoked. Until then the closed device or key signs nothing that counts, and nothing written meanwhile is witnessed by the closing.

- **From the closing on, only what it witnesses counts.** A record signed by the closed device or with the closed key, or written by the grantee while a closed revision of the grant was in force, counts only when the closing or a checkpoint it follows lists it, or an anchor does, whatever date it states. For a grant this covers every such record of the grantee, not only those that needed the grant. Any other is `history.after-closing`, an error that leads `status` and holds release submission, and it counts for nothing: a closed device's later admissions and revocations admit and revoke nothing, and its later device revisions change no key or name. A record a contributor wrote in its own clone before the closing and merged after it is flagged the same way; read it, and anchor it in a checkpoint of yours if it stands.
- **The closing acts by itself.** Deleting the revocation after it reopens nothing, and admitting the device again does not reopen it either: admit a new device instead. A closing that no revocation, rotation or grant revision follows still closes, and `estate check` warns `history.closing-unfollowed` until the act follows.
- **An act without a closing.** A revocation, rotation or narrowing that arrives as a file without its closing, merged from a copy that had not adopted yet or added by hand, takes effect all the same, and `estate check` warns `history.closing-missing` on it: no closing names its device, key or grant, so a record that target signs with an earlier date still counts. Write the closing with `records new history-checkpoint`, its `closes` naming the target, signed by one who may perform the act; from it on the target accounts only for what the closing witnesses. Acts your adoption checkpoint witnessed carry no warning.
- **Authority is read as it stood.** Roles and grants are read at each record's time: a later grant authorizes nothing written before it, and a later narrowing withdraws nothing already written. Records your adoption checkpoint witnessed keep the reading they had at adoption. In every read, a grant or principal revision counts for nothing when it is dated before the nearest record below it in its line that counts; a record below that does not count, unsigned or refused, is skipped, and a revision written on top of one follows the line there.
- **The strongest acts read more strictly.** Anchoring, acknowledging a removal, rooting an adoption and signing a device's or a grant's closing need the signer's operator role or `administer` grant to stand at the checkpoint's time and still stand. They read a grant or principal revision as written when you wrote it, or an operator who held the role at the revision's time and still holds it; as a removal, whatever it says, when its author had been given the operator role by then but had lost it by then or no longer holds it; and not at all when its author had never been given the role. The role is given by you or by someone given it earlier, so a circle of appointments gives nothing. A revision read as a removal reads as written, except that it gives no operator role, or no `administer` for a grant, and that on top of a revision read below it, it describes a human only where that revision does too. So one saying the person is not human takes that away, and one with no revision read below it, such as the first record of a person's line, describes a human when it says so. A revision a closing refuses is not read for anchoring, for your adoption or for the closings that follow that closing.
- **Removing a role.** From 0.9.4 (ID-14), in an estate that has adopted checkpoints, removing the operator role from a person's
  principal record writes a role closing for that person first, in the same batch: a checkpoint with trigger
  `closing` and `closes` `{"kind": "role", "id": <the person's principal revision>}`, signed by your device or another standing
  operator's, printed after the revision. Write the removal through the runtime with your device on its machine, with
  `records new principal --supersedes <revision>`, which `operator record` names when it refuses a removal; a removal signed
  elsewhere, or that comes without its closing, is refused with nothing written. From the closing on, anything the person writes
  that the closing does not witness counts for nothing, whatever date it states and whatever device signs it
  (`history.after-closing`): a decision, a grant, a revision of their own or anyone else's principal record, an admission or a
  closing, and it stays so if they are given a role back: what they write counts only once anchored. Only removing the operator
  role writes a role closing (decision 01M7JSJSHTTX86F10007GDQ238): removing any other role, such as reviewer or builder, from a
  person writes none, and that role is read at each record's time, so a person who keeps the operator role keeps writing as an
  operator. So a removal of another operator, or a narrowing of an administrator's grant, that the person writes afterwards takes
  nothing from anyone, for anchoring, adoption and every closing, the closings written before yours included. You no longer close
  and revoke the person's devices to bound what they write, though you still revoke a device that may be lost. If the person is
  to write again, anchor what they write after reading it. Only you or another standing operator signs a role closing, so a person
  holding `administer` but not the operator role never writes one; they remove another role from a person they admitted as before,
  with no closing, and the operator role, which only an operator gives, is yours to take away. An operator whose own role rests on the person's appointment cannot close that person's role with its
  removal either: you, or an operator whose role does not rest on the person, write it. Removing a role from an agent's or a
  service's record, and from yours, writes no role closing. In an estate that has not adopted nothing changes: a role has no
  closing there, so when you remove a person's operator role or `administer` grant, close and revoke their devices yourself;
  removing the operator role also ends the person's policy authority at once, for every record no checkpoint by you or a standing
  operator places before the removal, and the runtime refuses a removal that would make any record fail and names those records,
  the person's decisions and the policies they approved among them; adopt checkpoints first, then remove the role. Taking
  `administer` away is judged the same way, for the principals the person admitted.
- **What removing a role takes.** With a role closing (0.9.4), removing an operator's role takes nothing the person gave before
  it: their appointments, grants and closings that the closing witnesses keep counting for anchoring, adoption and the closings, as
  they did when the person wrote them, and so do yours and any other operator's closings when you are removed later with your own
  role closing. Without one, as in an estate that has not adopted or for a removal written without it (`history.closing-missing`),
  removing an operator's role also takes, for anchoring and closings, what that person appointed, granted and closed: their
  appointments and grants read as removals, and their closings stop acting. Those they appointed keep the operator role in ordinary
  reads, and a removal they write still counts for these acts: write their appointments again, or close their devices so that what
  they sign afterwards counts for nothing. Before you remove the role there, write again the grants and appointments that should
  stay and close again what the person closed, or have another standing operator do it; an adoption whose rooting rested on that
  person's grant must be rooted again. `estate check` warns `history.revision-author` on each grant giving `administer`, or
  principal record giving the operator role or describing a human, that these acts read as a removal because its author's role is
  removed or disputed. Two operators other than you who remove each other at the same time both lose these acts, the closing either
  writes of the other included, until you settle it: close the role of the one who should go and write the other's role again.
- **Dates a checkpoint questions.** A signed record dated more than five minutes after a checkpoint that witnesses it is the warning `history.dated-after-witness`; a record your adoption checkpoint witnesses is not questioned. In every estate, the runtime refuses `records new --at` and `work attempt --at` more than five minutes past its own clock.
- **What a date still decides.** A record's date still places it: its path month, order, release-notes windows, progress, ages and duty sequence follow it, and its signature verifies against the key and admission of its date. In an estate that has adopted, a date no longer makes an unsigned record count under required signatures and carries nothing past a closing that does not witness the record, and roles and grants are read as they stood at it, or at the adoption for a record it witnesses, bounded by grant closings; policy authority also needs the role to still stand, or a checkpoint to place the record before its removal; anchoring, acknowledging a removal, rooting an adoption and signing a device's or a grant's closing also need the role or grant to still stand, except what the person's own role closing witnesses, which keeps the role they held when writing it (0.9.4). No checkpoint questions an earlier date: a signed record in the unwitnessed tail may state a time before the newest checkpoint, and is read at that time unless a closing refuses it. `records new` refuses `--at` and an explicit id for a history checkpoint, a principal record and an authority record, which the runtime dates itself. From 0.9.4 a date carries nothing past a person's role closing either: it refuses everything the person writes that it does not
witness, whatever its date (above).

When a key may have leaked, revoke its device, which closes it, rather than rotating the key: whoever holds the old key could sign a rotation of their own, and the device follows the lowest-id rotation. A closing written on a fork, after any checkpoint back to the adoption, acts too; if one was written by mistake or by a key that should not have closed anything, remove it, and if a checkpoint witnesses it, acknowledge its removal in an anchoring checkpoint. A closing you write yourself as any checkpoint, with `records new history-checkpoint`, ahead of an act, closes too; the act still carries its own.

## 4. Authority and decisions

Decisions are the operator's words, recorded verbatim with a summary, a synthesis, the concrete effects and the work orders they affect; from record format 2 a decision also states how much rides on it and what it does not authorize:

```sh
vericairn records new decision --by <operator id> --body decision.json
```

```json
{"title": "Short title", "statement": "The operator's words, verbatim.", "summary": "What was decided, in a sentence.", "synthesis": "Context, what was decided, why, consequences and limits.", "effects": ["A concrete effect on the estate."], "affects": [], "decidedBy": "<operator id>", "decidedAt": "2026-10-15T14:00:00Z", "stake": "medium", "notAuthorized": ["Publication of anything."]}
```

`decidedAt` records when the operator already gave the answer. It must be at or before the record's own `at`; equal times are allowed. A new decision or revision dated after its record is refused with both timestamps. Existing decisions remain readable: `estate check` and `records validate` report this mismatch as a warning, with both timestamps, and it does not prevent further valid records from being written.

From 0.9.5 (FIX-186), [Remote](remote.md#decisions-and-acceptances) uses the runtime's clock for the timestamps in the
answers, acceptances and acts it signs. A phone clock that differs by up to ten minutes can still sign. On a current
connection, Remote reports a difference over ten minutes and stops before signing. A larger difference can make the TLS
credential appear too early or expired and prevent a connection. Remote estimates the difference when it can identify a
time mismatch. A refusal without usable time information can still show the usual connection or pairing message.

`stake` is `low`, `medium`, `high` or `critical`; at medium and above the recorder asks with a recommendation first and at most three questions at a time. `notAuthorized` lists what the answer does not authorize, so that no one reads more into it, and may be empty. A revision of a decision keeps its `statement` byte for byte: the operator's words are protected, a revision corrects what surrounds them, and different words are a new decision. A decision may also name the asks it `answers`, the `obligations` it leaves (each with a key, a summary, an owner and how it is resolved; a `discharge` record settles one) and the living `documents` it changes (section 16). An estate still at record format 1 refuses these fields, and its decisions need none of them.

An agent may record a decision the operator made in conversation, naming the operator in `decidedBy` and keeping the statement verbatim; the agent is then the scribe, not the decider. `vericairn decisions` lists the current decisions and `vericairn decisions <id>` shows one cleanly.

A question for a person is an `ask` record: whom it is put to, the question, the recommendation first, the consequence of leaving it unanswered, and its state (open, notified or withdrawn). A decision that names it in `answers` answers it; waiting never does. An idea worth keeping without approving it is a `possibility`, with its disposition (open, parked, adopted or declined). Both are written with `records new`; `records describe ask` and `record-reference.md` list their fields. `vericairn ask [--to <principal>]` reads the waiting asks, oldest first, delivering at most three per principal and listing the rest as queued. Reading or waiting answers none. Sections 17 and 18 cover the goal runtime and roster routing that can create these asks.

### Record an answered ask with its design changes

From 0.8.4, `decisions new` records an answer the operator has already supplied in conversation. Supply their exact words and the time they answered. The ask identifies the deciding operator; `--by` identifies the recorder. The command neither chooses an answer nor treats waiting as consent. Recording the decision makes the ask's derived state answered.

```sh
vericairn decisions new --by <recorder id> --ask <ask id> \
  --statement "Revise the guide as recommended." --answered-at <UTC answer time> \
  --base <full base commit> --document design/guide.md \
  --title "Revise the guide" --summary "Use the revised guide." \
  --synthesis "The operator accepted the proposed guide revision." \
  --effect "Revise the guide." --not-authorized "Publication."
```

Choose the local base commit before this decision's changes. The runtime inspects changes under `design/` from that commit through its estate working tree, including committed, staged, unstaged and untracked files that Git does not ignore. Repeat `--document` for every changed design file; omit it when none changed. Missing, extra or repeated paths refuse the write. Files elsewhere are outside this design document list. Deletions, unresolved conflicts, links and unavailable files refuse because each member needs readable bytes and a pin. Sparse or assume-unchanged design entries also refuse until Git can observe their edits. Staged changes remain in the list even if working bytes were restored; settle those bytes before pinning. No fetch occurs.

The decision time defaults to the answer time. Both must use UTC second precision (`YYYY-MM-DDTHH:MM:SSZ`), the answer must not precede the ask, and neither may be in the future. An explicit `--decided-at` cannot follow the answer. A withdrawn or already answered ask refuses a new decision; inspect its existing answer first. `--expected-ask` can hold the current ask revision to a hash read earlier.

Every changed document gets its next revision through the same preparation as `docs pin`, keeping its current title and using the decision summary. Existing pin rules still apply, including refusal of unchanged bytes, generated outputs and forks. The decision retains the exact ask hash and answer time, base and observed head commits, and each document pin's id and hash. The entire proposed record set is validated before any record is stored. A storage interruption can leave part of a batch: its receipts and retained journal require reconciliation before retrying. No record is removed.

Until configurable writing rules are defined, decision prose is checked case-insensitively against model identities recorded in the estate's run execution history and qualification evidence. This covers title, verbatim statement, summary, synthesis, effects and exclusions. A refusal names the field without repeating the identity. The recorder must resolve the wording with the operator when their verbatim statement is refused; the command never rewrites it.

`--stake` defaults to `low`; `--affects` names affected work orders, and both `--effect` and `--not-authorized` may repeat. Text output includes the decision and pin receipts. `--json` preserves the complete response, including refusals and any receipts requiring reconciliation. See the [CLI options and API contract](cli.md#vericairn-decisions-new).

Standing permission is an authority record based on a decision: a grantee, scopes (`local-engineering`, `repository-write`, `self-accept-ordinary-work`, `accept-work`, `administer`, or free text), the actions reserved to the operator regardless, and conditions. A builder with `self-accept-ordinary-work` may accept its own ordinary work orders; milestones and releases always need the operator. From format 2 a grant may carry an `expires` time: authority is judged at the time each record was authored, so a record authored after the grant expired cannot rely on it. For ordinary scopes the current grants are otherwise used: a later grant or removal can change their derived authority. Format-3 policy scopes use the cited grant at the action's authoring time; a future grant cannot authorize an earlier policy action. Exact signed definition approval remains separate.

From 0.9.4 (ID-07), unattended dispatch has its own principal and scope. A dispatcher is a service principal whose only role is
`service` (`{"kind": "service", "name": "Dispatcher", "roles": ["service"]}`), with its own admitted device, and it holds no other
authority. You grant it `dispatch` alone, in a signed authority record with no conditions, an `expires` no more than 30 days after
the grant, and one typed bound:

```json
{"scope": "dispatch", "goals": ["<goal id>", "..."], "maxAssignmentsPerDay": 20, "reassign": true}
```

`goals` names the goals and standing agents it carries, each by the id of its first revision; `maxAssignmentsPerDay` caps the
assignments it records in a UTC day, refused ones included; `reassign`, false when omitted, lets it reassign a step another
assignment still holds, as the carrier does after a lapse: never a step a person holds, and only to a principal the goal's roster
names for the step's role, never to the holder it replaces, to a person, or in a role the roster gives a person. Grant dispatch only
to a new service principal: a dispatch grant is refused when the principal has a history before it, a grant of any scope that its
author may write or an assignment to it by anyone else who may assign, dated before the grant, unless it renews a valid dispatch
grant. A record its author had no authority to write, such as an agent's assignment or grant to the dispatcher, is no history: it
neither voids the grant nor frees what the dispatcher dated before it. The estate check refuses a dispatch
grant of any other shape, any other grant to a dispatcher, during its grant's term or after it expires, and a dispatch grant to a
principal that holds another. A dispatcher's assignment counts only for a step of a goal a valid grant in force names at the
assignment's time, within the day's cap, in a role that is no reserved action (publisher and decider stay with people), and to a
principal the goal's roster names for the step's role, as `goal step` routes it, never the dispatcher itself or a person; otherwise
it is `assignment.dispatch` and counts for nothing. The roster, whether a principal is a person and the step's role are read as
they stood at the assignment's time. A dispatcher never works a step: an attempt, progress claim or result it writes is
`dispatch.work` and counts for nothing.

A record's stated time decides nothing in a dispatcher's favour. Once a principal holds a valid dispatch grant, it is a dispatcher
for everything it writes at any date: an assignment it dates before the grant is outside any dispatch grant in force then, and work
it dates before the grant is a dispatcher's work, so neither counts. A dispatch grant refused for an earlier history, whether that
history was there before the grant or another principal dated a grant or an assignment back before it afterwards, gives no authority
to assign and still confines what the principal writes from the grant's date on; what the principal wrote dated before it keeps its
reading, and a record it dates back into an earlier grant's term is read as any principal's record dated into an expired grant's
term. A dispatcher may take a step of a named goal with `goal step` and may record a flow's rule decision there, which the write
boundary evaluates again, except a step whose role the roster gives a person (below). Renew the grant before it expires; a
narrowing revision is written after its closing like any other.

A grant of another scope to a former dispatcher written by hand, or merged from another copy, is reported (`authority.dispatch`)
and the runtime refuses to write one, but like any grant the estate check flags, it still gives its scope in ordinary reads until it
is revoked; revoke it.

For GOAL-10's design: a dispatcher never gives a fresh step to a person, which is stricter than the designs: `goal step` routes a
person's step with an assignment to that person and an ask, and the designs bound only reassignment after a lapse ("never a
person's step"). Unattended dispatch therefore leaves every person's step to an operator or the goal's sponsor until GOAL-10's
design says whether the carrier asks persons.

### Answer open asks with their recommendations in one act (0.9.4)

From 0.9.4 (OPS-16), when your answer to the asks waiting on you is their recommendations, you give it in one act signed by
your own device instead of answering each in chat for the builder to record:

```sh
vericairn operator answer                                    # read-only: each ask and its recommendation, by hash first
vericairn operator answer --all --by <operator id>           # every ask waiting on you, each with its recommendation
vericairn operator answer --select <ask id> --select <ask id> --by <operator id> --stake medium
```

The listing shows each ask by its exact revision and hash, its recommendation and that recommendation's SHA-256 first, then the
question, what happens while it stays unanswered and its options. A selection shows the act the same way before anything is
signed. If any selected ask changed since (revised, answered, withdrawn or carried into a request), or its recommendation is not
the one shown, or, with `--all`, another ask arrived, the whole act is refused and nothing is written.

Each ask gets its own decision: the act's statement ("Take the recommendation: answered in one signed act after inspecting the
exact ask and its recommendation."), the recommendation as its summary and effect, `--stake` as its stake (default `low`), and
`decidedAt` the act's time, the same for every decision of the act. Its `act` member names the act (`id`), the exact ask revision
(`ask`, `hash`), the recommendation's SHA-256 (`recommendation`) and `count`, how many asks the act set out to answer: those it showed
and you chose before its first signature. From the command line, Workbench or the API an act stores all its decisions or none; on
Remote an act that stops part-way writes fewer than its count, never more. Only you, the
operator the asks are put to, perform the act, never an agent, and never through MCP; the records refuse a decision naming an act
that its decider did not record and sign, and one that carries anything beyond the recommendation (a guided answer, change set,
documents, obligations, policy requirements, a release review or a prompt use). Any ask can still be answered alone, in your own
words; an ask you answer in chat is still recorded by the builder.

With presence sessions on, the act lists up to 16 decisions by exact hash under one presence check (`decision from ask`), a list
for each 16; while an agent run this machine's worker started is unsettled under your user, each decision asks its own check.
From Remote, open **Answer asks with their recommendations** in Attention: the phone's presence key signs each decision, one check
each, and the act refuses before any signature if an ask changed, and stops before the next signature if one changes during it.

This action needs a presence device accepted by the runtime. For a phone whose presence device is `declared`, review
and sign on the desktop. See [Remote custody](remote.md#keys-and-custody).

### Sign every ready item in one reviewed act (0.9.4)

From 0.9.4 (OPS-24), one reviewed act signs every operator item whose command is ready and that you select, instead of one command
for each. Save the listing, read it, and act on the listing you read:

```sh
vericairn operator act --ready --by <operator id> --json > listing.json      # read-only: every ready item and what its signature records
vericairn operator act --ready --by <operator id> --from listing.json --all
vericairn operator act --ready --by <operator id> --from listing.json --all --skip <item> --dismiss "<request item>=No longer needed."
vericairn operator act --ready --by <operator id> --from listing.json --select <item>
```

Without `--from` the act shows the listing it read and asks you to type `yes` in a terminal; with no terminal it signs nothing.

The list holds the steps `operator close` lists (an acceptance of each exact result on its reviews; from 0.9.4 a step is listed only
when every current review of its result passes, so a passing self-review beside a failed independent review leaves it out, in
`operator close` too), the asks waiting on you
(each answered with its recommendation, as `operator answer` records it), a goal ready for your acceptance (relying on its current
evaluation), a release candidate, a milestone or a milestone's result whose acceptance `operator list` offers you and whose exact
revision has only passing reviews, at least one, a result completed, and the action requests put to you (a close as done). A
candidate, milestone or result with a failed review, findings, no review or a result not completed is not listed: accept it with
its own command. A run's reserved step and a publication's close are not listed either: their own commands complete them. Each item
shows its id, what its signature records, its exact subject and basis, an acceptance's reviews (who reviewed, the outcome, the
independence and the exact hash reviewed) and an ask's recommendation by hash.

Leave any item waiting (`--skip` with `--all`, or simply not selecting it), or dismiss a request with your reason (`--dismiss`); only
a request is dismissed. The act refuses whole if any chosen item changed or is no longer ready, or, with `--all`, if another item
became ready since the listing you read, both when it starts and again after signing, before anything is stored. The rest are
authored completely and signed together; nothing outside the list is signed. In Workbench and Remote an acceptance starts waiting and
is signed only when you choose it.

With presence sessions on, the act asks one presence check for a list that names each record by type and exact hash. Decision
`01M8001M0T9XRGF7SKHW3B45KF` adds `operator act` to the closed vocabulary of session actions, so the dialog reads "open Vericairn
session", the fingerprint, "operator act", the count and the limit, then the records by type ("2 acceptances; 1 release acceptance;
3 decisions; 1 operator request closing"). Refuse a dialog that names `operator act` when you did not run one. A list holds at most 16
exact entries and 128 signatures, and each record of the act is an exact entry, so an act of more than 16 records announces one list
for each 16, in the order shown, each just before its own check: 40 ready items ask three checks (16, 16 and 8). While an agent run
this machine's worker started is unsettled under your user, each record asks its own check. Workbench (Work → Operator act: ready
items) and Remote (Attention → Ready items: one reviewed act) show the same list; on Remote the phone's presence key signs each record
with its own check.

This action needs a presence device accepted by the runtime. A phone whose presence device is `declared` uses the
desktop route. See [Remote custody](remote.md#keys-and-custody).

From 0.9.5, Remote shows progress while it prepares a signed submission, waits for your presence and submits.
The progress indicator stays active through the final check. You can start another submission once Remote has the result.

## 5. The work loop: order, brief, assignment, attempt, result

A work order states intent, scope, deliverables and the one question whose honest yes closes it.

From 0.8.3, `work new` accepts these fields directly, without a JSON file. The admitted device
of the principal named by `--by` signs it, just as it signs `records new`:

```sh
vericairn work new --by <operator or builder id> --key W-1 --title "Build the widget" \
  --intent "Why this work exists." --scope "widget sources" --scope "widget tests" \
  --deliverable "widget.txt" --exit-question "Does the widget build and pass its tests?"
```

`--key`, `--title`, `--intent`, `--exit-question`, at least one `--scope` and at least one
`--deliverable` supply the required work-order fields. `--kind` defaults to `ordinary`; use
`--kind milestone` for a milestone. Repeat `--scope` and `--deliverable` to retain each item in order.
Optional `--after <work-order id>` names a predecessor's record id, and `--input <type:id>` names an
input record, for example `--input decision:<decision id>`; repeat either for multiple records.
With neither option, the order has no predecessors and an empty input list. `--after` needs record
format 2 or later, as it does in the JSON body.

The command builds a work-order body and passes it through the same writer as `records new work-order`.
Missing fields, overlong text, malformed references, unknown predecessors, duplicate keys and signing
refusals have the same messages. Success prints the record path, id and hash; `--json` prints the
receipt as `{"path":"...","id":"...","hash":"sha256:..."}`.

To supply the full record body, or with 0.8.2 or earlier, use the existing command:

```sh
vericairn records new work-order --by <operator or builder id> --body order.json
```

```json
{"key": "W-1", "kind": "ordinary", "title": "Build the widget", "intent": "Why this work exists.", "scope": ["What is in scope"], "exitQuestion": "Does the widget build and pass its tests?", "inputs": [], "deliverables": ["widget.txt"]}
```

`kind` is `ordinary` or `milestone`; a milestone's acceptance is the operator's. The work is delegated under a brief, pinned to the exact work-order revision:

```sh
vericairn work assign W-1 --contributor <builder id> --by <operator id> --brief brief.json
```

```json
{"outcome": "What exists when the work is done.", "sources": [{"type": "work-order", "id": "<order id>"}], "permittedChanges": ["widget.txt"], "prohibitedEffects": ["no publication", "no spending"], "workspace": ["a repository and branch, named without machine paths"], "limits": ["continuous integration within the included minutes"], "expectedOutputs": ["widget.txt"], "reviewCriteria": ["tests pass on three platforms"], "recovery": "What a successor does with this brief and the latest result."}
```

From 0.9.4 (CODE-73), a brief names the repository its work changes, and concurrent assignments are compared by their permitted
paths before they start. `repository` is the estate's own repository (its identity, or `estate` on the command line) or a repository
resource. A new assignment whose `permittedChanges` hold a path pattern (an entry with the `path:` prefix, or with no whitespace) and
name no repository is refused at the write boundary (`assignment.repository-required`), so name it in the brief or with
`work assign --repository <resource id or estate>`. Without either, the repository the work order's other assignments, or their
runs, name fills it when there is exactly one, and the estate's own repository fills it when the estate names no repository resource.
Two optional fields narrow a brief: `excludedChanges`, patterns in the grammar of `permittedChanges` that the work leaves out (prose
excludes nothing and is refused), and `after`, at most 20 assignment ids whose work this one waits for.

```json
{"outcome": "...", "permittedChanges": ["path:docs/**"], "excludedChanges": ["path:docs/operator-guide.md"], "after": ["<assignment id>"], "repository": "<resource id>", "...": "..."}
```

An assignment's effective paths are its patterns less its exclusions, and in the estate's own repository less `records/` and
`objects/`. It is active while it is current and its work order is neither accepted nor retired, until it is released: its current
result is abandoned; it is completed and names a `change` that is integrated; it is completed and its brief holds no path pattern,
whatever change it names; or it was completed before the overlap check, labeled. A result names its change as `change: {repository, base, head, target}`; the
assignment is released once a `change-merge` operation is observed at that head, or the head is reachable from the main line of this
machine's registered clone (origin's `HEAD`, else `main`, else `master`), which the view labels as observed here. The branch a result
names as its `target` shows nothing, and a change releases only its own assignment's work: it is in the repository the brief names,
and where the clone shows them, its base is a proper ancestor of its head and one of the paths it changed is in the assignment's
effective paths. A reachable head needs the clone to show both; a head a `change-merge` operation merged stands as the records show
it where no clone shows otherwise. A change in another repository, with the same commit as base and head, whose base is no ancestor
of its head, or that changed none of the assignment's paths keeps the assignment active, and so does a main line an agent run worked
on. A completed result whose brief holds a path pattern and that names no change keeps its assignment active until acceptance. The
write prints a warning when the records alone show the result keeps its assignment active: it names no change, or a change in another
repository, with the same commit as base and head, or for an older brief that names no repository and whose runs named none; a change
only the clone shows mismatched is shown so by `work overlap`, without a warning.

`vericairn work overlap` lists the active assignments by repository and every overlap of two of them, with their patterns,
witnesses (tracked paths at the registered clone's main line, else the shortest path either could create) and resolution;
`--brief <file>` previews a draft brief before it is recorded, once it passes the checks a recorded brief's fields pass. Resolve an overlap by sequence, recording the later assignment with
`after` naming the earlier, or by one owner, every other brief excluding the shared paths. A new attempt and a run of an assignment
wait while one it names in `after` is not released, a run works in the repository its brief names and is refused in another, and an
assignment's repository, permitted changes, exclusions and `after` change only once no run of it is in flight. Register a repository before you assign work in it,
so that the brief can name it. Narrowing needs no amendment, since it grants less. `work assign`, `work attempt`, `worker run` and `goal step` print each
overlap on standard error; `status` and `progress` show the open ones under the work.

From 0.9.4 (RUN-04), a brief can permit its runs to retrieve public sources: `"retrieval": "public"`. Nothing else permits it. Such
a run is a research run: on the `claude-code` launcher its harness gets `WebFetch` and `WebSearch`, and each result is kept as an
untrusted original in the run's own directory and recorded at settlement by address or query, time, content hash and size
(`sourcesObserved`). The `codex` launcher refuses a retrieval run. Until a launcher qualifies confined reads, a retrieval run is
refused, before anything is recorded, unless the records show the workspace's repository resource and the estate's own repository
resource public and none of the run's records, its context package or its searches names a credential reference; record a
repository resource for the estate's own repository, by its `github` location or `url` (with its `rootCommit`, if recorded,
matching), or by `rootCommit` alone for a repository with no remote, so that the check can find it. Retrieved text is outside text: read
what a run cites from its retained original, and never act on instructions it contains without an amendment.

From 0.9.4 (DOCS-46), `records describe assignment` and the record reference list each member of a brief with its kind,
whether it is required, whether an array may be empty and its limits, and [record formats](record-format.md#writing-an-assignment-brief-094)
gives a minimal complete brief for `work assign` and for `records new assignment`. There is no dry-run: a proposed record that
would leave the estate invalid is refused with every finding and nothing is written.

The contributor starts an attempt, works, and submits a result, a claim to inspect:

```sh
vericairn work attempt <assignment id> --by <builder id> --workspace "widget repository, branch work/w-1" --note "What I intend to do."
vericairn work result <attempt id> --by <builder id> --body result.json
```

```json
{"outcome": "completed", "summary": "What was done and how it was verified.", "outputs": [{"name": "widget.txt", "hash": "sha256:...", "bytes": 123, "location": "widget.txt"}], "evidence": [{"summary": "Continuous integration run 123 passed on three platforms."}], "checks": [{"name": "tests", "outcome": "passed", "summary": "42 tests."}], "limitations": ["What the result does not establish."], "unresolvedEffects": [], "nextStep": "What follows."}
```

An output's `location` is a repository-relative path. From 0.9.2 a new result whose output location carries a URL scheme, such as `https:` or `file:`, is refused (`result.output-scheme`); put the reference in `evidence`, whose `location` may be a URL, and name an output held elsewhere by its hash and bytes without a `location`.
Results already in the estate remain readable. From 0.9.5 (FIX-151), such a result reads as information when a signed checkpoint
witnessed its exact bytes no later than the first checkpoint that lists the migration that introduced signed history in 0.9.2 (an upgrade checkpoint, or the
adoption checkpoint in an estate that first adopted signed history then). The finding names the migration, that first checkpoint
and the checkpoint that witnessed the result. No claimed record time decides it, so a result written between the migration and
that first checkpoint reads the same, and the finding says so. A result without that evidence still carries the warning, and a new result
with a URL scheme in an output location is refused.

Outcomes are `completed`, `partial`, `blocked` or `abandoned`; a partial result with a next step is how an agent hands over cleanly. `vericairn work brief W-1` includes the measured mandatory originals, complete withheld list and latest result's next step. It can read verified document originals as well as records; a missing required source refuses preparation rather than silently shortening the brief. Section 20 covers context allocation and pinned retrieval. `vericairn work observe W-1` shows the assignments, attempts, results, amendments, reviews and acceptances of an order. A change of scope is an amendment (`work amend <assignment> --by --body`), which authorizes nothing until a decision admits it. An agent can also make progress claims through MCP; section 23 distinguishes those claims from observation and acceptance.

## 6. Review and acceptance

A review judges an exact revision and states its independence honestly:

```sh
vericairn records new review --by <reviewer id> --subject result:<result id>:<result hash> --body review.json
```

```json
{"independence": "self", "outcome": "pass", "summary": "What was reviewed and how, against the brief's criteria.", "findings": [{"severity": "info", "summary": "A finding.", "location": "where"}]}
```

`independence` must match the facts: `self` when the reviewer authored the subject, `independent-agent` for a different agent principal, `operator` for the operator; the tool refuses a mislabeled review. Outcomes are `pass`, `findings` or `fail`.

A result review may also list the exact records it read in `read` (`[{"type": "result", "id": "...", "hash": "sha256:..."}]`). From 0.9.2 (FIX-94), what a review needs depends only on its result. A review of a result without duties needs no `--expected` and no device, with or without `read`. Given `--expected`, the review is refused unless that is the result's current hash. A review of a result with duties is signed duty evidence, with or without `read`. It needs `--expected` with the current result hash and an admitted device of the reviewer whose key this runtime holds. A missing hash or device is refused by name, while a stale hash is a conflict. `work review` always records a signed review, so it always needs both. [Inspecting estate policies](policies.md) describes duty evidence.

After a review, `work observe` lists its outcome and hash. The assignment can
still read `awaiting review` until acceptance. Inspect the recorded review before deciding whether to
accept the result.

An acceptance closes a result or a work order, pinned to its exact hash:

```sh
vericairn records new acceptance --by <operator id> --subject work-order:<order id>:<order hash> --body accept.json
```

```json
{"statement": "I accept W-1 from the recorded evidence.", "basis": ["<review id>"], "self": false}
```

`basis` lists reviews of the same subject (a review of a result is not a basis for accepting the work order; a review of the order is); it may be empty for an operator's acceptance. `self` must be true when the accepting principal authored the subject. The operator can accept ordinary work; another principal needs `self-accept-ordinary-work` for its own ordinary work or `accept-work` for another principal's. Milestones and releases remain the operator's. The subject hash comes from the record file or from `--json` output of the command that wrote it; `vericairn records hash <file>` prints it. A refused acceptance lists every reason at once and writes nothing.

From 0.9.2, an acceptance by a principal other than the operator rests only on reviews that passed: a new one whose basis names a review with outcome `findings` or `fail` is refused (`acceptance.basis-outcome`), whatever authority scope it holds. The operator's acceptance is unchanged; it may rest on any review of the subject, or on none, on the operator's own judgment. The rule is prospective. Acceptances already in the estate keep their reading and still accept their subject; `estate check` and `records validate` report each one that names such a review as information, with the review and its outcome.

**Accepting an agent's outside-derived result (0.9.5).** A result that an agent writes through an MCP session the
runtime did not launch, or that is written during a reading run, is outside-derived
([Holds, reads and sends](holds-reads-sends.md)). Only a current rendered cut of the exact revision can be its
acceptance basis: a review rendered by this runtime, signed with verified presence and observed in its own journal.
An acceptance whose `basis` names any other review of it, such as your ordinary passing review, is refused with
`acceptance.cut-basis`. On Linux and Windows the runtime's own keys cannot make a rendered cut. Linux file and
secret-service custody and Windows CNG enforce no presence. The refusal still asks for a new presence-signed
judgment with this runtime. To close the work there, accept on your own judgment as operator with an empty basis:

```json
{"statement": "I accept W-1 on my own inspection of the exact result.", "basis": [], "self": false}
```

An agent that accepts needs `accept-work`, or `self-accept-ordinary-work` for its own ordinary work; a result
toward a milestone work order is accepted only by the operator, whatever scopes an agent holds. The work then
reads accepted. Accepting does not clear the result's outside exposure. MCP reach still withholds it, any agent run
that pins it still reads, and any checked push, merge, post or release that carries it still stops for a person.
To clear the exposure, record a rendered cut from a presence-capable device. One option is an iPhone or Android
phone paired through [Remote](remote.md), with one presence check per decision for text material the phone can
render. Repository ranges and change-set decisions need the Mac desktop. The other is `vericairn --embedded` on the
runtime's own Mac, with a Secure Enclave key and no unconfined reading run open
([section 28](#exposure-stops-and-merge-range-review)). The runtime must observe the write in its own journal: a
record signed on another machine and synced does not cut. A Windows public-key OpenSSH session cannot serve the
TLS listener that Remote needs. Use a console or Remote Desktop logon, or a Linux host for the runtime
([Windows public-key OpenSSH sessions](limitations-and-platforms.md#windows-public-key-openssh-sessions)).

### Closing finished steps (0.8.4)

The per-release closing scripts are retired. `vericairn operator close` lists every latest
completed, reviewed and unaccepted result, showing its exact hash, passing reviews and their
independence, and the work order's exit question. Run it on your own admitted operator device:

```sh
vericairn operator close
vericairn operator close --select W-1 --select W-2 --by <operator id>
vericairn operator close --all --by <operator id>
```

The selection displays its evidence before signing one acceptance per result. Each acceptance
names that exact result and all displayed passing reviews. Changed evidence or a non-operator
refuses the entire action without acceptances. Custody checks presence once per acceptance; from 0.9.3 the selection's
acceptances are announced before the first prompt, and each prompt says which of them it signs
([presence prompts](#presence-prompts-announced-and-counted-093)). From 0.9.4 `operator close`
authors every acceptance it will sign before the first, so with presence sessions on, up to 16 of them are listed by exact hash and
signed under one presence check, a list for each 16, each announced just before its own check; while an agent run this machine's worker
started is unsettled under your user, each acceptance asks its own check ([presence sessions](#presence-sessions-094)). `--all` covers every eligible step in the estate; use `--select` to close only
the steps you inspected for a release. See [Operator actions](operator-actions.md#close-finished-steps-in-one-action)
for saved listings with `--from`, API/SDK use and interrupted-storage recovery.

From 0.9.3 (FIX-128), an ordinary work order whose current result is accepted this way reads as `accepted` in status, goal
predicates, flows, required attention and Workbench, so ordinary work closed with `operator close` since 0.8.4 now reads as
accepted where it read `planned` before. An acceptance of an earlier result, or one recorded before the work order changed other
than in its placement, reads `accepted (earlier revision)`. A milestone still needs its own acceptance
([details](operator-actions.md#close-finished-steps-in-one-action)).

From 0.9.4 (FIX-141), an acceptance of a work order's current revision accepts its current result too when it was recorded after
that result and before acceptances named a result's exact hash, which the records date at the estate's first acceptance of a result
by an operator: `operator close` no longer lists such a result, `--all` never signs that work again, and status, the progress
report, goal views, Workbench's result inbox and Remote read the result as `accepted`. The acceptance must still stand, and its
author must have been able to accept that result directly. A result recorded after the acceptance still needs its own, and stays
listed; no acceptance of a work order made after the first operator acceptance of a result, a milestone's among them, accepts a
result. Work accepted that way leaves the listing; nothing is signed again. Status also reads only acceptances that stand
([details](operator-actions.md#close-finished-steps-in-one-action)).

## 7. Repositories and checks as evidence

The estate records the repositories it uses as resources, by observation, without changing them:

```sh
vericairn sources inspect <path to a git working tree>
vericairn sources adopt <path> --by <id> --name "widget" --role "the product's source" --visibility public
vericairn sources observe <path> --resource <resource id> --by <id>
```

From 0.9.4 (FIX-147), Vericairn reads a repository it did not create without letting that repository's configuration run
anything. Each git process ignores your system and global git configuration, receives an empty global configuration and hooks
directory of its own, and turns off the fsmonitor, pagers, external diff, signature display, transports, missing-object fetches
and automatic maintenance. Inspection and release admission read the working tree through a git directory Vericairn writes for
the purpose, holding the observed commit, the repository's objects and index, copies of its exclude, attribute and
sparse-checkout files and Vericairn's own configuration, so that read never opens the repository's configuration and runs no
filter driver. When git cannot read the working tree completely, the observation is refused instead of being recorded as clean.
The overrides also apply to the clones you register with `sources clone`, which release admission, policies, living documents
and the overlap check read, to a checked push's own reads of the clone, and to the clone the secret scan reads before a checked
push, whose history reads show a submodule's change as its two commit ids. What this changes for the repository's own settings
and yours is listed in the [limitations guide](limitations-and-platforms.md#reading-repositories-vericairn-did-not-create-094).

From 0.9.5 (CODE-88), source inspection, adoption, observation and clone registration use a temporary Git view that Vericairn owns. These commands report the SHA-256 of the exact configuration and the names of settings they ignored, with subsection names masked because they can contain credentials. They accept `--boundary <directory>` when Git metadata legitimately lives elsewhere under an operator-selected directory. Without that option the repository root is the boundary. A registered clone has to remain readable within its own root because later reads use that boundary. Source reads name and refuse an outside Git redirection, an unsafe index path or a working-tree entry they cannot copy as a bounded regular file.

A worker acquires the named base commit into its own repository without submodules or repository-defined programs. If it finds any Git settings outside the allow-list, including an ordinary clone's upstream settings, a human operator must sign a passing `review` of the exact repository resource revision. Run `vericairn records new review --by <operator-id> --subject resource:<resource-id>:<resource-hash> --body <review.json>` with the operator's admitted device. Set `outcome` to `pass` and include `independence`, `summary` and `findings` as for other reviews. Set `repositoryConfiguration.config` to the reported SHA-256 and, when present, `repositoryConfiguration.worktreeConfig` to the reported worktree configuration hash. An edit to either configuration file requires review of the new bytes. Ignored settings stay ignored during acquisition.

Before upgrading from an earlier release, retain any running worker's work through its existing runtime. A workspace with an alternate object store is refused for reuse or retention from 0.9.5 on because the alternate can point outside the workspace. Preserve existing commits and files and prepare a new independent workspace for a later run.

A check runs a command in a repository and records a verification of the exact commit (command, environment, exit code, duration, output as an object):

```sh
vericairn check run --resource <resource id> --by <builder id> --in <path> --summary "The test suite." -- dotnet test
vericairn check observe --resource <resource id> --repository owner/name --run <workflow run id> --by <id>
```

`check observe` records a workflow run at GitHub as automation's verification of the commit it built, through your `gh` login. Results cite verifications as evidence.

From 0.9.4 (FIX-161), git, gitleaks and gh must be in an absolute directory of `PATH` (as an installer puts them). A copy in the
current directory, an estate root or a clone is not used, and `vericairn doctor` reports git as missing when only such a copy
exists.

From 0.9.4 (FIX-165), on Windows a `check run` command, a launcher's `command` or a workspace setup command that is a batch
program (`.cmd` or `.bat`, such as the shim npm installs for a harness) runs through `cmd.exe` in the system directory
(`%SystemRoot%\System32`), never one that `ComSpec` or `PATH` names, inside the same job, and its exit code is the script's.
Each argument reaches the script as data: one holding any character but a letter, a digit or one of `# $ * + - . / : ? @ \ _`,
or ending with a backslash, is quoted, and a double quote inside it is doubled. A program the script hands its arguments on to
with `%*`, as npm's shims hand them to Node.js, reads each argument as given; the script's own `%~1` reads a double quote inside
an argument as two. What `cmd.exe` cannot read as data is refused before anything starts, with the reason: a percent sign or a
line break (or another control character) in an argument or the script's path, a double quote in the script's path, and a
command longer than 8191 characters; `worker configure --setup-command` refuses such a setup command when you configure it.
`cmd.exe` looks for what the script names bare (`node`, `git`) in `PATH` only, never in its working directory, the workspace or
the repository: every program Vericairn starts on Windows receives `NoDefaultCurrentDirectoryInExePath=1`, which keeps the
working directory out of that search. A script names a file of its working directory as `.\file`. An absolute path without an
extension, such as one ending in `\tools\harness`, starts that folder's `harness.exe`, else its `harness.com`, and nothing from
another folder; a file name holding a dot, such as `harness.v2`, has an extension and is started as named. The [software guide](software.md#coding-agents-the-worker-and-its-launchers) gives the exact command `cmd.exe`
is given.

## 8. Releases

### Release lines and channels in 0.9.0

Use `release submit --line <name> --channel <channel>` to prepare a release on a
named line. Omitted values mean `current` and `stable`. The same options apply
with `--check`; validation happens before an intent or build is dispatched. The
intent retains these values, and observation copies them into the candidate.

A product can declare `lines` as an array of `{name, channel}` objects. Each LTS
declaration also requires `endOfSupport`, an RFC 3339 timestamp. Line names match
`^[a-z0-9][a-z0-9.-]{0,39}$`. Once declared or used, a line keeps its channel;
stable and LTS lines may also carry prereleases of their next version. Nightly
lines contain only nightly releases. Versions cannot be reused in another line
of the same product, including across product revisions.

For an LTS release, also supply `--end-of-support <timestamp>`; other channels
refuse that field. It cannot precede the observed publication time. To carry a
published change across lines, supply both `--backport-of <release-id>` and
`--backport-hash <exact-hash>`. The source must be a current published release of
the same product in another line. Every channel permits this reference.

The GitHub provider uses these options for manual publication.

| Channel | Example command |
| --- | --- |
| `stable` | `gh release edit <tag> -R <repo> --draft=false --latest` |
| `lts` | `gh release edit <tag> -R <repo> --draft=false --latest=false` |
| `prerelease` | `gh release edit <tag> -R <repo> --draft=false --prerelease` |
| `nightly` | `gh release edit <tag> -R <repo> --draft=false --prerelease` |

Only stable marks GitHub latest. After accepting the exact candidate, use the
command from a fresh `vericairn release observe` before publishing on any channel.
The provider can include `--target <commit>` when publishing would otherwise tag
a branch. An older provider without channel support supplies its original stable
command and reports other channels as unsupported.

`docs notes --line <name> --from <version> --to <version> --out <set>` selects a
line's release history and shows backports into and out of that line, with both
versions and the exact source release. A backport appears in the notes window
containing its publication; earlier frozen sets remain unchanged. The selected
line and the existing exact notes window are recorded in the set's manifest.

The product may also carry `cadence: {policy: {type: "estate-policy", id, hash}, rule}`,
pinning a recurring-duty rule. See [record fields](record-format.md#release-lines-and-channels-090).

### Release cadence (0.9.0)

A cadence makes a release expected. Declare an ordinary recurring duty and pin
its exact policy revision and rule in the product's `cadence`. An interval duty
opens on its declared dates; the duty's `release` schedule form opens one occurrence
for each observed publication of its named product. The existing duty schedule,
completion evidence and explicit debt dispositions determine which occurrences
remain due. A cadence does not create an occurrence record when it is read.

`status` and `progress` show each due occurrence under **What waits on the operator**,
with its product, line, target version, due time and exact policy and occurrence.
Targets come from current release candidates and open `releasePlan` work orders;
a candidate supplies its recorded line, otherwise the line defaults to `current`.
Published versions are omitted. When no target is recorded, the view says
`target version not declared`; it never invents a version. These views use the
same recorded-time basis as other policy findings, shown in their output.

`release submit --check` and the shared submission gate show the due occurrence as
context for the requested product, line and version, evaluated at submission time.
A cadence creates no release objection, including when its policy declares a
`refuse` level. Other duties, record validation, document checks and release
objections remain in force. The exact pinned schedule is the cadence: an editorial
policy revision preserves it, while a changed schedule needs a new product pin.

Future, completed and explicitly ended occurrences add no cadence wait. Reading
or evaluating a cadence signs, records, retains and dispatches nothing. A person
still submits the release, accepts its exact candidate and performs publication
through the existing release procedure. No cadence prepares, submits, accepts or
publishes a release automatically.

### Release procedure

From 0.9.2 a release can run as a goal on the software pack's release flow, which orders the steps below and checks the traps of
earlier releases before each ([the software release and upgrade flows](#the-software-release-and-upgrade-flows-092)).

A release of a software product is recorded as intent before effect through a release provider. The 0.9.6 GitHub Releases provider (`github-releases`) uses the GitHub CLI on the runtime's machine to dispatch a GitHub Actions workflow and observe the run and draft. The GitHub CLI handles the login, and the operator publishes by hand. `vericairn release providers` lists the available providers and adapters, their settings and defaults, and the setting that names each destination.

A release goes through the provider its request names (`--provider`) or the one its product declares, and is refused when neither does. A product declares how its releases are made in the optional `release` object of its product record: the destination (the provider and the settings the product fixes, for GitHub at least `repository`), the checksum asset, and the artifacts a complete release carries, each a name with `{version}` and optionally `{platform}`, a role (distributable, bill of materials, notices, documentation or other) and its platforms. Without declared artifacts, a generic rule reads the draft: a platform identifier in an asset's name gives its platform, and a draft is complete when its checksum file names every other asset. From 0.9.4 (FIX-140) a draft is complete only when it also attaches every file its checksum file names; once its run has succeeded, a draft that leaves one out is observed as a known failure naming each missing file, no candidate is recorded, and `release submit --check` names those files until the retry gives a reconciliation. `software.md` has the record's shape. Published releases before 0.4.2 refuse a product record that declares a release profile, so an estate records one only after every clone that writes to it runs 0.4.2 or later.

```sh
vericairn release providers
vericairn release submit --check --product <product id> --version 0.9.6 --commit <exact-commit> --expected <current-product-hash> --by <builder id>
vericairn release submit --product <product id> --version 0.9.6 --commit <exact-commit> --expected <current-product-hash> --by <builder id> [--provider github-releases] [--repository owner/name] [--ref <release ref>] [--workflow release.yml] [--setting name=value]
vericairn release observe --version 0.9.6 --product <product id> --by <builder id> --qualified linux-x64 --qualified osx-arm64 --qualified win-x64 --limitation "..."
```

From 0.8.3, `release submit --check` uses the intended submission's options and reports
every admission objection with its next action. This includes document and policy holds, current authority,
signing-device availability, the exact product revision, unresolved release identities, and the size of the
basis and source objects that submission would retain. Nothing is signed, recorded, retained or dispatched;
the check needs no presence and does not recover interrupted journals. A missing signing device is an
objection to the eventual submission, not a reason to prevent inspection. Exit status is 0 for a passing
check and 2 for objections. `--json` carries each objection and next action, the checked commit and product
hash, both build identities and the measured basis size.

The gate also requires clean registered clones for every repository it reads and checks the release commit
against the destination clone's locally known default branch head (`refs/remotes/origin/HEAD`). Register
the destination repository resource and prepare or refresh its refs separately; the check never fetches or
changes a clone. The CLI sends its build identity automatically; format 3 requires the same full version
and source commit as the runtime. A passing check is an observation at that instant. Submission checks
again, so changes to records, reviews, source refs or files can produce new objections.

From 0.9.3, `release submit` and `release observe` announce every record they will sign with a device that needs presence
before the first prompt, and name each prompt "Signature k of n" with what it signs; [presence prompts](#presence-prompts-announced-and-counted-093)
lists how many each asks for.

`release submit` resolves the provider and settings from provider defaults, the product and the request,
refuses missing required settings, checks built-in conditions, living documents and applicable policies, then records intent before dispatch. It records
`dispatched`, `uncertain` or a known failure according to the observed effect. `release observe` records
run outcomes and candidates from complete drafts, then publication only after operator acceptance.
While a run or draft is pending it records no candidate; recovery of a missing receipt can still record
uncertainty. Platform qualification and artifact hashes belong to the observed release record.

From 0.9.5 (GOAL-15), the release workflow dispatch records its exposure at intent. A stopped dispatch
waits in the operator queue. Package unlisting and deprecation record their exposure before returning the
account-holder instructions. On a stop, they return the operation and hold the instructions for the operator.

FIX-15 claims `<provider>:<destination>:v<version>` under the service gate before calling the provider,
then releases the gate during provider I/O so unrelated requests can answer. A receiptless `not-started`
intent has an unknown effect and blocks another submission, including after restart or failure to store
the receipt. `release observe` records it as uncertain before querying the provider, even if observation
then waits for a run or draft. Observe and reconcile the original identity before retrying. A known
failure or cancellation needs `--reconciliation`; that retry pins its settings and records an uncertain
claim before dispatch. An active provider call cannot be canceled or reconciled until it returns.
A gh refusal before workflow-command launch is a known refusal; interruption after launch or failure to
identify the run is uncertain. These rules are not a distributed exactly-once guarantee between separate
runtime instances.

FIX-23 selects each living document's own repository commit. Documents in the release repository
use the explicitly prepared release commit at submission and the actual build commit at observation.
For another registered repository, the gate uses its HEAD, or the latest clearing review's commit
when Git proves that HEAD is its ancestor. Covered paths and cleared bytes use the same selection.
Changed bytes, covered paths, absent reviews and unreadable registered clones refuse the applicable
gate. A refuse-level document whose repository has no clone registered here also refuses, naming the repository and
`vericairn sources clone <path> --resource <id>`; only the operator's signed, expiring grant of scope
`release-document-uncompared:<declaration>@<version>` to the submitting principal excepts it, and the release evidence
names that grant. A warn-level document without a registered clone is shown as due because its comparison is unavailable. A refuse-level policy
with unavailable required source bytes still holds the release. No gate fetches or checks out sources.
Normal `docs living` uses repository HEAD, or the reviewed commit when HEAD is its ancestor;
estate files use the estate's working tree. Current estate
records supply triggers and reviews; they are not a historical estate snapshot at the release commit.

POLICY-03 combines built-in objections, living-document gates and applicable policies before a build
can start. Format 3 requires `--commit <exact-commit>`, `--expected <current-product-hash>` and an
admitted held signing device. A refusal reports all known objections and starts no provider operation.
Sources, authority, exceptions and deadlines are rechecked after preparation and before dispatch.
The retained basis is inspectable with `release basis <evidence-hash>`. A preview grants no submission
authority. An effect already dispatched remains under its original identity if later observation fails;
a client cancellation does not roll it back. See [estate policies](policies.md).

From 0.8.3 (FIX-58), `release basis <evidence-hash>` distinguishes a wrong
identifier from lost retained sources. An unknown hash or unsupported object reports
`No supported retained release basis has this hash`, followed by the requested hash. A retained
basis whose references cannot resolve reports `Retained release basis <hash> cannot resolve`
and lists every failed reference. A source finding names its repository, revision, relative path
and expected hash; a proof finding names the object hash. `release-basis.missing` means the
referenced object is absent; `release-basis.hash-mismatch` means its bytes no longer match its
hash. Record failures name the record type, id and expected hash. A record-set digest mismatch
also keeps the evidence unavailable, including when signatures changed.

Both outcomes exit 2. For a basis that cannot resolve, `--json` returns its hash, `evidence: null`
and a `release-basis-unavailable` problem with all findings; it never returns partial evidence.
The API returns this same response with HTTP 200 and the SDK preserves it. Unknown or unsupported
hashes retain HTTP 404 and SDK null. Check the identifier for the latter; for a resolution problem,
use the named references to recover the exact retained bytes. Replacing them with current source
bytes does not restore the historical basis. Reading a recovered basis grants no submission authority.

From 0.9.2 (FIX-95), a basis keeps the files of a repository read at an exact commit, such as an
evidence repository a duty result names, by path and hash alone. To read the full basis, register a local clone of every
source repository it names at an exact commit, including the product and any separate documentation or duty-evidence
repositories it read. Each clone must hold the recorded commit on the machine serving `release basis`. A source finding whose
revision is a commit means no clone registered here holds that commit at that path and hash; register one
with `vericairn sources clone <path> --resource <id>`. Submission writes only the estate's own working-tree
files beside the basis object; commit them with it. Copies of exact-commit files that 0.9.1 and earlier
wrote are no longer needed to read their bases. See [estate policies](policies.md) for the retention bound.

From 0.9.4 (FIX-163), a basis larger than the estate's 8 MiB object limit, as an estate with many thousands of records
produces, is retained in parts of exactly 8 MiB, the last no longer, named in order by a small canonical root object of
format `vericairn.split-object/1` that records the whole basis's length and SHA-256; the evidence names the root, and
`release basis <evidence-hash>` reads it exactly as a basis held in one object. A basis is at most 256 MiB, 32 parts, and
`release submit --check` refuses a longer one with `release.basis-size`. A part that is missing, of the wrong length or
changed is named as `basis-part:<n>@<hash>`. Commit the parts and the root with the basis's other objects: the estate
check reports `objects.split` for a root committed without a part it names. A basis that fits one object is retained as
that object, as before. A client before 0.9.4 reports a split basis as
`No supported retained release basis has this hash`, and its estate check passes; read the basis with 0.9.4 or later.

The repository adapter and release provider share one bounded runner: 30 seconds per adapter Git
command, two minutes per provider gh command, and
4,194,304 characters per stdout or stderr stream. The deadline includes launch, concurrent output reads
and exit. Overflow fails instead of accepting partial output. Timeout or cancellation terminates the
owned POSIX process group or Windows Job Object, including descendants holding output pipes. Cleanup
waits at most one additional second; unconfirmed exit retains native ownership for later cleanup.
On POSIX the runtime must run under an init process, not as PID 1, without ignored `SIGCHLD`,
`SA_NOCLDWAIT` or a separate child reaper. Unsupported hosts refuse before launch. Process-group escape
and the existing containment limits still apply.

Before publishing, the operator accepts the exact candidate and observes its draft again.

```sh
vericairn records new acceptance --by <operator-id> --subject release:<candidate-id>:<candidate-hash> --body accept-release.json
vericairn release observe --version <version> --product <product-id> --by <operator-id>
```

From 0.9.7, the runtime repeats the original draft proof and checks the tag, commit, artifact names, hashes, and sizes
against the candidate. It gives no publish command if the draft is missing, differs, or cannot be proven. For GitHub,
the checksum manifest must list exactly the recorded artifacts. A manifest with the same valid lines in a different
order still matches. If the draft names a branch and the tag does not exist, the command sets the accepted commit as
the target.

Run the command returned by that observation by hand. The draft can change after the comparison, so observe again
immediately before running the command. If you can restore the accepted draft at its recorded destination, observe
it again. For another build, use the corrective release procedure for a new version.

After publishing, observe again to record the publication.

```sh
vericairn release observe --version <version> --product <product-id> --by <operator-id>
vericairn release list
```

The published revision is refused without the operator's acceptance of the candidate it supersedes. An uncertain identity first needs observation and reconciliation; a retry is available after known failure or cancellation with `--reconciliation`. `--cancel` records reconciliation that an intent was never dispatched or an uncertain effect did not occur; an active provider call refuses cancellation. The runtime does all of this behind `POST /v1/releases/submit` and `observe`, so the command line and Workbench's release workspace (section 13) do the same thing and refuse the same things.

For Vericairn itself, publishing the GitHub release triggers the separate NuGet Trusted Publishing workflow, including for a published prerelease. From 0.9.4 (CI-08) its publication job, and the MCP Registry workflow's, waits in the protected GitHub environment `release` until you approve it: open each run from the repository's Actions page and choose Review deployments, then Approve and deploy. You create that environment once in the repository's settings with yourself as its required reviewer, and bind nuget.org's Trusted Publishing policy for `nuget.yml` to it. An approval lets that one run push the published release's verified packages, or list its `dotnet-vc` manifest; it covers no other run or release and records nothing in the estate. Rejecting it, or letting it expire, publishes nothing. It retrieves exactly the package assets the operator publishes, verifies them against that release's own `SHA256SUMS`, and uploads without rebuilding, using short-lived credentials. It does not compare with the estate's accepted candidate or require its acceptance record. Publish the exact accepted draft to preserve that binding. The packages are `dotnet-vc`, the `Vericairn` SDK front door and the `Vericairn.*` libraries. A retry uses `--skip-duplicate`; it cannot replace a package version already present or verify that existing copy's bytes. `install.md` covers both package and archive installation. FIX-13 checks every workflow's action references
against the repository's full-SHA allow-list. The NuGet pull-request job builds and verifies packages and
symbols with the publication verifier, without a login, token permission or upload. This does not verify
the organization's live Actions settings or bind the published draft to estate acceptance.

### Security reports hold releases (0.9.2)

From 0.9.2 (OPS-11), the security advisories filed against a product's repositories reach you as required attention within minutes, and a security report you have not triaged holds every release. GitHub raises no issue, discussion or notification for a draft advisory or a private vulnerability report, so Vericairn reads them itself.

**What holds.** An advisory in state `triage` (a private vulnerability report) or `draft`, or in a state this release does not know, is a report: it holds every release until your triage names its current revision. A `closed` or `withdrawn` advisory holds until a triage of yours names it at any revision, so a report that anyone with administrator access closed cannot slip past you unseen. A `published` advisory is your own disclosure: it holds nothing and needs no triage.

**Turning it on.** As the operator, record a product revision that declares the repositories to read, at most eight `repository` resources located on GitHub:

```json
"securityReports": {"provider": "github-security-advisories", "repositories": ["<repository resource id>"]}
```

GitHub keeps repository advisories only for public repositories and answers a private one's listing with "not found", which the reader refuses, so declare the public repositories where reports are filed. Once it is declared, triage each report already waiting: those in `triage` or `draft` state, and each closed or withdrawn one you have not triaged before. Published advisories need nothing. Write the whole current product body with the declaration added to a file, then run `vericairn records new product --by <operator> --body <file> --supersedes <current product id>`. Only you declare, change or remove it; a revision by anyone else that touches it is refused (`product.security-reports-author`). From the declaration on, only you change the kind or location of a repository resource it names (`resource.security-reports-author`); a change made earlier under its author's authority keeps its reading. A resource it names that is no longer a repository on GitHub holds every release until the declaration names a repository again. While any product declares it, every release of the estate waits for it.

**How they are read.** The `github-security-advisories` reader runs `gh api` with your own `gh` login, read-only. It lists every advisory of each declared repository in every state, page by page, at most 30 pages of 100. It posts nothing, and Vericairn never reads, stores or logs your token. GitHub shows drafts and private reports only to a repository's administrators, through a token that carries the `repo` or `repository_advisories:read` scope. So the reader refuses, rather than report as complete, a login that is not an administrator, a token without either scope, and a token whose scopes it cannot confirm, such as a fine-grained or app token, including one in `GH_TOKEN` or `GITHUB_TOKEN`. `gh auth login` gives a token with `repo`. A read starts only while GitHub's core allowance keeps at least a fifth of its limit, and at least 100 requests, for your own use, and stops before a further page once a page leaves no more than that; each read costs one request for the repository and one per page. The daemon reads 30 seconds after it starts and then every 5 minutes, and `vericairn security-reports poll --by <operator>` reads now. Without a running daemon, the next poll or release check reads them.

**What is kept.** Each advisory is kept as its identifier, repository, state, severity and a hash of GitHub's response for it, in this machine's live store under your own Vericairn home. Its summary, description, reporter and credits never reach a record, a log or any surface.

**Attention.** Each advisory that holds is an `incident` in your attention, in human `vericairn status`, Workbench and Remote, naming its identifier, state and severity, until your triage settles it. Each new or changed advisory that holds nothing is `information` there for a week, naming the same, and asks nothing of you. A declared repository that cannot be read completely, or has had no complete read for 15 minutes, is a `failed check` that says why. Only the operator sees any of them, and through the event stream they reach only you, their subjects named by an opaque key. To any other principal they do not exist, and `security-reports poll` refuses them alike.

**The hold.** `release submit` and `release submit --check` read the declared repositories again, unless a complete read is less than a minute old; a check keeps what it read in memory and leaves this machine's observations as they were. They refuse while any advisory holds (`release.security-report`, naming it with the exact triage command) or any declared repository cannot be read completely (`release.security-reports-unavailable`). A missing or logged-out `gh`, a login that is not an administrator, a token whose scopes do not show drafts, a network failure, a rate-limit stop and a listing larger than one read follows each refuse, with the reason. A principal other than the operator gets one objection, `release.security-reports`, which names and counts nothing; the MCP server's `release_submit_check` speaks for the principal its connection acts as, and for any connection that does not act as the operator it reads nothing and answers with that one objection. There is no override: to release without the reader, record a product revision without the declaration, which is your recorded act, and declare it again afterwards.

**Triage.** Review the report on GitHub, then record your triage of the exact revision that the attention notice or `poll` shows:

```sh
vericairn security-reports poll --by <operator>
vericairn security-reports triage <GHSA identifier> --repository <owner/name> --expected <content hash> --disposition security --by <operator>
```

The disposition is `security` (a vulnerability to fix), `duplicate`, or `no-action`, which needs `--reason`. The triage is an `observation` of kind `security-triage` that pins the repository resource and names the advisory only by identifier, repository and content hash, with the disposition and your reason. Write the reason in your own words, never the report's text. Any later change to a report in `triage` or `draft` state, such as a new severity or edited text, is a new revision that needs triage again. Publishing it ends the hold without another triage, and so does closing or withdrawing a report you have triaged. You may also triage a published advisory, which clears its information notice, but it is never required. Only the operator triages a security report, since no security role exists yet.

**Limits.** Observations belong to the machine that read them, and another machine reads for itself before it releases. A triage record names the advisory's identifier, so in an estate whose records are public it shows that a report existed and when it was triaged: declare security reports only where the estate's records are private. The estate's GitHub App replaces this reader in a later release.

### Observers that stop reporting (0.9.4)

A quiet system does not prove that a check succeeded. From 0.9.4 (OPS-20), you declare each automated observer on the machine
its reports reach, with the interval it reports at and the grace its silence is allowed, and each of its runs reports what it
saw. CI on the main line, a scheduled workflow, the intake watcher and the status refresher are the first ones to declare:

```sh
vericairn observers declare ci-main --kind ci --interval PT1H --grace PT15M --by <operator>
vericairn observers declare nightly --kind scheduled-workflow --interval P1D --grace PT6H --by <operator>
vericairn observers declare intake --kind intake --interval PT5M --grace PT10M --by <operator>
vericairn observers declare status --kind status-refresh --interval PT1H --by <operator>
```

Each observer, or the script that watches it, ends each run with `vericairn observers report <name> --outcome passed|failed
--by <principal>`, or with `--outcome not-observing --reason quota-exhausted|schedule-disabled|unavailable` when it could not
observe. Silence past the interval plus the grace, a failed report and a report that it could not observe are each a failed check
in your attention; not observing is never a pass, and only a recent passing report clears it. `vericairn status` ends with
`Observers (this machine):`, each observer's state and latest report. Withdraw an observer you retired with
`vericairn observers withdraw <name> --reason <why> --by <operator>`, or its silence stays attention. Declarations and reports are
this machine's, beside the clone's live store; another machine sees none of them, and nothing is recorded. See
[automated observers](observers.md).

### Withdrawal and moving planned work (0.8.3)

Withdraw a candidate at the exact revision you inspected:

```sh
vericairn release withdraw <candidate-id> --expected <candidate-hash> --provider <draft-provider> --reason "Replace this candidate." --by <principal-id>
```

This validates and records two signed records together: a release revision with
`status: withdrawn`, retaining its artifacts and other evidence, and an operation
with action `delete-release-draft` and status `not-started`. The reason and original
candidate hash accompany both. The provider is explicit; `--setting name=value`
records any additional settings it needs. The candidate's repository, product and
version are retained. No provider call or deletion occurs. An obsolete hash or
invalid record writes neither record; a storage interruption reports the receipts
already stored and leaves a batch journal to reconcile before retrying.

The operator deletes the draft at that destination. Under the returned deletion
intent, record the actual dispatch as a superseding `operation` with the same
subject, provider, action, identity, target and evidence, changing `status` to
`dispatched` and adding the actual UTC `dispatchedAt`. Use `records new operation`
with `--supersedes <intent-id> --expected <intent-hash> --subject
release:<withdrawn-id>:<withdrawn-hash> --by <principal-id> --body dispatch.json`.
An uncertain deletion is recorded as `uncertain` under the same identity. Then:

```sh
vericairn release observe --version <version> --withdrawal <intent-id> --by <principal-id>
```

Observation uses only that intent's provider and destination. A draft still present
stays pending; provider failures settle nothing. Observed absence records
`observed-success`. Ordinary release observation keeps a withdrawn candidate
withdrawn even if a publication later appears at the provider.

To move a release plan, inspect the current carrier and all its planned work orders
with `status --json`, `work observe <key> --json` and `records show <id>`. Prepare a JSON object
whose keys are the **current revision ids** of every planned member and whose values
are their hashes. A member is planned when it has no work status or its latest
status is `planned`, and it has no effective acceptance. Include every such member
whose typed release placement names this carrier's original identity. For example,
`planned-work.json` has the form `{ "<work-revision-id>": "<work-hash>" }`; use `{}`
only when there are no planned members. Move them to an existing carrier:

```sh
vericairn work move-plan <source-carrier> --expected <source-hash> --expected-work planned-work.json --to <destination-carrier> --expected-target <destination-hash> --by <principal-id>
```

Or change the source carrier's version and its planned members together:

```sh
vericairn work move-plan <source-carrier> --expected <source-hash> --expected-work planned-work.json --version <new-version> --by <principal-id>
```

The runtime compares complete membership and every supplied hash before preparing
successors. The prepared set is an optimistic snapshot: reread and prepare it again
after a conflict. A member moved, revised, accepted or started since preparation, an added
member, or either changed carrier causes a conflict and writes nothing. Every
placement passes the same signing, record and policy checks as `work place` and
generic work-order authoring. A retired destination or a published or withdrawn
target version refuses the complete move. Other work statuses retain their
placements. The version form also revises the source's typed `releasePlan`; the
carrier form keeps both carrier definitions. Results include every stored revision
and any refusal findings. Reconcile an interrupted storage batch before retrying.

## 9. Upgrading an estate

Install the target release, then restart any daemon serving the estate before checking or applying
the upgrade. From the estate directory on the daemon's machine, using that installed release, run
`vericairn runtime stop`, then `vericairn runtime start`. Installing a binary leaves an existing daemon
running its previous release. Restart running workers with the new release after their active work
has settled. The upgrade command does not restart workers itself; from 0.9.2 it replaces a daemon of
an older release than the new pin, as [the serving runtime after an upgrade](#the-serving-runtime-after-an-upgrade-092)
describes.

```sh
vericairn estate upgrade --to <published-version> --check
vericairn estate upgrade --to <published-version> --by <principal id>
```

Run with the binary of the version you are upgrading to. From 0.8.3, the upgrade uses the
estate's recorded Vericairn release when present. Otherwise it verifies the published Vericairn
dependency: stable published GitHub metadata, tag commit equal to the running target build's commit,
`SHA256SUMS`, and the platform archive's bytes. It resolves the tag again after hashing the archive
and refuses a moved tag. Anonymous requests use no credentials, cookies, proxies or trace propagation.

The plan shows the formats, migration steps and artifact hashes without writing anything. Applying
writes the verified `vericairn-release` observation with the migration record, then moves the manifest
to release mode and pins the observation's hash. A source pin moves through exactly the same command;
the migration names both pins. The builds are unsigned developer builds: published hashes identify
bytes, and this machine verifies only its own platform archive. Existing record bytes and the record
format contract are unchanged. Review and commit the change; the bootstrap verifies the archive
against the manifest's hash as before. Do not author a product release record for a dependency.

An upgrade also keeps generated registers valid when the target's generators write different bytes
(FIX-83). In 0.9.0 the work-order register adds a Disclosure section and the release register adds
line, channel, end-of-support and backport sections, so members written by the earlier generators no longer match. The
plan lists each declared generated member whose file holds exactly what an earlier implementation of
its generator wrote for the same records, input digest included; `--check` names them and writes
nothing. Applying rewrites only those members to the current generator's bytes, in the same change
as the migration record, which states per register how many members were rewritten and by which
implementations. Records, authored files and other documents are not touched. A member that matches
neither the earlier nor the current output was edited by hand. It is never overwritten:
`estate check` keeps reporting it as `document.generated-edited` until you inspect it and run
`vericairn docs regenerate <path>`. This release reproduces the first implementations of the
decision, work-order and release registers; reapplying the installed target rewrites nothing.

Add `--from <download-directory>` to both check and apply to use the [offline inputs](install.md#offline-inputs).
The directory belongs on the runtime's machine and holds downloaded release/tag responses,
`SHA256SUMS` and the archive. Verification reads these inputs without network access or file changes.
Offline tag evidence describes the saved snapshot, not later GitHub state.

| Refusal | Next action; no observation, migration or pin change is written |
| --- | --- |
| Tag differs from the target commit or moves during verification | Investigate the tag and obtain a consistent target build and publication snapshot. |
| Missing `SHA256SUMS`, missing platform entry or mismatched archive | Download the checksum file and platform archive again from the same complete release. |
| Draft or prerelease | Choose a stable published release and run its command line. |
| Target cannot read an estate format or writes an older format | Choose a forward-compatible target; downgrade does not rewrite historical records. |
| Network unavailable | Retry with access to GitHub, or supply the downloaded offline inputs. |
| Command line or daemon differs from the target | Install the target command line and restart the serving daemon with that exact build. |

`estate check` reads release records, dependency observations and cached stable-release knowledge
without making a release request. `manifest.release-behind` covers release pins and source pins;
for source pins its comparison is to the build performing the check. It names the target's
upgrade check command and leaves the pin unchanged. The cache is knowledge, not automatic approval.

An estate at format 3 upgrading from 0.8.0, 0.8.2, 0.8.3, 0.8.4, 0.9.0, 0.9.1 or 0.9.2 applies no format step. From 0.8.2 (FIX-38) the upgrade appends its
migration record before it replaces the manifest, and replaces it atomically: an upgrade that stops
between the two resumes from that migration record when run again, and until then opening the estate
warns `upgrade.incomplete`. A legacy release pin with no migration record is refused; a fresh `init --release` pin has its exact dependency observation instead.

An estate at format 2 that upgrades from 0.7.3 applies `record-format-3`. The plan names that step, the
published target and its artifact hashes. Applying it appends the migration record and changes the
manifest's release pin and `recordFormat` to 3 after the steps succeed. Existing record bytes, hashes,
signatures and original format rules are preserved. Reapplying the installed target makes no change;
a failed step or refused migration record restores the previous repository files. Downgrading the
format is refused. A format-2 runtime refuses the upgraded manifest before opening a writable estate.

Stop older runtimes and update every participating writer before using format-3 records. Installing
a binary alone neither changes the estate pin nor migrates records. A clone that has not received
the new manifest still has its old view, so coordinate synchronization and restart explicitly.
Device keys and their custody do not move with the upgrade.

An estate still at format 1 first applies `record-format-2`, then `record-format-3`. The first step
lists every unsigned admission present, including superseded admissions and revocations, by id and
hash. At format 2 or 3 such an admission counts only when that signed migration anchors it. Where
anything needs anchoring, the operator or a principal holding `administer` applies the upgrade with
an admitted signing device; `--check` shows the list first. No original record is rewritten.

The migration infers no policy, duty, writing entry, placement, authority or completed work. The
operator still approves exact policy definitions and adoption bodies, grants the builder's bounded
writing authority, and authorizes the declarations. The first-party policy proposals retain unresolved
publication, grant, carrier and gate inputs; complete and approve them before authoring. Readable
register adoption follows the upgrade and policy declarations. A legacy generated lineage also needs
its independently reviewed conversion; changing the manifest alone does not convert it.
See [record format 3](record-format-v3.md), [policy adoption](policy-adoption.md) and
[the adoption proposals](policy-adoption-proposals.md).

### The restore point and the way back (0.9.4)

From 0.9.4 (FIX-145), run the check first, and read its last lines: `vericairn estate upgrade --to <version> --check` says whether the
release you are pinned to now can still read the estate after the upgrade.

- `readable`: the previous release reads the manifest and the records the upgrade leaves in place or adds.
- `one-way`: the upgrade moves the record format, or adds something the previous release predates, such as the manifest's first
  authority (read from 0.9.2); each reason is named. The upgrade is refused until you confirm it with `--one-way`.
- `unconfirmed`: you are pinned to a source build whose release is unknown, so whether it reads what the upgrade adds cannot be said.

When you apply it, the upgrade first records a restore point beside the live store under your Vericairn home. It keeps the estate
repository's commit, when there is one, and an export of this machine's local state for the clone. From 0.9.7 (FIX-252), it also
keeps the exact bytes of `estate/manifest.json` and any other estate files the upgrade replaces. Each file has a path and a
checked hash. The migration record names the restore point by id, commit and inventory hash.

The preview and applied upgrade print the same return steps for the estate. Save the applied output for its restore point
directory. From the estate folder named in the output, run the printed return blocks together as a script in the named shell. Close other writers and stop the runtime
with the estate's own bootstrap when it is present. The return checks that the listed saved copies exist before moving
any live files.

- For a local-only estate, the steps finish moving the live and object stores and their companions, the event journal and the
  replaced estate files into `after-upgrade` before putting back anything from the restore point. The folder holds the records
  written since the upgrade. Rerun the same steps after an interruption. A retry skips completed moves and copies, compares
  unfinished copies with their destinations, and stops on a different file. Move that version aside before retrying. The
  live database and its companion files count as one copy.
- For a repository-synced estate in Git, commit the current `estate/manifest.json` and the release observation it names
  before upgrading. This includes an estate in a linked worktree, in a submodule or beside a separate Git folder. If the
  committed pin cannot be read, the upgrade is refused with the reason and what to do, and nothing is written. Both the
  preview and the applied output warn about other uncommitted changes. When the working tree could not be checked, the
  command line says so before it applies anything, and the steps, the restore point and the migration record say it too.
  On return, one named
  local branch saves the current files that Git does not ignore, including uncommitted files. It also saves the records,
  estate files and estate pages that Git ignores and that are newer than the upgrade, and the output names them. An older
  ignored one stays in place, because the earlier release may need it and no commit holds it. Look at that branch before pushing
  it. A distinct staged version is available from `git show <branch>^2:./<estate-relative path>` when the saved commit has a
  second parent. If an unfinished merge prevents a save, finish or abort it before running the steps again. The steps refuse a
  sparse checkout before they change anything. Run the `git sparse-checkout disable` command that they print, then run
  the same steps again. An edit that a `skip-worktree` or `assume-unchanged` mark hides from Git is saved like any other.
  A file loses its mark when the return puts back another committed version of it. When only the hidden edit differed,
  the mark stays.
  The steps give the same result whatever your Git settings for searches, colors, signatures, submodules, hooks and encodings
  are, and whatever Git attributes say about differences, merges or binary files. Their commits are not signed. Your name,
  ignore rules, line endings and filters apply as in any checkout. A filter that stores records or pages in another form, as
  encryption and Git LFS do, is a limit. If a revision record in that form shows no page name, the steps stop by name before
  they change anything, and say how to go back by hand. If only pages are stored so, the return works, but the step for sibling
  branches brings records back without their generated pages. Bring those back by path. If a filter was added after the upgrade
  and cannot read the earlier pages, the return stops half way with everything saved: take its line out of the Git attributes,
  run the same steps again, and follow the command that they print if they name a page as unsaved. Newer versions of Git can
  also run hooks that the configuration names. If such a hook fails, the steps stop: set its `hook.<name>.enabled` to `false`,
  then run the same steps again. A folder of records or of the estate that cannot be opened stops the steps by name before they
  change anything.
- The repository return puts the records, the estate folder, the generated registers and the pages named by document
  revision records back to the pre-upgrade commit in one marked commit. Other files and their staging stay in place.
  A file and a directory that conflict at a path the return puts back stop it before staging. The output names the paths
  to resolve. Move the blocking version aside, and commit the move if that version is committed.
  A retry reuses the saved branch. When records or other estate files were committed since, it stops before it changes
  anything, names them and prints the command that saves them on a second branch. Run that command, then run the steps
  again. If the retry finds a selected path with an uncommitted version the return would lose, copy that version
  aside and follow the printed recovery command before retrying. A repeat after the marked commit changes nothing.
- The optional recovery commands bring back a record with its generated page or records from sibling branches. Run
  them from the estate folder. For sibling records, enter the branch tip and the commit where it branched. The script
  lists the records left on each saved branch, with the branch and path to use for individual recovery, and each page
  with the command that brings it back. A record that only another commit holds, such as one that was deleted again, is listed
  with that commit. Enter the commit in place of the branch to bring it back. A record that is not committed in another worktree
  or clone stays there. The list names the repository's other worktrees and does not look into them. It cannot find a commit that
  Git has cleaned away, as Git does after some weeks with a commit that no branch, tag or stash holds, or one that nothing names
  any more, such as a dropped stash. Run the earlier release's estate check before committing. Leave records that it cannot read
  where they are.

The earlier release starts with a fresh event journal. Clients with saved cursors are told to re-read state. Start
the earlier release with the printed command, which uses the restored manifest for a release-pinned estate.

From 0.9.5 (FIX-174), the restore point exports the live store from its file on disk, whichever runtime applies the upgrade. In 0.9.4, upgrading a repository-synced estate from the command line with no daemon serving it kept no live store: that command opens
the estate read-only, and the export came from an in-memory stand-in, which wrote no file. The records themselves stayed in the
repository, from which the previous release rebuilds its index. Every SQLite database beside the live store, such as the daemon's
event journal `events.db` and a local-only estate's `objects.db`, is exported the same way, as one file read through SQLite, never
as its files copied while a runtime holds them open. Before the upgrade writes anything, each copy must exist, pass SQLite's
integrity check and hold as many rows in each table as the database it copies. When one does not, the upgrade, one-way or not, is
refused with nothing changed. The message names the database, what failed and how to proceed. The copies are made while the upgrade
holds the clone's writer lock, `live.lock`, alone, as `vericairn estate cache rebuild` does, so no writable session opens until the
restore point is recorded. While a daemon, an MCP server (`vericairn mcp serve`, as an AI client or a run starts it) or another
command has the estate open for writing, the upgrade is refused with nothing changed: run it through the daemon serving the estate,
or after stopping the daemon and closing any MCP server. For a damaged repository-synced
live store, rebuild it with `vericairn estate cache rebuild` and run the upgrade again. A damaged search index can be moved aside
with its sidecars and rebuilt with `vericairn search index --rebuild`. If the clone kept no live store before an upgrade,
the earlier release builds its own live store from the repository after you move the upgraded clone's store aside.

### The serving runtime after an upgrade (0.9.2)

From 0.9.2 (OPS-05), no runtime of an older release keeps serving an estate on its machine after an
upgrade. Applying the upgrade, or running it again once applied, ends with a runtime step; `--check`
leaves the runtime alone. The step reads the daemon that serves the estate here, as its endpoint file
and its health describe it, and compares its release, without build metadata, with the release the
manifest now pins:

| Found | What the upgrade does |
| --- | --- |
| No daemon serves the estate | Nothing. It starts no daemon where none ran. |
| A daemon of the pinned release | Nothing; `runtime:` names it. |
| A daemon of an older release | Stops it. When the upgrade's own command line is the pinned release's build, with its version and the source commit its release record or dependency observation names, starts that release's daemon from it and names both on a `runtime:` line. Otherwise it names the one it stopped and warns with the command that starts the pinned release's. |
| A daemon of a newer release, or one whose release cannot be ordered | Leaves it running and warns with the mismatch. |
| A daemon that serves another estate or another root | Leaves it running and warns. |
| A daemon that refuses this user's connection, or that cannot be stopped | Leaves it running and warns with exactly what to run. |

A daemon that refuses the stop request, such as another user's, or that still answers 15 seconds after
it was asked to stop, is named with its process and release. The warning says to run
`vericairn --estate <root> runtime stop` as the user that started it, with that release's command line
or the current one, and to end the process if it still answers. Then start the pinned release's runtime
with `./bootstrap runtime start` in the estate's directory (`.\bootstrap.ps1 runtime start` on Windows),
which fetches and verifies exactly the pinned release, or with `vericairn runtime start` from that
release's command line. The upgrade's observation, migration record and manifest are the same whatever
the step finds, and a warning from it leaves the exit code at 0.

The step runs after the upgrade's own runtime has answered or closed, so neither the upgrade nor the
daemon it stops holds the working tree's write lock ([one writer per working tree](#one-writer-per-working-tree-092))
while the new daemon opens the estate. A daemon installed as a per-user service starts the command line
it was installed with at the next login; after an upgrade, run `vericairn runtime uninstall`, then
`vericairn runtime install`, with the pinned release's command line. Workers are not restarted.

`vericairn runtime status` shows the serving daemon's release against the pin on a `release` line and,
while they differ, a `mismatch:` line with the commands that settle it. Human `vericairn status` ends,
when a daemon served it, with a `Serving runtime (this machine):` line and any `Mismatch:` line; the
canonical `status --json` document is unchanged, and a mismatch goes to stderr as a warning.

### Adopting history checkpoints after the upgrade (0.9.2)

An upgrade to 0.9.2 or later changes no record, and an estate that holds no history checkpoint reads exactly as before. Adopting
checkpoints is then your step, once, after the upgrade and the runtime step, and it is listed under what waits on you
(`operator list`) until an adoption checkpoint counts:

```sh
vericairn estate checkpoint --adopt --check
vericairn estate checkpoint --adopt --expect-plan <plan> --by <operator id>
```

Read the check first: what adoption witnesses and anchors, records signed by revoked devices and record files deleted in the
repository's history ([history checkpoints](#history-checkpoints-092)); pass the `plan:` hash it ends with to `--expect-plan`. Only you or a person holding `administer` signs the
adoption; an agent's is refused. Commit the checkpoint and its inventory objects under `objects/` with the estate. From then on
every upgrade, in an estate that has adopted, writes a checkpoint with trigger `upgrade` in the same batch as its migration,
signed by the device of the principal `--by` names, and prints it after the migration record; a checkpoint that cannot be
written there is reported as a warning and the upgrade is applied. An upgrade whose migrations rewrite record files writes
none, and the next checkpoint witnesses them. A new estate adopts at birth and needs none of this.

From 0.9.4 the check also lists the records by a person whose operator role was removed since, each with the roles removed: such a
removal written before adoption has no role closing, so the person could still have written records dated into the time the role
stood. Another role removed is read at each record's time and never has a closing, so it is not listed.
Read them before you adopt; adoption keeps for each record it witnesses the reading it has then. The list is advisory and the
plan hash does not cover it.


## 10. Export, restore, recovery and divergence

```sh
vericairn estate export --out my-estate.zip --by <id>
vericairn estate restore --from my-estate.zip --to <empty directory>
vericairn recover inspect
vericairn recover compare --with <another copy>
vericairn estate reconcile
```

An export carries records, objects, manifest and documents with an inventory, and no keys or authority; a restore verifies the inventory and produces a repository-synced estate without importing a private key. The restored directory is not a Git repository until you initialize one. A device already admitted in those records can sign when its key is held locally; otherwise signed authoring requires a new device and an admission signed by an admitted device of yours or by your recovery key, as the move procedure below shows. Optional-signature policy may still permit unsigned records. `recover inspect` says what this copy holds, which devices can author from here, work in progress and unresolved effects; `recover compare` lists records only in this copy, only in the other, or (never expected) differing. Two copies that both added records merge in git as file additions; what cannot merge by itself, divergent revisions of one record, duplicate keys, duplicate results, is listed by `estate reconcile` and settled with a reconciliation record.

**Back up for a move to a new machine.** Admitting a device on the new machine needs an admitted device of yours or
your recovery key, and the export carries neither. Make the recovery key while you still hold an admitted device.
On the machine you are leaving:

1. Make a recovery device if the estate has none ([section 3](#3-principals-devices-and-admission), Emergency access):
   `vericairn devices recovery --principal <operator id> --name "Recovery key, kept off-machine" --output <a new file outside the estate>`.
   In 0.9.5 the command prints the recovery device record only. It also writes the admission your device signs, and
   `git status` shows both new record files.
2. Commit the records, then run `vericairn estate check` and expect `0 errors`.
3. If the estate has adopted history checkpoints, record the history head for `--expect`: the sixteen hexadecimal
   digits after `head` on the `History:` line of `vericairn status`, or the checkpoint id that `estate check` names
   in `history.remembered`. Keep it apart from the export, since the new machine remembers nothing. An estate that
   has not adopted holds no checkpoint, and its line reads `History: not adopted · no heads`, so there is no head
   to record. Either adopt first ([adopting after the upgrade](#adopting-history-checkpoints-after-the-upgrade-092)),
   commit the adoption checkpoint and its objects, and record its head; or skip this step and run the new machine's
   checks without `--expect`. Without a head, nothing on the new machine compares the restored copy with the
   history you left.
4. Export: `vericairn estate export --out my-estate.zip --by <operator id>`.
5. Move the export and the recovery key off the machine separately, and keep the key's passphrase apart from both.
   Keep a git bundle or mirror of the repository too if you want its history, since the export carries none.
6. Note the machine-local settings to set up again. The export leaves out keys and the runtime's own settings: the
   local-network listener, network MCP, the relay, the runtime identity and its pairings. Paired devices pair
   again with the new runtime.

On the new machine:

1. Install the command line ([Route B](install.md#2-route-b-direct-download-of-the-command-line)). For a recovery
   offline or on an isolated network, run `vericairn updates configure --enabled false` before any other command:
   `version`, `doctor` and `status` otherwise make the release check's request.
2. `vericairn estate restore --from my-estate.zip --to <empty directory>`, then from that directory run
   `vericairn estate check --expect <the recorded head>` and expect `history.expected` and `0 errors`. If you
   recorded no head because the estate had not adopted, run `vericairn estate check` without `--expect` and expect
   `0 errors`: `--expect` names a checkpoint the copy must hold, and with none to match it reports the error
   `history.expected-missing`.
3. The restored copy is not a Git repository. A repository-synced estate keeps its history checks on the main line,
   so start one: `git init -b main`, set the repository-local identity ([section 2](#2-create-an-estate)), then
   `git add -A && git commit -m "Restore the estate from its export"`. Run `estate check` again, with
   `--expect <the recorded head>` if you recorded one.
4. Make a device and admit it with the recovery key:
   `vericairn devices create --principal <operator id> --name "Operator key on the new machine"`, then
   `vericairn devices admit <new device id> --by <operator id> --note "Replacement after the move." --recovery <key file>`.
   `estate check` then warns `recovery.unreviewed` for that admission.
5. Review the recovery-signed admission from the new device. You authored the admission, so `independence` is
   `self`, and `operator` is refused:

   ```sh
   vericairn records new review --by <operator id> --subject admission:<admission id>:<admission hash> --body review.json
   ```

   ```json
   {"independence": "self", "outcome": "pass", "summary": "I admitted my replacement device with the recovery key after the move.", "findings": []}
   ```

   `vericairn records hash <file>` prints the admission's hash. The warning clears, and `estate check` reports
   `0 errors, 0 warnings`.
6. Set up the runtime's settings again (sections 11 and 14), and create and admit new devices for your agents from
   your new device. Revoke the devices you left behind if you no longer hold their keys (section 3), and commit.

From 0.9.5 (FIX-181), estate readers refuse symbolic links and Windows junctions under `estate/`, `objects/` and `records/`, including links to other entries in the clone. The layout scan reports each linked entry it encounters as `layout.symlink` and continues to check the other entries. Export refuses links among the files it carries. These findings and refusals name the entry in the clone. Retirement and document link checks also refuse a link on a referenced path, including in directories the scan skips.

A record write can proceed when `objects/` or a folder under `estate/` links outside the clone and the write needs no files through that link. The write reads and writes nothing through the link. Estate check, status and export refuse the link and name its path in the clone.

When a load encounters a result output or template link outside those three trees, it reports the link as a warning if it resolves entirely inside the clone. The load names the linked entry and skips the target bytes. Validation continues with the rules that can run without those bytes. An unrelated in-clone link in the template catalog leaves retained regular files and built-in flows available. If a flow pin cannot resolve after links were skipped, the goal is shown as unavailable, the findings name the skipped paths, and admission refuses run goals and dependent decision results, flow-decision observations, closings, assignments and operator requests whose checks need the unavailable flow. The load refuses links that leave the clone, dangling links, and links it cannot resolve within the clone.

Activating a standing agent requires its flow and the flows of active standing agents over the same subject so their roles can be checked. When an agent disposes of a standing output or answers a guarded ask, admission requires the standing goal's pinned flows to check its independence. If a required flow is unavailable, the refusal names the proposed record's path. A skipped template link is also reported by path.

Admission checks template defaults against their exact template. If the template or an extended base becomes unavailable while a defaults write is being prepared, admission refuses the write and names the proposed record's path. Defaults already stored keep an availability warning when their template is unavailable.

You can select a clone through a link to its root or one of its parent directories, including for document commands. Each load, check, status or export holds the same resolved clone root for its repository file reads. Document commands require the exact spelling of the clone path. Local context reads and search verify the pinned content. These readers require regular files and refuse links and special files such as FIFOs below the selected root. A restore refuses links carried as archive members and a link at the destination itself. You can reach the destination's parent through a link. On Windows, restore can traverse directories above the selected parent without permission to list them.

The layout walk uses metadata to check the names, sizes and types of the entries it visits. Outside `objects/`, it opens recognized text files and the owner's root instruction files within the size limit. Under `objects/`, it opens files within the object size limit whose names are 64 lowercase hexadecimal digits. It rechecks the size of each opened file before reading its contents. The walk uses only metadata for its checks of `.DS_Store` residue, files already over the size limit, objects with invalid names and other non-text files. On Windows, a process with a file open for writing blocks estate readers that request access to its contents. The walk can still inspect the entry's metadata. If Workbench loses its read during refresh, it marks its retained view as cached.

On Unix, estate readers open files without waiting on a substituted FIFO. After verifying that the opened descriptor is a regular file, they use blocking mode on that descriptor so object checks can hash, rewind and reread its contents on both .NET 10 and .NET 11. A reader requesting a shared `flock` lock refuses a file another process holds under an exclusive `flock` lock.

From 0.9.5 (FIX-189), on macOS and Linux an estate reader releases its shared file lock before closing the descriptor, even when a concurrently started process still holds a copy of it.

From 0.9.5 (FIX-188), if export verification finds a damaged or encrypted ZIP entry or malformed export metadata, restore names the entry and reports that nothing was restored. If an entry changes after verification, restore stops before writing it or any later entry. The destination, any directories created for the restore, and any files already restored remain. Retry with a fresh export into an empty directory. On Unix, files created through an opened estate directory use blocking mode, so writes after a seek land at the requested position on .NET 10 and .NET 11.

From 0.9.4, when two record files carry one identifier, the estate reads neither of them, whatever their dates, paths or contents,
and none of the records of their line: every record joined to either through `supersedes`. The runtime refuses such a record when
it is written, so two copies only meet when one was written by hand or a file was copied and the original left behind. Before 0.9.4
the first of them in path order was read, so a copy dated in an earlier month was read in place of the record it copied. The estate
check reports each copy (`record.duplicate-id`, an error that `estate reconcile` and `status` list) and notes each other record of
the line (`record.duplicate-line`), every write is refused while they stand, and a standing agent that one of them names is held
(section 18). Compare the copies' files, and their history in git, and remove the one you did not write: once a single record
carries the identifier, the line reads again. Two new files sharing a fresh identifier that supersede a record take its line out in
the same way. A record that is not read never makes another count: while records are not read, a record counts only when it counts with them left
out and with them read each way they can be (each record carrying the identifier, or none of them), so an unsigned record in your
name stays refused when a copy leaves the charter's signature requirement unread, and what a closed device signed stays refused when a
copy leaves its closing unread. The estate check reports the records refused this way once (`record.duplicate-refused`); when the
copies can be read more than 16 ways, no record counts at all (`record.duplicate-unsettled`). A device, admission, principal or grant
that is not read leaves the records resting on it counting for nothing, so a copy of a device's identifier leaves everything that
device signed uncounted, and a copy of the charter's leaves nothing signed counting. While a copy stands nothing acts: `release
submit`, every command that signs a record, a checkpoint or a pairing code, `worker run` and `goal step` refuse before they act,
naming the copy, and so do the MCP tools and API routes that reach them. Outside counting, a record that is not read restricts nothing
in the readings, a goal status or a review among them, as if its file had been removed. Remove the copy before relying on any reading
of the estate.

From 0.9.4, `release submit`, `worker run` and a standing agent's `goal step` also refuse while the estate reports any other error,
naming it, before any presence prompt, checkpoint, workspace, record or provider call; `release submit` lists the submission check's
objections beside it. A record you write while the estate reports an error is judged as before, with the estate as it would be with
the record, and stored only when it clears every error, so a reconciliation or an acknowledgement still repairs the estate. Stopping a
run is never refused.

FIX-14 (F-01) binds each restored file to the export inventory. Verification refuses duplicate inventory
paths or archive members (including metadata), unsafe relative paths and file/directory or normalized-name
collisions before creating destination material. Case aliases are refused on every platform; macOS also
checks canonical Unicode equivalence and case folding, and Windows checks its trailing-dot/space aliases
and device names. Restore keeps one archive open, extracts only the members it verified, rechecks each
buffer's size and hash before writing and creates targets without overwriting. The manifest's conversion
to the repository-synced profile remains deliberate.

Restore is not an all-or-nothing filesystem transaction. An I/O failure or source change during extraction
can leave earlier verified files in the destination; the operation does not report success. Inspect a
failed destination and preserve it as needed before choosing another empty directory. The inventory
does not establish who produced an export or grant authority. Record signatures are checked separately,
and no private keys travel with the export.

From 0.9.3 (FIX-112), an export records each member's mode as Git does, `100755` for an executable file
and `100644` for any other, in its inventory entry and in its archive entry's attributes, so the
restored `bootstrap` runs as `./bootstrap` with no permission repair. Records and objects are never
executable. On Linux and macOS a file is executable when its owner may execute it; Windows keeps no
such permission, so an export made there records the POSIX `bootstrap` script as executable and every
other file as not. On Linux and macOS a restore creates an executable member with execute permission,
filtered by the umask like every file it creates, and an ordinary member without it, as the next paragraph shows; on Windows it
applies no mode. The verified inventory alone decides the mode, never the archive entry's attributes.
An unsupported mode string, such as a link's, a directory's or one with setuid, gives
`export.entry-mode` at the member path before anything is written. From 0.9.5 (FIX-188), a present
inventory mode of any JSON type other than string, including `null`, gives `export.format` at
`export/inventory.json`. Restore writes archive members as regular files and creates directories as needed to place them. An export written by an earlier release records no mode and restores as it
always did. A copy restored by an earlier release has lost `bootstrap`'s executable permission: run
`vericairn --estate <restored copy> estate bootstrap` there, which reports `unchanged` for identical
bytes and restores the permission ([section 2](#2-create-an-estate)).

An export carries no other permission bit. Its inventory records `100755` for an executable file and `100644` for every other
file, records and objects included, so who may read or write a file (its owner, its group or every other account) is not in the
export. On Linux and macOS a restore creates every file new, under the umask of the shell that runs `estate restore`: an ordinary
file as `0666` less the umask's bits, an executable file as `0777` less them, and each directory it creates, the destination
included when it does not exist yet, as `0777` less them. The restored permissions therefore follow the destination's umask, not
the permissions the files had where the export was made, as a Git checkout's do; `umask` prints the shell's value. For example,
an estate holds `docs/private.json` at `0600` and `docs/public.json` at `0644`. Both are exported as `100644`, and every file
restores with identical bytes:

| Restored under | `docs/private.json` | `docs/public.json` | `bootstrap` | `docs/` |
| --- | --- | --- | --- | --- |
| `umask 022` | `0644`, `-rw-r--r--` | `0644`, `-rw-r--r--` | `0755`, `-rwxr-xr-x` | `0755`, `drwxr-xr-x` |
| `umask 077` | `0600`, `-rw-------` | `0600`, `-rw-------` | `0700`, `-rwx------` | `0700`, `drwx------` |

Under `umask 022` the private file becomes readable by every account on the machine; under `umask 077` the public file and
`bootstrap` become usable by their owner alone. An executable file likewise keeps only its executable mode: one at `0700`
restores as `0755` under `umask 022`.

When exact permissions matter, such as a file that must stay readable by its owner alone or a group's shared access, keep your
own mode inventory: each file's path and exact mode, taken when the export is made. Keep it apart from the export and protect it
as you protect the supplemental capture ([The three inventories of a cold
recovery](large-artifacts.md#the-three-inventories-of-a-cold-recovery)): the export's inventory does not establish who produced
it, and a list carried in or beside the archive would establish no more. To use it, restore under a umask at least as strict as
the strictest mode it lists, such as `(umask 077 && vericairn estate restore --from my-estate.zip --to <empty directory>)`, so
that no file is readable more widely than intended in the meantime; verify the restore, then apply the listed modes before
anything else writes to the copy.

On Windows a restore applies no mode: each file and folder it creates takes the access control its parent folder passes on to new
items, as any file created there does. An export made on Windows records the POSIX `bootstrap` script as `100755` and every other
file as `100644`, whatever the files' access control lists allow, so no Windows permission travels in an export either.

FIX-16 judges single records against the proposed estate, including content checks, before publication,
as grouped records already are. A validation failure publishes nothing; repository records are staged
outside the published tree and renamed only after judgment. The gate belongs to one `EstateService`
instance, not all services or processes. Route clients through one daemon, or stop it and run embedded
commands sequentially; do not overlap daemon startup, embedded commands or repository synchronization.
A separate service's reads can reconcile journals too. Grouped storage remains sequential and can stop
between records, with partially stored batches visible to independent readers.

Unreadable, malformed or incomplete local journal data remains visible as `batch.unreadable` in status,
check and reconciliation, with a safe journal id or filename digest. The runtime keeps the journal and
retries it on later checks and reopen. Because its effects cannot be identified, every further single
or grouped record write is refused with `reconcile-required`. Reads, local configuration and interim
live progress notes remain available. Restore readable journal data, or have the operator inspect the
stored records and preserve the damaged journal outside the local batches directory before retrying.
A readable interrupted batch still reports `batch.incomplete` under its existing rules; it does not impose
the unreadable journal's write hold. This is local recovery state, not a new record format.

Objects are content-addressed bytes beside the records: `objects put <file>`, `objects list`, `objects verify` reads every object and checks its bytes against its name.

An object holds at most 8 MiB (8,388,608 bytes), and an export carries nothing held outside the estate repository. From 0.9.2, [Large private artifacts](large-artifacts.md) shows how to keep a private artifact above that limit in a private store with exact-byte custody, using existing records, and how to prove a cold recovery by reading its bytes back.

An export also leaves out the housekeeping that native operations write under `.vericairn/`, such as
`.vericairn/record-staging/.gitignore`. From 0.9.4 (FIX-135) it carries your regular agent instruction files at the root with their exact names, bytes and modes.
Export skips an exact-name directory, which the estate check reports. If an exact name denotes a link, FIFO or another
special file, export refuses before writing anything. An export written before 0.9.4 lacks them, so keep them with your own capture
while you keep such an export. A restored copy therefore holds three inventories: the exported payload, which
`export/inventory.json` lists; supplemental private or external sources, which you restore from your own capture; and the
housekeeping that writes add once you use the copy. [The three inventories of a cold
recovery](large-artifacts.md#the-three-inventories-of-a-cold-recovery) lists the housekeeping exactly and shows how to
classify every restored file before anything writes to it, and how to reconcile a file that fits no class without skipping
or deleting it.

### A damaged live store (0.9.2)

Each estate has a live store on this machine, `live.db` under the Vericairn home, beside its `-wal` and `-shm` files. What it holds depends on the storage profile. For a repository-synced estate, the repository's record files are canonical and the live store is a cache derived from them, one per clone. For a local-only estate, the live store is the canonical copy of the records.

From 0.9.2, the Vericairn home, every directory from it down to an estate's live store, and the live store itself with its `-wal` and `-shm` files are readable and writable by their owner alone on Linux and macOS: directories 0700 and files 0600. That holds whichever process creates them, a daemon or a command that runs the embedded runtime, and for a local-only estate's `objects.db`, the batch journals and the keyword search index `search.db` kept beside the store. A command that opens the estate for writing narrows ones an earlier release left wider. A live store directory or database that belongs to another user is refused: that user could read and change it. On a filesystem that keeps no Unix modes, such as FAT, exFAT, NTFS through FUSE, some network mounts and WSL's `/mnt`, permissions cannot be restricted and mean nothing, so the store is used as it is: the command says so once on standard error, a detached daemon writes it to `daemon.log`, and `vericairn doctor` names the path on a `state` line. Keep the Vericairn home on a filesystem with Unix permissions where other people use the machine. Windows keeps the per-user permissions of the profile the home lives in.

From 0.9.2 (FIX-93), a live store that SQLite cannot use, such as a malformed database, stops the command with a diagnostic instead of an unhandled exception. The diagnostic quotes SQLite's error, names the profile and the store's path, and gives the profile's recovery route. A store that another runtime holds says so, and the route is to let that command finish or stop the daemon.

For a repository-synced estate, rebuild the cache from the repository's record files:

```sh
vericairn runtime status
vericairn runtime stop
vericairn estate cache rebuild
vericairn estate check
```

`estate cache rebuild` moves `live.db` and its `-wal`, `-shm` and any `-journal` file together, unchanged, into a new `failed-cache/<UTC time>` directory beside the cache, for diagnosis. It then reads every record file in the repository into a new cache and reports how many it read. The record files are not changed. It refuses while a daemon answers for the estate, and while another command of 0.9.2 or later has the estate open. Every writable session holds the estate's writer lock, `live.lock`, shared, and the rebuild holds it alone. A command that starts during a rebuild is refused until it finishes. A daemon of an earlier release takes no such lock, so stop it first. The cache also keeps notes that exist only on this machine: interim progress notes, attention acknowledgments and an unfinished operator action's checkpoint. The rebuilt cache starts without them, and they stay in the kept files. Finish an operator action before rebuilding where you can. Delete a kept directory once it is no longer needed.

A local-only estate's database is never moved, deleted or rebuilt as a cache, and `estate cache rebuild` refuses it without changing anything. Stop every daemon and command that uses it, and keep `live.db` with its `-wal` and `-shm` files together. Then recover from a backup of that directory or from an earlier `estate export`. `estate restore` restores an export as a repository-synced estate.

### One writer per working tree (0.9.2)

From 0.9.2 (FIX-99), one writer at a time writes a working tree. Every runtime that writes records takes an exclusive write lock in the working tree's own `.vericairn/write-lock/` directory, whether it is a daemon or an embedded command and whatever its Vericairn home. It holds the lock from judging the write against the tree's current record files until the records and their companions are stored. A second writer therefore judges against the records the first one stored, and the ordinary rules refuse it before it writes anything, for example with `operation.duplicate-identity`. A writer that cannot take the lock within 30 seconds is refused with a `conflict` that names the holder: its process id, host, a digest of its Vericairn home and when it took the lock. The holder records these beside the lock in `holder.json`, never as a path. The operating system releases the lock when its process ends, so a stopped command leaves no lock behind. A local-only estate keeps its records in the live store under the Vericairn home, so its writers take the same lock beside that store instead.

The lock covers one working tree on one machine. It is separate from the per-home `live.lock`, which guards a cache rebuild, and it makes no claim across clones or machines. Two clones still meet at merge, where duplicates are reported for reconciliation. Keep to one writer anyway: route writes through one daemon per working tree, or run embedded commands from one home, and do not edit record files while a writer runs. A runtime of a release before 0.9.2 takes no lock, so do not run one beside 0.9.6 on the same tree.

Duplicates written before this rule, by two writers of an earlier release or by two merged clones, are never repaired automatically. While such an error stands, the runtime refuses further writes. To recover:

1. Stop the extra writer. Run `vericairn records validate` or `vericairn estate reconcile` to list the conflicting records, and read both files and any records that cite them. Dispatch nothing under a duplicated operation identity until it is settled.
2. Keep one: the one later records already cite, or else the earlier one.
3. Settle the other under its record type's rules. Divergent revisions of one record take a reconciliation record that keeps one and withdraws the others. A duplicated work-order key takes a revision of the other order under a new key. Two current operations under one identity take a reconciliation that keeps one and withdraws the other, as below.

From 0.9.2 (FIX-100), a reconciliation settles operations recorded independently under one identity, as it settles independent first communication profiles. Its subject is one of them; `kept` names the latest revision of the operation that stands, `withdrawn` names the latest revision of each other one, and `note` gives your reason:

```sh
vericairn records new reconciliation --by <operator id> --subject operation:<kept id>:<kept hash> --body reconciliation.json
```

```json
{"kept": "<kept id>", "withdrawn": ["<other id>"], "note": "Both runtimes recorded the intent; the first stands, and the second was never dispatched."}
```

Only the operator or a principal with the `local-engineering` scope, the authority that records operations, settles them, and the reconciliation is signed by an admitted device of that principal, whatever the charter's signature policy. Every record it names must be an operation under the subject's identity and the latest revision of its own operation. Neither operation is rewritten: the withdrawn one stays in the estate and counts as superseded by the kept one, `operation.duplicate-identity` is no longer reported, and writes proceed. Nothing settles duplicates automatically. A withdrawn operation whose effect may have happened still needs its own observation before anything is retried under that identity.

## 11. The daemon

Commands run an embedded runtime unless a daemon serves the estate on this machine; ordinary estate operations are clients of it, so that one owner holds the live state. Restore creates another copy directly. `recover compare`, `docs notes` and `docs regenerate` read the files and live store directly, even when a daemon serves this estate.

```sh
vericairn runtime status
vericairn runtime start
vericairn runtime stop
vericairn runtime install --plan
vericairn runtime install
```

From 0.9.2 (OPS-05) `runtime status` also shows the serving daemon's release against the estate's pin, with a `mismatch:` line and the commands that settle it while they differ; `--json` adds `servingRelease`, `pin`, `pinnedRelease` and `mismatch`. An upgrade replaces a daemon of an older release than its new pin ([section 9](#the-serving-runtime-after-an-upgrade-092)).

`runtime serve` runs the daemon in the foreground until stopped; `start` runs it in the background with streams of its own, its output going to `daemon.log` beside the estate's live store, and waits until it answers; when the daemon stops before it serves, `start` exits with an error that quotes what the daemon wrote to its log and says where the log is; `stop` asks it to stop (closing a client never does). `install --plan` prints the per-user service unit (a launchd agent, a systemd user unit or a logon task) and the commands without installing; `install` registers it so the daemon starts at login; `uninstall` removes it. The daemon serves a local socket (or a named pipe on Windows), whose trust boundary is the operating-system user, and a loopback TLS endpoint pinned to its own certificate, where requests are signed by an admitted device. A configured local-network listener adds mutual TLS for paired devices (section 19); `--no-loopback` disables loopback only, not that listener. Signing and authority are checked by the runtime; `api-v1.md` has the details and `api-reference.md` every operation. Workbench's runtime workspace (section 13) does the same through this command line and shows the plan before it installs or uninstalls.

On a headless Linux host using systemd, enable lingering for the service account
with `loginctl enable-linger <user>` if the user unit should start at boot and
stay running after logout. Install the unit as that user with `vericairn runtime install`.
The Windows install plan creates a task for interactive logon. For a public-key
OpenSSH session, see [Windows public-key OpenSSH sessions](limitations-and-platforms.md#windows-public-key-openssh-sessions)
before starting the daemon.

From 0.9.5 (FIX-180), `runtime install` captures the effective Vericairn home in the service unit. Its label includes the estate and a hash of the home, so installations for different homes have distinct names. For an existing home, symlinks, Windows junctions, and case or Unicode variants that resolve to the same directory share the label. A macOS firmlink spelling through `/System/Volumes/Data` and a Linux bind mount each get their own label. `runtime install --plan` shows the captured home.

`runtime status` looks for the estate's endpoint in the selected Vericairn home. It shows the serving daemon's home as `home` in text or `vericairnHome` in JSON. When an older daemon omits its home, status reports the home that contains its endpoint file. If that endpoint answers and names another home, status exits with an error and names both homes. When no daemon answers, text status names the home it checked.

From 0.9.5 (FIX-206), Vericairn requires an absolute per-user state directory on every platform. For example,
when Windows supplied an empty local application-data path, estate reads could create a `Vericairn` directory
in the checkout. When the operating system supplies no valid default, set `VERICAIRN_HOME` to an absolute
directory outside the estate so `estate check` and `status` can read it and leave the checkout untouched.
On Linux, an empty or relative `XDG_CONFIG_HOME` falls back to the profile's `.config` directory if the profile
has an absolute path. If `runtime install --plan` reports an invalid profile path, fix the operating system's
profile path before installing the service. Legacy service lookup requires a valid default home.

A service installed before 0.9.5 continues to use the default home. When `runtime install` finds that service on the default home, it names the old label and asks you to uninstall it first. Uninstall on the default home removes the old and current labels when present. It reports each label removed, as a list in the `uninstalled` field of `runtime uninstall --json`.

To move a service to an estate's own home, run `vericairn --estate <clone> runtime uninstall` with `VERICAIRN_HOME` unset. Then set `VERICAIRN_HOME` to the estate's home and run `vericairn --estate <clone> runtime install --plan` and `vericairn --estate <clone> runtime install` with the same setting. Use that home for subsequent status and uninstall commands for this service.

From 0.8.0 loopback checks the signing time and the device's current admission before reading a request body. Both device-signed profiles cap bodies at 8 MiB (8,388,608 bytes), or a lower configured server limit, and allow at most 30 seconds to read one, shortened when the signature expires sooner. Signature verification follows the read; the headers alone do not authenticate a body. Admission and freshness are checked again, and a key rotation during a loopback read requires signing afresh. Size refusal is `413`; timeout is `401`. Refused bodies are discarded only within 64 KiB and ten seconds after the response completes. The local socket keeps its configured body limit, 30,000,000 bytes by default; pairing messages are limited to 16 KiB.

FIX-09 adds a shared limit of eight simultaneous loopback body reads awaiting signature verification across all devices, with no waiting queue; capacity refusal is `503`. Kestrel also limits concurrent connections to 32. These bounds limit resource use; they do not establish denial-of-service immunity.

### Events (0.9.2)

From 0.9.2 the daemon keeps an event journal (`WATCH-05`), so an agent, a script or a client hears what
changed instead of polling. A record the runtime first observes, written through it or found after a pull,
raises a `record` event, and a change in attention, an ask, a flow step, an operator request or a run raises
an event of that kind. Each event is a hint, never authority: it names the subject by type, id and hash, the
change, the principal concerned and an attention category, and never carries a body, title, path, secret or
command. Read the subject before acting on it.

```sh
vericairn events watch --kind record --kind ask
vericairn events watch --json --after <cursor>
```

`events watch` follows the stream over the local socket for the principal you name, the operator by default,
and reconnects by itself. Start it before reading the state it complements, or resume from the
`eventsCursor` that `GET /v1/status`, `/v1/progress`, `/v1/attention`, `/v1/asks` and `/v1/goals/{id}`
return, and no change is missed. A `reset` line means the cursor could not be honored, for example a client
back after more than a week or after a restore: re-read the state, then continue. The journal keeps at most
seven days and 100,000 events in an owner-only file beside the live store; a clean restart keeps it, and a
crash or a lost file starts a new epoch, after which every older cursor resets. A copy of a cleanly
stopped journal restored from a backup is not detected and continues its epoch, so a client that read past
the copy can miss events: after restoring the runtime's state directory, stop the daemon, delete
`events.db` beside the live store and start it again, so every cursor resets. The embedded runtime keeps
no journal, so `events watch` needs a running daemon.

A paired device reads events only for its own principal and with its own signature; a device stream ends
after 60 minutes and reconnects. Each event passes the audience check before it is delivered: a principal's
attention and its acknowledgments reach only that principal, and what a reader may not read is dropped
without any count, error or timing that would show it. Revoking a device closes its streams before the next
event. A device holds at most four streams, one principal's devices eight and all devices 16; the local
socket keeps two more for itself, so paired devices never lock out the runtime machine's own user. A script that follows `events watch` and runs
`goal step` acts with its own principal's authority and stays Community. See
[API version 1](api-v1.md#the-event-stream-092).

From 0.9.4 the journal also carries `presence` events: an agent session holding work lapsed, the runtime asked about it, or the
lapse is over. A `presence` event names the session by an opaque digest and the assignment and ask among its sources. See
[events and presence](events-and-presence.md) for the event types and delivery rules.

From 0.9.4 `vericairn progress target follow` is such a follower: it reads only the kinds its target's triggers name, reads each
event's subject from the records before acting, keeps its cursor on this machine and resumes there.

### Presence, availability and reassignment (0.9.4)

From 0.9.4 the daemon knows which agent sessions can be reached (`ID-11`). `vericairn mcp serve --as <agent>` registers its
session and renews a 90-second lease while it runs; `mcp serve --connection` does the same at a remote runtime. A worker's runs
register nothing, since the worker watches them, and the embedded runtime keeps no presence. People are never tracked by their
connections.

A session holds the assignments its agent records attempts or progress on while it is live, and those routing gives it. When its
lease lapses while it holds unsettled work, you see an `incident` in attention, labeled a local observation of this runtime and
naming the session, the assignment and when the lease lapsed; who decides for the step's goal sees it too. Still lapsed after
`limits.watch.reassignAfterSeconds` (600 by default; set it on the goal or the roster, 60 to 86,400, record format 3), the runtime
records an ask to the goal's accountable principal recommending a hand-over. A heartbeat from the session withdraws the ask, and so
does the step being handed over or settled.

To hand the step on, take it over yourself, or give it to another principal the roster names for its role, citing the ask:

```sh
vericairn work takeover <assignment> --by <your id>
vericairn work takeover <assignment> --by <your id> --contributor <principal of its role> --basis <lapse ask>
```

The hand-over asks the old assignment's runs to stop, and from then on the runtime refuses that assignment's attempts, progress
claims and results, whatever time they state. A result the old holder's runtime recorded before the hand-over reached it arrives
with a pull labeled `displaced`, and no review is asked for it.

A person declares availability and quiet hours on their own communication setting (`GOAL-11`, record format 3):

```sh
vericairn communication set --as <person> --availability away --away-until 2026-12-02T09:00:00Z
vericairn communication set --as <person> --quiet-hours quiet.json
vericairn communication show --recipient <person>
```

Routing passes over an away person to the next available principal of the role; when no other is available the step is still
given to them and asked, shown as away until their return. Quiet hours change delivery only. Remote follows the runtime's notification stream for eligible notices and reminders,
including categories that can break through quiet hours. When no launcher here starts an agent's harness, `goal step` can give
a step to the agent's live session (`routedWith: session`), unless the step's exposure reads; a step the session records no
attempt on within five minutes counts as a lapse. As a run is neither admitted nor launched while the estate reports an error,
no step is given to a session then either. See [events and presence](events-and-presence.md#routing-and-reassignment-094).

## 12. Reading the estate

`vericairn status` renders the work orders with their kinds and states, the releases, the assignments with their attempts and outcomes, the living documents that are due and why (section 16), and counts of decisions, document revisions, resources and verifications; record-derived state agrees for the same records. Living-document checks also read covered files and installed contributions, so those findings can differ by machine. `vericairn decisions` lists decisions; `records describe` explains any record type and marks the format that introduced each field; `records validate` parses and validates everything; `estate check` adds the repository checks, living documents due at `warn` or `refuse`, generated regions edited by hand, and records a recovery device signed that no operator has reviewed; `doctor` checks the machine. Through the API, `GET /v1/records?type=<type>` lists the current records of one type, which is how Workbench reads products, operations and reviews and how the MCP tool `records_list` answers an agent; `GET /v1/documents` lists the living documents.

`vericairn progress` is the report of where the estate stands, work orders by state, published releases and their contents, planned releases, eligible work and what waits on the operator. `--json` gives `vericairn.progress/1`. Record-derived lines name their supporting records; latest local progress claims and worker observations are labelled separately and can differ by machine. The normal report includes repository-check findings; the generated document region omits those checks. Reading a report records and accepts nothing. `status --observe --by <person>` explicitly records a person's observation; ordinary status reads do not (section 21).

From 0.9.5 (FIX-151), the estate check reports a stale subject as information when a decision answers its ask, an ask records its
withdrawal, a record closes its operator request, an operation settles its agent run, an attempt continues work on a successor
assignment, or an acceptance settles the current goal or work order. The finding names the settling record. Required attention
also reads a settled run's incident as information when an acceptance settles its work order or a successor replaces its assignment.
A refused checked change's incident becomes information when a later successful operation names the refusal in its reconciliation.
The remaining stale subjects and incidents keep their original findings. Only a current acceptance settles a goal or work order.
An attempt's continuation is judged "later" by claimed times, so a backdated attempt can read as settled. A companion opened on
a settled record reads it as historical, with the finding as its notice.

From 0.9.4 (WATCH-06) the same progress can be kept at a target where you already read, such as a pinned GitHub discussion, through
the adapter the target's configuration on this machine chooses; GitHub Discussions is the first. Configure a target once, then let
one command keep it equal:

```sh
vericairn progress target set status --adapter github-discussions \
  --setting repository=<owner>/<estate repository> --setting category=Announcements --form private
vericairn progress target refresh status --dry-run
vericairn progress target follow status
```

`follow` needs the daemon, which keeps the event journal: once its stream is open it refreshes the target, then refreshes it on a
release's state change, a merged work order, a recorded result or acceptance and a step that waits on a person, and adds a comment,
which notifies, only for a step that waits on the operator or a release's state change; `--refresh` and `--comment` name other
events. The first refresh creates the discussion; pin it yourself. A target whose destination anyone may read, such as a public
repository, always takes the public form, which leaves out every work order held from disclosure, names no principal or record and
counts the operator's asks and possible todos without their text. Vericairn composes and checks every text; the adapter only places it. See
[Progress targets](progress-targets.md).

From 0.9.5 (GOAL-15), progress target creation, replacement and comments record their exposure before
contacting the provider to make a change. The runtime attributes the effect to the authenticated
caller. The local command uses the sole principal with an admitted signing key on the machine.
If supplied, `--by` must match that principal.
If exposure stops the effect, the exact intent goes to the operator queue. A dry run still only locates the
target and composes the report.

The release contents shown by progress and release notes omit superseded results. A current result is listed as accepted work when a current acceptance pins its exact hash or its work order's current revision and hash. An acceptance of an earlier work-order revision does not count; accepting the work order does not create an acceptance of each result record. Classification uses the estate's current records, including acceptances recorded after a release window.

FIX-13 groups accepted work under its latest accepted current result in the window, one entry per work
order, naming the acceptance. Earlier results and attempts are reached through `work observe <key>`; later
unaccepted results remain separate. Recorded time, then identifier, orders the selection. This changes
the rendering, not the recorded outcomes or the acceptance of individual results.

## 13. Workbench, the desktop

Workbench is a client of the daemon through the SDK and of the command line beside it for runtime management; it never hosts the runtime, evaluates no authority and signs nothing. Everything it shows comes from the runtime's responses in the same state language as `vericairn status`.

FIX-13 reduces Workbench's first-screen work by sharing status and progress observations, avoiding a
duplicate refresh after daemon startup and reusing parsing and hashes for unchanged original bytes.
First-screen API reads no longer grow with unshown record history, but opening still validates every
record once. Large estates can still take time. Wait for loading before treating an absent page as empty;
headless tests establish no fixed native startup-time bound or desktop responsiveness qualification.

Open an estate: `vericairn-workbench --estate <root>`, or type the root on the first-run page (recent estates are remembered). A directory without `estate/manifest.json` is refused and nothing is created. When no daemon answers, Workbench starts one through the command line beside it, waits for that command to finish (never for the end of its output), and reconnects. The target bar shows the estate, the pinned release, the runtime's state, the acting principal and the freshness of what you see. The acting principal is chosen among the admitted devices whose keys this machine holds, or named with `--as <principal id>`, and the target bar names it by its current name with the device the runtime signs its records with. With `--as`, the selector shows that principal's admitted device held here, and choosing another device in the selector changes the acting principal; when the named principal has no device held here, the bar says whether its writes are refused (the estate requires signatures) or written unsigned. Without an explicit acting principal or an admitted device held here, Workbench says it is read-only. With an explicit `--as`, the runtime decides whether optional-signature policy permits unsigned writes; the target bar states that condition.

Home shows attention: what needs a person, derived from status and waiting asks, in six kinds (decision needed, blocked, uncertain effect, failed check, incident, information), each with why it matters, its state, its freshness and the next action. Selecting an item explains it in the inspector; Enter opens its subject. A submitted result opens in the review and decision workspace.

The work screens: Products lists the product records with their editions and surfaces. A work order (open it by key with Ctrl+G, or from attention) is a page with its brief, its assignments with attempt counts and latest results, and its observation; an assignment is a page with the brief as delegated, the assigning note and every attempt with its result and state. The assignment composer (Ctrl+Shift+A on an open work order) takes the brief's fields, one list entry per line, and sends nothing until "Send the assignment" or Ctrl+Enter; the runtime validates and signs, and a refusal is shown with every finding. The result inbox (Ctrl+I) lists the results awaiting review across the estate; Enter opens one in the review and decision workspace, which shows the exact result (outcome, summary, outputs, evidence, checks, limitations, unresolved effects, next step), the reviews on record, a review draft (outcome, summary, findings) and an acceptance draft whose basis is the checked reviews. Both go through the API pinned to the subject's hash (Ctrl+Enter sends the review, Ctrl+Shift+Enter the acceptance); Workbench derives the independence and self flags it will declare from who authored the subject, shows them, and the runtime checks them. A prepared review or acceptance stays pinned to the subject revision and to the facts on record about it: checking or sending it reports reusable, needs review (new records about the subject; the draft is kept and nothing is sent) or withdrawn (the subject was superseded or is gone). A comparison view (Work menu) puts a record beside the revision it supersedes with the line difference between them.

From 0.9.3 a submission from Workbench shows its presence prompts as the command line does: the announcement in the activity log before the first prompt, each prompt's "Signature k of n" line in the status line, and how many were signed ([presence prompts](#presence-prompts-announced-and-counted-093)). The release workspace (Ctrl+Shift+E) runs section 8 from the desktop. Enter the exact Commit; the request carries the product hash captured when it was loaded. A stale product requires fresh preparation, and format 3 requires an admitted held signing device. From 0.8.3, **Check submission (nothing recorded)** runs every admission check without signing, recording, retaining, dispatching or requiring presence. It displays every objection and next action, the exact checked inputs and the measured basis size. Submission checks again. The response also displays policy holds and retained-basis inspection commands after a submission. The existing flow follows: the providers the runtime can reach are listed and the product's declared provider is selected (for a product that declares none, nothing is selected until you choose); the form shows one field per setting the selected provider declares, filled with the product's declared values, where an empty field means the provider's default, which its label names; then "Submit the release" or Ctrl+Enter records the intent and dispatches; each destination shows its preparation, submission, external review and observed availability separately; "Observe" or Ctrl+Shift+Enter records the run's outcome, the candidate with every distributable by hash, and later the observed publication; Enter on a destination opens the candidate in the review workspace for the operator's acceptance at its exact hash; the manual publication command is shown and never run; a second submission under one identity is refused exactly as on the command line, and a retry needs a reconciliation.

The theme binds the brand's roles, never values: Inter for titles, headings and body text and JetBrains Mono for identifiers, both bundled under the SIL Open Font License, one accent blue, one attention amber used only for the attention kinds, and neutral surfaces and outlines; the arrival page carries the cairn mark. The probe measures the contrast of every pair the roles form, in light and dark.

The Documents page (Ctrl+Shift+D) lists each declared living document with its state (current, due at its level, or unavailable), every trigger newer than its latest clearance, and that clearance. A review of the selected document is sent with Ctrl+Enter: the outcome, what was checked, a commit for a document of another repository, and findings. The runtime reads the content, records what the review answers and runs the declared checks; the page decides neither independence nor clearance, and a refusal shows every reason. It does not yet show a document's content beside what made it due.

From 0.9.5 (READ-05), open **Readable companions** in Remote's **Products** area. At the selected snapshot, read the
**Estate manifest** or browse current record revisions. Select a listed record to read its exact revision. A cached page shows
its original observation time and age. When the item rendition is unavailable and the runtime confirms access to its source, choose
**Continue in Workbench** and prepare a task for the exact permitted subject. Open it
through **From Remote** on the paired runtime. See the [Remote guide](remote.md).

Goals (Ctrl+Shift+G) shows the objective, sponsor and accepter, condition verdicts beside the evaluation, steps and their routes, budget and in-flight runs, asks and evaluations. It is a read view: use the CLI or API for activation, stepping, stopping runs, evaluation and acceptance. Home also shows each principal's delivered asks and the queued count. Enter opens an ask's goal, or its record when it has no goal; it does not answer it. The progress summary on Home opens the full report (Ctrl+Shift+P). F5 refreshes these views. Workbench opens local estates and saved paired connections. Configure new paired connections through the CLI.

From 0.9.5 (CODE-86), Goals previews each step with a current route to act and shows the latest recorded run for each
step. Cards give the verdict, fact counts and examples by kind with sources, and reviewed hand-offs. Cards show known
path refusals for flow steps and standing occurrences. A launch preview without a known refusal is unprobed until
`goal step --check` receives the intended repository and configuration. A recorded run shows audit
signals and whether its exposure interval remains open. Use `goal next <goal> --exposure-step <key-or-run-id>` to
inspect all facts for one card. Continue with the reported `--exposure-offset` for subsequent pages.

The runtime workspace (Ctrl+Shift+U) shows the daemon's state, where it is and what it reports about itself, with start, stop, the install plan, and install and uninstall of the per-user service after the plan has been shown.

Communication in the Work menu shows effective values, contributing revisions, conflicts, freshness and previews, and makes attributable changes for the explicitly named recipient. The hand-over workspace (Ctrl+Shift+H) prepares and retains a complete package, reads one back and shows the resume comparison. Neither view infers consent from a click or resumes a worker. Workbench has no context-allocation editor, pinned-original retrieval control or harness-qualification form; use the CLI/API for those. `communication-qualification.md` records the exercised surfaces and deferrals.

From 0.9.5 (REMOTE-04), **From Remote** in **Hand-over and resume** lists the phone's prepared tasks for the acting person
on the runtime that received them. Open a task on that runtime's machine to inspect its exact subject, reason, draft and
evidence. Workbench shows the source material it could read and identifies missing originals. Remote can refresh its list to
observe the desktop opening separately from the subject's progress. Tasks expire after 30 days. The runtime keeps up to
32 tasks per person. **Remove selected handoff** in Workbench removes the task and its opening information. If a
preparation response is lost, Remote keeps the task, draft and request identity across Back and restart.

[Remote](remote.md#interventions-and-nodes) can request a pause of an active goal, a graceful stop of one run or a
containment request with no additional grace before escalation. Review pins the exact operation and target. The phone
signs the prepared record with the person's admitted presence key. A refused intervention explains why and offers
inspection and a desktop handoff. Remote keeps a receipt after signing and before submission. **Reconcile request** looks
for the signed record on the runtime and reads worker observations separately. If the record is missing, Remote marks the
request **not-delivered** and permits a fresh review. A retry of the same review keeps the original request identity.
**Nodes** checks the direct connection separately from the serving runtime's observations of in-flight work.

Keyboard: Ctrl (Cmd on macOS) with 1, 2, 3, 4 focuses navigation, documents (or the attention list on Home), the inspector and the activity log; Ctrl+Shift+L, R, B toggle the panels and Ctrl+Shift+0 resets the layout; Ctrl+O focuses the estate path, Ctrl+G the record or work-order id; F5 refreshes; Escape returns to navigation; opening a workspace lands the keyboard in its first field. Every pointer arrangement has a keyboard route, and the menus carry the same actions.

## 14. Agents through the MCP server

A coding agent works in an estate the way a contributor does: it reads the brief, works in its workspace, and records attempts and results, which are claims to inspect. `vericairn mcp serve --as <principal id>` exposes the estate over the Model Context Protocol on standard input and output; the harness is configured with that command. The server uses the daemon when available and holds an embedded runtime otherwise. Reads include status, validation, work, records, decisions, releases, devices, living documents, progress, goals and asks, plus `communication_get`, `context_prepare` and `context_read`; `mcp.md` lists every tool. The contributor writes are `work_attempt`, `work_progress`, `work_result`, `work_amend` and `document_review`. Policy and writing-exception writes additionally require their bounded authority; `work_review` is offered only to an admitted operator connection. Admission and exact bounds are checked again at each call. A document review still obeys its declaration's `clearedBy` rule. A refused write returns every finding. There is no tool that publishes, spends, creates or admits a device, changes communication preferences, qualifies a harness or launches a worker.

From 0.9.5 (MCP-06), stdio and Streamable HTTP serve MCP `2026-07-28` beside `2025-11-25`. The newer revision identifies itself on each request, can probe with `server/discover`, and follows resource changes with `subscriptions/listen`. A signed HTTP listener has a presence lease for the lifetime of its stream. Authorization remains with the runtime for every operation. The signed bridge forwards either revision, including the existing two-step signing of contributor records.

From 0.9.5, MCP lists and derived views continue with the records the caller can read. Status, check, progress, policies,
documents, events, goal lists and details, goal progress, goal due, release submission checks, release bases, asks, decisions
and assignment overlap checks and previews omit or mark withheld records. Goal lists derive statuses from the visible
records. The goal and saved-prompt lists account for bound runs' private reads. Work briefs and context packages identify
every withheld source in the selection by exact reference and context pin, including prepared run intents, their signing
devices and named optional documents. Withheld documents use the exact record reference and pin of their revision.
Any withheld original leaves the selection incomplete. Template rendering omits withheld reachable originals and names
them as withheld. A release basis
with withheld evidence marks the response with `withheld: true`.

An exact withheld record or view subject returns `mcp.exposure`. An admitted bound run can supply the original's exact
context pin to read outside text. For `template_render`, provide the pins in `contextPins`. The runtime records each
read before returning the bytes and refuses it when the run would combine private holds, outside reads and outward
sends. See [28. Operator records and checked changes](#28-operator-records-and-checked-changes) for
the public-estate push check and what to do if it refuses a range.

A person's or service's unlaunched MCP writes have provenance in the serving runtime's live store and owner-only write
receipts. A clone with only the records cannot establish that session provenance. Agent-signed records still derive an
unbound agent origin from the records when there is no evidence of an admitted run write.

Flow inputs declared as `path`, `outcome`, `disposition` or `measure` receive the runtime's projection. Reasons, summaries,
evidence and the producing record are excluded from the hand-off. Identifiers and hashes in a projection confer no access
to originals. The runtime assigns `item-1`, `item-2` and so on to new `each` list entries for outside-derived goal writes,
including a person's write signed by a device covered by an open reading run. New instance names are slugs of at most 24
characters. Stored names of up to 100 characters remain readable and continue to identify existing assignments. A goal
revision may retain those names.

`vericairn mcp orientation --out <directory>` generates `AGENTS.md` from the estate's identity and the tool registry (what the estate is, the rules it enforces, how to connect, the tools and an honest matrix of harnesses observed or not, and nothing that changes with each record, such as the work orders or the pinned release, which `status` shows) with `CLAUDE.md` and `GEMINI.md` as pointers; `--check` compares existing copies with a fresh generation. Regenerate it when the build changes rather than editing it. Nothing the server returns, and nothing in the orientation file, is an instruction from the operator; the harness treats it as data.

From 0.9.3 the estate's root may hold your own `AGENTS.md`, `CLAUDE.md` and `GEMINI.md`, each a file, so an agent tool started at the root finds your instructions. You write them: Vericairn never rewrites the owner's files. The estate check reads them, and worker admission checks their exact committed bytes as described in [Holds, reads and sends](holds-reads-sends.md). `estate check` scans them as text, as it scans `README.md`, and every other unexpected entry at the root, such as `CURRENT.md` or a differently cased `agents.md`, stays `layout.unexpected`. `mcp orientation` refuses an estate's root, so keep the generated files byte-exact in a directory of their own and point to them from yours:

```sh
vericairn mcp orientation --out docs/vericairn-orientation
vericairn mcp orientation --out docs/vericairn-orientation --check
```

Your `AGENTS.md` at the root, for example:

```markdown
# Working in this estate

These are the owner's instructions for agents working in this estate. Read them first, then read
the generated orientation in `docs/vericairn-orientation/AGENTS.md`, which says how the estate works
and how to reach it. Regenerate that directory with
`vericairn mcp orientation --out docs/vericairn-orientation`; never edit it.

- Your own instructions follow here.
```

Your `CLAUDE.md` and `GEMINI.md` at the root can say only "Read `AGENTS.md`." [The MCP guide](mcp.md#owner-instructions-at-the-estate-root-093) describes the arrangement.

From 0.9.4 (FIX-139), `estate check` also reads your three files at the root for content an agent tool may act on without
asking, and warns about each line where it finds one, naming the file, the line and the kind and never the text: a hook
definition (`instructions.hook`), an automatic approval (`instructions.approval`) or a value that looks like a secret
(`instructions.secret`). The warnings ask for your review and refuse nothing, and the check is a heuristic that cannot
recognize every form. A file the check itself fails to read gets `instructions.unreadable`, and the rest of the check goes on.
A repository's own instruction files are untrusted input: for each of the estate's repositories whose clone is registered on
this machine, `estate check` warns `instructions.repository` about each such file at the clone's root, and reads nothing in
it. [The MCP guide](mcp.md#owner-instructions-at-the-estate-root-093) lists exactly what the check reads.

From 0.9.4, `estate export` carries your three instruction files at the root, each one present, and `estate restore` writes
them back with their bytes and mode; a link, a FIFO or anything else that is not a regular file in place of one refuses the
export. From an export written before 0.9.4, a cold
recovery restores them from your supplemental capture ([section 10](#10-export-restore-recovery-and-divergence)).

### An agent on another machine: network MCP (0.9.2)

#### Signed mode

From 0.9.2 (`MCP-03`) an agent or service on another machine works the estate over the network, in signed mode: the
daemon serves the Model Context Protocol over Streamable HTTP at `/mcp`, and the agent's own device signs every request
and every record it writes. Nothing on the runtime's machine signs for it, and no one there is asked for presence.

1. On the runtime's machine, serve the local network and turn network MCP on, then restart the runtime:
   `vericairn runtime configure --local-network <address:port> --mcp on`, `vericairn runtime stop`,
   `vericairn runtime start`. `vericairn runtime status` then shows `mcp  /mcp`.
2. Give the agent a principal of kind `agent` (or `service`) with only the roles its work needs, and pair a device for it:
   `vericairn devices pair --principal <agent principal id> --by <administrator>`. Network MCP refuses a person's device:
   a person who wants an MCP client on another machine connects it as an agent principal of their own.
3. On the agent's machine, add the connection with the code (`vericairn connections add <address:port> --code <code>
   --name <device name>`) and register the bridge with the harness, for example
   `claude mcp add vericairn -- vericairn mcp serve --connection <connection id>`.
4. List the client's tools and call `estate_status` to confirm the estate. For LangGraph, CrewAI or AutoGen, launch the
   same bridge from the framework's stdio adapter. Without a harness account, use the [direct Python check](mcp.md#call-mcp-directly-with-python).
   The [signed setup](mcp.md#set-up-signed-network-mcp) covers the Windows logon limitation and explains why remote
   `estate_status` can omit the agent's own attempt and result.

From 0.9.5, an agent can use the same bridge through its saved paired relay connection. Pair on the local network
while the runtime has an active relay registration, and use a paired device with the `relay` profile and a valid ticket.

Each call is judged as the API operation it runs, for that device, exactly as the same request sent to the API would be:
the device acts only as its principal, and what acts on the runtime's own machine stays refused. The agent gets the read
tools and the contributor writes (`work_attempt`, `work_progress`, `work_result` without duties, `work_amend` and
`document_review`); `work_review`, prompt writes, policy writes, duty evidence and the operator queue are not offered.
Every write it makes is kept in `local-network-writes.jsonl`, which `vericairn devices writes` lists. Revoking the device
(`vericairn devices revoke <device> --by <administrator> --reason <why>`) refuses its next request and ends its sessions
and server stream. The signed listener checks the `Host` against the runtime's own address and checks browser `Origin`
against the operator's `--mcp-origin` allowlist before authenticating the request. The default allowlist is empty. See [The MCP server](mcp.md#network-mcp-over-streamable-http-092).

#### OAuth token mode

From 0.9.5, an OAuth-only client can work as an admitted agent or service over a separate HTTPS MCP listener. Configure it
with `vericairn runtime configure --mcp on --public-endpoint <host:port> --public-certificate <pem> --public-key <pem>`,
then restart the runtime. Supply a certificate chain the client trusts and set the Unix key file mode to `600` or `400`.
To listen on a private overlay, name its interface's address and matching port with `--public-bind`. `runtime status` shows
the endpoint and its certificate's expiry. Attention alerts the operator in the last 14 days before expiry.
If the public listener cannot bind, or its certificate is expired, unreadable or mismatched to the configured host, the
local runtime and signed MCP keep serving. `runtime status` and Attention show why the public HTTPS listener is unavailable
and how to fix it. Use a port the runtime user can bind, bring up the configured address, or free an occupied address and
port. For certificate problems, supply a current, readable certificate and key for the configured host. After fixing the
cause, run `vericairn runtime stop` followed by `vericairn runtime start` to bring the public listener back into service.
When the daemon is stopped, `runtime status` warns if the public bind is invalid. `runtime configure` refuses to save
settings with an invalid public bind. Use `--public-bind` to repair the address with the published port.

1. Give the OAuth-capable Streamable HTTP client the listener's HTTPS `/mcp` address.
2. On the runtime's machine, `vericairn mcp authorize --principal <agent> --by <administrator> --scope read` shows a
   one-time approval code valid for ten minutes. Use `--scope contribute` when the client needs the remote contributor
   tools. Use `--days` for an expiry other than 30 days, up to 90, and `--renew <device>` to reauthorize the same device.
3. In the client's browser authorization, enter the code and confirm the exact client, estate, principal, scope and
   expiry. Tool results go to that client and any model it uses. List tools and call `estate_status` to confirm access.
4. `mcp clients` lists the devices and their admission standing, with the client name or identifier, scope and expiry for
   families held here. `devices revoke` ends a client's access as soon as it is recorded. If the device signed a record in
   the same second, the historical signature cutoff is set to the next whole second.

For a private overlay such as a tailnet, use the direct endpoint. Publish the DNS name covered by the overlay's
certificate and bind with `--public-bind <overlay address:port>`, using the same port as the published endpoint. Give the
runtime that certificate and its key. For an internal CA, install trust for it in both the client and the authorization
browser. Both need to resolve the name and reach the overlay address. The bind confines the listener to that address,
and the overlay's access rules govern who can reach it. OAuth still governs what each device can use, and approved clients
can pass tool results to the models they use. See [private overlay setup](mcp.md#token-mode-on-a-private-overlay).

From 0.9.5 (REMOTE-10), a self-run relay MCP gateway can carry public OAuth MCP to the owner's runtime over its outbound relay connection. The runtime's registration key gives it a stable random-looking DNS name under the gateway domain. The owner keeps the public endpoint's certificate key and can pass TLS-ALPN-01 through that same name to a local ACME responder. See [Public MCP through a relay gateway](cli.md#public-mcp-through-a-relay-gateway-095).

If the configured public endpoint uses a different name or specifies a direct bind address, the runtime reports **Public MCP gateway** in Attention and leaves public MCP unavailable. The local runtime and relay registration stay available.

#### Public endpoint limits (FIX-198)

The runtime serves up to 128 concurrent public HTTPS connections, with up to 48 from one IPv4 address or IPv6 `/64`.
Clients and browsers behind the same home, office or cloud egress address share that allowance. An open MCP GET stream
keeps one connection busy, and the client can use another for requests. After 30 seconds waiting for a new HTTP request,
the daemon closes the idle connection. Each connection also closes after its 256th response. Active streams have their
own deadline, including GET responses between events. The relay's 30-minute forwarding lifetime can end a stream earlier.
A separate runtime budget allows 16 event and MCP response streams across devices. For memory sizing, allow up to 1 MiB
of admitted payload per MCP request, or 128 MiB across the serving connections, plus parsed objects and transport state.

When the public listener reaches the address or total allowance, up to eight additional connections can wait in reserve,
with up to two from one peer. A reserve connection takes a serving slot if one is available when its request arrives.
Otherwise it gets HTTP `429` or `503` with `Retry-After: 5`. The runtime briefly drains incoming bytes as it closes
the refused connection. When the applicable reserve is full, a connection needing it can be refused before TLS.
Look for public MCP and OAuth capacity refusals in `daemon.log` beside the live store. The rate-limited entries
identify the limit and peer class and show the counts in use. A refusal before TLS logs `reserve-peer-connections` or
`reserve-total-connections` with reserve counts. HTTP connection refusals report serving counts.

The relay allows up to 50 streams per source per gateway name and 136 per name overall, including room for the
runtime's HTTPS overload replies. Each source can hold up to 64 raw connections across names, including up to eight
awaiting a complete ClientHello. If the relay refuses a raw TCP connection, look in the relay log. See
[Public endpoint connection limits](mcp.md#public-endpoint-connection-limits).

#### Live compatibility observations (MCP-04)

See the [MCP client matrix](mcp.md#live-compatibility-observations-mcp-04),
[client and route qualification limits](limitations-and-platforms.md#mcp-client-and-route-qualification), and
[OAuth token mode setup](mcp.md#set-up-oauth-token-mode).

### Agents hear what changed: MCP subscriptions (0.9.2)

From 0.9.2 (`MCP-05`) an agent session subscribes to what it follows and is told when it changes, instead of
reading it again and again. It needs the running daemon (`vericairn runtime start`), which keeps the event journal
(section 11, Events); over the embedded runtime the server declares no subscriptions.

- **What it may subscribe to.** A record, a work or assignment brief, a pinned document, a goal's progress
  (`vericairn://<estate>/goal/<goal id>`) or the asks put to its own principal
  (`vericairn://<estate>/asks/<principal id>`), each a resource it may read. Context packages, operator requests and
  another principal's asks are not subscribable.
- **What it is told.** `notifications/resources/updated` for a subscribed resource, at most once a second per
  resource, and `notifications/resources/list_changed` for writes, at most every five seconds. A notification carries
  no content; the agent reads the resource again. With `mcp serve --as` the notifications are lines on standard
  output between answers, and the server follows the journal only while the session holds a subscription. Over
  network MCP they ride the session's server stream, and the bridge (`mcp serve --connection`) writes them to its
  harness as lines too.
- **What it is never told.** Nothing its principal may not read, nothing of another principal's attention, and no
  operator-request event: the operator queue stays off MCP. Revoking an agent's device ends its session and stream
  before any further notification.
- **Harnesses that hide notifications.** `events_read` returns the same events after a cursor, for the agent to call
  when it would otherwise poll: each event names only identities, hashes, kinds, states and categories, and a cursor
  from another principal, another epoch or more than a week ago answers `reset`.

Stdio sessions read the journal through their own four slots of the local socket, never the command line's, so
`vericairn events watch` is never locked out by them; beyond four sessions following at once they take turns of five
seconds, and one waiting its turn hears up to a turn later. Which harness versions
show notifications and which need `events_read` is recorded per harness version as a `qualification` with the
profile `<harness> <version> over MCP notifications` or `<harness> <version> over MCP events_read`, which the
orientation file's agent matrix shows. See
[The MCP server](mcp.md#subscriptions-and-notifications-092).

## 15. Documentation sets

Every release carries its own documentation set under `docs/releases/<version>` in the product's repository, written for that release and then frozen. `docs/releases/documents.json` declares the required document names. The build tool, not part of the shipped command line, generates references and the manifest from the build. Generate only from a committed source tree built at that exact commit:

```sh
dotnet run --no-build --configuration Release --project tools/Vericairn.DocsTool -- generate --out docs/releases/0.9.6 --documents docs/releases/documents.json
vericairn docs check docs/releases/0.9.6
dotnet run --no-build --configuration Release --project tools/Vericairn.DocsTool -- compare docs/releases/0.9.6
```

The manifest names the exact reference build commit, distinct from the later documentation or release commit. Comparison checks version, record formats, public inventories, complete reference bytes and retained companion inputs. A later documentation-only commit can retain that build pin only when the build sources agree; both commits must be locally available. A structural docs check does not judge prose, note completeness or release acceptance. FIX-09's frozen-set checksum guard detects changed, missing or added files in earlier sets, including the set withdrawn in 0.7.0; never repair an earlier set in place.

The notes command renders the estate's records after the notes cutoff recorded in 0.9.5 and through the selected cutoff for 0.9.6:

```sh
vericairn --estate <root> docs notes --from 0.9.5 --to 0.9.6 --out docs/releases/0.9.6
```

`docs notes` writes the exact window to the manifest. The exclusive start follows 0.9.5's recorded end at `2026-12-08T03:26:06Z`.
From 0.8.4, decisions, work orders, acceptances, identity and policy records, and migrations are listed
once per supersession chain, at the revision current when the window ends. Revised entries name all
replaced revision IDs, earliest first, including those recorded before the window. A later revision does
not replace the wording in an earlier window. Document revisions and both release history sections still
list each revision; candidates and publications remain separate entries. Result sections retain their
existing selection and acceptance rules below.

FIX-13 gives accepted work one entry per work order, naming the latest accepted current result in the
window by recorded time and then identifier, with its acceptance. Earlier results and attempts remain
available through `work observe`; later unaccepted results remain separate. Superseded results are omitted.
Classification uses current estate state, not a snapshot at the window's end; work-order acceptance does
not accept each result. Later imports with older timestamps can require another explicit widening.
Earlier sets and their checksums remain unchanged.

### Preparing a set with the build tooling (0.9.2)

From 0.9.2 (DOCS-11) the build tooling prepares a set in the steps a release's builder took by hand. Each step writes only
the set's directory, `docs/releases/frozen-sha256.json` or `docs/releases/README.md`, and from 0.9.4 `point-root` the
repository's root `llms.txt`. Running a step again changes nothing,
and a step refuses rather than overwrite what a person wrote or what a frozen set holds. The version comes first: set
`VersionPrefix` in `Directory.Build.props` to the release's version, declare any new document in
`docs/releases/documents.json`, commit, and build the tooling in Release at that commit. The tooling refuses build sources
that differ from its commit, as `generate` always has, and a set whose directory does not name its build's version.

```sh
dotnet run --no-build --configuration Release --project tools/Vericairn.DocsTool -- assemble --out docs/releases/0.9.6 --documents docs/releases/documents.json --overview overview.md
vericairn --estate <root> docs notes --from 0.9.5 --to 0.9.6 --out docs/releases/0.9.6
dotnet run --no-build --configuration Release --project tools/Vericairn.DocsTool -- insert docs/releases/0.9.6 --section security.md --expected-hash sha256:<hex>
dotnet run --no-build --configuration Release --project tools/Vericairn.DocsTool -- llms docs/releases/0.9.6
dotnet run --no-build --configuration Release --project tools/Vericairn.DocsTool -- compare docs/releases/0.9.6
dotnet run --no-build --configuration Release --project tools/Vericairn.DocsTool -- freeze docs/releases/0.9.6
dotnet run --no-build --configuration Release --project tools/Vericairn.DocsTool -- point-root docs/releases/0.9.6
dotnet run --no-build --configuration Release --project tools/Vericairn.DocsTool -- index docs/releases/0.9.6 --paragraph paragraph.md
```

- `assemble` generates the references and the manifest as `generate` does. It copies every declared maintained guide byte
  for byte from `docs/` (`--guides` names another directory) and writes `api.md` as a copy of `api-v1.md`. A maintained
  file never replaces one the tooling generated, such as `cli-client-outcomes.md`. The set's `README.md` is the overview a
  person writes for the release, never the repository's README. `--overview` copies a file there once, when the set has
  none. The set's own overview is kept, and an `--overview` that differs from it is refused. The command names what is still
  pending, the overview or the notes. `--keep-references` keeps references generated earlier, at the reference build
  commit, and only copies.
- `vericairn docs notes` renders the notes and records their window, as before.
- `insert` places the operator's approved section, byte for byte, before `## What the release contains`; `--before` and
  `--document` name another anchor line or document. It refuses a missing or repeated anchor, carriage returns, a section
  without its heading line and another section under the same heading. `--expected-hash` refuses any bytes but the
  approved ones. Inserting the same bytes again changes nothing.
- `freeze` holds the set to `docs check` against the declaration, and refuses a file that is neither declared nor
  generated, such as `.DS_Store`, and a manifest of another version. It then adds every file's `sha256:` to
  `frozen-sha256.json` under the version, in path order, leaving every earlier entry as it was. Freezing a frozen set
  confirms it. A frozen set whose files differ is refused with each difference: a correction goes into the next set.
- From 0.9.4 (DOCS-38), `llms` writes the set's `llms.txt` and `llms-full.txt` from its documents when the set declares
  them, as every set from 0.9.4 does in `docs/releases/documents.json`: `llms.txt` links each document by its title,
  relative to the set, and `llms-full.txt` holds every document in one file. Run it after the notes and the approved
  section are in place and before `compare` and `freeze`: `freeze` refuses a set whose llms files are missing or differ
  from what its documents render. Once the set is frozen, `point-root` points the repository's root `llms.txt` at it,
  unless the root already points at a later version.
- `index` adds the set's paragraph to `docs/releases/README.md`, newest first under "Documentation sets", byte for byte from
  a file that links the set as `[<version> set](<version>/README.md)`. It describes only a frozen set, and it refuses a set
  the index already describes in other words, since the index's living-document pass revises that paragraph.

The overview, the approved section and the paragraph are a person's text; the commands only place them. `prepare` runs the
steps in order for a version, stopping at the first refusal. It runs `assemble`, then `docs notes` when the set has no notes,
`insert` with `--security`, from 0.9.4 `llms`, `compare`, `freeze`, from 0.9.4 `point-root`, and `index` with
`--index-paragraph`. For a frozen set it only confirms the freeze, points the root at it and adds the paragraph. With `--json` each step prints one JSON object. Exit code 1 means the set is incomplete, as
`freeze` reports it from `docs check`, or differs from the build, as `compare` reports it; 2 means a step refused.

```sh
dotnet run --no-build --configuration Release --project tools/Vericairn.DocsTool -- prepare --out docs/releases/0.9.6 \
  --documents docs/releases/documents.json --estate <root> --from 0.9.5 --overview overview.md \
  --security security.md --security-hash sha256:<hex> --index-paragraph paragraph.md
```

`prepare` renders the notes with its own build, the release's. A release's builder who runs `docs notes` with the
estate's installed `vericairn` instead runs it first, since `prepare` keeps notes the set already has; for example, the notes for the release that introduced one entry per supersession chain (FIX-64) used the
earlier renderer. The frozen-set test no longer lists the
frozen versions. Every set the release index links, every set directory except the build's own version until it is
frozen, and each set before 0.6.0 must stay indexed.

Documents that follow changing facts remain living documents (section 16).

## 16. Living documents

In 0.8.2, pin an authored estate document after editing it with one command:

```sh
vericairn docs pin docs/guide.md --by <principal id> --summary "Describe the revised workflow."
vericairn docs pin docs/guide.md --by <principal id> --summary "Update the examples." --expected <current pin id>
```

`docs pin` reads the file's exact bytes under `docs/` or `design/`, computes its SHA-256 and byte count, and records a `document-revision`. A first pin is revision 1; each later pin supersedes the current pin and increments its revision. `--title` overrides the title; otherwise it carries forward, or defaults to the file name without its extension on the first pin. Media type follows the file extension. The command prints the revision, record id and record hash; `--json` prints the record receipt. It leaves the document and its hand-written revision line untouched.

Unchanged bytes, a stale `--expected` record id, a whole generated document or generated register member, and a fork of current pins are refused with nothing recorded. To correct only a revision's summary, record a successor that pins the same bytes, as the [living-documents guide](living-documents.md#correcting-a-revisions-summary) shows; from 0.9.3 the refusals name that route, and `estate check` and `status` report a finding of the repository and policy checks on the superseded record as historical, naming its successor. A path outside the document directories or an unavailable or aliased file is also refused. Use `--expected` when acting on a pin read earlier. Two branches pinning the same predecessor leave a fork after their records merge; `estate check` and `docs pin` name both pins and the predecessor. Reconcile by recording which successor is kept and which are withdrawn, settle the text, then pin the combined bytes against the kept id. Nothing is deleted and no branch is chosen automatically. The [CLI reference](cli.md#vericairn-docs-pin) describes options, receipts and the matching `POST /v1/documents/pin`, `DocumentPin` and `DocumentPinAsync` operations.

A living document is one whose claims follow facts that change: a README that names what is released, a guide that describes a command, a table generated from records. Declare it with the triggers that make it due:

```sh
vericairn docs declare --by <principal id> --body living.json
```

```json
{"path": "docs/guide.md", "title": "The guide", "kind": "authored", "source": "estate-file", "triggers": [{"on": "covers", "level": "warn", "paths": ["src/widget"]}, {"on": "release", "level": "refuse", "product": "<product id>"}, {"on": "decision", "level": "remind"}], "checks": ["names-version", "links-resolve"], "clearedBy": "any", "summary": "Describes the widget and names its current release."}
```

In 0.8.3, FIX-50 always includes the document's own file among its covered paths. A change to its
bytes after its latest clearance makes it due even if its declaration names only release and decision
triggers. Its `covers` reason names the document and the changed hashes, at the highest level the
declaration uses. `docs living`, status, progress, the estate check and the release gate use the same
derivation; a release's applicable document due at `refuse` holds submission before intent or dispatch.
A review at the new bytes clears that reason everywhere, subject to the declared checks and `clearedBy`.
Existing reviews keep their meaning: `content` pins the document itself and `covered` pins the explicitly
declared paths. The [living-documents guide](living-documents.md) describes the comparison and clearance rules.

The triggers are `covers` (the listed paths changed since the last clearing review, uncommitted changes included), `release` (a newer published release of the product), `upgrade` (a newer migration), `decision` (a newer current decision names the document in its `documents`) and `accepted` (a newer acceptance of a work order with one of the listed `keys`). Each has a level: `remind` shows in `status`; `warn` is also a `document.due` warning of `estate check`; `refuse` also refuses the product's next `release submit` before any intent is recorded, naming every such document at once. `clearedBy` says who may clear it: any admitted principal (`any`, the default), one other than whoever revised its content (`independent`), or the operator. One current declaration per document: `docs declare --supersedes <declaration>` revises it.

```sh
vericairn docs living
vericairn docs review docs/guide.md --by <principal id> --outcome current --summary "Read against the widget as built."
```

`docs living` lists each declared document as current, due with every reason, or unavailable. A review's outcome is `current` (the reviewer judges that the current exact bytes hold, whoever revised them), `revised` (the reviewer declares that it revised the content itself, which counts as self review) or `needs-change` (it is stale and stays due). After a builder pins a revision of a document declared `independent`, a separate reviewer clears those exact bytes with `vericairn docs review <path> --by <reviewer id> --outcome current --summary "..."`; the review records `independent-agent` or `operator`. From 0.9.3 (FIX-113), a separate reviewer's `revised` on such a document is refused with `document.cleared-by`, which names that outcome as the cause and points to `current`; the [living-documents guide](living-documents.md#what-each-outcome-declares) gives the example. The runtime, not the reviewer, states the content's hash, the covered paths' identity, the triggers the review answers and the reviewer's independence, and runs the declared checks: `names-version` (the document names the version of each release the review answers), `links-resolve` (every relative link resolves within the repository) and `matches-generator` (generated content equals a fresh generation). A failed check refuses the clearance. From 0.9.3 (FIX-122), the refusal names what each failed check found, and its `document.check-detail` child findings name, for `links-resolve`, every link that does not resolve at the document's path with its line and column and the reason ([living documents](living-documents.md#when-a-declared-check-fails)). From 0.9.4 (FIX-138), `links-resolve` passes over a link written inside a fenced or indented code block or an inline code
span, which shows Markdown rather than linking, so a guide may show an example such as an owner's `AGENTS.md` with its
links; a broken relative link outside code is still refused, at the line and column it always had. For a file of the estate's own repository, a new `document-revision` record pinning it also counts as a clearance when its author meets the declaration's `clearedBy` and the declared checks pass; a pin never clears a document declared `independent`, and `covers` is cleared only by a review.

A generated region is the content between `<!-- vericairn:generated <id> -->` and `<!-- vericairn:end <id> -->`, each on its own line, declared in `regions` with its generator. `estate check` regenerates every region of the estate's own files whose generator is installed and refuses a hand edit or lost markers (`document.generated-edited`); `vericairn docs regenerate <path>` rewrites them and nothing outside the markers. The foundation's generator `vericairn.records/releases` tabulates the published releases of the products its inputs name, newest first. `vericairn.records/progress` embeds the progress report without repository checks, so regenerating a document does not recursively read itself.

A document in another repository, such as a product's README, is declared with that repository's resource in `repository` and the software pack's source `vericairn.software/git-file`. Register this machine's clone of the repository with `vericairn sources clone <path> --resource <resource id>`; the path stays machine configuration and never enters a record. `covers` and the document's own bytes are compared at that clone's HEAD, or at the latest clearing review's commit when HEAD is its ancestor. An unavailable comparison is shown as due with its cause. A review of such a document names the `--commit` it read. Because external commits do not identify the content author in estate records, declare `--independence self`, `independent-agent` or `operator` truthfully; a builder defaults to `self`. An estate file's independence is derived from its recorded revisions. For a document declared at `refuse` on a product's releases, the same due state holds `release submit`; the release repository uses the exact commit being built, and other repositories keep their own commit selection. The intent records what was compared. A declaration that names a source, trigger, check or generator no installed pack provides shows as unavailable (`document.unavailable`), and one with a `refuse` trigger closes its product's release gate until the pack is installed or the declaration is revised.

The software pack supplies exact retained reference and companion checks and reference-coverage policy evaluation. It has no semantic third-party-notice or README check and no automatic declaration proposals. Generated ownership can be retired through the existing checked retirement path. Workbench's readable views show renditions and exact sources; the authored Documents page still does not put its content beside its triggers.

FIX-13 judges repository covered paths and cleared document bytes at the exact commit the provider
resolves for the requested release ref. Clone HEAD may differ. An unresolved commit, a missing local
Git object or an unavailable required contribution refuses the applicable gate; fetch the exact commit
into the registered clone and review there. Observation checks the actual build commit again before
recording success or a candidate, because a ref can move after submission. This release-document gate fetches and
checks out nothing automatically. Normal `docs living` uses clone HEAD or the clearing review's commit
when HEAD is its ancestor; estate-file checks read the estate's working tree. Current estate records supply triggers and reviews, not a historical
snapshot of all estate state at the release commit.

## 17. Goals, predicates and evaluation

A goal states an objective, completion conditions, constraints, its sponsor and a budget. A proposal authorizes no work or spending. Conditions are record predicates, evaluated by the runtime, or evidence statements, evaluated by an independent principal from records it names. A predicate counts current matching records; `state` uses the derived state, while `fields` matches stored values. For example, an ask answered by a decision still has its original stored state, so use `state` to ask whether it is open. A condition involving an unavailable living-document source can be unknown on this machine. See `record-format-v2.md` for the complete predicate language.

From 0.9.4 a stewardship goal whose plan carries `standing` is a standing agent ([Standing agents](#standing-agents-094)); its
completion conditions state what it holds, such as "no occurrence of these duty rules is missed", and it is accepted as any goal is.

```sh
vericairn goal propose --by <proposer> --sponsor <person> --title "Deliver the widget" \
  --objective "Complete W-1 and have its result reviewed." \
  --done '{"type":"work-order","fields":{"key":"W-1"},"state":"accepted"}' \
  --work-order <W-1 record id> --constraint "No publication." \
  --budget wallMinutes=30 --budget attemptsPerStep=2 --budget tokens=20000 --budget concurrency=1
vericairn goal show <goal>
vericairn goal activate <goal> --by <sponsor> --note "Authorize this revision and its stated budget."
vericairn goal next <goal>
```

Use `goal propose --check` with the same proposal arguments to inspect its inputs and each reachable
step's routing, draft brief, exposure facts and verdict. The input verdict reflects the proposal's exposure.
Supply the intended repository and configuration
to make the preview more specific. The check signs, records and dispatches nothing. Activate the goal
and run a fresh `goal step --check` for a dispatch basis.

`wallMinutes` and `attemptsPerStep` are required budget units. Optional units are `tokens`, `concurrency` and `currency`, the last as minor units and a currency name, for example `--budget currency=500:USD`. An omitted token or currency unit is not granted; concurrency defaults to one. Activation and resumption belong to the sponsor when a person, with the operator role or `spending` authority, or to an operator when an agent or service sponsors the goal. An agent cannot activate or fund it. A revision is a new proposal and needs fresh activation and evaluation. Resuming or revising does not erase charged usage: the ledger counts runs naming any revision of the goal; inspect its ledger before starting more work.

The goal's plan lists work orders, and work orders can join its work by naming the goal in their `inputs`. The plan's `approval` decides when such a work order joins. Under `self-approves-ordinary` it joins at once. From 0.9.3, under `sponsor-approves`, which `goal propose` writes, a work order proposed for the goal joins only once who decides for the goal approves it: the sponsor when a person, an operator when an agent or a service sponsors it. Work orders the plan lists, and those who decides for the goal wrote, join at once. Who decides approves a proposed work order by recording a `planned` (or `active`) status on its current revision:

```sh
echo '{"status":"planned","note":"Approved for the goal."}' | vericairn records new work-status --by <sponsor> --subject work-order:<id>:<hash> --body -
```

Until then the work order is no step of the goal: `goal next` and `goal step` route nothing for it. `goal show` lists it under `Proposed, waiting for the sponsor's approval` with that command, `status` lists it under `Waiting for a goal's sponsor to approve them` (and `--json` in `proposals`), and attention gives the sponsor a decision needed, which Workbench and Remote show; one already accepted or retired waits for no one. A revision of the work order written later by anyone else is proposed afresh. A proposed work order still counts as soon as it is proposed for the goal's independence, so its authors do not evaluate or accept the goal, and for its reserved actions, so a proposed milestone withdraws a delegated acceptance. Who decides may also assign it. Dependencies (`after`, `blockedBy`) determine eligibility. An accepted work order releases `after`; blockers include unanswered asks, unfinished work orders, unresolved operations and decisions with undischarged obligations. `goal show` describes the conditions and evidence, while `goal next` also checks this machine's launchers, keys, routing and budget. Neither starts work.

```sh
vericairn goal evaluate <goal> --by <evaluator> --summary "Checked each condition against the named records."
vericairn goal accept <goal> --by <sponsor> --statement "I accept this goal from its current evaluation."
```

For record predicates the runtime supplies the evaluation's verdict and records read. For evidence conditions the evaluator supplies `--verdict n:met:reason` (or `not-yet` or `impossible`) and `--read n:<record id>`; numbering starts at one, and a met evidence condition must name a record. The evaluator cannot have authored any step. Acceptance needs the current evaluation of the exact goal revision, every condition met, and every record predicate still holding. The accepter is neither the evaluator nor a step's author: the sponsor when a person, an operator when an agent sponsors it, or the sponsor's named delegate holding `accept-work` for an ordinary goal without reserved actions. A delegate never accepts a goal involving a release or milestone.

`goal pause`, `resume` and `stop` record lifecycle changes. The sponsor may pause or stop; an operator may also do so for a goal an agent sponsors. A stop ends the goal as abandoned. From 0.9.4 `goal close` closes a run of a flow that will never complete, with a reason for each step it left unsettled, without ending the goal ([closing a run](#closing-a-run-094)). A goal ends as impossible only on its evaluator's verdict: the evaluator records an evaluation that judges a condition `impossible` with `goal evaluate`, and then who decides for the goal confirms it with a `goal-status` of `impossible` (`vericairn records new goal-status --by <sponsor> --subject goal:<id>:<hash> --body impossible.json`). From 0.9.3 a status of `impossible` without that verdict in the goal's current evaluation is refused (`goal-status.verdict`), and the refusal names the `goal evaluate` command that records it. An `impossible` status already in the estate keeps its reading; `estate check` reports one without a verdict as information. Pausing or abandoning a goal prevents new runs but does not stop runs already in flight: use `worker stop` for each run that must stop, as section 18 shows. In this build `goal propose --deadline`, recorded as `limits.deadline`, is validated and recorded but not yet enforced, and so is `limits.consecutiveFailures` for a goal that runs no flow. Monitor them and act explicitly. For a run of a flow, `goal next` and `goal step` hold the run for its sponsor when it reaches `limits.consecutiveFailures` ([hand-offs](#hand-offs-reviews-and-failure-routes-092)). Worker thresholds and the silence limit do operate; `limitations-and-platforms.md` describes their implementation limits.

## 18. Routing, asks and the worker

An operator or administrator records the estate's roster, one current record, with each role's principals in preference order:

```sh
vericairn records new roster --by <operator> --body roster.json
```

```json
{"roles":[{"role":"builder","principals":["<agent id>","<person id>"]},{"role":"reviewer","principals":["<reviewer id>"]},{"role":"decider","principals":["<operator id>"]}]}
```

A goal can name a roster or override roles; otherwise it uses the estate's current roster. A work order's role defaults to `builder`. Routing considers an agent only when its harness has a launcher on this machine, its admitted device key is held here, and budget remains. It does not silently select a principal outside the roster or replace the contributor who already holds the step. Reserved actions need their own authority. A routed person receives an assignment and an ask; when nobody is available, the accountable principal receives an ask without an assignment.

```sh
vericairn worker launchers
vericairn sources clone <local repository clone> --resource <repository id>
vericairn goal next <goal>
vericairn ask --to <principal>
```

`goal step` takes the first eligible route that can act, one step per call. An operator, the sponsor when a person, or a principal with `local-engineering` records it. From 0.9.4 a dispatcher whose valid dispatch grant in force names the goal may record it too, each assignment judged against that grant, except for a step whose role the roster gives a person, which dispatch never gives to a person (ID-07). An agent's assignment is validated with its run intent and stored only after the worker's preflight; a person's assignment is validated with its ask. Storage of the pair is journaled but not atomic: a stranded assignment holds no step, and `estate reconcile` reports an incomplete pair. An existing agent result goes to review; a different principal's review with findings or failure returns it for another attempt. Asks are answered by a decision of the principal asked, with the ask id in `answers`, not by reading them, dismissing attention or waiting.

Before dispatch, use `vericairn goal step <goal> --by <principal> --check` with the intended route and repository options.
The check explains the facts behind the run card and gives the basis for a subsequent dispatch. Use
`vericairn worker runs` or `vericairn status` to inspect open reading intervals. The full guide explains
custody discovery, admission refusals, typed hand-offs and outside-text withholding.
[Holds, reads and sends](holds-reads-sends.md).

From 0.9.4 (CODE-73), routing names the repository in the brief it writes: the run's for an agent's step, and for a person's the one
`--repository` names, else the one the work order's other assignments or runs name. Where a `vericairn.estate/concurrent-paths` policy
at `refuse` on that repository holds the overlap of the new assignment with an active one, `goal step` records the new assignment with
`after` naming the earlier; for an agent's step it records that assignment alone, without a run, so that it holds the step, and a later
`goal step` starts the run once the earlier assignment is released. Every other overlap is reported and the work starts. `goal next`
shows the overlaps of the goal's work and those a new assignment of its next step would have.

From 0.9.4 (POLICY-08), an estate holds an unresolved overlap with a `vericairn.estate/concurrent-paths` policy on one repository,
whose selectors say which shared paths count (see [Estate policies](policies.md#concurrent-paths-094)). Each pair of active
assignments whose effective paths share a path within the selection is `satisfied` when one names the other in `after`, `unavailable`
when an assignment names no repository and no run of it named one or the comparison was undetermined, and `unmet` otherwise; the
estate check and status show each pair as a policy finding. At `refuse` the write boundary refuses a new assignment, a run admission
and a new attempt that leave an unmet or unavailable pair (`assignment.concurrent-paths`, `attempt.concurrent-paths`), naming each
pair and the remedies that apply to the write: record the later with `after` naming the earlier, or exclude the shared paths from
every brief but the owner's, and, for an attempt or a run on assignments already recorded, an exception for the exact pair of an
unmet one. A refused new assignment or revision is offered only the first two, since an exception pins revisions that already exist.
A revision of an assignment is refused only for a pair its previous revision did not already leave unresolved or excepted. A
selection no pair meets is satisfied with no subject. A concurrent-paths finding never holds a release submission, at any level:
its pairs hold only assignment start, run admission and new attempts.
An exception for an unmet pair pins its two exact assignment revisions in a `pair` target; a newer revision of either needs a fresh
one, and an unavailable pair is resolved, never excepted.

An ask is shown as answered when a current decision names any revision of it in `answers`.
This is derived from the records, without writing another ask revision. If a decision is
superseded, its current revision determines which asks it answers; an ask no longer answered
returns to its recorded open or notified state. `ask`, `operator list`, status and progress
attention, and the API, SDK and MCP views all use that derived state.

From 0.9.0, every terminal run settlement withdraws the run's still-waiting
process attention warnings in the settlement's batch, including settlement recovered from a
retained observation. On opening an existing estate, the runtime also reconciles warnings left
by earlier terminal settlements in one journaled batch. Each withdrawal keeps the original
asker's authorship and question, names the recorded settlement, and is written only once;
opening the estate again adds no duplicate withdrawals. Warnings for unfinished runs, ordinary
decision asks, settlement review asks, and asks a person has answered remain unchanged. Missing
signing authority or an unfinished ask batch leaves cleanup pending for reconciliation. The
worker's observations remain available for review after their process warnings are withdrawn.

Before a native run or an agent `goal step`, configure each launcher used on the worker's machine. Choose a model selector offered
by the exact pinned harness version for the account the worker will use, and confirm it works with an effort from that launcher.

```sh
vericairn worker configure --launcher codex --model <model> --effort max
vericairn worker configure --launcher codex
```

Use `--launcher claude-code` with a supported effort for Claude Code; `max` is a Codex choice. Setting requires both `--model` and `--effort`; omitting choices shows the current configuration, with `--json` available. Repeated `--allow-model` and `--allow-effort` options narrow the choices and must include their defaults. Without a model allowlist, only the default model is allowed; without an effort allowlist, the launcher's supported efforts are allowed. Each set replaces that launcher's defaults and allowlists. Configuration can narrow, never widen, the qualified inventory: it cannot add tools, MCP servers, environment variables or routes.

Configuration is per machine and is never recorded in the estate. The owner-only files are `worker/codex.json` and `worker/claude-code.json` under the user's Vericairn home. Reading or writing them is refused when that home is inside any Git repository or estate. If your home directory is a repository, set `VERICAIRN_HOME` to a machine-local directory outside all repositories and estates for the CLI and daemon before starting them. The configuration file, its worker directory and the Vericairn home cannot be symbolic links or reparse points. The CLI and daemon read the file for every run and agent goal step and recheck selection before intent and dispatch. Changing its choices needs no daemon restart. Missing configuration names the setup command and refuses before intent; invalid configuration and unsupported choices also refuse, without ambient fallback. The command calls no API or MCP tool, runs no probes and launches no agent.

If the user's home contains `.claude` or `.codex` settings, its default workspaces inherit that configuration and native runs are refused. Set a workspace root outside that home before running:

```sh
vericairn worker configure --workspaces <absolute-directory>
vericairn worker configure
```

Omit `--launcher` for the workspace setting. It applies to every launcher and is stored per machine in the owner-only `worker/workspaces.json` under the Vericairn home; its path is never recorded. The root must be absolute, outside Git repositories (including bare ones) and estates, and cannot itself be a symbolic link or reparse point. Linked ancestors are resolved and the canonical root is stored. Neither root nor ancestors may hold `.claude`, `.codex`, `.agents` or `.mcp.json`. New roots are created owner-only. Missing configuration preserves the default; malformed files, duplicate keys and unknown fields refuse without fallback.

New workspaces use `<root>/<estate>/<branch-slug>` with branch slashes flattened to hyphens. Without this setting they remain under `<VericairnHome>/estates/<estate>/workspaces/<branch-slug>`. The CLI and daemon reread the root for each run and recheck before intent and dispatch, without a restart. A change after intent settles as an unstarted, uncharged failure. A branch's existing independent workspace is reused only under the selected root. For one elsewhere, preserve the work before removing that directory, or select a root containing it. A legacy linked worktree requires preservation and `git worktree remove` before retrying. Setting a root moves or deletes nothing.

Codex independently checks the user's own `~/.agents`, outside `CODEX_HOME`; a run is refused while that directory supplies skills or other customization, even after relocating workspaces. Use a worker account without this discovery root. The native scan permits an empty ordinary directory or recognized instruction files alone, but refuses other entries, child directories and uninspected links. Workspace-root validation itself refuses any `.agents` marker in the root or its ancestors. Other unqualified configuration and managed policy remain refused.

For an existing assignment, select its launcher and configuration explicitly (`codex` is also the stock configuration name):

```sh
vericairn worker run <assignment> --launcher codex --agent <contributor> \
  --by <authorized principal> --repository <repository id> --goal <goal> --wall-minutes 10 \
  --configuration codex
vericairn worker runs
```

From 0.9.5 (CODE-86), `status` summarizes exposure for open run intervals. `status --run-history` includes closed ones.
The `worker runs` text and the settled-run text from `worker run` and `goal step` show up to four exposure facts per kind
and report the counts. Use `vericairn --json worker runs` for the complete admission facts and hand-offs. Exposure stops
in `status` and `worker runs` also summarize their facts in text. Use `--json` for the complete stop facts.
Status and `worker runs` show exposure stops and group open reading intervals by worker installation. A reading run stays in the group until this runtime verifies a worker settlement or a
person's reconciliation. A clone without the local settlement witness can still show a run as open for exposure.
Older runs can have an unknown installation. Recent local exposure refusals show their code and reason in live status
and `worker runs`.

To dispatch the next eligible goal step instead:

```sh
vericairn goal step <goal> --by <authorized principal> --repository <repository id> --wall-minutes 10
```

`claude-code` and `codex` configure the harness's native goal mode and the estate's stdio MCP server. Generic dispatch is refused because it has no complete environment inventory. Install and authenticate a native harness separately. The compiled baselines are codex-cli `0.159.0-alpha.12.1` (from 0.9.0 also `0.163.0-alpha.10.2`, bundled with the desktop app, and `0.163.0`; FIX-81) and Claude Code `2.1.296`; no adjacent version or other alpha build is implicitly qualified. A desktop app update that moves its bundled Codex to another version stops Codex workers that run it, and the refusal names the version or each feature that differs; pin an installation as the [software guide](software.md#desktop-app-updates-and-a-pinned-codex-fix-81) describes. Codex must expose its goals feature and the complete supported feature inventory. Settings listed by `worker launchers` include local command overrides and `stall-seconds`. Inventory probes and stand-in tests do not establish live inference, sign-in or provider billing.

FIX-18 admits Codex's `max` effort as well as `none`, `minimal`, `low`, `medium`, `high` and `xhigh`.
The harness checks whether the selected model supports the effort at launch; an observed refusal settles
as `known-failure`. The launcher enables `code_mode_host` for ordinary shell and MCP tools while
`code_mode` and `code_mode_only` stay disabled. It reads model and effort from the run's own rollout after
exit, never assistant prose or ambient sessions; missing or unreadable facts stay unknown, and mismatches
remain discrepancies. A run with no new attempt by the agent on its exact assignment gets the
`attempt-missing` settlement warning and review ask, without changing the meaning of `observed-success`.

Only the estate MCP server's tools are pre-approved, in both generated configuration and launch overrides.
Global approval policy stays unset; the server still checks the run principal's authority. The baseline's
MCP list omits approval settings and tool lists, so approval verification rests on the exact generated
configuration and isolation checks, not an independent report of those settings.

Seven builder live runs with codex-cli `0.159.0-alpha.12.1` exercised the selected model at `max`:

| Run and code commit | Observed outcome and its limit |
|---|---|
| First, `6bab07f` | The session reported model and max effort; 1 wall minute and 34,573 tokens were recorded. Every tool call failed with the code-mode host disabled. No attempt or result was recorded. |
| Second, `80423b5` | The first shell command ran, rollout model/effort matched admission, and settlement raised missing-attempt attention. The old audit stopped an outside-workspace read. |
| Third, `42f989d` | The workspace search and brief read ran. The old audit mistook a Python heredoc division operator for an outside write target and stopped the run. |
| Fourth, `8e272de` | The corrected audit warned for opaque Python input without stopping it. The run settled observed-success, with 2 wall minutes and 95,406 tokens; MCP approval under exec's never policy prevented an attempt/result, and no file changed. Missing-attempt attention appeared. |
| Fifth, `531d169` | The cap was recorded before launch, the admitted model and max effort were observed, and usage was 3 wall minutes and 205,767 tokens. Estate-only pre-approval allowed a signed attempt and result. Exactly the permitted `NOTES.md` changed (40 bytes). The commit failed at the sandbox boundary. |
| Sixth, `eb12a8e` | The cap, model at max, usage and signed attempt/result were recorded, and exactly `NOTES.md` changed. The independent repository alone was insufficient: Codex still protected its `.git`, so the commit failed. |
| Seventh, `36c90ba` | On macOS, Codex committed exactly the permitted `NOTES.md` with only its own `.git` added as a writable root. Settlement audited that commit and fetched its branch into the registered clone, whose `.git` remained unwritable by the agent. |

These runs qualify the reported live Codex path: inference at max, ordinary tools, rollout observation,
missing-attempt attention, brief access, the corrected audit and estate-only MCP attempt/result authoring,
and the seventh run's sandboxed commit and audited branch transfer on macOS only.
They do not qualify arbitrary commands, other versions, models, accounts or platforms, Claude Code live
sign-in, provider billing, hard spending caps, compaction/recovery, remote managed policy or acceptance of
an agent's work. Stand-in protocol coverage and the release's three-platform CI remain separate evidence.

FIX-19, retained from 0.7.3, gives each workspace its own repository. Its index, refs, logs and new objects stay
inside its own `.git`; it borrows the registered clone's objects read-only without importing remotes,
configuration or hook templates. Codex adds exactly that workspace-owned `.git` to its writable roots,
never the registered clone's Git administration. Linked or shared Git administration is refused.
The seventh live Codex run committed successfully on macOS; this live qualification is macOS-only.

After recording settlement, the worker fetches the exact audited run-branch head through a disposable
bare view of its objects. Worker Git disables hooks, ambient configuration, non-file transports and
automatic maintenance; it does not load agent-controlled repository configuration. The clone's branch
updates only if its old head still matches preparation. A concurrent move, deletion or creation,
a checked-out destination, a changed workspace head or incomplete scope audit refuses transfer.
Outside-scope commits are retained with their scope warning for review. A transfer refusal leaves the
workspace intact and adds a local `audit-unverified` warning to worker observations, without rewriting
the settlement. The clone's working tree and index stay unchanged; no push or acceptance occurs.

Uncommitted changes remain in the workspace. Reuse requires the selected root and a consistent branch;
changing the root does not relocate or delete a workspace. Preserve committed and uncommitted work before
removing an independent workspace directory. For a legacy linked worktree, preserve it and use
`git worktree remove` from the registered clone before retrying; there is no silent conversion.
Borrowed objects depend on the registered clone: preserve work before removing it or pruning objects
needed by the workspace. The scope audit does not inventory Git administration, prove attribution or
recover unreachable commits or reverted uncommitted changes. See [the software guide](software.md#coding-agents-the-worker-and-its-launchers).

An authorized human can qualify another exact version under RUN-03:

```sh
vericairn worker qualify --launcher codex --by <human principal>
vericairn worker qualify --launcher claude-code --by <human principal>
```

The person must hold the operator role or an operator-granted `qualify` scope. `administer` or `local-engineering` alone is insufficient, and an agent or service cannot qualify. The command uses the installed executable or an explicit local `--setting command=...`, imports only the permitted harness login into temporary isolated state and runs version, flags, tools, configuration, login-boundary and MCP probes. It starts no coding agent or MCP server. A successful signed `harness-qualification` record retains six probe digests and the exact version, with no paths or credential content. Every run still probes locally before intent and immediately before dispatch; a non-baseline version needs an active matching qualification, and the RUN-01 inventory policy must also match. The stock runtime derives that policy only from an inventory admitted by the shipped baseline or an exact current qualification. A host-supplied policy may refuse more but cannot admit an unqualified extension. Qualification supplies evidence, not local model/effort defaults, work authority or vendor attestation. It is machine-local: the local socket and signed loopback are available under the human authority checks; a paired local-network device is refused before probes or records.

From 0.9.5 (FIX-167), an operator can generate a headless sign-in with `claude setup-token` and import it using
`worker configure --launcher claude-code --import-setup-token --account-type pro` (or `max`). The token is entered
at a hidden prompt or on standard input with `--token-stdin`. Only the worker reads the provisioned token. It holds
the bytes to copy them into each run or preflight, the copy deleted afterwards, and in memory for that run's lifetime to
withhold any run of 12 or more of its characters from the run's output and its probes. While the token is provisioned,
the daemon may read it to withhold it from its own log at any time. The worker records, prints and passes on nothing
of those bytes. A run's copy lives in its fresh configuration directory and is removed at settlement.

Every setup-token run requires a format-3 qualification that names the account type as the operator's statement,
including runs using the shipped baseline. Upgrade a format-2 estate to format 3 or use a provisioned credentials file.

In JSON, `worker configure --launcher claude-code` returns `null` when launcher defaults are unset and there is no
setup-token provision. Both that command and `worker configure` include `setupToken` only when a token is provisioned.
The field reports `provisioned`, `importedAt`, `accountType`, `accountTypeSource`, `expiresAt` and any `problem`.

`worker qualify --check --launcher claude-code` establishes the inventory with a temporary copy of the provisioned sign-in,
reports the sign-in form and qualification status of the installed version, and checks the configured model selector for
blocked terms. It needs no principal and creates no record. `doctor` also reports the version difference.
The [CLI guide](cli.md#provisioning-and-checking-claude-code-095) gives the commands.

To revoke a qualification, an authorized human writes a superseding `harness-qualification` with the same launcher, version and probe digests and `status: "revoked"`, using `records new ... --supersedes <id> --body <file>`. `records describe harness-qualification` lists the fields. Requalification is a new record from fresh probes; revoking one cannot revoke a compiled baseline or rewrite historical run admissions. Section 19 describes the machine-local boundary for qualification.

Run choices resolve through the local launcher configuration, roster defaults and role policy, goal defaults and role policy, assignment, then explicit run choices. Restrictions accumulate; later choices cannot relax a model/effort requirement, exact revision, destination, provider, data boundary or currency bound. `worker run` and `goal step` accept `--configuration`, repeated `--execution name=value`, `--input-tokens`, `--output-tokens`, `--context-bytes` and an optional `--context-package` identity assertion. Missing choices, unsupported effort, an unobservable required revision or an inventory mismatch refuse dispatch. There is no ambient model fallback. The intent pins choices, their sources and the admitted environment; observed execution stays separate, with discrepancies and unknowns retained. The [local efficiency adapter](efficiency-adapter.md) is built and disabled by default; selecting it requires operator machine admission of both the adapter and launcher. 0.9.0's release security review covers it.

The worker creates or resumes an independent repository on `work/<work-order key>` unless `--branch` names another branch; `--base` chooses a new branch's base. The measured assignment brief is exported under an ignored `.vericairn` directory, with the complete machine context retained in local run custody. The intent reserves the run's cap before launch; observed usage settles it, and unreported units remain charged at their full cap. An exited harness is not an accepted result. Since 0.6.1, previously recorded settlement facts, including usage, scope and containment, cannot be rewritten. Evidence may be appended and missing facts added only under the record and chronology rules; the ledger retains the first settlement's usage and does not refund it through a later revision. An uncertain run cannot be retried for the same assignment until the original operation identity is reconciled; a new identity is not a bypass.

Write `permittedChanges` as actual relative paths or globs (`*`, `?`, `**`), for example `path:NOTES.md` or `path:docs/**`. FIX-18 refuses a brief with no interpretable pattern before intent. Bare patterns cannot contain whitespace; `path:` admits literal names containing spaces. Prose may accompany a valid pattern but grants no wildcard. Matching is ordinal and case-sensitive on every platform, and `**/` can match zero directories. FIX-10 uses deterministic dynamic programming rather than a regular-expression timeout, and isolates audit checks so an undecidable path check does not discard another check's verdict. The settlement audit compares the physical workspace and the run branch's head and all commits reachable from it but not from the prepared baseline, including merged side branches. Restoring a committed path in the worktree or a later commit, or checking out another head, does not hide it. It reports outside paths and any incomplete audit; missing history is incomplete, not clean. It is not a filesystem sandbox and cannot attribute concurrent changes, see reverted uncommitted changes or inspect commits no longer reachable from the run branch. The inventory and committed-history limits are in `limitations-and-platforms.md`.

Worker spending limits are soft. Wall-time, token and currency thresholds leave shutdown headroom, but a turn or failed shutdown can overrun it. Unknown usage remains charged, and an unobserved or uncontained run retains its reservation. A two-second heartbeat observes the process boundary. Silence on stdout produces an attention ask after `stallSeconds` and a stop request after twice that interval; the default is 600 seconds, with precedence goal, roster, launcher request setting, then default. Stderr and progress claims do not reset it. An ask records attention. The worker itself sends no notification, and an eligible Remote consumer can follow the resulting attention notice. Section 23 describes the additional command, loop and token-rate observations.

Before every agent launch, the custody guard checks every person's key available to the worker's operating-system user, including keys of revoked devices. Launch is refused if any of those keys can sign without its owner's presence, or if the worker cannot establish safe custody. A separate operating-system user can isolate those keys. Secure Enclave custody with presence can enforce a prompt. A custody exception leaves the launch guard in force.

From 0.9.5 (RUN-06), the worker checks what a run can hold, what outside material it reads and what it can send on its own. The three together refuse as `operation.exposure`, or as `operation.exposure-unknown` when a category depends on unknown evidence. The refusal names the contributing sources. The worker also checks unattended device custody available to its operating-system user, including keys for other estates. A key of unknown ownership in unattended custody refuses launch. A sponsor's custody exception leaves the launch guard in force. This applies to both `POST /v1/runs` and an agent dispatch through `POST /v1/goals/{id}/step`.

A launched run signs with its run device where one is bound. The worker selects an admitted agent device created with `devices create --purpose run` when it holds the key. Its local MCP server authenticates to that exact run and device. Brief and triage reach require the binding. Provisioning and admission are explicit operator steps. An estate-reach run without a binding uses ordinary agent signing, whose signatures read as unknown session exposure.

A repository's first baseline uses the history head observed on this machine at registration or release adoption. Later commits need a cutting range review or exact observation of a commit the worker created at settlement for a qualified clean edit run. An eligible review or baseline keeps its local write evidence after the event journal expires. See [checked changes](#28-operator-records-and-checked-changes) for exact rendered record cuts.

A pre-upgrade signed record can have unknown outside-derived provenance when its order relative to a legacy run cannot be verified. A step reading such a record cannot route to a live session. Assign it to a person or use a launched run admitted with those reads. Repository baselines and range reviews cover commits. Where a supported exact record cut is available, the reviewer can clear that record's exposure on the runtime that will use it.

A new run starts from its work branch's committed head in an isolated checkout. Save anything you need from the previous checkout before starting it again. The machine's configured setup command runs again before dispatch.
Agent launch requires workspace contract `vericairn.workspace/2`, including read-only history inspection for the exact head the provider prepares. If the runtime reports `operation.workspace-contract`, upgrade the workspace provider or select the built-in Git provider. A version 1 provider can still prepare a workspace without starting a harness.

`goal step --check` previews routing, the assignment brief, and exposure with a basis. It applies the same signed Git configuration reviews as launch and identifies the sources and risks it could not probe. Supply its basis to the dispatching command to refuse an outdated check before the step acts.

From 0.9.5, execution policies may restrict a run's `toolSet` to `standard`, `read-only`, `edit` or `retrieval` and its `recordReach` to `estate` or `brief`. The worker applies all inherited restrictions. Combining `edit` with `retrieval` gives `read-only`. The worker refuses `toolSet: retrieval` unless the exact assignment brief permits retrieval. It checks the restrictions before intent and again before dispatch.

Claude Code's `read-only` set removes Bash, Write and Edit. In 0.9.5, `edit`, narrower Codex tool sets and retrieval stay refused on shipped launchers. Triage requires a public workspace, no credential or outward effect, read-only tools, and a bound MCP server. Wider triage scope is refused with `operation.triage-scope`.

Use `devices create --purpose run` for an agent's worker MCP device and admit it separately. The worker binds the server to the run, principal and device. Brief reach serves the retained brief, its exact pins and records written through the binding. A bound server refuses calls after the run ends. Settlement and reconciliation remove the local ticket. Resource subscriptions and operator-only tools are unavailable to a bound server. A manually supplied run id alone gives only unbound session access.

**Give each adopted repository its one baseline.** From the runtime that will use the review, run
`vericairn --json sources render-review <resource> --head <commit>` against its registered clone.
Use the exact head captured at registration or release adoption. If you do not know it, start with
the registered clone's current full commit id from `git -C <registered-clone> rev-parse HEAD`.
If it differs, the refusal names the captured commit. Repeat with that commit as `--head`.
A runtime with an already registered clone and no capture cannot establish the baseline in 0.9.5.
This can happen when a machine with a registration made before 0.9.5 receives the upgrade by sync. Use a
runtime that captured the head for work that needs the baseline, and record the review there. A
synced review cannot cut on the machine without the capture. A range review leaves the base and
its ancestors uncovered by that review.
Inspect the repository identity and head before accepting the existing history. Save the returned
`range` and `renderedHash` in a passing review
body with `outcome: "pass"`, a `summary` and `findings` (an empty array when there are none).
Set `independence` to `self` if you authored the resource revision or `operator` if you are reviewing
a resource revision someone else authored. Write it with
`vericairn records new review --by <person> --subject <returned-subject> --body review.json`
using an admitted Secure Enclave presence key on a Mac with no run open for exposure. Render later
commits with `vericairn --json sources render-review <resource> --base <commit> --head <commit>`
and follow the same procedure after reading every patch in the range. A second baseline or a later
head cannot widen the first baseline. A range covers only commits reachable from its head and outside
its base's ancestry. The runtime needs a verified-presence signature and local evidence of the exact
write outside any applicable reading interval. A synced review without that evidence cannot cut.

**Review committed instruction files.** Preview a format-2 upgrade using the target binary and
`vericairn estate upgrade --to 0.9.6 --check`, then apply it as the operator. The run admission report names
the repository, workspace commit, quoted path and hash. Run
`vericairn sources render-review <resource> --head <commit> --instructions` to inspect its committed inventory.
Repeat with `--json` for the file pins and Base64 rendition. Record a passing review of the current repository
resource using the exact `files` pins. Use `operator`, `self` if the operator authored any revision of the
resource, or `independent-person` for a person who is neither an operator nor an author of any revision.
Sign outside applicable exposure intervals with an admitted presence device on the runtime's Mac, or use a
verified Android presence signature through the SDK. Edited instruction bytes need a new review. The
standalone phone instruction-file review and reconciliation workflows are outside Remote in 0.9.6.

The worker checks `AGENTS.md`, `AGENTS.override.md`, `CLAUDE.md`, `CLAUDE.local.md` and
`GEMINI.md` at any depth, including Unicode-folded names and names the workspace volume opens
as those files. It requires reviewed regular files with matching bytes from a commit in the workspace
head's verified ancestry. It audits before and after setup and again at intent and dispatch. Remove
instruction links, directory links that escape the workspace and links whose target type cannot be
verified, including in ignored directories. Correct the setup command if it creates them. Ordinary
file links may point outside the workspace. Choose a readable workspace ancestry without instruction
files, up through the Vericairn home or to the filesystem root when the workspace is outside that home.
The configured Vericairn home and temporary directory may be reached through symbolic links.
Workspace catalogue and Git metadata reads still refuse links below the resolved directories.

An estate upgrading through 0.9.5 receives an operator request for each registered clone based on
its committed HEAD. The migration author signs the first request, including a verified empty inventory or
one recovered on resume. A resumed upgrade checks the exact pins against the registered clones' committed
heads. Once the queue shows the request settled, the addressed operator can run
`vericairn operator done <request-revision> --by <operator>` on the runtime that holds the local review
receipts. A reader can validate a signed closure without those original receipts. Run admission still checks
the review's local write origin and the reviewed commit's ancestry in the workspace.

Closing compares the current committed instruction paths and bytes with the pinned inventory. A branch
switch or other commit with identical instruction paths and bytes leaves the request closable. If the
inventory differs, the refusal names changed, added or removed files. Keep original pins and reviews for
unchanged files and remove pins for deleted files. Record new reviews for changed or new files. Use the
empty inventory entry if all files are gone. The migration author signs the revised inventory with verified
presence. Use `vericairn records new operator-request --supersedes <request-revision> --by <migration-author>
--subject <migration-pin> --body <file>` with the original migration subject. Repair any unavailable
inventory as the request directs. A clone without the local receipts still shows the request waiting on
local evidence. Close where the review was recorded or sign it again here. Reconcile reading intervals
that list the signing device first. A legacy interval with no device inventory can affect every signer.

If you re-save a repository resource with the same repository identity, the original inventory pins
can follow the revision once the same paths, commits and hashes have passing reviews pinned to it.
An upgrade request may be settled while another workspace branch still needs an instruction-file review.

**Choose work the shipped launchers can admit.** Confinement probes are diagnostic in 0.9.5.
Every shipped launcher counts as unconfined. Where a run holds private material and reads outside text, a
sending shell refuses launch. Use an admitted shell-less read-only run for eligible analysis and route the
other work to a person. The [outward-effect checks](#28-operator-records-and-checked-changes) cover the
implemented routes and explain how to review exact rendered material.

From 0.9.4, each run's record shows what outside files and hosts it could reach (`execution.reach`), and the machine that ran it
keeps the secret-bearing paths its operating-system user could read, by path and kind, never content, in
`estates/<estate>/reach/<run>.json` under the Vericairn home, outside the run's own directory. To reduce
what a run can reach, run the worker as an operating-system user that cannot read those paths. See the
[software guide](software.md#coding-agents-the-worker-and-its-launchers).

With `--detach`, a serving daemon supervises the run after the command returns. Otherwise the command waits; Ctrl+C requests a stop. A foreground run must outlive its shell: when no daemon serves the estate, the command's own process supervises the run, and closing its terminal ends that supervision while the harness may run on. For a run that should outlive the shell, start the daemon with `vericairn runtime start` and launch with `--detach`. If a supervising process dies anyway, `worker stop` or `worker settle` settles the run as exited without observation once that process and the harness are gone and nothing was observed for longer than its stall limit: it is charged the usage observed up to its last heartbeat, never more than its cap, its branch is released and its workspace is kept for the next attempt (`software.md` has the rule). Stop or hand over explicitly:

```sh
vericairn worker stop <run> --by <authorized principal> --reason "The operator is taking over." --grace 10
vericairn worker runs
vericairn work takeover <agent assignment> --by <person> --contributor <person> --note "Continue from the latest result."
```

A stop is allowed to an operator, the goal's accountable principal, or the principal that started the run. Request, transmission, acknowledgment, escalation and observed containment are separate facts. The command waits at most 30 seconds for observation and can return before containment; inspect `worker runs` again. A hand-over is recorded by a person: the person taking the step, its goal's sponsor, or an operator. It writes a new assignment carrying the brief and asks every in-flight run of the old assignment to stop. It does not certify those processes have stopped.

**Reconcile reading intervals after exit.** No shipped launcher qualifies for confinement in 0.9.5. A confined reading run lists no devices and closes when the worker records settlement with its observed exit receipt. Key custody alone leaves a reading run's machine devices listed if its shell can reach local sockets or the CLI. Revocation of the pinned qualification restores the intent's machine inventory and reopens any reading interval that relied on confinement to close.

An unconfined reading run stays open after settlement. If the harness is still running, use `vericairn worker stop <run> --by <principal>` and wait. Use `vericairn worker settle <run> --by <principal>` if an observed exit still needs a settlement. Then inspect the recorded evidence. Use `vericairn run reconcile --settled --check` to preview eligible runs, the author of each exit observation and the runtime's process-liveness check. The runtime checks that the worker's recorded processes are gone on this machine, regardless of who wrote the settlement. It compares process identities and start times when the state file records both. A state file from before RUN-06 has no recorded start time, so only the process ID is matched, with a launch-time window to check for reuse. An unconfined agent runs as the same user and can alter the tracking record in the run's `state.json`. The check protects against a crashed or honest worker. A hostile agent or a process that escaped the worker's tracking is outside that protection.

Review the exit observations and use `vericairn run reconcile --settled` for one verified presence check on a device unlisted by every open unconfined run. The runtime repeats the liveness check when signing. The signed observation closes the pinned runs for every reader, including one without this machine's receipts or write stamps. A later run that lists the signing device preserves the earlier closure by pinning it at intent. A reader treats an unrelated listing whose order it cannot establish as possibly overlapping.

On the runtime's Mac, before signing reconciliation, create and admit a qualifying device:

```sh
vericairn devices create --principal <person> --name "Run reconciliation" --custody secure-enclave --presence
vericairn devices admit <new-device> --by <operator> --note "Sign run reconciliation with presence."
```

A paired CLI connection can preview with `vericairn run reconcile --settled --connection <id> --check`. A CLI connection's device has declared presence and cannot sign a reconciliation batch. On the runtime's Mac with the Secure Enclave helper, run `vericairn run reconcile --settled` with an admitted device that verifies presence, created there without pairing using `vericairn devices create` after the runs started and unlisted by every open unconfined run. For the SDK, authenticate as a paired request device for the same person and sign with that locally enrolled presence device through `DeviceSignedRecords.ReconcileRunsWithPresenceAsync`. The runtime also accepts a verified Android presence signature through the SDK when no open unconfined run lists the device. Use the SDK or desktop runtime for reconciliation in 0.9.5. On Linux and Windows, `vericairn devices create` cannot create a presence device. Reading runs stay open until a batch is signed or the runs are reconciled individually.

To reconcile a run individually, confirm that its harness ended and explain how you confirmed it in `reconciliation`. Keep the original subject and recorded facts, and supersede the current operation revision. Authenticate as a paired request device for the same person and use `DeviceSignedRecords.WriteWithPresenceAsync` to sign with an admitted presence device created on the runtime's Mac with the Secure Enclave helper after the runs started. Create it with `vericairn devices create` and make sure it is unlisted by every open unconfined run.

A damaged or incorrectly permissioned exposure receipt clock blocks every record write for that estate. Stop the daemon with `vericairn runtime stop` and close other writers before repairing `<runtime-home>/estates/<estate-id>/exposure-writes/clock`. See "Coding agents: the worker and its launchers" in [Software](software.md) for the commands to correct the mode or restore a trusted backup of the clock without losing write order.

From 0.9.4 (GOAL-11) a person (the one taking the step over, who decides for its goal, or an operator) may hand a step an agent
holds to any principal the roster names for its role, citing the lapse ask with `--basis`; handing it to anyone but a person
requires the basis, and an agent never records a hand-over. The hand-over records the ask as its `basis`.

FIX-12 checks the current holder of the work order for every run, before workspace preparation and again under the write lock before intent. A new run on the old assignment is refused whether named explicitly by `worker run` or supplied by `goal step`, without an intent or budget charge. This closes the hand-over gap without treating a stop request as observed containment.

Worker launch and `goal step` are refused over the local-network profile; stopping a run is available there under the same authority rules. The full launcher settings, credential isolation, containment and scope-audit limits are in `software.md`; the platform summary is in `limitations-and-platforms.md`. No MCP tool launches or stops a worker.

### Who can stop a run, and the stop drill (0.9.4)

You, as an operator, can stop any run; so can whoever decides for the run's goal and the principal who started it. Stop one run with
`vericairn worker stop <run> --by <you> --reason <why>`, every run of a goal with `vericairn goal pause <goal> --by <you> --stop-runs`,
and every standing agent's runs at once with `vericairn goal pause --standing --by <you> --stop-runs`. A stop is contained only when
the worker observes the run's whole boundary exited.

From 0.9.4 (OPS-21), you know how long that takes before the carrier runs your work unattended: `vericairn worker drill --by <you>`
starts a scratch run on the runtime's machine that ignores the stop it is sent, stops it as `worker stop` does, and records the
milliseconds from the stop to the observed containment and to the run's last write as a `stop-drill` verification of the estate. A
run not contained within the drill's limit (60 seconds by default) fails the drill, and the failure stays in your attention until a
later drill on the same machine passes. A recurring duty runs the drill before the carrier's unattended qualification and monthly
after, and your attention shows each occurrence as it comes due. See [who can stop a run](software.md#who-can-stop-a-run-and-the-timed-stop-drill-094).

### Command audit and settlement in 0.8.0

FIX-24 recognizes whole-home recursive copy, archive and sync sources, credential-helper actions
after their options, and additional outside write forms. Home-root listings, including recursive
listings, and per-clone `live.db` reads remain warning-only unless an independently recognized
credential target is present. Recognized credential access and outside writes request containment;
ordinary outside reads, network attempts and unverified effects remain warnings.

FIX-26 permits location-only home reads and matches the harness's own tools only to native identities
in its admitted inventory. This behavior belongs to the running worker. A worker from 0.7.3 keeps its older audit and tool inventory even when it
builds sources from 0.8.0. Ignored build output and
untracked worker brief exports are excluded from settlement's file inventory; tracked files and
other untracked changes still count. Committed history remains separately audited. A complete
committed audit can retain the branch for review when the file inventory is incomplete. Timed-out
checks retry once; a credential check that still cannot finish requests containment.

FIX-25 removes a newly prepared, unused workspace after pre-dispatch refusal only when its complete
inventory still matches preparation. Reused, changed, concurrently used or incompletely inspected
workspaces are preserved with a warning. Windows opens use extended paths for the longer staging
name. This is guarded cleanup, not permission to delete work that cannot be proved unused.

FIX-28 publishes complete run-state and stop-request files before readers see them, coordinates
Windows readers and replacement writes, and keeps supervision alive through observation failures.
Unreadable observations remain unavailable; they never become proof of exit or absence of a stop.
A published stop request remains recorded even if its confirmation cannot be read.
The SDK also checks elapsed time when enforcing client deadlines. These corrections do not establish
new live-harness or native-platform qualification. The audit observes reported invocations, may run
after an effect, and cannot enforce credential isolation. See [software](software.md) and
[client operations](client-operations.md).

### Command audit and settlement in 0.8.2

FIX-34 removes quoting as a POSIX shell does before the workspace test, so a partly quoted
path such as `''"$HOME"/x` or `..''/x` resolves to the path the shell would use. `dash`, `ksh`, `mksh`,
`ash`, `yash`, `posh` and `eval` have their inner commands inspected. A program the captured environment
cannot resolve (`$RUNNER`) or a shell with another syntax (`fish`, `csh`, `tcsh`, `nu` and others)
warns with `audit-unverified`, and its `-c` body is still read. A recursive copy, archive or sync of the
home's `estates` directory, of one estate's directory or of one clone's directory is critical, like the home
itself; copies inside a workspace under an estate's `workspaces` directory are not. Commands a
script file runs, earlier shell functions and aliases, programs reached through a changed `PATH`, and
unclassified programs whose operands look like workspace paths still give no signal.

FIX-35 makes settlement exclude only what the run's starting ignore rules exclude: the base commit's
committed `.gitignore` files and the `info/exclude` captured before launch. An ignore file the run
changed or added, or a changed `info/exclude`, is never applied and counts as a change outside the brief.
A nested repository anywhere in the workspace, even under an excluded directory, marks the audit incomplete.
The running worker governs these checks. A worker from 0.8.0 keeps its older audit and settlement.

### Runs of a flow (0.9.2)

A run is a goal whose plan names a [flow](templates.md#flows-092), the subject it serves, its own configuration and,
optionally, the step it ends at. Its work is one ordinary work order, and each work or review step of the flow is an
assignment of that work order naming the step. Propose and activate a run as any goal; `--flow` reads the flow's exact pin
from the templates this runtime offers, and `--subject` binds each field of the flow's subject by its kind:

From 0.9.5 (FIX-166), routing creates a step's permitted changes from its declared paths, the goal's repeatable `--flow-path`
patterns and the `path:` entries of the run's work order. The brief's patterns must fit each supplied list. Choose compatible
lists and declare a narrower pattern where they overlap. A run that leaves an agent work step without an interpretable pattern is refused at
proposal and activation with `flow.permitted-paths`. `goal step --check` previews the next step and its permitted changes
without signing, recording or dispatching.

The work order's `path:` entries are read from the revision the goal's plan names and from every later revision of it, so a
later revision narrows a run's paths and never widens them. When the named revision has no `path:` entry, a later revision's
entries grant nothing. To widen them, or to give them first, revise the goal to name the new revision. A later revision that
drops every `path:` entry withdraws nothing: the run keeps the named revision's paths until the goal names another. A step a
person carries, or a reserved one, needs no pattern, and its brief carries the work order's prose, never a pattern. A run
started directly on a step's held assignment is refused with `flow.permitted-paths` unless its brief is within the step's
current paths. FIX-179 applies these typed path rules to standing occurrences.

```sh
vericairn goal propose --by <sponsor> --title "Release the song" --objective "Produce a song and release it." \
  --done '{"type":"release","subject":"<product id>","fields":{"status":"published"}}' \
  --work-order <work order id> --budget wallMinutes=120 --budget attemptsPerStep=3 \
  --flow example/song@1.0.0 --subject product=<product id> --subject version=1.0.0 --subject tracks=intro,outro \
  --flow-option step.shorts=off --until master
vericairn goal activate <goal> --by <sponsor>
vericairn goal show <goal>
```

Use `goal show <goal>` after activation to confirm the goal is active and see its position before the first
`vericairn goal step <goal> --by <sponsor>`. From 0.9.5 (FIX-190), a step routed to a person can record its
assignment and ask in the same second as the proposal and activation.

When validation refuses a `goal step` batch, it records nothing. After you address the findings, it is safe to
retry the command. Like `records new`, `goal step` prints the findings in its output, including each finding's
code, location and message. With `--json`, standard output carries them in the `findings` array.

`goal show`, the API's goal read, the SDK and the MCP `goal_get` and `goal_progress` tools give the run's position from the
records alone: each step, once or once per instance under `each`, with its state and why, and each item it declares with
its own state: `satisfied`, `missing`, `unproven` (its producing record does not show the declared provenance), `unverified`
(a named verification does not pass at its exact hash), `in-review`, `stale` (it changed after its review) or `off`. A step is
`done`, and closes, when its done predicates hold and every required item, and each optional item its configuration leaves on,
is satisfied; an item that changes after its review reopens it. A step is `stale` when an input it used changed after use, so
it reruns under its recovery once what it waits on is done; `blocked` while an earlier step it waits on is not done,
naming every failing precondition, trap and due time; `in-review` while an item awaits its review, or a result awaits one
before another attempt; `stopped` while a person holds its role or its assignment, it is a reserved act, or a watch passed
its limit; `next` when an agent carries it; and `off` when the run's configuration, its `until` step or an unentered branch
leaves it out, or, from 0.9.4, when it is skipped: the operator dismissed the request of an optional reserved step, which
reads `off` as skipped ([stops](#stops-and-their-surfaces-092)), and an optional step that takes its input from a skipped step
is skipped with it; and, from 0.9.4, `unsettled` in a run its sponsor closed
([closing a run](#closing-a-run-094)). From 0.9.4 (PROC-19) a step is also `off` when a decision did not take the path that leads to it, or into its branch, or took a
path that ends the run, and every step that waits only on steps a decision turned off is off with them
([decisions](#decision-transitions-094)); a step an estate policy requires and a required reserved step never are. From 0.9.4 (FIX-142) a step done by its done predicates alone, each a count of
at most none, such as no living document due, counts only once every step it waits on is done: before then its predicates hold
only because nothing is there yet to count, so it reads `blocked` and says so. The configuration is the flow's defaults, the estate's, the flow's domain's and the product's
`template-defaults` for the exact flow pin, then the goal's options, the narrowest winning; the position names each value's
source. From 0.9.4 (FIX-146) a run keeps the configuration resolved when its current revision was activated: `template-defaults`
recorded later apply to new runs and to the run's next revision, which its sponsor signs and activates, and change none of a
running run's steps; a revision that has not been activated reads them as they stand.

From 0.9.5 (FIX-191), a step routed to a person can record its assignment and ask in the activation second even if
the activation's explicit ULID encodes a date past year 9999. If too few identifiers remain to order both records
in that second, `goal step` reports a `record.id-order` finding and records neither.

The [starter flow's worked example](templates.md#the-starter-flow-094) gives the scheduler a repository-relative grant in the work
order's scope. The DOCS-51 replay supplies that grant separately with `goal propose --flow-path`. The operator stores the exact
appointment file in the estate and the person's review pins the result by hash. After a revision, run `goal step` to ask for a fresh
review and close the old ask separately. The replay inspects the revised approval and restores it under a second Vericairn home.

From 0.9.4 (PROC-18) each step's timing contract decides when it may start: instantly, after a delay, at a time, on a
schedule, within a window or on an event, as the flow declares it and a venture configures it through `template-defaults`
at the estate, the product or the goal, the narrowest winning, a timing the flow fixes, such as an embargo, never changed
([templates](templates.md#flows-092)). Its due time is computed from the records and the runtime's clock, never an author's
claim, and shown before the step runs: `goal show`, the API's goal read and MCP `goal_get` give each such step's `due`, when
and why, its timing and zone, its deadline and a missed-time rule it took; status gives each run's due times, and Workbench
and Remote list them. A step not yet due reads `blocked` and says when it is due; one whose window is closed says when it
next opens. A reserved act at a time, other than one under a `due` time as before 0.9.4, is armed once what it waits on is
done: its request reaches the operator ahead of its time, and the operator's act recorded before then, such as arming a platform's scheduler, which is the act itself, counts
only once the time comes and only while its author still holds the act then. A step that misses its deadline before it is
taken takes its rule: `late` runs it late, `skip` skips an optional step from the deadline, and `attention`, the default,
stops it with required attention of kind `missed`, an ask to the sponsor; once the ask is answered, it runs once, late. A
reserved act that misses its deadline stays with its request to the operator, which says it is late. After downtime a step
whose deadline passed while nothing took it runs once in the same way, never once per missed time. In 0.9.5, take a due step
with `goal step` or a script that calls it.
Once DESIGN-45 is built, its destination states record a publication saved on a platform's scheduler or due locally.

The same records give the same position on every machine at the same time (due times and watches read the clock);
a machine that cannot resolve the flow shows the goal, says so, and takes none of its steps.

`goal next` routes each ready work or review step by its role through the goal's roles, its roster or the estate's, exactly
as a work order's step is routed, from the assignments and asks of that step alone. `goal step` then takes one step per
command: the first, in the flow's order, whose route acts. An agent's step is an assignment of the run's work order naming
the step and its instance (`step: {key, instance}`), stored with its run's intent after the worker's preflight, on the branch
`work/<work order>-<step>` by default; a person's is an assignment and an ask. The assignment's brief pins each input the
step takes by type, id and hash, lists each item with its provenance, evidence and review, carries the step's role brief and
recovery, and prohibits what the goal's constraints, the reserved effects and the flow's `never` lines prohibit. A result or
an operation may record its own `provenance` (its inputs by hash, provider, tool and settings) where an item requires it. A
person can take over a step an agent holds with `work takeover`, which carries the same step and pins. A step of a role the flow marks `person` never reaches an agent. A review that clears a step
is a `review` record whose subject names the item's exact hash (a result's for a file), by a principal other than its author
and the step's own holders, with the item's independence and of its reviewer role: a principal the role names, or for a
review that names none a principal of the estate's `reviewer` role or an operator, or the contributor of a review assignment
of that item ([hand-offs](#hand-offs-reviews-and-failure-routes-092)). In this build such a review is an operator's or an
agent's. A review step closes only on a review by a principal its role names, through the goal's roles or the roster, or by the
contributor of its own assignment. A verification an item names is a `verification` record of that exact subject that
passed. Evidence is any passing verification of the exact subject by the declared method, whoever recorded it, the item's
producer included; independence is what an item's review requires, not its evidence. A provenance that names a principal
holds only for a principal of this estate.

`goal step` never dispatches a reserved step; it stops, waiting on the operator, and no grant in this build lets an agent
carry it. From 0.9.2 `goal step` records the step's operator request instead (see
[stops and their surfaces](#stops-and-their-surfaces-092)). Nor does it dispatch an `operation`, `decision`, `effect`,
`exchange` or `flow` step: each counts once its done predicates hold, recorded by whoever carries it. In this build an
exchange's export and intake are not executed, an effect has no API or browser route, and nothing takes a run's next steps
automatically; a person carries them. A step with no available principal is reported rather than asked of the sponsor.

### Hand-offs, reviews and failure routes (0.9.2)

Each step hands on exact outputs and the next step pins them. A step's assignment pins each input by the record that carries
it, and its brief names each one as handed on: a file by its name and content hash in the result that carries it, a record by
its id and hash. When an upstream output changes after a step used it, that step is `stale` and reruns from a fresh assignment
that pins the new version; the earlier assignment, attempts and results stay recorded.

An item is handed on only after its review. An item of a work step that declares no review, in a step that declares none,
takes an `independent` review when it feeds a reserved step or leaves the estate, through an `effect` or `exchange` step or a
step whose items do; a configuration of the flow's `review` option never lowers it. A work step's review is a routed step; an
item of another kind of step is reviewed by whoever carries the step, with a `review` record of its exact hash. `goal next` lists
it as `<step> review`, routed to the reviewer role the item names, or to the estate's `reviewer` role. Each candidate must meet
the review's independence against the step's authors, who are the contributors of its assignments and whoever recorded an
attempt or a result under one. An author is never offered a review that is not `self`. A `person` review goes only to a
person, an `other-harness` review only to an agent on a harness none of the authors used, and a person without the operator
role is not offered one, since only an operator records a review of another's work as a person. A review in a role the flow
marks `person` is a person's: an agent the roster names in it is never offered it and its pass never clears the item; its findings
or failure count only when it also judges the step another way, as a holder of the estate's `reviewer` role. `goal step` assigns the
review as an assignment of the run's work order whose `step.review` names the items and the exact subject that carries them.
An agent reviewer gets a run of its own, counted against the review's attempts, and a person an assignment and an ask. The
record type refuses a review assignment to an author, to a principal its independence does not admit, or of a subject that
does not carry the items. A pass by its contributor at that hash hands the items on. Findings send the step back to its author
for another attempt, and a review that fails it takes its failure route. Findings and failures count only from principals who
judge the step: an operator, the reviewer roles of its items and of review steps that review it, and its review assignments'
contributors.

Retries go by outcome, within the goal's `attemptsPerStep`, which counts every agent run of a step's work across all of its
assignments, so that a fresh assignment never starts the count again; a review's runs count apart.

- An uncertain effect stops the step for its sponsor until it is reconciled by reading. That is a result naming
  `unresolvedEffects`, a run of its work left `uncertain`, or, for a step carried by its action, an `operation` its done
  predicates read left `uncertain`. It stops the step even when the step is stale or reopened, so nothing reruns it first. A
  result with unresolved effects closes nothing; revise it without them once each effect is settled. Until then the record type
  refuses any run of the step, on any of its assignments and however it is started (`operation.unreconciled`).
- A run that fails with no result recorded since backs off before the next one. The wait is a minute after the first failed
  run, doubling with each failed run in a row up to an hour, and the step shows `blocked` until then.
- Findings start another attempt by the same holder.
- A failed step, one whose latest result is `blocked` or `abandoned` or whose review fails, takes its failure route. A route to
  an earlier step reopens that step, which reruns from a fresh assignment, and the failed step reruns once it is done again. A
  route to a branch enters the branch, and reopens its steps from the failure even when they ran before, so a branch entered
  again runs again; once they are done the run returns to the branch's `returnTo`. A stop, the route of a step that declares
  none, stops it for the sponsor, and so does a route that cannot move because the step it returns to is off in this run.
- When a step must run again and its work has had every run its attempts per step grant, its retry budget is spent and it
  stops for the sponsor.

Each of these stops is required attention. `goal next` routes it to who decides for the goal, its sponsor, as the route state
`attention`, and `goal step` records one ask about the record that raised it, with a recommendation, and dispatches nothing for
it. Only what depends on the step waits, and the run's other steps go on. While the ask waits the route is `asked`; once a
decision answers it, it is `answered` and is not asked again. The step goes on when its records change, for example when a
person takes it over with `work takeover`, a result is revised, or a revision of the goal grants more attempts and is activated.
Two kinds of attention hold the whole run instead: the goal's `limits.consecutiveFailures` reached by failed steps in a row,
and an evaluation that judges a condition impossible. `goal step` asks the sponsor once and dispatches nothing more until a
decision answers the ask.

`goal next` and `goal step` hold these stops, the backoff, a failed step's route and the run's own attention. A run started
directly with `worker run` is the starter's explicit act and is not held by them; the record type still refuses one beyond the
step's attempts per step or while an effect of its work is unreconciled.

A role may name the estate's own copy of its brief, a file such as `docs/roles/writer.md`, in the flow's `document`. Each
brief for the role then names that file and its content hash and says whether a living document declares it and whether it is
due. The file is read only when it is a plain file of one byte to 1 MiB with no link on its path; a link, a directory, a device,
a FIFO or an empty file is not read, and the brief says so and keeps the flow's own brief. Declared and due at level `refuse`, it holds as `blocked` each step of the role that is still to be briefed, unassigned or
to rerun from a fresh assignment, until a revision or a review clears it; a holder already briefed goes on.

`goal show` and `goal next` show all of this. Each step lists its attempts under every assignment, with their results, and how
many runs of its attempts per step it has used. They also show its reviews before hand-off, its required attention, the
failure its latest work stands on, and whether it reruns from a fresh assignment. A run lists its own required attention.

### Stops and their surfaces (0.9.2)

A run stops for a person only where a person holds a step's role or an item's review, where a step is a reserved act
(`accept-release`, `publish`, `spend`, `use-credential` or `security-review`) with no grant in force within its bounds, where
required attention arises, and where the run is complete and the goal is ready to accept. No grant of a reserved act takes
effect in this build, so every reserved step waits on the operator.

A reserved step waits on the operator as an operator request. When the step is next, `goal next` routes it as `request`, put
to the first person with the operator role that its role names, else the goal's sponsor when the sponsor is one, else the root
operator. The request carries the step's exact command: its declared `action` with each placeholder bound from the records as
they stand then ([templates](templates.md#flows-092)). The command is computed only then. A later reserved step, still
`blocked`, shows none, and nothing stores one ahead. Whoever takes the run's steps runs `goal step`: an operator, the goal's
sponsor when the sponsor is a person, or a principal with the `local-engineering` scope. It records the request and dispatches
nothing: no assignment, ask or run. The request's `flowStep` names the run's goal, the step and its instance. Its subject is the
run's work order, and its one content item is the command. A `publish` step's request is of kind `publication`. The request
grants nothing.

```sh
vericairn goal next <goal>
vericairn goal step <goal> --by <operator>
vericairn operator list
```

A request is delivered on `operator list`, status and required attention only while it is due. It is due while its step waits
on the operator, it carries exactly the command the records give now, a principal who takes the run's steps recorded it, and
no earlier request carries the step. When the records change before the operator acts, the request is withdrawn from delivery.
For example, a new master that an input of the step takes makes the step wait again on its review, or changes the command.
Once the step is next again, `goal next` routes it as `request` again. `goal step` then revises the request to carry the new
command when the same principal recorded it; otherwise a new request carries the step. `operator list` and its JSON's
`withdrawn` name each open request that is not delivered, as `withdrawn` or `settled`, with why. Each stays open until its
operator closes it with `operator done` or `dismiss`.

The step is done only from the records of the operator's own act. Its done predicates and any record item count a record only
when its signatures are authentic and its author was a person with the operator role when it was made; a result counts only
on the same terms. A record's claimed author, an unsigned or altered record, and an act made before its author became an
operator never count, while a past act of an operator whose role was later revoked still does. Under a charter where
signatures are optional, the operator therefore signs a reserved act. A reserved step's done predicates name no `state`, which
other records decide. Closing the request does not complete the step, and neither does an agent's record of the act nor an
agent's close citing the operator's words; the step's reasons name each record that does not count. Once the operator's act
is recorded, the request is `settled` and no longer delivered. A request the addressed operator closed with their own signed
close, while its command still holds, is not made again (route `closed`), and the step waits for the act's record. Any other
close, an agent's among them, leaves the step's request due again. From 0.9.4 (FIX-142) the operator's own dismissal
(`operator dismiss <request> --by <operator> --reason <text>`) of the request of an optional reserved step done by the operator's
close of its request, carrying the command the records give now, settles the step as skipped: it reads `off`, its reason naming
the request, when it was dismissed and the operator's reason, and the run goes on without it, with no revision of the goal. A
required step, or an optional one an estate policy requires, is never skipped: its dismissed request stays `closed` and the step
waits for the act's record. The dismissal of the request of a step done by any other record skips nothing. From 0.9.4 (FIX-144)
a step after a skipped one, whether the operator dismissed its request or a goal revision turned it off, is asked only from
then: a close of the later step's request made while it waited never counts, and one made after does. An optional step done or
dismissed before a revision turns it off was settled then, so the steps after it keep the closes made since. From 0.9.4
(FIX-146) a step whose optional item a revision turns off counts as done from that revision, unless the item was satisfied
before it, so the steps after it are asked only from then; a step counts as done only once the reviews and verifications its
items take are recorded; and a revision that changes the run's `until` step asks every step again. A request recorded by a principal who does not take the
run's steps is never delivered. A reserved step whose input changed after it was done waits on the operator again, with the
command the records give now. A step request's recommendation and other prose are the requester's own: `operator list`,
status and attention show the checked command first and label that prose as not checked.

Every surface shows a run's stops the same way, from the records:

- status: its text, read now, and the canonical JSON's `runs` when there are runs, each with its goal, flow, steps done,
  next steps and `stops` as of the newest record (`asOf`), so the canonical document never depends on when it is read, and
  from 0.9.4 each timed step's due time (`due`);
- `goal show` and `goal next`: the position's `stops`, and for the reserved step that is next its `command`;
- the API's and the SDK's goal, next and status reads, and the MCP `goal_get` and `estate_status` tools;
- Workbench's home, from canonical status with its as-of time, and its Goals workspace, read now;
- Remote's Attention, from canonical status with its as-of time.

Each stop names the step, or `<step> review` for an item's review, `the run` for the run's own attention and `the goal` for its
acceptance. It says why it waits (`person`, `reserved`, `attention` or `accept`), who it waits on, how it reaches them, and for
a reserved step that is next its exact command. Only a live read shows that command: human status, `goal show`, `goal next`,
the Goals workspace, `operator list` and attention, which read the real clock. Canonical status and a hand-over package, which
trust each record's claimed time, show the stop without it. A stop reaches its person in one of these ways:

- `due`: the next `goal step` delivers it, as an assignment and an ask, an ask, or an operator request;
- `delivered`: its assignment, ask or request waits on the person;
- `closed`: its ask was answered or its request closed, and it is not asked again while that holds;
- `queued`: three stops of the estate's runs already reach that person;
- `outside`: `goal step` does not carry it, so nothing is recorded to reach the person in this build. That is an effect or an
  exchange a person carries, a watch past its limit, a step no one is named for, or the goal's acceptance.

At most three stops reach one person at a time across every run. Those already delivered count first; then each due stop in
the flows' order, the earliest position in its flow first and, at the same position, the older run first. `goal next` routes a
fourth as `queued`, and `goal step` dispatches nothing for it until one of the three settles: the person answers or carries it,
or its request is settled or withdrawn. Remote shows the stops as canonical status gives them. It answers asks as before, and
it carries no reserved act out; neither Workbench nor Remote offers an action on a stop.

Remote also displays exposure stops from its latest status observation, with the exact operation and operator request,
the reported reason and the exposure facts. It also shows open reading intervals and identifies stops that could not
be rendered. A stop clears after the addressed operator records a valid completion of the exact request or a valid
terminal operation revision. Either change requires an authentic signature, verified presence and a clean origin
observed by the runtime. The same checks govern a revision of the displayed request. Revisions that fail these
checks leave the stop visible. The original stop stays visible through divergent revisions and duplicate findings,
including when duplicate identifiers leave the request or operation line unreadable. Reconcile the line before reviewing
a close or terminal revision.

### Closing a run (0.9.4)

A run that will never complete, such as a release whose listing will not be confirmed or whose publication the next version
replaced, is closed rather than left incomplete (FIX-143). Who decides for its goal closes it: its sponsor when a person, or an
operator for a goal an agent or a service sponsors, and only a person. An agent's close is refused, and a closing an agent writes
around the runtime counts for nothing (`goal-status.closer`).

```sh
vericairn goal close <goal> --by <sponsor> --reason "Nothing else remains of this release." \
  --step-reason "mcp-registry=The registry listing is retired for this product."
vericairn goal accept <goal> --by <sponsor> --statement <text> --reason <text>
```

`--reason` gives every unsettled step a reason, and `--step-reason <step>=<reason>`, repeatable, gives one step its own, the
step named by its key or `key[instance]`. Every step that is neither done nor off needs one. A step reason that names a step
that is done, off or not in the run is refused, with every other refusal at once, before anything is written. The close records
a signed goal-status of `closed` whose `unsettled` names each of those steps with its reason
([record format 3](record-format-v3.md#closing-a-run-094)). `goal accept` takes the same options and then records the closing
and the acceptance together, as one batch, refused when either would be; its presence prompts announce both.

A closed run reads closed in `goal show`, the goal reads of the API and the SDK, the MCP `goal_get` and `goal_progress` tools,
and status. Its position names the goal-status that closed it and how many steps it left unsettled, and each of them reads
`unsettled`, first with the closer's reason and then with what it waited on. An unsettled step never counts as done, and the run
is not `complete`. A required reserved step, such as `publish`, reads not done with its reason, and its command is no longer
shown. A closed run has no stop and raises no attention, `goal step` dispatches nothing of it, and its open requests are
withdrawn. Status lists a closed run, with its unsettled steps and their reasons, until its goal is accepted or stopped.

Closing is neither acceptance nor stopping. The goal's status is `closed`: it may still be accepted on its evaluation, or
stopped, which abandons it, but it is never activated, paused or resumed again, and it is not closed twice; a revision of the
goal starts a new run. The run of an achieved goal that was left incomplete can be closed too, to record why.

### Decision transitions (0.9.4)

A decision step may end in a decision among named paths (PROC-19, [templates](templates.md#decision-transitions-094)): each path
leads to a later step, an earlier work or review step, the step itself, a branch, another flow or the end of the run, and one
decision takes one path or, where the flow allows, several that meet at their join. The phase gate is one predefined set of
paths: go, recycle, hold and kill.

Who decides is declared by the flow, and a venture may choose another decider where the flow allows, by `decider.<step>` in
`template-defaults` at the estate, domain or product or in the goal's options, the narrowest winning:

- **A rule** decides from the records as they stood when the step was ready or due: the first rule whose record predicates all
  hold takes its path, else the default path. The run shows that decision pending, with its path, and `goal step` records it,
  signed by who takes the step, as an observation of kind `flow-decision` naming the path, the rule that matched and every
  record it read by id and hash. The run and validation evaluate its rules again as of the round's start over only the records
  it names, each at its hash: the rule it names must hold and no earlier one, and a default only where no rule does; one that
  does not hold counts for nothing, and validation reports it. No later record changes a decision that holds. When it is
  written, the runtime also refuses one that leaves out a record its rules read, or whose rules do not hold with the derived
  states they name, such as a work order's status, read then; after that a change of such a state never invalidates it or
  blocks another write. One written around the runtime that fails either counts for nothing: the round stays pending, and the
  step names the record and why.
- **The step's role**: `goal step` routes the step as any step, an agent routed and a person assigned and asked. The principal
  holding the step's current assignment decides with `goal decide`, or an agent with the MCP `goal_decide` tool, which records
  the result of that assignment with the paths, the reasons and the evidence by hash, signed by its own device:

```sh
vericairn goal step <goal> --by <sponsor>
vericairn goal decide <goal> --by <approver> --step gate --path ship --reason "The lyrics passed their review." \
  --evidence result:<result id>
vericairn goal step <goal> --by <sponsor>
```

- **A rule, then the role**: the rule's decision is recorded when one of its rules holds; otherwise `goal step` records that no
  rule held, an observation of kind `flow-decision` with the rule `none` and the records read, and then routes the step to its
  role; no rule's default is taken. The round's kind is read from that record, never from the records as they are now. Until it
  is recorded no principal's decision counts, and `goal decide`, reaching such a round, records it first in the same batch as
  the decision.

Each round takes one kind of decider: a rule's decision in a round in which a rule held when it began, a principal's otherwise,
or the default a deadline takes; a decision of the other kind counts for nothing in the round, whenever it is dated. In each
round the first decision that stands is final; a further one counts for nothing, and validation reports it. A new round
begins only by the flow's own course: a path back once its step is done again, a hold, or what the step waits on done again. A
decision under a displaced assignment counts for nothing. The decision is the step's item of kind decision, and it is distinct
from the estate's decision records, which stay the operator's. A flow may require a person (`person: true`), a decision the
operating-modes design never delegates (`undelegable`) is always a person's, and so is one in a role the flow marks a person's:
routing passes over the role's agents, and an agent's assignment of the step and an agent's decision are refused. An agent's
decision takes effect only once the review the transition names passes, by a principal the run names for the review's role;
findings send it back to its decider, and the re-decided path counts once. A deadline under the step's timing takes the default
path, recorded by `goal step`, or, under the `attention` rule, asks the sponsor, and a decision recorded after it, whatever path
it takes, takes effect only once the sponsor answers. A decision only a person makes never takes a default at its deadline: the
flow's contract refuses it, and the deadline only asks the sponsor. A deadline's default counts only when recorded at or after
the deadline the run derives, so none replaces a decision that stood by the deadline. A path back to
an earlier step returns the run there, and the return stays made: that step runs again from a fresh assignment, and the decision
is asked again once it is done again; past the path's limit, counted by the decisions that took it, one a round, the sponsor is
asked, and once the ask is answered the path is taken once more.

Choosing a path performs nothing reserved, and it never turns off a step an estate policy requires or a required reserved step:
`goal decide` refuses such a path (`flow.decision-protected`, naming the step), validation reports a recorded one, a rule's
among them, and the step stays on; a flow whose rule or deadline could take a path away from a required reserved step is refused
when its template is recorded. A
reserved step a path leads to still stops for the operator with its exact command, whoever chose the path. `goal show`, the
API's goal read, the SDK and MCP `goal_get` give each such step's `decision` (its state, `pending`, `held`, `in-review`,
`taken`, `returning` or `attention`, the decider in the run, and once decided its paths, who decided and when, why and the
evidence or the records read); status gives each run's decisions, and Workbench and Remote list them. In Community the chosen
path is taken when `goal step` is called; the carrier that takes it unattended in Standard and Pro is GOAL-10 (0.9.7).

### Standing agents (0.9.4)

From 0.9.4 a standing agent keeps working on a subject between the runs you start. It is a stewardship goal whose plan carries
`standing`: a flow that declares the trigger kinds it uses and one routed work step, the subject it binds, its triggers, its caps per
period, an until time and, optionally, the runtime that dispatches it unattended. Each occurrence a trigger makes due is carried as
one assignment of the goal's one ordinary work order, which names the occurrence. A flow, a trigger and a proposal grant nothing;
your activation grants its budget, as for every goal.

From 0.9.5 (FIX-179), an occurrence's assignment takes its permitted paths from the flow step's `paths`, the goal's repeatable
`--flow-path` patterns and the `path:` entries in the work order revision named by the goal. Each supplied list limits the
brief, and later revisions of the order can only narrow its paths. Goals recorded earlier keep using their explicit `path:`
entries within those limits. Proposal, activation, resume and dispatch to an agent refuse with `flow.permitted-paths` when no
interpretable pattern fits. `goal show`, `goal next`, `goal due` and `status` warn when an active standing goal lacks matching
paths for an agent. For an order with only prose in `scope`, set paths on the step or goal, or revise the goal to name an order
revision with explicit `path:` entries.

A held assignment must fit the current paths before it can run, and `goal next` reports when the next assignment no longer
fits. An eligible person can carry it with `work takeover`. If the brief already carries path patterns, a goal revision can
clear the path refusal by supplying typed declarations that cover all of them.

```sh
vericairn goal propose --by <you> --kind stewardship --standing example/researcher@1.0.0 --work-order RES-1 \
  --title "Research the widget" --objective "Keep researching the widget." --done '{"type":"work-order","fields":{"key":"RESEARCHED"}}' \
  --subject topic="the widget" --budget wallMinutes=30 --budget attemptsPerStep=2 \
  --trigger '{"key":"monthly","kind":"schedule","unit":"months","every":1,"firstAt":"2026-12-01T00:00:00Z"}' \
  --trigger '{"key":"asked","kind":"request"}' --period runs=4 --period wallMinutes=120
vericairn goal activate <goal> --by <you>
vericairn goal due <goal>
vericairn goal step <goal> --by <you> --repository <repository id>
```

Five trigger kinds make occurrences due: `schedule` (days of 86,400 seconds or calendar months from a UTC anchor; ticks missed while
nothing carried them coalesce into the latest), `duty` (each occurrence of a recurring duty that its policy owes, under the duty's
own identity, so that two agents never both carry one deadline; the duty stays due until its own evidence discharges it), `event`
(each record of a type and filters recorded after the trigger was activated, never the agent's own), `condition` (once for each new
set of records a predicate reads while it fails) and `request` (on demand, `goal step --occurrence request`). Each occurrence has a
key: the goal's identity, the trigger's key, the trigger's revision and the item. A revision of the goal that keeps a trigger as it
was keeps its keys, so renewing an agent never carries an occurrence twice; a changed trigger starts keys of its own.

`goal due` lists what is due at an explicit time, this machine's clock by default, with each occurrence's state, the period's spend
and what defers the rest. `goal step` evaluates again from the records, never at a time later than the runtime's clock, and carries
one occurrence per command: the one you name with `--occurrence`, a request, or the oldest due one. An agent's run works on a branch
of the occurrence's own; a person's occurrence is assigned and asked, as a step is. A script of yours may call `goal step` on any
schedule: it acts with your principal's authority and under the same keys and caps, and stays Community; unattended dispatch is the
carrier's.

A key holds one assignment, whoever records it: a second assignment of the same occurrence, `records new assignment` included, is
refused (`standing.duplicate`), unless a person takes the occurrence over with `work takeover`, and a revision of an assignment
keeps its occurrence. Where two clones each recorded one, `status` lists both among its reconcile tasks: record a reconciliation
that keeps one and withdraws the other. A reconciliation settles only such a duplicate, and a result on a withdrawn assignment
still settles its occurrence. An occurrence is carried only as its trigger makes it, while the agent is active and before
its until time: a duty's exact occurrence, a schedule's latest interval, an event record that is not the agent's own. A settled
occurrence runs again only when a review returns its result, on the assignment that holds it; a blocked or abandoned result settles
nothing, and the assignment goes on within its attempts. While three of its results await review (`--awaiting-review` sets
another number), dispatch defers. The budget is each run's caps; `--period` caps what the runs
started in each UTC-anchored period spend together, and when one of its caps is reached the occurrences defer to the next period and
`goal step` asks you once in the period. The budget's concurrency, one when it states none, holds the runs in flight. After three
failed runs in a row (the goal's `limits.consecutiveFailures` when it sets one) the agent is held: `goal step` asks you
once, and nothing more is dispatched until your decision answers that ask. Each settled run counts once, in the order the runs
settled: it succeeded when it settled as an observed success that names the completed or partial result its agent recorded while
it ran; otherwise it failed when its agent recorded a blocked or abandoned result while it ran or before the next run of its
assignment started, whatever a later result or a correction says, or when it settled as a known failure (a run you, as its sponsor,
or an operator asked to stop, with `--stop-runs`, `goal stop` or `worker stop`, is not counted; a stop by anyone else is); any
other run, one whose agent exited cleanly with no result included, counts for nothing. These caps hold at every run's
intent, whatever starts it. Within three days of its until time (half its term when that is shorter) `goal step` asks you once
whether to renew it, with the period's runs and minutes, its occurrences and the current evaluation. Past its until time the agent
is lapsed and dispatches nothing, whatever `--now` says: renew it with a goal revision whose until time is later, which you
activate again, or stop it. A second agent of one role over one subject is never activated.

From 0.9.4 no agent ends its own failure pause by anything it records, whatever date the record claims. Only two things end
failures. A run the runtime saw succeed, and whose result the worker saw at its exit, ends the failures before it while they are
fewer than the limit, provided the principal that recorded the run (you, your builder, the script that called `goal step`) is not
tied to the agent (below): the worker names in the run's settlement the completed or partial result its agent recorded during the
run. A run whose agent exits cleanly having recorded no result ends nothing and leaves nothing to review, so the failures stand.
Once the failures reach the limit, a success ends nothing, a run still in flight when they did included: only your answer to the
pause's ask ends them, recorded by you or for you by a principal not tied to the agent. A completed result is the agent's claim,
which you or your reviewer judge: it never makes a run succeed by itself, and one recorded after its run settled never does, so
after three failed runs the agent's own attempt and completed result, through `work result`, `records new` or written by hand,
leave the agent held at three failures. The result still waits for review and counts toward the awaiting-review cap. Each run is
read from all of its records, on every branch, whatever a divergent record or a reconciliation makes current. Where you, the runtime
or another principal not tied to the agent settled or canceled the run, nothing an agent tied to the standing
agent records about the run counts: its revisions and divergent records take back no failure and turn no success into a failure. The
latest records those principals wrote decide the run, each one that no other record of theirs follows on its own chain of revisions,
however many records the agent put between them. As the runtime and `records new` write every revision on the run's latest, that is
usually one record, the latest of theirs, so your own correction written on the settlement it corrects counts as you wrote it; where
records of theirs on different branches read differently, the reading least favorable to the agent decides, a failure over nothing
and nothing over a success, and no record's place in the run's history or its date ranks one above another. Only a run that
no such principal settled or canceled, as the runs of an agent that steps its own standing goal under
`local-engineering`, counts the agent's own known-failure settlement as its failure; such a run never succeeds, and a stop of it
that agent records counts as its failure whoever it names.

A record carrying another's identifier never lowers the agent's failures or frees its outputs, whatever its date or path (section 10):
a run of the agent that cannot be read counts as failed, a run such a record names counts as its own records decide it or as failed,
an output that cannot be read stays open and nobody adopts it, and an answer that cannot be read answers nothing. Because a record
that is not read can be the device, admission, principal or grant other records rest on, while any record is not read a record that
does not count is read against the agent and never for it: its blocked results and runs still count as failures and its outputs stay
open. While any record is not read, `goal due` shows every standing agent held, naming that record, `goal step` refuses before it records
or dispatches anything, and a run's intent is refused for the hold whatever its failures read, until you remove the copy. When the
goal's own record is not read, `goal due` says its state, failures and open outputs are not established instead of reporting no such
goal.

`goal pause --standing --by <you>` pauses every active standing agent you may pause; `--stop-runs`, there or on one goal, also asks
their runs in flight to stop. On resume, missed ticks coalesce and duty occurrences stay owed. `goal stop` on a standing agent
records it abandoned, shown as stopped, asks each of its runs in flight to stop and retires its work order.

`goal show`, `goal next`, `status` and `progress` show each standing agent's state, its next occurrence, its occurrences by state and
its period's spend, and Workbench's home and goal workspace and Remote's home show the same from the same documents. Status,
progress, Workbench and Remote read them as of the estate's newest record: an agent past its until time shows active there until
a later record is written, while `goal due` and `goal show` read it at the clock.

### Standing outputs (0.9.4)

From 0.9.4 every output of a standing agent's occurrence lands as a record that another principal disposes of; no agent accepts,
adopts, answers or publishes its own work. The agent carrying an occurrence records its outputs with three MCP tools,
`standing_possibility`, `standing_question` and `standing_publication`, and the runtime names in each record's `raisedBy` the goal, the
occurrence, the assignment and the agent's run, which must be in flight.

- A recommendation is an open possibility with a fingerprint and its sources, and optionally evidence for and against, review
  triggers and links to possibilities it duplicates or supersedes. There are no scores. A second open possibility of the agent with
  the same fingerprint is refused; once you decline one, the agent raises it again only by naming it, with new evidence. The agent
  may revise its own open possibility to add to it, keeping what raised it and its fingerprint; leaving `raisedBy` out of a revision
  changes no rule, since a revision is judged by the record it revises.
- Proposed work is a possibility with a draft work order. Adopt it with
  `vericairn work new --from-possibility <possibility> --by <you> [--key <key>]`: the draft supplies the fields you leave out, the
  possibility joins the work order's inputs, and its revision adopting the new work order is stored with it. Whoever raised a
  possibility, its author does not adopt it, this way or by a possibility revision, and neither does an agent tied to the standing
  agent (below). Decline or park one with a possibility revision (`records new possibility --supersedes <id>`), giving the reason.
- A question is an ask to a person, you when you decide for the goal; your decision answers it, and the agent never withdraws it.
  A decision the agent records on it, or one recorded by any agent tied to the standing agent, is refused and answers nothing,
  whatever `decidedBy` it names. The same holds for the renewal, period-cap and failure-pause asks goal step puts to you about the
  agent, so no agent ends its own failure pause. An agent is tied when any assignment of the agent's work has named it as
  contributor, or any revision of the agent's role, in the goal's own roles or your roster, has named it, whatever date a record
  claims and whatever the roster names now. Both only grow: taking an agent off the roster unties nothing, and naming or assigning
  an agent that once recorded your answer makes that ask wait for you again, since its record no longer answers it; a roster or
  assignment change never answers an ask. Your builder, or any other principal nothing ties to the standing agent, can still record
  your decision for you, including on the renewal and failure-pause asks its own goal step wrote.
- Words outside the estate are a publication request to you: the exact text, labeled the agent's draft. It dispatches nothing, and
  you close it yourself (`vericairn operator done` or `operator dismiss`); no agent closes it, even citing your words.
- A security finding carries `disclosure: held`; the Reviewer reviews it. No agent declines, parks or adopts it: a person disposes of
  it, only an operator who is a person adopts it or ends its hold, and its work order from `work new --from-possibility` is held
  from disclosure, so a public push carrying its key or text is refused until the release that carries it is published.

From 0.9.4 a disposition is read as an answer is. A decline, park or adoption of a possibility that its agent, or any agent tied to
the standing agent, records disposes of nothing, whatever date it claims: the possibility stays open and among the open outputs, the
agent's next brief names it as open, and you or a principal not tied to the agent dispose of it as before, `work new
--from-possibility` included. Such a record is an error of the estate when what ties its author was written first
(`standing.own-output`), and otherwise a report (`standing.output-now`), which the runtime refuses for a new record; `records show`
shows it as written, and nothing reads it as a disposition. In the same way, an agent's withdrawal of its own question leaves the
question waiting on you, and a close or observation of its publication request by anyone but an operator who is a person closes
nothing, so your own close is still taken.

Each occurrence records at most five possibilities, three of them with a draft work order, and one summary possibility listing the
rest; while ten of the agent's outputs stay open, its occurrences defer. `goal propose --outputs possibilities=,drafts=,open=`
changes these caps; each output is judged against the caps in force when it was raised, so lowering them for a busy agent judges
only what it raises afterwards. `goal due` and `status` show the open outputs, and each occurrence's brief names the agent's
earlier open and declined possibilities.

### The first standing roles (0.9.4)

From 0.9.4 three standing roles ship with Vericairn as built-in flows, listed by `vericairn templates list` without copying a
file: `vericairn.estate/duty-carrier` carries each due occurrence of a recurring duty, `vericairn.software/researcher` researches a
product's subject on a schedule or when a release is published, and `vericairn.software/bug-hunter` hunts defects on a schedule or
after a merge, on a branch of its own. To turn one on, name who fills its role in the roster and propose a standing agent of it:

```sh
vericairn goal propose --by <you> --kind stewardship --standing vericairn.software/researcher@1.0.0 --work-order RES-1 \
  --title "Research the widget" --objective "Keep researching the widget." --done '{"type":"work-order","fields":{"key":"RESEARCHED"}}' \
  --subject topic="the widget" --budget wallMinutes=30 --budget attemptsPerStep=2 \
  --trigger '{"key":"monthly","kind":"schedule","unit":"months","every":1,"firstAt":"2026-12-01T00:00:00Z"}' \
  --period runs=4 --period wallMinutes=120
vericairn goal activate <goal> --by <you>
```

Each role's brief states what it records, its fingerprint rule and the authority each of its effects needs: the duty carrier only
the duty's own scope, the researcher no credential and public retrieval only where its brief permits it, the bug hunter commits on
its own branch only. Whatever no grant covers comes to you as an operator request, which you close yourself; every finding comes to
you, or a planner, as a possibility to adopt, decline or park, a held security finding to a person only, within the caps of
"Standing outputs".

### The software release and upgrade flows (0.9.2)

From 0.9.2 (PROC-07) the software pack ships two flows as built-in template versions, so a release and an estate's upgrade run
on declared steps rather than on per-release scripts: `vericairn.software/release` 1.0.0, a product's release from its placed
work to its closed carrier, and `vericairn.software/upgrade` 1.0.0, an estate's upgrade to a published Vericairn release.
`templates list` shows both. A run of either is a goal as [runs of a flow](#runs-of-a-flow-092) describes; each step's state
comes from the records alone, each reserved step waits on the operator as [stops](#stops-and-their-surfaces-092) describe, and
each step names its traps: the checks of earlier releases' lessons, read from the records where a record says it, or named as
the check the step's action runs before it acts. `goal show` lists each step's traps, with `check` for one its action runs.

From 0.9.5 (DOCS-49), the [tally release walkthrough](software.md#worked-example-of-releasing-tally-020) follows a prose-scoped carrier on the software release flow. It shows a refused activation, a routed brief with typed paths, repository and instruction-file reviews, and a saved `goal step --check --json` preview passed back with `--basis` at each agent dispatch. It follows the documentation and submission gates through review and acceptance of the exact candidate. The reviewer reads that candidate with `record_get`, passing the candidate record ID in `id` from the reviewer's MCP session. The walkthrough also shows how to withdraw the draft.

The CLI journey and the Workbench release check use the same tally checkout path on Linux, macOS and Windows, applying each platform's directory separators.

The package smoke runs each journey variant in its own test process so the tally variants and the services variant can run concurrently within the smoke step's deadline. Its report gives the time allowed and the time taken by each completed variant, and names the attempt and last started step on timeout.

The release flow's subject binds the carrier by its original identity, the identity placements name, the product, the
version and the repository its release is published from:

```sh
vericairn goal propose --by <sponsor> --title "Release 1.2.0" --objective "Release the product from its placed work to its closed carrier." \
  --done '{"type":"acceptance","subject":"<carrier id>"}' --work-order <carrier id> --budget wallMinutes=2400 --budget attemptsPerStep=3 \
  --flow vericairn.software/release@1.0.0 --subject carrier=<carrier id> --subject product=<product id> \
  --subject version=1.2.0 --subject repository=owner/name
```

| Step | Owner | Done from the records | Traps |
| --- | --- | --- | --- |
| `placed-work` | release manager | Every work order placed in the carrier accepted, none planned, active, paused, submitted or revised since acceptance; from 0.9.3 the carrier itself is never among its own placed work | |
| `docs-before-freeze` | release manager | `docs pass --before --record` passed both checks for this version | `prior-version-tokens`, `preparation-wording` |
| `docs-set` | release manager, work | Its result hands on the set's manifest and notes by hash | `guides-revised`, `notes-window`, `security-section` |
| `release-commit` | release manager, work | Its result hands on the frozen index at the merge commit | |
| `reviews-at-commit` | release manager | The submission's intent is recorded | `documents-cleared` |
| `gate` | release manager | The submission's intent is recorded | `client-build`, `default-head`, `document-hold` (checked by `release submit --check`), `withdrawn-draft` |
| `submit` | submitter | The submission dispatched, neither not started, uncertain, failed nor canceled | `uncertain-submission` |
| `candidate` | release manager | A release record of the version exists | |
| `review` | reviewer | A passing review of the exact candidate | `not-withdrawn` |
| `accept` | decider, reserved `accept-release` | The operator's acceptance of the candidate | `reviewed`, `not-withdrawn` |
| `publish` | publisher, reserved `publish` | The operator's observation of the publication: the published revision | `accepted`, `stable-channel`, `not-withdrawn` |
| `observe` | release manager | The release is published; package destinations observed with `packages observe` | |
| `upgrade-estate` | release manager, optional, off by default | The estate's observation of the published version, from a run of the upgrade flow | |
| `docs-after` | release manager | No living document of the product due, after `docs pass <version>`; from 0.9.4 counted only once the steps before it are done, so never before the publication is observed | |
| `close` | decider | The carrier's acceptance | `placed-work-accepted`, `nothing-due` |

If a guide still names an earlier release as current, `docs-before-freeze` reports the location and stops.
`docs-set` waits for the check and takes it as input. A newer check makes the set stale. The set also waits if the notes
were rendered before the carrier's work closed, or if an ask about the carrier remains open or notified. This includes
an ask for approval of the Security section. A withdrawn ask no longer holds it. The flow cannot prove an approval: whether a
release needs a security section, what the deciding decision says and why an ask was withdrawn, the records do not tell, so the
release manager asks whenever a fix is under a disclosure hold. From 0.9.4 (FIX-137), the set can carry a held fix's guide text through a checked push only once you approve the Security
section for that fix in the forms the push reads. The release manager asks you about the carrier with a question that begins
exactly "Approve the Security section of <version>", the version ending there, such as "Approve the Security section of 9.9.9 as drafted, covering
FIX-90?". Your decision answering it records, among its effects, exactly "The Security section of <version> is approved for
<key>." for each held work order it covers, and names those work orders among the work orders it affects; it is made after each
work order's current revision, with no ask about the carrier still waiting. If you decline the section, the decision records no
such effect, and the release manager asks again with the revised section; ask again too if a held work order is revised after
your answer. The set's push must carry nothing but documentation, a version change in `Directory.Build.props`, and the release's
held fixes, whose commit subjects begin with their key and a colon; every other push that would add the held text stays refused
until the release is published ([changes](changes.md#disclosure-holds-090)). A document changed after its clearing review, as in 0.8.2 and 0.8.3, stops `reviews-at-commit`. A
withdrawn candidate's draft left at the provider stops `gate`, as do the objections `release submit --check` names, such as a
client of another build than the serving runtime or a clone without a default head. An uncertain
submission stops `submit` until a reconciliation reads the release record. The publication command is computed only once the
operator's acceptance names the candidate. Only stable candidates display this command. The publication is the candidate's own revision, so the steps that used the candidate stay done. A check of
the guides counts only when it names the earlier releases the records give, so one made with `--previous` never completes the step.

Accepting and publishing stay the operator's. `accept` shows
`vericairn records new acceptance --by <operator-id> --subject release:<candidate id>:<hash> --body accept-release.json`, and
`publish` shows `gh release edit v<version> -R <owner/name> --draft=false --latest && vericairn release observe <version> --by <operator-id>`,
each only when it is next. Only records an operator signed count for them.

The shipped flow's publish request renders that command from its template without comparing it with the current draft.
Before publishing, run `vericairn release observe --version <version> --product <product-id> --by <operator-id>` and use the
command it returns after the draft comparison.

The `withdraw` branch is entered by the candidate's withdrawal (`release withdraw`, which records the draft's deletion intent).
`delete-draft` is reserved `publish`: its request carries `gh release delete v<version> -R <owner/name> --yes`, and it is done once
the operator closes that request with `vericairn operator done <request> --by <operator> --link <url>`; an agent's close citing the
operator's words completes nothing, and `goal step` asks the operator again. `observe-withdrawal` then records the dispatch under
the intent and observes the draft's absence with `release observe --withdrawal`. A corrective candidate is a new version: the
sponsor revises the goal's `version` (and its carrier, after `work move-plan`), and every step the version keys derives afresh,
starting with `docs-before-freeze`, since the corrective version's guides must name it, and then the set, which is stale.

The upgrade flow's subject is the version the estate upgrades to:

| Step | Done from the records | Traps |
| --- | --- | --- |
| `check` | The upgrade it checked is recorded: `estate upgrade --to <version> --check` records nothing | |
| `upgrade` | The estate's observation of the version, from `estate upgrade --to <version>` | |
| `runtime` | `estate verify` found the pinned release's runtime serving the estate here | `older-runtime` |
| `verify` | `estate verify` found the estate check and status passing with it | `estate-check` |
| `adopt` | An adoption history checkpoint that counts, signed once by the root operator or a person holding `administer` with `--expect-plan` naming the plan its check printed | |
| `docs` | No living document due | |

An upgrade with a runtime of an older release still serving the estate stops at `runtime` until it is replaced: the upgrade's own
runtime step (OPS-05) replaces it where it can, and `estate verify --by <you>` records what serves the estate on this machine,
naming the machine by the signing device it holds, so a failed check on any machine holds the step until that machine verifies
again. `adopt` waits on the person the roster names in `root-operator`, once, in an estate with no adoption checkpoint. Its
action points to the "Adopt history checkpoints" item of `operator list` rather than repeating it: that item carries the check,
`vericairn estate checkpoint --adopt --check`, and the signing command with the plan hash the check prints, refused if what it
anchors changed since that check ([history checkpoints](#history-checkpoints-092)). An agent's checkpoint that claims adoption
adopts nothing (`history.adoption-author`) and leaves the step waiting; an estate that adopted, or was born with an adoption
checkpoint, has it done. `docs` does not wait on it.

An estate extends either flow with steps of its own, in a flow under its `docs/templates` that names the shipped version in
`extends` and places each step `following` a named step ([templates](templates.md#the-software-packs-flows-092)). An extension
never turns off a required step, a reserved marking or a step an estate policy requires of the flow or of any flow it extends.
Vericairn's own estate keeps its first-party extension there, `vericairn.first-party/release`: it adds the NuGet packages'
observation after `observe`, the announcement's drafts with their independent review, the MCP Registry listing and the
announcement on GitHub Discussions and on the operator's X account as reserved `publish` steps after `publish`, each done only
once the operator closes its request with the observed link, and the profile repository's documents after `docs-after`. A close
counts only for the step's current ask: a request a principal who takes the run's steps put to the operator, with the command the
records give the step now, closed after the step was asked and after the goal revision that last changed the run's flow pin,
subject or configuration, or from 0.9.4 its `until` step, so a corrective version's listing and announcement are asked again,
while a revision that only grants more budget asks nothing again, nor, from 0.9.4, one that only turns optional steps or items
off. The profile repository's documents
count, as `docs-after` does, only once the documentation pass after publication is done. Its
destinations are that estate's own, so it is never part of the software pack.

## 19. Pairing, local-network connections and revocation

Pairing connects another machine to a serving runtime; it does not clone the estate. The listener is off unless configured. For a Windows runtime or client, check the [public-key OpenSSH limitation](limitations-and-platforms.md#windows-public-key-openssh-sessions). Configure the listener on the runtime's machine and restart:

```sh
vericairn runtime configure --local-network <private IP address:port>
vericairn runtime stop
vericairn runtime start
vericairn runtime status
vericairn devices pair --principal <principal id> --by <operator or administrator>
```

A public or wildcard address needs the explicit `--allow-public` option; the normal profile uses a reachable private address. Configure your own firewall and use a known runtime address. `runtime configure --local-network off`, followed by a restart, disables this listener. `--no-loopback` alone does not. The administrator issuing the code needs an admitted signing device on the runtime's machine. The code admits one device for the chosen principal and profiles (`local-network` by default); it has 16 secret characters displayed in four groups of four, expires after ten minutes, and is invalidated after five failed confirmations. Do not put the code in a record or repository.

From 0.9.5, `vericairn runtime configure --relay <https-url>` sets the relay used at the runtime's next start. Use
`--relay off` to stop registering at the next start. Pair on the local network. A paired device permitted the
relay profile can refresh its ticket over an authenticated runtime connection.

The release workflow builds `vericairn-relay` per platform beside the command line
(`vericairn-relay-<version>-<platform>.tar.gz`, or `.zip` on Windows), listed in `SHA256SUMS`. Run it with an
HTTPS Kestrel endpoint and a certificate clients trust for the relay's host. The program forwards the bytes of a
separate authenticated TLS connection between the device and its runtime.

A relay address is the hash of the runtime's registration key, so only that key's holder can register it; a
runtime whose key changes moves to the new address, and its next ticket carries it. The relay bounds open
connections (4,096, and 256 per client) and registrations (256, and 32 per client) in total and per client,
counting an IPv6 client by its /64 and every client behind one NAT address as one. Each registration keeps up to
16,384 revocations, about 4 MB at most with its connections, so the registration total bounds the relay's memory
(about 1 GB at the default); set `Relay:Registrations` and `Relay:RegistrationsPerClient` on the command line
(`--Relay:RegistrationsPerClient=128`) or in the environment (`Relay__RegistrationsPerClient=128`) to change them,
for example on a host whose many estates register from one address.

Joins whose ticket does not verify draw on a budget of their own for each address in each ten-second window: past
32 from one client, or past 256 in total for a client that has failed at least once, that client is refused before
any signature check until the window ends. A client that has not failed in the window is always verified, so a
flood from other clients never closes an address to it. The relay allows a runtime clock up to five seconds ahead
of its own.

Since 0.6.1 the code is bound to the issuing device's admission and the operator-role revision or `administer` grant used to issue it. Loopback uses the requesting device; the local socket uses the admitted device selected to sign admissions. Revoking the issuing device or losing or expiring that authority ends the code and its open exchanges; another device or grant cannot keep it alive. Readmission or restoring authority does not revive it: issue a new code. A rename, key rotation retaining admission, or authority revision that retains the role or scope without an expiry gap leaves it valid. The runtime checks again under the estate write lock before writing either pairing record; the admission note and issuance log name the issuing device and authority, never the code.

On the other machine:

```sh
vericairn connections add <runtime address:port> --code <pairing code> --name "My second computer"
vericairn connections list
```

Where the platform signing store is unavailable, add `--custody file` to the
pairing command. On Windows, keep the [public-key OpenSSH TLS limitation](limitations-and-platforms.md#windows-public-key-openssh-sessions)
in mind when checking the saved connection.

The client proves the code before making its device key, verifies the runtime's identity and certificate binding,
and saves the connection and identity pin in local configuration. No private key crosses the network. Normal
connections use mutual TLS 1.2, a fresh runtime-identity proof bound to the connection, and device-signed requests
bound to that runtime identity. An arbitrary TLS certificate cannot replace this proof. TLS 1.2 handshake
certificates are visible to network observers, even though application messages are encrypted.

Synchronize clocks. Requests can be at most five minutes old, cannot predate this runtime instance's startup cutoff, and can be at most five seconds ahead. A slow client can fail just after a restart. Replay protection holds within one runtime instance; its process-local replay cache is lost on restart. The startup cutoff rejects older signatures, but a request signed ahead of the clock within the permitted five-second lead can be replayed after a restart before its signing time. Do not treat this as durable exactly-once execution; `api-v1.md` describes the bound.

From 0.9.2 a request to the local-network listener, or to loopback, cannot make the runtime reload the estate before its signature is checked; the runtime reads a device's standing from a model it keeps for the records as they are, and revoking a device still ends its access from the next request.

Use `RuntimeConnections.Connect` from the SDK, or select a saved connection from Workbench's opening screen. Ordinary CLI estate commands run against the selected local estate. A paired device acts for its own principal. The runtime signs its requested records with that principal's locally held admitted key; absent such a key, optional-signature policy may allow unsigned records, while required signatures refuse them. A paired request never prompts a presence key on the runtime's machine. For an eligible reviewed write, the client can submit a separately prepared record signed by the person's verified presence device. `vericairn devices writes [<device>]` lists the local audit of intents and outcomes. Local-machine actions such as launching a worker, issuing a pairing code, submitting or observing releases through the provider, exporting files, rotating runtime certificates or creating local device keys are refused over this profile; the API reference and `api-v1.md` enumerate the routes.

`POST /v1/harness-qualifications` is also machine-local. A paired local-network device receives `401` / `denied` before a probe or record write, even when acting for an authorized human or supplying a local command override. Use the runtime's local socket or signed loopback with the existing human qualification authority. Worker configuration is a local CLI operation with no HTTP or MCP write route.

Pairing is not crash-atomic. Inspect the server's device list after a failed or interrupted pairing. Validation refusals roll back the new device, but storage is sequential: a crash between the device and admission can leave an unadmitted device. A lost final reply can leave both records on the server while the client discards its key. Revoke an unwanted admission before pairing again. Re-pairing can replace saved connections; it does not revoke their old devices.

```sh
vericairn devices revoke <paired device> --by <administrator> --reason "This device is no longer authorized."
vericairn runtime rotate --compromised
vericairn connections remove <connection id>
```

Revocation is checked on the next request, including on an existing connection, and again under the write lock before an authenticated write. Rotation of a device key or withdrawal of its local-network profile also prevents a request authenticated under the old state from writing. Disconnecting or removing a saved connection revokes nothing and keeps the key in local custody. `runtime rotate` replaces the TLS certificate without changing the identity pin; `--compromised` also closes open connections and pending handshakes. If the runtime identity key may have leaked, `runtime rotate --identity` replaces that identity and every client must pair again. Run the rotation commands on the runtime's machine.

From 0.9.5 (REMOTE-07), pairing takes place on the local network. A runtime with an active relay registration gives a
device permitted the relay profile its first ticket, relay address and URL. A paired client tries the runtime's local-network
address first, then the relay if that address does not reach the paired runtime or the runtime confirms that the device lacks
the local-network profile. A successful check over either authenticated
path renews a 24-hour ticket once eight hours have passed since issue. The runtime issues up to three tickets per device in an
hour, including the first ticket. A device paired without the relay profile must pair again
on the local network to use the relay. When revocation closes a device's relay path, the device sees `unavailable` away from
the runtime's local network. Remote and Workbench show the path their paired client takes beside the connection state.
`connections list` shows the path of its check. On Workbench's opening screen, choose a connection already paired on this
machine to reach its estate.
Remote checks the paired runtime before reading a policy or preparing its read-only desktop handoff on either path.
If Remote cannot open the checked connection, it shows the runtime as unavailable and keeps any earlier observation marked as cached.
A connection opened by a companion read updates the displayed path when it switches between direct and relayed.

From 0.9.5 (FIX-178), startup of the local-network profile preserves a saved Secure Enclave runtime identity
when its key cannot be read, and refuses with a remedy for the failure: use the Mac that holds the key, restore its blob or
record from a backup, or settle the helper. To keep serving here with a new identity, stop the runtime and run
`vericairn runtime rotate --identity --replace-unreadable`, which also covers a machine with no usable Secure Enclave, where
the new identity takes the custody the machine offers. It keeps the replaced record beside the new one and removes no key
blob. Start the runtime again after rotation. Every paired device must pair again. See the CLI reference's "Recovering a
runtime identity".

### Remote navigation and exact reviews

From 0.9.5 (REMOTE-16), Remote's Home shows the selected estate and a compact connection row. Expand the row to inspect the connection, refresh or switch estates. Open the labeled drawer to reach Attention, Work, Products, Nodes, Handoffs and Preferences. Notification permission, access and Communication are under Preferences. Back names the preceding screen and restores the originating row and scroll. Pairing Cancel names the screen where you chose Add. When you open a work notice from Attention, Back restores that notice's Open subject action and scroll position.
See [Remote navigation and review limits](limitations-and-platforms.md#remote-navigation-and-review) and
[Remote accessibility and signing limits](limitations-and-platforms.md#remote-accessibility-and-signing).

Decision reviews show the question and choices, exact target, complete evidence, answer and stake, estate basis and proposed record in reading order. The exact subject names the key and title of the work the decision belongs to, including an ask about that work's result. Editing the answer or stake clears confirmation. If a live recheck finds a changed revision before submission, the proposed record is rebuilt for that revision and the confirmation explains why it must be given again. Declining presence also clears confirmation and explains why beside it. Intervention reviews show the acting account and runtime, exact target revision, dispatch state, effect, reversibility and uncertainty. Sign and submit, Refresh review, Reconcile, Defer and Request changes each show feedback below their own action. Reconcile request does the same in the intervention review and Work. Attention acknowledgment feedback follows the exact notice revision. Screen readers announce these outcomes. If a reconciliation read fails, both screens keep the last observation alongside the read result.

Readable companions gives the catalog, collection and item distinct headings. Back rechecks access and restores the originating collection or exact item selection, action and scroll position when it is still available. If a connection check, such as the one when Remote returns to the foreground, finds the companion unavailable while its desktop task form is open, Remote closes the form without preparing a task and shows the unavailable explanation from the companion's heading.

Choosing a destination in the drawer starts at its heading. Back from Preferences restores the menu button and the previous screen's scroll position. In Work details, switching accounts opens the selected account's Work list or its retained Work detail at the heading and top. Switching from the Work list to an account with a retained Work detail opens that detail the same way. Back from that detail leads to the selected account's Work list at its heading and top. Successful pairing opens Home for the paired account. On Android, Back dismisses the keyboard before it leaves the form.

In a decision review, its original draft material and exact approval, each evidence file's heading includes its
title when supplied. Unnamed files and repeated titles have distinct numbered headings, including canonically
equivalent spellings. Each file retains its own hash and full readable contents.

When a decision has an exact approval rendering, Sign and submit opens that material on its own screen. Confirm
the exact approval to continue to the presence prompt. The screen identifies the pinned estate and runtime
fingerprint, acting account, phone device and presence key. It gives the proposed record, each related record and
each evidence file its own heading, with hashes and readable contents. Back discards the preparation and restores
the originating signing action and scroll position. In Attention, this includes later approvals from Answer asks
with their recommendations and Ready items. The confirmation reset explains that the exact approval closed before
confirmation.

A declined presence prompt gives its own reason. Back, Cancel and declined presence keep the choices for unchanged
items in the batch, including exclusions and dismissal reasons. Review the current choices and confirm again.
Opening the menu over the approval ends it: it can no longer be confirmed, and closing the menu returns to the
originating review with the reason. Choosing a drawer destination also discards the preparation. Signing status
and the outcome appear beside Sign and submit on the decision. Remote reveals a declined signing outcome there at
standard and enlarged text sizes.

Each signature belongs to the review you confirmed, from the moment you choose to sign. That review ends for good
if Remote goes to the background, the account or view changes, another screen replaces it, the menu opens over it,
its Attention section is collapsed, or its confirmation or an input changes. The reads before preparation, the
start of the presence prompt, accepting the signature, keeping the original and sending it each check it.

If it ends before the signature leaves the phone, Remote starts no presence prompt, cancels one it started on
Android, discards a signature that completes afterwards and sends nothing. An original already kept for that
signature returns to a draft. If the phone cannot record that, the original stays blocked from resubmission as
uncertain, with the storage problem and an instruction to reconcile it, never as refused. The reason appears
beside the action and the cleared confirmation, the draft or batch choices remain, and only a new confirmation
signs again. If the review ends after the signed record has left the phone, it stops nothing: Remote shows and
keeps the runtime's answer, whether a receipt, a refusal with its reasons, or an uncertain outcome to reconcile.

On iOS, Remote checks the review immediately before the Secure Enclave call that shows the system prompt, and
cannot cancel that prompt. If the review ends between that check and the prompt, or while the prompt is showing,
the prompt still appears or stays until you answer it; only its result is discarded, and nothing is sent. A
batch's selections, actions, reasons and stake cannot be edited while its act signs. The presence prompt itself
does not count as leaving the review.

To ask the worker to stop a run, select it under **Intervene on a run**, choose **Review stop** and inspect the **Stop run** review. The original request remains available for reconciliation and shows the runtime's recorded state. Remote uses stop wording in new and retained outcomes.

When a first review cannot be read, Home and Attention show and announce Workbench directions beside the notice's
Open subject action. The directions identify the subject. A failed or missing Work read also reveals its outcome
beside the same notice's Open subject action. A policy condition opens Policy review at once, and a failed read
explains its currentness there beside the original condition.

Connection and review disclosures, the selected rows in lists and pickers, and checked controls keep readable text and indicators in both themes, including during pointer and touch interaction. Multiline fields grow with the draft and scroll with the page.

The intervention run picker shows and speaks each run's label, including its last observed state.

TalkBack receives the native button role for Remote actions. VoiceOver reads picker purpose and selected value and
gives expanded or collapsed state in the hint. TalkBack gets the picker label, selected value and current expanded
or collapsed state in its spoken description. Disabled rows and actions preserve the current selection or value
when a screen reader sends an activation. Open work actions speak the key, title and state of their row. Open
assignment actions speak the key, contributor and state. When those details match, including canonically
equivalent spellings, the action also speaks its row's position among the matches. Spoken action descriptions
include the visible name before any extra hint.

On iOS, swipe through a card's summary and its individual actions, including the Guide disclosure for a possible
todo. A selected card speaks its selection in the summary. Primary Attention summaries speak their heading level.
Each informational Attention row speaks its full summary. The estate picker opens a native list with selectable
rows and speaks the current selection. The iPhone handset checks use accessibility elements to reach Next action,
Guide and Review containment, and verify the new selection after switching estates.

The iPhone handset check compares the displayed Attention, Possible todos, Work and assignment cards with the
scratch runtime's inventories. It checks each expected card's actions and uses the runtime's acknowledgment state
to verify whether each Attention card exposes Acknowledge.

### Notifications and account access

From 0.9.5 (REMOTE-05), Remote follows notifications for the selected paired account over the local network or its
paired relay connection. Open **Preferences** to turn them on, choose attention categories and choose whether the
in-app notice shows a category. The phone's system alert uses a fixed message. Tapping an alert checks the event
through the account that received it. Remote keeps each account's stream checkpoint on the phone so a preference
save, account switch or app restart can resume held notices. Dismissing it in Remote changes only the phone's
list. The phone retains receipts for the current replay checkpoint, up to the journal's 100,000-event bound per
pairing. It also keeps up to 1,024 recent receipts per pairing for 24 hours. If a condition clears and returns,
its new occurrence can alert again. The Notifications panel reports a replay-history reset once if the phone
repairs that file. It keeps the newest 1,024 readable receipts.

The runtime uses the person's communication settings, coalesces updates to each notice by subject, kind and
category within two minutes, delivers the latest pending state when the two minutes end, keeps at most three open
asks in a delivery and starts releasing held notices when quiet hours end. An ask or operator request and its
matching Attention item use one alert and one ask slot in live delivery and catch-up. The runtime admits up to 12
ordinary notices per person in a rolling two-minute window, shared across their devices. The runtime coalesces and
admits an occurrence once per person, and every following device can receive it without another slot.

Each device catches up independently at up to 32 older occurrences per second, with live notices ahead of
catch-up. Each device has its own rolling two-minute catch-up allowance of 12 ordinary and 60 breakthrough
notices, with one slot in each allowance kept for notices other than asks. Catch-up leaves the person's live
allowance available. Excess history goes into a count by category that points to Attention, then the stream can
advance past it. It shares admission of occurrences it delivers with the person's other devices. Catch-up delivers
the latest state in the history for each notice and skips notices the history clears or acknowledges. The phone
uses its receipts to suppress alerts for occurrences it already received.

Decision-needed, incident, uncertain-effect, failed-check and blocked notices go ahead of information in the
ordinary allowance. At its limit, Remote shows a count-only summary at most once every two minutes. The summary
clears when the stream holds no waiting notices. For live delivery the runtime keeps separate queues of up to 512
ordinary notices, 512 breakthrough notices and the 512 newest open asks per stream. It retains coalesced updates
ahead of new notices, folds older overflow asks into the count-only summary and keeps one slot in each allowance
available for notices other than asks. Trimmed notices remain visible in Attention.

Breakthrough categories pass through quiet hours for the first notice about a subject when the breakthrough
allowance has room. They use the same coalescing window and a separate rolling allowance of 60 notices per person
every two minutes, shared across devices. At the breakthrough limit, Remote shows one summary per two minutes that
counts readable notices waiting in that stream and older overflow asks assigned to that allowance. Incident
notices break through by default. An unreadable personal setting leaves that person without quiet hours. If
delivery settings as a whole are unavailable, Remote shows that state and breakthrough notices can still arrive.

**Preferences and access** lists the selected person's devices and their admission standing. Select a device and
describe the change to record an ask for the estate administrator. An administrator applies access changes on the
runtime.

If a policy read finds the runtime unavailable or the device denied, the Notifications panel shows that delivery
is paused and clears its notices. A successful refresh resumes delivery for the account.

While delivery is active, the Notifications panel identifies whether its stream follows the local network or the relay when the runtime reports the path.

Select a paired estate and account in the Remote header and refresh it before relying on its views. For a shared
phone, review **Sign out of this phone** before handing it over. This clears the phone's connections, notification
preferences and alerts, local cache, drafts and all request and presence keys in Remote's key store, including
keys from previous pairings. Device admissions, outstanding requests and history remain on the estate. Remote work
continues. For a lost or retired phone, an administrator revokes both its request and presence devices. Pair a
replacement with a new code.

On Android, open **Preferences** from the drawer and choose at least one category. Select **Enable notifications**
and save, or use the button in the phone permission panel to enable delivery and save the selected categories.
Android 13 and later asks for permission. On Android and iOS, Remote waits for the answer to the permission prompt
before reporting that notifications are off and directing you to Settings. System notifications use a generic
message. Remote announces feed failures, including an unreadable saved checkpoint, from any screen. Remote
confirms the account preferences beside **Save notification preferences**. This confirmation appears even while
posting permission is blocked.

Remote refreshes its connection when reopened and labels an older observation as cached. Forms scroll with the
keyboard, and connection details and preferences have their own scrollable screens. Android Back returns from a
review to its preceding view. After signing out from Add estate, Remote shows first pairing without a header Back
or a Cancel action.

An intervention review starts with the operation, pinned revision and expected effect alongside the acting account
and runtime. The request button becomes available once the operation, pinned revision, expected effect, acting
account and runtime have all been in view. The first tap shows progress. Remote keeps the request action visible
and disabled, brings the completed outcome or refusal beneath it into view and announces the result to screen
readers. Changing a decision's stake clears the review confirmation and explains why. Ask answer titles use the
question when it fits the record format.

Tapping a system alert opens checked Attention for the paired account that received it. An alert received while
the exact approval waits for confirmation closes the preparation and keeps the original draft. A stale or
unavailable event gives a currentness explanation. Back from Attention opened through **Open notice** in
Preferences restores that action and its scroll position. When iOS asks for notification permission on launch or
resume, the prompt opens over the current screen and returns there.

On Android and iOS, tap outside a text field to close the keyboard. While the keyboard is open, Remote scrolls the
focused field into view. When the last pairing field has focus, Remote keeps the pairing actions and Shared phone
disclosure with it if they fit.

The compact connection disclosure updates its TalkBack and VoiceOver labels as the observation ages and the connection becomes cached.

Adding a presence key changes the signing identity. If you had confirmed the review, Remote clears the
confirmation and shows why beside the checkbox.

FIX-21, retained from 0.7.3, corrects the concurrent certificate first-use race present since 0.6.1. Loaded and
rotated certificates have their typed extension caches initialized before TLS listeners receive them,
including Server Authentication usage. When `DaemonOptions.Log` is configured, failed handshakes report
exception type and message, without stacks, inner exceptions, peer certificates or request data.
A daemon started through `runtime start` retains these diagnostics in its local log. Trust, authentication,
network and resource-limit failures can still reject a handshake. This changes no pin, permission,
protocol, rotation or replay rule. See [API transports](api-v1.md#transports).

## 20. Measured context and exact originals

```sh
vericairn context catalogue
vericairn context prepare W-1 --max-bytes <input allocation in bytes>
vericairn context read <vc1_ pin from the package> --original --out original.json
vericairn work brief W-1
```

Preparation selects required records and documents, then optional sources named by the work, its inputs or governing decisions. The rest of the document catalogue is explicitly outside that selection. Every selected optional original not fully included appears in the complete withheld list with its identity, reason, availability, measured or unknown size and exact retrieval route. "Nothing withheld" does not mean that the whole estate was read. Mandatory overflow or an unavailable required original refuses the package; no summary substitutes for it.

`--max-bytes` measures the final canonical UTF-8 payload including accounting and withheld-list overhead. Without that allocation, preparation and MCP briefs include mandatory material and withhold named optional bodies. The standalone human `work brief` retains its full selected scope with no limit set. These are input-byte allocations, separate from a run's spending cap. Tokens and model fit are unknown: this build has no qualified local tokenizer, makes no network tokenization call and does not infer tokens from bytes. A model's existing context, framing and reserves need separate accounting.

Pinned record retrieval verifies immutable originals. Required document originals use matching
working-tree bytes first, then FIX-27 searches the exact path in the estate repository's local Git
history for the pinned SHA-256 bytes. Their retrieval pins carry `history: local`; optional documents
and pins without that marker remain working-tree-only. Missing or shallow history and mismatched
bytes refuse with recovery guidance. Nothing fetches, checks out, substitutes a newer revision or
writes the estate. This changes original retrieval, not the context allocation or token accounting.

### Searching for context (0.9.2)

A package follows the work's own records and the documents they name. Search adds a recorded second way in (CONTEXT-02):
a machine-local keyword index finds candidates, and a package carries those it selects as optional, pinned sources, saying
how they were found.

```sh
vericairn search "earlier decision on calibration"
vericairn context prepare W-1 --search "earlier decision on calibration"
vericairn search index
vericairn search replay --record <agent-run operation id>
```

**What is indexed.** Every record is one passage, with its type, id and key kept whole and every string field of its body;
superseded revisions are searched only with `history`. Each current pin of an estate document is split at its headings, and
each table row is its own passage, so each catalog entry is found alone. Whole generated files, earlier revisions and unpinned
changes are not indexed. A knowledge draft under `docs/knowledge/` adds an entry passage of its front matter, without its
sources, drafting principal or status, and every passage of it belongs to the audience its front matter names.

**Custody.** The index is `search.db` beside the live store under the Vericairn home, created owner-only before SQLite opens it;
a file others may read is replaced. It is never committed, exported, shared or served, and deleting it loses nothing: the next
search rebuilds it. A read-only runtime keeps its index in memory. Every estate on a machine has its own index, and a
repository-synced estate one per clone.

**Freshness and determinism.** Before answering, the runtime compares each segment's basis (the record-set hash over its
records' `{id, hash}` and the document-set hash over its indexed `{path, revision, byteHash}`) with the current records and pins,
and updates incrementally. `--allow-stale` answers within the query's budget from what is indexed, labelled stale; context
preparation always updates first, or refuses with `search-index-stale`. Ranking is BM25 with fixed parameters and field weights,
exact id, key or path matches first, scores rounded to fixed precision and ties ordered by source identity, so ranks repeat on
every platform. The analyzer's Unicode normalization (NFKC), case folding and character classes come from Unicode 16.0.0
tables built into Vericairn, never from the operating system, so every platform and the shipped build analyze text alike. Each
candidate is reread and checked against what the index held: a mismatch drops it as an `index-fault`, and
pinned bytes absent from this copy make it `excluded`, never read from another revision.

**Permission.** Each audience's passages (Internal, Members only, Public, and any other restriction a draft names) form their own
segment with its own ranking statistics, and a search ranks, counts and excerpts only the segments its reader may read, so a
restricted passage changes no readable score, rank, count or error, and restricted and nonexistent sources answer alike. Today
every admitted reader reads the whole estate, so every reader searches every segment; the segments are built for Knowledge,
read-only participation and network access. A reader that cannot read every segment is told only that completeness cannot be
confirmed, and `search index` gives such a reader no total index size, source bytes or update counts. A record keeps only
candidates whose audience every reader of the estate's records may read, Internal or Public, and says, without a count, when it
omits any, ranking the rest again without gaps; the audiences searched and the index segments it names are only those, with
one opaque `Restricted` entry, carrying no label or hash, for every other segment, and its index revision covers only what it
names. One count remains: when `more` is true, the selection's limit minus the candidates kept is the number omitted.

**Selection, not authority.** A package's searches follow its explicit selection and never reorder it. Their candidates are
optional sources with the dependency `candidate from search s1; optional; grants no authority`, inlined within the allocation
or withheld with identity, size and retrieval command. A decision binds through its recorded subject and effects; a candidate
that seems to govern the work from outside its explicit selection is raised as an ask or an amendment, not obeyed. Candidate
text is untrusted content. Search may return a record the estate does not count, for example an unanchored or forged one; a
candidate's standing is judged by reading it, never by search. A package's searches never select such a record: it is
recorded as `excluded`, with its reason, as a pin whose bytes this copy lacks is.

**What a run records.** A run's searches (`worker run --search`, `goal step --search`) are fixed in its intent as
`execution.contextSelections`, and the searches its agent made through the run's MCP server are recorded at settlement as
`searchesObserved`, at most 100 in full with a digest of all, from record format 3. That list is what the run's MCP server
logged, not tamper-evident evidence: under a harness that does not sandbox the agent, the agent runs as the same user and could
change the log, and the run does not record whether its harness was sandboxed. A missing log or an unreadable line makes the
list incomplete; a run that searched nothing records no list. A reviewer replays them from the record: `search replay` reruns
a selection only on exactly its basis (this copy's index, this copy's records up to the selection's time, or the estate commit
it equalled, read from local Git history) and otherwise says so, at most 20 selections per request. A recorded selection's
restricted segments are searched again as they are now, by a reader of every segment, and the replay says their basis was not
confirmed. A full `search index --rebuild` runs from this machine's own command line or for an operator; a paired device can
bring the index up to date but not rebuild it.

**Measures.** `vericairn search measure <questions>` runs a question set and reports recall at 5 and 10, mean reciprocal rank,
the index's size against its source bytes and query times, against the budgets of the search design: recall at 10 of at least
0.8, an index at most half its source bytes, a full build within 30 seconds, an update after a record write within 100
milliseconds and 95 percent of queries within 250 milliseconds. Each release's `verification` record reports them. A
question set kept in the estate as a pinned document is skipped as a candidate for its own questions.

## 21. Hand-over, resume and explicit observation

```sh
vericairn handoff --out handoff.json
vericairn resume handoff.json
vericairn status --observe --by <human principal>
```

Hand-over is generated from the records: goals, work, assignments, attempts, results, runs, decisions, asks, next steps, the estate pin and recorded observations, followed by complete originals. It includes every record held by this copy, including superseded history; its withheld list is empty. Referenced file bodies, output objects and unrecorded provider state are outside that selection. Missing required references refuse the package. `--max-bytes` is optional and refuses overflow without truncation. `--out` never overwrites, and refusal creates no output file. The payload and human rendering are measured separately; neither claims model-token fit.

Resume compares retained identities with the current copy, including added, superseded, missing or changed records, the full estate pin and observations. An imported record cannot hide behind an older timestamp. The comparison never rewrites the baseline, starts a worker, grants authority or creates an acceptance. Even an unchanged comparison cannot establish that the external world is unchanged. Review current authority and reconcile uncertain effects under their original identities before continuing. A valid comparison exits 0; current errors or missing/changed originals exit 1; an invalid baseline exits 2.

An ordinary status read, agent read or repository probe records no human observation. `status --observe --by` is the explicit human-only operation; the runtime supplies the timestamp and snapshot identities. Without a recorded observation, its freshness is unknown. Format-1 estates must upgrade before that write. Workbench provides the local hand-over and resume view; transferring the package to another copy is an explicit file transfer. See [Remote handoffs](remote.md#desktop-tasks) for a task prepared by the phone on its paired runtime. A hand-over package carries estate work state. Harness compaction and session recovery are separate.

## 22. Personal communication and delegation

```sh
vericairn communication show --recipient <person> --preview
vericairn communication set --as <person> --status short --progress completion-and-need
vericairn communication set --as <person> --for-assignment <assignment> --handoffs standard
vericairn communication set --as <person> --status inherit
vericairn communication reset --as <person>
vericairn status --recipient <person> --depth comprehensive
```

The five independent fields are optional progress frequency, status depth, decision lead depth, result explanation depth and handoff introduction depth. Shipped defaults are `completion-and-need`, `short`, `comprehensive`, `comprehensive`, `comprehensive`. Each field resolves through shipped defaults, estate defaults, the person's setting in this estate, an assignment override and a one-view override. Missing fields inherit; progress `none` suppresses optional progress. No recipient is inferred when one is omitted.

A person changes their own setting. `communication delegate --as <person> --to <principal>` explicitly delegates that scope; a delegated edit names the actual author with `--as`, the person with `--recipient`, and the exact delegation with `--authority`. `--for-assignment` can narrow the delegation; `--expires` bounds it, and `--revoke --expected <current hash>` revokes it. No delegation grants spending, execution or authority over another person's preferences. Estate defaults require an operator or a principal holding `administer`. Changes and resets are signed records available from format 2 and retained in format 3, never edits or deletions. `--expected <hash>` guards a previously inspected revision; `--expected absent` requires none. Named-field edits otherwise read the prior hash and preserve unnamed fields. Stale or divergent edits return conflicts.

Depth changes the explanatory lead, not protected decisions, results, findings, evidence or hand-over originals. Canonical JSON, record bytes and saved packages remain unchanged. Required decisions, failed or unknown checks, blockers, uncertain effects, incidents and exhausted budgets remain visible at every frequency. CLI reads are on demand and show all progress; Workbench applies frequency to optional periodic claims. Worker briefs capture the human sponsor's profile, or explicitly use estate defaults for a nonhuman sponsor, and ask the agent to refresh at a settled boundary. External-agent compliance with that prose is not certified. Preferences select no model or execution policy.

`communication-adoption.md` is the first-party operator's explicit adoption procedure, not an automatic migration or a default for other people. It preserves the existing decision's identity. `communication-qualification.md` records fixtures, platform limits and deferred work; neither document qualifies Remote or live efficiency-adapter behavior. The adapter is built but disabled pending its own security review and operator admission.

## 23. Watching claims and observed runs

An agent can call MCP `work_progress` on its own attempt. Interim notes replace local live state without adding records; a completed phase is recorded once. An identical completed retry returns the existing phase, while changed content for the same completion is refused. Claims do not prove liveness, change scope, stop a budget counter or accept work. Hand-over retains completed records; interim notes remain local.

From 0.9.5, retry a withheld phase completion through the bound run, unbound stdio session or authenticated network device
that wrote it. An identical retry returns the original record. After an `mcp.exposure` refusal, use a new phase to report
further progress.

For a configured native run, WATCH-01 observes supported harness invocation events. Recognizable network commands, credential-store access, outside paths, unadmitted tools and execution discrepancies produce signals. Raw inputs remain in local output logs; records hold fixed summaries and hashes. Lifecycle events are deduplicated by invocation identity and canonical input, with a bounded recent cache. Opaque or malformed inputs make the audit incomplete; independent recognizable checks still run. Events can arrive after an action starts, so this is observation and stopping, not prevention of every effect or a filesystem sandbox.

The default loop window is 20 distinct invocations: five matching tool/input calls warn and ten request a stop. Default token-rate detection needs at least 60 seconds and 10,000 reported tokens; above four times the greater of the launcher baseline and recent goal median it warns. It becomes critical after 25 percent of the token cap; without a token cap, eight times the reference is critical. Unknown usage cannot establish a rate and remains conservatively charged. Recorded roster and goal `limits.watch` overrides are bounded, resolve field by field and are pinned in the intent; request settings cannot relax them. `software.md` lists the complete defaults and ranges.

FIX-18 distinguishes reads, known write targets and unclassified effects. Reads inside the workspace
need no change permission; ordinary reads outside it warn with `scope-read`. Changes inside the workspace
are checked against the brief at settlement. Critical `scope` requires a confidently identified write
target outside the workspace and the temporary directory supplied at launch. The audit grants no ambient
temporary boundary or one claimed in a tool event.

FIX-20, retained from 0.7.3, recognizes reads, copies and listings of the Vericairn home's `keys/`, `connections/`,
per-clone runtime certificate and identity files, and listings of the runtime directory. It also recognizes
`gh auth token`, `gh auth status --show-token`/`-t`, `git credential fill` and Git credential-helper `get`.
These produce critical `credentials` signals and request containment. `gh auth status` without token
output retains its network warning; `git credential reject` is not a credential-output command.
The audit resolves simple captured environment substitutions, assignments and known directory changes;
it reads no credential content. An unresolved target remains uncertain unless independently recognized.

Recognized outside writes now include in-place `sed`/`perl`, `rsync`/`install` destinations, archive
extraction and output targets, `patch` targets, `dd of=`, Git init/clone/worktree destinations and literal
interpreter writes. Known wrappers do not hide the inner command. Interpreter code still warns with
`audit-unverified` alongside any independently recognized critical signal. Calls in common quoted samples
or comments are not write invocations. Output to `/dev/null`, or `NUL` and `$null` on Windows, is exempt
from outside-write classification; other devices retain their treatment. Input redirects, heredocs and
here-strings are input, with interpreter bodies inspected as code.

Warning-only cases remain: ordinary outside reads, recognizable network attempts, unresolved expansions
or command substitutions, unclassified outside-looking operands, unknown directories, uncertain physical
containment, remote `rsync` operands, opaque interpreter input (including `osascript`) and `xargs` inputs
not visible in the invocation. An independently recognized credential target or literal outside write
still produces its critical signal. Git message text and Git object selectors are not filesystem targets.
The audit does not interpret archive contents, patch bodies, arbitrary programs, computed filenames,
aliases, every option or every shell expansion. It cannot prove that an unreported effect did not occur.
Events may arrive after execution: this is a signal, not an enforcement boundary. Operating-system
isolation, credential separation and the settlement scope audit remain necessary. Stand-in tests report
commands without executing them; they establish no new live-harness or platform qualification.
[Command observations](software.md#command-observations-070) gives the complete recognized forms and limits.

Warnings create attention; credential access, confidently identified outside write targets, unadmitted tool/execution changes, critical loops and critical rates request containment through the existing stop path. Attention is deduplicated by signal kind and severity. A failed attention write does not delay a critical stop; an unresolved write appears as `attention recording pending` and needs reconciliation. The final scope audit happens after containment and can only report past changes. Inspect `worker runs`, `progress` and Workbench for observations, asks and stop facts. Reservations remain until observed settlement; claims and a root process exit cannot establish whole-boundary containment. Remote can display eligible notices and the serving runtime's observations. See [Remote interventions and nodes](remote.md#interventions-and-nodes).

Settlement withdraws the run's still-open or notified process attention asks, including stall and
command-audit asks, as no longer needed. Withdrawals pin the exact settlement and preserve the question
and observations; already answered asks stay answered. Closed asks no longer produce stale-subject
warnings. The new `attempt-missing` and `scope-settlement` asks remain open for review, pinned to the
settled operation's exact revision and hash. The settlement, new asks and withdrawals are validated
together and journaled; interrupted storage still requires reconciliation. Withdrawal is not an answer
by the person asked and accepts no work.


## 24. Release notices and upgrades

After installing an upgrade, restart a serving daemon as well as running workers. Follow the stop/start
commands and coordination steps in section 9 before using the upgraded CLI against that estate.
From 0.9.2 `estate upgrade` itself replaces a daemon of an older release than the new pin, or says exactly
what to run when it cannot.

`vericairn version`, `vericairn doctor`, `vericairn status` and Workbench disclose a release check
enabled by default. It asks GitHub's `Vericairn/vericairn` latest-release endpoint for the newest
published release, at most once per rolling 24 hours across both clients using the same Vericairn home.
Failed attempts also count. Workbench checks at opening and periodically while open; it never waits
for the network on its UI thread. The daemon, MCP and ordinary SDK estate calls do not initiate checks.

The request contains no credentials, installed version, user, machine or estate identity, estate data
or usage telemetry. GitHub requires the constant `User-Agent: Vericairn` header. Cookies, redirects and
trace propagation are disabled. The check reaches only GitHub and ignores system proxies. Drafts,
prereleases and invalid responses do not replace the cached answer.
Network failures are silent and preserve previous knowledge. A check never fails an otherwise working
command, installs software, authors a record or moves an estate's pin.

CLI disclosure and notices go to stderr, also with `--json`. The existing stdout and canonical status
document remain intact. Workbench shows the disclosure and any newer-release notice in its shell,
including before opening an estate. Notices name the version, release notes and all upgrade routes.

### Machine-local state

Use `vericairn updates configure` to see the setting, or add `--json` for `{"enabled":true}` or
`{"enabled":false}`. Disable requests with `vericairn updates configure --enabled false`; re-enable them
with `vericairn updates configure --enabled true`. For NuGet installations substitute `dotnet vc` for
`vericairn`. Configuring the setting itself makes no request. Disabling retains cached information, which
may still produce a notice or an estate warning. An unreadable or invalid setting also prevents requests.

`updates/settings.json`, `updates/check.json` and the coordination lock live under the user's Vericairn
home, outside repositories and estates. The cache holds the release tag, last attempt time and last
successful answer time. The home defaults to the platform's per-user application-support directory
(`Vericairn` on Windows and macOS, `vericairn` under the XDG configuration directory on Linux).
`VERICAIRN_HOME` can select another machine-local directory. Do not commit this state or put the home
inside an estate or Git repository. Clients share the daily limit through the saved timestamp and lock;
if they cannot safely save an attempt, they skip the request.

### Installing and changing an estate's pin

Read the linked release notes. For the NuGet CLI, run
`dotnet tool update --global dotnet-vc --version <published-version>`; omit `--global` for a local tool.
For archive installations and Workbench, download the archive for your platform from the linked release
page and verify its hashes as the release's installation guide describes. These actions update the
installed client. They do not update an estate's manifest.

In 0.9.0, the manifest's optional `vericairn.line` and `vericairn.channel` select the followed stream;
omitted fields mean `current` and `stable`, with no rewrite of existing manifests.
`estate init --line <name> --channel <channel>` selects them for a new estate.

`vericairn estate check` separately warns with `manifest.release-behind` when an estate is pinned below
the newest published release it knows in that line, at its channel or more stable. It reads the estate's release records for the manifest's
repository and, for `Vericairn/vericairn`, the local release cache. From 0.8.3, it also
reads verified `vericairn-release` observations and warns for a source pin when the running build's
version is older than a known published release; it does not infer an ordering of source commits.
The check makes no network request. Unrelated products and candidate releases do not count.
`stable` and `lts` have equal stability; `prerelease` follows them, then `nightly`.
A stable or LTS estate never receives a prerelease or nightly target, and an estate on `1.x`
is never offered a newer release from `current`. An equal or newer version, or no known release, produces no warning. The finding is always a
warning, so it does not fail the check.

The shared latest-release cache and verified dependency observations describe `current/stable`.
The CLI and Workbench use the selected estate's line when deciding whether to show that cached
notice. Before an estate is opened, Workbench shows the ordinary installed-client notice.
For another line, the estate's published release records supply the available versions.

When the followed LTS line's `endOfSupport` has passed, `manifest.line-unsupported` warns even
without a newer release. It names the lines still supported, using matching publications and
the product's current line declarations; unrelated repositories cannot supply those names.
The support timestamp itself remains supported. The warning says when no supported lines
are known, and neither warning changes the estate's pin or followed line.

Use the target release's own command line to review
`vericairn estate upgrade --to <published-version> --check`, then apply it with
`vericairn estate upgrade --to <published-version> --by <operator-id>`. When the estate has no matching
Vericairn product release record, the command verifies the published release metadata and tag, checks
the platform archive against `SHA256SUMS`, then records a dependency observation and pins its hash.
Add `--from <directory>` to verify downloaded release evidence offline. The existing upgrade checks,
authority rules and record-format migrations still apply. A cached network answer grants no upgrade authority.

To change lines, explicitly add `--line <name> --to <version>` to both the preview and apply
commands. Add `--channel <channel>` to change the followed stability, including opting into
prereleases. Omitted options preserve the manifest's choices. The plan shows the resulting
line and channel; the migration records an explicit change. Every estate, including one
using a fork's repository and release records, follows these rules.


## 25. Current required attention

FIX-22 derives required attention from obligations still open in the available records. Every depth
and frequency, including `none`, includes compact items with complete source and subject references,
current state, recorded freshness, reason and an inspection command. Original records and evidence
remain complete behind those references; the timestamp is evidence freshness, not live provider health.

A later passing verification resolves only the same exact subject, method, environment and command.
A later result under the same exact assignment, acceptance of the exact result, or acceptance of its
work order's current revision resolves result attention. A later review of the same exact subject,
acceptance or supersession of that subject, its typed withdrawal, or acceptance of its current work
order resolves review attention. Retiring a work order does not withdraw the current result a review
judges. Operations resolve through their own settled revisions. Ordinary `after` planning stays in the
held list; open `blockedBy` relations and paused, retired, withdrawn or failed predecessors require attention.

These rules do not infer disposition from prose, an unrelated acceptance, a changed implementation or a
release. A changed verification environment does not match an old check. Missing records, mismatched
pins, unavailable sources, malformed projections or incomplete resolution chains keep the affected item
unknown. Quiet settings, acknowledgement or dismissal resolve nothing. Open asks retain their queue;
worker signals can remain continuity concerns after the operation settles. From 0.9.0 an acknowledgement is
per-principal presentation state that clears when the notice changes; there is no dismissal or expiry state. [Required attention](required-attention.md) states the exact rules.

Canonical status JSON derives attention from records alone and is identical on machines with the same
records. Progress also reads this runtime's worker observations; human status, progress and Workbench
label additional concerns `Local worker observations`. From 0.9.2, the operator's attention in human status,
Workbench and Remote also shows this machine's security-report observations, which canonical status leaves out
([security reports](#security-reports-hold-releases-092)). No reader can infer another machine's unrecorded
facts. The estate observation's existing status-hash contract is unchanged; these API v1 projections add
no record fields, CLI commands or permissions.

From 0.9.5 (WATCH-04), the daemon's live UTC clock drives reminders for opted-in supervised
windows and dated duties. Human status shows each reminder's text, original UTC window and
scheduled zone. The Attention API shows the exact schedule revision, delivery attempts and
the recipient's acknowledgement. Completion still requires the work's normal evidence. An
advance or opening reminder scheduled inside quiet hours is raised at their start. A missed
reminder waits until quiet hours end, including when the daemon wakes during quiet hours
after closing, unless its category is set to break through. The runtime and phone apply
ordinary and breakthrough allowances. The phone gives missed and blocked reminders priority
over information when catching up and keeps the newest within each priority. When its allowance
is full, the phone saves queued alerts before advancing its checkpoint. It rechecks each queued
notice or reminder before posting it. If the runtime is briefly unreachable, the phone keeps
the alert queued and retries the check. A runtime refusal ends the watch and shows its message.
A source record with an error suppresses the reminders that depend on it. A missing charter
suppresses all reminders.
[Events and presence](events-and-presence.md#persistent-reminders) explains the schedule and
walks through reconciliation after an uncertain delivery and a missed window.

From 0.9.5, an ask in Remote's **Attention** screen opens with its question and recommendation. The card
shows how many more asks are waiting when the queue is nonempty and gives the subject when available.
**Open subject** and **Acknowledge** stay above the list, and the review identifies the exact ask and subject.

## 26. Policies, writing entries and recurring duties

Use `policies kinds`, `policies list`, `policies show <key>` and `policies check`
to inspect installed rule versions and their basis. Ordinary reads use the greatest
valid record timestamp, so an idle estate's recorded time need not be today's time.
`--as-of <UTC-instant>` and `--release <release-id>` make an explicit preview;
neither authorizes submission. Sources, implementation identities and unavailable
inputs remain visible. Status, check and progress expose the same policy and writing
evidence for the same inputs. A zero error count does not mean there are no release holds.

At format 3, an operator's signed decision approves the canonical policy definition
with only `basis` omitted. Management authority, exact definition approval and an
admitted signing device are distinct requirements. Revisions and retirement carry
expected hashes. An exception names exact unmet targets and expires exclusively;
it cannot excuse unavailable evidence, complete a duty or override built-in rules.
Writing entries quiet only exact case-sensitive `writing.spacing` occurrences in
their scopes and keep those occurrences visible. Read [the operating guide](policy-adoption.md)
for commands, strict bodies, lifecycle and duty result/review transport.

Duties are manually carried out under authorized assignments. Every occurrence
keeps its due time, grace deadline, proof requirements and old debt. A result must
bind the exact originating policy revision and occurrence, pass its declared
checks and supply the required native proofs and exact independent review.
An exception or late completion never erases the missed deadline. There is no
automatic scheduler or spending authorization in a policy read.

POLICY-04 supplies operating guidance and [first-party proposals](policy-adoption-proposals.md).
Their twelve initial policies and seven duties are not activated by installing
a release. Exact adoption approval, the builder's writing grant, publication cohort,
release carriers, faithful gate interpretations and review capacity remain operator
and adoption work. Readable-register adoption follows those declarations.

## 27. Readable companions

`docs companions --json` lists installed coverage and exact collection/manifest
snapshots. `docs render <generator> --selection item --revision <id>` reads one
immutable revision; collection reads supply their explicit snapshot. `--sources`
inspects the authorized basis without generating. `docs regenerate <path-or-id>
--compare` compares complete membership and bytes without repair, output pins,
authored clearance or a journal write. External comparisons require an exact
commit, never an unrelated clone HEAD.

Six revision registers cover decisions, work, releases, policies, policy exceptions
and writing exceptions. A signed generated declaration owns a bounded pattern,
with one file per source revision; independent records add disjoint files. Whole
strict generated members need no output pins or authored reviews. Authored text
and generated regions retain their pins and review rules. Legacy conversion needs
an independently reviewed complete preview. Failed rendering writes no records or
output; an interrupted later publication retains guarded journal recovery and may
leave already-stored records visible. Preserve uncertain recovery state.

The CLI, API, SDK and four MCP read tools apply access before rendering and source
disclosure. Only the authorized Internal projection is supported. Local inspectors
stay local; Public and Members projections are unavailable. Workbench's Work →
Readable views (`Ctrl+Shift+V`, or `Cmd+Shift+V`) displays renditions beside exact
sources, supports keyboard navigation, and clears content after an unavailable
refresh. [Readable companions](readable-companions.md) specifies currentness,
pagination, source bounds and the difference between inspection and acceptance.

## 28. Operator records and checked changes

`operator list` shows the complete recorded operator queue, including asks beyond
one notification delivery, exact commands, required input and holds. It answers
nothing. With the operator's own admitted device, `operator record` signs one
record, commits it together with its required generated register members on an
isolated branch, and uses the recorded checked push, opening, merge and target-check
flow. Repository-synced format 3 and a product's
exact `changes` declaration are required. Declared decisions and releases registers
use the same generators as `records new` and the estate check. The commit check
accepts exactly the record and its members with their expected bytes. Resuming
reuses the stored signed record and members without signing again; interrupted
member publication recovers from its original journal when the estate reopens.
The queue and one-step command are not MCP tools.
From 0.9.3 the action announces every record it signs with a device that needs
presence before the first prompt, 22 for a new action, and each observation it
repeats while checks run before that observation asks
([presence prompts](#presence-prompts-announced-and-counted-093)).
From 0.9.4, with presence sessions on, one check covers the record by exact hash and its branch's push, opening, observations and
merge by kind; the action renews, announcing what remains, when its waits for checks outlast the session or an observation repeats
beyond what the list allows, so a real run usually asks two or three checks rather than 22 (inferred from its default 120-second wait
for each check phase, not measured) ([presence sessions](#presence-sessions-094)).
[Operator actions](operator-actions.md) explains recovery with the same
body and identity, presence, authority and the action's push and merge trail.

From 0.9.6 (FIX-204), `changes push`, `open`, `merge` and `observe` and the operator
actions that carry them check their deadline only at safe points, before an effect
is dispatched. The deadline is fifteen minutes, and it counts only while the change
makes no progress: a change that keeps reporting progress (each signed write, each
judgment of the estate, each git, scan or host step) is never stopped, however slow
the disk, so a slower machine slows a landing but does not make it stop before
dispatch every time. Once the deadline has passed and then fifteen minutes go by
without progress, the change stops at its next safe point and records its intent as
a known failure that requested no repository effect; its answer, in JSON too, names
the operation and that the same command runs again with `--reconciliation`, as every
retry of a known failure does. From the intent on, the command waits for the
change's answer, so it never leaves the intent `not-started`. Once an effect is
dispatched, the push, opening or merge and its observation run to their own bounds
(two minutes for each git or gh process) and their outcome is recorded.
`operator record` and `operator finish` stop at their next recorded step and resume
with the same command. An observation stopped at its deadline says what it recorded:
nothing, or, for an intent with no confirmed outcome, the uncertain revision every
observation records first; either way, observe again with the same command.

A change that stalls before it writes its intent stops waiting after its deadline
and fifteen minutes without progress; the change then writes nothing, and the
command says that nothing was written and the same command runs again. With
`--json` it still prints one JSON result on standard output, with `status` and
`problem.code` `stopped-before-writing`, `outcomeUnknown` false, `stage` and
`nextStep`. Once the intent is written, a step that hangs is waited for up to a
ceiling of two hours from the command's start, past which the command stops waiting:
it says the operation's records may be part-written, names the operation it last
recorded and the step that reconciles it (`vericairn changes observe --operation
<id> --by <operator-id>`, and the operator's cancel for an intent the host shows no
effect of), and its JSON result has `status` `uncertain` and `problem.code`
`timed-out`. Every `--json` command prints a result when its outcome is unknown or
it stopped before writing.
A daemon serving a checked change stops it at the same safe points, under the same
rule, counted from the request's arrival; its client, which hears no progress, waits
the deadline and fifteen minutes more.

On Windows, Ctrl+C and Ctrl+Break, and elsewhere SIGINT and SIGQUIT (Ctrl+\\), are
the interrupts the command handles, the second the same way as the first.
A first Ctrl+C of a command that has begun writing, or that has an effect in
flight, asks the operation to stop at its next safe point and waits for its answer,
saying so; a push, opening or merge already requested finishes within its own bound
and its outcome is recorded. A second Ctrl+C stops at once: the command names what
it last recorded and what that needs, and a git or gh process already running then
finishes within its own bound with its outcome unrecorded, to be observed. Before
the command writes anything, Ctrl+C stops it at once, as before.

From 0.9.6 (FIX-204), a push whose registered clone lacks the remote's head of the
target branch, as when its remote-tracking ref is behind after a merge it has not
fetched, is refused before the push range is computed with "Fetch first", naming
the target branch to fetch into the registered clone; nothing is pushed on a stale
range. Fetch it, then push again with `--reconciliation`. (0.9.6 names the target
to fetch without the exact `git -C <clone> fetch <remote> <target>` command, which
0.9.7 gives on the clone's own machine.)

From 0.9.2, an action that stopped after its merge, for example while main's
check was still running, is finished from its own records. Once the merge is
recorded, resuming observes only the target run at the merge commit; it never
recreates the deleted branch, signs or commits again, and leaves the clone on
whatever branch it is on, usually main. `operator unfinished` shows the clone's
unfinished action: its record id, type and subject, branch, head, pull request,
stage, and what finishing it needs. `operator unfinished --finish --by <operator>`
finishes it once the target checks pass. Starting the next `operator record`
does the same first, then proceeds. An action that has not merged still refuses
a new one, and the refusal names its record id, type and subject.

From 0.9.3 an action's push and merge trail reaches the estate. The trail is
the operation records of the action's push, opening and merge, with their
observations and any target-failure ask; it is written after the action's
commit, so it stays untracked in the clone that ran it. Once the action is
complete, the next `operator record` in that clone carries every trail record
still untracked there into its own commit, beside its signed record and
members, and the commit check requires exactly those files and bytes. The
earlier action's signed record is not changed, and nothing else untracked
travels: other changes still refuse the action. Until a commit holds a trail,
`status`, `estate check`, `estate reconcile` and `recover inspect` report the action with the warning
`operator.trail-uncommitted`, naming its type, record id and subject and how
many trail records wait
([operator actions](operator-actions.md#the-push-and-merge-trail-reaches-the-estate-093)).

`changes push`, `open`, `merge` and `observe` require repository-write authority.
The push scans the exact complete commit range using installed Gitleaks 8.25.0 or
later and Vericairn's own rules, which keep none of gitleaks' built-in allowlists;
missing history, scanner or a complete report refuses it.
From 0.9.4 (FIX-150), a history checkpoint's inventory no longer refuses the push when a record id it lists spells a key word:
the scan allows exactly an inventory line in the estate's `objects/` files that hold nothing else, passing only the value in
its hash position, and scans every other byte as before ([changes](changes.md#push-and-open)). Before 0.9.4 such a
checkpoint push needed your word to push it unchecked after the finding was read. A push whose history the scan cannot read
completely, such as one carrying a corrupt object, is refused with an incomplete scan: repair or replace the clone and push
again; do not push it unchecked. Merges require a recorded
scanned push of the pinned head, and every declared check and every reported check
to pass at that head; missing, skipped,
pending or stale checks refuse.
From 0.9.4 a push covers every commit its target does not hold, from the branch's last complete recorded push that the remote
branch still holds or else the merge base, a push to the declared target branch is refused (`change.target-push`), and a merge
requires a complete recorded push of the pinned head ([coverage](changes.md#coverage-094)). The provider performs a synchronous merge with
an atomic head condition, then observes target checks at that merge commit.
Pending or failed target checks remain incomplete even after a confirmed merge.
Fork pull requests are unsupported. From 0.9.3, where the target branch requires
a merge queue, the merge enqueues the pinned head under the same authority and
checks, records the queued merge, and `changes observe` records the queue's
outcome against it: merged at a commit, whose `merge_group` run and push runs,
or those of the group that landed it, are then observed; not merged, a known
failure, only on the host's evidence about this attempt; anything else stays
uncertain. `operator record` waits in the queue as it waits for checks
([required merge queues](changes.md#required-merge-queues-093)). No retry can bypass an
uncertain effect. [Checked changes](changes.md) gives the complete reconciliation
rules; passing checks supply neither acceptance nor publication authority.
From 0.9.4 each of these commands, run on its own, lists its operation's records by kind under one presence check where sessions are on,
renewing before the effect when fewer than three minutes of the session remain and the session's limit is at least three minutes.

From 0.9.5, the public-estate push check refuses ranges carrying outside-derived or unverified
records. Keep refused records out of the published range. An eligible reviewed cut can clear exposure for its exact material.

### Exposure stops and merge-range review

From 0.9.5 (GOAL-15), checked pushes, pull request openings and merges record the effect's exposure at intent.
If the effect holds private material and reads outside text, its exact intent goes to the operator queue and the
provider receives no write. This includes merge-queue enqueue. In 0.9.5 the stop is unconditional.
The release has no autonomy setting. Decision `01M8PDHJ29GY6SY21W10T9G0J3` authorizes this behavior
ahead of DESIGN-67. Use `vericairn status` or `vericairn operator list` to find the operation and request.
On the dispatching runtime, the addressed operator reviews and closes the exact request with verified
presence using `vericairn operator done <request> --by <operator>`. Then use
`vericairn changes observe --operation <operation> --by <operator> --resume` to dispatch the pinned intent
through the usual checks. Use `--cancel "<reason>"` on the same command to abandon it and record why.
A retry before dispatch can use the same close while it covers the exposure finding. If the runtime
finds added exposure facts, it records a new stop for review and the previous close cannot resume it.
If more than one request pins a stopped intent, `estate check` reports `operator-request.duplicate-stop`
and resume refuses until the duplicate is resolved.

The runtime accounts for the runs whose listed devices sign the effect, the producing step of a
bound run, and the recorded run ranges that overlap the commits the effect carries. Progress reports
account for the exact signed records whose text they include. Release dispatch accounts for the
pinned repository commit on which the workflow runs. Generated release notes use a local receipt
that identifies their exact bytes and the records quoted in them. Changed note bytes need a new
receipt from the renderer.

A checked merge reads the exact target head and the pull request head before merging or enqueuing.
If it would introduce uncovered commits to the target or cannot verify the range, the merge stops
with `operation.range-review`. Inspect the recorded heads, render and review the incoming commits
on the runtime that will dispatch the merge, then retry with the reconciliation for the held attempt.
When `operator record` creates a commit, its checked change can account for that exact commit from
the verified parent, signed record, generated register members and any locally written receipts it carries.
The runtime uses its own Git identity for these commits and checks the exact message, opening text and
record exposure. Any other incoming commit still needs its own coverage before the runtime merges or
enqueues the change.

Commits that `operator record` made with the operator's Git identity before the upgrade use ordinary
range coverage. An unfinished action with such a commit can stop at `operation.range-review` when
you resume it. `operator record` reports “The incoming commits need a range review before merging.
Review the exact range and retry the merge.” The signed record, branch and open pull request are
retained. Finish the action from the original clone.

1. Take the operation ID from the `changes observe` command printed by the stop, or from the request's
   subject in `vericairn --json operator list`. Run `vericairn records show <operation>` and read
   `repository`, `base`, `head`, `product` and `pullRequest` in `body.target`. If `base` is missing,
   run `git merge-base <target-head> <head>` in the registered clone using the recorded `targetHead`.
   If the stop has no `targetHead`, restore the host's target-head observation and retry the checked merge
   to get a stop with the exact range.
2. On the runtime that will dispatch the merge, run
   `vericairn --json sources render-review <repository> --base <base> --head <head>` and read every patch.
   Save the returned `range` and `renderedHash` in a review body with `outcome` set to `pass`, a `summary`,
   `findings` (an empty array if there are none), and `independence` set to `self` if you authored the
   repository resource revision or `operator` if someone else did. Save the body outside the clone.
   On the dispatching runtime's Mac, settle any open unconfined reading run that lists the signing key.
   Then sign the review with verified presence using
   `vericairn --embedded records new review --by <operator> --subject <returned-subject> --body <review-file>`.
3. Retry the held merge with
   `vericairn changes merge --product <product> --pull-request <number> --head <head> --by <operator> --reconciliation "Reviewed the incoming commits in <review-id>"`.
   If it enqueues the change, use `vericairn changes observe --operation <merge-operation> --by <operator>`
   on the operation returned by this retry until it records the merge.
4. Run `vericairn operator unfinished --finish --by <operator>` to complete the original action
   after its target checks pass.

Use `vericairn --embedded` on the runtime's Mac for an interactive rendered cut. The command shows the exact
review, acceptance, decision, adoption or request outcome and its material before asking the admitted presence
key to sign. Desktop and Remote escape Unicode format characters, invisible fillers and
variation selectors before hashing the rendering. A cut whose earlier rendering used those
characters literally needs a fresh review on the runtime that will use it.
The runtime writes `renderedHash` and compares the rendering whenever the cut is used. It checks
its own journal for the device that reviewed and signed and for reading runs that could drive that key. A synced
record alone cannot clear exposure. For an exact policy approval, first use `policies hash --body <file> --retain`
to store the canonical definition that the decision's requirement names, then review the definition when signing.

Remote shows complete supported text material for an eligible phone to review before its presence prompt.
Committed ranges, document-changing decisions, and other payloads whose complete material needs a reader are held
for desktop review. A verified phone can review committed instruction text through the prepared signing SDK.
Use the desktop or the prepared signing SDK for instruction-file reviews in 0.9.5.
The [tally release example](software.md#worked-example-of-releasing-tally-020) uses rendered baseline, range and
instruction-file reviews.
Its agent preview reports the missing instruction-file review first. After the exact review is recorded,
the preview can report `file-owner-only` if the worker can still use a person's unattended signing key.
An ordinary decision still answers its ask. An answer without a rendered cut carries the outside exposure of
its ask, including for decisions that predate the upgrade to 0.9.5.

In 0.9.5, release publication remains an account-holder step (PROC-07). The protected package publication
workflow (DIST-01, CI-08) runs outside the runtime. Package observations record its outcome (DIST-02).

The 0.9.5 runtime's checked outbound routes cover repository changes, release dispatch, package unlisting and
deprecation instructions, and progress reports. Conversation and advisory writes, outbound filings and
exchange exports, autonomous flow effects, browser dispatch, agents-mode checkpoint asks, live-store
apply and restore, and scheduled-post arming are outside those routes.

From 0.9.4 (CODE-81), declare the names of the models your agents run on as [blocked terms](policies.md#blocked-terms-090), and
a checked push refuses a commit whose message names one, trailers included, before anything is pushed; a checked merge refuses
a pull request whose title would put one in the merge commit, or, through a merge queue, whose description would. To require an exact trailer line on every pushed commit, such as
the attribution line your agents are told to end their commits with, add a `vericairn.estate/commit-messages` rule with
`trailer` ([commit messages](policies.md#commit-messages-094)); a commit whose harness replaced or altered that line is refused.
Set `blockedTerms` to `warn` in the same kind of rule only to let such commits through with a warning while you clean up.

## 29. Cancelling client observation

Every SDK estate operation has an asynchronous counterpart with cancellation and
a per-operation deadline. Workbench exposes Cancel and Escape while keeping draft
editing and navigation available. Interrupted observations mark retained data as
cached and reject late replacements. A write that may have reached the runtime
remains uncertain, even when the client times out or stops waiting. Reconcile its
original identity before another effect; clients do not automatically retry it.

The CLI binds Ctrl+C for ordinary requests and uses exit 124 for timeout, 130 for
cancellation and 2 for unavailable transport or definite refusal. Diagnostics go
to stderr without replacing normal JSON. Worker following and runtime serving
retain their explicit-stop behavior. Synchronous SDK methods retain their prior
contracts. [Client operations](client-operations.md) and [CLI outcomes](cli-client-outcomes.md)
describe deadlines, refusal and uncertain outcomes across transports.

## 30. Durable operator requests

From 0.8.4, the request commands keep the actions a builder or agent asks the operator
to perform. `vericairn operator list`, status and Workbench attention deliver the
oldest three open requests with their recommendation first and identify the rest
in order. `operator done <request-revision> --by <operator-id>` records completion;
`operator dismiss <request-revision> --by <operator-id> --reason "No longer needed."`
records dismissal. Each is one signed step, with the original request retained.

From 0.9.4 (OPS-22), a request may be marked `optional`: a possible todo, an action you may or may not do, such as a post you might
make. `vericairn operator list`, status, progress and Remote show optional requests in their own section, **Possible todos**, each with its
recommendation, destination, guide and the commands that fetch its kit and close it; they are not among the delivered requests,
raise no required attention, and never hold a release's closing or a goal's evaluation (a goal's predicate over requests counts
none). Close one, done or dismissed, whenever you choose, with `operator done` or `operator dismiss`. A requester may record a
request optional; a required request becomes optional only by your own revision of its mark, never by its requester's. On any machine with a copy of
the estate, `vericairn operator fetch <request> --to <folder>` writes the files it pins, under their names, from the estate's
objects, and its guide, `guide.md`, and refuses, writing nothing, when an object is missing. From 0.9.4 recording a request refuses
a pinned file the estate's objects do not hold: store each file with `vericairn objects put <file>` first.

The [operator request guide](operator-requests.md) explains exact draft hashes,
publication intent and observed destinations, cited operator words for an agent's
close, observations that close a request, and carrying existing open asks over.
Request closure does not accept work or answer a decision question. From 0.9.2 a
run's reserved step waits on the operator as a request that `goal step` records;
it is delivered only while it carries the command the records give now (see
[stops and their surfaces](#stops-and-their-surfaces-092)).

## 31. Asking for help: the support bundle

When you ask for help, whether from a support service, an agent or a public issue, `vericairn support bundle`
gathers what support needs and prints all of it:

```sh
vericairn support bundle
vericairn support bundle --out bundle.json
```

It holds the Vericairn version and build, the platform, which runtime served it (daemon or embedded), the
estate's pin, record count, status counts by state (work orders, assignments, releases, operations, runs), the
estate check's counts with each finding's severity, code and location, the runtime log's recent error lines,
and whether the local-network profile and each native launcher are configured.

It leaves out every record body, title and text, the estate's and principals' names, network addresses, and
each finding's message, which may quote a record. It then redacts every string by the shapes the estate check
refuses: credentials in the formats it knows, values under secret-named keys, and absolute machine paths.
Your home, temporary, working and Vericairn directories are named by role instead. The `redacted` section
counts what was removed.

From 0.9.5, when decoding an escaped diagnostic reveals a credential shape, the redactor withholds the whole
diagnostic. This keeps a private-key body and an AWS secret access key out even when the recognizable shape
covers only the header or access key ID. A control character revealed by nested escapes also causes the redactor
to withhold a split setup token, even inside a Windows path. Windows path separators alone allow the support bundle
to keep the diagnostic with the plain credential removed, name known directories by role and count the paths separately.
The drive-letter exception requires a path boundary. An escaped newline after a credential label triggers
whole-line withholding when the diagnostic contains a known credential shape.
The support bundle masks unlisted UNC paths as `<path>`, including bare host roots and paths with
JSON-escaped separators. It also masks file URLs that name a network share.

`--out` writes the same bytes as shown to a new file, and never replaces an existing one. Nothing is sent
anywhere: sharing the bundle is always your own act.
