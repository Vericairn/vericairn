# OPS-27: Bring the API guide up to date with the maintained API

## docs/api-v1.md

### In the introduction, replace the opening of the paragraph beginning "This document describes 0.9.4" through "presence leases for agent sessions,"

> This guide describes the published 0.9.4 API and marks changes already on main for 0.9.5. Published 0.9.4 added,
> in `IEstateApi` and over the daemon, presence leases for agent sessions,

### In "Transports", after the "Local network" row

> | Relay, on main for 0.9.5 (REMOTE-07) | The paired client's mutual TLS connection to the runtime goes over the relay. The client tries the direct address first and can fall back when it has a usable ticket. | The runtime proves its identity to the paired client and authorizes the device for the relay profile. See [Pairing and connections on the command line](#pairing-and-connections-on-the-command-line). |

### In "Threat model", replace the last two sentences beginning "Not covered here"

> Clients initially pair over the local network. Later connections can use the paired relay path described above.
> The [Remote guide](remote.md) describes client capabilities and qualification.

### In the "Operations" table, after `POST /v1/resume`

> | `GET /v1/handoff/desktop`, `POST /v1/handoff/desktop`, `POST /v1/handoff/desktop/open`, `POST /v1/handoff/desktop/remove` | On main for 0.9.5 (REMOTE-04): list a person's retained tasks with `principal`, or prepare a task at an exact subject revision for the admitted device's own principal. The preparation takes `by`, `requestId`, `subject`, `task`, `reason`, and optional `draft` and `evidence`. Repeating the same identity and content from the same device returns the original preparation. Opening and removal require proof from the same person's admitted device on the serving runtime's local socket. The opening observation identifies the device in `openedByDevice`. See [Desktop tasks](remote.md#desktop-tasks). |

### At the end of "Run exposure views (0.9.5)"

> `POST /v1/runs/reconcile` prepares a reconciliation for exact run settlements and the selected `presenceDevice`.
> Submit the signed preparation to `POST /v1/records/signed`. The serving runtime rechecks eligibility when
> accepting the signed write. See [Review a hand-off](holds-reads-sends.md#review-a-hand-off) for the complete
> operation and device requirements.
