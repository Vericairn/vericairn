# CODE-99: Per-repository settings and recorded relaxations

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the checked repository selection paragraph

> From 0.9.7, a checked repository can set its commit-message level and trailer.
> A replacement trailer is looser if it fails any estate trailer requirement
> when it is the commit's only trailer.
> Each setting looser than its default needs a reason and a decision the
> operator recorded before signing the product revision. The operator's
> signature binds the exact repository, setting and value. Validation checks
> who recorded the decision and when.
> An unmarked historical relaxation stays inactive, including one carried
> forward from the single-to-list conversion. To activate it after upgrading,
> the operator signs a new product revision that restates the setting, reason
> and decision and sets `settings.requiresReader: true` on that entry. The first
> list reader refuses the marked revision.
> A signed, reader-marked approval of `hostStatus: none` skips the
> `vericairn/checked-push` status write after a complete checked push. Checked
> merge skips the status requirement and the queue's source-qualified status
> job. Other required checks and the declared queue route still apply.
> `changes observe` and its presence plan skip the status step for a push
> under that declaration. The push, merge and their observations record the
> setting, reason and decision. A declaration listing `vericairn/checked-push`
> in `requiredChecks` alongside that approval is refused.
> Observation and queue recovery use the operation's original declaration.
> A pending status write under a changed declaration stays held. Start a new
> push to use the relaxation. A merge already enqueued still needs the queue
> evidence its original declaration requires.
> The checked push requires a complete message read even with no active filter.
> Direct merge and enqueue recheck blocked-term lists at handoff, including
> any addition or removal. With an active list, they also recheck the exact
> trailer lines exempt from matching. A change limited to the estate's trailer
> policy lets the merge continue when neither check has an active list and the
> selected repository declaration remains current.
> `operator record` selects passing exact trailer lines from the repository's
> effective requirements before storing new work. A new push of a retained
> commit uses its actual message and requires reconciliation if it fails the
> current judgment. An earlier dispatched push is observed, and a confirmed
> push is reused when the action resumes.
> `status`, `progress` and `operator list` show the effective relaxations by
> repository. An operation records the approvals it uses to pass its checks.
> The pre-push guard prints the approvals it applies and checks the full
> published tag ref for held work. See
> [Checked repository changes](changes.md#repository-settings-and-relaxations).

## docs/api-compatibility-0.9.7.md

### Under the 0.9.7 changes

> CODE-99 applies the repository's commit-message settings to checked pushes and
> merges and the pre-push guard. Version 2 of `vericairn.estate/commit-messages` supports an explained
> warning level and exact trailer alternatives. Record alternatives after the
> signed checked-change list conversion. Required reader markers fence readers
> that do not enforce trailer alternatives or marked repository settings.
> A version 2 warning names a decision the operator recorded before the policy.
> Existing version 1 rules still apply.
> Public `IRecordCommitAdapter` implementations can supply `PrepareCommitMessage`
> for a complete read-only preview before storing a record and `ReadCommitMessage`
> for the exact local commit before a new push. When message checks are active,
> the default unavailable results refuse the respective steps. The checked push
> still reads the full range through `IPushAdapter.CommitMessages`.
> The status, progress and operator list JSON include `checkedChangeRelaxations`
> when the view has an effective relaxation to report, including
> inherited warnings on undeclared repository resources.
