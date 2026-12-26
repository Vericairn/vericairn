// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;

namespace Vericairn.Runtime.Tests;

public sealed partial class ReleaseExposureExitTests
{
    [Fact]
    public void ARefusedProviderDestinationWritesNoOrdinaryObservation()
    {
        using var fixture = new Fixture();
        ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);
        fixture.Service.ReleaseBoundary = stage =>
        {
            if (stage == "before-dispatch") throw new IOException("The runtime stopped after its intent and before its receipt.");
        };
        Assert.Throws<IOException>(() => fixture.Service.ReleaseSubmit(fixture.Submit));
        fixture.Service.ReleaseBoundary = null;
        var provider = new RefusedDestinationProvider(fixture.Provider);
        fixture.Service.Providers.Register(provider);
        RecordEnvelope original = Assert.Single(fixture.Service.Session.Load().Current("operation"),
            operation => EstateModel.BodyString(operation, "action") == ReleaseFlow.DispatchAction);
        int before = fixture.Service.Session.Load().Records.Count;

        ReleaseResponse refused = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.False(refused.Ok);
        Assert.Contains(RefusedDestinationProvider.Host, refused.Message, StringComparison.Ordinal);
        Assert.Contains(RefusedDestinationProvider.Host, JsonSerializer.Serialize(refused, ProtocolJson.Options), StringComparison.Ordinal);
        Assert.Equal(1, provider.Reads);
        Assert.Empty(fixture.Provider.Builds.Dispatches);
        Assert.Empty(fixture.Service.Session.Load().Current("release"));
        Assert.Equal(before, fixture.Service.Session.Load().Records.Count);
        Assert.Equal("not-started", EstateModel.BodyString(fixture.Service.Session.Load().Latest(original), "status"));
    }

    private sealed class RefusedDestinationProvider(ProviderStub provider) : IReleaseProvider
    {
        public const string Host = "unlisted.example.invalid";
        public string Provider => provider.Provider;
        public ProviderDescriptor Descriptor => provider.Descriptor;
        public int Reads { get; private set; }

        public DispatchReceipt Dispatch(DispatchRequest request) => provider.Dispatch(request);

        public ReleaseDispatchObservation? ObserveDispatch(DispatchRequest request)
        {
            Reads++;
            throw new ProviderRefusedException($"The release refuses the destination {Host}.");
        }

        public RunObservation? ObserveRun(string destination, string runId) => provider.ObserveRun(destination, runId);
        public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings) =>
            provider.ObserveRelease(destination, tag, settings);
        public string ManualPublicationCommand(string destination, string tag) => provider.ManualPublicationCommand(destination, tag);
    }
}
