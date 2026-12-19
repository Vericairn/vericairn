// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Runtime.Tests;
using RequestData = Vericairn.Records.Tests.OperatorRequestTests;

namespace Vericairn.Cli.Tests;

/// <summary>OPS-22 (0.9.4): vericairn operator fetch writes a request's pinned files, under their names, and its guide into a folder.</summary>
[Collection("cli")]
public sealed class OperatorFetchCommandTests
{
    public OperatorFetchCommandTests() => _ = CliHarness.BuiltExecutable;

    [Fact]
    public void ACompleteKitIsWrittenUnderItsNamesBesideItsGuide()
    {
        using var f = new OperatorCloseFixture();
        byte[] post = Encoding.UTF8.GetBytes("The post's exact text.\n");
        byte[] image = [0x89, 0x50, 0x4E, 0x47, 0x00, 0xFF];
        Assert.NotNull(f.Api.ObjectPut(post).Stored);
        Assert.NotNull(f.Api.ObjectPut(image).Stored);
        RecordEnvelope request = Kit(f, ("post.md", post), ("card.png", image));
        string folder = Path.Combine(f.Estate.Root, "kit");

        CliHarness.Outcome outcome = Run(f, request.Id, "--to", folder);

        Assert.True(outcome.Code == 0, outcome.Err + outcome.Out);
        Assert.Equal(post, File.ReadAllBytes(Path.Combine(folder, "post.md")));
        Assert.Equal(image, File.ReadAllBytes(Path.Combine(folder, "card.png")));
        string guide = File.ReadAllText(Path.Combine(folder, "guide.md"));
        Assert.StartsWith("# Perform action 1\n", guide, StringComparison.Ordinal);
        Assert.Contains("Exact draft.", guide, StringComparison.Ordinal);
        Assert.Contains("the file post.md, beside this guide", guide, StringComparison.Ordinal);
        Assert.Contains($"vericairn operator dismiss {request.Id} --by {f.Estate.OperatorId} --expected {request.ComputedHash} --reason <your-reason>", guide, StringComparison.Ordinal);
        Assert.Equal(["card.png", "guide.md", "post.md"], Directory.EnumerateFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Contains("Wrote post.md at " + ContentHash.Sha256(post), outcome.Out, StringComparison.Ordinal);
        // A second fetch into the same folder replaces nothing.
        Assert.Equal(1, Run(f, request.Id, "--to", folder).Code);
        Assert.Equal(post, File.ReadAllBytes(Path.Combine(folder, "post.md")));
    }

    [Fact]
    public void AStoppedStandalonePushFetchesAHeldGuideWithoutAnApprovalCommand()
    {
        using var fixture = new StoppedChangeFixture();
        string folder = Path.Combine(fixture.Service.Session.Root, "held-request-kit");

        CliHarness.Outcome outcome = CliHarness.RunWithApi(fixture.Service, null,
            ["--estate", fixture.Service.Session.Root, "operator", "fetch", fixture.Request.Id, "--to", folder]);

        Assert.True(outcome.Code == 0, outcome.Err + outcome.Out);
        string guide = File.ReadAllText(Path.Combine(folder, "guide.md"));
        Assert.Contains("## Held", guide, StringComparison.Ordinal);
        Assert.Contains("0.9.8", guide, StringComparison.Ordinal);
        Assert.DoesNotContain("operator done", guide, StringComparison.Ordinal);
        Assert.DoesNotContain("operator dismiss", guide, StringComparison.Ordinal);
        Assert.DoesNotContain("--resume", guide, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Pushes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FetchWritesOnlyTheOperationGuideWhenTheRequestIsMissingOrUnverified(bool unverifiedSuccessor)
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true, requestPending: !unverifiedSuccessor);
        RecordEnvelope? unverified = unverifiedSuccessor ? fixture.ImportRequestWithUnverifiedContent() : null;
        JsonElement row = Assert.Single(fixture.Service.Status().Json.GetProperty("exposureStops").EnumerateArray());
        string? reason = row.GetProperty("reason").GetString();
        string? next = row.GetProperty("nextStep").GetString();
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.False(string.IsNullOrWhiteSpace(next));
        string[] ids = unverifiedSuccessor ? [fixture.Operation.Id, fixture.Request.Id] : [fixture.Operation.Id];
        foreach (string id in ids)
        {
            string folder = Path.Combine(fixture.Service.Root, "held-guide-" + id);
            CliHarness.Outcome outcome = CliHarness.RunWithApi(fixture.Service, null,
                ["--estate", fixture.Service.Root, "operator", "fetch", id, "--to", folder, "--json"]);

            Assert.True(outcome.Code == 0, outcome.Err + outcome.Out);
            Assert.Equal(fixture.Operation.Id, outcome.Json.GetProperty("operation").GetString());
            string guide = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(folder)));
            Assert.Contains(fixture.Operation.ComputedHash, guide, StringComparison.Ordinal);
            Assert.Contains(reason, guide, StringComparison.Ordinal);
            Assert.Contains(next, guide, StringComparison.Ordinal);
            Assert.DoesNotContain("operator done", guide, StringComparison.Ordinal);
            Assert.DoesNotContain("operator dismiss", guide, StringComparison.Ordinal);
            if (unverified is not null)
            {
                Assert.DoesNotContain(unverified.Id, guide, StringComparison.Ordinal);
                Assert.DoesNotContain(fixture.Request.Id, guide, StringComparison.Ordinal);
            }
        }
        Assert.Equal(0, fixture.Pushes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnreadableHeldOperationCanBeFetchedWithoutRequestCustody(bool requestPending)
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true, requestPending: requestPending, preparationUnavailable: true);
        fixture.DuplicateOperation();
        string[] ids = requestPending ? [fixture.Operation.Id] : [fixture.Operation.Id, fixture.Request.Id];

        foreach (string id in ids)
        {
            string folder = Path.Combine(fixture.Service.Root, "contested-guide-" + id);
            CliHarness.Outcome outcome = CliHarness.RunWithApi(fixture.Service, null,
                ["--estate", fixture.Service.Root, "operator", "fetch", id, "--to", folder, "--json"]);

            Assert.True(outcome.Code == 0, outcome.Err + outcome.Out);
            Assert.Equal(fixture.Operation.Id, outcome.Json.GetProperty("operation").GetString());
            string guide = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(folder)));
            Assert.Contains(fixture.Operation.ComputedHash, guide, StringComparison.Ordinal);
            Assert.Contains("exact outgoing", guide, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Reconcile", guide, StringComparison.Ordinal);
            Assert.DoesNotContain("--cancel", guide, StringComparison.Ordinal);
            Assert.DoesNotContain("--review-request", guide, StringComparison.Ordinal);
        }
        Assert.Equal(0, fixture.Pushes);
    }

    [Fact]
    public void ACountedUnsignedStopCanBeFetchedByOperationId()
    {
        using var fixture = new StoppedChangeFixture();
        Assert.False(fixture.Operation.HasSignatures);
        Assert.False(fixture.Request.HasSignatures);
        string folder = Path.Combine(fixture.Service.Root, "unsigned-held-operation");

        CliHarness.Outcome outcome = CliHarness.RunWithApi(fixture.Service, null,
            ["--estate", fixture.Service.Root, "operator", "fetch", fixture.Operation.Id, "--to", folder, "--json"]);

        Assert.True(outcome.Code == 0, outcome.Err + outcome.Out);
        Assert.Equal(fixture.Operation.Id, outcome.Json.GetProperty("operation").GetString());
        string guide = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(folder)));
        Assert.Contains(fixture.Operation.ComputedHash, guide, StringComparison.Ordinal);
        Assert.Contains("0.9.8", guide, StringComparison.Ordinal);
        Assert.DoesNotContain("--resume", guide, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Pushes);
    }

    [Fact]
    public void FetchShowsTheActiveHoldAfterDismissalAndReportsItsCorruptCustody()
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true);
        fixture.Dismiss();
        fixture.LoseReviewMaterial(corrupt: true);
        string folder = Path.Combine(fixture.Service.Root, "closed-held-request");
        OperatorHeldItem held = Assert.Single(fixture.Service.OperatorActItems(fixture.Resume.By, heldCommands: true).Held);

        CliHarness.Outcome outcome = CliHarness.RunWithApi(fixture.Service, null,
            ["--estate", fixture.Service.Root, "operator", "fetch", fixture.Request.Id, "--to", folder]);

        Assert.True(outcome.Code == 0, outcome.Err + outcome.Out);
        string guide = File.ReadAllText(Path.Combine(folder, "guide.md"));
        Assert.Contains("## Held", guide, StringComparison.Ordinal);
        Assert.Contains("Exact review unavailable", guide, StringComparison.Ordinal);
        Assert.Contains(held.Reason, guide, StringComparison.Ordinal);
        Assert.DoesNotContain("operator done", guide, StringComparison.Ordinal);
        Assert.DoesNotContain("--resume", guide, StringComparison.Ordinal);
    }

    [Fact]
    public void FetchShowsOnlyTheOperationAndRepairAfterTheAddressedOperatorLosesTheRole()
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true, requestPending: true);
        fixture.RotateOperator();
        string folder = Path.Combine(fixture.Service.Root, "former-operator-request");

        CliHarness.Outcome outcome = CliHarness.RunWithApi(fixture.Service, null,
            ["--estate", fixture.Service.Root, "operator", "fetch", fixture.Request.Id, "--to", folder]);

        Assert.Equal(1, outcome.Code);
        Assert.Contains(fixture.Operation.ComputedHash, outcome.Err, StringComparison.Ordinal);
        JsonElement row = Assert.Single(fixture.Service.Status().Json.GetProperty("exposureStops").EnumerateArray());
        string? next = row.GetProperty("nextStep").GetString();
        Assert.False(string.IsNullOrWhiteSpace(next));
        Assert.Contains(next, outcome.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.Request.Id, outcome.Err + outcome.Out, StringComparison.Ordinal);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void AfterTurnoverTheFetchedGuidesCarryTheCurrentOperatorsExactRecovery()
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true);
        fixture.InterruptReplacement();
        fixture.EndRepositoryWriteAuthority();
        Assert.Contains("repository-write authority", fixture.Service.ChangesPush(fixture.Push).Message, StringComparison.Ordinal);

        using var runtime = Vericairn.Runtime.Service.EstateService.Open(fixture.Service.Root);
        runtime.Providers = fixture.Service.Providers;
        using var signer = fixture.DesktopSigner(runtime);
        using var local = runtime.ForLocalSocketRequest();
        using var device = runtime.ForDeviceRequest(signer.Device, signer.PublicKey);
        string recover = $"vericairn changes push --recover {fixture.Operation.Id} --by {fixture.Resume.By}";
        string requestFolder = Path.Combine(fixture.Service.Root, "turnover-request");
        string operationFolder = Path.Combine(fixture.Service.Root, "turnover-operation");

        CliHarness.Outcome request = CliHarness.RunWithApi(runtime, null,
            ["--estate", fixture.Service.Root, "operator", "fetch", fixture.Request.Id, "--to", requestFolder]);
        CliHarness.Outcome operation = CliHarness.RunWithApi(runtime, null,
            ["--estate", fixture.Service.Root, "operator", "fetch", fixture.Operation.Id, "--to", operationFolder]);

        Assert.True(request.Code == 0, request.Err + request.Out);
        Assert.True(operation.Code == 0, operation.Err + operation.Out);
        string requestGuide = File.ReadAllText(Path.Combine(requestFolder, "guide.md"));
        Assert.Contains("## Held", requestGuide, StringComparison.Ordinal);
        Assert.Contains("Recover: " + recover, requestGuide, StringComparison.Ordinal);
        Assert.Contains("Recover: " + recover, File.ReadAllText(Path.Combine(operationFolder, "guide.md")), StringComparison.Ordinal);
        Assert.Equal(0, fixture.Pushes);
    }

    [Fact]
    public void AMissingObjectWritesNothing()
    {
        using var f = new OperatorCloseFixture();
        byte[] post = Encoding.UTF8.GetBytes("The post's exact text.\n");
        byte[] lost = Encoding.UTF8.GetBytes("Never stored.\n");
        Assert.NotNull(f.Api.ObjectPut(post).Stored);
        // A request recorded before 0.9.4 could pin a file only one machine held; write it as such a record was written.
        RecordEnvelope work = RequestData.Work(f.Estate);
        JsonObject body = RequestData.Body(f.Estate);
        body["content"]!.AsArray().Add(new JsonObject { ["kind"] = "file", ["name"] = "post.md", ["hash"] = ContentHash.Sha256(post) });
        body["content"]!.AsArray().Add(new JsonObject { ["kind"] = "file", ["name"] = "lost.md", ["hash"] = ContentHash.Sha256(lost) });
        RecordEnvelope request = f.Estate.Add("operator-request", f.Estate.BuilderId, body.ToJsonString(), work.Reference);
        string folder = Path.Combine(f.Estate.Root, "kit");

        CliHarness.Outcome outcome = Run(f, request.Id, "--to", folder, "--json");

        Assert.Equal(1, outcome.Code);
        Assert.Contains("the estate's objects do not hold lost.md (" + ContentHash.Sha256(lost) + ")", outcome.Json.GetProperty("problem").GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void ANameThatIsNotAPlainFileNameIsRefused()
    {
        using var f = new OperatorCloseFixture();
        byte[] post = Encoding.UTF8.GetBytes("The post's exact text.\n");
        Assert.NotNull(f.Api.ObjectPut(post).Stored);
        RecordEnvelope request = Kit(f, ("../post.md", post));
        string folder = Path.Combine(f.Estate.Root, "kit");

        Assert.Equal(1, Run(f, request.Id, "--to", folder).Code);
        Assert.False(Directory.Exists(folder));
        Assert.Equal(1, Run(f, Records.Identity.Ulid.NewUlid().Value, "--to", folder).Code);
    }

    private static RecordEnvelope Kit(OperatorCloseFixture f, params (string Name, byte[] Bytes)[] files)
    {
        RecordEnvelope work = RequestData.Work(f.Estate);
        JsonObject body = RequestData.Body(f.Estate);
        body["optional"] = true;
        foreach ((string name, byte[] bytes) in files)
            body["content"]!.AsArray().Add(new JsonObject { ["kind"] = "file", ["name"] = name, ["hash"] = ContentHash.Sha256(bytes) });
        WriteOutcome written = f.Api.OperatorRequestWrite(new(f.Estate.BuilderId, JsonSerializer.SerializeToElement(body), work.Type + ":" + work.Id + ":" + work.ComputedHash));
        Assert.True(written.Ok, written.Problem?.Message);
        return f.Estate.Load().ById[written.Written!.Id];
    }

    private static CliHarness.Outcome Run(OperatorCloseFixture fixture, params string[] arguments) =>
        CliHarness.RunWithApi(fixture.Api, null, ["--estate", fixture.Estate.Root, "operator", "fetch", .. arguments]);
}
