// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Threading;
using Vericairn.Sdk;

namespace Vericairn.Remote;

public sealed partial class RemoteViewModel
{
    private static readonly TimeSpan FreshnessLimit = TimeSpan.FromMinutes(1);
    private bool refreshOnReady;

    internal void ResumeConnection()
    {
        RefreshFreshness();
        ObserveNotificationClockChange();
        if (Selected is null || Pairing || (Busy && ConnectionState == ConnectionStates.Connecting)) return;
        refreshOnReady = true;
        RefreshConnectionWhenReady();
    }

    private void RefreshConnectionWhenReady()
    {
        if (!refreshOnReady || Busy || Pairing) return;
        refreshOnReady = false;
        RefreshCommand.Execute(null);
    }

    private void ScheduleConnectionRefresh()
    {
        if (refreshOnReady) Dispatcher.UIThread.Post(RefreshConnectionWhenReady);
    }

    private async Task<ConnectionStatus> ProbeConnectionAsync(RemoteEstate estate)
    {
        ConnectionStatus status = await connections.ProbeAsync(estate.Connection, CancellationToken.None).ConfigureAwait(true);
        estate.Connection = status.Connection;
        estate.LastConnectionCheck = status.State is ConnectionStates.Current or ConnectionStates.Partial ? clock.GetUtcNow() : null;
        return status;
    }

    private bool IsFresh(DateTimeOffset? at)
    {
        if (at is not DateTimeOffset observed) return false;
        TimeSpan age = clock.GetUtcNow() - observed;
        return age >= TimeSpan.Zero && age < FreshnessLimit;
    }

    private bool ConnectionCheckExpired(RemoteEstate estate, string state) =>
        state is ConnectionStates.Current or ConnectionStates.Partial && !IsFresh(estate.LastConnectionCheck);

    private bool HomeObservationIsFresh(RemoteEstate estate) => estate.Current && IsFresh(estate.HomeReadAt);

    private void ShowHomeFreshness(RemoteEstate? estate)
    {
        if (estate?.Observation is not { } observation)
        {
            Freshness = "not observed yet";
            return;
        }
        Freshness = HomeObservationIsFresh(estate) ? $"current as of {observation.AsOf}" :
            $"cached from {observation.AsOf}; refresh before relying on it";
    }
}
