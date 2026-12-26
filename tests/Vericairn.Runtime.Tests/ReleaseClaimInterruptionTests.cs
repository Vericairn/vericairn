// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using static Vericairn.Runtime.Tests.ReleaseClaimWorld;
using World = Vericairn.Runtime.Tests.ReleaseClaimWorld;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// The rule on the claims of a version when a process ends in the middle of a step. The letters of a chain are those of
/// <see cref="ReleaseClaimRuleTests.Chains"/>. The chains stand in three classes of about equal length, which can run beside each other.
/// </summary>
public abstract class ReleaseClaimInterruption
{
    protected static void InterruptedAtAnyOfItsSteps(string chain)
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
}

/// <summary>The first part of the chains.</summary>
public sealed class ReleaseClaimInterruptionTests : ReleaseClaimInterruption
{
    [Theory]
    [InlineData("bhbs")]
    [InlineData("ebhs")]
    public void AChainInterruptedAtAnyOfItsStepsKeepsTheRule(string chain) => InterruptedAtAnyOfItsSteps(chain);
}

/// <summary>The second part of the chains.</summary>
public sealed class ReleaseClaimInterruptionMoreTests : ReleaseClaimInterruption
{
    [Theory]
    [InlineData("acs")]
    [InlineData("hebsf")]
    [InlineData("bebl")]
    public void AChainInterruptedAtAnyOfItsStepsKeepsTheRule(string chain) => InterruptedAtAnyOfItsSteps(chain);
}

/// <summary>The third part of the chains.</summary>
public sealed class ReleaseClaimInterruptionLastTests : ReleaseClaimInterruption
{
    [Theory]
    [InlineData("hcsf")]
    [InlineData("ebc")]
    [InlineData("ems")]
    [InlineData("hemas")]
    [InlineData("eac")]
    public void AChainInterruptedAtAnyOfItsStepsKeepsTheRule(string chain) => InterruptedAtAnyOfItsSteps(chain);
}
