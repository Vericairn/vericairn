# CODE-99: Per-repository settings and recorded relaxations

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the checked repository selection paragraph

> From 0.9.7, a checked repository can set its commit-message level and trailer.
> Each setting looser than its default needs a reason and a decision the
> operator recorded before signing the product revision. The operator's
> signature binds the exact repository, setting and value. Validation checks
> who recorded the decision and when.
> An unmarked historical relaxation stays inactive, including one carried
> forward from the single-to-list conversion. To activate it after upgrading,
> the operator signs a new product revision that restates the setting, reason
> and decision and sets `settings.requiresReader: true` on that entry. The first
> list reader refuses the marked revision.
> The checked push requires a complete message read even with no active filter.
> `operator record` selects passing exact trailer lines from the repository's
> effective requirements before storing new work. A retained commit that fails
> the current judgment requires reconciliation.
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
> The status, progress and operator list JSON include `checkedChangeRelaxations`
> when the view has an effective relaxation to report, including
> inherited warnings on undeclared repository resources.
