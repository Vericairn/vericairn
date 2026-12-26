// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.TestSupport;

// Scripted source observations isolate policy and dispatch journeys from Git; real clone behavior has separate tests. From 0.9.7
// (FIX-208) a fixture can also script the release's documentation set at the commit and how the clone's history holds the commits it names.
internal sealed class ReleaseGateSource(string commit, Func<string, byte[]?>? files = null, Func<string, IReadOnlyList<SourceFile>?>? trees = null,
    Func<string, IReadOnlyCollection<string>, CommitPublications?>? publications = null, Func<ReleaseSourceObservation>? observe = null) : ISourceAdapter
{
    public ProviderDescriptor Descriptor { get; } = new("fixture-source", ISourceAdapter.Contract, "implemented", ["inspect"], ["Scripted fixture; observes no real repository."]);
    public bool IsRepository(string path) => true;
    public RepositoryObservation Inspect(string path) => throw new InvalidOperationException("Only release inspection is expected.");
    public ReleaseSourceObservation? InspectRelease(string path) => observe?.Invoke() ?? new(true, "main", commit);
    public byte[]? FileAtCommit(string root, string at, string path) => at == commit ? files?.Invoke(path) : null;
    public IReadOnlyList<SourceFile>? ReadTreeAtCommit(string root, string at, IReadOnlyList<string> directories) =>
        at == commit && directories.Count == 1 ? trees?.Invoke(directories[0]) : null;
    public CommitPublications? Publications(string path, IReadOnlyCollection<string> commits) => publications?.Invoke(path, commits);

    internal static void Prepare(EstateService service, string repository, string commit, Func<string, byte[]?>? files = null,
        Func<string, IReadOnlyList<SourceFile>?>? trees = null, Func<string, IReadOnlyCollection<string>, CommitPublications?>? publications = null, bool installReleaseAdmission = true,
        Func<ReleaseSourceObservation>? observe = null)
    {
        var model = service.Session.Load();
        var resource = model.Current("resource").FirstOrDefault(r => EstateModel.BodyString(r, "kind") == "repository" &&
            r.Body.TryGetProperty("location", out JsonElement location) && location.TryGetProperty("github", out JsonElement value) && value.GetString() == repository);
        string id;
        if (resource is null)
        {
            string by = EstateModel.BodyString(model.CurrentEstate!, "operator")!;
            var body = JsonSerializer.SerializeToElement(new { kind = "repository", name = "Fixture release source", role = "Release fixture source.", location = new { github = repository }, visibility = "public" });
            ProviderRegistry providers = service.Providers;
            try
            {
                service.Providers = RegistrationProviders(repository);
                WriteOutcome result = service.NewRecord(new("resource", by, body));
                Assert.True(result.Ok, result.Problem?.Message);
                id = result.Written!.Id;
            }
            finally { service.Providers = providers; }
        }
        else id = resource.Id;
        RepositoryClones.Register(model.Manifest!.Estate, id, service.Root);
        service.Providers.Register(new ReleaseGateSource(commit, files, trees, publications, observe));
        if (installReleaseAdmission) SoftwareEffectReviews.Register(service.Providers);
        else SoftwareEffectReviews.RegisterCheckedCompatibility(service.Providers);
    }

    internal static ProviderRegistry RegistrationProviders(string repository)
    {
        var providers = new ProviderRegistry();
        SoftwareEffectReviews.RegisterCheckedCompatibility(providers);
        SoftwareGuardDestinations.Register(providers);
        providers.Register(new ReleaseSourceHost(repository));
        return providers;
    }

    private sealed class ReleaseSourceHost(string repository) : IPullRequestProvider
    {
        public string Provider => "github-pull-requests";
        public ProviderDescriptor Descriptor { get; } =
            new("fixture-release-source-host", IPullRequestProvider.Contract, "implemented", ["observe-visibility"], [], Locations: ["github"]);

        public RepositoryVisibility ObserveRepositoryVisibility(string destination, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(repository, destination);
            return RepositoryVisibility.Public;
        }

        public string PushRemote(string destination) => throw new NotSupportedException();
        public ChangeReceipt Open(string destination, string branch, string target, string head, string title, string body) => throw new NotSupportedException();
        public PullRequestObservation? Observe(string destination, string numberOrBranch) => throw new NotSupportedException();
        public ChangeReceipt Merge(string destination, string number, string head) => throw new NotSupportedException();
        public TargetObservation ObserveTarget(string destination, string branch, string commit) => throw new NotSupportedException();
    }
}
