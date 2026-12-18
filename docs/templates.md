# Templates and document sections

0.8.4 added declarative templates to Community. A template
states what a document contains, how each part is made, and what evidence clears
it. An instance is an authored living document with an exact template pin. The
existing record format remains 3.

A template grants nothing. Its role names require existing principal or roster
standing. Its owner records responsibility, and its options cannot authorize an
operation. Installation, synthesis, generation, a passing check and a section
review never supply acceptance, publication permission or a policy exception.

## First-party contracts

The six first-party contracts below are at `1.0.0`. They are available
through `templates list` and `templates show` without copying files into an estate.
Each generated section names its installed `vericairn.estate/*-v1` implementation
and `version=1`; changing emitted meaning requires another version.

| Template under `vericairn.estate/` | Authored parts | Generated parts |
| --- | --- | --- |
| `design-document` | Answer, vocabulary, design body, records and compatibility, journeys and implementation notes | Recorded revision, verbatim operator words, linked work orders and decisions |
| `open-decisions` | Optional context and historical numbering | Current asks, their recommendations, consequences, states, answer links and decision statements |
| `design-index` | Optional catalogue narrative | Every current pinned Markdown document under `design/`, ordered by path |
| `release-notes` | Release outcome, changes, compatibility, validation and limitations | Recorded published releases |
| `readme` | Overview, getting started and navigation | Recorded published releases |
| `roadmap` | Direction and sequencing | Complete release-placement rows |

The roadmap groups only typed `work-order.placement` values with `kind: release`,
by product identity, exact version and carrier identity. It neither infers a
placement from prose nor includes backlog or unplaced work in those rows. Fresh
generation and `vericairn.estate/roadmap-placements-v1` both check the complete
selection, including removals, duplicate keys and incorrect groups.

Design decisions select records whose `documents` list names the instance path;
their `answers` identify the related asks. Work orders select those decisions'
`affects` references or work inputs naming revisions of the document. Open
decisions use ask identities, which survive revisions; historical numbering
remains authored context. Quoted statements retain their full wording inside
fences, with their exact UTF-8 byte counts and hashes. If Markdown normalization
would alter whitespace, or the text resembles a generated-region marker, the
quote is an escaped JSON string that decodes to the exact original bytes. A
release view can be limited with the existing `scope.product` choice.

`design-document` has `changes-records: no` by default. Set it to `yes` when
records change, making the compatibility section required. Semantic coverage of
records, journeys, proposed work and agreement between answer and body requires
independent evaluator judgments with exact evidence. No generator invents those
judgments or an authored clearance.

## Create, write and review an instance

Retain template JSON under `docs/templates/` in the estate, or install an immutable
contract through the host's `TemplateCatalog.Register`. The catalogue validates
every contract against installed primitives and refuses conflicting content for
one id and version. Instance pins contain the namespaced id, semantic version and
SHA-256 of canonical JSON; whitespace changes do not change that identity.

```sh
vericairn templates list
vericairn templates show example/design --version 1.0.0
vericairn docs new example/design docs/design.md --version 1.0.0 --by <owner> --title "Design"
vericairn docs sections docs/design.md
vericairn docs brief docs/design.md --section overview --json
vericairn docs review docs/design.md --section overview --fidelity draft --by <reviewer> --outcome current --summary "Read the overview and its sources."
```

`docs new` requires an exact version, author and title. It refuses an existing
destination, prepares the declaration and complete initial content before storing
anything, and uses ordinary record admission and content checks. The author is
the initial owner. The path is an estate file under `design/` or `docs/`. The
optional `--level remind|warn|refuse` defaults to `warn`. The optional
`--configuration` reads a JSON object with only `options`, `scope` and `overrides`.
Creation lays out every section's purpose and fills quoted and generated parts.
It records no document revision, review or acceptance.

Write authored parts normally and pin the document with `docs pin`. Use
`docs pin --render-template` to refresh the instance's declared generated regions
and pin the resulting bytes together; its revision line then names the new pin.
An agent's
ordinary result identifies each produced section using its exact payload hash,
optional UTF-8 byte count, document path and exact living-document reference.
The hash excludes the heading and section boundary markers. Whitespace and line
endings remain significant. The runtime refuses a result that names different
current bytes or writes an authored part marked `personOnly` as an agent.

Review one section with `--section` and `--fidelity sketch|draft|final` together.
The runtime reads the content and sources and executes its checks. For evaluator
rules, `--judgments` reads a JSON array of `{rule, verdict, summary, evidence}`;
`verdict` is `passed`, `failed` or `unknown`, and `evidence` lists exact section,
selected source and referenced record hashes. Each required rule needs its own
verdict. A qualified evaluator or operator must be independent of the recorded
writer. A judgment cannot replace a deterministic check. Failed, unknown or
unjudged evidence cannot clear a section. `needs-change` preserves the failed
or unjudged evidence and leaves the section due.

`docs sections` and `docs brief` accept `--commit` for an existing declaration
whose source is another repository. That repository's installed document source
must provide the exact commit. These reads never substitute a working tree or
fetch external inputs. `--json` preserves response objects and diagnostics.

If creation stores its declaration but output publication stops, its response
contains the declaration receipt and `reconcile-required`, and the CLI exits 2.
Keep that identity. Reopening the estate verifies the original template, prepared
bytes and destination before recovery. An intervening file edit is preserved and
holds further writes. Reconcile the original batch before retrying creation.

## Adopt an existing estate document

`docs adopt` attaches an exact template to an existing authored estate file under
`design/` or `docs/`, or to root `README.md`. Its default preserves every file
byte, existing revision record and existing living-document duty. It adds a new
declaration, superseding an existing untemplated declaration when present. It
does not infer which authored passages should become generated, rewrite headings
or grant a review. Missing template sections remain visibly missing.

Inspect the template, exact file hash and current declaration first. For a
document that is already living, `--expected-declaration` is its current **record
hash**; `--expected-content` is the SHA-256 of the complete file bytes, including
line endings and any BOM. Both hashes use the `sha256:` prefix.

```sh
vericairn templates show vericairn.estate/roadmap --version 1.0.0 --json
vericairn docs adopt vericairn.estate/roadmap design/roadmap.md --version 1.0.0 --by <owner> --expected-content <file hash> --expected-declaration <declaration hash> --configuration roadmap-options.json --preview
vericairn docs adopt vericairn.estate/roadmap design/roadmap.md --version 1.0.0 --by <owner> --expected-content <file hash> --expected-declaration <declaration hash> --configuration roadmap-options.json
vericairn docs sections design/roadmap.md --json
```

Omit `--expected-declaration` for an undeclared file. Omit `--configuration` when
the default headings and choices fit. A configuration contains only `options`,
`scope` and reasoned `overrides`. For example, a numbered design heading can be
kept without editing its text:

```json
{
  "options": { "changes-records": "yes" },
  "overrides": [
    { "section": "answer", "action": "rename", "heading": "1. The answer, and what this document decides", "reason": "Retain the document's authored numbering." }
  ]
}
```

The exact version and `--by` are required; the author becomes the instance owner.
`--title` defaults to the current declaration's title, or the file name without
extension. `--level remind|warn|refuse` defaults to `warn` and affects only a new
declaration's decision trigger. Existing triggers, levels, checks, clearers and
generated regions are copied in full. `--preview` defaults to false and always
returns JSON when selected. It signs and stores nothing. Its response includes
`proposedDeclaration`, `templateContent` (a complete scaffold) and any problem.
It may return `incomplete` while still supplying the scaffold needed to prepare
the missing markers. Apply rechecks the exact file and declaration hashes.

To adopt generated ownership in the same operation, add `--with-regions` to both
preview and apply. This defaults to false. Prepare the file explicitly before
applying: use the scaffold's balanced generated-region markers for each generated
section, keep authored paragraphs and revision history outside those markers,
and retain a former hand-maintained table in authored history if it carries
information absent from records. Reasoned heading overrides map the remaining
authored sections. For example, the roadmap's generated table sits inside:

```html
<!-- vericairn:generated releases -->
<!-- vericairn:end releases -->
```

For an existing design document, prepare all of `revision`, `operator-words`,
`implementation` and `decisions`. The index uses `designs`; open decisions use
`decisions`; release notes and the README use `releases`. The scaffold is the
authority for each exact version's complete section layout. Pin any preparatory
authored edit under `design/` or `docs/` with ordinary `docs pin`, recompute the
file hash, and preview again with `--with-regions`. The preview's `preparedContent`
shows the exact replacement, including the next revision line where applicable.
Unmarked text stays unchanged. When refreshing changes bytes, apply retains the
whole original in the content-addressed object store and appends a new document
revision in the same journaled batch as the declaration.

Changing an existing declaration's generated regions requires the existing
independent migration review. The preview supplies `migrationBasis` and
`migrationPreview` as base64 bytes and `retainedPins` as exact record references.
Decode and retain both byte sequences; put their SHA-256 hashes in ordinary
result outputs named `living-document-migration` and
`living-document-migration-preview`. Include every retained pin's hash and
record path in the result's evidence. Submit through `work result <attempt>
--by <contributor> --body <result file>` and have an independent operator review
that exact result through the existing review workflow. An approval of different
bytes, incomplete history or stale sources does not authorize adoption. Repeat
the inspected `docs adopt` command without `--preview`; a fresh comparison must
still match the review. Adoption supplies no document-section clearance.

An instance attached without `--with-regions` can acquire its generated regions
later through `docs declare --body <complete declaration> --supersedes <current
declaration id> --by <owner>` and that same reviewed migration contract. Repeating
`docs adopt` on an instance is refused; template upgrades remain explicit.

After adoption, refresh and inspect with:

```sh
vericairn docs pin design/roadmap.md --by <owner> --summary "Follow recorded placements." --expected <current pin id> --render-template
vericairn docs sections design/roadmap.md --json
vericairn docs brief design/roadmap.md --section releases --json
```

`--render-template` requires an existing instance and matching declared regions;
it cannot bypass migration review. It replaces only existing generated payloads,
preserves authored bytes, and rejects unstable generation that depends on its
own output hash. This option also permits a root `README.md` pin in format 3.
Ordinary `docs pin` retains its original path and unchanged-byte refusals.

Apply returns `declaration` and, when needed, `pin` receipts, even if a later batch
step fails. `contentHash` always identifies the retained original. A non-null
problem makes the CLI exit 2; `reconcile-required` means inspect the original
batch before any retry. Reopening can recover pending outputs once every record
is present; intervening authored edits stay intact and hold recovery. JSON and
human output both retain every stored receipt. A successful preview exits 0
without claiming adoption; inspect `problem` before using its proposal.

## Contract grammar

A minimal complete contract is:

```json
{
  "format": "vericairn.template/1",
  "id": "example/design",
  "version": "1.0.0",
  "purpose": "Explain the proposed design and its evidence.",
  "artifact": "document",
  "sections": [
    {
      "id": "overview",
      "heading": "Overview",
      "purpose": "Explain the design's purpose and boundaries.",
      "presence": "required",
      "role": { "write": "builder", "review": "operator", "clear": "operator" },
      "synthesis": { "mode": "authored" },
      "sources": [],
      "cohesion": [],
      "fidelity": "draft",
      "quality": {
        "review": "independent",
        "checks": [{ "name": "length", "min": 20 }]
      }
    }
  ]
}
```

The top-level fields are `format`, `id`, `version`, `purpose`, `artifact`, optional
`domain`, optional `options` and `checks`, and nonempty `sections`. Section order
is document order. Unknown properties and unknown roles, generators, checks or
record types are refused. Template content contains no executable queries or
loaders. Packs extend the installed vocabulary through existing generators,
`TemplatePrimitives.RegisterRole` with a complete role brief, and
`TemplatePrimitives.RegisterCheck` with `ITemplateCheck`; they cannot extend the
contract's property grammar or assign authority by registration.

Every section has the properties in the example. A locator is exactly one
`heading` or `marker: true`. Headings are distinct ATX headings; fenced examples
do not introduce headings. Explicit marker payloads run from
`<!-- vericairn:section overview -->` to
`<!-- vericairn:section-end overview -->`, including intervening whitespace.
Markers can surround exact inline text. Duplicate, unbalanced, crossing or
out-of-parent locators refuse inspection and clearance. Quoted content should
use markers when its exact bytes might contain headings or lack a final newline.
Creation refuses content that obscures another section's locator.

Sections may contain `sections` and `fields`. A field has the same properties and
an additional `type`: `text`, `list`, `table`, `reference`, `date` or `number`.
Identifiers are unique across the entire document. A list uses `- ` lines; a
table uses pipe-bounded rows, a Markdown delimiter row and equal column counts;
a date uses a real `yyyy-MM-dd` date; a number uses an invariant decimal with an
optional sign and no grouping separators. A reference field checks each listed
target. Nested content belongs to its parent payload, so editing a field also
changes its parent's hash. Structures nest at most twelve levels; use markers
where Markdown heading levels cannot represent the intended nesting.

`presence` is `required`, `optional`, or `{option, value}`. A conditional part is
required when that recorded choice matches. `fidelity` is a level or
`{default, when: [{option, value, level}]}`. The highest matching level wins;
without a match the default applies. Options at the document, section or field
have `{id, values, default}` with distinct allowed string values. Instance keys
are a document option id or `section-id.option-id` / `field-id.option-id`.
Conditions use those same keys. Profile stages can select options; reading a
profile does not silently change an instance's choices.

| Synthesis mode | Additional contract and behavior |
| --- | --- |
| `authored` | A person or agent writes under its recorded role; optional `personOnly: true` refuses agent section results. |
| `synthesized` | An agent writes from the declared sources. Exact result bytes remain labelled synthesized until reviewed. |
| `generated` | Required installed `generator` and `inputs` array; payload uses existing generated-region markers and must equal fresh generation. |
| `quoted` | Required `source` names a declared single-record source. Payload must equal its selected field or canonical body byte for byte. |

Every source has a distinct local `id` and one of these shapes:

| `kind` | Other fields | Selection |
| --- | --- | --- |
| `record` | `record`, optional `field` | Current revision of the record identity; a dot-separated body field or the canonical body. |
| `records` | `type`, optional `where: {field, equals}`, optional `field` | Current records of an installed type, optionally selected by exact field text; selected values in record-id order. |
| `section` | `section` | Exact payload of another section or field in this instance. |
| `file` | `path` | Complete retained UTF-8 file at a safe repository-relative path. |
| `external` | `path`, `reference`, `hash` | Retained local UTF-8 input with an external reference and matching exact byte hash; never fetched. |

Record selection retains each exact type, id and hash. Missing files, fields,
records or external hash matches produce explicit unavailable evidence.

## Checks and cohesion

Top-level `checks` apply to the whole document; `quality.checks` applies to the
section payload. Built-in check objects use `name`: `length` with `min` and/or
`max` bounds, `required-terms` with `terms`, `references-exist`, `links-resolve`,
`names-version`, or `matches-generator`. Length measures text characters;
required terms compare case-sensitive text. From 0.9.4, `links-resolve` passes over
a link inside a fenced or indented code block or an inline code span, as the
[living documents guide](living-documents.md#when-a-declared-check-fails) describes. Version checks use selected release
records. Other installed namespaced checks receive the payload and resolved
sources. Unavailable checks cannot pass.

`quality.review` is `none`, `self`, `independent` or `operator`. This sets the
review depth; even `none` does not invent a clearance record. A required section
still needs an explicit section review to become current.

Each cohesion rule has a unique `id`, `kind`, `summary`, and a `source` where the
rule compares another selection:

| `kind` | Decision |
| --- | --- |
| `covers` | Every distinct nonempty source item appears in the section's items. |
| `references-exist` | Every listed target resolves to a record id, work-order key, record type, recorded document path, available file or item of the optional source catalogue. |
| `matches-record` | The payload exactly equals the selected single-record source. |
| `agrees-on-values` | The two sets of normalized items are equal, regardless of order. |
| `derived-from` | A generated section exactly equals fresh generation from its declared inputs. |
| `judgment` | An independent evaluator supplies a verdict and complete exact evidence for this rule. |

`covers`, `matches-record` and `agrees-on-values` require `source`. The item
comparisons trim lines, ignore blank lines, headings and comments, remove a
leading `- ` or `* `, and compare distinct case-sensitive items. They do not
infer semantic equivalence from prose. Use a judgment when the declared check
cannot decide the intended relationship. A journey catalogue can be a file
source listing its exact keys.

## States, briefs and gates

`docs sections` returns each definition, required fidelity, content hash, source
digest, recorded writer and review, sources, checks, cohesion outcomes and reasons.
The states are `missing`, `synthesized`, `drafted`, `reviewed`, `due` and `failing`.
A source digest includes the exact template, recorded options, effective section
contract and source identities, byte hashes and sizes. Changed source revisions
or cohesion partners invalidate the affected review even if their selected words
happen to be unchanged. An independent sibling can retain its clearance.

A document is current only when every required section is reviewed at sufficient
fidelity and no section is due or failing. Existing document triggers, levels,
covered-path checks, policy rules and release gates still apply. A passing
section review clears no sibling and supplies no acceptance.

A section brief includes the complete contract, current payload, declared neighboring
payloads, selected source content, full retained original records, declaration and
roster evidence, complete writing-role brief, required fidelity, quality and
options. `bytes` measures the canonical UTF-8 JSON of the brief itself, including
its accounting fields. It is not a token estimate or a model-fit claim.
`--max-bytes` must be positive. An unavailable required original or an allocation
smaller than the complete package returns `complete: false` with an `incomplete`
problem. The inspection response retains available full sources and may exceed
the allocation; it is not a usable within-allocation brief. Narrow the assignment
or allocate enough context. No required source is silently truncated.

## Defaults, deviations and upgrades

`template-defaults` is an additive format-3 record with an exact `template` pin,
`scope`, `options` and `reason`. Scope is `{kind: estate}` or
`{kind: domain|product|project, target}`. Creating or revising defaults requires
existing operator or `administer` authority. Revise the current defaults at the
same pin and scope; competing current declarations refuse application.

At creation, options resolve in this order: template defaults, estate, domain,
product, project, explicit choices. A configuration's scope is an object with
optional `domain`, `product` identity and `project`. Every resulting choice is
materialized in `living-document.template.options`. Later default changes do
not rewrite instances. Process-profile adoption can author these same defaults
under its own existing authority.

`template.overrides` is an array of `{section, action, reason, ...}`. `rename`
adds `heading`; `add` adds a complete `definition` with the same new section id;
`omit` may add an exact `decision` reference. Omitting a required section needs
an operator decision whose `documents` includes the instance path and whose
`effects` includes exactly `omit-section <path>#<section>`. An override cannot
introduce unknown properties or primitives. Instance revisions cannot discard
their template pin to evade its requirements.

Retain each version's original contract. `TemplateInstances.Changes` provides a
read-only difference for a proposed version. The owner or operator explicitly
revises the living declaration: `templateUpgrade` carries `{offered, outcome,
reason}`, where `offered` is an exact template pin and outcome is `accepted` or
`declined`. Acceptance adopts exactly that pin; decline keeps the old pin and
records the reason. The revised declaration carries complete options and
overrides. Reviews of an earlier declaration cannot clear the new one. Content
migration and new reviews are explicit work; no read rewrites files or history.

Hosts can retire a registered version with `TemplateCatalog.Register(definition,
retired: true)`. It disappears from new-instance selection and cannot be adopted
through raw record authoring, while existing pins remain readable and revisable.
Estate template files alone have no retirement flag; retaining the original
content remains necessary to inspect earlier instances.

## Flows (0.9.2)

A template of kind `flow` declares a role process instead of a document's
sections: what a run is about, its roles, its ordered steps, and the items each
step must produce or collect before it closes, its hand-off contract. A goal runs
a flow by naming its exact pin in `plan.flow`; the
[operator guide](operator-guide.md#runs-of-a-flow-092) shows a run from proposal
to its stops. A flow, its configuration and its extensions grant nothing, as
every template.

```json
{
  "format": "vericairn.template/1",
  "kind": "flow",
  "id": "example/song",
  "version": "1.0.0",
  "purpose": "Produce a song and release it.",
  "subject": {
    "summary": "a recording",
    "fields": [
      { "name": "product", "type": "record", "recordType": "product" },
      { "name": "version", "type": "text" },
      { "name": "tracks", "type": "list" }
    ]
  },
  "roles": [
    { "id": "writer", "holder": "either", "brief": "Write and produce the material." },
    { "id": "listener", "holder": "person", "brief": "Listen to the master." },
    { "id": "decider", "holder": "person", "brief": "Accept and publish." }
  ],
  "options": [{ "id": "review", "values": ["independent", "person", "none"], "default": "none" }],
  "never": ["never publish without the operator"],
  "steps": [
    { "key": "master", "title": "Master the track", "kind": "work", "role": "writer",
      "required": true, "recovery": "Master again from the pinned inputs.",
      "outputs": [
        { "name": "master", "kind": "file", "mediaType": "audio/wav", "required": true,
          "provenance": { "holder": "agent", "tool": "claude-code" },
          "evidence": [{ "name": "loudness", "method": "loudness-check" }],
          "review": { "independence": "person", "role": "listener" } },
        { "name": "notes", "kind": "file", "optional": true, "default": "on", "review": "none" }
      ] },
    { "key": "shorts", "title": "Cut a clip", "kind": "work", "role": "writer",
      "optional": true, "default": "on", "each": "tracks", "recovery": "Cut it again.",
      "inputs": [{ "name": "master", "from": "step", "step": "master", "output": "master" }],
      "outputs": [{ "name": "clip", "kind": "file", "required": true, "provenance": { "inputs": ["master"] } }] },
    { "key": "publish", "title": "Publish", "kind": "operation", "role": "decider",
      "optional": true, "default": "on", "reserved": "publish", "recovery": "Reconcile first.",
      "action": "example-publisher publish --product {subject.product} --version {subject.version}",
      "done": [{ "type": "release", "subject": "{subject.product}",
                 "fields": { "version": "{subject.version}", "status": "published" } }] }
  ]
}
```

- `subject` names the fields a run binds: a `record` of a type, a `text`, or a
  `list` of names an `each` step runs over, one instance per name.
- `roles` give each role its holder, `person`, `agent` or `either`, and its
  role brief, which the step's assignment carries. Routing never gives a step of
  a `person` role to an agent, and a goal that names an agent in one is refused.
  A role may name, in `document`, the repository path of the estate's own copy
  of its brief, such as `docs/roles/writer.md`, kept as a
  [living document](living-documents.md) (0.9.2). When it is a plain file of
  one byte to 1 MiB with no link on its path, the brief names that file and its
  exact content hash, and a declaration of it due at level
  `refuse` holds each step of the role still to be briefed until a revision or
  a review clears it.
  The path is portable, outside hidden directories, `records` and `objects`.
- Each step has `key`, `title`, `kind` (`work`, `review`, `operation`, `effect`,
  `decision`, `exchange` or `flow`), `role`, either `required: true` or
  `optional: true` with a `default` of `on` or `off`, and `recovery`. It may add
  `reserved` (`accept-release`, `publish`, `spend`, `use-credential` or
  `security-review`), `after`, `requires`, `done`, `action`, `traps`, `inputs`,
  `outputs`, `review`, `each` and `when`, and a work step may add `failure`
  (0.9.2). From 0.9.4 (PROC-19) a step may end in a `transition`, a decision
  among named paths (see [Decision transitions](#decision-transitions-094)).
- From 0.9.5 (FIX-166), a routed step can declare `paths`, an array of repository-relative worker patterns such as
  `["src/docs/**"]`. A flow run's `plan.flow.paths` and `path:` entries in the run's work-order scope also constrain the
  step. Its assignment brief carries patterns allowed by every supplied list. Put explanations in the step's action or
  the work-order scope. Scope text supplies a path only when it has the `path:` prefix and a valid pattern.
  From 0.9.5 (FIX-179), a standing occurrence uses the same rule with the goal's `plan.standing.paths`.
- A step waits on the step declared before it, or on the steps its `after`
  names (an empty list for none), and on the producers of its inputs; steps
  whose waits are done may run in parallel. References name earlier steps only.
- `requires` keeps a step's preconditions; `requires`, `done`, a trap's `holds`
  and a branch's `when` are record predicates in the goal completion language.
  Their string values may bind the run: `{subject.<field>}`, `{instance}` in an
  `each` step, `{goal}` and `{work}`. From 0.9.2 (PROC-07) a step's own
  predicates may also bind `{input.<name>.id}`, the id of the record that carries
  one of its inputs now, and a reserved step's `done` predicate may name
  `{request}` as its `subject`: the operator request its addressed operator
  closed for the step's current ask. That request names the run and the step,
  carries the command the records give the step now, was recorded by a
  principal who takes the run's steps and is put to a person who holds the act;
  the close is that operator's own authentic `operator-request-close` with
  outcome `done`, pinning a revision of the request with the same step and
  command, made no earlier than the goal revision that gave the run its current
  flow pin, subject and options, every step the step waits on done, and, from 0.9.4 (FIX-144), every optional step it waits on skipped, by the operator's
  dismissal, by a revision that turned it off or with the skipped step that
  feeds it, and no later than the time the run is read. Anything else leaves
  `{request}` unbound.
  A revision that changes the pin, subject or options, such as a corrective
  version, asks the step again; one that changes only the budget, objective or
  other fields does not, and from 0.9.4 (FIX-142) neither does one whose options
  only turn optional steps or optional items off. From 0.9.4 (FIX-146) a
  revision that changes `until` asks every step again, the configurations
  compared are those resolved when each revision was activated, and a step
  whose optional item a revision turns off counts as done from that revision
  unless the item was satisfied before it. From 0.9.4 the addressed
  operator's own close of that request with outcome `dismissed` settles an
  optional reserved step as skipped, `off` with the dismissal as its reason,
  without a revision of the goal; a required step, or one an estate policy
  requires, is never skipped and stays asked. Because a close counts only
  after every step the reserved step waits on was done at a time the records
  give, a flow, an
  extension included, is refused (`flow.reserved-unclosable`) when such a step
  waits, directly or through steps that may be off, on an operation done only by
  predicates that each say `max: 0`, such as no living document due, with no
  item: that step is done at no time the records give, so no close could count.
  From 0.9.4 (FIX-142) such a step also counts only once every step it waits on
  is done: before then its predicates hold only because nothing is there yet to
  count, so the release flow's `docs-after`, and an extension's step placed
  after it, never read done before the publication is observed.
  A flow whose
  subject names a `product` record and a `version` text may bind `{previous}`
  in a field: the two newest published releases of the product before the
  version and any candidate withdrawn since, separated by spaces, as
  `docs pass --before` records them. A predicate's `fields` may name a nested
  field by a dotted path, such as `placement.carrier`, `target.version` or
  `facts.version`. From 0.9.3 a predicate over the work orders placed in a
  carrier, by `placement.carrier`, never counts the carrier itself, which may
  place itself in its own release plan, and an ordinary work order whose
  current result an acceptance names, as `operator close` records it, is
  `accepted`.
- A trap (`name`, `summary`) declares `holds`, record predicates the position
  reads, or from 0.9.2 `check`, the named check or objection the step's action
  runs on its machine before it acts and refuses on, such as
  `release.client-build`, or both. A check alone is never read from the records:
  the position lists it under the step's traps, and the action enforces it. A
  sprung trap's reason quotes the summary of the record that sprang it, such as
  the locations a failed check found, as plain text on one line, and only when
  a principal who takes the run's steps recorded it.
- `inputs` name a subject field or an earlier step's item. `outputs` lists the
  items the step must produce or collect before it closes, each with its
  completion requirements:
  - `name` and `kind`: `file` (a work step's result output by name and hash,
    with an optional `mediaType`), `record` (the newest record of `recordType`
    the done predicates count), `observation` (an operation observed to succeed,
    or an observation record), `verification` (a passing verification),
    `decision` (a person's decision) or `attestation` (a person's record of
    `recordType`). A review step's one item is its review: `kind` `record`,
    `recordType` `review`. `recordKind` narrows a record by its `kind` field.
  - `required: true`, or `optional: true` with a `default`.
  - `provenance`: who must produce it, by `holder`, `role` or `principal`; and,
    for an item a result or an operation produces, the step `inputs` it comes
    from by hash and the `provider`, `tool` and `settings` it used.
  - `evidence`: named verifications, each by `method` and optionally `command`
    and `role`, that must pass at the item's exact hash.
  - `review`: its own reviewer, an independence (`none`, `self`, `independent`,
    `other-harness` or `person`) as a word, or `{independence, role}` naming the
    reviewer's role. An item without one takes its step's `review`. Without
    either, a work step's item that feeds a reserved step or leaves the estate
    (an `effect` or `exchange` step takes it, or a step whose items do) takes an
    `independent` review (0.9.2); any other item of a work step takes the flow's
    `review` option. A configuration sets only that option, so it never lowers
    the default review of an item that feeds a reserved step. A review in a role
    the flow marks `person` is only ever a person's.
- A step with `reserved` (0.9.2) declares its `action`, the exact command the
  operator runs, and its `done` predicates, the records of the operator's act.
  The command's placeholders bind `{subject.<field>}` (a record field's id or a
  text field's value), `{instance}` in an `each` step, `{goal}`, `{work}`, and
  `{input.<name>.id}` and `{input.<name>.hash}` for one of the step's own inputs:
  the id of the record that carries it and its exact hash. Other braces are
  literal text. The command is bound only when the step is next, from the records
  as they stand, and a value with characters outside letters, digits and
  `. _ : / @ + = , -`, or one starting with a dash, holds the step as `blocked`
  rather than being put in. Its done predicates name no `state`, and they and
  its record items count only an authentic record whose author was an operator
  when it was made, and a result only on the same terms, so no agent's record
  or claim, and no record that only claims the operator as its author, closes a
  reserved step. The
  [operator guide](operator-guide.md#stops-and-their-surfaces-092) shows the
  request that carries it.
- `when` is the step's timing contract; a step without one is instant.
  From 0.9.4 (PROC-18) it starts one way, at most one of: `instant: true`, as soon
  as what it waits on is done and its preconditions hold; `delay`,
  `{"after": "PT2H", "from": "<point>"}`, a duration after `close`, the close of
  the steps it waits on and the default, `activation`, the run's activation,
  an earlier step's key, its close, or `<step>.<item>`, the time of that item's
  record; `at`, an instant such as `{"time": "2026-11-20T09:00:00Z"}`, a local
  date and time in the step's zone such as `{"time": "2026-11-20T09:00"}`, or
  the time a field of an earlier item's record gives,
  `{"output": "<step>.<item>", "field": "publishedAt"}`; `schedule`, days of
  the week and times of day, `{"days": ["mon", "thu"], "times": ["09:00"]}`,
  every day when it names no days, its first occurrence once the step is
  ready; `event`, an event kind of the event journal and a record predicate,
  `{"kind": "record", "predicate": {...}}`, due at the first record the
  predicate counts after the step is ready, the records read again and no
  event trusted; `watch`, `{"every": "PT6H", "limit": "P7D"}`, repeated until
  the done predicates hold, never on a work or review step; or `due`, as
  before 0.9.4, `{"after": "P1D", "from": "<step>"}`, a delay after a named
  step's close, which holds a reserved step until then rather than arming it. Any of them takes a `window`, the spans the step may start in,
  `open`, and those it never starts in, `quiet`, each
  `{"days": ["mon"], "from": "09:00", "to": "17:00"}`, every day when it names
  none and ending the next day when it ends at or before its start, so a step
  due two hours after a close late on a Friday starts when the window next
  opens; a `zone`, the IANA time zone its local times are read in, overriding
  the run's; a `deadline`, a duration after its due time; and `missed`, the
  rule for a deadline that passes before the step is taken by an assignment
  or its act: `late` runs it late, `skip` skips an optional step from its
  deadline, and `attention`, the default, asks the sponsor and runs it once,
  late, once the ask is answered. `fixed: true` keeps any configuration from
  changing the timing, as an embargo needs. Local times are read in the
  step's zone, else the run's configured `zone`, else UTC; a local time a
  daylight-saving change skips moves forward by the change's length, so 02:30
  on a night the clocks go from 02:00 to 03:00 is 03:30, and one a change
  repeats is its first occurrence. A zone is one every machine reads alike:
  an IANA name the Unicode CLDR maps to a Windows zone, such as
  `Europe/London` or `America/New_York`. Each due time is computed from the
  records and the runtime's clock, never an author's claim.
- `effect` names its route (`api`, `person` or `browser`), `exchange` its export
  (material by input, question, answer format, expiry and route) and intake
  route, and a `flow` step the pin of the flow it runs.
- `branches` name steps that stay off until the branch's predicates hold, with
  the step the run returns to; `triggers` declare standing-agent trigger kinds.
- `failure` (0.9.2) is a work step's failure route, taken when its latest result
  is `blocked` or `abandoned` or a review of it fails:
  `{"route": "step", "step": "<earlier step>"}` returns the run to an earlier
  step, which reruns, and then the failed step reruns;
  `{"route": "branch", "branch": "<name>"}` enters a branch, whose steps run,
  and once they are done the run returns to the branch's `returnTo`; and
  `{"route": "stop"}`, the route of a step that declares none, stops it for the
  sponsor. A route returns only to a step before the failed one, outside any
  other branch, and never to an `effect` or `exchange` step, which would repeat
  an outside effect. It enters only a branch the flow declares, other than the
  step's own, whose `returnTo`, when it names one, is the failed step or a step
  before it. Entering a branch again reruns its steps.

An item is satisfied when it exists at an exact hash and is of its kind, the
record that produced it shows the declared provenance (a result's or an
operation's recorded `provenance`, else the assignment's pinned inputs and the
run that carried it), each named verification passes at that hash, and a review
passes that hash by a principal of the reviewer role with the declared
independence, other than its producer and the step's own holders. A review step
closes on a review by a principal of its role or by its own assignee. Evidence is
any passing verification of the exact subject by the declared method, whoever
recorded it; independence is what the item's review requires. A file reviewed or verified in an earlier result at the same hash
stays covered; one that changed after its review is stale. A step closes when its
done predicates hold and every required item, and each optional item its
configuration leaves on, is satisfied; this is derived from the records and never
stored, so an agent's claim closes nothing.

An extension names its base in `extends` and declares no subject. It adds roles,
options and steps, each placed after a named step with `following` or at the
end, and it may turn off, with `off`, a step or an item (`step.item`) its base
declares optional. It never redeclares a base step or role, so it never turns off
a required step or item, removes a reserved marking or changes who may hold a
role; a branch takes in only the extension's own steps, and turning off a step or
an item never leaves a required step without its input. Resolution checks the
whole chain, up to eight bases. From 0.9.2 an estate policy's
`vericairn.estate/flow-steps` rule that names a flow holds for runs of every
extension of it too, so an extension never turns off a step a policy requires of
its base.

A run's configuration is the flow's defaults, then `template-defaults` for the
exact flow pin at the estate, at the flow's `domain` and at the run's product
(the subject's product field, or the product its work order is placed for),
then the goal's own `plan.flow.options`, the narrowest winning. An optional step
is configured by the option `step.<key>` and an optional item by
`item.<step>.<item>`, each `on` or `off`; an optional step fed by a step or item
that is off is off too. No configuration names a required step or item, so none
turns one off or removes a reserved marking; a `template-defaults` record or goal
that turns off a step or item an active estate policy requires, by a
[`vericairn.estate/flow-steps`](policies.md#required-flow-steps-092) rule, is
refused, as is a run whose wider configuration leaves one off or whose `until`
ends it before one. From 0.9.4 (PROC-18) a configuration also sets `zone`, the
venture's IANA time zone, and `when.<step>`, a step's timing as JSON text such
as `{"delay":{"after":"PT2H"}}`, for a step whose timing the flow does not fix,
the narrowest winning; a timing it sets is checked as the flow's own is, and
one for a fixed step is refused (`flow.timing-fixed`). From 0.9.4 (PROC-19) it
sets `decider.<step>`, a step's decider among those its transition allows. From 0.9.4 (FIX-146) a run keeps the configuration resolved
when its current goal revision was activated, the run's product read as its
work order stood then: `template-defaults` recorded later apply to new runs and
to the run's next revision, which its sponsor signs and activates, as later
defaults never rewrite a document instance, so nothing but a revision changes
a running run's steps. `docs new` and `docs adopt` refuse a flow, and a living
document never pins one.

### Decision transitions (0.9.4)

From 0.9.4 (PROC-19) a `decision` step may end in a decision transition: two or
more named paths, each leading to a step, a branch, another flow or the end of
the run, decided by a rule, by the step's role, whose principal is an agent or a
person, or by a rule first and the role when no rule holds. Another kind of step
is followed by a decision step that decides from its outputs.

```json
{ "key": "gate", "title": "Decide the release", "kind": "decision", "role": "approver",
  "required": true, "recovery": "Decide again from the pinned inputs.",
  "when": { "instant": true, "deadline": "P2D" },
  "transition": {
    "paths": [
      { "name": "ship", "step": "release" },
      { "name": "rework", "step": "draft", "limit": 2 },
      { "name": "drop", "end": true }
    ],
    "decider": "role",
    "configurable": ["rule", "rule-then-role"],
    "rules": [{ "path": "ship", "when": [{ "type": "verification", "subject": "{input.lyrics.id}", "fields": { "outcome": "passed" } }] }],
    "default": "drop",
    "review": "independent",
    "deadline": "default"
  } }
```

- `paths` name each path once. A path leads to exactly one of `step`, a later
  step that names the deciding step in its `after`, an earlier `work` or
  `review` step the deciding step waits on, or the deciding step itself;
  `branch`, a branch whose steps come after the deciding step; `flow`, the
  exact pin of another flow, whose run its sponsor proposes and activates; or
  `end: true`. A path back, to an earlier step or to the step itself, carries
  `limit`, the most times the run takes it: past it, attention is raised and
  the sponsor is asked, and once the ask is answered the path is taken once
  more. Every step that names the deciding step in its `after` is one of its
  paths' steps or its join. A deciding step is a `decision` step, required,
  not reserved, run once and in no branch, so its paths' steps never run
  unchosen, and no failure route or branch returns the run to it
  (`flow.failure`): it decides again only by its own course.
- `gate` in place of `paths` is the phase gate's predefined set, on a
  `decision` step: `{"go": "<later step>", "recycle": "<earlier step>",
  "limit": 3}` gives the paths `go`, `recycle`, `hold`, which keeps the step with
  its decider to decide again, and `kill`, which ends the run; recycle and hold
  take the limit, three when none is named.
- `several: true` lets one decision take several forward paths at once, and
  `join` names the step where they meet, which waits on each of them; a path
  back, the end and another flow are always taken alone.
- `decider` is `rule`, `role` or `rule-then-role`, and `configurable` the other
  deciders a venture may choose. `person: true` requires a person, and `undelegable`
  (`administration`, `charter`, `grant`, `legal-commitment`,
  `ownership-transfer` or `destructive`) marks a decision the operating-modes
  design never delegates: either one is decided by a person in the step's role,
  never a rule, an agent's assignment of it or decision is refused, and routing
  passes over the role's agents. A step of a role the flow marks `person` is
  decided by a person too.
- A rule's `rules` are record predicates in the goal completion language, bound
  to the run as the step's own are, and `default` is the path taken when none
  holds. The rule reads the records made at or before the round began, when
  what the step waits on was done or the step was due, the first rule whose
  predicates all hold winning. The position shows that decision pending, with
  its path, until `goal step` records it, signed by who takes the step: an
  observation of kind `flow-decision` naming the step, the path, the rule that
  matched and each record the rule read by id and hash
  ([record format 3](record-format-v3.md#decisions-of-a-runs-steps-094)). The
  position and validation evaluate its rules again as of the time it names,
  over only the records it names, each at its hash, with the same as-of
  evaluation: the rule it names must hold and no earlier rule may, since the
  first that holds wins, and its default holds only under `rule` and only when
  no rule does. A recorded decision that does not hold counts for nothing, and
  validation reports it, and one reading the records as of another time than
  its round's start counts for nothing. No later record, a revision or a record
  dated earlier, changes a decision that holds. Two checks are made only when a
  decision is written, and the write boundary refuses one that fails them: it
  names every record its rules count as of its time
  (`observation.flow-decision-read`), and its rules hold with each derived state
  they name, a work order's status, an ask's answer or a living document's
  clearance, read as it is then, the round's start or later
  (`observation.flow-decision-state`). Both are read as the records stood when
  the decision was recorded, and validation otherwise evaluates its rules
  without those states, so a later record or a later change of a state never
  invalidates a recorded decision or blocks an unrelated write. One already in
  the estate that fails either, written around the runtime by a sync, an older
  runtime or by hand, is reported as information, and the run's position
  ignores it: the round stays pending, the step names the record and why, and
  a decision that relied on it counts for nothing. A rule naming an input that an
  earlier step's output carries is not evaluated again: only the run's position
  binds it.
- A role's principal decides from the step's assignment, which goal step routes
  to it as any step's: an agent is routed, a person is assigned and asked. The
  decision is the step's item of kind decision, the result of that assignment,
  whose `decision` field names the paths, the reasons and the evidence by hash,
  signed by the decider's own device, as `vericairn goal decide` and the MCP
  `goal_decide` tool record it ([CLI](cli.md#runs-of-a-flow-092)). Only the
  step's current assignment decides: a displaced one's decision counts for
  nothing. It is distinct from the estate's decision records.
- Each round takes one kind of decider: under `rule` only a rule's decision;
  under `role` only a principal's, or the default a deadline takes; under
  `rule-then-role` the rule's where a rule held when the round began, and the
  role's otherwise. Under `rule-then-role` the round's kind is on record, never
  read from the records as they are now: `goal step` records the rule's
  decision when a rule held, or, when none did, a `flow-decision` observation
  with the rule `none`, no path and the records the rules read, as of the
  round's start, evaluated again as a rule's decision is. Until one is on
  record the round is pending and no principal's decision counts, nor one
  recorded before it; `goal decide` reaching such a round records that no rule
  held first, in the same stored batch as the decision, signed by the
  principal holding the step's assignment. A decision of the
  other kind counts for nothing in the round, whenever it is dated, and
  validation reports a principal's decision with no record that no rule held
  before it, or under an assignment made in a round its rule decided.
- In each round the first decision that stands is final: a further decision
  of the round counts for nothing, and validation reports it, so neither the
  API nor a synced record changes it. A new round begins only by the flow's own
  course: a path back once its step is done again, a hold, or what the step
  waits on done again. A decision a review sent back never stood, and its
  decider decides again in the same round.
- `review` is the review an agent's decision takes before it takes effect, as an
  item's review is: by a principal the run names for the review's role, or with
  no role named a reviewer or operator, or one an assignment of the step's
  review carries, who meets its independence, and never by any other reviewer;
  findings send it back to its decider. A person's decision takes effect when
  recorded.
- `deadline` is what the step's timing deadline does when it passes before a
  decision: `default` takes the default path, which `goal step` records as a
  rule's decision is recorded, and no decision recorded after the deadline
  counts; `attention`, the default, asks the sponsor, and a decision recorded
  after the deadline takes effect only once the sponsor answers, whatever path
  it takes, a path back or a hold included. The contract refuses `default` on a
  decision only a person makes, one with `person`, one `undelegable` or one in a
  role the flow marks `person`: nothing records a person's decision but the
  person, so its deadline only raises attention. A deadline's default counts
  only when it is recorded at or after the deadline the position derives,
  naming it, and no later than the clock that reads it; one dated before it, or
  naming another, counts for nothing, so no default replaces a decision of the
  role that stood by the deadline, and validation reports one recorded after a
  decision of the step's current assignment that it names a deadline after.

A taken path makes the steps it leads to eligible and turns the other paths'
steps off, the steps of a branch a path not taken enters whatever the branch's
predicates say, and every step that waits only on steps a decision turned off,
a join among them once every path it joins is off; the end and another flow
turn off every step not done, whatever its place in the flow's order, and the
run is then complete. A path back returns the run to its step, which runs again
from a fresh assignment, and the deciding step decides again once that step is
done again; the return stays made whatever the deciding step reads later. A
path back counts the decisions that took it and took effect, one a round.
Choosing a path performs nothing reserved: a reserved step a path leads to
still stops for the operator, with its exact command when it is next. No
decision turns off a step an estate policy requires or a required reserved
step: `goal decide` refuses such a path (`flow.decision-protected`), validation
reports a recorded one (`result.decision-protected`, or
`observation.flow-decision-protected` for a rule's decision or a deadline's
default), and the step stays on. Nothing refuses a rule's decision or a
deadline's default when `goal step` records it, so the contract refuses a
transition whose rule's path, or default a rule or a deadline may take, would
turn off a required reserved step.
Community takes the chosen path when `goal step` is called; the carrier that
takes paths unattended in Standard and Pro is `GOAL-10` (0.9.7). A venture
chooses the decider, where the flow allows, by the option `decider.<step>` in
`template-defaults` at the estate, domain or product, or the goal's own
options, the narrowest winning; one the flow fixes is refused
(`flow.decider`).

### The software pack's flows (0.9.2)

The software pack ships two flows, available through `templates list` and
`templates show` without copying files into an estate.
`vericairn.software/release` takes a software product's release from placed
work to its closed carrier, with a `withdraw` branch. Its built-in versions
are 1.0.0 and, from 0.9.7 (FIX-224), 1.0.1. The pack also ships
`vericairn.software/upgrade` 1.0.0, an estate's upgrade to a published
Vericairn release. Their steps, owners, reserved acts, done predicates and
traps are in the
[operator guide](operator-guide.md#the-software-release-and-upgrade-flows-092).
The release flow's subject is `carrier` (a work order, by its original
identity), `product`, `version` and `repository` (`owner/name`); the upgrade
flow's is `version`. The release flow's `upgrade-estate` step runs the upgrade
flow by its exact pin and is optional, off by default, for an estate that runs
the product it releases. The upgrade flow's `adopt` step is the root
operator's adoption of history checkpoints, a person's role, done once an
adoption checkpoint that counts exists: its action points to the "Adopt
history checkpoints" item of `operator list`, which carries
`estate checkpoint --adopt --check` and the root operator's signing command
with the plan hash that check prints. The release flow's `gate` step names
the checkpoint `release submit` writes before its own admission check in an
estate that adopted checkpoints; `release submit --check` writes none. The
release flow's `review` option
(`none`, `self` or `independent`,
`none` by default) sets the review of the set's and the merge's items, which the
candidate's release review covers.

In release flow 1.0.1, `release-commit` collects two required outputs, the
`frozen-index` file by hash and a current passing verification backed by the
observing runtime's local receipt. The signed result's `change.head` identifies
the release commit for that index. The verification names the same commit in
`body.commit` and comes from the source declared by the product for that
repository. The predicate's installed
`vericairn.software/release-verification` binding provider reads the result and
the declaration, supplies the `{value.*}` strings the predicate compares, and
checks the recorded command arguments or the provider report fields. For a
GitHub Actions report it matches the event and the reviewed workflow hash for
the dispatch that checks out the release commit. The runtime checks the local
receipt against the verification's exact ID, hash and observed fields before
applying the declaration and time checks. An expired verification stops
satisfying the predicate and cannot supply the `check` output. On a runtime
without a matching receipt, the step stays open. Both forms of `goal next`
identify an otherwise qualifying verification and the full commit, and explain
that the verification can be evaluated only on the machine that observed it. Use
[the release check procedure](software.md#verifying-the-release-commit-in-101)
to declare and record that evidence.

An estate extends them in its own `docs/templates`, as Vericairn's estate does
with `vericairn.first-party/release`: a flow that names the shipped pin in
`extends` and adds steps `following` a named step, such as a package
observation after `observe`, a reserved `publish` step after `publish` whose
`done` predicate is the operator's close of its request,
`{"type":"operator-request-close","subject":"{request}","fields":{"outcome":"done"}}`,
or a document review after `docs-after`. Such an extension names its estate's
own destinations, so it stays that estate's content and pins the base it
extends by hash.

An existing 1.0.0 pin continues to complete `release-commit` on the frozen
index alone. For a new goal on the software pack's 1.0.1 contract, use
`--flow vericairn.software/release@1.0.1`. An estate with its own extension
publishes a new version of the extension with `extends` naming the 1.0.1
base by ID, version and hash, then pins that new extension on the goal. Use
`templates show vericairn.software/release --version 1.0.1` to see the base
pin. Retain the previous extension and base for goals that pin them.


### The first standing roles (0.9.4)

From 0.9.4 (PROC-08) the software pack also ships three standing roles as
built-in flows with triggers: `vericairn.estate/duty-carrier` 1.0.0 (trigger
kinds `duty` and `request`), `vericairn.software/researcher` 1.0.0 and
`vericairn.software/bug-hunter` 1.0.0 (both `schedule`, `event` and
`request`). Each has one role, one work step and never lines; its role brief
states the outputs it records, its fingerprint rule and the authority each
effect needs, and what no grant covers becomes an operator request. A standing
agent pins one with `goal propose --standing`; the roles, their triggers and
outputs are in [software.md](software.md#the-first-standing-roles-094).

From 0.9.7 (CODE-114), a standing flow can declare a top-level `needs` array.
Each entry gives an `effect` and a `grant` scope, an `operatorRequest` or
both. The request appears when the entry names no grant or its grant is
missing. Entries stay in declaration order.
The preview normally checks grants for the role's routed holder. Unchecked
scopes, unproven conditions, and exclusions that may apply keep the request
visible. A writing-exception grant covers a prose effect when its bound
includes every writing-exception action and token and has no coverage limit.
For `spending`, the grant must belong to a principal who can activate the goal.
A need for `dispatch` may set `dispatchAction` to `assign` for an initial
assignment or `reassign` for a reassignment. The dispatcher service principal's
grant must cover the recorded goal. A need that says `reassign` or leaves the
action unspecified requires a grant that also covers reassignments.
Previewing creates no grant or request.

A flow pin whose template includes `needs` requires a 0.9.7 or later template
reader. Older runtimes cannot resolve that exact pin and refuse standing dispatch
for it. In a mixed-version estate, upgrade the runtimes that read or dispatch
the standing agent before pinning such a flow.

### The starter flow (0.9.4)

From 0.9.4 (TPL-13) every installation also lists a starter flow that belongs
to no domain, `vericairn.starter/service-appointment` 1.0.0, in which a service
request becomes an approved appointment. Its subject is `request`, the request
as received, as text. Its `draft` step is a work step of the `scheduler` role,
which an agent holds: the agent drafts a proposed appointment and records a
result naming it as the output `appointment`, a JSON file by its hash. Its
`approve` step is a review step of the `approver` role, which a person holds:
that person's review passing the exact result is the approval. Nothing in it is
reserved and nothing leaves the estate, so approving books, confirms or charges
nothing. In this build only an operator records a review of another's work as a
person, so the approver is a person with the operator role.

The flow ships with Vericairn and appears in `templates list` on a fresh estate.

**TPL-13 qualification.** In 0.9.4 the published Community CLI ran this flow with
a real harness and a person's approval. It showed a stale approval after a
revision, then exported and restored the approved appointment on a second
machine. The operator also opened the restored estate in Workbench on macOS
in 0.9.4.
Goals showed the completed draft and approval steps and who did each. The
first approval's record showed who approved it, which result revision they
approved and which revision superseded that result. The CLI supplied the flow
pin and the exact result or review that settled each step. See the
[macOS Workbench findings for 0.9.7](limitations-and-platforms.md#workbench-mcp-and-living-documents).
The live steps below use 0.9.6 custody and path rules.

#### Run the starter with a local harness

Use a fresh 0.9.6 estate on a Mac with a Secure Enclave for this example. Set
`scratch` to an absolute scratch directory outside any repository or estate.
Run the example from the estate directory. Follow [estate creation](operator-guide.md#2-create-an-estate) and
[device admission](operator-guide.md#3-principals-devices-and-admission). With
the published build, add `--release` to `estate init` to pin the verified
release. Before publication, `estate init --release` refuses. To try the flow
with an unpublished build, omit `--release` to initialize with a source commit
pin. `runtime status` then reports that the pin names no release. Set
`operator` to the principal ID from `estate init`. Create and admit the
operator's device with `--custody secure-enclave --presence`. Record a scheduler
principal of kind `agent` with role `contributor` and `agent.product` matching
the installed launcher. Set `scheduler` to that principal's ID. Create and
admit a file-custody device for it with `--purpose run` for bound worker MCP.
The operator here also holds the `approver` roster role. If you use a different
approver, give that person the `operator` role and enroll their device too.

In 0.9.4 the custody guard refused an unattended launch when the worker could use
an operator's or the sponsor's key without their presence. In the qualification,
the sponsor deliberately used unattended file keys in a scratch estate and
recorded a time-limited exception. This is the command they used, with the
goal's sponsor as `operator` and a future UTC timestamp as `custodyExpiry`.

```sh
vericairn goal custody-exception "$goal" --by "$operator" \
  --reason 'The scratch estate uses unattended test keys.' --expires "$custodyExpiry"
```

In 0.9.5 that record can still be written. A custody exception leaves the launch guard in force.
The worker refuses if it can use any person's key without presence, including
a revoked device's key or a key from another estate. It also refuses when
it cannot establish safe custody. Use presence-backed keys for all people
whose keys the worker can reach, or run an authorized worker under a separate
operating-system user that cannot use those unattended keys. Per-signature
presence works with the published macOS archive even though its `doctor`
presence line reports a development build. See
[operator guide § 18](operator-guide.md#18-routing-asks-and-the-worker) and
[the presence-session limitation](limitations-and-platforms.md#key-custody-and-records).

The scheduler runs locally in your own coding-agent harness, using your own harness account.
The worker routes and signs through your own Vericairn runtime. No hosted service takes part.
Use `worker launchers` and [operator guide § 18](operator-guide.md#18-routing-asks-and-the-worker)
to select an exact supported harness version. Set `launcher` to its ID
and `launcherCommand` to the absolute path of that pinned executable. Open
that version with the account the worker will use, then choose a selector from
the models it offers for that account. Confirm the pair of model and effort
with a small test prompt in that same executable and account. Set `model` and
`effort` to those values. `worker configure` saves the choices locally and the
harness checks them at launch.

Set `workspaceRoot` to an absolute directory outside repositories, estates and
ancestors with harness configuration, as described in § 18. Create a separate
Git repository with an initial commit, for example a README for this fictional
pool service. Set `repository` to the path of its local clone.

```sh
vericairn worker configure --workspaces "$workspaceRoot"
vericairn worker configure --launcher "$launcher" --model "$model" --effort "$effort"
vericairn sources adopt "$repository" --by "$operator" --name 'Appointments' --role 'Holds proposed appointments.'
```

Set `workspaceResource` to the resource ID from `sources adopt`. Save this as
`roster.json` under `scratch`, substituting the principal IDs.

`{"roles":[{"role":"scheduler","principals":["${scheduler}"]},{"role":"approver","principals":["${operator}"]}]}`

```sh
vericairn sources clone "$repository" --resource "$workspaceResource"
vericairn templates show vericairn.starter/service-appointment --version 1.0.0
vericairn records new roster --by "$operator" --body "$scratch/roster.json"
vericairn work new --by "$operator" --key SR-0001 --title 'Pool cleaning visit' \
  --intent 'Draft the sample appointment in appointments/SR-0001.proposed.json for approval.' \
  --scope 'path:appointments/**' --deliverable 'An approved appointment' \
  --exit-question 'Is the appointment for SR-0001 approved?'
```

The `path:` scope grants an interpretable repository-relative pattern for the
assignment brief's `permittedChanges`. In 0.9.4 a prose-only scope led to a
launch refusal. In 0.9.5 the proposal or activation is refused with
`flow.permitted-paths` if no typed pattern covers the agent step. This example
uses the work order's grant. The equivalent goal option for a prose-scoped
order is `--flow-path 'appointments/**'`. If you first add a path to an existing
work order, use the new revision's ID when proposing the goal.

Set `workOrder` to the ID from `work new`. Save the ID from `goal propose` as
`goal`.

```sh
vericairn goal propose --by "$operator" --title 'Appointment for SR-0001' \
  --objective 'Turn the sample request into an approved appointment.' \
  --done '{"type":"work-order","fields":{"key":"SR-0001"}}' --work-order "$workOrder" \
  --budget wallMinutes=30 --budget attemptsPerStep=2 \
  --flow 'vericairn.starter/service-appointment@1.0.0' \
  --subject 'request=SR-0001: sample pool cleaning visit at 1 Sample Lane, any weekday morning.'
```

```sh
vericairn goal activate "$goal" --by "$operator"
vericairn goal step "$goal" --by "$operator" --repository "$workspaceResource" \
  --wall-minutes 20 --setting "command=$launcherCommand" --check
```

The preview reports the route, permitted paths and exposure. It exits 2 when it cannot establish a matching explicit launcher configuration.
Resolve any refusal using the preview and the [admission guide](holds-reads-sends.md#preview-and-act-on-a-refusal).
After the preview passes, take the draft step and wait for the run to settle.

```sh
vericairn goal step "$goal" --by "$operator" --repository "$workspaceResource" \
  --wall-minutes 20 --setting "command=$launcherCommand"
vericairn worker runs
vericairn work observe SR-0001
vericairn --json goal show "$goal"
```

Even one small appointment draft can use a large token budget. During qualification
in 0.9.4, one draft reported about 1.05 million tokens in five wall minutes and
raised `burn-rate`, `scope-read` and `audit-unverified` warnings.
Check the usage and warnings in `worker runs` before approving the draft.

- For `burn-rate`, compare the reported usage and rate with your budget. If the
  run is still spending too quickly, request a stop with `worker stop <run> --by <operator>`.
  Add `--budget tokens=<limit>` to the next `goal propose` to set a soft token limit.
- For `scope-read`, check the invocation in the local run log and determine
  what it read outside the workspace. Investigate unexpected reads before approving.
- For `audit-unverified`, review the available run log and workspace changes
  against the assignment brief. Hold approval while the activity the audit
  could not verify remains unexplained.

#### Store and approve the exact draft

The scheduler records an attempt through MCP's `work_attempt` and a completed
result through `work_result`. The result names the JSON output `appointment`
with its SHA-256 and media type `application/json`. Its repository-relative
`location` is optional. Set `draftResult` and `draftResultHash` to the ID and
**result record hash** in the `draft` step's `result` in the JSON goal view.
Read the result to obtain the separate **appointment file hash** in `body.outputs`.

`worker runs` identifies the run and its branch. For the default branch
`work/sr-0001-draft`, set `runWorkspace` to
`$workspaceRoot/<estate-id>/work-sr-0001-draft`, using the ID printed at
estate creation or in `estate/manifest.json`. For another branch, flatten its
slashes to hyphens in that last directory name. Set `appointmentPath` to the
result's `location` if present. Otherwise look in the workspace at the path
from the work order's intent, `appointments/SR-0001.proposed.json` in this
example. If the file is absent there, ask the scheduler where it wrote it.

```sh
vericairn records show "$draftResult"
vericairn objects put "$runWorkspace/$appointmentPath"
vericairn objects verify
```

In 0.9.5, as in 0.9.4, MCP records the output by hash and has no tool that
stores its bytes in the estate. In TPL-13 the file remained uncommitted in the
run workspace. Read it there even when no commit was transferred. Compare the
hash printed by `objects put` with the `appointment` output hash in the result.
If they differ, get the exact file or a corrected result from the scheduler
before approving. A satisfied flow item can still name missing bytes. Storing
the matching file lets the estate carry those bytes in its export.

Use the operator as `approver` for the roster above. In 0.9.5, as in 0.9.4,
this person's review of another principal's result requires the operator role.
After inspecting the appointment against the original request, save the
following body as `approve-draft.json` in `scratch` if it passes.

`{"independence":"operator","outcome":"pass","summary":"The visit matches the request.","findings":[]}`

```sh
vericairn goal step "$goal" --by "$operator"
vericairn ask --to "$approver"
vericairn records new review --by "$approver" \
  --subject "result:$draftResult:$draftResultHash" --body "$scratch/approve-draft.json"
vericairn goal show "$goal"
```

`goal show` reports `2 of 2 steps done; the run is complete`. The goal still
awaits evaluation and acceptance. A review with outcome `findings` sends the draft back to the scheduler for another attempt.

#### Approve a revised draft and close the old ask

When the scheduler supersedes its result, store and verify the revised file
against the new `appointment` output hash before reviewing. `goal show` marks
the approval stale and `estate check` reports the earlier review as `record.subject-stale`.
`status` and the stop lists in Workbench and Remote show no stop for the stale
approval before `goal step` routes a fresh assignment. Use `goal next` to see
the stale step and its route. The flow asks again only through `goal step`, never
unattended. The new assignment pins the revised result. Record a new review
using that result's ID and record hash.

The original approval ask stays open beside the new ask. Use
`vericairn ask --to "$approver"` to find the ask that names the old assignment.
Set `oldApprovalAsk` to that ask's ID, then use
`vericairn records show "$oldApprovalAsk"` to read it. Its original
asker can save its `body` to `withdraw-ask.json`, changing only `state` to
`withdrawn`, and supersede the old ask. Set `asker` to its author ID and
`askWorkOrder` to its subject work-order ID.

```sh
vericairn records new ask --by "$asker" --supersedes "$oldApprovalAsk" \
  --subject "work-order:$askWorkOrder" --body "$scratch/withdraw-ask.json"
```

The addressed approver can also close the old ask as answered by recording a
decision naming its ID in `answers`, for example to state that the old draft
was superseded. [Authority and decisions](operator-guide.md#4-authority-and-decisions)
describes the decision body.

#### DOCS-51 replay with a stand-in

This generated replay tests an older prose-scoped goal, the separate
`--flow-path` grant and the custody refusal. It uses a stand-in launcher and
fixture keys. The live procedure above uses the operator's real harness and
stores the draft bytes before approval.

Substitute the IDs and hashes returned by the preceding commands and keep the
JSON files and export in `${scratch}`. The first `goal propose` is refused with
`flow.permitted-paths`. For `${untypedGoal}`, use an already recorded older goal
with the same prose scope and no typed path. Skip that activation probe if the
estate has no such goal. The second proposal's `--flow-path` supplies the grant.
`${launcherCommand}` is the stand-in executable or its JSON argument array,
and `${custodyExpiry}` is a future UTC timestamp for the custody refusal probe.

Use the successful draft step's run and assignment IDs for `${draftRun}` and
`${draftAssignment}`. From `--json goal show`, take `${attempt}` and
`${attemptHash}` from the draft step's attempt and `${draftResult}` and
`${draftResultHash}` from its result. Use the `approve-draft.json` body from
the live procedure for the first approval, with a summary of the visit reviewed.

Save the revised Wednesday morning visit in `appointment-revised.json`, then store it with
`objects put`. Copy the completed result body to `result-revised.json`, update
its summary and set the `appointment` output hash to the new file's hash. The
result command supersedes the draft and keeps the same attempt pin. Its receipt
gives `${revision}` and `${revisionHash}`. The next `goal step` gives
`${secondApprovalAssignment}`, which pins the revised result. Save the passing
review body as `approve-revision.json`, with a summary of the revised visit.
Review the new result by its ID and record hash and use the review's ID for
`${reapproval}`.

Switch to a second, fresh Vericairn home for `estate restore`. Use an empty
destination directory for `${estate}`, then run `recover inspect` and
`goal show` from the restored estate in that second home.

<!-- example:E3 -->
```sh
vericairn sources adopt '${scratch}/vericairn-example-services-workspace' --by '${operator}' --name 'Example services workspace' --role 'Holds proposed appointments.'
vericairn sources clone '${scratch}/vericairn-example-services-workspace' --resource '${workspaceResource}'
vericairn templates show vericairn.starter/service-appointment --version 1.0.0
vericairn records new roster --by '${operator}' --body '${scratch}/roster.json'
vericairn work new --by '${operator}' --key SR-0001 --title 'Pool cleaning visit' --intent 'Turn the sample request into an approved appointment.' --scope 'Draft an appointment for a pool cleaning visit at 1 Sample Lane.' --deliverable 'An approved appointment' --exit-question 'Is the appointment for SR-0001 approved?'
vericairn records show '${workOrder}'
vericairn goal propose --by '${operator}' --title 'Appointment for SR-0001' --objective 'Turn the sample request into an approved appointment.' --done '{"type":"work-order","fields":{"key":"SR-0001"}}' --work-order '${workOrder}' --budget wallMinutes=30 --budget attemptsPerStep=2 --flow 'vericairn.starter/service-appointment@1.0.0' --subject 'request=SR-0001: sample pool cleaning visit at 1 Sample Lane, any weekday morning.'
vericairn goal activate '${untypedGoal}' --by '${operator}'
vericairn goal propose --by '${operator}' --title 'Appointment for SR-0001' --objective 'Turn the sample request into an approved appointment.' --done '{"type":"work-order","fields":{"key":"SR-0001"}}' --work-order '${workOrder}' --budget wallMinutes=30 --budget attemptsPerStep=2 --flow 'vericairn.starter/service-appointment@1.0.0' --subject 'request=SR-0001: sample pool cleaning visit at 1 Sample Lane, any weekday morning.' --flow-path 'appointments/**'
vericairn goal activate '${goal}' --by '${operator}'
vericairn goal step '${goal}' --by '${operator}' --repository '${workspaceResource}' --check
vericairn goal step '${goal}' --by '${operator}' --repository '${workspaceResource}' --setting 'command=${launcherCommand}'
vericairn goal show '${goal}'
vericairn goal custody-exception '${goal}' --by '${operator}' --reason 'Only scratch fixture keys are held here.' --expires '${custodyExpiry}'
vericairn goal step '${goal}' --by '${operator}' --repository '${workspaceResource}' --setting 'command=${launcherCommand}'
vericairn goal step '${goal}' --by '${operator}' --repository '${workspaceResource}' --setting 'command=${launcherCommand}' --check
vericairn goal step '${goal}' --by '${operator}' --repository '${workspaceResource}' --setting 'command=${launcherCommand}'
vericairn records show '${draftRun}'
vericairn records show '${draftAssignment}'
vericairn goal show '${goal}'
vericairn records show '${attempt}'
vericairn records show '${draftResult}'
vericairn goal step '${goal}' --by '${operator}'
vericairn work observe SR-0001
vericairn records new review --by '${operator}' --subject 'result:${draftResult}:${draftResultHash}' --body '${scratch}/approve-draft.json'
vericairn goal show '${goal}'
vericairn objects put '${scratch}/appointment-revised.json'
vericairn records new result --by '${scheduler}' --supersedes '${draftResult}' --subject 'attempt:${attempt}:${attemptHash}' --body '${scratch}/result-revised.json'
vericairn goal show '${goal}'
vericairn estate check
vericairn goal step '${goal}' --by '${operator}'
vericairn records show '${secondApprovalAssignment}'
vericairn records new review --by '${operator}' --subject 'result:${revision}:${revisionHash}' --body '${scratch}/approve-revision.json'
vericairn goal show '${goal}'
vericairn records show '${reapproval}'
vericairn estate export --by '${operator}' --out '${scratch}/services.zip'
vericairn estate restore --from '${scratch}/services.zip' --to '${estate}'
vericairn recover inspect
vericairn goal show '${goal}'
```
<!-- /example:E3 -->

`goal show` gives the exact starter flow revision, the steps that passed and
the review that approved the latest draft. `records show` on that review
identifies the approver and the result revision. On macOS, open Goals with
Cmd+Shift+G to see the step states and actors. To inspect a review record,
widen the window if needed, then use Cmd+G to focus the record box and open the
review by ID. MCP's `goal_get` and `work_observe` tools read the same history.
After restore, `recover inspect` lists both devices with their keys absent.
It can also list both approval assignments as `Work in progress` with `no attempt`
when both went to the same approver, even after approval. Use `goal show` and
the review record to verify the run position and exact approval on the restored estate.
See [export and restore](operator-guide.md#10-export-restore-recovery-and-divergence).

From 0.9.5 (GOAL-15), `goal propose --check` reports the proposal's input exposure and
reachable step verdicts before recording the goal.
Uncovered workspace history counts as outside text. See [the admission check](holds-reads-sends.md#preview-and-act-on-a-refusal).

## Client and extension contract

The API adds `GET /v1/templates`, `POST /v1/documents/new`,
`POST /v1/documents/adopt`,
`GET /v1/documents/{id}/sections`, and
`GET /v1/documents/{id}/sections/{section}/brief`. Reads accept declaration ids or
estate document paths; section reads accept `commit`, and briefs also accept
`maxBytes`. The existing review route gains an optional `sections` array. Its
entries contain `{id, outcome, fidelity, judgments?}`. The SDK and cancellation
wrapper expose matching synchronous and asynchronous methods. Responses preserve
receipts alongside recovery problems. See [API compatibility](api-compatibility-0.8.4.md).

MCP adds the reads `document_sections` and `section_brief`. Its existing
`document_review` accepts section selections and judgments. Agent writes remain
ordinary results and reviews; there is no template-instantiation MCP write.
The Workbench section inspector and section review editor remain follow-on work;
use the CLI or API for these workflows.

The six first-party document templates ship with this build. An estate's owner
chooses adoption, supplies its recorded sources and role standing, and reviews
its migration and authored sections. Four first-party
[presentation templates](presentation-templates.md) add communication, context,
commit and review forms with explicit, reversible estate adoption. Process-profile
adoption remains separate work. The [format-3 additions](record-format-v3.md#template-instances-and-section-evidence)
and the generated record reference describe the retained record fields and readable companions.
For the current build’s field descriptions, run `vericairn records describe` with the record type.
