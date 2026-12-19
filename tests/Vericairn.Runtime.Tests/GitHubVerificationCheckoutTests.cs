// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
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
    private const string CheckoutTree = "0123456789abcdef0123456789abcdef01234567";
    private const string PrimaryPath = ".github/workflows/ci.yml";
    private const string ReusablePath = ".github/workflows/package.yml";
    private const string GateCheckoutPlan = "          sparse-checkout: .github/test-shards.json";
    private static readonly string Workflow = ReadWorkflow(PrimaryPath);
    private static readonly string ReusableWorkflow = ReadWorkflow(ReusablePath);

    public static class ObservedCheckout
    {
        public static (GitHubReleaseProvider Provider, string WorkflowHash) Create(bool dispatch, bool available = true,
            Action<JsonObject>? configureLiveRun = null, bool silent = false) =>
            (Provider(dispatch ? "workflow_dispatch" : "pull_request", [], available: available, configureLiveRun: configureLiveRun, silent: silent), ContractHash);
    }

    private static string RunHead => ReleaseCommitVerificationFixture.Commit;

    internal static string ContractHash => WorkflowManifestHash(Workflow);

    private static string WorkflowManifestHash(string workflow) => ContentHash.Sha256(Encoding.UTF8.GetBytes($$"""
        {"{{PrimaryPath}}":"{{Hash(workflow)}}","{{ReusablePath}}":"{{Hash(ReusableWorkflow)}}","checkoutTree":"{{CheckoutTree}}"}
        """));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PinningAWorkflowThatChecksOutAnotherRefDoesNotQualify(bool anotherCheckout)
    {
        Assert.Contains(GateCheckoutPlan, Workflow, StringComparison.Ordinal);
        string workflow = anotherCheckout
            ? Workflow.Replace(GateCheckoutPlan, "          ref: refs/heads/alternate\n" + GateCheckoutPlan, StringComparison.Ordinal)
            : Workflow;
        // The provider reports the same successful dispatch and ci-gate job, including head_sha.
        // Even a declaration pinning the changed bytes must leave this release open.
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: WorkflowManifestHash(workflow));
        GitHubReleaseProvider provider = Provider("workflow_dispatch", [], workflow: workflow);
        using var runtime = new ReleaseVerificationRuntime(flow, provider);
        RecordEnvelope verification = Observe(flow, runtime.Receipts, provider);

        Assert.NotNull(runtime.Receipts.Matches(verification));
        var next = runtime.Next();
        var step = ReleaseVerificationRuntime.Step(next);
        Assert.Equal(!anotherCheckout, step.GetProperty("state").GetString() == "done");
        if (anotherCheckout)
            ReleaseCommitGoalNextTests.AssertUnconfirmed(next, verification, "checkout");
    }

    [Theory]
    [InlineData("pull_request", false)]
    [InlineData("workflow_dispatch", true)]
    public void OnlyAContractDispatchReportsAnExactCheckout(string eventName, bool exactCheckout)
    {
        var requests = new List<string>();
        GitHubReleaseProvider provider = Provider(eventName, requests);

        JsonObject verification = Verification(provider);
        JsonNode environment = verification["environment"]!;

        Assert.Equal("passed", verification["outcome"]!.GetValue<string>());
        Assert.Equal(RunHead, environment["runHead"]!.GetValue<string>());
        Assert.Equal(eventName, environment["runEvent"]?.GetValue<string>());
        Assert.Equal("1", environment["runAttempt"]?.GetValue<string>());
        Assert.Equal(exactCheckout ? ContractHash : null, environment["runWorkflowHash"]?.GetValue<string>());
        Assert.Equal(exactCheckout ? ReleaseCommitVerificationFixture.CiCompletedAt : null, environment["runCompletedAt"]?.GetValue<string>());
        Assert.Equal(exactCheckout ? 2 : 0, requests.Count(endpoint => endpoint.Contains("/contents/", StringComparison.Ordinal)));
        Assert.DoesNotContain(requests, endpoint => endpoint.Contains("/logs", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("another head repository")]
    [InlineData("another head commit")]
    [InlineData("another reusable commit")]
    [InlineData("unknown workflow file")]
    [InlineData("unsafe workflow path")]
    [InlineData("missing provider completion time")]
    public void AnInconsistentDispatchDoesNotReportAnExactCheckoutContract(string inconsistency)
    {
        var requests = new List<string>();
        GitHubReleaseProvider provider = Provider("workflow_dispatch", requests, run =>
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
                case "missing provider completion time":
                    run.Remove("updated_at");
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
    [InlineData("pull_request", false, false, false, false)]
    [InlineData("workflow_dispatch", true, false, false, false)]
    [InlineData("workflow_dispatch", false, true, false, false)]
    [InlineData("workflow_dispatch", false, false, true, false)]
    [InlineData("workflow_dispatch", false, false, false, true)]
    public void ReleaseCommitRequiresTheApprovedCheckoutContract(string eventName, bool expectedDone, bool changedWorkflow, bool absentReference, bool changedScript)
    {
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: ContractHash);
        var requests = new List<string>();
        GitHubReleaseProvider provider = Provider(eventName, requests,
            run =>
            {
                if (absentReference)
                {
                    run.Remove("referenced_workflows");
                }
            },
            liveReusable: changedWorkflow ? ReusableWorkflow + "\n# Workflow bytes differ from the declaration.\n" : null,
            // The stand-in provider reports a different tree when a checkout-resident test script changes.
            liveTree: changedScript ? new string('4', 40) : CheckoutTree);
        using var runtime = new ReleaseVerificationRuntime(flow, provider);

        RecordEnvelope verification = Observe(flow, runtime.Receipts, provider);

        flow.Run.AssertValid();
        var next = runtime.Next();
        Assert.Equal(expectedDone, ReleaseVerificationRuntime.Step(next).GetProperty("state").GetString() == "done");
        if (expectedDone) Assert.NotNull(runtime.Receipts.Matches(verification));
        if (changedWorkflow)
        {
            Assert.NotNull(runtime.Receipts.Matches(verification));
            ReleaseCommitGoalNextTests.AssertUnconfirmed(next, verification, "checkout");
        }
        if (changedScript)
        {
            Assert.NotNull(runtime.Receipts.Matches(verification));
            Assert.Equal(2, requests.Count(endpoint => endpoint == $"repos/example/example/git/commits/{RunHead}"));
        }
    }

    [Theory]
    [InlineData("no required job")]
    [InlineData("skipped required job")]
    [InlineData("failed required job")]
    [InlineData("another job head")]
    [InlineData("another job attempt")]
    [InlineData("another run attempt")]
    [InlineData("later completion")]
    public void AReportedPassingRunRequiresItsSuccessfulJobsFromTheExactAttempt(string disagreement)
    {
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: ContractHash);
        var requests = new List<string>();
        GitHubReleaseProvider provider = Provider("workflow_dispatch", requests,
            configureLiveRun: run =>
            {
                if (disagreement == "another run attempt")
                    run["run_attempt"] = 2;
                if (disagreement == "later completion")
                    run["updated_at"] = RecordParser.FormatTimestamp(flow.Run.Estate.Clock.AddDays(1));
            },
            configureJob: job =>
            {
                if (disagreement == "no required job")
                    job["name"] = "other";
                if (disagreement == "skipped required job")
                    job["conclusion"] = "skipped";
                if (disagreement == "failed required job")
                    job["conclusion"] = "failure";
                if (disagreement == "another job head")
                    job["head_sha"] = MergeCheckout;
                if (disagreement == "another job attempt")
                    job["run_attempt"] = 2;
            });
        using var runtime = new ReleaseVerificationRuntime(flow, provider);
        RecordEnvelope verification = Observe(flow, runtime.Receipts, provider);

        Assert.NotNull(runtime.Receipts.Matches(verification));
        string reason = disagreement switch
        {
            "another run attempt" => "run attempt",
            "later completion" => "recorded time",
            _ => "required jobs",
        };
        ReleaseCommitGoalNextTests.AssertUnconfirmed(runtime.Next(), verification, reason);
        Assert.Contains("repos/example/example/actions/runs/42/attempts/1", requests);
    }

    internal static RecordEnvelope ObserveDispatch(ReleaseCommitVerificationFixture flow, ObservationReceipts receipts,
        DateTimeOffset? expires = null) => Observe(flow, receipts, Provider("workflow_dispatch", []), expires);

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

    private static GitHubReleaseProvider Provider(string eventName, List<string> requests, Action<JsonObject>? configure = null,
        string liveTree = CheckoutTree, bool available = true, Action<JsonObject>? configureLiveRun = null,
        Action<JsonObject>? configureJob = null, string? workflow = null, string? liveReusable = null, bool silent = false)
    {
        var client = new HttpClient(new VerificationHandler(endpoint => available
            ? Reply(endpoint, live: true) : new ProcessResult(ProcessOutcome.Exited, true, 1, string.Empty, "HTTP 404"), silent));
        return new(info =>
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
            return Reply(info.ArgumentList[3], live: false);
        }, client);

        ProcessResult Reply(string endpoint, bool live)
        {
            requests.Add(endpoint);
            switch (endpoint)
            {
                case "repos/example/example/actions/runs/42" when !live:
                case "repos/example/example/actions/runs/42/attempts/1" when live:
                    string checkout = eventName == "pull_request" ? MergeCheckout : RunHead;
                    JsonObject run = JsonNode.Parse($$"""
                        {"id":42,"run_attempt":1,"status":"completed","conclusion":"success","event":"{{eventName}}","head_sha":"{{RunHead}}",
                         "head_commit":{"id":"{{checkout}}"},"html_url":"https://github.com/Example/example/actions/runs/42",
                         "workflow_id":{{ReleaseCommitVerificationFixture.CiWorkflow}},"updated_at":"{{ReleaseCommitVerificationFixture.CiCompletedAt}}",
                         "path":"{{PrimaryPath}}@main","repository":{"id":10,"full_name":"Example/example"},
                         "head_repository":{"id":10,"full_name":"Example/example"},"referenced_workflows":[
                            {"path":"Example/example/{{ReusablePath}}@main","sha":"{{RunHead}}"}
                         ]}
                        """)!.AsObject();
                    configure?.Invoke(run);
                    if (live)
                        configureLiveRun?.Invoke(run);
                    return Success(run.ToJsonString());
                case "repos/example/example/actions/runs/42/attempts/1/jobs?per_page=100&page=1" when live:
                    JsonObject job = JsonNode.Parse($$"""
                        {"id":43,"name":"ci-gate","run_id":42,"run_attempt":1,"head_sha":"{{RunHead}}",
                         "status":"completed","conclusion":"success","completed_at":"{{ReleaseCommitVerificationFixture.CiCompletedAt}}"}
                        """)!.AsObject();
                    configureJob?.Invoke(job);
                    return Success(new JsonObject { ["total_count"] = 1, ["jobs"] = new JsonArray(job) }.ToJsonString());
                default:
                    if (endpoint == $"repos/example/example/git/commits/{RunHead}")
                    {
                        string tree = live ? liveTree : CheckoutTree;
                        return Success($$"""{"sha":"{{RunHead}}","tree":{"sha":"{{tree}}"} }""");
                    }
                    if (endpoint == $"repos/example/example/contents/{PrimaryPath}?ref={RunHead}")
                    {
                        return Success(Contents(PrimaryPath, workflow ?? Workflow));
                    }
                    if (endpoint == $"repos/example/example/contents/{ReusablePath}?ref={RunHead}")
                    {
                        return Success(Contents(ReusablePath, live && liveReusable is not null ? liveReusable : ReusableWorkflow));
                    }
                    return new ProcessResult(ProcessOutcome.Exited, true, 1, string.Empty, "HTTP 404");
            }
        }
    }

    private sealed class VerificationHandler(Func<string, ProcessResult> reply, bool silent) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https", request.RequestUri!.Scheme);
            Assert.Equal("api.github.com", request.RequestUri.Host);
            Assert.Null(request.Headers.Authorization);
            if (silent) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            ProcessResult result = reply(request.RequestUri.PathAndQuery[1..]);
            return result.ExitCode == 0
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(result.StandardOutput) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private static ProcessResult Success(string text) => new(ProcessOutcome.Exited, true, 0, text, string.Empty);

    private static string Contents(string path, string body) => $$"""
        {"type":"file","path":"{{path}}","encoding":"base64","content":"{{Convert.ToBase64String(Encoding.UTF8.GetBytes(body))}}"}
        """;

    private static string ReadWorkflow(string path)
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "Vericairn.slnx")))
            root = Path.GetDirectoryName(root);

        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root, path));
    }

    private static string Hash(string text) => ContentHash.Sha256(Encoding.UTF8.GetBytes(text));
}
