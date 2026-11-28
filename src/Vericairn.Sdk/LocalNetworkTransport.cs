// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Vericairn.Protocol;

namespace Vericairn.Sdk;

/// <summary>
/// A connection to a runtime on the local network: TCP to the address, mutual TLS with the device's credential, and then, before
/// any other request, the runtime identity's proof over the certificate this handshake showed. A connection whose proof fails is
/// closed with nothing else sent.
/// </summary>
internal static class LocalNetworkTransport
{
    /// <summary>
    /// The chain policy of every TLS handshake the SDK makes with a runtime: nothing is fetched to build a chain and no revocation is
    /// checked, since the certificate is accepted by its fingerprint and the runtime identity's proof, never by a chain.
    /// </summary>
    public static X509ChainPolicy OfflineChainPolicy() => new() { DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck };

    public static async ValueTask<Stream> ConnectAsync(RuntimeConnection connection, IRequestSigner signer, LocalNetworkCredential credential, CancellationToken cancellationToken, bool classifyRefusal = false,
        LocalNetworkTls.Platform? platform = null, RelayRoute? route = null, Func<Uri, CancellationToken, Task<WebSocket>>? relayConnect = null, PairedRuntimeClock? clock = null)
    {
        LocalNetworkTls.Platform tlsPlatform = platform ?? LocalNetworkTls.Current;
        Stream? transport = null;
        SslStream? tls = null;
        TlsScreenStream? screen = null;
        X509Certificate2? own = null;
        try
        {
            transport = route is null
                ? await ConnectDirectAsync(connection, cancellationToken).ConfigureAwait(false)
                : await ConnectRelayAsync(connection, route, relayConnect, cancellationToken).ConfigureAwait(false);
            // The screen refuses a runtime certificate that names an address to fetch before this machine's TLS reads it.
            screen = new TlsScreenStream(transport);
            tls = new SslStream(screen, leaveInnerStreamOpen: false);
            own = credential.Current();
            byte[]? presented = null;
            // Any certificate completes the handshake: the runtime identity's proof that follows decides whether it is the runtime's.
            SslClientAuthenticationOptions options = LocalNetworkTls.ClientOptions(tlsPlatform, (_, certificate, _, _) =>
            {
                presented = certificate?.GetRawCertData();
                return certificate is not null;
            }, own);
            await LocalNetworkTls.AuthenticateAsync(tls, options, tlsPlatform, cancellationToken).ConfigureAwait(false);
            await ProveAsync(tls, connection, signer, RuntimeIdentityScheme.CertificateFingerprint(presented ?? []), RuntimeIdentityScheme.CertificateFingerprint(own.RawData), clock, cancellationToken, own).ConfigureAwait(false);
            return tls;
        }
        catch (Exception exception)
        {
            if (tls is not null)
            {
                await tls.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                transport?.Dispose();
            }

            if (exception is AuthenticationException && screen?.RefusedPeer != true && clock is not null && own is not null
                && LocalCredentialClockProblem(own, clock.LocalNow) is string problem)
                throw new ClientRefusedException(problem, exception);

            if (classifyRefusal && (screen?.RefusedPeer == true || exception is AuthenticationException or RuntimeConnectionException))
                throw new ClientRefusedException(exception.Message, exception);
            throw;
        }
    }

    private static async Task<Stream> ConnectDirectAsync(RuntimeConnection connection, CancellationToken cancellationToken)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(connection.Host, connection.Port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task<Stream> ConnectRelayAsync(RuntimeConnection connection, RelayRoute route, Func<Uri, CancellationToken, Task<WebSocket>>? connect, CancellationToken cancellationToken)
    {
        if (!RelayProtocol.TryUrl(route.Url, out Uri? url) || route.Ticket.Device != connection.Device)
        {
            throw new RuntimeConnectionException("The runtime's relay route is unavailable for this device.");
        }

        WebSocket socket = connect is null
            ? await RelayProtocol.ConnectAsync(url!, cancellationToken).ConfigureAwait(false)
            : await connect(url!, cancellationToken).ConfigureAwait(false);
        try
        {
            await RelayProtocol.SendAsync(socket, new("join", Ticket: route.Ticket), cancellationToken).ConfigureAwait(false);
            if (await RelayProtocol.ReceiveAsync(socket, cancellationToken).ConfigureAwait(false) is not { Kind: "joined" })
            {
                throw new RuntimeConnectionException("The relay refused the ticket or the runtime is unavailable.");
            }

            return new RelayStream(socket);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Asks for the runtime identity's proof of this connection's certificates with a fresh nonce, and verifies it with the pinned identity.</summary>
    internal static async Task ProveAsync(Stream tls, RuntimeConnection connection, IRequestSigner signer, string certificate, string client,
        PairedRuntimeClock? clock, CancellationToken cancellationToken, X509Certificate2? own = null)
    {
        string nonce = PairingProtocol.NewNonce();
        var (status, body, date, closed) = await RequestProofAsync(nonce, clock?.Now ?? DateTimeOffset.UtcNow).ConfigureAwait(false);
        // Use the provisional date only for a new read-only proof on this same TLS connection. Trust it for subsequent
        // requests only once the pinned identity proves this connection's certificates and fresh nonce.
        if (clock is not null && status == 401 && date is { } provisional && !closed)
        {
            nonce = PairingProtocol.NewNonce();
            (status, body, date, _) = await RequestProofAsync(nonce, provisional).ConfigureAwait(false);
        }
        if (status == 401)
        {
            // A refusal's Date is unproven. Use it only to explain a likely time failure when it also puts this
            // connection's credential outside the runtime's acceptance window.
            if (clock is not null && own is not null)
            {
                DateTimeOffset phone = clock.LocalNow;
                if (date is { } reported)
                {
                    TimeSpan outside = OutsideCredentialValidity(own, reported);
                    TimeSpan difference = phone - reported;
                    if ((outside < -RequestSigning.MaxSkew || outside > TimeSpan.Zero) && difference.Duration() > TimeSpan.FromMinutes(10))
                    {
                        string direction = difference > TimeSpan.Zero ? "ahead of" : "behind";
                        throw new RuntimeConnectionException(ConnectionStates.Denied,
                            $"The phone's clock may be wrong. It appears to be about {ApproximateDuration(difference)} {direction} the time reported by the connection that refused it. Check the phone and runtime clocks.");
                    }
                }
                if (LocalCredentialClockProblem(own, phone) is string problem)
                    throw new RuntimeConnectionException(ConnectionStates.Denied, problem);
            }

            throw new RuntimeConnectionException(ConnectionStates.Denied, RawHttp.ProblemOf(body)?.Message ?? $"The runtime at {connection.Address} refused device {signer.DeviceId}.");
        }

        if (status != 200)
        {
            throw new RuntimeConnectionException(ConnectionStates.Unavailable, $"The runtime at {connection.Address} answered {status} instead of proving its identity{(RawHttp.ProblemOf(body)?.Message is string said ? ": " + said : ".")}");
        }

        RuntimeIdentityProof? proof;
        try
        {
            proof = JsonSerializer.Deserialize<RuntimeIdentityProof>(body, ProtocolJson.Options);
        }
        catch (JsonException)
        {
            proof = null;
        }

        if (!RuntimeIdentityScheme.Verify(proof, connection.Identity, connection.Estate, certificate, client, nonce))
        {
            throw new RuntimeConnectionException(ConnectionStates.Unavailable, $"What answered at {connection.Address} did not prove the runtime identity this device paired with ({RuntimeIdentityScheme.Fingerprint(connection.Identity)}) for the certificate it presented, so nothing else was sent to it. If the runtime replaced its identity, this device pairs again.");
        }

        if (clock is not null)
        {
            if (date is not { } observed)
                throw new RuntimeConnectionException(ConnectionStates.Unavailable, "The paired runtime did not supply its current time.");
            clock.Observe(observed);
        }

        async Task<(int Status, byte[] Body, DateTimeOffset? Date, bool Closed)> RequestProofAsync(string requestNonce, DateTimeOffset at)
        {
            string target = RuntimeIdentityScheme.Path + "?nonce=" + requestNonce + (clock is null ? "" : "&clock=1");
            string signedAt = RequestSigning.FormatTime(at);
            // The proof request is signed as on loopback. Once the runtime proves its identity, the other requests bind to it.
            string signature = Base64Url.EncodeToString(signer.Sign(RequestSigning.Digest("GET", target, signedAt, [])));
            string request = $"GET {target} HTTP/1.1\r\nHost: {connection.Address}\r\n{RequestSigning.DeviceHeader}: {signer.DeviceId}\r\n{RequestSigning.SignedAtHeader}: {signedAt}\r\n{RequestSigning.SignatureHeader}: {signature}\r\n\r\n";
            await tls.WriteAsync(Encoding.ASCII.GetBytes(request), cancellationToken).ConfigureAwait(false);
            await tls.FlushAsync(cancellationToken).ConfigureAwait(false);
            return await RawHttp.ReadDatedResponseAsync(tls, cancellationToken).ConfigureAwait(false);
        }
    }

    private static string? LocalCredentialClockProblem(X509Certificate2 credential, DateTimeOffset phone)
    {
        TimeSpan outside = OutsideCredentialValidity(credential, phone);
        if (outside == TimeSpan.Zero) return null;
        string boundary = outside < TimeSpan.Zero ? "before its TLS credential becomes valid" : "after its TLS credential expires";
        return $"The phone's clock may be wrong. It shows a time about {ApproximateDuration(outside)} {boundary}. Check the phone and runtime clocks.";
    }

    private static TimeSpan OutsideCredentialValidity(X509Certificate2 credential, DateTimeOffset at)
    {
        DateTimeOffset begins = new(credential.NotBefore.ToUniversalTime());
        DateTimeOffset ends = new(credential.NotAfter.ToUniversalTime());
        if (at < begins) return at - begins;
        return at > ends ? at - ends : TimeSpan.Zero;
    }

    private static string ApproximateDuration(TimeSpan difference)
    {
        TimeSpan magnitude = difference.Duration();
        if (magnitude.TotalHours >= 2) return FormattableString.Invariant($"{magnitude.TotalHours:0.#} hours");
        if (magnitude.TotalMinutes >= 2) return FormattableString.Invariant($"{magnitude.TotalMinutes:0} minutes");
        return FormattableString.Invariant($"{Math.Max(1, magnitude.TotalSeconds):0} seconds");
    }
}
