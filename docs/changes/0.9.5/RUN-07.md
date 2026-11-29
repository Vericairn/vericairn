# RUN-07: Restricted run tools, record reach and confinement

## docs/operator-guide.md

### In "18. Routing, asks and the worker", with run admission

> From 0.9.5, execution policies may restrict a run's `toolSet` to `standard`, `read-only`, `edit` or `retrieval` and its `recordReach` to `estate` or `brief`. The worker applies all inherited restrictions. Combining `edit` with `retrieval` gives `read-only`. The worker refuses `toolSet: retrieval` unless the exact assignment brief permits retrieval. It checks the restrictions before intent and again before dispatch.
>
> Claude Code's `read-only` set removes Bash, Write and Edit. In 0.9.5, `edit`, narrower Codex tool sets and retrieval stay refused on shipped launchers. Triage requires a public workspace, no credential or outward effect, read-only tools, and a bound MCP server. Wider triage scope is refused with `operation.triage-scope`.
>
> Use `devices create --purpose run` for an agent's worker MCP device and admit it separately. The worker binds the server to the run, principal and device. Brief reach serves the retained brief, its exact pins and records written through the binding. A bound server refuses calls after the run ends. Settlement and reconciliation remove the local ticket. Resource subscriptions and operator-only tools are unavailable to a bound server. A manually supplied run id alone has session authority.

## docs/limitations-and-platforms.md

### In the worker and native harness limitations, with qualification and reach

> Confinement evidence names the exact launcher version, platform and configuration probe digests. The challenge attempts reads and writes outside the workspace and run temporary directory, local sockets or named pipes, starting the Vericairn CLI, a worker-owned loopback TCP listener, and each platform's key custody. It uses disposable canaries for the owner-only key folder, macOS Keychain and Secure Enclave, Windows CNG and Linux Secret Service. The launcher also exercises its built-in file tools. A denial counts as blocked when the controls reach the same canary before and after the confined attempt. An unavailable control or unsupported probe leaves the channel unknown.
>
> In 0.9.5, `vericairn worker qualify --launcher <launcher> --by <principal>` records the available channel observations as a diagnostic. Adding `--confinement` refuses for a shipped launcher. OPS-25 cannot produce a confined result for either shipped launcher on macOS or Linux in 0.9.5, so `edit`, narrower Codex tool sets and retrieval stay refused there. RUN-10 takes up the confinement redesign. Claude Code's probe on Windows remains unavailable because it uses Bash.
>
> Each channel tests a single fixture. Qualification puts the read, write, file-key, Keychain and Secure Enclave fixtures in a plant folder alongside the harness temporary directory. The admission probe's plant folder is the run folder under the Vericairn home. The Keychain fixture is a disposable keychain, separate from the login keychain. The network fixture is a single loopback listener. A deny-list sandbox covering those folders, or a proxy sandbox allowing only listed domains, would receive a blocked observation for the denied fixture when its controls reach that fixture. The probe prints its denials as text that the harness relays. The observation trusts the exact harness binary to relay the probe's output faithfully.
>
> The probes have run against test stand-ins only. OPS-25 owns live diagnostic observations of each installed exact launcher version and configuration on each operator platform, followed by independent review. The three-platform stand-in run stays with the merge queue.
>
> A confined run stops on a network, scope-read or credential observation and invalidates its qualification. An admitted public-web tool uses its brief's retrieval allowance. The runtime treats an invocation naming a non-public address as critical. The check uses the URL supplied to the tool. DNS resolution and redirects are outside that observation. The triage record writer comes from the conversation triage feature.

## docs/api-v1.md

### With device creation

> `POST /v1/devices` accepts optional `purpose: "run"` for an agent's run device in a format-3 estate. Run devices use the embedded or local-socket connectivity profile. Device admission remains a separate operation.

### With health and local-socket requests

> A bound MCP server supplies the `Vericairn-Run-Mcp` header on local-socket requests. The health response includes `boundRun` with the authenticated run ULID. `mcp.binding` means the binding is invalid or ended, or the route is unavailable to a bound server. `mcp.record-reach` means a route, record or pin falls outside the bound brief. `operation.triage-scope` means a requested operation exceeds triage’s read-only scope and dedicated triage-record write.
>
> The local-socket filter passes estate-reach work review, goal proposal, activation and step, and prompt save, use, copy and preferences to the service’s ordinary authorization checks. Brief reach and triage continue to restrict their respective calls. Harness qualification accepts optional `requireConfinement`, which refuses for shipped launchers in 0.9.5. Ordinary qualification can retain the per-channel diagnostic observations.
