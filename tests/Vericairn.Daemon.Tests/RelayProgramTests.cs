// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Vericairn.Relay;

namespace Vericairn.Daemon.Tests;

public sealed class RelayProgramTests
{
    public static TheoryData<string[]> InvalidGatewayArguments { get; } = new()
    {
        new[] { "--mcp-gateway-domain", "gateway.invalid" },
        new[] { "--mcp-gateway-listen=127.0.0.1:443" },
        new[] { "--mcp-gateway-domain=bad_domain.invalid", "--mcp-gateway-listen=127.0.0.1:443" },
        new[] { "--mcp-gateway-domain=gateway.invalid", "--mcp-gateway-listen=localhost:443" },
        new[] { "--mcp-gateway-domain=gateway.invalid", "--mcp-gateway-listen=[::1]:0" },
        new[] { "--mcp-gateway-domain" },
        new[] { "--mcp-gateway-domain=gateway.invalid", "--mcp-gateway-listen=127.0.0.1:443", "--mcp-gateway-listen" },
    };

    [Theory]
    [MemberData(nameof(InvalidGatewayArguments))]
    public async Task InvalidGatewayFlagsRejectStartupWithOneLine(string[] flags)
    {
        string message = await StartupFailureAsync(flags);
        Assert.Contains("--mcp-gateway-domain", message, StringComparison.Ordinal);
        Assert.Contains("--mcp-gateway-listen", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OccupiedGatewayPortRejectsStartupWithOneLine()
    {
        TestPrerequisites.RequireLoopback();
        using var reservation = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        reservation.Start();
        var endpoint = (IPEndPoint)reservation.LocalEndpoint;

        string message = await StartupFailureAsync(["--mcp-gateway-domain", "gateway.invalid", $"--mcp-gateway-listen={endpoint}"]);
        Assert.Contains("public MCP gateway", message, StringComparison.Ordinal);
        Assert.Contains(endpoint.ToString(), message, StringComparison.Ordinal);
        Assert.Contains("The relay did not start.", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValidGatewayFlagsStartThePublicListenerOnTheSelectedEndpoint()
    {
        TestPrerequisites.RequireLoopback();
        IPEndPoint endpoint;
        using (var reservation = new TcpListener(IPAddress.Loopback, 0))
        {
            reservation.Start();
            endpoint = (IPEndPoint)reservation.LocalEndpoint;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        CancellationToken stop = deadline.Token;
        using Process relay = StartRelay(["--mcp-gateway-domain", "gateway.invalid", $"--mcp-gateway-listen={endpoint}"]);
        try
        {
            Task<string> errors = relay.StandardError.ReadToEndAsync(stop);
            string? line;
            do
            {
                line = await relay.StandardOutput.ReadLineAsync(stop);
            } while (line is not null && !line.Contains("Application started", StringComparison.Ordinal));

            if (line is null)
            {
                Assert.Fail($"The relay exited during startup. {await errors}");
            }

            await ExpectNonTlsConnectionClosedAsync(endpoint, stop);
        }
        finally
        {
            await StopRelayAsync(relay);
        }
    }

    [Fact]
    public async Task GatewayListenerStartsAndServicesConnectionsOnItsPublicSocket()
    {
        TestPrerequisites.RequireLoopback();
        var server = new RelayServer(TimeProvider.System, gatewayDomain: "gateway.invalid");
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        using var listener = new GatewayListener(socket, server, NullLogger<GatewayListener>.Instance);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        CancellationToken stop = deadline.Token;
        await listener.StartAsync(stop);
        try
        {
            var endpoint = (IPEndPoint)socket.LocalEndpoint;
            await ExpectNonTlsConnectionClosedAsync(endpoint, stop);
        }
        finally
        {
            await listener.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task GatewayAcceptRetriesSocketErrorsAndReturnsTheNextClient()
    {
        using var client = new TcpClient();
        var logger = new AcceptLogger();
        int attempts = 0;
        ValueTask<TcpClient> Accept(CancellationToken _) => ++attempts switch
        {
            1 => ValueTask.FromException<TcpClient>(new SocketException((int)SocketError.ConnectionAborted)),
            2 => ValueTask.FromException<TcpClient>(new SocketException((int)SocketError.TooManyOpenSockets)),
            _ => ValueTask.FromResult(client),
        };

        Assert.Same(client, await GatewayListener.AcceptWithRetryAsync(Accept, logger, TestContext.Current.CancellationToken));
        Assert.Equal(3, attempts);
        Assert.Collection(logger.Warnings,
            warning => Assert.Contains(nameof(SocketError.ConnectionAborted), warning, StringComparison.Ordinal),
            warning => Assert.Contains(nameof(SocketError.TooManyOpenSockets), warning, StringComparison.Ordinal));
    }

    private static async Task<string> StartupFailureAsync(string[] flags)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        CancellationToken stop = deadline.Token;
        using Process relay = StartRelay(flags);
        try
        {
            Task<string> output = relay.StandardOutput.ReadToEndAsync(stop);
            Task<string> errors = relay.StandardError.ReadToEndAsync(stop);
            await relay.WaitForExitAsync(stop);
            Assert.Empty(await output);
            using var lines = new StringReader(await errors);
            string message = Assert.IsType<string>(lines.ReadLine());
            Assert.Null(lines.ReadLine());
            Assert.Equal(2, relay.ExitCode);
            return message;
        }
        finally
        {
            await StopRelayAsync(relay);
        }
    }

    private static Process StartRelay(string[] flags)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        start.Environment["DOTNET_HOSTBUILDER__RELOADCONFIGONCHANGE"] = "false";
        start.Environment["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information";
        start.ArgumentList.Add(typeof(RelayServer).Assembly.Location);
        start.ArgumentList.Add("--urls=http://127.0.0.1:0");
        foreach (string flag in flags)
        {
            start.ArgumentList.Add(flag);
        }

        return Assert.IsType<Process>(Process.Start(start));
    }

    private static async Task StopRelayAsync(Process relay)
    {
        if (!relay.HasExited)
        {
            try
            {
                relay.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (relay.HasExited)
            {
            }
            await relay.WaitForExitAsync(CancellationToken.None);
        }
    }

    private static async Task ExpectNonTlsConnectionClosedAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(endpoint, cancellationToken);
        using NetworkStream stream = client.GetStream();
        await stream.WriteAsync("hello"u8.ToArray(), cancellationToken);
        Assert.Equal(0, await stream.ReadAsync(new byte[1], cancellationToken));
    }

    private sealed class AcceptLogger : ILogger
    {
        internal List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Warnings.Add(formatter(state, exception));
    }
}
