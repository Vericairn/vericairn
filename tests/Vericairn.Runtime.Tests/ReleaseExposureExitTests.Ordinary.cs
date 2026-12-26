// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed partial class ReleaseExposureExitTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APreHandoffRefusalSurvivesADeclinedRecordSignature(bool resume)
    {
        using var fixture = new Fixture();
        RecordEnvelope? stop = null;
        if (resume) stop = fixture.Stop();
        else ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);

        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        if (stop is not null) fixture.Approve(stop, signer);
        fixture.Provider.Builds.NextDispatch = FakeReleaseProvider.DispatchBehavior.RefuseAuthentication;
        fixture.Provider.AtDispatch = () =>
        {
            fixture.Provider.AtDispatch = null;
            signer.BeforeSign = () => throw new UnauthorizedAccessException("Declined the refusal record signature.");
        };

        ReleaseResponse refusal = stop is null ? fixture.Service.ReleaseSubmit(fixture.Submit)
            : fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));
        Assert.False(refusal.Ok);
        Assert.Empty(fixture.Provider.Builds.Dispatches);
        signer.BeforeSign = null;
        fixture.Provider.Builds.NextDispatch = FakeReleaseProvider.DispatchBehavior.Normal;

        if (stop is null)
        {
            ReleaseResponse canceled = fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "The provider refused before handoff." });
            Assert.True(canceled.Ok, canceled.Message);
            ReleaseResponse retry = fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The provider login is ready." });
            Assert.True(retry.Ok, retry.Message);
            Assert.Single(fixture.Provider.Builds.Dispatches);
        }
        else
        {
            ReleaseResponse recovered = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));
            ReleaseRecovery recovery = Assert.IsType<ReleaseRecovery>(recovered.Recovery);
            Assert.True(recovery.Evidence == "verified-non-dispatch", recovered.Message);
            Assert.NotEqual(stop.Id, recovery.StopOperation);
            Assert.Empty(fixture.Provider.Builds.Dispatches);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnObservationKeepsASavedRefusalUnlessTheProviderShowsABuild(bool startedElsewhere)
    {
        using var fixture = new Fixture();
        ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Provider.Builds.NextDispatch = FakeReleaseProvider.DispatchBehavior.RefuseAuthentication;
        fixture.Provider.AtDispatch = () =>
        {
            fixture.Provider.AtDispatch = null;
            signer.BeforeSign = () => throw new UnauthorizedAccessException("Declined the refusal record signature.");
        };
        Assert.False(fixture.Service.ReleaseSubmit(fixture.Submit).Ok);
        signer.BeforeSign = null;
        if (startedElsewhere) fixture.Provider.Complete(fixture.Provider.SimulateOutsideDispatch().RunId!);

        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);
        RecordEnvelope[] signed = [.. fixture.Service.Session.Load().OfType("operation")];
        RecordEnvelope uncertain = Assert.Single(signed, record => EstateModel.BodyString(record, "status") == "uncertain");
        if (startedElsewhere)
        {
            // The records go back to the uncertain revision. Its attempt started nothing, and still the version has a build.
            fixture.AssertCandidate(observed);
            PutBack(fixture, fixture.Service.Session.Load().Records.Where(record => record.AtTime < uncertain.AtTime
                || string.CompareOrdinal(record.Id, uncertain.Id) <= 0).Select(record => record.Id).ToHashSet(StringComparer.Ordinal));
        }

        ReleaseResponse canceled = fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "The provider refused before the handoff." });
        ReleaseResponse again = fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The provider login is ready." });

        Assert.True(canceled.Ok != startedElsewhere, canceled.Message);
        Assert.True(again.Ok != startedElsewhere, again.Message);
        Assert.Single(fixture.Provider.Builds.Dispatches);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOlderCopyAfterARefusedSubmissionNeitherCancelsNorStartsASecondBuild(bool byTheHost)
    {
        using var fixture = new Fixture();
        ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);
        HashSet<string> attempt = [];
        fixture.Service.Providers.Register(new RefusingProvider(fixture.Provider, byTheHost, () => attempt = RecordIds(fixture)));
        ReleaseResponse refused = fixture.Service.ReleaseSubmit(fixture.Submit);
        Assert.Equal("known-failure", refused.Status);
        fixture.Service.Providers.Register(fixture.Provider);
        Assert.True(fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The cause is removed." }).Ok);
        Assert.Single(fixture.Provider.Builds.Dispatches);

        // The records go back to the first attempt, as a branch switch or a restore puts them. This computer's journal stays.
        PutBack(fixture, attempt);
        ReleaseResponse canceled = fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "It never left." });
        ReleaseResponse again = fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "It never left." });

        Assert.False(canceled.Ok);
        Assert.Equal("release.claim", canceled.Problem?.Code);
        Assert.Contains("older than this computer's release journal", canceled.Message, StringComparison.Ordinal);
        Assert.False(again.Ok);
        Assert.Contains(again.Problem!.Findings, finding => finding.Code == "release.claim"
            && finding.Message.Contains("Put the newest copy of the records back", StringComparison.Ordinal));
        Assert.Single(fixture.Provider.Builds.Dispatches);
        Assert.Equal(attempt, RecordIds(fixture));
    }

    [Fact]
    public void AnOlderCopyOfARefusedResumptionIsNoProofOnceAnotherClaimExists()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);
        fixture.Provider.Builds.NextDispatch = FakeReleaseProvider.DispatchBehavior.RefuseAuthentication;
        fixture.Provider.AtDispatch = () =>
        {
            fixture.Provider.AtDispatch = null;
            signer.BeforeSign = () => throw new UnauthorizedAccessException("Declined the refusal record signature.");
        };
        Assert.False(fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop)).Ok);
        signer.BeforeSign = null;
        HashSet<string> refusedAttempt = RecordIds(fixture);

        // The refusal is settled, and the fresh approval starts the build.
        ReleaseRecovery replaced = Assert.IsType<ReleaseRecovery>(fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop)).Recovery);
        RecordEnvelope fresh = fixture.Service.Session.Load().ById[replaced.StopOperation];
        fixture.Approve(fresh, signer);
        Assert.True(fixture.Service.ReleaseObserve(Resume(fixture.Observe, fresh)).Ok);
        Assert.Single(fixture.Provider.Builds.Dispatches);

        PutBack(fixture, refusedAttempt);
        fixture.PrepareNotes();
        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);
        ReleaseResponse resumed = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));
        ReleaseResponse canceled = fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "It never left." });

        Assert.Equal("claimed", Recovery(observed));
        Assert.All([observed, resumed, canceled], answer => Assert.DoesNotContain("Nothing was dispatched", answer.Message, StringComparison.Ordinal));
        Assert.False(resumed.Ok);
        Assert.False(canceled.Ok);
        Assert.Equal(refusedAttempt, RecordIds(fixture));
        Assert.Single(fixture.Provider.Builds.Dispatches);
    }

    [Fact]
    public void AReaderWithoutTheReleasesRecordsIsNotToldThatTheRecordsAreOld()
    {
        using var fixture = new Fixture();
        ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);
        Assert.True(fixture.Service.ReleaseSubmit(fixture.Submit).Ok);
        foreach (RecordEnvelope operation in fixture.Service.Session.Load().OfType("operation"))
            fixture.Service.Session.Live.SetMeta(ExposureOrigins.SessionWriteKey(operation), "fixture");

        using IDisposable reader = fixture.Service.ForMcpRequest();
        ReleaseResponse check = fixture.Service.ReleaseCheck(fixture.Submit);

        Assert.False(check.Ok);
        Assert.Contains("Some estate records were withheld.", check.Message, StringComparison.Ordinal);
        Assert.Contains(check.Check!.Objections, objection => objection.Code == "release.reconcile");
        Assert.DoesNotContain("older than this computer's release journal", check.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ARefusedReleaseIsSubmittedAgainWithoutASettingItWasOnceGiven()
    {
        using var fixture = new Fixture();
        ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);
        fixture.Provider.Builds.NextDispatch = FakeReleaseProvider.DispatchBehavior.RefuseAuthentication;
        var optional = new Dictionary<string, string> { ["proof-profile"] = "trial" };
        Assert.Equal("known-failure", fixture.Service.ReleaseSubmit(fixture.Submit with { Settings = optional }).Status);

        ReleaseResponse retried = fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The setting is left out." });

        Assert.True(retried.Ok, retried.Message);
        DispatchRequest effect = Assert.Single(fixture.Provider.Builds.Dispatches);
        Assert.False(effect.Settings.ContainsKey("proof-profile"));
    }

    [Theory]
    [InlineData("before the submission")]
    [InlineData("a held stop")]
    [InlineData("a canceled intent")]
    public void AnotherCopyOfTheEstateOnThisComputerStartsNoSecondBuild(string moment)
    {
        using var fixture = new Fixture();
        if (moment != "a held stop") ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);
        if (moment == "a held stop") fixture.Stop();
        if (moment == "a canceled intent")
        {
            // A revised product ends the first intent before its handoff. No claim was entered yet.
            fixture.Service.ReleaseBoundary = stage =>
            {
                if (stage != "before-dispatch") return;
                fixture.Service.ReleaseBoundary = null;
                RunEstate.Ok(fixture.Service.NewRecord(new("product", fixture.Operator, fixture.Product.Body, Supersedes: fixture.Product.Id, Expected: fixture.Product.ComputedHash)));
            };
            Assert.Equal("canceled", fixture.Service.ReleaseSubmit(fixture.Submit).Status);
        }

        // An older clone or a restored folder beside this one. The build starts here first.
        string folder = CopyEstate(fixture);
        RecordEnvelope product = fixture.Service.Session.Load().Latest(fixture.Product);
        ReleaseSubmitRequest submit = fixture.Submit with { Product = product.Id, Expected = product.ComputedHash, Reconciliation = "Nothing was sent." };
        if (moment == "a held stop")
        {
            using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
            RecordEnvelope stop = Assert.Single(fixture.Service.Session.Load().OfType("operation"));
            fixture.Approve(stop, signer);
            Assert.True(fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop)).Ok);
        }
        else Assert.True(fixture.Service.ReleaseSubmit(submit).Ok);
        Assert.Single(fixture.Provider.Builds.Dispatches);

        using EstateService other = EstateService.Open(folder);
        other.Providers = fixture.Service.Providers;
        RecordReference[] before = [.. other.Session.Load().Records.Select(record => record.Reference)];
        ReleaseResponse submitted = other.ReleaseSubmit(submit);
        ReleaseResponse canceled = other.ReleaseObserve(fixture.Observe with { Cancel = "It never left." });

        Assert.False(submitted.Ok);
        Assert.False(canceled.Ok);
        Assert.Single(fixture.Provider.Builds.Dispatches);
        Assert.Equal(before, other.Session.Load().Records.Select(record => record.Reference));
    }

    [Fact]
    public void AnotherCopyOfTheEstateCanSubmitOnceARefusalIsSettledAndThenHoldsTheFirst()
    {
        using var fixture = new Fixture();
        ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);
        string folder = CopyEstate(fixture);
        fixture.Provider.Builds.NextDispatch = FakeReleaseProvider.DispatchBehavior.RefuseAuthentication;
        Assert.Equal("known-failure", fixture.Service.ReleaseSubmit(fixture.Submit).Status);

        using EstateService other = EstateService.Open(folder);
        other.Providers = fixture.Service.Providers;
        ReleaseResponse submitted = other.ReleaseSubmit(fixture.Submit);
        Assert.True(submitted.Ok, submitted.Message);

        // The refusal's own proof stands here. The build that the other copy started ends it.
        ReleaseResponse canceled = fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "It never left." });
        ReleaseResponse again = fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The provider login is ready." });
        Assert.False(canceled.Ok);
        Assert.Equal("release.claim", canceled.Problem?.Code);
        Assert.False(again.Ok);
        Assert.Single(fixture.Provider.Builds.Dispatches);
    }

    private static string CopyEstate(Fixture fixture)
    {
        string folder = Path.Combine(fixture.Run.Scratch, "another-copy");
        foreach (string file in Directory.EnumerateFiles(fixture.Service.Root, "*", SearchOption.AllDirectories))
        {
            string to = Path.Combine(folder, Path.GetRelativePath(fixture.Service.Root, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
        return folder;
    }

    private static HashSet<string> RecordIds(Fixture fixture) =>
        fixture.Service.Session.Load().Records.Select(record => record.Id).ToHashSet(StringComparer.Ordinal);

    private static void PutBack(Fixture fixture, HashSet<string> copy)
    {
        foreach (RecordEnvelope record in fixture.Service.Session.Load().Records.Where(record => !copy.Contains(record.Id)))
            File.Delete(Path.Combine(fixture.Service.Root, record.ExpectedPath));
        fixture.Run.Reopen();
    }

    private sealed class RefusingProvider(IReleaseProvider provider, bool byTheHost, Action refusing) : IReleaseProvider
    {
        public string Provider => provider.Provider;
        public ProviderDescriptor Descriptor => provider.Descriptor;
        public string CanonicalDestination(string destination) => provider.CanonicalDestination(destination);
        public DispatchReceipt Dispatch(DispatchRequest request) => Dispatch(request, static () => { });

        public DispatchReceipt Dispatch(DispatchRequest request, Action handedOff)
        {
            refusing();
            if (byTheHost) handedOff();
            throw new ProviderRefusedException("The host refused the request.") { VerifiedNonDispatch = byTheHost };
        }

        public RunObservation? ObserveRun(string destination, string runId) => provider.ObserveRun(destination, runId);
        public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings) =>
            provider.ObserveRelease(destination, tag, settings);
        public string ManualPublicationCommand(string destination, string tag) => provider.ManualPublicationCommand(destination, tag);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOrdinaryRefusalBeforeHandoffCanLeadToOneApprovedRelease(bool exposureAtHandoff)
    {
        using var fixture = new Fixture();
        ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);
        fixture.Provider.Builds.NextDispatch = FakeReleaseProvider.DispatchBehavior.RefuseAuthentication;
        ReleaseResponse refusal = fixture.Service.ReleaseSubmit(fixture.Submit);
        Assert.Equal("known-failure", refusal.Status);
        Assert.Empty(fixture.Provider.Builds.Dispatches);

        fixture.Provider.Builds.NextDispatch = FakeReleaseProvider.DispatchBehavior.Normal;
        if (exposureAtHandoff)
        {
            fixture.Service.ReleaseBoundary = stage =>
            {
                if (stage == "before-dispatch") fixture.PrepareNotes();
            };
        }
        else
        {
            fixture.PrepareNotes();
        }

        ReleaseResponse held = fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The provider login is ready." });
        fixture.Service.ReleaseBoundary = null;
        Assert.False(held.Ok);
        Assert.Empty(fixture.Provider.Builds.Dispatches);
        ReleaseRecovery recovery = Assert.IsType<ReleaseRecovery>(held.Recovery);
        Assert.Equal("verified-non-dispatch", recovery.Evidence);
        RecordEnvelope stop = fixture.Service.Session.Load().ById[recovery.StopOperation];

        fixture.Run.Reopen();
        fixture.Service.Providers.Register(fixture.Provider);
        fixture.PrepareNotes();
        Assert.False(fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop)).Ok);
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);
        ReleaseResponse resumed = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));
        Assert.True(resumed.Ok, resumed.Message);
        Assert.Equal("dispatched", resumed.Status);
        Assert.False(fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop)).Ok);
        Assert.Single(fixture.Provider.Builds.Dispatches);
        Assert.Equal(stop.Reference, fixture.Service.Session.Load().ById[stop.Id].Reference);
        Assert.Equal(refusal.Operation!.Hash, fixture.Service.Session.Load().ById[refusal.Operation.Id].ComputedHash);
    }
}
