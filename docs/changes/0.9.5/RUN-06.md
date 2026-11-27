# RUN-06: Exposure at agent run admission

## docs/operator-guide.md

### In "18. Routing, asks and the worker", where the worker's custody and preflight are described

> From 0.9.5 (RUN-06), the worker checks what a run can hold, what outside material it reads and what it can send on its own. The three together refuse as `operation.exposure`, or as `operation.exposure-unknown` when a category depends on unknown evidence. The refusal names the contributing sources. The worker also checks every person's unattended device key on the machine. A sponsor's custody exception does not authorize a worker launch under this guard.
>
> A new run starts from its work branch's committed head in an isolated checkout. Save anything you need from the previous checkout before starting it again. The machine's configured setup command runs again before dispatch.
>
> `goal step --check` previews routing, the assignment brief, and exposure with a basis. A check identifies the sources and risks it could not probe. Supply its basis to the dispatching command to refuse an outdated check before the step acts.

## docs/limitations-and-platforms.md

### In the worker's limits

> Exact-version read, write and key-custody confinement and the binding of MCP calls to their run devices remain planned. An unqualified shell counts as a sending channel. The inference destination remains governed by the execution policy. Workbench exposure, MCP filtering, instruction-file review and outward-effect approval are separate planned work.

## docs/api-v1.md

### In the goal-step endpoints

> The step check response can include the draft brief, exposure facts and a basis identifying roster, grants, source revisions, target head and configuration. POSTing the same basis with a step request compares dependencies before writing or dispatching. The check endpoint signs, records and dispatches nothing.

## docs/api-compatibility-0.9.5.md

### In the record and generated companion changes

> Optional format-3 additions cover credential access, exposure, repository range reviews and settlement commits. `device.purpose` gains `run` in format 3. Records written before these additions remain valid. The generic record reader uses `vericairn.records/readers/13`, with fresh golden renditions and all earlier versions retained.
