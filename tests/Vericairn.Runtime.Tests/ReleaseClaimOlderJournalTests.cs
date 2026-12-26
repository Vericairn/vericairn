// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using static Vericairn.Runtime.Tests.ReleaseClaimWorld;
using World = Vericairn.Runtime.Tests.ReleaseClaimWorld;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// A release journal that was put back from an earlier moment, beside the newest records: a Vericairn home restored from its backup. It
/// still holds the proof of a stop that was resumed since. So the records have the last word: an attempt whose outcome they do not know
/// counts as started, and what a person canceled does not go on. The letters of a chain are those of <see cref="ReleaseClaimRuleTests.Chains"/>.
/// </summary>
public abstract class ReleaseClaimOlderJournal
{
    // The steps of the chains that hold a release. A chain's last command also ends at every entry and signature that it reaches where the
    // step stands in the second list, with two homes for the shorter ones, and in all of them with VERICAIRN_TEST_CLAIM_ENDS=1.
    private static readonly string[] Complete =
    [
        // Held at once, and resumed: started, answer lost, refused before the handoff, by the host or by the last check, canceled.
        "es", "ebs", "ebc", "ehs", "ehc", "ebh", "ebhs", "ems", "eml", "emc", "eas", "eal", "eac", "emh", "emhs", "emhl", "emm", "emml",
        // The product or the evidence changed before the resumption.
        "eps", "epc", "en", "enc", "emp", "empl", "ehp", "ehpc",
        // Held after a refused or canceled intent, or again after another hold.
        "be", "bes", "bel", "beb", "bebl", "bec", "he", "hec", "hem", "hema", "hemas", "hepl", "ae", "ael", "aec", "aem", "aeml", "aep", "aepc", "aen", "aenl",
        "aeh", "aehl", "ehe", "ehel",
    ];

    private static readonly string[] Interrupted = ["e", "el", "eb", "ebl", "eh", "ehl", "em", "ea", "ec", "ep", "epl", "enl", "hel", "aepl"];

    protected static TheoryData<string> Steps(int part) => new(Interrupted.Concat(Complete).Where((_, index) => index % 3 == part));

    protected static void EveryEarlierJournal(string chain, bool secondHome)
    {
        using var world = new World(secondHome);
        bool ends = Interrupted.Contains(chain) && (!secondHome || chain.Length <= 2) || ReleaseClaimRuleTests.Setting("VERICAIRN_TEST_CLAIM_ENDS", 0) > 0;
        int cases = 0, nothing = 0, went = 0;
        for (int end = 0; end == 0 || ends; end++)
        {
            world.GoTo(1);
            Copy newest = world.Run(chain, chain.Length - 1, end)[^1];
            if (end > 0 && !world.WasEnded) break;
            // Without the entries that only tell other folders of this home of the claim.
            IReadOnlyDictionary<string, byte[]>[] journals = [.. world.Journals.DistinctBy(files => files.TryGetValue("journal", out byte[]? bytes) ? Convert.ToHexString(SHA256.HashData(bytes)) : "")];
            bool counts = world.Unknown is not null, canceled = world.CanceledStop;
            for (int moment = 0; moment < journals.Length; moment++)
            {
                // The exception is the attempt's own proof: this journal has the entry that the provider refused exactly this attempt.
                world.GoTo(1);
                bool nothingFollows = canceled || counts && !world.Refused(journals[moment], newest);
                foreach (Command[] order in new[] { new[] { Command.Cancel, Command.Resume }, [Command.Resume, Command.Cancel] })
                {
                    string start = $"{chain}{(end > 0 ? $", ended at {end}" : "")}, with the journal of moment {moment} of {journals.Length}";
                    world.GoTo(1);
                    world.Restore(newest, newest with { Journal = journals[moment] }, start);
                    if (secondHome)
                    {
                        // The second home is a restored copy of the first: its journal, without the list that names the first folder.
                        world.Restore(newest, newest);
                        world.GoTo(2);
                        world.Restore(newest, newest with { Builds = 0, Journal = journals[moment].Where(file => file.Key == "journal").ToDictionary() });
                    }

                    int builds = world.Builds;
                    RecordReference[] signed = world.Operations();
                    foreach (Command command in order) world.Do(command);
                    bool resumed = world.Builds > builds;
                    world.Do(Command.SubmitReconciled);
                    world.Do(Command.Resume);
                    world.Do(Command.Observe);
                    world.CancelByHand();
                    cases++;
                    if (nothingFollows)
                    {
                        Assert.True(world.Builds == builds && signed.SequenceEqual(world.Operations()), world.Trace);
                        nothing++;
                    }

                    // With the newest journal a release that is still held goes on, or this table would prove nothing.
                    if (end == 0 && moment == journals.Length - 1 && order[0] == Command.Resume && !nothingFollows && newest.Started.IsEmpty)
                        Assert.True(resumed || world.Builds == 1, world.Trace);
                    if (world.Builds > builds) went++;
                    if (!secondHome) continue;

                    // The first home gets what the second one signed, beside its own newest journal.
                    world.GoTo(1);
                    world.Bring(added: cases % 2 == 0);
                    world.TryEveryWayOut();
                }
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{chain}: {cases} cases, {nothing} that nothing may follow, {went} that went on to the one build, {world.Commands} commands.");
    }
}

/// <summary>In one home.</summary>
public sealed class ReleaseClaimOlderJournalTests : ReleaseClaimOlderJournal
{
    public static TheoryData<string> Chains() => Steps(0);

    [Theory]
    [MemberData(nameof(Chains))]
    public void AnEarlierJournalBesideTheNewestRecordsKeepsTheRule(string chain) => EveryEarlierJournal(chain, secondHome: false);
}

/// <summary>In one home, the second part of the chains.</summary>
public sealed class ReleaseClaimOlderJournalMoreTests : ReleaseClaimOlderJournal
{
    public static TheoryData<string> Chains() => Steps(1);

    [Theory]
    [MemberData(nameof(Chains))]
    public void AnEarlierJournalBesideTheNewestRecordsKeepsTheRule(string chain) => EveryEarlierJournal(chain, secondHome: false);
}

/// <summary>In one home, the third part of the chains.</summary>
public sealed class ReleaseClaimOlderJournalLastTests : ReleaseClaimOlderJournal
{
    public static TheoryData<string> Chains() => Steps(2);

    [Theory]
    [MemberData(nameof(Chains))]
    public void AnEarlierJournalBesideTheNewestRecordsKeepsTheRule(string chain) => EveryEarlierJournal(chain, secondHome: false);
}

/// <summary>In a second home that was restored from the first one's backup, with the first one still in use.</summary>
public sealed class ReleaseClaimOlderJournalHomesTests : ReleaseClaimOlderJournal
{
    public static TheoryData<string> Chains() => Steps(0);

    [Theory]
    [MemberData(nameof(Chains))]
    public void AnEarlierJournalInASecondHomeKeepsTheRule(string chain) => EveryEarlierJournal(chain, secondHome: true);
}

/// <summary>In such a second home, the second part of the chains.</summary>
public sealed class ReleaseClaimOlderJournalMoreHomesTests : ReleaseClaimOlderJournal
{
    public static TheoryData<string> Chains() => Steps(1);

    [Theory]
    [MemberData(nameof(Chains))]
    public void AnEarlierJournalInASecondHomeKeepsTheRule(string chain) => EveryEarlierJournal(chain, secondHome: true);
}

/// <summary>In such a second home, the third part of the chains.</summary>
public sealed class ReleaseClaimOlderJournalLastHomesTests : ReleaseClaimOlderJournal
{
    public static TheoryData<string> Chains() => Steps(2);

    [Theory]
    [MemberData(nameof(Chains))]
    public void AnEarlierJournalInASecondHomeKeepsTheRule(string chain) => EveryEarlierJournal(chain, secondHome: true);
}

/// <summary>What the journal may still prove: that the provider verifiably refused one exact attempt, and only while the records show none after it.</summary>
public sealed class ReleaseClaimRefusedAttemptTests
{
    [Theory]
    [InlineData("ehl", false)]
    [InlineData("ehl", true)]
    [InlineData("ebl", false)]
    [InlineData("ebl", true)]
    [InlineData("ehel", false)]
    [InlineData("ehel", true)]
    public void ALaterAttemptCountsAsStartedWhateverTheJournalSaysOfTheRefusedOne(string chain, bool secondHome)
    {
        // The first attempt was refused, with its entry. After a fresh approval the second one started a build, and its answer was lost.
        using var world = new World(secondHome);
        Copy newest = world.Run(chain)[^1];
        IReadOnlyDictionary<string, byte[]>[] journals = [.. world.Journals];
        RecordEnvelope[] attempts = world.Attempts();
        Assert.Equal(world.Unknown!.Id, attempts[^1].Id);
        int moments = 0;
        foreach (IReadOnlyDictionary<string, byte[]> journal in journals)
        {
            world.GoTo(1);
            if (!world.Refused(journal, newest, attempts[0])) continue;
            moments++;
            foreach (Command first in Enum.GetValues<Command>())
            {
                world.GoTo(1);
                world.Restore(newest, newest with { Journal = journal }, $"{chain}, with the journal of the first refusal");
                if (secondHome)
                {
                    world.Restore(newest, newest);
                    world.GoTo(2);
                    world.Restore(newest, newest with { Builds = 0, Journal = journal.Where(file => file.Key == "journal").ToDictionary() });
                }

                (int builds, RecordReference[] signed) = (world.Builds, world.Operations());
                world.Do(first);
                world.TryEveryWayOut();
                world.CancelByHand();
                Assert.True(world.Builds == builds && signed.SequenceEqual(world.Operations()), world.Trace);
            }
        }

        Assert.True(moments > 0, "No moment of the journal holds the first refusal.");
    }

    [Theory]
    [InlineData("el")]
    [InlineData("hel")]
    public void AFailureThatAPersonRecordedIsNotTheRuntimesOwnRefusal(string chain)
    {
        // The answer was lost, and the build runs. A person then records by hand that nothing was started.
        using var world = new World();
        world.Run(chain);
        IReadOnlyDictionary<string, byte[]>[] journals = [.. world.Journals];
        WriteOutcome written = world.FailByHand("I found no run.");
        Assert.True(written.Ok, written.Problem?.Message);
        Copy newest = world.Take();
        RecordReference[] signed = world.Operations();
        for (int moment = 0; moment < journals.Length; moment++)
        {
            world.Restore(newest, newest with { Journal = journals[moment] }, $"{chain}, a failure by hand, and the journal of moment {moment}");
            world.Do(Command.Resume);
            world.TryEveryWayOut();
            Assert.True(world.Builds == 1 && signed.SequenceEqual(world.Operations()), world.Trace);
        }
    }

    [Theory]
    [InlineData("el", "")]
    [InlineData("el", "A registered clone was changed.")]
    [InlineData("hel", "A registered clone was changed.")]
    public void AFailureByHandInTheRuntimesOwnWordsIsNotWritten(string chain, string rest)
    {
        // The answer was lost, and the build runs. A person takes the record of an earlier refusal as a template for this one.
        using var world = new World();
        world.Run(chain);
        IReadOnlyDictionary<string, byte[]>[] journals = [.. world.Journals];
        RecordReference[] signed = world.Operations();

        WriteOutcome written = world.FailByHand("Admission changed before dispatch; no provider was called. " + rest);

        Assert.Equal("This record of a release carries the words \"Refused before any dispatch: Admission changed before dispatch; no provider was called.\", which only the runtime's own last "
            + "check writes. It would be read as that check's refusal, and the release could be resumed although its build may run. Say in your own words what you found out.", written.Problem?.Message);
        Copy newest = world.Take();
        for (int moment = 0; moment < journals.Length; moment++)
        {
            world.Restore(newest, newest with { Journal = journals[moment] }, $"{chain}, a failure in the runtime's words, and the journal of moment {moment}");
            world.Do(Command.Resume);
            world.TryEveryWayOut();
            Assert.True(world.Builds == 1 && signed.SequenceEqual(world.Operations()), world.Trace);
        }
    }

    [Theory]
    [InlineData("enc")]
    [InlineData("aenc")]
    [InlineData("henc")]
    public void ACanceledHoldDoesNotGoOnFromTheApprovalBeforeIt(string chain)
    {
        // Changed evidence ended the first approval, and a person canceled the hold that followed. Then the evidence is as it was approved.
        using var world = new World();
        Copy canceled = world.Run(chain)[^1];
        IReadOnlyDictionary<string, byte[]>[] journals = [.. world.Journals];
        Copy newest = canceled with { Files = canceled.Files.Where(file => !file.Key.Contains("evidence-", StringComparison.Ordinal)).ToDictionary() };
        Assert.True(newest.Files.Count < canceled.Files.Count);
        for (int moment = 0; moment < journals.Length; moment++)
        {
            world.Restore(newest, newest with { Journal = journals[moment] }, $"{chain}, the evidence as before, and the journal of moment {moment}");
            RecordReference[] signed = world.Operations();
            world.Do(Command.Resume);
            world.TryEveryWayOut();
            Assert.True(world.Builds == 0 && signed.SequenceEqual(world.Operations()), world.Trace);
        }
    }

    [Theory]
    [InlineData("eh")]
    [InlineData("eb")]
    [InlineData("heh")]
    public void ARefusalWhoseRecordIsMissingIsKeptAndAsksForAFreshApproval(string chain)
    {
        // The process ended after the entry of the refusal and before its record. No later attempt is in the records.
        using var world = new World();
        int kept = 0;
        for (int end = 1; ; end++)
        {
            Copy ended = world.Run(chain, chain.Length - 1, end)[^1];
            if (!world.WasEnded) break;
            if (world.Unknown is null || !world.Refused(ended.Journal, ended)) continue;
            kept++;
            world.Restore(ended, ended, $"{chain}, ended at {end}");
            int stops = world.Stops().Length;

            world.Do(Command.Resume);

            Assert.True(world.Builds == 0 && world.Stops().Length == stops + 1 && world.Answers[^1].Recovery is { Evidence: "verified-non-dispatch", NextAction: "review" }, world.Trace);
            world.Do(Command.Resume);
            Assert.Equal(1, world.Builds);
        }

        Assert.True(kept > 0, "No interruption left the entry without its record.");
    }
}

/// <summary>The list of claims that the folders of an estate share in one home, put back to an earlier moment beside the newest records and journal.</summary>
public sealed class ReleaseClaimOlderListTests
{
    [Theory]
    [InlineData("s")]
    [InlineData("l")]
    [InlineData("bl")]
    [InlineData("hl")]
    [InlineData("acl")]
    [InlineData("e")]
    [InlineData("el")]
    [InlineData("es")]
    [InlineData("ec")]
    [InlineData("ebl")]
    [InlineData("ehl")]
    [InlineData("eml")]
    [InlineData("eal")]
    [InlineData("hel")]
    [InlineData("ael")]
    public void AnEarlierListOfClaimsBesideTheNewestRecordsKeepsTheRule(string chain)
    {
        using var world = new World(secondFolder: true);
        int cases = 0;
        for (int end = 0; ; end++)
        {
            world.GoTo(1);
            Copy newest = world.Run(chain, chain.Length - 1, end)[^1];
            if (end > 0 && !world.WasEnded) break;
            IReadOnlyDictionary<string, byte[]>[] lists = [.. world.Journals.Select(journal => journal.Where(file => file.Key == "shared").ToDictionary())];
            for (int moment = 0; moment < lists.Length; moment++)
            {
                world.GoTo(1);
                world.Restore(newest, newest, $"{chain}{(end > 0 ? $", ended at {end}" : "")}, with the list of moment {moment} of {lists.Length}");
                // Another folder of this home has the same records, a journal of its own without an entry, and nothing in the list that stops it.
                world.GoTo(2);
                world.Restore(newest, newest with { Builds = 0, Journal = lists[moment] });
                RecordReference[] signed = world.Operations();
                world.TryEveryWayOut();
                // Where the first command ended before its first record there is no release yet, and this folder can begin it.
                int here = world.Builds;
                Assert.True(signed.Length == 0 || here == 0 && signed.SequenceEqual(world.Operations()), world.Trace);
                // An observation can record that the outcome is not known, and nothing else.
                world.Do(Command.Observe);
                Assert.Equal(here, world.Builds);

                // The folder that submitted the version goes on by its own journal, whatever the list says.
                world.GoTo(1);
                world.TryEveryWayOut();
                Assert.True(here + world.Builds <= 1, world.Trace);
                cases++;
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{chain}: {cases} cases, {world.Commands} commands.");
    }
}
