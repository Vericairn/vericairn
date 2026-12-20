// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Providers;

/// <summary>The aggregate scan and messages from an exact advertisement. Only the aggregate and digest are record evidence.</summary>
public sealed record RepositoryHistoryScan(string RefsDigest, SecretScan Secrets, IReadOnlyList<PushedCommit> Commits);

/// <summary>Read-only observation and scanning of the history a repository's remote advertises.</summary>
public interface IRepositoryHistoryAdapter
{
    /// <summary>Reads the current advertisement and returns a deterministic digest, or refuses an incomplete read.</summary>
    string ObserveHistory(string remote);

    /// <summary>Reads history through the isolated guard transport after the guard has bound the remote.</summary>
    internal string ObserveGuardHistory(string boundRemote) => ObserveHistory(boundRemote);

    /// <summary>Scans the exact advertised history, using the registered clone's object store when available.</summary>
    RepositoryHistoryScan ScanHistory(string directory, string remote, ISecretScanner scanner);
}

/// <summary>Secret scanner support for all refs of a private, snapshot-pinned repository prepared by the history adapter.</summary>
public interface IHistorySecretScanner
{
    /// <summary>Scans the complete history represented by the snapshot, returning aggregate facts bound to its digest.</summary>
    SecretScan ScanHistory(string directory, string refsDigest);
}
