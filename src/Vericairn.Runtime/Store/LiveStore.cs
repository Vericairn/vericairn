// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Microsoft.Data.Sqlite;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;

namespace Vericairn.Runtime.Store;

/// <summary>
/// The runtime's live store for one estate on one machine: a SQLite database that holds the record files
/// (the canonical copy under the local-only profile, a derived copy under the repository-synced profile),
/// never committed and never opened over a shared filesystem. A SQLite failure leaves it as a bounded
/// <see cref="IOException"/> that names the storage profile and its recovery route (FIX-93).
/// </summary>
public sealed class LiveStore : IDisposable
{
    private const int RecordContentStorageVersion = 1;
    private readonly object connectionSync = new();
    private readonly SqliteConnection connection;
    private readonly SqliteReadSnapshot? readSnapshot;
    private readonly string? profile;
    private FileSnapshot? snapshot;
    private long snapshotVersion;
    private long filesRead;
    private long recordFilesOpened;
    private long recordContentRowsRead;
    private bool recordContentStorageCurrent;
    // Numbers every snapshot taken in this process, so a snapshot's number says which records it holds whichever store took it.
    private static long snapshots;

    // Deterministic work counters for first-screen regression tests, independent of machine timing.
    internal long FilesRead
    {
        get { lock (connectionSync) return filesRead; }
    }

    internal long RecordFilesOpened
    {
        get { lock (connectionSync) return recordFilesOpened; }
    }

    internal long RecordContentRowsRead
    {
        get { lock (connectionSync) return recordContentRowsRead; }
    }

    /// <summary>Opens (creating when needed) the live store database.</summary>
    public LiveStore(string databasePath) : this(databasePath, false) { }

    internal LiveStore(string databasePath, bool readOnly, bool transient = false, string? profile = null)
        : this(databasePath, readOnly, transient, profile, null) { }

    private LiveStore(string databasePath, bool readOnly, bool transient, string? profile, SqliteReadSnapshot? verifiedExport)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        Path = System.IO.Path.GetFullPath(databasePath);
        this.profile = profile;
        if (!readOnly)
        {
            // Owner-only whichever process creates it, with or without a daemon: the directory, the database and, since SQLite gives
            // them the database's mode, its -wal and -shm files. Ones an earlier build left wider are narrowed here.
            OwnerOnlyState.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            OwnerOnlyState.PrepareDatabase(Path);
        }

        readSnapshot = readOnly && !transient ? verifiedExport ?? new SqliteReadSnapshot(Path) : null;
        connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = transient ? ":memory:" : readSnapshot?.Path ?? Path, Mode = transient ? SqliteOpenMode.Memory : readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
        try
        {
            connection.Open();
            if (readOnly && !transient) return;
            Execute("PRAGMA journal_mode = WAL;");
            Execute("CREATE TABLE IF NOT EXISTS files (path TEXT PRIMARY KEY, size INTEGER NOT NULL, mtime INTEGER NOT NULL, bytes BLOB NOT NULL);");
            Execute("CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);");
            if (!transient) ForgetLegacyRecordContentText();
        }
        catch (SqliteException exception)
        {
            connection.Dispose();
            readSnapshot?.Dispose();
            throw LiveStoreException.From(Path, profile, exception);
        }
        catch { connection.Dispose(); readSnapshot?.Dispose(); throw; }
    }

    /// <summary>Database file path.</summary>
    public string Path { get; }

    internal static IReadOnlyList<RecordFile>? ReadVerifiedExport(FileStream export, long length, string digest)
    {
        if (export.Length != length) return null;
        using var snapshot = new SqliteReadSnapshot(export);
        if (new FileInfo(snapshot.Path).Length != length || ContentHash.Sha256File(snapshot.Path) != digest) return null;
        using var store = new LiveStore(snapshot.Path, readOnly: true, transient: false, profile: null, verifiedExport: snapshot);
        return store.Files();
    }

    private void ForgetLegacyRecordContentText()
    {
        try
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandTimeout = 1;
            command.CommandText = "PRAGMA user_version;";
            recordContentStorageCurrent = (long)command.ExecuteScalar()! >= RecordContentStorageVersion;
            if (recordContentStorageCurrent) return;
            command.CommandText = "SELECT 1 FROM sqlite_schema WHERE type = 'table' AND name = 'record_content_checks';";
            if (command.ExecuteScalar() is null) return;

            command.CommandText = "PRAGMA secure_delete = ON;";
            command.ExecuteNonQuery();
            int removed;
            using (SqliteTransaction transaction = connection.BeginTransaction(deferred: true))
            {
                command.Transaction = transaction;
                removed = ForgetLegacyRecordContentText(command);
                transaction.Commit();
            }
            recordContentStorageCurrent = true;
            if (removed == 0) return;

            TruncateRecordContentWal(command);
        }
        catch (SqliteException)
        {
            // A cache repair can be retried when a busy store is reopened. Legacy rows cannot be replayed by this scanner.
        }
    }

    private static int ForgetLegacyRecordContentText(SqliteCommand command)
    {
        // Version 1 of the provisional scanner stored literal key paths and spacing tokens. Erase those rows securely
        // once so even a later database export cannot copy them from SQLite's free pages.
        command.CommandText = """
            DELETE FROM record_content_checks WHERE scanner_version = 1
                AND (instr(findings, '"Code":"secrets.key"') > 0 OR instr(findings, '"Code":"writing.spacing"') > 0);
            """;
        int removed = command.ExecuteNonQuery();
        command.CommandText = FormattableString.Invariant($"PRAGMA user_version = {RecordContentStorageVersion};");
        command.ExecuteNonQuery();
        return removed;
    }

    private static void TruncateRecordContentWal(SqliteCommand command)
    {
        command.Transaction = null;
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        command.ExecuteNonQuery();
    }

    internal RecordContentCheckReader OpenRecordContentChecks(bool snapshot = false) =>
        snapshot ? new RecordContentCheckReader(Path) : new RecordContentCheckReader(this);

    internal sealed class RecordContentCheckReader : IDisposable
    {
        private readonly string? snapshotSource;
        private LiveStore? store;
        private SqliteCommand? command;
        private bool unavailable;

        internal RecordContentCheckReader(LiveStore store) => this.store = store;

        internal RecordContentCheckReader(string snapshotSource) => this.snapshotSource = snapshotSource;

        internal string? Read(string digest)
        {
            if (unavailable) return null;
            if (store is null)
            {
                // Do not copy the database when the session can answer the entire walk from its parse cache.
                try
                {
                    if (snapshotSource is string path && File.Exists(path)) store = new LiveStore(path, readOnly: true);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A missing or unusable cache can always be replaced by a scan.
                }

                if (store is null)
                {
                    unavailable = true;
                    return null;
                }
            }

            lock (store.connectionSync)
            {
                try
                {
                    if (command is null)
                    {
                        command = store.connection.CreateCommand();
                        command.CommandTimeout = 1;
                        command.CommandText = "SELECT findings FROM record_content_checks WHERE scanner_version = $version AND digest = $digest;";
                        command.Parameters.AddWithValue("$version", EstateChecks.RecordContentScannerVersion);
                        command.Parameters.Add("$digest", SqliteType.Text);
                        command.Prepare();
                    }

                    command.Parameters["$digest"].Value = digest;
                    string? findings = command.ExecuteScalar() as string;
                    if (findings is not null) store.recordContentRowsRead++;
                    return findings;
                }
                catch (SqliteException)
                {
                    // Older live stores have no table. If SQLite fails, scan for the rest of this pass.
                    unavailable = true;
                    return null;
                }
            }
        }

        public void Dispose()
        {
            if (store is null) return;
            lock (store.connectionSync) command?.Dispose();
            if (snapshotSource is not null) store.Dispose();
        }
    }

    internal void StoreRecordContentChecks(Dictionary<string, EstateChecks.RecordContentScan> checks)
    {
        if (checks.Count == 0) return;
        Guard(() =>
        {
            try
            {
                using SqliteCommand command = connection.CreateCommand();
                command.CommandTimeout = 1;
                if (!recordContentStorageCurrent)
                {
                    command.CommandText = "PRAGMA secure_delete = ON;";
                    command.ExecuteNonQuery();
                }
                using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
                command.Transaction = transaction;
                command.CommandText = """
                    CREATE TABLE IF NOT EXISTS record_content_checks (
                        scanner_version INTEGER NOT NULL, digest TEXT NOT NULL, findings TEXT NOT NULL,
                        PRIMARY KEY (scanner_version, digest)
                    );
                    """;
                command.ExecuteNonQuery();
                int removed = recordContentStorageCurrent ? 0 : ForgetLegacyRecordContentText(command);
                command.CommandText = "INSERT OR REPLACE INTO record_content_checks (scanner_version, digest, findings) VALUES ($version, $digest, $findings);";
                command.Parameters.AddWithValue("$version", EstateChecks.RecordContentScannerVersion);
                SqliteParameter digest = command.Parameters.Add("$digest", SqliteType.Text);
                SqliteParameter findings = command.Parameters.Add("$findings", SqliteType.Text);
                command.Prepare();
                foreach ((string hash, EstateChecks.RecordContentScan scan) in checks)
                {
                    digest.Value = hash;
                    Finding[] content = scan.Stored;
                    findings.Value = content.Length == 0 ? "[]" : JsonSerializer.Serialize(content);
                    command.ExecuteNonQuery();
                }
                transaction.Commit();
                recordContentStorageCurrent = true;
                if (removed != 0) TruncateRecordContentWal(command);
            }
            catch (SqliteException)
            {
                // The view already has its findings. Future sessions can refill the cache.
            }

            return true;
        });
    }

    /// <summary>A metadata value, or null.</summary>
    public string? Meta(string key) => Guard(() => ReadMeta(key, null));

    private string? ReadMeta(string key, SqliteTransaction? transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
    }

    /// <summary>Every metadata key that starts with the prefix, in key order.</summary>
    internal IReadOnlyList<string> MetaKeys(string prefix) => Guard(() =>
    {
        var keys = new List<string>();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT key FROM meta WHERE substr(key, 1, length($prefix)) = $prefix ORDER BY key;";
        command.Parameters.AddWithValue("$prefix", prefix);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read()) keys.Add(reader.GetString(0));
        return (IReadOnlyList<string>)keys;
    });

    internal Dictionary<string, string> MetaValues(string prefix) => Guard(() =>
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT key, value FROM meta WHERE substr(key, 1, length($prefix)) = $prefix;";
        command.Parameters.AddWithValue("$prefix", prefix);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read()) values.Add(reader.GetString(0), reader.GetString(1));
        return values;
    });

    /// <summary>Sets a metadata value.</summary>
    public void SetMeta(string key, string value) => Guard(() => WriteMeta(key, value, null));

    // A terminal operator checkpoint and the active marker change together, including across a process interruption.
    internal void SetMetaPair(string firstKey, string firstValue, string secondKey, string secondValue) => Guard(() =>
    {
        using SqliteTransaction transaction = connection.BeginTransaction();
        WriteMeta(firstKey, firstValue, transaction);
        int affected = WriteMeta(secondKey, secondValue, transaction);
        transaction.Commit();
        return affected;
    });

    /// <summary>Updates one metadata value without losing a concurrent process's update.</summary>
    internal void UpdateMeta(string key, Func<string?, string> update) => Guard(() =>
    {
        using SqliteTransaction transaction = connection.BeginTransaction();
        int affected = WriteMeta(key, update(ReadMeta(key, transaction)), transaction);
        transaction.Commit();
        return affected;
    });

    // The callback may be repeated with newer metadata and must have no side effects.
    internal T UpdateMetaIfChanged<T>(string key, Func<string?, (string? Value, T Result)> update) => Guard(() =>
    {
        string? current = ReadMeta(key, null);
        (string? value, T result) = update(current);
        if (value is null || value == current) return result;

        // Take the writer lock only for a candidate change. Reconsider it if another process updated this key meanwhile.
        using SqliteTransaction transaction = connection.BeginTransaction();
        string? latest = ReadMeta(key, transaction);
        if (latest != current) (value, result) = update(latest);
        if (value is null || value == latest) return result;
        WriteMeta(key, value, transaction);
        transaction.Commit();
        return result;
    });

    private int WriteMeta(string key, string value, SqliteTransaction? transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        return command.ExecuteNonQuery();
    }

    /// <summary>Every record file held, in path order.</summary>
    public IReadOnlyList<RecordFile> Files() => Guard(() =>
    {
        var files = new List<RecordFile>();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT path, bytes FROM files ORDER BY path;";
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            files.Add(new RecordFile(reader.GetString(0), (byte[])reader[1]));
            filesRead++;
        }

        return (IReadOnlyList<RecordFile>)files;
    });

    // Private original bytes for the loader. Public Files() still returns independent buffers. Local writes invalidate this
    // snapshot; SQLite's data_version also catches another connection changing the canonical local-only store.
    internal FileSnapshot Snapshot() => Guard(() =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA data_version;";
        long version = (long)command.ExecuteScalar()!;
        if (snapshot is null || snapshotVersion != version)
        {
            IReadOnlyList<RecordFile> files = Files();
            snapshot = new FileSnapshot(files, files.ToDictionary(f => f.Path, StringComparer.Ordinal), Interlocked.Increment(ref snapshots));
            snapshotVersion = version;
        }
        return snapshot;
    });

    /// <summary>The record files held at one moment, numbered by a generation that is new for every snapshot taken and only for a new one.</summary>
    internal sealed record FileSnapshot(IReadOnlyList<RecordFile> Files, IReadOnlyDictionary<string, RecordFile> ByPath, long Generation);

    /// <summary>Number of record files held.</summary>
    public long Count() => Guard(() =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM files;";
        return (long)(command.ExecuteScalar() ?? 0L);
    });

    /// <summary>True when a path is held.</summary>
    public bool Has(string path) => Guard(() =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM files WHERE path = $path;";
        command.Parameters.AddWithValue("$path", path);
        return command.ExecuteScalar() is not null;
    });

    /// <summary>Stores or replaces a record file.</summary>
    public void Put(string path, byte[] bytes, long mtime = 0)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        Guard(() =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "INSERT INTO files (path, size, mtime, bytes) VALUES ($path, $size, $mtime, $bytes) ON CONFLICT(path) DO UPDATE SET size = excluded.size, mtime = excluded.mtime, bytes = excluded.bytes;";
            command.Parameters.AddWithValue("$path", path);
            command.Parameters.AddWithValue("$size", bytes.LongLength);
            command.Parameters.AddWithValue("$mtime", mtime);
            command.Parameters.AddWithValue("$bytes", bytes);
            int written = command.ExecuteNonQuery();
            snapshot = null;
            return written;
        });
    }

    /// <summary>Removes a record file; true when it was held.</summary>
    public bool Remove(string path) => Guard(() =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "DELETE FROM files WHERE path = $path;";
        command.Parameters.AddWithValue("$path", path);
        bool removed = command.ExecuteNonQuery() > 0;
        if (removed) { snapshot = null; }
        return removed;
    });

    /// <summary>
    /// Brings the store in line with the records directory of a repository: new and changed files are read, deleted files
    /// are dropped, unchanged files (same size and modification time) are kept without reading them again.
    /// Returns how many files were read from disk.
    /// </summary>
    public int SyncFromDirectory(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        return Guard(() => Sync(root));
    }

    private int Sync(string root)
    {
        var held = new Dictionary<string, (long Size, long Mtime)>(StringComparer.Ordinal);
        using (SqliteCommand select = connection.CreateCommand())
        {
            select.CommandText = "SELECT path, size, mtime FROM files;";
            using SqliteDataReader reader = select.ExecuteReader();
            while (reader.Read())
            {
                held[reader.GetString(0)] = (reader.GetInt64(1), reader.GetInt64(2));
            }
        }

        int read = 0;
        using SqliteTransaction transaction = connection.BeginTransaction();
        EstateFiles.ReadChangedFiles(root, EstateLayout.RecordsDirectory,
            (path, size, mtime) =>
            {
                if (!held.TryGetValue(path, out (long Size, long Mtime) entry) || entry.Size != size || entry.Mtime != mtime) return true;
                held.Remove(path);
                return false;
            },
            (path, file) =>
            {
                recordFilesOpened++;
                // Use the metadata of the handle actually read if the path changed between classification and opening.
                long mtime = File.GetLastWriteTimeUtc(file.SafeFileHandle).Ticks;
                Put(path, EstateFiles.ReadAllBytes(file), mtime);
                held.Remove(path);
                read++;
            });

        foreach (string path in held.Keys)
        {
            Remove(path);
        }

        transaction.Commit();
        return read;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (connectionSync)
        {
            connection.Dispose();
            readSnapshot?.Dispose();
        }
    }

    // A SQLite failure, such as a malformed database, leaves the store as a bounded diagnostic, never an unhandled exception.
    private T Guard<T>(Func<T> operation)
    {
        // Keep a whole operation on this connection together, including a sync's transaction and snapshot invalidation.
        lock (connectionSync)
        {
            try { return operation(); }
            catch (SqliteException exception) { throw LiveStoreException.From(Path, profile, exception); }
        }
    }

    private void Execute(string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
