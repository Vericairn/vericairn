# CODE-177: Render and hold standalone pushes

## docs/operator-guide.md

### At the end of "28. Operator records and checked changes"

> From 0.9.7 (CODE-177), the Software Domain Pack holds every standalone checked push. Where the runtime can verify the
> material, it binds the ordered outgoing commits, their payload, the checked destination and branch, and the observed topic
> and target tips to the exact stopped operation and its operator request.
>
> Operator Act, the action list, estate status and the fetched request guide show the hold and its applicable next step.
> On the runtime's desktop, open the exact material from the held item in Workbench with your admitted request-signing
> device. Paired Workbench and Remote point to that desktop route. The rendering shows the recorded preparation.
> Run the same standalone push again as the original author to prepare a replacement. The runtime retires the earlier
> rendering before it prepares the replacement. The replacement stays held.
>
> Standalone approval and resume are unavailable in 0.9.7. The addressed operator can cancel an undispatched stop using
> the command on its held item. An operation carried over after possible dispatch stays reserved for reconciliation against
> authoritative evidence from its original receiver. Separate repository range review supplies no standalone push route.

## docs/limitations-and-platforms.md

### After "Machine-local worker configuration and qualification"

> From 0.9.7 (CODE-177), the Software Domain Pack keeps the exact material in protected local custody. If the runtime
> cannot verify the range, payload or destination, the stop remains held and reports what is unavailable. The Workbench
> preview limit is 512 KiB for the complete rendering.
>
> Local and hosted standalone pushes remain held. The new local-dispatch work order will qualify receiver safeguards
> in 0.9.8. CODE-185 will qualify hosted dispatch in 0.9.8. Standalone record-batch approval (CODE-178) follows
> CODE-185 in 0.9.8.

## docs/api-v1.md

### In "Operator answers, acts and possible todos (0.9.4)", after the description of GET /v1/operator/act

> From 0.9.7 (CODE-177), the addressed operator sees the disposition of a standalone push under held items. A signed
> request on the local socket with the optional `reviewRequest` query can open available material. `exactReview` contains
> the exact request and operation pins, canonical rendering and its hash. The runtime verifies the retained bytes before
> serving the rendering. The preview leaves the push held.
