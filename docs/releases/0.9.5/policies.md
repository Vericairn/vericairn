# Estate policies, writing exceptions and release admission

Revision 17, November 22, 2026. Say that a release basis past the estate's object limit, up to 256 MiB, is retained as a split object, parts of the limit named in order by a canonical root, and reads as before, and how its reader bounds what it reads (FIX-163).

Revision 16, November 20, 2026. Add the concurrent-paths rule kind, by which an estate holds an unresolved overlap of two assignments' permitted paths at assignment start, and the pair exception for one exact pair of assignment revisions (POLICY-08); its findings hold work starts, never a release submission.

Revision 15, November 12, 2026. Say that from 0.9.2 blocked terms and the text they are matched in are compared after Vericairn's own Unicode NFKC normalization and full case folding, the same in every build (FIX-105).

Revision 14, November 6, 2026. State what a release basis retains: files read from a working tree, within a bound, while each file of an exact commit is named by path and hash and read from Git (FIX-95).

Revision 13, November 3, 2026. Add the flow-steps rule kind, by which an estate requires steps of a flow that no configuration turns off.

Revision 12, November 2, 2026. Describe Remote's policy and recurring-duty attention, exact history, desktop review context and aged offline observations in 0.9.0.

An estate policy declares a rule, owner, selection and level. The runtime evaluates it from validated records, retained proof objects and locally available repository bytes. Reading a policy creates no record. It starts no build, fetch, worker or provider operation.

For preparation, authoring and review steps, see [Adopting and operating estate policies](policy-adoption.md). The [first-party proposals](policy-adoption-proposals.md) remain subject to exact operator approval after the format-3 upgrade.

| CLI command | API route | SDK method | MCP tool |
|---|---|---|---|
| `policies list` | `GET /v1/estate-policies` | `Policies` | `policies_list` |
| `policies show <key>` | `GET /v1/estate-policies/{key}/view` | `Policy` | `policy_show` |
| `policies kinds` | `GET /v1/estate-policies/kinds` | `PolicyKinds` | `policy_kinds` |
| `policies hash --body <file>` | `POST /v1/estate-policies/hash` | `PolicyHash` | — |
| `policies check` | `GET /v1/estate-policies/evaluate` | `PolicyEvaluate` | `policy_evaluate` |
| `estate writing-exceptions list` | `GET /v1/writing-exceptions` | `WritingExceptions` | `writing_exceptions_list` |
| `estate writing-exceptions show <id>` | `GET /v1/writing-exceptions/{id}` | `WritingException` | `writing_exception_show` |

Each SDK method has an `Async` counterpart with cancellation and a response deadline. The CLI uses the same operations through the embedded runtime or daemon; hashing runs the shared calculation directly on the supplied file without opening an estate. `--json` returns the complete typed response. Evaluation views name their basis; hashing prints just the definition hash. A policy key or any revision id selects its current declaration. Exception records and writing removals remain visible as history.

The single-policy route ends in `/view` so valid keys such as `kinds`, `evaluate`, `access` and `hash` remain distinct from the named collection operations.

In 0.9.0, [Remote](remote.md#policy-conditions-and-recurring-duties) shows these same conditions in Attention, including due
within grace, missed, discharged late, excepted and unavailable duties. Each notice carries the policy, rule, exact subject,
level, owner, next action and recorded-time basis. Opening it preserves that selection beside the observed policy and complete
exception and completion history, with exact occurrence and proof references and operator preparation. Work within grace
remains incomplete; an exception or acknowledgment clears no debt. Missing sources remain unavailable.

Remote refreshes authority and the policy basis before preparing context through the existing handoff read, and checks them
again afterward. The exact original subject and occurrence remain explicit when a newer revision is observed. Full review and
any action continue on the desktop with its own refreshed authority; this flow approves and writes no record from the phone.
Cached conditions, histories and context packages keep their observation time and age. Offline taps send and queue nothing.

`policies hash`, added in 0.8.2, accepts a prepared policy or recurring-duty body with `basis` either absent or an array. It returns SHA-256 over the canonical body with only top-level `basis` omitted, exactly the `definitionHash` checked during approval. The [CLI reference](cli.md) lists its options. The API takes `PolicyHashRequest` (`{"body":{...}}`) and returns `PolicyHashResponse` (`{"definitionHash":"sha256:...","problem":null}`); the SDK exposes `PolicyHash` and `PolicyHashAsync`. This POST reads only its supplied body, needs no write authority and writes no records or write ledger. Normal transport authentication still applies. Invalid JSON returns HTTP 400; a non-policy body or a value outside the canonical format returns HTTP 422 with an `invalid` problem and a null hash. Hashing grants no approval and does not validate estate references or installed rule parameters.

`policies check --as-of 2026-11-01T00:00:00Z` previews an explicit canonical UTC instant. `--release <release-id>` selects a recorded release's product, version and exact commit; both options may be combined. The API and MCP arguments are `asOf` and `release`. A missing target is reported as a problem. An instant before a record in the snapshot is unavailable; historical replay requires the historical snapshot. Preview output grants no release authority.

Without either option, the basis uses the greatest valid timestamp in the observed records and labels it recorded time. An idle estate's recorded-time view can therefore precede today's deadline. The basis identifies its record digest, time origin, repository inventories, content hashes, retained object hashes and registered kind/version compilation identities. Missing kinds, unsupported versions, inaccessible sources and incomplete inventories stay visible as unavailable.

Each implementation digest is computed from the assembly's simple name and deterministic module version identifier, as specified in [Policy evaluator](policy-evaluator.md). Together with the registered kind and version, it binds the compiled kind, version and module identity that application composition admitted. It is not a hash of installed bytes and does not detect a modified installation; declarations cannot load code or choose an ambient assembly.

Work policies resolve the latest attempt and its current result separately for each current assignment. Parallel assignments can each submit a result. Two latest attempts at the same recorded time within one assignment, or two current results of one attempt, remain unavailable. Exact acceptance of the current work order or of any current assignment's current result settles the work order. Acceptance of a replaced result or an earlier attempt does not settle its successor.

`review-wait` checks unreviewed results only while their work order remains unaccepted and unretired. Acceptance settles every parallel result's wait; it does not create a review or change the brief's review obligations. Unaccepted results still age from their submission time under the declared review requirement.

Work-state consistency warns prospectively. Its boundary is the policy identity's first declaration time, preserved across policy revisions and independent of `startsAt`. An explicit open status contradicting exact acceptance or publication is selected when either that status or that fact was recorded at or after the boundary. Contradictions whose two records precede the boundary raise no finding. This uses the existing version-1 `cases` parameter and work-status vocabulary; acceptance remains derived from its own records.

Reference coverage reads `referenceManifest` relative to `docs/releases/<version>/` in the product repository at the selected commit. With `referenceManifest: reference-inventory.json`, it reads that inventory and its three sibling references, `cli-reference.md`, `record-reference.md` and `api-reference.md`. Status and previews without a release target select the estate's pinned publication's version and commit. A submission or named release preview selects the candidate's version and commit.

The inventory names the source commit used to generate the references. A later documentation commit may retain that set only when both commits are locally available and their complete build source trees agree: `src`, `tools`, `Directory.Build.props`, `Directory.Build.targets`, `Directory.Packages.props`, `global.json`, `Vericairn.slnx`, `.gitattributes` and `NuGet.Config`. The Git source captures this comparison before evaluation, without fetching or building. Missing source commits, changed build trees, incomplete observations or inconsistent reference bytes make coverage unavailable, with no partial item count.

Recurring-duty findings preserve the occurrence, originating policy revision, examined subject revision, due time, grace deadline, completion flag and time, missed history, late duration and exact result, review and proof references. A scheduled or within-grace occurrence has not been completed. An excepted occurrence retains its unmet verdict and its debt. Exception history includes expiry, revocations and the exact submission restrictions.

The policy section also lists current decisions' exact policy requirements as pending, recorded or unavailable. A requirement stays pending until an authorized declaration or revision cites that exact decision and requirement, matches its definition hash and uses the named prior revision. Matching a policy key alone does not satisfy it. A requirement without an approved definition remains pending design work. Recording the change clears neither a separate obligation nor a review requirement, and a pending requirement creates no release hold by itself. Duty findings are grouped by owner and subject in the human view, retaining every occurrence and proof.

The writing registry reports each active token's original author, reason, scope, match count and matching locations. A count is unknown when the scan is incomplete. Removed entries remain inspectable. Excepted occurrences retain all matching entry references, line numbers and UTF-8 byte offsets. Moving a token within its admitted scope preserves the exception; changing case or matching outside that scope does not. Only warning occurrences of `writing.spacing` can be excepted.

The spacing scan skips text owned by a current, unretired generated declaration: a whole `path` or the files owned by its `pathPattern` in the declared repository. Only `kind: generated` exempts a whole file. In an authored document, only the content between valid markers for its declared generated regions is skipped. Authored lines around those regions and record prose fields keep their usual scan. Generated copies contribute neither spacing warnings nor writing-entry matches; `matches-generator` still checks them against their sources, and other content checks still apply. Check, status, progress and the policy writing evaluation share this rule.

Authoring uses the same acting principal and expected hashes through every transport:

| Command | API operation | SDK method | MCP tool |
|---|---|---|---|
| `policies declare --body <file>` | `POST /v1/estate-policies` | `PolicyDeclare` | `policy_declare` |
| `policies revise <key> --body <file>` | `POST /v1/estate-policies/{key}/revisions` | `PolicyRevise` | `policy_revise` |
| `policies retire <key> --body <file>` | `POST /v1/estate-policies/{key}/retire` | `PolicyRetire` | `policy_retire` |
| `policies except <key> --body <file>` | `POST /v1/estate-policies/{key}/exceptions` | `PolicyExcept` | `policy_except` |
| `policies revoke-exception <key> <id> --body <file>` | `POST /v1/estate-policies/{key}/exceptions/{id}/revoke` | `PolicyRevokeException` | `policy_revoke_exception` |
| `estate writing-exceptions add --body <file>` | `POST /v1/writing-exceptions` | `WritingExceptionAdd` | `writing_exception_add` |
| `estate writing-exceptions remove <id> --reason <text>` | `POST /v1/writing-exceptions/{id}/remove` | `WritingExceptionRemove` | `writing_exception_remove` |
| `work place <key>` | `POST /v1/work/{key}/placement` | `WorkPlace` | Not admitted |

All authoring commands take `--by`. Revisions, retirement, exception grants and removals require `--expected`; revocation expects the exception's current hash, while granting an exception expects the current policy hash. Creation sends the canonical body hash, calculated by the CLI. API and MCP callers supply this as `expected`. Generic `records new` authoring of these types follows the same expected-hash, signature and source checks. Live authoring uses fresh server time. The server requires a held, admitted signing device for the acting principal and rechecks the current authority, exact approval, parameters and exception targets before writing. An unavailable or future finding cannot be excepted.

`work place` selects exactly one `--release-plan <key>` or `--backlog <key>`, with `--expected` for the work revision and `--expected-selection` for the current carrier or placement registry. The server resolves and validates that selection. Writing removal keeps the token, scope and history; `--basis <file>` can name a current delegated authority when needed.

`GET /v1/estate-policies/access?principal=<id>` (`PolicyAccess`, MCP `policy_access`) reports currently admitted action names without creating a record. MCP exposes writes only for its connection principal's current authority and checks it again at the call. Exact policy, rule, token and scope bounds remain server checks on the proposed body. The authority response itself grants no permission.

`estate check`, `status` and `progress` evaluate one snapshot per read. Their `policies` and `writingExceptions` sections carry the same basis and findings as the dedicated reads. Check retains built-in findings beside `policy.unmet`, `policy.unavailable` and `policy.excepted`, with policy revision and rule identity. A refuse-level policy finding is a warning in check; it is a release hold at submission, except a concurrent-paths finding, which holds only work starts. Only reconstructed, excepted `writing.spacing` occurrences leave the warning count, and each remains visible as `writing.excepted`. Other errors and unread sources remain visible.

Progress and status group unfinished operator-owned duties under **What waits on the operator**, including exact subject, occurrence, deadline, required action and current evidence, even without an ask. An actual ask addressed to an operator can link an occurrence by pinning a result with the exact `duties` binding as its subject. The view groups that ask with the duty, preserving the duty's owner. A builder's linked reserved-action ask therefore does not transfer ownership. Only real asks enter the ask queue; a completed duty does not answer or withdraw an ask. Reads create no asks or other records. These views authorize no effects.

The Policies, Recurring duties and Writing exceptions views are computed on demand. The `vericairn.records/progress` generated region remains the records-only report: putting repository inventories and their basis digest into that region would make its own bytes an input to its next generation. The interactive report adds those sections and labels their basis. Check prints each built-in diagnostic once; the complete JSON retains the diagnostics within the typed policy and writing responses too. Its existing finding members remain `severity`, `Code`, `Location` and `Message`.

An export preserves the records and source bytes. Restoring a local-only estate deliberately selects the repository-synced storage profile. Because the policy basis includes the manifest, that migration changes the basis digest even when the record digest, inventories and findings remain identical. Repeated reads of either unchanged copy are deterministic.

`release submit --product <id> --version <version> --commit <exact-commit> --expected <product-hash> --by <principal>` admits the conjunction of built-in conditions, living-document gates and applicable policy holds. It reports every known objection with its mechanism. Format 3 requires the exact commit, expected current product hash and an admitted held signing device. An older-format submission also needs the exact commit when its release repository has a document comparison. Supplying a commit replaces the earlier provider-resolution step: admission reads local exact source bytes and makes no provider call on refusal. An unrelated clone HEAD cannot stand in for the commit.

Estate-wide policies apply to every product release. Product and repository policies apply to the declared product or release repository. Explicit-work policies apply to work carried by typed release plans and placements for that product and version. Other findings remain visible with enforcement disabled. A missing selected policy source at refuse level holds the release even without a registered clone. A prepared candidate of the same product, version and commit supplies the exact release identity for a submission-bound exception; a general preview exception cannot authorize a build.

The runtime supplies fresh time at preparation, intent and before dispatch, sampling policy time after acquiring the sources so a deadline crossed during that read is enforced. It reads the sources again and rechecks authority, record revisions, exceptions, deadlines and document evidence. A refused initial admission writes no intent and starts no build. If admission changes after intent, the runtime records cancellation when it can; if authority or storage prevents that record, the retained intent requires reconciliation. An unresolved identity is never retried automatically.

Admitted operation evidence retains `vericairn.release-basis/2` objects with the complete policy and duty findings, record digest, exact target and submission time, and every record, source file and evidence object the evaluation read, named by type, identity and hash. Each source file's exact bytes are kept as an object of their own, stored once however many bases share them, so a file changed after admission still resolves to the bytes that were read (FIX-51, 0.8.2). Reading a basis resolves every reference against the estate's records and objects and verifies each hash; a basis whose reference no longer resolves exactly is unavailable. From 0.8.2 (FIX-54) the reader also recomputes the record digest from the records it resolves, signatures included, which a record's own hash leaves out, so a basis reads only when its records are exactly those the evaluation read. Bases 0.8.0 retained, `vericairn.release-basis/1`, copy those bytes and still read. Preparation remains retained if a later evaluation differs. Pre-dispatch evaluation excludes only that submission's own new operation revisions and pins those exclusions separately, avoiding a circular hash while retaining unrelated changes. API and SDK release responses expose `policies` and `basisEvidence`; CLI JSON preserves the complete release response on refusal too. A refused request exits 2; a structurally rejected record exits 1. These are ordinary evidence objects, without new record fields.

From 0.9.2 (FIX-95), submission retains `vericairn.release-basis/3` objects, of the same shape, and a basis keeps in the estate's objects only the files it read from a working tree: the estate's own `design` and `docs` files and any selected repository read without an exact commit. A repository read at an exact commit, which includes every evidence repository a duty result names and a release repository read at the candidate's commit, is recorded file by file with its path and hash and no copy. `release basis` reads those files from the repository's Git objects at the recorded commit, through a clone of the repository registered on this machine, and checks each against its hash. A file it cannot read there is `release-basis.missing`, its location naming the repository, commit, path and hash; registering a clone that holds the commit with `vericairn sources clone <path> --resource <id>` lets it read. One basis retains at most 4,096 files and 64 MiB (67,108,864 bytes) from working trees, and the per-file object limit applies to those retained files alone. Past either bound, `release submit --check` and submission report `release.basis-retained`, naming the bound, and nothing is written. A basis 0.9.1 or earlier retained also copied its exact-commit files into the estate's objects. It still reads, from those copies or, where an estate never committed them, from Git at the recorded commit, as does any evidence object those copies supplied, since an object is named by the hash of its bytes. Such copies need not be committed. The working-tree files a submission retains belong beside its basis object and are committed with it.

From 0.9.4 (FIX-163), a basis whose canonical serialization is larger than the estate's 8 MiB object limit, as one naming the records of an estate with many thousands of them is, is retained as a split object instead of being refused: its bytes in order as parts of exactly 8 MiB, the last no longer, each an object of its own, and a small root object, the canonical JSON of format `vericairn.split-object/1`, naming the parts by hash in order with the whole serialization's byte length and SHA-256. The operation's evidence names the root's hash. `release basis`, `GET /v1/release-bases/{hash}`, the SDK and `release_basis_get` read the root as the `vericairn.release-basis/3` basis its parts join to, with the response that basis gives held in one object, under the root's hash. A basis that fits one object is retained as that object, exactly as before. A release basis is at most 256 MiB (268,435,456 bytes), 32 parts; past that, `release.basis-size` refuses it before anything is written, and `release submit --check` reports the whole serialization's size. The reader treats a root as untrusted and reads no more than it has checked: it measures the object before reading it and does not read one past the object limit; it refuses a root larger than the largest root of a basis within the bound (2,516 bytes), one stating more than 256 MiB, one whose count of parts does not follow from its length, and one that is not canonical, each as `release-basis.invalid` at `basis:<hash>`; and it measures every part before it reads any. A part missing is `release-basis.missing` and a part of another length than its place holds is `release-basis.invalid`, both at `basis-part:<n>@<hash>`, its place and hash, before any part is read. Only then are the parts read, once each, into one allocation of the stated length: a part whose bytes do not match its hash is `release-basis.hash-mismatch` at its place, and parts that join to other bytes than the root's digest, such as full parts swapped, are `release-basis.hash-mismatch` at `basis:<digest>`. A part may repeat, as identical stretches of a basis give identical parts. The parts and the root are ordinary objects, committed beside the basis like the working-tree files it retains, and the estate check reports `objects.split` for a canonical root committed without a part it names, or with a part of the wrong length. It measures each distinct part once and reads none, so its work is bounded by the bytes stored rather than the length a root states; each part's bytes are judged by `objects.hash`, as every object's are, and the whole digest by the reader. A client before 0.9.4 reports a split basis's root as `No supported retained release basis has this hash`, and its estate check passes, since every object is within the limit; read such a basis with 0.9.4 or later.

Generic `records new release` and operation authoring preserve their historical-record contract, including explicit time, supersession and the existing built-in authority and acceptance checks. They create records without dispatching a build or publishing. The combined live gate belongs to `ReleaseSubmit`, reached through the CLI, API, SDK and Workbench, and rechecks at intent and before dispatch. Recording an observed publication does not retroactively submit it again. An old recorded intent cannot authorize a new dispatch.

Workbench's release form carries the exact commit and the product hash captured when the product was loaded. Its response shows policy findings and retained-basis inspection commands. A changed product revision refuses and requires fresh preparation; the form does not silently replace the expected hash at submission. The acting principal needs an admitted held signer in format 3.

Providers receive the prepared commit as `DispatchRequest.ExpectedCommit` and must refuse a moved ref before starting a build. GitHub checks that ref at dispatch; observation checks the commit actually built again before admitting a candidate. A remote branch can still move after dispatch, so an observed effect remains under its original identity and is never represented as undone by a later policy refusal. Publication remains the operator's separate action. MCP exposes no release-admission or acceptance shortcut.

Duty completion uses the ordinary result and review records supplied by record format 3:

| Command | API operation | SDK method | MCP tool |
|---|---|---|---|
| `work result <attempt> --body <file> --expected <attempt-hash> --by <principal>` | `POST /v1/work/result` | `Result`, `ResultAsync` | `work_result` |
| `work review <result> --body <file> --expected <result-hash> --by <principal>` | `POST /v1/work/review` | `ReviewResult`, `ReviewResultAsync` | `work_review` (operator only) |
| `release basis <hash>` | `GET /v1/release-bases/{hash}` | `ReleaseBasis`, `ReleaseBasisAsync` | `release_basis_get` |

The complete result body carries `duties`. Each binding pins the originating policy revision, rule, tagged occurrence and examined subject revision. It includes `scope.repositories` with exact resource revisions and commits, `scope.objects`, `scope.records`, a coverage statement and each declared proof clause's ordered exact records. A clause checking the result itself uses `{clause, kind: "result-verification"}`: submit the result, record the verification about its exact hash, then review that result with the verification's exact reference in `read`. A passing review without the required exact verification in `read` leaves the duty incomplete. A later adverse or superseding proof can reopen it. No command marks a duty done or records acceptance.

Protocol clients can serialize `ResultDutyDto`, `DutyOccurrenceDto`, `DutyScopeDto`, `DutyRepositoryDto` and `DutyProofDto` into the existing result body's `duties` array. `ResultReviewBody` contains ordinary review fields and typed exact `read` references. Optional fields in the tagged occurrence and proof types are omitted when absent, preserving the strict record shape. Request bodies remain complete JSON objects so unknown or malformed fields reach server validation instead of being silently discarded.

A duty result requires the expected current attempt hash; every `work review` requires the expected current result hash. The server signs as the acting principal with fresh time, validates the full proposed records and re-evaluates the policy sources. Generic authoring of duty results and reviews applies the same checks and refuses supplied historical authoring times. Ordinary results without duties retain their existing submission contract; supplying `expected` opts into the signed current-attempt check. MCP binds authorship to its admitted connection principal and rechecks that admission at the call.

From 0.9.2 (FIX-94), generic authoring classifies a review by its subject result alone. A review of a result with duties is duty evidence, with or without `read`, and needs `expected` and an admitted device. A review of a result without duties is ordinary even when it carries `read`, and needs neither. An `expected` supplied for an ordinary result or review must still be the current subject's hash. When duty evidence lacks its exact subject pin, `expected` or a device whose key the runtime holds, the refusal (`refused`) names each one missing. A supplied hash that is no longer current remains a `conflict`. `work review` and `work_review` still always sign. For an ordinary result, the refusal points to `records new review`.

MCP offers `work_review` only to an admitted operator principal and rechecks the current principal lineage on every call. A worker cannot list or call that judgment tool. Authorized reviewers use the CLI or API under their existing authority; neither a result claim nor a policy exception becomes a review or acceptance.

The evaluator loads each declared historical repository commit separately from the current source inventory. A repository named only by a result's duty scope is not a current source: the basis holds it at those exact commits alone. A later HEAD or working-tree edit does not replace completion evidence; missing exact history remains unavailable. Historical proof bytes are labelled `evidence` in the basis and do not add obsolete prose to current writing counts. A commit's files cannot change, so the runtime reads each exact commit from a registered clone once, its blobs through one Git process, and keeps the files in memory for its later evaluations; every evaluation still confirms that the clone holds the commit (FIX-92, 0.9.1).

`release basis` reads an existing evidence object without writing a record. Its typed `ReleaseBasisResponse` contains the original record set, source and proof bytes, policy and duty findings, document comparisons and excluded operation revisions. The CLI's human view names the evidence hash, basis and findings; `--json`, API, SDK and MCP preserve the complete snapshot. Missing or unsupported objects return HTTP 404 and null through both SDK methods; the CLI and MCP report them as unavailable. This historical read does not re-authorize submission: every new submission still re-evaluates live sources and time.

From 0.8.3, FIX-58 distinguishes that absence from a retained basis that cannot
resolve. The latter returns HTTP 200 with its hash, null `evidence` and a `release-basis-unavailable`
problem naming every failed reference and whether it is missing or does not match its hash. The SDK
preserves this response; the CLI exits 2, prints the findings and preserves the response under
`--json`; MCP returns it with `isError`. Signature-digest failures remain unavailable and name the
record-set digest. No partial evidence is returned. [API v1](api-v1.md#release-basis-diagnostics-083)
describes the diagnostic codes, and the [release guide](operator-guide.md) explains how to read them.

The record schemas and authority rules are described in [record format 3](record-format-v3.md), and the evaluation contract in [Policy evaluator](policy-evaluator.md).

## Run exposure (0.9.5)

The runtime enforces holds, reads and sends at run admission. Execution policies can restrict a run's
`toolSet` and `recordReach` further. The runtime intersects the restrictions from all applicable
policies. The built-in admission gate applies under all policy exceptions and grants. In 0.9.5 the
outward-effect stop applies at every operating mode and under every grant.
[Admission rule](holds-reads-sends.md)

## Blocked terms (0.9.0)

An estate can keep words out of its records and out of the documents generated from them, such as the names of the models
its agents run on. Declare them in an estate policy with a rule of kind `vericairn.estate/blocked-terms`, version 1, whose only
parameter is `terms`: one to 256 distinct terms of 2 to 100 characters, each containing a letter or digit.

```json
{ "key": "terms", "kind": "vericairn.estate/blocked-terms", "version": 1, "parameters": { "terms": ["example-model"] } }
```

While a current policy declares the list, from its `startsAt` when one is set:

- Authoring a record whose body would introduce a term is refused, on every authoring path. A new record is refused for any
  occurrence. A revision is refused only for an occurrence its predecessor did not already hold, so revisions of older records
  keep working. The values of `model` properties, the structured model selectors the worker records for each run, are facts
  rather than prose and are not checked. The policy record that declares the list is exempt from it.
- Generating a document that would introduce a term is refused: release notes from `docs notes`, the generated companions a
  record write refreshes, refreshed template regions and new template instances. A generated document may keep a term its
  sources already carried; it never gains one.
- A term matches whole, ignoring case and Unicode compatibility forms, so it is never found inside a longer word. From 0.9.2 both
  the term and the text are compared after Unicode NFKC normalization and full case folding computed by Vericairn itself, the same
  on every platform and build: full-width, ligature, circled and mathematical forms of a term match it, and full case folding also
  matches forms such as `ß` and `ss`. Two declared terms that fold to the same text are duplicates.

Evaluating the rule reports each current record written after the policy began that still holds a term, such as one from an
older build or merged from another copy of the estate. Earlier records are left alone, and no record is rewritten. A finding
never repeats the term, since findings are themselves rendered into generated documents.

From 0.9.4 (CODE-81), a checked push also refuses a term in any commit message it carries, trailers included, and a checked merge
one in the message of the merge commit it would create, as [checked repository changes](changes.md#commit-messages-094)
describes, at the level the [commit messages](#commit-messages-094) rule sets.

## Commit messages (0.9.4)

From 0.9.4 (CODE-81), an estate configures how its checked pushes and merges treat commit messages with a rule of kind
`vericairn.estate/commit-messages`, version 1, in an estate policy that applies to the estate. Its parameters set one or both
of:

- `blockedTerms`: `refuse` or `warn`, the level at which a blocked term in a commit message refuses the change or only warns.
  Without a rule that sets it, the level is `refuse`; a policy at `refuse` outweighs any at `warn`, so a relaxation stands only
  while no policy refuses.
- `trailer`: one exact trailer line every pushed commit must carry in its closing paragraph, a token of letters, digits and
  hyphens, a colon, a space and its value, of at most 500 characters, such as `Signed-off-by: A Person <person@example.org>`.
  Each declared trailer is required.

```json
{ "key": "messages", "kind": "vericairn.estate/commit-messages", "version": 1, "parameters": { "blockedTerms": "refuse", "trailer": "Signed-off-by: A Person <person@example.org>" } }
```

The rule applies from its policy's `startsAt` while the policy is active, and like every estate policy it is declared, revised
and retired with the operator's exact approval, so a relaxation to `warn` is always configured and recorded. A required
trailer that names one of the estate's blocked terms is written in the same policy as the terms, since a policy is exempt
only from the list it declares. The rule selects no records: evaluating it reports that no subject is selected.

## Concurrent paths (0.9.4)

From 0.9.4 (POLICY-08), an estate makes an unresolved overlap of two assignments' permitted paths a hold with a rule of kind
`vericairn.estate/concurrent-paths`, version 1, in a policy whose `appliesTo` is a `repository` selection: the repository's
identity, the estate's own or a repository resource's, and selectors in the policy grammar that say which shared paths count. The
rule has no parameters. One policy covers one repository, so an estate that holds overlaps in two repositories declares two.

```json
{
  "appliesTo": { "kind": "repository", "repository": "<repository-resource-id>", "selectors": ["docs/operator-guide.md", "docs/api-v1.md"] },
  "rules": [{ "key": "held-guides", "kind": "vericairn.estate/concurrent-paths", "version": 1, "parameters": {} }]
}
```

The rule reads the [overlap check](cli.md#vericairn-work-overlap-094): an assignment's effective permitted paths are its brief's
interpretable patterns less its `excludedChanges`, it is active until its work is integrated, abandoned, accepted or retired, and
two active assignments in the repository overlap when some valid path is in both. Its subjects are the unordered pairs of active
assignments whose effective paths share a path within the selection. A pair is:

- `satisfied` when it runs in sequence, the later's brief naming the earlier in `after`;
- `unavailable` when an assignment names no repository and no run of it named one, so that it is compared as possibly in any
  repository, or when the comparison within the selection reached its bound undetermined;
- `unmet` otherwise.

Disjoint effective paths make no subject: when one owner keeps the shared paths and every other party's brief excludes them, the
pair no longer overlaps within the selection. A selection that no pair meets, as when the last pair's overlap was excluded, is `satisfied` with no
subject, so the resolved state holds nothing. A pair's finding names the subject as the two assignments' lineage identities joined
by `+`, in ordinal order, with the repository, the later assignment as its anchor and the exact current revisions of both as its
evidence. The estate check and status evaluate the rule from the records alone, so every machine reads the same pairs; `work
overlap` adds what this machine's registered clones show.

At `refuse`, from the policy's `startsAt`, the rule adds a surface, assignment start. The runtime's write boundary refuses, before
writing, a new assignment (`assignment.concurrent-paths`), a run admission and a new attempt (`attempt.concurrent-paths`) that leave
an unmet or unavailable pair, naming each pair, its policy and rule and the remedies that can apply: record the later assignment
with `after` naming the earlier, or exclude the shared paths from every brief but the owner's with `excludedChanges`, and, for an
attempt or a run on assignments already recorded, a policy exception for the exact pair. A refused new assignment or revision is
offered only the first two, since an exception cannot pin a revision that does not exist yet. A revision of an
assignment is refused only for a pair its previous revision did not already leave unmet, unavailable or excepted, so a corrective
revision is never held by a pair it inherited, while that pair still holds the assignment's attempts and runs. Record validation
never refuses: a pair recorded before the policy, at a lower level, by an older runtime or in another clone is reported and held only
when work on it starts. A concurrent-paths finding never holds a release submission, at any level: its pairs hold only assignment
start, run admission and new attempts, and the estate check and status report every pair. At `warn` and `remind` the pairs are findings and hold nothing. `goal step` records the later of a held
overlap with `after` naming the earlier, so its routing satisfies the rule. Every assignment-start refusal, of a new assignment, a
revision, a run admission or a new attempt, reads this machine's registered clones for what they show of each assignment's release
(a change's head reachable from the repository's main line, labeled as observed here), as the overlap check's `after` waits do, so a
start can pass on a machine whose clone shows the earlier change merged while the estate check and status, from the records alone,
still show the pair until a `change-merge` operation or an acceptance records it.

An exception covers one exact pair of assignment revisions with a `pair` target, `{"kind": "pair", "assignments": [<assignment
reference>, <assignment reference>]}`, each reference a `{type, id, hash}` of an assignment revision, the two of different
assignments, in either order. A concurrent-paths rule takes only pair targets, and only such a rule takes one; a pair target carries
no `submission`. It applies to an unmet pair only: an unavailable pair is resolved by naming each brief's repository or narrowing
the patterns until the comparison is determined. A newer revision of either assignment is another pair, which needs a fresh
exception. The usual exception bounds apply: the operator, or a delegate whose grant names the exact policy, rule and target, and
never one whose own assignment is in the pair. From 0.9.4, for every kind, an exception whose delegated authority reference does not
resolve to the exact record it names is not applied, failing closed: the finding it would cover stands, and the evaluation goes on
rather than stopping at it. An exception pins revisions that already exist, so it covers a pair already recorded,
such as one recorded before the policy or in another clone; a new assignment is first recorded resolved, in sequence or with the
shared paths excluded.

## Required flow steps (0.9.2)

An estate can require steps and items of a [flow](templates.md#flows-092) that a venture's configuration would otherwise turn
off, such as the review of each output that leaves the estate. Declare them in an estate policy that applies to the estate or to
one product, with a rule of kind `vericairn.estate/flow-steps`, version 1, whose parameters name the flow and at least one
distinct step key in `steps` or item in `items`, as `step.item`.

```json
{ "key": "reviews", "kind": "vericairn.estate/flow-steps", "version": 1, "parameters": { "flow": "example/song", "steps": ["review-lyrics"], "items": ["master.notes"] } }
```

While the policy is active, a run whose configuration leaves a named step or item off, by the goal's own options, a wider
`template-defaults` record, the flow's default or an extension, a run whose `until` ends it before one, and a `template-defaults`
record for the flow that turns one off are refused, for runs of any version of the flow in the policy's scope; a run turns an
optional step or item on in its own options to carry it.
A required step, a reserved marking and an authority rule need no policy: no configuration turns them off.

Evaluating the rule reports, for each current run of the flow in scope and each named step or item, whether the run carries it. A
run recorded before the policy may leave one out; it goes on without the step until its sponsor revises it, and the finding says
so. The evaluation resolves the run's flow from the template content the basis retains from the estate's `docs/templates`
and from the flows the build installs; a run whose flow does not resolve from them is unavailable, never an empty pass.
