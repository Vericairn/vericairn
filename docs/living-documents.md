# Living documents

A living document follows facts that can change: a README, an operator guide or an
authored page with generated regions. Declare its repository-relative path, source,
triggers and review requirements with `vericairn docs declare`. Frozen release
documentation sets keep their issued bytes and are never declared living.

## The document covers its own file

In 0.8.3, FIX-50 makes the document's own file one of its covered paths, even when
the declaration names only `release` and `decision` triggers. If its bytes differ
from its latest clearance, `docs living` shows it due with a `covers` reason that
names the document, the clearance and the changed content hashes. Missing content
also makes it due. Byte equality is exact, including line endings.

An own-file change uses the highest level in the declaration: `remind`, `warn` or
`refuse`. Thus a document declared at `refuse` for releases becomes due at `refuse`
when its own text changes, even if its explicit `covers` trigger has a lower level.
`status` shows the same reasons; `estate check` and `progress` include them as
`document.due` findings at `warn` or `refuse`. The API, MCP and Workbench use the
same document state. Release submission uses that derivation too: an applicable
document due at `refuse` holds the release before intent or dispatch.

A clearing `document-review` has outcome `current` or `revised` and pins the exact
bytes. Reviewing the new bytes clears the own-file reason everywhere; `needs-change`
does not. For an estate file, a newer `document-revision` can also clear its own
content when its author meets the declaration's `clearedBy` (never for
`independent`) and the declared checks pass. Explicitly declared covered paths still require a clearing review of
their content identity. Existing reviews remain usable: their `content` pin covers
the document itself, and their separate `covered` pin covers the declared paths.
No declaration rewrite or replacement review is required merely to adopt this rule.

```sh
vericairn docs living
vericairn docs review docs/guide.md --by <principal id> --outcome current --summary "Checked the revised claims."
```

The declared checks and `clearedBy` requirement still apply. A failed required
check prevents clearance. Whole generated documents under the strict generation
contract prove currency through fresh generation; authored clearance does not
replace that check.

## What each outcome declares

A review's outcome says what the reviewer did, not whether the document changed.
`current` is the reviewer's judgement of the current exact bytes, whoever revised
them: a reviewer who reads another principal's revision and finds that it holds
records `current`. `revised` declares that the reviewer revised the content itself,
so it counts as self review, whoever pinned the bytes. `needs-change` finds the
document stale and leaves it due.

So a document declared `clearedBy: independent` is cleared by a separate reviewer's
`current`. In this example a builder revises the guide and pins its bytes, and a
separate reviewer reads those exact bytes and clears them:

```sh
vericairn docs pin docs/guide.md --by <builder id> --summary "Describe the revised workflow."
vericairn docs review docs/guide.md --by <reviewer id> --outcome current --summary "Checked the builder's revision."
```

The review records `independence: independent-agent` for an agent reviewer, or
`operator` for the operator. The builder's own review is self review whichever
outcome it records. From 0.9.3 (FIX-113), when a separate reviewer records `revised`
on such a document, the `document.cleared-by` refusal names the `revised` outcome as
its cause and points to `current`. The independence rule is unchanged: nothing
relabels a self review or clears a document for it.

A pin also leaves every current generic `review` of the earlier revision reading
`record.subject-stale`. [Following up reviews after several
pins](#following-up-reviews-after-several-pins-094) shows how a reviewer answers
each one.

## When a declared check fails

A failed declared check refuses a clearing review with `document.check-failed`,
and nothing is written; `needs-change` is still recorded with the failed check, and
the document stays due. From 0.9.3 (FIX-122), the refusal names what failed. Its
message gives each failed check with what it found, and the refusal carries one
`document.check-detail` child finding per problem, as information beside the
refusal's error, in the text output and in the `findings` of `--json`.

For `links-resolve`, each link that does not resolve is a child finding located at
the document's repository-relative path with the link's line and column, such as
`docs/guide.md:3:17`. It names the link as the document writes it and why it fails:
the link leads outside the repository, or it names a path in the repository that
holds nothing. Columns count characters from 1. The check's summary, which a review
records, names the first links that fit in it and counts the rest; the refusal's
child findings name every one. Neither names an absolute path or quotes the
document beyond its links.

From 0.9.4 (FIX-138), `links-resolve` passes over a link written inside code: a
fenced code block, an indented code block or an inline code span, as Markdown reads
them at the top level, in list items and in block quotes. Such a link is an example
of Markdown, such as an owner's `AGENTS.md` shown for an estate's root, and is never
followed. A fence ends with the quote or list item it opened in, and an inline span
ends with its paragraph, heading or list item. Where the reading is uncertain, the
link is checked. A broken relative link outside code is still refused, and each
finding keeps the line and column it had before 0.9.4. Before 0.9.4 every link in the text
was checked, so an example's link that resolved to nothing refused the clearance.

```text
ERROR document.check-failed records/document-review/...: A failed check refuses the clearance (links-resolve: Links in docs/guide.md that do not resolve within the repository (1): ../../other-repo/example.md at line 3, column 17, which leads outside the repository.); record needs-change, or fix the document and review it again.
INFO document.check-detail docs/guide.md:3:17: links-resolve: ../../other-repo/example.md does not resolve, which leads outside the repository.
```

A failed check other than `links-resolve` has one child finding at the document's
path with its summary. The refusal, `document.check-failed` and the clearance
rules are unchanged.

## Which bytes are compared

For a revision with `hashMode: authored-revisions-v1`, `hash` and `bytes` describe
the authored content with only the generated revision payload removed. Both marker
lines, the title, body, line endings outside the payload and any byte-order mark
remain part of that identity. Older pins without `hashMode` still compare the
whole file. Document reviews continue to pin the complete reviewed file.

A generated history is also compared with its records. Changing only a generated
line leaves the authored hash alone, but makes `docs living` due and produces a
`document.revisions` finding in `estate check`. Refreshing restores the lines from
their records. A missing, repeated or misplaced marker is a failure, never an
instruction to hash the whole file instead.

From 0.9.4 (FIX-157), the `document.drift` error that `estate check` reports for
a pinned file that no longer matches its pin names both digests, each labeled: the
digest the revision pinned and the digest the file has now. Before 0.9.4 it showed
only the current digest, right after "pinned it". For an authored-content pin, the
message adds that both digests cover the authored content, not the generated
revision history, so neither is the digest of the whole file. The code, location
and guidance are unchanged:

```text
ERROR document.drift docs/guide.md: The file changed after revision record 01M7Z7031YJ03ZBM1GFWN3998T pinned it. The revision pinned sha256:0a8500668ad06e3eec553899611bf4ffdf37c09d6b4f666f85522a889e85c45a; the file now has sha256:113e0be308c76fc8107b9594dd94b35eac326816e424722297ce0a840d5c677c. Record a new document-revision that supersedes it.
```

Estate files use the working tree, including uncommitted changes. Other repositories
use their registered clone's HEAD, or the latest clearing review's commit when Git
proves that HEAD is its ancestor. A newer or divergent HEAD with changed content
is due. This is FIX-23's rule, shared by ordinary document views and the gate.

For a release's own repository, submission compares the exact prepared release
commit and observation compares the actual build commit. Both the document and its
declared covered paths use that selection. When the selected release commit differs
from the commit shown by ordinary `docs living`, the same derivation runs against
those selected bytes. No gate substitutes a different HEAD, fetches or checks out
files. Documents in other repositories retain their own commit selection.

An external document without a clearing review is due. An unreadable comparison
is also shown as due with its cause; the applicable refuse-level gate holds. A
missing registered commit requires the clone to be supplied with that commit.
Only the operator's existing signed, expiring grant for one document, version and
submitting principal can except an unregistered clone's comparison. The release
evidence names that grant, and other due reasons still hold the gate.

See the [operator guide](operator-guide.md#16-living-documents)
and the [record-format guide](record-format-v2.md#living-documents-due) for declarations,
review fields and the other triggers.

## Generated revision histories

From 0.9.0, `docs pin --convert-revisions` converts one
Markdown document's opening hand-written history from its existing revision pins.
The builder performs this migration explicitly; installing the build changes no
estate document. Conversion requires the exact current whole-file pin, preserves
every historical line's date and wording in the conversion record, and refuses
a line with no record or an ambiguous match. No old record is rewritten.
Generated payloads use LF line endings, like other template regions; conversion
metadata retains the original line text and its line endings.

The generated `revisions` region follows the level-one title. Its lines are newest
first: `Revision N, Month D, YYYY: carries decision X: summary` when a decision is
named, or the same dated line with its summary otherwise. The design-revisions
policy applies its existing date, ordinal and explanation rules to the first line
inside the region. The region uses the template marker convention and the
`vericairn.estate/revision-history-v1` generator with `version=1`; existing pinned
template definitions and their single-line generator remain available.

Each pin regenerates this region. The displayed ordinal comes from all the path's
revision records in time order, with id breaking ties. Concurrent authored-content
pins are retained together, so regenerating after a merge gives each a distinct
ordinal. The stored `revision` integer is advisory for this mode. Generated text
can be replaced without changing the bytes that its pin hashes, including the
pin's own revision line. Whole generated companions keep their source-based
verification and do not receive authored revision regions.

From 0.9.6, when a pin would write a generated revision history and a previous
revision exists, the new identifier sorts after the previous revision's identifier.
The new pin is dated at the current time or the previous revision's recorded time,
whichever is later. If the previous identifier encodes the last millisecond of
year 9999 or a later time, the operation returns a `record.id-order` finding
before writing records or refreshing the file.

Context packages and exact original reads return the bytes selected by the pin's
mode. For authored-content pins this means empty revision markers and the complete
authored body; generated history can be rendered from the records. The Git adapter
can retrieve those same hashed bytes from local history, while old whole-file pins
still retrieve their exact complete files.

## Correcting a revision's summary

A revision's summary is part of its signed record, so a mistake in it is corrected
by a successor record, never by editing the record. The document's bytes stay as
they are. `docs pin` refuses unchanged bytes for a whole-file document, and its
`--render-template` refreshes only an estate template instance or a converted
revision history; from 0.9.3 both refusals name this route.

For a whole-file document, write the successor yourself:

1. Read the current pin. `docs pin` with the unchanged bytes is refused and names
   it (`current pin <pin id>`); `records show` prints it.
2. Check the file against it: its SHA-256 (`shasum -a 256 docs/guide.md`, or
   `Get-FileHash docs/guide.md` in PowerShell, written as `sha256:` and the
   lower-case digest), its byte count (`wc -c < docs/guide.md`) and its path all
   match the pin.
3. Write the successor's body with the pin's own `path`, `title`, `hash`, `bytes`
   and `mediaType`, the next `revision` and the corrected `summary`, and record it
   with `--supersedes` naming the current pin.

```sh
vericairn docs pin docs/guide.md --by <author id> --summary "Corrected summary."
vericairn --json records show <current pin id>
vericairn records new document-revision --by <author id> --body successor.json --supersedes <current pin id>
```

```json
{"path": "docs/guide.md", "title": "Guide", "hash": "sha256:<the pin's hash>", "bytes": 1234,
 "mediaType": "text/markdown", "revision": 3, "summary": "Corrected summary."}
```

The original record keeps its bytes and signatures; the successor supersedes it.
A successor of any pin but the current one forks the document and is refused with
`document.multiple`. From 0.9.3, a successor whose `hash` or `bytes` differ from
the file it names is refused with `document.pin-content`. Either refusal writes
nothing. For a converted history or a template instance, `docs pin <path> --by
<author id> --summary "Corrected summary." --render-template` records the
correction with the authored bytes unchanged and regenerates the history line.

A correction does not rewrite what was found in the record it corrects. From 0.9.3
(FIX-120), `estate check`, `status` and the progress report give a finding of the
estate's repository and policy checks on a superseded record, such as
`writing.spacing` in its summary, as historical: the finding keeps its code,
severity and location, and its message names the record that supersedes it.
Record validation's own findings are not marked.
Every occurrence stays reported, and history is scanned in full. A finding on the
current record is reported as before, so a new mistake in the correction is never
hidden by the historical one. A writing exception is for an intentional token, not
for an accidental spelling since corrected.

## Following up reviews after several pins (0.9.4)

A generic `review` judges one exact revision of its subject. When a builder pins
new revisions of documents that reviewers judged that way, each of those reviews
still pins the earlier revision, and from then on reads `record.subject-stale`: the
subject has moved on, and the judgment needs reconsidering. This recipe follows up
every such review after several pins. It is synthetic, adds no record type or
authority, and runs as a check in the product's tests, word for word.

In the example, `docs/guide.md` and `docs/setup.md` each have a pin by the builder,
`<guide-pin-id>` and `<setup-pin-id>`, and a current generic review of that pin by a
separate reviewer, `<guide-review-id>` and `<setup-review-id>`. `docs/guide.md` is
also declared living, cleared by anyone the declaration admits. The builder revises
both files and pins each against its current pin:

```sh
vericairn docs pin docs/guide.md --by <builder-id> --expected <guide-pin-id> --summary "Describe the new setup step."
vericairn docs pin docs/setup.md --by <builder-id> --expected <setup-pin-id> --summary "Add the new setup step."
```

With `--json`, each pin prints the new pin's `id` and `hash`: `<new-guide-pin-id>`
and `<new-guide-pin-hash>`, then `<new-setup-pin-id>` and `<new-setup-pin-hash>`.
Keep these receipts. Before anything else writes, read what the pins did:

```sh
vericairn --json records show <new-guide-pin-id>
vericairn --json records validate
vericairn docs living
```

`records show` gives each new pin's `path`, `hash` and `revision`. `records
validate` reports one `record.subject-stale` warning for each review of an earlier
revision, located at that review's record and naming the pin that superseded its
subject: here the warning at `<guide-review-id>` names `<new-guide-pin-id>`, and the
one at `<setup-review-id>` names `<new-setup-pin-id>`. `docs living` still shows
`docs/guide.md` current, cleared by `<new-guide-pin-id>`.

These are two different questions. Living-document due status, which `docs living`
shows and `estate check` reports as `document.due`, asks whether a declared
document still holds against its triggers; a `docs review`, or a pin by an author
its `clearedBy` admits, answers it. `record.subject-stale` asks whether a judgment
of an earlier revision, a generic review or an acceptance, still stands for the
current one; only that judgment's successor answers it. A clearance never answers a
stale review, and a generic review never clears a living document.

A qualified reviewer, here an agent other than the builder, so that its reviews
record `independent-agent`, then reads each exact new revision and records a
successor review of it, one for each prior review: `--subject` names the new revision by its
id and hash, and `--supersedes` names the one review it replaces. The body says what
the reviewer found. Save as `guide-review.json`:

```json guide-review.json
{"independence": "independent-agent", "outcome": "pass", "summary": "Read revision 2 of docs/guide.md: the new setup step is accurate and complete.", "findings": []}
```

The setup guide's new step holds, but one example lacks its output, so its review
says so. Save as `setup-review.json`:

```json setup-review.json
{"independence": "independent-agent", "outcome": "findings", "summary": "Read revision 2 of docs/setup.md: the new step holds, and one example lacks its output.", "findings": [{"severity": "warning", "summary": "The example after the new step does not show its output."}]}
```

```sh
vericairn records new review --by <reviewer-id> --subject document-revision:<new-guide-pin-id>:<new-guide-pin-hash> --supersedes <guide-review-id> --body guide-review.json
vericairn records new review --by <reviewer-id> --subject document-revision:<new-setup-pin-id>:<new-setup-pin-hash> --supersedes <setup-review-id> --body setup-review.json
```

With `--json`, each review prints its receipt too, the new review's `id` and `hash`:
`<new-guide-review-id>` is the first one's `id`. Keep these receipts with the pins'.

The outcome is the reviewer's verdict on the bytes it read, never a pass written to
clear a warning: a review recorded without reading the revision, or with an outcome
the reviewer did not reach, hides exactly the judgment the warning asks for. Leave a
warning standing until a reviewer has read the revision. The earlier reviews stay
as they are, superseded and kept; nothing deletes them.

`supersedes` names one record, so each stale review needs its own successor. One
narrative that describes both documents, such as a review of a whole package or of
a result, can supersede at most one of the earlier reviews and pins neither new
revision, so it disposes of neither judgment: the other review stays stale, and the
replaced one loses its exact subject. Then read the outcome again:

```sh
vericairn --json records show <new-guide-review-id>
vericairn --json records validate
```

Check that the new review's `subject` is the exact new revision, its `by` the
reviewer and its `supersedes` the review it replaces, and, where the estate requires
signatures, that its `signatures` are those of the reviewer's admitted device. No
`record.subject-stale` remains for these reviews; any other finding, historical ones
included, is still reported as before.

### When a run stops part way

A script that pins and reviews in one run can stop after some of its writes
succeeded, for instance because it expected no warnings after the pins. Don't run
it again from the start. Keep the receipts it printed, and continue with only what
remains:

- The pins are recorded. Running a pin again is refused and writes nothing: its
  `--expected` names a pin that is no longer current, and its bytes are unchanged.
- A successor review that was written has answered its review. Running it again is
  refused with `reconcile.successors`, because that review already has a successor.
- `records validate` lists the reviews that are still stale, each naming the pin
  that superseded its subject. `records show` on that pin gives its hash, so the
  remaining successor reviews can be written even when a receipt was lost.

If the run above stopped after the first successor review, `records validate`
reports only the warning at `<setup-review-id>`, and the second successor review is
the one command left. Never delete an earlier review, and never add a living
clearance, such as a `docs review`, to quiet a stale generic review: neither
answers it.

## Template sections (0.8.4)

[Templates](templates.md) add exact version pins and per-section states to authored
living documents in record format 3. `docs new` creates an instance; `docs sections`
shows each part's evidence; `docs brief --section` supplies complete measured
context; `docs review --section --fidelity` reviews a selected part. A passing
review clears no sibling. Required sections must be reviewed at sufficient
fidelity, and no section may be due or failing before the document is current.
Existing triggers, covered paths, policy rules and release gates still apply.
Generated parts keep their generated-region comparison, quoted parts preserve
exact record text, and neither synthesis nor a template grants acceptance or
other authority. Existing non-template living-document behavior is unchanged.

## After a publication

`vericairn docs pass <version>` gathers the documents still due for that publication.
It uses the same due-state evaluation as `docs living` and the release gate, selecting
only documents with a release reason that names the exact publication record.
Documents already cleared for it and documents due only for other reasons are absent.
After another publication supersedes the release reason, its remaining documents
appear in the newer publication's pass. The pass is a current review queue, not a
historical snapshot of the queue on publication day.

Each entry names its declaration, repository, covered paths (including its own file),
reasons and existing review assignments. Registered clones supply added, modified
and deleted paths between this publication's commit and the preceding publication
of the same product. The first publication lists covered files as added. Later work
at clone HEAD is not attributed to the release. Missing commits, missing sources
and documents in other repositories have explicit comparison notes; no clone is
fetched or checked out. Record summaries from the release window provide context,
with matching estate document revisions, decision document lists and estate result output paths
also identified beside each document.

```sh
vericairn docs pass 0.2.0 --product widget
vericairn docs pass 0.2.0 --product widget --json
vericairn docs pass 0.2.0 --product widget --output artifacts/docs-pass
vericairn docs pass 0.2.0 --product widget --document README.md --document ROADMAP.md \
  --assign-to <reviewer id> --by <assigning principal id> --key DOCS-REVIEW-1
```

Use `--product` when more than one product published that version. The optional
assignment selects all listed documents unless `--document` is supplied; repeat it
for a group. A declaration id distinguishes identical paths in different repositories.
The reviewer can be a person or agent, including the builder. The assigning principal
needs operator or local-engineering authority. A new work-order key identifies the
review task. The runtime validates its ordinary work order and assignment together,
pins their publication and document sources, and rechecks that every selected document
is still due before storing. `work brief <key>` gives the reviewer the covered paths,
file changes, comparison gaps and pinned record context. The reviewer uses the ordinary
attempt and result flow and `docs review` for each document. Assignment clears nothing;
the declaration's checks and independence requirement still apply.

The pass also prepares unified patches for declared authored `README.md`, `ROADMAP.md`
and `docs/releases/README.md` front documents. The README's current-release sentence
and date are updated; the roadmap moves its current marker to the published version;
the releases index gains a current entry while retaining the earlier publication's
text. The supported README forms are the sentence “The current published release is
0.1.0, from” followed by its date on the next line, and a `Current release: 0.1.0` line.
Roadmap headings use `## 0.1.0 — current published release` and
`## 0.2.0 — planned`; the index uses `The current published release is **0.1.0**`.
Missing or ambiguous markers need a manual update and are reported as notes.

`--json` includes each patch, its base commit when applicable, and before/after hashes.
`--output` writes one `<declaration id>.patch` per selected front document. It refuses
existing patch files. Inspect the proposed changes and their source basis before
applying them. The pass never edits source documents, clears a review, commits a file
or changes a frozen version directory or its checksum index. Applying, committing
and reviewing a proposed update remain separate actions. A partial assignment store
returns its receipts with a reconciliation problem; inspect the original work order
and batch before retrying.

The API provides `GET /v1/documents/pass/{version}?product=<id or slug>` and
`POST /v1/documents/pass/{version}/assignments`. The latter accepts `by`, `reviewer`,
`key`, the displayed `release` pin and an explicit `documents` array of declaration
pins. Both return typed responses, including problems; SDK callers use `DocumentPass`
and `DocumentPassAssign`, or their cancellable asynchronous counterparts. See
[API compatibility](api-compatibility-0.8.4.md#publication-documentation-pass-docs-12).

## Holds, reads and sends (0.9.5)

Before freezing the release's guides, check the operator procedure and the format-3 additions
against the resolved build and the independently reviewed journeys.
[Operator procedure](holds-reads-sends.md) · [Format-3 additions](record-format-v3.md#holds-reads-and-sends-095)

- Compare the CLI, Workbench and Remote views. Follow a refused launch check to its fact and remedy.
  Compare the bounded run card with an exact step check. Compare the local reading intervals and exposure
  stops with the signed records. Keep inaccessible or unreadable evidence visible as such.
- Check both exact MCP reads and derived views. A withheld document is identified by its revision record
  and the listed pin retrieves that record where permitted. Confirm that a withheld selected source leaves
  the selection incomplete, and that the serving runtime accounts for an allowed bound read.
- Check one exact repository baseline, later range reviews and the conditions for a worker-observed clean
  commit. Check that the instruction inventory's close follows the approved paths and bytes across unrelated
  commits, and that a changed inventory requires a verified-presence revision.
- Check that ordinary settlement leaves an unconfined reading interval open. Check the liveness-based batch
  and the separate individual signing path. Check that the runtime accepts verified Android presence
  signatures through the SDK for both reconciliation and instruction-file reviews. Remote in 0.9.5
  offers neither. Phone support for both is **planned in REMOTE-13**. The shipped reconciliation
  procedure uses a locally enrolled presence device on the runtime's Mac with the Secure Enclave helper.
- Check that checked changes, release dispatch, package intents, and progress updates reach the outward-effect
  stop when they hold and read. Check that the runtime verifies the exact rendering and verified-presence
  signature when it uses an individual-record cut. Keep RUN-10's launcher redesign and ID-18's read-only
  triage tokens marked as planned.

After publication, use `vericairn docs pass 0.9.5` to see the declared documents still due for that
release. For each one, review the exact revised bytes and run its declared checks. Record the outcome
with `docs review <path>` under the declaration's required independence, then inspect `docs living`
to verify the clearance. An ordinary living-document review keeps the guide current. It does not
supply a repository baseline or a cutting review for an exposed run.
