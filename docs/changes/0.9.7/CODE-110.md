# CODE-110: A surface coverage inventory checked in CI

## docs/limitations-and-platforms.md

### In "Platforms and the release workflow"

> From 0.9.7 (CODE-110), each release attaches `vericairn-<version>-surface-coverage.json` alongside its qualification evidence
> and includes the inventory in `SHA256SUMS`. The inventory identifies the build commit and gives a disposition for each API
> operation and declared product capability on the CLI, API, SDK, MCP, Workbench, Remote and planned web client. Each handoff
> names its security boundary or the material to examine elsewhere, and each planned cell names its work order. The inventory
> lists gaps in the CLI, MCP, Workbench and Remote for DESIGN-72. Cross-surface journeys and platform qualification remain
> evidence from the release's runs.

## docs/api-compatibility-0.9.7.md

### Under the 0.9.7 changes

> CODE-110 checks the surface inventory against the same built OpenAPI contract used to generate the API reference, and checks
> capability membership against the published CLI command paths and MCP tool registry. Every operation and capability needs an
> assessment for every surface. CI validates planned references against the committed index of work-order keys. The builder can
> check that index against the estate with `python3 tools/surface_coverage.py --declarations-only --estate <estate checkout>`.
