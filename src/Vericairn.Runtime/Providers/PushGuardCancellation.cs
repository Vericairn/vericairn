// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Providers;

// Carry the local hook's deadline through the same adapter calls that a checked push uses.
internal static class PushGuardCancellation
{
    private static readonly AsyncLocal<CancellationToken> Current = new();

    internal static CancellationToken Token => Current.Value;

    internal static T Run<T>(Func<T> judge, CancellationToken token)
    {
        CancellationToken previous = Current.Value;
        Current.Value = token;
        try { return judge(); }
        finally { Current.Value = previous; }
    }
}
