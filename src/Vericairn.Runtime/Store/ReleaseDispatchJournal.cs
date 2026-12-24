// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using Microsoft.Data.Sqlite;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;

namespace Vericairn.Runtime.Store;

/// <summary>Protected, clone-scoped evidence independent of the records and the disposable live-store cache.</summary>
internal sealed class ReleaseDispatchJournal(EstateSession session)
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS release_evidence (
            kind TEXT NOT NULL,
            evidence_key TEXT NOT NULL,
            exact_hash TEXT NOT NULL,
            PRIMARY KEY (kind, evidence_key)
        ) WITHOUT ROWID;
        """;

    private string Root => Path.TrimEndingDirectorySeparator(session.Root);
    private bool IsLocal => session.Manifest.Profile == "local-only";
    private string StateDirectory => Path.GetDirectoryName(EstateLocations.LiveStorePath(Root, session.Manifest.Estate, session.Manifest.Profile, session.Home))!;
    // The canonical local store survives relocation. Dispatch proof belongs to the originating root.
    private string DatabasePath => Path.Combine(StateDirectory, IsLocal ? $"release-dispatch-{Key(Root)}.db" : "release-dispatch.db");

    // The working tree write lock serializes changes to the journal and its corresponding release records.
    internal bool RecordNeverDispatched(RecordEnvelope stop) => Create("held", stop.Id, stop.ComputedHash);

    internal bool RecordNeverDispatched(RecordEnvelope stop, string identity, RecordEnvelope? ordinaryRefusal, RecordEnvelope? replacedStop)
    {
        if (ordinaryRefusal is not null)
        {
            if (!CanClaimOrdinary(identity, ordinaryRefusal)) return false;
            return Commit((connection, transaction) =>
                Insert(connection, transaction, "retry", Key(ordinaryRefusal.Id), stop.ComputedHash)
                && Insert(connection, transaction, "ordinary-hold", Key(identity), stop.ComputedHash)
                && Insert(connection, transaction, "held", stop.Id, stop.ComputedHash));
        }

        if (!Exists("ordinary-hold", identity)) return RecordNeverDispatched(stop);
        if (replacedStop is null) return false;
        return Commit((connection, transaction) =>
            Read(connection, transaction, "held", replacedStop.Id) == replacedStop.ComputedHash
            && Read(connection, transaction, "retired", Key(replacedStop.Id)) is not null
            && Replace(connection, transaction, "ordinary-hold", Key(identity), replacedStop.ComputedHash, stop.ComputedHash)
            && Insert(connection, transaction, "held", stop.Id, stop.ComputedHash));
    }

    internal bool ProvesNeverDispatched(RecordEnvelope stop, string identity)
    {
        string key = Key(identity);
        try
        {
            return !BlocksDispatch(identity)
                && !LegacyFenceExists("ordinary", key)
                && HoldCanUseOrdinaryFence(Read("ordinary-hold", key), Read("ordinary", key), stop)
                && Matches("held", stop);
        }
        catch (Exception exception) when (Unavailable(exception)) { return false; }
    }

    // A verified refusal can move an ordinary identity to one exact hold. Other holds cannot borrow that proof.
    private static bool HoldCanUseOrdinaryFence(string? held, string? ordinary, RecordEnvelope stop) =>
        held is null ? ordinary is null : held == stop.ComputedHash;

    internal bool CanResume(RecordEnvelope stop, string identity) =>
        ProvesNeverDispatched(stop, identity) && !Exists("retired", stop.Id);

    internal bool CanClaimOrdinary(string identity, RecordEnvelope? prior)
    {
        if (BlocksDispatch(identity) || Exists("ordinary-hold", identity)) return false;
        if (prior is null) return !Exists("ordinary", identity);
        return ProvesOrdinaryRefusal(prior) && !Exists("retry", prior.Id);
    }

    internal bool ClaimOrdinary(string identity, RecordEnvelope? prior, RecordEnvelope attempt)
    {
        if (!CanClaimOrdinary(identity, prior)) return false;
        return Commit((connection, transaction) =>
        {
            bool first = Insert(connection, transaction, "ordinary", Key(identity), attempt.ComputedHash);
            return prior is null ? first : Insert(connection, transaction, "retry", Key(prior.Id), attempt.ComputedHash);
        });
    }

    // Older refusal markers could have been written after a possible handoff. Only the new proof can release a retry.
    private const string PreHandoffRefusal = "refused-before-handoff";

    internal bool RecordOrdinaryRefusal(RecordEnvelope rejected, RecordEnvelope? previousRefusal = null)
    {
        if (previousRefusal is null) return Create(PreHandoffRefusal, rejected.Id, rejected.ComputedHash);
        if (!ProvesOrdinaryRefusal(previousRefusal) || Exists("retry", previousRefusal.Id)) return false;
        return Commit((connection, transaction) =>
            Insert(connection, transaction, "retry", Key(previousRefusal.Id), rejected.ComputedHash)
            && Insert(connection, transaction, PreHandoffRefusal, rejected.Id, rejected.ComputedHash));
    }

    internal bool ProvesOrdinaryRefusal(RecordEnvelope operation) => Matches(PreHandoffRefusal, operation);

    private bool Matches(string kind, RecordEnvelope operation)
    {
        try { return Read(kind, operation.Id) == operation.ComputedHash; }
        catch (Exception exception) when (Unavailable(exception)) { return false; }
    }

    // This journal was introduced in 0.9.7. Either claim fences the legacy exception, even if the records later differ.
    internal bool HasDispatchClaim(string identity) => Exists("ordinary", identity) || HasClaim(identity) || Exists("resumed-dispatch", identity);

    internal bool HasClaim(string identity) => Exists("claimed", identity);

    internal bool BlocksDispatch(string identity) => HasClaim(identity) || Exists("reconcile", identity);

    internal bool FenceForReconciliation(string identity, RecordEnvelope stop) =>
        ClaimStop("reconcile", identity, stop);

    private bool Exists(string kind, string identity)
    {
        string key = Key(identity);
        try { return LegacyFenceExists(kind, key) || Read(kind, key) is not null; }
        catch (Exception exception) when (Unavailable(exception)) { return true; }
    }

    private bool LegacyFenceExists(string kind, string key)
    {
        string directory = Path.Combine(StateDirectory, "release-dispatch");
        string name = kind + "-" + key;
        // An old marker can fence a possible effect. Its presence cannot prove non-dispatch.
        return PathExists(Path.Combine(directory, name)) || IsLocal && PathExists(Path.Combine(directory, Key(Root), name));
    }

    private static bool PathExists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal bool Claim(string identity, RecordEnvelope stop) => ClaimStop("claimed", identity, stop);

    private bool ClaimStop(string kind, string identity, RecordEnvelope stop)
    {
        string key = Key(identity);
        return Commit((connection, transaction) =>
            HasUnclaimedHold(connection, transaction, key, stop)
            && Insert(connection, transaction, kind, key, stop.ComputedHash));
    }

    private bool HasUnclaimedHold(SqliteConnection connection, SqliteTransaction transaction, string key, RecordEnvelope stop) =>
        !LegacyFenceExists("claimed", key) && !LegacyFenceExists("reconcile", key) && !LegacyFenceExists("ordinary", key)
        && Read(connection, transaction, "claimed", key) is null
        && Read(connection, transaction, "reconcile", key) is null
        && HoldCanUseOrdinaryFence(Read(connection, transaction, "ordinary-hold", key), Read(connection, transaction, "ordinary", key), stop)
        && Read(connection, transaction, "retired", Key(stop.Id)) is null
        && Read(connection, transaction, "held", stop.Id) == stop.ComputedHash;

    private static string Key(string identity) => ContentHash.Sha256(Encoding.UTF8.GetBytes(identity))[7..];

    private static bool Unavailable(Exception exception) => exception is SqliteException || HistoryMemory.Unavailable(exception);

    private bool Create(string kind, string key, string value) =>
        Commit((connection, transaction) => Insert(connection, transaction, kind, key, value));

    private bool Commit(Func<SqliteConnection, SqliteTransaction, bool> write)
    {
        try
        {
            string path = DatabasePath;
            RequireOutsideEstate(path);
            OwnerOnlyState.CreateDirectory(StateDirectory, session.Home);
            VerifyOwnedDatabaseFiles(path);
            OwnerOnlyState.PrepareDatabase(path);
            using SqliteConnection connection = Connect(path, SqliteOpenMode.ReadWriteCreate);
            using SqliteCommand setup = connection.CreateCommand();
            setup.CommandText = "PRAGMA journal_mode = DELETE;";
            if (!string.Equals(setup.ExecuteScalar() as string, "delete", StringComparison.OrdinalIgnoreCase))
                throw new IOException("The release journal requires SQLite's rollback journal.");
            // EXTRA includes FULL synchronization and syncs the directory after removing the rollback journal.
            setup.CommandText = OperatingSystem.IsMacOS() ? "PRAGMA synchronous = EXTRA; PRAGMA fullfsync = ON;" : "PRAGMA synchronous = EXTRA;";
            setup.ExecuteNonQuery();
            using SqliteTransaction transaction = connection.BeginTransaction();
            setup.Transaction = transaction;
            setup.CommandText = Schema;
            setup.ExecuteNonQuery();
            if (!write(connection, transaction)) return false;
            transaction.Commit();
            return true;
        }
        catch (Exception exception) when (Unavailable(exception)) { return false; }
    }

    private string? Read(string kind, string key)
    {
        string path = DatabasePath;
        RequireOutsideEstate(path);
        if (!PathExists(path)) return null;
        VerifyOwnedDatabaseFiles(path);
        using SqliteConnection connection = Connect(path, SqliteOpenMode.ReadOnly);
        return Read(connection, null, kind, key);
    }

    private void RequireOutsideEstate(string path)
    {
        // A copy of the repository carries no dispatch authority or evidence.
        string relative = Path.GetRelativePath(Root, path);
        if (!Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new IOException("The release journal must be outside the estate.");
    }

    private static void VerifyOwnedDatabaseFiles(string path)
    {
        foreach (string suffix in new[] { "", "-journal", "-wal", "-shm" })
        {
            string file = path + suffix;
            if (OwnerOnlyState.IsOwnRegularFile(file) == false || PathExists(file) && !OperatingSystem.IsWindows()
                && File.GetUnixFileMode(file) != OwnerOnlyState.FileMode)
                throw new IOException("The release journal requires owner-only regular files.");
        }
    }

    private static SqliteConnection Connect(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false,
            DefaultTimeout = 1,
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static string? Read(SqliteConnection connection, SqliteTransaction? transaction, string kind, string key)
    {
        using SqliteCommand read = EntryCommand(connection, transaction, kind, key);
        read.CommandText = "SELECT exact_hash FROM release_evidence WHERE kind = $kind AND evidence_key = $key;";
        return read.ExecuteScalar() as string;
    }

    private static bool Insert(SqliteConnection connection, SqliteTransaction transaction, string kind, string key, string hash)
    {
        using SqliteCommand insert = EntryCommand(connection, transaction, kind, key);
        insert.CommandText = "INSERT OR IGNORE INTO release_evidence (kind, evidence_key, exact_hash) VALUES ($kind, $key, $hash);";
        insert.Parameters.AddWithValue("$hash", hash);
        return insert.ExecuteNonQuery() == 1;
    }

    private static bool Replace(SqliteConnection connection, SqliteTransaction transaction, string kind, string key, string before, string after)
    {
        using SqliteCommand update = EntryCommand(connection, transaction, kind, key);
        update.CommandText = "UPDATE release_evidence SET exact_hash = $after WHERE kind = $kind AND evidence_key = $key AND exact_hash = $before;";
        update.Parameters.AddWithValue("$before", before);
        update.Parameters.AddWithValue("$after", after);
        return update.ExecuteNonQuery() == 1;
    }

    private static SqliteCommand EntryCommand(SqliteConnection connection, SqliteTransaction? transaction, string kind, string key)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$key", key);
        return command;
    }

    internal bool RetireRefusedClaim(string identity, RecordEnvelope stop) =>
        Commit((connection, transaction) =>
        {
            if (Read(connection, transaction, "held", stop.Id) != stop.ComputedHash) return false;
            using SqliteCommand retire = EntryCommand(connection, transaction, "claimed", Key(identity));
            retire.CommandText = """
                UPDATE release_evidence SET kind = 'retired', evidence_key = $stop
                WHERE kind = $kind AND evidence_key = $key AND exact_hash = $hash;
                """;
            retire.Parameters.AddWithValue("$stop", Key(stop.Id));
            retire.Parameters.AddWithValue("$hash", stop.ComputedHash);
            if (retire.ExecuteNonQuery() != 1) return false;
            // Retirement releases the retry fence. It does not make this identity look pre-upgrade again.
            string key = Key(identity);
            return Read(connection, transaction, "resumed-dispatch", key) is not null
                || Insert(connection, transaction, "resumed-dispatch", key, stop.ComputedHash);
        });

    internal bool RetireStop(string identity, RecordEnvelope stop) =>
        Commit((connection, transaction) =>
            HasUnclaimedHold(connection, transaction, Key(identity), stop)
            && Insert(connection, transaction, "retired", Key(stop.Id), stop.ComputedHash));
}
