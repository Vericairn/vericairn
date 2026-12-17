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
> CODE-211 covers held-change commands on those three surfaces. A delegated operator's default Operator Act listing shows every
> held operation and its reason; the request and its material stay with the operator it is addressed to.
> Attention, the action list, estate status and the fetched guide
> keep the operation and its recorded stopping reason visible while its request is missing or unusable.
> In an estate that allows unsigned records, a readable hold and request that count also appear in status
> and can be fetched by operation ID.
> Duplicate identifiers can leave a verified operation visible with record reconciliation guidance. Its commands and
> preview return after the record line is readable and the runtime verifies current eligibility.
> On the runtime's desktop, open the exact material from the held item in Workbench with your admitted request-signing device.
> A qualified local daemon lists the signed review command for either preview size when it can address an admitted
> operator device. Run `vericairn operator act --review-request <request-id> --device <device-id> --by <operator-id> > review.json`
> against that daemon to save the complete canonical rendering. An embedded listing gives the daemon prerequisite as guidance.
> Run the same standalone push again as the original author to prepare a replacement. The runtime retires the earlier
> rendering before it prepares the replacement. A legacy stop with a verified original attempt can also acquire a fresh
> rendering. If recording the request is interrupted, running the same command again records the request for the stored
> operation first, even after its provider or repository declaration has changed. If recording the request or replacement is
> interrupted, the current eligible operator can retry the exact intent from an admitted signing session
> with `changes push --recover <operation-id> --by <operator-id>`. If the operation already holds the exact material,
> recovery keeps its pins and original requester and can address a new request to the current operator, who authors and signs
> it. In an estate that allows unsigned records, recovering another author's unsigned hold also needs this runtime's own
> evidence that the exact operation was never dispatched. Earlier requests keep their original audiences and closures.
> Recovery that needs a fresh rendering checks the recorded provider, current repository declaration and the exact checkout:
> the registered clone at the recorded branch and head, or the required linked checkout. Conflicting or missing Domain Pack
> declarations withhold recovery. The held listing, estate status, request queue and fetched guide on the command line give the
> recovery command, or guidance when one of those inputs is unavailable.
> Closing or dismissing the request preserves that closure and leaves the hold visible. A pending request keeps the recorded
> stopping reason and the applicable repair step. The current operator can cancel an eligible operation even after the producer's
> repository-write authority ends. The former operator's request and its review material stay with their original audience.
> Contested lineages show the authentic operation and guidance to reconcile its records before
> any preview or write. Individually verified holds stay visible during unrelated record errors.
>
> Standalone approval and resume are unavailable in 0.9.7. A current operator can cancel an undispatched stop using
> the command on its held item when the checked inventory and signing session allow it. An unverified cancellation,
> earlier possible dispatch, or signed invalidation awaiting its replacement leaves the branch reserved. A prior cancellation
> or failure needs proof of non-dispatch from the fenced dispatch journal, the original provider or the authoritative
> exit journal for that exact attempt and receiver. Missing or inconclusive proof keeps the lineage held. An unavailable
> provider or exit journal keeps the operation visible for reconciliation.
> Possible dispatch keeps the effect in reconciliation even when a later
> record omits its dispatch timestamp. Separate repository range review supplies no standalone push route.

## docs/limitations-and-platforms.md

### After "Machine-local worker configuration and qualification"

> From 0.9.7 (CODE-177), the Software Domain Pack keeps the exact material in protected local custody. If the runtime
> cannot verify the range, payload or destination, the stop remains held and reports what is unavailable. Missing history, release
> note source or inventory readers are recorded individually as unknown exposure alongside the material the runtime can verify. The Workbench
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
