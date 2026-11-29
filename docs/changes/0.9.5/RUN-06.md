# RUN-06: Exposure at agent run admission

## docs/operator-guide.md

### In "18. Routing, asks and the worker", where the worker's custody and preflight are described

> From 0.9.5 (RUN-06), the worker checks what a run can hold, what outside material it reads and what it can send on its own. The three together refuse as `operation.exposure`, or as `operation.exposure-unknown` when a category depends on unknown evidence. The refusal names the contributing sources. The worker also checks unattended device custody available to its operating-system user, including keys for other estates. A key of unknown ownership in unattended custody refuses launch. A sponsor's custody exception leaves the launch guard in force. This applies to both `POST /v1/runs` and an agent dispatch through `POST /v1/goals/{id}/step`.
>
> A launched run signs with its run device where one is bound. The worker selects an admitted agent device created with `devices create --purpose run` when it holds the key. Its local MCP server authenticates to that exact run and device. Brief and triage reach require the binding. Provisioning and admission are explicit operator steps. Until RUN-09, an estate-reach run without a binding uses ordinary agent signing, whose signatures read as unknown session exposure.
>
> A repository's first baseline uses the history head observed on this machine at registration or release adoption. Later commits need a cutting range review or exact observation of a commit the worker created at settlement for a qualified clean edit run. An eligible review or baseline keeps its local write evidence after the event journal expires. Cutting individual records awaits GOAL-15.
>
> A pre-upgrade signed record can have unknown outside-derived provenance when its order relative to a legacy run cannot be verified. A step reading such a record cannot route to a live session. Assign it to a person or use a launched run admitted with those reads. Repository baselines and range reviews cover commits. Individual record cuts await GOAL-15.
>
> A new run starts from its work branch's committed head in an isolated checkout. Save anything you need from the previous checkout before starting it again. The machine's configured setup command runs again before dispatch.
> Agent launch requires workspace contract `vericairn.workspace/2`, including read-only history inspection for the exact head the provider prepares. If the runtime reports `operation.workspace-contract`, upgrade the workspace provider or select the built-in Git provider. A version 1 provider can still prepare a workspace without starting a harness.
>
> `goal step --check` previews routing, the assignment brief, and exposure with a basis. It applies the same signed Git configuration reviews as launch and identifies the sources and risks it could not probe. Supply its basis to the dispatching command to refuse an outdated check before the step acts.

### In "18. Routing, asks and the worker", where reading runs close

> A confined reading run lists no devices and closes when the worker records settlement with its observed exit receipt. Key custody alone leaves a reading run's machine devices listed if its shell can reach local sockets or the CLI. Revocation of the pinned qualification restores the intent's machine inventory and reopens any reading interval that relied on confinement to close.
>
> An unconfined run stays open after settlement. Use `vericairn run reconcile --settled --check` to preview eligible runs, the author of each exit observation and the runtime's process-liveness check. The runtime checks that the worker's recorded processes are gone on this machine, regardless of who wrote the settlement. It compares process identities and start times when the state file records both. A state file from before RUN-06 has no recorded start time, so only the process ID is matched, with a launch-time window to check for reuse. An unconfined agent runs as the same user and can alter the tracking record in the run's `state.json`. The check protects against a crashed or honest worker. A hostile agent or a process that escaped the worker's tracking is outside that protection.
>
> Review the exit observations and use `vericairn run reconcile --settled` for one verified presence check on a device unlisted by every open unconfined run. The runtime repeats the liveness check when signing. The signed observation closes the pinned runs for every reader, including one without this machine's receipts or write stamps. A later run that lists the signing device preserves the earlier closure by pinning it at intent. A reader treats an unrelated listing whose order it cannot establish as possibly overlapping.
>
> A paired CLI connection can preview with `vericairn run reconcile --settled --connection <id> --check`. A CLI connection's device has declared presence and cannot sign a reconciliation batch. On the runtime's Mac with the Secure Enclave helper, run `vericairn run reconcile --settled` with an admitted device that verifies presence, created there without pairing using `vericairn devices create` after the runs started and unlisted by every open unconfined run. For the SDK, authenticate as a paired request device for the same person and sign with that locally enrolled presence device through `DeviceSignedRecords.ReconcileRunsWithPresenceAsync`. The runtime also accepts a verified Android presence signature through the SDK when no open unconfined run lists the device. Remote in 0.9.5 offers neither run reconciliation nor instruction-file review. Phone support for both is **planned in REMOTE-13**. On Linux and Windows, `vericairn devices create` cannot create a presence device. Reading runs stay open until a batch is signed or the runs are reconciled individually.
>
> To reconcile a run individually, confirm that its harness ended and explain how you confirmed it in `reconciliation`. Keep the original subject and recorded facts, and supersede the current operation revision. Authenticate as a paired request device for the same person and use `DeviceSignedRecords.WriteWithPresenceAsync` to sign with an admitted presence device created on the runtime's Mac with the Secure Enclave helper after the runs started. Create it with `vericairn devices create` and make sure it is unlisted by every open unconfined run.

### In "18. Routing, asks and the worker", where exposure receipt recovery is described

> A damaged or incorrectly permissioned exposure receipt clock blocks every record write for that estate. Stop the daemon with `vericairn runtime stop` and close other writers before repairing `<runtime-home>/estates/<estate-id>/exposure-writes/clock`. See "Coding agents: the worker and its launchers" in [Software](software.md) for the commands to correct the mode or restore a trusted backup of the clock without losing write order.

## docs/limitations-and-platforms.md

### In the worker's limits

> The custody inventory reads the active home, the platform and XDG default homes, the registered homes and native key stores. A key outside these known locations is neither refused by the custody guard nor listed by a reading run. Open each non-default home for writable runtime use once to register it. A deleted registry entry fails open when that entry was the only way the inventory knew the home. A key or registry directory with more than 4,096 entries, or an unreadable directory, refuses launch and names the path. Decision `01M8HDV1386NCP79AC5W42RZPK` accepts these discovery limits for 0.9.5.
>
> The three-platform run for RUN-06 scope line 7 remains with the merge queue.
>
> The worker uses confinement evidence for the exact launcher version, platform and installed probe digests. An unqualified shell counts as a sending channel. Live platform qualification remains with OPS-25. The inference destination stays under execution policy.

## docs/api-v1.md

### In the goal-step endpoints

> The step check response can include the draft brief, exposure facts and a basis identifying roster, grants, source revisions, target head and configuration. POSTing the same basis with a step request compares dependencies before writing or dispatching. The check endpoint signs, records and dispatches nothing.

### In the run endpoints

> POST `/v1/runs/reconcile` with an optional `by` to preview eligible settlements with their exit observations, `observedBy` and process `liveness`. The response reports `openRuns`, including runs outside the eligible batch. Over the runtime's local socket, supply all exact `settlements` from the preview to reconcile them with one verified presence check. Authenticate as a paired request device to supply those pins and the same person's verified `presenceDevice`, then sign the returned `prepared` observation on that device and submit it to POST `/v1/records/signed`. Use an admitted presence device created without pairing using `vericairn devices create` on the runtime's Mac with the Secure Enclave helper after the runs started and unlisted by every open unconfined run. SDK callers can preview with `RunReconcileAsync` and sign with `DeviceSignedRecords.ReconcileRunsWithPresenceAsync`. The paired client can use the same presence device to sign an individual operation revision with `DeviceSignedRecords.WriteWithPresenceAsync`. On Linux and Windows, `vericairn devices create` cannot create a presence device. The runtime accepts verified Android presence signatures for both reconciliation paths and for an instruction-file review through the SDK. Remote in 0.9.5 offers neither run reconciliation nor instruction-file review. Phone support for both is **planned in REMOTE-13**.

## docs/api-compatibility-0.9.5.md

### In the record and generated companion changes

> Optional format-3 additions cover credential access, exposure, repository range reviews and settlement commits. `device.purpose` gains `run` in format 3. Records written before these additions remain valid. The generic record reader uses `vericairn.records/readers/13`, with fresh golden renditions and all earlier versions retained.

> The format-3 `run-reconciliation` observation pins the estate charter and lists exact terminal operation revisions in `facts.settlements`. The runtime checks the recorded processes' liveness before preparing or signing the batch. Readers verify the exact pins, human signature and verified presence, and that no open unconfined run listed the signing device when the observation was signed.
