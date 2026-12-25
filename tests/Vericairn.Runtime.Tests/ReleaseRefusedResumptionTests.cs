// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;
using Fixture = Vericairn.Runtime.Tests.ReleaseExposureExitTests.Fixture;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// An approved resumption that the last check before the handoff refuses. Nothing was started, so the approved stop stays: once the cause
/// is corrected, the release is resumed to its one build with the same approval, or with a fresh one where the product was revised.
/// </summary>
public sealed class ReleaseRefusedResumptionTests
{
    public static TheoryData<string, string> Changes() => new()
    {
        { "a modified file", "release.clone-dirty" },
        { "an untracked file", "release.clone-dirty" },
        { "a moved default branch", "release.default-head" },
        { "a due document", "document.release-hold" },
        { "a changed document", "document.release-hold" },
        { "a new product revision", "release.product" },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public void AResumptionThatTheLastCheckRefusedGoesOnToItsOneBuild(string change, string code)
    {
        using var release = new Release(change);

        ReleaseResponse refused = release.Resume(release.Stop, whileSigning: release.Change);

        Assert.False(refused.Ok);
        Assert.Equal("held", refused.Status);
        Assert.Contains(refused.Problem!.Findings, finding => finding.Code == code);
        Assert.Equal(0, release.Builds);
        ReleaseRecovery recovery = Assert.IsType<ReleaseRecovery>(refused.Recovery);
        Assert.Equal("verified-non-dispatch", recovery.Evidence);
        RecordEnvelope attempt = release.Latest();
        Assert.Contains("no provider was called", attempt.Body.GetRawText(), StringComparison.Ordinal);
        if (release.NeedsFreshApproval)
        {
            Assert.NotEqual(release.Stop.Id, recovery.StopOperation);
            Assert.Equal("review", recovery.NextAction);
            Assert.Equal("The product was revised after the approval, so the approved release is no longer this one. Nothing was started. "
                + "Review and approve the release again with the product's current revision.", refused.Message);
            Assert.Equal("canceled", EstateModel.BodyString(attempt, "status"));
            Assert.False(release.Resume(release.Stop).Ok);
        }
        else
        {
            Assert.Equal((release.Stop.Id, "resume"), (recovery.StopOperation, recovery.NextAction));
            Assert.StartsWith("Release admission refused: ", refused.Message, StringComparison.Ordinal);
            string next = $" No build or provider call was made. Nothing was started. The approved stop {release.Stop.Id} stays held. "
                + "Correct the cause, then resume the stop again: the same approval still counts.";
            Assert.EndsWith(next, refused.Message, StringComparison.Ordinal);
            Assert.Equal("known-failure", EstateModel.BodyString(attempt, "status"));
            // Until the cause is corrected each resumption is refused, now before anything is signed. The other commands name the same step.
            int operations = release.Operations;
            ReleaseResponse again = release.Resume(release.Stop);
            Assert.Contains(again.Problem!.Findings, finding => finding.Code == code);
            Assert.EndsWith(next, again.Message, StringComparison.Ordinal);
            Assert.All([release.Observe(), release.Submit()], held => Assert.Equal((release.Stop.Id, "verified-non-dispatch", "resume"),
                (held.Recovery?.StopOperation, held.Recovery?.Evidence, held.Recovery?.NextAction)));
            Assert.Equal(operations, release.Operations);
        }

        release.Correct();
        release.GoOnToItsBuild();
    }

    [Theory]
    [MemberData(nameof(Changes))]
    public void AnInterruptedRefusalGoesOnToItsOneBuildToo(string change, string code)
    {
        // The refused resumption ends at each journal entry and signature that it reaches, as a process that is stopped there.
        for (int end = 1; ; end++)
        {
            using var release = new Release(change, scripted: true);
            bool ended = release.Interrupted(end);
            Assert.Equal(0, release.Builds);

            // The records say nothing untrue, and the next commands can still settle the release.
            ReleaseResponse observed = release.Observe();
            Assert.True(observed.Recovery?.Evidence == "verified-non-dispatch", $"{change} ({code}), ended at {end}: {observed.Message}");
            release.Correct();
            release.GoOnToItsBuild();
            if (!ended) break;
        }
    }

    [Theory]
    [InlineData("an untracked file")]
    [InlineData("a new product revision")]
    public void ARefusedResumptionCanStillBeCanceledAndThenEndsTheVersion(string change)
    {
        for (int end = 1; ; end++)
        {
            using var release = new Release(change, scripted: true);
            bool ended = release.Interrupted(end);

            ReleaseResponse canceled = release.Cancel();

            Assert.True(canceled.Ok, $"{change}, ended at {end}: {canceled.Message}");
            Assert.Equal("canceled", canceled.Status);
            release.Correct();
            Assert.Equal("canceled", release.Observe().Recovery?.Evidence);
            foreach (RecordEnvelope stop in release.Stops()) Assert.False(release.Resume(stop).Ok);
            Assert.False(release.Submit().Ok);
            Assert.Equal(0, release.Builds);
            Assert.Equal(0, release.Fixture.Service.Validate().Errors);
            if (!ended) break;
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("prepared")]
    public void AProductRevisedBeforeTheIntentIsHeldAgainForAFreshApproval(string? stage)
    {
        using var release = new Release("a new product revision", scripted: true);
        if (stage is null) release.Change();

        ReleaseResponse refused = release.Resume(release.Stop, stage is null ? null : release.Change, stage ?? "");

        Assert.Contains(refused.Problem!.Findings, finding => finding.Code == "release.product");
        Assert.Equal("review", refused.Recovery?.NextAction);
        RecordEnvelope fresh = release.Fixture.Service.Session.Load().ById[refused.Recovery!.StopOperation];
        RecordEnvelope product = release.Fixture.Service.Session.Load().Latest(release.Fixture.Product);
        Assert.Equal(product.Reference, fresh.Subject);
        Assert.Equal((product.Id, product.ComputedHash), (Pin(fresh, "product"), Pin(fresh, "releaseProductHash")));
        // Everything else is the release that was held.
        foreach (string pin in new[] { "repository", "ref", "workflow", "checksums", "releaseCommit", "releaseDestination", "version" })
            Assert.Equal(Pin(release.Stop, pin), Pin(fresh, pin));
        release.GoOnToItsBuild();
    }

    [Fact]
    public void ARevisedProductBesideAnotherCauseAsksForTheFreshApprovalOnceThatCauseIsCorrected()
    {
        using var release = new Release("a new product revision", scripted: true);
        ReleaseResponse refused = release.Resume(release.Stop, whileSigning: () =>
        {
            release.Change();
            release.LeaveClone(clean: false);
        });

        Assert.EndsWith($"The approved stop {release.Stop.Id} stays held. Correct the cause, then resume the stop again: "
            + "the product was revised, so the release is then held for a fresh approval.", refused.Message, StringComparison.Ordinal);
        Assert.Equal((release.Stop.Id, "resume"), (refused.Recovery?.StopOperation, refused.Recovery?.NextAction));
        release.LeaveClone(clean: true);
        release.GoOnToItsBuild();
    }

    [Fact]
    public void AnotherRuntimeThatGoesOnMeanwhileEndsTheFirstResumptionBeforeItsClaim()
    {
        using var release = new Release("an untracked file", scripted: true);
        ReleaseResponse? second = null;

        // The first runtime signed its intent. Before its handoff the same stop is resumed from another process.
        ReleaseResponse first = release.Resume(release.Stop, whileSigning: () => second = release.ResumeElsewhere());

        Assert.True(second!.Ok, second.Message);
        Assert.False(first.Ok);
        Assert.Contains(first.Problem!.Findings, finding => finding.Code == "release.intent-changed");
        Assert.Contains("Another command claimed or canceled this release meanwhile. Observe the release.", first.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Nothing was started", first.Message, StringComparison.Ordinal);
        Assert.Equal(1, release.Builds);
        Assert.Equal(0, release.Fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AClaimThatAnotherProcessEnteredMeanwhileIsNotEnteredAgain()
    {
        using var release = new Release("an untracked file", scripted: true);
        const string identity = "github-releases:example/widget:v1.0.0";
        string home = release.Fixture.Service.Session.Home;

        // The records show nothing of the other claim, as when they were put back. The journal's own entry decides at the handoff.
        ReleaseResponse refused = release.Resume(release.Stop, whileSigning: () =>
        {
            using EstateSession other = EstateSession.Open(release.Fixture.Service.Root, readOnly: false, home: home);
            Assert.True(new ReleaseDispatchJournal(other).Claim(identity, release.Stop));
        });

        Assert.Equal("release.claim", refused.Problem?.Code);
        Assert.DoesNotContain("Nothing was started", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, release.Builds);
        Assert.False(release.Resume(release.Stop).Ok);
        Assert.False(release.Cancel().Ok);
        Assert.Equal(0, release.Builds);
    }

    private static string? Pin(RecordEnvelope operation, string name) => RunExposure.Text(operation.Body.GetProperty("target"), name);

    /// <summary>A held and approved release, read from a real or a scripted clone, and one change that its last check finds.</summary>
    private sealed class Release : IDisposable
    {
        private const string Guide = "docs/guide.md";
        private readonly string change;
        private readonly string? clone;
        private ReleaseSourceObservation observed;
        private readonly WritePresenceSigner signer;
        private readonly RecordEnvelope? document;

        public Release(string change, bool scripted = false)
        {
            this.change = change;
            clone = scripted ? null : Fixture.UseClone();
            observed = new(true, "main", Fixture.Commit);
            if (scripted) Fixture.PrepareRelease(Fixture.Service, exposed: true, () => observed);
            signer = new(Fixture.Run.Estate, Fixture.Service, "desktop", charterPresence: null);
            if (change.EndsWith("document", StringComparison.Ordinal))
            {
                Fixture.Run.Estate.WriteFile(Guide, "# Guide\n");
                RecordWritten declared = RunEstate.Ok(Fixture.Service.NewRecord(new("living-document", Fixture.Operator, RunEstate.Json(
                    $$"""{"path":"{{Guide}}","title":"Guide","kind":"authored","source":"estate-file","triggers":[{"on":"release","level":"refuse","product":"{{Fixture.Product.Id}}"},{"on":"decision","level":"refuse"}],"summary":"Documents the product."}"""))));
                document = Fixture.Service.Session.Load().ById[declared.Id];
                Review();
            }

            Stop = Fixture.Stop();
            Fixture.Approve(Stop, signer);
        }

        public Fixture Fixture { get; } = new();
        public RecordEnvelope Stop { get; }
        public bool NeedsFreshApproval => change == "a new product revision";
        public int Builds => Fixture.Provider.Builds.Dispatches.Count;
        public int Operations => Fixture.Service.Session.Load().OfType("operation").Count();

        public void Change()
        {
            switch (change)
            {
                case "a modified file" or "an untracked file" when clone is null: observed = observed with { Clean = false }; break;
                case "a moved default branch" when clone is null: observed = observed with { DefaultHead = new string('f', 40) }; break;
                case "a modified file": File.WriteAllText(Path.Combine(clone!, "README.md"), "An unfinished edit.\n"); break;
                case "an untracked file": File.WriteAllText(Path.Combine(clone!, "notes.txt"), "A note.\n"); break;
                case "a moved default branch":
                    string next = RunEstate.Git(clone!, "commit-tree", "-p", "HEAD", "-m", "A later change", "HEAD^{tree}");
                    RunEstate.Git(clone!, "update-ref", "refs/remotes/origin/main", next);
                    break;
                case "a changed document": Fixture.Run.Estate.WriteFile(Guide, "# A revised guide\n"); break;
                case "a due document":
                    RunEstate.Ok(Fixture.Service.NewRecord(new("decision", Fixture.Operator, RunEstate.Json(
                        """{"title":"The widget's name","statement":"It keeps its name.","summary":"The widget keeps its name.","synthesis":"The name is known.","effects":["The widget keeps its name."],"affects":[],"decidedBy":"OPERATOR","decidedAt":"2026-10-13T12:00:00Z","stake":"low","notAuthorized":["Another name."],"documents":["docs/guide.md"]}""".Replace("OPERATOR", Fixture.Operator, StringComparison.Ordinal)))));
                    break;
                default:
                    RecordEnvelope product = Fixture.Service.Session.Load().Latest(Fixture.Product);
                    RunEstate.Ok(Fixture.Service.NewRecord(new("product", Fixture.Operator, product.Body, Supersedes: product.Id, Expected: product.ComputedHash)));
                    break;
            }
        }

        public void Correct()
        {
            observed = new(true, "main", Fixture.Commit);
            switch (change)
            {
                case "a modified file" when clone is not null: File.WriteAllText(Path.Combine(clone, "README.md"), "The widget.\n"); break;
                case "an untracked file" when clone is not null: File.Delete(Path.Combine(clone, "notes.txt")); break;
                case "a moved default branch" when clone is not null: RunEstate.Git(clone, "update-ref", "refs/remotes/origin/main", Fixture.Commit); break;
                case "a changed document": Fixture.Run.Estate.WriteFile(Guide, "# Guide\n"); break;
                case "a due document": Review(); break;
            }
        }

        public void LeaveClone(bool clean) => observed = observed with { Clean = clean };

        public ReleaseResponse Resume(RecordEnvelope stop, Action? whileSigning = null, string at = "before-dispatch")
        {
            Fixture.Service.ReleaseBoundary = whileSigning is null ? null : stage =>
            {
                if (stage != at) return;
                Fixture.Service.ReleaseBoundary = null;
                whileSigning();
            };
            ReleaseResponse answer = Fixture.Service.ReleaseObserve(Fixture.Observe with { Resume = stop.Id });
            Fixture.Service.ReleaseBoundary = null;
            return answer;
        }

        public ReleaseResponse ResumeElsewhere()
        {
            using var other = Runtime.Service.EstateService.Open(Fixture.Service.Root);
            other.Providers = Fixture.Service.Providers;
            other.KeyStores = Fixture.Service.KeyStores;
            return other.ReleaseObserve(Fixture.Observe with { Resume = Stop.Id });
        }

        /// <summary>Resumes the approved stop with the change, and ends the process at one journal entry or signature. False when it reached no such one.</summary>
        public bool Interrupted(int end)
        {
            int reached = 0;
            bool ended = false, changing = false;
            Fixture.Service.BeforeSigningRecord = Reach;
            Fixture.Service.ReleaseJournalBoundary = _ => Reach();
            try { Resume(Stop, () => { changing = true; Change(); changing = false; }); }
            catch (ProcessEnded) { ended = true; }
            var keys = Fixture.Service.KeyStores;
            Fixture.Run.Reopen();
            Fixture.Service.KeyStores = keys;
            return ended;

            // The change itself is not the release's process.
            void Reach()
            {
                if (!changing && ++reached == end) throw new ProcessEnded();
            }
        }

        public ReleaseResponse Observe() => Fixture.Service.ReleaseObserve(Fixture.Observe);
        public ReleaseResponse Cancel() => Fixture.Service.ReleaseObserve(Fixture.Observe with { Cancel = "It never left." });

        public ReleaseResponse Submit()
        {
            RecordEnvelope product = Fixture.Service.Session.Load().Latest(Fixture.Product);
            return Fixture.Service.ReleaseSubmit(Fixture.Submit with { Product = product.Id, Expected = product.ComputedHash, Reconciliation = "The cause is corrected." });
        }

        public RecordEnvelope Latest() => Fixture.Service.Session.Load().Latest(Stop);

        public RecordEnvelope[] Stops() => [.. Fixture.Service.Session.Load().OfType("operation").Where(record => Records.Types.OutwardExposure.IsStop(record))];

        /// <summary>What the operator does next: approve the release again where that is asked, and resume it.</summary>
        public void GoOnToItsBuild()
        {
            string approval = Fixture.Service.Session.Load().OfType("operator-request-close").Single().Id;
            // An observation names the stop to go on from. A product revision that is still to be held again gets its fresh stop first.
            ReleaseResponse answer = Observe();
            if (answer.Recovery is { NextAction: "resume" }) answer = Resume(Stop);
            if (NeedsFreshApproval && !answer.Ok)
            {
                Assert.True(answer.Recovery is { NextAction: "review", Evidence: "verified-non-dispatch" }, answer.Message);
                RecordEnvelope fresh = Fixture.Service.Session.Load().ById[answer.Recovery!.StopOperation];
                Assert.NotEqual(Stop.Id, fresh.Id);
                approval = Fixture.Approve(fresh, signer).Id;
                answer = Resume(fresh);
            }

            Assert.True(answer.Ok, answer.Message);
            Assert.Equal("dispatched", answer.Status);
            Assert.Equal(1, Builds);
            EstateModel model = Fixture.Service.Session.Load();
            Assert.Equal(approval, Pin(model.ById[answer.Operation!.Id], "releaseApproval"));
            Assert.Equal(0, Fixture.Service.Validate().Errors);
            foreach (RecordEnvelope stop in Stops()) Assert.False(Resume(stop).Ok);
            Assert.False(Submit().Ok);
            Assert.False(Cancel().Ok);
            Assert.Equal(1, Builds);

            Fixture.Provider.Complete(answer.Run!);
            Fixture.AssertCandidate(Observe());
        }

        public void Dispose()
        {
            signer.Dispose();
            Fixture.Dispose();
        }

        private void Review() => Assert.True(Fixture.Service.DocumentReview(document!.Id, new DocumentReviewRequest(Fixture.Operator, "current", "Read the guide.")).Ok);
    }

    private sealed class ProcessEnded : Exception;
}
