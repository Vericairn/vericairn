# Remote

Remote is Vericairn's phone companion for iOS and Android: a client of an estate's runtime over your local network or its configured relay, never a host
of one and never a separate estate. It uses the same presentation, state language and SDK as Workbench.

This guide describes Remote's pairing, attention, work, decision and policy views, added in 0.9.0 with REMOTE-01 to REMOTE-03
and POLICY-05, with the estate's history line and the stops of its runs from 0.9.2, the presence key that alone signs a
decision on the phone (REMOTE-11), from 0.9.4 answering asks with their recommendations in one act (OPS-16), and signing every ready item in one reviewed act (OPS-24). It is a **developer build**: it is not in an app
store, and no real-device qualification is recorded for it. From 0.9.5 (REMOTE-04), Remote can request interventions, inspect
worker observations and prepare desktop tasks for Workbench.

## What this build does

- **First use** explains the companion role and pairs the phone with an estate you already run.
- **Home** shows the selected estate, acting account and a compact connection row with its state, direct or relayed path when
  known, and observation age. Expand the row to switch paired estates, **Add** another estate or **Refresh**. The expanded details
  give the runtime identity and address, observation timestamp, cache and history checkpoint information.
- The **Open menu** button opens the drawer. The drawer shows its current selection and has icons and labels for these sections.
  - **Attention:** what waits on the signed-in principal, from status and required communication attention, most urgent first.
    Each notice shows its subject, reason, work state, attention state, freshness and next action. Policy conditions and recurring
    duties retain their policy, rule, subject, level, owner and evaluation basis; each duty occurrence remains separate.
    From 0.9.2, below the notices, the stops of the estate's runs: each step that waits on a person, why, on whom and how it reaches
    them, the operator's next reserved step among them, as canonical status gives them, as of the estate's newest record and
    without its command, which a live read shows. Remote carries none of them out;
    a reserved act stays the operator's ([stops](operator-guide.md#stops-and-their-surfaces-092)).
    From 0.9.5 (CODE-86), Attention also shows the open reading intervals by worker installation and
    recorded exposure stops from the latest status observation. Each stop gives the operation and operator
    request by exact reference, its reason and any available exposure facts. Remote explains when it cannot
    render a stop. If either record line is unreadable, reconcile the line before reviewing a close or
    terminal operation revision. Clearing a readable stop requires the addressed operator's authentic
    signature with verified presence and a clean origin observed by the runtime. From 0.9.5 (GOAL-15),
    Remote displays checked-change stops. Use the references on the Remote stop card to locate the operation
    and request. In the desktop CLI on the dispatching runtime, review and close the exact request for the
    stopped push, pull request opening or merge, then resume the pinned operation. Remote shows eligible
    rendered decisions in full before requesting phone presence to sign. The runtime accepts verified Android presence signatures on
    instruction-file reviews and run reconciliations through the SDK. The phone workflows for those two
    actions are **planned in REMOTE-13**. [Exposure views](holds-reads-sends.md)
    From 0.9.4 (OPS-22), below them, the possible todos: the optional operator requests status shows in their own section, each
    with its recommendation, destination, guide and the commands that fetch its kit and close it on a machine with the estate; they
    hold nothing, and Remote closes none of them in this build.
    From 0.9.4, below them, the due times of the runs' timed steps, each step with when it is due and why, its timing, zone,
    deadline and a missed-time rule it took, as canonical status gives them, before the step runs; Remote starts none of them.
    From 0.9.4 (PROC-19), below them, the decisions of the runs' decision steps: who decided each path, a rule, its default, a
    deadline, an agent or a person, when and why, with the evidence or the records a rule read by hash, or that a step waits on
    its decider, as canonical status gives them. A person decides with `vericairn goal decide` through the runtime that serves the
    estate; Remote records no decision of a run's step in this build.
    From 0.9.3, a work order proposed for a goal whose plan says `sponsor-approves` is a decision needed for the goal's
    sponsor, waiting for the sponsor, with the command that approves it; Remote approves nothing
    ([goals](operator-guide.md#17-goals-predicates-and-evaluation)).
  - **Work:** work orders that are not accepted or retired, and assignments that are not accepted. Open either to inspect
    the goal, admitted scope, attempts, results, runs and requested progress. **Back** returns to the originating row.
  - **Products:** the estate's products, desktop tasks for a selected revision and [readable companions](#readable-companions).
  - **Nodes:** the runtime's direct connection, identity, address, current access and last successful check. **Check workers**
    reads how that runtime sees each in-flight run and shows the last heartbeat when available.
  - **Handoffs:** desktop tasks prepared for the acting person, with separate observations of preparation, Workbench opening
    and subject state.

  - **Preferences** holds notification permission, privacy and categories, followed by **Communication** and **Preferences and access**
    for the current account.

Remote follows the phone's text size in light and dark themes, with scrolling forms and controls at least 48 dp high and wide.
Multiline draft fields grow with their contents and scroll with the page.
Use **Close menu** or Android Back to dismiss the drawer and return focus to the menu button. On a review or detail, **Back**
returns to its preceding screen and restores the originating row and scroll position. Screen readers speak the return
destination on Back and on the Cancel buttons for pairing and exact approval. Android Back dismisses the keyboard first.
Choosing **Work** from the drawer opens the Work list at its heading. Android Back from that list returns to Home.
Switching accounts from Work details opens the selected account’s Work list or its retained detail at the heading and top.
Switching from the Work list to an account with a retained detail opens that detail the same way.
Back from that retained detail opens the selected account’s Work list at its heading and top.

An Attention card shows the subject and a status badge followed by the notice details and freshness. Expand **Next action**
to see what to do and the exact subject identity. Choose **Open subject** to inspect it. A work order, assignment, attempt or
agent run opens its work in the Work area. Back returns to the original notice’s **Open subject** action at its previous scroll
position. An ask addressed to you, a result awaiting review or a release candidate can open its decision review directly from
Home or Attention. A result without an available decision review can open its checked Work detail. When a subject
requires more material than the phone can display, Remote explains the reason and offers the desktop route.
If the first read fails, Home and Attention show and announce Workbench directions beside **Open subject**, with the notice's
subject identity. A failed or missing Work read brings its currentness explanation into view beside the same notice’s action.
A policy condition opens Policy review at once. If its read fails, Policy review explains the currentness beside the original
condition and any retained policy material, and Back returns to the notice's **Open subject** action.

**Acknowledge** changes only your attention state. The runtime keeps it per principal, keyed by the notice's kind and subject,
so your other devices, Workbench's attention list and human `vericairn status` show the same acknowledgment after refreshing.
It creates no record, asks for no record signature, and never resolves, hides or removes the item. The underlying state and next
action stay available. A changed item clears its acknowledgment; a stale tap is refused and asks you to refresh. Acknowledgment
over the local network is kept in the runtime's write ledger even when the person's local signing devices require presence.
Remote brings the outcome into view on the card you acknowledged.
Record-authoring writes still follow their own signing and presence rules.

A work detail retains the complete admitted brief and result fields, including limitations, unresolved effects and the next
step. The latest result remains a claim to inspect. The agent's requested progress is labeled as its claim, beside the worker's
separate heartbeat and event observation. Each has its observation time and age; a fresh claim never establishes worker liveness,
and a current phone connection never establishes that another machine's worker is current.
Opening a result or run from an earlier assignment retains that assignment's exact admitted brief and work-order pin. Its
historical context is labeled, including when the current work view does not establish its acceptance state.

In **Preferences**, expand **Communication** to read the person's effective settings, inheritance, source revisions, conflicts
and freshness, with a preview using the same presentation as Workbench. Use **Preferences and access** to review paired devices
or request an access change.

## Accessibility

TalkBack and VoiceOver speak heading levels and whether disclosures are expanded or collapsed. VoiceOver includes Remote's
headings in its Headings rotor. The bridges convey numeric levels in spoken names, and the Android bridge omits the headings
from TalkBack's heading navigation. The iOS bridge has no native checkbox trait, so VoiceOver speaks “checkbox” in the
label and reads the checked state as its value. TalkBack receives native button, checkbox, radio button and edit field roles.
Action buttons, offered answers and confirmation checkboxes speak their visible name before their extra help.
TalkBack reads the label of the most recent intervention observation followed by the result.
VoiceOver activation focuses an editable field for keyboard entry and gives multiline fields a spoken hint. Avalonia's
iOS bridge omits a native edit field role, and its Android bridge omits the native multiline flag.

Activate a picker or disclosure header to open it. Selecting a picker option closes the list. Dismissing a picker
returns focus to the control that opened it. A checked system alert closes the picker and focuses Attention.
Estate choices include the
acting account and runtime address. TalkBack receives native picker roles and reads the field labels with the selected
values. The Android bridge advertises both expand and collapse actions regardless of the current state. Remote uses
standard activation for pickers and disclosures, and speaks the current expanded or collapsed state with the label.
The iOS bridge has no native picker role or expanded state. VoiceOver receives the picker as a button with its field
label and selected value. The estate, run, request and ready-item pickers open a native list on iOS. Swipe to a choice
to hear its label and whether it is selected. Double-tap to choose it and return to the picker.

TalkBack can navigate list rows and their actions. The Android bridge omits native collection and item metadata,
including the total row count and each row's position.
VoiceOver reads the summary of each Attention, Work and assignment card in one swipe and includes its selected state.
Primary Attention summaries also speak “heading level 2.” The following swipes reach the card's individual actions,
including **Guide** under Possible todos. Informational Attention rows include their details in the summary.
**Open work** speaks the work key, title and state. **Open assignment** speaks the work key, contributor and assignment state.
When those details match, including canonically equivalent spellings, the action also speaks the row's position among the
matching descriptions.

In VoiceOver, each offered answer speaks its group name and radio option label. The bridge exposes each answer as a button
with its selection state and omits the native radio role and separately named group.

Opening the drawer hides the page from the screen reader and moves focus to **Close menu**. Navigation focuses the new
screen's heading. In an ask review that is the question, and the recommendation above it comes first in reading order.
Back restores focus to the original control when it is still available. From a list detail, focus returns to the original
row’s Open action. On Android 13 and earlier, Remote
announces the destination and moves keyboard focus, while TalkBack controls its own focus on Avalonia's virtual elements.

Pairing feedback is a live region. Mobile announcements also cover policy review, handoffs, notification permission and
feed failures, including an unreadable checkpoint at startup. Attention shows and announces acknowledgment feedback on the
notice revision you acted on. **Sign and submit**, **Refresh review**, **Reconcile**, **Defer** and **Request changes**
show their outcomes beneath their own buttons and announce them. **Reconcile request** does the same in Work and in the
intervention review. When you decline presence, the reason appears beside the confirmation checkbox and Remote announces it.
Remote also brings the outcome below **Sign and submit** into view, including at enlarged text sizes.
The compact connection disclosure updates its spoken label as the observation becomes cached.

## Notifications

Open **Preferences** from the drawer. Choose the categories you want and set notification privacy to **Off**, **Private** or
**Show category**. To opt in, choose at least one category, select the **Enable notifications** checkbox and save the
preferences. The button in the phone permission panel also saves the selected categories with delivery on. Either route
opens the platform permission prompt when required. **Show category** adds the category in Remote. The system alert uses generic
text. Tapping it opens **Attention** at the top for the paired account that received it, through an authenticated read. If the
notice can no longer be checked, Attention explains its currentness. Open a notice from Preferences and use Back to return to
the **Open notice** action at its prior scroll position. If an exact approval is waiting for confirmation when you tap a
recognized alert, Remote closes the preparation and keeps the draft before opening the recipient's checked Attention.

Android 13 and later and iOS may ask for system permission. The phone permission panel shows whether Remote can post.
With delivery enabled, an iOS permission prompt on launch or resume appears over the screen already open.
The phone permission panel waits for your answer before giving Settings directions. If you decline permission,
follow those directions and return to Remote.
**Save notification preferences** confirms that the account settings were saved even if the phone still needs posting permission.

Remote 0.9.5 follows live notifications over the paired local-network connection while the app is open. On Android, putting
Remote in the background or closing it stops the live watch. This build has no Android foreground service, background
scheduler or push wake. Reopen Remote to resume from its saved checkpoint, subject to the runtime's delivery rules. Open
**Attention** for current state.

The November 30 Android rerun found the account had saved categories with delivery off, which kept Remote from opening
the event stream. Enabling delivery and granting Android permission connected the stream, posted the three pending asks
and delivered a new ask. Saving categories alone leaves the account's delivery setting as it is.
Use `adb logcat -v threadtime 'VericairnRemote:I' '*:S'` to check the saved opt-in, permission and channel
state, stream activity, the last event category and posts to the Android notification manager. Stream diagnostics include
the attempt number and reason category for a lost connection, each retry and a resumed connection.

## Interventions and nodes

In **Work**, open an order or assignment with a run, expand **Intervene on a run** and select the run. Review the precise target,
acting account, runtime, goal or run revision, dispatch state, effect, reversibility and remaining uncertainty. **Pause** stops new dispatch for the run's active goal. In-flight work continues and an
authorized person can resume the goal. Choose **Review stop** to open the **Stop run** review. A stop asks the run's worker
to terminate it with the runtime's configured grace period. **Containment** requests the same run's launch boundary with no
added grace before escalation. You can review containment while an earlier Remote stop request is still in progress. The
review pins that earlier request.

Scroll through the operation, pinned revision, expected effect, acting account and runtime to enable **Request reviewed
action**. The request reads the target again. The runtime prepares the exact record and checks the reviewed active
goal status or run operation revision when the phone submits its signature. The phone signs with your admitted presence
key. **Preparing…**, **Waiting for your presence…** and **Submitting…** appear beside the request as it advances.
Remote keeps **Request reviewed action** visible and disabled with the completed outcome or refusal beneath it.
Remote brings the action and as much of the result as fits into view, including a long refusal on a short screen, and
announces the result to screen readers.
Inspect the current state and use **Continue in Workbench**
to prepare a desktop handoff if the intervention is still needed.

The phone keeps the original request after signing and before submission, including across restarts. The result shows the
recorded pause or the worker's observed request, transmission, harness acknowledgment, escalation and containment.
Refreshing keeps the review and its outcome open. If the latest outcome could not be saved, the review shows the original
uncertain request and explains that it may have been sent. Choose **Reconcile request** in the review or select the original
under **Intervention requests** to reconcile it there.
If the reconciliation read fails, the last observation remains beside the result in both places.
Remote looks for the signed record on the runtime. A stop record confirms receipt, and the worker observations show its effect.
If the runtime holds no record, Remote shows **not-delivered** and lets you review the current target again. A retry of the same
review keeps the original request identity. Refused, failed and superseded requests also allow a fresh review.

In **Nodes**, **Reconnect** checks the pinned runtime identity and this phone's current access. **Check workers** reads a
separately dated view of the work in flight, with every heartbeat and stop observation that runtime can supply. A current
connection and an unavailable worker observation can appear together. Cached worker facts keep the time they were read.

## Readable companions

From 0.9.5 (READ-05), choose **Readable companions** in **Products**. Select a permitted collection and choose **Open
collection** to read the **Estate manifest** or browse a list of current record revisions at the runtime's selected snapshot.
Each record row shows a title, record type, the end of the revision ID and the start of its hash. Select a row and choose
**Read selected item** to open that exact revision.
The reader shows the source basis, currentness at observation and audience. Both readers use the same runtime generator
as Workbench. See [Readable companion contracts](readable-companions.md).

Remote keeps the last collection page and the last item page in memory. Before reusing a page, Remote asks the runtime
to confirm current access and match the saved source and generator basis. A reused page says **Cached** and shows its
original observation time and age. Choose **Refresh** to request a fresh rendition. If the phone is offline or its access
has been revoked, the reader reports that the companion is unavailable and hides its text, item rows and source details.
A refused or unavailable read or home refresh discards both cached pages.
Back from an item looks for its exact authorized revision in the checked collection, including another page if
the collection has been reordered. If the revision is gone, Remote explains that it could not restore the selection.

If the runtime confirms access to the exact item but its rendition is unavailable, choose **Continue in Workbench** to
prepare a [desktop task](#desktop-tasks) for the pinned revision. Workbench checks access and availability again when you
open the task in **From Remote**. If a connection check, such as the one when Remote returns to the foreground, finds the
companion unavailable while that task form is open, Remote closes the form without preparing a task and shows the
unavailable explanation from the companion's heading.

When a record collection has no page metadata, Remote still shows its text. If the runtime reports a version older than
0.9.5, Remote says item navigation requires a newer runtime. Otherwise it says the generator reports no pages.

## Desktop tasks

From a work detail, decision or product choose **Continue in Workbench**. From a policy condition choose **Send task to
Workbench**. Review the exact subject and edit the next task, reason and optional draft. **Prepare for Workbench** retains
that context and its evidence references for your principal on the paired runtime. An offline draft is never queued. If the
response is lost, **Refresh handoffs** checks for the original task. A matching original opens Handoffs at its heading.
An unconfirmed check keeps the form and explains the observed state. After going Back or restarting Remote, composing for
the same subject restores the original task, draft and request identity. **Check original preparation** uses that identity.

In Workbench on the serving runtime's machine, use **Hand-over and resume** as the same principal and open the task from
**From Remote**. Check the pinned revision and evidence, plus any missing originals or newer subject state, before
continuing. On the phone, **Refresh handoffs** reads the opening time and the independently observed subject state. The
prepared context grants no authority. The runtime records your admitted phone's device identity when it prepares the task.
Workbench uses your selected admitted device to record the first opening on the runtime's machine. For tasks prepared
before the runtime recorded device origin, the preparing device is shown as unavailable. A task expires after 30 days, and the
runtime keeps up to 32 tasks per person. **Remove selected handoff** in Workbench removes the retained task and its
opening information.

## Decisions and acceptances

The review identifies the estate, runtime, person and phone device, followed by the exact subject revision and hash.
For an ask it shows the recommendation first, the question, every option, the consequence of leaving it unanswered, and
the records it names with their hashes. No option is selected automatically. Choosing an option copies its exact words;
you can also write your own answer. The statement stays verbatim. The proposed record shows every field before submission,
including the answer's summary, synthesis and effect, which use those same words without adding an interpretation.

Record format 3 pairs an exact ask answer with a document change set. This phone flow supports answers with **no design
document changes**, on the basis the runtime supplies: it reads the estate repository's head commit and the design documents
changed since it (`GET /v1/decisions/basis`), and the review shows that head under **Estate basis**. The answer's change set
uses that head as its base and head and pins no documents; you type no commit, and the phone never substitutes the Vericairn
software pin for it. When the runtime cannot supply the basis (no repository it can observe, or an earlier runtime), or design
documents changed since the head, the review says so and the answer is decided on the desktop, which pins the documents. The
runtime checks the stated basis again when it prepares the record and when it writes it, so an answer prepared before the
head moved is refused rather than recorded on a stale basis. The answer pins the exact ask id, hash and answer time.

From 0.9.5 (FIX-186), Remote uses the runtime's clock to date its decisions, answers, acceptances and acts. On a current
connection, if the phone's clock differs from the runtime's by more than ten minutes, Remote shows the difference and stops
before signing. Larger clock differences can also make the connection's TLS credential appear too early or expired. If the
phone can identify a time mismatch, Remote shows an estimate from the available clock and credential information. A refusal
without usable time information can still show the usual connection or pairing message.

A decision review leads with the question or choice, recommendation, alternatives and consequence when supplied. The exact
target follows with its type, revision, hash, freshness, estate and signer. Its subject names the key and title of the work the
decision belongs to, including an ask about that work's result. A result or candidate review includes its complete
recorded fields, reviews of that exact subject, verification records and evidence. Each evidence heading names its file when a
title is available. Untitled files and repeated titles have distinct numbered headings. The current review and **Original draft material**
both show each file's full hash and readable contents. Review the answer and stake after the evidence, followed by the estate basis
and **Proposed record**. Acceptance pins that subject's exact revision and hash; its basis names the displayed reviews of
the same revision, and its self-attribution follows who authored the subject. An acceptance records your judgment. It does
not publish a release or establish another external effect.

Signing is available only to an operator reviewing a currently waiting ask or an unaccepted result or candidate, with all
material accessible here. Referenced records are read in full. Hashed evidence must be available as verified, readable text;
missing evidence, binary material, desktop document readers and material exceeding the reader's capacity lead to the
desktop. Nothing is truncated to make a decision eligible. The runtime still judges every write and the device's current
authority.

Confirm review of the material and proposed record, then choose **Sign and submit**. Editing the statement or stake,
refreshing the review or admitting a presence key clears that confirmation and shows the reason beside the checkbox.
Eligibility, presence-key readiness and
signing or storage errors appear beside submission. Remote reads the subject, material and
basis again, asks the runtime to prepare the exact record, checks that it matches what you reviewed, and rechecks the current
material immediately before the phone's **presence key** signs its digest. The presence key asks for Face ID, Touch ID, a
fingerprint or the device passcode at that signature; the phone reads the material once more after you confirm, keeps the
record's identity, and only then sends the signature. A change at either check leaves your words and original material as a
draft beside the new revision. The proposed record uses the new revision for you to review and confirm. A declined or failed
presence prompt signs and sends nothing, and your words stay a draft for another review.
From 0.9.5, confirming the review is what the signature belongs to: Remote ties the attempt to the review you confirmed,
for its account, subject revision, material and inputs, when you choose **Sign and submit**, before it reads anything. That
review ends for good if Remote goes to the background, the account or view changes, another screen replaces the review, the
menu opens over it, its section in Attention is collapsed, or its confirmation or one of its inputs changes. Every step until
the signed record is handed over to be sent checks it: the reads before preparation, the start of the presence prompt,
accepting the signature, keeping the original and sending it. If the review ends before the signature leaves the phone, Remote
starts no presence prompt and, on Android, cancels one it started; it discards a signature that completes afterwards and sends
nothing. An original already kept on the phone for that signature returns to a draft, since it never left; if the phone cannot
record that, the original stays blocked from resubmission as uncertain, with the storage problem and the instruction to
reconcile it, and is never shown as refused. The reason appears beside the action and the cleared confirmation, and your words
or batch choices remain. Only a new confirmation signs again. If the review ends after the signed record has left the phone,
it stops nothing: Remote shows and keeps the runtime's answer, whether a receipt, a refusal with its reasons, or an uncertain
outcome to reconcile. The presence prompt itself does not count as leaving the review.
On iOS, Remote checks the review immediately before it asks the Secure Enclave to sign; that call shows the system prompt and
waits for your answer, and Remote cannot cancel it. If the review ends between that check and the prompt, or while the prompt is
showing, the prompt still appears or stays until you answer it. Only its result is discarded, and nothing is sent.

When the runtime prepares a decision with an exact approval rendering, Remote opens **Review the exact approval** as a separate
screen. It identifies the pinned estate and runtime fingerprint, acting account, phone device and presence key.
The proposed record and each file and related record have their own heading and hash. Evidence files whose titles are the
same after Unicode normalization have distinct numbered headings. Files keep their original line breaks, and the complete canonical rendering is available.
Choose **Confirm and sign** to return to the originating review and start the presence check.
**Back** or **Cancel** discards the preparation and restores the originating signing action and scroll position,
including from a later approval in a batch.
The confirmation reset explains that the exact approval was closed before confirmation. Declining the native presence prompt
has its own reset reason. Returning with Back or Cancel, or declining presence, keeps the choices for unchanged items still
waiting in the batch, including exclusions and dismissal reasons. Review the current choices and confirm again.
Opening the menu over the approval ends it: it stays beneath the menu but can no longer be confirmed, and closing the menu
returns to the originating review with the reason. Choosing a drawer destination also discards the preparation. If you choose
**Preferences**, Back restores the decision or batch action and scroll position you came from. The next approval review starts
at the top.
Signing progress and the outcome appear beside **Sign and submit** on the decision.

Remote prepares these records with the phone's request key and submits them with its separate presence key. From 0.9.5,
the runtime accepts that second signature only from a device whose presence requirement it recognizes as `required`.
The recorded signature names the presence device, and the local-network write ledger names the request device that sent it.
See [Keys and custody](#keys-and-custody) for what an older pairing or an iPhone can still do. A phone without a presence key
can use **Add presence key** as described under [Pairing a phone](#pairing-a-phone).

**Defer** acknowledges only the original notice's attention state. It answers or accepts nothing. **Request changes** explains
the desktop route. Choose **Continue in Workbench** where offered to prepare a task pinned to the exact subject and draft.

## Answering asks with their recommendations (0.9.4)

From 0.9.4 (OPS-16), an operator answers the asks waiting on them with their recommendations in one act from the phone. In
Attention, open **Answer asks with their recommendations** and choose **Read the asks waiting on me**: each ask is listed by its
exact revision and hash with its recommendation's SHA-256 and recommendation first, then the question and what happens while it
stays unanswered. Every ask starts selected; clear any you do not answer this way. Choose each decision's stake, read the act as
it will be signed, confirm that you reviewed it, then choose **Sign the act**. Reading answers nothing. From 0.9.5 the act signs
the selection and stake you confirmed, which cannot be edited while it signs; clearing the confirmation stops it.

Before the first signature Remote reads the asks again, and the act refuses whole, signing and sending nothing, if any selected
ask or recommendation changed or no longer waits on you. Each ask then gets its own decision naming the act. Every decision
in the act has the same `decidedAt`, taken from the runtime's clock. The phone's presence key asks for Face ID, Touch ID, a
fingerprint or the device passcode at each signature, and a phone keeps one presence check per decision. Each decision is
prepared by the runtime, checked against the request and the ask as shown immediately before the presence key asks and again
before its signature leaves, and written as its own record. The runtime checks the ask and recommendation again when it
writes, so nothing is answered twice. A change during the act stops it before the next signature. The decisions already
written stand as answers of the act, and the message says how many of how many were written. Each decision's
`act.count`, and its synthesis, say how many asks the act set out to answer, the ones you chose before its first signature; after a
stop, fewer decisions name the act than its count, and those that do are the ones written. The act's
outcome is shown until the app closes; unlike a single decision's draft it is not kept in app storage, and the asks the act
answered no longer wait on you. The act uses the same presence device and runtime verification as a single decision.

## Ready items in one reviewed act (0.9.4)

From 0.9.4 (OPS-24), Remote offers the same reviewed list as `vericairn operator act --ready`. In Attention, open **Ready items:
one reviewed act** and choose **Read my ready items**: every operator item whose command is ready for you is listed with what its
signature records, its exact subject and basis, an acceptance's reviews (who reviewed, the outcome, the independence and the exact
hash reviewed), and an ask's recommendation by hash. An answer or a request starts chosen to sign; an acceptance starts waiting until
you choose **sign**; choose **wait** to leave an item waiting, or, for a request, **dismiss** with your reason. Read the act as it will be signed, confirm it, then choose **Sign
the act**. Reading signs nothing. From 0.9.5 the act signs the actions, reasons and stake you confirmed, which cannot be edited
while it signs; clearing the confirmation stops it.

Before the first signature Remote reads the list again, and the act refuses whole, signing and sending nothing, if any item changed
or the list changed. Each chosen record is the one the runtime's act would sign, prepared by the runtime and signed by the phone's
presence key, one presence check each, as every phone signature is; it is checked against the item as shown immediately before the
presence key asks and again before its signature leaves, and the runtime checks it against the estate when it writes. A change during
the act stops it before the next signature: the records already written stand, the message says how many of how many were written,
and an item already signed is no longer ready, so nothing is signed twice. Nothing outside the reviewed list is signed. As with
answers, the act's outcome is shown until the app closes and is not kept in app storage.

## Drafts and observed outcomes

Input is kept in app storage with its original material and target, separately for each connection, estate, runtime identity,
principal and device. Attention lists **Local drafts and original submissions** so you can reopen them. Offline input is a
draft only: no prepare, signature or submission is queued. Reconnecting refreshes the current facts and requires a new review;
it never submits the draft automatically. Input and material confirmations are separate, and a confirmation is never restored
after restart or a target switch. A storage failure remains visible and blocks signing.

Before signing, Remote durably retains the prepared record's original id, hash, request and reviewed material. Repeated taps
cannot create another submission, and an attempted original stays blocked from resubmission across app restarts. A receipt
is retained before any follow-up read. **Accepted for processing** means a receipt was returned; **completed** means the exact
record and this phone's presence-key signature were read back. **Rejected** reports a runtime refusal. A lost response, a contradictory
read or a runtime recovery problem remains **uncertain**. **Reconcile** reads the original record, never sends it again;
an absent record is not permission to retry. These outcomes concern the recorded answer or acceptance only.

An uncertain original also blocks a new decision on a later revision of the same subject. Reconcile that original first.
After completion or an observed refusal, a later revision can open a separate blank draft; the earlier identity and receipt
remain in the retained list. A new revision still needs its own words and complete review.

Draft and submission storage is separate from cached observations. Clearing observations does not delete drafts, change estate
records or cancel any remote effect. Preserve uncertain originals for reconciliation, including when app storage needs recovery.

## Left for 0.9.6

REMOTE-17 follows up on these parts of Remote in 0.9.5.

- Tapping a notification opens **Attention** at the top. In 0.9.6, Remote will select the item that triggered the notification
  and bring it into view.
- If Remote opens a saved decision review while the current one is unavailable, use **Back** to leave it. The follow-up will
  check that you return to the original item at the same scroll position. If **Next page** or **Previous page** in a readable
  collection fails, **Back** can take you out of the collection. It will return you to the page you were reading if that page
  is still available.
- After you switch accounts in **Preferences**, **Back** can follow the route from the previous account. It will take you to
  the new account's **Home**. When you confirm an exact approval, Remote already returns to the original review. It will also
  restore focus and scroll position before the phone asks for your presence.
- When you open an ask, screen-reader focus starts on the question, so moving forward can skip the recommendation above it.
  Move back to hear it. In 0.9.6, moving forward through the ask will reach the recommendation.
- If you leave a decision review after Remote sends the record, the screen can show the runtime's answer and still ask you
  to confirm again. Remote sends the original only once. The extra line will go away, and a refusal in a batch will show its
  findings as well as the refusal message.
- **Sign out of this phone** clears all pairings. In 0.9.6, you will be able to forget one pairing and keep the other accounts.

## Policy conditions and recurring duties

Policy attention uses the runtime's existing evaluation: failed checks, information and release blocks, including due duties
within grace, missed occurrences, late completions, exceptions and unavailable sources. **Due within grace** says the work is
incomplete even though the policy has not yet been breached. An exception retains the underlying unmet verdict and missed
history. A late completion retains the deadline it missed. Unavailable inputs remain unavailable, including an incomplete
evaluation; an empty count is never substituted for missing evidence.

Each condition names its basis digest and **as of recorded time**. This time can precede the phone's observation time and today's
deadline. Opening or refreshing the view neither advances that evaluation clock nor creates a record. The phone shows the
observation's age separately.

Choose **Open subject** to inspect the exact original condition beside a freshly read policy, declarations and exception
history. The detail retains occurrence identity, due and grace deadlines, completed and missed flags, exact result and proof
references, and every completion interval, including a withdrawn qualification. Operator preparation and linked asks remain
with their original finding, owner and basis. Acknowledgment neither completes the work nor removes its debt or release hold.
It lasts while the condition is unchanged: a newer basis from unrelated records keeps it, while a changed verdict,
disposition, evidence, exception, completion or linked ask returns the notice as unacknowledged.

Policy inspection offers **Refresh policy** and **Read context package**. Both recheck the connection and read current policy
authority and basis. The handoff reads the existing complete context package, then checks the policy basis and authority again;
if either changed during preparation, that package is discarded and another refresh is needed. The original subject, hash,
rule and occurrence stay explicit beside any newer history. The desktop route identifies the estate and runtime, exact policy
and subject, intended review, and why the full sources and proofs need desktop readers. Its package includes the runtime's
original material and reports any refusal.

This policy flow offers no phone approval, policy change, duty completion or record submission. Continue on the desktop and
refresh its authority and basis before reviewing or acting. Preparing context transfers no grant, records no acceptance and
does not claim a desktop opening or downstream effect. General decision flows described above retain their existing scope.
Use an updated runtime with POLICY-05 to receive the typed policy attention; older attention responses do not establish that
there are no policy conditions.

## Cached observations

The app keeps the last successful home observation and each work detail you opened in its own storage, separately for each
connection, estate, runtime identity, principal and device. The cache includes attention, work, products and communication
settings, policy attention, opened policy histories and prepared policy context. It contains no pairing code or signing key.
Clearing the app's cached observations removes those local copies; it changes no record, acknowledgment or running work on the runtime.

The [readable companion cache](#readable-companions) lives in memory and requires a runtime check before a page can be reused.

When the runtime cannot be reached, the retained view is labeled **cached**, with its observation time and age. Its age continues
to advance without sending requests. A detail that was never opened says it was not cached. Restored observations start cached;
opening the app checks the selected estate again. A refreshed home does not renew a previously opened work or policy detail's timestamp.
If app storage cannot retain an observation, Remote keeps that limitation visible; restarting cannot restore unsaved content.

Acknowledgment is disabled while offline and is never queued. Opening a cached detail and advancing its displayed age send
nothing. **Refresh** explicitly checks whether the runtime can be reached again. If an acknowledgment loses its response,
Remote says it was not confirmed and asks you to refresh its state; it never silently resends it. An unavailable observation says
nothing about whether work or attention exists.

Offline policy inspection retains the original basis, exact subjects, history and age. A policy history that was never opened
says it was not observed. Policy refresh and handoff preparation are disabled offline; no request or approval is queued. A cached
package and cached action list convey no current authority.

## Pairing a phone

On the machine running the estate's runtime:

1. Give the runtime a local-network address that the phone can reach, then start it:

   ```sh
   vericairn runtime configure --local-network 192.168.1.20:7443
   vericairn runtime start
   ```

2. Issue a pairing code for the person who will use the phone. The operator or a principal holding the `administer` scope
   runs this:

   ```sh
   vericairn devices pair --principal <principal> --by <administrator>
   ```

   The code has 16 characters, is valid for ten minutes, and admits one phone in at most five attempts: its request device and,
   where the phone can require presence, its presence device.

On the phone, enter the runtime's address, the code and a name for the phone, then choose **Pair**. iOS asks once whether
Remote may use the local network. The runtime proves its identity and its knowledge of the code; the phone creates its request
key and, where its custody can require presence, its presence key, and the phone asks for your presence once, so the presence
key can sign its own device record. The runtime records both devices for the same person and profiles, and admits both under
the authority of the administrator who issued the code. The presence device's record says whether the runtime verified the
requirement, and its admission names the request device it pairs with. If the runtime refuses either device, it records neither.
If the phone cannot make the presence key (an iPhone without a passcode, an Android phone without a secure lock screen) or you
decline the prompt, the phone pairs with its request key alone. A 0.9.5 runtime offers Remote 0.9.0 through 0.9.4 only a request
key, even if the phone has a secure lock screen. The connection pins the runtime's identity.

When you sign out from **Add estate** or **Preferences**, Remote returns to first pairing and hides the header Back and
**Cancel** actions. Android Back stays in first pairing.

From 0.9.5 (FIX-164), Remote pairs on Android. Before, it closed when **Pair** was tapped: .NET's TLS on Android ends the
process when it is given the local network's list of cipher suites, so an Android phone now offers none, the runtime chooses
from its own list, and the phone refuses any other suite before it sends any request. Neither of the phone's keys, the request
key or the presence key, could sign on Android either, which would have ended every pairing that got further. A pairing that
fails says why on the form, as does a code that is not one; an error Remote does not expect is shown on the form, or under the
connection line on the home, and Remote stays open.

A phone paired without a presence key can add one with an updated client. Open a decision and under **Add presence key**
enter a new code the administrator issued for the same person with the same command. The runtime must
prove the same identity and name the same estate and person before the phone makes the key; it then records and admits the
presence key as one more device of yours, under that code's authority. A code for anyone else is refused, and nothing is
recorded.

## Keys and custody

A paired phone holds a request key and, where supported, a presence key. Each key stays on the phone, with its own device
record for the same person describing custody and presence.

| Where | Request key | Presence key |
| --- | --- | --- |
| iPhone or iPad | `ios-secure-enclave`, presence `none`. The key stays on its device and is available while it is unlocked. | `ios-secure-enclave`, presence `declared`. Remote configures Face ID, Touch ID or the device passcode for every signature. The runtime cannot verify those access controls. |
| Android 11 or later | `android-keystore`, presence `none`. The key stays in Android Keystore, hardware-backed where the device provides it. | `android-keystore`, presence `required` and `presenceVerification: android-key-attestation` after verification. New enrollments require an approved Remote signer and an OS security patch no older than 12 months. An enrollment with the approved development signing key adds `developmentBuild: true`. The hardware requires an authentication token for each signature. |
| Android 8 to 10 | As above. | None: per-use authentication with the device credential needs Android 11, so the phone signs no decision. |
| iOS simulator | `file-owner-only`, presence `none`: the simulator has no Secure Enclave, so the key is an owner-only file in the app's storage. | None: an owner-only file cannot require presence, so a simulator build claims none and signs no decision. |

The request key signs requests and connection certificates without prompting. Starting in 0.9.5 (REMOTE-12), the runtime
verifies Android presence keys during pairing. It validates the certificate chain with Google's pinned attestation root keys
and certificate status list. It matches the leaf public key and the exchange's fresh challenge, and checks for hardware-backed
per-use authentication, a locked bootloader and verified boot. It checks the `com.vericairn.remote` package name and
the OS version and patch metadata reported by the platform.

From 0.9.5 (FIX-183), every signing certificate in the Android attestation for a new presence key must match one of
two SHA-256 fingerprints shipped by the runtime.

- Vericairn Remote release certificate, `sha256:e9c29327ae070e48dc78ff5708c8abf51745365cc462e676596c66f4f2a3af9a`
- Approved Android debug certificate, `sha256:c945e31c969021d7843298af7db187719760a66704431ad387d0344b3a2c2155`

A release changes the allowlist by updating these public certificate fingerprints in `AndroidAttestationApplication.cs`
and shipping the updated runtime. Use an updated Remote client when enrolling an app signed with the development key so
the client can sign the device record with `developmentBuild: true`. The signed admission evidence carries the same
marker. Status, `vericairn devices list` and Remote identify the development signing key on new enrollments.

At enrollment, the OS patch must be at least as recent as the UTC date 12 calendar months before the runtime's
current date. The attestation reports a month (`YYYYMM`), so the runtime uses the first day of that month.
`pairing.attestation-signer` identifies an unapproved certificate or a client signed with the development key that does
not support the marker. `pairing.attestation-patch` reports an older OS patch and names the phone's patch month. Earlier
verified enrollments keep their status under the existing evidence and revocation checks. The runtime can identify the
development signing key on those enrollments from the certificate digests in the signed evidence, so the same displays
can show the marker.

A failed check refuses the pairing. The estate keeps the verification method on the device record and typed evidence,
including the certificate chain, in the administrator's signed admission. The runtime rechecks that evidence and revocation
status when it lists devices and before a different device signs a prepared record. If the runtime cannot obtain a fresh
certificate status list, it does not report or authorize verified presence. A status-list request goes from the runtime to
Google without a phone or estate identifier.

On iOS, App Attest can establish app integrity and bind data to an app assertion. Apple provides no attestation for the
per-use access controls of the separate Secure Enclave signing key Remote uses, so the runtime reports the key as `declared`.
The runtime reports previously paired Android and iOS presence keys without verification the same way, and any device a
pairing admitted that states another presence custody: before 0.9.5 a pairing took the stated custody on the device's word.
Re-enroll such a device at the desk if it needs to sign as a presence device. Both kinds of phone
can still use their admitted request keys for authorized requests. The API continues to accept a requesting device's
signature on its own prepared record when that write is otherwise authorized. Remote uses a separate presence device for
decisions, acceptances and reviewed acts, which the runtime refuses for a `declared` key. A locally held `declared` key may
still prompt you before the runtime refuses the submission. Complete the review and sign on the desktop in Workbench or
use an eligible Android pairing. Simulator and CI builds observe no phone prompt.

To replace an older Android pairing, update Remote, obtain a new pairing code for the same principal and choose **Add**
on the Remote home screen. Enter the same runtime address and the new code, then choose **Pair**. The new connection replaces
the saved connection for that estate and principal. Confirm the new presence device is listed as `required` on the runtime,
then revoke the two old device ids. Check drafts tied to the old connection before replacing it. On an iPhone or iPad,
use the desktop signing route and keep the phone's request key for continued access.

Remote's connections are excluded from backups: a replacement phone pairs again instead of inheriting access. To retire a lost
phone, revoke both of its devices with `vericairn devices revoke <device>`. That erases no estate history. Enrolling a new
fingerprint or face on Android can invalidate the presence key, after which it signs nothing and the review keeps your words as
a draft; pair the phone again and revoke its old devices. Rotating a phone's key is not built yet; pair the phone again and
revoke the old devices.

## Building from source

The phone heads are in `src/Vericairn.Mobile.slnx`, not in `Vericairn.slnx`, because each needs its platform's workload:

- iOS: the .NET `ios` workload (workload set `10.0.401`) and exactly Xcode 26.6 on macOS. Later sets of the band carry the iOS
  27.1 bindings, which Avalonia.iOS does not build against yet.
  `dotnet build src/Vericairn.Remote.iOS/Vericairn.Remote.iOS.csproj` builds for the Apple-silicon simulator.
- Android: the .NET `android` workload (workload set `10.0.405`), an Android SDK and JDK 17.
  `dotnet build src/Vericairn.Remote.Android/Vericairn.Remote.Android.csproj -p:AndroidSdkDirectory=<sdk> -p:JavaSdkDirectory=<jdk>`.

### iPhone developer build

In Xcode 26.6, use a temporary iOS App project named `RemoteSigning` to let Xcode provision
`com.vericairn.remote` for the unlocked, trusted iPhone with Developer Mode enabled. Set `IPHONE_UDID` and
`DEVELOPMENT_TEAM` in your local shell to the device identifier and the operator's Apple Development team.
Run this from the directory containing `RemoteSigning.xcodeproj`:

```zsh
xcodebuild -project RemoteSigning.xcodeproj -scheme RemoteSigning -configuration Debug \
  -sdk iphoneos -destination "platform=iOS,id=${IPHONE_UDID:?}" \
  -derivedDataPath "$PWD/SigningBuild" -allowProvisioningUpdates -allowProvisioningDeviceRegistration \
  CODE_SIGN_STYLE=Automatic "DEVELOPMENT_TEAM=${DEVELOPMENT_TEAM:?}" \
  PRODUCT_BUNDLE_IDENTIFIER=com.vericairn.remote build

remote_profile=$(security cms -D -i "$PWD/SigningBuild/Build/Products/Debug-iphoneos/RemoteSigning.app/embedded.mobileprovision" \
  | plutil -extract UUID raw -o - -)
```

From the Remote source root in the same shell, build for the device. The .NET iOS workload uses the development profile
Xcode selected for that team and bundle identifier. The device restore may update the dependency lock in the build copy.

```zsh
dotnet build src/Vericairn.Remote.iOS/Vericairn.Remote.iOS.csproj -c Release \
  -p:RuntimeIdentifier=ios-arm64 -p:RestoreLockedMode=false "-p:CodesignProvision=${remote_profile:?}"
```

The signed bundle is `artifacts/bin/Vericairn.Remote.iOS/release_ios-arm64/Vericairn.Remote.iOS.app`.
Keep the temporary signing project, team and provisioning details local.

From 0.9.5 (CI-12), continuous integration builds both heads in the merge queue's full gate, which every change passes
before it merges, rather than on each pull request: iOS on macOS, Android on Linux. Installing on a real iPhone needs
your own Apple signing; Remote is not distributed through the App Store or Google Play.

## Limits

- No real-device qualification is recorded; simulator and CI builds prove neither, including the presence prompt on iPhone and
  Android.
- Pair on the runtime's local network. With a relay configured, Remote tries that local address first and uses the
  relay when that address does not reach the paired runtime. The path Remote's client takes appears beside the connection state
  on Home and Nodes. A successful check over either authenticated path renews a 24-hour ticket once eight hours have passed since
  issue. If the ticket expires while the phone is disconnected, return to the runtime's local network to renew it.
- A device paired without the relay profile must pair again on the runtime's local network to use the relay. Revocation closes
  the device's relay path. A revoked device away from the runtime's local network sees **unavailable**.
- The shared libraries are not trim-safe yet, so the phone apps trim only the platform's own assemblies.
