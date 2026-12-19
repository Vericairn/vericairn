# CODE-179: Operator recovery for a held release

## docs/operator-guide.md

### In the software release procedure, before submitting the build

> Under PROC-25, the operator approves the exact commit and creates a GitHub tag dedicated to dispatch. Read it back with its active repository tag ruleset. The ruleset must explicitly include the full tag ref, forbid updates and deletion, and have no exclusions or bypass actors. Pin the full `refs/tags/<name>` and the reviewed commit in the reviewed release flow. The dispatch tag can differ from the version tag the workflow uses for its draft.
>
> Immediately before submitting the workflow call, the runtime reads the selected tag, its protection and its commit from GitHub. Use credentials whose ruleset readback includes the bypass list. A missing or unreadable tag, unverified protection, or a commit mismatch holds dispatch and reports what to repair in both human and JSON output. The runtime uses the full tag ref for the workflow call. The operator creates and manages the tag and its protection.

### In the software release procedure, after the paragraph beginning "the receipt. `release observe` records it as uncertain"

> From 0.9.7, `release observe --check --version <version> --product <product-id> --by <operator-id>` shows the current release stop, the evidence for its dispatch state and the operator's next action. For a verified pre-dispatch hold, it can render the current request with the exact product, version, workflow, settings, ref, commit, destination and carried evidence. On the dispatching runtime, approve the displayed request with `vericairn --embedded operator done <request-id> --expected <request-hash> --by <operator-id>` and verified presence. Then run `vericairn release observe --version <version> --resume <operation-id> --by <operator-id>`. Resume rechecks the approval and current admission and claims the release once. The original stop remains in signed history.
>
> A missing receipt or missing local journal requires reconciliation. Observe through the original provider. Use `release observe --reconcile` when external dispatch may have occurred despite a verified local hold. It fences local resumption before the lookup. A candidate requires the exact provider run, draft and artifact evidence. Cancellation records a disposition. Acceptance and publication remain separate operator decisions.
>
> Workbench opens the exact recovery preview and offers checked resume on the dispatching runtime. Remote shows the same recovery decision and can hand the exact operation and request to the desktop.

## docs/limitations-and-platforms.md

### In the software release provider limitations, after its GitHub release workflow description

> GitHub recovery of a missing release receipt needs the pinned workflow's versioned run artifact, its packaging checksum log, the exact draft checksum file and GitHub's uploaded asset digests. Missing or ambiguous evidence leaves dispatch held. A GitHub CLI that supplies no direct dispatch receipt leaves the outcome uncertain for reconciliation.

## docs/api-v1.md

### In the release building and observation operations, after the observation entry

> `POST /v1/releases/observe` also accepts `previewRecovery` for a read-only preview, `resume` with the exact stop id for a checked operator claim, or `reconcile` to fence resumption before looking up a possible external dispatch. These choices exclude cancellation and withdrawal. An eligible response includes the recovery evidence, the current request when available and the next action. Only an authorized preview contains the proposed exact rendering.

## docs/api-compatibility-0.9.7.md

### With additive changes to the release observation contract

> The existing release observation request adds optional recovery preview, resume and reconciliation fields. Its response can include the exact release recovery state. Existing API operations and format-3 record types are unchanged.
