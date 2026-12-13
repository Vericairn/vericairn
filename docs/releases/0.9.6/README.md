# Vericairn 0.9.6

Vericairn keeps work, decisions, authority, evidence and releases as append-only,
content-addressed, signed records. The command line, Workbench, Remote, API/SDK and MCP
server share one runtime. The operator accepts and publishes the release.

0.9.6 is a patch release built from the release/0.9.5 branch; it follows 0.9.5. It carries three
fixes found while running Vericairn's own estate on 0.9.5: checked changes and operator actions that
no longer stop at a fixed deadline while they progress, reads that open each pinned commit once per
command, and a Windows bootstrap that does not need `unzip`. Everything else is as in 0.9.5.

See [known limitations](limitations-and-platforms.md) before choosing an installation or client route.

## What changes

- **Deadlines and presence prompts (FIX-204).** A checked push, opening, merge or observation, and
  the operator actions that carry them, check their deadline only at safe points before an effect is
  dispatched, and a change that keeps reporting progress is never stopped. An operation that may write
  no longer stops at a fixed six minutes: its client waits while it progresses, stops waiting before its
  first write only after its deadline and fifteen minutes without progress, and once it has written
  waits up to a two-hour ceiling. The first presence prompt on a device names that device. A push from a
  registered clone that lacks the remote's head of its target is refused with "Fetch first" before
  anything is pushed. [Operator guide](operator-guide.md#28-operator-records-and-checked-changes)
- **Reads within one operation (FIX-212).** One command, or one request a daemon serves, opens one
  temporary repository per registered clone and reads each exact commit's tree and blobs once, so an
  estate check and the judgments of a record write fit their deadlines on a large estate. Results are
  unchanged. [Platform limits](limitations-and-platforms.md#reads-on-a-large-estate-094)
- **The Windows bootstrap (FIX-213).** `./bootstrap` in an estate that pins a release unpacks the
  verified archive with `unzip` where it is present, otherwise with Windows' `tar.exe` or
  `Expand-Archive`. Refresh an existing estate's committed script with `vericairn estate bootstrap --force`
  after upgrading. [Operator guide](operator-guide.md#2-create-an-estate)
- **Interfaces.** `PresenceNotice` gains `device` and `deviceName`, `ClientOperation` gains `StallLimit`
  and `WriteCeiling`, and a change stopped at its deadline answers with `operation.deadline`; no
  operation, route or record type is added. [API compatibility](api-compatibility-0.9.6.md)

## Upgrading from 0.9.5

The release reads record formats 1, 2 and 3 and writes the estate's own format, at most 3.
An estate on format 3 upgrades from 0.9.5 without a format step. Check the upgrade with
`vericairn estate upgrade --to 0.9.6 --by <principal> --check` before applying it, follow the
runtime steps the command prints, and refresh the estate's committed `bootstrap` with
`vericairn estate bootstrap --force` from the 0.9.6 command line. [Installation and upgrade](install.md)

## This documentation set

The Release build of `531c72b7fb2ef1d87b478d4388ce59a79a43531b` generated the references on December 12, 2026 UTC.
That commit is reference generation provenance, kept as the generated files and manifest record it; it is not the
release commit, and the release archives carry a different one. `vericairn version` prints the commit an installed
build carries, as `0.9.6+<commit>`; compare it with the release commit in the estate's release record. The
manifest declares 67 required documents, and the references cover 234 CLI commands, 184 OpenAPI operations and 49 record
types. The set keeps the maintained guides, generated reference inventory and retained generator inputs.
The estate's release record establishes the release commit, artifact hashes, qualification,
acceptance and publication. NuGet availability follows the published release and its package workflow.

## Credits

Vericairn Community is licensed under Apache-2.0. Copyright © 2026 Jason Furr. The release archives
include notices and license texts for the third-party components they bundle.
