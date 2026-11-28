# RUN-06: Exposure at agent run admission

## docs/operator-guide.md

### In "18. Routing, asks and the worker", where the worker's custody and preflight are described

> From 0.9.5 (RUN-06), the worker checks what a run can hold, what outside material it reads and what it can send on its own. The three together refuse as `operation.exposure`, or as `operation.exposure-unknown` when a category depends on unknown evidence. The refusal names the contributing sources. The worker also checks unattended device custody available to its operating-system user, including keys for other estates. A key of unknown ownership in unattended custody refuses launch. A sponsor's custody exception leaves the launch guard in force.
>
> The worker selects an admitted agent device created with `devices create --purpose run` when it holds the key. Its local MCP server authenticates to that exact run and device. Brief and triage reach require the binding. Provisioning and admission are explicit operator steps. An estate-reach run without a run device uses ordinary agent signing, which records unknown session exposure. Requiring a run device for estate reach and authorizing unattended provisioning are planned.
>
> A repository's first baseline uses the history head observed on this machine at registration or release adoption. Later commits need a cutting range review or exact observation of a commit the worker created at settlement for a qualified clean edit run. An eligible review or baseline keeps its local write evidence after the event journal expires. Cutting individual records awaits GOAL-15.
>
> A pre-upgrade signed record can have unknown outside-derived provenance when its order relative to a legacy run cannot be verified. A step reading such a record cannot route to a live session. Assign it to a person or use a launched run admitted with those reads. Repository baselines and range reviews cover commits. Individual record cuts await GOAL-15.
>
> A new run starts from its work branch's committed head in an isolated checkout. Save anything you need from the previous checkout before starting it again. The machine's configured setup command runs again before dispatch.
> Agent launch requires workspace contract `vericairn.workspace/2`, including read-only history inspection for the exact head the provider prepares. If the runtime reports `operation.workspace-contract`, upgrade the workspace provider or select the built-in Git provider. A version 1 provider can still prepare a workspace without starting a harness.
>
> `goal step --check` previews routing, the assignment brief, and exposure with a basis. A check identifies the sources and risks it could not probe. Supply its basis to the dispatching command to refuse an outdated check before the step acts.

### In "18. Routing, asks and the worker", where reading runs close

> A reading run with qualified key confinement closes on its worker's observed settlement. An unconfined reading run stays open after settlement, and its listed devices' signatures remain outside-derived. On a device none of those runs listed, use `vericairn run reconcile --settled` to review the exit observations and close the whole batch under one verified presence check. Add `--check` to preview without signing. The presence prompt identifies how many reading runs the observation reconciles.

### In "18. Routing, asks and the worker", where exposure receipt recovery is described

> A damaged or incorrectly permissioned exposure receipt clock blocks every record write for that estate. Stop the daemon with `vericairn runtime stop` and close other writers before repairing `<runtime-home>/estates/<estate-id>/exposure-writes/clock`. See "Coding agents: the worker and its launchers" in [Software](software.md) for the commands to correct the mode or restore a trusted backup of the clock without losing write order.

## docs/limitations-and-platforms.md

### In the worker's limits

> The custody inventory reads the active home, the platform and XDG default homes, the registered homes and native key stores. A key outside these known locations is neither refused by the custody guard nor listed by a reading run. Open each non-default home for writable runtime use once to register it. A deleted registry entry fails open when that entry was the only way the inventory knew the home. A key or registry directory with more than 4,096 entries, or an unreadable directory, refuses launch and names the path.

> The worker uses confinement evidence for the exact launcher version, platform and installed probe digests. An unqualified shell counts as a sending channel. Live platform qualification remains with OPS-25. The inference destination stays under execution policy.

## docs/api-v1.md

### In the goal-step endpoints

> The step check response can include the draft brief, exposure facts and a basis identifying roster, grants, source revisions, target head and configuration. POSTing the same basis with a step request compares dependencies before writing or dispatching. The check endpoint signs, records and dispatches nothing.

### In the run endpoints

> POST `/v1/runs/reconcile` with an optional `by` to list settled open unconfined reading runs and their exit observations. Supply all exact `settlements` from the preview over the runtime’s local socket to reconcile them under one verified presence check. SDK callers use `RunReconcile` or `RunReconcileAsync`.

## docs/api-compatibility-0.9.5.md

### In the record and generated companion changes

> Optional format-3 additions cover credential access, exposure, repository range reviews and settlement commits. `device.purpose` gains `run` in format 3. Records written before these additions remain valid. The generic record reader uses `vericairn.records/readers/13`, with fresh golden renditions and all earlier versions retained.

> The format-3 `run-reconciliation` observation pins the estate charter and lists exact terminal operation revisions in `facts.settlements`. The runtime verifies the human signature, presence and whether each run listed the signing device before using it as a closure.
