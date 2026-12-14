# CODE-114: Standing proposal previews list grants and operator requests

## docs/operator-guide.md

### In "Standing agents (0.9.4)", after the proposal example

> From 0.9.7 (CODE-114), use `goal propose --check` to see a standing proposal's needs before recording it.
> The proposal's printed preview and `goal due` on the recorded proposal show the same list, alongside the triggers,
> occurrences and caps. Each entry names its effect and required grant, with the grant shown as in force or missing.
> The list includes an operator request when the entry calls for one directly or when its grant is missing and
> the entry specifies a request. Workbench and MCP's `goal_due` show the same needs for a recorded proposal.
> The runtime checks grant availability using its current time and local routing. Use `goal due --as-of` to
> set the occurrence time.
> Text previews quote template fields, preserve printable spaces and escape controls and line breaks.
> JSON preserves the declared text.
> Previewing signs, grants, records and dispatches nothing.

## docs/api-v1.md

### With the goal proposal check and standing due routes

> From 0.9.7 (CODE-114), `POST /v1/goals/check` and the `vericairn.due/1` document from `GET /v1/goals/{id}/due`
> for a recorded proposal can include `needs`, in the standing flow's declaration order. Each row has `effect`.
> Rows requiring a grant give its `grant` scope and `availability` of `in-force` or `missing`.
> `operatorRequest` gives the request for an unconditional operator act or a missing grant with a declared fallback.
> The due route's `asOf` selects the occurrence time. Both previews check grant availability at the runtime's
> current time. Local routing for the holder can depend on the runtime's available launchers and admitted keys.
> A scope with unproven action or subject bounds, conditions or applicable reserved exclusions is missing.
> The `spending` grant must belong to a principal who may activate the goal. A `dispatch` grant must cover the
> recorded goal and belong to a dispatcher service principal. The template's `dispatchAction` can select an
> initial assignment (`assign`) or a reassignment (`reassign`). Dispatch requires an agent in the roster
> selected for the work role. Reassignment also requires that the roster name no person for that role.
> Omission requires both capabilities. The dispatcher must have capacity left under its daily cap.
> This is a read of the proposal. It writes no authority, assignment or operator request.

## docs/api-compatibility-0.9.7.md

### Under the standing proposal preview

> `GoalProposeCheckResponse.Needs` is an optional .NET list of the new `Vericairn.Protocol.StandingProposalNeed`
> records, with `Effect`, `Grant`, `Availability` and `OperatorRequest` properties.
> `StandingProposalNeed.RenderText()` renders one entry as quoted text. The goal proposal check response's
> JSON exposes the list as `needs`. For a recorded proposal, `vericairn.due/1` JSON and MCP's `goal_due`
> in JSON form expose the same list.
> MCP's `goal_due` rejects an invalid `form` before looking up the goal or counting a read.
>
> `Scopes.Publication` names the `publication` scope. `Scopes.Known` appends it after `dispatch`, so the
> authority record reference also lists it among the known scope names.
>
> A flow pin whose template includes the top-level `needs` field requires a 0.9.7 or later template reader.
> Older runtimes cannot resolve that exact pin and refuse standing dispatch for it. In a mixed-version estate,
> upgrade the runtimes that read or dispatch the standing agent before pinning such a flow.
