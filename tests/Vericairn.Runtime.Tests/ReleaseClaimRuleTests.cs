// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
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
    /// handoff can refuse either: because the product was revised (a), or because a registered clone was changed for a while (m). The
    /// product can also be revised before a resumption (p), or the evidence that its approval names changed (n). A
    /// cancellation (c) and the observation of the finished build (f) are steps of their own.
    /// </summary>
    public static TheoryData<string> Chains() => new(
        "bs", "hs", "bcs", "hcsf", "bhbs", "abs", "acs", "bl", "hsf",
        "es", "ebs", "ehs", "ebhs", "bes", "hebsf", "bebl", "ec", "ebc",
        "ems", "eas", "emc", "eac", "emhs", "hemas", "aeml");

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

    internal static int Setting(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : fallback;
}
