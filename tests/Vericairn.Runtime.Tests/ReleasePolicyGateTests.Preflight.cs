// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Mcp;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Runtime.Policies;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Sdk;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed partial class ReleasePolicyGateTests
{
    [Fact]
    public void PassingPreflightLeavesRecordsObjectsJournalsAndLiveStateByteForByteUnchanged()
    {
        using var f = new Fixture();
        f.Duty();
        int signatures = 0;
        f.Api.BeforeSigningRecord = () => signatures++;
        string live = Path.GetDirectoryName(f.Api.Session.Live.Path)!;
        var estateBefore = BytesOf(f.Records.Estate.Root);
        var liveBefore = BytesOf(live);

        ReleaseResponse check = f.Api.ReleaseCheck(f.Request);

        Assert.True(check.Ok, check.Message);
        Assert.Equal("checked", check.Status);
        Assert.Equal(Fixture.Commit, check.Check!.Commit);
        Assert.Equal(f.Product.ComputedHash, check.Check.Expected);
        Assert.Equal(EstateService.Version, check.Check.ClientBuild);
        Assert.Equal(EstateService.Version, check.Check.RuntimeBuild);
        Assert.Empty(check.Check.Objections);
        Assert.True(check.Check.BasisBytes > 0);
        Assert.Null(check.Operation);
        Assert.Null(check.BasisEvidence);
        Assert.Equal(0, signatures);
        Assert.Equal(0, f.Provider.Calls);
        Assert.Equal(estateBefore, BytesOf(f.Records.Estate.Root));
        Assert.Equal(liveBefore, BytesOf(live));

        ReleaseResponse submitted = f.Api.ReleaseSubmit(f.Request);
        Assert.True(submitted.Ok, submitted.Message);
        Assert.True(signatures > 0);
        Assert.Equal(1, f.Provider.Calls);
        Assert.Equal(check.Check.BasisBytes, f.Api.Session.Objects.Read(Assert.Single(submitted.BasisEvidence!))!.LongLength);
    }

    [Fact]
    public void CheckAggregatesSetupDocumentsPoliciesRevisionBuildAndCloneObjectionsWithoutSigning()
    {
        using var f = new Fixture();
        f.Duty();
        f.Clock.Now = f.Due;
        f.Records.Add("living-document", new()
        {
            ["pathPattern"] = "docs/generated/{month}/{date}-{slug}-{id}.md", ["title"] = "Generated guide", ["kind"] = "generated",
            ["generator"] = new JsonObject { ["id"] = "example.documents/uninstalled", ["inputs"] = new JsonArray("format=1", "audience=Internal", "selection=all-revisions") },
            ["source"] = "estate-file", ["triggers"] = new JsonArray(), ["checks"] = new JsonArray("matches-generator"), ["summary"] = "Required fixture verification.",
        });
        f.Api.Providers.Register(new CheckedSource(false, new string('f', 40)));
        f.Api.BeforeSigningRecord = () => Assert.Fail("A refused check or submission must not sign.");
        ReleaseSubmitRequest request = f.Request with { Expected = "stale", Provider = "uninstalled", ClientBuild = "unknown" };
        var before = BytesOf(f.Records.Estate.Root);

        ReleaseResponse check = f.Api.ReleaseCheck(request);
        ReleaseResponse submit = f.Api.ReleaseSubmit(request);

        Assert.False(check.Ok);
        Assert.False(submit.Ok);
        string[] codes = check.Check!.Objections.Select(o => o.Code).ToArray();
        foreach (string code in new[] { "release.setup", "document.release-hold", "policy.unmet", "release.expected", "release.client-build", "release.clone-dirty", "release.default-head" })
            Assert.Contains(code, codes);
        Assert.All(check.Check.Objections, o => Assert.False(string.IsNullOrWhiteSpace(o.NextAction)));
        Assert.Equal(check.Problem!.Findings, submit.Problem!.Findings);
        Assert.Equal(before, BytesOf(f.Records.Estate.Root));
        Assert.Equal(0, f.Provider.Calls);
    }

    [Theory]
    [InlineData("typeset-v12")]
    [InlineData(null)]
    public void BookAdmissionDoesNotRequireAGitRevisionOrClone(string? revision)
    {
        using var f = new Fixture();
        var provider = new BookReleaseProvider(() => f.Clock.Now);
        f.Api.Providers.Register(provider);
        f.Api.Providers.Register(new UnexpectedGitSource());
        JsonObject productBody = Fixture.ProductBody("anthology");
        productBody["release"] = new JsonObject
        {
            ["destination"] = new JsonObject
            {
                ["provider"] = provider.Provider,
                ["settings"] = new JsonObject { ["catalog"] = "trade-paperback" },
            },
        };
        RecordEnvelope product = f.Records.Add("product", productBody);
        ReleaseSubmitRequest request = f.Request with
        {
            Product = product.Id, Repository = null, Expected = product.ComputedHash, Commit = revision,
        };

        ReleaseResponse check = f.Api.ReleaseCheck(request);

        Assert.True(check.Ok, check.Message);
        Assert.Empty(check.Check!.Objections);
        Assert.Equal(revision, check.Check.Commit);
        Assert.Empty(provider.Dispatches);

        ReleaseResponse submitted = f.Api.ReleaseSubmit(request);
        Assert.True(submitted.Ok, submitted.Message);
        Assert.Equal(revision, Assert.Single(provider.Dispatches).ExpectedCommit);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SubmissionJudgesTheDecodedBuildPinOnlyInTheReleaseClone(bool escaped)
    {
        using var f = new Fixture();
        string pin = string.Concat("aB", new string('c', 38));
        string normalized = pin.ToLowerInvariant();
        string value = escaped ? @"\u0061" + pin[1..] : pin;
        const string directory = "docs/releases/1.0.0", manifestPath = directory + "/manifest.json";
        byte[] manifest = Encoding.UTF8.GetBytes($$"""
            {
              "commit": "{{value}}"
            }
            """);
        byte[] guide = Encoding.UTF8.GetBytes($"# Guide\n\nThe estate kept {pin}.\n");
        RecordEnvelope secondary = f.Records.Add("resource", new JsonObject
        {
            ["kind"] = "repository", ["name"] = "Archive source", ["role"] = "Release fixture source.",
            ["location"] = new JsonObject { ["github"] = "Example/archive" }, ["visibility"] = "public",
        });
        string other = Path.Combine(f.Records.Estate.Root, "archive-clone");
        RepositoryClones.Register(f.Api.Session.Manifest.Estate, secondary.Id, other);
        bool primaryPublishesPin = false;
        var primaryRequests = new List<string>();
        var otherRequests = new List<string>();
        CommitPublications Publications(string path, IReadOnlyCollection<string> commits)
        {
            bool release = path != other;
            (release ? primaryRequests : otherRequests).AddRange(commits);
            return new(release ? "https://github.com/Example/widget.git" : "https://github.com/Example/archive.git",
                commits.ToDictionary(id => id, id => !release || primaryPublishesPin ? CommitPublication.Published : CommitPublication.Absent,
                    StringComparer.Ordinal));
        }

        ReleaseGateSource.Prepare(f.Api, "Example/widget", Fixture.Commit, trees: path => path == directory
            ? [new(manifestPath, manifest), new(directory + "/guide.md", guide)]
            : [], publications: Publications);

        ReleaseResponse check = f.Api.ReleaseCheck(f.Request);
        ReleaseResponse submit = f.Api.ReleaseSubmit(f.Request);

        Assert.False(check.Ok);
        Assert.False(submit.Ok);
        ReleaseObjection objection = Assert.Single(check.Check!.Objections);
        Assert.Equal("release.documentation-commit", objection.Code);
        Assert.Equal(manifestPath, objection.Location);
        Assert.Contains("Line 2", objection.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(normalized, objection.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(check.Problem!.Findings, submit.Problem!.Findings);
        Assert.Equal(0, f.Provider.Calls);
        Assert.Empty(f.Api.Session.Read().OfType("operation"));
        Assert.NotEmpty(primaryRequests);
        Assert.NotEmpty(otherRequests);
        Assert.All(primaryRequests.Concat(otherRequests), id => Assert.Equal(normalized, id));

        primaryPublishesPin = true;
        ReleaseResponse passed = f.Api.ReleaseCheck(f.Request);
        Assert.True(passed.Ok, passed.Message);
    }

    // FIX-208 review round 6: submission reads committed files through the same judgment as the documentation commands.
    [Theory]
    [InlineData("spaced-link")]
    [InlineData("utf-16")]
    [InlineData("unmarked-utf-16")]
    public void SubmissionJudgesASpacedLinkAndEncodedGuidesThroughTheSharedJudgment(string input)
    {
        using var f = new Fixture();
        string id = string.Concat("aB", new string('d', 38));
        const string directory = "docs/releases/1.0.0", guidePath = directory + "/guide.md";
        byte[] guide = input switch
        {
            "spaced-link" => Encoding.UTF8.GetBytes($"# Guide\n\n[Elsewhere]( https://github.com/example/foreign/tree/(old)){id}\n"),
            "utf-16" => [.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes($"# Guide\n\nThis copy names {id}.\n")],
            _ => Encoding.Unicode.GetBytes($"# Guide\n\nThis copy names {id}.\n"),
        };
        ReleaseGateSource.Prepare(f.Api, "Example/widget", Fixture.Commit, trees: path => path == directory ? [new(guidePath, guide)] : [],
            publications: (_, commits) => new("https://github.com/Example/widget.git",
                commits.ToDictionary(commit => commit, _ => CommitPublication.Absent, StringComparer.Ordinal)));

        ReleaseResponse check = f.Api.ReleaseCheck(f.Request);

        Assert.False(check.Ok);
        ReleaseObjection objection = Assert.Single(check.Check!.Objections);
        Assert.Equal("release.documentation-commit", objection.Code);
        Assert.Equal(guidePath, objection.Location);
        Assert.Contains(input == "unmarked-utf-16" ? "could not be decoded" : "Line 3 names a forty-digit id", objection.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(id, objection.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, f.Provider.Calls);
    }

    public static TheoryData<string> UnreachableDocumentationLinkInputs =>
        [.. DocumentationLinkCases.ReviewCases(Fixture.Commit).Select(input => input.Name)];

    [Theory]
    [MemberData(nameof(UnreachableDocumentationLinkInputs))]
    public void SubmissionJudgesAnUnreachableCommitOutsideAValidRepositoryLink(string input)
    {
        using var f = new Fixture();
        string id = string.Concat("aB", new string('d', 38));
        string normalized = id.ToLowerInvariant();
        var (_, text, line) = DocumentationLinkCases.ReviewCases(id).Single(example => example.Name == input);
        const string directory = "docs/releases/1.0.0", readmePath = directory + "/README.md";
        byte[] readme = Encoding.UTF8.GetBytes(text + $"\n\n[Foreign commit](https://github.com/other/repo/commit/{id})\n");
        ReleaseGateSource.Prepare(f.Api, "Example/widget", Fixture.Commit, trees: path => path == directory ? [new(readmePath, readme)] : [],
            publications: (_, commits) => new("https://github.com/Example/widget.git",
                commits.ToDictionary(commit => commit, commit => commit == normalized ? CommitPublication.Unpublished : CommitPublication.Published,
                    StringComparer.Ordinal)));
        f.Api.BeforeSigningRecord = () => Assert.Fail("A refused submission must not sign.");

        ReleaseResponse check = f.Api.ReleaseCheck(f.Request);

        Assert.False(check.Ok, check.Message);
        ReleaseObjection objection = Assert.Single(check.Check!.Objections);
        Assert.Equal("release.documentation-commit", objection.Code);
        Assert.Equal(readmePath, objection.Location);
        Assert.StartsWith($"Line {line} names commit {normalized}, which no remote-tracking branch or tag", objection.Message, StringComparison.Ordinal);

        ReleaseResponse submitted = f.Api.ReleaseSubmit(f.Request);

        Assert.False(submitted.Ok);
        Assert.Equal(check.Problem!.Findings, submitted.Problem!.Findings);
        Assert.Equal(0, f.Provider.Calls);
        Assert.Empty(f.Api.Session.Read().OfType("operation"));
    }

    [Fact]
    public void MissingSigningDeviceAndAuthorityAreReportedWithoutPresenceOrAnIntent()
    {
        using var f = new Fixture();
        f.Api.BeforeSigningRecord = () => Assert.Fail("Preflight never enters the signing boundary.");
        ReleaseResponse check = f.Api.ReleaseCheck(f.Request with { By = f.Records.Estate.BuilderId });
        Assert.False(check.Ok);
        Assert.Contains(check.Check!.Objections, o => o.Code == "release.signature");
        Assert.Contains(check.Check.Objections, o => o.Code.Contains("authority", StringComparison.Ordinal) || o.Code.Contains("author", StringComparison.Ordinal));
        Assert.Empty(f.Api.Session.Read().OfType("operation"));
        Assert.Equal(0, f.Provider.Calls);
    }

    [Fact]
    public void AClockBeforeTheSelectedDevicesAdmissionRefusesWithoutSigning()
    {
        using var f = new Fixture();
        EstateModel model = f.Api.Session.Read();
        RecordEnvelope device = Assert.Single(model.Current("device"), d => EstateModel.BodyString(d, "name") == "Fixture release writer");
        RecordEnvelope admission = Assert.Single(model.About(device.Id, "admission"));
        f.Clock.Now = admission.AtTime.AddSeconds(-1);
        f.Api.BeforeSigningRecord = () => Assert.Fail("The device's recorded admission time can be checked without signing.");
        var before = BytesOf(f.Records.Estate.Root);

        ReleaseResponse check = f.Api.ReleaseCheck(f.Request);
        ReleaseResponse submit = f.Api.ReleaseSubmit(f.Request);

        Assert.False(check.Ok);
        Assert.Contains(check.Check!.Objections, o => o.Code == "signature.before-admission");
        Assert.Equal(check.Problem!.Findings, submit.Problem!.Findings);
        Assert.Equal(before, BytesOf(f.Records.Estate.Root));
        Assert.Equal(0, f.Provider.Calls);
    }

    [Fact]
    public void TheSignedIntentSizeIsCheckedBeforeSigningOrRetainingItsBasis()
    {
        using var f = new Fixture();
        Assert.True(f.Api.ReleaseSubmit(f.Request).Ok);
        RecordEnvelope intent = Assert.Single(f.Api.Session.Read().OfType("operation"), r => r.Supersedes is null);
        int signedBytes = File.ReadAllBytes(Path.Combine(f.Records.Estate.Root, intent.ExpectedPath)).Length;
        JsonObject unsigned = JsonNode.Parse(File.ReadAllBytes(Path.Combine(f.Records.Estate.Root, intent.ExpectedPath)))!.AsObject();
        Assert.True(unsigned.Remove("signatures"));
        int unsignedBytes = CanonicalJson.SerializePrettyUtf8(JsonSerializer.SerializeToElement(unsigned)).Length;
        int originalWorkflow = intent.Body.GetProperty("target").GetProperty("workflow").GetString()!.Length;
        int padding = checked((int)(EstateLayout.MaxFileBytes - signedBytes) / 2 + originalWorkflow + 1);
        Assert.True(unsignedBytes + 2 * (padding - originalWorkflow) <= EstateLayout.MaxFileBytes);
        Assert.True(signedBytes + 2 * (padding - originalWorkflow) > EstateLayout.MaxFileBytes);
        ReleaseSubmitRequest request = f.Request with { Version = "1.0.1", Workflow = new string('x', padding) };
        f.Api.BeforeSigningRecord = () => Assert.Fail("The signed envelope's fixed overhead must be measured before signing.");
        var before = BytesOf(f.Records.Estate.Root);

        ReleaseResponse check = f.Api.ReleaseCheck(request);
        ReleaseResponse submit = f.Api.ReleaseSubmit(request);

        Assert.False(check.Ok);
        Assert.Contains(check.Check!.Objections, o => o.Code == "layout.size" && o.Location == "release-intent");
        Assert.Equal(check.Problem!.Findings, submit.Problem!.Findings);
        Assert.Equal(before, BytesOf(f.Records.Estate.Root));
        Assert.Equal(1, f.Provider.Calls);
    }

    [Fact]
    public void APassingCheckDoesNotAuthorizeSubmissionAfterTheProductChanges()
    {
        using var f = new Fixture();
        ReleaseSubmitRequest request = f.Request;
        Assert.True(f.Api.ReleaseCheck(request).Ok);
        f.Records.Add("product", Fixture.ProductBody("widget"), supersedes: f.Product.Id);
        ReleaseResponse refused = f.Api.ReleaseSubmit(request);
        Assert.False(refused.Ok);
        Assert.Contains(refused.Problem!.Findings, o => o.Code == "release.product");
        Assert.Empty(f.Api.Session.Read().OfType("operation"));
        Assert.Equal(0, f.Provider.Calls);
    }

    [Theory]
    [InlineData("prepared", "dirty", "release.clone-dirty")]
    [InlineData("before-dispatch", "dirty", "release.clone-dirty")]
    [InlineData("prepared", "head", "release.default-head")]
    [InlineData("before-dispatch", "head", "release.default-head")]
    public void ChangedSourcePreconditionsAreRecheckedBeforeIntentAndDispatch(string boundary, string change, string code)
    {
        using var f = new Fixture();
        Assert.True(f.Api.ReleaseCheck(f.Request).Ok);
        f.Api.ReleaseBoundary = stage =>
        {
            if (stage == boundary) f.Api.Providers.Register(new CheckedSource(change != "dirty", change == "head" ? new string('f', 40) : Fixture.Commit));
        };

        ReleaseResponse response = f.Api.ReleaseSubmit(f.Request);

        Assert.False(response.Ok);
        Assert.Contains(response.Problem!.Findings, finding => finding.Code == code);
        Assert.Equal(0, f.Provider.Calls);
        if (boundary == "prepared") Assert.Empty(f.Api.Session.Read().OfType("operation"));
        else Assert.Equal("canceled", EstateModel.BodyString(Assert.Single(f.Api.Session.Read().Current("operation")), "status"));
    }

    [Fact]
    public void AnUnresolvedIdentityIsReportedWithoutSigningOrRewritingItsOriginalIntent()
    {
        using var f = new Fixture();
        Assert.True(f.Api.ReleaseSubmit(f.Request).Ok);
        var before = BytesOf(f.Records.Estate.Root);
        f.Api.BeforeSigningRecord = () => Assert.Fail("An unresolved identity must be inspected without signing.");

        ReleaseResponse check = f.Api.ReleaseCheck(f.Request);
        ReleaseResponse submit = f.Api.ReleaseSubmit(f.Request);

        Assert.False(check.Ok);
        Assert.Contains(check.Check!.Objections, o => o.Code == "release.identity");
        Assert.Equal(check.Problem!.Findings, submit.Problem!.Findings);
        Assert.Equal(before, BytesOf(f.Records.Estate.Root));
        Assert.Equal(1, f.Provider.Calls);
    }

    [Fact]
    public void ExistingRecordSignatureFindingsRemainObjections()
    {
        using var f = new Fixture();
        RecordEnvelope policy = f.Duty();
        string path = Path.Combine(f.Records.Estate.Root, policy.ExpectedPath);
        JsonObject envelope = JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
        envelope["signatures"] = new JsonArray();
        File.WriteAllBytes(path, CanonicalJson.SerializePrettyUtf8(JsonSerializer.SerializeToElement(envelope)));
        var before = BytesOf(f.Records.Estate.Root);

        ReleaseResponse check = f.Api.ReleaseCheck(f.Request);
        ReleaseResponse submit = f.Api.ReleaseSubmit(f.Request);

        Assert.False(check.Ok);
        Assert.Contains(check.Check!.Objections, o => o.Code == "signature.required" && o.Location == policy.ExpectedPath);
        Assert.Equal(check.Problem!.Findings, submit.Problem!.Findings);
        Assert.Equal(before, BytesOf(f.Records.Estate.Root));
        Assert.Equal(0, f.Provider.Calls);
    }

    [Fact]
    public void OversizedSourceObjectsAreReportedBeforeAnyBasisObjectIsRetained()
    {
        using var f = new Fixture();
        f.Records.Estate.WriteFile("docs/large.md", new string('x', checked((int)EstateLayout.MaxObjectBytes + 1)));
        var before = BytesOf(f.Records.Estate.Root);
        ReleaseResponse check = f.Api.ReleaseCheck(f.Request);
        ReleaseResponse submit = f.Api.ReleaseSubmit(f.Request);
        Assert.False(check.Ok);
        Assert.False(submit.Ok);
        Assert.Contains(check.Check!.Objections, o => o.Code == "release.basis-file-size");
        Assert.Equal(check.Problem!.Findings, submit.Problem!.Findings);
        Assert.Empty(f.Api.Session.Objects.List());
        Assert.Equal(before, BytesOf(f.Records.Estate.Root));
        Assert.Equal(0, f.Provider.Calls);
    }

    [Fact]
    public async Task ReadOnlyMcpAndSyncAsyncSdkCarryTheExactCheckAndNeverUseTheSubmitRoute()
    {
        using var f = new Fixture();
        f.Duty();
        f.Clock.Now = f.Due;
        f.Api.BeforeSigningRecord = () => Assert.Fail("No client may sign a check.");
        var before = BytesOf(f.Records.Estate.Root);
        ReleaseResponse expected = f.Api.ReleaseCheck(f.Request);
        var registry = new ToolRegistry(f.Api, null);
        ToolDefinition tool = Assert.Single(registry.Visible(), t => t.Name == "release_submit_check");
        Assert.False(tool.Writes);
        ToolCallResult result = await registry.CallAsync(tool.Name, JsonSerializer.SerializeToNode(f.Request, ProtocolJson.Options)!.AsObject(), TestContext.Current.CancellationToken);
        Assert.True(result.IsError);
        Assert.Equal(JsonSerializer.Serialize(expected, ProtocolJson.Options), result.Text);
        using var client = new VericairnClient(new HttpClient(new CheckHandler(f.Api, f.Request)) { BaseAddress = new Uri("http://fixture.invalid") });
        Assert.Equal(JsonSerializer.Serialize(expected, ProtocolJson.Options), JsonSerializer.Serialize(client.ReleaseCheck(f.Request), ProtocolJson.Options));
        Assert.Equal(JsonSerializer.Serialize(expected, ProtocolJson.Options), JsonSerializer.Serialize(await client.ReleaseCheckAsync(f.Request, TestContext.Current.CancellationToken), ProtocolJson.Options));
        Assert.Equal(before, BytesOf(f.Records.Estate.Root));
        Assert.Equal(0, f.Provider.Calls);
    }

    private static KeyValuePair<string, string>[] BytesOf(string root) => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Select(path => new KeyValuePair<string, string>(Path.GetRelativePath(root, path), SharedFileHash.Sha256(path))).OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();

    private sealed class BookReleaseProvider(Func<DateTimeOffset> now) : IReleaseProvider
    {
        internal List<DispatchRequest> Dispatches { get; } = [];
        public string Provider => "book-releases";
        public ProviderDescriptor Descriptor { get; } = new("book-release-fixture", IReleaseProvider.Contract, "implemented", [], [],
            [new ProviderSetting("catalog", "The edition's catalog.", true)], "catalog");
        public DispatchReceipt Dispatch(DispatchRequest request)
        {
            Dispatches.Add(request);
            return new("typesetting-run", "https://books.example.invalid/jobs/typesetting-run", "Typesetting is queued.", RecordParser.FormatTimestamp(now()));
        }
        public RunObservation? ObserveRun(string destination, string runId) => throw new InvalidOperationException("Unexpected observation.");
        public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings) => throw new InvalidOperationException("Unexpected observation.");
        public string ManualPublicationCommand(string destination, string tag) => throw new InvalidOperationException("Unexpected publication.");
    }

    private sealed class UnexpectedGitSource : ISourceAdapter
    {
        public ProviderDescriptor Descriptor { get; } = new("unused-source", ISourceAdapter.Contract, "implemented", [], []);
        public bool IsRepository(string path) => throw new InvalidOperationException("A book does not require a Git repository.");
        public RepositoryObservation Inspect(string path) => throw new InvalidOperationException("A book does not require Git inspection.");
        public ReleaseSourceObservation? InspectRelease(string path) => throw new InvalidOperationException("A book does not require a default Git branch.");
    }

    private sealed class CheckedSource(bool clean, string head) : ISourceAdapter
    {
        public ProviderDescriptor Descriptor { get; } = new("fixture-source", ISourceAdapter.Contract, "implemented", [], []);
        public bool IsRepository(string path) => true;
        public RepositoryObservation Inspect(string path) => throw new InvalidOperationException("Unexpected source inspection.");
        public ReleaseSourceObservation? InspectRelease(string path) => new(clean, "main", head);
    }

    private sealed class LargeInventory : IPolicyRepositorySource
    {
        private readonly ImmutableArray<PolicyFile> files = [.. Enumerable.Range(0, 40000).Select(i =>
            new PolicyFile("docs/" + new string('a', 180) + "/file-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".md", ContentHash.Sha256([]), []))];
        public PolicyRepository Read(EstateModel model, RecordEnvelope repository, string? commit) => new(repository.Id, commit!, PolicyBasis.RepositoryContract, true, files);
    }

    private sealed class CheckHandler(EstateService service, ReleaseSubmitRequest expected) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/v1/releases/check", request.RequestUri!.AbsolutePath);
            var submitted = await request.Content!.ReadFromJsonAsync<ReleaseSubmitRequest>(ProtocolJson.Options, cancellationToken);
            Assert.Equal(expected, submitted);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(service.ReleaseCheck(submitted!), options: ProtocolJson.Options) };
        }
    }
}
