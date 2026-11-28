// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Providers.GitHub.Releases;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

[Collection("upgrade")]
public sealed class InstructionInventoryUpgradeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UpgradeKeepsAnUnavailableInventoryOpenUntilItIsRepaired(bool symlink)
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        const string instruction = "Run the local checks.\n";
        const string path = "sub/CLAUDE.md";
        RepositoryInstructionAdmissionTests.Commit(run, path, instruction);
        if (symlink)
        {
            // Put the symlink directly in the index, independently of the host's symlink privilege.
            string blob = RunEstate.Git(run.Clone, "rev-parse", "HEAD:README.md");
            RunEstate.Git(run.Clone, "update-index", "--add", "--cacheinfo", $"120000,{blob},AGENTS.md");
            RunEstate.Git(run.Clone, "commit", "-qm", "Commit the instruction link fixture");
        }
        else
        {
            File.WriteAllText(EstateLocations.ClonesPath(run.Estate.Estate.Id), "{}");
        }

        using var fixture = new PublishedReleaseFixture("0.9.5");
        using var client = new HttpClient(fixture);
        EstateService service = run.Service;
        service.Providers.VericairnReleases = new GitHubReleaseSource(client);
        service.DependencyBuild = fixture.Build;
        service.DependencyPlatform = "linux-x64";
        var (plan, problem) = service.Upgrade(new("0.9.5", run.Estate.OperatorId, false) { OneWay = true });
        Assert.Null(problem);
        Assert.True(plan!.Applied);

        EstateModel model = run.Estate.Load();
        RecordEnvelope request = Assert.Single(model.OfType("operator-request"));
        var queue = OperatorRequests.WaitingOf(model, run.Estate.OperatorId, DateTimeOffset.UtcNow);
        Assert.Equal(request.Id, Assert.Single(queue.Open).Id);
        Assert.Empty(queue.Withdrawn);
        string? item = Assert.Single(request.Body.GetProperty("content").EnumerateArray()).GetProperty("text").GetString();
        Assert.StartsWith($"Instruction inventory unavailable for resource {run.Resource}.", item, StringComparison.Ordinal);
        if (symlink)
        {
            Assert.Contains("\"AGENTS.md\" is not a regular file", item, StringComparison.Ordinal);
            Assert.Contains("Replace it with a regular file or remove it", item, StringComparison.Ordinal);
            string previous = RunEstate.Git(run.Clone, "rev-parse", "HEAD^");
            RunEstate.Git(run.Clone, "read-tree", previous);
            RunEstate.Git(run.Clone, "commit", "-qm", "Remove the instruction link fixture");
        }
        else
        {
            Assert.Contains("No clone is registered", item, StringComparison.Ordinal);
            Assert.Contains($"vericairn sources clone <clone> --resource {run.Resource}", item, StringComparison.Ordinal);
            RepositoryClones.Register(run.Estate.Estate.Id, run.Resource, run.Clone);
        }
        var denied = service.OperatorRequestDone(request.Id, new(run.Estate.OperatorId, request.ComputedHash));
        Assert.False(denied.Ok);
        Assert.Contains(denied.Problem!.Findings, finding => finding.Code == "operator-request.instructions");
        Assert.Contains("records new operator-request --supersedes", EstateModel.BodyString(request, "recommendation"), StringComparison.Ordinal);

        // Re-inventory the repaired commit, replacing the unavailable line with a real exact pin.
        var history = service.Providers.Workspace("git")!.CheckCloneHistory(run.Clone);
        var files = history.ReadInstructionFiles!(history.Head!);
        Assert.Null(files.Problem);
        string hash = RepositoryInstructionAdmissionTests.Hash(instruction);
        Assert.Equal(path, Assert.Single(files.Files).Key);
        string line = $"resource:{run.Resource}:{model.ById[run.Resource].ComputedHash} {history.Head} {hash} {JsonSerializer.Serialize(path)}";
        JsonObject body = JsonNode.Parse(request.Body.GetRawText())!.AsObject();
        body["content"] = JsonSerializer.SerializeToNode(new[] { new { kind = "text", hash = RepositoryInstructionAdmissionTests.Hash(line), text = line } });
        RecordEnvelope migration = model.ById[request.Subject!.Id];
        var presence = new RecordingCustody(Path.Combine(run.Scratch, "inventory-presence"));
        string presenceDevice = RunExposureJourneyTests.AddPresenceDevice(run, presence);
        service.KeyStores = [new FileKeyStore(VericairnHome.Path()), presence];
        var revised = RunEstate.Ok(service.NewRecord(new("operator-request", migration.By, JsonSerializer.SerializeToElement(body),
            $"migration:{migration.Id}:{migration.ComputedHash}", request.Id)));
        RepositoryInstructionAdmissionTests.WriteReview(run, run.Estate.OperatorId, "self", path, history.Head!, hash);
        model = run.Estate.Load();
        queue = OperatorRequests.WaitingOf(model, run.Estate.OperatorId, DateTimeOffset.UtcNow);
        Assert.Empty(queue.Open);
        Assert.Equal("settled", Assert.Single(queue.Withdrawn).State);
        Assert.Equal(presenceDevice, Assert.Single(model.ById[revised.Id].Signatures).Device);
        RunEstate.Ok(service.OperatorRequestDone(revised.Id, new(run.Estate.OperatorId, revised.Hash)));
    }
}
