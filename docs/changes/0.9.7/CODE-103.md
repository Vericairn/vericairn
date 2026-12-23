# CODE-103: Checked-push host status

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the checked merge queue discussion

> The operator-record workflow records a complete checked push's exact head
> before setting `vericairn/checked-push` on the host. Use `changes observe`
> on its operation ID to request it again after a held or unconfirmed status.
> The push keeps its confirmed outcome. When the clone has no handoff
> receipt, the retry requires the signed chain that proves the completed push
> and a fresh observation of its exact remote branch head. A held status
> intent records the exposure facts and review guidance. If the command's
> deadline stops a signed status intent before dispatch, the runtime records
> a known failure and names the original push to observe again. List-form
> declarations require the status by default. CODE-99 permits a relaxation
> in an operator-signed product revision with the reader marker, its reason
> and the recorded decision. Operator recovery requests a fresh exact host
> observation for a saved queue receipt that predates source qualification.
> The [changes guide](changes.md) specifies the required merge queue job.

### In "Presence prompts, announced and counted (0.9.3)", in the signature table

> In the `operator record` and `changes push`, `open`, `merge`, `observe`
> rows, add up to 3 signatures when a complete push's host status is recorded.
> A new `operator record` action can ask for up to 25 signatures before
> additional observations. Observing a confirmed push can ask for up to 6
> signatures when it records the remote head and the status. The status
> observation can share the applicable presence session.

## docs/limitations-and-platforms.md

### Under checked repository changes

> The checked-push status is writable by host principals and workflows that
> can write commit statuses. A merge group's workflow comes from the group
> commit itself.
