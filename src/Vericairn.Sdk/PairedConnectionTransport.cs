// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net.Sockets;
using Vericairn.Protocol;

namespace Vericairn.Sdk;

/// <summary>Chooses a path before an API request can be sent. A refusal by the paired runtime is final for this attempt.</summary>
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

        using (var limit = new CancellationTokenSource(directBudget, clock))
        using (var direct = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token))
        {
            try
            {
                return await connect(null, direct.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
                (exception is SocketException or IOException or RuntimeConnectionException { State: ConnectionStates.Unavailable }
                    || exception is OperationCanceledException && limit.IsCancellationRequested))
            {
                // The local address did not reach the pinned runtime. No API request has been dispatched.
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        Volatile.Write(ref path, ConnectionPaths.Relayed);
        RelayRoute? candidate = Route;
        if (!Usable(candidate, clock.GetUtcNow().ToUnixTimeSeconds()))
            throw new IOException("The kept relay ticket is unavailable or expired. Connect directly to renew it.");
        return await connect(candidate, cancellationToken).ConfigureAwait(false);
    }

    private bool Usable(RelayRoute? candidate, long validThrough) =>
        candidate is { Ticket: { } ticket } && ticket.Device == connection.Device && ticket.Expires > validThrough
        && RelayProtocol.IsId(ticket.Address) && RelayProtocol.TryUrl(candidate.Url, out _);
}
