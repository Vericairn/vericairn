// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Hashing;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;

namespace Vericairn.Runtime.Tests;

public sealed class ProviderReleaseReconciliationTests
{
    private const string Repository = "Example/widget";
    private const string Version = "1.0.0";
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private const string Run = "repos/Example/widget/actions/runs/100";
    private const string Draft = "repos/Example/widget/releases/250";
    private const string Manifest = "repos/Example/widget/releases/assets/500";
    private const string Log = "repos/Example/widget/actions/jobs/700/logs";
    private const string Archive = "vericairn-1.0.0-linux-x64.tar.gz";
    private const string ProofProfileSetting = "proof-profile";
    private const string FirstPartyProfile = "vericairn-release-v1";
    private const string GeneralProfile = "github-release-v1";
    private const string AlternateProfile = "alternate-package-v1";
    private static readonly string ArchiveHash = ContentHash.Sha256("fixture archive"u8);
    private static readonly string ManifestText = ArchiveHash[7..] + "  " + Archive + "\n";
    private static readonly string ManifestHash = ContentHash.Sha256(Encoding.UTF8.GetBytes(ManifestText));

    [Fact]
    public void ExactRunDraftAndUploadedBytesReconcileTheHeldVersion()
    {
        var provider = Provider(Hosted());
        ReleaseDispatchObservation evidence = Assert.IsType<ReleaseDispatchObservation>(provider.ObserveDispatch(Request()));

        Assert.Equal("100", evidence.Run.RunId);
        Assert.Equal(Commit, evidence.Run.HeadSha);
        Assert.Equal("v" + Version, evidence.Draft.Tag);
        Assert.Equal(Commit, evidence.Draft.TargetCommit);
        Assert.True(evidence.Draft.Draft);
        Assert.Equal([Archive], evidence.Draft.ChecksumNames);
        Assert.Equal(ArchiveHash, evidence.Draft.Assets.Single(asset => asset.Name == Archive).Hash);
        Assert.Equal($"https://github.com/{Repository}/releases/tag/untagged-x250", evidence.Draft.Url);
    }

    [Theory]
    [InlineData("23:34:53.518", "23:34:53.523")]
    [InlineData("01:37:40.935", "01:37:40.940")]
    [InlineData("18:24:36.868", "18:24:36.979")]
    [InlineData("20:49:28.993", "20:49:29.081")]
    public void TheStrictProofCountsChecksumsInTheStepsLastSecond(string checksumTime, string followingTime)
    {
        var hosted = Hosted();
        JsonObject jobs = JsonNode.Parse(hosted[Jobs])!.AsObject();
        JsonNode step = jobs["jobs"]![0]!["steps"]![0]!;
        string stepSecond = $"2026-12-14T{checksumTime[..8]}Z";
        step["started_at"] = stepSecond;
        step["completed_at"] = stepSecond;
        hosted[Jobs] = jobs.ToJsonString();
        hosted[Log] = $"2026-12-14T{checksumTime}Z {ManifestText}2026-12-14T{followingTime}Z ##[group]Next step\n";

        ReleaseDispatchObservation evidence = Assert.IsType<ReleaseDispatchObservation>(Provider(hosted).ObserveDispatch(Request()));

        Assert.Equal([Archive], evidence.Draft.ChecksumNames);
    }

    [Fact]
    public void TheStrictProofIgnoresAChecksumInTheNextSecond()
    {
        var hosted = Hosted();
        hosted[Log] += $"2026-12-14T19:31:28.0000000Z {ManifestText}";

        Assert.NotNull(Provider(hosted).ObserveDispatch(Request()));
    }

    [Theory]
    [InlineData("https", "release-assets.githubusercontent.com", true)]
    [InlineData("https", "elsewhere.invalid", false)]
    [InlineData("http", "release-assets.githubusercontent.com", false)]
    public void ReleaseAssetRedirectsFollowOnlyTheSignedHttpsAuthority(string scheme, string host, bool allowed)
    {
        Dictionary<string, string> hosted = Hosted();
        string queryMarker = Guid.NewGuid().ToString("N");
        string location = $"{scheme}://{host}/asset?signature={queryMarker}";
        int writes = 0;
        int downloads = 0;
        var hostedServer = new GitHubReleaseStandIn(request =>
        {
            if (request.Method != HttpMethod.Get) writes++;
            if (request.RequestUri!.IdnHost != GitHubReleaseProvider.ApiHost)
            {
                downloads++;
                Assert.True(request.RequestUri.Query.Contains(queryMarker, StringComparison.Ordinal));
                return GitHubReleaseStandIn.Ok(ManifestText);
            }
            string path = GitHubReleaseStandIn.Path(request);
            return path == Manifest ? GitHubReleaseStandIn.Redirect(location) : Read(hosted, path);
        });
        GitHubReleaseProvider provider = hostedServer.Provider();
        if (allowed)
        {
            ReleaseDispatchObservation proof = Assert.IsType<ReleaseDispatchObservation>(provider.ObserveDispatch(Request()));
            Assert.True(new ProviderRedirect($"https://{GitHubReleaseProvider.ApiHost}", $"https://{host}", 302)
                == Assert.Single(proof.Draft.Redirects), "The redirect evidence did not show just both authorities and the status.");
            Assert.Equal(ArchiveHash, proof.Draft.Assets.Single(asset => asset.Name == Archive).Hash);
            string recorded = JsonSerializer.Serialize(proof);
            Assert.False(recorded.Contains(queryMarker, StringComparison.Ordinal), "Proof contained the redirect credential.");
            Assert.False(hostedServer.IncludesLogin(recorded), "Proof contained the login.");
        }
        else
        {
            ProviderRefusedException refusal = Assert.Throws<ProviderRefusedException>(() => provider.ObserveDispatch(Request()));
            Assert.True(refusal.DestinationDenied);
            Assert.Contains(host, refusal.Message, StringComparison.Ordinal);
            string surfaced = JsonSerializer.Serialize(new { code = "provider", refusal.Message }) + refusal;
            Assert.False(surfaced.Contains(queryMarker, StringComparison.Ordinal), "Refusal contained the redirect credential.");
            Assert.False(hostedServer.IncludesLogin(surfaced), "Refusal contained the login.");
        }

        Assert.Equal(allowed ? 1 : 0, downloads);
        Assert.Equal(0, writes);
    }

    [Fact]
    public void EvidenceLinksCannotExpandTheSignedAuthorityOrRepeatARequest()
    {
        const string foreign = "elsewhere.invalid";
        string queryMarker = Guid.NewGuid().ToString("N");
        Dictionary<string, string> hosted = Hosted();

        void CheckRefusal(string link, string expectedHost)
        {
            int pageFetches = 0;
            var standIn = new GitHubReleaseStandIn(request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                string path = GitHubReleaseStandIn.Path(request);
                if (path != Jobs) return Read(hosted, path);
                pageFetches++;
                HttpResponseMessage response = GitHubReleaseStandIn.Ok(hosted[Jobs]);
                response.Headers.TryAddWithoutValidation("Link", $"<{link}>; rel=\"next\"");
                return response;
            });
            ProviderRefusedException refusal = Assert.Throws<ProviderRefusedException>(() => standIn.Provider().ObserveDispatch(Request()));
            Assert.Contains(expectedHost, refusal.Message, StringComparison.Ordinal);
            Assert.False(refusal.ToString().Contains(queryMarker, StringComparison.Ordinal));
            Assert.Equal(1, pageFetches);
        }

        CheckRefusal($"https://{foreign}/jobs?signature={queryMarker}", foreign);
        CheckRefusal($"https://{GitHubReleaseProvider.AssetHost}/jobs?signature={queryMarker}", GitHubReleaseProvider.AssetHost);
        CheckRefusal("https://" + GitHubReleaseProvider.ApiHost + "/" + Jobs, GitHubReleaseProvider.ApiHost);
    }

    [Theory]
    [InlineData(Log, GitHubReleaseProvider.AssetHost)]
    [InlineData(Manifest, GitHubReleaseProvider.LogHost)]
    public void DownloadsUseOnlyTheSignedHostsForTheirEvidenceRoute(string route, string host)
    {
        Dictionary<string, string> hosted = Hosted();
        int downloads = 0;
        var standIn = new GitHubReleaseStandIn(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            if (request.RequestUri!.IdnHost == host)
            {
                downloads++;
                return Read(hosted, route);
            }
            string path = GitHubReleaseStandIn.Path(request);
            return path == route ? GitHubReleaseStandIn.Redirect($"https://{host}/evidence") : Read(hosted, path);
        });

        ProviderRefusedException refusal = Assert.Throws<ProviderRefusedException>(() => standIn.Provider().ObserveDispatch(Request()));
        Assert.True(refusal.DestinationDenied);
        Assert.Contains(host, refusal.Message, StringComparison.Ordinal);
        Assert.Equal(0, downloads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RedirectedChecksumsRequireAnExactUploadedDigest(bool changedMarker)
    {
        Dictionary<string, string> hosted = Hosted();
        JsonObject draft = JsonNode.Parse(hosted[Draft])!.AsObject();
        draft["assets"]![0]!.AsObject().Remove("digest");
        hosted[Draft] = draft.ToJsonString();
        string bytes = changedMarker ? ManifestText[..65] + "*" + ManifestText[66..] : ManifestText;
        var standIn = new GitHubReleaseStandIn(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            if (request.RequestUri!.IdnHost == GitHubReleaseProvider.AssetHost)
                return GitHubReleaseStandIn.Ok(bytes);
            string path = GitHubReleaseStandIn.Path(request);
            return path == Manifest ? GitHubReleaseStandIn.Redirect($"https://{GitHubReleaseProvider.AssetHost}/checksums") : Read(hosted, path);
        });

        Assert.Null(standIn.Provider().ObserveDispatch(Request()));
    }

    [Fact]
    public void ReleaseRedirectLoopIsRefusedAtTheRepeatedHost()
    {
        Dictionary<string, string> hosted = Hosted();
        int downloads = 0;
        var standIn = new GitHubReleaseStandIn(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            if (request.RequestUri!.IdnHost == GitHubReleaseProvider.AssetHost)
                return ++downloads == 1 ? GitHubReleaseStandIn.Redirect("/same-asset") : GitHubReleaseStandIn.Ok(ManifestText);
            string path = GitHubReleaseStandIn.Path(request);
            return path == Manifest ? GitHubReleaseStandIn.Redirect($"https://{GitHubReleaseProvider.AssetHost}/same-asset")
                : Read(hosted, path);
        });

        ProviderRefusedException refusal = Assert.Throws<ProviderRefusedException>(() => standIn.Provider().ObserveDispatch(Request()));
        Assert.Contains(GitHubReleaseProvider.AssetHost, refusal.Message, StringComparison.Ordinal);
        Assert.Contains("loop", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(1, downloads);
    }

    [Fact]
    public void ReleaseRedirectWithoutRecordedAuthorityIsRefusedForAHistoricalIntent()
    {
        Dictionary<string, string> hosted = Hosted();
        var standIn = new GitHubReleaseStandIn(request =>
        {
            Assert.Equal(GitHubReleaseProvider.ApiHost, request.RequestUri!.IdnHost);
            string path = GitHubReleaseStandIn.Path(request);
            return path == Manifest ? GitHubReleaseStandIn.Redirect($"https://{GitHubReleaseProvider.AssetHost}/asset")
                : Read(hosted, path);
        });
        DispatchRequest request = Request();
        var settings = new Dictionary<string, string>(request.Settings);
        Assert.True(settings.Remove(GitHubReleaseProvider.AuthoritiesSetting));

        ProviderRefusedException refusal = Assert.Throws<ProviderRefusedException>(() => standIn.Provider().ObserveDispatch(request with { Settings = settings }));
        Assert.Contains(GitHubReleaseProvider.AssetHost, refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JobAndAssetRedirectsRetainOnlyAuthoritiesAndStatusInSignedEvidence(bool changedBytes)
    {
        Dictionary<string, string> hosted = Hosted();
        string queryMarker = Guid.NewGuid().ToString("N");
        var standIn = new GitHubReleaseStandIn(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            string path = GitHubReleaseStandIn.Path(request);
            return request.RequestUri!.IdnHost switch
            {
                GitHubReleaseProvider.LogHost => GitHubReleaseStandIn.Ok(hosted[Log]),
                GitHubReleaseProvider.AssetHost => GitHubReleaseStandIn.Ok(changedBytes ? (ManifestText[0] == '0' ? "1" : "0") + ManifestText[1..] : ManifestText),
                _ when path == Log || path == Manifest => GitHubReleaseStandIn.Redirect(
                    $"https://{(path == Log ? GitHubReleaseProvider.LogHost : GitHubReleaseProvider.AssetHost)}/artifact?signature={queryMarker}"),
                _ => Read(hosted, path),
            };
        });
        ReleaseDispatchObservation? proof = standIn.Provider().ObserveDispatch(Request());
        if (changedBytes)
        {
            Assert.Null(proof);
            return;
        }
        ReleaseDispatchObservation found = Assert.IsType<ReleaseDispatchObservation>(proof);
        Assert.Equal(ManifestHash, found.Draft.Assets.Single(asset => asset.Name == "SHA256SUMS").Hash);
        Assert.True(found.Draft.Redirects.SequenceEqual(
        [
            new($"https://{GitHubReleaseProvider.ApiHost}", $"https://{GitHubReleaseProvider.LogHost}", 302),
            new($"https://{GitHubReleaseProvider.ApiHost}", $"https://{GitHubReleaseProvider.AssetHost}", 302),
        ]), "Redirect evidence included values outside its two authorities and status.");
        DispatchRequest request = Request();
        var intent = ReleaseFlow.IntentBody(GitHubReleaseProvider.ProviderId, Repository, request.Settings, Version, "product");
        var body = ReleaseFlow.AfterObservation(JsonSerializer.SerializeToElement(intent), found.Run, found.Draft, Version, ReleaseProfile.None, "SHA256SUMS");
        string signedEvidence = body.ToJsonString();
        Assert.Contains(GitHubReleaseProvider.LogHost, signedEvidence, StringComparison.Ordinal);
        Assert.Contains(GitHubReleaseProvider.AssetHost, signedEvidence, StringComparison.Ordinal);
        Assert.False(signedEvidence.Contains(queryMarker, StringComparison.Ordinal), "Record evidence contained the redirect credential.");
        Assert.False(standIn.IncludesLogin(signedEvidence), "Record evidence contained the login.");
    }

    [Fact]
    public void AnotherProductCanExplicitlyChooseTheFirstPartyPackagingProof()
    {
        GitHubReleaseProvider provider = Provider(Hosted());
        Assert.Single(provider.Descriptor.DeclaredSettings, setting => setting.Name == ProofProfileSetting);
        Assert.NotNull(provider.ObserveDispatch(WithProfile(Request(), FirstPartyProfile)));
    }

    [Fact]
    public void TheDefaultSignedReleaseAuthorityFitsAndPinsAllHostedReads()
    {
        var provider = Provider(Hosted());
        IReadOnlyDictionary<string, string> settings = ReleaseProfile.None.Settings(provider.Descriptor, provider.Provider, null);
        string declared = settings[GitHubReleaseProvider.AuthoritiesSetting];
        Assert.InRange(declared.Length, 1, 500);
        var body = ReleaseFlow.IntentBody(provider.Provider, Repository, settings, Version, "product");
        Assert.Equal(declared, body["target"]![GitHubReleaseProvider.AuthoritiesSetting]!.GetValue<string>());
        Assert.Contains(declared, body["intent"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnsupportedProofProfileRefusesBeforeTheProviderDispatches()
    {
        DispatchRequest request = WithProfile(GitHubReleaseTagTests.Request(), AlternateProfile);
        int writes = 0;
        var provider = new GitHubReleaseStandIn(http =>
        {
            if (http.Method == HttpMethod.Post) writes++;
            return GitHubReleaseStandIn.Missing();
        }).Provider();

        Exception? refused = Record.Exception(() => provider.Dispatch(request));

        Assert.Multiple(
            () => Assert.Equal(0, writes),
            () => Assert.IsType<ProviderRefusedException>(refused),
            () => Assert.Contains(AlternateProfile, refused?.Message ?? "", StringComparison.Ordinal),
            () => Assert.Contains(FirstPartyProfile, refused?.Message ?? "", StringComparison.Ordinal),
            () => Assert.Contains(GeneralProfile, refused?.Message ?? "", StringComparison.Ordinal));
    }

    [Fact]
    public void AnUnsupportedProofProfileIsNamedEvenWithADirectRunReceipt()
    {
        Dictionary<string, string> hosted = Hosted();
        JsonObject jobs = JsonNode.Parse(hosted[Jobs])!.AsObject();
        jobs["jobs"]![0]!["name"] = "alternate / package";
        hosted[Jobs] = jobs.ToJsonString();
        GitHubReleaseProvider provider = Provider(hosted);
        var receipt = new DispatchReceipt("100", $"https://github.com/{Repository}/actions/runs/100", "A direct receipt identified the run.", "2026-12-14T19:31:24Z");
        RunObservation run = Assert.IsType<RunObservation>(provider.ObserveRun(Repository, receipt.RunId!));
        Assert.Equal(("100", "success", Commit), (run.RunId, run.Conclusion, run.HeadSha));
        Assert.True(provider.RequiresDraftProof);

        ProviderRefusedException refused = Assert.Throws<ProviderRefusedException>(() => provider.ObserveDispatch(WithProfile(Request(), AlternateProfile)));

        Assert.Contains(AlternateProfile, refused.Message, StringComparison.Ordinal);
        Assert.Contains(FirstPartyProfile, refused.Message, StringComparison.Ordinal);
        Assert.Contains(GeneralProfile, refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("published")]
    [InlineData("different draft commit")]
    [InlineData("different draft version")]
    [InlineData("different release tag commit")]
    [InlineData("ambiguous notes")]
    [InlineData("different run")]
    [InlineData("different repository")]
    [InlineData("fork")]
    [InlineData("different workflow")]
    [InlineData("different ref")]
    [InlineData("different run commit")]
    [InlineData("different event")]
    [InlineData("rerun")]
    [InlineData("different input")]
    [InlineData("ambiguous artifact")]
    [InlineData("missing job")]
    [InlineData("wrong job commit")]
    [InlineData("checksum outside step")]
    [InlineData("checksum changed after run")]
    [InlineData("unreadable checksums")]
    [InlineData("missing asset digest")]
    [InlineData("upload digest mismatch")]
    public void InconclusiveOrMismatchedEvidenceNeverIdentifiesARun(string difference)
    {
        Dictionary<string, string> hosted = Hosted();
        switch (difference)
        {
            case "published": Replace(Draft, value => value["draft"] = false); break;
            case "different draft commit": Replace(Draft, value => value["target_commitish"] = new string('b', 40)); break;
            case "different draft version": Replace(Draft, value => value["tag_name"] = "v1.0.1"); break;
            case "different release tag commit":
                string wrongCommit = new('b', 40);
                hosted[$"repos/{Repository}/git/ref/tags/v{Version}"] =
                    $$$"""{"ref":"refs/tags/v{{{Version}}}","object":{"type":"commit","sha":"{{{wrongCommit}}}"}}""";
                break;
            case "ambiguous notes": Replace(Draft, value => value["body"] = value["body"]!.GetValue<string>() + "\nEvidence: workflow run 101 built and tested on another runner."); break;
            case "different run": Replace(Run, value => value["id"] = 101); break;
            case "different repository": Replace(Run, value => value["repository"]!["full_name"] = "Example/other"); break;
            case "fork": Replace(Run, value => value["head_repository"]!["full_name"] = "Example/other"); break;
            case "different workflow": Replace(Run, value => value["path"] = ".github/workflows/other.yml@main"); break;
            case "different ref": Replace(Run, value => value["referenced_workflows"]![0]!["ref"] = "refs/tags/main"); break;
            case "different run commit": Replace(Run, value => value["head_sha"] = new string('b', 40)); break;
            case "different event": Replace(Run, value => value["event"] = "push"); break;
            case "rerun": Replace(Run, value => value["run_attempt"] = 2); break;
            case "different input": Replace(ArtifactList, value => value["artifacts"]![0]!["name"] = "vericairn-1.0.1"); break;
            case "ambiguous artifact": Replace(ArtifactList, value => value["total_count"] = 2); break;
            case "missing job": hosted.Remove(Jobs); break;
            case "wrong job commit": Replace(Jobs, value => value["jobs"]![0]!["head_sha"] = new string('b', 40)); break;
            case "checksum outside step": hosted[Log] = "2026-12-14T19:31:23.1234567Z " + ManifestText; break;
            case "checksum changed after run":
                hosted[Manifest] = new string('b', 64) + "  " + Archive + "\n";
                Replace(Draft, value =>
                {
                    value["assets"]![0]!["digest"] = ContentHash.Sha256(Encoding.UTF8.GetBytes(hosted[Manifest]));
                    value["assets"]![1]!["digest"] = "sha256:" + new string('b', 64);
                });
                break;
            case "unreadable checksums": hosted.Remove(Log); break;
            case "missing asset digest": Replace(Draft, value => value["assets"]![1]!["digest"] = null); break;
            case "upload digest mismatch": Replace(Draft, value => value["assets"]![1]!["digest"] = "sha256:" + new string('b', 64)); break;
            default: throw new ArgumentOutOfRangeException(nameof(difference));
        }

        var reads = new List<string>();
        Assert.Null(Provider(hosted, reads).ObserveDispatch(Request()));
        Assert.Equal(Tagged, reads[0]);
        Assert.Equal(Draft, reads[1]);

        void Replace(string key, Action<JsonObject> change)
        {
            JsonObject data = JsonNode.Parse(hosted[key])!.AsObject();
            change(data);
            hosted[key] = data.ToJsonString();
        }
    }

    [Theory]
    [InlineData("added attachment", "extra.txt")]
    [InlineData("missing attachment", Archive)]
    [InlineData("missing checksum", "extra.txt")]
    public void FirstPartyProofNamesTheFileThatDiffers(string difference, string name)
    {
        var hosted = Hosted();
        JsonObject draft = JsonNode.Parse(hosted[Draft])!.AsObject();
        JsonArray assets = draft["assets"]!.AsArray();
        string digest = ContentHash.Sha256("Additional archive"u8);
        switch (difference)
        {
            case "added attachment":
                assets.Add(JsonSerializer.SerializeToNode(new { id = 502, name, state = "uploaded", size = 18, digest }));
                break;
            case "missing attachment":
                assets.RemoveAt(1);
                break;
            case "missing checksum":
                hosted[Log] += $"2026-12-14T19:31:26.1234567Z {digest[7..]}  {name}\n";
                break;
        }
        hosted[Draft] = draft.ToJsonString();
        IReleaseDispatchProof provider = Provider(hosted);

        ReleaseDispatchEvidence evidence = provider.ObserveReconciliationProof(Request(), "100");

        Assert.Null(evidence.Proof);
        Assert.Equal(ReleaseDraftMismatch.Assets, evidence.Mismatch);
        Assert.Contains(name, evidence.Pending, StringComparison.Ordinal);
    }

    [Fact]
    public void FirstPartyProofDoesNotReadAnotherRunNamedInChangedDraftNotes()
    {
        var reads = new List<string>();
        IReleaseDispatchProof provider = Provider(Hosted(), reads);

        ReleaseDispatchEvidence evidence = provider.ObserveReconciliationProof(Request(), "101");

        Assert.Null(evidence.Proof);
        Assert.Contains("recorded release build run", evidence.Pending, StringComparison.Ordinal);
        Assert.DoesNotContain(reads, read => read.Contains("/actions/runs/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("unchanged")]
    [InlineData("custom notes")]
    [InlineData("custom job")]
    [InlineData("no reusable package workflow")]
    public void AProductWorkflowNeedsNoVericairnPackagingEvidence(string difference)
    {
        Dictionary<string, string> hosted = Hosted();
        switch (difference)
        {
            case "unchanged": break;
            case "custom notes": Replace(Draft, value => value["body"] = "Widget adds a new command in this release."); break;
            case "custom job": Replace(Jobs, value => value["jobs"]![0]!["name"] = "Build and upload Widget"); break;
            case "no reusable package workflow": Replace(Run, value => value.AsObject().Remove("referenced_workflows")); break;
            default: throw new ArgumentOutOfRangeException(nameof(difference));
        }

        var reads = new List<string>();
        IReleaseDispatchProof provider = Provider(hosted, reads);
        ReleaseDispatchObservation proof = Assert.IsType<ReleaseDispatchObservation>(provider.ObserveReceiptProof(Request(profile: null), "100")?.Proof);

        Assert.Equal("100", proof.Run.RunId);
        Assert.Equal([Archive], proof.Draft.ChecksumNames);
        Assert.Equal([Run, Tagged, Draft, "repos/Example/widget/git/ref/tags/v" + Version, Manifest], reads);

        void Replace(string route, Action<JsonNode> change)
        {
            JsonNode response = JsonNode.Parse(hosted[route])!;
            change(response);
            hosted[route] = response.ToJsonString();
        }
    }

    [Fact]
    public void VericairnUsesTheStrictProofWhenTheProfileIsOmitted()
    {
        const string destination = "VeRiCaIrN/Vericairn";
        var hosted = Hosted().ToDictionary(entry => entry.Key.Replace(Repository, destination, StringComparison.Ordinal),
            entry => entry.Value.Replace(Repository, destination, StringComparison.Ordinal), StringComparer.Ordinal);
        string draft = Draft.Replace(Repository, destination, StringComparison.Ordinal);
        string manifest = Manifest.Replace(Repository, destination, StringComparison.Ordinal);
        string jobs = Jobs.Replace(Repository, destination, StringComparison.Ordinal);
        var reads = new List<string>();
        DispatchRequest request = Request(destination, profile: null);
        GitHubReleaseProvider provider = Provider(hosted, reads, manifest);

        Assert.NotNull(provider.ObserveDispatch(request));
        Assert.Contains(jobs, reads);

        JsonObject draftWithCustomNotes = JsonNode.Parse(hosted[draft])!.AsObject();
        draftWithCustomNotes["body"] = "The package is ready.";
        hosted[draft] = draftWithCustomNotes.ToJsonString();

        Assert.Null(provider.ObserveDispatch(request));
    }

    [Fact]
    public void VericairnRefusesToDispatchWithTheGeneralProof()
    {
        DispatchRequest request = WithProfile(GitHubReleaseTagTests.Request() with { Destination = "vericairn/vericairn" }, GeneralProfile);
        var provider = new GitHubReleaseStandIn(_ => throw new InvalidOperationException("An unsupported proof must be refused before any provider request.")).Provider();

        ProviderRefusedException refused = Assert.Throws<ProviderRefusedException>(() => provider.Dispatch(request));

        Assert.Contains(FirstPartyProfile, refused.Message, StringComparison.Ordinal);
    }

    private const string Tagged = "repos/Example/widget/releases/tags/v" + Version;
    private const string ArtifactList = Run + "/artifacts?name=vericairn-" + Version;
    private const string Jobs = Run + "/attempts/1/jobs?per_page=100";

    private static Dictionary<string, string> Hosted() => new(StringComparer.Ordinal)
    {
        [Tagged] = $$"""{"id":250,"tag_name":"v{{Version}}"}""",
        [Draft] = $$"""
            {
              "id":250, "draft":true, "tag_name":"v{{Version}}", "target_commitish":"{{Commit}}",
              "html_url":"https://github.com/{{Repository}}/releases/tag/v{{Version}}",
              "body":"Vericairn {{Version}} (unsigned developer build)\n\nCommit: {{Commit}}\nEvidence: workflow run 100 built and tested on ubuntu-latest.",
              "assets":[
                {"id":500,"state":"uploaded","name":"SHA256SUMS","size":{{ManifestText.Length}},"digest":"{{ManifestHash}}"},
                {"id":501,"state":"uploaded","name":"{{Archive}}","size":42,"digest":"{{ArchiveHash}}"}
              ]
            }
            """,
        [Run] = $$"""
            {
              "id":100, "run_attempt":1, "event":"workflow_dispatch", "status":"completed", "conclusion":"success",
              "head_sha":"{{Commit}}", "head_branch":"main", "path":".github/workflows/release.yml@main",
              "repository":{"full_name":"{{Repository}}"}, "head_repository":{"full_name":"{{Repository}}"},
              "html_url":"https://github.com/{{Repository}}/actions/runs/100",
              "referenced_workflows":[{"path":"{{Repository}}/.github/workflows/package.yml@refs/heads/main","sha":"{{Commit}}","ref":"refs/heads/main"}]
            }
            """,
        [ArtifactList] = $$"""{"total_count":1,"artifacts":[{"name":"vericairn-{{Version}}","expired":false}]}""",
        [Jobs] = $$"""
            {"total_count":1,"jobs":[{
              "id":700,"run_id":100,"head_sha":"{{Commit}}","name":"package / package","conclusion":"success",
              "steps":[{"name":"Checksums and notes","conclusion":"success","started_at":"2026-12-14T19:31:25Z","completed_at":"2026-12-14T19:31:27Z"}]
            }]}
            """,
        [Log] = "2026-12-14T19:31:25.1234567Z ##[group]Run set -eu\n2026-12-14T19:31:26.1234567Z " + ManifestText,
        [Manifest] = ManifestText,
    };

    private static GitHubReleaseProvider Provider(Dictionary<string, string> hosted, List<string>? reads = null, string manifest = Manifest)
        => new GitHubReleaseStandIn(http =>
        {
            Assert.Equal(HttpMethod.Get, http.Method);
            string path = GitHubReleaseStandIn.Path(http);
            reads?.Add(path);
            if (path == manifest)
                Assert.Equal("application/octet-stream", Assert.Single(http.Headers.Accept).MediaType);
            return Read(hosted, path);
        }).Provider();

    private static HttpResponseMessage Read(Dictionary<string, string> hosted, string path) =>
        hosted.TryGetValue(path, out string? output) ? GitHubReleaseStandIn.Ok(output) : GitHubReleaseStandIn.Missing();

    private static DispatchRequest Request(string destination = Repository, string? profile = FirstPartyProfile)
    {
        var settings = new Dictionary<string, string>
        {
            ["ref"] = "refs/heads/main",
            [GitHubReleaseProvider.AuthoritiesSetting] = GitHubReleaseProvider.DefaultAuthorities,
        };
        if (profile is not null) settings[ProofProfileSetting] = profile;
        return new(destination, settings, new Dictionary<string, string> { ["version"] = Version }, Commit);
    }

    private static DispatchRequest WithProfile(DispatchRequest request, string profile) =>
        request with { Settings = new Dictionary<string, string>(request.Settings, StringComparer.Ordinal) { [ProofProfileSetting] = profile } };
}
