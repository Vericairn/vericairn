# DOCS-43: Operate under holds, reads and sends

## docs/operator-guide.md

### In "14. Agents through the MCP server", after applying CODE-85, replace the sentence beginning "In a public estate, a push carrying an outside-derived record" with

> See [28. Operator records and checked changes](#28-operator-records-and-checked-changes) for
> the public-estate push check and what to do if it refuses a range.

### In "28. Operator records and checked changes", after the paragraph beginning "`changes push`, `open`, `merge` and `observe` require repository-write authority"

> From 0.9.5, the public-estate push check refuses ranges carrying outside-derived or unverified
> records. Keep refused records out of the published range. General rendered cuts of individual
> records are **planned in GOAL-15**.

### In "18. Routing, asks and the worker", after the paragraph beginning "`goal step` takes the first eligible route that can act"

> Before dispatch, use `vericairn goal step <goal> --by <principal> --check` with the intended route and repository options.
> The check explains the facts behind the run card and gives the basis for a subsequent dispatch. Use
> `vericairn worker runs` or `vericairn status` to inspect open reading intervals. The full guide explains
> custody discovery, admission refusals, typed hand-offs and outside-text withholding.
> [Holds, reads and sends](holds-reads-sends.md).
>
> **Give each adopted repository its one baseline.** From the runtime that will use the review, run
> `vericairn --json sources render-review <resource> --head <commit>` against its registered clone.
> Use the exact head captured at registration or release adoption. If you do not know it, start with
> the registered clone's current full commit id from `git -C <registered-clone> rev-parse HEAD`.
> If it differs, the refusal names the captured commit. Repeat with that commit as `--head`.
> A runtime with an already registered clone and no capture cannot establish the baseline in 0.9.5.
> This can happen when a machine with a pre-0.9.5 registration receives the upgrade by sync. Use a
> runtime that captured the head for work that needs the baseline, and record the review there. A
> synced review cannot cut on the machine without the capture. A range review leaves the base and
> its ancestors uncovered by that review.
> Inspect the repository identity and head before accepting the existing history. Save the returned
> `range` and `renderedHash` in a passing review
> body with `outcome: "pass"`, a `summary` and `findings` (an empty array when there are none).
> Set `independence` to `self` if you authored the resource revision or `operator` if you are reviewing
> a resource revision someone else authored. Write it with
> `vericairn records new review --by <person> --subject <returned-subject> --body review.json`
> using an admitted Secure Enclave presence key on a Mac with no run open for exposure. Render later
> commits with `vericairn --json sources render-review <resource> --base <commit> --head <commit>`
> and follow the same procedure after reading every patch in the range. A second baseline or a later
> head cannot widen the first baseline. A range covers only commits reachable from its head and outside
> its base's ancestry. The runtime needs a verified-presence signature and local evidence of the exact
> write outside any applicable reading interval. A synced review without that evidence cannot cut.
>
> **Reconcile reading intervals after exit.** No shipped launcher can close a reading interval
> automatically at settlement in 0.9.5. If a harness is still running, use
> `vericairn worker stop <run> --by <principal>` and wait for settlement.
> Use `vericairn worker settle <run> --by <principal>` if an observed exit still needs a settlement.
> From the worker's runtime, use `vericairn run reconcile --settled --check` to see the eligible
> terminal revisions, the author of each exit observation, recorded process liveness, and whether other
> runs are still open. The paired command `vericairn run reconcile --settled --connection <id> --check`
> previews the same evidence for the paired principal. A declared-presence CLI connection can preview.
> Signing the batch requires verified presence.
>
> Use the runtime's Mac with the Secure Enclave helper to sign the batch in 0.9.5. Create a device
> there without pairing after the runs started and have it admitted. A `run.reconcile-device`
> refusal means the signer does not qualify. Use the person's admitted device with verified
> presence, unlisted by every open unconfined run.
>
> ```sh
> vericairn devices create --principal <person> --name "Run reconciliation" --custody secure-enclave --presence
> vericairn devices admit <new-device> --by <operator> --note "Sign run reconciliation with presence."
> vericairn run reconcile --settled --by <person>
> ```
>
> Review the complete batch before its single presence check. The runtime rechecks liveness and exact
> settlement pins before storing the signature. It uses the worker's local process identities and start
> times and checks the recorded process boundary. Old state has only a process ID and uses a launch-time
> window to help detect ID reuse. A settlement can qualify whoever wrote it. The same-user agent can
> change the tracking file, and escaped processes are outside the recorded boundary. The check covers a
> crashed or honest worker. A signed batch closes its exact settlements for readers without the worker's
> receipts. An older or uninspectable process state may leave a run outside the batch.
>
> For SDK batch signing, authenticate with a paired request device for the same person and call
> `DeviceSignedRecords.ReconcileRunsWithPresenceAsync` with the reviewed preview and the Mac's locally
> enrolled presence device. To reconcile a run individually, confirm the harness exited and explain how
> you confirmed it in `reconciliation`. Keep the original operation subject and facts, supersede the
> current revision, and use `DeviceSignedRecords.WriteWithPresenceAsync` through that same paired
> request and local presence arrangement. Linux and Windows cannot create a verified presence device
> with `devices create`. The runtime accepts verified Android presence signatures through the SDK
> for batch and individual reconciliation. Remote in 0.9.5 offers neither reconciliation nor
> instruction-file review. Phone support for both is **planned in REMOTE-13**.
>
> **Review committed instruction files.** Preview a format-2 upgrade with the target binary and
> `vericairn estate upgrade --to 0.9.5 --check`, then apply it as the operator. For each repository,
> render the named commit with
> `vericairn sources render-review <resource> --head <commit> --instructions`. Inspect the quoted
> text. Repeat with `--json` for the file pins and base64 rendition. Submit a passing review with
> the returned current resource `subject` and exact
> `files` pins. Use `operator`, `self` for an operator who authored any revision of the resource, or
> `independent-person` for a person who is neither an operator nor an author of any revision. A
> `files` review can be written on the Mac as above, with an admitted presence key after clearing open
> exposure. The runtime also accepts a verified Android presence signature through the SDK. Remote
> in 0.9.5 offers neither instruction-file review nor run reconciliation. Phone support for both
> is **planned in REMOTE-13**. Phone rendering of commit ranges and general stop approvals is
> **planned**.
>
> The worker checks `AGENTS.md`, `AGENTS.override.md`, `CLAUDE.md`, `CLAUDE.local.md` and
> `GEMINI.md` at any depth, including Unicode-folded names and names the workspace volume opens
> as those files. It requires reviewed regular files with matching bytes from a commit in the workspace
> head's verified ancestry. It audits before and after setup and again at intent and dispatch. Remove
> instruction links, directory links that escape the workspace and links whose target type cannot be
> verified, including in ignored directories. Correct the setup command if it creates them. Ordinary
> file links may point outside the workspace. Choose a readable workspace ancestry without instruction
> files, up through the Vericairn home or to the filesystem root when the workspace is outside that home.
> The configured Vericairn home and temporary directory may be reached through symbolic links.
> Workspace catalogue and Git metadata reads still refuse links below the resolved directories.
>
> Once the upgrade request is settled, the addressed operator can run
> `vericairn operator done <request-revision> --by <operator>` on the runtime with the local review
> receipts. The first empty request and an interrupted upgrade's resume verify the exact inventory at
> the registered clones' committed heads. Closing compares the current committed instruction paths and
> bytes against the verified pinned bytes. A different head or a branch switch can close with identical
> paths and bytes, even when the pinned commit is outside the current head's ancestry. Admission still
> requires ancestry for the specific workspace. Repair any unavailable inventory as the request directs.
> If paths or bytes differ, the migration author signs a superseding inventory request with presence.
> Use `vericairn records new operator-request --supersedes <request-revision> --by <migration-author>
> --subject <migration-pin> --body <file>` with the original migration subject and corrected inventory.
> Keep unchanged pins and reviews, remove deleted pins and review the changed or new files. Use the empty
> inventory entry if all files are gone. If a review lacks a receipt here, close where it was recorded
> or sign a fresh review here with clean origin. Reconcile a legacy reading interval before making new
> reviews. It can affect every signing device.
>
> **Choose work the shipped launchers can admit.** Confinement probes are diagnostic in 0.9.5.
> Every shipped launcher counts as unconfined. Where a run holds and reads, a sending shell refuses
> launch. Use an admitted shell-less read-only run for eligible analysis and route the other work to
> people. Confined launcher admission is **planned in RUN-10**. General outward-effect stops and
> rendered cuts of a session-written work order or brief are **planned in GOAL-15**. The public-estate
> push guard applies now, and status and Remote can show a recorded exposure stop now. Read-only
> triage tokens are **planned for 0.9.6 (ID-18)**.

### In "23. Watching claims and observed runs", after the paragraph beginning "An agent can call MCP `work_progress` on its own attempt."

> From 0.9.5, retry a withheld phase completion through the bound run, unbound stdio session or authenticated network device
> that wrote it. An identical retry returns the original record. After an `mcp.exposure` refusal, use a new phase to report
> further progress.

## docs/limitations-and-platforms.md

### In "Worker launchers, limits and custody", after the paragraph beginning "From 0.9.4 (RUN-04), retrieval is an interim admission"

> All shipped launchers remain unconfined for admission in 0.9.5. Ordinary qualification can record
> channel diagnostics, and requiring confinement refuses. OPS-25 covers live diagnostic observations.
> Confinement redesign is **planned in RUN-10**. General outward stops and rendered cuts await
> **planned work in GOAL-15**, and read-only triage tokens are **planned for 0.9.6 (ID-18)**. The public-estate
> push check and the recorded exposure stop display apply in 0.9.5.
> [Holds, reads and sends](holds-reads-sends.md).

## docs/api-v1.md

### In "Agent progress claims (0.7.0, additive)", after the paragraph beginning "`POST /v1/work/progress` accepts"

> From 0.9.5, a withheld MCP completion also requires the retry to use the bound run, unbound stdio session or authenticated
> network device that wrote it. An identical retry returns the original record. A caller outside that write's scope receives
> `mcp.exposure` and can use a new phase to report further progress.

## docs/api-compatibility-0.9.5.md

### After the title "API compatibility in 0.9.5", as a new section

> ## Holds, reads and sends record additions (DOCS-43)
>
> Format 3 adds signed worker installation labels, run reconciliation, instruction reviews, read
> observations, bound write evidence and typed flow inputs. An outward-effect intent can carry an
> exposure stop and an exact operator request can name it. General stop producers and cutting reviews
> of ordinary records are **planned in GOAL-15**.
> [Format 3 exposure fields](record-format-v3.md#holds-reads-and-sends-095).
>
> A format 3 qualification's confinement digest binds the recorded launcher, version and all six probe digests
> to the platform, channel and key-custody outcomes, any observed evidence and the diagnostic limitation when
> present. The optional setup-token sign-in declaration is validated separately.
