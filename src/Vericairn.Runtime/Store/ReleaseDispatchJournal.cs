// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;

namespace Vericairn.Runtime.Store;

/// <summary>Protected, clone-scoped evidence independent of the records and the disposable live-store cache.</summary>
internal sealed class ReleaseDispatchJournal(EstateSession session)
{
    private string DirectoryPath
    {
        get
        {
            string root = Path.TrimEndingDirectorySeparator(session.Root);
            string state = Path.GetDirectoryName(EstateLocations.LiveStorePath(root, session.Manifest.Estate, session.Manifest.Profile, session.Home))!;
            string journal = Path.Combine(state, "release-dispatch");
            // The canonical local store survives relocation. Dispatch proof belongs to the originating root.
            return session.Manifest.Profile == "local-only" ? Path.Combine(journal, Key(root)) : journal;
        }
    }

    // The working tree write lock serializes changes to the journal and its corresponding release records.
    internal bool RecordNeverDispatched(RecordEnvelope stop) => Create("held", stop.Id, stop.ComputedHash);

    internal bool ProvesNeverDispatched(RecordEnvelope stop, string identity) =>
        !BlocksDispatch(identity) && Matches("held", stop);

    internal bool CanClaimOrdinary(string identity, RecordEnvelope? prior)
    {
        if (prior is null) return !Exists("ordinary", identity);
        return Matches("refused", prior) && !Exists("retry", prior.Id);
    }

    internal bool ClaimOrdinary(string identity, RecordEnvelope? prior, RecordEnvelope attempt)
    {
        if (!CanClaimOrdinary(identity, prior)) return false;
        if (!Exists("ordinary", identity) && !Create("ordinary", Key(identity), attempt.ComputedHash)) return false;
        return prior is null || Create("retry", Key(prior.Id), attempt.ComputedHash);
    }

    internal bool RecordOrdinaryRefusal(RecordEnvelope rejected) => Create("refused", rejected.Id, rejected.ComputedHash);

    internal bool ProvesOrdinaryRefusal(RecordEnvelope operation) => Matches("refused", operation);

    private bool Matches(string kind, RecordEnvelope operation)
    {
        try
        {
            string path = Path.Combine(DirectoryPath, kind + "-" + operation.Id);
            return File.Exists(path) && OwnerOnlyState.IsOwnRegularFile(path) != false
                && (OperatingSystem.IsWindows() || File.GetUnixFileMode(path) == OwnerOnlyState.FileMode)
                && new FileInfo(path).Length == operation.ComputedHash.Length && File.ReadAllText(path) == operation.ComputedHash;
        }
        catch (Exception exception) when (HistoryMemory.Unavailable(exception)) { return false; }
    }

    internal bool HasClaim(string identity) => Exists("claimed", identity);

    internal bool BlocksDispatch(string identity) => HasClaim(identity) || Exists("reconcile", identity);

    internal bool FenceForReconciliation(string identity, RecordEnvelope stop) =>
        ProvesNeverDispatched(stop, identity) && Create("reconcile", Key(identity), stop.ComputedHash);

    private bool Exists(string kind, string identity)
    {
        string path = Path.Combine(DirectoryPath, kind + "-" + Key(identity));
        try
        {
            // An unreadable or partial claim is enough to forbid another provider call.
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (Exception exception) when (HistoryMemory.Unavailable(exception)) { return true; }
    }

    internal bool Claim(string identity, RecordEnvelope stop) =>
        ProvesNeverDispatched(stop, identity) && Create("claimed", Key(identity), stop.ComputedHash);

    private static string Key(string identity) => ContentHash.Sha256(Encoding.UTF8.GetBytes(identity))[7..];

    private bool Create(string kind, string key, string value)
    {
        try
        {
            string directory = DirectoryPath;
            // A copy of the repository carries no dispatch authority or evidence.
            string relative = Path.GetRelativePath(session.Root, directory);
            if (!relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(relative))
                return false;
            OwnerOnlyState.CreateDirectory(directory, session.Home);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerOnlyState.FileMode;
            using var stream = new FileStream(Path.Combine(directory, kind + "-" + key), options);
            stream.Write(Encoding.ASCII.GetBytes(value));
            stream.Flush(flushToDisk: true);
            return true;
        }
        catch (Exception exception) when (HistoryMemory.Unavailable(exception)) { return false; }
    }
}
