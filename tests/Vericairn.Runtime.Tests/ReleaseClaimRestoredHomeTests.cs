// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using static Vericairn.Runtime.Tests.ReleaseClaimWorld;
using World = Vericairn.Runtime.Tests.ReleaseClaimWorld;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// A Vericairn home that is put back as a whole, its records and its journal, goes on from there, and then gets the newest records. What
/// they say is news to the journal and to every stop that was held meanwhile, although it is older than that stop. So is a record from a
/// computer whose clock is behind. The letters of a chain are those of <see cref="ReleaseClaimRuleTests.Chains"/>.
/// </summary>
public abstract class ReleaseClaimRestoredHome
{
    // What the home does before the newest records come: refused again, held, held and refused, canceled, or refused by the last check.
    // None of these starts a build, which a home that was put back cannot know better.
    private static readonly string[] Meanwhile = ["b", "h", "e", "eh", "em", "c", "ec", "a", "ae"];

    // What the first home did: a build, a lost answer or a cancellation at the end, and what came before.
    private static readonly string[] First = ["s", "l", "hs", "hl", "bhs", "acs", "es", "el", "ec", "ehs", "ehl", "ehc", "ems", "hes", "hel", "hec", "aes", "ael", "ens"];

    protected static TheoryData<string> Chains(int part) => new(First.Where((_, index) => index % 2 == part));

    protected static void WhatTheNewestRecordsSay(string chain, bool secondHome)
    {
        using var world = new World(secondHome);
        List<Copy> copies = world.Run(chain);
        Copy newest = copies[^1];
        int cases = 0, settled = 0;
        for (int backup = 0; backup < copies.Count - 1; backup++)
        {
            foreach (string meanwhile in Meanwhile)
            {
                foreach (bool settles in new[] { false, true })
                {
                    world.GoTo(1);
                    world.Restore(newest, newest, $"{chain}, put back to the moment after step {backup}{(secondHome ? " in a second home" : "")}, then {meanwhile}, then the newest records");
                    if (secondHome)
                    {
                        world.GoTo(2);
                        world.Restore(newest, newest with { Builds = 0 });
                    }

                    world.PutBack(copies[backup]);
                    int before = world.Builds;
                    foreach (char letter in meanwhile) world.Step(letter);
                    // It went on by itself, before it knew more.
                    if (world.Builds > before) continue;
                    RecordEnvelope? own = world.LastDispatch;
                    world.Pull(newest);
                    if (settles && (own is null || !world.Settle(own))) continue;
                    if (settles) settled++;
                    cases++;

                    // Nothing else holds a build back any longer, and the resumption comes before a cancellation of this home's own.
                    world.Correct();
                    world.Do(Command.Resume);
                    foreach (Command command in Enum.GetValues<Command>()) world.Do(command);
                    world.TryEveryWayOut();
                    world.CancelByHand();
                    world.Do(Command.Resume);

                    // The world holds that no build is followed by another or by a record that says otherwise. Here no build follows at all: the
                    // newest records tell of a build, of an outcome that nobody knows, or of a release that a person canceled. Only a person who
                    // settles their own cancellation away lets such a release go on.
                    Assert.True(world.Open && (world.Builds == before || settles && chain.EndsWith('c')), world.Trace);
                }
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{chain}{(secondHome ? ", in a second home" : "")}: {cases} cases, {settled} of them settled by a person.");
        Assert.True(cases > 0);
    }
}

/// <summary>In one home, the first part of the chains.</summary>
public sealed class ReleaseClaimRestoredHomeTests : ReleaseClaimRestoredHome
{
    public static TheoryData<string> Chains() => Chains(0);

    [Theory]
    [MemberData(nameof(Chains))]
    public void TheNewestRecordsHaveTheLastWord(string chain) => WhatTheNewestRecordsSay(chain, secondHome: false);
}

/// <summary>In one home, the second part of the chains.</summary>
public sealed class ReleaseClaimRestoredHomeMoreTests : ReleaseClaimRestoredHome
{
    public static TheoryData<string> Chains() => Chains(1);

    [Theory]
    [MemberData(nameof(Chains))]
    public void TheNewestRecordsHaveTheLastWord(string chain) => WhatTheNewestRecordsSay(chain, secondHome: false);
}

/// <summary>What the answers say there, and the second home and the clock.</summary>
public sealed class ReleaseClaimRestoredHomeAnswerTests : ReleaseClaimRestoredHome
{
    [Theory]
    [InlineData("hs")]
    [InlineData("hes")]
    [InlineData("hec")]
    public void ASecondHomeFromThatBackupKeepsTheRule(string chain) => WhatTheNewestRecordsSay(chain, secondHome: true);

    [Fact]
    public void AStopThatWasHeldWithoutTheNewestRecordsIsNotResumedToASecondBuild()
    {
        // The release was refused, the home was backed up, and the next submission started run 1000. The home is put back as a whole. The next
        // submission there is held and approved, and then the newest records are pulled in.
        using var world = new World();
        List<Copy> copies = world.Run("hs");
        string run = world.LastRun!;
        RecordEnvelope started = world.ReleaseRecord;
        world.PutBack(copies[1]);
        world.Step('e');
        RecordEnvelope stop = Assert.Single(world.Stops());
        Assert.NotNull(world.Approve(stop));
        world.Pull(copies[2]);
        Assert.Equal(started.Id, world.ReleaseRecord.Id);
        RecordReference[] signed = world.Operations();
        world.Correct();

        // Before the resumption the operator looks at the release and asks for its reconciliation, as in the chain that was found.
        foreach (Command command in new[] { Command.Observe, Command.Reconcile })
        {
            world.Do(command);
            Assert.Contains("Dispatch remains held", world.Answers[^1].Message, StringComparison.Ordinal);
        }

        foreach (Command command in new[] { Command.Resume, Command.SubmitReconciled, Command.Cancel })
        {
            world.Do(command);
            Assert.Equal($"Operation {started.Id} records a start of release 1.0.0 apart from its stop {stop.Id}, and names run {run}. It counts as started, so the release is neither resumed nor canceled. "
                + "Next: observe the release, which records the build of that run when the provider proves it. If the run failed, use the next version number, for example 1.0.1.", world.Answers[^1].Message);
        }

        Assert.True(world.Builds == 1 && signed.SequenceEqual(world.Operations()), world.Trace);

        world.Finish();
        world.Do(Command.Observe);
        Assert.True(Assert.Single(world.Answers) is { Ok: true, Status: "observed-success" }, world.Trace);
        Assert.Equal(0, world.Service.Validate().Errors);
    }

    /// <summary>What a person recorded of the release before the home was put back, one record a letter as in <see cref="ReleaseClaimPerson"/>.</summary>
    public static TheoryData<string, string> Recorded()
    {
        var recorded = new TheoryData<string, string>();
        foreach (string refused in new[] { "h", "b", "a" })
            foreach (string said in new[] { "D", "d", "U", "u", "UF", "uf", "C", "UC" })
                if (refused != "a" || said != "C") recorded.Add(refused, said);
        return recorded;
    }

    [Theory]
    [MemberData(nameof(Recorded))]
    public void WhatAPersonRecordedBeforeTheHoldCountsWhenItComesBack(string refused, string said)
    {
        // Refused by the host, before the call or by a changed admission, and backed up. A person then starts the build themselves or cancels the
        // release. The home is put back, the release is held there and approved, and the person's records come back with a pull.
        using var world = new World();
        Copy backup = world.Run(refused)[^1];
        if (said != "C") world.StartOutside();
        Assert.True(ReleaseClaimPerson.Write(world, said, ofTheStop: false), world.Trace);
        Copy newest = world.Take();
        string statement = world.ReleaseRecord.Id;
        world.PutBack(backup);
        world.Step('e');
        Assert.NotNull(world.Approve(world.Stops()[^1]));
        world.Pull(newest);
        Assert.Equal(statement, world.ReleaseRecord.Id);
        RecordReference[] signed = world.Operations();
        int builds = world.Builds;
        world.Correct();

        foreach (Command command in new[] { Command.Resume, Command.SubmitReconciled, Command.Observe })
        {
            world.Do(command);
            Assert.True(world.Answers[^1].Recovery is { Evidence: "canceled", NextAction: "none" } == said.EndsWith('C'), world.Trace);
        }

        Assert.True(world.Builds == builds && signed.SequenceEqual(world.Operations()), world.Trace);
        world.TryEveryWayOut();
        Assert.True(world.Builds == builds, world.Trace);
    }

    [Theory]
    [InlineData("heh")]
    [InlineData("heb")]
    public void TheCancellationOfAnEarlierStopEndsTheReleaseToo(string chain)
    {
        // The host refused the first approved stop, and the release is held by the next one. A cancellation of the first one can have been written
        // before there was a second, in a home that was put back since. The records do not say which.
        using var world = new World();
        world.Run(chain);
        RecordEnvelope[] stops = world.Stops();
        Assert.Equal(2, stops.Length);
        WriteOutcome written = world.ByHand(stops[0], body => { (body["status"], body["reconciliation"]) = ("canceled", "It is settled."); return body; });
        Assert.True(written.Ok, written.Problem?.Message);
        world.Correct();

        world.Do(Command.Resume);

        Assert.Equal($"Operation {written.Written!.Id} canceled release 1.0.0 apart from its stop {stops[1].Id}, so the stop is not resumed. Next: use the next version number, for example 1.0.1.",
            world.Answers[^1].Message);
        world.TryEveryWayOut();
        Assert.True(world.Builds == 0, world.Trace);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACancellationFromBeforeTheHomeWasPutBackEndsTheReleaseBehindALaterStop(bool byHand)
    {
        // Held, and canceled by hand or with the release's own command. The home is put back to the hold. There the approved stop is resumed and
        // refused, so the next stop holds the release. The cancellation then comes back.
        using var world = new World();
        Copy backup = world.Run("he")[^1];
        RecordEnvelope first = Assert.Single(world.Stops());
        if (byHand) Assert.True(world.Say("canceled", ofTheStop: true).Ok, world.Trace);
        else
        {
            world.Do(Command.Cancel);
            Assert.EndsWith(": canceled. That ends the release, also in a copy of its records where a later stop holds it. Next: use the next version number, for example 1.0.1. Your reason: It never left.",
                Assert.Single(world.Answers).Message, StringComparison.Ordinal);
        }

        RecordEnvelope canceled = world.Service.Session.Load().Latest(first);
        Assert.Equal("canceled", EstateModel.BodyString(canceled, "status"));
        Copy newest = world.Take();
        world.PutBack(backup);
        world.Step('b');
        RecordEnvelope next = Assert.Single(world.Stops(), stop => stop.Id != first.Id);
        Assert.NotNull(world.Approve(next));
        world.Pull(newest);
        world.Correct();

        world.Do(Command.Resume);

        Assert.Equal($"Operation {canceled.Id} canceled release 1.0.0 apart from its stop {next.Id}, so the stop is not resumed. Next: use the next version number, for example 1.0.1.",
            world.Answers[^1].Message);
        Assert.True(world.Open && world.Builds == 0, world.Trace);
        world.TryEveryWayOut();
        Assert.True(world.Builds == 0, world.Trace);
    }

    [Fact]
    public void AStopThatWasCanceledBeforeTheHomeWasPutBackEndsTheReleaseThere()
    {
        // Refused, backed up, held and canceled. The home is put back and held again. The cancellation of the first stop then comes back.
        using var world = new World();
        List<Copy> copies = world.Run("hec");
        world.PutBack(copies[1]);
        world.Step('e');
        RecordEnvelope stop = Assert.Single(world.Stops());
        Assert.NotNull(world.Approve(stop));
        world.Pull(copies[^1]);
        world.Correct();

        world.Do(Command.Resume);
        world.TryEveryWayOut();

        Assert.True(world.Builds == 0, world.Trace);
    }

    [Theory]
    [InlineData("he", "dispatched")]
    [InlineData("he", "uncertain")]
    [InlineData("he", "canceled")]
    [InlineData("be", "dispatched")]
    [InlineData("ae", "dispatched")]
    [InlineData("eh", "dispatched")]
    public void ARecordFromAComputerWhoseClockIsBehindCountsAsAnyOther(string chain, string status)
    {
        using var world = new World();
        world.Run(chain);
        RecordEnvelope stop = world.Stops()[^1];
        Assert.NotNull(world.Approve(stop));
        if (status != "canceled") world.StartOutside();
        WriteOutcome written = world.Say(status, status == "canceled" ? null : world.LastRun, clockBehind: true);
        Assert.True(written.Ok, written.Problem?.Message);
        Assert.True(string.CompareOrdinal(world.ReleaseRecord.Id, stop.Id) < 0);
        int builds = world.Builds;

        foreach (Command command in new[] { Command.Resume, Command.SubmitReconciled })
        {
            world.Do(command);
            Assert.StartsWith(status == "canceled" ? $"Operation {world.ReleaseRecord.Id} canceled release 1.0.0 apart from its stop {stop.Id}, so the stop is not resumed."
                : $"Operation {world.ReleaseRecord.Id} records a start of release 1.0.0 apart from its stop {stop.Id}, and names run {world.LastRun}.", world.Answers[^1].Message, StringComparison.Ordinal);
        }

        world.TryEveryWayOut();
        Assert.True(world.Builds == builds, world.Trace);
    }

    [Theory]
    [InlineData("h", 1)]
    [InlineData("", 0)]
    public void AStartThatAPersonSettledAwayHoldsAnOrdinarySubmissionToo(string chain, int backup)
    {
        // Nothing holds the release. The process ended after the handoff, with only the claim on record. The home is put back, submits again,
        // is refused, and gets the newest records. A person settles both for what this home wrote.
        using var world = new World();
        int cases = 0;
        for (int end = 1; ; end++)
        {
            List<Copy> copies = world.Run(chain + "s", chain.Length, end);
            if (!world.WasEnded) break;
            if (world.Builds == 0) continue;
            RecordEnvelope started = world.ReleaseRecord;
            world.PutBack(copies[backup]);
            world.Step('b');
            RecordEnvelope own = world.ReleaseRecord;
            world.Pull(copies[^1]);
            if (!world.Settle(own)) continue;
            Assert.Equal(own.Id, world.ReleaseRecord.Id);
            RecordReference[] signed = world.Operations();
            world.Correct();

            world.Do(Command.SubmitReconciled);
            Assert.Contains($"Operation {started.Id} records a start of release 1.0.0, and its current record {own.Id} does not follow it. ", world.Answers[^1].Message, StringComparison.Ordinal);
            world.Do(Command.Cancel);
            Assert.StartsWith($"Operation {started.Id} records a start of release 1.0.0, and its current record {own.Id} does not follow it. ", world.Answers[^1].Message, StringComparison.Ordinal);
            Assert.True(world.Builds == 1 && signed.SequenceEqual(world.Operations()), world.Trace);
            cases++;
        }

        Assert.True(cases > 0, "No interruption left a claim that a person could settle away.");
    }
}
