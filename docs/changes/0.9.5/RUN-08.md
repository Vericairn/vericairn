# RUN-08: Review exact repository instruction files before agent runs

## docs/operator-guide.md

### In "18. Routing, asks and the worker", after the worker's description of run admission

> From 0.9.5, a worker run waits until a person records a passing review of each repository instruction file at its exact content hash. The run admission report gives the repository, workspace commit, quoted path and hash. Render a committed inventory with `vericairn sources render-review <resource> --head <commit> --instructions`, then record a `review` pinned to the current repository resource with the reported `files` pins. Use a presence-required signing device, such as a verified Android phone paired to the runtime, and sign outside a run's open exposure interval. The reviewer labels it `operator`, `self` for the operator's own resource, or `independent-person` for a human who is neither an operator nor an author of any revision of the resource. Editing an instruction file changes the hash that must be reviewed. To enable reviews in a format-2 estate, preview `vericairn estate upgrade --to 0.9.5 --check` with the target release's command line, then apply as the operator.
>
> An estate upgrading across 0.9.5 receives one operator request based on each registered clone's committed HEAD. The migration author signs the first inventory request, including one listing zero files or recovered when the upgrade resumes. Any revision that replaces the inventory requires the migration author to sign with an admitted presence-required device. The queue shows that request as settled once each listed pin has a passing review, and the operator records its closure. The runtime checks local review origin when writing the closure. Readers validate the signed closure from the exact request and review records, even without the original runtime's receipts. An estate check can see an exact signed review without those receipts. The runtime still checks locally observed origin before using a review to admit a run. A run from before 0.9.5 that is still open for exposure accounting has no device inventory and can affect every review signer. Preview it with `vericairn run reconcile --settled --check`, reconcile it with `vericairn run reconcile --settled` once the worker's recorded processes are gone, then record a new review. An unavailable inventory keeps the request open and explains how to repair the source and replace the unavailable entry. A run also requires the reviewed commit to be in its workspace branch's verified ancestry. A review listed in the upgrade request can settle that request while a different branch still needs a review.

## docs/limitations-and-platforms.md

### In the worker limitations

> The worker recognizes `AGENTS.md`, `AGENTS.override.md`, `CLAUDE.md`, `CLAUDE.local.md` and `GEMINI.md` by leaf name at any depth, with Unicode normalization, compatibility and case folding. The worker also checks what the workspace volume opens under those names before it starts a run. A review covers the named file's exact bytes. A referenced file needs its own review if it has a recognized name. The inventory does not resolve harness-specific imports or identify additional context file names a generic harness might read.
>
> The committed inventory has a 100,000-tree-entry limit including directories, a 128-instruction-file limit, a 1 MiB limit per instruction file and an 8 MiB total instruction-file limit. It requires regular Git blobs, safely representable instruction paths and no Unicode-folded collisions between instruction paths. The Git object inspection also has an output and time budget. An unreadable inventory or checkout holds admission until the named prerequisite is repaired. Remove any checkout conversion of an instruction file in `.gitattributes` and commit the fix so the prepared bytes match the reviewed commit.

## docs/api-compatibility-0.9.5.md

### In the record format additions

> A format-3 review of a repository resource can carry `files`, an array of exact `path`, SHA-256 `hash` and Git `commit` pins. The `independent-person` review label is available for instruction-file reviews. A review that also carries a commit `range` must use a label valid for that range. An instruction review request can pin the migration that introduced the requirement. Older readers refuse these additions.
