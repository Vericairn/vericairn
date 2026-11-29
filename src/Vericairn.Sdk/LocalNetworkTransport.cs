// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Globalization;
using System.Net;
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
/// A direct or relayed connection to a paired runtime: mutual TLS with the device's credential and then, before any API request,
/// the runtime identity's proof over both certificates from that handshake. A connection whose proof fails is closed.
/// </summary>
internal static class LocalNetworkTransport
{
    internal const string RelayedUnavailable = "The relayed connection did not reach the paired runtime.";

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
            await ProveAsync(tls, connection, signer, RuntimeIdentityScheme.CertificateFingerprint(presented ?? []),
                RuntimeIdentityScheme.CertificateFingerprint(own.RawData), clock, cancellationToken, own, relayed: route is not null).ConfigureAwait(false);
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

            if (exception is RuntimeConnectionException { State: ConnectionStates.Denied })
            {
                if (classifyRefusal)
                    throw new ClientRefusedException(exception.Message, exception);
                throw;
            }

            // The peer had not proven its identity. Do not pass relay-supplied errors or HTTP text to the caller.
            if (route is not null && exception is (IOException or SocketException or WebSocketException or HttpRequestException
                or AuthenticationException or RuntimeConnectionException or JsonException))
            {
                throw new RuntimeConnectionException(ConnectionStates.Unavailable, RelayedUnavailable);
            }

            if (exception is AuthenticationException && screen?.RefusedPeer != true && clock is not null && own is not null
                && LocalCredentialClockProblem(own, clock.LocalNow) is string problem)
                throw new RuntimeConnectionException(problem, exception) { ClockDiagnostic = true };

            if (screen?.RefusedPeer == true || exception is AuthenticationException)
                throw new RuntimeConnectionException(ConnectionStates.Unavailable, exception.Message);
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
        if (!RelayProtocol.TryUrl(route.Url, out Uri? url) || route.Ticket?.Device != connection.Device)
        {
            throw new IOException("The runtime's relay route is unavailable for this device.");
        }

        WebSocket socket = connect is null
            ? await RelayProtocol.ConnectAsync(url!, cancellationToken).ConfigureAwait(false)
            : await connect(url!, cancellationToken).ConfigureAwait(false);
        try
        {
            await RelayProtocol.SendAsync(socket, new("join", Ticket: route.Ticket), cancellationToken).ConfigureAwait(false);
            if (await RelayProtocol.ReceiveAsync(socket, cancellationToken).ConfigureAwait(false) is not { Kind: "joined" })
            {
                throw new IOException("The relay refused the ticket or the runtime is unavailable.");
            }

            return new RelayStream(socket);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Asks for a proof over this connection's certificates and a fresh nonce, verified with the pinned identity.</summary>
    internal static Task ProveAsync(Stream tls, RuntimeConnection connection, IRequestSigner signer, string certificate, string client,
        CancellationToken cancellationToken) => ProveAsync(tls, connection, signer, certificate, client, null, cancellationToken);

    internal static async Task ProveAsync(Stream tls, RuntimeConnection connection, IRequestSigner signer, string certificate, string client,
        PairedRuntimeClock? clock, CancellationToken cancellationToken, X509Certificate2? own = null, bool relayed = false)
    {
        string nonce = PairingProtocol.NewNonce();
        var (status, body, refusalProof, date, closed) = await RequestProofAsync(nonce, clock?.Now ?? DateTimeOffset.UtcNow).ConfigureAwait(false);
        // A timestamp on an open 401 can be used only for one new read-only proof on the same connection. A relay
        // refusal must prove its identity first. Direct clients also support older runtimes without refusal proofs.
        if (clock is not null && status == 401 && date is { } provisional && !closed
            && (refusalProof is null ? !relayed : VerifiesRefusal(refusalProof, nonce)))
        {
            nonce = PairingProtocol.NewNonce();
            (status, body, refusalProof, date, _) = await RequestProofAsync(nonce, provisional).ConfigureAwait(false);
        }

        if (status == (int)HttpStatusCode.TooManyRequests)
        {
            throw new RuntimeConnectionException(ConnectionStates.Unavailable, "The peer answered the identity proof request with a rate limit (HTTP 429). Wait a few seconds and retry.")
            {
                ProofRateLimited = true,
            };
        }

        if (status == 401)
        {
            bool verified = refusalProof is not null && VerifiesRefusal(refusalProof, nonce);
            string? clockProblem = (verified || !relayed) && clock is not null && own is not null
                ? RefusalClockProblem(own, clock.LocalNow, date)
                : null;
            if (!verified)
            {
                // A direct peer's Date can explain a credential-time mismatch. Its refusal and text are unauthenticated.
                if (clockProblem is not null)
                    throw new RuntimeConnectionException(ConnectionStates.Unavailable, clockProblem) { ClockDiagnostic = true };

                throw new RuntimeConnectionException(ConnectionStates.Unavailable, $"The runtime at {connection.Address} refused this device without proving its identity. The device may be revoked, or the runtime may be older than 0.9.5 and should be upgraded.");
            }

            Problem? refusal = RawHttp.ProblemOf(body);
            throw new RuntimeConnectionException(ConnectionStates.Denied, clockProblem ?? refusal?.Message ?? $"The runtime at {connection.Address} refused device {signer.DeviceId}.")
            {
                LocalNetworkProfileRefused = refusal?.Code == RuntimeIdentityScheme.LocalNetworkProfileRefusal,
            };
        }

        RuntimeIdentityProof? proof = null;
        try
        {
            if (status == 200)
                proof = JsonSerializer.Deserialize<RuntimeIdentityProof>(body, ProtocolJson.Options);
        }
        catch (JsonException)
        {
            // An unreadable proof cannot establish the runtime identity.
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

        bool VerifiesRefusal(string signature, string requestNonce) => RuntimeIdentityScheme.Verify(
            new RuntimeIdentityProof(connection.Estate, connection.Identity, certificate, client, requestNonce, signature),
            connection.Identity, connection.Estate, certificate, client, requestNonce);

        async Task<(int Status, byte[] Body, string? RefusalProof, DateTimeOffset? Date, bool Closed)> RequestProofAsync(string requestNonce, DateTimeOffset at)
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

    private static string? RefusalClockProblem(X509Certificate2 credential, DateTimeOffset phone, DateTimeOffset? date)
    {
        if (date is { } reported)
        {
            TimeSpan outside = OutsideCredentialValidity(credential, reported);
            TimeSpan difference = phone - reported;
            if ((outside < -RequestSigning.MaxSkew || outside > TimeSpan.Zero) && difference.Duration() > TimeSpan.FromMinutes(10))
            {
                string direction = difference > TimeSpan.Zero ? "ahead of" : "behind";
                return $"The phone's clock may be wrong. It appears to be about {ApproximateDuration(difference)} {direction} the time reported by the connection that refused it. Check the phone and runtime clocks.";
            }
        }

        return LocalCredentialClockProblem(credential, phone);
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
