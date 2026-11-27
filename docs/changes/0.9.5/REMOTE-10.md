# REMOTE-10: The relay's MCP gateway forwards the owner's TLS connection

## docs/operator-guide.md

### In "An agent on another machine: network MCP (0.9.2)", after the signed setup

> From 0.9.5 (REMOTE-10), a self-run relay MCP gateway can carry public OAuth MCP to the owner's runtime over its outbound relay connection. The runtime's registration key gives it a stable random-looking DNS name under the gateway domain. The owner keeps the public endpoint's certificate key and can pass TLS-ALPN-01 through that same name to a local ACME responder. See [Public MCP through a relay gateway](cli.md#public-mcp-through-a-relay-gateway-095).

## docs/limitations-and-platforms.md

### In "Network MCP limits (0.9.2)", after the description of listener modes

> From 0.9.5 (REMOTE-10), a self-run MCP gateway reads the clear TLS server name and forwards the original bytes. The gateway sees server names and connection timing and volume; the runtime terminates the OAuth connection and retains its certificate key. A gateway has at most 256 concurrent public connections, with up to 1,024 new attempts per ten-second window and up to 32 connections and starts per name in a window. Public streams close after 30 minutes. TLS-ALPN-01 uses the same forwarding path, temporarily directed to the owner's loopback responder instead of MCP. The gateway's DNS operator could obtain a certificate for the assigned name, which is visible in Certificate Transparency. Hosting the service is planned.
