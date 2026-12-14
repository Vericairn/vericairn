# API compatibility in 0.9.6

0.9.6 is a patch release from 0.9.5. API version 1 remains the shared contract for the embedded runtime, daemon and SDK,
and [API version 1](api-v1.md) describes the requests and behavior. No operation, route, record type or interface member is
added or removed: `IEstateApi` keeps 0.9.5's 179 synchronous operations, each with its cancellable counterpart, and the
OpenAPI document keeps its 184 operations. The changes below are additions to existing types and a new problem code.

## Presence notices and operation deadlines (FIX-204)

FIX-204 adds the optional `device` and `deviceName` to `PresenceNotice` (`Device` and
`DeviceName` in .NET), set on a `prompt`, and the `ClientOperation.StallLimit` and
`ClientOperation.WriteCeiling` (two hours) properties. `ClientOperation.Deadline` returns fifteen minutes for `ChangesPush`,
`ChangesOpen`, `ChangesMerge` and `ChangesObserve`. An operation that may write,
under its standard deadline, is no longer canceled at that deadline: its client waits
while it progresses, asks it to stop at a safe point after `StallLimit` without
progress, and stops waiting itself then only if it has written no record. A caller
that gives its own timeout keeps a fixed one. A change stopped at its deadline
answers with the new problem code `operation.deadline`.

## Shared reads within one operation (FIX-212)

FIX-212 changes no record, request, response or output. Within one command, or one request a daemon serves, the git adapter
shares one temporary repository per registered clone and reads each exact commit's tree and blobs once; reads outside an
operation, the calls of `mcp serve`, and a foreground run's supervision and the calls after it open their own as before.

## The Windows bootstrap (FIX-213)

FIX-213 changes only the estate's `bootstrap` script, which can unpack a release without `unzip` on Windows; no contract
changes.
