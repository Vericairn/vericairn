// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.ObjectModel;
using Vericairn.Records.Signing;

namespace Vericairn.Runtime;

internal static class DiagnosticStartup
{
    private const string FileTracing = "DOTNET_EnableEventPipe";

    // The runtime reads these switches at startup. The file trace switch is independent of diagnostic attachment.
    internal static IReadOnlyDictionary<string, string> Disabled { get; } = new ReadOnlyDictionary<string, string>(
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [PresenceSessionBuild.DiagnosticsVariable] = "0",
            [FileTracing] = "0",
        });

    // For a caller-owned host these settings must be in place before the process starts.
    internal static bool IsDisabledHere =>
        PresenceSessionBuild.DiagnosticsHere.Off &&
        (Environment.GetEnvironmentVariable(FileTracing) ?? Environment.GetEnvironmentVariable("COMPlus_EnableEventPipe")) is null or "0";
}
