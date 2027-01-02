// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using static Vericairn.Runtime.Tests.ReleaseClaimWorld;
using World = Vericairn.Runtime.Tests.ReleaseClaimWorld;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// What a person writes by hand of a release, of its attempt or of its stop is their own statement, and the recovery takes it for what it
/// is: a canceled release does not go on, a started one gets no second build, and the runtime signs nothing that says otherwise. The
/// letters of a chain are those of <see cref="ReleaseClaimRuleTests.Chains"/>.
/// </summary>
public abstract class ReleaseClaimPerson
{
    private const string NextNumber = "use the next version number, for example 1.0.1.";

    // What a person can say, one record a letter: canceled (C), failed (F), dispatched (D), of unknown outcome (U) or observed (O). A small
    // letter names the run. Every statement and every first command run with VERICAIRN_TEST_CLAIM_ENDS=1, and the shorter lists otherwise.
    private static readonly string[] Said = ["C", "F", "f", "D", "u", "uo", "UC", "CD"],
        MoreSaid = ["d", "U", "UO", "uC", "UF", "uf", "DF", "df", "Cd", "CU", "FC", "FD", "Fd", "FU", "FUC"];

    /// <summary>A release in each state, and whether a person writes on its own record or on its stop's.</summary>
    protected static TheoryData<string, bool> Statements(int part)
    {
        // Refused and then held on a line of its own, held at once, held again, ended by a change, resumed with each outcome, canceled, and never held.
        string[] chains = ["he", "be", "ae", "e", "eh", "ae+n", "hem", "hel", "hes", "el", "es", "em", "hec", "h", "a", "l", "s"];
        // A release that was held at once is its own stop, so both records are the same one there.
        return new(chains.SelectMany(chain => chain.Contains('e') && chain is not ("e" or "el" or "es" or "em") ? new[] { (chain, false), (chain, true) } : [(chain, false)])
            .Where((_, index) => index % 3 == part));
    }

    protected static void WhatAPersonSays(string chain, bool ofTheStop)
    {
        using var world = new World();
        bool all = ReleaseClaimRuleTests.Setting("VERICAIRN_TEST_CLAIM_ENDS", 0) > 0;
        List<Copy> copies = Run(world, chain);
        Copy newest = copies[^1];
        IReadOnlyDictionary<string, byte[]>[] journals = Distinct(world);
        int cases = 0, wrote = 0, went = 0;
        foreach (string said in all ? Said.Concat(MoreSaid) : Said)
        {
            // An estate takes no revision that cannot follow, such as the cancellation of a build that was seen. That is no case.
            world.Restore(newest, newest, $"{chain}: {said}");
            if (!Write(world, said, ofTheStop)) continue;
            wrote++;
            if (all) cases += PutBackAndPulledIn(world, chain, said, ofTheStop, copies);
            for (int moment = 0; moment < journals.Length; moment++)
            {
                bool open = false;
                // A resumption that is refused writes nothing, so the cancellation after it stands where it would have stood first.
                foreach (Command first in all ? Enum.GetValues<Command>() : [Command.Resume])
                {
                    world.Restore(newest, newest, $"{chain}: {said} on the {(ofTheStop ? "stop's" : "release's")} record, and the journal of moment {moment} of {journals.Length}");
                    if (said is not ("C" or "F" or "FC") && world.Builds == 0) world.StartOutside();
                    Assert.True(Write(world, said, ofTheStop), world.Trace);
                    int builds = world.Builds;
                    world.Restore(world.Take(), world.Take() with { Journal = journals[moment] });

                    world.Do(first);
                    world.TryEveryWayOut();
                    world.Do(Command.Observe);

                    // The world holds that no build is followed by another, or by a record or an answer that says otherwise. Only a failure lets a release go on.
                    Assert.True(world.Builds == builds || said == "F" && builds == 0, world.Trace);
                    if (world.Builds > builds) went++;
                    open |= world.Open;
                    cases++;
                }

                Assert.True(open, world.Trace);
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{chain}, {(ofTheStop ? "the stop's record" : "the release's record")}: {wrote} statements, {cases} cases, {went} went on.");
        // A failure on the release's own record says what was known when its stop was held, so the approval of that stop still counts.
        Assert.True(wrote > 0 && went > 0 == (chain is "he" or "be" && !ofTheStop), $"{wrote} statements written, {went} cases went on.");
    }

    // The statement comes from elsewhere, or from before the home was put back: the home goes on from each earlier moment by itself, and gets
    // the newest records after each of its steps.
    private static int PutBackAndPulledIn(World world, string chain, string said, bool ofTheStop, List<Copy> copies)
    {
        int cases = 0;
        for (int backup = 0; backup < copies.Count; backup++)
        {
            foreach (string meanwhile in new[] { "", "b", "h", "e", "eh", "em", "c", "a", "ae" })
            {
                bool open = false, went = false;
                foreach (Command first in Enum.GetValues<Command>())
                {
                    world.Restore(copies[^1], copies[^1], $"{chain}: {said} on the {(ofTheStop ? "stop's" : "release's")} record, put back to the moment after step {backup}, then '{meanwhile}', then the newest records");
                    bool starts = said is not ("C" or "F" or "FC");
                    if (starts && world.Builds == 0) world.StartOutside();
                    Assert.True(Write(world, said, ofTheStop), world.Trace);
                    Copy newest = world.Take();
                    world.PutBack(copies[backup]);
                    int builds = world.Builds;
                    foreach (char letter in meanwhile) world.Step(letter);
                    if (went = world.Builds > builds) break;
                    world.Pull(newest);
                    world.Correct();

                    world.Do(first);
                    world.TryEveryWayOut();
                    world.Do(Command.Observe);

                    // A failure alone, and a build that was never started, let the release go on to its one build.
                    Assert.True(world.Builds == builds || said == "F" && builds == 0, world.Trace);
                    open |= world.Open;
                    cases++;
                }

                Assert.True(open || went, world.Trace);
            }
        }

        return cases;
    }

    private static List<Copy> Run(World world, string chain)
    {
        if (!chain.EndsWith("+n", StringComparison.Ordinal)) return world.Run(chain);
        // The approval ended, on the stop's own record, and the process ended before the next hold.
        for (int end = 1; ; end++)
        {
            List<Copy> ended = world.Run(chain.Replace("+", "", StringComparison.Ordinal), chain.Length - 2, end);
            Assert.True(world.WasEnded, "No interruption left the ending without the next hold.");
            if (world.Stops().Length == 1 && EstateModel.BodyString(world.Service.Session.Load().Latest(world.Stops()[0]), "status") == "canceled") return ended;
        }
    }

    internal static bool Write(World world, string said, bool ofTheStop) => said.All(letter => world.Say(char.ToUpperInvariant(letter) switch
    {
        'C' => "canceled", 'F' => "known-failure", 'D' => "dispatched", 'U' => "uncertain", _ => "observed-success",
    }, char.IsLower(letter) ? world.LastRun ?? "1000" : null, ofTheStop).Ok);

    // Without the entries that only tell other folders of this home of the claim.
    private protected static IReadOnlyDictionary<string, byte[]>[] Distinct(World world) =>
        [.. world.Journals.DistinctBy(files => files.TryGetValue("journal", out byte[]? bytes) ? Convert.ToHexString(SHA256.HashData(bytes)) : "")];

    private protected static string Canceled(RecordEnvelope record, RecordEnvelope stop) =>
        $"Operation {record.Id} canceled release 1.0.0 apart from its stop {stop.Id}, so the stop is not resumed. Next: {NextNumber}";

    private protected static string Started(RecordEnvelope record, RecordEnvelope stop, string? run) =>
        $"Operation {record.Id} records a start of release 1.0.0 apart from its stop {stop.Id}, and names {(run is null ? "no run" : "run " + run)}. It counts as started, so the release is neither "
            + "resumed nor canceled. Next: " + (run is null ? $"observe the release, which records its build when there is one. If there is none, {NextNumber}"
                : $"observe the release, which records the build of that run when the provider proves it. If the run failed, {NextNumber}");

    private protected static string Ran(RecordEnvelope record, RecordEnvelope stop, string run) =>
        $"Operation {record.Id} resumed release 1.0.0 from the approved stop {stop.Id} and names run {run}. A build was started, so the release is neither resumed nor canceled. "
            + $"Next: observe the release, which records the build of that run when the provider proves it. If the run failed, {NextNumber}";
}

/// <summary>Everything a person can say, in each state, with each earlier journal.</summary>
public sealed class ReleaseClaimPersonTests : ReleaseClaimPerson
{
    public static TheoryData<string, bool> States() => Statements(0);

    [Theory]
    [MemberData(nameof(States))]
    public void WhatAPersonSaysOfAReleaseCounts(string chain, bool ofTheStop) => WhatAPersonSays(chain, ofTheStop);
}

/// <summary>The second part of the states.</summary>
public sealed class ReleaseClaimPersonMoreTests : ReleaseClaimPerson
{
    public static TheoryData<string, bool> States() => Statements(1);

    [Theory]
    [MemberData(nameof(States))]
    public void WhatAPersonSaysOfAReleaseCounts(string chain, bool ofTheStop) => WhatAPersonSays(chain, ofTheStop);
}

/// <summary>The third part of the states.</summary>
public sealed class ReleaseClaimPersonLastTests : ReleaseClaimPerson
{
    public static TheoryData<string, bool> States() => Statements(2);

    [Theory]
    [MemberData(nameof(States))]
    public void WhatAPersonSaysOfAReleaseCounts(string chain, bool ofTheStop) => WhatAPersonSays(chain, ofTheStop);
}

/// <summary>What each answer says of such a record, and the ways that it names.</summary>
public sealed class ReleaseClaimPersonAnswerTests : ReleaseClaimPerson
{
    [Theory]
    [InlineData("he")]
    [InlineData("be")]
    public void ACancellationOfTheReleaseEndsItWhileItsStopIsHeld(string chain)
    {
        // The release was refused, and then held on a line of its own. The operator approved the stop, and a person canceled the release.
        using var world = new World();
        world.Run(chain);
        RecordEnvelope stop = world.Stops()[^1];
        Assert.NotNull(world.Approve(stop));
        Assert.True(world.Say("canceled").Ok);
        string expected = Canceled(world.ReleaseRecord, stop);
        RecordReference[] signed = world.Operations();

        foreach (Command command in new[] { Command.Resume, Command.SubmitReconciled, Command.Observe })
        {
            world.Do(command);
            ReleaseResponse answer = world.Answers[^1];
            Assert.Equal(expected, answer.Message);
            Assert.True(answer.Recovery is { Evidence: "canceled", NextAction: "none" }, world.Trace);
        }

        Assert.True(world.Builds == 0 && signed.SequenceEqual(world.Operations()), world.Trace);

        // The stop's own record can still be closed, as before. It says of that stop what is true, and the answer stays.
        world.Do(Command.Cancel);
        Assert.True(Assert.Single(world.Answers) is { Ok: true, Status: "canceled" } && world.Operations().Length == signed.Length + 1, world.Trace);
        world.TryEveryWayOut();
        Assert.True(world.Builds == 0 && world.Operations().Length == signed.Length + 1, world.Trace);
        Assert.Equal(0, world.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("he", "dispatched", true)]
    [InlineData("he", "dispatched", false)]
    [InlineData("be", "uncertain", true)]
    [InlineData("ae", "uncertain", false)]
    [InlineData("eh", "dispatched", true)]
    public void AStartByHandHoldsTheReleaseAndLeadsToItsRun(string chain, string status, bool named)
    {
        using var world = new World();
        world.Run(chain);
        RecordEnvelope stop = world.Stops()[^1];
        Assert.NotNull(world.Approve(stop));
        string run = world.StartOutside();
        Assert.True(world.Say(status, named ? run : null).Ok);
        string expected = Started(world.ReleaseRecord, stop, named ? run : null);
        RecordReference[] signed = world.Operations();

        foreach (Command command in new[] { Command.Resume, Command.SubmitReconciled, Command.Cancel })
        {
            world.Do(command);
            ReleaseResponse answer = world.Answers[^1];
            Assert.Equal(expected, answer.Message);
            Assert.True(answer is { Ok: false, Recovery: { Evidence: "possible-dispatch", NextAction: "reconcile" } }, world.Trace);
        }

        // Nor does a cancellation of the stop by hand say anything else beside it.
        world.CancelByHand();
        Assert.True(world.Builds == 1 && signed.SequenceEqual(world.Operations()), world.Trace);

        // The way that the answer names: the build is recorded, and the stop is settled with it.
        world.Finish();
        world.Do(Command.Observe);
        Assert.True(Assert.Single(world.Answers) is { Ok: true, Status: "observed-success" }, world.Trace);
        world.TryEveryWayOut();
        Assert.True(world.Builds == 1 && world.Answers[^1].Recovery is { Evidence: "settled", NextAction: "none" }, world.Trace);
        Assert.Equal(0, world.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("e")]
    [InlineData("he")]
    public void AFailureOnTheStopsOwnRecordClosesIt(string chain)
    {
        using var world = new World();
        world.Run(chain);
        RecordEnvelope stop = world.Stops()[^1];
        Assert.True(world.Say("known-failure", ofTheStop: true).Ok);
        string id = world.Service.Session.Load().Latest(stop).Id;
        RecordReference[] signed = world.Operations();

        foreach (Command command in new[] { Command.Resume, Command.Submit, Command.SubmitReconciled, Command.Observe, Command.Cancel })
        {
            world.Do(command);
            ReleaseResponse answer = world.Answers[^1];
            Assert.Equal($"Operation {id} closed stop {stop.Id} of release 1.0.0 as failed, so the stop is not resumed. Next: use the next version number, for example 1.0.1.", answer.Message);
        }

        Assert.True(world.Builds == 0 && signed.SequenceEqual(world.Operations()), world.Trace);
    }

    [Theory]
    [InlineData("es", "uncertain")]
    [InlineData("es", "known-failure")]
    [InlineData("hes", "uncertain")]
    [InlineData("hes", "known-failure")]
    [InlineData("ehs", "uncertain")]
    public void AnAttemptThatNamesItsRunIsNotCanceled(string chain, string status)
    {
        // The build was started, and its run is on record. A person then writes that its outcome is not known, or that it failed.
        using var world = new World();
        world.Run(chain);
        IReadOnlyDictionary<string, byte[]>[] journals = [.. world.Journals];
        string run = world.LastRun!;
        Assert.True(world.Say(status).Ok);
        Copy newest = world.Take();
        RecordReference[] signed = world.Operations();
        for (int moment = 0; moment < journals.Length; moment++)
        {
            world.Restore(newest, newest with { Journal = journals[moment] }, $"{chain}, {status} by hand, and the journal of moment {moment}");

            world.Do(Command.Cancel);

            ReleaseResponse answer = Assert.Single(world.Answers);
            Assert.Equal(Ran(world.ReleaseRecord, world.Stops()[^1], run), answer.Message);
            Assert.False(answer.Ok);
            world.TryEveryWayOut();
            Assert.True(world.Builds == 1 && signed.SequenceEqual(world.Operations()), world.Trace);
        }

        // The way that the answer names.
        world.Restore(newest, newest);
        world.Finish();
        world.Do(Command.Reconcile);
        Assert.True(Assert.Single(world.Answers) is { Ok: true, Status: "observed-success" }, world.Trace);
    }

    [Theory]
    [InlineData("el", null)]
    [InlineData("hel", null)]
    [InlineData("el", "Admission changed before dispatch; no provider was called. The clone was changed.")]
    [InlineData("hel", "Admission changed before dispatch; no provider was called. The clone was changed.")]
    public void AnAttemptThatAPersonCanceledIsNotSaidToHaveEndedBeforeTheCall(string chain, string? reason)
    {
        // The answer was lost, and the build runs. A person cancels the attempt by hand, in their own words or in those that the runtime gives as
        // its reason. No journal knows more than they do.
        using var world = new World();
        world.Run(chain);
        IReadOnlyDictionary<string, byte[]>[] journals = [.. world.Journals];
        Assert.True(world.ByHand(world.ReleaseRecord, body => { (body["status"], body["reconciliation"]) = ("canceled", reason ?? "By hand."); return body; }).Ok);
        string canceled = world.ReleaseRecord.Id;
        Copy newest = world.Take();
        RecordReference[] signed = world.Operations();
        for (int moment = 0; moment < journals.Length; moment++)
        {
            world.Restore(newest, newest with { Journal = journals[moment] }, $"{chain}, canceled by hand, and the journal of moment {moment}");

            world.Do(Command.Cancel);

            Assert.DoesNotContain("before the provider was called", Assert.Single(world.Answers).Message, StringComparison.Ordinal);
            // The words of the runtime let the cancellation stand as settled. The answer says who ended it, and not why.
            Assert.True(!world.Answers[^1].Ok || reason is not null && world.Answers[^1].Message.EndsWith($": canceled. Operation {canceled} ended it, and nothing can resume it now.", StringComparison.Ordinal), world.Trace);
            world.TryEveryWayOut();
            Assert.True(world.Builds == 1 && signed.SequenceEqual(world.Operations()), world.Trace);
        }
    }

    [Theory]
    [InlineData("canceled", false)]
    [InlineData("canceled", true)]
    [InlineData("dispatched", false)]
    [InlineData("dispatched", true)]
    public void AStatementFromAnotherHomeCountsInBoth(string status, bool added)
    {
        // The second home is a restored copy of the first. The person writes there, and the first home gets the record with a copy or a pull.
        using var world = new World(secondHome: true);
        Copy newest = world.Run("he")[^1];
        IReadOnlyDictionary<string, byte[]>[] journals = Distinct(world);
        for (int moment = 0; moment < journals.Length; moment++)
        {
            world.GoTo(1);
            world.Restore(newest, newest, $"{status} in the second home, and the journal of moment {moment}");
            world.GoTo(2);
            world.Restore(newest, newest with { Journal = journals[moment].Where(file => file.Key == "journal").ToDictionary() });
            if (status == "dispatched") world.StartOutside();
            Assert.True(world.Say(status, status == "dispatched" ? world.LastRun : null).Ok, world.Trace);
            int builds = world.Builds;
            world.TryEveryWayOut();
            Assert.True(world.Builds == builds, world.Trace);

            world.GoTo(1);
            world.Bring(added);
            world.Do(Command.Resume);
            Assert.True(world.Builds == 0 && world.Answers[^1].Recovery is { NextAction: "none" or "reconcile" }, world.Trace);
            world.TryEveryWayOut();
            Assert.True(world.Builds == 0, world.Trace);
        }
    }

    [Theory]
    [InlineData("canceled", false)]
    [InlineData("dispatched", false)]
    [InlineData("known-failure", true)]
    public void AnInterruptionAtEveryStepChangesNothingInIt(string status, bool ofTheStop)
    {
        using var world = new World();
        Copy refused = world.Run("h")[^1], held = world.Run("he")[^1];
        int cases = 0;

        // The hold itself, or a command on the held release, ends at every entry and signature that it reaches, and the person writes then.
        // A hold that lacks its proof or its request is not completed after that record.
        foreach ((Copy from, Command command, Outcome next) in new[]
        {
            (refused, Command.SubmitReconciled, Outcome.Started), (held, Command.Resume, Outcome.Started), (held, Command.Resume, Outcome.RefusedByHost), (held, Command.Cancel, Outcome.Started),
        })
        {
            for (int end = 1; ; end++)
            {
                world.Restore(from, from, $"{command} from {(from == held ? "the hold" : "the refusal")}, with the host's answer {next}, ended at {end}, then {status} by hand");
                (world.Exposed, world.Next) = (from != held, next);
                bool ended = world.Do(command, end);
                world.Correct();
                if (!ended) break;
                if (status == "dispatched" && world.Builds == 0) world.StartOutside();
                int builds = world.Builds;
                if (ofTheStop && world.Stops().Length == 0 || !world.Say(status, status == "dispatched" ? world.LastRun : null, ofTheStop).Ok) continue;
                int requests = world.Requests;
                world.Do(Command.SubmitReconciled);
                world.Do(Command.Resume);
                world.TryEveryWayOut();
                world.Do(Command.Observe);
                Assert.True(world.Builds == builds && world.Requests == requests, world.Trace);
                cases++;
            }
        }

        // And a command after the person's record ends at every step.
        foreach (Command command in Enum.GetValues<Command>())
        {
            for (int end = 1; ; end++)
            {
                world.Restore(held, held, $"{status} by hand, then {command} ended at {end}");
                if (status == "dispatched") world.StartOutside();
                Assert.True(world.Say(status, status == "dispatched" ? world.LastRun : null, ofTheStop).Ok, world.Trace);
                int builds = world.Builds;
                bool ended = world.Do(command, end);
                world.TryEveryWayOut();
                Assert.True(world.Builds == builds, world.Trace);
                cases++;
                if (!ended) break;
            }
        }

        Assert.True(cases > 12, $"{cases} cases.");
    }

    [Theory]
    [InlineData("known-failure", true)]
    [InlineData("known-failure", false)]
    [InlineData("canceled", true)]
    [InlineData("canceled", false)]
    public void AnAttemptThatAReconciliationWithdrewCountsAsStarted(string status, bool settled)
    {
        // The process ended after the handoff and before the outcome was on record. In a clone without that attempt a person revised the
        // release, and both came together. Side by side, or settled for the person's record.
        using var world = new World();
        List<Copy> copies = [];
        RecordEnvelope? attempt = null;
        for (int end = 1; attempt is null; end++)
        {
            copies = world.Run("hel", 2, end);
            Assert.True(world.WasEnded, "No interruption left the claim of a build without its outcome.");
            if (world.Builds == 1 && world.Unknown is { } claim && !world.Service.Session.Load().OfType("operation").Any(record => record.Id == claim.Supersedes && world.Attempts().Contains(record))) attempt = claim;
        }

        IReadOnlyDictionary<string, byte[]>[] journals = [.. world.Journals];
        RecordEnvelope stop = world.Stops()[^1];
        world.Restore(copies[2], copies[^1], $"{status} in a clone");
        RecordEnvelope refused = world.ReleaseRecord;
        Assert.Equal(refused.Id, attempt.Supersedes);
        Assert.True(world.Say(status).Ok, world.Trace);
        RecordEnvelope own = world.ReleaseRecord;
        Copy clone = world.Take();
        world.Restore(clone with { Files = clone.Files.Concat(copies[^1].Files.Where(file => !clone.Files.ContainsKey(file.Key))).ToDictionary() });
        if (settled)
        {
            WriteOutcome written = world.Write("reconciliation", new JsonObject { ["kept"] = own.Id, ["withdrawn"] = new JsonArray(attempt.Id), ["note"] = "I keep mine." }, refused.Reference);
            Assert.True(written.Ok, JsonSerializer.Serialize(written.Problem));
            Assert.Equal(own.Id, world.ReleaseRecord.Id);
        }

        Copy newest = world.Take();
        RecordReference[] signed = world.Operations();
        for (int moment = 0; moment < journals.Length; moment++)
        {
            world.Restore(newest, newest with { Journal = journals[moment] }, $"{status} in a clone, {(settled ? "settled" : "side by side")}, and the journal of moment {moment}");
            world.Do(Command.Resume);
            if (settled)
                Assert.Equal($"Operation {attempt.Id} was to resume release 1.0.0 from the approved stop {stop.Id}, and its outcome is not known. Nothing here proves that no build was started, so the release is "
                    + "neither resumed nor canceled. Next: observe the release, which records its build when there is one. If there is none, use the next version number, for example 1.0.1.", world.Answers[^1].Message);
            world.TryEveryWayOut();
            world.Do(Command.Observe);
            Assert.True(world.Builds == 1 && signed.SequenceEqual(world.Operations()), world.Trace);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("h")]
    [InlineData("he")]
    [InlineData("e")]
    [InlineData("hem")]
    public void AVersionThatAReleaseRecordNamesIsNotBuiltAgain(string chain)
    {
        // A person built and published the version themselves, and recorded the release without its operation.
        using var world = new World();
        world.Run("sf");
        RecordEnvelope candidate = world.Service.Session.Load().Current("release").Last();
        JsonObject body = JsonNode.Parse(candidate.Body.GetRawText())!.AsObject();
        body["evidence"] = new JsonArray(new JsonObject { ["summary"] = "I built it by hand." });
        world.Run(chain);
        IReadOnlyDictionary<string, byte[]>[] journals = [.. world.Journals];
        world.StartOutside();
        RecordReference own = Written(world.Write("release", body, candidate.Subject));
        Written(world.Write("acceptance", new JsonObject { ["statement"] = "I compared its files.", ["basis"] = new JsonArray(), ["self"] = true }, own));
        (body["status"], body["publishedAt"], body["url"]) = ("published", RecordParser.FormatTimestamp(DateTimeOffset.UtcNow), "https://example.invalid/widget/1.0.0");
        string published = Written(world.Write("release", body, candidate.Subject, own.Id)).Id;
        Copy newest = world.Take();
        RecordReference[] signed = world.Operations();
        for (int moment = 0; moment < journals.Length; moment++)
        {
            world.Restore(newest, newest with { Journal = journals[moment] }, $"'{chain}', published by hand, and the journal of moment {moment}");
            world.Do(Command.SubmitReconciled);
            Assert.Contains($"Release {published} records this version as published at this destination, so it was built already. A version has one build. Next: use the next version number, for example 1.0.1.",
                world.Answers[^1].Message, StringComparison.Ordinal);
            Assert.True(!chain.Contains('e') || world.Answers[^1].Recovery is { Evidence: "settled", NextAction: "none" }, world.Trace);
            world.TryEveryWayOut();
            Assert.True(world.Builds == 1 && signed.SequenceEqual(world.Operations()), world.Trace);
        }

        static RecordReference Written(WriteOutcome written)
        {
            Assert.True(written.Ok, JsonSerializer.Serialize(written.Problem));
            return new("release", written.Written!.Id, written.Written.Hash);
        }
    }
}
