# REMOTE-10: The relay's MCP gateway forwards the owner's TLS connection

## docs/operator-guide.md

### In "An agent on another machine: network MCP (0.9.2)", after the signed setup

> From 0.9.5 (REMOTE-10), a self-run relay MCP gateway can carry public OAuth MCP to the owner's runtime over its outbound relay connection. The runtime's registration key gives it a stable random-looking DNS name under the gateway domain. The owner keeps the public endpoint's certificate key and can pass TLS-ALPN-01 through that same name to a local ACME responder. See [Public MCP through a relay gateway](cli.md#public-mcp-through-a-relay-gateway-095).
>
> If the configured public endpoint uses a different name or specifies a direct bind address, the runtime reports **Public MCP gateway** in Attention and leaves public MCP unavailable. The local runtime and relay registration stay available.

## docs/limitations-and-platforms.md

### In "Network MCP limits (0.9.2)", after the description of listener modes

> From 0.9.5 (REMOTE-10), a self-run MCP gateway reads the clear TLS server name and forwards the original bytes. The gateway sees the source IP address, server name, connection timing and volume. The runtime terminates TLS and keeps its certificate key.
>
> The gateway accepts up to 256 concurrent public connections and 1,024 new attempts per ten-second window, including connections that have not sent a ClientHello. A source gets eight concurrent connections and 64 attempts per window. A name gets 32 concurrent streams and 32 starts per window, with four concurrent streams and eight starts per source. Names registered from the same owner address share up to 64 concurrent streams. These limits count each IPv4 address or IPv6 /64 as a source or owner address. Multiple source addresses can still exhaust the shared limits. Public streams close after 30 minutes.
>
> The runtime receives the address from its registered relay over the authenticated control channel and applies the same per-peer limits as a direct public endpoint, including four connections per peer and separate OAuth and MCP request budgets. The runtime gives public and paired streams separate budgets in both MCP and ACME mode, with 12 public streams and 16 paired streams.
>
> ACME pass-through uses the same forwarding path. Enabling it takes public MCP down and sends all connections for the name to the owner's loopback responder without inspecting ALPN. Issuance or renewal requires two runtime restarts, one to enter ACME mode and one to return to public MCP with the certificate. The gateway's DNS operator could obtain a certificate for the assigned name, which is visible in Certificate Transparency. Hosting the service is planned.
