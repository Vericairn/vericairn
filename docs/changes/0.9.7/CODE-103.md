# CODE-103: Checked-push host status and target audits

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the checked merge queue discussion

> The operator-record workflow records a complete checked push's exact head
> before setting `vericairn/checked-push` on the host. Use `changes observe`
> on its operation ID to request it again after a held or unconfirmed status.
> The push keeps its confirmed outcome. When the clone has no handoff
> receipt, the retry requires the signed chain that proves the completed push
> and a fresh observation of its exact remote branch head. A held status
> intent records the exposure facts and review guidance. List-form
> declarations require the status by default. CODE-99 permits a relaxation
> in an operator-signed product revision with the reader marker, its reason
> and the recorded decision. Operator recovery requests a fresh exact host
> observation for a saved queue receipt that predates source qualification.
> The [changes guide](changes.md) specifies the required merge queue job.
>
> Use `changes audit --product <id> --repository <key> --by <principal>` to
> compare target first-parent history with recorded checked merges. The operator
> may supply an exact starting commit with `--from`. A checked merge also audits
> the target when the landing is recorded.
> One operator ask per audit identifies unmatched commits, landed queue
> workflow changes, and observed drift. See the [changes guide](changes.md)
> for the merge queue job contract.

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
> commit itself. The target audit reports landings after they occur and
> requires an available read of the relevant host facts.

## docs/api-v1.md

### In "Checked repository changes (0.8.0)", after the routes table

> `POST /v1/changes/audit` takes `ChangesAuditRequest` with required `product`
> and `by`, optional declaration key `repository` and optional
> operator-selected starting commit `from`. The SDK exposes `ChangesAudit`
> and `ChangesAuditAsync`. The returned `ChangeResponse` includes the audit
> observation and any ask. Checked merge responses can carry separate
> `audit` and `auditAsk` receipts.

## docs/api-compatibility-0.9.7.md

### Under the checked repository changes notes

> CODE-103 adds `ChangesAuditRequest`, a default interface implementation of
> `ChangesAudit` and its cancellable counterpart, and optional `audit` and
> `auditAsk` receipt fields on `ChangeResponse`. The existing push, open,
> merge and observe request shapes remain readable. The SDK has 182
> synchronous operations, each with a cancellable counterpart.
