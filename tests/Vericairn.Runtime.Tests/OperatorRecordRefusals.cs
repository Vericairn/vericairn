// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;

namespace Vericairn.Runtime.Tests;

/// <summary>The two refusals of an operator record that could not merge (FIX-273), word for word, for every surface that shows them.</summary>
public static class OperatorRecordRefusals
{
    /// <summary>What an entry lacks that does not name the status.</summary>
    public const string Status = "the commit status vericairn/checked-push";

    /// <summary>What an entry lacks that names the status and a merge queue, and not the queue's job.</summary>
    public const string QueueJob = "the queue's job for the status vericairn/checked-push";

    /// <summary>What a target with a merge queue needs beside the status.</summary>
    public const string QueueNeeds = "A merge queue also needs mergeQueue: required, and its job, vericairn-checked-push, in queueChecks.";

    /// <summary>The same for an entry that declares a queue, which the target may not have.</summary>
    public const string QueueDeclared = QueueNeeds + " Without a queue take both out.";

    /// <summary>What the host has to require once the revision has landed.</summary>
    public const string HostStep = "If you named the status, make the host's rules for main require it. With a queue: the job, once a workflow you add (see guide) reports it.";

    /// <summary>The two ways that the Software Domain Pack offers, with what it says of a <paramref name="queue"/>.</summary>
    public static string Ways(string queue = QueueNeeds) => "- Name that status in requiredChecks. The host then blocks every pull request not from operator record. " + queue
        + "\n- Or relax it: hostStatus: none and requiresReader: true in settings, a decision in relaxations (guide, step 1). Unchecked changes can land.";

    /// <summary>
    /// A record under settings that no merge can meet: what they lack, and how the entry changes. A pack that only states a <paramref name="rule"/>
    /// has it repeated.
    /// </summary>
    public static void AssertSettings(OperatorRecordResponse refused, string product, string by, string lacks = Status, string? change = null, string? rule = null, bool earlier = false) =>
        AssertRefusal(refused, "The settings of this repository allow no merge yet. " + (rule ?? $"They lack {lacks}."),
            [$"Run vericairn records show {product} and keep only its body value. Change the changes.repositories entry with key estate"
                + (rule is null ? ":\n" + (change ?? Ways()) : " as said above.")],
            "that JSON", rule is null, product, by, earlier);

    /// <summary>A revision of the product that holds the settings; <paramref name="unwritable"/> is the rule that stops any command from writing it yet.</summary>
    public static void AssertProduct(OperatorRecordResponse refused, string product, string by, string? unwritable = null, string? lacks = null, string? change = null, bool earlier = false) =>
        AssertRefusal(refused, $"A revision of product {product} cannot go through operator record, which works under its settings."
            + (lacks is null ? "" : $" The new ones lack {lacks}.") + (unwritable is null ? "" : " " + unwritable),
            change is null ? [] : ["In your JSON change the changes.repositories entry with key estate:\n" + change],
            unwritable is not null ? "a JSON body that this rule accepts" : change is null ? "your JSON" : "that JSON", change is not null, product, by, earlier);

    private static void AssertRefusal(OperatorRecordResponse refused, string reason, string[] first, string json, bool host, string product, string by, bool earlier)
    {
        ArgumentNullException.ThrowIfNull(refused);
        Assert.Equal(("refused", false), (refused.Status, refused.Ok));
        Assert.Equal((null, null, null, null), (refused.Record, refused.Branch, refused.Head, refused.Change));
        Assert.Equal("Nothing was signed. " + reason, refused.Message);
        string[] steps =
        [
            .. first,
            $"Pipe {json} into vericairn records new product --supersedes {product} --by {by} --body -",
            "Commit every new record and generated file on a new branch, push it with git push from this clone and merge its pull request on the host.",
            .. host ? [HostStep] : Array.Empty<string>(),
            "Check out main and update it before the next operator record.",
        ];
        Assert.Equal(string.Join("\n", steps.Select((step, index) => $"{index + 1}. {step}"))
            + "\nVericairn's guide, not the estate's, also for a merge the host blocks: docs/changes.md#revise-the-product-that-holds-the-settings-097"
            + (earlier ? $"\nAn earlier operator action is merged and not finished: run vericairn operator unfinished --finish --by {by}." : ""), refused.NextStep);
    }
}
