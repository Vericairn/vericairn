# CODE-177: Render standalone held pushes before operator approval

## docs/operator-guide.md

### At the end of "28. Operator records and checked changes"

> From 0.9.7 (CODE-177), an eligible standalone checked push held for exposure asks the addressed operator to review the ordered
> outgoing commits, their payload, the destination and branch, and the observed topic and target tips. For a local receiver, the
> rendering shows its path and the digest of its verified repository identity. The operation records the digest.
> Open an available review on the runtime's Mac with
> `vericairn --embedded operator done <request-id> --by <operator-id>`. The command shows the exact rendering and requests
> verified presence to record the approval. Continue explicitly with
> `vericairn changes observe --operation <operation-id> --by <operator-id> --resume`.
>
> A moved checkout, unavailable target, incompatible topic or changed receiver at final preparation can invalidate approval before
> dispatch. Invalidation is recorded before the runtime attempts to write a replacement stop. If the runtime can render the new
> range, payload, destination or exposure, the replacement needs its own approval. Before dispatch, cancellation closes the pinned
> intent. Reissuing the same canceled intent returns its recorded disposition.
>
> After possible handoff, the operation remains reserved pending authoritative observation of the original receiver. An absent or
> different topic tip or a missing or changed target leaves it held. When the operation records uncertainty about the terms of the
> handoff itself, matching refs add evidence and the hold remains. A prior hosted operation pinned only to an HTTPS address needs
> verified evidence of the original provider repository before authoritative reconciliation. Its held item shows that reason.
>
> Held reviews explain unavailable or damaged material and show the applicable next step. A separate repository range review supplies
> no standalone push approval. Workbench opens an available review using the addressed operator's admitted request-signing device
> when the complete rendering fits the local preview. Remote shows the same review or reconciliation status and routes available
> reviews to the runtime's Mac.

## docs/limitations-and-platforms.md

### After "Machine-local worker configuration and qualification"

> From 0.9.7 (CODE-177), the Software Domain Pack keeps the rendered payload of held push reviews in protected local custody.
> Reviewed standalone HTTPS pushes stay held pending a provider-enforced target fence, verified repository identity, and exact
> object staging within the approved audience. Wait for hosted qualification or prepare a separate local push when a qualified
> local receiver is the intended destination. GitHub documents atomic ref updates with expected values and requires an output value
> for every ref. Its documentation leaves acceptance and enforcement of an unchanged target entry unconfirmed. Its Git database
> APIs describe direct object writes and do not document quarantined exact-object intake tied to the ref transaction.
> See [GitHub's ref mutation](https://docs.github.com/en/graphql/reference/git#updaterefs) and
> [Git database guide](https://docs.github.com/en/rest/guides/using-the-rest-api-to-interact-with-your-git-database).
>
> The local route supports standard bare receivers. Unsupported receive hooks or settings keep the push held. The runtime stages
> one verified pack in receiver quarantine. It holds the target, topic and packed-refs locks through the final checks and the
> publish sequence, verifies the named ref parents through held handles, and runs no callback or subprocess between those
> checks and publication. A failed final check leaves the ordinary object store untouched. An interruption or I/O failure during
> publication can leave the approved pack installed before the topic update completes. Reconcile that outcome against the
> original receiver.
>
> Missing, unreadable or oversized payloads hold the push when the runtime cannot prepare the exact rendering. Review and approval
> use verified presence on the runtime's Mac. Workbench has a separate 512 KiB limit on the complete preview rendering. If the
> runtime can render the material and the preview exceeds that limit, use the runtime's command line for the complete review.

## docs/api-v1.md

### In "Operator answers, acts and possible todos (0.9.4)", after the description of GET /v1/operator/act

> From 0.9.7 (CODE-177), the addressed operator sees each unresolved standalone push in the held items until it is superseded,
> canceled before dispatch or confirmed. The item reports review availability or the reconciliation hold. A command is supplied
> when it can act on that disposition.
>
> A signed request with the optional `reviewRequest` query on the local socket opens one waiting review. `exactReview` pins
> the request and stopped operation and carries the canonical rendering and its hash. The local preview requires verified pins and
> payload and a complete rendering within 512 KiB. Approval uses the rendered presence path and dispatch requires an explicit
> checked resume.
