# CODE-85: Outside text by exact pin

## docs/operator-guide.md

### In "14. Agents through the MCP server", after the description of record and resource reads

> From 0.9.5, MCP record lists, resources and searches withhold outside-derived records and their originals. An exact context pin
> can serve outside text to a bound run only when the additional read is compatible with the run's holds and outward channels.
> Unlaunched sessions receive `mcp.exposure` for those reads. If a composed view would expose a withheld record, the runtime refuses
> that view. A public estate push that carries an outside-derived record stops for a person.
>
> Flow inputs declared as `path`, `outcome`, `disposition` or `measure` receive the runtime's projection. Reasons, summaries, evidence
> and the producing record are excluded from the hand-off. Identifiers and hashes in the projection confer no access to originals.

## docs/api-compatibility-0.9.5.md

### In the record-format additions, after the agent-run additions

> An agent-run settlement can carry `writtenObserved` with the bound MCP server's total count and up to 1,000 exact record references.
> Assignment step inputs can name a typed `projection` in place of the input record reference. The runtime derives the values when it serves the step.
