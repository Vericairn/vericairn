// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed class OrdinaryReleaseObservationTests
{
    private const string Repository = "Example/widget";
    private const string Version = "1.0.0";
    private const string Ref = "candidate";
    private const string Workflow = "candidate.yml";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOrdinaryMissingReceiptRequiresExactProviderEvidence(bool wrongCommit)
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        var provider = new ReceiptlessProvider(wrongCommit);
        string reviewedCommit = provider.Builds.HeadSha;
        if (wrongCommit) provider.Builds.HeadSha = new string('b', 40);
        estate.Service.Providers.Register(provider);
        ReleaseGateSource.Prepare(estate.Service, Repository, reviewedCommit);
        string by = estate.Estate.OperatorId;
        RecordWritten product = RunEstate.Ok(estate.Service.NewRecord(new("product", by, RunEstate.Json("""
            {"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],
             "surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}],
             "release":{"destination":{"provider":"github-releases","settings":{"repository":"Example/widget"}}}}
            """))));
        var submit = new ReleaseSubmitRequest(product.Id, Version, Repository, by, Ref, Workflow, Commit: reviewedCommit, Expected: product.Hash)
            { ClientBuild = EstateService.Version };

        ReleaseResponse dispatched = estate.Service.ReleaseSubmit(submit);
        Assert.Equal("uncertain", dispatched.Status);
        Assert.Null(dispatched.Run);
        provider.Builds.CompleteRun(Repository, Assert.IsType<string>(provider.Run), true, Version, ["widget.tar.gz"]);
        estate.Reopen();

        ReleaseResponse observed = estate.Service.ReleaseObserve(new(Version, Repository, by, Product: product.Id, Provider: provider.Provider));

        Assert.Null(observed.Candidate);
        Assert.Empty(estate.Service.Session.Load().Current("release"));
        DispatchRequest proof = Assert.Single(provider.ProofRequests);
        Assert.Equal(Repository, proof.Destination);
        Assert.Equal(reviewedCommit, proof.ExpectedCommit);
        Assert.Equal(Ref, proof.Settings["ref"]);
        Assert.Equal(Workflow, proof.Settings["workflow"]);
        Assert.Equal(new KeyValuePair<string, string>("version", Version), Assert.Single(proof.Inputs));
        Assert.Single(provider.Builds.Dispatches);
    }

    private sealed class ReceiptlessProvider(bool wrongCommit) : IReleaseProvider
    {
        public FakeReleaseProvider Builds { get; } = new();
        public string Provider => Builds.Provider;
        public ProviderDescriptor Descriptor => Builds.Descriptor;
        public string? Run { get; private set; }
        public List<DispatchRequest> ProofRequests { get; } = [];

        public DispatchReceipt Dispatch(DispatchRequest request)
        {
            DispatchReceipt receipt = Builds.Dispatch(request);
            Run = receipt.RunId;
            return new(null, null, "The response did not include a run receipt.", receipt.At);
        }

        public ReleaseDispatchObservation? ObserveDispatch(DispatchRequest request)
        {
            ProofRequests.Add(request);
            if (!wrongCommit || Run is not { } runId || ObserveRun(request.Destination, runId) is not { } run
                || ObserveRelease(request.Destination, "v" + Version, request.Settings) is not { } draft) return null;
            return new(run, draft);
        }

        public RunObservation? ObserveRun(string destination, string runId) => Builds.ObserveRun(destination, runId);

        public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings) =>
            Builds.ObserveRelease(destination, tag, settings);

        public string ManualPublicationCommand(string destination, string tag) => Builds.ManualPublicationCommand(destination, tag);
    }
}
