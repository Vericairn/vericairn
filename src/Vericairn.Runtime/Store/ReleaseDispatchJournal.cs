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
/// <remarks>
/// <para>
/// THE RULE ON THE CLAIMS OF A VERSION. A version is one version number at one provider and destination. The records of an estate
/// can be put back to any earlier copy, and this journal is not put back with them. So the journal alone says what an attempt still
/// permits. Every command that starts a build, or that signs that none was started, asks here first.
/// </para>
/// <para>
/// What the journal holds. A submission and an approved resumption each enter a claim before the provider is called; the version keeps
/// its latest claim. A claim is settled when this runtime itself verified that it started nothing: the provider refused before the
/// handoff, or refused after it and a read of the host confirmed the refusal. That proof stands on one record at a time, first on the
/// refused attempt, and names the claim it settles. A record can also prove that the version had no claim yet: a stop held before any
/// submission, or an intent canceled before its handoff. The operator's search for a build started elsewhere leaves a fence.
/// </para>
/// <para>
/// What each one permits. A version without any claim can be submitted. A standing proof permits one next step from its own record: the
/// record of the refusal, a cancellation, a stop for approval, or one more claim. An unsettled claim permits nothing, and no record is
/// signed that says nothing was started. A fence permits no claim. An entry that cannot be read counts as an unsettled claim. An attempt
/// that resumes a stop has no proof of its own: until its claim is entered the stop's still stands. A cancellation can use it, and so can
/// the next resumption of the same stop, but only when the attempt's own record says that the last check refused it.
/// </para>
/// <para>
/// This journal can itself be put back to an earlier moment, with the Vericairn home or alone, and then lacks its latest claim. So an
/// attempt to resume a stop whose outcome the records do not know counts as started, whatever the journal says. An ordinary submission
/// needs no such rule: its proof stands on the record of the attempt itself, and an earlier journal has none for a later record.
/// </para>
/// <para>
/// What uses a proof up. The step that goes on from it takes it over, in the same transaction that gives the next record its own. The
/// cancellation of a stop takes it and leaves none, which ends the version. A new claim ends every other proof of the version, on
/// whatever copy of the records it stands.
/// </para>
/// <para>
/// Another copy of the estate on this computer, in a folder of its own, has a journal of its own. A copy that claims a version keeps it
/// from the others until the claim is settled. They find that beside their journals, and until then the version permits nothing there.
/// </para>
/// <para>
/// What the journal does not hold. Without any entry a version can be submitted, since each Vericairn home proves its own one build. For
/// a release whose records are here, no entry proves nothing: another folder, another home or another computer may have gone on with it.
/// So nothing is claimed from such a record, and no cancellation of it is signed.
/// </para>
/// <para>
/// So a claim is entered only when the one before it is settled, and only the latest claim can be a build. <see cref="Stands"/> is this
/// rule; nothing else decides it.
/// </para>
/// </remarks>
internal sealed class ReleaseDispatchJournal(EstateSession session, Action<string>? boundary = null)
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS release_evidence (
            kind TEXT NOT NULL,
            evidence_key TEXT NOT NULL,
            exact_hash TEXT NOT NULL,
            PRIMARY KEY (kind, evidence_key)
        ) WITHOUT ROWID;
        """;

    // Entries of a version: its latest claim, by the hash of the attempt or approved stop that entered it, and the claim last settled.
    private const string LatestClaim = "latest-claim";
    private const string SettledClaim = "settled-claim";
    private const string Fence = "reconcile";

    // Entries of a record: its proof, the claim that proof settles, and the record that took the proof over.
    private const string Refused = "refused-before-handoff";
    private const string Held = "held";
    private const string Settles = "settles";
    private const string TakenOver = "taken-over";
    private const string NoClaim = "none";

    // The entries of a version that all copies of the estate in this home share: the copy whose claim is not settled, and its folder.
    private const string ClaimingCopy = "claiming-copy";
    private const string ClaimingFolder = "claiming-folder";
    private const string NoCopy = "none";

    // Earlier builds of 0.9.7 entered claims under these names. They do not say which claim a proof settled, so nothing settles them.
    private static readonly string[] EarlierClaims = ["ordinary", "claimed", "resumed-dispatch"];

    private delegate string? Entry(string kind, string key);

    private string Root => Path.TrimEndingDirectorySeparator(session.Root);
    private bool IsLocal => session.Manifest.Profile == "local-only";
    private string StateDirectory => Path.GetDirectoryName(EstateLocations.LiveStorePath(Root, session.Manifest.Estate, session.Manifest.Profile, session.Home))!;
    // The canonical local store survives relocation. Dispatch proof belongs to the originating root.
    private string DatabasePath => Path.Combine(StateDirectory, IsLocal ? $"release-dispatch-{Key(Root)}.db" : "release-dispatch.db");

    private string SharedPath => Path.Combine(Path.GetDirectoryName(StateDirectory)!, "release-claims.db");

    // The working tree write lock serializes changes to the journal and its corresponding release records.

    /// <summary>What the journal knows of a version, seen from the record a command would go on from, or from no record at all.</summary>
    internal ReleaseClaimState State(string identity, RecordEnvelope? record) => Judge(DatabasePath, read =>
    {
        string version = Key(identity);
        if (record is not null && Stands(read, version, record)) return ReleaseClaimState.NothingStarted;
        if (Fenced(read, version)) return ReleaseClaimState.Unsettled;
        bool claimed = Claimed(read, version);
        // A copy of the records from before the latest step: the record's own proof is spent, or the claim is of a submission it lacks.
        if (record is null ? claimed : read(Settles, record.Id) is not null) return ReleaseClaimState.LaterStep;
        return claimed ? ReleaseClaimState.Unsettled : ReleaseClaimState.Unclaimed;
    }, ReleaseClaimState.Unsettled);

    /// <summary>Whether the version has a claim of which nothing proves that it started no build.</summary>
    internal bool HasOpenClaim(string identity) => Judge(DatabasePath, read => Open(read, Key(identity)), true);

    /// <summary>Whether this runtime ever claimed the version. This journal was introduced in 0.9.7, so a claim fences the exception for older releases.</summary>
    internal bool HasDispatchClaim(string identity) => Judge(DatabasePath, read => Claimed(read, Key(identity)), true);

    /// <summary>
    /// What keeps the version from this folder beside its own journal: another folder of the estate that claimed it, or a file that cannot
    /// be read. The path is for the operator's own screen. It belongs in no record and in no answer to anyone else.
    /// </summary>
    internal ReleaseClaimHolder Holder(string identity)
    {
        string version = Key(identity);
        if (!Judge(DatabasePath, read => { _ = read(LatestClaim, version); return true; }, false)) return new(ReleaseClaimHolderKind.UnreadableJournal, DatabasePath);
        return Judge(SharedPath, read =>
        {
            string? copy = read(ClaimingCopy, version), folder = read(ClaimingFolder, version);
            if (!IsAnotherCopy(copy)) return new ReleaseClaimHolder(ReleaseClaimHolderKind.None, null);
            // An entry of an earlier build of 0.9.7 names no folder.
            if (folder is null || Key(folder) != copy) return new(ReleaseClaimHolderKind.AnotherFolder, null);
            return new(File.Exists(Path.Combine(folder, EstateLayout.ManifestPath)) ? ReleaseClaimHolderKind.AnotherFolder : ReleaseClaimHolderKind.MissingFolder, folder);
        }, new(ReleaseClaimHolderKind.UnreadableList, SharedPath));
    }

    internal bool IsFenced(string identity) => Judge(DatabasePath, read => Fenced(read, Key(identity)), true);

    /// <summary>Whether the version may be claimed by a submission that goes on from this record, or that is its first.</summary>
    internal bool CanClaimOrdinary(string identity, RecordEnvelope? prior) => Judge(DatabasePath, read => MayFollow(read, Key(identity), prior), false);

    /// <summary>Whether the version may be claimed by the approved resumption of this stop.</summary>
    internal bool CanResume(RecordEnvelope stop, string identity) =>
        Judge(DatabasePath, read => read(Held, stop.Id) == stop.ComputedHash && Stands(read, Key(identity), stop), false);

    /// <summary>
    /// Whether this journal ever held the stop, whatever followed. Without its entry the stop is another folder's, another Vericairn
    /// home's or another computer's, and nothing here says what became of it.
    /// </summary>
    internal bool Knows(RecordEnvelope stop) => Judge(DatabasePath, read => read(Held, stop.Id) == stop.ComputedHash, false);

    /// <summary>Whether nothing was started for the version, as far as this stop's own proof and every later claim show.</summary>
    internal bool ProvesNeverDispatched(RecordEnvelope stop, string identity) => Judge(DatabasePath, read =>
        read(Held, stop.Id) == stop.ComputedHash && !Fenced(read, Key(identity)) && !Open(read, Key(identity)), false);

    internal bool ClaimOrdinary(string identity, RecordEnvelope? prior, RecordEnvelope attempt) => CanClaimOrdinary(identity, prior)
        && KeepForThisCopy(Key(identity)) && Commit(DatabasePath, (read, write) =>
    {
        string version = Key(identity);
        if (!MayFollow(read, version, prior) || prior is not null && !write(TakenOver, prior.Id, attempt.ComputedHash, false)) return false;
        return write(LatestClaim, version, attempt.ComputedHash, true);
    });

    internal bool Claim(string identity, RecordEnvelope stop) => CanResume(stop, identity) && KeepForThisCopy(Key(identity)) && Commit(DatabasePath, (read, write) =>
        read(Held, stop.Id) == stop.ComputedHash && Stands(read, Key(identity), stop)
        && write(LatestClaim, Key(identity), stop.ComputedHash, true));

    /// <summary>Settles the version's latest claim: its attempt was refused and started nothing. The proof stands on the attempt.</summary>
    internal bool SettleClaim(string identity, RecordEnvelope claim, RecordEnvelope attempt) => Commit(DatabasePath, (read, write) =>
    {
        string version = Key(identity);
        return read(LatestClaim, version) == claim.ComputedHash && !EarlierClaimed(read, version)
            && write(SettledClaim, version, claim.ComputedHash, true)
            && write(Refused, attempt.Id, attempt.ComputedHash, false)
            && write(Settles, attempt.Id, claim.ComputedHash, false);
    }) && ReleaseForOtherCopies(Key(identity));

    /// <summary>
    /// Moves a proof to the record that goes on from it: a refusal's own record, a cancellation, or a stop held for approval, which
    /// alone can be resumed. Without an earlier record the proof is that the version has no claim yet.
    /// </summary>
    internal bool TakeOver(string identity, RecordEnvelope? from, RecordEnvelope to, bool hold = false) => Commit(DatabasePath, (read, write) =>
    {
        string version = Key(identity);
        return MayFollow(read, version, from)
            && (from is null || write(TakenOver, from.Id, to.ComputedHash, false))
            && write(hold ? Held : Refused, to.Id, to.ComputedHash, false)
            && write(Settles, to.Id, read(LatestClaim, version) ?? NoClaim, false);
    });

    /// <summary>
    /// Uses a proof up without a next step, as the cancellation of a stop does: no copy of it can be resumed. The proof stands on the
    /// record that was canceled, or still on the stop that this record was about to claim.
    /// </summary>
    internal bool Spend(string identity, RecordEnvelope from, RecordEnvelope by, RecordEnvelope? stop = null) => Commit(DatabasePath, (read, write) =>
        new[] { from, stop }.OfType<RecordEnvelope>().FirstOrDefault(record => Stands(read, Key(identity), record)) is { } proven
        && write(TakenOver, proven.Id, by.ComputedHash, false));

    internal bool FenceForReconciliation(string identity, RecordEnvelope stop) => Commit(DatabasePath, (read, write) =>
        read(Held, stop.Id) == stop.ComputedHash && Stands(read, Key(identity), stop)
        && write(Fence, Key(identity), stop.ComputedHash, false));

    // The rule: the record's own proof, not taken over, settles the claim that is still the version's latest, and no fence stands.
    private bool Stands(Entry read, string version, RecordEnvelope record) =>
        (read(Refused, record.Id) ?? read(Held, record.Id)) == record.ComputedHash
        && read(TakenOver, record.Id) is null
        && read(Settles, record.Id) == (read(LatestClaim, version) ?? NoClaim)
        && !EarlierClaimed(read, version) && !Fenced(read, version) && !ClaimedByAnotherCopy(version);

    private bool MayFollow(Entry read, string version, RecordEnvelope? prior) =>
        prior is null ? !Claimed(read, version) && !Fenced(read, version) : Stands(read, version, prior);

    private bool Claimed(Entry read, string version) =>
        read(LatestClaim, version) is not null || EarlierClaimed(read, version) || ClaimedByAnotherCopy(version);

    private bool Open(Entry read, string version) => EarlierClaimed(read, version) || ClaimedByAnotherCopy(version)
        || read(LatestClaim, version) is { } claim && read(SettledClaim, version) != claim;

    // The entry is made before the claim itself and freed after its proof, so that two copies never both have an unsettled claim.
    private bool KeepForThisCopy(string version) => Commit(SharedPath, (read, write) =>
        !IsAnotherCopy(read(ClaimingCopy, version)) && write(ClaimingCopy, version, Key(Root), true) && write(ClaimingFolder, version, Root, true));

    // The proof stands also when this entry cannot be freed. The other copies are then held for longer than they need to be.
    private bool ReleaseForOtherCopies(string version)
    {
        _ = Commit(SharedPath, (read, write) => read(ClaimingCopy, version) == Key(Root) && write(ClaimingCopy, version, NoCopy, true));
        return true;
    }

    private bool ClaimedByAnotherCopy(string version) => Judge(SharedPath, read => IsAnotherCopy(read(ClaimingCopy, version)), true);

    private bool IsAnotherCopy(string? copy) => copy is not null && copy != NoCopy && copy != Key(Root);

    private bool Fenced(Entry read, string version) => read(Fence, version) is not null || MarkerExists(Fence, version);

    private bool EarlierClaimed(Entry read, string version) =>
        EarlierClaims.Any(kind => read(kind, version) is not null || MarkerExists(kind, version));

    // An old marker can fence a possible effect. Its presence cannot prove non-dispatch.
    private bool MarkerExists(string kind, string key)
    {
        string directory = Path.Combine(StateDirectory, "release-dispatch");
        string name = kind + "-" + key;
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

    private static string Key(string identity) => ContentHash.Sha256(Encoding.UTF8.GetBytes(identity))[7..];

    private static bool Unavailable(Exception exception) => exception is SqliteException || HistoryMemory.Unavailable(exception);

    // Stores one entry. An entry of a record is stored once; an entry of a version may take the place of the one before it.
    private delegate bool Store(string kind, string key, string hash, bool replace);

    private bool Commit(string path, Func<Entry, Store, bool> write)
    {
        // Tests stop a command here, between the journal and the records it belongs to. No production caller supplies this.
        boundary?.Invoke("journal-write");
        try
        {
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
            if (!write((kind, key) => Read(connection, transaction, kind, key),
                (kind, key, hash, replace) => Write(connection, transaction, kind, key, hash, replace))) return false;
            transaction.Commit();
        }
        catch (Exception exception) when (Unavailable(exception)) { return false; }
        boundary?.Invoke("journal-written");
        return true;
    }

    private T Judge<T>(string path, Func<Entry, T> judge, T unreadable)
    {
        try
        {
            RequireOutsideEstate(path);
            if (!PathExists(path)) return judge(static (_, _) => null);
            VerifyOwnedDatabaseFiles(path);
            using SqliteConnection connection = Connect(path, SqliteOpenMode.ReadOnly);
            // One transaction, so that every entry judged together was written together.
            using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
            return judge((kind, key) => Read(connection, transaction, kind, key));
        }
        catch (Exception exception) when (Unavailable(exception)) { return unreadable; }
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

    private static bool Write(SqliteConnection connection, SqliteTransaction transaction, string kind, string key, string hash, bool replace)
    {
        using SqliteCommand write = EntryCommand(connection, transaction, kind, key);
        write.CommandText = "INSERT OR " + (replace ? "REPLACE" : "IGNORE") + " INTO release_evidence (kind, evidence_key, exact_hash) VALUES ($kind, $key, $hash);";
        write.Parameters.AddWithValue("$hash", hash);
        return write.ExecuteNonQuery() == 1;
    }

    private static SqliteCommand EntryCommand(SqliteConnection connection, SqliteTransaction? transaction, string kind, string key)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$key", key);
        return command;
    }
}

/// <summary>What holds a version beside the folder's own journal, with the folder or the file in question.</summary>
internal sealed record ReleaseClaimHolder(ReleaseClaimHolderKind Kind, string? Path);

internal enum ReleaseClaimHolderKind
{
    None,

    /// <summary>Another folder of the estate in this Vericairn home has a claim that is not settled.</summary>
    AnotherFolder,

    /// <summary>Such a folder, and no estate is there now.</summary>
    MissingFolder,

    /// <summary>The claims that all folders share cannot be read, so each version counts as claimed.</summary>
    UnreadableList,

    /// <summary>This folder's own journal cannot be read, so each version counts as claimed.</summary>
    UnreadableJournal,
}

/// <summary>What the journal says of a version from one record's view (<see cref="ReleaseDispatchJournal"/>, the rule on claims).</summary>
internal enum ReleaseClaimState
{
    /// <summary>No claim, and no proof on the record: this runtime knows nothing of an attempt.</summary>
    Unclaimed,

    /// <summary>The record's own proof stands: nothing was started, and one next step may follow.</summary>
    NothingStarted,

    /// <summary>The records are an older copy: a later step used the record's proof up, or a submission that they lack was made.</summary>
    LaterStep,

    /// <summary>A claim may have started a build, a fence stands, or the journal cannot be read.</summary>
    Unsettled,
}
