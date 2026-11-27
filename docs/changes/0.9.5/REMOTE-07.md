# REMOTE-07: Paired clients reach the runtime through a relay

## docs/operator-guide.md

### In "19. Pairing, local-network connections and revocation", replace the statements that the relay is a design

> From 0.9.5 (REMOTE-07), pairing takes place on the local network. A runtime with an active relay registration gives a
> device permitted the relay profile its first ticket, relay address and URL. A paired client tries the runtime's local-network
> address first, then the relay if the direct network path is unavailable. The client's check renews the ticket over the
> authenticated connection when expiry is within an hour. Remote, Workbench and `connections list` show the path beside the
> connection state. On Workbench's opening screen, choose a connection already paired on this machine to reach its estate.

## docs/limitations-and-platforms.md

### In the platform summary, after the paragraph ending "they ship in no release artifact"

> Remote's paired connection may use a relay from 0.9.5 (REMOTE-07). A relay path that cannot reach its runtime is unavailable;
> a prior view may still be shown with its cached time. Initial pairing and recovery after the last ticket expires require the
> runtime's local network. Headless tests and mobile builds establish separate evidence from a run on a phone.

## docs/api-v1.md

### In "Pairing and connections on the command line", after the paragraph beginning "Connections are kept"

> From 0.9.5 (REMOTE-07), paired connection checks try the direct path first and may fall back to the relay. `connections list`
> shows the path beside the state, and its JSON output gives `path` as `direct` or `relayed` when known. An unreachable runtime
> on the relay path is `unavailable`. The local-network authorization rules apply to relayed requests.
