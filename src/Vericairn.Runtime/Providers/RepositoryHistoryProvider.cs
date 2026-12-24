// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;

namespace Vericairn.Runtime.Providers;

/// <summary>The portion of an advertised object that the pack's text policy reads during a history scan.</summary>
public sealed record HistoryScanText(string ObjectId, string Kind, string Text);

/// <summary>The scan of an exact advertisement. Only the aggregate and digest are record evidence.</summary>
public sealed record RepositoryHistoryScan(string RefsDigest, SecretScan Secrets, IReadOnlyList<PushedCommit> Commits)
{
    /// <summary>Source locations and rule IDs returned by the scanner.</summary>
    public IReadOnlyList<HistoryScanFinding> Findings { get; init; } = [];

    /// <summary>Additional text for the pack's judgment, kept in memory during the scan.</summary>
    public IReadOnlyList<HistoryScanText> PolicyText { get; init; } = [];
}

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
