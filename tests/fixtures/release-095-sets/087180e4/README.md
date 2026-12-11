# Vericairn 0.9.5

Vericairn keeps work, decisions, authority, evidence and releases as append-only,
content-addressed, signed records. The command line, Workbench, Remote, API/SDK and MCP
server share one runtime. The operator accepts and publishes the release.

0.9.5 follows 0.9.4. It adds reviewed interventions, private notifications, readable
companions and paired relay access to Remote, adds an OAuth listener to network MCP,
and extends the runtime's checks on what agents can hold, read and send.

See [known limitations](release-notes.md#known-limitations) before choosing an installation or client route.

## What changes

- **Remote.** On a paired connection, a person can review and sign eligible interventions,
  inspect the runtime's separate observation of the effect, or hand an exact task to
  Workbench. Android can enroll a verified presence key when the device's attestation
  meets the runtime's requirements. The phone can follow private notices on the runtime's
  event stream. A configured relay can carry the paired connection when the direct path
  is unavailable. [Remote guide](remote.md)
- **Network MCP.** Signed network MCP is joined by a distinct, opt-in HTTPS listener
  for OAuth clients. Its configured read or contributor scope and the device's admission
  govern each call. The stateless protocol revision works alongside the session-based
  revision. [MCP guide](mcp.md)
- **Runs and checked changes.** The dispatch preview explains the admission basis. Workers
  start from a committed checkout with exact instruction-file reviews, and shipped
  launchers' reach is treated as unconfined. A checked push, pull request opening or merge
  can stop for the operator's rendered review and exact signed decision. A person's
  qualifying rendered review can also cut exposure on an exact record revision.
  [Holds, reads and sends](holds-reads-sends.md)
- **Runtime and recovery.** The framework-dependent CLI can use .NET 11. The upgrade's
  restore point captures an on-disk live store, and runtime service installation preserves
  the selected Vericairn home. `runtime uninstall --json` returns removed service labels as
  an array. [Platform limits](limitations-and-platforms.md) · [API compatibility](api-compatibility-0.9.5.md)

## Upgrading from 0.9.4

The release reads record formats 1, 2 and 3 and writes the estate's own format, at most 3.
An estate on format 3 upgrades from 0.9.4 without a format step. Check the upgrade with
`vericairn estate upgrade --to 0.9.5 --by <principal> --check` before applying it. Follow the
restore and runtime steps printed by the command, restart workers, and upgrade every reader
before writing records with fields it cannot read. [Installation and upgrade](install.md)

## This documentation set

The Release build of `b36db3ce59d5bf3de4e604f18175513643afbc4c` generated the references on December 10, 2026 UTC.
That commit is reference generation provenance, kept as the generated files and manifest record it; it is not the
release commit, and the release archives carry a different one. `vericairn version` prints the commit an installed
build carries, as `0.9.5+<commit>`; compare it with the release commit in the estate's release record. The
manifest declares 66 required documents, and the references cover 234 CLI commands, 184 OpenAPI operations and 49 record
types. The set keeps the maintained guides, generated reference inventory and retained generator inputs.
The estate's release record establishes the release commit, artifact hashes, qualification,
acceptance and publication. NuGet availability follows the published release and its package workflow.

## Credits

Vericairn Community is licensed under Apache-2.0. Copyright © 2026 Jason Furr. The release archives
include notices and license texts for the third-party components they bundle.
