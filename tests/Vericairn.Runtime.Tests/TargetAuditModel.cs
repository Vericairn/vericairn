// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Tests;

/// <summary>
/// What must stand on record about a target after each look at it, worked out from the test's own branch and with nothing of the product.
/// Each look that is on record has its own question about all that it found, whatever an earlier question says. A question that was lost is
/// asked before a newer look comes on record. What is asked about again is right, so the model only counts it.
/// </summary>
/// <param name="check">Fails the test with a reason when its condition does not hold.</param>
internal sealed class TargetAuditModel(Action<bool, string> check)
{
    /// <summary>A sentence about the target, and whether it needs a question when the look found nothing else.</summary>
    internal sealed record Finding(string Sentence, bool Asks = true);

    /// <summary>One read of the branch from its start, whether it read all of it and the host's settings, and what it found.</summary>
    internal sealed record Look(int Began, string Start, bool Whole, IReadOnlyList<Finding> Found);

    private readonly Dictionary<string, Look> unasked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> asks = new(StringComparer.Ordinal);
    private readonly HashSet<string> sentences = new(StringComparer.Ordinal);
    private readonly HashSet<string> asked = new(StringComparer.Ordinal);

    /// <summary>When the newest look came on record.</summary>
    internal int Recorded { get; private set; }

    /// <summary>How many findings the questions name, and how many of them an earlier question had named already.</summary>
    internal (int All, int Again) Named { get; private set; }

    /// <summary>The receipts whose question is still missing.</summary>
    internal string[] Lost => [.. unasked.Keys];

    /// <summary>Whether a question names this. An audit may start after a commit only then.</summary>
    internal bool IsAsked(string sentence) => asked.Contains(sentence);

    /// <summary>A look is on record.</summary>
    internal void Record(string receipt, Look look, int at)
    {
        check(look.Began > Recorded, "a look counts that began before another one was recorded");
        check(unasked.Count == 0, "a look came on record while an earlier question was missing");
        sentences.UnionWith(look.Found.Select(finding => finding.Sentence));
        if (look.Found.Any(finding => finding.Asks)) unasked.Add(receipt, look);
        Recorded = at;
    }

    /// <summary>A question is on record. It names all that its look found, and nothing else.</summary>
    internal void Ask(string receipt, string ask, string question)
    {
        check(unasked.Remove(receipt, out Look? look), "a second question about one look, or one that nothing needs: " + question);
        string[] named = [.. sentences.Where(sentence => question.Contains(sentence, StringComparison.Ordinal))];
        string[] found = [.. look!.Found.Select(finding => finding.Sentence)];
        check(found.All(named.Contains), "the question leaves out: " + string.Join(" ", found.Except(named)));
        check(named.All(found.Contains), "the look did not find: " + string.Join(" ", named.Except(found)));
        asks.Add(receipt, ask);
        Named = (Named.All + named.Length, Named.Again + named.Count(asked.Contains));
        asked.UnionWith(named);
    }

    /// <summary>The command answered with this receipt, so its question is on record, and the answer gives it.</summary>
    internal void Answered(string receipt, string? ask)
    {
        check(!unasked.ContainsKey(receipt), "nobody was asked about what the look found");
        check(asks.GetValueOrDefault(receipt) == ask, "the answer gives another question than the one of its look");
    }
}
