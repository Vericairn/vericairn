// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Sdk;

namespace Vericairn.Remote;

public sealed partial class LocalNetworkConnections
{
    /// <inheritdoc />
    public IAsyncEnumerable<EventStreamItem> WatchNotificationsAsync(IEstateApi client, RuntimeConnection connection, string? after,
        IReadOnlyList<string> categories, CancellationToken cancellationToken) =>
        WatchNotificationsAsync(client, connection, after, categories, observe: null, cancellationToken);

    /// <inheritdoc />
    public IAsyncEnumerable<EventStreamItem> WatchNotificationsAsync(IEstateApi client, RuntimeConnection connection, string? after,
        IReadOnlyList<string> categories, Action<RemoteNotificationStreamState, int, string>? observe, CancellationToken cancellationToken)
    {
        if (client is not VericairnClient paired)
            throw new NotSupportedException("This connection cannot follow notifications.");
        return paired.WatchRemoteNotificationsAsync(after, connection.Principal, categories,
            observe is null ? null : (state, attempt, reason) => observe(state switch
            {
                EventStreamConnectionState.Connecting => RemoteNotificationStreamState.Connecting,
                EventStreamConnectionState.Connected => RemoteNotificationStreamState.Connected,
                EventStreamConnectionState.Lost => RemoteNotificationStreamState.Lost,
                EventStreamConnectionState.Retrying => RemoteNotificationStreamState.Retrying,
                EventStreamConnectionState.Resumed => RemoteNotificationStreamState.Resumed,
                _ => throw new ArgumentOutOfRangeException(nameof(state)),
            }, attempt, reason), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> PhoneNotificationIsCurrentAsync(IEstateApi client, RuntimeConnection connection, string key, string occurrence,
        CancellationToken cancellationToken)
    {
        if (client is not VericairnClient paired)
            throw new NotSupportedException("This connection cannot check notifications.");
        EventEnvelope? current = await paired.CurrentRemoteNoticeAsync(key, occurrence, connection.Principal, cancellationToken).ConfigureAwait(false);
        return current is not null && current.To == connection.Principal && current.Key == key && current.Occurrence == occurrence;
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
    public IReadOnlyList<RemotePendingPhoneAlert> LoadPendingPhoneAlerts(RuntimeConnection connection)
    {
        string path = NotificationPendingPath(connection);
        if (!File.Exists(path)) return [];
        RemotePendingPhoneAlert[]? saved = JsonSerializer.Deserialize<RemotePendingPhoneAlert[]>(File.ReadAllText(path), ProtocolJson.Options);
        if (saved is null || saved.Length > EventVocabulary.JournalCapacity || saved.Any(alert =>
                alert is null || string.IsNullOrWhiteSpace(alert.Key) || string.IsNullOrWhiteSpace(alert.Occurrence) ||
                !EventVocabulary.Categories.Contains(alert.Category)))
            throw new InvalidDataException("Pending phone notifications could not be read.");
        return saved;
    }

    /// <inheritdoc />
    public void SavePendingPhoneAlerts(RuntimeConnection connection, IReadOnlyList<RemotePendingPhoneAlert> alerts) =>
        SaveNotificationFile(NotificationPendingPath(connection), JsonSerializer.Serialize(alerts, ProtocolJson.Options));

    /// <inheritdoc />
    public IReadOnlyList<RemoteNotificationReceipt> LoadRecentPhoneNotifications(RuntimeConnection connection) =>
        LoadRecentPhoneNotifications(connection, out _);

    /// <inheritdoc />
    public IReadOnlyList<RemoteNotificationReceipt> LoadRecentPhoneNotifications(RuntimeConnection connection, out bool reset)
    {
        string path = NotificationHistoryPath(connection);
        reset = false;
        if (!File.Exists(path)) return [];

        ReadOnlySpan<byte> bytes = File.ReadAllBytes(path);
        ReadOnlySpan<byte> bom = "\uFEFF"u8;
        if (bytes.StartsWith(bom)) bytes = bytes[bom.Length..];
        var reader = new Utf8JsonReader(bytes);
        var recent = new Queue<RemoteNotificationReceipt>();
        try
        {
            if (reader.Read() && reader.TokenType == JsonTokenType.StartArray)
            {
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                {
                    // Parse one value at a time so bad entries or a truncated tail cannot discard earlier receipts.
                    using JsonDocument entry = JsonDocument.ParseValue(ref reader);
                    try
                    {
                        if (entry.RootElement.Deserialize<RemoteNotificationReceipt>(ProtocolJson.Options) is not { } receipt || !ValidReceipt(receipt))
                        {
                            reset = true;
                            continue;
                        }

                        if (recent.Count == RemoteNotificationReceipt.Limit)
                        {
                            recent.Dequeue();
                            reset = true;
                        }
                        recent.Enqueue(receipt);
                    }
                    catch (JsonException) { reset = true; }
                }

                reset |= reader.TokenType != JsonTokenType.EndArray || reader.Read();
            }
            else reset = true;
        }
        catch (JsonException) { reset = true; }

        RemoteNotificationReceipt[] receipts = recent.ToArray();
        if (reset) SaveNotificationFile(path, JsonSerializer.Serialize(receipts, ProtocolJson.Options));
        return receipts;
    }

    /// <inheritdoc />
    public void RememberPhoneNotification(RuntimeConnection connection, RemoteNotificationTap tap, IReadOnlyList<RemoteNotificationReceipt> recent)
    {
        SaveNotificationFile(PhoneNotificationPath, JsonSerializer.Serialize(new PhoneNotification(Binding(connection), tap), ProtocolJson.Options));
        SaveNotificationFile(NotificationHistoryPath(connection), JsonSerializer.Serialize(recent, ProtocolJson.Options));
    }

    /// <inheritdoc />
    public IReadOnlyList<RemoteNotificationReceipt> LoadPhoneNotificationReplay(RuntimeConnection connection, string checkpoint, out bool reset)
    {
        string path = NotificationReplayPath(connection);
        reset = false;
        if (!File.Exists(path)) return [];

        var replay = new Dictionary<(string Key, string Occurrence), RemoteNotificationReceipt>();
        using (StreamReader reader = File.OpenText(path))
        {
            try
            {
                string? stored = JsonSerializer.Deserialize<string>(reader.ReadLine() ?? string.Empty, ProtocolJson.Options);
                if (string.IsNullOrWhiteSpace(stored)) reset = true;
                else if (stored != checkpoint) return [];
            }
            catch (JsonException) { reset = true; }

            if (!reset)
            {
                while (reader.ReadLine() is { } line)
                {
                    if (replay.Count == EventVocabulary.JournalCapacity)
                    {
                        reset = true;
                        break;
                    }

                    try
                    {
                        if (JsonSerializer.Deserialize<RemoteNotificationReceipt>(line, ProtocolJson.Options) is not { } receipt ||
                            !ValidReceipt(receipt) || !replay.TryAdd((receipt.Key, receipt.Occurrence), receipt))
                            reset = true;
                    }
                    catch (JsonException) { reset = true; }
                }
            }
        }

        if (reset)
        {
            var repaired = new StringBuilder().AppendLine(JsonSerializer.Serialize(checkpoint, ProtocolJson.Options));
            foreach (RemoteNotificationReceipt receipt in replay.Values)
                repaired.AppendLine(JsonSerializer.Serialize(receipt, ProtocolJson.Options));
            SaveNotificationFile(path, repaired.ToString());
        }

        return replay.Values.ToArray();
    }

    /// <inheritdoc />
    public void RememberPhoneNotificationReplay(RuntimeConnection connection, string checkpoint, RemoteNotificationReceipt receipt, bool first)
    {
        string path = NotificationReplayPath(connection);
        string line = JsonSerializer.Serialize(receipt, ProtocolJson.Options) + "\n";
        if (first) SaveNotificationFile(path, JsonSerializer.Serialize(checkpoint, ProtocolJson.Options) + "\n" + line);
        else File.AppendAllText(path, line);
    }

    private static bool ValidReceipt(RemoteNotificationReceipt receipt) =>
        !string.IsNullOrWhiteSpace(receipt.Key) && !string.IsNullOrWhiteSpace(receipt.Occurrence) && receipt.ExpiresAt != default;

    /// <inheritdoc />
    public bool ReceivedPhoneNotification(RuntimeConnection connection, RemoteNotificationTap tap) =>
        File.Exists(PhoneNotificationPath) &&
        JsonSerializer.Deserialize<PhoneNotification>(File.ReadAllText(PhoneNotificationPath), ProtocolJson.Options) == new PhoneNotification(Binding(connection), tap);

    private static void SaveNotificationFile(string path, string content, bool overwrite = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, content);
            File.Move(temporary, path, overwrite);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private const string MissedClaim = "missed";
    private const string TimedClaimPrefix = "until:";

    /// <inheritdoc />
    public bool RememberReminder(RuntimeConnection connection, string key) =>
        RememberReminder(connection, key, null);

    /// <inheritdoc />
    public bool RememberReminder(RuntimeConnection connection, WindowReminder reminder) =>
        RememberReminder(connection, reminder.EventKey, ClaimValue(reminder));

    private bool RememberReminder(RuntimeConnection connection, string key, string? claim)
    {
        if (key.Length != 71 || !key.StartsWith("sha256:", StringComparison.Ordinal) || !key.Skip(7).All(Uri.IsHexDigit))
            throw new ArgumentException("A reminder key must be an event digest.", nameof(key));

        string fileName = key[7..];
        if (File.Exists(Path.Combine(NotificationDirectory, Binding(connection), fileName))) return false;

        string path = Path.Combine(ReminderClaimsPath(connection), fileName);
        try
        {
            SaveNotificationFile(path, claim ?? string.Empty, overwrite: false);
            return true;
        }
        catch (IOException) when (File.Exists(path))
        {
            return false;
        }
    }

    /// <inheritdoc />
    public void PruneReminderClaims(RuntimeConnection connection, IReadOnlyList<WindowReminder> reminders, DateTimeOffset now,
        IReadOnlyList<string>? retainedMissedKeys = null)
    {
        var current = reminders.Where(reminder => IsMissed(reminder) || reminder.Deliverable || WindowIsOpen(reminder.Closing, now))
            .DistinctBy(reminder => reminder.EventKey).ToDictionary(reminder => reminder.EventKey, ClaimValue, StringComparer.Ordinal);
        HashSet<string>? retained = retainedMissedKeys?.ToHashSet(StringComparer.Ordinal);
        string directory = ReminderClaimsPath(connection);
        foreach (string path in ReminderClaimFiles(directory))
        {
            string key = "sha256:" + Path.GetFileName(path);
            string saved = File.ReadAllText(path);
            if (ClaimToKeep(key) is { } claim)
            {
                if (saved != claim) SaveNotificationFile(path, claim);
            }
            else if (Expired(saved))
            {
                File.Delete(path);
            }
        }

        // Older builds kept empty claims under the pairing. A checked read can migrate retained keys to the account.
        foreach (string path in ReminderClaimFiles(Path.Combine(NotificationDirectory, Binding(connection))))
        {
            string fileName = Path.GetFileName(path);
            string? claim = ClaimToKeep("sha256:" + fileName);
            if (retained is null && claim is null) claim = File.ReadAllText(path);
            if (claim is not null)
            {
                string migrated = Path.Combine(directory, fileName);
                if (!File.Exists(migrated)) SaveNotificationFile(migrated, claim);
            }

            File.Delete(path);
        }

        string? ClaimToKeep(string key) =>
            retained?.Contains(key) == true ? MissedClaim : current.GetValueOrDefault(key);

        bool Expired(string value)
        {
            if (value == MissedClaim) return retained is not null;
            if (value.StartsWith(TimedClaimPrefix, StringComparison.Ordinal))
                return !WindowIsOpen(value[TimedClaimPrefix.Length..], now);

            // Old claims may have only a closing time or no metadata. A missing inventory cannot retire them.
            return retained is not null && !WindowIsOpen(value, now);
        }
    }

    private static bool IsMissed(WindowReminder reminder) => reminder.Kind == "reminder-missed";
    private static string ClaimValue(WindowReminder reminder) => IsMissed(reminder) ? MissedClaim : TimedClaimPrefix + reminder.Closing;

    private static bool WindowIsOpen(string closing, DateTimeOffset now) =>
        DateTimeOffset.TryParseExact(closing, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset end) && end > now;

    private static IEnumerable<string> ReminderClaimFiles(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory).Where(path => Path.GetFileName(path) is { Length: 64 } name && name.All(Uri.IsHexDigit))
            : [];

    private string ReminderClaimsPath(RuntimeConnection connection) =>
        Path.Combine(NotificationDirectory, NotificationAccount(connection) + ".reminders");

    /// <inheritdoc />
    public IReadOnlyList<DateTimeOffset> LoadPhoneAlertTimes(RuntimeConnection connection, bool breakthrough = false)
    {
        string path = PhoneAlertTimesPath(connection, breakthrough);
        if (!File.Exists(path)) return [];
        int limit = breakthrough ? EventVocabulary.RemoteBreakthroughNoticesPerWindow : EventVocabulary.RemoteNoticesPerWindow;
        return JsonSerializer.Deserialize<DateTimeOffset[]>(File.ReadAllText(path), ProtocolJson.Options) is { } times && times.Length <= limit
            ? times : throw new InvalidDataException("The phone's notification allowance could not be read.");
    }

    /// <inheritdoc />
    public void SavePhoneAlertTimes(RuntimeConnection connection, IReadOnlyList<DateTimeOffset> times, bool breakthrough = false) =>
        SaveNotificationFile(PhoneAlertTimesPath(connection, breakthrough), JsonSerializer.Serialize(times, ProtocolJson.Options));

    private string PhoneAlertTimesPath(RuntimeConnection connection, bool breakthrough)
    {
        string suffix = breakthrough ? ".breakthrough-allowance" : ".allowance";
        return Path.Combine(NotificationDirectory, NotificationAccount(connection) + suffix);
    }

    private static string NotificationAccount(RuntimeConnection connection) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { connection.Estate, connection.Principal }, ProtocolJson.Options)));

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
    private string NotificationReplayPath(RuntimeConnection connection) => Path.Combine(NotificationDirectory, Binding(connection) + ".replay");
    private string NotificationCheckpointPath(RuntimeConnection connection) => Path.Combine(NotificationDirectory, Binding(connection) + ".cursor");
    private string NotificationPendingPath(RuntimeConnection connection) => Path.Combine(NotificationDirectory, Binding(connection) + ".pending");
    private sealed record PhoneNotification(string Binding, RemoteNotificationTap Tap);

    private string NotificationPath(RuntimeConnection connection) => Path.Combine(NotificationDirectory, Binding(connection) + ".json");
}
