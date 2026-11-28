// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text.Json.Nodes;
using Vericairn.Mcp;
using Vericairn.Protocol;
using Vericairn.Sdk;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;
using static Vericairn.Cli.CommandContext;

namespace Vericairn.Cli;

internal sealed class McpServeCommand : Command, ITextOutputCommand
{
    public string WhyNotJson => "its standard output carries the MCP protocol's messages, one JSON-RPC message per line.";

    public McpServeCommand(CommandContext context)
        : base("serve", "Serve the estate's tools over standard input and output until the input ends; a client of the daemon or the embedded runtime, never a second owner. With --connection, serve a remote estate's network MCP over a paired connection instead.")
    {
        Option<string> asOption = context.McpPrincipalOption;
        var run = new Option<string?>("--run") { Description = "The run named by the worker's MCP binding. A run id alone serves with session authority. Set by the worker." };

        var connectionOption = new Option<string?>("--connection")
        {
            Description = "From 0.9.2: bridge to the estate a paired connection reaches ('vericairn connections list'), by its id or its estate's name: this machine's device signs every request and, in two steps, every record it writes; the remote runtime judges each call as its API operation for that device. Not with --as.",
        };
        Options.Add(asOption);
        Options.Add(run);
        Options.Add(connectionOption);
        SetAction(parseResult => parseResult.GetValue(connectionOption) is string connection
            ? Bridge(context, connection, parseResult.GetValue(asOption))
            : Execute(context, parseResult.GetValue(context.EstateOption)!, parseResult.GetValue(asOption), parseResult.GetValue(run)));
    }

    /// <summary>Serves the estate over the Model Context Protocol on standard input and output; diagnostics go to standard error.</summary>
    private static int Execute(CommandContext context, string root, string? actingAs, string? run)
    {
        if (run is not null && !Records.Identity.Ulid.IsValid(run)) return context.Fail("--run names a run by its ULID.");
        string? ticket;
        try { ticket = RunMcpBinding.ReadTicket(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { return context.Fail("The run MCP ticket could not be read."); }

        // Judge each call afresh for the life of the server (FIX-148).
        return context.WithApi(root, api =>
        {
            var utf8 = new System.Text.UTF8Encoding(false);
            Console.InputEncoding = utf8;
            Console.OutputEncoding = utf8;
            return Serve(context, api, Console.In, root, actingAs, run, ticket);
            // Judge each call afresh for the life of the server (FIX-148).
        }, readOnly: false, upgrade: false, presence: false, longLived: true, runMcpTicket: ticket, mcpServing: true, mcpPrincipal: actingAs);
    }

    internal static int Serve(CommandContext context, IEstateApi api, TextReader input, string root, string? actingAs, string? run, string? ticket)
    {
        using EstateService? reader = ticket is null ? null : EstateService.OpenReadOnly(root);
        var validated = ticket is null ? null : reader!.DescribeRunMcp(ticket);
        if (ticket is not null && (validated is not { } authenticated || authenticated.Binding.Run != run || authenticated.Binding.Principal != actingAs))
            return context.Fail("The run MCP binding does not match this run and acting principal, or has ended.");

        HealthResponse? health = validated is null ? null : api.Health();
        if (validated is not null && health?.BoundRun != run)
            return context.Fail("The serving runtime did not authenticate this run's MCP binding.");
        string? estate = health?.Estate;
        var directory = estate is null ? null : new RunDirectory(estate, run!);
        RunToolScope? scope = null;
        if (validated is { } bound)
        {
            string? key = bound.Run.Target("workOrder");
            var sources = RunMcpBinding.BriefOnly(bound.Run) ? RunMcpBinding.Sources(directory!, bound.Run) : [];
            scope = new RunToolScope(RunMcpBinding.BriefOnly(bound.Run), RunMcpBinding.Triage(bound.Run),
                () => reader!.DescribeRunMcp(ticket!) is not null,
                (name, arguments) => name switch
                {
                    "context_read" => Argument(arguments, "pin") is string pin && sources.Any(source => RunExposure.Text(source, "pin") == pin),
                    "record_get" => Argument(arguments, "id") is string id && (RunMcpBinding.OwnWrite(directory!, id)
                        || sources.Any(source => RunExposure.Text(source, "kind") == "record" && RunExposure.Text(source, "id") == id)),
                    "work_attempt" => Argument(arguments, "assignment") == bound.Run.Assignment,
                    "work_progress" or "work_result" => Argument(arguments, "attempt") is string attempt && RunMcpBinding.OwnWrite(directory!, attempt),
                    _ => false,
                },
                () => RunMcpBinding.ReadBrief(directory!, bound.Run),
                arguments => arguments.Count == 1 && Argument(arguments, "workOrder") is string order
                    && (string.Equals(order, key, StringComparison.OrdinalIgnoreCase)
                        || sources.Any(source => RunExposure.Text(source, "type") == "work-order" && RunExposure.Text(source, "id") == order)))
            { Device = bound.Binding.Device };
        }

        var registry = new ToolRegistry(api, actingAs)
        {
            RunScope = scope,
            SearchObserved = estate is null ? null : selection => Runtime.Search.ObservedSearches.Append(estate, run!, selection),
        };

        var server = new McpServer(registry, CommandContext.VersionText())
        {
            Subscriptions = scope is null ? new McpResourceWatch(new McpApiEventSource(api, actingAs)) : null,
            ListenSubscriptions = scope is null ? () => new McpResourceWatch(new McpApiEventSource(api, actingAs, keepListCursor: true)) : null,
        };
        context.Error.WriteLine($"vericairn mcp: serving {Path.GetFullPath(root)} ({(string.IsNullOrWhiteSpace(actingAs) ? "read-only" : "acting as " + actingAs)})");
        // The daemon tracks session presence while this transport lives. A bound run is the worker's to watch.
        using PresenceKeeper? presence = scope is null && !string.IsNullOrWhiteSpace(actingAs)
            ? KeepPresence(context, api, new PresenceRegisterRequest(actingAs, "mcp serve")) : null;
        server.RunAsync(input, context.Output, context.Error, context.CancellationToken).GetAwaiter().GetResult();
        return Clean;
    }

    private static string? Argument(JsonObject? arguments, string name) =>
        arguments?[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    /// <summary>
    /// Registers this session's presence and keeps its lease, or null when the runtime keeps none (the embedded runtime) or refuses it
    /// (a person); any other failure is told on standard error, and the session is served either way.
    /// </summary>
    private static PresenceKeeper? KeepPresence(CommandContext context, IEstateApi api, PresenceRegisterRequest request)
    {
        var keeper = new PresenceKeeper(api, request, log: message => context.Error.WriteLine("vericairn mcp: " + message));
        try
        {
            PresenceLeaseResponse registered = keeper.StartAsync(context.CancellationToken).GetAwaiter().GetResult();
            if (registered.Lease is not null)
            {
                return keeper;
            }

            // An embedded runtime keeps no presence, and a person is never tracked by a connection: neither is worth a word.
            if (registered.Problem?.Code is not ("unavailable" or "refused"))
            {
                context.Error.WriteLine("vericairn mcp: presence was not registered: " + registered.Message);
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or HttpRequestException or NotSupportedException || exception is IClientOperationFailure)
        {
            context.Error.WriteLine("vericairn mcp: presence was not registered: " + exception.Message);
        }

        keeper.Dispose();
        return null;
    }

    /// <summary>
    /// Serves a remote estate's network MCP to a local client (MCP-03): each message is forwarded to its /mcp over the paired
    /// connection, signed by this machine's device, which also signs each record a write prepares.
    /// </summary>
    private static int Bridge(CommandContext context, string named, string? actingAs)
    {
        if (!string.IsNullOrWhiteSpace(actingAs))
        {
            return context.Fail("--as names a principal of an estate on this machine; over a connection the paired device's own principal acts. Give one or the other.");
        }

        try
        {
            var connections = new RuntimeConnections();
            List<RuntimeConnection> matching = connections.Find(named) is RuntimeConnection byId
                ? [byId]
                : [.. connections.List().Where(c => string.Equals(c.EstateName, named, StringComparison.OrdinalIgnoreCase) || string.Equals(c.Estate, named, StringComparison.Ordinal))];
            if (matching.Count != 1)
            {
                return context.Fail(matching.Count == 0
                    ? $"No connection {named} on this machine; 'vericairn connections list' shows them, and 'vericairn connections add' pairs one."
                    : $"{matching.Count} connections reach {named}; name one by its id ('vericairn connections list').");
            }

            RuntimeConnection connection = matching[0];
            DeviceRequestSigner signer = connections.Signer(connection)
                ?? throw new InvalidOperationException($"This machine no longer holds the key of device {connection.Device}; pair again.");
            var utf8 = new System.Text.UTF8Encoding(false);
            Console.InputEncoding = utf8;
            Console.OutputEncoding = utf8;
            using HttpClient http = VericairnClient.SignedHttp(connection, signer);
            using var bridge = new McpBridge(http, connection.Principal, digest => signer.Sign(digest), context.Error);
            context.Error.WriteLine($"vericairn mcp: bridging to {connection.EstateName ?? connection.Estate} at {connection.Address} as device {connection.Device} of {connection.PrincipalName ?? connection.Principal}");
            // From 0.9.4 (ID-11): the bridge, this session's transport, keeps the paired device's principal present at the remote runtime.
            using VericairnClient remote = connections.Connect(connection);
            using PresenceKeeper? presence = KeepPresence(context, remote, new PresenceRegisterRequest(Label: "mcp serve over a connection"));
            bridge.RunAsync(Console.In, context.Output, context.CancellationToken).GetAwaiter().GetResult();
            return Clean;
        }
        catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or HttpRequestException) && exception is not IClientOperationFailure)
        {
            return context.Fail(exception.Message);
        }
    }
}
