# CODE-85: Outside text by exact pin

## docs/operator-guide.md

### In "14. Agents through the MCP server", after the description of record and resource reads

> From 0.9.5, MCP lists and derived views continue with the records the caller can read. Status, check, progress, policies,
> documents, events, goal lists and details, goal progress, goal due, release submission checks, release bases, asks, decisions
> and assignment overlap checks and previews omit or mark withheld records. Goal lists derive statuses from the visible
> records. The goal and saved-prompt lists account for bound runs' private reads. Work briefs and context packages identify
> every withheld source in the selection by exact reference and context pin, including prepared run intents, their signing
> devices and named optional documents. Withheld documents use the exact record reference and pin of their revision.
> Any withheld original leaves the selection incomplete. Template rendering omits withheld reachable originals and names
> them as withheld. A release basis
> with withheld evidence marks the response with `withheld: true`.
>
> An exact withheld record or view subject returns `mcp.exposure`. An admitted bound run can supply the original's exact
> context pin to read outside text. For `template_render`, provide the pins in `contextPins`. The runtime records each
> read before returning the bytes and refuses it when the run would combine private holds, outside reads and outward
> sends. In a public estate, a push carrying an outside-derived record waits for a person's cutting review of each
> exact record.
>
> A person's or service's unlaunched MCP writes have provenance in the serving runtime's live store and owner-only write
> receipts. A clone with only the records cannot establish that session provenance. Agent-signed records still derive an
> unbound agent origin from the records when there is no evidence of an admitted run write.
>
> Flow inputs declared as `path`, `outcome`, `disposition` or `measure` receive the runtime's projection. Reasons, summaries,
> evidence and the producing record are excluded from the hand-off. Identifiers and hashes in a projection confer no access
> to originals. The runtime assigns `item-1`, `item-2` and so on to new `each` list entries for outside-derived goal writes,
> including a person's write signed by a device covered by an open reading run. New instance names are slugs of at most 24
> characters. Stored names of up to 100 characters remain readable and continue to identify existing assignments. A goal
> revision may retain those names.

## docs/api-v1.md

### After the context-original endpoint

> The exact-original reader accepts `progress-note` pins reported as `claimPin` for the current interim claim on the progress
> response and the worker run row's `requestedProgress`, including when the claim text is withheld. Replacing a claim
> makes its earlier pin unavailable. A worker run row can also report `retainedSourcePins` for the public web originals
> retained at settlement. The bytes are available only on the runtime that holds them and through an admitted bound run
> whose read can be recorded.
>
> Local stdio clients use `Vericairn-Mcp-Scope` to identify an MCP request when calling over the owner-only socket. This voluntary
> marker invokes the serving rules and grants no identity, read authority or run binding. The daemon maps an MCP exposure refusal
> to HTTP 403 with a `mcp.exposure` problem. MCP `resources/read` and `resources/subscribe` return JSON-RPC `-32602`
> with the exposure refusal's message. Subscription checks reject operator-queue records before reading them. Without the
> marker, same-user callers have ordinary local access. A retained public web original still requires an admitted binding.
> The acting principal in a local stdio marker lets the tool registry see whether this machine holds its admitted ordinary device. The runtime supplies only control metadata when the device record is
> withheld. Signing still uses the existing admission and device checks.

## docs/api-compatibility-0.9.5.md

### In the record-format additions, after the agent-run additions

> An agent-run settlement, including a stopped run, can carry `writtenObserved` with the bound server's count and up to 1,000
> distinct exact record references. An unreadable or incomplete log reports `complete: false` and lists only verified references.
> The `outside-read` and `private-read` signal codes report the server's observed reads. Older readers refuse these additions.
> An operation carrying `sourcesObserved` is an outside original for exposure decisions.
>
> Flow template step inputs from a step output accept `projection` with the value `path`, `outcome`, `disposition` or `measure`.
> Only `measure` takes `measures`, with one to eight unique fields, each declaring `field`, `min` and `max` for its integer value.
> An assignment's step inputs name the `projection` in place of a record pin. The runtime derives the values when it serves the step.
