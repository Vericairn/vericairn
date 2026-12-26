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

/// <summary>What is asked when something leaves the target's branch and comes back, or when the branch is changed in the same way again.</summary>
public sealed partial class GitHubTargetHistoryTests
{
    // Commits: "4<1+3*" is commit 4 with the first parent 1 and the parent 3, and it changes the queue workflow.
    // Looks: "3@2=R,3" moves the branch to 3, audits it from 2, or from 1 when nothing is given, and is asked about the rewrite and commit 3.
    // "M4=" lets a checked merge land as 4, and "O4=" observes that merge again and leaves the branch alone. "2~side" cannot read a side
    // commit of 2. R is a rewrite, X a missing merge, G what could not be read, and W3 the workflow change of 3.
    [Theory]
    [InlineData("two pushes leave together", "2<1 3<2", "3=2,3 1= 3=2,3 3=")]
    [InlineData("a push leaves with the checked merge below it", "2<1 3<2", "M2= 3=3 1= 3=3 3=")]
    [InlineData("pushes of an old copy come back under a new checked merge", "2<1 3<2 4<1+3", "3=2,3 1= M4=2,3 4=")]
    [InlineData("a new checked merge puts the branch right", "2<1 3<2 4<1", "3=2,3 M4= 3=2,3 3=")]
    [InlineData("the branch is reset in the same way again", "2<1 3<2", "3=2,3 2@3=R 2@3= 3@3= 2@3=R 2@3=")]
    [InlineData("it is reset again after two more checked merges", "2<1 3<2 4<3 5<4", "3=2,3 2@3=R M4=3 M5= 2@3=R 2@3=")]
    [InlineData("the same old copy is pushed again", "2<1 3<2 4<2", "3=2,3 4@3=R,4 4@3= 3@3= 4@3=R,4 4@3=")]
    // Orders of the builder's own.
    [InlineData("the branch is only seen without them while it is rewritten", "2<1 3<2 4<1", "3=2,3 4@2=R,4 3=2,3")]
    [InlineData("two rewrites take turns", "2<1 3<2 4<1 5<1", "3=2,3 4@3=R,4 5@3=R,5 4@3=R,4 5@3=R,5")]
    [InlineData("a rewritten branch is moved once more", "2<1 3<2 4<1 5<4", "3=2,3 5@3=R,4,5 4@3=R 4@3= 1@3=R 5@3=R,4,5")]
    [InlineData("a commit is found again only after a look that starts above it", "2<1 3<2 4<3", "4=2,3,4 2@2= 4@3=4 4=3 4=")]
    [InlineData("a push comes back as a side commit and as a landing", "2<1 3<2 4<1 5<4+3", "3=2,3 5=4,5 3=  4=4 5=2,3,5 5=")]
    [InlineData("a workflow change leaves and comes back", "2<1 3<2*", "3=2,3,W3 3= 1= 3=2,3,W3")]
    [InlineData("a workflow change becomes a side commit", "2<1* 3<1 4<3+2", "2=2,W2 4=3,4 2=")]
    [InlineData("only the parents of side commits show that it was gone", "2<1 3<2 4<1 5<3 7<4+5", "4=4 5@3=5 7=2,3,4,7 7=")]
    // A merge's own audit names what came back below a merge that was audited before.
    [InlineData("a push comes back with one later audited merge", "2<1 3<2 4<3", "M3=2 1= M4=2 4=")]
    [InlineData("a push comes back with two later audited merges", "2<1 3<2 4<3 5<4", "M3=2 M4= 1= M5=2 5=")]
    [InlineData("only the newer of two audited merges was gone", "2<1 3<2 4<3 5<4 6<5", "M3=2 M5=4 3= M6=4 6=")]
    [InlineData("only the audit of another merge saw them gone", "2<1 3<2 4<1 5<3", "M3=2 M4=R M5=2 5=")]
    [InlineData("the branch keeps its new line after a rewrite", "2<1 3<2 4<1 5<4", "M3=2 M4=R M5= O4= 5=")]
    // Nothing left, so nothing is asked twice.
    [InlineData("an old merge is observed again below a push", "2<1 3<2", "M2= 3=3 O2= 3= O2= 3=")]
    [InlineData("a checked merge lands on a push", "2<1 3<2 4<3", "2=2 M3= 4=4 O3= 4= 2= 4=4")]
    [InlineData("the branch loses only what is above", "2<1 3<2 4<3", "4=2,3,4 2= 3=3 4=4 3= 2= 3=3")]
    public void WhatComesBackIsAskedAboutAgain(string order, string commits, string looks)
    {
        Assert.NotEmpty(order);
        foreach (bool github in new[] { false, true }) Follow(commits, looks, github);
    }

    [Theory]
    [InlineData("only a look that could not read a side commit saw it gone", "5<1 2<1+5 3<2", "3=2,3,5 2~side=G 3=3 3=")]
    [InlineData("only a look that could not read the workflow saw it gone", "2<1 3<2", "3=2,3 2~workflow=G 3=3 3=")]
    [InlineData("only a look that could not read the workflow saw a merge gone", "2<1 3<2 4<3 5<4", "M4=2,3 2~workflow=G M5=3 5=")]
    // The audit of the merge is not whole, so each observation reads again.
    [InlineData("a merge leaves the branch twice", "2<1 3<2", "M2= M3~workflow= 2= O3=X O3= 1= O3= 3= 2= O3=X O3=")]
    [InlineData("an unread part leaves the branch", "2<1 3<2 4<3", "2=2 4~link=G,4 4~link= 2= 4~link=G,4 4~link=")]
    [InlineData("a gap stays while its newest commits leave", "2<1 3<2 4<3", "4~workflow@2=G,3,4 3~workflow@2= 4~workflow@2=4 4~workflow@2=")]
    [InlineData("a rewritten part is read from an older start", "2<1 3<2 4<1+5 5<1", "3=2,3 4~side@3=R,G,4 4=5 4~list@3=G 4~list@3=")]
    [InlineData("a part of which nothing was listed leaves the branch", "2<1 3<2 4<3", "2=2 4~list=G 4~list= 2= 4~list=G 4~list=")]
    [InlineData("a look that finds nothing new saw it gone", "5<1 2<1+5 3<2", "2~side=G,2 3@2=3 2~side= 2~side= 3@2=3 3@2=")]
    // The look at 4 alone cannot say that 3 is below it. So what the next look shows has to be on record.
    [InlineData("a commit is gone after a look that could not place it", "6<1 2<1+6 3<2 4<2+3", "2~side=G,2 3@2=3 M4~side=G,6 4@4= 2~side= 4=3 4=")]
    [InlineData("an unread look at a later commit ends nothing below it", "2<1 3<2", "2=2 3~link=G,3 2= 3~link=G,3")]
    [InlineData("a side commit stays while the look cannot read it", "2<1 3<1+2", "2=2 3~side=G,3 2=")]
    // Nothing on record says that 11 comes from the merge, so 8 can have come in above it.
    [InlineData("an old merge is seen on another line than a side commit's own", "3<1 8<1 11<3 12<11+8", "M3~workflow= 12@11=8,12 O3= 12@11=")]
    // Nothing on record says whether 2 comes from 3, so 3 can still be below it.
    [InlineData("a look from a later start cannot show what is below it", "2<1 3<2 4<3", "3~link=G,3 4@3=4 3~link=")]
    [InlineData("a look from another start cannot show it either", "2<1 3<2 4<2", "2=2 3~link=G,3 4@2=4 3~link=")]
    [InlineData("the end cannot be read for a while", "2<1 3<2", "3=2,3 3~end=G 3= 3~end=G 3=")]
    public void AnUnreadLookEndsWhatItStillShows(string order, string commits, string looks)
    {
        Assert.NotEmpty(order);
        Follow(commits, looks, github: false);
    }

    private static void Follow(string commits, string looks, bool github)
    {
        const string gap = "A page could not be read.";
        var branch = new TargetBranch { Tip = Sha("1") };
        branch.Add(Sha("1"));
        var nodes = new List<HistoryNode> { new(Sha("1"), OldRoot, []) };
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
        provider.TargetHistory = (start, through) => !github ? branch.Read(start, through, fault)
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
        foreach (string difference in TargetAuditStarts.Compare(fixture.Service.Session.Load(), Assert.True)) TestContext.Current.TestOutputHelper?.WriteLine(difference);

        IEnumerable<string> Named(string question) => Regex.Matches(question, "Target commit `([0-9a-f]{40})` (has|changed)")
            .Select(match => (match.Groups[2].Value == "has" ? "" : "W") + int.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture))
            .Concat(question.Contains("may have been rewritten", StringComparison.Ordinal) ? ["R"] : [])
            .Concat(question.Contains(TargetBranch.Missing, StringComparison.Ordinal) ? ["X"] : [])
            .Concat(question.Contains(gap, StringComparison.Ordinal) ? ["G"] : []);

        // The first checked merge found the branch at the fixture's own head, so that is commit 1.
        static string Sha(string number) => number == "1" ? ChangesFlowTests.Head : Id(int.Parse(number, CultureInfo.InvariantCulture));
    }
}
