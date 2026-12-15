# CODE-177: Render standalone held pushes before operator approval

## docs/operator-guide.md

### At the end of "28. Operator records and checked changes"

> From 0.9.7 (CODE-177), a standalone checked push held for exposure asks the addressed operator to review the exact outgoing commits,
> their contents, the repository and destination branch, and the observed topic and target tips. Open the request on the runtime's Mac
> with `vericairn --embedded operator done <request-id> --by <operator-id>`. The command shows the exact rendering and asks before
> signing. Closing the request with verified presence records approval. Continue explicitly with
> `vericairn changes observe --operation <operation-id> --by <operator-id> --resume`.
>
> The runtime prepares the push again before dispatch. A different range, payload or exposure produces a replacement stop that needs
> its own rendered approval. If the complete material is unavailable, the push stays held. An earlier stop that has no payload pin
> also stays held. The operator can cancel an unrenderable stop before requesting a fresh checked head. A separate repository range review
> cannot serve as the approval for a standalone push. Workbench uses the addressed operator's admitted request-signing device
> to open the exact material from the held item when it fits the local preview. Remote shows the hold and hands the decision off
> to the runtime's Mac.

## docs/limitations-and-platforms.md

### After "Machine-local worker configuration and qualification"

> From 0.9.7 (CODE-177), the Software Domain Pack's held push review uses the runtime's protected local custody for its rendered payload.
> Reviewing and signing a standalone held push requires verified presence on the runtime's Mac. Oversized, unreadable or
> missing material holds the push until its exact contents can be reviewed.

## docs/api-v1.md

### In "Operator answers, acts and possible todos (0.9.4)", after the description of GET /v1/operator/act

> From 0.9.7 (CODE-177), the addressed operator sees a standalone push in the held items until it is canceled or dispatched.
> A signed request with the optional `reviewRequest` query on the local socket opens one waiting request. `exactReview` pins the request and stopped
> operation and carries the canonical rendering and its hash. The runtime refuses a preview when the pins or payload are
> unavailable or the preview exceeds its bound. Approval uses the rendered presence path and dispatch requires a separate checked resume.
