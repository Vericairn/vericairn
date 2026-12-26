// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using static Vericairn.Runtime.Tests.ReleaseClaimHoldTests;
using static Vericairn.Runtime.Tests.ReleaseClaimWorld;
using World = Vericairn.Runtime.Tests.ReleaseClaimWorld;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// The rule on the claims of a version for the resumption of a held release that ended at any of its steps. The states are those of
/// <see cref="ReleaseClaimHoldTests"/>, which has the cancellation.
/// </summary>
public sealed class ReleaseClaimHeldResumptionTests
{
    /// <summary>The stops that a release can be held at, and what changed meanwhile.</summary>
    public static TheoryData<string, string> Holds() => ReleaseClaimHoldTests.Holds();

    [Theory]
    [MemberData(nameof(Holds))]
    public void AResumptionThatEndedGoesOnToTheOneBuildUnlessItsOutcomeIsNotKnown(string chain, string change)
    {
        using var world = new World();
        Copy held = world.Run(chain)[^1];
        int went = 0, unknown = 0, over = 0;
        for (int end = 1; ; end++)
        {
            world.Restore(held, held, $"{chain}, and the resumption with the change {change} ended at {end}");
            (world.LastCheck, world.Early) = (Enum.Parse<Change>(change.Split(' ')[0]), change.EndsWith("before", StringComparison.Ordinal));
            bool ended = world.Do(Command.Resume, end);
            world.Correct();
            bool counts = world.Unknown is not null, canceled = world.Service.Session.Load().Current("operation").Any(record => EstateModel.BodyString(record, "status") == "canceled");
            int builds = world.Builds;

            // The first resumption can hold the release again for the revised product or the changed evidence. The next one has that approval.
            world.Do(Command.Resume);
            world.Do(Command.Resume);

            Assert.Equal(0, world.Service.Validate().Errors);
            if (!ended) break;
            if (counts)
            {
                Assert.True(world.Builds == builds && world.Answers[^1].Message == CountsAsStarted(world), world.Trace);
                unknown++;
            }
            else if (world.Builds == 1) went++;
            else
            {
                // The last check had canceled the attempt itself, and the process ended before the journal knew of it.
                Assert.True(canceled && world.Builds == 0 && world.Answers[^1].Recovery is { Evidence: "canceled", NextAction: "none" }, world.Trace);
                Assert.Equal("The stopped release was canceled. Its disposition supplies no dispatch authority. Next: use the next version number, for example 1.0.1.", world.Answers[^1].Message);
                over++;
            }
        }

        bool early = change.EndsWith("before", StringComparison.Ordinal), replaced = change is "Product" or "Evidence";
        Assert.True(went >= 1 && (early ? unknown == 0 : unknown >= 1) && over == (replaced ? 1 : 0), $"{went} went on, {unknown} counted as started, {over} were over.");
    }
}
