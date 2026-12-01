# GOAL-15: Exposure stops on outward effects

## docs/operator-guide.md

### In "28. Operator records and checked changes", after applying DOCS-43's public-estate push check

> From 0.9.5 (GOAL-15), checked pushes, pull request openings and merges record the effect's exposure at intent.
> If the effect holds private material and reads outside text, its exact intent goes to the operator queue and the
> provider receives no write. This includes merge-queue enqueue. In 0.9.5 the stop is unconditional.
> The release has no autonomy setting. Decision `01M8PDHJ29GY6SY21W10T9G0J3` authorizes this behavior
> ahead of DESIGN-67. Use `vericairn status` or `vericairn operator list` to find the operation and request.
> On the dispatching runtime, the addressed operator reviews and closes the exact request with verified
> presence using `vericairn operator done <request> --by <operator>`. Then use
> `vericairn changes observe --operation <operation> --by <operator> --resume` to dispatch the pinned intent
> through the usual checks. Use `--cancel "<reason>"` on the same command to abandon it and record why.
> A retry before dispatch can use the same close while it covers the exposure finding. If the runtime
> finds added exposure facts, it records a new stop for review and the previous close cannot resume it.
> If more than one request pins a stopped intent, `estate check` reports `operator-request.duplicate-stop`
> and resume refuses until the duplicate is resolved.
>
> The runtime accounts for the runs whose listed devices sign the effect, the producing step of a
> bound run, and the recorded run ranges that overlap the commits the effect carries. Progress reports
> account for the exact signed records whose text they include. Release dispatch accounts for the
> pinned repository commit on which the workflow runs. Generated release notes use a local receipt
> that identifies their exact bytes and the records quoted in them. Changed note bytes need a new
> receipt from the renderer.
>
> A checked merge reads the exact target head and the pull request head before merging or enqueuing.
> If it would introduce uncovered commits to the target or cannot verify the range, the merge stops
> with `operation.range-review`. Inspect the recorded heads, render and review the incoming commits
> on the runtime that will dispatch the merge, then retry with the reconciliation for the held attempt.
> When `operator record` creates a commit, its checked change can account for that exact commit from
> the verified parent, signed record, generated register members and any locally written receipts it carries.
> The runtime uses its own Git identity for these commits and checks the exact message, opening text and
> record exposure. Any other incoming commit still needs its own coverage before the runtime merges or
> enqueues the change.
>
> Commits that `operator record` made with the operator's Git identity before the upgrade use ordinary
> range coverage. An unfinished action with such a commit can stop at `operation.range-review` when
> you resume it. `operator record` reports “The incoming commits need a range review before merging.
> Review the exact range and retry the merge.” The signed record, branch and open pull request are
> retained. Finish the action from the original clone.
>
> 1. Take the operation ID from the `changes observe` command printed by the stop, or from the request's
>    subject in `vericairn --json operator list`. Run `vericairn records show <operation>` and read
>    `repository`, `base`, `head`, `product` and `pullRequest` in `body.target`. If `base` is missing,
>    run `git merge-base <target-head> <head>` in the registered clone using the recorded `targetHead`.
>    If the stop has no `targetHead`, restore the host's target-head observation and retry the checked merge
>    to get a stop with the exact range.
> 2. On the runtime that will dispatch the merge, run
>    `vericairn --json sources render-review <repository> --base <base> --head <head>` and read every patch.
>    Save the returned `range` and `renderedHash` in a review body with `outcome` set to `pass`, a `summary`,
>    `findings` (an empty array if there are none), and `independence` set to `self` if you authored the
>    repository resource revision or `operator` if someone else did. Save the body outside the clone.
>    On the dispatching runtime's Mac, settle any open unconfined reading run that lists the signing key.
>    Then sign the review with verified presence using
>    `vericairn --embedded records new review --by <operator> --subject <returned-subject> --body <review-file>`.
> 3. Retry the held merge with
>    `vericairn changes merge --product <product> --pull-request <number> --head <head> --by <operator> --reconciliation "Reviewed the incoming commits in <review-id>"`.
>    If it enqueues the change, use `vericairn changes observe --operation <merge-operation> --by <operator>`
>    on the operation returned by this retry until it records the merge.
> 4. Run `vericairn operator unfinished --finish --by <operator>` to complete the original action
>    after its target checks pass.

### In "8. Releases", after the paragraph beginning "`release submit` resolves the provider and settings"

> From 0.9.5 (GOAL-15), the release workflow dispatch records its exposure at intent. A stopped dispatch
> waits in the operator queue. Package unlisting and deprecation record their exposure before returning the
> account-holder instructions. On a stop, they return the operation and hold the instructions for the operator.

### In "12. Reading the estate", after the progress target refresh and follow example

> From 0.9.5 (GOAL-15), progress target creation, replacement and comments record their exposure before
> contacting the provider to make a change. The runtime attributes the effect to the authenticated
> caller. The local command uses the sole principal with an admitted signing key on the machine.
> If supplied, `--by` must match that principal.
> If exposure stops the effect, the exact intent goes to the operator queue. A dry run still only locates the
> target and composes the report.

### In "28. Operator records and checked changes", after the exposure stop instructions

> In 0.9.5, release publication remains an account-holder step (PROC-07). The protected package publication
> workflow (DIST-01, CI-08) runs outside the runtime. Package observations record its outcome (DIST-02).
>
> Planned outbound entry points include conversation posts, labels, closes and filings (OPS-10), advisory
> staging and publication (CODE-67, CODE-68, PROC-17), outbound filings and exchange exports (CODE-48,
> PROC-13), and flow effects (GOAL-10). The browser route (RUN-05), agents-mode checkpoint asks (OPS-06,
> ESTATE-02), live-store applies and restores (CODE-64), and scheduled-post arming (DIST-22, PROC-15)
> also remain planned.

### In "17. Goals, predicates and evaluation", after the proposal example

> Use `goal propose --check` with the same proposal arguments to inspect its inputs and each reachable
> step's routing, draft brief, exposure facts and verdict. The input verdict reflects the proposal's exposure.
> Supply the intended repository and configuration
> to make the preview more specific. The check signs, records and dispatches nothing. Activate the goal
> and run a fresh `goal step --check` for a dispatch basis.

### In "28. Operator records and checked changes", after the range review instructions

> Use `vericairn --embedded` on the runtime's Mac for an interactive rendered cut. The command shows the exact
> review, acceptance, decision, adoption or request outcome and its material before asking the admitted presence
> key to sign. Desktop and Remote escape Unicode format characters, invisible fillers and
> variation selectors before hashing the rendering. A cut whose earlier rendering used those
> characters literally needs a fresh review on the runtime that will use it.
> The runtime writes `renderedHash` and compares the rendering whenever the cut is used. It checks
> its own journal for the device that reviewed and signed and for reading runs that could drive that key. A synced
> record alone cannot clear exposure. For an exact policy approval, first use `policies hash --body <file> --retain`
> to store the canonical definition that the decision's requirement names, then review the definition when signing.
>
> Remote shows complete supported text material for an eligible phone to review before its presence prompt.
> Committed ranges, document-changing decisions, and other payloads whose complete material needs a reader are held
> for desktop review. A verified phone can review committed instruction text through the prepared signing SDK.
> The standalone Remote instruction-file workflow and richer readers remain planned under REMOTE-13, DESIGN-70
> and CODE-20.

> The tally release example in the software guide uses rendered baseline, range and instruction-file reviews.
> Its agent preview reports the missing instruction-file review first. After the exact review is recorded,
> the preview can report `file-owner-only` if the worker can still use a person's unattended signing key.

> An ordinary decision still answers its ask. An answer without a rendered cut carries the outside exposure of
> its ask, including for decisions that predate the upgrade to 0.9.5.

## docs/limitations-and-platforms.md

### Under the standing-output limits, replace the last sentence of the paragraph beginning "Standing outputs (0.9.4)"

> From 0.9.5 (GOAL-15), a standing output written by a reading run carries its outside exposure. An adoption
> cuts that exposure only with a verified-presence signature on the exact rendering observed by the runtime.

### In "Progress target limits", replace the bullet beginning "Refreshes and comments are outward effects"

> From 0.9.5 (GOAL-15), each refresh or comment accounts for the records its text carries and stops before
> the provider write when the effect holds private material and reads outside text. The JSON response lists
> the carried records.

## docs/api-v1.md

### After "Worker run observations", as a new section

> ## Goal proposal exposure preview (0.9.5)
>
> `POST /v1/goals/check` accepts the proposal's `by`, `body` and optional `supersedes`, plus the intended
> `repository`, `branch`, `base` and `configuration` when known. Its response contains the input exposure and
> step check reports for reachable draft steps. These previews have no dispatch basis. The operation signs,
> records and dispatches nothing. SDK callers use `GoalProposeCheck` or `GoalProposeCheckAsync`.

### In the prepared record signing section, after the signing device selection

> A prepared rendered cut supplies `cutRendering`, `signingDevice` and the signed body's `renderedHash`.
> Review the complete `cutRendering` on that device. The signed request echoes the reviewed `renderedHash`.
> The runtime refuses an absent or mismatched acknowledgement and rechecks the exact material before recording.

### In the checked repository operations section, after the description of observing an original operation

> On `POST /v1/changes/observe`, set `resume` to true and send the stopped operation id and the addressed
> operator's `by`. The runtime requires the operator's rendered, verified-presence close of the exact
> request and rechecks the original intent at dispatch. Instead of resuming, supply `cancel` with a
> reason to record a cancellation. A cancellation dispatches nothing.
