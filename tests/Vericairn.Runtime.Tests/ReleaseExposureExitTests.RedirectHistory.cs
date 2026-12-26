// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed partial class ReleaseExposureExitTests
{
    [Fact]
    public void SuccessfulExactObservationKeepsThePreliminaryRunRedirectInSignedHistory()
    {
        using var fixture = new Fixture();
        ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);
        var provider = new RedirectHistoryProvider(fixture.Provider);
        fixture.Service.Providers.Register(provider);
        ReleaseResponse dispatched = fixture.Service.ReleaseSubmit(fixture.Submit);
        Assert.Equal("dispatched", dispatched.Status);
        fixture.Provider.Complete(Assert.IsType<string>(dispatched.Run));

        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.True(observed.Ok, observed.Message);
        fixture.AssertCandidate(observed);
        Assert.Equal(1, provider.PreliminaryReads);
        Assert.Equal(1, fixture.Provider.RecoveryReads);
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope operation = model.ById[observed.Operation!.Id];
        Assert.True(SignatureChecks.IsAuthentic(model, operation));
        string?[] evidence = operation.Body.GetProperty("evidence").EnumerateArray()
            .Select(item => item.GetProperty("summary").GetString()).ToArray();
        Assert.Contains("Provider followed HTTP 307 from https://api.example.invalid to https://api.example.invalid.", evidence);
        Assert.Contains("Provider followed HTTP 302 from https://api.example.invalid to https://logs.example.invalid.", evidence);
        Assert.Contains("Provider followed HTTP 303 from https://api.example.invalid to https://assets.example.invalid.", evidence);
        Assert.Single(fixture.Provider.Builds.Dispatches);
    }

    private sealed class RedirectHistoryProvider(ProviderStub inner) : IReleaseProvider
    {
        public string Provider => inner.Provider;
        public ProviderDescriptor Descriptor => inner.Descriptor;
        public bool RequiresDraftProof => true;
        public int PreliminaryReads { get; private set; }

        public DispatchReceipt Dispatch(DispatchRequest request) => inner.Dispatch(request);

        public RunObservation? ObserveRun(string destination, string runId)
        {
            PreliminaryReads++;
            RunObservation? run = inner.ObserveRun(destination, runId);
            return run is null ? null : run with
            {
                Redirects = [new("https://api.example.invalid", "https://api.example.invalid", 307)],
            };
        }

        public ReleaseDispatchObservation? ObserveDispatch(DispatchRequest request)
        {
            ReleaseDispatchObservation? proof = inner.ObserveDispatch(request);
            return proof is null ? null : new(
                proof.Run with { Redirects = [new("https://api.example.invalid", "https://logs.example.invalid", 302)] },
                proof.Draft with { Redirects = [new("https://api.example.invalid", "https://assets.example.invalid", 303)] });
        }

        public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings) =>
            inner.ObserveRelease(destination, tag, settings);

        public string ManualPublicationCommand(string destination, string tag) => inner.ManualPublicationCommand(destination, tag);
    }
}
