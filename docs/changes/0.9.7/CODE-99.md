# CODE-99: Per-repository settings and recorded relaxations

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the checked repository selection paragraph

> From 0.9.7, a checked repository can set its commit-message level and trailer.
> Each setting looser than its default needs a reason and an operator decision
> in the declaration. `status`, `progress` and `operator list` show the effective
> relaxations by repository. An operation records the approvals it uses to pass
> its checks. The pre-push guard prints the approvals it applies. See
> [Checked repository changes](changes.md#repository-settings-and-relaxations).

## docs/api-compatibility-0.9.7.md

### Under the 0.9.7 changes

> CODE-99 applies the repository's commit-message settings to checked pushes and
> merges and the pre-push guard. Version 2 of `vericairn.estate/commit-messages` supports an explained
> warning level and exact trailer alternatives. Record alternatives after the
> signed checked-change list conversion. Required reader markers fence readers
> that do not enforce trailer alternatives or stricter repository settings.
> Existing version 1 rules still apply.
> The status, progress and operator list JSON include `checkedChangeRelaxations`
> when at least one checked repository has an effective relaxation.
