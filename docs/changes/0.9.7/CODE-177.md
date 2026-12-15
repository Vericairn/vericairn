# CODE-177: Render standalone held pushes before operator approval

## docs/operator-guide.md

### At the end of "28. Operator records and checked changes"

> From 0.9.7 (CODE-177), a standalone checked push held for exposure asks the addressed operator to review the exact outgoing commits,
> their contents, the declared and effective destination, the destination branch, and the observed topic and target tips. Open the request on the runtime's Mac
> with `vericairn --embedded operator done <request-id> --by <operator-id>`. The command shows the exact rendering and asks before
> signing. Closing the request with verified presence records approval. Continue explicitly with
> `vericairn changes observe --operation <operation-id> --by <operator-id> --resume`.
>
> Before dispatch the runtime prepares the push again. If the effective destination, range, payload or exposure changes and the
> runtime can prepare it, the replacement stop needs its own rendered approval. A moved local head or an unusable topic can refuse
> preparation directly. Cancel the original intent before requesting a fresh checked push at a usable head. If the adapter detects a
> change at its last preparation, the attempt settles before dispatch. A replacement is available when the exact new material can
> be prepared and rendered. If it cannot be rendered, cancel the held intent before preparing a fresh push. A transport refusal
> after handoff follows the recorded operation's reconciliation route.
>
> Missing, damaged or incomplete review material keeps the push held. The held item explains why review is unavailable and offers
> cancellation before a fresh checked push. A separate repository range review cannot approve a standalone push. Workbench can open
> the exact material with the addressed operator's admitted request-signing device when the rendering fits the local preview.
> Remote shows the hold and routes available reviews to the runtime's Mac.

## docs/limitations-and-platforms.md

### After "Machine-local worker configuration and qualification"

> From 0.9.7 (CODE-177), the Software Domain Pack's held push review uses the runtime's protected local custody for its rendered payload.
> Reviewing and signing a standalone held push requires verified presence on the runtime's Mac. Oversized, unreadable or
> missing material holds the push until its exact contents can be reviewed. Local Git transport verifies and holds the reviewed
> target ref while conditionally updating the topic. The HTTPS Git adapter refuses a reviewed standalone push when it cannot enforce
> both ref expectations at the receiving repository. Checked HTTPS transport refuses redirects.

## docs/api-v1.md

### In "Operator answers, acts and possible todos (0.9.4)", after the description of GET /v1/operator/act

> From 0.9.7 (CODE-177), the addressed operator sees the current standalone push in the held items until it is superseded, canceled
> or dispatched. The item reports review availability and the applicable next step.
> A signed request with the optional `reviewRequest` query on the local socket opens one waiting request. `exactReview` pins the request and stopped
> operation and carries the canonical rendering and its hash. The runtime refuses a preview when the pins or payload are
> unavailable or the preview exceeds its bound. Approval uses the rendered presence path and dispatch requires a separate checked resume.
