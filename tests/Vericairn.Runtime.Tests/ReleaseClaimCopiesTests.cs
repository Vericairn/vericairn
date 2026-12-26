// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using static Vericairn.Runtime.Tests.ReleaseClaimRuleTests;
using static Vericairn.Runtime.Tests.ReleaseClaimWorld;
using World = Vericairn.Runtime.Tests.ReleaseClaimWorld;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// The rule on the claims of a version for a copy of the records that is put back: which one starts the build, two that each went on, and a
/// random walk over copies, commands and interruptions. The letters of a chain are those of <see cref="ReleaseClaimRuleTests.Chains"/>.
/// </summary>
public sealed class ReleaseClaimCopiesTests
{
    [Theory]
    // Without any claim, a copy without the version's records starts it.
    [InlineData("a", 0, true)]
    [InlineData("e", 0, true)]
    [InlineData("ec", 0, true)]
    [InlineData("b", 0, false)]
    [InlineData("eb", 0, false)]
    // The proof stands on the last record that took it over.
    [InlineData("a", 1, true)]
    [InlineData("b", 1, true)]
    [InlineData("h", 1, true)]
    [InlineData("bc", 1, false)]
    [InlineData("bc", 2, true)]
    [InlineData("bh", 1, false)]
    [InlineData("bh", 2, true)]
    [InlineData("be", 1, false)]
    [InlineData("be", 2, true)]
    [InlineData("e", 1, true)]
    [InlineData("eb", 1, false)]
    [InlineData("eb", 2, true)]
    // A resumption that the last check refused leaves the proof on its stop, or moves it to the stop for the revised product.
    [InlineData("em", 1, true)]
    [InlineData("em", 2, true)]
    [InlineData("emb", 2, false)]
    [InlineData("emb", 3, true)]
    [InlineData("ea", 1, false)]
    [InlineData("ea", 2, true)]
    [InlineData("emc", 2, false)]
    // The cancellation of a stop takes the proof and leaves none.
    [InlineData("ec", 1, false)]
    [InlineData("ec", 2, false)]
    public void OnlyTheRecordThatHoldsTheProofStartsTheBuild(string chain, int step, bool starts)
    {
        using var world = new World();
        List<Copy> copies = world.Run(chain);
        world.Restore(copies[step], copies[^1], $"{chain}, the copy after step {step}");

        world.Do(Command.SubmitReconciled);
        world.Do(Command.Resume);

        Assert.Equal(starts ? 1 : 0, world.Builds);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("acb")]
    [InlineData("bch")]
    [InlineData("hbe")]
    [InlineData("e")]
    [InlineData("eb")]
    [InlineData("ea")]
    [InlineData("bebc")]
    [InlineData("ema")]
    public void TwoCopiesThatEachWentOnKeepTheRule(string chain)
    {
        // Nothing was started yet, so the first copy put back can start the one build. Every other copy is then put back in its turn.
        using var world = new World();
        List<Copy> copies = world.Run(chain);
        for (int first = 0; first < copies.Count; first++)
        {
            for (int second = 0; second < copies.Count; second++)
            {
                world.Restore(copies[first], copies[^1], $"{chain}, the copy after step {first} and then the one after step {second}");
                world.TryEveryWayOut();
                Copy went = world.Take();
                world.Restore(copies[second]);
                world.TryEveryWayOut();
                world.Restore(went);
                world.TryEveryWayOut();
            }
        }
    }

    [Fact]
    public void ARandomWalkOverCopiesCommandsAndInterruptionsKeepsTheRule()
    {
        // A longer sample: set the number of walks and the first seed. A failure prints its seed and every step.
        int walks = Setting("VERICAIRN_TEST_CLAIM_WALKS", 12), first = Setting("VERICAIRN_TEST_CLAIM_SEED", 1333), started = 0;
        for (int seed = first; seed < first + walks; seed++)
        {
            var random = new Random(seed);
            using var world = new World { Name = $"Seed {seed}" };
            List<Copy> copies = [world.Take()];
            // In every third walk the journal is put back to an earlier moment, and the records stay the newest. In the others it is the reverse.
            // Such a walk holds the release and loses an answer more often, since that is what an older journal knows nothing of.
            bool olderJournal = seed % 3 == 0;
            for (int step = 0; step < 20; step++)
            {
                if (random.Next(3) == 0)
                {
                    if (olderJournal) world.PutJournalBack(random.Next(world.Journals.Count));
                    else world.Restore(copies[random.Next(copies.Count)]);
                }

                world.Next = random.Next(20) switch { < 8 => Outcome.RefusedBefore, < 15 => Outcome.RefusedByHost, < 16 => Outcome.LostAnswer, _ => Outcome.Started };
                world.Exposed = random.Next(3) == 0;
                if (olderJournal && random.Next(2) == 0) (world.Next, world.Exposed) = (Outcome.LostAnswer, true);
                world.LastCheck = random.Next(12) switch { 0 => Change.Product, 1 => Change.Clone, 2 => Change.Evidence, _ => Change.None };
                world.Early = random.Next(2) == 0;
                Command command = random.Next(20) switch
                {
                    < 2 => Command.Submit, < 9 => Command.SubmitReconciled, < 12 => Command.Cancel, < 17 => Command.Resume, < 19 => Command.Observe,
                    _ => Command.Reconcile,
                };
                world.Do(command, random.Next(3) == 0 ? random.Next(1, 9) : 0);
                if (random.Next(6) == 0) world.Finish();
                copies.Add(world.Take());
            }

            world.Correct();
            foreach (Copy copy in copies.OrderBy(_ => random.Next()).Take(6))
            {
                if (olderJournal) world.PutJournalBack(random.Next(world.Journals.Count));
                else world.Restore(copy);
                world.TryEveryWayOut();
            }

            started += world.Builds;
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{walks} walks from seed {first}: {started} started a build.");
    }
}
