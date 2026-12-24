// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed partial class ReleaseExposureExitTests
{
    [Fact]
    public async Task AnApprovedReleaseFencesSignedChangesThroughHandoffAndAllowsThemWhileWaitingForTheReceipt()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);

        using EstateService otherWriter = EstateService.Open(fixture.Service.Root, null, Path.Combine(fixture.Run.Scratch, "handoff-writer"));
        otherWriter.KeyStores = fixture.Service.KeyStores;
        otherWriter.Session.WriteLock!.Wait = TimeSpan.Zero;
        JsonObject changed = JsonNode.Parse(fixture.Product.Body.GetRawText())!.AsObject();
        changed["summary"] = "The product changed while the approved release was in flight.";
        var supersede = new NewRecordRequest("product", fixture.Operator, JsonSerializer.SerializeToElement(changed),
            Supersedes: fixture.Product.Id, Expected: fixture.Product.ComputedHash);

        var handoff = TestTiming.Signal();
        var receiptWait = TestTiming.Signal();
        using var begin = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        CancellationToken token = TestContext.Current.CancellationToken;
        fixture.Service.Providers.Register(new HandoffProbeProvider(fixture.Provider, () =>
        {
            handoff.SetResult();
            Assert.True(begin.Wait(TestTiming.HangTimeout, token));
        }, () =>
        {
            receiptWait.SetResult();
            Assert.True(finish.Wait(TestTiming.HangTimeout, token));
        }));

        Task<ReleaseResponse> release = Task.Factory.StartNew(() => fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop)),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            Assert.Same(handoff.Task, await Task.WhenAny(handoff.Task, release).WaitAsync(TestTiming.HangTimeout, token));
            Assert.Empty(fixture.Provider.Builds.Dispatches);

            WriteOutcome beforeHandoff = otherWriter.NewRecord(supersede);
            Assert.Null(beforeHandoff.Written);
            Assert.Equal("conflict", beforeHandoff.Problem?.Code);
            Assert.Equal(fixture.Product.Id, otherWriter.Session.Load().Latest(fixture.Product).Id);

            begin.Set();
            Assert.Same(receiptWait.Task, await Task.WhenAny(receiptWait.Task, release).WaitAsync(TestTiming.HangTimeout, token));
            Assert.Single(fixture.Provider.Builds.Dispatches);
            WriteOutcome afterHandoff = await Task.Run(() => fixture.Service.NewRecord(supersede), token).WaitAsync(TestTiming.HangTimeout, token);
            RecordWritten written = RunEstate.Ok(afterHandoff);
            RecordEnvelope revised = fixture.Service.Session.Load().Latest(fixture.Product);
            Assert.Equal(written.Id, revised.Id);
            Assert.True(revised.HasSignatures);
            Assert.False(release.IsCompleted);
        }
        finally
        {
            begin.Set();
            finish.Set();
            await release.WaitAsync(TestTiming.HangTimeout, token);
        }

        ReleaseResponse response = await release;
        Assert.True(response.Ok, response.Message);
        Assert.Single(fixture.Provider.Builds.Dispatches);
    }

    [Fact]
    public void AProviderRefusalBeforeHandoffRequiresFreshApprovalWithoutRepeatingTheOldApproval()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        RecordEnvelope approval = fixture.Approve(stop, signer);
        const string refusal = "Verify the protected release tag under PROC-25.";
        fixture.Service.Providers.Register(new HandoffProbeProvider(fixture.Provider,
            () => throw new ProviderRefusedException(refusal), static () => { }));

        ReleaseResponse refused = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));

        Assert.Empty(fixture.Provider.Builds.Dispatches);
        Assert.NotNull(refused.Recovery);
        Assert.NotEqual(stop.Id, refused.Recovery.StopOperation);
        Assert.Equal("verified-non-dispatch", refused.Recovery.Evidence);
        Assert.Contains(refusal, refused.Problem?.Message ?? refused.Message, StringComparison.Ordinal);
        RecordEnvelope replacement = fixture.Service.Session.Load().ById[refused.Recovery.StopOperation];
        Assert.Equal(approval.Reference, fixture.Service.Session.Load().ById[approval.Id].Reference);

        fixture.Service.Providers.Register(fixture.Provider);
        Assert.False(fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop)).Ok);
        Assert.Empty(fixture.Provider.Builds.Dispatches);
        fixture.Approve(replacement, signer);
        fixture.Run.Estate.WriteFile("docs/replacement-evidence.md", "# Added after approval");
        ReleaseResponse stale = fixture.Service.ReleaseObserve(Resume(fixture.Observe, replacement));
        ReleaseRecovery newest = Assert.IsType<ReleaseRecovery>(stale.Recovery);
        Assert.NotEqual(replacement.Id, newest.StopOperation);
        Assert.Equal("verified-non-dispatch", newest.Evidence);
        Assert.Empty(fixture.Provider.Builds.Dispatches);

        RecordEnvelope refreshed = fixture.Service.Session.Load().ById[newest.StopOperation];
        fixture.Approve(refreshed, signer);
        ReleaseResponse resumed = fixture.Service.ReleaseObserve(Resume(fixture.Observe, refreshed));
        Assert.True(resumed.Ok, resumed.Message + " " + string.Join(" ", resumed.Problem?.Findings.Select(f => f.Code + " " + f.Message) ?? []));
        Assert.Equal("dispatched", resumed.Status);
        Assert.Single(fixture.Provider.Builds.Dispatches);
    }

    private sealed class HandoffProbeProvider(IReleaseProvider provider, Action beforeDispatch, Action waitingForReceipt) : IReleaseProvider
    {
        public string Provider => provider.Provider;
        public ProviderDescriptor Descriptor => provider.Descriptor;
        public string CanonicalDestination(string destination) => provider.CanonicalDestination(destination);

        public DispatchReceipt Dispatch(DispatchRequest request) => Dispatch(request, static () => { });

        public DispatchReceipt Dispatch(DispatchRequest request, Action handedOff)
        {
            beforeDispatch();
            DispatchReceipt receipt = provider.Dispatch(request);
            handedOff();
            waitingForReceipt();
            return receipt;
        }

        public RunObservation? ObserveRun(string destination, string runId) => provider.ObserveRun(destination, runId);
        public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings) =>
            provider.ObserveRelease(destination, tag, settings);
        public string ManualPublicationCommand(string destination, string tag) => provider.ManualPublicationCommand(destination, tag);
    }
}
