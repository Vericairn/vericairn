// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class ReleaseDomainPackTests
{
    private const string Version = "1.0.0";
    private const string Receiver = "https://books.example.invalid/paperback";
    private const string ManuscriptLabel = "Paperback manuscript";
    private const string StatusGuidance = "Resume this paperback release at its original distributor.";
    private static readonly string EditionRevision = new('b', 40);
    private static readonly byte[] Manuscript = "The lighthouse stood at the end of the road."u8.ToArray();

    [Fact]
    public void CheckedPaperbackRecoveryUsesThePacksEvidenceRenderingAndStatusWithoutGit()
    {
        using var estate = new TestEstate(recordFormat: 3);
        using var service = EstateService.Open(estate.Root);
        var unrelatedSource = new GitReleaseProbe();
        var pack = new PaperbackDistribution(estate.Estate.Reference);
        service.Providers = new();
        service.Providers.Register((ISourceAdapter)unrelatedSource);
        service.Providers.Register((IWorkspaceProvider)unrelatedSource);
        service.Providers.Register((IReleaseProvider)pack);
        Assert.True(service.Providers.RegisterIfAbsent((IEffectReviewProvider)pack));
        string by = estate.OperatorId;
        string device = RunEstate.Ok(service.DeviceCreate(new(by, "Fixture operator", "file"))).Id;
        RunEstate.Ok(service.DeviceAdmit(new(device, by, "Fixture operator admission.")));

        // An estate may also have a legacy repository declaration for the same location. The paperback pack owns this release's
        // source and exact manuscript; the separate Git providers are stand-ins that count any accidental source reads.
        RecordWritten repository = RunEstate.Ok(service.NewRecord(new("resource", by, RunEstate.Json($$"""
            {"kind":"repository","name":"Fixture source","role":"The older source resource at the receiver's address.",
             "location":{"url":"{{Receiver}}"},"visibility":"private"}
            """))));
        RepositoryClones.Register(service.Session.Manifest.Estate, repository.Id, estate.Root);
        string manuscript = ContentHash.Sha256(Manuscript);
        RecordWritten product = RunEstate.Ok(service.NewRecord(new("product", by, RunEstate.Json($$"""
            {"name":"The Lighthouse","slug":"lighthouse","summary":"A paperback.",
             "editions":[{"name":"Paperback","slug":"paperback","summary":"The printed edition."}],
             "surfaces":[{"name":"Book catalog","slug":"book-catalog","summary":"Paperback distribution."}],
             "release":{
               "destination":{
                 "provider":"book-distribution",
                 "settings":{"receiver":"{{Receiver}}","manuscript":"{{manuscript}}"}
               }
             }
            }
            """))));
        var submit = new ReleaseSubmitRequest(product.Id, Version, null, by, Commit: EditionRevision, Expected: product.Hash)
            { ClientBuild = EstateService.Version };
        var observe = new ReleaseObserveRequest(Version, Receiver, by, Product: product.Id, Provider: pack.Provider);

        ReleaseResponse held = service.ReleaseSubmit(submit);
        Assert.False(held.Ok);
        RecordEnvelope stop = service.Session.Read().ById[held.Operation!.Id];
        RecordEnvelope request = Assert.Single(service.Session.Read().Current("operator-request"), row => row.Subject == stop.Reference);
        ExposureStopRow heldRow = Assert.Single(service.Runs().ExposureStops, row => row.Operation.Id == stop.Id);
        Assert.Equal(request.Id, heldRow.Request?.Id);
        Assert.Empty(pack.Dispatches);

        ReleaseResponse opened;
        var standing = service.Standing(device)!;
        using (service.ForLocalSocketRequest())
        using (service.ForDeviceRequest(standing.Identity, standing.PublicKey))
            opened = service.ReleaseObserve(observe with { PreviewRecovery = true });
        Assert.True(opened.Ok, opened.Message);
        JsonElement rendering = opened.Recovery!.Rendering!.Value;
        JsonElement file = Assert.Single(rendering.GetProperty("files").EnumerateArray(),
            material => material.GetProperty("name").ValueEquals(ManuscriptLabel));
        Assert.Equal(manuscript, file.GetProperty("hash").GetString());

        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        service.RenderedCutReview = (selected, _) => selected == signer.Device;
        RunEstate.Ok(service.OperatorRequestDone(request.Id, new(by, Expected: request.ComputedHash)));
        service.RenderedCutReview = null;
        ExposureStopRow listed = Assert.Single(service.Runs().ExposureStops, row => row.Operation.Id == stop.Id);
        int beforeResume = pack.ProvenanceCalls;
        ReleaseResponse resumed = service.ReleaseObserve(observe with { Resume = stop.Id });
        Assert.True(resumed.Ok, resumed.Message);
        Assert.Equal(manuscript, Assert.Single(pack.Dispatches).Settings["manuscript"]);

        Assert.Equal(0, unrelatedSource.ReleaseReads);
        Assert.True(pack.ProvenanceCalls > beforeResume);
        Assert.Contains(ManuscriptLabel, stop.Body.GetProperty("exposure").GetRawText(), StringComparison.Ordinal);
        Assert.Contains(StatusGuidance, listed.NextStep ?? listed.Reason, StringComparison.Ordinal);
    }

    private sealed class PaperbackDistribution(RecordReference charter) : IReleaseProvider, IEffectReviewProvider
    {
        public string Provider => "book-distribution";
        public string Action => ReleaseFlow.DispatchAction;
        public ProviderDescriptor Descriptor { get; } = new("test-paperback", IReleaseProvider.Contract, "implemented",
            ["dispatch", "observe-run", "observe-release"], [],
            [new("receiver", "The paperback distributor.", true), new("manuscript", "Exact manuscript hash.", true)],
            "receiver", ["url"]);
        public int ProvenanceCalls { get; private set; }
        public List<DispatchRequest> Dispatches { get; } = [];

        public EffectReviewExposure? ReleaseExposure(DispatchRequest request)
        {
            ProvenanceCalls++;
            string hash = ContentHash.Sha256(Manuscript);
            bool exact = request.Settings.GetValueOrDefault("manuscript") == hash;
            EffectReviewExposureState state = exact ? EffectReviewExposureState.Present : EffectReviewExposureState.Unknown;
            return new([charter], [new(EffectReviewExposureKind.Holds, ManuscriptLabel, hash, state),
                new(EffectReviewExposureKind.Reads, "Manuscript quotations", hash, state)]);
        }

        public EffectReviewStop? DescribeStop(EstateModel model, RecordEnvelope operation, string by) =>
            new("Paperback edition", StatusGuidance, null);

        public EffectReviewPolicy? Policy(RecordEnvelope operation) => null;

        public EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging, int maximumBytes)
        {
            if (!judging) return EffectReviewMaterial.Empty;
            string hash = operation.Body.GetProperty("target").GetProperty("manuscript").GetString()!;
            return new([charter], [new(ManuscriptLabel, hash, Manuscript)]);
        }

        public DispatchReceipt Dispatch(DispatchRequest request)
        {
            Dispatches.Add(request);
            return new("1000", "https://books.example.invalid/edition-run", "The paperback edition was prepared.",
                RecordParser.FormatTimestamp(DateTimeOffset.UtcNow));
        }

        public RunObservation? ObserveRun(string destination, string runId) => null;
        public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings) => null;
        public string ManualPublicationCommand(string destination, string tag) => "Publish the accepted paperback.";
    }

    private sealed class GitReleaseProbe : ISourceAdapter, IWorkspaceProvider
    {
        ProviderDescriptor ISourceAdapter.Descriptor { get; } = new("test-git-source", ISourceAdapter.Contract, "implemented", [], []);
        ProviderDescriptor IWorkspaceProvider.Descriptor { get; } = new("test-git-workspaces", IWorkspaceProvider.Contract, "implemented", [], []);
        internal int ReleaseReads { get; private set; }

        public bool IsRepository(string path) => false;
        public RepositoryObservation Inspect(string path) => throw new InvalidOperationException("The fixture source is not a Git repository.");

        public ReleaseSourceObservation? InspectRelease(string path)
        {
            ReleaseReads++;
            return new(true, "main", EditionRevision);
        }

        public IReadOnlyList<SourceFile>? ReadTreeAtCommit(string root, string commit, IReadOnlyList<string> directories)
        {
            ReleaseReads++;
            return [];
        }

        public byte[]? FileAtCommit(string root, string commit, string path)
        {
            ReleaseReads++;
            return null;
        }

        public WorkspaceHistory CheckCommitHistory(string clone, string head)
        {
            ReleaseReads++;
            return new(null, [], [], "A manuscript edition has no Git commit history.");
        }

        public PreparedWorkspace Prepare(string clone, string branch, string? baseReference, string directory) =>
            throw new InvalidOperationException("The paperback fixture never prepares a Git workspace.");
    }
}
