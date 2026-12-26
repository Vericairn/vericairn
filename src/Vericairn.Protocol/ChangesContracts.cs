// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Protocol;

/// <summary>Push the named branch at an exact head through the product's declared repository, after its scan passes.</summary>
public sealed record ChangesPushRequest(string Product, string Branch, string Head, string By, string? Reconciliation = null)
{
    /// <summary>The declaration key. May be omitted when the product declares exactly one repository.</summary>
    public string? Repository { get; init; }

    /// <summary>An absolute path on the runtime machine to a worktree of the registered clone.</summary>
    public string? Worktree { get; init; }

    /// <summary>A held operation ID whose interrupted preparation or request the current operator will recover.</summary>
    public string? Recover { get; init; }
}

/// <summary>Open a pull request from an exact head already pushed through a recorded, scanned operation.</summary>
public sealed record ChangesOpenRequest(string Product, string Branch, string Head, string Title, string Body, string By, string? Reconciliation = null)
{
    /// <summary>The declaration key. May be omitted when the product declares exactly one repository.</summary>
    public string? Repository { get; init; }
}

/// <summary>Observe every check and merge only at this exact head, then observe the target's run.</summary>
public sealed record ChangesMergeRequest(string Product, string PullRequest, string Head, string By, string? Reconciliation = null)
{
    /// <summary>The declaration key. May be omitted when the product declares exactly one repository.</summary>
    public string? Repository { get; init; }
}

/// <summary>Scan every ref the remote of the selected repository advertises, recording only aggregate evidence.</summary>
public sealed record ChangesScanRequest(string? Product, string By, string? Repository = null);

/// <summary>Observe a recorded change under its original provider and pins, or act on a stopped intent.</summary>
public sealed record ChangesObserveRequest(string Operation, string By, string? Cancel = null)
{
    /// <summary>Resume a stopped intent after the operator signs its rendered approval. An uncertain effect cannot be resumed.</summary>
    public bool Resume { get; init; }
}

/// <summary>Audit the selected repository's target branch against recorded checked merges.</summary>
public sealed record ChangesAuditRequest(string Product, string By)
{
    /// <summary>The declaration key. May be omitted when the product declares exactly one repository.</summary>
    public string? Repository { get; init; }

    /// <summary>An operator-selected starting commit on the target's first-parent history.</summary>
    public string? From { get; init; }
}

/// <summary>A history scan finding identified by its source object, kind of place and rule.</summary>
public sealed record HistoryScanFinding(string ObjectId, string Kind, string Rule);

/// <summary>The recorded effect and its latest observation. A successful merge receipt does not claim its target's checks passed.</summary>
public sealed record ChangeResponse(string Identity, string Status, string Message, bool Ok, RecordWritten? Operation = null,
    RecordWritten? Observation = null, RecordWritten? Ask = null, string? PullRequest = null, string? Head = null,
    string? MergeCommit = null, string? CheckStatus = null, Problem? Problem = null)
{
    /// <summary>The target history audited after the checked merge lands.</summary>
    public RecordWritten? Audit { get; init; }

    /// <summary>The operator ask raised by that audit, when it found a discrepancy.</summary>
    public RecordWritten? AuditAsk { get; init; }

    /// <summary>Locations and rules of history scan findings, without material from their sources.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<HistoryScanFinding>? HistoryFindings { get; init; }
}
