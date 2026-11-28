// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Vericairn.Protocol;
using Vericairn.Relay;

WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(args);
builder.WebHost.UseKestrelHttpsConfiguration();
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxConcurrentConnections = 4096;
});
// Relay:Registrations and Relay:RegistrationsPerClient, from the command line (--Relay:Registrations=512) or the environment
// (Relay__Registrations=512), raise or lower the registration limits.
if (Limit("Relay:Registrations", 256) is not { } total || Limit("Relay:RegistrationsPerClient", 32) is not { } perClient)
{
    return 2;
}

const string gatewayDomainKey = "mcp-gateway-domain";
const string gatewayListenKey = "mcp-gateway-listen";
string? gatewayDomain = builder.Configuration[gatewayDomainKey];
string? gatewayListen = builder.Configuration[gatewayListenKey];
IPEndPoint? endpoint = null;
if (HasIncompleteGatewayFlag(args) || ((gatewayDomain is not null || gatewayListen is not null)
    && (!RelayProtocol.IsGatewayDomain(gatewayDomain) || gatewayListen is null
        || !IPEndPoint.TryParse(gatewayListen, out endpoint) || endpoint.Port == 0)))
{
    Console.Error.WriteLine("Use --mcp-gateway-domain <DNS name> with --mcp-gateway-listen <IP:port> and a nonzero port. The relay did not start.");
    return 2;
}

var relay = new RelayServer(TimeProvider.System, new RelayLimits(total, perClient), gatewayDomain);
using TcpListener? gatewaySocket = endpoint is null ? null : new TcpListener(endpoint);
if (gatewaySocket is not null)
{
    try
    {
        gatewaySocket.Start();
    }
    catch (SocketException error)
    {
        Console.Error.WriteLine($"Could not listen for public MCP gateway connections on {endpoint} ({error.SocketErrorCode}). The relay did not start.");
        return 2;
    }

    builder.Services.AddHostedService(services => new GatewayListener(gatewaySocket, relay, services.GetRequiredService<ILogger<GatewayListener>>()));
}

WebApplication app = builder.Build();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15), KeepAliveTimeout = TimeSpan.FromSeconds(15) });
app.Map("/v1/relay", async context =>
{
    if (!context.Request.IsHttps || !context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    using System.Net.WebSockets.WebSocket socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
    await relay.HandleAsync(socket, RelayServer.PeerOf(context.Connection.RemoteIpAddress), context.RequestAborted).ConfigureAwait(false);
});
await app.RunAsync().ConfigureAwait(false);
return 0;

int? Limit(string name, int fallback)
{
    string? value = builder.Configuration[name];
    if (value is null) return fallback;
    if (int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int limit) && limit > 0) return limit;
    Console.Error.WriteLine($"{name} must be a whole number above zero; it is \"{value}\". The relay did not start.");
    return null;
}

// The command-line configuration provider silently drops a final switch without a value.
static bool HasIncompleteGatewayFlag(string[] arguments)
{
    for (int i = 0; i < arguments.Length; i++)
    {
        if (!arguments[i].Equals("--" + gatewayDomainKey, StringComparison.OrdinalIgnoreCase)
            && !arguments[i].Equals("--" + gatewayListenKey, StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        if (i + 1 == arguments.Length || arguments[i + 1].StartsWith("--", StringComparison.Ordinal))
        {
            return true;
        }
    }

    return false;
}
