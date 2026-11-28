// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Providers.GitHub.Releases;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;

namespace Vericairn.Runtime.Tests;

[Collection("upgrade")]
public sealed class InstructionReviewInventoryRevisionTests
{
    [Fact]
    public void AFileCustodyKeyCannotReplaceTheInventoryAndCloseWithoutReviews()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", "Review the submission locally.\n");
        using var published = new PublishedReleaseFixture("0.9.5");
        using var client = new HttpClient(published);
        run.Service.Providers.VericairnReleases = new GitHubReleaseSource(client);
        run.Service.DependencyBuild = published.Build;
        run.Service.DependencyPlatform = "linux-x64";

        var (upgrade, problem) = run.Service.Upgrade(new("0.9.5", run.Estate.OperatorId, false) { OneWay = true });
        Assert.Null(problem);
        Assert.True(upgrade!.Applied);
        EstateModel model = run.Estate.Load();
        RecordEnvelope request = Assert.Single(model.Current("operator-request"));
        RecordEnvelope migration = model.ById[request.Subject!.Id];
        JsonObject revision = JsonNode.Parse(request.Body.GetRawText())!.AsObject();
        string empty = InstructionReviewUpgrade.EmptyText;
        revision["content"] = JsonSerializer.SerializeToNode(new[]
        {
            new { kind = "text", hash = RepositoryInstructionAdmissionTests.Hash(empty), text = empty },
        });

        var revised = run.Service.NewRecord(new("operator-request", migration.By, JsonSerializer.SerializeToElement(revision),
            $"migration:{migration.Id}:{migration.ComputedHash}", request.Id));

        Assert.False(revised.Ok);
        Assert.Contains(revised.Problem!.Findings, finding => finding.Code == "operator-request.inventory-presence");
        model = run.Estate.Load();
        Assert.Equal(request.Id, Assert.Single(model.Current("operator-request")).Id);
        Assert.Equal(request.Id, Assert.Single(OperatorRequests.Open(model)).Id);
        Assert.Empty(model.OfType("review"));
        Assert.False(run.Service.OperatorRequestDone(request.Id, new(run.Estate.OperatorId, request.ComputedHash)).Ok);
    }
}
