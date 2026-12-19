// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;

namespace Vericairn.Records.Tests;

/// <summary>A release flow up to the release commit, with detached verification records added by each test.</summary>
public sealed class ReleaseCommitVerificationFixture : IDisposable
{
    public const string CiWorkflow = "12345";
    public const string CiWorkflowHash = "sha256:cfad839b34b1ebcab18fc447a3b2a2f65c74325573d7e7e13cb33e6cb84a0582";
    public const string CiCompletedAt = "2026-10-13T11:59:00Z";
    public const string LocalCommand = "dotnet test";
    private const string Destination = "https://github.com/example/example";
    private readonly string[] localArguments;
    private readonly string releaseCommit;

    public static string Commit { get; } = new('a', 40);

    public ReleaseCommitVerificationFixture(bool declareCi = true, bool legacy = false, bool nameCommit = true,
        string? ciWorkflowHash = CiWorkflowHash, string? releaseCommit = null, string[]? localCommand = null,
        bool declareCiJobs = true, string ciMethod = "github-actions", string requiredJob = "ci-gate")
    {
        this.releaseCommit = releaseCommit ?? Commit;
        localArguments = localCommand ?? ["dotnet", "test"];
        Run = new ReleaseFlowFixture(flow: legacy ? SoftwareFlows.ReleaseFlow : SoftwareFlows.ReleaseFlowWithVerification,
            productBody: records => Product(records, declareCi, ciWorkflowHash, localArguments, declareCiJobs, ciMethod, requiredJob));
        Repository = Run.Estate.Load().Current("resource").Single();

        Run.Accept(Run.First);
        Run.Accept(Run.Second);
        Run.GuidesChecked();
        Run.WorkStep("docs-set", ("manifest", ReleaseFlowFixture.Hash('1'), "application/json"), ("notes", ReleaseFlowFixture.Hash('2'), "text/markdown"));

        var change = nameCommit ? new JsonObject
        {
            ["repository"] = Repository.Id, ["base"] = ReleaseFlowFixture.Commit, ["head"] = this.releaseCommit, ["target"] = "main",
        } : null;
        Result = Run.WorkStep("release-commit", change, ("frozen-index", ReleaseFlowFixture.Hash('3'), "application/json"));
    }

    public ReleaseFlowFixture Run { get; }

    public RecordEnvelope Repository { get; }

    public RecordEnvelope Result { get; }

    public RecordEnvelope VerifyCi(string outcome = "passed", string? commit = null, string workflow = CiWorkflow,
        string destination = Destination, RecordEnvelope? repository = null, DateTimeOffset? expires = null,
        Action<JsonObject>? configure = null) =>
        Verification("github-actions", outcome, commit ?? releaseCommit, workflow, destination, repository ?? Repository, expires, configure);

    public RecordEnvelope VerifyLocal(Action<JsonObject>? configure = null)
    {
        string digest = ContentHash.Sha256(CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(localArguments)));
        return Verification("command", "passed", releaseCommit, digest, Destination, Repository, configure: configure);
    }

    public void Dispose() => Run.Dispose();

    private static JsonObject Product(PolicyFixture records, bool declareCi, string? ciWorkflowHash, string[] localArguments,
        bool declareCiJobs, string ciMethod, string requiredJob)
    {
        RecordEnvelope repository = records.Add("resource", new JsonObject
        {
            ["kind"] = "repository", ["name"] = "Example source", ["role"] = "Source for releases.",
            ["location"] = new JsonObject { ["github"] = ReleaseFlowFixture.Repository }, ["visibility"] = "private",
        });
        var verification = new JsonObject
        {
            ["repository"] = repository.Id,
            ["local"] = new JsonObject { ["command"] = JsonSerializer.SerializeToNode(localArguments) },
        };
        if (declareCi)
        {
            var ci = new JsonObject { ["method"] = ciMethod, ["workflow"] = CiWorkflow };
            if (ciMethod == "github-actions")
            {
                if (ciWorkflowHash is not null)
                {
                    ci["event"] = SoftwareReleaseVerification.GitHubReleaseEvent;
                    ci["workflowHash"] = ciWorkflowHash;
                }
                if (declareCiJobs)
                {
                    ci["requiredJobs"] = new JsonArray(requiredJob);
                }
            }

            verification["ci"] = ci;
        }

        JsonObject product = ReleaseLineFixture.ProductBody();
        product["release"] = new JsonObject { ["verification"] = verification };
        return product;
    }

    private RecordEnvelope Verification(string method, string outcome, string commit, string source, string destination, RecordEnvelope repository,
        DateTimeOffset? expires = null, Action<JsonObject>? configure = null)
    {
        var body = new JsonObject
        {
            ["method"] = method, ["commit"] = commit, ["outcome"] = outcome, ["role"] = "automation", ["summary"] = "Recorded the release check.",
            ["environment"] = new JsonObject { ["checkSource"] = source, ["repository"] = destination },
            ["evidence"] = new JsonArray(), ["limitations"] = new JsonArray(),
        };
        if (method == "command")
        {
            body["command"] = string.Join(' ', localArguments);
            body["commandArguments"] = JsonSerializer.SerializeToNode(localArguments);
            body["exitCode"] = 0;
            body["evidenceClass"] = "observation";
            body["observer"] = "automation";
        }
        else
        {
            body["evidenceClass"] = "report";
            body["observer"] = "provider";
            body["environment"]!["runProvider"] = "github-releases";
            body["environment"]!["runId"] = "42";
            body["environment"]!["runWorkflow"] = source;
            body["environment"]!["runHead"] = commit;
            body["environment"]!["runUrl"] = $"{destination}/actions/runs/42";
            body["environment"]!["runStatus"] = outcome == "unknown" ? "in_progress" : "completed";
            body["environment"]!["runEvent"] = SoftwareReleaseVerification.GitHubReleaseEvent;
            body["environment"]!["runAttempt"] = "1";
            body["environment"]!["runWorkflowHash"] = CiWorkflowHash;
            body["environment"]!["runCompletedAt"] = CiCompletedAt;
            if (outcome != "unknown")
            {
                body["environment"]!["runConclusion"] = outcome == "passed" ? "success" : "failure";
            }

            body["evidence"] = new JsonArray(new JsonObject
            {
                ["summary"] = "Workflow run 42",
                ["location"] = $"{destination}/actions/runs/42",
            });
        }

        if (expires is DateTimeOffset end)
        {
            body["expires"] = RecordParser.FormatTimestamp(end);
        }

        configure?.Invoke(body);
        return Run.Add("verification", body, builder: true, subject: repository.Reference);
    }
}
