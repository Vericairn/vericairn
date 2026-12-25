// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Runtime.Store;
using static Vericairn.Runtime.Tests.ReleaseClaimWorld;
using World = Vericairn.Runtime.Tests.ReleaseClaimWorld;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// The rule on the claims of a version for a release that is held: until its resumption enters a claim, the release can be canceled, or go
/// on to its one build, wherever the process ended. The letters of a chain are those of <see cref="ReleaseClaimRuleTests.Chains"/>.
/// </summary>
public sealed class ReleaseClaimHoldTests
{
    /// <summary>The stops that a release can be held at: its own first record, or one that replaced an earlier intent or stop.</summary>
    public static TheoryData<string, string> Holds()
    {
        var holds = new TheoryData<string, string>();
        foreach (string chain in new[] { "e", "he", "ae", "bhe", "ehe" })
            foreach (string change in new[] { "None", "Clone", "Product", "Evidence", "Product before", "Evidence before" }) holds.Add(chain, change);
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
            (world.LastCheck, world.Early) = (Enum.Parse<Change>(change.Split(' ')[0]), change.EndsWith("before", StringComparison.Ordinal));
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
            // And it is told so, not that a build may have started.
            world.Do(Command.Observe);
            Assert.True(claim || Assert.Single(world.Answers).Recovery is { Evidence: "canceled", NextAction: "none" }, world.Trace);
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
            (world.LastCheck, world.Early) = (Enum.Parse<Change>(change.Split(' ')[0]), change.EndsWith("before", StringComparison.Ordinal));
            bool ended = world.Do(Command.Resume, end);
            world.Correct();
            bool claim = new ReleaseDispatchJournal(world.Service.Session).HasOpenClaim("github-releases:example/widget:v1.0.0");
            int builds = world.Builds;

            // The first resumption can hold the release again for the revised product or the changed evidence. The next one has that approval.
            world.Do(Command.Resume);
            world.Do(Command.Resume);

            Assert.True(world.Builds == (claim ? builds : 1), world.Trace);
            Assert.Equal(0, world.Service.Validate().Errors);
            if (!ended) break;
        }
    }
}
