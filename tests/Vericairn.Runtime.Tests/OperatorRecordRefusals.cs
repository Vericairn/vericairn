// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;

namespace Vericairn.Runtime.Tests;

/// <summary>The two refusals of an operator record that could not merge (FIX-273), word for word, for every surface that shows them.</summary>
public static class OperatorRecordRefusals
{
    /// <summary>A record under settings that no merge can meet; <paramref name="rule"/> is the Domain Pack's own sentence.</summary>
    public static void AssertSettings(OperatorRecordResponse refused, string rule, string product, string by) => AssertRefusal(refused,
        $"{rule} Until a revision of product {product} does that, or relaxes the setting under a decision that the operator recorded before it, no merge can pass under its settings.",
        $"the body of vericairn records show {product}, changed as above", product, by);

    /// <summary>A revision of the product that holds the settings; <paramref name="unwritable"/> is the rule that stops any command from writing it yet.</summary>
    public static void AssertProduct(OperatorRecordResponse refused, string product, string by, string? unwritable = null) => AssertRefusal(refused,
        (unwritable is null ? "" : unwritable + " ") + $"This record replaces product {product}, and operator record pushes and merges under the settings of that product, so it cannot carry its replacement.",
        unwritable is null ? "the same JSON body" : "a JSON body that this rule accepts", product, by);

    private static void AssertRefusal(OperatorRecordResponse refused, string reason, string body, string product, string by)
    {
        ArgumentNullException.ThrowIfNull(refused);
        Assert.Equal(("refused", false), (refused.Status, refused.Ok));
        Assert.Equal((null, null, null, null), (refused.Record, refused.Branch, refused.Head, refused.Change));
        Assert.Equal(reason + " Nothing was signed, committed or pushed.", refused.Message);
        Assert.Equal($"Write the revision with vericairn records new product --supersedes {product} --by {by} --body - and {body}. "
            + "Commit it with its generated files on a new branch, push the branch from this clone with git push, and merge its pull request on the host. "
            + "If the host's rules block that merge, docs/changes.md#revise-the-product-that-holds-the-settings-097 has the way that lands it.", refused.NextStep);
    }
}
