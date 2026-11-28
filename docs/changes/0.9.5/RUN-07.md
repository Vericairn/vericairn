# RUN-07: Restricted run tools, record reach and confinement

## docs/operator-guide.md

### In "18. Routing, asks and the worker", with run admission

> From 0.9.5, execution policies may restrict a run's `toolSet` to `standard`, `read-only`, `edit` or `retrieval` and its `recordReach` to `estate` or `brief`. The worker applies all inherited restrictions. Combining `edit` with `retrieval` gives `read-only`. The worker refuses `toolSet: retrieval` unless the exact assignment brief permits retrieval. It checks the restrictions before intent and again before dispatch.
>
> Claude Code's `read-only` set removes Bash, Write and Edit. Edit needs a confinement probe for writes. A launcher that keeps its shell needs confinement for that shell before it can use a narrower tool set. Triage requires a public workspace, no credential or outward effect, read-only tools, and a bound MCP server. Wider triage scope is refused with `operation.triage-scope`.
>
> Use `devices create --purpose run` for an agent's worker MCP device and admit it separately. The worker binds the server to the run, principal and device. Brief reach serves the retained brief, its exact pins and records written through the binding. A bound server refuses calls after the run ends. Settlement and reconciliation remove the local ticket. Resource subscriptions and operator-only tools are unavailable to a bound server. A manually supplied run id alone has session authority.

## docs/limitations-and-platforms.md

### In the worker and native harness limitations, with qualification and reach

> Confinement evidence names one exact launcher version, platform and matching probe digests. It covers outside file reads and writes, local sockets, the CLI, network and the platform's key custody. A reachable or unknown key custody prevents any confinement claim. A confined run stops on a network, scope-read or credential observation and invalidates its qualification. An admitted public-web fetch uses its brief’s retrieval allowance. A fetch outside that allowance is a critical network observation.
>
> From 0.9.5, `vericairn worker qualify --launcher <launcher> --by <principal>` probes a planted file outside the workspace and run temporary directory and a worker-owned loopback host. Codex uses its native workspace-write shell sandbox. Claude Code exercises its Bash tool through a local deterministic responder. The evidence digest binds the fresh target and control observations to the exact harness version and its six configuration probes.
>
> Add `--confinement` to require full confinement. The shipped native shell boundaries leave channels unverified, including built-in file tools, local sockets, CLI execution and platform key custody. A strict request refuses with the reason. Under OPS-25, the operator runs the probes for each installed exact version on each operator platform and obtains independent review. Verify each channel in the actual run configuration and record unconfined wherever a channel remains reachable or unknown. The triage record writer comes from the conversation triage feature.

## docs/api-v1.md

### With device creation

> `POST /v1/devices` accepts optional `purpose: "run"` for an agent's run device in a format-3 estate. Run devices use the embedded or local-socket connectivity profile. Device admission remains a separate operation.

### With health and local-socket requests

> A bound MCP server supplies the `Vericairn-Run-Mcp` header on local-socket requests. The health response includes `boundRun` with the authenticated run ULID. `mcp.binding` means the binding is invalid or ended, or the route is unavailable to a bound server. `mcp.record-reach` means a route, record or pin falls outside the bound brief. `operation.triage-scope` means a requested operation exceeds triage’s read-only scope and dedicated triage-record write.
>
> The local-socket filter passes estate-reach work review, goal proposal, activation and step, and prompt save, use, copy and preferences to the service’s ordinary authorization checks. Brief reach and triage continue to restrict their respective calls. Harness qualification accepts optional `requireConfinement`.
