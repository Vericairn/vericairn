// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed partial class ReleaseExposureExitTests
{
    [Theory]
    [InlineData("exact")]
    [InlineData("other run")]
    [InlineData("other revision")]
    public void AFailedOrdinaryRunRequiresTheExactReceipt(string reported)
    {
        using var fixture = new Fixture();
        ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);
        var provider = new FailedRunProvider(fixture.Provider, reported);
        fixture.Service.Providers.Register(provider);
        ReleaseResponse dispatched = fixture.Service.ReleaseSubmit(fixture.Submit);
        Assert.Equal("dispatched", dispatched.Status);
        string id = Assert.IsType<string>(dispatched.Run);
        fixture.Provider.Builds.CompleteRun(Repository, id, success: false, version: Version, []);

        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.Null(observed.Candidate);
        Assert.Empty(fixture.Service.Session.Load().Current("release"));
        if (reported == "exact")
        {
            Assert.Equal("known-failure", observed.Status);
            RecordEnvelope failure = fixture.Service.Session.Load().ById[observed.Operation!.Id];
            Assert.Equal(dispatched.Operation!.Id, failure.Supersedes);
            Assert.True(failure.HasSignatures);
            Assert.Equal(id, observed.Run);
            ReleaseResponse repeated = fixture.Service.ReleaseObserve(fixture.Observe);
            Assert.Equal("known-failure", repeated.Status);
            Assert.Contains("Dispatch remains fenced", repeated.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("Retry with", repeated.Message, StringComparison.Ordinal);
            Assert.Equal(failure.Id, fixture.Service.Session.Load().Latest(failure).Id);
            Assert.False(fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The run failed." }).Ok);
        }
        else
        {
            Assert.Equal("held", observed.Status);
            RecordEnvelope unchanged = Assert.Single(fixture.Service.Session.Load().Current("operation"),
                operation => operation.Id == dispatched.Operation!.Id);
            Assert.Equal("dispatched", EstateModel.BodyString(unchanged, "status"));
        }
        Assert.Single(fixture.Provider.Builds.Dispatches);
    }

    private sealed class FailedRunProvider(ProviderStub provider, string reported) : IReleaseProvider
    {
        public string Provider => provider.Provider;
        public ProviderDescriptor Descriptor => provider.Descriptor;
        public bool RequiresDraftProof => true;

        public DispatchReceipt Dispatch(DispatchRequest request) => provider.Dispatch(request);

        public RunObservation? ObserveRun(string destination, string runId)
        {
            RunObservation? run = provider.ObserveRun(destination, runId);
            return run is null ? null : reported switch
            {
                "other run" => run with { RunId = "other" },
                "other revision" => run with { HeadSha = new string('b', 40) },
                _ => run,
            };
        }

        public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings) =>
            provider.ObserveRelease(destination, tag, settings);

        public string ManualPublicationCommand(string destination, string tag) => provider.ManualPublicationCommand(destination, tag);
    }
}
