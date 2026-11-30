# GOAL-15: Exposure stops on outward effects

## docs/operator-guide.md

### In "28. Operator records and checked changes", after applying DOCS-43's public-estate push check

> From 0.9.5 (GOAL-15), checked pushes, pull request openings and merges record the effect's exposure at intent.
> If the effect holds private material and reads outside text, its exact intent goes to the operator queue and the
> provider receives no write. This includes merge-queue enqueue. A grant does not release an exposure stop.
> Use `vericairn status` or `vericairn operator list` to find the operation and request.

### In "8. Releases", after the paragraph beginning "`release submit` resolves the provider and settings"

> From 0.9.5 (GOAL-15), the release workflow dispatch records its exposure at intent. A stopped dispatch
> waits in the operator queue. Package unlisting and deprecation record their exposure before returning the
> account-holder instructions. On a stop, they return the operation and hold the instructions for the operator.

### In "12. Reading the estate", after the progress target refresh and follow example

> From 0.9.5 (GOAL-15), progress target creation, replacement and comments record their exposure before
> contacting the provider to make a change. The local command records the intent for the estate's operator.
> If exposure stops the effect, the exact intent goes to the operator queue. A dry run still only locates the
> target and composes the report.

### In "17. Goals, predicates and evaluation", after the proposal example

> Use `goal propose --check` with the same proposal arguments to inspect its inputs and each reachable
> step's routing, draft brief, exposure facts and verdict. Supply the intended repository and configuration
> to make the preview more specific. The check signs, records and dispatches nothing. Activate the goal
> and run a fresh `goal step --check` for a dispatch basis.

## docs/api-v1.md

### After "Worker run observations", as a new section

> ## Goal proposal exposure preview (0.9.5)
>
> `POST /v1/goals/check` accepts the proposal's `by`, `body` and optional `supersedes`, plus the intended
> `repository`, `branch`, `base` and `configuration` when known. Its response contains the input exposure and
> step check reports for reachable draft steps. These previews have no dispatch basis. The operation signs,
> records and dispatches nothing. SDK callers use `GoalProposeCheck` or `GoalProposeCheckAsync`.
