// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Runtime.Store;
using static Vericairn.Runtime.Tests.ReleaseClaimWorld;
using World = Vericairn.Runtime.Tests.ReleaseClaimWorld;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// The rule on the claims of a version (ReleaseDispatchJournal), tested itself and not by its known cases: whatever earlier copy of the
/// records is put back beside this computer's journal, and wherever a command ends between the journal and the records, no version gets
/// two builds, and no record signed after a build started says that nothing was started.
/// </summary>
public sealed class ReleaseClaimRuleTests
{
    /// <summary>
    /// The chains, one step a letter. A submission, or the resumption of a held one, is refused before the handoff (b) or by the host with
    /// no run found (h), loses its answer (l), or starts the build (s). A submission is held for approval (e). The last check before the
    /// handoff can refuse either: because the product was revised (a), or because a registered clone was changed for a while (m). A
    /// cancellation (c) and the observation of the finished build (f) are steps of their own.
    /// </summary>
    public static TheoryData<string> Chains() => new(
        "bs", "hs", "bcs", "hcsf", "bhbs", "abs", "acs", "bl", "hsf",
        "es", "ebs", "ehs", "ebhs", "bes", "hebsf", "bebl", "ec", "ebc",
        "ems", "eas", "emc", "eac", "emhs", "hemas", "aeml");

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

    /// <summary>The stops that a release can be held at: its own first record, or one that replaced an earlier intent or stop.</summary>
    public static TheoryData<string, string> Holds()
    {
        var holds = new TheoryData<string, string>();
        foreach (string chain in new[] { "e", "he", "ae", "bhe", "ehe" })
            foreach (string change in new[] { "None", "Clone", "Product" }) holds.Add(chain, change);
        return holds;
    }

    [Theory]
    [MemberData(nameof(Holds))]
    public void AHeldReleaseIsCanceledWhereItWasHeldUntilItsClaimIsEntered(string chain, string change)
    {
        // The resumption ends at every journal entry and signature it reaches, and the cancellation follows.
        using var world = new World();
        Copy held = world.Run(chain)[^1];
        int canceled = 0, claimed = 0;
        for (int end = 1; ; end++)
        {
            world.Restore(held, held, $"{chain}, and the resumption ended at {end}");
            world.LastCheck = Enum.Parse<Change>(change);
            bool ended = world.Do(Command.Resume, end);
            world.Correct();
            bool claim = new ReleaseDispatchJournal(world.Service.Session).HasOpenClaim("github-releases:example/widget:v1.0.0");
            RecordReference[] signed = world.Operations();

            world.Do(Command.Cancel);

            ReleaseResponse answer = Assert.Single(world.Answers);
            Assert.True(answer.Ok != claim, world.Trace);
            Assert.True(claim ? signed.SequenceEqual(world.Operations()) : answer.Status == "canceled", world.Trace);
            // A canceled stop ends the version, also where the resumption had already signed its intent.
            int builds = world.Builds;
            world.Do(Command.SubmitReconciled);
            world.Do(Command.Resume);
            Assert.True(world.Builds == builds && (claim || builds == 0), world.Trace);
            if (!ended) break;
            _ = claim ? claimed++ : canceled++;
        }

        // A resumption that its last check refuses enters no claim.
        Assert.True(canceled >= 2 && (change == "None" ? claimed >= 1 : claimed == 0), $"{canceled} cancellations and {claimed} claims.");
    }

    [Theory]
    [MemberData(nameof(Holds))]
    public void AResumptionThatEndedBeforeItsClaimGoesOnToTheOneBuild(string chain, string change)
    {
        using var world = new World();
        Copy held = world.Run(chain)[^1];
        for (int end = 1; ; end++)
        {
            world.Restore(held, held, $"{chain}, and the resumption with the change {change} ended at {end}");
            world.LastCheck = Enum.Parse<Change>(change);
            bool ended = world.Do(Command.Resume, end);
            world.Correct();
            bool claim = new ReleaseDispatchJournal(world.Service.Session).HasOpenClaim("github-releases:example/widget:v1.0.0");
            int builds = world.Builds;

            // The first resumption can hold the release again for the revised product. The next one has that approval.
            world.Do(Command.Resume);
            world.Do(Command.Resume);

            Assert.True(world.Builds == (claim ? builds : 1), world.Trace);
            Assert.Equal(0, world.Service.Validate().Errors);
            if (!ended) break;
        }
    }

    [Theory]
    [MemberData(nameof(Chains))]
    public void EveryEarlierCopyWithEveryCommandAndEveryInterruptionKeepsTheRule(string chain)
    {
        using var world = new World();
        List<Copy> copies = world.Run(chain);
        int cases = 0;
        for (int moment = 0; moment < copies.Count; moment++)
        {
            foreach (Command command in Enum.GetValues<Command>())
            {
                // The first pass runs to its end. Each later one ends the process at the next journal entry or signature it reaches.
                for (int end = 0; ; end++)
                {
                    world.Restore(copies[moment], copies[^1], $"{chain}, the copy after step {moment}");
                    bool ended = world.Do(command, end);
                    if (end > 0 && !ended) break;
                    world.TryEveryWayOut();
                    cases++;
                }
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{chain}: {copies.Count} copies, {cases} cases, {world.Commands} commands.");
    }

    [Theory]
    [InlineData("hcsf")]
    [InlineData("bhbs")]
    [InlineData("acs")]
    [InlineData("ebhs")]
    [InlineData("hebsf")]
    [InlineData("bebl")]
    [InlineData("ebc")]
    [InlineData("ems")]
    [InlineData("hemas")]
    [InlineData("eac")]
    public void AChainInterruptedAtAnyOfItsStepsKeepsTheRule(string chain)
    {
        using var world = new World();
        int cases = 0;
        for (int step = 0; step < chain.Length; step++)
        {
            for (int end = 1; ; end++)
            {
                List<Copy> copies = world.Run(chain, step, end);
                if (!world.WasEnded) break;
                Copy last = copies[^1];
                foreach (Copy copy in copies)
                {
                    world.Restore(copy, last, $"{chain}, step {step} ended at {end}, the copy after step {copies.IndexOf(copy)}");
                    world.TryEveryWayOut();
                    cases++;
                }
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{chain}: {cases} cases, {world.Commands} commands.");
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
            for (int step = 0; step < 20; step++)
            {
                if (random.Next(3) == 0) world.Restore(copies[random.Next(copies.Count)]);
                world.Next = random.Next(20) switch { < 8 => Outcome.RefusedBefore, < 15 => Outcome.RefusedByHost, < 16 => Outcome.LostAnswer, _ => Outcome.Started };
                world.Exposed = random.Next(3) == 0;
                world.LastCheck = random.Next(16) switch { 0 => Change.Product, 1 => Change.Clone, _ => Change.None };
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
                world.Restore(copy);
                world.TryEveryWayOut();
            }

            started += world.Builds;
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{walks} walks from seed {first}: {started} started a build.");
    }

    internal static int Setting(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : fallback;
}
