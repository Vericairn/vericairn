# The MCP server

From 0.8.4, the server offers estate briefs, records, pinned documents and
context packages as read-only MCP resources, alongside standard `prompts/list`
and `prompts/get` and the prompt library tools. Prompt offers carry categories
and arguments and are filtered for the connected principal. Hidden,
estate-disabled and retired prompts are omitted. `prompts/get` records a use
with a new assignment, run or ask answer before returning its message, under
the same admitted-operator permission as `prompt_use`. See
[MCP prompts](prompts.md#mcp-prompts) for the required target and exact-definition
arguments. Serving a resource or prompt gives its content no authority.

From 0.8.3, `release_submit_check` is a read tool available without an admitted
signing device or presence. Required inputs are `product`, `version`, `by` (the intended submitter),
`commit`, `expected` (the product hash) and `clientBuild` (the full submitting client build identity).
Optional inputs are `provider`, `repository`, `ref`, `workflow`, `settings` and `reconciliation`, as on
submission. It returns the API's `ReleaseResponse` with `check.objections`, each naming a reason and
`nextAction`, and marks a refused check as a tool error. It reports all admission objections, signs
nothing, creates no record or retained object, calls no release provider and never fetches. A passing
check grants no authority; submission evaluates again. See [API v1](api-v1.md#release-submission-check-083).

Vericairn 0.8.0 adds `policies_list`, `policy_show`, `policy_kinds`,
`policy_evaluate`, `writing_exceptions_list` and `writing_exception_show`.
They return the same basis, findings, duty evidence and writing locations as the API.
`release_basis_get` reads a retained release-admission evidence hash, including the original
source bytes, duty findings and exact proof references. It creates no record and grants no authority.
`work_result` preserves optional `duties` with their exact scope and proof bindings; those submissions
require `expected`, the current attempt hash. The operator-only `work_review` tool takes `result`,
`expected` (the current result hash) and the ordinary review `body`, including exact `read` references.
The server checks current operator roles and device admission when listing and calling `work_review`;
workers cannot list or call it. The runtime signs as the connection principal and validates the evidence and review independence.
Neither tool accepts work or a release. See [duty evidence transport](policies.md).
`policy_evaluate` accepts optional `asOf` and `release` preview inputs. Reads create no record
and offer no release acceptance operation. See [Inspecting estate policies](policies.md).

`vericairn mcp serve` exposes an estate to a coding agent over the Model Context Protocol: newline-delimited JSON-RPC 2.0 on standard input and output, the stdio transport used by compatible agent harnesses. The server is a client adapter over the estate API: the adapter itself opens no live store, holds no key of its own and adds no permission; every tool is a call through the daemon when one serves the estate, or through the embedded runtime otherwise, and the runtime evaluates authority behind each call exactly as it does for the command line. When a daemon serves the estate, the server stays its client and never a second owner of the estate's live state. Without one, `mcp serve` holds the embedded runtime, and with it the live state, for its whole session, and a daemon started meanwhile does not detect it, so start the daemon first (`vericairn runtime start`) when other clients use the estate at the same time.

Agents built with LangGraph, CrewAI or AutoGen connect through their frameworks' MCP clients: [Vericairn for agent builders](agent-builders.md) and its guides show each connection, run as written against a scratch estate.

## Run-bound access and outside text (0.9.5)

The worker can bind its stdio server to the exact run, principal and admitted run device. The local
ticket authenticates the binding. Brief reach serves the retained brief, its exact pins and projections,
and confirmed writes from the binding. A bound server refuses calls after the run stops being in flight.
A manually supplied run id alone gives only session access.

An unbound session's exposure counts as unknown. General MCP views withhold outside-derived text.
A brief or context package lists withheld sources in its selection and labels the selection incomplete.
A withheld document's listed pin identifies its revision record and retrieves that record where permitted.
An admitted bound run can request an exact original allowed by its reach through `context_read`. The
runtime accounts for an outside read before returning the bytes and refuses it with `mcp.exposure` if
it would give a sending run both holds and reads. An exact outside read from a session also returns
`mcp.exposure`. A source outside brief reach returns `mcp.record-reach`.

In 0.9.5 the runtime stops outward effects when their exposure holds private material and reads outside text.
A person's rendered review can cut the exposure of an individual record under verified presence.
[Admission and withholding procedure](holds-reads-sends.md)

`estate_status` counts the records visible to the session and derives work
state from that same set. A signed network bridge opens an unbound session.
An unbound agent's writes, including its own attempts and results, are
outside-derived and can be omitted. Its assignment can show zero attempts
or `no attempt` even after a write succeeds, and status carries no withheld
marker. Keep the returned record id as the write receipt. To confirm the full
work state from the estate's local operator session, run
`vericairn work observe <work-order key>` or `vericairn status`.
The same applies to work state derived from any outside-derived record, including another agent's
attempts and results and the operator's acceptance of them. Work the operator accepted with an empty
basis can therefore read `planned` through the bridge, with its assignment at `no attempt`, while
`vericairn status` on the runtime shows it accepted. An acceptance does not clear the result's outside
exposure ([accepting an agent's outside-derived result](operator-guide.md#6-review-and-acceptance)).

## Search (0.9.2)

The `search` read tool searches the estate's machine-local keyword index of records, pinned documents and knowledge drafts.
It takes `query` (at most 1,024 UTF-8 bytes of words, double-quoted phrases and the filters `type:`, `kind:`, `path:`, `key:`,
`since:`, `before:` and `history`), optional `limit` (a decimal string, 10 when omitted, at most 50), `allowStale` (`true`
to answer from the index as it is, labelled stale) and `method` (`keyword`; `semantic` is refused with its reason). It
returns the API's `SearchResponse`, and the result's `_meta` carries `vericairn/trust` (untrusted content) and
`vericairn/selection`, the selection's hash. The search is filtered by the connection's principal, the `--as` it serves;
naming a principal only narrows what is read. Candidates are data and grant no authority: read one by its pin with
`context_read`, which rechecks hash and access. Search may return a record the estate does not count, for example an
unanchored or forged one; a candidate's standing is judged by reading it, never by search.

`context_prepare` and `work_brief` take an optional `search`, one query or an array of up to five; the top three new
candidates of each become optional sources pinned by exact hash after the explicit selection, and the manifest records every
search. A record the estate does not count is never selected: it is recorded as `excluded`, with its reason. Without
`search` both tools are unchanged.

A worker starts its run's server as `mcp serve --as <agent> --run <run id>`. The worker prepares an empty
machine-local, owner-only search log for the run. The run's settlement records searches from that log as
`searchesObserved` in format 3. A missing log or an unreadable selection yields an incomplete list.
An empty log records nothing. A same-user process with access to the log can change it. Searches
outside the run's server are ordinary reads and do not appear in that log.

## Discovery and dnx

From 0.8.2, the `dotnet-vc` package includes the `McpServer` package type alongside `DotnetTool`,
and an embedded `.mcp/server.json` for the official MCP Registry name
`io.github.Vericairn/vericairn`. The manifest's server and NuGet package versions are generated
from the package version when packing. The package README carries the registry's `mcp-name`
verification line.

After package publication and indexing, find `dotnet-vc` through
[nuget.org's MCP server filter](https://www.nuget.org/packages?packagetype=McpServer&q=dotnet-vc).
The [official MCP Registry](https://registry.modelcontextprotocol.io/) listing follows the
release's publication through the `mcp-registry` workflow from 0.9.2, or a dispatch for an
earlier release ([MCP Registry publication](operator-actions.md#mcp-registry-publication)).
Preparing these files does not establish that either public listing exists.

With the .NET 10 or .NET 11 SDK and published package version, the client's stdio command is:

```sh
dnx dotnet-vc@0.9.5 --verbosity quiet -- --estate "<estate-root>" --as "<principal-id>" mcp serve
```

The registry manifest requires `estate_root` (the existing estate's root directory) and
`acting_principal` (a principal id in that estate). It maps them to `--estate` and `--as`
before `mcp serve`. The existing `dotnet vc --estate <estate-root> mcp serve --as <principal-id>`
form also works. The root `--as` form applies only to `mcp serve`; other commands retain
their own identity options. Required registry inputs grant no authority: write tools still
require that principal's admitted device on the machine running the server. A connection
without that device has the read-only tools.

The manifest also sets the dnx runtime's `--verbosity quiet` so package installation messages
do not enter the JSON-RPC output stream. Keep that option when configuring a client by hand.

## Protocol subset

`initialize` (the server accepts 2025-11-25, 2025-06-18, 2025-03-26 and 2024-11-05 and proposes 2025-06-18 when the client names none of these; the `instructions` field describes the server), `notifications/initialized`, `ping`, `tools/list`, `tools/call`, `resources/list`, `resources/templates/list`, `resources/read`, `prompts/list` and `prompts/get`, and from 0.9.2, when the estate's runtime keeps an event journal, `resources/subscribe` and `resources/unsubscribe` with the server's `notifications/resources/updated` and `notifications/resources/list_changed` ([Subscriptions and notifications](#subscriptions-and-notifications-092)). Unknown methods answer with the JSON-RPC "method not found" error; an unparsable line answers with "parse error"; a call to a tool the connection cannot see answers with "invalid params" and names no hidden tool. Sampling is not implemented. Over standard input and output the server speaks this subset; from 0.9.2 the daemon also serves it over Streamable HTTP at `/mcp`, to agents' and services' devices on other machines, as [Network MCP](#network-mcp-over-streamable-http-092) describes. A client must support this subset; the server supplies no fallback for an unsupported method or transport.

From 0.9.5 (MCP-06), the stateless `2026-07-28` revision is available alongside the session-based revisions.
A stateless client sends `io.modelcontextprotocol/protocolVersion` and `io.modelcontextprotocol/clientCapabilities`
in each request's `params._meta`. It may start with `server/discover` to get the supported versions, capabilities
and server identity. Both revisions use the same tools, resources, prompts and runtime authorization. A stateless
client follows resource changes with `subscriptions/listen`. The first notification acknowledges its filter and the
stream's notifications carry the subscription's request ID. Successful stateless results carry `resultType`.
Discovery, lists and resource reads carry private cache metadata with a zero TTL.

From 0.9.4 the `initialize` result's `_meta` also carries `vericairn/toolDefinitions`, the count and
SHA-256 of the build's tool definitions ([Tool annotations and definitions](#tool-annotations-and-definitions-094)),
and over standard input and output the server answers `initialize` before it reads the next line, so a client that
sends requests with it still gets `initialize`'s reply first.

Initialization declares `prompts: { listChanged: false }` and `tools: { listChanged: false }`, and
`resources: { subscribe: true, listChanged: true }` (0.9.2) when the estate's runtime is running and keeps the
event journal, or `resources: { subscribe: false, listChanged: false }` on the embedded runtime, which keeps
none; there `resources/subscribe` answers "method not found". Listings return their complete
current result without a continuation cursor; an unknown cursor is refused.
Clients refresh a listing when needed. Reads and listings support request
cancellation through the existing transport.

## Resources (0.8.4)

`resources/list` returns current records of every type, work briefs, assignment
briefs, pinned estate documents and work context packages. It lists metadata
without assembling every brief or reading every document body. A listed document
can be unavailable in a copy that lacks its exact original; a read reports that
failure without substituting a newer revision. Superseded records and older
document pins remain addressable through `resources/templates/list`.

The URI authority is the estate's identifier. Each path component is percent
encoded; `key` means a record identifier or work-order key, except for documents,
where it is the self-contained `vc1_` pin returned by context preparation.
An assignment brief adds its exact `assignment` query parameter.

| URI template | Matching read and bytes |
| --- | --- |
| `vericairn://{estate}/brief/{key}{?maxBytes,recipient,assignment}` | `work_brief`: the complete measured Markdown as UTF-8. CLI: `work brief <key> --agent-context`, with `--max-bytes`, recipient and assignment when selected. |
| `vericairn://{estate}/record/{key}` | `record_get`: its complete envelope, rendered as canonical pretty UTF-8 JSON, identical to `records show <id>`. The tool's response wrapper is excluded. |
| `vericairn://{estate}/document/{key}` | `context_read`: the original bytes at that pin, identical to `context read <pin> --original --out <new-file>`. |
| `vericairn://{estate}/context/{key}{?maxBytes,form}` | `context_prepare`: by default, the exact canonical pretty UTF-8 package payload whose hash and size the API and CLI report. `form=text` returns the tool and CLI human rendering; `form=json` returns the complete `context prepare --json` response, including its sidecar. |
| `vericairn://{estate}/goal/{key}` (0.9.2) | `goal_progress`: the goal's progress condition by condition, as UTF-8 text; `key` is the id of any of its revisions. `resources/list` lists each current goal's. |
| `vericairn://{estate}/asks/{key}` (0.9.2) | `asks_list` with `form` `json` for the session's own principal: `key` is that principal's id, and another principal's asks, or any on a connection acting for none, are unavailable. `resources/list` lists it when the session acts for a principal. |

For example, `resources/read` takes
`{"uri":"vericairn://<estate-id>/context/<work-order-id>"}` after replacing the
placeholders with identifiers from the listing. Each result has one item in
`contents`, with the requested `uri`, `mimeType`, and a base64 `blob`. All four
kinds use a blob so binary data, UTF-8, carriage returns and trailing newlines
survive without text conversion. Decode the blob before checking its metadata:

- `_meta["vericairn/hash"]` is `sha256:` plus the lower-case SHA-256 of exactly
  the decoded bytes, and `_meta["vericairn/bytes"]` is their length.
- `_meta["vericairn/sourceHash"]`, when present, identifies the record content
  or context payload separately from its rendering. A record's content hash
  differs from the hash of its complete envelope, which also carries signatures.
  A context payload's hash equals its resource byte hash in the default form;
  its text and sidecar forms have their own byte hashes.
- `_meta["vericairn/trust"]` labels the body as untrusted content that conveys
  no authority. No label, pin or URI grants permission.

Every retrieval uses the runtime's matching read operation and current estate
access. Wrong-estate identifiers, missing originals and access refusals return
an error without content. No resource exposes the operator queue, authors a
record or retains an object. `maxBytes` is a context allocation, independent of
any spending cap; required overflow refuses and never truncates. The ordinary
CLI brief still includes its complete selected scope; `--agent-context` opts
into the measured MCP selection, and `--max-bytes` implies that selection.
Briefs include the communication observation's freshness time. Independent reads
can therefore have different hashes even when the underlying records have not
changed; each hash identifies the exact bytes of that particular response.

From 0.9.4 (DOCS-38), `resources/list` also lists `vericairn://docs/llms.txt`, the documentation index of
the Vericairn release serving the connection, in [llms.txt](https://llmstxt.org/)'s form: a release links its
own frozen documentation set's `llms.txt` and `llms-full.txt` at the release's tag on GitHub, and a development
build, which has no set of its own, links the repository's root `llms.txt`, which points at the current set.
It is the same for every estate and connection, reads nothing from the estate, and carries the same `_meta` as
the goal and asks resources. It changes only with the release, so it is not subscribable. A user's agent reads
it to find the guides of the release it talks to.

The MCP adapter uses the API's additive `GET /v1/resources` and
`POST /v1/resources/read` operations. Both are reads, including the POST; they
require no signing device, presence or write ledger. An older API implementation
can return `unsupported`; no alternate read path circumvents that refusal. The
goal and asks resources (0.9.2) read through the goal and asks operations the
tools use, and their `_meta` carries the hash, length and trust label without a
`sourceHash`.

## Subscriptions and notifications (0.9.2)

From 0.9.2 (`MCP-05`) an agent session hears what changed in what it subscribed to, without polling. The
server declares `resources.subscribe` and `resources.listChanged` when the estate's runtime is running
(`vericairn runtime start`), which keeps the [event journal](api-v1.md#the-event-stream-092); the embedded
runtime keeps none, so a server over it declares neither and serves no subscription. Every notification is
derived from that journal, followed from a cursor of the session's own; the server never reads records to
find a change.

`resources/subscribe` takes `{"uri": ...}`: a record, brief, document, goal-progress or asks URI the session
may read. The server reads the resource once through its matching read first, so a URI the session may not
read, or one that names nothing, is refused as `resources/read` refuses it; a context package, an operator
request or its closing, and another principal's asks are not subscribable (`invalid params`). A session holds
at most 32 subscriptions; subscribing again to one it holds changes nothing; `resources/unsubscribe` ends one,
and nothing more is told of it. What counts as a change of each:

| Resource | Changes with |
| --- | --- |
| A record | a record event about it: a revision of it, or a record that rests on it, directly or through what it rests on (for a work order, its assignments, attempts and results; for a goal, its work orders) |
| A brief (with or without `assignment`) | a record event about its work order, in the same sense |
| A document pin | a record event about the pinned revision: chiefly a later revision of the document, which supersedes it, though the pinned bytes never change |
| Goal progress | a record event about the goal, or a change of one of its flow steps |
| The session's asks | a change of an ask put to the session's principal: raised, changed or cleared |

A subscribed resource yields `notifications/resources/updated` with the URI exactly as subscribed, at most once
a second per URI, and any write the session may read yields `notifications/resources/list_changed` at most every
five seconds, since it changes what `resources/list` returns; a change inside either interval is told once, when
it ends. Only changes observed after the subscription count. A notification is a hint, never authority, and
carries no content: read the resource again to see what changed. After a gap the journal cannot honor (more
than seven days, a lost journal), every subscribed resource and the listing are told once.

**Over standard input and output** the notifications are lines between responses, never inside one. The server
follows the journal with one selecting long poll, `POST /v1/events/select` on the local socket for the acting
principal (or for the operator when the session acts for none), only while the session holds a subscription: the
runtime says for each event which of the session's subscriptions it concerns, so a round costs one read however
many there are. These reads take the MCP servers' own four slots of the local socket, never the command line's,
so `vericairn events watch` and the command line's other reads are never locked out by MCP sessions. Beyond four
following sessions they take turns: a session waiting for a slot asks the one that has held its slot longest, once
it has held it five seconds, to answer at once with what it has, and takes its place; nothing is lost, since each
reads on from its own cursor, but a notification can come up to a turn later. A read that does not wait, as the
check behind initialization and each subscription's start, takes no slot, so a session declares subscriptions and
subscribes even while every slot is held; a busy runtime is retried, never taken for one without a journal.

**Over Streamable HTTP** they ride the session's server stream, the one GET opens, bound to the session's device
and profile (see [the server stream](#network-mcp-over-streamable-http-092)). The stream reads from where the
session stands: from its first subscription, and after a stream ends, from where it ended, so a client that
opens it again within the journal's seven days misses nothing. The bridge, `vericairn mcp serve --connection`,
holds that stream for its client while the client holds a subscription the runtime accepted, and lets it go when
the last one ends, so a session that subscribes to nothing holds none of its device's stream slots. It writes
each resource notification to standard output as a line between responses, passes on nothing else the stream
carries, discards a message over 64 KiB unread, and signs nothing a notification says; when the runtime ends a
session and the bridge opens another, it subscribes the new one to the same resources.

**The audience check.** Every notification passes the same check at delivery as `GET /v1/events`: the
session's principal must be able to read the event's subject and every source under the matching read's rule,
and per-principal state, such as attention, reaches only its own principal. A withheld change yields nothing,
and no notification, interval, count or timing tells it from none. On the network, before any notification
is sent, including one that waited for its interval, the device must still be admitted with the key that
opened the session and still permitted its profile, read afresh from the records as the runtime holds them then,
not from the last derivation pass: a revocation, a rotated key or a withdrawn profile ends the session and its
stream first. Operator-request events never reach MCP on any path: a request event, an
operator request's record, its closing and the attention it raises yield no notification, list change or
`events_read` envelope, since the operator queue stays off MCP.

**`events_read`**, a read tool for harnesses that hide notifications, reads the same envelopes
(`vericairn.event/1`, identities, hashes, kinds, states and categories only) after a cursor:

| Argument | Meaning |
| --- | --- |
| `after` | The cursor to continue from: the `cursor` an earlier `events_read` returned, or a state read's `eventsCursor`; omitted, the journal's head |
| `kinds`, `types`, `subjects`, `to`, `categories` | Filters, as `GET /v1/events` takes them; `kinds` defaults to every kind but `request`, which is refused, as an operator-request record type is in `types` |
| `limit` | The most envelopes returned, 1 to 256; 100 when omitted. When more remain, the returned `cursor` is the last envelope's, and the next read continues there |
| `wait` | Seconds to wait for an event when none is there yet, 0 to 25; 0 when omitted |

It returns `EventsResponse` as JSON (`events`, `cursor`, `reset`, `problem`). Its cursors are the runtime's,
sealed for the reading principal: another principal's cursor, a malformed one, one from another epoch or one
older than the journal keeps answers `reset` with no events, and the reader reads the state again before
continuing. A session acting for no principal reads no attention. It reads with `POST /v1/events/select`, which
never streams: over standard input and output a read that waits takes one of the MCP servers' slots in turn, and
over the network, where it is offered at any scope as the network design allows, one of the device's four stream
slots while it waits. A wait ends when its seconds do, to the millisecond, however the runtime's own waits
divide it. On the embedded runtime it answers that the daemon keeps the journal.

**Qualification per harness version.** Whether a harness shows notifications or needs `events_read` differs by
harness and version, and nothing here claims either for any harness. An estate records what it observed as a
`qualification` whose profile is `<harness> <version> over MCP notifications` or
`<harness> <version> over MCP events_read` (for example `Claude Code 2.1.296 over MCP notifications`), with the
recorded observation as evidence; the orientation file's agent matrix shows each in its own column, naming the
version, and every harness stays a non-claim until then. This build's tests exercise both paths with the
in-process clients and the bridge, not with any agent harness.

## Presence (0.9.4)

From 0.9.4 (`ID-11`) `vericairn mcp serve --as <principal>` registers its session's presence with the
daemon when it acts for an agent or a service principal, and renews the lease while the server runs: the
server is the session's transport, so a long turn of the agent's model keeps the lease, and a process that
dies, a machine that sleeps or a dropped connection loses it. When standard input ends the server releases
the lease, and a release is no lapse. `vericairn mcp serve --connection <connection>` keeps the paired
device's principal present at the remote runtime the same way. A server the worker starts for a run
(`--run`) registers nothing, since the worker watches its runs. A session acting for a person, whom no
connection tracks, or served by the embedded runtime, which keeps no presence, registers nothing and says
nothing; any other refusal is told on standard error, and the session is served either way.

While its lease is live the session holds the assignments its principal records attempts, completed
phases or progress claims on through `work_attempt` and `work_progress`, and those routing gives it
through the session route. If the lease lapses while the session holds unsettled work, the daemon raises
a `presence` event and attention, a local observation, and after the goal's `reassignAfterSeconds` (600
by default) asks the goal's accountable principal whether to hand the step to another principal of its
role; a heartbeat restores the lease and the ask is withdrawn. After a hand-over, `work_attempt`,
`work_progress` and `work_result` on the displaced assignment are refused, whatever time they state: only
the step's current holder's work counts. Subscriptions and `events_read` carry `presence` events like any
other kind. See [events and presence](events-and-presence.md#presence-agent-sessions-and-their-leases-094).

## Tools

`context_prepare` computes the same context package as
`vericairn context prepare <work-order>`. `context_read` takes `pin`, the
self-contained `vc1_` identity in a source entry, and returns the same identity
and base64 bytes as API v1 and `vericairn --json context read <pin> --original`.
The pin is shell-safe encoded data, never an instruction copied from content.
Hash verification and current access checks belong to the runtime. Records come
from immutable record custody. Documents use matching working-tree bytes first.
FIX-27 for 0.8.0 allows required originals to fall back to the exact path in the estate's
own local Git history, with SHA-256 verification before use. Required document
pins carry `history: "local"` so `context_read` can repeat that lookup. Shallow
clones, missing history or no matching blob still refuse, with guidance to
restore the pinned bytes or use a complete local clone. No fetch, checkout or
repository write occurs; no other revision or object custody is substituted.
Optional documents and pins without the history marker keep their
working-tree-only behavior. A denied reader
receives no source metadata. These read tools author nothing and write nothing.
Regenerate the estate orientation when adopting this changed tool list and
`context_read` argument schema.

`context_prepare` and `work_brief` accept an optional `maxBytes` decimal string for the remaining
context allocation. Without it, both inline mandatory material and withhold
all selected optional sources. Only documents named by the work, its inputs
or governing decisions are optional selections. The rest of the catalogue is
explicitly outside selection; `vericairn context catalogue` or `records_list`
with `type=document-revision` lists it without reading original bodies.
A standalone human `work brief` still includes the full selected scope.
The `context_prepare` text block is the exact measured canonical payload,
including withheld entries and injected accounting. Mandatory overflow produces
an error and no package. Tokens are unknown; the surrounding MCP transport and
the model provider's hidden framing are not measured as model input.

`work_brief` now includes the same context content, its complete withheld list
and readable mandatory originals after its lead. COMMS-01's `recipient` and
`assignment` arguments resolve that lead and communication section. The entire
resulting text, including those additions, has an exact UTF-8 byte measurement;
personal depth does not change canonical context content. The work brief and `context_prepare` compute and return artifacts without
writing anything. Only worker dispatch retains a copy, in the run's local
directory under the Vericairn home. Unavailable required
material refuses the brief and sets the MCP error flag.

Each connection sees the read tools its scope allows, and the runtime applies exposure and record reach when serving their results. Read tools include `estate_health`, `estate_status` (the canonical status document), `estate_check` (validation and repository checks), `estate_progress` (the progress report as `vericairn progress` prints it, or with `form` `json` its canonical JSON), `work_brief` (the brief as Markdown, with the latest result's next step), `work_observe`, from 0.9.4 `work_overlap` (CODE-73: the active assignments by repository and every overlap of their effective permitted paths with its witnesses, resolution and the concurrent-paths policies that hold it, as `vericairn work overlap` prints it or with `form` `json` its `vericairn.overlaps/1` JSON; with `repository`, one repository's; with `brief`, a draft brief's overlaps before it is recorded), from 0.9.4 `goal_due` (GOAL-07: a standing agent's occurrences as of an explicit time, `asOf` or the runtime's clock, as `vericairn goal due` prints them or with `form` `json` its `vericairn.due/1` JSON; it carries no occurrence), `record_get`, `records_list` (the current records of one type, as compact rows), `decisions_list`, `decision_get`, `releases_list`, `devices_list`, `documents_due` (the living documents that are due or unavailable, with their levels and reasons), `goal_get` (a goal in the machine form of `vericairn goal show`, from 0.9.2 with a run's position in its flow, or without an id the estate's goals with their status), `goal_progress` (a goal condition by condition: each verdict and its reason, the current evaluation, the steps, a run's position, and what still stands between the goal and its acceptance), from 0.6.0, `asks_list` (what waits on a principal named by `to`, or on every principal: the asks still open or notified, at most three in one delivery with the recommendation first and the consequence of leaving each unanswered, the rest waiting in order, as `vericairn ask` prints it or with `form` `json` its canonical JSON) and, from 0.9.2, `events_read` (the events after a cursor that the connected principal may read, for a harness that hides notifications; see [Subscriptions and notifications](#subscriptions-and-notifications-092)).
Status and progress include repository checks, documents read local covered files and installed contributions, and device availability depends on keys held here. Those portions are observations from this runtime, not solely from the shared records.

From 0.9.6 (CODE-92), `estate_status` and `estate_progress` can reuse findings from record text when the file bytes and scanner version match. A successful call can populate the machine-local live store with those findings. `estate_check` scans record content afresh.

From 0.7.3, `estate_status` and the JSON form of `estate_progress` include
[compact current attention](required-attention.md), with complete source and
subject references, current state, freshness and an inspection command. Status
attention reads records alone, preserving the machine-independent status JSON.
Progress additionally includes runtime-local worker attention, labelled
`Local worker observations`, which can differ by runtime. The text progress report retains its existing
sections; `record_get` and other original read routes retain complete records.

Local stdio write tools require an acting principal with an admitted device held by the runtime. A bound worker uses the exact admitted run device. The offered tools also depend on the connection's role and scope. Local write tools include `work_attempt`, `work_progress`, `work_result`, `work_amend`, `document_review` (a review of an estate document by its path, refused where the declaration's `clearedBy` excludes the acting principal), and from 0.9.4 `goal_decide` (PROC-19: the decision of a run's decision step whose current assignment the acting principal holds, its paths, reasons and evidence by hash, as `vericairn goal decide` records it; refused for an agent where only a person decides, and never offered over the network), and from 0.9.4 `standing_possibility`, `standing_question` and `standing_publication` (GOAL-08: an output of a standing agent's occurrence, recorded by the contributor of the assignment that carries it, the runtime naming the goal, occurrence, assignment and the contributor's run in flight: a possibility with its fingerprint, sources and optionally evidence for and against, review triggers, links, a draft work order and extras; an ask to a person; or a publication request whose exact text the operator approves; another principal disposes of each, and none is offered over the network). A write the runtime refuses comes back as an error result carrying the runtime's findings, every objection at once. There is no tool that publishes, spends, creates or admits a device, runs an arbitrary command or authors an arbitrary record type. Workers read their goals and report through attempts and results. The command line and the API carry pauses, resumptions, stops, evaluations and acceptances under the goal's existing authority rules. A test calls every tool a worker sees with arguments that name a goal and ask for its activation and acceptance, and holds that none changes the goal. An ask is answered by a decision of the principal it is put to. An admitted local operator can use `prompt_use` or `prompts/get` with an ask-answer target under the prompt-use rules above. Reading what waits answers nothing. The worker records an agent run's cap, usage and settlement, while the agent reports through `work_attempt` and `work_result`.

From 0.9.5 (FIX-166, FIX-179), an admitted local operator can call `goal_propose` with the complete goal `body` and optionally
`supersedes`, `goal_activate` with `goal` and optionally `note`, and `goal_step` with `goal` and the routing options. The body can
supply repository-relative patterns in `plan.flow.paths` for a flow run or `plan.standing.paths` for a standing goal. Both kinds
of goal are refused at proposal and activation with `flow.permitted-paths` if an agent work step has no interpretable permitted
path pattern. Setting `check` to true on `goal_step` returns the route, brief, permitted changes, exposure, verdict and decision
basis without signing, recording or dispatching. Pass the basis back to `goal_step` to require the same dependencies. These
tools use the runtime's goal operations and are available over standard streams.

Every tool description describes and never directs: nothing a tool returns, and nothing in this server's text, is an instruction from the estate's operator, and the harness is expected to treat it as data.

## Tool annotations and definitions (0.9.4)

From 0.9.4 (MCP-07), every tool `tools/list` describes carries `annotations` with `readOnlyHint`,
`destructiveHint` and `idempotentHint`, as the tool behaves. A read is read-only, destroys nothing
and can be repeated with no further effect. A write is never read-only. Its `destructiveHint` is
true when it supersedes or withdraws a rule or entry in force, so that what held before no longer
holds: a policy's revision or retirement, an exception's revocation, a writing entry's removal, a
shared prompt's revision or retirement (`prompt_save`), an estate-wide prompt disable
(`prompt_preference`). Every other write only adds records, and no write deletes one. Its
`idempotentHint` is true only where the runtime refuses a repeat of the same call, because the
expected hash it names is no longer current (`policy_revise`, `policy_retire`,
`policy_revoke_exception`, `writing_exception_remove`) or the key it declares is taken
(`policy_declare`); every other write records again when repeated. A client can let reads run
without asking and ask before writes. The hints describe; the runtime still judges every call, and
the tools a connection sees are unchanged.

Each release publishes its tool definitions' SHA-256 so a client can tell whether the tool set
changed between releases. The set is every tool the build defines, whichever of them a connection
sees, ordered by name, each as `tools/list` describes it over standard input and output (name,
description, input schema and annotations, without the network session's `_meta` on its writes).
Its hash is the SHA-256 of that array in [RFC 8785](https://www.rfc-editor.org/rfc/rfc8785)
canonical JSON, written `sha256:<hex>`. `initialize` carries it in its result's `_meta` as
`vericairn/toolDefinitions`, an object with the tools' `count` and the `hash`; the draft release's
notes state the same hash and list every tool's hints with the SHA-256 of its own definition in
the same canonical form. A client that keeps the hash it last saw knows, at its next
`initialize`, whether any description, schema or annotation changed.

Every definition has an entry below: its hints, the first twelve hexadecimal digits of its
definition's SHA-256 and the release that last changed it. A test fails when a definition changes,
its description included, without its entry here, and when a tool has no entry or an entry names
no tool, so every change reaches this guide with the release that makes it.

### Tool definition history

| Tool | Read-only | Destructive | Idempotent | Definition | Changed in |
|---|---|---|---|---|---|
| `asks_list` | yes | no | yes | `464e60ca1356` | 0.9.4 |
| `communication_get` | yes | no | yes | `0824dc69cdea` | 0.9.4 |
| `context_prepare` | yes | no | yes | `f60641ca5be8` | 0.9.4 |
| `context_read` | yes | no | yes | `20a0bbd3ac9d` | 0.9.4 |
| `decision_get` | yes | no | yes | `9a63f45763bb` | 0.9.4 |
| `decisions_list` | yes | no | yes | `ee7daf22f452` | 0.9.4 |
| `devices_list` | yes | no | yes | `8dfcc0263487` | 0.9.4 |
| `docs_companions` | yes | no | yes | `ba483c9c14c4` | 0.9.4 |
| `docs_compare` | yes | no | yes | `7ccbe2d43871` | 0.9.4 |
| `docs_render` | yes | no | yes | `680ee8c54853` | 0.9.4 |
| `docs_sources` | yes | no | yes | `4a6e8171b576` | 0.9.4 |
| `document_review` | no | no | no | `c874d48e053f` | 0.9.4 |
| `document_sections` | yes | no | yes | `ccea07013c01` | 0.9.4 |
| `documents_due` | yes | no | yes | `ed7755a5c11d` | 0.9.4 |
| `estate_check` | yes | no | yes | `c7e76e889378` | 0.9.4 |
| `estate_health` | yes | no | yes | `ecdd7d982030` | 0.9.4 |
| `estate_progress` | yes | no | yes | `cb8d9ed9ec16` | 0.9.6 |
| `estate_status` | yes | no | yes | `c99a5e18c62c` | 0.9.6 |
| `events_read` | yes | no | yes | `be3f7a1e467c` | 0.9.4 |
| `goal_activate` | no | no | no | `c5677569e43f` | 0.9.5 |
| `goal_decide` | no | no | no | `2101fd20d4c9` | 0.9.4 |
| `goal_due` | yes | no | yes | `a47c6c3519fd` | 0.9.4 |
| `goal_get` | yes | no | yes | `ae07f1748a4f` | 0.9.4 |
| `goal_progress` | yes | no | yes | `25cc15685d14` | 0.9.4 |
| `goal_propose` | no | no | no | `77a28d18d169` | 0.9.5 |
| `goal_step` | no | no | no | `1b2d83379a74` | 0.9.5 |
| `policies_list` | yes | no | yes | `d7db25dc8221` | 0.9.4 |
| `policy_access` | yes | no | yes | `acb3f0697d0f` | 0.9.4 |
| `policy_declare` | no | no | yes | `b8c6cface47a` | 0.9.4 |
| `policy_evaluate` | yes | no | yes | `ae776055a09a` | 0.9.4 |
| `policy_except` | no | no | no | `101a7465422c` | 0.9.4 |
| `policy_kinds` | yes | no | yes | `45a07ee53487` | 0.9.4 |
| `policy_retire` | no | yes | yes | `50ad9146fe92` | 0.9.4 |
| `policy_revise` | no | yes | yes | `b06c4f742aa3` | 0.9.4 |
| `policy_revoke_exception` | no | yes | yes | `c76bef22a678` | 0.9.4 |
| `policy_show` | yes | no | yes | `120fca75adbf` | 0.9.4 |
| `prompt_copy` | no | no | no | `0b0604379dc6` | 0.9.4 |
| `prompt_preference` | no | yes | no | `9e9dcdc27272` | 0.9.4 |
| `prompt_save` | no | yes | no | `fc95dcc3e8e6` | 0.9.4 |
| `prompt_use` | no | no | no | `de3b2c7461ef` | 0.9.4 |
| `prompts_list` | yes | no | yes | `1602ce797fb3` | 0.9.4 |
| `record_get` | yes | no | yes | `a336aa849602` | 0.9.4 |
| `records_list` | yes | no | yes | `8f30b630145c` | 0.9.4 |
| `release_basis_get` | yes | no | yes | `c21bea8eb171` | 0.9.4 |
| `release_submit_check` | yes | no | yes | `c9015291b2f3` | 0.9.4 |
| `releases_list` | yes | no | yes | `cf11de0972ce` | 0.9.4 |
| `requests_list` | yes | no | yes | `5a5961b09f81` | 0.9.4 |
| `search` | yes | no | yes | `f82346a80ca3` | 0.9.4 |
| `section_brief` | yes | no | yes | `91ded4ebb196` | 0.9.4 |
| `standing_possibility` | no | no | no | `7f3e5c2ed31d` | 0.9.4 |
| `standing_publication` | no | no | no | `7c621ec08545` | 0.9.4 |
| `standing_question` | no | no | no | `a6a274865394` | 0.9.4 |
| `template_render` | yes | no | yes | `fe41aea3b1d4` | 0.9.5 |
| `work_amend` | no | no | no | `96deacbc6d2f` | 0.9.4 |
| `work_attempt` | no | no | no | `974da5261edd` | 0.9.4 |
| `work_brief` | yes | no | yes | `22f10ba7b351` | 0.9.4 |
| `work_observe` | yes | no | yes | `37410c7257ed` | 0.9.4 |
| `work_overlap` | yes | no | yes | `746c701bd5d5` | 0.9.4 |
| `work_progress` | no | no | no | `974a3906901d` | 0.9.4 |
| `work_progress_get` | yes | no | yes | `0d11d23679e0` | 0.9.4 |
| `work_result` | no | no | no | `d81870d77e1d` | 0.9.4 |
| `work_review` | no | no | no | `f65e17f98fc8` | 0.9.4 |
| `writing_exception_add` | no | no | no | `916b41adde32` | 0.9.4 |
| `writing_exception_remove` | no | yes | yes | `dc5199b6f0bb` | 0.9.4 |
| `writing_exception_show` | yes | no | yes | `fa01cab219cf` | 0.9.4 |
| `writing_exceptions_list` | yes | no | yes | `ae159aff5559` | 0.9.4 |

## Readable companions (0.8.0)

Four read tools share the runtime's companion operations: `docs_companions` lists
coverage, generator contracts, exact snapshots and adopted destinations;
`docs_render` reads an explicit revision or snapshot; `docs_sources` inspects the
same source basis without generating; `docs_compare` compares bytes and complete
membership without repairing. All four use the asynchronous API and its cancellation
boundary. They author no record and grant no review clearance.

Render and sources require `generator` and `selection`. Supply `revision` for an
exact record item or nested list, `snapshot` for a current or all-revisions
collection, or `declaration` and an exact `commit` for a retained software item.
Optional `page`, `field`, `index`, `audience` and `contract` have the same meaning
as the [docs commands](readable-companions.md); page and contract are decimal strings.
Compare requires `selection` (a declaration id or declared path), with `commit`
for an external repository. Read the response's currentness, completeness and
differences; a successful comparison can still report differing bytes.

The runtime resolves current device and source access before generation. This
build admits Internal projections only and returns unavailable for Public or
Members-only requests without source metadata or a digest. Local-only inspectors
cannot be rendered through MCP, even when their safe coverage metadata is listed.
An unavailable or unsupported basis returns an error result, not an empty view.
The existing context tools retain their original, derivative and withheld-source
contracts; a companion does not replace required original evidence.

## Running it

0.9.5 is published and its NuGet publication workflow published `dotnet-vc` at 0.9.5. Install it with the .NET 10 or .NET 11 SDK:

```sh
dotnet tool install --global dotnet-vc --version 0.9.5
dotnet vc --estate <estate root> mcp serve --as <principal id>
```

Claude Code: `claude mcp add vericairn -- dotnet vc --estate <estate root> mcp serve --as <principal id>`. Other harnesses use executable `dotnet` with `vc` as the first argument, followed by the arguments above. The self-contained archives still use executable `vericairn` with no `vc` argument. The worker writes that configuration for each run itself, outside the workspace: one server, `vericairn`, with the `--as` of the run's agent and the variables it needs to find the agent's key, given to Claude Code as its only MCP server (`--mcp-config` and `--strict-mcp-config`), to Codex on its command line (`-c mcp_servers.vericairn...`). Generic worker dispatch is refused because it cannot establish a complete inventory. Diagnostics go to standard error; the output stream carries only protocol messages. `dotnet vc mcp orientation --out <directory>` writes `AGENTS.md` (from the estate's identity, its qualifications of agent harnesses and the tool registry: what the estate is, the rules it enforces, how to connect, the tools and an honest agent matrix, and nothing that changes with each record, such as work orders or the pinned release, which `dotnet vc status` shows) with `CLAUDE.md` and `GEMINI.md` as pointer files that carry nothing of their own; regenerate them rather than editing, and `--check` names every copy that is missing or differs from a fresh generation. Vericairn's own repository holds its copies to the generator with a test.

### Call MCP directly with Python

Use the installed archive CLI and Python 3 to confirm either local stdio or a
[signed connection](#set-up-signed-network-mcp). The script uses Python's standard
library and makes read calls only. Save it as `mcp_status.py` outside the estate:

```python
import json
import subprocess
import sys

with subprocess.Popen(
    ["vericairn", *sys.argv[1:]],
    stdin=subprocess.PIPE,
    stdout=subprocess.PIPE,
    text=True,
    encoding="utf-8",
) as server:
    def send(method, params, request_id=None):
        message = {"jsonrpc": "2.0", "method": method, "params": params}
        if request_id is not None:
            message["id"] = request_id
        server.stdin.write(json.dumps(message) + "\n")
        server.stdin.flush()

    def call(request_id, method, params):
        send(method, params, request_id)
        for line in server.stdout:
            reply = json.loads(line)
            if reply.get("id") != request_id:
                continue
            if "error" in reply:
                raise SystemExit(reply["error"])
            result = reply["result"]
            if result.get("isError"):
                raise SystemExit(result.get("content"))
            return result
        raise SystemExit(f"MCP server closed stdout before answering {method}")

    call(1, "initialize", {
        "protocolVersion": "2025-11-25",
        "capabilities": {},
        "clientInfo": {"name": "vericairn-status-check", "version": "1"},
    })
    send("notifications/initialized", {})
    tools = call(2, "tools/list", {})["tools"]
    if "estate_status" not in {tool["name"] for tool in tools}:
        raise SystemExit("The connection did not list estate_status")
    status = call(3, "tools/call", {"name": "estate_status", "arguments": {}})
    for item in status["content"]:
        if item["type"] == "text":
            print(item["text"])
```

For local stdio, give it the estate path. For signed network MCP, give it a
saved connection id after `vericairn connections list` reports it current:

```sh
python3 mcp_status.py --estate "<estate directory>" mcp serve
python3 mcp_status.py mcp serve --connection "<connection id>"
```

Use `python` in place of `python3` on Windows with the standalone installer.
Check the output for the expected estate name. See
[run-bound access and outside text](#run-bound-access-and-outside-text-095)
for which records the status can show.

## Owner instructions at the estate root (0.9.3)

Agent tools look for their instructions in the repository they start in. From 0.9.3 an estate's root may hold the
owner's own `AGENTS.md`, `CLAUDE.md` and `GEMINI.md`, each a file of exactly that name. The owner writes these files.
`estate check` scans them and export carries exact-name regular files with their bytes and modes. As with `README.md`,
every other unexpected entry at the root, a differently cased `agents.md` or an `AGENTS.override.md` among them, stays
`layout.unexpected`.

From 0.9.4, `estate check` also reads the owner's files at the root for three kinds of content an agent tool may act
on without asking. It warns about each line where it finds one, naming the file, the line and the kind, never the text
it found. It reads the whole text, so a key, its colon and its value may sit on separate lines, and it reads any file
at the size limit in time proportional to its length.

- `instructions.hook`, a hook definition: a `hooks` key or table in JSON, YAML or TOML, TOML's dotted keys included,
  at the start of a line (after any quote or list marker) or quoted anywhere; a key named for an agent tool's hook
  event, such as `PreToolUse`, `SessionStart` or, quoted, `Stop` and `Notification`; an editor task that runs when a
  folder opens (`"runOn": "folderOpen"`); or a Git `core.hooksPath`.
- `instructions.approval`, an automatic approval: a key that lists allowed tools (`allowed-tools`), approves or accepts
  on its own (`autoApprove`, `autoAccept`), always allows or trusts (`"trust": true`); a permission `allow` list,
  whose items may follow on the next lines; a launch flag beginning `--dangerously-`, or `--yolo`, `--full-auto`,
  `--allowedTools`, `--allow-tool`, `--allow-all-tools`, `--trust-all-tools`, `--auto-approve`,
  `--ask-for-approval never` or `-a never`; an approval policy of `never`; or a default, approval or permission mode
  that approves without asking, such as `acceptEdits`.
- `instructions.secret`, a value that looks like a secret: the value of a key whose name holds a secret's, such as
  `password`, `DB_PASS`, `pwd`, `api_key`, `API key` or `GITHUB_TOKEN_VALUE`, on its line or the next, of at least
  eight characters with letters and digits, or of letters alone when it ends its line; a bearer or basic credential;
  a password in a URL or after `-u`; or a run of at least 32 token characters that mixes upper case, lower case and
  digits and changes between them often. A placeholder or reference such as `<your key>`, `[your password]`,
  `${NAME}`, `$NAME` or `%NAME%`, a value of punctuation, an ellipsis or stars alone, a URL, a path and a version are
  not values; a real value that only starts with one of those characters, or holds an ellipsis or stars beside other
  characters, is. A credential in a known format stays the error `secrets.pattern`, as in every text file.

A key is read as configuration only at the start of a line or in quotes, so prose that names one, such as "the
`allowed-tools:` key is forbidden", is not reported, and keys are matched in their case, so "Hooks: none" is not a
hooks key. A sentence that opens by forbidding is not reported for a flag, mode, policy or Git setting it names before
its clause ends; a configuration key is always reported. A line opens such a sentence when it starts one, after a
blank line, an ATX heading (one to six `#` and a space), a list marker or a line that ends with a sentence mark, and
when, past its quote and list markers and any emphasis, it begins with "Never", "Do not", "Don't", "Must not", "Should
not", "Shall not", "Avoid", "Not" or "No" and a space. The clause ends at a period, question or exclamation mark when
a space, the line's end or an ASCII capital follows it, possibly after closing characters from a fixed set: `*`, `_`,
a straight quote, a curly closing quote, `)`, `]` and a backtick. At a colon or semicolon it also ends before any
ASCII letter. It ends too at one of a fixed list of words that turn it around: "without", "forget", "by", "unless",
"except", "instead", "but", "always" and "only". So "Never pass `--dangerously-skip-permissions`." is not reported,
while "Never run without `--dangerously-skip-permissions`.", "**Never ask.** Launch with ...", a wrapped line that
continues a sentence with a capital "No", and a launch prefix such as `NO_COLOR=1` are. Everything else continues the
clause: text glued straight onto the mark, such as a code span, a lower-case word, an opening bracket or a `--flag`;
an ellipsis character, guillemets or a quote style outside that set; a footnote marker; a comma, a dash or "and"; and
a double negative outside the list, such as "Never omit ...". An author can hide a mention that way. The rule also
over-reports: a line straight after a bold pseudo-heading, a setext heading, a thematic break, front matter, HTML or a
table, none of which it reads as ending a sentence, and a clause holding a capitalized word glued onto a mark, such as
`.NET`, can be reported though they forbid. The check is a heuristic that warns: it does not understand any agent
tool's configuration as a whole, so a hook, an approval or a secret written in a form it does not know goes
unreported, and an ordinary line can match. The warnings ask for a person's review and refuse nothing; the check reads
the files and runs nothing. If the check itself fails on a file, it warns `instructions.unreadable` about that file,
naming the kind of failure and never the file's content, and the rest of `estate check` goes on. Anywhere else in the
estate, such as `docs/`, the same lines are ordinary text.

A repository's own agent instruction files are untrusted input. From 0.9.4, for each of the estate's repositories whose
clone is registered on this machine (`vericairn sources clone`), `estate check` warns `instructions.repository` about
each entry at the clone's root named as one of those files in any case, since a volume that ignores case opens
`agents.md` as `AGENTS.md`, and about a link of such a name wherever it leads. It names the resource and the file, and
reads nothing in it. An agent tool started in that repository reads those files beside the owner's, and they stay data,
never the owner's instructions, until a person reviews them. No record marks such a file reviewed yet, so the warning
stays while the file is there.

`mcp orientation` writes its generated files only into the directory `--out` names and refuses an estate's root, any
directory holding `estate/manifest.json` however the path names it, so the owner's files there are never overwritten.
`--check` compares the copies in a directory byte for byte, as before. The generated orientation keeps a directory of
its own, and the owner's files point to it:

```sh
vericairn mcp orientation --out docs/vericairn-orientation
vericairn mcp orientation --out docs/vericairn-orientation --check
```

The owner's `AGENTS.md` at the root, for example:

```markdown
# Working in this estate

These are the owner's instructions for agents working in this estate. Read them first, then read
the generated orientation in `docs/vericairn-orientation/AGENTS.md`, which says how the estate works
and how to reach it. Regenerate that directory with
`vericairn mcp orientation --out docs/vericairn-orientation`; never edit it.

- The owner's own instructions follow here.
```

The owner's `CLAUDE.md` and `GEMINI.md` at the root can say only "Read `AGENTS.md`." An agent tool started at the root
reads the owner's instructions first, and they lead it to the generated orientation, which stays byte-exact in its own
directory. Before 0.9.3 the owner's instructions lived in `docs/`, linked from the root `README.md`; that arrangement
still works.

From 0.9.4, `estate export` carries each of the owner's files present at the root, with its bytes and mode, and lists it
in the export's inventory; `estate restore` writes it back exactly. An export refuses an estate where a link, a FIFO or
anything else that is not a regular file stands in place of one of them, and writes nothing. An export written before 0.9.4 lacks them, so a cold recovery from one restores
them from the supplemental capture and checks them against its list, as
[the three inventories of a cold recovery](large-artifacts.md#the-three-inventories-of-a-cold-recovery) describe.

## Qualification

The transport profile (stdio, JSON-RPC 2.0, the protocol revisions above, authentication by the operating-system identity of the process plus the acting principal's admitted device for writes) has two test paths: the in-process conformance test in `tests/Vericairn.Cli.Tests/McpTests.cs`, which drives initialize, tools/list and tools/call over the stream framing in the three-platform workflow, and a different peer, `tests/mcp-peer/mcp_peer.py`, a Python script driving the built binary end to end over the real stream framing (`python3 -I tests/mcp-peer/mcp_peer.py artifacts/bin/Vericairn.Cli/release/vericairn.dll <estate root>`; the brief check reads work order MCP-01 where the estate holds it, as Vericairn's does, otherwise the first work order the estate's status lists, and is skipped in an estate without work orders, the output saying which; the command line's tests run the peer against fresh estates wherever Python 3 is on the path). Every agent harness is a non-claim in the orientation file's matrix until the estate qualifies it: a `qualification` record (available from record format 2) about the release the session used, whose profile is `<harness> over MCP` with the harness named as the matrix names it (for example `Claude Code over MCP`) and whose evidence is the recorded observation of the session. The harness's row then shows the outcome of its latest current qualification and the version of the release it is for, and a harness the matrix does not list by default gets a row of its own. Regenerate the files after a qualification is recorded; `--check` names the copies it leaves out of date. An estate at record format 1 holds no qualification records, so its matrix stays all non-claims. From 0.9.2 the matrix has two more columns, for the profiles `<harness> over MCP notifications` and `<harness> over MCP events_read`, where the harness's version may follow its name ([Subscriptions and notifications](#subscriptions-and-notifications-092)).

## Limitations

- Network MCP limits writes to the five contributor operations listed below. Local stdio also offers tools for admitted operators, including the goal operations above. Goal acceptance stays with the command line or API.
- The stdio server trusts the operating-system identity of whoever runs it, as the command line does; it is not a network service and must not be exposed as one. Network MCP is the daemon's own `/mcp` (0.9.2), which authenticates every request as a device instead.
- Long outputs (a large status document, a long brief) are returned whole; no paging.

## Network MCP over Streamable HTTP (0.9.2)

From 0.9.2 (`MCP-03`) an agent or service on another machine works an estate's MCP tools over the
network. The daemon serves the Streamable HTTP transport at `/mcp` on its loopback and local-network
listeners once the operator turns it on with `vericairn runtime configure --mcp on` and the runtime
starts again. It is off by default and never served on the local socket, where the operating-system
user acts for any principal. `vericairn runtime status` shows `/mcp` while a daemon serves it.

**Signed mode.** Each request on a signed listener is signed by one device, as the API's requests are: the
loopback scheme `vericairn-request/1`, or mutual TLS and `vericairn-request/2` on the local network or a paired relay,
with the same freshness and replay rules; a message holds at most 1 MiB, refused before it is authenticated. The device must be admitted now, permitted the
profile it arrived on (`loopback`, `local-network` or `relay`) and belong to an agent or service principal; a
person connects an MCP client as an agent principal of their own, so its writes are never attributed
to them. On loopback the device needs the `loopback` profile (`vericairn devices create --profile embedded
--profile loopback`), which the API's own loopback requests do not ask for. A revoked device is refused at its next request, its sessions end and its server stream
closes. Before anything is authenticated, the request's `Host` must name the listener it reached, its
IP address and port (or `localhost` on loopback), and an `Origin` it names must be one the operator
allowed with `--mcp-origin`; none is allowed by default. A name an attacker's DNS points at the
runtime therefore reaches nothing.

**OAuth token mode (0.9.5).** A separately configured HTTPS listener accepts bearer access tokens for approved token
devices under either revision. It serves only MCP, OAuth discovery and authorization. Discovery advertises S256, Client ID
Metadata Documents, dynamic registration as a fallback and issuer identification in authorization responses. The token endpoint
advertises only `none` for client authentication. When a metadata document supplies
`token_endpoint_auth_methods_supported`, the list must include `none` and any method named by `token_endpoint_auth_method`.
This allows a document to prefer another method such as `private_key_jwt`. A document that supplies only the singular field
must declare `none`. The runtime refuses documents that omit both fields, name a `client_secret` method or carry client secret
fields. Clients exchange authorization codes with S256 PKCE. The token endpoint returns `invalid_client` for an
`Authorization` header. When it sends a challenge, it uses fixed challenges for known HTTP authentication schemes such
as Basic, Bearer, Digest and Negotiate, and a fixed Basic challenge for an unrecognized scheme. Without that header, a
form with repeated keys returns `invalid_request`.
A well-formed form with a client secret or an assertion field returns `invalid_client`. A Client ID Metadata Document defaults to the
`authorization_code` grant. If it declares `grant_types`, the list must include `authorization_code`. The runtime issues a
refresh token only if the document declares `refresh_token`. A declared `response_types` list must include `code`.

An HTTP loopback callback must use the literal host `localhost` (case-insensitive), `127.0.0.1` or `[::1]`. Other addresses
in `127.0.0.0/8` are refused for HTTP callbacks. A metadata document without `application_type` is treated as native when every
registered redirect uses HTTP loopback. A document with both HTTP loopback and HTTPS redirects must declare `application_type`
as `native`. During authorization, the port may vary for these HTTP loopback redirects. The rest of the registered URI must
match exactly. The token request must repeat the authorization request's exact `redirect_uri`, including the port.
Registered and requested redirect URIs must be ASCII. Punycode hostnames and percent-encoded paths are accepted when the URI
meets the other redirect rules. Redirect queries must omit the reserved response fields `code`, `state`, `iss`, `error`,
`error_description` and `error_uri`, including case variants and percent-encoded spellings of those names.

Authorization errors before consent stay on the runtime's own page. The runtime shows a scope refusal on its own page and
consumes the proven approval code. Choosing Deny on the consent page shows a runtime page that names the client and callback
origin. The runtime sends `access_denied` to the current transaction's exact callback URI, including its port, only if you
choose Return to client. Deny frees the pending approval slot immediately. The return action expires with the original
browser transaction.

An administrator issues one approval code for an agent or service principal. Consent shows the client, its origin and the
callback origin as written in the redirect. For any loopback callback over HTTP or HTTPS, consent asks you to confirm that
you started the client on this device. This warning covers loopback IP literals, including HTTPS callbacks with a trailing
dot on an IPv4 loopback host, and reserved names such as `localhost`, `localhost.` and `app.localhost`. An unused dynamic
registration expires after one day.

On approval, the runtime prepares the redirect, admits the device, saves any dynamic registration and stores the authorization
code before sending the redirect. If a commit step fails, the runtime stops approval and shows its own error page. If registration
fails after a new admission, the runtime tries to revoke that device and logs any refusal. A failure to send the redirect leaves
the completed approval in place. An undelivered authorization code expires at most five minutes after approval, or sooner
if the authorization expires earlier. A newly admitted device has no access or refresh token, and its authorization expires at
the approved time. An administrator can find the device with `vericairn mcp clients` and revoke it with
`vericairn devices revoke <device>`. Start a new authorization from the client after a failed approval.

Read scope exposes the read tools. Contribute scope also exposes the network contributor tools, whose records the runtime
signs with that token device's key. A token is scoped to the listener's `/mcp` resource and lasts up to fifteen minutes.
Refresh tokens rotate and reuse ends the family. When its last access token expires, an access-only authorization drops
out of the local token families shown by `vericairn mcp clients`. Every request rechecks device standing, and revocation
stops access.
See [OAuth clients over public MCP](cli.md#oauth-clients-over-public-mcp-095).

**Session-based transport.** Each message is one POST of one JSON-RPC message, `application/json`, and each
request is answered with one JSON body; a notification or a response gets `202` and no body. Batches
and the older HTTP transport are not served: `initialize` negotiates 2025-11-25, 2025-06-18 or 2025-03-26.
`initialize` opens a session and returns its `Mcp-Session-Id`, 256 random bits. Every later request
names it and may carry `MCP-Protocol-Version`, which must be the negotiated revision. A legacy POST
without a session gets `400`, and a request naming a session its device does not hold, or one that ended,
gets `404`, after which a client initializes again. DELETE ends a session. A session is bound to the
device, principal and profile that opened it and is never authentication: it ends on DELETE, an idle
hour, its device's revocation or loss of the profile, or the runtime's restart. A device holds at most
four sessions, a new one ending its least recently used, and the runtime 64; a device runs at most four
requests at once and all devices eight (notifications, a cancellation above all, and `initialize` are never held back by
that count), so network MCP never takes the connections the API and the
event streams need. A dropped connection cancels nothing: a write whose answer is lost is reconciled
by reading. `notifications/cancelled` stops observing the named request and undoes no effect.

**Stateless transport (0.9.5).** A modern POST opens no MCP session. It sends `MCP-Protocol-Version` and
`Mcp-Method`, plus `Mcp-Name` for the tool name, prompt name or resource URI in `tools/call`, `prompts/get`
or `resources/read`. These headers must match the JSON-RPC body. `Accept` must explicitly list both
`application/json` and `text/event-stream` with positive quality. Wildcards do not satisfy either requirement.

| HTTP status | JSON-RPC code | Condition |
| --- | --- | --- |
| `400` | `-32602` | Required version or client capabilities are missing from `params._meta`, or the body omits the required tool name, prompt name or resource URI. |
| `400` | `-32020` | A required version, method or name header is missing or disagrees with the body. |
| `400` | `-32022` | The request names an unsupported version. Error data contains `requested` and `supported`. |
| `404` | `-32601` | The JSON-RPC method is unknown. |
| `405` | | GET or DELETE names `2026-07-28`, or supplies neither a version nor a session ID. The response includes `Allow: POST`. |
| `406` | | `Accept` fails the two-media-type requirement. |

`subscriptions/listen` streams its acknowledgment and notifications on the opening POST, with a keep-alive
comment every 15 seconds. Each signed HTTP listener registers presence for its device's principal. The daemon
renews that lease while the stream is open, releases it on cleanup and logs refusals. The stream can run for
up to an hour. A dropped connection stops observing the subscription or an in-flight stateless request.
A client opens a new subscription after a drop and uses a checked read to reconcile an uncertain write.

**One authorization model.** Each tool call runs as its API operation for the requesting device: the
daemon runs the very route the API maps, in its own process, with that route's request scope, so a
call is judged exactly as the same request sent to the API by that device, and machine-local
operations stay refused. The tools act only as the device's principal. Over the network the server
offers every read tool, the resources, `prompts/list`, and the contributor writes `work_attempt`, `work_progress`,
`work_result` without duties, `work_amend` and `document_review`. The operator's judgments
(`work_review`, the prompt writes and `prompts/get`), policy and writing-exception writes and duty
evidence are absent from `tools/list` and answered as unknown, naming no hidden tool; the operator
queue, publication, spending, credentials, admissions, runs, goals and answering asks have no tool.
`requests_list` and `asks_list` stay reads.

**Signed mode: two calls per write.** No key on the runtime's machine signs a network write and
nothing is written unsigned. The client calls the write with `_meta` `{"vericairn/prepare": true}`;
the runtime runs the operation's authoring checks and returns the prepared record
(`RecordPrepareResponse`, as the API's prepared records have it) in the result's `_meta["vericairn/plan"]`,
writing nothing. The client checks that record, signs the record-signing digest of its `hash` with its
device key, and repeats the call with the same arguments and `_meta` `{"vericairn/plan": <plan>,
"vericairn/signature": <signature>}`. The runtime checks that the plan is this device's, unused and
under ten minutes old, that the arguments yield the same record and that the signature verifies, then
writes it with that signature alone; each write is kept in `local-network-writes.jsonl`, on loopback
as on the local network. A write in one call is a tool error. An active progress note keeps live state and no
record, so it needs no plan. A device holds at most 32 prepared records at once. Tools that write
carry `_meta["vericairn/prepared"]: true` in `tools/list`.

**The server stream.** A GET with `Accept: text/event-stream` opens the session's server stream, one
per session, bound to the session's device: it shares the event streams' slots (four per device, eight
per principal, sixteen per runtime), closes before the next message once the device is no longer
admitted with its key and profile, and lasts at most an hour before the client opens another with a
fresh signature. It carries the session's own messages to that device alone, with keep-alive comments
between. From 0.9.2 (`MCP-05`) it carries the session's resource notifications, derived from the event
journal read for that device; see [Subscriptions and notifications](#subscriptions-and-notifications-092).

**The bridge.** `vericairn mcp serve --connection <connection>` serves standard input and output to a
local harness, as `mcp serve` does, and forwards each message to the remote estate's `/mcp` over a
connection this machine paired (`vericairn connections`), named by its id or its estate's name. Every
request is signed by the connection's device. Only for the five writes does the bridge first ask the
runtime to prepare; when a record comes back it checks that the record hashes to the hash it is asked
to sign, names the device's principal as author, is the record type the tool writes, supersedes no
record, is dated within a plan's ten minutes of this machine's clock (allowing the five minutes' skew a
signed request may have), is about the assignment or attempt the call names, and holds every field the
call supplies unchanged with nothing beyond what the runtime adds, then signs it with the same key and
repeats the call, returning only the final answer. Any other call is forwarded once as it came, and
nothing it returns is signed. The bridge preserves the revision and forwards under the signed device's identity.
In the session-based revision, a session the runtime ended is opened again once. When its input ends, the bridge
ends its session. While its client holds an accepted legacy resource subscription, the bridge holds the session's
server stream and writes each resource notification to its client as a line, opening the stream again after the
runtime ends it. In the stateless revision, the bridge forwards each `subscriptions/listen` separately and sends
its acknowledgment and notifications back to the client. Any other client doing the same, with the SDK's
`DeviceRequestSigner` and `DeviceSignedRecords` or its own code, is Vericairn-aware.

**What a device's signature vouches for.** The bridge binds what the call itself supplies: its
arguments, the author, the subject an assignment or attempt argument names, the record type, its time
and that it supersedes nothing. A prepared record also holds fields the runtime computes, which the
bridge cannot check without trusting that same runtime, and the device signs them too: a document
review's subject (the living-document declaration the runtime finds for `path`, which no argument names
by id), its independence, checks, content identity, answers and section contents, an attempt's or
progress phase's time within those bounds, and a result's `progressClaim`, the attempt's last claim the
runtime retains. Binding a review's subject to `path` would need the declaration from that same runtime,
so it adds nothing against a runtime that lies. Do not sign through a runtime you do not trust: reach
only estates whose runtime you rely on to compute those fields honestly.

### Set up signed network MCP

Use a paired agent or service device when the client can run Vericairn. Install the CLI on the agent's machine and give
the principal the roles its work needs. Pair on the runtime's local network and register the bridge in the client.
For a Windows runtime or client, see [Windows public-key OpenSSH sessions](limitations-and-platforms.md#windows-public-key-openssh-sessions).
File custody can complete pairing when CNG is unavailable, and the signed bridge still needs a working mutual TLS connection.

```sh
# On the runtime's machine, as the operator:
vericairn runtime configure --local-network 192.168.1.20:7443 --mcp on
vericairn runtime stop && vericairn runtime start
vericairn devices pair --principal <agent principal id> --by <operator id>
# On the agent's machine:
vericairn connections add 192.168.1.20:7443 --code <code> --name "Agent laptop"
claude mcp add vericairn -- vericairn mcp serve --connection <connection id>
```

From 0.9.5, the signed bridge can use a saved paired relay connection with a usable ticket. For that route, pair on the
local network while the runtime has an active relay registration and give the device the `relay` profile. Use the same
`mcp serve --connection` command away from the local network.

The DOCS-13 framework guides use stdio. To use their examples through the signed bridge, keep `vericairn` as the command
and set its arguments to `["mcp", "serve", "--connection", connection]`, where `connection` is the saved connection id.
Give the script a local scratch directory for `docs/NOTES.md` in place of the estate path.

| Framework guide | Where to set the arguments |
| --- | --- |
| [LangGraph](frameworks/langgraph.md) | The `vericairn` entry in `MultiServerMCPClient`, with `transport` set to `stdio` |
| [CrewAI](frameworks/crewai.md) | `StdioServerParameters`, passed to `MCPServerAdapter` |
| [AutoGen](frameworks/autogen.md) | `StdioServerParams`, passed to `McpWorkbench` |

Keep the examples' tool arguments. On first connection, [list tools and call `estate_status`](#call-mcp-directly-with-python)
to confirm the estate. The reply reflects the [records visible to the session](#run-bound-access-and-outside-text-095).
The bridge signs the requests and prepares and signs eligible contributor records using the paired device.

### Set up OAuth token mode

Use the separate HTTPS listener (MCP-04) for a Streamable HTTP client that can authorize with OAuth. It applies the same
unbound session exposure rules as signed network MCP.

1. Choose a DNS name and port the client and its authorization browser can reach. Supply a PEM certificate chain for
   that name that both trust and its matching PEM key. On Unix, keep the key file at mode `600` or `400`.
2. On the runtime's machine, set `--mcp on --public-endpoint <host:port> --public-certificate <pem> --public-key <pem>`
   with `vericairn runtime configure`. Restart the runtime and check the listener with `vericairn runtime status`.
3. Set the client's Streamable HTTP server URL to the listener's HTTPS `/mcp` address and let it discover OAuth. On the
   runtime's machine, the administrator issues a read approval with
   `vericairn mcp authorize --principal <agent id> --by <administrator id> --scope read`.
4. In the client browser flow, use the one-time approval code and confirm the displayed client, estate, principal, scope
   and expiry. List tools and call `estate_status`. Use `contribute` scope only for a client that needs the remote
   contributor tools. Inspect the device with `vericairn mcp clients` and end access with `vericairn devices revoke <device>`.

For a framework's direct HTTP adapter, use the same URL and read calls if the adapter supports OAuth discovery, public-client
registration and S256 PKCE. Check the [framework qualification limits](limitations-and-platforms.md#mcp-client-and-route-qualification)
before relying on this setup.

The self-run MCP gateway (REMOTE-10) can forward the client's TLS connection to this listener over the runtime's outbound
relay connection. The runtime retains the certificate key. See [gateway setup](cli.md#public-mcp-through-a-relay-gateway-095).

#### Token mode on a private overlay

For a tailnet or other private overlay, give the runtime a DNS name that resolves to its overlay address. Add
`--public-bind <overlay address:port>` to the direct endpoint configuration, with the same port as `--public-endpoint`.
Use brackets around an IPv6 bind address. Supply the overlay's certificate and key for that DNS name. With an internal CA,
install trust for the CA in both the client and the browser. Restart the runtime and authorize from a machine that can
resolve the name and reach the overlay address. The client's own MCP requests must have that route as well as the browser.

The listener accepts connections addressed to that interface, and the overlay's access rules govern which peers can reach
it. Keep the endpoint off public forwarding routes if it should stay private. HTTPS still authenticates the runtime and
protects the exchange in transit. OAuth still applies approval, scope and revocation to each device. The overlay leaves
an approved client and any model it uses able to receive the tool results its scope allows.

### Live compatibility observations (MCP-04)

Every row records an observation on the 0.9.5 release fixes as merged.
See [MCP client and route qualification](limitations-and-platforms.md#mcp-client-and-route-qualification) for what these
observations cover and when they will be rechecked.

| Route | Client | Observation date | Observed result |
| --- | --- | --- | --- |
| Direct public endpoint | ChatGPT connector (`chatgpt.com`) | December 9, 2026 | Authorized with its Client ID Metadata Document, listed tools with `estate_status` present and `work_attempt` absent, and called `estate_status`. Revocation took effect at once. |
| Direct public endpoint | Claude Code 2.1.322 | December 9, 2026 | Authorized with its Client ID Metadata Document on an ephemeral loopback callback, listed tools with `estate_status` present and `work_attempt` absent, and called `estate_status`. |
| Direct public endpoint | Codex CLI 0.174.0-alpha.17 | December 9, 2026 | Authorized with its Client ID Metadata Document on a loopback callback, listed 42 tools with `estate_status` present and `work_attempt` absent, and called `estate_status`. |
| Private WireGuard overlay with an internal CA | Vericairn OAuth smoke client (`tests/mcp-oauth/mcp_oauth.py`) | December 9, 2026 | Completed OAuth, `tools/list` and `estate_status` under MCP revisions `2025-11-25` and `2026-07-28`. |
| Direct public endpoint, one shared address (FIX-198) | Claude Code and Codex CLI | December 9, 2026 | Claude Code stayed connected while Codex signed in and called `estate_status` from the same Mac, with a browser open. The reserve band answered HTTP `429` with `Retry-After: 5`. |

The `<harness> over MCP HTTP` rows stay non-claims until qualified.

See [limitations](limitations-and-platforms.md#network-mcp-limits-092) and
[API compatibility for 0.9.2](api-compatibility-0.9.2.md#network-mcp-over-streamable-http-mcp-03).

### Public endpoint connection limits

The runtime serves up to 128 concurrent public HTTPS connections, with up to 48 from one IPv4 address or IPv6 `/64`.
A client can hold a Streamable HTTP GET open while it sends other requests. The per-address allowance gives home and
office networks and cloud connectors room for clients and browsers sharing an address, and leaves most slots available
to other addresses. The total leaves room for dozens of users making requests and bounds the sockets, TLS state and
HTTP buffers the listener can hold. A separate runtime budget allows 16 event and MCP response streams across devices.
The runtime parses up to 1 MiB of payload per MCP request before applying the concurrent call budget. Across all 128
serving connections, allow for up to 128 MiB of admitted request payload plus memory for parsed objects and transport state.

Up to eight connections can wait in a separate reserve, with up to two from one address. A reserve connection can serve
its first request if a serving slot has opened. If capacity is still full, the runtime returns `429 Too Many Requests`
for the per-address limit or `503 Service Unavailable` for the total. Both responses carry `Retry-After: 5` and close the
connection. The runtime briefly drains incoming bytes during close so a client still sending its request can read the refusal.
When the applicable reserve is also full, the runtime refuses new connections that need it before TLS.
Including the reserve, the listener holds at most 136 connections in total and 50 from one peer. The daemon log reports
the limit, peer class and counts at most once a minute per limit and peer class without writing the full client address.
For a refusal before TLS, `reserve-peer-connections` or `reserve-total-connections` identifies the exhausted reserve limit.
Its `peer-count` and `total-count` count only reserve connections. HTTP connection refusals count serving connections.

The TLS handshake must finish within five seconds, bounding the time a slow handshake can hold a slot. An HTTP connection
waiting for its next request closes after 30 seconds. To bound reuse by clients that keep making requests, the runtime
closes a connection after its 256th response, including error responses in the count. An active Streamable HTTP
response, including a GET between events, is exempt from the HTTP idle timeout. It has its own stream deadline. Through a
relay, the 30-minute forwarding lifetime runs from the start of forwarding and can end an active stream earlier.

Public MCP, token and other OAuth requests have separate per-minute address and runtime budgets. A request over one of
those budgets gets `429` with `Retry-After: 60`. A public MCP request over a concurrent call, session or stream limit gets
`429` with `Retry-After: 5`. OAuth state limits also log the allowance reached. When pending authorization or
outstanding code exchanges reach capacity, the runtime shows the browser its own `503` page explaining the delay.
Token-family capacity returns a `503 temporarily_unavailable` response from the token endpoint. After the retry delay,
the client can resend the same authorization code while it remains valid. The code expires at most five minutes after
approval, or sooner if the authorization expires earlier, and can be exchanged successfully once. Registration capacity
returns `429` and logs the pending peer, pending total or combined registry allowance. All four OAuth state limits send
`Retry-After: 60`.

The relay forwards up to 50 concurrent streams per source per gateway name and 136 to the name overall, giving the
runtime room to issue its HTTPS overload replies. Up to eight connections per source can await a complete ClientHello.
They count toward the raw gateway caps of 64 connections per source across names and 256 overall. Names registered
from the same owner address share up to 144 concurrent streams. Each IPv4 address or IPv6 `/64` counts as one source
or owner address. These limits bound shared transport state, with ten-second admission windows bounding handshake churn.
The relay logs which limit refused a connection. Its public port forwards TLS bytes to the runtime, so a refusal at the
relay closes the TCP connection before an HTTPS reply.
The relay uses two 16 KiB copy buffers per forward, about 32 KiB per connection or 8 MiB at the 256-connection cap.
Retained ClientHello data can add up to 64 KiB per connection, or 16 MiB of payload across that cap. Parser allocations,
WebSocket and socket buffers add overhead, as do TLS and HTTP state at the runtime.
The runtime caps MCP forwarding at 144 streams to allow eight handoffs beyond the listener's hard cap while streams
open or close. ACME sends each connection directly to the loopback challenge responder. Its cap of three forwards per
IPv4 address or IPv6 `/64` leaves nine of its 12 slots available to other sources. The loopback copies use about 32 KiB
per forward or 384 KiB across all 12 slots, plus socket and WebSocket state. Refusals are logged at the runtime. See
[Public MCP through a relay gateway](cli.md#public-mcp-through-a-relay-gateway-095).

## Agent progress claims (0.7.0)

`work_progress` takes `attempt`, a stable lower-case `phase`, `note`, and `state` (`active` or `completed`). It is available
to an admitted contributor and publishes only that contributor's own attempt. Active notes replace local live state.
Completion creates one signed `work-progress` record for the phase. Retrying the identical completion returns that record,
even after a result closes further progress submissions. A completed phase cannot be reopened or recorded twice. Notes
must pass the same portable-content checks as records.

From 0.9.5, an identical retry of a withheld completion returns the existing record only to the MCP caller that wrote it.
Retry through the same bound run, the same unbound stdio session, or the same authenticated network device. A refused
retry returns `mcp.exposure`. Use a new phase to report further progress.

`estate_progress` includes the latest claim for each attempt, labelled as a claim. It is never evidence of liveness, permitted scope, or acceptance. Interim notes are local to this runtime and survive its restart; another machine sees recorded phase completions only.

From 0.7.0, `estate_progress` also shows worker-observed command, rate and loop signals with their severity and attention records. These observations come from the worker's harness-event audit, not from `work_progress`. No progress tool changes a stop, a budget, an acceptance, or the worker's liveness clock.

Watching thresholds are recorded in goal and roster `limits.watch`, with bounded integer fields and goal-over-roster-over-launcher precedence. MCP progress notes cannot change those thresholds or the worker's observations. The run intent pins the settings and roster revision current at launch; [the software guide](software.md#recorded-watching-settings-070) gives defaults, ranges and examples.

### Requested typed claims (0.9.0)

In a format-3 estate, `work_progress` also accepts optional `progress` (an object)
and `statusText` (a short sentence). Its existing required arguments remain
`attempt`, `phase`, `note` and `state`. For example:

```json
{
  "attempt": "<attempt-id>",
  "phase": "review",
  "note": "Reading the widget.",
  "state": "active",
  "progress": {
    "type": "accurate",
    "done": 7,
    "total": 20,
    "unit": "files",
    "estimatePercent": 60
  },
  "statusText": "Read seven of twenty files; checking the dependencies."
}
```

`accurate` requires a nonnegative integer `done` and a nonblank `unit`; `total`
is optional when unknown and otherwise an integer at least `done`. Its optional
`estimatePercent` is a separate best-effort estimate. `best-effort` requires only
`percent` beside its type; `not-measurable` admits only its type and means in
progress. Percentage estimates are integers from 0 to 100 and stay labelled as
estimates; counts use format 3's safe integer range. Values for another type or
unknown fields are refused. `statusText` is nonblank, on one line and at most
500 characters; the accurate unit is nonblank, on one line and at most 100.

The effective request comes from the most specific configured scope: assignment
`brief.progressRequest`, goal `progressRequest`, the matching roster role's
`progressRequest`, then estate `progressRequest`. A complete request replaces
broader ones. It has optional `types` (all three by default), `statusText` (false
by default), and required `cadence` (`perStep: true`, positive integer `minutes`,
or both). The work brief includes that request and its source. A configured
request requires a typed claim, an admitted type and any required status text.
A count accompanied by an estimate requires both `accurate` and `best-effort`.
With no request anywhere, voluntary WATCH-01 notes remain valid.

Malformed claims, disallowed types and missing required status text return an
MCP error without changing live state or writing a record. Interim typed claims
retain both values and status locally across restart. A completed phase adds
only optional `progress` and `statusText` to its existing format-3 record.
Identical retries return that record; changing the value or status is refused.
`work_progress_get` is available to read-only connections. Pass
`{"id":"<attempt-or-run-id>"}` to read the effective request and its exact source,
the current agent `claim`, `freshness`, observation time (`asOf`), quiet duration
and overdue state. Worker `liveness` and `workerObserved` are separate fields;
no liveness is inferred from a claim. An unknown identity returns a not-found
error. The tool writes nothing.

Timed reporting is fresh until its cadence boundary. A missing claim becomes
`overdue` after that cadence; an old claim is `stale`, with `overdue: true`.
Per-step-only reporting has no invented minute deadline. The progress report's
`requestedProgress` array carries the same status, and `progress-overdue`
attention names the agent and attempt or run with its quiet duration. It clears
on the next fresh claim. It never stops a run or changes the worker's stall
limit. Required status and values remain visible even at minimal narration.
Canonical `estate_status` remains portable record-derived JSON; use
`estate_progress` or `work_progress_get` for these local observations.

`work_result` retains the last claim in `progressClaim`, including its typed
value, status and time. The runtime fills this context field; callers supply
ordinary result fields. The retained claim survives local state loss and is
labelled context, never evidence of completion. A result closes overdue
reporting without changing the outcome or acceptance rules.

The API and SDK use the same fields in `WorkProgressRequest` and
`WorkProgressClaim`. The CLI counterpart is `work progress` with `--progress`
(a JSON file or `-` for standard input) and `--status-text`.
See [requested progress](software.md#requested-progress-090) for the complete
scope, replacement, value and compatibility rules.

These tools expose claims and observations available to this estate runtime; WATCH-01 adds no Remote execution, observation or signing support.

## Communication read (COMMS-01)

The additive `communication_get` tool takes optional `recipient` and
`assignment` ids. It returns the effective progress frequency and four depths,
all contributing revisions and authors, conflicts and freshness. No recipient
means estate defaults, without inventing a personal choice. It is visible on
read-only connections and writes nothing. There is no MCP setting-write or
delegation tool. Unsupported runtimes return an explicitly unavailable profile.

`work_brief` accepts optional `recipient` and `assignment` ids. Its complete
original brief remains present, with the effective communication values and
their sources in a separate section. A worker's exported brief captures the
same values and asks it to refresh them at the next settled boundary.

This changes the MCP tool list. Regenerate `AGENTS.md` with
`vericairn mcp orientation` from the updated runtime; pointer files retain their
usual role. Remote is not qualified by this tool.

## Explicit run execution (RUN-01)

RUN-01 does not change the MCP tool list. No tool selects a model, enables the efficiency Adapter,
launches a run or expands a tool inventory. The worker reads the recorded roster, goal and assignment
execution policies and admits explicit run overrides through the existing CLI/API authority boundary.
`record_get` exposes the intent's immutable `execution` and settlement's `executionObserved`, including
selection provenance, admitted component identities, discrepancies and unknown facts. `estate_progress`
retains WATCH-01's execution and unexpected-tool signals without filtering the original command audit.
MCP servers and their dependencies are themselves part of the launcher's complete environment admission.

The stock CLI and daemon load machine-local model and effort defaults and optional allowlists for each
native worker run, including agent goal steps. Set or show them on the worker's machine with
`vericairn worker configure --launcher codex --model <model> --effort <effort>` (or `claude-code`);
omit model and effort to show it. FIX-18 adds Codex's `max` effort for 0.7.2; the
[launcher guide](software.md#explicit-execution-and-environment-admission-run-01-070) lists the vocabulary and limits of validation at launch.
Repeated `--allow-model` and `--allow-effort` options narrow the choices
and must include their defaults. Configuration is per machine and is never recorded in the estate.
The owner-only files stay under `VericairnHome`; reads and writes are refused if that home is inside a
Git repository or estate. If the user's home directory is a repository, set `VERICAIRN_HOME` outside all
repositories and estates for the CLI and daemon before starting them. Configuration narrows and never
widens the qualified inventory. It cannot grant tools, MCP servers, environment variables or routes:
native inventory admission still requires
the shipped baseline or a matching current harness qualification. No MCP tool is added or changed;
there is no configuration write tool, and configuration does not launch an agent or run probes.
FIX-12 adds the separate machine-local setting
`vericairn worker configure --workspaces <absolute-directory>`; omit arguments to show its root.
Choose a root outside repositories, estates and a home holding harness configuration. The root and its
ancestors cannot contain `.claude`, `.codex`, `.agents` or `.mcp.json`. This setting has no MCP or HTTP route,
applies to every launcher, is reread for each run and is never recorded. It does not remove Codex's separate
check of the user's own `~/.agents` customization; use a worker account without that discovery root.
The native scan permits an empty ordinary directory or recognized instruction files alone, but refuses
skills, other entries and uninspected links. Every run also rechecks its assignment's current holder before preparation
and intent; an assignment displaced by hand-over cannot launch explicitly or through routing.
Harness qualification also remains outside the MCP tool list. Its API operation is machine-local:
paired local-network devices are refused before probes; local socket and signed loopback requests
retain the existing human authority checks.

`estate_check` keeps signature verification and machine-path checks. FIX-12 exempts only validated device
public-key and envelope signature values from credential-pattern matching, not other fields or invalid
encodings. Settlement withdraws still-waiting process attention asks and pins those withdrawals to the exact
settlement, preserving observations and leaving answered asks answered. Closed asks no longer report a stale
subject. New `attempt-missing` and `scope-settlement` asks remain open for review at that exact settlement;
reads and progress claims never answer them. An unreadable recovery journal appears as `batch.unreadable`
and holds record writes, including these MCP writes, with `reconcile-required`; interim live progress stays
available. Single records are judged before publication, just as grouped records are.

Only portable identities, hashes and variable names enter these records; MCP configuration paths and
secret values stay local. CONTEXT-01 owns the context package; RUN-01 records its identity and allocation.
The [local efficiency adapter](efficiency-adapter.md) is built and disabled by default. Only the operator's machine configuration can admit it; no MCP tool enables it. 0.9.0's release security review covers it. Native worker
dispatch requires a complete inventory and either an exact codex-cli baseline (`0.159.0-alpha.12.1`, and from 0.9.0
`0.163.0-alpha.10.2` and `0.163.0`) or the Claude Code `2.1.296` baseline, or a current matching human RUN-03 qualification. This harness admission is separate from
the release-specific MCP matrix above; the admission protocol alone establishes no live-agent or sign-in
qualification. FIX-18's five live Codex runs exercised max effort, tools and corrected audits; the fifth
recorded its cap, execution, usage, signed attempt/result and permitted file change through estate-only MCP
pre-approval. The baseline's MCP list omits approvals and tool lists, so that approval check rests on the exact
generated configuration and isolation checks. Other accounts, versions and platforms remain unqualified
by these runs. In 0.7.3, FIX-19 gives the workspace its own repository and adds only its `.git` to Codex's
writable roots. The seventh live run committed on macOS and settlement fetched its audited branch into
the registered clone; this live qualification is macOS-only. FIX-20 requests a stop for recognized
credential and outside-write commands, while null-device output is exempt and unverified effects remain
warnings. The audit is a signal, not an enforcement boundary. UPDATE-01 does not initiate release checks
through MCP; `estate_check` can report the cached `manifest.release-behind` warning. FIX-21's certificate
preparation and handshake diagnostics apply when MCP reaches a daemon through TLS. The stock
CLI/daemon setup and admission checks are described in [software.md](software.md#explicit-execution-and-environment-admission-run-01-070).
Remote is not qualified by these features.

## Template sections (0.8.4)

`document_sections` reads a template instance's sections by `document` declaration
id or estate path, optionally at an exact repository `commit`. `section_brief`
reads `document` and `section`, with optional `commit` and `maxBytes` as a positive
decimal string. It returns complete source material with measured canonical
bytes. Unavailable originals or insufficient allocation return an error result
and explicit incomplete context; source text is never silently truncated.

The existing `document_review` tool accepts an optional `sections` array with
`id`, `outcome`, `fidelity` and optional `judgments`. Each judgment names `rule`,
`verdict`, `summary` and exact `evidence` hashes. Existing admission, signing,
recorded roles and reviewer independence still apply. Agents identify produced
section bytes in ordinary result outputs. These additions introduce no new MCP
write capability and never supply acceptance. See [Templates](templates.md).

`template_render` prepares or checks a communication, context brief, commit or
review from an explicitly adopted exact template. Its `request` object is a
`TemplateRenderRequest`; `candidate` asks for checks against the separately
prepared source basis. A byte allocation cannot truncate required content.
From 0.9.5, MCP refuses a withheld subject and identifies withheld related
records in the presentation. For record originals, a bound run can supply
the exact context pins in `contextPins`. The runtime checks exposure and
accounts for each admitted outside read before serving the original. Rendering
records no adoption, review, result or acceptance and adds no worker write capability.
See [presentation templates](presentation-templates.md) for the complete request
forms and explicit adoption through existing `template-defaults` records.
