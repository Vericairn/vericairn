// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Tests;

/// <summary>
/// What must stand on record about a target after each look at it, worked out from the test's own history and with nothing of the product.
/// Each finding of a look has one question. It stands until a look that began after it reads what the finding is about and does not see it.
/// A look adds a question about exactly the findings that have none. A question that was lost is asked before anything newer is read.
/// </summary>
/// <param name="parent">The first parent of a landing in the test's history.</param>
/// <param name="check">Fails the test with a reason when its condition does not hold.</param>
internal sealed class TargetAuditModel(Func<string, string?> parent, Action<bool, string> check)
{
    internal enum About { Commit, Workflow, Visibility, Rules, UnreadCommits, UnreadWorkflow }

    /// <summary>A sentence, what it is about, and for a commit the landing that brought it in.</summary>
    internal sealed record Finding(string Sentence, About About, string? Landing = null)
    {
        internal bool IsUnreadPart => About is About.UnreadCommits or About.UnreadWorkflow;
    }

    /// <summary>One read of the target from its start to its end, or to the tip.</summary>
    internal sealed record Look(int Began, string Start, string? End, bool ReadsTip)
    {
        internal required IReadOnlyList<Finding> Found { get; init; }

        /// <summary>The landings that the look placed, oldest first, and those of them whose first parent it gave.</summary>
        internal IReadOnlyList<string> Placed { get; init; } = [];
        internal IReadOnlyList<string> Linked { get; init; } = [];
        internal bool EndSeen { get; init; }
        internal bool CommitsRead { get; init; }
        internal bool WorkflowRead { get; init; }
        internal bool VisibilityRead { get; init; }
        internal bool RulesRead { get; init; }

        /// <summary>An unread workflow or host setting alone keeps the audit open and asks nothing.</summary>
        internal bool Asks => !CommitsRead || Found.Any(finding => finding.About switch
        {
            About.Visibility => VisibilityRead,
            About.Rules => RulesRead,
            _ => !finding.IsUnreadPart,
        });
    }

    private sealed class Question(string ask, Finding finding, Look look, int asked, IEnumerable<string> part)
    {
        internal string Ask => ask;
        internal Finding Finding => finding;
        internal Look Look => look;
        internal int Asked => asked;
        internal bool Closed { get; set; }

        /// <summary>The landings of an unread part that no look has read since, and the commits from which one has seen its missing end.</summary>
        internal HashSet<string> Unread { get; } = [.. part];
        internal HashSet<string> EndSeenFrom { get; } = [];
    }

    private readonly List<Question> questions = [];
    private readonly Dictionary<string, (Look Look, Finding[] Needed)> lost = new(StringComparer.Ordinal);
    private readonly HashSet<string> linked = new(StringComparer.Ordinal);
    private readonly HashSet<string> sentences = new(StringComparer.Ordinal);

    /// <summary>When the newest look came on record.</summary>
    internal int Recorded { get; private set; }

    /// <summary>The receipts whose findings still wait for their question.</summary>
    internal string[] Lost => [.. lost.Where(item => Open(item.Value.Look, item.Value.Needed).Length > 0).Select(item => item.Key)];

    internal bool WasAsked(string sentence) => questions.Any(question => question.Finding.Sentence == sentence);

    /// <summary>A look is on record.</summary>
    internal void Record(string receipt, Look look, int at)
    {
        Finding[] needed = Take(look);
        if (needed.Length > 0) lost.Add(receipt, (look, needed));
        Recorded = at;
    }

    /// <summary>A look answered and recorded nothing, so all that it found has its question already.</summary>
    internal void Repeat(Look look)
    {
        Finding[] needed = Take(look);
        check(needed.Length == 0, "nobody was asked about: " + Sentences(needed));
    }

    /// <summary>A question is on record. It names what its look found and no question answers for, and nothing else.</summary>
    internal void Ask(string receipt, string ask, string question, int at)
    {
        check(lost.Remove(receipt, out (Look Look, Finding[] Needed) missing), "asked again although nothing was new: " + question);
        Finding[] needed = Open(missing.Look, missing.Needed);
        string[] named = [.. sentences.Where(sentence => question.Contains(sentence, StringComparison.Ordinal))];
        string[] again = [.. named.Except(needed.Select(finding => finding.Sentence), StringComparer.Ordinal)];
        check(again.Length == 0, "asked again about: " + string.Join(" ", again));
        check(named.Length == needed.Length, "the question leaves out a part of: " + Sentences(needed));
        questions.AddRange(needed.Select(finding => new Question(ask, finding, missing.Look, at,
            finding.IsUnreadPart && missing.Look.End is { } end ? Part(missing.Look.Start, end) : [])));
    }

    /// <summary>Whether this ask stands for something that the look found.</summary>
    internal bool Stands(string ask, Look look) => questions.Any(question => question.Ask == ask && look.Found.Any(finding => Answers(question, finding, look)));

    // A look closes what it read and did not see. What it saw and nobody was asked about needs a question.
    private Finding[] Take(Look look)
    {
        check(look.Began > Recorded, "a look counts that began before another one was recorded");
        sentences.UnionWith(look.Found.Select(finding => finding.Sentence));
        linked.UnionWith(look.Linked);
        foreach (Question question in questions.Where(question => question.Asked < look.Began)) Close(question, look);
        return look.Asks ? Open(look, look.Found) : [];
    }

    private Finding[] Open(Look look, IEnumerable<Finding> found) =>
        [.. found.Where(finding => !questions.Any(question => Answers(question, finding, look)))];

    private bool Answers(Question question, Finding finding, Look look)
    {
        if (question.Closed || question.Finding.Sentence != finding.Sentence) return false;
        if (!finding.IsUnreadPart) return true;
        // A question about a part of the history is about each smaller part of it, as far as the record shows that it is one.
        if (!OnLine(question.Look.Start, look.Start) || !OnLine(look.End, question.Look.End)) return false;
        return look.End is { } end ? Part(look.Start, end).Any(question.Unread.Contains) : !question.EndSeenFrom.Contains(look.Start);
    }

    private void Close(Question question, Look look)
    {
        Finding finding = question.Finding;
        bool read = finding.About switch
        {
            About.Visibility => look.VisibilityRead,
            About.Rules => look.RulesRead,
            About.Commit or About.UnreadCommits => look.CommitsRead,
            _ => look.WorkflowRead,
        };
        if (finding.IsUnreadPart)
        {
            if (read) question.Unread.ExceptWith(look.Placed);
            if (look.EndSeen) question.EndSeenFrom.UnionWith(look.Placed.Append(look.Start));
            return;
        }
        // A commit's place is after the landing before it. The look passed that place when it went on from there or saw the tip.
        if (finding.Landing is { } landing && parent(landing) is { } before)
            read &= (look.Start == before || look.Placed.Contains(before)) && (look.ReadsTip || look.End != before);
        question.Closed |= read && look.Found.All(item => item.Sentence != finding.Sentence);
    }

    // The landings after the start, up to the end.
    private IEnumerable<string> Part(string start, string end)
    {
        for (string? commit = end; commit is not null && commit != start; commit = parent(commit)) yield return commit;
    }

    // Whether links that are on record lead from the newer commit to the older one.
    private bool OnLine(string? older, string? newer)
    {
        while (older != newer)
        {
            if (older is null || newer is null || !linked.Contains(newer)) return false;
            newer = parent(newer);
        }
        return true;
    }

    private static string Sentences(IEnumerable<Finding> findings) => string.Join(" ", findings.Select(finding => finding.Sentence));
}
