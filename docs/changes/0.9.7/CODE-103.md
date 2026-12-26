# CODE-103: Checked-push host status and target audits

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
>
> From 0.9.7, `changes audit --product <id> --repository <key> --by <principal>`
> compares the declared target's first-parent history with checked merge
> records. It reads the whole newly reachable range and names every commit
> without a checked merge while preserving the first-parent landing evidence.
> A queue commit is credited only to the checked merge of the pull request it lands.
> A landing erased between two audits is outside the audit.
> The operator may select an exact starting commit with `--from`.
> Each checked merge attempts an audit of its target. A gap records which
> target could not be covered and why, and the confirmed merge stands.
> Findings can include unmatched commits, landed queue workflow changes, and
> differences between recorded and host visibility. One ask pins the audit.
> If its question cannot fit every unmatched name, it gives the omitted count.
> The operator's ask view includes every finding from that exact observation.
> Use `changes observe` with the audit observation's ID to recover its ask after
> interruption. Finishing an operator action checks its audit and ask even
> after a passing target run. See [Checked repository changes](changes.md#audit-a-declared-target-097).
> Git has no fixed parent count. The audit keeps lists of up to nine parents in the side-commit
> fact and retains longer lists in ordered facts with up to 11 parents each. It counts a repeated
> parent once. Target values still allow 500 characters and
> have no separate fact count limit. The signed receipt must fit in 1 MiB, including the copied
> declaration and findings. If evidence exceeds that limit, the audit reports exactly how many
> landings, side commits, or parent links it left out and keeps coverage open. It distinguishes
> commits with no recorded checked merge from commits whose checked merge credit could not be
> established. If the provider cannot read part of the commit history, the ask explains the gap.

### In "Presence prompts, announced and counted (0.9.3)", in the signature table

> In the `operator record` and `changes push`, `open`, `merge`, `observe`
> rows, add up to 3 signatures when a complete push's host status is recorded.
> A new `operator record` action can ask for up to 25 signatures before
> additional observations. Observing a confirmed push can ask for up to 6
> signatures when it records the remote head and the status. The status
> observation can share the applicable presence session.
> A new target audit can ask for up to four signatures for its intent,
> dispatch, observation, and any operator ask. Add those signatures when
> a checked merge records its audit. Recovering only the missing ask can
> ask for one signature.

## docs/limitations-and-platforms.md

### Under checked repository changes

> The checked-push status is writable by host principals and workflows that
> can write commit statuses. A merge group's workflow comes from the group
> commit itself. The target audit reports landings after they occur and covers
> the history and host facts available at observation. A continuity gap is
> recorded when the previous basis can no longer be read on the target.

## docs/api-v1.md

### In "Checked repository changes (0.8.0)", after the routes table

> `POST /v1/changes/audit` takes `ChangesAuditRequest` with required `product`
> and `by`, optional declaration key `repository`, and an optional exact
> starting commit `from` selected by the operator. The SDK exposes
> `ChangesAudit` and `ChangesAuditAsync`. `ChangeResponse` returns the audit
> `observation` and any `ask`. Checked merge responses can also carry optional
> `audit` and `auditAsk` receipts. Operator ask views can carry `subjectEvidence`
> from the ask's exact pinned observation.

## docs/api-compatibility-0.9.7.md

### Under the checked repository changes notes

> CODE-103 adds `ChangesAuditRequest`, default interface implementations of
> `ChangesAudit` and its cancellable counterpart, and optional `audit` and
> `auditAsk` receipt fields on `ChangeResponse`. Providers can implement the
> Software Domain Pack's `ITargetHistoryProvider` to supply first-parent
> links, newly reachable commits, and repository visibility. Existing providers remain compatible
> and report incomplete audit coverage when they lack that capability.
> Operator ask responses can include the optional `subjectEvidence` list.
> The SDK interface `IEstateApi` exposes 183 synchronous operations, each with a cancellable counterpart.
