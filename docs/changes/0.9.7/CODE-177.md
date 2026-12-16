# CODE-177: Render and hold standalone pushes

## docs/operator-guide.md

### At the end of "28. Operator records and checked changes"

> From 0.9.7 (CODE-177), the standalone checked push entry point requires the Software Domain Pack hold policy. A missing or conflicting
> policy is refused before adapter preparation. With the policy installed, the runtime renders and holds the push. Where it can verify the
> material, it binds the ordered outgoing commits, their payload, the checked destination and branch, and the observed topic
> and target tips to the exact stopped operation and its operator request.
>
> The command line, runtime API and Workbench show available held-change actions. Operator Act, Remote and hosts without
> the Software Domain Pack show the held operation, its reason and where to open it on the command line of a host with the pack.
> CODE-211 covers held-change commands on those three surfaces. Attention, the action list, estate status and the fetched guide
> keep the operation and its signed stopping reason visible while its request is missing or unusable.
> Duplicate identifiers can leave a verified operation visible with record reconciliation guidance. Its commands and
> preview return after the record line is readable and the runtime verifies current eligibility.
> On the runtime's desktop, open the exact material from the held item in Workbench with your admitted request-signing device.
> When the held item offers signed export, save the complete canonical rendering by running
> `vericairn operator act --review-request <request-id> --device <device-id> --by <operator-id> > review.json` against the local daemon.
> Run the same standalone push again as the original author to prepare a replacement. The runtime retires the earlier
> rendering before it prepares the replacement. A legacy stop with a verified original attempt can also acquire a fresh
> rendering. If writing its request is interrupted, the operation stays visible as held with a pending request. Retry the
> original preparation to finish recording the request for the same operation and destination. If the signed invalidation
> was stored and its replacement is missing, a current eligible operator can retry the exact intent after the producer's
> authority ends. The runtime records fresh review pins for the replacement and protects the earlier request's custody.
> Closing or dismissing the request preserves that closure and leaves the hold visible. A pending request keeps the recorded
> stopping reason and the applicable repair step. The current operator can cancel an eligible operation even after the producer's
> repository-write authority ends. The former operator's request and its review material stay with their original audience.
> Contested lineages show the authentic operation and guidance to reconcile its records before
> any preview or write. Individually verified holds stay visible during unrelated record errors.
>
> Standalone approval and resume are unavailable in 0.9.7. A current operator can cancel an undispatched stop using
> the command on its held item when the checked inventory and signing session allow it. An unverified cancellation,
> earlier possible dispatch, or signed invalidation awaiting its replacement leaves the branch reserved. A prior cancellation
> counts toward settlement only with verification of the runtime's receipt for the original provider identity. Possible dispatch
> requires reconciliation against authoritative evidence from the original receiver, even when a later failure omits its
> dispatch timestamp. Separate repository range review supplies no standalone push route.

## docs/limitations-and-platforms.md

### After "Machine-local worker configuration and qualification"

> From 0.9.7 (CODE-177), the Software Domain Pack keeps the exact material in protected local custody. If the runtime
> cannot verify the range, payload or destination, the stop remains held and reports what is unavailable. The Workbench
> preview limit is 512 KiB for the complete rendering. The signed local export uses separate limits of 8 MiB for retained
> material and 32 MiB for the final document. A desktop size refusal points to signed export when the complete reader verifies
> both limits. Oversized retained material or documents stay held with guidance on the available recovery step.
>
> Local and hosted standalone pushes remain held. CODE-205 will qualify local receiver safeguards
> in 0.9.8. CODE-185 will qualify hosted dispatch in 0.9.8. Standalone record-batch approval (CODE-178) follows
> CODE-185 in 0.9.8.

## docs/api-v1.md

### In "Operator answers, acts and possible todos (0.9.4)", after the description of GET /v1/operator/act

> From 0.9.7 (CODE-177), held items show the disposition of a standalone push. A caller using the held-change API can
> request available commands with `heldCommands=true`. A signed
> request on the local socket with `reviewRequest=<request-id>` can open available material. Add `completeReview=true`
> to `GET /v1/operator/act?by=<operator-id>&reviewRequest=<request-id>` to read the complete canonical rendering. `exactReview` contains
> the exact request and operation pins, canonical rendering and its hash. The runtime verifies the retained bytes before
> serving the rendering. The preview leaves the push held.
