// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.RegularExpressions;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

/// <summary>What each audit names when something leaves the target's branch and comes back. Version 0.9.7 named the same before FIX-267.</summary>
public sealed partial class GitHubTargetHistoryTests
{
    // Commits: "4<1+3*" is commit 4 with the first parent 1 and the parent 3, and it changes the queue workflow. The first checked merge finds the
    // branch at commit 1, and commit 0 is older.
    // Looks: "3@2=R,3" moves the branch to 3, audits it from 2, or from 1 when nothing is given, and is asked about the rewrite and commit 3.
    // "M4=" lets a checked merge land as 4, and "O4=" observes that merge again and leaves the branch alone. "3~link" cannot read the parent
    // of 3, and "3~workflow" cannot read its workflow, which asks nothing and leaves the audit open. R is a rewrite, X a missing merge, G what
    // could not be read, and W3 the workflow change of 3.
    [Theory]
    // Review 1364: the next merge says nothing about the push that came back, and the audit on demand names it.
    [InlineData("a checked merge lands on an old copy, and the branch goes back", "3<1 4<3 8<0 5<8 6<4", "M4=3 M5=R,8 M6= 6=3")]
    [InlineData("a push comes back below an audited merge", "2<1 3<2 4<3", "M3=2 1= M4= 4=2")]
    [InlineData("two pushes leave together and come back", "2<1 3<2", "3=2,3 1= 3=2,3 3=2,3")]
    [InlineData("pushes of an old copy come back under a new checked merge", "2<1 3<2 4<1+3", "3=2,3 1= M4=2,3 4=2,3")]
    [InlineData("the branch is reset in the same way again", "2<1 3<2 4<2", "3=2,3 2@3=R 2@3=R 4@3=R,4 3@3= 4@3=R,4")]
    [InlineData("a workflow change leaves and comes back", "2<1 3<2*", "3=2,3,W3 1= 3=2,3,W3")]
    // The audit of a merge after a rewrite is not whole, so the next merge's audit starts where this one did and says the same.
    [InlineData("the branch keeps its new line after a rewrite", "2<1 3<2 4<1 5<4", "M3=2 M4=R M5=R O4=R 5=")]
    // An older merge without a whole audit is observed again after a later merge was audited. The audit starts after the later one, so it finds
    // that the branch was put back. Where the branch was not put back, it says that the older merge is missing although it is there.
    [InlineData("the branch is put back to an older merge", "2<1 3<2 4<2", "M2~workflow= M3= 2= O2=R O2=R M4=R 4=")]
    [InlineData("an older merge is observed below a later audited one", "2<1 3<2 4<3", "M2~workflow= M3= O2=X 3= O2=X M4= 4=")]
    public void EachAuditNamesAllThatItFinds(string order, string commits, string looks)
    {
        Assert.NotEmpty(order);
        foreach (bool github in new[] { false, true }) Follow(commits, looks, github);
    }

    [Theory]
    [InlineData("a part of the history stays unread", "2<1 3<2", "3~link=G,3 3~link=G,3 3=2,3 3~link=G,3")]
    [InlineData("the end cannot be read for a while", "2<1 3<2", "3=2,3 3~end=G 3~end=G 3=2,3")]
    [InlineData("a merge without a whole audit leaves the branch", "2<1 3<2", "M2= M3~workflow= 2= O3=X O3=X 3= O3= 2= O3=")]
    public void AnUnreadPartIsNamedByEachAudit(string order, string commits, string looks)
    {
        Assert.NotEmpty(order);
        Follow(commits, looks, github: false);
    }

    private static void Follow(string commits, string looks, bool github)
    {
        const string gap = "A page could not be read.";
        var branch = new TargetBranch { Tip = Sha("1") };
        branch.Add(Sha("0"));
        branch.Add(Sha("1"), Sha("0"));
        var nodes = new List<HistoryNode> { new(Sha("0"), OldRoot, []), new(Sha("1"), OldRoot, [Sha("0")]) };
        foreach (string commit in commits.Split(' '))
        {
            string[] parts = commit.TrimEnd('*').Split('<', '+');
            string[] parents = [.. parts[1..].Select(Sha)];
            bool changes = commit.EndsWith('*');
            string before = nodes.Find(node => node.Sha == parents[0])!.Tree;
            branch.Add(new TargetBranch.Commit(Sha(parts[0]), parents, changes));
            nodes.Add(new(Sha(parts[0]), !changes ? before : before == OldRoot ? NewRoot : OldRoot, parents));
        }

        TargetBranch.Fault? fault = null;
        var provider = new TargetAuditTests.AuditProvider();
        provider.TargetHistory = (start, through) => !github || fault is not null ? branch.Read(start, through, fault)
            : PagedHost(nodes, branch.Tip, [], mergeBase: MergeBase(nodes.ToDictionary(node => node.Sha, StringComparer.Ordinal), start, branch.Tip), commitList: true)
                .ObserveTargetHistory(Repository, "main", start, through, TestContext.Current.CancellationToken);
        using var fixture = new Fixture(provider: provider);
        fixture.SeedPull();
        string by = fixture.Estate.OperatorId;
        var merges = new Dictionary<string, string>(StringComparer.Ordinal);
        var asks = new HashSet<string>(StringComparer.Ordinal);
        string done = "";
        foreach (string look in looks.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            done += " " + look;
            Match parts = Regex.Match(look, "^([MO]?)([0-9]+)(?:~([a-z]+))?(?:@([0-9]+))?=(.*)$");
            string commit = Sha(parts.Groups[2].Value);
            if (parts.Groups[1].Value != "O") branch.Tip = commit;
            fault = parts.Groups[3].Success ? new(parts.Groups[3].Value, commit, gap) : null;
            ChangeResponse answer;
            if (parts.Groups[1].Value == "O") answer = fixture.Service.ChangesObserve(new(merges[commit], by));
            else if (parts.Groups[1].Value == "")
                answer = fixture.Service.ChangesAudit(new(fixture.Product, by) { From = Sha(parts.Groups[4].Success ? parts.Groups[4].Value : "1") });
            else
            {
                string number = (merges.Count + 1).ToString(CultureInfo.InvariantCulture);
                fixture.Provider.Memory.MergeCommit = commit;
                fixture.Provider.Memory.SetTarget("Example/widget", new("main", commit, Checks(commit)));
                fixture.Provider.Memory.Set("Example/widget", new(number, "work/change", "main", ChangesFlowTests.Head, "open", null, Checks(ChangesFlowTests.Head)));
                answer = fixture.Service.ChangesMerge(fixture.Merge with { PullRequest = number });
                Assert.True(answer.Ok, answer.Message);
                merges.Add(commit, answer.Operation!.Id);
            }

            EstateModel model = fixture.Service.Session.Load();
            string[] questions = [.. model.Current("ask").Where(ask => asks.Add(ask.Id)).Select(ask => EstateModel.BodyString(ask, "question")!)];
            string expected = string.Join(',', parts.Groups[5].Value.Split(',').Order(StringComparer.Ordinal));
            Assert.True(expected == string.Join(',', questions.SelectMany(Named).DefaultIfEmpty("").Order(StringComparer.Ordinal)),
                $"{(github ? "GitHub" : "memory")}, after{done}: {(questions.Length == 0 ? "nothing was asked" : string.Join(" ", questions))} {answer.Message}");
        }
        Assert.Equal(0, fixture.Service.Validate().Errors);
        TargetAuditStarts.Compare(fixture.Service.Session.Load(), Assert.True);

        IEnumerable<string> Named(string question) => Regex.Matches(question, "Target commit `([0-9a-f]{40})` (has|changed)")
            .Select(match => (match.Groups[2].Value == "has" ? "" : "W") + int.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture))
            .Concat(question.Contains("may have been rewritten", StringComparison.Ordinal) ? ["R"] : [])
            .Concat(question.Contains(TargetBranch.Missing, StringComparison.Ordinal) ? ["X"] : [])
            .Concat(question.Contains(gap, StringComparison.Ordinal) ? ["G"] : []);

        // The first checked merge found the branch at the fixture's own head, so that is commit 1.
        static string Sha(string number) => number switch { "0" => Basis, "1" => ChangesFlowTests.Head, _ => Id(int.Parse(number, CultureInfo.InvariantCulture)) };
    }
}
