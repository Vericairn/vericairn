# CODE-177: Render standalone held pushes before operator approval

## docs/operator-guide.md

### At the end of "28. Operator records and checked changes"

> From 0.9.7 (CODE-177), a standalone checked push held for exposure asks the addressed operator to review the exact outgoing commits,
> their contents, the declared destination, the destination branch, and the observed topic and target tips. For a local receiver,
> the rendering shows its path and the digest of its verified repository identity. The operation records the digest.
> Open the request on the runtime's Mac with
> `vericairn --embedded operator done <request-id> --by <operator-id>`. The command shows the exact rendering and asks before
> signing. Closing the request with verified presence records approval. Continue explicitly with
> `vericairn changes observe --operation <operation-id> --by <operator-id> --resume`.
>
> At final preparation a moved checkout, unavailable target, incompatible topic or changed receiver can refuse dispatch directly
> and invalidate the approval. If the runtime can prepare and render the changed destination, range, payload or exposure, the
> replacement stop needs its own approval. When handoff may have occurred, a cancellation request observes the original receiver's
> target and topic. A missing or changed target, or an absent or different topic tip, leaves the branch reserved for reconciliation.
>
> Cancellation closes that branch, head and declaration's intent. Reissuing that intent returns its canceled disposition.
>
> Missing, damaged or incomplete review material keeps the push held. The held item explains why review is unavailable and shows
> the allowed next step. A separate repository range review supplies no standalone push approval. Workbench can open
> the exact material with the addressed operator's admitted request-signing device when the rendering fits the local preview.
> Remote shows the hold and routes available reviews to the runtime's Mac.

## docs/limitations-and-platforms.md

### After "Machine-local worker configuration and qualification"

> From 0.9.7 (CODE-177), the Software Domain Pack's held push review uses the runtime's protected local custody for its rendered payload.
> Reviewing and signing a standalone held push requires verified presence on the runtime's Mac. Oversized, unreadable or
> missing material holds the push until its exact contents can be reviewed. The local Git route holds the verified receiver's target
> and topic ref locks in the runtime process that conditionally updates the topic. This route supports standard bare receivers.
> A receiver with custom receive hooks or settings stays held. The HTTPS Git adapter conditionally updates the topic using its
> reviewed old tip or its expected absence. It requests atomic transport where supported and observes the target immediately before
> and after handoff. The receiving host may change the target between those observations. Observed movement or an unknown outcome
> holds the intent for reconciliation against the original receiver. Checked HTTPS transport refuses redirects.

## docs/api-v1.md

### In "Operator answers, acts and possible todos (0.9.4)", after the description of GET /v1/operator/act

> From 0.9.7 (CODE-177), the addressed operator sees the unresolved standalone push in the held items until it is superseded,
> canceled or confirmed. The item reports review availability and the applicable next step, including observation after an uncertain
> handoff.
> A signed request with the optional `reviewRequest` query on the local socket opens one waiting request. `exactReview` pins the request and stopped
> operation and carries the canonical rendering and its hash. The runtime refuses a preview when the pins or payload are
> unavailable or the preview exceeds its bound. Approval uses the rendered presence path and dispatch requires a separate checked resume.
