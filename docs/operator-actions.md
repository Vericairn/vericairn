# Operator actions

Vericairn 0.8.0 adds `vericairn operator list`. It shows the complete queue of what the records say
waits on the estate's operators:

Durable action requests join this queue in 0.8.4. They show their recommendation
first, with three delivered at once and every remaining identity queued in order.
Use `operator done` or `operator dismiss` for one signed outcome. See
[Operator requests](operator-requests.md) for creation, revision, carry-over and
agent citations. From 0.9.4 (OPS-22), an optional request is a possible todo, listed after
the queue in its own section, **Possible todos** (`possibleTodos` in the JSON), each with its
guide, recommendation and the commands that fetch its kit and close it; it holds nothing
([optional requests](operator-requests.md#optional-requests-possible-todos-094)).

```sh
vericairn operator list
vericairn operator list --json
```

Run it in the estate you intend to inspect, or select that estate with the existing `--estate` option.
Each item gives its reason, what it waits on, exact source hashes, an inspection command and the
command that records the operator's answer or action. All open and notified asks addressed to any
operator appear, including those behind the three asks in a notification delivery. Reading the queue
never answers an ask.

| Item | What resolves it |
|---|---|
| Open or notified ask to an operator | That operator's decision naming the ask in `answers` |
| Unaccepted release candidate | An operator's acceptance of that exact candidate hash |
| Submitted milestone or changed revision of an accepted milestone | An operator's acceptance of that exact work-order hash |
| Latest unaccepted result toward an unfinished milestone | An operator's acceptance of that exact result hash |
| Activated, unfinished goal whose acceptance is reserved to operators | An eligible operator's acceptance relying on its current evaluation; activation, current predicates and independence requirements remain in force |
| Accepted candidate whose publication has not been recorded | A publication record preserving the accepted contents, after the operator's publication has been observed |
| Open decision obligation owned by an operator | A discharge naming its key and evidence that meets its recorded requirement |
| Unfinished reserved work assigned to an operator | That contributor's attempt and result, within the assignment's brief and holds |

Answered and withdrawn asks, accepted current revisions, published or withdrawn releases, ended
goals, discharged obligations and completed reserved attempts leave their corresponding queue items.
A changed subject needs a new acceptance; accepting an older hash does not accept the new one.
Assignments left without their routing record do not claim to hold a step. Ordinary work and asks to
other principals do not enter this queue. A goal delegated to a non-operator with authority to accept
it is not an acceptance reserved to operators.

The list reads records. It does not discover unrecorded work, verify an external publication or
inspect whether this machine holds a device key. An accepted candidate still recorded as a candidate
says only that publication has not been recorded. Reconcile any uncertain external effect before
retrying it.

## Using a command

Every authoring command uses the existing `records new` operation with JSON on standard input.
Its `--by` identifies the operator who must act on their own device. Where several operators can
accept a subject, the item offers a command for each eligible principal. Goal evaluators and step
authors are excluded by the existing independence rules. A goal that is not ready retains its holds
and inspection command; it offers no acceptance command until the prerequisites hold.

The JSON body beside a command contains the known facts, such as `answers`, the exact acceptance
`basis` and whether `self` is true. Null fields require the operator's own words, time or evidence.
For decisions, supply the actual decision's `stake` and concrete `effects` as well. These bodies are
deliberately incomplete: they cannot be submitted unchanged as an answer or acceptance. A supplied
body still passes all existing authoring, authority and signing checks.

Inspect before acting. The commands record judgments, starts, results, discharges or observed
publication; they do not carry out the underlying reserved work. They operate in the selected estate.
The queue itself signs nothing and holds no key. Each authoring command also offers
`operator record` with the same type, author, subject, superseded record and JSON input, with one
exception from 0.9.2: in an estate that has adopted history checkpoints, a device's revocation, a
key rotation and a grant revision that narrows the grant are written with their closing in the same
batch, which `operator record` cannot carry, so it refuses them before anything is signed and names
`devices revoke`, `devices rotate` or `records new authority --supersedes` as the next step. Neither
operator command is offered through MCP.

## Package publication, unlisting and deprecation

Vericairn 0.8.2 adds `packages observe`, `packages unlist` and `packages deprecate`.
The NuGet provider reads nuget.org's public V3 API without an account or API key. Unlisting and
deprecation remain the package account holder's acts in the nuget.org website. Vericairn records
their intent first and their observed outcome afterwards; it never takes a NuGet key or performs
those registry changes.

Declare the package inventory in the current product record at record format 3. For this product,
the `packages` member is:

```json
{
  "provider": "nuget-org",
  "ids": [
    "dotnet-vc", "Vericairn", "Vericairn.Daemon", "Vericairn.Mcp",
    "Vericairn.Protocol", "Vericairn.Records", "Vericairn.Runtime", "Vericairn.Sdk"
  ]
}
```

The declaration accepts one to sixteen distinct package ids. Use an already recorded release
version of the product by default; a candidate can be observed while publication is pending. After every
package publication, including the Trusted Publishing workflow, record the registry state:

```sh
vericairn packages observe --product <product-id> --version <version> --by <principal-id>
```

This writes one observation per declared package version, pinning the release and product
declaration. Publication comes from agreement between the V3 registration and package-content
version indexes. Listing comes from registration's explicit `listed` flag, and deprecation from
its metadata. Every response retains its exact registry URL, body SHA-256, HTTP status, byte
count and content encoding. Hashes cover bytes before gzip decoding. An absent version is
recorded as `not-found`, with listing and deprecation unknown.
Search results, workflow completion and upload receipts are not publication observations.

From 0.8.4, a product holding package names before its first release can add an optional `reserved`
array to the same declaration:

```json
{
  "provider": "nuget-org",
  "ids": ["Example.Widget"],
  "reserved": ["0.0.1-reserved"]
}
```

Declare one to eight distinct valid NuGet versions. Versions are compared without case, and none
may equal a recorded release version of this product, including across product revisions. Keep a
placeholder as a reserved declaration; it needs no release record. Select it explicitly:

```sh
vericairn packages observe --product <product-id> --version 0.0.1-reserved --reserved --by <principal-id>
vericairn packages unlist --product <product-id> --version 0.0.1-reserved --reserved --package Example.Widget --by <operator-id>
```

The observation and account-holder intent pin the exact product id and hash and the reserved
version, with no release pins. Revising the product declaration later leaves those records current;
the declaration is only their anchor. Response evidence, intent-before-effect ordering and confirmation
checks are the same as for a release's packages. Without `--reserved`, commands still require a
recorded release; with it, they require the current product declaration to reserve that version.
A version satisfying neither selection is refused. No package command creates a release.

Before unlisting one version, record the intent:

```sh
vericairn packages unlist --product <product-id> --version <version> --package <package-id> --by <operator-id>
```

The command prints the version's nuget.org management URL and the account-holder step to remove
its listing, followed by an observation command containing the original intent id. Sign in to
nuget.org as that package's owner and perform that step for the named version. Then run the printed
command:

```sh
vericairn packages observe --operation <original-intent-id> --by <operator-id>
```

For deprecation, record the exact reasons and optional message or replacement before acting:

```sh
vericairn packages deprecate --product <product-id> --version <version> --package <package-id> --by <operator-id> --reason Legacy --message "Use the replacement package." --alternate-package Example.Replacement --alternate-range "[2.0.0,)"
```

Follow the printed deprecation URL, select only the named version, enter the recorded metadata,
save, then observe its original operation. Reasons are NuGet's `Legacy`, `CriticalBugs` and `Other`.
Omitted message or alternate options mean that no corresponding value is intended; confirmation
checks the reasons, message, alternate package and range, not merely that some deprecation exists.
The estate operator records these intents and outcomes; package ownership is established by nuget.org.

A reserved version uses `--reserved` for deprecation too. If the account holder chooses, the
ordinary message and alternate options can point to the first real release:

```sh
vericairn packages deprecate --product <product-id> --version 0.0.1-reserved --reserved --package Example.Widget --by <operator-id> --reason Legacy --message "Use the first release, 1.0.0." --alternate-package Example.Widget --alternate-range "[1.0.0,)"
```

After either reserved-version intent, follow the printed account-holder step and observe its
original operation. `observe --operation` derives its selection from the intent; do not add
`--reserved`, `--product` or `--version`.

Rerunning an identical intent command returns the original intent and latest operation revision.
It does not create another intent or query the registry. Changing the intended metadata under that
identity is refused. `observe --operation` keeps the original package and release or reservation pins even if the
product declaration changes later. A complete read matching the intent records `observed-success`.
A missing, still-listed or differently deprecated version leaves the outcome `uncertain`, with its
actual state recorded. Allow for registry propagation, then observe again under the same identity.
A timeout, malformed response, size limit or inconsistent indexes establish no new state and leave
the existing intent untouched. No registry act or dispatch time is inferred from a command exit.

These observations do not accept a release, verify package archive bytes or replace the release
publication record. The workflow does not call the estate automatically: the post-publication
observation is an operator step. See the [CLI reference](cli.md#vericairn-packages) for every option,
JSON output and API/SDK counterparts, and [limitations](limitations-and-platforms.md#package-registry-observations-082) for the read bounds.

## Close finished steps in one action

0.8.4 added `vericairn operator close`. The per-release closing scripts
are retired. Run this command on your own admitted operator device:

```sh
vericairn operator close
vericairn operator close --select STEP-1 --select STEP-3 --by <operator-id>
vericairn operator close --all --by <operator-id>
```

Without a selection, the command is read-only. It lists every current work order whose latest
result is `completed`, has at least one current `pass` review of that exact result, and has no
acceptance of that result; from 0.9.4, nor an acceptance of the work order's current revision
that accepts it (below). Each entry shows its key, work-order id and hash, exit question, result
id, hash, outcome and summary, and every passing review's id, hash, independence and summary.
Both ordinary work and milestones can appear. A partial or blocked latest result, an old review
of a superseded result, or a superseded passing review cannot qualify a step. From 0.9.4 (OPS-24), every current review of the
exact result must pass: a step whose result has a current review with findings or a failed one beside a passing one, such as a
passing self-review beside a failed independent review, is no longer listed, and a selection of it is refused; before 0.9.4 one
passing review was enough and the others were not shown. Each listed step shows every current review of its result.

From 0.9.7 (FIX-202), the listing shows under **Held** (`held` in JSON) each current work order whose latest result is still waiting to close. Each
held step shows the id `operator act` would give it (`close:<key>`), its exact result, and everything still required to close it.
A result can need both a passing revision of a review with findings and a passing review of the runtime's rendering by an operator
with verified presence. The explanation gives the outstanding conditions and how to meet each. A review template pins the exact
subject and any review to supersede, and tells you which inputs to supply. Run the filled-in template from the estate root, including
when you obtained it with `--estate` from another directory.

`--select` also accepts `close:<key>`, in any case. A selected key that no longer names a ready step refuses the whole selection.
The refusal explains the live hold or other change for each affected key and offers a fresh read-only listing when possible.
If the signer is missing or ineligible, supply an eligible operator's principal ID with `--by`.

### Record a correction as a passing review or by superseding (0.9.7)

A review is a judgment of an exact result, and `operator close` and `operator act --ready` offer a result only when every current
review of it passes. Record a review whose remarks need nothing more before acceptance as `pass`, with the remarks as `info`
findings; `findings` and `fail` hold the result. To correct a review already recorded, its reviewer supersedes it with a passing
revision that keeps the remarks as `info` findings. The held entry fills in the exact pins in its template. Prepare the review body
and supply its path with `--body`. Run the template from the estate root. Use `--expected` for the hash of the review you
supersede and `--subject` for the exact result.

```sh
vericairn records new review --by <reviewer-id> --subject result:<result-id>:<result-hash> --supersedes <review-id> --expected <review-hash> --body review.json
```

```json
{"independence": "operator", "outcome": "pass", "summary": "Re-read the exact result; the remarks need no change.", "findings": [{"severity": "info", "summary": "A remark kept for the record."}]}
```

A further passing review recorded beside the one with findings does not clear the hold, since every current review must pass. To
correct the work instead, supersede the result with a corrected one and review that; reviews of the earlier result no longer count.

`--select` is repeatable. `--all` selects the complete eligible list across the estate; inspect it
before using it when several releases have finished work. The selected evidence is displayed
before signing. Each acceptance names the exact result as its subject and every displayed passing
review as its basis, states that the operator closed it with `operator close`, and records `self`
according to who authored the result. These acceptances judge results; release acceptance remains
a separate operator judgment.

From 0.9.3 (FIX-128), an ordinary work order whose current result an acceptance names, as
`operator close` records it, reads as `accepted`: in status, goal predicates and flows, required
attention, the progress report and Workbench. Its current result is the newest current result of
any of its assignments, the one `operator close` lists. Ordinary work closed with `operator close`
since 0.8.4 therefore now reads as accepted, where it read `planned` or its latest work status
before; no record changes. An acceptance of an earlier result, of an earlier revision of the result,
or one recorded before a change to the work order other than its placement reads `accepted (earlier
revision)`, as an acceptance of an earlier work-order revision does. A work order an acceptance of
its current revision accepts reads as it did, and a milestone is still accepted only by your
acceptance of the milestone itself.

From 0.9.4 (FIX-141), an acceptance of a work order's current revision, or of one that differs
from it only in placement, accepts the work order's current result too when it was recorded after
that result and before acceptances named a result's exact hash, the form acceptances took until
then. The records date that change at the estate's first acceptance of a result by an operator,
which `operator close` records; no acceptance of a work order made after it, a milestone's among
them, accepts a result. The acceptance must still stand, not superseded, and its author must have
been able to accept that result directly: you always, another principal its own result under
`self-accept-ordinary-work` and someone else's under `accept-work`. `operator close` no longer lists
such a result, so `--all` never signs a second acceptance of work you already accepted, and status,
the progress report, goal views, Workbench's result inbox and Remote read it as `accepted` rather
than awaiting review. A result recorded after that acceptance, such as one from a later attempt,
still needs its own acceptance and stays listed, and an acceptance of an earlier revision of the
work order accepts no result. No record changes and nothing is signed again: work accepted that way
leaves the listing. From 0.9.4 status also reads only acceptances that stand: one superseded by
another, which may name another subject, no longer makes a work order read accepted.

From 0.9.7 (FIX-202), save a JSON listing in UTF-8 with `--out`, inspect it, and supply it with the selection:

```sh
vericairn operator close --json --out closing.json
vericairn operator close --from closing.json --select STEP-1 --by <operator-id>
vericairn operator close --from closing.json --all --by <operator-id>
```

`--from -` reads a saved listing from standard input. Without `--from`, a selection reads and
displays fresh evidence in that invocation. The runtime compares the supplied work-order, result
and complete passing-review pins with the current records. It refuses the entire selection if
any pin changed, a newer result arrived, a passing review is missing or replaced, an acceptance
already arrived, or the actor is not an operator. `--all` closes the steps in the listing you read and requires the complete
eligible membership to remain unchanged. If that listing is stale, the CLI offers a fresh save and asks you to choose what to
close after reading it. A partial selection is unaffected by changes to unselected steps. When the same explicit keys still
work against the live estate, the CLI can print a save-and-sign pair that carries those keys.

A human-readable close listing ends with a read-only save and a closing form. The form requires a signer and choice before
it can sign. For example, after saving `closing-fresh.json`, fill in the placeholders in
`vericairn operator close --from=closing-fresh.json '--select=<work-order-key>' '--by=<operator-id>'` or choose `--all` after
reading the file. If you omit `--by`, the refusal asks for an eligible signer and offers the save and form when the estate can
be read. If a saved listing is missing or unreadable, the CLI offers a live refresh when it can read the estate. If it cannot
refresh the listing, supply the original readable UTF-8 file or, for `--from -`, its exact bytes on standard input. Printed
commands keep the supplied `--estate` and `--embedded` options.
[Saving and replaying operator listings](#sign-every-ready-item-in-one-reviewed-act-094)

The command uses the same admitted-device signing path as `operator record`, requiring a signature
even in an estate that permits unsigned records. The installed custody interface signs one record
at a time, so a device that requires presence checks it once per acceptance. From 0.9.3 every
selected acceptance is announced before the first prompt, and each prompt says which signature of
how many it is and what it signs, as the [operator's guide](operator-guide.md#presence-prompts-announced-and-counted-093)
describes; a declined prompt stops the selection, and the last line says how many were signed. From 0.9.4 the command
authors every acceptance it will sign before the first, so where presence sessions are on, up to 16 of them are listed by
exact hash and signed under one presence check, a list for each 16, each announced just before its own check; while an agent
run this machine's worker started is unsettled under your user, each acceptance asks its own check, and a declined or
unanswered check signs nothing and stops the selection, never falling back to one check per signature
([presence sessions](operator-guide.md#presence-prompts-announced-and-counted-093)). All selected records
are signed and validated before the batch starts storing them; an evidence or authority refusal
writes no acceptance. An interrupted storage operation retains its receipts and journal for
reconciliation, using the existing batch recovery mechanism. Inspect those receipts before retrying.
This command records the closings locally; it does not carry them through repository operations.

The API exposes `GET /v1/operator/close` and `POST /v1/operator/close`. SDK clients use
`OperatorCloseCandidates()` and `OperatorClose(OperatorCloseRequest)`, or their `Async`
counterparts. The read returns `items`, `ok` and `problem`; each item provides `ToSelection()`
to copy its exact evidence pins. The write request contains `by`, `selection` and optional
`all` (default `false`). A selection contains `key`, `workOrder` and `result` pins (`id`, `hash`),
and the complete array of passing-review pins in `reviews`. The response contains `written`
acceptance receipts, `ok` and `problem`, with HTTP 200 including refusals. Authenticated requests
can act only for their own principal. Neither route is exposed through MCP.

`--json` emits the typed read or write response; during a write the evidence appears on standard
error before signing so standard output remains one JSON document. Exit 0 means the read is valid
or the complete selection was stored, 1 means a record or selection refusal, and 2 means invalid
arguments or a client failure. An interrupted client request retains the existing uncertainty
rules: inspect current acceptances before retrying.

## Answer open asks with their recommendations in one act (0.9.4)

From 0.9.4 (OPS-16), you answer a selection of the asks waiting on you, or all of them, each with its recommendation, in one
act signed by your own admitted device. Run it on your device:

```sh
vericairn operator answer
vericairn operator answer --select <ask-id> --select <ask-id> --by <operator-id>
vericairn operator answer --all --by <operator-id> --stake low
```

Without a selection the command is read-only. It lists every ask waiting on an operator, as `operator list` does, or on
`--by`: each by its exact revision and hash, with its recommendation and that recommendation's SHA-256 first, then the question,
what happens while it stays unanswered and its options. A carried ask waits as its request and is not listed. With `--select`
or `--all` the act is shown the same way before anything is signed, and the runtime compares every ask and recommendation hash
with the current records: an ask revised, answered, withdrawn or carried since, or a recommendation that is not the one shown,
refuses the whole act, and `--all` also refuses when an ask arrived. Nothing is written then; read the asks again.

Each ask gets its own decision. Its `statement` is the act's: `Take the recommendation: answered in one signed act after
inspecting the exact ask and its recommendation.`, its summary and synthesis carry the recommendation as the ask states it, its
effect says the recommendation is taken, `notAuthorized` says it authorizes nothing the recommendation does not state, and its
stake is `--stake` (default `low`); the ask supplies none. `decidedAt` is the act's time, the same for every decision of the act,
and its `act` member names the act: `id`, the exact ask revision (`ask`, `hash`), the recommendation's SHA-256
(`recommendation`) and `count`, how many asks the act set out to answer: those it showed and you chose before its first signature.
An act from the command line, Workbench or the API stores all its decisions or none, so their number is its count; an act on Remote
that stops part-way writes fewer, never more, and the decisions that name its `id` are the ones it wrote. All decisions are signed before the batch stores any, and stored
together; an interrupted storage keeps its receipts and journal for reconciliation, as `operator close` does.

Only the operator an ask is put to answers it in an act, and only a person: an agent never performs it, whatever role it holds,
and the record format refuses a decision naming an act that its decider did not record and sign. A decision of an act takes the
recommendation and nothing more: it carries no guided answer, change set, documents, obligations, policy requirements, release
review or prompt use. Answering one ask alone, with your own words, works as before, and an ask you answer in chat is still
recorded by the builder. Where presence sessions are on, the act signs under `decision from ask` sessions: up to 16 decisions
listed by exact hash under one check, a list for each 16, each announced before its own check; while an agent run this machine's
worker started is unsettled under your user, each decision asks its own check. No MCP tool performs the act.

`GET /v1/operator/answers` (optional `to`) and `POST /v1/operator/answers` carry the listing and the act; SDK clients use
`OperatorAnswerCandidates(principal)` and `OperatorAnswer(OperatorAnswerRequest)`, or their `Async` counterparts. Each item
provides `ToSelection()` to copy its ask pin and recommendation hash. The request carries `by`, `selection`, optional `all`
(default `false`) and `stake` (default `low`); the response carries the act's `act` id, `written` receipts, `ok` and `problem`.
An authenticated device acts only for its own principal. From Remote, the same act signs each decision with the phone's presence
key ([Remote](remote.md#answering-asks-with-their-recommendations-094)).

## Sign every ready item in one reviewed act (0.9.4)

From 0.9.4 (OPS-24), `vericairn operator act --ready` lists every operator item whose command is ready and signs the ones you
choose in one act on your own admitted device. An act signs a listing you read: save it, read it, then act on it.
From 0.9.7 (FIX-202), `--out` writes that listing directly in UTF-8.

```sh
vericairn operator act --ready --by <operator-id> --json --out listing.json
vericairn operator act --ready --by <operator-id> --from listing.json --all --skip <item> --dismiss "<request item>=<your reason>"
vericairn operator act --ready --by <operator-id> --from listing.json --select <item> --select <item>
```

From 0.9.7 (FIX-202), each item is named as the listing shows it, kind and all, and `--ready` is required to act as well as to list.
A real act, with a step `FIX-12` whose result is reviewed and an ask waiting on you:

```sh
vericairn operator act --ready --by <operator-id>                       # read-only: the ready items, then the held ones and why
vericairn operator act --ready --by <operator-id> --json --out listing.json
vericairn operator act --ready --by <operator-id> --from listing.json --select close:FIX-12 --select answer:<ask-id>
```

A work-order key, in any case, names the one item about that work order: `--select FIX-12` is `--select close:FIX-12` when the
step's close is the only such item, ready or held. A milestone's key can also name the milestone's own acceptance
(`milestone-acceptance:<id>`) or its result's (`milestone-result-acceptance:<id>`); then the name is refused with each exact id, and
`close:<key>`, in any case, names the close item alone. Use the exact ID when the CLI asks you to clarify a choice.

### What a refusal prints for either command

When a new listing can carry the same explicit choice, the CLI can print a read-only save followed by a signing line.
For example, if you type `vericairn operator act --by=operator-id --select=close:FIX-12` without `--ready` or `--from`,
the CLI can print the pair below. It can also print this pair if the passing review changed and `close:FIX-12` is still ready.
Here `operator-id` stands for the principal ID you typed and `listing-fresh.json` for the new filename the CLI generated.
Read the saved file before running the second line. A signing line keeps your signer and choices as typed. If a choice
name in a printed line now means a different item, the command refuses.

```text
Run: vericairn operator act --ready --by=operator-id --json --out=listing-fresh.json
then: vericairn operator act --ready --by=operator-id --from=listing-fresh.json --select=close:FIX-12
```

If `FIX-12` becomes held, the CLI lists every outstanding condition and asks you to choose again. With a readable estate it
prints only a read-only save. A missing or unreadable file also gets a read-only refresh if the estate is readable.

```text
Run: vericairn operator act --ready --by=operator-id --json --out=listing-fresh.json
```

`--all` acts on the items of the listing you read. If that listing is stale, both verbs ask you to choose from a fresh listing and
offer a read-only save when they can. That includes `operator act --all --skip`. Even if the same items are ready when the
refusal prints, other items may become ready before you run the save. For example, if a passing review changes after you save
`closing.json` and `operator close --all --by=operator-id --from=closing.json` refuses, it offers a read-only save like this.

```text
Run: vericairn operator close --json --out=closing-fresh.json
```

The refusal also offers a closing form. Read the new listing before deciding what to close. To close all the steps it holds,
choose `--all` with that file. An act refused for missing `--ready` with `--all` and no `--from` also offers a read-only save
and a form.

If `--ready` is the only missing flag and your explicit choice still works against the saved file, `operator act` can print
the same-file signing line with `--ready` added. For example, if you supplied `--by=operator-id --from=listing.json --select=STEP-1`,
the CLI can print this command.

```text
Run: vericairn operator act --ready --by=operator-id --from=listing.json --select=STEP-1
```

The same-file correction also works for `--all` when every item and its evidence are unchanged. If you supplied
`--by=operator-id --from=listing.json --all`, the CLI can print the following.

```text
Run: vericairn operator act --ready --by=operator-id --from=listing.json --all
```

If you also supplied `--skip=close:STEP-2`, that choice stays in the signing line.

```text
Run: vericairn operator act --ready --by=operator-id --from=listing.json --all --skip=close:STEP-2
```

A human-readable act listing ends with a read-only save and an act form. The form requires a signer and choice before it can
sign. For example, with `listing-fresh.json` saved, fill in the placeholders in
`vericairn operator act --ready '--by=<operator-id>' --from=listing-fresh.json '--select=<item-id>'`. The CLI also names `--all`,
`--skip` with `--all`, and `--dismiss` for a request and its reason. When `--from` arrives without a choice or a signing command
omits `--by`, the CLI asks for the missing input and shows the form for that verb.

For a missing or unreadable listing it cannot refresh, supply the original readable UTF-8 file or its exact bytes on standard
input when using `--from -`. A dismissal needs a request ID and one nonblank reason of at most 4,000 UTF-16 code units. If two
entries resolve to the same request, give the request once with the reason you intend.

Both commands save UTF-8 directly to a new `--out` file. A refresh uses a new filename in the original file's directory
or the working directory. If your `--out` already exists, names a directory or cannot be written, choose a new writable
filename. Printed commands keep the supplied `--estate` and `--embedded` options.

Printed Windows commands use double quotes for ordinary quoted arguments and support Windows PowerShell 5.1, PowerShell 7 and
cmd. Elsewhere they use POSIX shell quoting, with a literal single quote written as `'\''`. Some values, including those with
control or format characters, travel as printable `utf8:` arguments. Copy the complete command, including `--encoded-args`
whenever it appears, so Vericairn recovers the original values. The CLI checks the rendered Windows line against cmd's
8,191-character limit. On POSIX it checks the rendered bytes per argument and in total, using the system's launch limits and
allowing for the environment. If the line cannot launch or the input contains invalid Unicode, the CLI asks for input you
can supply directly and offers a read-only listing when it can. [Linux execve(2)](https://man7.org/linux/man-pages/man2/execve.2.html#DESCRIPTION)
[Darwin sysconf](https://github.com/apple-oss-distributions/Libc/blob/main/gen/FreeBSD/sysconf.c)
[Darwin ARG_MAX](https://github.com/apple-oss-distributions/xnu/blob/main/bsd/sys/syslimits.h)

An unresolved `--select`, `--skip` or `--dismiss` refuses the whole act and identifies the name that failed, the ready item
IDs and any current hold. Only requests can be dismissed. The display escapes control characters in words from records or listings.

With neither a choice nor `--from`, the command is read-only. Each listed item names its id, its kind, what its signature records, its exact subject
revision, the exact basis it rests on and, for an acceptance, every review it rests on: who reviewed, the outcome, the independence
and the exact hash reviewed:

| Kind | Ready when | What its signature records |
| --- | --- | --- |
| `close` | `operator close` lists the step: a completed latest result with no acceptance, at least one current review, and every current review of it passing | An acceptance of that exact result, on the basis of every review shown, all passing |
| `answer` | An ask waits on you, as `operator answer` lists it | A decision answering it with its recommendation, as [one act](#answer-open-asks-with-their-recommendations-in-one-act-094) records it |
| `goal-acceptance` | `operator list` offers you its acceptance command: activated, every predicate holding, evaluated, and you neither its evaluator nor a step's author | An acceptance of the goal relying on its current evaluation |
| `release-acceptance`, `milestone-acceptance`, `milestone-result-acceptance` | `operator list` offers you its acceptance command, and, as `operator close` admits a step, its exact revision has at least one current review and every current review of it passes; a result must be completed | An acceptance of that exact candidate, milestone or result on the basis of those reviews; it publishes nothing |
| `request` | An open action or publication request put to you that is available to close | A close of the exact request as done, with the observed link for a publication. A dismissal records your reason. |

A candidate, milestone or result with a failed review, a review with findings, no review, or a result that is not completed is not
listed and is never signed by the act: accept it, if you do, with its own acceptance command from `operator list`. From 0.9.7
(FIX-202), the listing shows each such item apart, under **Held** (`held` in the JSON), after the steps `operator close` holds
([above](#close-finished-steps-in-one-action)), with what holds it, why and what clears it, its own acceptance command from
`operator list` among them; [a correction](#record-a-correction-as-a-passing-review-or-by-superseding-097) is recorded as a passing
review or by superseding.

`--from` names the listing you read, saved by `--ready --json`; the act signs only the pins it holds. Without `--from` the act
shows the listing it read and asks you to type `yes` in a terminal, and is refused, signing nothing, when there is no terminal.
`--all` signs every item of that listing except those named with `--skip`, which wait, and `--dismiss`, which dismisses a request
with your reason; it refuses if any item became ready or stopped being ready since the listing you read, so an ask that arrived
afterwards is never answered by it. `--select` signs only the items named, every other item waits, and `--dismiss` may join it.
Only a request is dismissed; any other item is left waiting. The act is shown before anything is signed: each item with its choice
and what its signature records. The runtime compares every chosen item's subject, basis and recommendation with the current records,
again after signing and before storing: an item that changed or is no longer ready, a review arriving among them, refuses the whole
act and writes nothing. `--stake` (default `low`) is each answer's decision stake. In Workbench and Remote an acceptance starts
waiting and signs only when you choose it. Answers and action requests start chosen to sign. Publication requests start waiting
and may be dismissed with a reason. Use the CLI to sign a publication close as done.

From 0.9.7 (FIX-221), the listing gives each publication's intended destination. After observing the publication, supply its
link with `--link 'request:<id>=<observed-link>'` for every publication you choose to sign. Keep the exact saved listing when
using `--from`. A missing link refuses the whole act before signing. A publication waiting or dismissed needs no link.

Each chosen record is authored completely before the first signature and stored together with the others; nothing outside the list
of choices is signed. Where presence sessions apply, each announced list names its records by type and exact hash and uses one
presence check under the session action `operator act`, which decision `01M8001M0T9XRGF7SKHW3B45KF` adds to the closed
vocabulary: the dialog reads "open Vericairn session", its fingerprint, "operator act", the count and the limit, then the records by
type; the runtime opens sessions only with the release helper shipped beside it, which knows the name. A list holds at most 16 exact entries and 128 signatures, and every record of the act is an exact entry, so an act of more
than 16 records announces one list for each 16, in the order shown, each just before its own check. Fifty use four checks.
A rendered cut keeps its individual check. While an agent run this
machine's worker started is unsettled under your user, each record asks its own check. A declined or unanswered check signs nothing
and stops the act. Only a person holding the operator role performs the act, for their own items, never an agent; no MCP tool
performs it. The local-network ledger keeps a refused act as failed and names the last record of an act that stored its records, as
it does for `operator close`.

`GET /v1/operator/act` (optional `by`) and `POST /v1/operator/act` carry the list and the act; SDK clients use
`OperatorActItems(principal)` and `OperatorAct(OperatorActRequest)`, or their `Async` counterparts. From 0.9.7 the listing's `Held`
(`held`), like `operator close`'s, carries each `OperatorHeldItem`: `id`, `kind`, `key`, `title`, `subjectType`, `subject`, `hold`,
`reason`, `clears` and the `reviews` that hold it. Each item provides
`Choose(choice, reason)` to copy its pins with your choice (`sign`, `wait` or `dismiss`) and carries its `reviews`. A publication
item includes `publicationDestination`. Set `link` on each publication choice of `sign` to its observed link. The request
carries `by`, `choices`, optional `all` (default `false`) and `stake`; the response carries the act's `act` id, each stored record
in `written` (`item`, `choice`, `record`), `ok` and `problem`. Workbench (Work → Operator act: ready items) and Remote (Attention →
Ready items) offer the same reviewed list ([Workbench](workbench.md#what-exists), [Remote](remote.md#ready-items-in-one-reviewed-act-094)).

## Record and merge in one command

Fill the required body fields, inspect the pinned evidence, and run the item's **Record and merge**
command on your own admitted device. For example:

```sh
vericairn operator record acceptance --by <operator-id> --subject release:<candidate-id>:<candidate-hash> --body -
```

The body comes from standard input; `--body acceptance.json` also accepts a file. The command
uses the existing record authoring and device signing path, including the device's presence prompt
where required. Every operation it records is signed by the same device, so a device that needs
presence asks for each: from 0.9.3 the command announces them before the first prompt, 22 for a new
action, and an observation it repeats while checks run before that observation asks, as the
[operator's guide](operator-guide.md#presence-prompts-announced-and-counted-093) lists. From 0.9.4, where presence sessions are
on, one check covers the record by exact hash and its branch's push, opening, observations and merge by kind; the action renews,
with one more check and the remaining list announced first, when its waits for checks outlast the session or an observation repeats
beyond what the list allows, so one check for the whole action is the best case and a real run usually asks two or three (inferred from its default
120-second wait for each check phase, not measured) ([presence sessions](operator-guide.md#presence-prompts-announced-and-counted-093)). It requires a signature even when the estate otherwise permits unsigned records.
It cannot borrow another principal's authority or device, and it never receives or retains a key.

The estate must use repository-synced storage at record format 3. Its repository must be registered
as the clone of a resource named by a product's `changes` declaration, as described in
[Checked repository changes](changes.md). That declaration must name at least one required check.
The command selects the unique matching product; `--product <product-id>` resolves ambiguity.
It refuses a different repository, an unavailable provider or adapter, incomplete history, a detached
head, an in-progress repository operation, and other working-tree or index changes.

From 0.9.7 (FIX-273) it also refuses, before it signs anything, a record that it could not merge: any
record while no merge can pass under that declaration, and a new revision of the product that holds the
declaration. The refusal names the command that writes the product revision and how to land it
([each step](changes.md#revise-the-product-that-holds-the-settings-097)). It starts no action, so
`operator unfinished` has nothing to show for it. In a public repository it refuses in the same way
while no completed scan of the repository's history is on record, and where the checked-out branch
would bring a workflow to the target that the workflow policy refuses. The answer names the scan to run,
and the same command then goes on ([the scan of a public repository](changes.md#first-push-to-an-already-public-repository-097)).

After validating your signed record, it stores that record with every member required by the
estate's declared generated registers, creates `operator/<record-id>` from the pinned head,
and commits them together. Storing the signed bytes before branch creation lets a branch failure
resume without another signature. It uses the same journaled writer and generators as `records new`;
a decision or release includes its declared register member before the pull request runs the estate check. The commit check
requires exactly those paths and their expected bytes, refusing missing, changed or extra files.
Local git hooks are disabled for branch creation and commit, and git
commit signing is disabled; the record retains its own device signature. The runtime invokes MERGE-01's recorded
push (including its scan), opening, observations and merge. Each check must pass at the exact
committed head. The merge rechecks the inventory and uses the provider's atomic head condition.
From 0.9.3, where the target branch requires a merge queue, the merge enqueues that head instead
and the command waits for the queue's outcome as it waits for checks
([required merge queues](changes.md#required-merge-queues-093)); a change still queued when the wait
ends stops as waiting, and the same input resumes it.
Finally, recorded observations check the target run at the confirmed merge commit.

`--wait-seconds` bounds each check phase from 0 to 240 seconds, defaulting to 120. Zero observes
once. Missing or pending checks may become ready during that interval. Failed, skipped, unknown,
incomplete or stale-head observations stop the command. A successful merge with pending or failed
target checks remains an incomplete command; a failed target run records MERGE-01's operator ask.

On a stop, any stored record and members, created branch and opened pull request are retained.
The output gives the last operation and a next step. Supply exactly the same JSON body and authoring arguments to
resume, even after restarting the runtime. A local checkpoint pins the original record identity,
hash, branch and base; the runtime verifies the record, generated members and commit and continues
from the recorded operations. It reuses the stored record and member bytes without signing or committing again.
If member publication was interrupted, reopening the estate recovers the prepared outputs through
the original batch journal; it does not create another record. The checkpoint contains no input body,
key or credential and belongs to this clone's runtime storage; resume from that clone.

A known failure needs `--reconciliation <explanation>` after its cause has been resolved. An
uncertain effect must first be observed under its original operation identity; reconciliation text
alone never permits a retry. If the host still cannot establish the outcome, follow the explicit
operator reconciliation procedure in [Checked repository changes](changes.md). Another action
cannot displace an unfinished action's checkpoint. Keep the original body until the action completes.

### Finishing an action after its merge (0.9.2)

From 0.9.2, an action whose merge is recorded is finished from its own records. A pull request often
merges while the target branch's run is still pending, and the host may delete the merged branch.
Once the confirmed merge operation is in the estate, resuming the action observes only the target run
at the merge commit, under the merge's original identity. It does not recreate the branch, sign,
commit, push, open or merge again, and it leaves the clone's branch and files as they are, usually on
main after the operator updated it. A passing target run completes the action and clears the clone's
unfinished mark; a pending, failed or incomplete one keeps it.

```sh
vericairn operator unfinished
vericairn operator unfinished --finish --by <operator-id>
```

The first command reads the clone's checkpoint and records and writes nothing. It shows the action's
record id, type and subject, branch, head, pull request and stage (`prepared`, `recorded`, `committed`,
`pushed`, `opened`, `merge-failed`, `merge-uncertain`, from 0.9.3 `merge-queued` while the change waits
in a required merge queue with its place there confirmed, or `merged`), the merge commit and latest target
check verdict, and what finishing it needs. For an action that has not merged, that is the original
`operator record` command, to be run with the body of its stored record (`vericairn records show
<record-id>`) and, after a known failure, `--reconciliation`. `--finish` finishes a merged action once
its target checks pass, waiting up to `--wait-seconds` (default 120, at most 240) while they are pending;
a failed target run must first be rerun or corrected on the host. Only the action's own operator
finishes it, on their admitted device.

Starting the next `operator record` finishes a merged action the same way before it starts, and then
proceeds. From 0.9.3 that next action carries the finished action's push and merge trail, including the
target-run observation just recorded, into its own commit, as the next section describes. An action
that has not merged still refuses a new one, and the refusal names its record id, type and subject.
From 0.9.7 (FIX-273) a record that is [refused before it signs](#record-and-merge-in-one-command)
starts nothing and finishes nothing. Use `--finish` then, as `operator unfinished` and the refusal say.

### Ending a stopped action (0.9.7)

Run `vericairn operator unfinished` and copy the action identity. On the runtime's machine, the
operator who started it can end it with a reason after the running command stops.

```sh
vericairn operator unfinished --cancel "The operator will handle this separately." --expected <action-identity> --by <operator-id>
```

The runtime records the reason and stage in the clone's checkpoint and clears the unfinished mark.
It reports `canceled` before outward dispatch and `abandoned` when an outward effect may have started.
The original action cannot resume. An identical cancellation request confirms the recorded outcome.
Workbench and Remote show the clone's current unfinished state when the ready items are refreshed.

The signed record, local commits, operation records and any remote branch, pull request or merge are
preserved. A dispatched effect can still settle under its original identity. Inspect and reconcile any
uncertain effect on the host. Use the intended base branch for the next action. If the signed record
was still uncommitted, preserve the record and its generated files separately before proceeding from
a clean base. The next action can carry the earlier action's untracked operation trail.

### The push and merge trail reaches the estate (0.9.3)

An action's commit holds its signed record and required generated register members. Its push and
merge trail is written after that commit: the operation records of its push, opening and merge with
every revision, the observations that point to them, any target-failure ask, the asks of the action's
own target audits, and an ask that an earlier target audit lost and that any command in the clone
recovered during the action, all signed by the action's operator. Before 0.9.3 the trail stayed
untracked in the clone that ran the action until someone committed it separately.

From 0.9.3, once an action is complete, its trail is settled. The next `operator record` in the same
clone carries every settled trail record the working tree still holds untracked into its own
commit, beside its own signed record and members. The commit check requires exactly those paths and
their bytes, and the local checkpoint pins them, so a resumed action commits the same set and never
another. The earlier action's signed record and commit are not changed. Only records the runtime
wrote for the earlier actions it ran in this clone travel this way, and from 0.9.7 the signed records
of scans of this repository's history. Any other untracked or changed file still refuses the action. The new action's own trail is written after its commit in turn, and
the action after it carries that.

Until a commit holds it, a settled trail exists only in the clone that ran the action. `vericairn
status`, `vericairn estate check`, `estate reconcile` and `recover inspect` report each such action with a warning, code
`operator.trail-uncommitted` at `operator-action:<record id>`, naming the action's type, record id
and subject and how many trail records wait. Running the next operator action clears the warning for
the trail it carries; committing the records yourself, as before, clears it too. A fresh clone holds
no untracked trail and reports none. A resumed action tolerates only its own untracked receipts and
those it carries; it never stages unrelated work. No branch is automatically deleted or reset.

Git and gh use the user's own login and configuration. There is no token parameter or credential
retrieval. If the client disconnects or cancels, the runtime lets the current recorded operation
settle and stops before the next effect. Wait for that operation to settle, then resume the same
input to inspect its recorded outcome. The SDK's `OperatorRecordAsync` accepts a cancellation token.

## A release's reserved steps (0.9.2)

When a release runs on the software pack's release flow
([operator guide](operator-guide.md#the-software-release-and-upgrade-flows-092)), each act that stays the operator's waits in
`operator list` as an operator request, delivered only when its step is next, with the exact command the records give then:

| Step | The request's command | What completes the step |
| --- | --- | --- |
| `accept` (`accept-release`) | `vericairn records new acceptance --by <operator-id> --subject release:<candidate id>:<hash> --body accept-release.json` | Your signed acceptance of that exact candidate |
| `publish` (`publish`) | `gh release edit v<version> -R <owner/name> --draft=false --latest && vericairn release observe <version> --by <operator-id>` | Your signed observation of the publication, the candidate's published revision |
| `delete-draft` (`publish`), after a withdrawal | `gh release delete v<version> -R <owner/name> --yes` | Your own close of the step's request: `vericairn operator done <request> --by <operator-id> --link <url>` |

The flow displays a step's command when its step is next. The publish step waits for your acceptance of the exact candidate.
Its request carries fixed text from the shipped template and does not compare that text with the current draft. To publish,
first run `vericairn release observe --version <version> --product <product-id> --by <operator-id>`. Use the command returned
by that observation immediately after it compares the draft. If the draft is missing, differs, or cannot be proven, the
observation supplies no publish command.

Closing a request completes nothing by itself, except for a step whose record of your act is that close,
such as a draft's deletion or an announcement; even then an agent's close citing your words completes nothing, and `goal step`
asks you again. Your signed act supplies the evidence the reserved step counts. From 0.9.7 (FIX-210), `release observe`
refuses to record a publication for a principal who does not hold its enabled `publish` reservation. The current operator
holds it and is the only one who observes a live release. If an earlier publication
record cannot settle the step, the current operator can observe the same publication again to supply evidence against it.
For timed publication, recovery uses the flow's confirmed due time, including a delay that starts when live evidence
closes an earlier step. If the runtime cannot confirm the evidence it needs, it reports what is unavailable.
Other writers can use the estate while you decide whether to sign. If the estate, your authorization, the
holder or the evidence changes before storage, the runtime reports the change. Run the observation again
to review the current publication.
From 0.9.4, dismissing the request of an optional reserved step done by your close of its request, such as an
optional post an estate's extension adds, with `vericairn operator dismiss <request> --by <operator-id> --reason <text>` settles
the step as skipped, with no revision of the goal; the request of a required step you dismiss stays closed, and the step waits
for your act. Dismissing the request of any other step skips nothing. A step placed after a skipped one is asked only from the
time that one was skipped, by your dismissal or by a goal revision that turned it off: a close of the later step's request you
made while it waited counts for nothing, and `goal step` asks you again.

Vericairn's own estate adds three such steps after publication in its first-party extension: the MCP Registry listing (below),
whose request shows `gh run list -R Vericairn/vericairn --workflow mcp-registry.yml --event release --limit 1`, and the
announcement on GitHub Discussions and on your X account, whose requests name the reviewed drafts by hash. Each is done once you
close its request with `operator done --link` and the observed address.

## Presentation and API

Human output follows the existing communication settings, defaulting to the estate's root operator.
`--recipient`, `--assignment` and `--depth` select presentation; they do not filter the queue or change
who can act. Every item, reason, hold and command remains visible at every depth and at progress
frequency `none`. Unavailable or conflicting settings remain explicit. `--json` returns the complete
`vericairn.operator-actions/1` document independently of presentation preferences.

`GET /v1/operator/actions` and `VericairnClient.OperatorActions(recipient, assignment, view)` expose
the same read. The response contains `text`, `json` and `hasErrors`. The JSON document contains
`format`, `estate`, `items`, `hasErrors` and `findings`. Each item has a stable `id`, `kind`, `source`,
`title`, `state`, `why`, `waitsOn`, `references`, `inspect` and `commands`. Ask items also retain
`recommendation` and `consequence`; obligations retain `resolution` and `gates`. Each command has
`by`, `command`, an `arguments` array, a required-input `body` and its `purpose`.
It additionally has `oneStep`, containing the `operator record` command and argument array for
that same body. The existing authoring command and body remain unchanged.

`POST /v1/operator/record` and the synchronous `VericairnClient.OperatorRecord(request)` method
accept `OperatorRecordRequest`: `type`, `by`, `body`, optional `subject`, `supersedes`, `product`,
`waitSeconds` and `reconciliation`. The response carries `identity`, `status`, `message`, `ok`,
`nextStep`, `record`, `branch`, `head`, the last `change` response and any `problem`. The CLI returns
0 only when `ok` is true, 1 for a refused, stopped or waiting action, and 2 for input or connection
failure. `--json` preserves the full response. Authenticated device requests are bound to their own
principal; all authoring, signature, authority and presence checks remain in force.
`OperatorRecordAsync(request, cancellationToken)` is its cancellable counterpart. It has the
15-minute deadline that checks and releases have, because each check phase may wait up to 240
seconds. When a request is aborted, the daemon passes the abort to the action, which stops at its
next recorded step, before any merge. The same command with the same body then resumes it.

From 0.9.2, `GET /v1/operator/unfinished` and `VericairnClient.OperatorUnfinished()` return
`OperatorUnfinishedResponse`, whose `action` is null when the clone has no unfinished action. Otherwise
it carries `identity`, `recordId`, `type`, `subject`, `by`, `record`, `branch`, `head`, `stage`,
`pullRequest`, `merge`, `mergeCommit`, `checkStatus`, `targetObservation`, `ask`, `finishable`, `summary`
and `nextStep`. `POST /v1/operator/unfinished` and `OperatorFinish(OperatorFinishRequest)` accept `by`
and `waitSeconds` and return `OperatorRecordResponse`; `completed` with `ok` means the action finished,
and `none` with `ok` means nothing was unfinished. Both have cancellable counterparts; neither is offered
through MCP.

From 0.9.7, `POST /v1/operator/unfinished/abandon` accepts `by`, `expected` and `reason` over the
local runtime connection. The SDK offers `OperatorAbandon(OperatorAbandonRequest)` and
`OperatorAbandonAsync`. An `ok` response has status `canceled` or `abandoned`. Both retain the
existing `OperatorRecordResponse` shape. The existing unfinished GET also reports the cleared state
to Workbench and Remote.

Record errors retain the unresolved items and findings but remove authoring commands. The new CLI
command returns 0 for a valid read, 1 when the record snapshot has errors, and 2 when it cannot read
the estate. The existing `ask`, `progress`, `status` and record-writing commands keep their contracts.

## MCP Registry publication

`io.github.Vericairn/vericairn` is listed in the
[official MCP Registry](https://registry.modelcontextprotocol.io/) from the accepted release's
`dotnet-vc` package. From 0.9.2, the `mcp-registry` workflow does it when the operator publishes
the release: it verifies the release's `dotnet-vc` package against `SHA256SUMS`, checks the
package's embedded `.mcp/server.json`, waits until nuget.org serves that version, and publishes
the manifest with a pinned `mcp-publisher`, signing in with the repository's GitHub OIDC identity.
No personal token is involved. Publishing the release is the operator's act, and the listing follows it.
From 0.9.4 (CI-08) the publication job waits in the protected environment `release` until the operator
approves the run on its page (Review deployments, then Approve and deploy); the approval covers that
run's listing of that release only, and a dispatched run asks for it again.

For a release published before the workflow existed, or one whose run did not finish, the operator
dispatches the workflow with that release's id; it lists only a published, immutable release:

```sh
gh workflow run mcp-registry.yml -R Vericairn/vericairn -f release_id=<release id>
```

Afterwards, observe the exact name and version in the official registry and confirm that it points
to `dotnet-vc` at the same version with stdio transport and both required inputs. Check
[nuget.org's MCP server filter](https://www.nuget.org/packages?packagetype=McpServer&q=dotnet-vc)
after indexing, and exercise the [dnx command](mcp.md#discovery-and-dnx) against a test estate.
A version the registry already lists is reported, not replaced. The interactive
`mcp-publisher login github` cannot publish under the organization's namespace, because it
cannot read organization roles; use the workflow.

The registry grants the namespace exactly as GitHub spells the organization, `io.github.Vericairn`. Releases
before 0.9.2 carry the server name in lowercase, which the registry refuses, so they are not listed (FIX-101).
