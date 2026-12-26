// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Tests;

/// <summary>
/// What must stand on record about a target after each look at it, worked out from the test's own branch and with nothing of the product.
/// Each finding of a look has one question. It stands until a look that began after it saw the branch without what the finding is about, or
/// read it otherwise. What the branch then held decides, and never what the product concluded. A look adds a question about exactly the
/// findings that have none. A question that was lost is asked before anything newer is read.
/// </summary>
/// <remarks>
/// A record cannot always show what was true. A look does not say what is below its own start when no other look has read that, and an audit
/// of an old merge does not say what is gone from above it. A question whose finding was over for such a look alone is doubtful: asking again
/// and not asking are both right for it. A question whose finding was never over is never doubtful, and must not be asked again.
/// </remarks>
/// <param name="branch">The test's branch.</param>
/// <param name="check">Fails the test with a reason when its condition does not hold.</param>
internal sealed class TargetAuditModel(TargetBranch branch, Action<bool, string> check)
{
    internal enum About { Commit, Workflow, Visibility, Rules, UnreadCommits, UnreadWorkflow, Rewritten, Missing }

    /// <summary>A sentence, what it is about, and for a commit its id and the landing that brought it in.</summary>
    internal sealed record Finding(string Sentence, About About, string? Commit = null, string? Landing = null)
    {
        internal bool IsUnreadPart => About is About.UnreadCommits or About.UnreadWorkflow;
    }

    /// <summary>One read of the branch from its start to its end while the branch was at its tip. The audit of a merge was requested then.</summary>
    internal sealed record Look(int Began, string Start, string? End, string Tip, int? Requested)
    {
        internal required IReadOnlyList<Finding> Found { get; init; }

        /// <summary>The landings and side commits that the look placed, and those whose first parent it gave.</summary>
        internal IReadOnlyList<string> Landings { get; init; } = [];
        internal IReadOnlyList<string> Sides { get; init; } = [];
        internal IReadOnlyList<string> Linked { get; init; } = [];
        internal bool EndSeen { get; init; }
        internal bool Rewritten { get; init; }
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

    private enum State { Over, Doubtful, Stands }

    private sealed class Question(string ask, Finding finding, Look look, int asked, IEnumerable<string> part)
    {
        internal string Ask => ask;
        internal Finding Finding => finding;
        internal Look Look => look;
        internal int Asked => asked;
        internal bool Over { get; set; }
        internal bool Doubtful { get; set; }

        /// <summary>Ends of the branch at which it had the commit although the look did not list it.</summary>
        internal List<string> Unlisted { get; } = [];

        /// <summary>The landings of an unread part that no look has read since, and the commits from which one has seen its missing end.</summary>
        internal HashSet<string> Unread { get; } = [.. part];
        internal HashSet<string> EndSeenFrom { get; } = [];
    }

    private readonly List<Question> questions = [];
    private readonly Dictionary<string, (Look Look, Finding[] Needed, Finding[] Doubtful)> unasked = new(StringComparer.Ordinal);
    private readonly HashSet<string> linked = new(StringComparer.Ordinal);
    private readonly HashSet<(string Commit, string Landing)> landed = [];
    private readonly HashSet<string> sentences = new(StringComparer.Ordinal);

    /// <summary>When the newest look came on record.</summary>
    internal int Recorded { get; private set; }

    /// <summary>How many findings the looks had, and for how many of them asking again and not asking were both right.</summary>
    internal (int All, int Doubtful) Judged { get; private set; }

    /// <summary>The receipts whose findings still wait for their question.</summary>
    internal string[] Lost => [.. unasked.Where(item => item.Value.Needed.Any(finding => Of(finding, item.Value.Look) == State.Over)).Select(item => item.Key)];

    /// <summary>Whether a question names this and still stands. An audit may start after a commit only then.</summary>
    internal bool IsAsked(string sentence) => questions.Any(question => question.Finding.Sentence == sentence && !question.Over);

    /// <summary>A look is on record.</summary>
    internal void Record(string receipt, Look look, int at)
    {
        (Finding[] needed, Finding[] doubtful) = Take(look);
        if (needed.Length + doubtful.Length > 0) unasked.Add(receipt, (look, needed, doubtful));
        Recorded = at;
    }

    /// <summary>A look answered and recorded nothing, so all that it found has its question already.</summary>
    internal void Repeat(Look look)
    {
        (Finding[] needed, Finding[] doubtful) = Take(look);
        check(needed.Length == 0, "nobody was asked about: " + Sentences(needed));
        foreach (Finding finding in doubtful) Stand(finding, look);
    }

    /// <summary>The command answered with this receipt, so the question of each of its findings is on record.</summary>
    internal void Answered(string receipt)
    {
        if (!unasked.Remove(receipt, out var item)) return;
        check(!item.Needed.Any(finding => Of(finding, item.Look) == State.Over), "nobody was asked about: " + Sentences(item.Needed));
        foreach (Finding finding in item.Doubtful) Stand(finding, item.Look);
    }

    /// <summary>A question is on record. It names what its look found and no question answers for, and nothing else.</summary>
    internal void Ask(string receipt, string ask, string question, int at)
    {
        check(unasked.Remove(receipt, out var item), "asked again although nothing was new: " + question);
        Finding[] needed = [.. item.Needed.Where(finding => Of(finding, item.Look) == State.Over)];
        Finding[] doubtful = [.. item.Doubtful.Where(finding => Of(finding, item.Look) == State.Doubtful)];
        HashSet<string> named = [.. sentences.Where(sentence => question.Contains(sentence, StringComparison.Ordinal))];
        Finding[] missing = [.. needed.Where(finding => !named.Contains(finding.Sentence))];
        check(missing.Length == 0, "the question leaves out: " + Sentences(missing));
        Finding[] asked = [.. needed.Concat(doubtful).Where(finding => named.Contains(finding.Sentence))];
        string[] again = [.. named.Except(asked.Select(finding => finding.Sentence), StringComparer.Ordinal)];
        check(again.Length == 0, "asked again about: " + string.Join(" ", again));
        foreach (Finding finding in doubtful)
            if (!named.Contains(finding.Sentence)) Stand(finding, item.Look);
            else foreach (Question earlier in questions.Where(earlier => Judge(earlier, finding, item.Look) == State.Doubtful)) earlier.Over = true;
        questions.AddRange(asked.Select(finding => new Question(ask, finding, item.Look, at,
            finding.IsUnreadPart && item.Look.End is { } end ? Part(item.Look.Start, end) : [])));
    }

    /// <summary>Whether this ask stands for something that the look found.</summary>
    internal bool Stands(string ask, Look look) => questions.Any(question => question.Ask == ask && look.Found.Any(finding => Judge(question, finding, look) != State.Over));

    // A look ends what the branch no longer held when it was read. What it saw and nobody was asked about needs a question.
    private (Finding[] Needed, Finding[] Doubtful) Take(Look look)
    {
        check(look.Began > Recorded, "a look counts that began before another one was recorded");
        sentences.UnionWith(look.Found.Select(finding => finding.Sentence));
        linked.UnionWith(look.Linked);
        landed.UnionWith(look.Found.Where(finding => finding.Commit is not null).Select(finding => (finding.Commit!, finding.Landing!)));
        foreach (Question question in questions.Where(question => !question.Over))
        {
            if (question.Asked < look.Began) question.Over = Ends(question, look);
            // A lost question that came on record while the look was read has the look's own second.
            else question.Doubtful |= look.Found.All(finding => finding.Sentence != question.Finding.Sentence);
        }
        if (!look.Asks) return ([], []);
        ILookup<State, Finding> found = look.Found.ToLookup(finding => Of(finding, look));
        Judged = (Judged.All + look.Found.Count, Judged.Doubtful + found[State.Doubtful].Count());
        return ([.. found[State.Over]], [.. found[State.Doubtful]]);
    }

    private State Of(Finding finding, Look look) => questions.Select(question => Judge(question, finding, look)).DefaultIfEmpty(State.Over).Max();

    // Whether a question answers for a finding, by what the looks since then saw.
    private State Judge(Question question, Finding finding, Look look)
    {
        if (question.Over || question.Finding.Sentence != finding.Sentence) return State.Over;
        if (finding.About == About.Missing && question.Look.End != look.End) return State.Over;
        if (finding.IsUnreadPart || finding.About == About.Rewritten)
        {
            // A question about a part of the history is about each smaller part of it, as far as the record shows that it is one.
            if (!OnLine(question.Look.Start, look.Start) || !OnLine(look.End, question.Look.End)) return State.Over;
            if (finding.IsUnreadPart && !(look.End is { } end ? Part(look.Start, end).Any(question.Unread.Contains) : !question.EndSeenFrom.Contains(look.Start))) return State.Over;
        }
        string[] places = [.. new[] { question.Finding.Landing, finding.Landing, question.Look.End, look.End }.OfType<string>()];
        return question.Doubtful || question.Unlisted.Exists(end => !places.Any(place => OnLine(place, end))) ? State.Doubtful : State.Stands;
    }

    private void Stand(Finding finding, Look look)
    {
        foreach (Question question in questions.Where(question => Judge(question, finding, look) == State.Doubtful))
        {
            question.Doubtful = false;
            question.Unlisted.Clear();
        }
    }

    // Whether the look ended what a question is about. What the look cannot show, although it was so, makes the question doubtful.
    private bool Ends(Question question, Look look)
    {
        Finding finding = question.Finding;
        string? end = look.EndSeen ? look.End : null;
        // The audit of a merge saw the whole branch when the merge landed, which was after its request.
        bool saw = end is not null && (look.Requested is not { } requested || requested > question.Asked);
        bool found = look.Found.Any(item => item.Sentence == finding.Sentence);
        switch (finding.About)
        {
            case About.Visibility: return look.VisibilityRead && !found;
            case About.Rules: return look.RulesRead && !found;
            case About.Missing:
                if (end is not null && branch.Line(end).Contains(question.Look.End)) return OnLine(question.Look.End, end) || Doubt();
                return branch.Line(look.Tip).Contains(question.Look.End) && Doubt();
            case About.Rewritten when end is not null && branch.Line(end).Contains(question.Look.Start):
                return OnLine(question.Look.Start, end) || Doubt();
            case About.Rewritten when branch.Line(look.Tip).Contains(question.Look.Start): return Doubt();
            case About.UnreadCommits or About.UnreadWorkflow:
                bool read = (finding.About == About.UnreadCommits ? look.CommitsRead : look.WorkflowRead) && !look.Rewritten;
                if (read) question.Unread.ExceptWith(look.Landings);
                // A look from an older start to the same end, or past it, read all that the end has and the start does not.
                bool past = read && branch.Reach(question.Look.Start).Contains(look.Start) && question.Look.End is { } last && look.Landings.Contains(last);
                if (past && OnLine(look.Start, question.Look.Start)) question.Unread.Clear();
                else if (past) Doubt();
                if (end is not null) question.EndSeenFrom.UnionWith(look.Landings.Append(look.Start));
                if (question.Look.End is null) return false;
                // All that the branch then had after the same start was read, whatever it was.
                if (saw && read && look.Start == question.Look.Start) return true;
                break;
        }

        string commit = finding.Commit ?? question.Look.End!;
        bool had = branch.Reach(end ?? look.Tip).Contains(commit);
        if (!saw) return end is not null && !branch.Reach(look.Tip).Contains(commit) && Doubt();
        if (had)
        {
            // The end of an unread part can be a side commit now, and then other landings brought in what the part lacks.
            if (finding.IsUnreadPart) return !branch.Line(end!).Contains(commit) && Doubt();
            if (look.CommitsRead && !look.Landings.Contains(commit) && !look.Sides.Contains(commit)) question.Unlisted.Add(end!);
            return false;
        }
        if (finding.IsUnreadPart) return !found && Doubt();
        // A look that starts later shows it only when the record says where each line with the commit meets the branch.
        return OnLine(end, finding.Landing ?? commit) || look.CommitsRead
            && (landed.Where(place => place.Commit == commit).Select(place => place.Landing).Append(commit).All(landing => Oldest(landing) == Oldest(end!))
            || look.Start == question.Look.Start && finding.Commit is not null) || Doubt();

        bool Doubt()
        {
            question.Doubtful = true;
            return false;
        }
    }

    // The landings after the start, up to the end.
    private IEnumerable<string> Part(string start, string end) => branch.Line(end).TakeWhile(commit => commit != start);

    // Whether links that are on record lead from the newer commit to the older one.
    private bool OnLine(string? older, string? newer)
    {
        while (older != newer)
        {
            if (older is null || newer is null || !linked.Contains(newer)) return false;
            newer = branch.Parent(newer);
        }
        return true;
    }

    private string Oldest(string commit) => branch.Line(commit).First(landing => !linked.Contains(landing));

    private static string Sentences(IEnumerable<Finding> findings) => string.Join(" ", findings.Select(finding => finding.Sentence));
}
