# CODE-103: Checked-push host status and target audits

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the checked merge queue discussion

> The operator-record workflow records a complete checked push's exact head
> before setting `vericairn/checked-push` on the host. Use `changes observe`
> on its operation ID to set it again after an unconfirmed status. List-form
> declarations require the status by default. A declaration that disables it
> carries the reason and recorded operator decision. The
> [changes guide](changes.md) specifies the required merge queue job.
>
> Use `changes audit --product <id> --repository <key> --by <principal>` to
> compare target first-parent history with recorded checked merges. The operator
> may supply an exact starting commit with `--from`. A checked merge also audits
> the target when the landing is recorded.
> One operator ask per audit identifies unmatched commits, landed queue
> workflow changes, and observed drift. See the [changes guide](changes.md)
> for the merge queue job contract.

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
