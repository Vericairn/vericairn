// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net.Sockets;
using Vericairn.Protocol;

namespace Vericairn.Sdk;

/// <summary>Chooses a path before an API request can be sent. A refusal by the paired runtime is final for this attempt.</summary>
internal sealed class PairedConnectionTransport(RuntimeConnection connection, TimeProvider clock, TimeSpan timeout)
{
    private readonly TimeSpan directBudget = timeout == Timeout.InfiniteTimeSpan ? TimeSpan.FromSeconds(2)
        : TimeSpan.FromTicks(Math.Min(TimeSpan.FromSeconds(2).Ticks, timeout.Ticks / 3));
    private RelayRoute? route = connection.Relay;
    private string? path;

    internal string? Path => Volatile.Read(ref path);

    internal RelayRoute? Route
    {
        get => Volatile.Read(ref route);
        set => Volatile.Write(ref route, value);
    }

    internal bool NeedsTicket => connection.Profiles.Contains("relay", StringComparer.Ordinal)
        && (!Usable(Route, clock.GetUtcNow().ToUnixTimeSeconds())
            || (connection with { Relay = Route }).RelayRefreshDue(clock.GetUtcNow()));

    internal bool Accept(RelayRoute? candidate)
    {
        if (!Usable(candidate, clock.GetUtcNow().ToUnixTimeSeconds())) return false;
        Route = candidate;
        return true;
    }

    internal async ValueTask<Stream> ConnectAsync(Func<RelayRoute?, CancellationToken, ValueTask<Stream>> connect, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RelayRoute? candidate = Route;
        Volatile.Write(ref path, ConnectionPaths.Direct);
        if (!connection.Profiles.Contains("relay", StringComparer.Ordinal) || candidate is null)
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
                (exception is SocketException or IOException || exception is OperationCanceledException && limit.IsCancellationRequested))
            {
                // A route to the local address could not be opened. No API request has been dispatched.
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        Volatile.Write(ref path, ConnectionPaths.Relayed);
        if (!Usable(candidate, clock.GetUtcNow().ToUnixTimeSeconds()))
            throw new IOException("The kept relay ticket is unavailable or expired. Connect directly to renew it.");
        return await connect(candidate, cancellationToken).ConfigureAwait(false);
    }

    private bool Usable(RelayRoute? candidate, long validThrough) =>
        candidate is { Ticket: { } ticket } && ticket.Device == connection.Device && ticket.Expires > validThrough
        && RelayProtocol.IsId(ticket.Address) && RelayProtocol.TryUrl(candidate.Url, out _);
}
