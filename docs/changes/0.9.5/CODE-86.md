# CODE-86: Run cards and exposure in status

## docs/operator-guide.md

### In "13. Workbench, the desktop", after the paragraph beginning "Goals (Ctrl+Shift+G)"

> From 0.9.5 (CODE-86), Goals shows a run card for each step. It lists holds, reads and sends, each with its source and whether
> it is unknown, reviewed hand-offs by exact record and the verdict. The preview shows unknown workspace facts until
> `goal step --check` receives the intended repository and configuration. A recorded agent run shows the facts admitted
> at intent and the audit signals recorded at settlement.

### In "18. Routing, asks and the worker", after the first `worker runs` example

> From 0.9.5 (CODE-86), `status` and `worker runs` show recorded exposure facts, exposure stops and the open reading runs
> grouped by worker installation. A reading run stays in the group until this runtime verifies a worker settlement or a
> person's reconciliation. A clone without the local settlement witness can still show a run as open for exposure.
> Older runs can have an unknown installation. Recent local exposure refusals show their code and reason in live status
> and `worker runs`.

### In the paragraph ending "neither Workbench nor Remote offers an action on a stop", after that paragraph

> Remote also displays exposure stops from its latest status observation, with the exact operation and operator request,
> the reported reason and the exposure facts. The stop card has no approval action.

## docs/api-v1.md

### At the goal's routed next-step response

> In 0.9.5, `GET /v1/goals/{id}/next` adds optional `json.runCards` with step previews and recorded agent-run entries. A
> preview gives the step, title, current route or step state, reason and derived exposure. A recorded entry gives the run,
> step when known, run state, exposure at intent when recorded and audit signals from its latest record when available.
