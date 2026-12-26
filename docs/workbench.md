# Workbench

`vericairn-workbench` is the desktop: a client of the daemon through the SDK and the runtime's manager, never its host. It opens no live store and evaluates no authority; estate state comes from the runtime's responses, rendered with the same state language as the command line (the golden file at `docs/state-language.json`, checked by tests against the presentation library and the runtime's own strings). The shell also shows separately labeled machine-local release information.

This guide describes Workbench in 0.9.7. It covers cancelable client commands, readable companion views,
and release submissions with an exact commit, expected product hash and visible policy holds. It covers the
stops of the estate's runs and its history line from 0.9.2, plus presence prompts and work proposed for a goal
from 0.9.3. In 0.9.4, Workbench added timed steps, decision steps, presence sessions and the operator act.
In 0.9.5, it added run exposure in Goals, paired connections and desktop tasks from Remote. From 0.9.6 (FIX-204),
the activity log names the device and shows that the action waits for the person's presence there, using the runtime's own words.
From 0.8.2
(FIX-39), a record stored while its companion publication was interrupted keeps its identity beside the
recovery action in the assignment, review, acceptance and document-review views.
From 0.9.7 (FIX-205) it also covers the target bar's record box kept in view, closable tabs and the flow revision on the Goals workspace, and gives every shortcut in its macOS form, with Cmd.
It retains UPDATE-01's release notices and FIX-22's compact current attention. The shared runtime includes FIX-19's independent worker repositories,
FIX-20's command-audit corrections and FIX-21's concurrent TLS certificate preparation and diagnostics.
Workbench retains the qualification and control limits below.

Optional charter signatures do not waive record-specific requirements. Policy and writing changes,
duty results/reviews, strict generated declarations and the operator one-step action still require
their admitted signatures and exact authority.

## Release notices (0.7.3)

The shell discloses a check for newer published Vericairn releases, including before an estate is open.
At opening and while it stays open, Workbench shares the CLI's cache and limit of one unauthenticated
GitHub request per rolling 24 hours, including failed attempts. The request sends no identifiers,
installed version, estate data or usage telemetry. Network failures are silent and retain cached
knowledge; drafts and prereleases do not count. The check reaches only GitHub, ignores system proxies
and disables cookies, credentials, redirects and trace propagation. It runs asynchronously without blocking the UI.

A newer-release notice gives its version, release-notes link, NuGet tool command, archive download page
and estate upgrade command. Nothing installs or upgrades automatically. Disable requests for both clients
with `vericairn updates configure --enabled false` (or `dotnet vc updates configure --enabled false`).
Use `--enabled true` to re-enable, or omit the option to show the setting. Both clients read the same
machine-local setting under the Vericairn home before checking; cached notices can remain when disabled.
The setting is reread at Workbench's next hourly check or when it is reopened. See the
[operator guide](operator-guide.md) and [installation guide](install.md#release-check-and-upgrades).

## What exists

- The shell (WB-01): primary navigation on the left (Home, Work, Goals, Products, Releases, Runtime, Records), documents in the center as tabs, the inspector on the right, the activity log at the bottom, the target context on top (estate, pinned release, runtime state, the acting principal by its current name with the device the runtime signs with, freshness) and a status line. Panels resize with splitters and hide, show and reset with keyboard alternatives; the layout is a per-user preference saved under the Vericairn home.
- First run and returning user: open an estate's root (recent estates are remembered); a directory without `estate/manifest.json` is refused and nothing is created; when no daemon answers, Workbench starts one through the command line beside it, waits for that command to finish (never for the end of its output, which 0.3.0 did and so never opened the estate on a first launch), and reconnects.
- Home: attention items of the six kinds, derived from the status document and, from 0.6.0, from what waits on each principal (`GET /v1/asks`), each with why it matters, its state, freshness and the next action; selecting explains, Enter opens the subject. A result awaiting review opens in the review workspace. In 0.7.3, shared compact attention items retain exact source references, current state and an inspection command. Each delivered ask, at most three a principal, opens its full recommendation, alternatives and no-answer consequence; the item also names the number waiting behind the delivery. Enter on an ask opens the Goals workspace of its goal, or the ask's record when it names no goal; acknowledging or dismissing it answers nothing, since an ask is answered by a decision of the principal asked. From 0.9.2, the stops of the estate's runs follow, as canonical status gives them, as of its newest record: each step that waits on a person, why, on whom and how it reaches them; a reserved step's command shows in the Goals workspace, a live read ([stops](operator-guide.md#stops-and-their-surfaces-092)). From 0.9.4, the due times of the runs' timed steps follow, each with when it is due and why, its timing, zone, deadline and a missed-time rule it took, as canonical status gives them, before the step runs. From 0.9.4 (PROC-19), the decisions of the runs' decision steps follow, who decided each path, a rule, its default, a deadline, an agent or a person, when and why, with the evidence or the records a rule read by hash, or that a step waits on its decider, as canonical status gives them. Below them, the progress summary: one row for each section of the progress report the runtime renders (`GET /v1/progress`), where the estate stands, the work orders by state, the published releases, what comes next, the next eligible work and what waits on the operator, each counted from the report and worded in the state language. Enter on a row, the button below the rows or Ctrl+Shift+P (Cmd+Shift+P on macOS) opens the whole report, every line naming the records it rests on; F5 refreshes the summary and the open report in place. A report the runtime does not give is shown as unavailable, never as empty. From 0.9.2, below the last human observation, the history line, in the words `status` prints: whether the estate has adopted history checkpoints, its heads by the sixteen hexadecimal digits `estate check --expect` accepts, how many records they witness, the unwitnessed tail and the standing problems ([history checkpoints](operator-guide.md#history-checkpoints-092)).
- Goals workspace (Ctrl+Shift+G, Cmd+Shift+G on macOS, or Goals in the navigation), from 0.6.0: the estate's goals with their status, and for the one selected its objective, who sponsors and accepts it and whether it is ready, its conditions with their current verdicts (met, not met or unknown here) beside the current evaluation's, its plan and steps with the principal each reaches from the runtime's machine or what holds it (`GET /v1/goals/{id}/next`), what comes next, spend against its budget from the agent-run ledger with the runs in flight and why a new run would be fenced, its asks with the recommendation first, and its evaluations; from 0.9.2, for a run of a flow, its stops as the goal view gives them, each with why it waits, on whom, how it reaches them and a reserved step's exact command, and from 0.9.4 each timed step's due time, read now, and each decision step's decision, who decided what and why (PROC-19); from 0.9.7, for a run of a flow, the flow revision it runs, by id, version and hash, and available settlement details for done steps (FIX-205, [below](#tabs-the-record-box-and-the-flow-revision-097)). The workspace shows them and decides nothing, as it takes no step: a person decides with `vericairn goal decide`, or through the API. From 0.9.3, when the goal's plan says `sponsor-approves`, the work orders proposed for it that wait for the sponsor's approval are listed apart from its steps, each with who proposed it and the command that approves it, and home shows each as a decision needed, waiting for the sponsor. The page shows and never acts: it activates, accepts, funds and answers nothing and takes no step, which use the CLI or API under their authority rules (`vericairn ask` only reads; a decision record answers an ask); Workbench never does any of them for an agent. F5 renews it in place.
  From 0.9.7 (FIX-222), a live run's Goals workspace shows the waiting placed work from goal next once per step instance.
  Each row gives the order's evaluated state, a clearing action, and the next actor when authorized at the time of the read.
  If a signed-history closing refuses the root operator's proposed acceptance, the actor is unknown.
  Current acceptances count toward the step's verdict and stay out of the list. Retired placements can appear when they
  exceed a maximum or can enter the state needed by a minimum. Refresh reevaluates timing and authority. Rows clear when
  a step settles or switches off, or the run ends. A step can remain unmet with an empty list.
- Acting principal: chosen among the admitted devices held on this machine (the target bar's chooser), or named with `--as` for a principal whose device the runtime holds. Without a selected device or explicit `--as`, write surfaces request an acting principal. An explicit `--as`
  without a held key is labeled as unsigned or refused when the estate's signature policy can be read. If that
  read fails, the acting line says the signing policy details are unavailable and still shows any principal
  details it could read. The runtime decides whether the requested write is permitted.
- Products: the product records with their editions and surfaces. Projects are not a record type of either record format; the page says so instead of inventing them.
- Work order pages: the brief (key, title, kind, intent, exit question), the assignments with their attempt counts and latest results, the observation, and the actions that start the loop (assign, review the selected result, compare with the earlier revision). Open one by key or id with Ctrl+G (Cmd+G on macOS).
- Assignment pages: the brief as delegated, the assigning note, and the attempts with their workspace, note and result (outcome, summary, state); Enter or a double-tap on an attempt opens that attempt's result for review. **Review the latest result** opens the latest result regardless of which attempt is selected.
- Assignment composer groups the brief's fields, with one entry per line for lists. **Send the assignment** takes the work order, contributor, brief and note as they stand when you press it. The runtime validates and signs the request and the composer shows every finding in a refusal.
- Result inbox (Ctrl+I, Cmd+I on macOS): the results awaiting review across the estate, each a claim to inspect; Enter opens the review workspace.
- Presence prompts (0.9.3): while a review, an acceptance, an assignment, a document review or a release submission or observation is sent, Workbench follows the runtime's presence notices (`POST /v1/presence/prompts`). When the record is signed with a device that needs its owner's presence, the activity log shows every record the action will sign before the first prompt, and each prompt's `Signature k of n: <what it signs>` line also shows in the status line, as the system dialog's reason says it; the log ends with how many were signed. Nothing shows for a record signed without presence, or by a daemon of an earlier release ([presence prompts](operator-guide.md#presence-prompts-announced-and-counted-093)). From 0.9.4 each prompt's line ends with the record's short hash, and an action the runtime signs under a presence session, one check for a list it announces, shows that list in the activity log as the command line does: read from the terms the runtime hands the helper, with the action as the terms name it, counted and summarized by Workbench itself. Every line taken from the runtime's own words (each prompt's and signature's line, the descriptions of the list's entries, a renewal's reason, how many were signed) begins with `runtime:` and is shown in a style of its own in the activity log and the status line, with control characters shown escaped, so it cannot pass for a line Workbench derived. When the check is asked, the status line shows the fingerprint the system dialog should show, which Workbench computes from the check's nonce and the list's terms, and only for a list it read before the nonce; otherwise it shows a warning in its place, and the dialog is to be declined unless you asked for exactly that action. Each signature under the session then shows in the status line as it is made, `runtime: Signature k of up to n, under the session's check`, and the log ends with how many were signed with how many checks ([presence sessions](operator-guide.md#presence-prompts-announced-and-counted-093)).
- Operator act (Work → Operator act: ready items) offers the same reviewed list as `vericairn operator act --ready` from 0.9.4
  (OPS-24). It shows what each signature records, its exact subject and basis, the authors, outcomes, independence and exact
  hashes of an acceptance's reviews, and an ask's recommendation by hash. An answer or an action request starts chosen to sign.
  An acceptance starts waiting until you choose **sign**. Choose **wait** to leave an item waiting, or **dismiss** with your reason
  for a request. From 0.9.7 (FIX-221), publication requests show their intended destinations and start waiting. You can dismiss
  them here or record them as done with their observed links through `vericairn operator act` on the command line.

  Review the act as shown, confirm it, and choose **Sign the act**. Workbench sends the whole list with your choices to the runtime.
  It refuses the act if any item or the list changed. The runtime signs only the chosen records on your own device and stores
  them together.
  Where presence sessions apply, the `operator act` session asks for one presence check per announced list of up to 16 exact records.
  The activity log and status line show the lists. A change to a choice, a dismissal reason or the stake clears the confirmation.
  The refusal or receipts appear below the act, and Workbench refreshes the list afterward.
- Review and decision workspace shows the exact result, including outcome, summary, outputs, evidence, checks, limitations, unresolved effects and next step. It shows reviews on record, a review draft with an outcome, summary and findings, and an acceptance draft whose basis is the checked reviews. Send captures these fields when you activate it. The request is pinned to the exact subject, runtime and acting principal. If the target or principal changed, Workbench names the original and current targets and principals. Select the intended runtime and principal, then reopen the subject. If the same runtime was started or connected again, open the subject again. A refusal in the open review tab keeps keyboard focus during automatic progress refresh. If that poll fails, its explanation appears beside the refusal, even with Activity closed, and clears when a poll succeeds. The bar shows the selected principal immediately. If the review depends on an acting role Workbench could not read, use Refresh (F5) and reopen the subject before sending the review. Workbench reports a signature when it can read one on the stored record.
- After a review, acceptance or assignment receipt, Send is off for that form until you change it. Going to another tab and back, a refresh, or a list that is read again changes nothing in a form and never turns Send on. An edit made while a send is on its way counts when the form no longer holds what was sent. If Send has the keyboard focus when it turns off, the focus moves to the receipt. Reopening the subject while its tab is kept shows the latest receipt. If you changed anything in the form after that send, the form comes back whole, as it stood on the open page: its words, outcome, findings, checked reviews, contributor, brief and note. If you changed nothing, it comes back empty, and Send stays off until you change something. A checked review that is no longer on record as you checked it is named below the form, and **Send the acceptance** stays off until you change the acceptance. A contributor that is not in the list is named the same way, and **Send the assignment** stays off until you choose one. The same draft and receipt carry over when you reconnect to the same paired entry or open the same physical checkout and live store through another path, including a directory link.
- An unknown send outcome keeps the uncertainty notice and holds Send, including when you reopen the subject. **Check the subject** can report a failed read, changed facts or a withdrawn subject while keeping that notice and hold. A later manifest read failure on the held connection leaves the draft and hold in place. If a new connection cannot confirm the checkout and store, a hold that may belong to the subject remains in effect. Look for the submitted record on the exact subject in the original estate. For an assignment or work result, run `vericairn work observe <work-order>` there. For any other subject, list the current records of the sent type. The command line has no such list: use the `records_list` tool of the original estate's [agent server](mcp.md), which an agent connected to it can call for you, or `GET /v1/records?type=<type>` on its runtime. Inspect matching records with the same server's `record_get` tool, or with `vericairn records show <record-id>` on the command line, and compare the subject ID, hash and words. The notice names this guide for these steps. If you confirm it was not written, copy any unsent words from your open tabs, restart Workbench, and reopen the subject to enter your draft again.
- Prepared actions: a draft is pinned to the subject revision and to the facts on record about it when it was prepared; checking it again (Check the subject, or any send) re-fetches both and reports reusable (nothing changed), needs review (new records about the subject appeared and the draft is kept) or withdrawn (the subject was superseded or is gone and the draft stays readable). Checking the subject makes no submission. If the final review list differs from the one the tab showed, Workbench shows the changes and keeps the draft for you to reconsider. An unreadable list stops opening, reopening or sending and moves keyboard focus to the explanation. Only the tab's own written record is added to its preparation. Workbench sends immediately after its final review read and, after the write answers, flags reviews that arrived while the request was on its way or reports that later reviews could not be read.
- Comparison views: a record beside the revision it supersedes, with the line difference between them; the raw sides stay readable.
- Runtime workspace (Ctrl+Shift+U, Cmd+Shift+U on macOS): the daemon's state, where it is, what it reports about itself, start and stop, the install plan, and install and uninstall of the per-user service through the command line beside Workbench; the plan is shown before either is possible. The daemon's state is always in the target bar.
- Release workspace (Ctrl+Shift+E, Cmd+Shift+E on macOS): a provider's intent-then-effect flow through the same runtime operations the command line uses (`POST /v1/releases/submit` and `observe`). The provider list is what the runtime can reach (`GET /v1/providers`); the product's declared provider is selected. For a product that declares none, or one the runtime cannot reach, nothing is selected and no setting field is shown until the person chooses, also when the person switches to it from a product whose provider was selected. The form shows one field per setting the selected provider declares, filled with the product's declared values. An empty field uses the provider's default, which its label names. For GitHub Actions dispatch from 0.9.7, supply a reviewed protected `refs/tags/<name>` in the form or the product's declaration even if the label shows a `main` default. Submit records the intent before the dispatch, observe records the run's outcome, the candidate with every distributable by hash and later the observed publication, each destination shows preparation, submission, external review and observed availability separately, Enter on a destination opens its candidate in the review workspace for acceptance at its exact hash, and the operator's manual publication command is shown and never run. A second submission under the same identity is refused exactly as on the command line. From 0.8.0, enter the prepared exact commit in the Commit field. The request carries that commit and the product hash captured when the product was loaded; a stale product requires closing and reopening the release workspace and preparing again. Format 3 also requires the acting principal's admitted held signing device. The response displays every policy hold and its basis, plus commands to inspect retained release evidence. Tag and ruleset reads can precede a protected-tag refusal. From 0.9.7, the current operator uses **Open exact release recovery** to review the retained material on the dispatching runtime and **Resume the approved release** for a presence-approved stop with verified non-dispatch. Use **Reconcile the original release** when a held release may already have been dispatched. From 0.8.3, Check submission (nothing recorded) runs the same admission as `release submit --check` (`POST /v1/releases/check`) and shows every objection with its next action, without presence, intent, signing or dispatch.
- Documents page (Ctrl+Shift+D, Cmd+Shift+D on macOS): each declared living document with its state (current, due at its level, or unavailable), every trigger newer than its latest clearance, and that clearance (`GET /v1/documents`). A review of the selected document is sent with Ctrl+Enter (Cmd+Enter on macOS; `POST /v1/documents/{id}/reviews`): the outcome, what was checked, a commit for a document of another repository, and findings. The runtime reads the content, records what the review answers and runs the declared checks; the page decides neither independence nor clearance, and a refusal shows every reason.
- Keyboard-only: every request of the open document is sent with Ctrl+Enter (assignment, review, release submission, document review) or Ctrl+Shift+Enter (acceptance, observation), Cmd+Enter and Cmd+Shift+Enter on macOS; Ctrl+Shift+A (Cmd+Shift+A) opens the composer for the open work order; opening a workspace with its shortcut (Ctrl+Shift+E, U, D or A; Cmd+Shift+E, U, D or A on macOS) lands the keyboard in its first field, and Tab moves through the form.
- Theme: the brand's token contract is bound in one resource (`Theme.axaml`): eight color roles in light and dark variants, four type roles, three scale roles and two motion roles. The first values were adopted on October 14, 2026 (design/brand.md revision 2): Inter for title, heading and body and JetBrains Mono for identifiers, both bundled under the SIL Open Font License, one accent blue, one attention amber used only for the attention kinds, neutral surfaces and outlines. The probe measures the contrast ratio of every pair the roles form in both variants (text and muted text on the surfaces at 4.5 or better, outlines at 3 or better) and reports it beside the target sizes. The mark and the wordmark (`brand/`) appear on the arrival page; the shell binds roles, never values.
- Records: open any record by id, typed in the target bar's record box (Ctrl+G, Cmd+G on macOS) and Enter.

## Standing proposals in Goals (0.9.7)

Select a proposed standing goal in Goals (Ctrl+Shift+G, Cmd+Shift+G on macOS). The **Standing proposal preview** shows its
triggers, occurrences, caps, and each effect with its required grant or operator request. Grant
availability and any request come from the same preview as `vericairn goal due`. The preview stays
visible when the standing agent is held and the goal is still proposed.

## Run exposure in Goals (0.9.5)

The Goals workspace shows previews for steps with a current route to act and the latest recorded run
per step. A card gives the verdict, counts and examples of holds, reads and sends with their sources,
and a bounded list of the exact reviewed hand-offs. The launch card is an unprobed preview. Supply the
intended repository and configuration to `goal step --check` for the admission verdict based on current
records. Admission itself probes the launcher.
A settled run's card shows the recorded intent facts and retained audit signals. If the reading interval
is still open, it shows that and the worker installation when known.

Use `goal next <goal> --exposure-step <step-or-run-id>` to inspect the paged facts behind a card.
Continue with the reported `--exposure-offset`.
[Full step check](holds-reads-sends.md#preview-and-act-on-a-refusal)

## Tabs, the record box and the flow revision (0.9.7)

From 0.9.7 (FIX-205), after the operator's own run of Workbench on macOS:

- The record box stays at the right of the target bar, 300 units wide, or 200 in a narrow window, so Cmd+G (Ctrl+G on Windows and
  Linux) lands in a box in view at any window width; type a record's id, or a work order's key, and press Enter. Beside it the
  context takes two short rows: the estate, its runtime and its pinned release, then the acting principal's chooser, who acts and
  the freshness. Shortened labels that retain a pointer target show their full text on hover. A later label can have zero width
  and no hover target. For example, a long acting line can leave no room for freshness at 720 by 480.
- When a local principal is named with `--as` and has no admitted device held here, its name comes before the write disposition.
  With a long name, the write disposition can be clipped. Tab from the acting chooser reaches the acting line before the record
  box. Focusing the acting line puts its full text in the inspector (Cmd+3 or Ctrl+3 focuses the inspector). The acting line’s automation name
  also contains its full text. The native macOS announcement check is pending.
- Center tabs expose their title and the name `Close <title>` on their × control to assistive technology. The native macOS
  announcement check is pending. Hover a shortened title or its close control to see its tooltip. Tabs scroll in one row.
  The center keeps at least 120 layout units across, including a 24-unit ‹ button, a 24-unit › button and room to show the
  selected header with its complete close control. Use the buttons to reveal more tabs. When visible side panes would use
  this space, Workbench fits their widths proportionally and restores their requested widths when the window widens
  enough. The side splitters stop at the same reserve. Dragging a pane to zero keeps its last positive saved width. While an
  estate is open, Workbench reserves 60 units of center height, so documents beside Home get at least 40 units for the full
  38-unit strip and its pointer controls. Opening the estate picker with Cmd+O (Ctrl+O) keeps the existing tabs above a separate
  scrollable picker, with at least 72 units reserved for the picker while the estate is open. The path field takes focus. When
  an open is canceled with Escape or stops on a failure such as a timeout, the picker stays open below the tabs with both
  reserves. The path field then holds the root that was being opened, and the status line names what stopped the open and
  says to choose Open or press Enter there to open it again. Workbench fits Activity into
  the remaining height on restore, resize and when the picker opens or closes. The bottom splitter stops at the combined
  reserve. Fitting leaves the preferred Activity height available when there is room again.
  Headless pointer checks cover the default panes at 1200 by 800 and 720 by 480, requested widths of 332/320, 350/350 and 340/330
  at the minimum, both side splitters dragged inward, and a saved 350/350 layout reopened at the minimum. With default side
  panes, they also cover saved Activity heights of 260 and 400 on shrink to 720 by 480 and on reopening at that size, and an
  upward drag of the Activity splitter at the minimum. At that size a real pointer click closes the Progress tab beside Home
  while the picker is open. Two combined saved-pane checks reveal and close 32 tabs by pointer with the picker open. At both
  sizes, after a first open canceled with Escape and after one that timed out, a real pointer click closes a Progress tab
  opened beside the picker, and opening the estate again closes the picker. The tests verify that preferred sizes return in
  the larger window.
  With focus on a tab, Left Arrow and Right Arrow select neighboring tabs and bring them into view.
  Cmd+W (Ctrl+W), or **View → Close the open tab**, closes the open one.
  The tab beside it opens, and the keyboard stays in the tabs. Closing sends, records
  and cancels nothing: a draft that was not sent goes with its tab, and an effect the session could not confirm stays in the
  reconciliation notice under the status line until its original operation is reconciled; the activity log says so when such a
  tab closes. If a review, acceptance or assignment has an unknown outcome, reopening its subject in the same session keeps the retry hold.
  Once no tab is left, Home's summary returns.
- A document opened while Home is selected, from an attention item or by its shortcut, shares the center with Home's summary: the
  documents take two thirds and Home's summary scrolls in the top third, where before a busy Home could leave the document no
  height at all. Cmd+2 (Ctrl+2) then focuses the document. Hand-over and resume, communication settings and the operator act are
  the exception: as before, they move the navigation to Work and take the whole center. Home's summary scrolls whenever it is
  taller than the center. In the headless check at 720 by 480 with the default panels and the picker closed, 41 of the documents'
  79 units are available below the strip.
- For a run of a flow, the Goals workspace names the flow revision the run pins, its id, version and hash, which `vericairn goal show`
  prints as `Flow: <id> <version> (<hash>)`, and adds that the run is complete once it is, or why it is not run here.
  Only done steps can show a settlement line. A decision step uses its decision record when the position includes one,
  with its result as the fallback. A review step omits the result. Other steps use their result. The step's review
  takes precedence over the decision's review. The line gives each record's ID and includes its hash when the position
  supplies one. Without a record reference, the line shows the first nonempty reason. The line is omitted when no
  reason is supplied or the first nonempty reason is `done`.
  A revised result leaves the approval of the earlier one unsettled until it is approved again. The IDs can be selected and copied
  into the record box.
- On macOS the menus show each shortcut with Cmd, and the [keyboard](#keyboard) table gives both forms.

Headless tests check the target bar at 1200 by 800 and 720 by 480, the acting line and its keyboard route, and the Tab order of
the bar. At both sizes they reveal and close every tab in a twelve-tab strip by pointer, check that it stays one row tall,
and check that the selected tab comes into view after opening, keyboard selection, and closing its neighbor. They also check
each tab's accessible name, Cmd+W, Ctrl+W and the View menu's item, closing a tab with an unconfirmed effect, the center shared
with Home, and the Goals page's flow revision and settling records.
They do not establish the native desktop: a native check on macOS is observed by a person and recorded per cell in the platform
obligations, as for the rest of Workbench.

## Readable views (0.8.0)

**Work → Readable views**, or Ctrl+Shift+V (Cmd+Shift+V on macOS), opens the installed
record collections and manifest. Select a collection and press Enter. Opening a
record by id shows its readable rendition beside the exact source envelope;
work-order, review and release pages also provide explicit exact-source buttons.
The Documents page opens its selected declaration's generator. For a retained
software source, supply the exact Commit in that page; no clone-head fallback is used.

Every view shows its snapshot or source commit, input and rendition hashes,
currentness, completeness and page. Source rows label each exact identity, hash,
path, repository, recorded time and lineage. They have complete accessible names;
Enter on a selected record opens that exact revision. Tab reaches the basis,
refresh and page controls, read-only text and source inspector. Reading grants no
review or acceptance, and the guidance directs edits to the authoritative source.

F5 and **Refresh current access and basis** renew permission and collection
selection. Exact item revisions never follow successors. Page buttons retain the
same snapshot and return unavailable when it has changed. A successful refresh
shows a bounded line comparison and the earlier rendition with its own historical
basis. If a comparison exceeds its bound, both complete observed renditions remain
available in separate tabs. A failed refresh, disconnect or access refusal clears
the cached rendition, earlier text and source details and labels freshness unavailable.
If the renderer alone is unavailable, Workbench can still show the exact record
inspector after a separate successful runtime source-access check; it keeps the
readable rendition labeled unavailable.

The reader is a selectable text view with explicitly labeled source rows. Native
screen-reader and desktop keyboard qualification must be observed on each platform;
compilation or headless tests alone do not establish it. The API's Internal-only
projection and local-inspector boundary apply unchanged. See
[readable companions](readable-companions.md) for source and output contracts.

## Personal communication (0.7.0)

Estate → Communication settings opens the recipient, scope and five fields.
Refresh the selected scope to see recorded values, inheritance, revision ids,
hashes, authors, adoption basis, freshness and conflicts. The status, decision,
result and handoff previews use the same examples as the CLI. Save writes as
the selected acting principal; changing another person's setting requires
their explicit delegation. Reset writes a revision with inherited values. A
stale editor retains its draft and reports the conflict; it never overwrites
the other device's change. Estate defaults require estate administration.

Home's current status uses the selected person's effective status depth; an
agent selection uses estate defaults and invents no personal preference.
The adjacent depth chooser changes that status view only and writes nothing.
Work briefs identify the recipient, sources and freshness. Review and handoff
pages change their explanatory lead while keeping the complete original
record or package. Home's periodic refresh filters optional agent claims by
frequency; opening a report explicitly still shows every claim. Required
decisions, failed or unknown checks, blockers, uncertain effects, incidents
and exhausted budgets remain in attention at every frequency, including
`none`. [Required attention](required-attention.md) resolves from current records:
accepted or succeeded results, resolved reviews and settled operations leave the
list, and ordinary `after` ordering does not enter it. Opening a review notice goes
to the reviewed subject. Unavailable settings and attention sources are labeled
explicitly; an undecidable item stays unknown.

Assignment pages and their result reviews read the exact assignment override
for the selected person. Opening another assignment reads its own scope. An
assignment from another work order is unavailable for that work brief, and
full presentation remains visible.

No presentation choice changes a draft's pinned hash, permission, acceptance
or exported handoff bytes. [Remote](remote.md#what-this-build-does) shows communication settings read-only.

## Keyboard

On macOS every shortcut takes Cmd where Windows and Linux take Ctrl, and from 0.9.7 the menus show it so (FIX-205); F5, Enter,
Escape and Tab are the same everywhere.

| Action | Windows and Linux | macOS |
|---|---|---|
| Focus the navigation, the documents (Home's attention list when Home is selected and no tab is open), the inspector, the activity log | Ctrl+1, Ctrl+2, Ctrl+3, Ctrl+4 | Cmd+1, Cmd+2, Cmd+3, Cmd+4 |
| Toggle the navigation, inspector and activity panels | Ctrl+Shift+L, Ctrl+Shift+R, Ctrl+Shift+B | Cmd+Shift+L, Cmd+Shift+R, Cmd+Shift+B |
| Reset the layout | Ctrl+Shift+0 | Cmd+Shift+0 |
| Focus the estate path | Ctrl+O | Cmd+O |
| Focus the record box, for a record id or a work order's key, then Enter | Ctrl+G | Cmd+G |
| Close the open tab (0.9.7) | Ctrl+W | Cmd+W |
| Result inbox | Ctrl+I | Cmd+I |
| Release workspace | Ctrl+Shift+E | Cmd+Shift+E |
| Runtime workspace | Ctrl+Shift+U | Cmd+Shift+U |
| Documents page | Ctrl+Shift+D | Cmd+Shift+D |
| Readable views | Ctrl+Shift+V | Cmd+Shift+V |
| Progress report | Ctrl+Shift+P | Cmd+Shift+P |
| Goals workspace | Ctrl+Shift+G | Cmd+Shift+G |
| Hand-over and resume | Ctrl+Shift+H | Cmd+Shift+H |
| Assignment composer for the open work order | Ctrl+Shift+A | Cmd+Shift+A |
| Send the open document's request, then its second request | Ctrl+Enter, Ctrl+Shift+Enter | Cmd+Enter, Cmd+Shift+Enter |
| Refresh | F5 | F5 |
| Open the selected item | Enter | Enter |
| Return focus to visible navigation with a keyboard focus indicator, or cancel a request in flight | Escape | Escape |

Enter opens the selected item: an attention item, a row of the progress summary, an inbox row, an assignment, an attempt's result
or a release destination's candidate. The Estate, Work, Runtime and View menus carry the same actions, and every pointer
arrangement has one of these.

## Running it

Workbench continues to ship in self-contained archives with `vericairn` beside it. The `dotnet-vc` NuGet
tool, available for a version after its publication workflow succeeds and invoked as `dotnet vc`, installs the command line only; it does not install Workbench or replace
that companion executable. See the [installation guide](install.md).

```sh
vericairn-workbench --estate <estate root> [--as <principal id>]
```

`--as` names the principal Workbench writes as. The selector in the target bar then shows that principal's admitted device held on this machine, the one the runtime signs its records with, and choosing another device in the selector makes that device's principal the acting principal. When the named principal has no device held here, the target bar says so: its writes are refused where the estate or record type requires signatures. Unsigned authoring remains available only where both permit it; admissions from format 2 and format-3 policy, duty and generated-declaration actions keep their mandatory signature rules. (Release 0.3.1 showed such a principal under its first revision's name beside the first device held on the machine, whoever's it was; the records were still authored and signed correctly.)

The command line is found beside the executable, through `VERICAIRN_CLI`, or on the path; Workbench uses it to start and stop the daemon. The accessibility probe measures every focusable target of the shell at compact density and writes an observation for the platform obligations:

```sh
vericairn-workbench --probe <file.json> --cell "macOS native" [--virtual] [--estate <root> --open products|inbox|release|runtime|goals|<work-order key>]
```

With `--estate` and `--open`, and a daemon already serving the estate, the named workspace is open when the measurement is taken, so each screen's targets are measured on the native desktop, not only the shell's.

## Limitations

FIX-13 in 0.7.2 reduces first-screen work: status and progress observations are reused, startup avoids a
duplicate refresh, and the runtime caches envelope parsing and hashes only while the original bytes are
unchanged. Loading still checks record semantics, signatures and authority; opening validates every record
once. First-screen API reads are bounded independently of the number of records, but large estates can
still take time. Allow loading to finish before treating an absent page as empty. Headless tests establish
neither a fixed startup-time bound nor native desktop responsiveness qualification.

Keyboard-only journeys of the work loop, release flow, Goals workspace and progress report have headless tests in the three-platform workflow; a native keyboard-only run with a screen reader needs a person on each desktop and is recorded per cell in the platform obligations, as are the accessibility measurements. Workbench ships as an unsigned developer build per platform beside the command line, with no bundle, installer or signature. Projects wait for the record format to define them. The comparison is a line difference of canonical JSON, not a field-aware merge. Docking is panel placement with keyboard alternatives, not free drag-and-drop of every panel. The probe's `--open` has no value for the Documents page, the review workspace or the composer, and when no daemon answers yet a probe run can measure before the named workspace is open, so start the daemon first.

From 0.9.5 (REMOTE-07), the opening screen
also lists connections already paired on this machine and shows the selected connection's direct or relayed path.
Configure and pair through the command line. See
[Pairing and connections on the command line](api-v1.md#pairing-and-connections-on-the-command-line). The Goals workspace is a read view, with no worker launch or stop controls. Workbench has no context-allocation
editor, pinned-original retrieval control or harness-qualification form. Required context failures remain visible
in its work and assignment routes; all recorded review findings and check explanations remain available at every
depth. The [communication qualification report](communication-qualification.md) records the tested journeys and
separates them from deferred model, tokenizer, template and native-desktop qualification.

## Hand-over and resume (HANDOFF-01)

Open **Work → Hand-over and resume**, the Home button, or Ctrl+Shift+H (Cmd+Shift+H on macOS).
The page prepares the runtime's complete hand-over, with the exact
package identity, byte accounting, derived presentation and complete originals.
The package tabs show the hand-over, changes since it, and the portable machine
package. No editable recap is requested and no work is submitted.

From 0.9.5 (REMOTE-04), **From Remote** lists desktop tasks retained for the acting person on the
serving runtime. Open one on that runtime's machine to inspect its exact subject, reason, draft and available
evidence. An admitted device of the same person records the opening. Tasks expire after 30 days, with up
to 32 retained per person. **Remove selected handoff** removes the task and its opening information.
See [Desktop tasks](remote.md#desktop-tasks).

**Save package** writes a new local JSON file and never overwrites an existing
package. **Open package** loads that same file from the CLI or another Workbench
and asks the runtime to verify it and compare it with this estate. A foreign,
changed or incomplete package is refused; a failed load keeps the previous
basis. **Resume: show changes** and F5 refresh the comparison, preserving the
retained originals and package identity. Only **Prepare new hand-over** explicitly
replaces the in-memory basis. The comparison shows added and superseded records,
missing or changed originals, pin changes and recorded-state changes in full,
and always says the world may have moved. Failed checks and uncertain effects
remain present in the originals. Reopening the page never silently resets its
basis. If the runtime is unavailable, retained content is labeled cached and is
still available to save; no current comparison is claimed.

Home also shows **Last observed by a person**, separate from the client's refresh
time. **Record my observation** (also in the Estate menu) explicitly records an
observation for the selected human principal through the runtime. Opening,
preparing, resuming and refreshing do not advance that timestamp. The runtime
refuses an agent or a principal whose signing authority is unavailable.

The headless journey checks keyboard entry, visible controls, package retention,
save/load, refusals, refresh and the explicit observation. Native file pickers and
screen-reader announcements still need platform qualification. Workbench remains
a client of a daemon on its own machine. This page makes no claim about
Remote; see [Remote](remote.md).
