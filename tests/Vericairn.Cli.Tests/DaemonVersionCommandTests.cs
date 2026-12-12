// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class DaemonVersionCommandTests
{
    private static readonly string[] UpgradeRequests = ["/v1/health", "/v1/estate/upgrade"];

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void UpgradeWarnsBeforeCheckOrApplyAndNeverStopsTheDaemon(bool check, bool json)
    {
        CliHarness.Ok("estate", "upgrade", "--help");
        using var estate = new TestEstate();
        var requests = new List<string>();
        using var client = Client(request =>
        {
            lock (requests) requests.Add(request.RequestUri!.AbsolutePath);
            if (request.RequestUri.AbsolutePath == "/v1/health") return Json(Health());
            // From 0.9.3 (FIX-124) an upgrade that applies follows the runtime's presence notices while it runs; a check reads none.
            if (request.RequestUri.AbsolutePath == "/v1/presence/prompts") return Json(new PresencePromptsResponse([], 0));
            Assert.Equal("/v1/estate/upgrade", request.RequestUri.AbsolutePath);
            UpgradeRequest upgrade = request.Content!.ReadFromJsonAsync<UpgradeRequest>(ProtocolJson.Options).GetAwaiter().GetResult()!;
            Assert.Equal(check, upgrade.Check);
            Assert.Equal("0.8.2", upgrade.Version);
            return Json(new UpgradeResponse("release 0.8.0", "release 0.8.2", 3, 3, [], "release", new Dictionary<string, string>(), !check, null));
        });
        string[] arguments = ["--estate", estate.Root, "estate", "upgrade", "--to", "0.8.2", .. check ? new[] { "--check" } : new[] { "--by", estate.OperatorId }, .. json ? new[] { "--json" } : []];
        CliHarness.Outcome result = CliHarness.RunWithApi(client, null, arguments);
        Assert.Equal(0, result.Code);
        AssertWarning(result.Err);
        Assert.DoesNotContain("warning:", result.Out, StringComparison.Ordinal);
        if (json) Assert.Equal(!check, result.Json.GetProperty("applied").GetBoolean());
        else Assert.Contains(check ? "would upgrade" : "upgraded", result.Out, StringComparison.Ordinal);
        lock (requests)
        {
            Assert.Equal(UpgradeRequests, requests.Where(path => path != "/v1/presence/prompts"));
            Assert.Equal(!check, requests.Take(2).Contains("/v1/presence/prompts"));
        }

        Assert.Equal("0.8.0", client.Health().Vericairn);
    }

    [Fact]
    public void UnknownOperationNamesTheServingReleaseInsteadOfAnUnreadableDiagnostic()
    {
        CliHarness.Ok("estate", "upgrade", "--help");
        using var estate = new TestEstate();
        using var client = Client(request => request.RequestUri!.AbsolutePath == "/v1/health" ? Json(Health()) : new(HttpStatusCode.NotFound));
        CliHarness.Outcome result = CliHarness.RunWithApi(client, null, "--estate", estate.Root, "estate", "upgrade", "--to", "0.8.2", "--check");
        Assert.Equal(2, result.Code);
        Assert.Empty(result.Out);
        AssertWarning(result.Err);
        Assert.Contains("does not provide POST /v1/estate/upgrade", result.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("diagnostic could not be read", result.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void MatchingReleaseKeepsJsonAndErrorStreamsUnchanged()
    {
        CliHarness.Ok("estate", "upgrade", "--help");
        using var estate = new TestEstate();
        using var client = Client(request => request.RequestUri!.AbsolutePath == "/v1/health"
            ? Json(Health() with { Vericairn = ClientRelease + "+different-build" })
            : Json(new UpgradeResponse("release 0.8.0", "release 0.8.2", 3, 3, [], "release", new Dictionary<string, string>(), false, null)));
        CliHarness.Outcome result = CliHarness.RunWithApi(client, null, "--estate", estate.Root, "--json", "estate", "upgrade", "--to", "0.8.2", "--check");
        Assert.Equal(0, result.Code);
        Assert.Empty(result.Err);
        Assert.Equal("release 0.8.2", result.Json.GetProperty("toPin").GetString());
    }

    [Fact]
    public void CheckedChangeRecoveryShowsTheInventoryAndForwardsTheReviewedChoices()
    {
        CliHarness.EnsureHome();
        using var estate = new TestEstate();
        using JsonDocument declaration = JsonDocument.Parse("""{"requiredChecks":["security"]}""");
        string digest = "sha256:" + new string('d', 64);
        string productHash = "sha256:" + new string('e', 64);
        string[] excluded = [estate.BuilderId, estate.Estate.Id];
        string[] included = [Ulid.NewUlid().Value, Ulid.NewUlid().Value];
        string[] removed = [estate.OperatorId];
        string withdrawn = Ulid.NewUlid().Value;
        string reconciliation = Ulid.NewUlid().Value;
        const string claimedAt = "2026-10-13T12:00:00Z";
        var received = new List<UpgradeRequest>();
        using var client = Client(request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/health") return Json(Health() with { Vericairn = ClientRelease });
            if (path == "/v1/presence/prompts") return Json(new PresencePromptsResponse([], 0));
            Assert.Equal("/v1/estate/upgrade", path);
            received.Add(request.Content!.ReadFromJsonAsync<UpgradeRequest>(ProtocolJson.Options).GetAwaiter().GetResult()!);
            return Json(new UpgradeResponse("release 0.9.7", "release 0.9.7", 3, 3, [], "release", new Dictionary<string, string>(), false, null)
            {
                CheckedChangeRecovery = new(digest, [new("Example product", removed[0], productHash, declaration.RootElement, "remove-declaration")],
                    ["The retained export lacks this held revision."], [])
                {
                    Withdrawals = [new("Example product", withdrawn, productHash, reconciliation, productHash, estate.BuilderId, claimedAt)],
                },
            });
        });
        string[] arguments = ["--estate", estate.Root, "estate", "upgrade", "--to", "0.9.7",
            "--exclude-checked-change-head", excluded[0], "--exclude-checked-change-head", excluded[1],
            "--include-checked-change-head", included[0], "--include-checked-change-head", included[1],
            "--remove-checked-change-declaration", removed[0]];

        CliHarness.Outcome preview = CliHarness.RunWithApi(client, null, [.. arguments, "--check"]);
        Assert.True(preview.Code == 0, preview.Err);
        Assert.Contains($"Example product ({removed[0]}, {productHash})", preview.Out, StringComparison.Ordinal);
        Assert.Contains("[remove-declaration]", preview.Out, StringComparison.Ordinal);
        Assert.Contains("security", preview.Out, StringComparison.Ordinal);
        Assert.Contains($"Example product ({withdrawn}, {productHash}) [withdrawn] by {estate.BuilderId}, claimed {claimedAt}, reconciliation {reconciliation} ({productHash})",
            preview.Out, StringComparison.Ordinal);
        Assert.Contains("The retained export lacks this held revision.", preview.Out, StringComparison.Ordinal);
        Assert.Contains($"--confirm-checked-change-inventory {digest}", preview.Out, StringComparison.Ordinal);

        CliHarness.Outcome applied = CliHarness.RunWithApi(client, null,
            [.. arguments, "--by", estate.OperatorId, "--confirm-checked-change-inventory", digest]);
        Assert.True(applied.Code == 0, applied.Err);
        Assert.Contains("Signed checked-change inventory", applied.Out, StringComparison.Ordinal);
        Assert.Collection(received,
            previewRequest =>
            {
                Assert.True(previewRequest.Check);
                Assert.Null(previewRequest.ConfirmCheckedChangeInventory);
            },
            appliedRequest =>
            {
                Assert.False(appliedRequest.Check);
                Assert.Equal(estate.OperatorId, appliedRequest.By);
                Assert.Equal(digest, appliedRequest.ConfirmCheckedChangeInventory);
            });
        Assert.All(received, request =>
        {
            Assert.Equal(excluded, request.ExcludeCheckedChangeHeads);
            Assert.Equal(included, request.IncludeCheckedChangeHeads);
            Assert.Equal(removed, request.RemoveCheckedChangeDeclarations);
        });
    }

    [Fact]
    public void OpenApiDescribesTheCheckedChangeRecoveryRequest()
    {
        using JsonDocument document = JsonDocument.Parse(OpenApiDocument.Json);
        JsonElement properties = document.RootElement.GetProperty("components").GetProperty("schemas")
            .GetProperty("UpgradeRequest").GetProperty("properties");
        Assert.Equal("string", properties.GetProperty("confirmCheckedChangeInventory").GetProperty("type").GetString());
        foreach (string name in new[] { "excludeCheckedChangeHeads", "includeCheckedChangeHeads", "removeCheckedChangeDeclarations" })
        {
            JsonElement array = properties.GetProperty(name);
            Assert.Equal("array", array.GetProperty("type").GetString());
            Assert.Equal("string", array.GetProperty("items").GetProperty("type").GetString());
        }
    }

    [Fact]
    public void ASuccessfulReadStillWarnsWithoutChangingItsJson()
    {
        CliHarness.Ok("objects", "list", "--help");
        using var estate = new TestEstate();
        using var client = Client(request => request.RequestUri!.AbsolutePath == "/v1/health" ? Json(Health()) : Json(Array.Empty<ObjectRow>()));
        CliHarness.Outcome result = CliHarness.RunWithApi(client, null, "--estate", estate.Root, "--json", "objects", "list");
        Assert.Equal(0, result.Code);
        Assert.Equal(0, result.Json.GetArrayLength());
        AssertWarning(result.Err);
    }

    private static string ClientRelease => typeof(VericairnClient).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
    private static HealthResponse Health() => new(ApiVersion.Current, "0.8.0", "estate", "root", "repository-synced", 3, "now", 1);
    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: ProtocolJson.Options) };
    private static VericairnClient Client(Func<HttpRequestMessage, HttpResponseMessage> response) => new(new HttpClient(new Handler(response)) { BaseAddress = new("http://fixture.invalid") });

    private static void AssertWarning(string text)
    {
        Assert.Contains("warning:", text, StringComparison.Ordinal);
        Assert.Contains("Vericairn " + ClientRelease, text, StringComparison.Ordinal);
        Assert.Contains("Vericairn 0.8.0", text, StringComparison.Ordinal);
        Assert.Contains("vericairn runtime stop", text, StringComparison.Ordinal);
        Assert.Contains("vericairn runtime start", text, StringComparison.Ordinal);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage result = response(request);
            result.RequestMessage = request;
            return Task.FromResult(result);
        }
    }
}
