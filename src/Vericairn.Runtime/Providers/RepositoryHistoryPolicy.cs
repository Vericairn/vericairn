// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;

namespace Vericairn.Runtime.Providers;

internal sealed record RepositoryHistoryPolicy(
    string Gaps,
    Func<EstateModel, IReadOnlyList<PushedCommit>, int> MessageFindings);
