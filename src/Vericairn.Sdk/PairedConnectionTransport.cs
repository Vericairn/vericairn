// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using Vericairn.Protocol;

namespace Vericairn.Sdk;

/// <summary>Chooses a path before an API request can be sent. A refusal limited to the local-network profile can fall through to the relay.</summary>
internal sealed class PairedConnectionTransport(RuntimeConnection connection, TimeProvider clock, TimeSpan timeout, Func<RelayRoute?>? readKeptRoute = null)
{
    private readonly TimeSpan directBudget = timeout == Timeout.InfiniteTimeSpan ? TimeSpan.FromSeconds(2)
        : TimeSpan.FromTicks(Math.Min(TimeSpan.FromSeconds(2).Ticks, timeout.Ticks / 3));
    private readonly bool relayAllowed = connection.Profiles.Contains("relay", StringComparer.Ordinal);
    private RelayRoute? route = connection.Relay;
    private string? path;

    internal string? Path => Volatile.Read(ref path);

    internal RelayRoute? Route => Volatile.Read(ref route);

    internal bool NeedsTicket
    {
        get
        {
            RelayRoute? candidate = Route;
            DateTimeOffset now = clock.GetUtcNow();
            return relayAllowed
                && (!Usable(candidate, now.ToUnixTimeSeconds()) || RuntimeConnection.RelayRefreshDue(candidate!.Ticket, now));
        }
    }

    internal bool Accept(RelayRoute? candidate)
    {
        if (!Usable(candidate, clock.GetUtcNow().ToUnixTimeSeconds())) return false;
        RelayRoute? prior;
        do
        {
            prior = Route;
            if (!ReferenceEquals(RuntimeConnection.NewerRelayRoute(prior, candidate), candidate)) return false;
        }
        while (!ReferenceEquals(Interlocked.CompareExchange(ref route, candidate, prior), prior));
        return true;
    }

    internal async ValueTask<Stream> ConnectAsync(Func<RelayRoute?, CancellationToken, ValueTask<Stream>> connect, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Volatile.Write(ref path, ConnectionPaths.Direct);
        if (relayAllowed)
            Accept(readKeptRoute?.Invoke());
        if (!relayAllowed || Route is null)
        {
            return await connect(null, cancellationToken).ConfigureAwait(false);
        }

        RelayRoute? candidate;
        RuntimeConnectionException? clockDiagnostic = null;
        using (var limit = new CancellationTokenSource(directBudget, clock))
        using (var direct = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token))
        {
            try
            {
                return await connect(null, direct.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
                (IsLocalNetworkProfileRefusal(exception)
                    || exception is SocketException or IOException or RuntimeConnectionException { State: ConnectionStates.Unavailable }
                    || exception is OperationCanceledException && limit.IsCancellationRequested))
            {
                // No API request has been dispatched. Only a usable relay route can replace a proven profile refusal.
                cancellationToken.ThrowIfCancellationRequested();
                candidate = Route;
                if (!Usable(candidate, clock.GetUtcNow().ToUnixTimeSeconds()))
                {
                    if (IsLocalNetworkProfileRefusal(exception)
                        || exception is RuntimeConnectionException { ProofRateLimited: true } or RuntimeConnectionException { ClockDiagnostic: true }) throw;

                    Volatile.Write(ref path, ConnectionPaths.Relayed);
                    throw new IOException("The kept relay ticket is unavailable or expired. Connect directly to renew it.");
                }

                if (exception is RuntimeConnectionException { ClockDiagnostic: true } diagnostic)
                    clockDiagnostic = diagnostic;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        Volatile.Write(ref path, ConnectionPaths.Relayed);
        try
        {
            return await connect(candidate, cancellationToken).ConfigureAwait(false);
        }
        catch (RuntimeConnectionException exception) when (clockDiagnostic is not null && !cancellationToken.IsCancellationRequested
            && exception.State == ConnectionStates.Unavailable)
        {
            // An unproven relay answer cannot supersede the diagnostic from the direct connection.
            Volatile.Write(ref path, ConnectionPaths.Direct);
            ExceptionDispatchInfo.Throw(clockDiagnostic);
            throw;
        }
    }

    private static bool IsLocalNetworkProfileRefusal(Exception exception) =>
        exception is RuntimeConnectionException { LocalNetworkProfileRefused: true }
            or ClientRefusedException { InnerException: RuntimeConnectionException { LocalNetworkProfileRefused: true } };

    private bool Usable(RelayRoute? candidate, long validThrough) =>
        candidate is { Ticket: { } ticket } && ticket.Device == connection.Device && ticket.Expires > validThrough
        && RelayProtocol.IsId(ticket.Address) && RelayProtocol.TryUrl(candidate.Url, out _);
}
