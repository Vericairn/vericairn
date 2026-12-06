// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Data.Converters;
using Vericairn.Presentation;
using Vericairn.Records.Text;

namespace Vericairn.Remote;

internal static class RemoteWorkActionNames
{
    public static IMultiValueConverter Name { get; } =
        new FuncMultiValueConverter<object, string?>((IReadOnlyList<object?> values) =>
            values switch
            {
                [WorkOrderRow row, IReadOnlyList<WorkOrderRow> rows] => Distinguish(row, rows, DescribeWork),
                [AssignmentItem row, IReadOnlyList<AssignmentItem> rows] => Distinguish(row, rows, DescribeAssignment),
                _ => null,
            });

    private static string DescribeWork(WorkOrderRow row) => $"Open work {row.Key}: {row.Title}, {row.StatusLabel}";

    private static string DescribeAssignment(AssignmentItem row) =>
        $"Open assignment of {row.Key}: {row.Contributor}, {row.State}";

    private static string Distinguish<T>(T row, IReadOnlyList<T> rows, Func<T, string> describe)
    {
        string name = describe(row);
        // Canonically equivalent spellings sound the same, so they match as the same description.
        string spoken = UnicodeFolding.Nfc(name);
        T[] matches = rows.Where(candidate => string.Equals(UnicodeFolding.Nfc(describe(candidate)), spoken, StringComparison.OrdinalIgnoreCase)).ToArray();
        int index = Array.IndexOf(matches, row);
        // Use the displayed order within identical descriptions so speech can distinguish the rows without reading record ids.
        return matches.Length > 1 && index >= 0 ? $"{name}, matching row {index + 1} of {matches.Length}" : name;
    }
}
