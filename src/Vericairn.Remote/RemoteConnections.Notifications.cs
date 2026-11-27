// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.CompilerServices;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Sdk;

namespace Vericairn.Remote;

public sealed partial class LocalNetworkConnections
{
    /// <inheritdoc />
    public async IAsyncEnumerable<EventStreamItem> WatchNotificationsAsync(RuntimeConnection connection, string? after,
        IReadOnlyList<string> categories, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using VericairnClient client = store.Connect(connection);
        await foreach (EventStreamItem item in client.WatchRemoteNotificationsAsync(after, connection.Principal, categories, cancellationToken)
            .ConfigureAwait(false))
        {
            yield return item;
        }
    }

    /// <inheritdoc />
    public RemoteNotificationPreferences LoadNotificationPreferences(RuntimeConnection connection)
    {
        string path = NotificationPath(connection);
        if (!File.Exists(path)) return RemoteNotificationPreferences.Default;
        return JsonSerializer.Deserialize<RemoteNotificationPreferences>(File.ReadAllText(path), ProtocolJson.Options) is { Valid: true } saved
            ? saved
            : throw new InvalidDataException("Notification preferences could not be read.");
    }

    /// <inheritdoc />
    public void SaveNotificationPreferences(RuntimeConnection connection, RemoteNotificationPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (!preferences.Valid) throw new ArgumentException("Notification preferences are invalid.", nameof(preferences));
        string path = NotificationPath(connection);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(preferences, ProtocolJson.Options));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    /// <inheritdoc />
    public void SignOut()
    {
        foreach (RuntimeConnection connection in store.List())
        {
            keys.Remove(connection.Device);
            if (connection.PresenceDevice is string device) presenceKeys?.Remove(device);
            store.Remove(connection.Id);
        }

        // Include orphaned cache bindings from any older connection replaced during pairing.
        foreach (string directory in new[] { observations, Path.Combine(HomeStorage, "remote-decisions"), NotificationDirectory })
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private string HomeStorage => Path.GetDirectoryName(observations)!;
    private string NotificationDirectory => Path.Combine(HomeStorage, "remote-notifications");
    private string NotificationPath(RuntimeConnection connection) => Path.Combine(NotificationDirectory, Binding(connection) + ".json");
}
