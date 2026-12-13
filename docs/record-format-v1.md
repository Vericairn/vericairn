# Record format 1

A Vericairn estate is a body of records. A record is one immutable fact: a charter, a principal, a decision,
a work order, a status change, a review, an acceptance. Records are never edited; a later record supersedes an
earlier one. Everything else (status, who may do what, what is accepted) is derived from the records.

Every record written in format 1 keeps format 1's rules, in whatever estate it lives, with one exception: once the
estate is at record format 2, an admission recorded without a signature counts only when the signed move to format 2
lists it (see Signatures, devices and admission). Records written after an estate moves to record format 2 follow
[record-format-v2.md](record-format-v2.md), which describes only what differs.

## Envelope

Every record is a JSON object with these keys and no others:

| Key | Required | Meaning |
|---|---|---|
| `format` | yes | `vericairn.record/1` |
| `type` | yes | kebab-case record type |
| `id` | yes | ULID, 26 upper-case Crockford base32 characters |
| `at` | yes | authoring time, `YYYY-MM-DDTHH:MM:SSZ` (UTC, whole seconds) |
| `by` | yes | ULID of the authoring principal |
| `subject` | some types | `{type, id, hash?}`: the record this one is about; `hash` pins the exact revision |
| `supersedes` | optional | ULID of the record of the same type this one replaces |
| `body` | yes | type-specific object |
| `hash` | yes | `sha256:` + 64 lower-case hex digits over the canonical envelope without `hash` and `signatures` |
| `signatures` | optional | `[{algorithm, device, signature}]`: signatures over the content hash by admitted devices; verified on load |

From 0.9.2, a new record's `by` names a principal the estate holds when the record is written, whatever its `at`, and a
record whose `by` names no record or a record of another type is refused (`record.author`). A record already in the estate
keeps its reading and is reported as information. An unsigned `by` remains the author's claim; only a signature by a
device admitted for that principal authenticates it ([record authors](record-format.md#record-authors-092)).

## Canonical form

Hashing uses the compact RFC 8785 form: object members sorted by UTF-16 code units, strings escaped only as RFC 8785
requires (`\" \\ \b \f \n \r \t`, other control characters as `\u00xx`), no whitespace. Numbers are restricted to plain
safe integers (|n| ≤ 2^53 − 1); fractions and exponents are rejected, so money is written in minor units and durations
as integers in the unit their field names (a verification's `durationMs` is in milliseconds).

Files use the readable canonical form: the same ordering and escaping, two-space indentation, LF line endings,
one trailing newline. A file whose bytes differ from that form is invalid; `vericairn records format` restores it
without changing content or hash.

## Where records live

`records/<type>/<yyyy-MM of at>/<id>.json`. Independently authored records normally use distinct ULID file names, so ordinary
merges add files. Reusing an identifier or changing existing record bytes is not a supported merge; divergent revisions
of a shared predecessor are semantic conflicts surfaced as findings.

## Types

Run `vericairn records describe` for the current list and `vericairn records describe <type>` for fields. Format 1
admits twenty-four types. Since release 0.1.0: estate, principal, authority, decision, product, resource,
document-revision, work-order, work-status, review, acceptance, retirement, assignment, attempt, result, amendment,
device, admission, reconciliation, release and migration. Since 0.2.0: verification, observation and operation. Reserved
for later releases: object. A release can add a type or an optional field without changing the format number; an older
release refuses what it does not know, so an estate records the new kind only after upgrading to the release that reads
it (the product record's optional `release` object, the destination and the artifacts a complete release carries, came
with 0.4.0; 0.4.0 and 0.4.1 were withdrawn before publication, so 0.4.2 is the first release an estate can upgrade to
that reads it; `software.md` describes it). This list was corrected for 0.3.1: the 0.2.0 and 0.3.0 copies still list
release and migration as reserved.

## Work: brief, assignment, attempt, result

A work order is the unit of work. An **assignment** delegates it to a contributor under a brief (outcome,
sources, permitted changes, prohibited effects, workspace, limits, expected outputs, review criteria,
recovery) and pins the exact work-order revision. An **attempt** is one contribution, authored by the
contributor and pinned to the exact assignment. A **result** is what an attempt submits (outcome, summary,
outputs by hash, evidence, checks, limitations, unresolved effects, next step), pinned to the exact attempt;
it is a claim to inspect. Its outcomes are `completed`, `partial`, `blocked` and `abandoned`; a failed check belongs
in `checks` with outcome `failed`, not in the result's outcome. An **amendment** asks to change the brief and authorizes
nothing. Acceptance of a
result pins the result's hash and follows the work order's policy: results toward milestones need the
operator; results of ordinary work may be self-accepted under `self-accept-ordinary-work`.
In 0.7.2, `vericairn work brief <key>` renders the recorded brief with verified required document originals
available in this copy, measured context and an explicit withheld list; missing mandatory originals refuse it.
Record-format-1 rules remain unchanged by this derived artifact (see [software.md](software.md#context-packages-070));
`vericairn work observe <key>` shows what happened.

## Signatures, devices and admission

A **device** record binds a public key to a principal with its platform, custody strength (`windows-cng`,
`macos-keychain`, `linux-secret-service` or `file-owner-only`) and permitted connectivity profiles; it is signed by its
own key to prove possession. An **admission** record, authored by the operator or under the `administer` scope and
pinned to the exact device record, admits the device to author records; a superseding admission with status `revoked`
and `revokedAt` ends it. The root operator's admission of a device that signed that admission itself is the estate's
first authority and is accepted once in its history, for its first device; every later device is admitted under the
signature of a device already admitted (release 0.4.2 and earlier accepted any such self-admission). In an estate at
record format 1 an admission recorded without a signature counts while the charter leaves signatures optional, and a
required-signature policy binds only records dated after the current charter revision, a date being what a record's
author wrote; so at format 1 anyone able to add records can still admit a device by an unsigned admission, and `estate
check` does not tell. From the move to record format 2 an unsigned admission counts only when the signed migration lists
it ([record-format-v2.md](record-format-v2.md#moving-an-estate-to-format-2)). A signature is `ecdsa-p256-sha256` over
the 32 digest bytes of the record's `hash`, encoded as a 64-byte base64url value in IEEE P1363 form. On load, every
signature is verified against its device's public key; a signature by a device of another principal, by an unadmitted
device, before its admission, or from its revocation onward is an error. The estate's `policies.signatures` is
`optional` or `required`; when required, every record dated after the current charter revision must be signed (a later
revision of the charter moves that point), so a clone without an admitted device key is read-only. Private keys stay
in the device's custody on its own machine, outside the repository. Custody options include the Windows key storage
provider (`windows-cng`), the macOS keychain (`macos-keychain`), the Linux secret service (`linux-secret-service`),
or a file in the per-user state directory (`file-owner-only`). `VERICAIRN_HOME` overrides that directory. The CLI
picks the signing device for the author automatically. From record
format 2 a device keeps its identity across renames and key rotations
([record-format-v2.md](record-format-v2.md#a-device-keeps-its-identity)).

From 0.9.4 the charter's policies may also state `presence`, `per-signature` or `per-action`, in an estate at record format 3. It
says how many presence checks a person's device asks for: `per-signature`, one check for every signature with a key that needs its
owner's presence, as before 0.9.4; `per-action`, or no `presence` at all, lets an operator action ask one check for a list of its
signatures it announces first, a presence session, where the release build's helper and the Mac's macOS version allow it
([operator's guide](operator-guide.md#3-principals-devices-and-admission)). Every runtime honors it for every person's device in the
estate, and the stricter of it and the device owner's setting on the key's machine wins: either saying `per-signature` makes every
signature ask its own check, and an owner cannot loosen the estate's setting. Any other value is refused, and a runtime reading one
anyway counts it as `per-signature`.
Under required signatures only a charter revision the root operator signs changes it; under optional signatures an unsigned charter
revision can change it either way, as it can every charter policy. The field is additive within format 3, but a reader before 0.9.4
refuses a charter whose policies hold a member it does not know, so write it only after every writer of the estate has upgraded. The
setting is honored by software, not enforced by the hardware.

## Where records are kept: profiles, the live store, objects

The manifest's `profile` is `repository-synced` (the default: record files in the git repository are canonical and
each machine's runtime keeps a derived live store, a SQLite database under the per-user state directory keyed by
estate and clone, refreshed on every open and never committed) or `local-only` (the live store is canonical and no
record file exists; the directory holds only the manifest). Objects are content-addressed by SHA-256 behind one
provider interface: the repository's `objects/` directory, or a SQLite store beside the live store under
local-only; every read verifies the bytes against the name and a mismatch is reported, never served.

## Divergence and reconciliation

Two clones that each add records merge as pure file additions. When both revised the same record, two successors
supersede one predecessor: the loader reports `reconcile.successors`, `status` lists it under Reconcile, and
`vericairn estate reconcile` shows every such task (divergent revisions, duplicate work-order keys, duplicate
results). A **reconciliation** record about the predecessor keeps one successor and withdraws the others, which
then count as superseded by the kept one; nothing is merged silently and nothing is deleted.

From 0.9.2, one writer at a time writes a working tree: every runtime takes the tree's exclusive write lock in
`.vericairn/write-lock/` from judging a write until it is stored, so two runtimes on one tree no longer both write
records the estate then finds invalid together. Duplicates written before that, or met at a merge, are never repaired
automatically; the [operator guide](operator-guide.md#one-writer-per-working-tree-092) gives the recovery: inspect
both, keep one, and settle the other under its record type's rules. From 0.9.2 a reconciliation about one of several
operations recorded independently under one identity keeps one and withdraws the others, signed by the operator or a
principal with the `local-engineering` scope ([record format](record-format.md#settling-operations-that-share-an-identity-092)).

## Export and restore

`vericairn estate export` writes a zip holding the records, objects, manifest and documents with an inventory of every
entry's size and hash and a summary whose hash covers the inventory. `vericairn estate restore` verifies every byte
against the inventory before writing anything, restores into an empty directory as a repository-synced estate whatever
the source profile was, and then shows what the copy holds. An export carries records and bytes: no keys, sessions,
credentials or authority, so a restored copy verifies every signature and signs only with a device admitted and held
where it runs; while its charter leaves signatures optional it can still author unsigned records (at record format 2,
never an admission).

From 0.7.2, verification refuses duplicate inventory paths, duplicate archive members (including the inventory and
summary), unsafe relative paths, and file/directory or normalized-name collisions before creating destination
material. Names use `/` separators; case aliases are conservatively refused on every platform, with canonical
Unicode equivalence and case folding on macOS and trailing-dot/space aliases and device names checked on Windows.
Restore verifies and extracts the same members from one open archive, rechecks each member's buffered bytes before
writing, and creates each target without overwriting. The manifest's existing conversion to `repository-synced`
is retained. Restore is not an all-or-nothing filesystem transaction. An I/O failure or source change during extraction can leave earlier verified files in the destination;
restore does not report success in that case. Inventory hashes establish byte integrity, not the exporter's identity
or authority; record signatures are still checked separately.

From 0.9.3, each inventory entry also carries `mode` as a JSON string, with Git's regular file modes `100755` for an
executable file and `100644` for any other regular file. The archive entry's attributes carry the same mode for other
tools. Restore reads the mode from the verified inventory alone and applies it on Linux and macOS. An unsupported mode
string gives `export.entry-mode` at the member path. Restore never creates a link, a directory or a special file from
an archive member. It creates the destination and any parent directories needed to place the regular files. An entry
without `mode`, as every release before 0.9.3 wrote it, restores as before. From 0.9.5, a present `mode` of any other JSON
type, including `null`, is malformed inventory metadata and gives `export.format` at `export/inventory.json`. Previous
releases that read the mode gave `export.entry-mode` at the member path for those values.

From 0.9.4, an export also carries the owner's agent instruction files at the estate's root, each one present as a file of
exactly the name the estate check allows there, with its bytes and mode, and the restore writes it back like any other
member. Export skips a directory of an exact instruction-file name, and estate check reports it as
`layout.unexpected`. A link or special file such as a FIFO at one of those names is refused based on its
file type, before the exporter opens it or writes an archive. An export written before 0.9.4 lacks the
owner's instruction files and restores as before.

## Software: resources, observations, verifications and operations

A repository the estate uses is a `resource` of kind `repository`, identified by its `rootCommit`, which adoption always
records, and by its GitHub `owner/name` or its https remote when it has one; never by a path on a machine. Adoption is
observation: `vericairn sources adopt` records the resource and a first `observation` and changes nothing in the
repository, so uncommitted work is preserved and a missing remote account prevents no local inventory.

An `observation` pins an exact subject revision and carries flat facts with an as-of time (for a repository:
commit, branch, remote, whether the working tree is clean, modified and untracked counts, tags, recent
history) and its limitations. It is a fact as of that moment, not health.

A `verification` pins an exact subject and names the exact `commit` checked, the `method` (command,
github-actions, manual), the `command` when one ran, the `environment` (strings only, never a path), the
`role` of whoever checked (self, independent-agent, operator, automation), the observed `outcome` (passed,
failed or unknown; a command that did not finish is unknown, never failed), the exit code and duration,
evidence (the command output is stored as an object and named by hash) and limitations. `vericairn check
run` records one from a command; `vericairn check observe` records automation's claim from a workflow run
as the host reports it. Evidence, never permission; historical once the subject changes.

An `operation` is an intended external effect under an original `identity`. It is recorded as `not-started`
before anything is dispatched, and every change of what is known is a superseding revision: `dispatched`
(with `dispatchedAt`), `observed-success` or `known-failure` (with what was `observed`), `canceled`, or
`uncertain` when the provider cannot say whether the effect happened. The validators refuse an operation
that starts in any state but not-started, a revision that changes the identity or provider, a transition
the state language does not allow, a second current operation under the same identity, and a retry after
an uncertain, failed or canceled outcome that does not say how it was reconciled. From 0.9.3 a new revision
also keeps the intent and every target fact of the revision it supersedes
([record format](record-format.md#an-operation-keeps-its-intent-and-target-093)). The transport response
is not the effect; `vericairn release submit` and `release observe` write these records.

## Rules that are enforced, not merely documented

- The estate record is authored by its own operator principal, and only that principal may author its own
  principal record (the root of trust). Other principals are admitted by the operator or under the
  `administer` scope.
- A review states its independence (`self`, `independent-agent`, `operator`) and the validator checks it
  against who authored the subject.
- Acceptance pins an exact subject hash. Milestones are accepted by the operator; ordinary work may be
  self-accepted only under the `self-accept-ordinary-work` authority scope, or accepted by another principal
  under `accept-work`. If the subject changes afterwards, a current acceptance is reported as unresolved, not invalid.
  From 0.9.2, a principal other than the operator accepts only on reviews that passed: a new acceptance whose
  `basis` names a review with outcome `findings` or `fail` is refused (`acceptance.basis-outcome`). An acceptance
  already in the estate keeps its reading and is reported as information. The operator's acceptance is unchanged.
- A current record whose subject is pinned to a revision that has been superseded since is reported as referring to an
  earlier revision (`record.subject-stale`, a warning), unless the latest revision answers it, as the publication
  of the exact release candidate and the withdrawal of the release do; an admission follows its device across
  revisions instead ([record-format-v2.md](record-format-v2.md#a-device-keeps-its-identity)). A record about an
  earlier revision of a release that was withdrawn since, such as a review of a first candidate that was corrected
  and then withdrawn, is information naming the withdrawal (`record.subject-withdrawn`). Once a referring record is
  itself superseded, its `record.subject-stale` and `acceptance.unresolved` findings stop; a replacement that still pins
  an earlier subject revision remains flagged. Historical records still undergo structural, hash, signature and
  authority validation, so supersession never repairs an invalid pinned hash. This applies to both record formats.
  From 0.9.4, [the living documents guide](living-documents.md#following-up-reviews-after-several-pins-094) shows how
  each stale review of a document revision is followed up after several pins.
- Document revisions pin files under `design/` and `docs/` by hash; editing a pinned file without a new
  revision record is a drift error.
- Decisions keep the operator's words verbatim in `statement` and carry a `synthesis`: a clean, thorough restatement
  for display. A decision without a synthesis is reported as a warning. `vericairn decisions` lists them and
  `vericairn decisions <id>` renders one as Markdown.
- Retirement records register temporary artifacts with a removal condition; once retired, the path must be gone.
- An attempt and its result are authored by the assignment's contributor; one current result exists per
  attempt (a correction supersedes); an output whose file is present in the repository must have the hash
  and size the result claims when the result is authored, and later drift of that path is reported as
  information; a completed result with a failed check is a warning for the reviewer (`result.checks`) until a
  current acceptance recorded after it accepts the result itself or its work order, and from then on information
  naming that acceptance and whether it was a self-acceptance (`result.checks-accepted`).
  From 0.9.2, a new result's output `location` carries no URL scheme such as `https:` and is refused when it
  does (`result.output-scheme`); an external reference goes in `evidence`. A result already in the estate
  keeps its reading and is reported as a warning.
- `vericairn estate check` warns when prose runs a word into a number ("October13"), outside code spans and identifiers.
- `vericairn estate check` also enforces the repository allowlist, file-size limits, LF endings, UTF-8,
  no symbolic links, no machine-specific absolute paths, and no credential-shaped strings or secret-named keys. The
  allowlist names what an estate repository holds at its root: `estate`, `records`, `design`, `docs`, `objects`,
  `README.md`, `LICENSE`, `bootstrap`, `bootstrap.ps1`, the per-clone `.vericairn` (never scanned, like `.git`), and
  git's and GitHub's metadata: `.git`, `.gitignore`, `.gitattributes`, `.github` and, from 0.6.0, a `.mailmap`, which
  shows the history's names and addresses as one author in git's own views; it is scanned as text and travels in an
  export like `.gitattributes`.
- From 0.9.4, `vericairn estate check` warns about a hook definition, an automatic approval or a value that looks like a
  secret in the owner's agent instruction files at the root, naming the file, the line and the kind and never the value,
  and about a repository's own instruction files at the root of its clone registered on this machine, as untrusted input
  ([the MCP guide](mcp.md#owner-instructions-at-the-estate-root-093) lists what it reads).
