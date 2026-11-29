# CODE-86: Run cards and exposure in status

## docs/operator-guide.md

### In "13. Workbench, the desktop", after the paragraph beginning "Goals (Ctrl+Shift+G)"

> From 0.9.5 (CODE-86), Goals previews each step with a current route to act and shows the latest recorded run for each
> step. Cards give the verdict, fact counts and examples by kind with sources, and reviewed hand-offs. Cards show known
> path refusals for flow steps and standing occurrences. A launch preview without a known refusal is unprobed until
> `goal step --check` receives the intended repository and configuration. A recorded run shows audit
> signals and whether its exposure interval remains open. Use `goal next <goal> --exposure-step <key-or-run-id>` to
> inspect all facts for one card. Continue with the reported `--exposure-offset` for subsequent pages.

### In "18. Routing, asks and the worker", after the first `worker runs` example

> From 0.9.5 (CODE-86), `status` summarizes exposure for open run intervals. `status --run-history` includes closed ones.
> The `worker runs` text and the settled-run text from `worker run` and `goal step` show up to four exposure facts per kind
> and report the counts. Use `vericairn --json worker runs` for the complete admission facts and hand-offs. Exposure stops
> in `status` and `worker runs` also summarize their facts in text. Use `--json` for the complete stop facts.
> Status and `worker runs` show exposure stops and group open reading intervals by worker installation. A reading run stays in the group until this runtime verifies a worker settlement or a
> person's reconciliation. A clone without the local settlement witness can still show a run as open for exposure.
> Older runs can have an unknown installation. Recent local exposure refusals show their code and reason in live status
> and `worker runs`.

### In the paragraph ending "neither Workbench nor Remote offers an action on a stop", after that paragraph

> Remote also displays exposure stops from its latest status observation, with the exact operation and operator request,
> the reported reason and the exposure facts. It also shows open reading intervals and identifies stops that could not
> be rendered. A stop clears after the addressed operator records a valid completion of the exact request or a valid
> terminal operation revision. Either change requires an authentic signature, verified presence and a clean origin
> observed by the runtime. The same checks govern a revision of the displayed request. Revisions that fail these
> checks leave the stop visible. The original stop stays visible through divergent revisions and duplicate findings,
> including when duplicate identifiers leave the request or operation line unreadable. Reconcile the line before reviewing
> a close or terminal revision.

## docs/api-v1.md

### In the run exposure views

> In 0.9.5, `GET /v1/goals/{id}/next` offers bounded `json.runCards` and pages the complete facts of one step or run
> with `exposureStep` and `exposureOffset`. Status JSON adds `agentRuns`, `readingRunsByMachine` and `exposureStops`.
> The status and runs responses include recent machine-local `exposureRefusals`. `RunsResponse` also carries
> `readingRunsByMachine` and `exposureStops`, `RunRow` adds `machine`, and `LedgerRow` adds coded `refusals`.
> Interval membership and the exposure stop view use this runtime's local evidence. Attention and `statusHash` continue to
> derive from the records.
> When duplicate identifiers leave either record line unreadable, the stop keeps the exact original references, sets
> `exposure` to null and reports the conflict in `reason`. The runtime considers a close or terminal revision once it
> can read both lines again.

## docs/api-compatibility-0.9.5.md

### In the description of agent-run intents

> From 0.9.5 a worker with a readable installation id signs it in `target.machine` on an agent-run intent. It identifies
> the installation without a machine name or path. An older intent or a worker without a usable id appears under
> Machine unknown.
>
> A format-3 outward-effect operation can record its exposure at intent, with a verdict of `pass` or `stop`.
> An operator request for an exposure stop pins the exact operation intent.
