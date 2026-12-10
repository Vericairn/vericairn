# Record reference

## `acceptance`

Acceptance of an exact subject revision&#58; a work order&#44; or a result toward one&#59; a goal&#59; or another record&#44; such as a release candidate&#44; which only the operator accepts&#46; Milestones and their results need the operator&#59; ordinary work may be self&#45;accepted only under an explicit authority scope&#46; A goal is accepted by its sponsor when the sponsor is a person and by an operator when an agent sponsors it&#44; after its sponsor activated it&#44; relying on its current evaluation&#44; which finds every condition met&#44; and never by that evaluation&#39;s author or by the author of one of its steps&#46;

Subject type: null; subject hash required: true; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| statement | string | true | 1 | What is accepted and on what basis&#46; |
| basis | ulid&#91;&#93; | true | 1 | Review records of the same subject that the acceptance relies on&#59; may be empty for operator acceptance&#46; A goal&#39;s acceptance names the goal&#39;s current evaluation&#46; |
| self | boolean | true | 1 | True when the accepting principal authored the subject&#59; must match the facts&#46; |
| renderedHash | hash | false | 3 | Hash of the runtime&#39;s canonical rendering of the acceptance and its exact subject and basis&#46; |

## `admission`

Admits a principal&#39;s device to author records in this estate &#40;status admitted&#41;&#44; or revokes it &#40;a superseding record with status revoked and revokedAt&#41;&#46; Authored by the operator or under the &#39;administer&#39; scope&#59; obtaining a clone grants nothing&#46;

Subject type: device; subject hash required: true; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| principal | ulid | true | 1 | The device&#39;s principal&#44; repeated for clarity&#59; must match the device record&#46; |
| status | admitted&#124;revoked | true | 1 | admitted&#44; or revoked by a superseding record&#46; |
| note | string | true | 1 | Why&#46; |
| revokedAt | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | false | 1 | When the admission ended&#59; required when revoked&#59; records signed by the device at or after this time are invalid&#46; |
| androidAttestation | object | false | 2 | Runtime&#45;verified Android hardware presence evidence for the exact first device record named by this admission&#46; Includes developmentBuild&#58; true for evidence from the allowed development certificate&#46; |

## `amendment`

A request&#44; raised during work&#44; to change an assignment&#39;s outcome&#44; scope&#44; target&#44; budget or permitted effects&#46; It authorizes nothing&#58; a new work&#45;order revision&#44; a new assignment or a decision resolves it&#46;

Subject type: assignment; subject hash required: true; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| kind | scope&#124;effect&#124;budget&#124;target&#124;other | true | 1 | What the request changes&#46; |
| rationale | string | true | 1 | Why the change is needed&#46; |
| proposedChanges | string&#91;&#93; | true | 1 | The concrete changes proposed&#46; |

## `ask`

A question put to a principal&#44; kept apart from any notification of it&#58; what is asked&#44; the recommendation first&#44; what happens while it stays unanswered&#44; and its state &#40;open&#44; notified or withdrawn&#41;&#46; A decision that names it in answers answers it&#59; waiting never does&#46;

Subject type: null; subject hash required: false; introduced in record format: 2.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| to | ulid | true | 2 | The principal asked&#46; |
| question | string | true | 2 | What is asked&#46; |
| recommendation | string | true | 2 | The asker&#39;s recommendation&#44; given first&#46; |
| consequence | string | true | 2 | What happens while the ask stays unanswered&#46; |
| options | string&#91;&#93; | false | 2 | The choices offered&#44; when there are some&#46; |
| goal | ulid | false | 2 | The goal the ask belongs to&#44; when it does&#46; |
| state | open&#124;notified&#124;withdrawn | true | 2 | open when asked&#59; notified when a notification went out&#44; whose delivery stays unknown&#59; withdrawn when the asker takes it back&#46; |
| assignment | ulid | false | 2 | The assignment routing stored together with this ask&#44; of the principal asked&#44; which holds its step only with it&#46; |
| raisedBy | object | false | 3 | From 0&#46;9&#46;4&#44; a standing agent&#39;s question&#58; goal &#40;its goal&#39;s first revision&#41;&#44; occurrence&#44; assignment and&#44; for an agent&#44; run&#44; as a possibility&#39;s&#46; Put to a person other than its author&#44; belonging to the agent&#39;s goal and disposed of by that person&#39;s decision&#44; which neither its author nor an agent tied to the agent&#39;s goal &#40;named by an assignment of its work or by a revision of its role&#41; records&#59; its author never withdraws it&#44; and a withdrawal leaves it waiting&#59; every revision keeps raisedBy as the first revision names it&#46; |

## `assignment`

Delegates a work order to a contributor under a brief &#40;outcome&#44; sources&#44; permitted changes&#44; prohibited effects&#44; workspace&#44; limits&#44; expected outputs&#44; review criteria&#44; recovery&#41;&#44; pinned to the exact work&#45;order revision&#46;

Subject type: work&#45;order; subject hash required: true; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| promptUse | object | false | 3 | Exact prompt source&#44; key&#44; revision&#47;version&#44; hash&#44; definition&#44; placeholder values and rendered comment&#46; Authority is unchanged&#46; Kept in run and decision revisions&#46; |
| execution | object | false | 2 | Explicit execution choices and cumulative restrictions&#59; launcher&#44; roster&#44; goal&#44; assignment&#44; then run precedence&#46; Role restrictions remain binding&#46; |
| contributor | ulid | true | 1 | The principal that does the work&#58; a human&#44; a deterministic tool&#44; a native agent or a qualified external agent&#46; Admitted before the work is assigned&#46; |
| brief | object | true | 1 | outcome&#44; sources &#40;references &#123;type&#44; id&#44; hash&#63;&#125;&#41;&#44; permittedChanges&#44; prohibitedEffects&#44; workspace &#40;allowed trees&#44; named without machine paths&#41;&#44; limits&#44; expectedOutputs&#44; reviewCriteria&#44; recovery&#59; from format 3&#44; optional reviewBrief retains the complete release review text and optional progressRequest &#40;types&#44; statusText&#44; cadence&#41; replaces broader progress requests&#59; from 0&#46;9&#46;4&#44; optional repository &#40;the identity of the estate or of a repository resource the work changes&#41;&#44; excludedChanges &#40;patterns in permittedChanges&#39; grammar the work leaves out&#41; and after &#40;at most 20 assignment ids whose work it waits for&#44; each followed to its current revision&#44; never itself and never a cycle&#41;&#59; from 0&#46;9&#46;4 &#40;RUN&#45;04&#41;&#44; optional retrieval&#58; public&#44; which permits the work&#39;s runs to retrieve public sources with their harness&#39;s web tools&#44; never with credentials&#44; each source retained as an untrusted original&#59; no other field or text permits it&#46; A reader lacking these refuses the brief&#44; which admits no unknown field&#46; |
| note | string | false | 1 | Free text&#46; |
| step | object | false | 3 | For an assignment of a run&#39;s work order&#44; the flow step it carries&#58; key&#44; instance for a step that runs over a list under each&#44; and optional inputs&#44; each input of the step its brief pins by name and the exact record &#123;type&#44; id&#44; hash&#125; that carries it&#46; Every assignment of a run&#39;s work order names its step&#44; and only those do&#46; A review before hand&#45;off adds review&#58; the items it reviews &#40;none for a step that declares no items&#41; and the exact subject &#123;type&#44; id&#44; hash&#125; that carries them&#59; its contributor is never an author of the step&#39;s work unless every item takes a self review&#46; |
| occurrence | object | false | 3 | From 0&#46;9&#46;4&#44; for an assignment of a standing agent&#39;s work order&#44; the occurrence it carries&#58; key &#40;the goal&#39;s identity&#44; trigger&#44; revision and item&#44; or for a duty trigger duty&#47; and the duty occurrence&#39;s identity&#41;&#44; trigger&#44; revision &#40;the goal revision the trigger&#39;s declaration originates from&#41; and item &#40;schedule &#123;interval&#44; dueAt&#125;&#44; event &#123;record &#123;type&#44; id&#44; hash&#125;&#125;&#44; condition &#123;failing&#44; records&#125;&#44; request &#123;at&#44; by&#125; or duty &#123;occurrence&#44; policy&#44; rule&#44; dueAt&#44; deadline&#44; schedule&#125;&#41;&#46; Every assignment of a standing agent&#39;s work order names one and only those do&#59; a key holds one assignment&#44; whoever records it&#44; unless a person takes its step over&#46; A reader lacking it refuses the assignment&#44; which admits no unknown field&#46; |
| routedWith | run&#124;ask&#124;session | false | 2 | Set by routing on an assignment it stores together with the record that carries it&#58; run&#44; the intent of the agent run on it &#40;an agent&#45;run operation whose subject is this assignment&#41;&#44; or ask&#44; the ask that names it&#46; Until that record exists the assignment holds nothing of its step&#44; so an interrupted store never holds a step&#46; From 0&#46;9&#46;4&#44; additive in format 3&#58; session&#44; an assignment routing gave an agent&#39;s live session&#44; stored alone and holding its step at once&#59; a reader before 0&#46;9&#46;4 refuses it&#46; |
| basis | ulid | false | 3 | From 0&#46;9&#46;4&#44; additive in format 3&#58; for a hand&#45;over&#44; the lapse ask it answers&#44; an ask about the assignment it takes the step over from&#46; Recorded by a person&#44; never an agent&#59; a reader before 0&#46;9&#46;4 refuses it as an unknown field&#46; |

### `assignment.brief`

| Member | Kind | Required | Empty allowed | Limits | Introduced in format | Meaning |
|---|---|---|---|---|---|---|
| outcome | string | true |  | 1 to 4&#44;000 characters | 1 | What the work is to achieve&#46; |
| sources | object&#91;&#93; | true | true |  | 1 | The records the work relies on&#44; each a reference &#123;type&#44; id&#44; hash&#63;&#125; to a record of this estate&#59; with hash&#44; the record must have that content hash&#46; |
| credentials | reference&#91;&#93; | false | true |  | 3 | Exact credential&#45;reference records the assignment&#39;s runs use&#46; |
| permittedChanges | string&#91;&#93; | true | false | each item 1 to 2&#44;000 characters | 1 | The changes the work may make&#59; an entry such as path&#58;src&#47;&#42;&#42; is a repository&#45;relative pattern&#46; |
| prohibitedEffects | string&#91;&#93; | true | true | each item 1 to 2&#44;000 characters | 1 | Effects the work must not have&#44; such as no publication&#46; |
| workspace | string&#91;&#93; | true | false | each item 1 to 500 characters | 1 | Where the work happens&#58; the allowed trees&#44; such as a repository and branch&#44; named without machine paths&#46; |
| limits | string&#91;&#93; | true | true | each item 1 to 2&#44;000 characters | 1 | The bounds the work keeps within&#44; such as a time or a budget&#46; |
| expectedOutputs | string&#91;&#93; | true | false | each item 1 to 2&#44;000 characters | 1 | What the work hands back&#46; |
| reviewCriteria | string&#91;&#93; | true | false | each item 1 to 2&#44;000 characters | 1 | The questions a review of the result answers&#46; |
| recovery | string | true |  | 1 to 4&#44;000 characters | 1 | How a successor resumes the work&#58; what to read and where it stands&#46; |
| reviewBrief | string | false |  | 1 to 1&#44;000&#44;000 characters | 3 | The complete release review text a review brief&#39;s assignment retains unchanged&#46; |
| repository | ulid | false |  |  | 3 | From 0&#46;9&#46;4&#44; the identity of the estate or of a repository resource the work changes&#58; the first record of its lineage&#46; |
| excludedChanges | string&#91;&#93; | false | false | each item 1 to 2&#44;000 characters | 3 | From 0&#46;9&#46;4&#44; patterns in permittedChanges&#39; grammar the work leaves out&#44; such as path&#58;docs&#47;operator&#45;guide&#46;md&#59; prose excludes nothing&#46; |
| after | ulid&#91;&#93; | false | false | at most 20 items | 3 | From 0&#46;9&#46;4&#44; the assignments whose work this one waits for&#44; each followed to its current revision&#58; each named once&#44; never this assignment and never a cycle&#46; |
| retrieval | public | false |  |  | 3 | From 0&#46;9&#46;4 &#40;RUN&#45;04&#41;&#44; public permits the work&#39;s runs to retrieve public sources with their harness&#39;s web tools&#44; never with credentials&#44; each source retained as an untrusted original&#59; nothing else permits it&#46; |
| progressRequest | object | false |  |  | 3 | Asks for progress reports in place of broader progress requests&#58; types&#44; statusText and cadence&#46; |

### `assignment.brief.sources`

| Member | Kind | Required | Empty allowed | Limits | Introduced in format | Meaning |
|---|---|---|---|---|---|---|
| type | string | true |  |  | 1 | The record&#39;s type&#44; in kebab case&#44; such as decision&#46; |
| id | ulid | true |  |  | 1 | The record&#39;s id&#46; |
| hash | hash | false |  |  | 1 | The content hash the brief relies on&#59; a record with another hash is refused&#46; |

### `assignment.brief.credentials`

| Member | Kind | Required | Empty allowed | Limits | Introduced in format | Meaning |
|---|---|---|---|---|---|---|
| type | credential&#45;reference | true |  |  | 1 | The credential record type&#46; |
| id | ulid | true |  |  | 1 | The exact credential&#45;reference revision&#46; |
| hash | hash | true |  |  | 1 | The exact credential&#45;reference hash&#46; |

### `assignment.brief.progressRequest`

| Member | Kind | Required | Empty allowed | Limits | Introduced in format | Meaning |
|---|---|---|---|---|---|---|
| types | string&#91;&#93; | false | false | each item 1 to 30 characters&#59; distinct values of accurate&#44; best&#45;effort and not&#45;measurable | 1 | The progress types the requester reads&#59; omitted means all three&#46; |
| statusText | boolean | false |  |  | 1 | Whether the requester asks for a one&#45;line status text with each report&#46; |
| cadence | object | true |  | perStep true&#44; minutes&#44; or both | 1 | When to report&#46; |

### `assignment.brief.progressRequest.cadence`

| Member | Kind | Required | Empty allowed | Limits | Introduced in format | Meaning |
|---|---|---|---|---|---|---|
| perStep | boolean | false |  |  | 1 | Report at each step&#46; |
| minutes | integer | false |  | at least 1 | 1 | Report at least every this many minutes&#46; |

## `attempt`

One attributable contribution toward an assignment&#44; authored by the assignment&#39;s contributor and pinned to the exact brief&#46; A result record closes it&#59; several attempts can exist without erasing one another&#46;

Subject type: assignment; subject hash required: true; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| startedAt | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | true | 1 | When the attempt began&#46; |
| workspace | string | true | 1 | Where the work happens&#44; named without machine&#45;specific paths&#58; a repository and branch&#44; a clone&#44; a tool&#46; |
| note | string | true | 1 | What the contributor intends to do&#46; |

## `authority`

A standing&#44; scoped grant of permission to a principal&#44; with reserved actions and conditions&#44; based on a decision&#46;

Subject type: null; subject hash required: false; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| grantee | ulid | true | 1 | The principal receiving the grant&#46; |
| scope | string&#91;&#93; | true | 1 | Granted scopes&#59; known names&#58; local&#45;engineering&#44; repository&#45;write&#44; self&#45;accept&#45;ordinary&#45;work&#44; accept&#45;work&#44; administer&#44; spending&#44; qualify&#44; manage&#45;estate&#45;policies&#44; grant&#45;policy&#45;exceptions&#44; manage&#45;writing&#45;exceptions&#44; manage&#45;prompts&#44; dispatch&#46; Others are free text&#46; |
| reserved | string&#91;&#93; | true | 1 | Actions explicitly never granted &#40;publication&#44; spending&#44; credentials&#44; &#46;&#46;&#46;&#41;&#46; |
| conditions | string&#91;&#93; | true | 1 | Conditions under which the grant applies&#46; |
| basis | ulid | true | 1 | The decision record that authorizes this grant&#46; |
| expires | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | false | 2 | When the grant stops being in force&#59; a record authored from then on cannot rely on it&#46; |
| bounds | object&#91;&#93; | false | 3 | Required for policy scopes&#58; one typed bound per scope&#44; with actions&#44; subject selection and scope&#45;specific limits&#46; Policy grants require expiry and an operator signature&#46; From 0&#46;9&#46;4 the dispatch scope&#39;s bound is &#123;scope&#58; dispatch&#44; goals&#44; maxAssignmentsPerDay&#44; reassign&#63;&#125;&#58; a dispatch grant gives dispatch alone to a service principal&#44; signed&#44; expiring within 30 days&#46; |

## `communication-delegation`

A person delegates changes to their own communication setting at one scope&#59; no other authority is granted&#46;

Subject type: null; subject hash required: false; introduced in record format: 2.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| recipient | ulid | true | 1 | The person granting authority&#59; must be the record&#39;s author&#46; |
| grantee | ulid | true | 1 | The principal allowed to change this scope&#46; |
| scope | person&#124;assignment | true | 1 | The personal scope delegated&#46; |
| assignment | ulid | false | 1 | Required only for the assignment scope&#46; |
| status | active&#124;revoked | true | 1 | Revocation supersedes the grant&#59; earlier authorized changes remain valid&#46; |
| expires | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | false | 1 | No change at or after this time is authorized&#46; |

## `communication-setting`

Estate defaults or a person&#39;s estate or assignment communication values&#44; with an append&#45;only revision history&#46;

Subject type: null; subject hash required: false; introduced in record format: 2.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| scope | estate&#124;person&#124;assignment | true | 1 | The scope being revised&#46; |
| recipient | ulid | false | 1 | The person whose choices these are&#59; required outside estate defaults&#46; |
| assignment | ulid | false | 1 | Required only for an assignment override&#46; |
| values | object | true | 1 | Optional progress &#40;none&#124;completion&#45;and&#45;need&#124;milestones&#124;verbose&#41;&#44; status&#44; decision&#44; result and handoff &#40;short&#124;standard&#124;comprehensive&#41;&#46; Omission inherits&#46; From 0&#46;9&#46;4&#44; additive in format 3 and on a person&#39;s own scope only&#58; availability &#40;state available&#44; or away with until and an optional from&#41; and quietHours &#40;zone&#44; an IANA time zone&#59; windows&#44; 1 to 14 of days&#44; start and end as HH&#58;MM&#59; breakthrough&#44; the attention categories delivered inside a window&#44; incident when omitted&#41;&#59; a reader before 0&#46;9&#46;4 refuses them as unknown fields&#46; |
| authority | ulid | false | 1 | Explicit communication&#45;delegation for a change by another principal&#46; |
| authorityHash | hash | false | 1 | Exact delegation revision used&#46; |
| basis | ulid | false | 1 | Existing decision explicitly adopted&#59; never inferred from conversation&#46; |
| basisHash | hash | false | 1 | Exact decision revision adopted&#46; |

## `credential-reference`

A credential named by reference and never by its value&#58; what it is for&#44; who holds it&#44; where it is kept&#44; what it permits&#44; how its presence is checked without using it&#44; and when it is rotated&#46; Records&#44; briefs and logs carry references&#44; never secrets&#46;

Subject type: null; subject hash required: false; introduced in record format: 2.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| name | slug | true | 2 | The stable name it is referred to by&#59; unique among current references&#46; |
| purpose | string | true | 2 | What it is for&#46; |
| kind | api&#45;token&#124;oauth&#45;client&#124;signing&#45;certificate&#124;ssh&#45;key&#124;password&#124;device&#45;key&#124;other | true | 2 | What kind of credential it is&#46; |
| holder | ulid | true | 2 | The principal responsible for it&#46; |
| store | string | true | 2 | Where it is kept&#44; described without its value or a machine path&#44; for example a named keychain item or an Actions secret of a repository&#46; |
| scopes | string&#91;&#93; | true | 2 | What it permits&#59; may be empty&#46; |
| access | read&#124;write | false | 3 | The effective access&#46; Absence counts as write at admission&#46; |
| check | string | false | 2 | How its presence is checked without using it&#59; a presence check is not authentication&#46; |
| status | active&#124;rotated&#124;revoked&#124;retired | true | 2 | active&#44; rotated &#40;a successor reference replaces it&#41;&#44; revoked or retired&#46; |
| rotatedAt | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | false | 2 | When it was last issued or rotated&#46; |
| rotateBy | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | false | 2 | When it is due for rotation&#46; |

## `custody-exception`

The sponsor&#39;s exception to the custody precondition for one goal revision&#58; why unattended runs of the goal may launch on a machine where a key of an operator or of the sponsor signs without its owner&#39;s presence&#44; and when the exception expires&#46; Recorded only by the goal&#39;s sponsor&#44; or by an operator when an agent sponsors it&#59; a revised goal needs a fresh one&#46;

Subject type: goal; subject hash required: true; introduced in record format: 2.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| reason | string | true | 2 | Why the sponsor accepts unattended runs of the goal while such a key signs where they run&#46; |
| expires | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | true | 2 | When the exception stops being in force&#59; later than the record&#46; A revision by its author can bring it forward&#46; |

## `decision`

An operator decision&#58; the verbatim statement&#44; a summary&#44; its effects and the work orders it affects&#46;

Subject type: null; subject hash required: false; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| promptUse | object | false | 3 | Exact prompt source&#44; key&#44; revision&#47;version&#44; hash&#44; definition&#44; placeholder values and rendered comment&#46; Authority is unchanged&#46; Kept in run and decision revisions&#46; |
| title | string | true | 1 | Short title&#46; |
| statement | string | true | 1 | The operator&#39;s words&#44; verbatim&#46; |
| summary | string | true | 1 | What was decided&#44; in one or two sentences&#44; for lists&#46; |
| synthesis | string | false | 1 | A clean&#44; thorough restatement for display&#58; context&#44; what was decided&#44; why&#44; consequences and limits&#46; Expected on every decision&#59; the recorder writes it and it never alters the verbatim statement&#46; |
| effects | string&#91;&#93; | true | 1 | Concrete effects on the estate&#46; |
| affects | ulid&#91;&#93; | true | 1 | Work orders this decision changes&#59; may be empty&#46; |
| decidedBy | ulid | true | 1 | The operator principal who decided&#46; |
| decidedAt | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | true | 1 | When the operator decided&#46; |
| stake | low&#124;medium&#124;high&#124;critical | true | 2 | How much rides on the decision&#59; at medium and above the recorder asks with a recommendation first and at most three questions at a time&#46; |
| notAuthorized | string&#91;&#93; | true | 2 | What this answer does not authorize&#44; so no one reads more into it&#59; may be empty&#46; |
| answers | ulid&#91;&#93; | false | 2 | The asks this decision answers&#59; an ask is answered by the principal it was put to&#44; and never by waiting&#46; |
| obligations | object&#91;&#93; | false | 2 | What the answer leaves owed&#58; key&#44; summary&#44; owner &#40;ulid&#41;&#44; resolution &#40;action&#124;evidence&#124;review&#124;decision&#41;&#44; discharge &#40;what discharges it&#41; and optionally gates &#40;the operation or work it holds&#41;&#59; each stays open until a discharge record names it&#46; |
| documents | string&#91;&#93; | false | 2 | The living documents this decision changes&#44; by path or by declaration id&#59; each becomes due until it is cleared&#46; |
| answer | object | false | 2 | Guided answer&#58; exact ask revision id&#44; hash and the operator&#39;s answer time &#40;at&#41;&#46; Supplied words remain in statement&#46; |
| changeSet | object | false | 2 | Guided change&#58; baseCommit&#44; observed head and exact document pins &#40;path&#44; id&#44; hash&#41;&#44; matching documents&#46; |
| policies | object&#91;&#93; | false | 3 | Keyed declare&#47;revise&#47;retire requirements&#58; policy key or identity&#44; priorHash for changes&#44; change and optional exact definitionHash&#46; A requirement does not grant authority&#46; |
| releaseReview | object | false | 3 | Approved release review&#58; exact candidate and workOrder references&#44; scope &#40;full&#124;focused&#41;&#44; focus and probes string arrays&#46; Focused reviews require a focus&#59; full reviews leave it empty&#46; |
| act | object | false | 3 | From 0&#46;9&#46;4&#44; the operator&#39;s act that answered this ask with its recommendation&#58; id &#40;the act&#39;s ULID&#44; which each of its decisions names&#41;&#44; ask and hash &#40;the exact ask revision answers names&#41;&#44; recommendation &#40;the SHA&#45;256 of that revision&#39;s recommendation as UTF&#45;8&#41; and count &#40;how many asks the act set out to answer&#58; those it showed and the operator chose before its first signature&#59; an act that stops part&#45;way writes fewer decisions&#44; never more&#41;&#46; Recorded by the operator who decides&#44; a person&#44; signed by their device&#44; with decidedAt the act&#39;s time&#59; it carries no answer&#44; changeSet&#44; documents&#44; obligations&#44; policies&#44; releaseReview or promptUse&#46; |
| renderedHash | hash | false | 3 | Hash of the runtime&#39;s canonical rendering of the decision and the exact material before the deciding operator&#46; |

## `device`

A device holding a signing key for a principal&#58; platform&#44; custody strength&#44; public key and permitted connectivity profiles&#46; Signed by its own key to prove possession&#59; admitted separately&#46;

Subject type: null; subject hash required: false; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| principal | ulid | true | 1 | The principal the device acts for&#46; |
| name | string | true | 1 | Descriptive name&#44; never a machine path&#46; |
| platform | windows&#124;linux&#124;macos&#124;ios&#124;android&#124;other | true | 1 | Operating system family&#46; |
| custody | windows&#45;cng&#124;macos&#45;keychain&#124;linux&#45;secret&#45;service&#124;file&#45;owner&#45;only&#124;macos&#45;secure&#45;enclave&#124;offline&#124;ios&#45;secure&#45;enclave&#124;android&#45;keystore | true | 1 | How the private key is held&#59; recorded strength&#44; never assumed&#46; From record format 2&#44; macos&#45;secure&#45;enclave&#44; offline for a recovery device&#39;s exported key&#44; and from 0&#46;9&#46;0 a phone&#39;s ios&#45;secure&#45;enclave or android&#45;keystore&#46; |
| algorithm | ecdsa&#45;p256&#45;sha256 | true | 1 | Signature algorithm&#46; |
| publicKey | string | true | 1 | Base64url SubjectPublicKeyInfo of the P&#45;256 public key&#46; |
| profiles | string&#91;&#93; | true | 1 | Permitted connectivity profiles&#58; embedded&#44; local&#45;socket&#44; loopback&#44; local&#45;network&#44; relay&#44; token &#40;from record format 3&#41;&#46; |
| presence | required&#124;declared&#124;none | true | 2 | Whether each signature needs the owner&#39;s presence&#44; or the device only declared that it does&#46; Required or declared only for a person&#39;s device&#46; |
| presenceVerification | android&#45;key&#45;attestation | false | 2 | How the runtime verified that a paired presence key requires per&#45;use hardware authentication&#46; |
| developmentBuild | boolean | false | 2 | True for an attested Android presence key enrolled by a Remote build signed with the allowed development certificate&#46; Omitted otherwise&#46; |
| purpose | signing&#124;recovery&#124;run | true | 2 | Signing for ordinary work&#44; recovery for the operator&#39;s offline recovery device&#44; or run for an agent run device &#40;format 3&#41;&#46; |

## `discharge`

The discharge of one obligation a decision left&#58; which obligation&#44; by its key&#44; and the evidence that discharges it&#59; recorded by the obligation&#39;s owner or the operator&#46; An obligation stays open until a discharge names it&#46;

Subject type: decision; subject hash required: false; introduced in record format: 2.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| obligation | slug | true | 2 | The key of the obligation in the decision&#39;s obligations&#46; |
| summary | string | true | 2 | How it was discharged&#46; |
| evidence | object&#91;&#93; | true | 2 | summary&#44; optional hash and location&#58; what shows it is discharged&#59; at least one&#46; |

## `document-review`

Clears a due living document&#44; or finds it stale&#58; the reviewed content by hash &#40;and commit for another repository&#41;&#44; the covered paths&#39; identity&#44; the triggers it answers&#44; the checks that ran&#44; and the reviewer&#39;s independence of the content&#46;

Subject type: living&#45;document; subject hash required: true; introduced in record format: 2.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| outcome | current&#124;revised&#124;needs&#45;change | true | 2 | current when the content holds&#59; revised when it was changed for the trigger&#59; needs&#45;change when it is stale and was not changed&#44; so it stays due&#46; |
| content | object | true | 2 | The reviewed bytes&#58; hash &#40;sha256&#41; and bytes&#44; and commit for a document of another repository&#46; |
| covered | hash | false | 2 | The covered paths&#39; content identity when reviewed&#44; for a document with a covers trigger&#59; required to clear one&#46; |
| answers | object&#91;&#93; | true | 2 | The triggers this review answers&#58; on&#44; and the record that fired it for release&#44; upgrade&#44; decision and accepted&#59; may be empty&#46; |
| independence | self&#124;independent&#45;agent&#124;operator | true | 2 | self when the reviewer revised the content&#44; or&#44; for a document of another repository&#44; states that it wrote it&#59; independent&#45;agent for another agent&#59; operator for the operator&#46; |
| summary | string | true | 2 | What was checked&#46; |
| findings | object&#91;&#93; | true | 2 | severity &#40;error&#124;warning&#124;info&#41;&#44; summary&#44; optional location&#59; may be empty&#46; |
| checks | object&#91;&#93; | true | 2 | The declared checks that ran&#58; name&#44; outcome &#40;passed&#124;failed&#124;skipped&#124;not&#45;performed&#41;&#44; summary&#59; a failed check refuses the clearance&#59; may be empty&#46; |
| sections | object&#91;&#93; | false | 3 | Exact section reviews&#58; id&#44; hash&#44; sourceDigest&#44; outcome&#44; fidelity &#40;sketch&#124;draft&#124;final&#41;&#44; sources &#40;id&#44; kind&#44; identity&#44; hash&#44; bytes&#44; status and exact records&#41;&#44; checks and per&#45;rule cohesion verdicts&#46; Evaluator judgments name their exact evidence hashes and require independence&#46; A section review clears no other section&#46; |

## `document-revision`

Pins a design or docs file at an exact content hash&#59; authored&#45;content pins generate their revision history from records&#46;

Subject type: null; subject hash required: false; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| path | path | true | 1 | Repository&#45;relative path under design&#47; or docs&#47;&#59; format 3 also admits README&#46;md for the estate&#39;s template instance&#46; |
| title | string | true | 1 | Document title&#46; |
| hash | hash | true | 1 | sha256 of the bytes selected by hashMode&#59; whole&#45;file bytes when absent&#46; |
| bytes | integer | true | 1 | Size of the bytes selected by hashMode&#46; |
| mediaType | string | true | 1 | For example text&#47;markdown&#46; |
| revision | integer | true | 1 | Sequential for whole&#45;file pins&#59; advisory for authored&#45;revisions&#45;v1&#44; whose displayed ordinal comes from recorded time and id&#46; |
| summary | string | true | 1 | What this revision is or changes&#46; |
| hashMode | string | false | 3 | authored&#45;revisions&#45;v1 excludes the generated revision payload&#44; retaining its markers&#46; |
| decision | ulid | false | 3 | The exact decision carried by this revision&#46; |
| revisionHistory | object&#91;&#93; | false | 3 | Conversion&#39;s preserved lines&#44; each bound to an old revision id and record hash&#46; |

## `estate`

The estate&#39;s charter&#58; name&#44; purpose&#44; root operator principal and policies&#46; Exactly one is current&#46;

Subject type: null; subject hash required: false; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| name | string | true | 1 | Display name of the estate&#46; |
| slug | slug | true | 1 | Lower&#45;case kebab&#45;case identifier used in paths and tooling&#46; |
| purpose | string | true | 1 | What the estate exists to do&#44; in one or two sentences&#46; |
| operator | ulid | true | 1 | The root operator principal&#59; the only principal allowed to author itself&#46; |
| recordFormat | integer | true | 1 | The record format the estate was chartered in&#44; at most the format of the charter record itself&#59; the manifest states the format new records are written in&#46; |
| policies | object | true | 1 | signatures&#58; optional&#124;required&#59; releaseAcceptance&#58; roles that may accept a release&#46; |
| organization | object | false | 1 | name and optional github organization login&#46; |
| progressRequest | object | false | 3 | Default requested progress&#58; optional types &#40;accurate&#44; best&#45;effort&#44; not&#45;measurable&#59; all by default&#41;&#44; statusText &#40;false by default&#41;&#44; and cadence &#40;perStep true&#44; positive minutes&#44; or both&#41;&#46; More specific requests replace it&#46; |

## `estate-policy`

An owned&#44; signed policy with explicit selection&#44; versioned rules&#44; level&#44; activation and bounded exceptions&#59; behavioral changes need exact operator approval&#46;

Subject type: null; subject hash required: false; introduced in record format: 3.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| key | slug | true | 3 | Stable estate&#45;unique identity key&#44; retained after retirement&#46; |
| title | string | true | 3 | Human title&#46; |
| owner | ulid | true | 3 | Responsible principal&#59; ownership grants no authority&#46; |
| reason | string | true | 3 | The declaration or change reason&#46; |
| basis | object&#91;&#93; | true | 3 | Exact decision references&#44; optional requirement keys and the exact authority grant used by a delegate&#46; |
| state | active&#124;retired | true | 3 | Retirement is terminal for this identity&#46; |
| appliesTo | object | true | 3 | Tagged estate&#44; product&#44; work&#45;orders or repository selection&#46; |
| rules | object&#91;&#93; | true | 3 | Unique stable key&#44; namespaced kind&#44; positive version and parameters for each rule&#46; |
| level | remind&#124;warn&#124;refuse | true | 3 | Level of every rule&#46; |
| startsAt | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | true | 3 | Activation no earlier than the first declaration&#46; |
| maxExceptionDays | integer | true | 3 | Positive maximum duration of any grant from its authoring time&#46; |
| predecessor | reference | false | 3 | Exact retired policy succeeded by a new identity and distinct key&#46; |
| retirement | object | false | 3 | Required only when retired&#58; reason&#44; findings disposition and optional successor identity&#46; |
| dutyDispositions | object&#91;&#93; | false | 3 | Exact already&#45;due occurrence inventory ended&#45;unmet by this approved revision&#44; with reasons&#46; |

## `goal`

An objective the estate carries out with agents and people&#58; what done looks like&#44; its constraints&#44; budget&#44; roles and sponsor&#46; Anyone may propose one&#59; its sponsor activates and revises it&#44; or an operator when an agent sponsors it&#44; and it is done only when the records and an independent evaluation show it and the sponsor accepts it&#46;

Subject type: null; subject hash required: false; introduced in record format: 2.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| execution | object | false | 2 | Explicit execution choices and cumulative restrictions&#59; launcher&#44; roster&#44; goal&#44; assignment&#44; then run precedence&#46; Role restrictions remain binding&#46; |
| title | string | true | 2 | Short title&#46; |
| objective | string | true | 2 | What the sponsor wants&#44; in the sponsor&#39;s words&#46; |
| completion | object&#91;&#93; | true | 2 | The conditions that make it done&#44; at least one&#58; a record predicate &#123;record&#58; &#123;type&#44; subject&#63;&#44; product&#63;&#44; fields&#63;&#44; state&#63;&#44; min&#63;&#44; max&#63;&#125;&#125;&#44; checked from current records&#44; counts the current records of the type about the subject &#40;any revision of it&#41;&#44; of the product &#40;living documents&#41;&#44; with each body field equal to its string and in the state status derives &#40;ask&#44; living&#45;document&#44; work&#45;order&#41;&#44; and holds when the count is within min and max &#40;at least one when neither is given&#41;&#59; an evidence statement &#123;evidence&#44; check&#125; is judged by an evaluator who did none of the work&#46; |
| constraints | string&#91;&#93; | true | 2 | What must not change or happen&#59; may be empty&#46; |
| kind | finite&#124;stewardship | true | 2 | finite ends when done&#59; stewardship holds a standing condition&#46; |
| sponsor | ulid | true | 2 | The accountable principal&#46; A person who sponsors a goal activates&#44; revises&#44; stops and accepts it&#59; a goal an agent sponsors is activated&#44; revised and accepted by an operator&#44; and only an operator&#46; A revision is recorded by who decides for the revision it supersedes&#59; anyone else proposes the change as an ask&#46; |
| delegate | ulid | false | 2 | The principal the sponsor&#44; a person&#44; delegates the acceptance of an ordinary goal to&#59; it accepts while it holds the &#39;accept&#45;work&#39; scope&#46; Never the sponsor&#44; never for a goal an agent sponsors&#44; and never for a goal that includes a reserved action&#58; a condition about a release or a milestone&#44; or a milestone among its work&#46; |
| roster | ulid | false | 2 | The roster record whose roles it uses&#59; the estate&#39;s current roster otherwise&#46; |
| roles | object&#91;&#93; | false | 2 | Role overrides for this goal&#58; role&#44; principals in order of preference&#44; optional note&#46; |
| budget | object | true | 2 | Caps by unit&#44; granted by the sponsor&#39;s activation&#59; wallMinutes and attemptsPerStep are required&#46; Units&#58; wallMinutes&#44; attemptsPerStep&#44; tokens and concurrency &#40;positive integers&#41; and currency &#40;&#123;amount in minor units&#44; unit&#58; three upper&#45;case letters&#125;&#41;&#59; an absent unit is not an unlimited one&#46; |
| plan | object | true | 2 | policy &#40;proposed&#45;by&#45;planner&#124;given&#41;&#44; approval &#40;sponsor&#45;approves&#124;self&#45;approves&#45;ordinary&#41;&#44; and workOrders &#40;ulid&#91;&#93;&#41; for a given plan&#46; From format 3&#44; a run&#39;s plan adds flow&#58; pin &#123;id&#44; version&#44; hash&#125; of a template of kind flow&#44; subject &#40;each field the flow&#39;s subject declares&#58; a record &#123;type&#44; id&#44; hash&#63;&#125;&#44; a text&#44; or a list of item names&#41;&#44; optional options &#40;flow options and step&#46;&lt;key&gt; on&#124;off for optional steps&#44; the goal&#39;s own configuration&#44; narrower than template&#45;defaults&#41; and optional until &#40;the step the run ends at&#41;&#59; a run&#39;s plan is given&#44; with exactly one ordinary work order&#44; and each step is an assignment of it naming the step&#46; From 0&#46;9&#46;4&#44; a stewardship goal&#39;s plan may instead carry standing&#44; a standing agent&#58; pin &#123;id&#44; version&#44; hash&#125; of a flow that declares its trigger kinds and one routed work step&#44; subject &#40;as a run&#39;s&#41;&#44; triggers &#40;each with its own key and kind&#58; schedule &#123;unit days&#124;months&#44; every&#44; firstAt&#125;&#44; duty &#123;policy&#44; rule&#125;&#44; event &#123;recordType&#44; fields&#63;&#44; roles&#63;&#125;&#44; condition &#123;record&#58; a record predicate&#125;&#44; or request&#41;&#44; period &#40;UTC&#45;anchored caps&#58; unit days&#124;months&#44; every&#63;&#44; runs&#44; wallMinutes&#44; and tokens and currency where the budget caps them&#59; the budget is then each run&#39;s caps&#41;&#44; until &#40;when it returns to its sponsor&#41;&#44; optional awaitingReview &#40;the results awaiting review that defer its dispatch&#44; three when absent&#41; and optional runsOn &#40;the dispatching runtime&#39;s identity public&#45;key hash&#41;&#59; each occurrence is an assignment of its one ordinary work order naming the occurrence&#46; A reader lacking standing shows the goal and dispatches none of it&#46; |
| limits | object | false | 2 | consecutiveFailures &#40;a positive integer&#41;&#58; for a run of a flow&#44; goal next and goal step hold the run for its sponsor&#39;s answer after that many failed steps in a row&#59; from 0&#46;9&#46;4&#44; a standing agent pauses with an ask after that many failed runs in a row&#44; three when it sets none&#59; otherwise&#44; like deadline &#40;a timestamp&#41;&#44; validated and recorded but not yet enforced&#46; stallSeconds &#40;event&#45;stream silence limit&#44; 1–86400 seconds&#41; and watch &#40;bounded rate and loop thresholds&#41; override the roster and launcher defaults&#44; enforced by the worker&#59; from 0&#46;9&#46;4&#44; additive in format 3&#44; watch&#46;reassignAfterSeconds &#40;60–86400&#44; 600 when neither goal nor roster sets it&#41; is how long a lapsed session holding one of its steps stays lapsed before the runtime asks its accountable principal about reassignment&#44; and a reader before 0&#46;9&#46;4 refuses it as an unknown key&#46; |
| inputs | reference&#91;&#93; | true | 2 | Decisions&#44; work orders and designs it builds on&#58; &#123;type&#44; id&#44; hash&#63;&#125;&#59; may be empty&#46; |
| progressRequest | object | false | 3 | Requested progress for every step&#58; types&#44; statusText and cadence&#46; Replaces the estate and roster&#45;entry request&#59; an assignment brief may replace it&#46; |

## `goal-status`

A change in a goal&#39;s lifecycle&#58; active &#40;activated or resumed by its sponsor&#44; a person with the authority to spend&#44; or by an operator when an agent sponsors it&#44; which grants its budget&#41;&#44; paused&#44; budget&#45;limited&#44; blocked&#44; impossible &#40;the evaluator&#39;s verdict&#44; confirmed by the sponsor&#41;&#44; abandoned or&#44; from format 3&#44; closed &#40;a run of a flow closed by who decides for its goal&#44; a person&#44; with a reason for each step it had not settled&#41;&#46; Achievement is an acceptance of the goal&#44; never a status&#46;

Subject type: goal; subject hash required: true; introduced in record format: 2.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| status | active&#124;paused&#124;budget&#45;limited&#124;blocked&#124;impossible&#124;abandoned&#124;closed | true | 2 | The new status of the exact goal revision&#59; a revised goal starts again from its activation&#46; Active is recorded by the sponsor&#44; a person who holds the operator role or a grant of the &#39;spending&#39; scope in force&#44; or by an operator when an agent sponsors the goal&#59; impossible and abandoned by the sponsor or&#44; for a goal an agent sponsors&#44; an operator&#44; and from 0&#46;9&#46;3 impossible only when the goal&#39;s current evaluation&#44; by a principal who authored none of its steps&#44; judges a condition impossible&#46; From 0&#46;9&#46;4&#44; closed&#44; in record format 3&#44; closes a run of a flow with its unsettled steps&#58; recorded only by who decides for the goal when that is a person&#44; after the goal was activated&#44; and followed by no status but impossible or abandoned&#59; the goal may still be accepted&#46; |
| note | string | true | 2 | Why&#44; and what remains&#46; |
| activeStatusHash | sha256 | false | 3 | On a reviewed pause&#44; the exact active status the person reviewed&#46; |
| unsettled | object&#91;&#93; | false | 3 | With status closed&#44; and only then&#58; each step instance of the run that was not done or off when it was closed&#44; once&#44; as key&#44; instance &#40;for a step that runs over a list&#41; and reason&#44; the closer&#39;s reason for it&#59; never empty&#46; A step named here is never done by its closing&#46; |

## `harness-qualification`

An authorized person&#39;s qualification of one exact harness version from six probe digests&#59; a superseding revocation withdraws it&#46; It establishes neither live inference nor work acceptance&#46;

Subject type: null; subject hash required: false; introduced in record format: 2.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| launcher | codex&#124;claude&#45;code | true | 2 | The native launcher whose probes were run&#46; |
| version | string | true | 2 | The exact observed version&#44; never a range&#46; |
| status | qualified&#124;revoked | true | 2 | Qualified initially&#59; revoked only by a superseding record preserving launcher&#44; version and probes&#46; |
| probes | object | true | 2 | SHA&#45;256 digests named version&#44; flags&#44; tools&#44; configuration&#44; login and mcp&#46; No raw probe output&#46; |
| reach | object | false | 3 | From 0&#46;9&#46;4 &#40;CODE&#45;82&#41;&#58; what a probe in the harness&#39;s place reached during qualification&#44; with the harness&#39;s environment and working directory&#58; file&#44; a marker planted outside the workspace and the temporary directory &#40;readable&#44; blocked or unknown&#41;&#44; and host&#44; a test host on the loopback interface &#40;reachable&#44; blocked or unknown&#41;&#46; Unknown is never blocked&#46; Not an admission identity&#59; a revocation may omit it&#46; |
| confinement | object | false | 3 | From 0&#46;9&#46;5 &#40;RUN&#45;07&#41;&#44; checked outcomes for reads and writes outside the workspace and temporary directory&#44; sockets&#44; CLI&#44; network and each key custody on the named platform&#46; The probe digest binds the measured outcomes and any observed evidence to the exact harness version and its qualification probes&#46; In 0&#46;9&#46;5 the confinement probe is a diagnostic&#46; No shipped launcher is counted confined on macOS&#44; Linux or Windows&#46; RUN&#45;10 takes up the confinement redesign&#46; |
| login | object | false | 3 | From 0&#46;9&#46;5 &#40;FIX&#45;167&#41;&#58; for Claude Code setup&#45;token&#44; the sign&#45;in form&#44; pro or max account type and its operator&#45;statement source&#46; Contains no credential data&#46; |

## `history-checkpoint`

A signed list of the records an estate holds&#44; by path and hash&#44; naming the checkpoints it follows&#46; What a counting checkpoint witnesses cannot be removed or altered unnoticed&#59; an anchoring one&#44; by the root operator or a person holding administer&#44; also lists the unsigned records that count under required signatures and the removals it acknowledges&#46; Signed by an admitted device even under an optional charter&#59; unsigned&#44; it witnesses nothing&#46;

Subject type: null; subject hash required: false; introduced in record format: 3.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| previous | object&#91;&#93; | true | 3 | &#123;id&#44; hash&#125; of every checkpoint head the signer&#39;s copy held&#44; sorted by id&#59; empty only for the adoption checkpoint&#44; an estate&#39;s first&#46; After a git merge the next checkpoint names every head&#44; and what it witnesses is the union&#46; |
| inventory | string&#91;&#93; | true | 3 | Hashes of the objects listing the records this checkpoint first witnesses&#58; one line per record&#44; its path under records&#47;&#44; a space and its content hash&#44; sorted by id across the objects&#44; each object at most 8 MiB&#46; A checkpoint never lists itself&#59; the next one witnesses it&#46; |
| records | integer | true | 3 | How many records this checkpoint witnesses&#44; through its own inventory and those of the checkpoints it follows&#44; less any acknowledged removals&#46; |
| recordSetHash | hash | true | 3 | The record set hash of what it witnesses&#44; defined as for estate observations&#58; SHA&#45;256 of the canonical JSON array of &#123;hash&#44; id&#125; sorted by id&#46; |
| trigger | adoption&#124;interval&#124;upgrade&#124;release&#124;charter&#124;closing&#124;manual | true | 3 | Why it was written&#58; adoption for an estate&#39;s first checkpoint&#44; closing with closes&#44; otherwise the runtime&#39;s trigger or manual&#46; |
| closes | object | false | 3 | For a closing checkpoint&#44; written just before the act&#58; &#123;kind&#44; id&#125;&#44; kind device &#40;before its revocation&#41;&#44; key &#40;the device revision whose key a rotation replaces&#41;&#44; grant &#40;the authority revision being narrowed&#41; or&#44; from 0&#46;9&#46;4&#44; role &#40;the principal revision whose role a revision removes&#41;&#46; Signed by one who may perform the act&#59; from it on&#44; what that device or key signs&#44; what relies on that grant revision&#44; or what that person writes dated while that principal revision stood&#44; counts only when this checkpoint or one it follows witnesses it&#46; |
| anchored | object&#91;&#93; | false | 3 | &#123;id&#44; hash&#125; of the unsigned records that count under required signatures&#44; and of the signed records a closing refused&#44; only because this checkpoint lists them&#46; Only the root operator or a person holding administer anchors&#44; never an agent&#44; with a device whose own admission rests on signatures&#46; |
| removed | object&#91;&#93; | false | 3 | &#123;id&#44; hash&#44; reason&#125; of witnessed records that had to go&#44; such as a leaked secret&#58; an acknowledgement settles their absence&#46; The root operator or a person holding administer may acknowledge a witnessed removal&#46; From 0&#46;9&#46;5 an entry may include a commit for an unwitnessed deletion&#44; signed by the root operator with presence&#46; |

## `living-document`

Declares a living document&#58; its path and repository&#44; whether it is authored or generated&#44; the triggers that make it due and at which level &#40;remind&#44; warn or refuse&#41;&#44; its generated regions&#44; its checks and who may clear it&#46;

Subject type: null; subject hash required: false; introduced in record format: 2.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| path | path | false | 2 | The document&#39;s repository&#45;relative path&#59; required unless format 3 supplies pathPattern&#46; |
| pathPattern | string | false | 3 | For generated documents only&#58; a literal directory followed by &#123;month&#125;&#47;&#123;date&#125;&#45;&#123;slug&#125;&#45;&#123;id&#125;&#46;md&#46; Exclusive with path&#59; members come from exact source revisions&#46; |
| repository | ulid | false | 2 | The resource record of the repository that holds it&#59; absent for the estate&#39;s own repository&#46; |
| title | string | true | 2 | The document&#39;s title&#46; |
| kind | authored&#124;generated | true | 2 | authored by a person or an agent&#44; or generated from its inputs&#46; |
| generator | object | false | 2 | For a generated document&#44; required&#58; id &#40;such as vericairn&#46;mcp&#47;orientation&#41; and inputs &#40;string&#91;&#93;&#41;&#46; |
| source | string | true | 2 | How its content is read at a revision&#58; estate&#45;file&#44; or a pack&#39;s source such as vericairn&#46;software&#47;git&#45;file&#46; |
| triggers | object&#91;&#93; | true | 2 | Nonempty for authored and legacy declarations&#59; strict format&#45;3 whole generated declarations allow an empty list&#46; Each trigger has on&#44; level &#40;remind&#124;warn&#124;refuse&#41;&#44; and its declared inputs&#46; |
| regions | object&#91;&#93; | false | 2 | Generated regions&#58; id&#44; generator and optionally its inputs &#40;string&#91;&#93;&#41;&#59; marked &lt;&#33;&#45;&#45; vericairn&#58;generated &lt;id&gt; &#45;&#45;&gt; and &lt;&#33;&#45;&#45; vericairn&#58;end &lt;id&gt; &#45;&#45;&gt; in the document&#46; |
| clearedBy | any&#124;independent&#124;operator | false | 2 | Who may clear it&#58; any admitted principal &#40;the default&#41;&#44; independent &#40;not the one that revised or wrote its content&#41;&#44; or operator&#46; |
| checks | string&#91;&#93; | false | 2 | Checks run at each clearance&#58; names&#45;version&#44; matches&#45;generator&#44; links&#45;resolve&#44; or a pack&#39;s named namespace&#47;name&#46; |
| summary | string | true | 2 | Why it is living&#58; the facts it states&#46; |
| template | object | false | 3 | An exact template instance&#58; id&#44; version&#44; hash&#44; owner&#44; optional scope &#40;domain&#44; product&#44; project&#41;&#44; all effective options and overrides &#40;section&#44; action&#44; reason&#44; and heading&#44; definition or exact decision as applicable&#41;&#46; Templates grant nothing&#46; |
| templateUpgrade | object | false | 3 | An owner&#39;s explicit version choice&#58; offered &#40;id&#44; version&#44; hash&#41;&#44; outcome &#40;accepted&#124;declined&#41;&#44; reason&#46; Acceptance revises the pin&#59; decline preserves it&#46; |

## `migration`

An upgrade of the estate applied by &#39;vericairn estate upgrade&#39;&#58; the release pinned before and after&#44; the record format before and after&#44; the migrations applied and what they changed&#46; Forward&#45;only&#59; rollback is a reverted commit&#46;

Subject type: null; subject hash required: false; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| fromPin | string | true | 1 | The pin before&#58; &#39;source &lt;repository&gt;&#64;&lt;commit&gt;&#39; or &#39;release &lt;version&gt;&#39;&#46; |
| toPin | string | true | 1 | The pin after&#46; |
| fromFormat | integer | true | 1 | Record format before&#46; |
| toFormat | integer | true | 1 | Record format after&#46; |
| migrations | string&#91;&#93; | true | 1 | Names of the record&#45;format migrations applied&#59; may be empty&#46; |
| changes | string&#91;&#93; | true | 1 | What changed in the repository&#59; may be empty&#46; |
| release | ulid | false | 1 | The release record upgraded to&#44; when pinning a release&#46; |
| anchored | object&#91;&#93; | false | 2 | Every admission recorded without a signature when the estate moved to record format 2&#44; each &#123;id&#44; hash&#125;&#59; signed by the estate&#39;s root operator or a principal with the &#39;administer&#39; scope&#44; this list is what keeps them counting after the move&#46; |

## `observation`

Something reported or measured about an exact subject with an as&#45;of time&#58; a repository&#44; release or workflow run&#59; from record format 2&#44; a person&#39;s explicit observation of an estate&#59; from format 3&#44; package registry state with response evidence&#44; the operator&#39;s security triage of an advisory&#44; and from 0&#46;9&#46;4 a run&#39;s rule decision as the runtime evaluated it&#46; Facts&#44; never permission or health&#46;

Subject type: null; subject hash required: true; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| kind | repository&#124;release&#124;workflow&#45;run&#124;estate&#124;package&#124;vericairn&#45;release&#124;operator&#45;request&#124;security&#45;triage&#124;flow&#45;decision&#124;run&#45;reconciliation | true | 1 | What was observed&#59; estate requires record format 2&#44; a human author and an exact estate subject&#46; Run&#45;reconciliation requires format 3&#44; a person and an exact estate subject&#46; Its settlements fact pins each terminal agent&#45;run revision&#44; processesGone records the process liveness check&#44; and priorClosures pins previous reconciliation records&#46; |
| asOf | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | true | 1 | When the observation was made&#46; |
| summary | string | true | 1 | The observation in a sentence&#46; |
| facts | object | true | 1 | Flat facts&#58; strings&#44; numbers&#44; booleans or arrays of strings&#59; never machine paths&#46; An estate observation requires records &#40;count&#41;&#44; recordSetHash&#44; pinHash and statusHash&#46; An operator&#45;request observation requires outcome &#40;done&#41;&#44; destination&#44; location and evidenceHash&#44; and its signed exact request subject&#46; Format&#45;3 package facts pin provider&#44; product&#44; productHash&#44; package and version&#44; with either release and releaseHash or reserved &#40;the same version declared reserved in that exact product&#44; with no release pins&#41;&#46; The subject is the exact release&#44; reserved product declaration or original account&#45;holder intent&#46; A format&#45;3 security&#45;triage&#44; by the operator only&#44; pins the exact GitHub repository resource and carries exactly advisory &#40;GHSA identifier&#41;&#44; repository &#40;owner&#47;name&#41;&#44; contentHash &#40;the provider response&#39;s hash&#41;&#44; disposition &#40;security&#44; duplicate or no&#45;action&#41; and reason &#40;at most 500 characters&#44; required for no&#45;action&#41;&#59; never the advisory&#39;s text&#46; From 0&#46;9&#46;4 a format&#45;3 flow&#45;decision records a run&#39;s rule decision&#44; or the default its deadline takes&#44; as the runtime evaluated it&#58; its subject is the exact goal revision&#44; its author takes the run&#39;s steps&#44; and its facts are step&#44; paths &#40;the one path the rule takes&#41;&#44; rule &#40;the rule&#39;s number from 1&#44; default or deadline&#59; or none&#44; with no path&#44; recording under rule&#45;then&#45;role that no rule held&#44; so the role decides the round&#44; by who takes the run&#39;s steps or the principal holding the step&#39;s assignment&#41; and read &#40;each record the rule read as its type&#44; id and hash separated by spaces&#41;&#59; asOf is when the rule read the records&#44; the round&#39;s start&#44; and only the first for a round counts&#46; |
| limitations | string&#91;&#93; | true | 1 | What the observation does not establish&#59; may be empty&#46; |
| evidence | object&#91;&#93; | false | 3 | For package observations&#58; exact public registry url&#44; response&#45;body hash&#44; HTTP status&#44; byte count and content encoding for each response&#59; hashes cover bytes before gzip decoding&#46; |

## `operation`

An intended external effect with an original identity&#58; recorded as not&#45;started before any dispatch&#44; then dispatched&#44; observed&#45;success&#44; known&#45;failure&#44; canceled or uncertain&#44; each as a superseding revision&#46; One current operation per identity&#59; a retry after an uncertain or failed outcome names its reconciliation&#46; The transport response is not the effect&#46;

Subject type: null; subject hash required: false; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| promptUse | object | false | 3 | Exact prompt source&#44; key&#44; revision&#47;version&#44; hash&#44; definition&#44; placeholder values and rendered comment&#46; Authority is unchanged&#46; Kept in run and decision revisions&#46; |
| provider | string | true | 1 | The provider the operation goes through&#44; for example github&#45;releases&#46; |
| action | string | true | 1 | The declared operation&#44; for example dispatch&#45;release&#45;workflow&#46; |
| identity | string | true | 1 | The original identity the effect is reconciled under&#59; unique among current operations&#46; |
| intent | string | true | 1 | The intended effect&#44; in a sentence&#46; |
| target | object | true | 1 | Where the effect lands&#58; repository&#44; workflow&#44; ref&#44; version&#44; product&#59; for an agent run&#44; its assignment&#44; its principal&#44; its workspace &#40;a repository and branch&#44; never a machine path&#41;&#44; the goal it is charged to&#44; the worker contract&#44; the format&#45;3 worker&#39;s opaque installation id when known &#40;machine&#41; and&#44; for a run launched under it&#44; the sponsor&#39;s custody exception &#40;custodyException&#41;&#59; string values only&#46; Format&#45;3 package actions pin provider&#44; product&#44; productHash&#44; package and version&#44; with either release and releaseHash or reserved &#40;the same version declared reserved in that exact product&#44; with no release pins&#41;&#59; the subject pins that release or product declaration&#46; |
| status | not&#45;started&#124;dispatched&#124;observed&#45;success&#124;known&#45;failure&#124;canceled&#124;uncertain | true | 1 | not&#45;started&#44; dispatched&#44; observed&#45;success&#44; known&#45;failure&#44; canceled or uncertain&#46; |
| dispatchedAt | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | false | 1 | When the dispatch was made&#59; required once dispatched&#46; Account&#45;holder package actions never claim a dispatch and omit this field&#46; |
| observed | object | false | 1 | summary&#44; at&#44; optional url and reference&#58; what was observed&#59; required for observed&#45;success and known&#45;failure&#46; From 0&#46;9&#46;4&#44; for an agent run&#39;s observed success the worker&#39;s reference names the completed or partial result its agent recorded during the run&#44; which a standing agent&#39;s failure pause reads as its one sign of success&#46; |
| reconciliation | string | false | 1 | How an uncertain or failed outcome was settled before a retry&#59; required when a retry is dispatched&#46; |
| evidence | object&#91;&#93; | true | 1 | summary&#44; optional hash and location&#59; may be empty&#46; |
| checks | object&#91;&#93; | false | 3 | For repository changes&#58; name&#44; head&#44; status and optional conclusion for every reported check&#46; A merge admits only successful checks of its exact head&#46; |
| requiredChecks | string&#91;&#93; | false | 3 | The exact check names from the pinned product declaration&#59; none guessed&#46; |
| exposure | object | false | 3 | For an outward effect&#39;s intent&#58; its holds&#44; reads and sends with their sources&#44; verdict pass or stop&#44; and the refusal code when stopped&#46; |
| scan | object | false | 3 | For a push&#58; tool&#44; version&#44; range&#44; verdict and optional findingCount&#46; Only aggregate scan facts&#59; never matched text&#44; findings or process output&#46; |
| cap | object | false | 2 | For an agent&#45;run&#58; what the run may spend&#44; recorded before it starts and kept in every revision&#59; wallMinutes is required&#46; A run that names its goal starts only while the goal is active&#44; with the units its budget grants&#44; within what remains of them&#44; its concurrency and its attempts per step&#46; Units&#58; wallMinutes&#44; attemptsPerStep&#44; tokens and concurrency &#40;positive integers&#41; and currency &#40;&#123;amount in minor units&#44; unit&#58; three upper&#45;case letters&#125;&#41;&#59; an absent unit is not an unlimited one&#46; |
| usage | object | false | 2 | For an agent&#45;run once settled&#58; what it spent as the harness reported it&#44; and the units its cap states that were not reported &#40;unreported&#41;&#44; which are charged at the cap&#46; |
| commits | object | false | 3 | For a settled agent run with verified commit observations&#58; the workspace&#39;s exact base and final audited head&#46; Absence establishes no reviewed commit coverage&#46; |
| scope | object | false | 2 | Worker scope audit at settlement&#58; changed count&#44; outsideCount&#44; repository&#45;relative outside paths &#40;at most 1000&#41;&#44; and optional problem when incomplete&#46; Outside changes need attention&#44; never acceptance&#46; |
| liveness | object | false | 2 | Worker&#45;observed event&#45;stream liveness&#58; stallSeconds&#44; lastEventAt&#44; and optional attentionAt&#44; attention &#40;ask id&#41;&#44; stoppedAt&#46; Attention at one silence limit&#59; stop at two&#46; |
| signals | object&#91;&#93; | false | 2 | Worker event&#45;stream and settlement observations&#58; code&#44; severity &#40;warning&#124;critical&#41;&#44; at&#44; summary&#44; optional fingerprint&#44; count and attention &#40;ask id&#41;&#46; Raw invocation inputs never enter a record&#46; |
| execution | object | false | 2 | Immutable admitted model&#44; effort&#44; provenance&#44; disabled Adapter&#44; environment inventory and context allocation&#44; recorded before dispatch&#46; From format 3&#44; contextSelections holds each dispatch&#45;time search of the run&#39;s package as a vericairn&#46;search&#45;selection&#47;1 object&#58; at most five&#44; of at most 50 candidates&#44; each omitting candidates every record reader cannot read&#46; From 0&#46;9&#46;4 &#40;CODE&#45;82&#44; format 3&#41;&#44; reach records what the run could reach outside its workspace&#44; measured before it started&#58; outsideFile &#40;readable&#44; blocked or unknown&#41; and testHost &#40;reachable&#44; blocked or unknown&#41;&#44; read by a probe in the harness&#39;s place&#44; and secretPaths&#44; secretKinds and secretPathsComplete&#44; the count and kinds of the secret&#45;bearing paths its operating&#45;system user can read&#44; whose paths stay in the run&#39;s custody on the machine that ran it&#46; From 0&#46;9&#46;4 &#40;RUN&#45;04&#44; format 3&#41;&#44; retrieval&#58; public says the run&#39;s web tools retrieve public sources&#44; which only the brief of the assignment revision it runs permits&#59; only then may a component name the public&#45;web route&#46; From 0&#46;9&#46;5 &#40;RUN&#45;06&#44; format 3&#41;&#44; exposure records the admission facts and sources&#44; listed device identities&#44; checkout head&#44; reviewed hand&#45;offs and verdict&#46; |
| executionObserved | object | false | 2 | Harness reports at settlement&#44; with discrepancies and facts still unknown&#59; never inferred from the request&#46; |
| sourcesObserved | object | false | 3 | From 0&#46;9&#46;4 &#40;RUN&#45;04&#41;&#44; for a settled agent run whose execution admitted retrieval&#58; each web tool result the worker retained as an untrusted original&#44; as the harness reported it to the agent&#58; sources &#40;at most 100&#44; each its tool&#44; its address &#40;http or https&#44; no user information&#41; or query or withheld&#44; at&#44; retained&#44; and the content&#39;s hash and bytes when received&#41;&#44; count &#40;every source observed&#41;&#44; complete &#40;false when the run&#39;s source log was missing&#44; unreadable or overflowed&#41; and digest &#40;of every source entry&#44; in order&#41;&#46; The text stays in the run&#39;s custody on the machine that ran it&#44; never in a record&#46; Recorded at settlement only&#46; |
| writtenObserved | object | false | 3 | For a settled agent run&#58; records the run&#39;s bound MCP server logged&#44; as a total count and at most 1&#44;000 exact record references&#44; with complete false if the log was incomplete&#46; |
| searchesObserved | object | false | 3 | For a settled agent&#45;run&#58; the searches its agent made through the run&#39;s MCP server&#44; as that server logged them &#40;not tamper&#45;evident under a harness that does not sandbox the agent&#41;&#58; selections &#40;at most 100 vericairn&#46;search&#45;selection&#47;1 objects&#44; each omitting candidates and naming segments every record reader cannot read only as one Restricted entry&#41;&#44; complete &#40;whether every logged search is kept&#59; false when the log is missing or unreadable&#41; and digest &#40;of every observed selection&#39;s hash&#44; in order&#41;&#46; Recorded at settlement only&#59; a run whose log is empty records none&#46; |
| provenance | object | false | 3 | What produced it&#44; where a flow item&#39;s provenance requires it and the record&#39;s other fields do not show it&#58; inputs&#44; each &#123;name&#63;&#44; type&#44; id&#44; hash&#125; of an exact record&#59; provider&#59; tool&#59; and settings&#44; string values by name&#46; A reader lacking the field shows the record and leaves an item requiring it unsatisfied&#46; |
| stop | object | false | 2 | For an agent&#45;run that was stopped&#58; requestedAt and requestedBy &#40;a principal&#44; or worker for a cap the run reached&#41;&#44; optional reason&#44; then each fact once observed&#58; transmittedAt with transmission&#44; acknowledgedAt with acknowledgment&#44; escalatedAt with escalation&#44; and containedAt&#44; only in a settled revision&#46; A stop not observed stays requested&#46; |

## `operator-request`

An action requested of an operator&#58; why&#44; recommendation&#44; exact content by hash&#44; destination and the work or release it serves&#46; A changed draft supersedes the request&#59; a signed close or observation preserves its outcome&#46; A request for a stopped outward effect pins its exact operation intent&#46;

Subject type: null; subject hash required: true; introduced in record format: 3.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| to | ulid | true | 3 | The operator asked&#46; |
| askedBy | ulid | true | 3 | Who asked&#58; the author&#44; or the original ask&#39;s author when carried over&#46; |
| action | string | true | 3 | The action requested&#46; |
| why | string | true | 3 | Why the action is needed&#46; |
| recommendation | string | true | 3 | The recommendation&#44; presented first&#46; |
| consequence | string | true | 3 | What waits while the request stays open&#46; |
| kind | action&#124;publication | true | 3 | A publication request is its recorded intent before the external effect&#59; it dispatches nothing&#46; |
| destination | string | true | 3 | The intended destination&#44; without machine paths&#46; |
| content | object&#91;&#93; | true | 3 | At least one exact item&#58; kind &#40;text&#124;command&#124;file&#41;&#44; hash&#44; text for text&#47;command or name for a file&#46; Text hashes cover UTF&#45;8 bytes&#46; |
| sourceAsk | ulid | false | 3 | The exact original ask carried over&#59; the ask remains readable and is not answered by this request&#46; |
| sourceAskHash | hash | false | 3 | The exact carried ask&#39;s hash&#59; required with sourceAsk&#46; |
| flowStep | object | false | 3 | The reserved step of a run the request waits on&#58; goal &#40;the run&#39;s first revision&#41;&#44; key and&#44; for a step that runs over a list&#44; instance&#46; Its subject is the run&#39;s work order and its content one command item&#59; it is delivered only while the step waits on the operator with that exact command&#44; and it grants nothing&#46; |
| optional | boolean | false | 3 | From 0&#46;9&#46;4&#44; true marks the request optional&#58; a possible todo the operator may never do&#44; shown in its own section with its guide&#44; recommendation and commands&#46; It never holds a release&#39;s closing or a goal&#39;s evaluation&#44; and closes&#44; done or dismissed&#44; whenever the operator chooses&#44; on their word&#46; Its requester may create it optional&#59; a required request becomes optional only by a revision of the operator it is put to&#44; a person&#44; changing nothing else&#46; A run&#39;s reserved step is never optional here&#58; its step says whether it is required&#46; |
| raisedBy | object | false | 3 | From 0&#46;9&#46;4&#44; a standing agent&#39;s words outside the estate&#58; goal &#40;its goal&#39;s first revision&#41;&#44; occurrence&#44; assignment and&#44; for an agent&#44; run&#44; as a possibility&#39;s&#46; A publication request pinning the agent&#39;s work order&#44; put to an operator other than its author&#44; its exact text labeled the agent&#39;s draft&#44; which the operator approves&#59; it dispatches nothing&#46; Every revision keeps raisedBy as the first revision names it and stays a publication request&#44; and only an operator who is a person closes it&#44; directly&#58; anyone else&#39;s close closes nothing&#46; |

## `operator-request-close`

A signed close of an exact request as done or dismissed&#46; An agent preserves and cites the addressed operator&#39;s own words&#46; Closure grants no acceptance or publication authority&#46;

Subject type: operator&#45;request; subject hash required: true; introduced in record format: 3.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| outcome | done&#124;dismissed | true | 3 | The operator&#39;s disposition&#46; |
| reason | string | false | 3 | Required when dismissed&#46; |
| link | string | false | 3 | Optional evidence or observed destination&#59; required for a completed publication&#46; |
| evidence | object&#91;&#93; | false | 3 | Evidence with summary and optional hash and location&#46; |
| operatorWords | object | false | 3 | Required for an agent&#58; by &#40;the operator&#41;&#44; statement &#40;verbatim&#41;&#44; source &#40;citation&#41; and at &#40;when said&#41;&#46; The agent remains the record&#39;s author&#46; From 0&#46;9&#46;4 a standing agent&#39;s publication request is closed by an operator who is a person directly&#44; never by an agent citing words&#46; |
| renderedHash | hash | false | 3 | Hash of the runtime&#39;s canonical rendering of the exact request&#44; its material and its disposition&#46; |

## `policy-exception`

An attributable grant for exact finite targets of one policy rule&#44; with exclusive expiry and signed revocation&#59; it neither accepts work nor discharges debt&#46;

Subject type: estate&#45;policy; subject hash required: true; introduced in record format: 3.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| rule | slug | true | 3 | The rule in the exact subject policy&#46; |
| targets | object&#91;&#93; | true | 3 | Nonempty finite record&#44; publication&#44; file or occurrence targets&#59; optional exact release submission&#46; |
| reason | string | true | 3 | Why this grant is needed&#46; |
| expiresAt | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | true | 3 | Exclusive expiry&#44; bounded from the initial grant time&#46; |
| basis | object | true | 3 | Exact decision and&#44; for a delegate&#44; authority reference&#46; |
| state | granted&#124;revoked | true | 3 | A revocation is an immediate signed successor&#59; renewal is a new identity&#46; |

## `possibility`

An idea captured with its disposition&#44; explicitly not an approval&#58; what it is&#44; where it came from&#44; and whether it is open&#44; parked&#44; adopted &#40;with the work order&#44; decision or goal it became&#41; or declined&#44; and why&#46;

Subject type: null; subject hash required: false; introduced in record format: 2.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| title | string | true | 2 | Short title&#46; |
| idea | string | true | 2 | The idea&#44; as it was raised&#46; |
| origin | string | true | 2 | Who raised it and where&#44; without machine paths&#46; |
| disposition | open&#124;parked&#124;adopted&#124;declined | true | 2 | What has become of it&#59; a revision records a new disposition&#46; |
| reason | string | false | 2 | Why it was parked&#44; adopted or declined&#59; required unless it is open&#46; |
| adoptedAs | reference | false | 2 | The work order&#44; decision or goal it became&#58; &#123;type&#44; id&#44; hash&#63;&#125;&#59; required when adopted&#46; |
| raisedBy | object | false | 3 | From 0&#46;9&#46;4&#44; a standing agent&#39;s output&#58; goal &#40;the standing agent&#39;s goal&#44; its first revision&#41;&#44; occurrence &#40;the occurrence key&#41;&#44; assignment &#40;the assignment carrying it&#44; whose contributor records it&#41; and&#44; for an agent&#44; run &#40;the agent run it records it in&#44; in flight&#41;&#46; Raised open&#44; with a fingerprint and a source&#59; within the occurrence&#39;s caps&#59; no second open one of the agent with the same fingerprint&#59; disposed of only by another principal&#44; never by an agent tied to the standing agent&#39;s goal &#40;named by an assignment of its work or by a revision of its role&#41;&#44; whose disposition&#44; like its author&#39;s&#44; disposes of nothing whatever its date&#59; every revision keeps it and the fingerprint as the first revision names them&#46; |
| fingerprint | string | false | 3 | From 0&#46;9&#46;4&#44; what makes two possibilities the same&#44; by the flow&#39;s rule&#58; lower&#45;case letters&#44; digits and &#46; &#58; &#47; &#95; &#45;&#44; up to 200 characters&#46; |
| sources | object&#91;&#93; | false | 3 | From 0&#46;9&#46;4&#44; where it was found or how it reproduces&#58; each an address with optional retrievedAt&#44; content hash and the extents relied on&#46; |
| evidence | object&#91;&#93; | false | 3 | From 0&#46;9&#46;4&#44; evidence for and against&#44; with no scores&#58; each a stance &#40;for&#124;against&#41;&#44; a statement and optionally the sources it rests on&#44; by index&#46; |
| reviewTriggers | object&#91;&#93; | false | 3 | From 0&#46;9&#46;4&#44; what calls for it to be read again&#58; each a time &#40;at&#41; or a condition&#46; |
| links | object&#91;&#93; | false | 3 | From 0&#46;9&#46;4&#44; other possibilities it relates to&#58; each a relation &#40;duplicate&#45;of&#124;supersedes&#41;&#44; a possibility id and its exact hash&#46; |
| draft | object | false | 3 | From 0&#46;9&#46;4&#44; proposed work as a draft work order &#40;key&#63;&#44; title&#44; intent&#44; scope&#44; deliverables&#44; exitQuestion&#41;&#44; adopted by work new &#45;&#45;from&#45;possibility by a principal other than its author&#46; |
| disclosure | held | false | 3 | From 0&#46;9&#46;4&#44; a held finding&#58; no agent disposes of it&#44; a person does&#59; only an operator who is a person adopts it or ends its hold&#44; by a revision without it&#59; adopted by work new &#45;&#45;from&#45;possibility&#44; its work order is held from disclosure too&#46; |
| extras | string&#91;&#93; | false | 3 | From 0&#46;9&#46;4&#44; a standing occurrence&#39;s summary possibility&#58; the further ideas past its cap&#44; one line each&#59; one per occurrence&#46; |
| raisesAgain | ulid | false | 3 | From 0&#46;9&#46;4&#44; the declined possibility of the same standing agent and fingerprint that this one raises again&#44; with new evidence&#46; |
| renderedHash | hash | false | 3 | Hash of the runtime&#39;s canonical rendering of what a person approves in the adopting revision&#59; only an adopted revision carries it&#46; |

## `principal`

A human&#44; agent or service that authors records&#46; Only the root operator may author its own principal record&#46;

Subject type: null; subject hash required: false; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| kind | human&#124;agent&#124;service | true | 1 | What the principal is&#46; |
| name | string | true | 1 | Display name&#46; |
| roles | string&#91;&#93; | true | 1 | operator&#44; builder&#44; reviewer&#44; contributor&#44; service&#46; |
| agent | object | false | 1 | For agents&#58; vendor&#44; product and optional notes&#46; Routing matches product to a launcher&#39;s harness name or id&#44; ignoring case&#58; Codex or codex for the codex launcher&#44; Claude Code or claude&#45;code for claude&#45;code&#46; Never a model name as proof of anything&#46; |
| notes | string | false | 1 | Free text&#46; |

## `product`

A product the estate owns&#58; name&#44; summary&#44; editions and surfaces&#44; and optionally how its releases are made &#40;the destination and the artifacts a complete release carries&#41;&#46; Details live in design documents&#46;

Subject type: null; subject hash required: false; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| name | string | true | 1 | Product name&#46; |
| slug | slug | true | 1 | Identifier&#46; |
| summary | string | true | 1 | The product in a sentence&#46; |
| editions | object&#91;&#93; | true | 1 | name&#44; slug&#44; summary&#44; optional license &#40;SPDX expression&#41;&#46; |
| surfaces | object&#91;&#93; | true | 1 | name&#44; slug&#44; summary&#58; runtime&#44; Workbench&#44; Remote&#44; CLI&#44; SDK&#44; websites&#46; |
| changes | object | false | 3 | Checked repository changes&#58; provider&#44; repository resource id&#44; target branch and requiredChecks &#40;exact host check names&#44; including each required platform&#41;&#46; An empty or absent declaration authorizes no merge&#46; |
| packages | object | false | 3 | Registry observations&#58; provider &#40;nuget&#45;org&#41;&#44; ids &#40;one to sixteen distinct NuGet package ids&#41;&#44; and optional reserved &#40;one to eight distinct NuGet placeholder versions&#44; none recorded as a release of this product&#41;&#46; Reserved versions pin this declaration without a release&#46; Account holders perform registry changes&#46; |
| release | object | false | 1 | How the product&#39;s releases are made&#58; destination &#40;provider id and its settings&#44; string values&#41;&#44; checksums &#40;the asset that lists the others&#39; hashes&#41; and artifacts &#40;name with &#123;version&#125; and optionally &#123;platform&#125;&#44; role distributable&#124;sbom&#124;notices&#124;documentation&#124;other&#44; platforms&#41;&#46; Read by release 0&#46;4&#46;2&#44; the first published release to read it&#44; and later &#40;0&#46;4&#46;0&#44; which introduced it&#44; was withdrawn&#41;&#46; |
| lines | object&#91;&#93; | false | 3 | Named release lines&#58; name&#44; channel and&#44; only for lts&#44; required RFC 3339 endOfSupport&#46; |
| cadence | object | false | 3 | Recurring&#45;duty reference&#58; policy &#40;exact type&#44; id&#44; hash of an estate&#45;policy&#41; and rule key&#46; Declares no automatic release&#46; |
| securityReports | object | false | 3 | Security reports read before every release&#58; provider &#40;a provider id&#59; github&#45;security&#45;advisories reads through the operator&#39;s own gh login&#41; and repositories &#40;one to eight distinct repository resource ids located on GitHub&#41;&#46; While any product declares it&#44; every release of the estate waits until each declared repository&#39;s advisories&#44; drafts and private reports included&#44; are read completely and each report in triage or draft state&#44; or an unknown state&#44; is triaged by the operator at its current revision&#59; a published&#44; closed or withdrawn advisory holds nothing&#46; Declared&#44; changed or removed only by the operator&#46; |

## `prompt-preference`

A signed personal favorite or hiding choice&#44; or an operator&#39;s estate&#45;wide disable&#44; with reversible changes and no effect on past uses&#46;

Subject type: null; subject hash required: false; introduced in record format: 3.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| prompt | string | true | 3 | Stable source&#58;key identity&#44; independent of the selected revision&#46; |
| scope | person&#124;estate | true | 3 | Personal choices or an estate&#45;wide operator choice&#46; |
| person | ulid | false | 3 | Required for personal choices&#59; the author whose choices these are&#46; |
| hidden | boolean | false | 3 | Required for personal choices&#46; Hides from that person&#39;s offers&#46; |
| favorite | boolean | false | 3 | Required for personal choices&#46; Orders offers within their category&#46; |
| disabled | boolean | false | 3 | Required only at estate scope&#46; Disables new uses without deleting history&#46; |

## `qualification`

A platform profile&#39;s qualification for a release&#44; derived from its observations and never asserted beside them&#58; qualified&#44; measured in part&#44; not qualified&#44; or a non&#45;claim&#44; with the verifications&#44; reviews and observations it rests on and what they do not establish&#46;

Subject type: release; subject hash required: false; introduced in record format: 2.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| profile | string | true | 2 | The platform profile&#44; as design&#47;platforms&#46;md names it&#44; for example linux&#45;x64 or Workbench on macOS&#46; |
| outcome | qualified&#124;measured&#45;in&#45;part&#124;not&#45;qualified&#124;non&#45;claim | true | 2 | What the evidence establishes&#59; qualified needs evidence&#44; a non&#45;claim needs none&#46; |
| evidence | reference&#91;&#93; | true | 2 | The verifications&#44; reviews and observations it rests on&#58; &#123;type&#44; id&#44; hash&#63;&#125;&#46; |
| summary | string | true | 2 | What was observed&#44; in a sentence or two&#46; |
| limitations | string&#91;&#93; | true | 2 | What the evidence does not establish&#59; may be empty&#46; |

## `reconciliation`

Settles divergent revisions of one record by keeping one successor and withdrawing the others&#46; Communication scopes also permit their owner to settle independent first profiles at that exact scope&#46; Nothing is deleted&#46;

Subject type: null; subject hash required: false; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| kept | ulid | true | 1 | The successor of the subject that remains current&#44; or the chosen first communication profile at that scope&#46; |
| withdrawn | ulid&#91;&#93; | true | 1 | The other successors of the subject &#40;or first communication profiles at the same scope&#41;&#44; withdrawn in favor of the kept one&#46; |
| note | string | true | 1 | Why this one is kept and what&#44; if anything&#44; from the others must be carried into a later revision&#46; |
| policyAuthority | reference | false | 3 | Exact bounded grant used to reconcile policy or exception history&#59; no generic engineering grant substitutes&#46; |

## `release`

An identified release of a product&#58; version&#44; exact commit&#44; artifacts by hash and platform&#44; software bill of materials&#44; notices&#44; evidence&#44; record&#45;format compatibility&#44; signing state&#44; limitations and status&#46; A candidate precedes publication&#59; a published revision supersedes it after the operator&#39;s acceptance and the observed publication&#46;

Subject type: product; subject hash required: false; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| version | semver | true | 1 | Product version&#46; |
| repository | owner&#47;name | true | 1 | Source repository&#46; |
| commit | hex | true | 1 | The exact commit built &#40;40 hex digits&#41;&#46; |
| status | candidate&#124;published&#124;withdrawn | true | 1 | candidate&#44; published &#40;needs the operator&#39;s acceptance of the candidate&#41; or withdrawn&#46; |
| artifacts | object&#91;&#93; | true | 1 | name&#44; hash&#44; bytes&#44; platform&#59; the distributable files&#46; May be empty only for a candidate&#46; |
| recordFormat | object | true | 1 | reads &#40;integer&#91;&#93;&#41; and writes &#40;integer&#41;&#58; which record formats this release handles&#46; |
| sbom | hash | false | 1 | Hash of the software bill of materials artifact&#46; |
| notices | hash | false | 1 | Hash of the third&#45;party notices artifact&#46; |
| evidence | object&#91;&#93; | true | 1 | summary&#44; optional hash and location&#58; test runs&#44; qualification&#44; cold starts&#46; |
| qualified | string&#91;&#93; | true | 1 | Platforms whose qualification is recorded for this release&#59; may be empty&#46; |
| signing | string | true | 1 | For example &#39;unsigned developer build&#39; until signing material exists&#46; |
| limitations | string&#91;&#93; | true | 1 | Known limitations&#59; may be empty&#46; |
| publishedAt | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | false | 1 | When the publication was observed &#40;published only&#41;&#46; |
| url | string | false | 1 | Where the published release is observed &#40;published only&#41;&#46; |
| line | string | false | 3 | Release line&#58; 1 to 40 lower&#45;case letters&#44; digits&#44; dots or hyphens&#44; beginning with a letter or digit&#59; defaults to current&#46; |
| channel | stable&#124;lts&#124;prerelease&#124;nightly | false | 3 | Publication channel&#59; defaults to stable&#46; A stable or lts line may carry prereleases of its next version&#46; |
| endOfSupport | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | false | 3 | RFC 3339 end of support&#59; required only for lts&#44; no earlier than publishedAt&#46; |
| backportOf | object | false | 3 | Exact &#123;id&#44; hash&#125; of a current published release of this product in another line&#46; |

## `resource`

A repository&#44; service&#44; storage location or account that the estate uses&#44; with its role and visibility&#46;

Subject type: null; subject hash required: false; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| kind | repository&#124;service&#124;storage&#124;account | true | 1 | What the resource is&#46; |
| name | string | true | 1 | Display name&#46; |
| role | string | true | 1 | What the estate uses it for&#46; |
| location | object | true | 1 | github&#58; owner&#47;name&#44; url&#44; and&#47;or rootCommit &#40;the first commit of a repository with no remote&#41;&#59; never a machine path&#46; |
| visibility | public&#124;private&#124;n&#47;a | true | 1 | Who can see it&#46; |
| notes | string | false | 1 | Free text&#46; |

## `result`

What an attempt submits&#58; outcome&#44; summary&#44; outputs by hash&#44; evidence&#44; checks performed or not&#44; limitations&#44; unresolved external effects and the next permitted step&#46; A claim to inspect&#59; acceptance is a separate record pinned to this exact result&#46;

Subject type: attempt; subject hash required: true; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| outcome | completed&#124;partial&#124;blocked&#124;abandoned | true | 1 | completed when the brief&#39;s outcome was produced&#59; partial when usable work exists but the outcome was not reached&#59; blocked or abandoned otherwise&#46; |
| summary | string | true | 1 | What was done and what changed&#46; |
| outputs | object&#91;&#93; | true | 1 | name&#44; hash &#40;sha256 of the bytes&#41;&#44; optional bytes&#44; mediaType and location &#40;repository&#45;relative&#59; verified when the file is present&#41;&#59; may be empty&#46; From format 3 an optional section contains id and document &#40;an exact living&#45;document reference&#41;&#59; hash and bytes then identify that section&#39;s payload&#46; |
| evidence | object&#91;&#93; | true | 1 | summary&#44; optional hash and location&#59; may be empty&#46; |
| checks | object&#91;&#93; | true | 1 | name&#44; outcome &#40;passed&#124;failed&#124;skipped&#124;not&#45;performed&#41;&#44; summary&#59; may be empty&#46; |
| limitations | string&#91;&#93; | true | 1 | What the result does not establish&#59; may be empty&#46; |
| unresolvedEffects | string&#91;&#93; | true | 1 | External effects whose outcome is not known and must be reconciled before any retry&#59; may be empty&#46; |
| nextStep | string | true | 1 | The next permitted step for whoever continues&#44; or &#39;none&#39;&#46; |
| provenance | object | false | 3 | What produced it&#44; where a flow item&#39;s provenance requires it and the record&#39;s other fields do not show it&#58; inputs&#44; each &#123;name&#63;&#44; type&#44; id&#44; hash&#125; of an exact record&#59; provider&#59; tool&#59; and settings&#44; string values by name&#46; A reader lacking the field shows the record and leaves an item requiring it unsatisfied&#46; |
| progressClaim | object | false | 3 | The last agent claim retained as context&#58; phase&#44; note&#44; at&#44; optional typed progress and statusText&#46; Never evidence of completion or acceptance&#46; |
| duties | object&#91;&#93; | false | 3 | Exact originating policy&#44; rule&#44; tagged occurrence&#44; examined subject&#44; scope&#44; coverage and supporting proof bindings&#46; This is a signed claim&#44; not acceptance&#46; |
| change | object | false | 3 | From 0&#46;9&#46;4&#44; the change the result names&#58; repository &#40;the identity of the estate or of a repository resource&#41;&#44; base and head &#40;40&#45;hex commits&#41; and target &#40;the branch it integrates into&#41;&#46; The runtime derives its changed paths from the registered clone&#44; without rename detection&#59; a missing commit makes them unavailable&#44; never empty&#46; Its assignment is released once the change is integrated&#46; A reader lacking the field refuses the result&#46; |
| decision | object | false | 3 | From 0&#46;9&#46;4&#44; the decision of a run&#39;s decision step&#44; recorded by the principal holding its assignment&#58; paths &#40;the path or paths of the step&#39;s transition it takes&#41;&#44; reasons&#44; and evidence&#44; each &#123;type&#44; id&#44; hash&#125; of an exact record&#46; Only a completed result of an assignment of a decision step whose role decides its transition carries it&#59; a decision the flow requires of a person&#44; or one never delegated&#44; is a person&#39;s&#46; Distinct from the estate&#39;s decision records&#44; and it performs nothing reserved&#46; A reader lacking the field shows the record and reads the step undecided&#46; |

## `retirement`

Registers a temporary artifact &#40;path&#41; with the condition for its removal&#59; once retiredAt is set the path must be gone&#46;

Subject type: null; subject hash required: false; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| path | path | true | 1 | Repository&#45;relative path of the temporary artifact&#46; |
| reason | string | true | 1 | Why it exists&#46; |
| condition | string | true | 1 | When it must be removed&#46; |
| retiredAt | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | false | 1 | Set by the superseding record once the artifact is removed&#46; |

## `review`

A review of an exact subject revision&#46; Independence is checked against who authored the subject&#58; self&#44; independent&#45;agent&#44; operator&#44; or independent&#45;person for repository instruction files without a commit range&#46; A review of a goal is its evaluation&#58; a verdict on each completion condition with the records it read&#44; by a principal who authored none of the goal&#39;s steps&#46; A review of a result with duties is signed duty evidence&#58; it needs the expected current result hash and an admitted device whose key the runtime holds&#59; a review of any other result needs neither&#44; read list or not&#46;

Subject type: null; subject hash required: true; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| independence | self&#124;independent&#45;agent&#124;operator&#124;independent&#45;person | true | 1 | self when the reviewer authored the subject&#59; independent&#45;agent for a different agent principal&#59; operator for an operator&#59; independent&#45;person for a person who is neither an operator nor the resource author&#44; on an instruction&#45;file review without a commit range&#46; |
| outcome | pass&#124;findings&#124;fail | true | 1 | The verdict&#46; |
| summary | string | true | 1 | What was reviewed and how&#46; |
| findings | object&#91;&#93; | true | 1 | severity &#40;error&#124;warning&#124;info&#41;&#44; summary&#44; optional location&#59; may be empty&#46; |
| conditions | object&#91;&#93; | false | 2 | For a review of a goal&#44; its evaluation&#44; and only then&#58; one entry per completion condition in the goal&#39;s order&#44; each a verdict &#40;met&#124;not&#45;yet&#124;impossible&#41;&#44; the reason and the records it read &#40;&#123;type&#44; id&#44; hash&#125;&#41;&#59; the outcome is pass when every verdict is met&#44; fail when one is impossible&#44; and findings otherwise&#46; |
| repositoryConfiguration | object | false | 3 | A human operator&#39;s signed review of the exact Git configuration of a repository resource&#44; with the SHA&#45;256 config and optional worktreeConfig hashes&#46; |
| read | reference&#91;&#93; | false | 3 | Unique exact evidence references for a result review&#46; Optional&#44; and never what makes a review duty evidence&#58; a review of a result with duties is duty evidence with or without read&#44; authored with the expected current result hash and an admitted&#45;device signature&#59; a review of a result without duties needs neither&#46; |
| range | object | false | 3 | For a person&#39;s review of a repository resource&#58; base and head commits&#46; The repository&#39;s one baseline omits base and supplies its root and remote &#40;remote absent for a local repository&#41;&#46; |
| files | object&#91;&#93; | false | 3 | A person&#39;s review of a repository resource&#39;s instruction files&#44; each with path&#44; hash of its exact bytes and commit&#46; An instruction&#45;file review needs a presence&#45;backed signature and a clean origin to count&#46; Only reviews without a commit range may use independent&#45;person&#46; |
| renderedHash | hash | false | 3 | Hash of the runtime&#39;s canonical rendering of the exact review and material it judges&#46; |

## `roster`

Who fills each role of the estate&#39;s work&#44; in order of preference&#58; planner&#44; builder&#44; reviewer&#44; evaluator&#44; release manager&#44; publisher and decider&#44; or a role the estate names&#46; Agents where available&#44; people where needed&#59; a role with no available principal becomes an ask&#44; never a silent fallback&#46;

Subject type: null; subject hash required: false; introduced in record format: 2.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| execution | object | false | 2 | Explicit execution choices and cumulative restrictions&#59; launcher&#44; roster&#44; goal&#44; assignment&#44; then run precedence&#46; Role restrictions remain binding&#46; |
| roles | object&#91;&#93; | true | 2 | Each role &#40;a lower&#45;case name such as builder or decider&#41;&#44; its principals &#40;ulid&#91;&#93;&#41; in order of preference&#44; and an optional note&#59; the decider role is held by operators&#46; From format 3 a roster entry may carry an optional progressRequest &#40;types&#44; statusText&#44; cadence&#41;&#44; replacing the estate default&#46; |
| limits | object | false | 2 | stallSeconds &#40;event&#45;stream silence limit&#44; 1–86400 seconds&#41; and watch &#40;bounded rate and loop thresholds&#41;&#44; inherited by goals using this roster&#46; Goal fields override these&#59; omitted fields keep the launcher defaults&#46; From 0&#46;9&#46;4&#44; additive in format 3&#44; watch&#46;reassignAfterSeconds &#40;60–86400&#44; 600 by default&#41; is how long a lapsed session holding a step stays lapsed before the runtime asks about reassignment&#59; a reader before 0&#46;9&#46;4 refuses it as an unknown key&#46; |

## `run-stop-request`

A request to cancel or contain a run&#44; pinning the exact run operation reviewed&#46; The runtime&#39;s request and the worker&#39;s subsequent observations are separate facts&#46;

Subject type: operation; subject hash required: true; introduced in record format: 3.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| run | ULID | true | 1 | The run&#39;s original operation id&#46; |
| operation | cancel&#124;contain | true | 1 | Cancel with the runtime&#39;s normal grace&#44; or contain with no additional grace&#46; |
| requestId | string | true | 1 | The original request identity from the reviewing device&#46; |
| reason | string | true | 1 | The request&#39;s reason as it will appear in the run&#39;s stop observations&#46; |
| expectedStopReason | string | false | 1 | The exact prior stop to tighten&#44; for containment only&#46; |

## `saved-prompt`

A categorized prompt with described placeholders and suited roles&#44; revised by supersession and retired without deleting its history&#46; Its text grants no authority&#46;

Subject type: null; subject hash required: false; introduced in record format: 3.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| key | string | true | 3 | Stable lower&#45;case prompt key&#46; |
| title | string | true | 3 | Short title&#46; |
| description | string | true | 3 | When and why to use the prompt&#46; |
| text | string | true | 3 | Comment text with optional &#123;name&#125; placeholders&#59; never authority&#46; |
| category | string | true | 3 | One category&#44; with slash&#45;separated nested segments&#46; |
| placeholders | object&#91;&#93; | true | 3 | Each placeholder&#39;s name and description&#59; every named value is required&#46; |
| tags | string&#91;&#93; | true | 3 | Free discovery tags&#46; |
| roles | string&#91;&#93; | true | 3 | Suited principal roles&#59; an empty list suits every role&#46; |
| state | active&#124;retired | true | 3 | Retirement removes the prompt from offers and keeps every earlier revision&#46; |
| origin | object | false | 3 | Copied built&#45;in identity&#58; source&#44; key&#44; version and exact definition hash&#46; |

## `template-defaults`

Option defaults for an exact template version at estate&#44; domain&#44; product or project scope&#46; Narrower scopes win when an instance is created&#59; existing instances keep their recorded choices&#46;

Subject type: null; subject hash required: false; introduced in record format: 3.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| template | object | true | 3 | The exact content pin&#58; id &#40;namespace&#47;name&#41;&#44; version &#40;semantic version&#41; and hash &#40;canonical SHA&#45;256&#41;&#46; |
| scope | object | true | 3 | kind &#40;estate&#124;domain&#124;product&#124;project&#41;&#44; and target for every kind except estate&#46; One current declaration per template version and scope&#46; |
| options | object | true | 3 | Allowed option choices&#58; template option ids&#44; or section&#45;id&#46;option&#45;id and field&#45;id&#46;option&#45;id&#44; mapped to string values&#46; Unspecified values inherit wider defaults&#46; |
| reason | string | true | 3 | Why this adoption scope uses these defaults&#46; Recording them assigns no role and grants no authority&#46; |

## `verification`

A check of an exact subject &#40;a repository resource&#44; a result or a release&#41; at an exact commit&#58; the method&#44; the command&#44; the environment&#44; who performed it&#44; the observed result&#44; evidence and limitations&#46; Evidence&#44; never permission&#59; historical once the subject changes&#46;

Subject type: null; subject hash required: true; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| method | string | true | 1 | How the check was performed&#58; command&#44; github&#45;actions&#44; manual&#44; or a named tool&#46; |
| commit | hex | true | 1 | The exact commit checked &#40;40 hex digits&#41;&#46; |
| command | string | false | 1 | The command run&#44; when the method is a command&#46; |
| environment | object | true | 1 | Where it ran&#58; platform&#44; tool versions&#44; runner&#59; string values only&#44; never machine paths&#46; |
| role | self&#124;independent&#45;agent&#124;operator&#124;automation | true | 1 | self&#44; independent&#45;agent&#44; operator or automation&#46; |
| outcome | passed&#124;failed&#124;unknown | true | 1 | passed&#44; failed or unknown&#46; |
| summary | string | true | 1 | What was observed&#46; |
| exitCode | integer | false | 1 | Process exit code&#44; when a command ran&#46; |
| durationMs | integer | false | 1 | How long the check took&#46; |
| startedAt | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | false | 1 | When it started&#46; |
| finishedAt | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | false | 1 | When it finished&#46; |
| evidence | object&#91;&#93; | true | 1 | summary&#44; optional hash and location&#59; may be empty&#46; |
| limitations | string&#91;&#93; | true | 1 | What the check does not establish&#59; may be empty&#46; |
| evidenceClass | observation&#124;report&#124;attestation&#124;inference | false | 2 | How the evidence was obtained&#58; observed where it was recorded&#44; reported by a host or provider&#44; attested by a principal&#44; or inferred from other evidence&#46; |
| observer | person&#124;agent&#124;automation&#124;provider | false | 2 | What kind of observer made the claim&#46; |
| expires | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | false | 2 | When the claim stops counting as current and needs observing again&#46; |

## `work-order`

A bounded unit of work&#58; intent&#44; scope&#44; inputs&#44; deliverables and the one question whose answer closes it&#46;

Subject type: null; subject hash required: false; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| key | KEY | true | 1 | Short upper&#45;case key such as M0 or DESIGN&#45;01&#59; unique among current work orders&#46; |
| kind | milestone&#124;ordinary | true | 1 | Milestones need operator acceptance&#59; ordinary work may be self&#45;accepted under authority&#46; |
| title | string | true | 1 | Short title&#46; |
| intent | string | true | 1 | Why this work exists and what outcome it serves&#46; |
| scope | string&#91;&#93; | true | 1 | What is in scope&#46; |
| exitQuestion | string | true | 1 | The question whose honest &#39;yes&#39; closes the work&#46; |
| inputs | reference&#91;&#93; | true | 1 | Records this work builds on&#58; &#123;type&#44; id&#125;&#59; may be empty&#46; |
| deliverables | string&#91;&#93; | true | 1 | What will exist when the work is done&#46; |
| after | ulid&#91;&#93; | false | 2 | Work orders this one starts after&#44; so the next eligible work can be derived&#59; never itself&#44; never a cycle&#46; |
| blockedBy | reference&#91;&#93; | false | 2 | What holds it&#58; asks&#44; decisions&#44; operations or work orders&#44; as &#123;type&#44; id&#44; hash&#63;&#125;&#46; |
| role | string | false | 2 | The role of the roster whose principals carry it&#58; planner&#44; builder&#44; reviewer&#44; evaluator&#44; release&#45;manager&#44; publisher&#44; decider&#44; or a role the estate names&#59; builder when omitted&#46; A step whose role is publisher or decider is a reserved action&#58; it reaches only a person who holds it&#44; or an agent a grant in force covers&#44; and otherwise becomes an ask&#46; |
| placement | object | false | 3 | Tagged release &#40;carrier identity&#44; product identity&#44; version&#41; or backlog &#40;key&#41;&#46; Placement grants no authority&#46; |
| releasePlan | object | false | 3 | The product identity and exact version this work order carries&#59; it may place itself in its own plan&#46; |
| disclosure | held | false | 3 | held&#58; its key&#44; title&#44; intent and scope stay out of public repositories until the release that carries it is published&#46; |

## `work-progress`

The contributor&#39;s claim about one completed phase of an attempt&#46; At most one record per phase&#59; interim notes stay in live state&#46; Neither liveness nor acceptance&#46;

Subject type: attempt; subject hash required: true; introduced in record format: 2.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| phase | string | true | 2 | A stable lower&#45;case phase name&#44; reused by its interim notes&#46; |
| note | string | true | 2 | The contributor&#39;s claim about the phase&#44; never proof of liveness or scope&#46; |
| completedAt | timestamp &#40;YYYY&#45;MM&#45;DDTHH&#58;MM&#58;SSZ&#41; | true | 2 | When the contributor claimed the phase completed&#46; |
| progress | object | false | 3 | Typed claim&#58; accurate &#40;done&#44; optional total&#44; unit&#44; optional estimatePercent&#41;&#44; best&#45;effort &#40;percent&#41;&#44; or not&#45;measurable &#40;no value&#41;&#46; Percentages are estimates&#44; never a replacement for a count&#46; |
| statusText | string | false | 3 | A short status sentence on one line&#44; at most 500 characters&#46; |

## `work-status`

A status change of a work order&#58; planned&#44; active&#44; paused&#44; submitted or retired&#46; Acceptance is a separate record&#46;

Subject type: work&#45;order; subject hash required: false; introduced in record format: 1.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| status | planned&#124;active&#124;paused&#124;submitted&#124;retired | true | 1 | The new status&#46; |
| note | string | true | 1 | Why&#44; and what remains&#46; |

## `writing-exception`

One exact writing&#46;spacing token&#44; its reason&#44; optional coverage&#44; signed author and signed removal&#59; never authority for another action&#46;

Subject type: null; subject hash required: false; introduced in record format: 3.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| token | string | true | 3 | One case&#45;sensitive whole spacing token&#46; |
| code | writing&#46;spacing | true | 3 | Only the spacing warning&#46; |
| reason | string | true | 3 | Why the spelling is intentional&#46; |
| scope | object | false | 3 | Union of repository path selectors and exact record&#47;field selections&#59; omitted means the whole scan&#46; |
| state | active&#124;removed | true | 3 | Removal is a signed successor and terminal for this identity&#46; |
| basis | object | true | 3 | kind&#58; operator&#44; or kind&#58; authority with an exact grant reference&#46; |
| removalReason | string | false | 3 | Required only for removal&#46; |

Reserved for later releases: &#91;&#34;object&#34;&#93;.

Build version: 0&#46;9&#46;5; provenance instant: 2026&#45;12&#45;10T21&#58;40&#58;12Z.

## Generation basis

Build commit: `b36db3ce59d5bf3de4e604f18175513643afbc4c`.

Generator: `vericairn.software/record-reference/1`; implementation: `vericairn.software.companions/1`; source digest: `sha256:8051f72e0ab3f1c701a6815a44352bfdf7a1b99f0cda1d07f7d3241217b422b1`.

Input digest: `sha256:5f097af7566ed7b8f8d74fd85331a2a785b3229c4382a84668eff40287a2fa31`.

| Input | SHA-256 | Bytes |
|---|---|---|
| inputs&#47;record&#45;types&#46;json | `sha256:b9b3686d8c4f07cba6bd390a7a28677f4726f5c974c08a1ea9ac922694744293` | 115095 |
