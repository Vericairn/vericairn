# CODE-92: Reuse record content findings in estate views

## docs/operator-guide.md

### In "12. Reading the estate", after the paragraph beginning "`vericairn progress` is the report"

> From 0.9.6 (CODE-92), status, progress and attention can reuse findings from an unchanged record's text.
> Run `vericairn estate check` to scan the records and repository afresh. Object verification, record writes and checked
> pushes run their full checks. Paired status reuses findings scanned by the serving runtime for the current record bytes.
> The MCP status and progress tools can populate the machine-local cache on a successful read.

## docs/limitations-and-platforms.md

### In "Reads on a large estate (0.9.4)", after the paragraph beginning "A read that stops at its request limit"

> From 0.9.6 (CODE-92), advisory status, progress and attention can reuse record content findings. A writable session
> looks up each needed entry in its live store by the SHA-256 of the exact bytes and the scanner version. A read-only
> session can replay findings from a disposable snapshot of an existing live store. A missing or unreadable entry triggers a fresh scan.
> Key and prose findings use source coordinates in the cache. A view reconstructs their diagnostics from the matching record bytes.
> There is no general retention policy for historical findings or cache upgrade restore points.
> Interrupted and refused reads discard pending findings. Embedded status and progress publish after command presentation,
> and daemon reads publish after sending their response. A composed attention presentation can publish findings from a completed
> progress read before a later lookup fails.
> An edited cache can make advisory views report incorrect content findings on that machine. Paired status, standalone attention
> expiry and journal-backed attention reads reuse only findings the serving runtime scanned from the same bytes. Embedded human
> status displays saved acknowledgments for exact notice revisions and clears them when it observes the notice gone or changed.
> It confirms replayed findings that could clear an acknowledgment from the affected record bytes in its existing walk.
> An edited cache that reproduces the acknowledged revision can delay expiry until a trusted read observes the change.
> Explicit acknowledgments and independent journal passes run fresh repository checks. `estate check`,
> `objects verify`, record writes and checked pushes run their full checks. Each repository pass reads the working tree
> and hashes objects, so a cold file cache still affects its time.

## docs/api-v1.md

### In "One owner", after the paragraph beginning "where `<key>` is `local`"

> From 0.9.6 (CODE-92), status, progress and attention can reuse record content findings for the same file bytes and scanner
> version. Device-scoped status outside MCP, standalone attention expiry and journal-backed attention reads reuse only record
> findings scanned by the serving runtime. Embedded human status confirms replayed results that could clear an acknowledgment
> from the affected record bytes. Explicit acknowledgments run fresh repository checks.
> `GET /v1/check` scans record content afresh. Repository-check passes hash objects each time.

## docs/api-compatibility-0.9.6.md

### Under the 0.9.6 changes

> **Record content findings in estate views (CODE-92).** Advisory status, progress and attention can reuse content findings
> for the same record bytes and scanner version. Paired status and journal-backed attention use record findings scanned by the
> serving runtime. Embedded human status confirms results that could clear an acknowledgment from the affected record bytes.
> Estate check,
> object verification, record writes and checked pushes run their full checks.
