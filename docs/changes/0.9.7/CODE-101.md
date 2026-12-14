# CODE-101: A workflow policy check before a push

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the paragraph beginning "From 0.9.4 a push covers every commit its target does not hold"

> From 0.9.7, when a push changes a file under `.github/workflows/` or
> `.github/actions/`, or changes the workflow allow list, the checked push and
> pre-push guard check the exact proposed head before the push. External actions
> and reusable workflows need full commit pins listed in the allow list.
> Container actions need listed SHA-256 digests. The check also follows local
> composite actions and reusable workflows, requires top-level workflow
> permissions, and refuses `write-all`, `pull_request_target`, and
> `workflow_run`.
>
> A head with workflows needs `.github/workflows/actions.allow` or the
> allow-list path set in the repository's `workflows` setting. The exception
> `workflows: none` needs a recorded reason and decision. The checked push
> reports a policy refusal as `change.workflow-policy`. The guard reports
> `guard.workflow`.
