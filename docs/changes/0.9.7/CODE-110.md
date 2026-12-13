# CODE-110: A surface coverage inventory checked in CI

## docs/limitations-and-platforms.md

### In "Platforms and the release workflow"

> From 0.9.7 (CODE-110), each release attaches `vericairn-<version>-surface-coverage.json` alongside its qualification evidence
> and includes the inventory in `SHA256SUMS`. The inventory identifies the build commit and gives a disposition for each API
> operation and declared product capability on the CLI, API, SDK, MCP, Workbench, Remote and planned web client. Each handoff
> names its security boundary or the material to examine elsewhere, and each planned cell names its work order. A capability
> marked planned can already have working stages, which its operation cells and listed commands or tools show. The inventory
> lists gaps in the CLI, MCP, Workbench and Remote as inputs to DESIGN-72. A cell that names DESIGN-72 is queued for parity
> planning. A cell with a more specific order preserves that reference. Cross-surface journeys and platform qualification
> remain evidence from the release's runs.

## docs/api-compatibility-0.9.7.md

### Under the 0.9.7 changes

> CODE-110 checks the surface inventory against the same built OpenAPI contract used to generate the API reference, and checks
> capability membership against the published CLI command paths and MCP tool registry. Every operation and capability needs an
> assessment for every surface. A planned stage makes the capability planned. Once its stages are all built or deliberately
> handed off, the capability records any required handoff. Otherwise it is built. Declared alternative operations can implement
> a stage whose direct operation is planned. Stages beyond the API also count. CI checks each planned reference against the keys-only index and verifies
> that each index key has a work-order entry in frozen release notes. The builder can check the index against the estate
> records with `python3 tools/surface_coverage.py --declarations-only --estate <estate checkout>`.
