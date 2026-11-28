# CODE-85: Outside text by exact pin

## docs/operator-guide.md

### In "14. Agents through the MCP server", after the description of record and resource reads

> From 0.9.5, MCP lists, searches and composed views withhold outside-derived originals. Status, check, progress, policies,
> documents and events continue to report the visible estate. When a view needs a withheld original to assemble its result,
> it returns `mcp.exposure` for that view. An exact context pin serves outside text only to an admitted bound run and records
> the read before sending the bytes. If adding the read would combine private holds, outside reads and outward sends, review
> the exact original or change the run's permitted reach before retrying. In a public estate a push carrying an outside-derived
> record stops until a person makes a cutting review of each such exact record.
>
> A person's or service's unlaunched MCP writes have provenance in the serving runtime's live store and owner-only write
> receipts. A clone with only the records cannot establish that session provenance. Agent-signed records still derive an
> unbound agent origin from the records when there is no evidence of an admitted run write.
>
> Flow inputs declared as `path`, `outcome`, `disposition` or `measure` receive the runtime's projection. Reasons, summaries,
> evidence and the producing record are excluded from the hand-off. Identifiers and hashes in a projection confer no access
> to originals. The runtime assigns `item-1`, `item-2` and so on to new `each` list entries supplied through the bound server
> of a reading run before it signs the goal. Stored instance names continue to identify their existing assignments.

## docs/api-v1.md

### After the context-original endpoint

> The exact-original reader accepts `progress-note` pins reported as `claimPin` for the current interim claim on the progress
> response, including when the claim text is withheld. Replacing a claim makes its earlier pin unavailable. A worker run row
> can report `retainedSourcePins` for the retained public web originals recorded at settlement. The bytes are available only
> on the runtime that holds them and only through an admitted bound run whose read can be recorded.
>
> Local stdio clients use `Vericairn-Mcp-Scope` to identify an MCP request when calling over the owner-only socket. This voluntary
> marker invokes the serving rules and grants no identity, read authority or run binding. The daemon maps an MCP exposure refusal
> to HTTP 403 with a `mcp.exposure` problem. Omitting the marker gives the same-user caller its ordinary local access. A retained
> public web original still requires an admitted binding. The acting principal in a local stdio marker lets the tool registry see
> whether this machine holds its admitted ordinary device. The runtime supplies only control metadata when the device record is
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
