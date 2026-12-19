// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json.Nodes;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Hashing;
using Vericairn.Runtime.Providers;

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
    }

    [Fact]
    public void GitHubDeclaresTheFirstPartyPackagingProofProfile()
    {
        GitHubReleaseProvider provider = Provider(Hosted());
        ProviderSetting profile = Assert.Single(provider.Descriptor.DeclaredSettings, setting => setting.Name == ProofProfileSetting);
        Assert.Equal(FirstPartyProfile, profile.Default);
        Assert.NotNull(provider.ObserveDispatch(WithProfile(Request(), FirstPartyProfile)));
    }

    [Fact]
    public void AnUnsupportedProofProfileRefusesBeforeTheProviderDispatches()
    {
        DispatchRequest request = WithProfile(GitHubReleaseTagTests.Request(), AlternateProfile);
        int writes = 0;
        var provider = new GitHubReleaseProvider(info =>
        {
            if (info.ArgumentList[0] == "workflow")
            {
                writes++;
                return new(ProcessOutcome.Exited, true, 0, "https://github.com/example/widget/actions/runs/123", "");
            }
            if (info.ArgumentList.Any(argument => argument.Contains("/commits/", StringComparison.Ordinal)))
                return new(ProcessOutcome.Exited, true, 0, request.ExpectedCommit!, "");
            return GitHubReleaseTagTests.ApprovedTagRead(info)!;
        });

        Exception? refused = Record.Exception(() => provider.Dispatch(request));

        Assert.Multiple(
            () => Assert.Equal(0, writes),
            () => Assert.IsType<ProviderRefusedException>(refused),
            () => Assert.Contains(AlternateProfile, refused?.Message ?? "", StringComparison.Ordinal),
            () => Assert.Contains(FirstPartyProfile, refused?.Message ?? "", StringComparison.Ordinal));
    }

    [Fact]
    public void AnUnsupportedProofProfileIsNamedEvenWithADirectRunReceipt()
    {
        Dictionary<string, string> hosted = Hosted();
        JsonObject jobs = JsonNode.Parse(hosted[Jobs])!.AsObject();
        jobs["jobs"]![0]!["name"] = "alternate / package";
        hosted[Jobs] = jobs.ToJsonString();
        hosted["receipt-run"] = $$"""
            {"databaseId":100,"status":"completed","conclusion":"success","headSha":"{{Commit}}",
             "url":"https://github.com/{{Repository}}/actions/runs/100"}
            """;
        GitHubReleaseProvider provider = Provider(hosted);
        var receipt = new DispatchReceipt("100", $"https://github.com/{Repository}/actions/runs/100", "A direct receipt identified the run.", "2026-12-14T19:31:24Z");
        RunObservation run = Assert.IsType<RunObservation>(provider.ObserveRun(Repository, receipt.RunId!));
        Assert.Equal(("100", "success", Commit), (run.RunId, run.Conclusion, run.HeadSha));
        Assert.True(provider.RequiresDraftProof);

        ProviderRefusedException refused = Assert.Throws<ProviderRefusedException>(() => provider.ObserveDispatch(WithProfile(Request(), AlternateProfile)));

        Assert.Contains(AlternateProfile, refused.Message, StringComparison.Ordinal);
        Assert.Contains(FirstPartyProfile, refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("published")]
    [InlineData("different draft commit")]
    [InlineData("different draft version")]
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
        Assert.Equal("databaseId", reads[0]);
        Assert.Equal(Draft, reads[1]);

        void Replace(string key, Action<JsonObject> change)
        {
            JsonObject data = JsonNode.Parse(hosted[key])!.AsObject();
            change(data);
            hosted[key] = data.ToJsonString();
        }
    }

    private const string ArtifactList = Run + "/artifacts?name=vericairn-" + Version;
    private const string Jobs = Run + "/attempts/1/jobs?per_page=100";

    private static Dictionary<string, string> Hosted() => new(StringComparer.Ordinal)
    {
        ["databaseId"] = """{"databaseId":250}""",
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

    private static GitHubReleaseProvider Provider(Dictionary<string, string> hosted, List<string>? reads = null) => new(info =>
    {
        string path;
        if (info.ArgumentList[0] == "release")
        {
            Assert.Equal(["release", "view", "v" + Version, "-R", Repository, "--json", "databaseId"], info.ArgumentList);
            path = "databaseId";
        }
        else if (info.ArgumentList[0] == "run")
        {
            Assert.Equal(["run", "view", "100", "-R", Repository, "--json", "databaseId,status,conclusion,headSha,url"], info.ArgumentList);
            path = "receipt-run";
        }
        else
        {
            Assert.Equal("api", info.ArgumentList[0]);
            path = info.ArgumentList[^1];
            if (path == Manifest)
                Assert.Equal(["api", "-H", "Accept: application/octet-stream", Manifest], info.ArgumentList);
            else
                Assert.Equal(["api", path], info.ArgumentList);
        }

        reads?.Add(path);
        return hosted.TryGetValue(path, out string? output)
            ? new(ProcessOutcome.Exited, true, 0, output, string.Empty)
            : new(ProcessOutcome.Exited, true, 1, string.Empty, "HTTP 404");
    });

    private static DispatchRequest Request() => new(Repository, new Dictionary<string, string> { ["ref"] = "refs/heads/main" },
        new Dictionary<string, string> { ["version"] = Version }, Commit);

    private static DispatchRequest WithProfile(DispatchRequest request, string profile) =>
        request with { Settings = new Dictionary<string, string>(request.Settings, StringComparer.Ordinal) { [ProofProfileSetting] = profile } };
}
