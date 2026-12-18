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
    public const string LocalCommand = "dotnet test";
    private const string Destination = "https://github.com/example/example";
    private static readonly string[] LocalArguments = ["dotnet", "test"];

    public static string Commit { get; } = new('a', 40);

    public ReleaseCommitVerificationFixture(bool declareCi = true, bool legacy = false, bool nameCommit = true)
    {
        Run = new ReleaseFlowFixture(flow: legacy ? SoftwareFlows.ReleaseFlow : SoftwareFlows.ReleaseFlowWithVerification,
            productBody: records => Product(records, declareCi));
        Repository = Run.Estate.Load().Current("resource").Single();

        Run.Accept(Run.First);
        Run.Accept(Run.Second);
        Run.GuidesChecked();
        Run.WorkStep("docs-set", ("manifest", ReleaseFlowFixture.Hash('1'), "application/json"), ("notes", ReleaseFlowFixture.Hash('2'), "text/markdown"));

        var change = nameCommit ? new JsonObject
        {
            ["repository"] = Repository.Id, ["base"] = ReleaseFlowFixture.Commit, ["head"] = Commit, ["target"] = "main",
        } : null;
        Result = Run.WorkStep("release-commit", change, ("frozen-index", ReleaseFlowFixture.Hash('3'), "application/json"));
    }

    public ReleaseFlowFixture Run { get; }

    public RecordEnvelope Repository { get; }

    public RecordEnvelope Result { get; }

    public RecordEnvelope VerifyCi(string outcome = "passed", string? commit = null, string workflow = CiWorkflow,
        string destination = Destination, RecordEnvelope? repository = null) =>
        Verification("github-actions", outcome, commit ?? Commit, workflow, destination, repository ?? Repository);

    public RecordEnvelope VerifyLocal()
    {
        string digest = ContentHash.Sha256(CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(LocalArguments)));
        return Verification("command", "passed", Commit, digest, Destination, Repository);
    }

    public void Dispose() => Run.Dispose();

    private static JsonObject Product(PolicyFixture records, bool declareCi)
    {
        RecordEnvelope repository = records.Add("resource", new JsonObject
        {
            ["kind"] = "repository", ["name"] = "Example source", ["role"] = "Source for releases.",
            ["location"] = new JsonObject { ["github"] = ReleaseFlowFixture.Repository }, ["visibility"] = "private",
        });
        var verification = new JsonObject
        {
            ["repository"] = repository.Id,
            ["local"] = new JsonObject { ["command"] = JsonSerializer.SerializeToNode(LocalArguments) },
        };
        if (declareCi)
        {
            verification["ci"] = new JsonObject { ["method"] = "github-actions", ["workflow"] = CiWorkflow };
        }

        JsonObject product = ReleaseLineFixture.ProductBody();
        product["release"] = new JsonObject { ["verification"] = verification };
        return product;
    }

    private RecordEnvelope Verification(string method, string outcome, string commit, string source, string destination, RecordEnvelope repository)
    {
        var body = new JsonObject
        {
            ["method"] = method, ["commit"] = commit, ["outcome"] = outcome, ["role"] = "automation", ["summary"] = "Recorded the release check.",
            ["environment"] = new JsonObject { ["checkSource"] = source, ["repository"] = destination },
            ["evidence"] = new JsonArray(), ["limitations"] = new JsonArray(),
        };
        if (method == "command")
        {
            body["command"] = LocalCommand;
            body["evidenceClass"] = "observation";
            body["observer"] = "automation";
        }
        else
        {
            body["evidenceClass"] = "report";
            body["observer"] = "provider";
        }

        return Run.Add("verification", body, builder: true, subject: repository.Reference);
    }
}
