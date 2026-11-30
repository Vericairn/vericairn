// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

// Transport tests outside MergeCoverageTests can pin a target that already holds the exact incoming head.
public sealed class AlreadyCoveredMergeHistory : IWorkspaceProvider
{
    public ProviderDescriptor Descriptor { get; } = new("covered-merge-fixture", IWorkspaceProvider.Contract, "implemented", [], []);

    public WorkspaceHistory CheckCommitHistory(string clone, string head) => new(head, [head], [head], null)
    {
        Parents = new Dictionary<string, IReadOnlyList<string>> { [head] = [] },
        Remote = "https://github.com/Example/widget",
    };

    public PreparedWorkspace Prepare(string clone, string branch, string? baseReference, string directory) =>
        throw new NotSupportedException();
}
