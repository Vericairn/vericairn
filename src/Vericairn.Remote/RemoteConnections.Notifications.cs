// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.CompilerServices;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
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
        SaveNotificationFile(NotificationPath(connection), JsonSerializer.Serialize(preferences, ProtocolJson.Options));
    }

    /// <inheritdoc />
    public string? LoadNotificationCheckpoint(RuntimeConnection connection)
    {
        string path = NotificationCheckpointPath(connection);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <inheritdoc />
    public void SaveNotificationCheckpoint(RuntimeConnection connection, string cursor) =>
        SaveNotificationFile(NotificationCheckpointPath(connection), cursor);

    /// <inheritdoc />
    public IReadOnlyList<RemoteNotificationReceipt> LoadRecentPhoneNotifications(RuntimeConnection connection)
    {
        string path = NotificationHistoryPath(connection);
        if (!File.Exists(path)) return [];
        using StreamReader history = File.OpenText(path);
        // A key-only history cannot distinguish a replay from a recurrence.
        if (history.Peek() != '[') return [];
        return JsonSerializer.Deserialize<RemoteNotificationReceipt[]>(history.ReadToEnd(), ProtocolJson.Options) is
            { Length: <= RemoteNotificationReceipt.Limit } recent
            ? recent : throw new InvalidDataException("The phone's notification history could not be read.");
    }

    /// <inheritdoc />
    public void RememberPhoneNotification(RuntimeConnection connection, RemoteNotificationTap tap, IReadOnlyList<RemoteNotificationReceipt> recent)
    {
        SaveNotificationFile(PhoneNotificationPath, JsonSerializer.Serialize(new PhoneNotification(Binding(connection), tap), ProtocolJson.Options));
        SaveNotificationFile(NotificationHistoryPath(connection), JsonSerializer.Serialize(recent, ProtocolJson.Options));
    }

    /// <inheritdoc />
    public bool ReceivedPhoneNotification(RuntimeConnection connection, RemoteNotificationTap tap) =>
        File.Exists(PhoneNotificationPath) &&
        JsonSerializer.Deserialize<PhoneNotification>(File.ReadAllText(PhoneNotificationPath), ProtocolJson.Options) == new PhoneNotification(Binding(connection), tap);

    private static void SaveNotificationFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, content);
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
        if (keys is not IAppDeviceKeyStore appKeys || presenceKeys is not (null or IAppDeviceKeyStore))
            throw new NotSupportedException("This phone's key custody cannot clear all its local keys.");

        appKeys.RemoveAll();
        (presenceKeys as IAppDeviceKeyStore)?.RemoveAll();

        // The dedicated connections directory can contain unreadable files, and the other stores can contain orphaned account data.
        foreach (string directory in new[] { Path.Combine(HomeStorage, "connections"), observations, Path.Combine(HomeStorage, "remote-decisions"), NotificationDirectory })
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private string HomeStorage => Path.GetDirectoryName(observations)!;
    private string NotificationDirectory => Path.Combine(HomeStorage, "remote-notifications");
    private string PhoneNotificationPath => Path.Combine(NotificationDirectory, "phone-alert.json");
    private string NotificationHistoryPath(RuntimeConnection connection) => Path.Combine(NotificationDirectory, Binding(connection) + ".history");
    private string NotificationCheckpointPath(RuntimeConnection connection) => Path.Combine(NotificationDirectory, Binding(connection) + ".cursor");
    private sealed record PhoneNotification(string Binding, RemoteNotificationTap Tap);

    private string NotificationPath(RuntimeConnection connection) => Path.Combine(NotificationDirectory, Binding(connection) + ".json");
}
