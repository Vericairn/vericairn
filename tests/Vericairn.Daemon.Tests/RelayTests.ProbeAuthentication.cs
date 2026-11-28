// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.IO.Pipelines;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public partial class RelayTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task OnlyThePinnedIdentityCanAuthenticateARefusal(bool pinned, bool profile)
    {
        using var home = new Scratch(Directory.CreateTempSubdirectory("vericairn-proof-check-"));
        var keys = new FileKeyStore(home.Path);
        string device = Ulid.NewUlid().Value;
        byte[] key = keys.Create(device);
        using ECDsa runtime = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var connection = new RuntimeConnection(Ulid.NewUlid().Value, "runtime.invalid:7443", Ulid.NewUlid().Value, null,
            Base64Url.EncodeToString(runtime.ExportSubjectPublicKeyInfo()), device, Base64Url.EncodeToString(key), Ulid.NewUlid().Value, null,
            ["local-network", "relay"], "");
        var incoming = new Pipe();
        var outgoing = new Pipe();
        using var sdk = new Wire(incoming.Reader.AsStream(), outgoing.Writer.AsStream());
        using var peer = new Wire(outgoing.Reader.AsStream(), incoming.Writer.AsStream());
        string certificate = RuntimeIdentityScheme.CertificateFingerprint("Server certificate"u8);
        string client = RuntimeIdentityScheme.CertificateFingerprint("Client certificate"u8);
        const string refusal = "The peer refused the check.";

        Task answer = AnswerAsync();
        RuntimeConnectionException failure = await Assert.ThrowsAsync<RuntimeConnectionException>(() =>
            LocalNetworkTransport.ProveAsync(sdk, connection, new DeviceRequestSigner(keys, device), certificate, client, TestStop));
        await answer;

        Assert.Equal(pinned ? ConnectionStates.Denied : ConnectionStates.Unavailable, failure.State);
        Assert.Equal(pinned && profile, failure.LocalNetworkProfileRefused);
        if (pinned)
            Assert.Equal(refusal, failure.Message);
        else
            Assert.DoesNotContain(refusal, failure.Message, StringComparison.Ordinal);

        async Task AnswerAsync()
        {
            using var reader = new StreamReader(peer, leaveOpen: true);
            string request = Assert.IsType<string>(await reader.ReadLineAsync(TestStop));
            string nonce = request.Split(' ')[1].Split("nonce=", StringSplitOptions.None)[1];
            while (await reader.ReadLineAsync(TestStop) is { Length: > 0 })
            {
                // Read the request headers before returning a response.
            }

            byte[] digest = RuntimeIdentityScheme.Digest(connection.Estate, certificate, client, nonce);
            string signature = Base64Url.EncodeToString((pinned ? runtime : stranger).SignHash(digest, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            string code = profile ? RuntimeIdentityScheme.LocalNetworkProfileRefusal : "denied";
            byte[] body = JsonSerializer.SerializeToUtf8Bytes(new Problem(code, refusal, []), ProtocolJson.Options);
            byte[] head = Encoding.ASCII.GetBytes($"HTTP/1.1 401 Unauthorized\r\n{RuntimeIdentityScheme.RefusalProofHeader}: {signature}\r\nContent-Length: {body.Length}\r\n\r\n");
            await peer.WriteAsync(head, TestStop);
            await peer.WriteAsync(body, TestStop);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JoinedRelayDropOrGarbageIsUnavailable(bool garbage)
    {
        TestPrerequisites.RequireTlsCertificates();
        using var home = new Scratch(Directory.CreateTempSubdirectory("vericairn-relay-check-"));
        var keys = new FileKeyStore(home.Path);
        string device = Ulid.NewUlid().Value;
        byte[] key = keys.Create(device);
        RuntimeConnection kept = PairedRelayConnection(device, key) with
        {
            LastCurrent = new ConnectionObservation(ConnectionStates.Current, "2026-11-27T00:00:00Z", "Earlier check."),
        };

        DirectoryInfo directory = Directory.CreateDirectory(Path.Combine(home.Path, "connections"));
        File.WriteAllBytes(Path.Combine(directory.FullName, kept.Id + ".json"), JsonSerializer.SerializeToUtf8Bytes(kept, ProtocolJson.Options));
        await using var relay = new JoinedRelay(async (stream, stop) =>
        {
            // The SDK received joined and started its TLS handshake before this relay misbehaves.
            Assert.Equal(1, await stream.ReadAsync(new byte[1], stop));
            if (garbage)
                await stream.WriteAsync("This is not TLS."u8.ToArray(), stop);
        });

        var connections = new RuntimeConnections(home.Path, keys) { ConnectRelay = relay.ConnectAsync };
        var signer = new DeviceRequestSigner(keys, device);
        using var credential = new LocalNetworkCredential(signer, key);
        RuntimeConnectionException failure = await Assert.ThrowsAsync<RuntimeConnectionException>(async () =>
        {
            await using Stream stream = await LocalNetworkTransport.ConnectAsync(kept, signer, credential, TestStop, classifyRefusal: true,
                route: kept.Relay, relayConnect: relay.ConnectAsync);
        });
        Assert.Equal(ConnectionStates.Unavailable, failure.State);
        Assert.Equal("The relayed connection did not reach the paired runtime.", failure.Message);
        await AssertUnauthenticatedRelayAsync(connections, kept);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RelayFailureIsUnavailableAtTheTransport(bool proofRateLimited)
    {
        using var home = new Scratch(Directory.CreateTempSubdirectory("vericairn-relay-dial-"));
        var keys = new FileKeyStore(home.Path);
        string device = Ulid.NewUlid().Value;
        byte[] key = keys.Create(device);
        RuntimeConnection connection = PairedRelayConnection(device, key);
        var signer = new DeviceRequestSigner(keys, device);
        using var credential = new LocalNetworkCredential(signer, key);

        // Inject the parsed 429 failure at the dial seam to exercise the shared relay error handling without TLS or sockets.
        Exception unproven = proofRateLimited
            ? await CheckUnprovenResponseAsync("429 Too Many Requests")
            : new WebSocketException("A relay dial failed.");
        RuntimeConnectionException failure = await Assert.ThrowsAsync<RuntimeConnectionException>(async () =>
        {
            await using Stream stream = await LocalNetworkTransport.ConnectAsync(connection, signer, credential, TestStop, classifyRefusal: true,
                route: connection.Relay, relayConnect: (_, _) => Task.FromException<WebSocket>(unproven));
        });

        Assert.Equal(ConnectionStates.Unavailable, failure.State);
        Assert.Equal("The relayed connection did not reach the paired runtime.", failure.Message);
    }

    private static RuntimeConnection PairedRelayConnection(string device, byte[] key)
    {
        using ECDsa runtime = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa registration = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new RuntimeConnection(Ulid.NewUlid().Value, "127.0.0.1:1", Ulid.NewUlid().Value, null,
            Base64Url.EncodeToString(runtime.ExportSubjectPublicKeyInfo()), device, Base64Url.EncodeToString(key), Ulid.NewUlid().Value, null,
            ["local-network", "relay"], "")
        {
            Relay = new RelayRoute("https://relay.invalid", RelayProtocol.Issue(registration, RelayProtocol.RandomId(),
                device, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 1)),
        };
    }

    [Fact]
    public async Task JoinedRelaySplicedToAnotherRuntimeIsUnavailable()
    {
        await using LocalNetworkHarness unrelated = await LocalNetworkHarness.StartAsync(systemClock: true);
        await using var realRelay = new InProcessRelay(TimeProvider.System);
        await using LocalNetworkHarness paired = await StartRelayRuntimeAsync(realRelay);
        RuntimeConnection phone = paired.Pair(paired.Estate.BuilderId);
        await using var relay = new JoinedRelay(async (stream, stop) =>
        {
            using var tcp = new TcpClient();
            Assert.True(RuntimeConnection.TryParseAddress(unrelated.Address, out string host, out int port));
            await tcp.ConnectAsync(host, port, stop);
            await using NetworkStream upstream = tcp.GetStream();
            using var transfer = CancellationTokenSource.CreateLinkedTokenSource(stop);
            Task fromDevice = stream.CopyToAsync(upstream, transfer.Token);
            Task toDevice = upstream.CopyToAsync(stream, transfer.Token);
            await Task.WhenAny(fromDevice, toDevice);
            await transfer.CancelAsync();
            try
            {
                await Task.WhenAll(fromDevice, toDevice);
            }
            catch (Exception exception) when (exception is OperationCanceledException or IOException or WebSocketException)
            {
                // The client or the unrelated runtime ended the stream.
            }
        });

        var connections = new RuntimeConnections(paired.DeviceHome, paired.DeviceKeys) { ConnectRelay = relay.ConnectAsync };
        await AssertUnauthenticatedRelayAsync(connections, phone with { Address = "127.0.0.1:1" });
    }

    [Fact]
    public async Task RelayedRefusalFromThePinnedRuntimeIsDenied()
    {
        await using var relay = new InProcessRelay(TimeProvider.System);
        await using LocalNetworkHarness paired = await StartRelayRuntimeAsync(relay, systemClock: false);
        RuntimeConnection phone = paired.Pair(paired.Estate.BuilderId);
        // The ticket and client certificate remain valid while the runtime's clock rejects the signed request as stale.
        paired.Time.Advance(RequestSigning.MaxSkew + TimeSpan.FromMinutes(1));
        var connections = new RuntimeConnections(paired.DeviceHome, paired.DeviceKeys) { ConnectRelay = (_, _) => Task.FromResult(relay.Connect()) };
        RuntimeConnection away = phone with { Address = "127.0.0.1:1" };
        ConnectionStatus asynchronous = await connections.ProbeAsync(away, cancellationToken: TestStop);
        ConnectionStatus synchronous = connections.Probe(away);
        Assert.Equal(ConnectionStates.Denied, asynchronous.State);
        Assert.Equal(ConnectionPaths.Relayed, asynchronous.Path);
        Assert.Contains("more than five minutes", asynchronous.Message, StringComparison.Ordinal);
        Assert.Equal(asynchronous.State, synchronous.State);
        Assert.Equal(asynchronous.Message, synchronous.Message);
        Assert.Equal(synchronous.Connection.Observed, connections.Find(phone.Id)!.Observed);
    }

    private static async Task AssertUnauthenticatedRelayAsync(RuntimeConnections connections, RuntimeConnection connection)
    {
        ConnectionStatus asynchronous = await connections.ProbeAsync(connection, cancellationToken: TestStop);
        AssertUnavailable(asynchronous);
        Assert.Equal(asynchronous.Connection.Observed, connections.Find(connection.Id)!.Observed);
        ConnectionStatus synchronous = connections.Probe(connection);
        AssertUnavailable(synchronous);
        Assert.Equal(asynchronous.Message, synchronous.Message);
        Assert.Equal(synchronous.Connection.Observed, connections.Find(connection.Id)!.Observed);

        static void AssertUnavailable(ConnectionStatus status)
        {
            Assert.Equal(ConnectionStates.Unavailable, status.State);
            Assert.Equal(ConnectionPaths.Relayed, status.Path);
            Assert.Equal("The relayed connection did not reach the paired runtime.", status.Message);
        }
    }

    private static async Task<LocalNetworkHarness> StartRelayRuntimeAsync(InProcessRelay relay, bool systemClock = true)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        LocalNetworkHarness runtime = await LocalNetworkHarness.StartAsync(systemClock: systemClock,
            relay: new Uri("https://relay.invalid"), connectRelay: (_, _) => Task.FromResult(relay.Connect()),
            log: message => { if (message == "relay registration current") ready.TrySetResult(); });
        try
        {
            await ready.Task.WaitAsync(TestTiming.HangTimeout, TestStop);
            return runtime;
        }
        catch
        {
            await runtime.DisposeAsync();
            throw;
        }
    }

    private sealed class JoinedRelay(Func<RelayStream, CancellationToken, Task> joined) : IAsyncDisposable
    {
        private readonly CancellationTokenSource stopped = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        private readonly List<Task> handlers = [];

        internal Task<WebSocket> ConnectAsync(Uri _, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var incoming = new Pipe();
            var outgoing = new Pipe();
            var client = new Wire(incoming.Reader.AsStream(), outgoing.Writer.AsStream());
            var relay = new Wire(outgoing.Reader.AsStream(), incoming.Writer.AsStream());
            handlers.Add(ServeAsync(relay));
            return Task.FromResult(WebSocket.CreateFromStream(client, false, null, Timeout.InfiniteTimeSpan));
        }

        private async Task ServeAsync(Wire transport)
        {
            using WebSocket socket = WebSocket.CreateFromStream(transport, true, null, Timeout.InfiniteTimeSpan);
            Assert.Equal("join", (await RelayProtocol.ReceiveAsync(socket, stopped.Token))?.Kind);
            await RelayProtocol.SendAsync(socket, new RelayMessage("joined"), stopped.Token);
            using var stream = new RelayStream(socket);
            await joined(stream, stopped.Token);
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Task.WhenAll(handlers).WaitAsync(TestTiming.HangTimeout, TestStop);
            }
            finally
            {
                await stopped.CancelAsync();
                stopped.Dispose();
            }
        }
    }

    private sealed class Scratch(DirectoryInfo directory) : IDisposable
    {
        public string Path => directory.FullName;

        public void Dispose() => directory.Delete(recursive: true);
    }
}
