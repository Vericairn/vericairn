// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Model;
using static Vericairn.Runtime.Tests.ReleaseClaimWorld;
using World = Vericairn.Runtime.Tests.ReleaseClaimWorld;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// The rule on the claims of a version with a second Vericairn home, as another computer or another account has it: its own folder, its
/// own release journal and its own admitted device. It gets the records at any moment and knows nothing of the first home's claims. The
/// proof of one build belongs to one home, so each home can start its own from records without the release. What both must keep: no home
/// starts two builds of a version, and neither signs that nothing was started for a release that has a build.
/// </summary>
public sealed class ReleaseClaimHomesTests
{
    [Theory]
    [InlineData("el", false)]
    [InlineData("el", true)]
    [InlineData("ehl", false)]
    [InlineData("hel", false)]
    [InlineData("es", false)]
    [InlineData("esf", false)]
    public void AHomeThatDidNotStartTheBuildCannotSignThatNothingWasSent(string chain, bool observedFirst)
    {
        using var world = new World(secondHome: true);
        world.Run(chain);
        if (observedFirst) world.Do(Command.Observe);
        world.GoTo(2);
        world.Bring(added: false);
        var before = world.Operations();

        world.Do(Command.Cancel);

        ReleaseResponse refused = Assert.Single(world.Answers);
        Assert.False(refused.Ok, world.Trace);
        if (chain.EndsWith('l'))
        {
            // The records show the claim, and only the home that entered it can say what became of it.
            Assert.Equal("release.claim", refused.Problem?.Code);
            RecordEnvelope claim = world.Operation("uncertain"), stop = world.Stops()[^1];
            Assert.Equal($"Operation {claim.Id} claimed release 1.0.0 for the approved stop {stop.Id}. The release journal of this folder has no entry of that claim, "
                + "so nothing here proves that no build was started, and nothing was canceled. "
                + "Next: settle the release in the folder and Vericairn home that resumed it, or observe it here to record its build. "
                + "If that was here and there is no build, use the next version number, for example 1.0.1.", refused.Message);
            Assert.Equal("claimed", refused.Recovery?.Evidence);
        }
        world.Do(Command.SubmitReconciled);
        world.Do(Command.Resume);
        Assert.Equal(0, world.Builds);
        Assert.Equal(before, world.Operations());

        // What the answer names works: an observation here finds the build of the first home, and its candidate.
        world.Finish();
        world.Do(Command.Observe);
        Assert.True(Assert.Single(world.Answers) is { Ok: true, Status: "observed-success" or "candidate" }, world.Trace);
    }

    [Theory]
    [InlineData("e")]
    [InlineData("he")]
    [InlineData("ae")]
    [InlineData("em")]
    public void AHomeThatDidNotHoldTheReleaseIsToldWhereToCancelIt(string chain)
    {
        using var world = new World(secondHome: true);
        world.Run(chain);
        world.GoTo(2);
        world.Bring(added: false);
        var before = world.Operations();

        world.Do(Command.Cancel);

        ReleaseResponse refused = Assert.Single(world.Answers);
        Assert.Equal("release.claim", refused.Problem?.Code);
        Assert.Equal($"Stop {Assert.Single(world.Stops()).Id} holds release 1.0.0. The release journal of this folder has no entry of that stop, so nothing here proves that "
            + "no build was started, and nothing was canceled. Next: cancel or resume the release in the folder and Vericairn home that held it. "
            + "If that was here, use the next version number, for example 1.0.1.", refused.Message);
        Assert.Equal(before, world.Operations());
        if (chain == "em")
        {
            // The record says that the last check refused the attempt. There is nothing to reconcile, and this home cannot go on.
            world.Do(Command.Resume);
            ReleaseResponse held = Assert.Single(world.Answers);
            Assert.Equal("none", held.Recovery?.NextAction);
            Assert.Equal(refused.Message.Replace(" and nothing was canceled", " and the release does not go on here", StringComparison.Ordinal), held.Message);
            Assert.Equal(before, world.Operations());
        }

        // There the cancellation works, and it ends the version in both homes.
        world.GoTo(1);
        world.Do(Command.Cancel);
        Assert.True(Assert.Single(world.Answers) is { Ok: true, Status: "canceled" }, world.Trace);
        foreach (int home in new[] { 1, 2 })
        {
            world.GoTo(home);
            if (home == 2) world.Bring(added: false);
            world.Do(Command.SubmitReconciled);
            Assert.EndsWith(home == 1 ? "Next: use the next version number, for example 1.0.1." : "Next: go on in the folder and Vericairn home that held it, if a later step is recorded there. "
                + "Otherwise use the next version number, for example 1.0.1.", Assert.Single(world.Answers).Message, StringComparison.Ordinal);
            world.Do(Command.Resume);
            Assert.Equal(0, world.Builds);
        }
    }

    [Theory]
    [InlineData("journal")]
    [InlineData("shared")]
    public void TheNextVersionGoesOnInAnotherHomeWhereAFileOfClaimsIsLost(string name)
    {
        // What the answer on such a file says to do: leave it, and submit the next version from a home that has the newest records.
        using var world = new World(secondHome: true);
        world.Run("el");
        world.DamageJournal(name);
        ReleaseResponse held = world.SubmitVersion("1.0.1");
        Assert.False(held.Ok);
        Assert.Contains("leave the file as it is and submit the next version number from another Vericairn home that has the newest records.", held.Message, StringComparison.Ordinal);

        world.GoTo(2);
        world.Bring(added: false);
        world.TryEveryWayOut();
        Assert.Equal(0, world.Builds);
        ReleaseResponse next = world.SubmitVersion("1.0.1");

        Assert.True(next.Ok, next.Message);
        Assert.Equal(1, world.Builds);
        Assert.Equal(0, world.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("h", "known-failure")]
    [InlineData("hc", "canceled")]
    [InlineData("a", "canceled")]
    public void AHomeThatDidNotMakeTheRefusedAttemptIsToldWhereTheReleaseGoesOn(string chain, string status)
    {
        using var world = new World(secondHome: true);
        world.Run(chain);
        world.GoTo(2);
        world.Bring(added: false);
        const string unknown = "The release journal of this folder has no entry of the last attempt, so nothing here proves that no build was started. "
            + "Next: submit the release again in the folder and Vericairn home that made the attempt. If that was here, use the next version number.";

        world.Do(Command.Observe);
        ReleaseResponse observed = Assert.Single(world.Answers);
        world.Do(Command.SubmitReconciled);
        ReleaseResponse submitted = Assert.Single(world.Answers);

        Assert.Equal(status, observed.Status);
        Assert.EndsWith(unknown, observed.Message, StringComparison.Ordinal);
        Assert.Contains(unknown, submitted.Message, StringComparison.Ordinal);
        // There it does.
        world.GoTo(1);
        world.Do(Command.SubmitReconciled);
        Assert.Equal(1, world.Builds);
    }

    [Theory]
    [InlineData("ems", 2)]
    [InlineData("hems", 3)]
    [InlineData("eas", 2)]
    [InlineData("es", 1)]
    public void AnObservationInTheOtherHomeRecordsTheBuildFromRecordsBeforeIt(string chain, int moment)
    {
        // The second home has the records from before the resumption that started the build, for one with a refused resumption on top.
        using var world = new World(secondHome: true);
        List<Copy> copies = world.Run(chain);
        world.GoTo(2);
        world.RestoreUnknowing(copies[moment], copies[^1]);
        world.Finish();

        world.Do(Command.Observe);

        Assert.True(Assert.Single(world.Answers) is { Ok: true, Status: "observed-success", Candidate: not null }, world.Trace);
        Assert.Equal(0, world.Builds);
        Assert.Equal(0, world.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("es")]
    [InlineData("el")]
    [InlineData("ec")]
    [InlineData("bs")]
    [InlineData("hcsf")]
    [InlineData("ebes")]
    [InlineData("hes")]
    [InlineData("ems")]
    [InlineData("eas")]
    public void ASecondHomeWithAnyCopyAndEveryCommandAndInterruptionKeepsTheRule(string chain)
    {
        using var world = new World(secondHome: true);
        List<Copy> copies = world.Run(chain);
        int cases = 0;
        for (int moment = 0; moment < copies.Count; moment++)
        {
            foreach (Command command in Enum.GetValues<Command>())
            {
                for (int end = 0; ; end++)
                {
                    world.GoTo(1);
                    world.Restore(copies[^1], copies[^1], $"{chain}, and a second home with the copy after step {moment}");
                    world.GoTo(2);
                    world.RestoreUnknowing(copies[moment], copies[^1]);
                    bool ended = world.Do(command, end);
                    if (end > 0 && !ended) break;
                    world.TryEveryWayOut();
                    // The first home then gets what the second one signed, beside its own records or in their place.
                    world.GoTo(1);
                    world.Bring(added: cases % 2 == 0);
                    world.TryEveryWayOut();
                    cases++;
                }
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{chain}: {copies.Count} copies, {cases} cases, {world.Commands} commands.");
    }

    [Fact]
    public void ARandomWalkOverTwoHomesKeepsTheRule()
    {
        // A longer sample: set the number of walks and the first seed. A failure prints its seed and every step.
        int walks = ReleaseClaimRuleTests.Setting("VERICAIRN_TEST_CLAIM_WALKS", 12), first = ReleaseClaimRuleTests.Setting("VERICAIRN_TEST_CLAIM_SEED", 1343);
        int one = 0, both = 0;
        for (int seed = first; seed < first + walks; seed++)
        {
            var random = new Random(seed);
            using var world = new World(secondHome: true) { Name = $"Seed {seed}" };
            List<Copy> copies = [world.Take()];
            // In every third walk each home's journal can be put back to an earlier moment, and its records stay the newest.
            bool olderJournal = seed % 3 == 0;
            for (int step = 0; step < 24; step++)
            {
                world.GoTo(random.Next(2) + 1);
                switch (random.Next(6))
                {
                    case 0 when olderJournal: world.PutJournalBack(random.Next(world.Journals.Count)); break;
                    case 1 when olderJournal: world.Bring(added: true); break;
                    case 0: world.Restore(copies[random.Next(copies.Count)]); break;
                    case 1: world.Bring(added: false); break;
                    case 2: world.Bring(added: true); break;
                }

                world.Next = random.Next(20) switch { < 6 => Outcome.RefusedBefore, < 11 => Outcome.RefusedByHost, < 14 => Outcome.LostAnswer, _ => Outcome.Started };
                world.Exposed = random.Next(2) == 0;
                if (olderJournal && random.Next(2) == 0) (world.Next, world.Exposed) = (Outcome.LostAnswer, true);
                world.LastCheck = random.Next(12) switch { 0 => Change.Product, 1 => Change.Clone, 2 => Change.Evidence, _ => Change.None };
                world.Early = random.Next(2) == 0;
                Command command = random.Next(20) switch
                {
                    < 6 => Command.SubmitReconciled, < 11 => Command.Cancel, < 16 => Command.Resume, < 19 => Command.Observe, _ => Command.Reconcile,
                };
                world.Do(command, random.Next(3) == 0 ? random.Next(1, 9) : 0);
                if (random.Next(6) == 0) world.Finish();
                copies.Add(world.Take());
            }

            world.Correct();
            int started = 0;
            foreach (int home in new[] { 1, 2 })
            {
                world.GoTo(home);
                foreach (Copy copy in copies.OrderBy(_ => random.Next()).Take(4))
                {
                    if (olderJournal) world.PutJournalBack(random.Next(world.Journals.Count));
                    else world.Restore(copy);
                    world.TryEveryWayOut();
                }

                started += world.Builds;
            }

            (one, both) = (one + (started == 1 ? 1 : 0), both + (started == 2 ? 1 : 0));
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{walks} walks from seed {first}: {one} started a build in one home, {both} in both.");
    }
}
