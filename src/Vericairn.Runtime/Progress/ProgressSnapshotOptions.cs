// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Progress;

/// <summary>The runtime's selection and format for a file or webhook target.</summary>
internal sealed record ProgressSnapshotOptions(string Format, string[] Sections, string? Release, (DateTimeOffset From, DateTimeOffset To)? Window)
{
    internal static (ProgressSnapshotOptions? Options, string? Problem) Read(ProgressTargetConfiguration configuration, ProgressSnapshotTarget adapter)
    {
        if (configuration.Comment.Length != 0) return (null, "Snapshot targets take refresh triggers only. Use --comment none.");
        var settings = configuration.Effective(adapter);
        if (adapter.DestinationProblem(settings) is { } problem) return (null, problem);
        string[] sections = settings["sections"].Split(',', StringSplitOptions.TrimEntries);
        if (sections.Any(section => !ProgressExport.Sections.Contains(section, StringComparer.Ordinal))
            || sections.Distinct(StringComparer.Ordinal).Count() != sections.Length)
            return (null, $"Choose each snapshot section once: {string.Join(", ", ProgressExport.Sections)}.");
        string format = settings["format"];
        if (format is not ("json" or "csv")) return (null, "A progress snapshot's format is json or csv.");
        if (format == "csv" && sections.Length != 1) return (null, "A CSV progress snapshot takes exactly one section.");
        string? release = settings.GetValueOrDefault("release");
        if (release is not null && !Patterns.SemanticVersion.IsMatch(release))
            return (null, "A progress snapshot's release is an exact semantic version.");
        string? from = settings.GetValueOrDefault("from");
        string? to = settings.GetValueOrDefault("to");
        if (from is null && to is null) return (new(format, sections, release, null), null);
        if (configuration.Form != ProgressReport.PrivateForm || format != "json" || !adapter.SupportsPrivate)
            return (null, "A metrics window is available only for a private JSON file target.");
        if (!ProgressMetrics.TryWindow(from, to, out DateTimeOffset start, out DateTimeOffset end))
            return (null, "A metrics window needs from and to in UTC as YYYY-MM-DDTHH:MM:SSZ, with from earlier than to.");
        return (new(format, sections, release, (start, end)), null);
    }
}
