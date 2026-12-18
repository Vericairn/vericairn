// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Tests;

public sealed class GitHubVerificationCheckoutTests
{
    private const string MergeCheckout = "abcdef0123456789abcdef0123456789abcdef01";
    private const string PrimaryPath = ".github/workflows/ci.yml";
    private const string ReusablePath = ".github/workflows/jobs.yml";
    private const string Workflow = """
        name: release-check
        on: workflow_dispatch
        jobs:
          test:
            uses: ./.github/workflows/jobs.yml
        """;
    private const string ReusableWorkflow = """
        name: check-jobs
        on: workflow_call
        jobs:
          check:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1
              - run: dotnet test
        """;

    public static class ObservedCheckout
    {
        public static (GitHubReleaseProvider Provider, string WorkflowHash) Create(bool dispatch) =>
            (Provider(dispatch ? "workflow_dispatch" : "pull_request", dispatch ? RunHead : MergeCheckout, []), ContractHash);
    }

    private static string RunHead => ReleaseCommitVerificationFixture.Commit;

    internal static string ContractHash => ContentHash.Sha256(Encoding.UTF8.GetBytes($$"""
        {"{{PrimaryPath}}":"{{Hash(Workflow)}}","{{ReusablePath}}":"{{Hash(ReusableWorkflow)}}"}
        """));

    [Theory]
    [InlineData("pull_request", false)]
    [InlineData("workflow_dispatch", true)]
    public void OnlyAContractDispatchReportsAnExactCheckout(string eventName, bool exactCheckout)
    {
        string checkout = exactCheckout ? RunHead : MergeCheckout;
        var requests = new List<string>();
        GitHubReleaseProvider provider = Provider(eventName, checkout, requests);

        JsonObject verification = Verification(provider);
        JsonNode environment = verification["environment"]!;

        Assert.Equal("passed", verification["outcome"]!.GetValue<string>());
        Assert.Equal(RunHead, environment["runHead"]!.GetValue<string>());
        Assert.Equal(eventName, environment["runEvent"]?.GetValue<string>());
        Assert.Equal("1", environment["runAttempt"]?.GetValue<string>());
        Assert.Equal(exactCheckout ? ContractHash : null, environment["runWorkflowHash"]?.GetValue<string>());
        Assert.Equal(exactCheckout ? 2 : 0, requests.Count(endpoint => endpoint.Contains("/contents/", StringComparison.Ordinal)));
        Assert.DoesNotContain(requests, endpoint => endpoint.Contains("/logs", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("another head repository")]
    [InlineData("another head commit")]
    [InlineData("another reusable commit")]
    [InlineData("unknown workflow file")]
    [InlineData("unsafe workflow path")]
    public void AnInconsistentDispatchDoesNotReportAnExactCheckoutContract(string inconsistency)
    {
        var requests = new List<string>();
        GitHubReleaseProvider provider = Provider("workflow_dispatch", RunHead, requests, run =>
        {
            switch (inconsistency)
            {
                case "another head repository":
                    run["head_repository"]!["id"] = 11;
                    break;
                case "another head commit":
                    run["head_commit"]!["id"] = MergeCheckout;
                    break;
                case "another reusable commit":
                    run["referenced_workflows"]![0]!["sha"] = MergeCheckout;
                    break;
                case "unknown workflow file":
                    run["path"] = ".github/workflows/unavailable.yml@main";
                    break;
                case "unsafe workflow path":
                    run["path"] = ".github/workflows/../untrusted.yml@main";
                    break;
            }
        });

        JsonObject verification = Verification(provider);

        Assert.Equal("passed", verification["outcome"]!.GetValue<string>());
        Assert.Equal("workflow_dispatch", verification["environment"]!["runEvent"]?.GetValue<string>());
        Assert.Null(verification["environment"]!["runWorkflowHash"]);
        Assert.DoesNotContain(requests, endpoint => endpoint.Contains("../", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("pull_request", false, false, false)]
    [InlineData("workflow_dispatch", true, false, false)]
    [InlineData("workflow_dispatch", false, true, false)]
    [InlineData("workflow_dispatch", false, false, true)]
    public void ReleaseCommitRequiresTheApprovedCheckoutContract(string eventName, bool expectedDone, bool changedWorkflow, bool absentReference)
    {
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: ContractHash);
        using var runtime = new ReleaseVerificationRuntime(flow);
        var requests = new List<string>();
        GitHubReleaseProvider provider = Provider(eventName, eventName == "pull_request" ? MergeCheckout : RunHead, requests,
            run =>
            {
                if (absentReference)
                {
                    run.Remove("referenced_workflows");
                }
            },
            changedWorkflow ? ReusableWorkflow.Replace("dotnet test", "dotnet build", StringComparison.Ordinal) : ReusableWorkflow);

        RecordEnvelope verification = Observe(flow, runtime.Receipts, provider);

        flow.Run.AssertValid();
        Assert.Equal(expectedDone, runtime.Step().GetProperty("state").GetString() == "done");
        if (expectedDone) Assert.NotNull(runtime.Receipts.Matches(verification));
    }

    internal static RecordEnvelope ObserveDispatch(ReleaseCommitVerificationFixture flow, ObservationReceipts receipts,
        DateTimeOffset? expires = null) => Observe(flow, receipts, Provider("workflow_dispatch", RunHead, []), expires);

    private static RecordEnvelope Observe(ReleaseCommitVerificationFixture flow, ObservationReceipts receipts,
        GitHubReleaseProvider provider, DateTimeOffset? expires = null)
    {
        JsonObject report = Verification(provider);
        report["evidenceClass"] = "report";
        report["observer"] = "provider";
        report["environment"]!["runProvider"] = provider.Provider;
        if (expires is DateTimeOffset end) report["expires"] = RecordParser.FormatTimestamp(end);

        DateTimeOffset observedAt = flow.Run.Estate.Clock;
        RecordEnvelope verification = flow.Run.Add("verification", report, builder: true, subject: flow.Repository.Reference);
        if (report["environment"]!["runWorkflowHash"] is not null)
        {
            receipts.Remember(verification.Reference, flow.Repository.Reference, observedAt, verification.Body);
        }

        return verification;
    }

    private static JsonObject Verification(GitHubReleaseProvider provider) =>
        Checks.VerificationOfRun(provider.ObserveVerificationRun(ReleaseFlowFixture.Repository, "42")!, ReleaseCommitVerificationFixture.CiWorkflow);

    private static GitHubReleaseProvider Provider(string eventName, string checkout, List<string> requests,
        Action<JsonObject>? configure = null, string reusable = ReusableWorkflow) => new(info =>
    {
        if (info.ArgumentList[0] == "run")
        {
            return Success($$"""
                {"databaseId":42,"attempt":1,"status":"completed","conclusion":"success","event":"{{eventName}}","headSha":"{{RunHead}}",
                 "url":"https://github.com/Example/example/actions/runs/42","workflowDatabaseId":{{ReleaseCommitVerificationFixture.CiWorkflow}}}
                """);
        }

        Assert.Equal("api", info.ArgumentList[0]);
        Assert.Equal("--hostname", info.ArgumentList[1]);
        Assert.Equal("github.com", info.ArgumentList[2]);
        string endpoint = info.ArgumentList[3];
        requests.Add(endpoint);
        switch (endpoint)
        {
            case "repos/example/example/actions/runs/42":
                JsonObject run = JsonNode.Parse($$"""
                    {"id":42,"run_attempt":1,"status":"completed","conclusion":"success","event":"{{eventName}}","head_sha":"{{RunHead}}",
                     "head_commit":{"id":"{{RunHead}}"},"html_url":"https://github.com/Example/example/actions/runs/42",
                     "workflow_id":{{ReleaseCommitVerificationFixture.CiWorkflow}},
                     "path":"{{PrimaryPath}}@main","repository":{"id":10,"full_name":"Example/example"},
                     "head_repository":{"id":10,"full_name":"Example/example"},"referenced_workflows":[
                        {"path":"Example/example/{{ReusablePath}}@main","sha":"{{RunHead}}"}
                     ]}
                    """)!.AsObject();
                configure?.Invoke(run);
                return Success(run.ToJsonString());
            case "repos/example/example/actions/jobs/43/steps/2/logs":
                return Success($$"""
                    2026-12-18T00:00:01.0000000Z Syncing repository: Example/example
                    2026-12-18T00:00:08.0000000Z [command]/usr/bin/git log -1 --format=%H
                    2026-12-18T00:00:08.0000000Z {{checkout}}
                    """);
            default:
                if (endpoint == $"repos/example/example/contents/{PrimaryPath}?ref={RunHead}")
                {
                    return Success(Contents(PrimaryPath, Workflow));
                }
                if (endpoint == $"repos/example/example/contents/{ReusablePath}?ref={RunHead}")
                {
                    return Success(Contents(ReusablePath, reusable));
                }
                return new ProcessResult(ProcessOutcome.Exited, true, 1, string.Empty, "HTTP 404");
        }
    });

    private static ProcessResult Success(string text) => new(ProcessOutcome.Exited, true, 0, text, string.Empty);

    private static string Contents(string path, string body) => $$"""
        {"type":"file","path":"{{path}}","encoding":"base64","content":"{{Convert.ToBase64String(Encoding.UTF8.GetBytes(body))}}"}
        """;

    private static string Hash(string text) => ContentHash.Sha256(Encoding.UTF8.GetBytes(text));
}
