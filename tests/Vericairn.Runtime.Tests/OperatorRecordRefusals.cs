// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;

namespace Vericairn.Runtime.Tests;

/// <summary>The two refusals of an operator record that could not merge (FIX-273), word for word, for every surface that shows them.</summary>
public static class OperatorRecordRefusals
{
    /// <summary>What the Software Domain Pack says of an entry that lacks the status, when no record shows whether its target has a merge queue.</summary>
    public const string MissingStatus = "The repository requires the checked-push status. Add vericairn/checked-push to the declaration's requiredChecks, "
        + "or relax its hostStatus with an earlier decision. " + QueueToo;

    /// <summary>What a target with a merge queue needs beside the status.</summary>
    public const string QueueToo = "If the target has a merge queue, the status also needs mergeQueue: required, and vericairn-checked-push in queueChecks.";

    /// <summary>What the host has to require, when no record shows whether its target has a merge queue.</summary>
    public const string StatusRule = "vericairn/checked-push, or with a merge queue the job vericairn-checked-push";

    /// <summary>A record under settings that no merge can meet; <paramref name="advice"/> is the Domain Pack's own.</summary>
    public static void AssertSettings(OperatorRecordResponse refused, string product, string by, string advice = MissingStatus, string? rule = StatusRule, bool earlier = false) =>
        AssertRefusal(refused, $"No merge can pass under entry estate of product {product}. {advice}", $"the body of vericairn records show {product}, changed as above",
            rule is null ? null : "Unless the revision relaxes the requirement, make the host's rules for main require " + rule, product, by, earlier ? by : null);

    /// <summary>A revision of the product that holds the settings; <paramref name="unwritable"/> is the rule that stops any command from writing it yet.</summary>
    public static void AssertProduct(OperatorRecordResponse refused, string product, string by, string? unwritable = null, string? advice = null, string? rule = null, bool earlier = false) =>
        AssertRefusal(refused, (unwritable is null ? "" : unwritable + " ")
            + $"This record replaces product {product}, and operator record works under the settings of that product, so it cannot carry the replacement." + (advice is null ? "" : " " + advice),
            unwritable is not null ? "a JSON body that this rule accepts" : "the same JSON body" + (advice is null ? "" : ", completed as above"),
            rule is null ? null : "Make the host's rules for main require " + rule, product, by, earlier ? by : null);

    private static void AssertRefusal(OperatorRecordResponse refused, string reason, string body, string? rule, string product, string by, string? finisher)
    {
        ArgumentNullException.ThrowIfNull(refused);
        Assert.Equal(("refused", false), (refused.Status, refused.Ok));
        Assert.Equal((null, null, null, null), (refused.Record, refused.Branch, refused.Head, refused.Change));
        Assert.Equal(reason + " Nothing was signed, committed or pushed.", refused.Message);
        string[] steps =
        [
            $"Write the revision: vericairn records new product --supersedes {product} --by {by} --body - with {body}.",
            "Commit it with its generated files on a new branch, push the branch from this clone with git push, and merge its pull request on the host.",
            .. rule is null ? Array.Empty<string>() : [rule + "."],
            "Check out main and update it before the next operator record.",
        ];
        Assert.Equal(string.Join("\n", steps.Select((step, index) => $"{index + 1}. {step}"))
            + "\nIf the host blocks the merge, or for more on a step: docs/changes.md#revise-the-product-that-holds-the-settings-097"
            + (finisher is null ? "" : $"\nAn earlier operator action is merged and not finished: run vericairn operator unfinished --finish --by {finisher}."), refused.NextStep);
    }
}
