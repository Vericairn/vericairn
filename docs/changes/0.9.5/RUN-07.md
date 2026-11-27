# RUN-07: Restricted run tools, record reach and confinement

## docs/operator-guide.md

### In "18. Routing, asks and the worker", with run admission

> From 0.9.5, execution policies may restrict a run's `toolSet` to `standard`, `read-only`, `edit` or `retrieval` and its `recordReach` to `estate` or `brief`. The worker applies all inherited restrictions. Combining `edit` with `retrieval` gives `read-only`. Retrieval needs permission in the assignment brief. The worker checks these restrictions before intent and again before dispatch.
>
> Claude Code's `read-only` set removes Bash, Write and Edit. Edit needs a confinement probe for writes. A launcher that keeps its shell needs confinement for that shell before it can use a narrower tool set. Triage requires a public workspace, no credential or outward effect, read-only tools, and a bound MCP server.
>
> Use `devices create --purpose run` for an agent's worker MCP device and admit it separately. The worker binds the server to the run, principal and device. Brief reach serves the retained brief, its exact pins and records written through the binding. A bound server refuses calls after the run ends. A manually supplied run id alone has session authority.

## docs/limitations-and-platforms.md

### In the worker and native harness limitations, with qualification and reach

> Confinement evidence names one exact launcher version, platform and matching probe digests. It covers outside file reads and writes, local sockets, the CLI, network and the platform's key custody. A reachable or unknown key custody prevents any confinement claim. A qualifying run stops on a network, scope-read or credential observation, and the runtime requires newer qualification evidence before relying on the affected configuration again.
>
> The native launcher confinement qualification on each platform is the separate live qualification. A harness's shipped baseline establishes its inventory. Confinement evidence comes from live qualification. The triage record writer is supplied by the conversation triage feature.

## docs/api-v1.md

### With device creation

> `POST /v1/devices` accepts optional `purpose: "run"` for an agent's run device in a format-3 estate. Run devices use the embedded or local-socket connectivity profile. Device admission remains a separate operation.
