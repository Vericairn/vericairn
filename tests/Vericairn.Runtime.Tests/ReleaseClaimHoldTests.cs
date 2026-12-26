// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using static Vericairn.Runtime.Tests.ReleaseClaimWorld;
using World = Vericairn.Runtime.Tests.ReleaseClaimWorld;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// The rule on the claims of a version for a release that is held: it can be canceled, or go on to its one build, wherever the process
/// ended, except where the records then show a resumption without its outcome. That one counts as started. The letters of a chain are those of <see cref="ReleaseClaimRuleTests.Chains"/>.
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
        int canceled = 0, unknown = 0;
        for (int end = 1; ; end++)
        {
            world.Restore(held, held, $"{chain}, and the resumption ended at {end}");
            (world.LastCheck, world.Early) = (Enum.Parse<Change>(change.Split(' ')[0]), change.EndsWith("before", StringComparison.Ordinal));
            bool ended = world.Do(Command.Resume, end);
            world.Correct();
            bool counts = world.Unknown is not null;
            RecordReference[] signed = world.Operations();

            world.Do(Command.Cancel);

            ReleaseResponse answer = Assert.Single(world.Answers);
            bool started = world.Builds > 0;
            Assert.True(answer.Ok != (counts || started), world.Trace);
            Assert.True(!(counts || started) ? answer.Status == "canceled" : signed.SequenceEqual(world.Operations()) && (!counts || answer.Message == CountsAsStarted(world)), world.Trace);
            // A canceled stop ends the version, and so does an attempt whose outcome nobody knows.
            int builds = world.Builds;
            world.Do(Command.SubmitReconciled);
            world.Do(Command.Resume);
            Assert.True(world.Builds == builds, world.Trace);
            // Each is told as it is.
            world.Do(Command.Observe);
            answer = Assert.Single(world.Answers);
            Assert.True(counts ? answer.Message.EndsWith(" Nothing here proves that no build was started. If there is none, use the next version number, for example 1.0.1.", StringComparison.Ordinal)
                : started || answer.Recovery is { Evidence: "canceled", NextAction: "none" }, world.Trace);
            if (!ended) break;
            _ = counts ? unknown++ : canceled++;
        }

        // A change that is there before the resumption ends the approval, and no attempt is signed.
        Assert.True(canceled >= 1 && (change.EndsWith("before", StringComparison.Ordinal) ? unknown == 0 : unknown >= 1), $"{canceled} cancellations and {unknown} attempts without an outcome.");
    }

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

    private static string CountsAsStarted(World world)
    {
        RecordEnvelope attempt = world.Unknown!;
        return $"Operation {attempt.Id} was to resume release 1.0.0 from the approved stop {attempt.Body.GetProperty("target").GetProperty("releaseStop").GetString()}, and its outcome is not known. "
            + "Nothing here proves that no build was started, so the release is neither resumed nor canceled. Next: observe the release, which records its build when there is one. "
            + "If there is none, use the next version number, for example 1.0.1.";
    }
}
