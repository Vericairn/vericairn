# RUN-08: Review exact repository instruction files before agent runs

## docs/operator-guide.md

### In "18. Routing, asks and the worker", after the worker's description of run admission

> From 0.9.5, a worker run waits until a person records a passing review of each repository instruction file at its exact content hash. The run admission report gives the repository, workspace commit, path and hash. Render a committed inventory with `vericairn sources render-review <resource> --head <commit> --instructions`, then record a signed `review` of the repository resource with the reported `files` pins and independence `operator`, `self` for the operator's own resource, or `independent-person` for a different human who is not an operator. An edited file needs a new review. An estate upgrading across 0.9.5 receives one operator request with the committed inventory from its registered clones. The queue shows that request as settled once the listed pins have passing reviews, and the operator records its closure.
> If the repository or checkout is unavailable, the worker reports that prerequisite before checking instruction-file reviews.

## docs/api-compatibility-0.9.5.md

### In the record format additions

> A format-3 review of a repository resource can carry `files`, an array of exact `path`, SHA-256 `hash` and Git `commit` pins. The `independent-person` review label is valid only with `files`. An instruction review request can pin the migration that introduced the requirement. Older readers refuse these additions.
