// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;

namespace Vericairn.Runtime.Providers;

internal sealed record RepositoryHistoryPolicy(
    string Gaps,
    Func<EstateModel, RepositoryHistoryScan, IReadOnlyList<HistoryScanFinding>> TextFindings);
