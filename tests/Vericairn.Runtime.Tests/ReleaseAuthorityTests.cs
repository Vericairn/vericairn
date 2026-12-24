// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed class ReleaseAuthorityTests
{
    private const string Repository = "Example/widget";
    private const string Version = "1.0.0";

    [Fact]
    public void DelegatedEngineeringCanCheckButCannotSubmitALiveRelease()
    {
        using var fixture = new Fixture();
        ReleaseSubmitRequest delegated = fixture.Submit with { By = fixture.Delegate };
        int records = fixture.Service.Session.Read().Records.Count;

        ReleaseResponse check = fixture.Service.ReleaseCheck(delegated);

        Assert.True(check.Ok, check.Message);
        Assert.Equal(records, fixture.Service.Session.Read().Records.Count);
        Assert.Empty(fixture.Provider.Accesses);

        ReleaseResponse result = fixture.Service.ReleaseSubmit(delegated);

        Assert.Empty(fixture.Provider.Accesses);
        Assert.False(result.Ok);
        Assert.Contains("operator", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(result.Operation);
        Assert.Equal(records, fixture.Service.Session.Read().Records.Count);
    }

    [Fact]
    public void DelegatedEngineeringCannotObserveAnOrdinaryRelease()
    {
        using var fixture = new Fixture();
        ReleaseResponse dispatched = fixture.Service.ReleaseSubmit(fixture.Submit);
        Assert.True(dispatched.Ok, dispatched.Message);
        Assert.Equal("dispatched", dispatched.Status);
        Assert.Equal("dispatch", Assert.Single(fixture.Provider.Accesses));
        fixture.Provider.Accesses.Clear();
        int records = fixture.Service.Session.Read().Records.Count;

        ReleaseResponse result = fixture.Service.ReleaseObserve(new(Version, Repository, fixture.Delegate,
            Product: fixture.Submit.Product, Provider: fixture.Provider.Provider));

        Assert.Empty(fixture.Provider.Accesses);
        Assert.False(result.Ok);
        Assert.Contains("operator", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(result.Candidate);
        Assert.Equal(records, fixture.Service.Session.Read().Records.Count);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly RunEstate run = new(recordFormat: 3, keepOperatorKey: true);

        internal EstateService Service => run.Service;
        internal string Delegate { get; }
        internal BoundaryProvider Provider { get; } = new();
        internal ReleaseSubmitRequest Submit { get; }

        internal Fixture()
        {
            string owner = run.Estate.OperatorId;
            Delegate = RunEstate.Ok(Service.NewRecord(new("principal", owner, RunEstate.Json("""
                {"kind":"human","name":"Test Engineer","roles":["builder"]}
                """)))).Id;
            string device = RunEstate.Ok(Service.DeviceCreate(new(Delegate, "Engineer's device", "file"))).Id;
            RunEstate.Ok(Service.DeviceAdmit(new(device, owner, "The engineer signs with an admitted fixture device.")));
            string basis = RunEstate.Ok(Service.NewRecord(new("decision", owner, RunEstate.Json($$"""
                {"title":"Delegate engineering","stake":"low","statement":"Delegate engineering.","summary":"Standing engineering delegation.",
                 "synthesis":"The operator grants local engineering.","effects":["Delegate local engineering."],"affects":[],"notAuthorized":[],
                 "decidedBy":"{{owner}}","decidedAt":"{{RecordParser.FormatTimestamp(DateTimeOffset.UtcNow.AddMinutes(-1))}}"}
                """)))).Id;
            RunEstate.Ok(Service.NewRecord(new("authority", owner, RunEstate.Json($$"""
                {"grantee":"{{Delegate}}","scope":["local-engineering"],"reserved":["publication"],"conditions":[],"basis":"{{basis}}"}
                """))));
            Service.Providers.Register(Provider);
            ReleaseGateSource.Prepare(Service, Repository, Provider.Head);
            RecordWritten product = RunEstate.Ok(Service.NewRecord(new("product", owner, RunEstate.Json("""
                {"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],
                 "surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}],
                 "release":{"destination":{"provider":"github-releases","settings":{"repository":"Example/widget"}}}}
                """))));
            Submit = new(product.Id, Version, Repository, owner, Commit: Provider.Head, Expected: product.Hash) { ClientBuild = EstateService.Version };
        }

        public void Dispose() => run.Dispose();
    }

    private sealed class BoundaryProvider : IReleaseProvider
    {
        private readonly FakeReleaseProvider provider = new();
        internal List<string> Accesses { get; } = [];
        internal string Head => provider.HeadSha;
        public string Provider => provider.Provider;
        public ProviderDescriptor Descriptor => provider.Descriptor;

        public string? ResolveCommit(string destination, IReadOnlyDictionary<string, string> settings)
        {
            Accesses.Add("resolve");
            return provider.ResolveCommit(destination, settings);
        }

        public DispatchReceipt Dispatch(DispatchRequest request)
        {
            Accesses.Add("dispatch");
            return provider.Dispatch(request);
        }

        public RunObservation? ObserveRun(string destination, string runId)
        {
            Accesses.Add("observe-run");
            return provider.ObserveRun(destination, runId);
        }

        public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings)
        {
            Accesses.Add("observe-release");
            return provider.ObserveRelease(destination, tag, settings);
        }

        public string ManualPublicationCommand(string destination, string tag) => provider.ManualPublicationCommand(destination, tag);
    }
}
