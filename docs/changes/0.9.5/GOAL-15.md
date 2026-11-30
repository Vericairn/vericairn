# GOAL-15: Exposure stops on outward effects

## docs/operator-guide.md

### In "28. Operator records and checked changes", after applying DOCS-43's public-estate push check

> From 0.9.5 (GOAL-15), checked pushes, pull request openings and merges record the effect's exposure at intent.
> If the effect holds private material and reads outside text, its exact intent goes to the operator queue and the
> provider receives no write. This includes merge-queue enqueue. A grant does not release an exposure stop.
> Use `vericairn status` or `vericairn operator list` to find the operation and request.
