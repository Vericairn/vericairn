// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub.Releases;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Records.Updates;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

[Collection("upgrade")]
public sealed class CheckedChangeUpgradeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UpgradePreviewNamesDuplicateLegacyDeclarationsBeforeMovingThePin(bool separateResources)
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        RecordEnvelope first = Declare(f, out RecordEnvelope repository);
        JsonObject secondBody = JsonNode.Parse(first.Body.GetRawText())!.AsObject();
        secondBody["name"] = "Another product";
        secondBody["slug"] = "another-product";
        if (separateResources)
        {
            RecordEnvelope alias = f.Estate.Add("resource", f.Estate.OperatorId, repository.Body.GetRawText());
            secondBody["changes"]!["repository"] = alias.Id;
        }
        RecordEnvelope second = f.Estate.Add("product", f.Estate.OperatorId, secondBody.ToJsonString());
        f.Publish("0.9.6");
        using EstateService service = EstateService.Open(f.Estate.Root);

        EstateModel before = service.Session.Load();
        Assert.False(before.Findings.HasErrors, string.Join('\n', before.Findings));
        (UpgradeResponse? preview, Problem? refusal) = service.Upgrade(new("0.9.6", null, true));
        Assert.Null(preview);
        Assert.NotNull(refusal);
        Assert.Equal("product.changes-repository", refusal.Code);
        Assert.Contains(first.Id, refusal.Message, StringComparison.Ordinal);
        Assert.Contains(second.Id, refusal.Message, StringComparison.Ordinal);
        Assert.Contains(EstateModel.BodyString(first, "name")!, refusal.Message, StringComparison.Ordinal);
        Assert.Contains("Another product", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("Example/widget", refusal.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("remove their changes declarations", refusal.Message, StringComparison.Ordinal);
        Assert.Equal("product.changes-repository", service.Upgrade(new("0.9.6", f.Estate.OperatorId, false)).Problem?.Code);
        Assert.Equal("0.9.5", service.Session.Load().Manifest!.Version);
        Assert.Empty(service.Session.Load().OfType("migration"));
        Assert.Empty(service.Session.Load().OfType("operator-request"));

        secondBody.Remove("changes");
        WriteOutcome repaired = service.NewRecord(new("product", f.Estate.OperatorId, JsonSerializer.SerializeToElement(secondBody), Supersedes: second.Id));
        Assert.True(repaired.Ok, repaired.Problem?.Message);
        (UpgradeResponse? ready, Problem? problem) = service.Upgrade(new("0.9.6", null, true));
        Assert.Null(problem);
        Assert.False(ready!.Applied);
    }

    [Fact]
    public void UpgradeRequestsAnOperatorConversionAfterMovingThePinAndKeepsBothFormsOperational()
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        f.Estate.AdmitFileSigner();
        RecordEnvelope before = Declare(f, out RecordEnvelope repository);
        RecordEnvelope release = f.Publish("0.9.6");
        string clone = Directory.CreateDirectory(Path.Combine(f.Estate.Root, "checked-clone")).FullName;
        string remote = Path.Combine(f.Estate.Root, "checked-remote.git");
        Git(clone, "init", "--initial-branch=main");
        Git(clone, "commit", "--allow-empty", "-m", "Start the repository");
        string target = Git(clone, "rev-parse", "HEAD");
        Git(clone, "clone", "--bare", "--", clone, remote);
        Git(clone, "checkout", "-b", "work/legacy");
        Git(clone, "commit", "--allow-empty", "-m", "Before conversion");
        string legacyHead = Git(clone, "rev-parse", "HEAD");
        RepositoryClones.Register(f.Estate.Estate.Id, repository.Id, clone);
        using EstateService service = EstateService.Open(f.Estate.Root);
        var provider = new ChangesFlowTests.ControlledProvider { Remote = remote, ObserveAlreadyCoveredTarget = true };
        service.Providers = new() { PushAdapter = new GitPushAdapter(), SecretScanner = new ChangesFlowTests.TestScanner() };
        service.Providers.Register(provider);
        var beforePush = new ChangesPushRequest(before.Id, "work/legacy", legacyHead, f.Estate.OperatorId);

        NewRecordRequest Revision(string by, JsonObject body, string predecessor) =>
            new("product", by, JsonSerializer.SerializeToElement(body), Supersedes: predecessor);

        JsonObject converted = Converted(before);
        WriteOutcome early = service.NewRecord(Revision(f.Estate.OperatorId, converted, before.Id));
        Assert.Equal("product.changes-conversion", early.Problem?.Code);
        (UpgradeResponse? preview, Problem? previewProblem) = service.Upgrade(new("0.9.6", null, true));
        Assert.Null(previewProblem);
        Assert.False(preview!.Applied);
        Assert.Equal("0.9.5", service.Session.Load().Manifest!.Version);
        Assert.Empty(service.Session.Load().OfType("operator-request"));

        ChangeResponse former = service.ChangesPush(beforePush);
        Assert.True(former.Ok, former.Message);
        RecordEnvelope pushedBefore = service.Session.Load().ById[former.Operation!.Id];
        Assert.Equal("default", pushedBefore.Body.GetProperty("target").GetProperty("declaration").GetString());
        service.BeforeStoringTogether = authored =>
        {
            if (authored.Envelope.Type == "operator-request")
                Assert.Equal("0.9.6", f.Estate.Load().Manifest!.Version);
        };
        (UpgradeResponse? upgraded, Problem? upgradeProblem) = service.Upgrade(new("0.9.6", f.Estate.OperatorId, false));
        Assert.True(upgradeProblem is null, upgradeProblem?.Message);
        Assert.True(upgraded!.Applied);
        Assert.Equal("readable", upgraded.Return?.Readability);

        EstateModel waiting = service.Session.Load();
        Assert.Equal(before.Id, Assert.Single(waiting.Current("product")).Id);
        RecordEnvelope migration = Assert.Single(waiting.OfType("migration"));
        Assert.True(SignatureChecks.IsAuthentic(waiting, migration));
        Assert.Contains(migration.Body.GetProperty("changes").EnumerateArray(),
            item => item.GetString()!.EndsWith($"product:{before.Id}:{before.ComputedHash}", StringComparison.Ordinal));
        RecordEnvelope request = Assert.Single(waiting.Current("operator-request"));
        Assert.Equal(release.Reference, request.Subject);
        Assert.Equal(f.Estate.OperatorId, EstateModel.BodyString(request, "to"));
        Assert.True(SignatureChecks.IsAuthentic(waiting, request));
        Assert.Contains($"product:{before.Id}:{before.ComputedHash}", request.Body.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("Sign the conversion", service.OperatorRequests().Json.GetRawText(), StringComparison.Ordinal);
        JsonNode draft = JsonNode.Parse(request.Body.GetProperty("content")[2].GetProperty("text").GetString()!)!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(before.Body.GetProperty("changes").GetRawText()),
            LegacyFields(draft["repositories"]![0]!.AsObject())));
        Assert.Null(service.Upgrade(new("0.9.6", f.Estate.OperatorId, false)).Problem);
        Assert.Single(service.Session.Load().OfType("operator-request"));

        JsonObject builderEdit = JsonNode.Parse(before.Body.GetRawText())!.AsObject();
        builderEdit["summary"] = "An unrelated product edit.";
        Assert.Equal("product.changes-conversion", service.NewRecord(Revision(f.Estate.BuilderId, builderEdit, before.Id)).Problem?.Code);
        Assert.Equal("product.changes-conversion", service.NewRecord(Revision(f.Estate.BuilderId, converted, before.Id)).Problem?.Code);
        JsonObject relaxed = converted.DeepClone().AsObject();
        relaxed["changes"]!["repositories"]![0]!["requiredChecks"] = new JsonArray();
        Assert.Equal("product.changes-conversion", service.NewRecord(Revision(f.Estate.OperatorId, relaxed, before.Id)).Problem?.Code);
        Assert.Equal("product.changes-conversion", service.NewRecord(Revision(f.Estate.OperatorId, converted, before.Id) with { At = before.At }).Problem?.Code);

        // The previous push's exact receipt is still usable while the operator request waits.
        ChangeResponse pendingOpen = service.ChangesOpen(new(before.Id, "work/legacy", legacyHead, "Legacy change", "Review legacy change.", f.Estate.OperatorId));
        Assert.True(pendingOpen.Ok, pendingOpen.Message);
        WriteOutcome conversion = service.NewRecord(Revision(f.Estate.OperatorId, converted, before.Id));
        Assert.True(conversion.Ok, conversion.Problem?.Message);
        RecordEnvelope convertedProduct = service.Session.Load().ById[conversion.Written!.Id];
        Assert.True(SignatureChecks.IsAuthentic(service.Session.Load(), convertedProduct));
        ChangeResponse observedLegacy = service.ChangesObserve(new(pushedBefore.Id, f.Estate.OperatorId));
        Assert.True(observedLegacy.Ok, observedLegacy.Message);

        Git(clone, "checkout", "-b", "work/list", "main");
        Git(clone, "commit", "--allow-empty", "-m", "After conversion");
        string listHead = Git(clone, "rev-parse", "HEAD");
        ChangeResponse listPush = service.ChangesPush(beforePush with { Product = convertedProduct.Id, Branch = "work/list", Head = listHead });
        Assert.True(listPush.Ok, listPush.Message);
        EstateModel after = service.Session.Load();
        Assert.False(after.Findings.HasErrors, string.Join('\n', after.Findings));
        Assert.Equal(pushedBefore.ComputedHash, after.ById[pushedBefore.Id].ComputedHash);
        Assert.Equal("code", after.ById[listPush.Operation!.Id].Body.GetProperty("target").GetProperty("declaration").GetString());
        Assert.Equal(legacyHead, Git(remote, "rev-parse", "refs/heads/work/legacy"));
        Assert.Equal(listHead, Git(remote, "rev-parse", "refs/heads/work/list"));
        Assert.Equal(target, Git(remote, "rev-parse", "refs/heads/main"));

        converted["summary"] = "Builder may revise the converted product now.";
        WriteOutcome later = service.NewRecord(Revision(f.Estate.BuilderId, converted, convertedProduct.Id));
        Assert.True(later.Ok, later.Problem?.Message);
    }

    [Fact]
    public void RetryingAnUpgradeRepairsTheRequestWhenThePinMovedButRequestStorageStopped()
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        f.Estate.AdmitFileSigner();
        RecordEnvelope product = Declare(f, out _);
        f.Publish("0.9.6");
        using EstateService service = EstateService.Open(f.Estate.Root);
        service.BeforeStoringTogether = authored =>
        {
            if (authored.Envelope.Type == "operator-request") throw new IOException("Fixture interrupts the request write.");
        };
        (UpgradeResponse? stopped, Problem? problem) = service.Upgrade(new("0.9.6", f.Estate.OperatorId, false));
        Assert.Null(stopped);
        Assert.NotNull(problem);
        Assert.Equal("0.9.6", service.Session.Load().Manifest!.Version);
        Assert.Empty(service.Session.Load().OfType("operator-request"));

        WriteOutcome skipped = service.NewRecord(new("product", f.Estate.OperatorId,
            JsonSerializer.SerializeToElement(Converted(product)), Supersedes: product.Id));
        Assert.Equal("product.changes-conversion", skipped.Problem?.Code);

        service.BeforeStoringTogether = null;
        (UpgradeResponse? retried, Problem? retryProblem) = service.Upgrade(new("0.9.6", f.Estate.OperatorId, false));
        Assert.Null(retryProblem);
        Assert.False(retried!.Applied);
        Assert.Single(service.Session.Load().OfType("operator-request"));
        Assert.Single(service.Session.Load().OfType("migration"));
        Assert.False(service.Session.Load().Findings.HasErrors);
    }

    [Fact]
    public void AVerifiedDependencyUsesItsMigrationAsTheRequestSubjectAndReportsTheReadabilityBoundary()
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5", repository: VerifiedRelease.Repository);
        f.Estate.AdmitFileSigner();
        Declare(f, out _);
        using var fixture = new PublishedReleaseFixture("0.9.6");
        using var client = new HttpClient(fixture);
        using EstateService service = EstateService.OpenForUpgrade(f.Estate.Root);
        service.DependencyBuild = fixture.Build;
        service.DependencyPlatform = "linux-x64";
        service.Providers = new() { VericairnReleases = new GitHubReleaseSource(client) };

        (UpgradeResponse? preview, Problem? problem) = service.Upgrade(new("0.9.6", null, true));
        Assert.Null(problem);
        Assert.True(preview!.Return!.OneWay);
        Assert.Contains(preview.Return.Reasons, reason => reason.Contains("checked-change conversion request", StringComparison.Ordinal));
        Assert.Equal("one-way", service.Upgrade(new("0.9.6", f.Estate.OperatorId, false)).Problem?.Code);
        Assert.Equal("0.9.5", f.Estate.Load().Manifest!.Version);
        (UpgradeResponse? applied, Problem? refusal) = service.Upgrade(new("0.9.6", f.Estate.OperatorId, false) { OneWay = true });
        Assert.True(refusal is null, refusal?.Message);
        Assert.True(applied!.Applied);
        EstateModel moved = service.Session.Load();
        Assert.False(moved.Findings.HasErrors, string.Join('\n', moved.Findings));
        Assert.Equal("0.9.6", moved.Manifest!.Version);
        Assert.Equal(Assert.Single(moved.OfType("migration")).Reference, Assert.Single(moved.OfType("operator-request")).Subject);
    }

    private static RecordEnvelope Declare(EstateLineFixture f, out RecordEnvelope repository)
    {
        repository = f.Estate.Add("resource", f.Estate.OperatorId,
            """{"kind":"repository","name":"Widget","role":"Source","location":{"github":"Example/widget"},"visibility":"private"}""");
        JsonObject body = ReleaseLineFixture.ProductBody();
        body["changes"] = new JsonObject
        {
            ["provider"] = "memory-pull-requests", ["repository"] = repository.Id, ["target"] = "main",
            ["requiredChecks"] = new JsonArray("check"),
        };
        return f.Releases.ReviseProduct(body);
    }

    private static JsonObject Converted(RecordEnvelope product)
    {
        JsonObject body = JsonNode.Parse(product.Body.GetRawText())!.AsObject();
        JsonObject entry = body["changes"]!.DeepClone().AsObject();
        entry["key"] = "code";
        entry["role"] = "code";
        body["changes"] = new JsonObject { ["repositories"] = new JsonArray(entry) };
        return body;
    }

    private static JsonObject LegacyFields(JsonObject draft)
    {
        var legacy = draft.DeepClone().AsObject();
        legacy.Remove("key");
        legacy.Remove("role");
        return legacy;
    }

    private static string Git(string directory, params string[] arguments)
    {
        var command = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        command.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        command.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(directory, "unused-config");
        foreach (string value in new[] { "core.autocrlf=false", "user.name=Test", "user.email=test@example.invalid", "commit.gpgsign=false" })
        {
            command.ArgumentList.Add("-c");
            command.ArgumentList.Add(value);
        }
        foreach (string argument in arguments) command.ArgumentList.Add(argument);
        ProcessResult result = BoundedProcess.Run(command, TestTiming.HangTimeout);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return result.StandardOutput.Trim();
    }
}
