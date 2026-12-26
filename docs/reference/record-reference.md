# Record reference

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
| scan | object | false | 3 | For a push or whole&#45;history scan&#58; tool&#44; version&#44; range &#40;push&#41; or refsDigest &#40;history&#41;&#44; verdict and optional findingCount&#46; Only aggregate scan facts&#46; |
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

## `template-defaults`

Option defaults for an exact template version at estate&#44; domain&#44; product or project scope&#46; Narrower scopes win when an instance is created&#59; existing instances keep their recorded choices&#46;

Subject type: null; subject hash required: false; introduced in record format: 3.

| Field | Kind | Required | Introduced in format | Meaning |
|---|---|---|---|---|
| template | object | true | 3 | The exact content pin&#58; id &#40;namespace&#47;name&#41;&#44; version &#40;semantic version&#41; and hash &#40;canonical SHA&#45;256&#41;&#46; |
| scope | object | true | 3 | kind &#40;estate&#124;domain&#124;product&#124;project&#41;&#44; and target for every kind except estate&#46; One current declaration per template version and scope&#46; |
| options | object | true | 3 | Allowed option choices&#58; template option ids&#44; or section&#45;id&#46;option&#45;id and field&#45;id&#46;option&#45;id&#44; mapped to string values&#46; Unspecified values inherit wider defaults&#46; |
| reason | string | true | 3 | Why this adoption scope uses these defaults&#46; Recording them assigns no role and grants no authority&#46; |

Reserved for later releases: &#91;&#34;object&#34;&#93;.

Build version: 0&#46;9&#46;7; provenance instant: 2026&#45;12&#45;23T16&#58;57&#58;15Z.

## Generation basis

Build commit: `1d451b413934b0a70d226adf3314c523d2abbf8a`.

Generator: `vericairn.software/record-reference/1`; implementation: `vericairn.software.companions/1`; source digest: `sha256:8051f72e0ab3f1c701a6815a44352bfdf7a1b99f0cda1d07f7d3241217b422b1`.

Input digest: `sha256:6555f283461525a153a3eb38e99cc457a646ae4d5ff1f756437ae087eb2fce38`.

| Input | SHA-256 | Bytes |
|---|---|---|
| inputs&#47;record&#45;types&#46;json | `sha256:9c0b8eeafc310eafce177dbb983345ccb9f25babec097b477287504905590866` | 29032 |
