# REMOTE-07: Paired clients reach the runtime through a relay

## docs/operator-guide.md

### In "19. Pairing, local-network connections and revocation", replace the statements that the relay is a design

> From 0.9.5 (REMOTE-07), pairing takes place on the local network. A runtime with an active relay registration gives a
> device permitted the relay profile its first ticket, relay address and URL. A paired client tries the runtime's local-network
> address first, then the relay if that address does not reach the paired runtime or the runtime confirms that the device lacks
> the local-network profile. A successful check over either authenticated
> path renews a 24-hour ticket once eight hours have passed since issue. The runtime issues up to three tickets per device in an
> hour, including the first ticket. A device paired without the relay profile must pair again
> on the local network to use the relay. When revocation closes a device's relay path, the device sees `unavailable` away from
> the runtime's local network. Remote and Workbench show the path their paired client takes beside the connection state.
> `connections list` shows the path of its check. On Workbench's opening screen, choose a connection already paired on this
> machine to reach its estate.
> Remote checks the paired runtime before reading a policy or preparing its read-only desktop handoff on either path.
> If Remote cannot open the checked connection, it shows the runtime as unavailable and keeps any earlier observation marked as cached.
> A connection opened by a companion read updates the displayed path when it switches between direct and relayed.

## docs/limitations-and-platforms.md

### In the platform summary, after the paragraph ending "they ship in no release artifact"

> Remote's paired connection may use a relay from 0.9.5 (REMOTE-07). A relay path that cannot reach its paired runtime is
> unavailable. A prior view may still be shown with its cached time. Initial pairing and recovery after the last ticket expires
> require the runtime's local network. Headless tests and mobile builds establish separate evidence from a run on a phone.

## docs/api-v1.md

### In the routes table, replace the row for `GET /v1/runtime/identity?nonce=<nonce>`

> | `GET /v1/runtime/identity?nonce=<nonce>` | From 0.6.0 over the local-network profile and from 0.9.5 (REMOTE-07) over the relay profile. Returns the runtime identity's proof for a paired device's nonce, bound to this connection's runtime and client certificates (`RuntimeIdentityProof`). Returns 404 on other profiles, 409 on a connection whose runtime certificate has since been replaced, and 429 (`unavailable`) when an identity proof limit is reached. |

### In "Pairing and connections on the command line", after the paragraph beginning "Connections are kept"

> From 0.9.5 (REMOTE-07), paired connection checks try the direct path first and may fall back to the relay. `connections list`
> shows the path beside the state, and its JSON output gives `path` as `direct` or `relayed` when known. A relay check is
> `unavailable` when it cannot authenticate the paired runtime. Only an authenticated refusal from that runtime is `denied`.
> The runtime signs a refusal proof only for a client certificate issued by a recorded device key, including a revoked device's
> key. It limits identity proofs per device, per peer address and across the runtime. One peer allowance covers one IPv4 address
> (including its IPv4-mapped form), one IPv6 `/64`, or all relayed streams together.
> If a direct peer answers the proof request with HTTP 429, the client tries the relay when it has a usable ticket. Without a
> usable relay route, it reports the rate limit and says to wait a few seconds and retry. An HTTP 429 during relayed proof uses
> the fixed message that the relayed connection did not reach the paired runtime.
> An unproven 401 on the direct path appears as `unavailable`, or `cached` when a prior check was current. The message says
> the device may be revoked or the runtime may need an upgrade to 0.9.5 or later. The local-network authorization rules apply
> to relayed requests. An SDK client opened for a local-network connection keeps `Transport` as `local-network` throughout
> its lifetime. Its `ConnectionPath` reports `direct` or `relayed` once it has used a path.
> When opening a relay stream, an existing SDK client can use a newer ticket kept by a connection check.
> If the check times out waiting for the kept connections lock, its observation says that it could not save the result
> or any renewed ticket.

## docs/api-compatibility-0.9.5.md

### Under the 0.9.5 changes

> ## Paired connections through a relay (REMOTE-07)
>
> - Paired SDK async operations in 0.9.5 raise `ClientUnavailableException` where 0.9.4 raised `ClientRefusedException` if a
>   local-network peer fails TLS screening, a peer answers without proving the paired identity, or the identity proof request
>   receives HTTP 429. `OutcomeUnknown` is false when connection setup fails before dispatching the operation.
> - `VericairnClient.Transport` identifies the transport selected at construction. For a local-network client it stays
>   `local-network` for the client's lifetime. The new `VericairnClient.ConnectionPath` property reports `direct` or `relayed`
>   after the client uses a path and is null before a path is known.
