# CODE-103: Checked-push host status

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the checked merge queue discussion

> The operator-record workflow records a complete checked push's exact head
> before setting `vericairn/checked-push` on the host. Use `changes observe`
> on its operation ID to set it again after an unconfirmed status. List-form
> declarations require the status by default. A declaration that disables it
> carries the reason and recorded operator decision. The
> [changes guide](changes.md) specifies the required merge queue job.

## docs/limitations-and-platforms.md

### Under checked repository changes

> The checked-push status is writable by host principals and workflows that
> can write commit statuses. A merge group's workflow comes from the group
> commit itself.
