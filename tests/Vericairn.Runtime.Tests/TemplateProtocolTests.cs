// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Mcp;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;
using Vericairn.Sdk;

namespace Vericairn.Runtime.Tests;

public sealed class TemplateProtocolTests
{
    private static readonly string[] BriefParameters = ["commit", "id", "maxBytes", "section"];

    [Fact]
    public async Task PresentationMcpToolOnlyReadsAndCatchesLostRequiredContent()
    {
        using var estate = new TestEstate(3);
        var (result, _) = PresentationTemplateServiceTests.Source(estate);
        var definition = Vericairn.Records.Templates.PresentationTemplates.Definitions.Single(d => d.Id == Vericairn.Records.Templates.PresentationTemplates.Communication);
        PresentationTemplateTests.Adopt(estate, definition);
        using EstateService service = EstateService.Open(estate.Root);
        var registry = new ToolRegistry(service, estate.BuilderId);
        Assert.False(registry.Visible().Single(t => t.Name == "template_render").Writes);
        Assert.False(registry.All.Single(t => t.Name == "template_render").Writes);
        int count = service.Session.Load().Records.Count;
        var request = PresentationTemplateServiceTests.Request(estate, definition, result, "short");
        ToolCallResult prepared = await registry.CallAsync("template_render", new JsonObject { ["request"] = JsonSerializer.SerializeToNode(request, ProtocolJson.Options) }, TestContext.Current.CancellationToken);
        Assert.False(prepared.IsError, prepared.Text);
        TemplateRenderResponse rendered = JsonSerializer.Deserialize<TemplateRenderResponse>(prepared.Text, ProtocolJson.Options)!;
        Assert.Equal(definition.Hash, rendered.Use!.Template.Hash);
        Assert.All(rendered.Checks, c => Assert.Equal("passed", c.Outcome));
        ToolCallResult failed = await registry.CallAsync("template_render", new JsonObject
        {
            ["request"] = JsonSerializer.SerializeToNode(request with { Candidate = rendered.Text!.Replace(result.ComputedHash, "missing", StringComparison.Ordinal) }, ProtocolJson.Options),
        }, TestContext.Current.CancellationToken);
        Assert.True(failed.IsError);
        Assert.Equal("failed-check", JsonSerializer.Deserialize<TemplateRenderResponse>(failed.Text, ProtocolJson.Options)!.Problem!.Code);
        Assert.Equal(count, service.Session.Load().Records.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PresentationMcpRefusesAnOutsideSubjectInAnUnlaunchedSession(bool withPin)
    {
        using var estate = new TestEstate(3);
        (RecordEnvelope result, _) = PresentationTemplateServiceTests.Source(estate);
        TemplateRenderRequest request = CommunicationRequest(estate, result);
        using EstateService service = EstateService.Open(estate.Root);
        using IDisposable scope = service.ForMcpRequest();
        if (withPin) request = request with { ContextPins = [RecordPin(estate, result)] };

        TemplateRenderResponse response = await RenderMcp(service, estate.BuilderId, request);

        Assert.Equal("mcp.exposure", response.Problem?.Code);
        Assert.Null(response.Text);
        Assert.Null(response.Use);
    }

    [Fact]
    public async Task PresentationMcpNamesWithheldAncestryAndPinnedReferencesWithoutTheirOriginals()
    {
        using var estate = new TestEstate(3);
        (RecordEnvelope result, _) = PresentationTemplateServiceTests.Source(estate);
        RecordEnvelope other = TemplateFixture.Attempt(estate);
        RecordEnvelope review = OperatorReview(estate, result, other);
        TemplateRenderRequest request = CommunicationRequest(estate, review);
        using EstateService service = EstateService.Open(estate.Root);
        using IDisposable scope = service.ForMcpRequest();

        TemplateRenderResponse response = await RenderMcp(service, estate.BuilderId, request);

        Assert.Null(response.Problem);
        Assert.Contains("The operator asks for more checks.", response.Text, StringComparison.Ordinal);
        Assert.Contains(Convert.ToBase64String(Original(estate, review)), response.Text, StringComparison.Ordinal);
        var sections = TemplateSections.Read(response.Text!, PresentationTemplates.Definitions.Single(d => d.Id == request.Template.Id).Elements);
        foreach (RecordEnvelope withheld in new[] { result, other })
        {
            Assert.Contains(withheld.Id, sections["withheld"].Content, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToBase64String(Original(estate, withheld)), response.Text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PresentationMcpChecksExactPinsAndAccountsAnAdmittedRunsReads(bool sends)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        EstateService service = run.Service;
        TestEstate estate = run.Estate;
        string device = RunEstate.Ok(service.DeviceCreate(new(estate.BuilderId, "Fixture run device", "file") { Purpose = "run" })).Id;
        RunEstate.Ok(service.DeviceAdmit(new(device, estate.OperatorId, "Admit the fixture run device.")));
        var admitted = RunEstate.WithFixtureKeysOffWorker(
            () => RunAdmissionServiceTests.Prepare(run, RunAdmissionServiceTests.Admission(run, new object())), run.OperatorDevice);
        (RecordEnvelope result, _) = PresentationTemplateServiceTests.Source(estate);
        TemplateRenderRequest request = CommunicationRequest(estate, result);
        EstateModel model = estate.Load();
        RecordEnvelope attempt = model.ById[result.Subject!.Id];
        RecordEnvelope privateSource = model.ById[run.Resource];
        RecordEnvelope intent = model.ById[admitted.Run];
        estate.SetClock(intent.AtTime);
        RecordEnvelope review = OperatorReview(estate, result, privateSource);
        if (sends)
        {
            // No sending harness is launched. Exercise the serving boundary with the fixture's admitted run and device.
            var body = JsonNode.Parse(intent.Body.GetRawText())!.AsObject();
            JsonNode exposure = body["execution"]!["exposure"]!;
            exposure["facts"] = new JsonArray(
                new JsonObject { ["kind"] = "holds", ["name"] = "Fixture custody", ["source"] = "Fixture intent", ["state"] = "present", ["unprobed"] = false },
                new JsonObject { ["kind"] = "sends", ["name"] = "Fixture sends", ["source"] = "Fixture intent", ["state"] = "present", ["unprobed"] = false });
            exposure["listedDevices"] = new JsonArray();
            Assert.Empty(intent.Signatures);
            AuthoredRecord revised = RecordAuthor.Create(new(intent.Type, intent.By, RunEstate.Json(body.ToJsonString()),
                intent.Subject, intent.Supersedes, intent.AtTime, intent.Id, 3));
            File.WriteAllBytes(Path.Combine(estate.Root, intent.ExpectedPath), revised.Bytes);
        }
        using IDisposable scope = Assert.IsAssignableFrom<IDisposable>(
            service.ForRunMcp(File.ReadAllText(RunMcpBinding.TicketFile(admitted.Directory))));
        TemplateFixture.AssertValid(estate);

        // An exact record reference and a context pin for a different record both leave the subject withheld.
        TemplateRenderResponse withoutPin = await RenderMcp(service, estate.BuilderId, request with { ContextPins = [RecordPin(estate, attempt)] });
        Assert.True(withoutPin.Problem?.Code == "mcp.exposure", withoutPin.Problem?.Message);
        Assert.Null(withoutPin.Text);
        Assert.False(ObservedMcpWrites.HasRead(admitted.Directory));

        TemplateRenderResponse withPin = await RenderMcp(service, estate.BuilderId, request with { ContextPins = [RecordPin(estate, result)] });
        if (sends)
        {
            Assert.Equal("mcp.exposure", withPin.Problem?.Code);
            Assert.Contains("can send and holds private material", withPin.Problem?.Message, StringComparison.Ordinal);
            Assert.Null(withPin.Text);
            Assert.False(ObservedMcpWrites.HasRead(admitted.Directory));
            return;
        }

        Assert.Null(withPin.Problem);
        Assert.Contains("The implementation is ready", withPin.Text, StringComparison.Ordinal);
        Assert.Contains(Convert.ToBase64String(Original(estate, result)), withPin.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(Original(estate, attempt)), withPin.Text, StringComparison.Ordinal);
        Assert.True(ObservedMcpWrites.HasRead(admitted.Directory));
        TemplateRenderResponse both = await RenderMcp(service, estate.BuilderId,
            request with { ContextPins = [RecordPin(estate, result), RecordPin(estate, attempt)] });
        Assert.Null(both.Problem);
        Assert.Contains(Convert.ToBase64String(Original(estate, attempt)), both.Text, StringComparison.Ordinal);

        Assert.False(ObservedMcpWrites.HasHeld(admitted.Directory));
        TemplateRenderResponse privateView = await RenderMcp(service, estate.BuilderId,
            request with { Subject = new(review.Type, review.Id, review.ComputedHash) });
        Assert.Null(privateView.Problem);
        Assert.Contains(Convert.ToBase64String(Original(estate, privateSource)), privateView.Text, StringComparison.Ordinal);
        Assert.True(ObservedMcpWrites.HasHeld(admitted.Directory));
    }

    private static RecordEnvelope OperatorReview(TestEstate estate, RecordEnvelope result, RecordEnvelope source) =>
        estate.Add("review", estate.OperatorId, new JsonObject
        {
            ["independence"] = "operator", ["outcome"] = "findings", ["summary"] = "The operator asks for more checks.",
            ["findings"] = new JsonArray(), ["read"] = new JsonArray(TemplateFixture.Reference(source)),
        }.ToJsonString(), result.Reference);

    private static TemplateRenderRequest CommunicationRequest(TestEstate estate, RecordEnvelope subject)
    {
        TemplateDefinition definition = PresentationTemplates.Definitions.Single(d => d.Id == PresentationTemplates.Communication);
        PresentationTemplateTests.Adopt(estate, definition);
        return PresentationTemplateServiceTests.Request(estate, definition, subject, "short");
    }

    private static async Task<TemplateRenderResponse> RenderMcp(EstateService service, string principal, TemplateRenderRequest request)
    {
        var registry = new ToolRegistry(service, principal);
        ToolCallResult result = await registry.CallAsync("template_render",
            new JsonObject { ["request"] = JsonSerializer.SerializeToNode(request, ProtocolJson.Options) }, TestContext.Current.CancellationToken);
        var response = JsonSerializer.Deserialize<TemplateRenderResponse>(result.Text, ProtocolJson.Options)!;
        Assert.Equal(response.Problem is not null, result.IsError);
        return response;
    }

    private static byte[] Original(TestEstate estate, RecordEnvelope record) => File.ReadAllBytes(Path.Combine(estate.Root, record.ExpectedPath));

    private static string RecordPin(TestEstate estate, RecordEnvelope record) => ContextRetrieval.Pin(
        ContextAssembly.Record(record, new RecordFile(record.ExpectedPath, Original(estate, record)), true, "").Identity, estate.Estate.Id);

    [Fact]
    public void ATemplateRequestWithoutContextPinsKeepsTheExistingWireShape()
    {
        using var estate = new TestEstate(3);
        (RecordEnvelope result, _) = PresentationTemplateServiceTests.Source(estate);
        TemplateRenderRequest request = CommunicationRequest(estate, result);

        Assert.False(JsonSerializer.SerializeToElement(request, ProtocolJson.Options).TryGetProperty("contextPins", out _));
        string pin = RecordPin(estate, result);
        JsonElement pinned = JsonSerializer.SerializeToElement(request with { ContextPins = [pin] }, ProtocolJson.Options);
        Assert.Equal(pin, pinned.GetProperty("contextPins")[0].GetString());
    }

    [Fact]
    public void EveryAddedInterfaceMemberHasADefaultAndOpenApiDescribesEveryContractProperty()
    {
        foreach (string name in new[] { "Templates", "DocumentSections", "SectionBrief", "DocumentNew", "TemplateRender", "DocumentAdopt" })
        {
            Assert.False(typeof(IEstateApi).GetMethod(name)!.IsAbstract);
            Assert.False(typeof(IEstateApi).GetMethod(name + "Async")!.IsAbstract);
        }
        Assert.Single(typeof(DocumentReviewRequest).GetConstructors(), c => c.GetParameters().Length == 6);
        Assert.Single(typeof(DocumentPinRequest).GetConstructors(), c => c.GetParameters().Length == 5);
        Assert.False(typeof(IDocumentGenerator).GetMethod("GenerateRegion")!.IsAbstract);
        using JsonDocument document = JsonDocument.Parse(OpenApiDocument.Json);
        foreach ((string method, string path, string response) in new[]
        {
            ("GET", "/v1/templates", "TemplatesResponse"), ("GET", "/v1/documents/{id}/sections", "DocumentSectionsResponse"),
            ("GET", "/v1/documents/{id}/sections/{section}/brief", "SectionBriefResponse"), ("POST", "/v1/documents/new", "DocumentNewResponse"),
            ("POST", "/v1/templates/render", "TemplateRenderResponse"),
            ("POST", "/v1/documents/adopt", "DocumentAdoptResponse"),
        })
        {
            Assert.Contains((method, path), OpenApiDocument.Routes);
            JsonElement operation = document.RootElement.GetProperty("paths").GetProperty(path).GetProperty(method.ToLowerInvariant());
            Assert.Equal("#/components/schemas/" + response, operation.GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());
        }
        foreach (Type contract in new[] { typeof(DocumentNewRequest), typeof(DocumentNewResponse), typeof(DocumentAdoptRequest), typeof(DocumentAdoptResponse), typeof(TemplatesResponse), typeof(TemplateDto), typeof(TemplatePinDto),
            typeof(TemplateRecordReference), typeof(TemplateSourceDto), typeof(TemplateCheckDto), typeof(TemplateSectionDto), typeof(TemplateBriefDto), typeof(DocumentSectionsResponse),
            typeof(SectionBriefResponse), typeof(DocumentSectionReview), typeof(DocumentSectionJudgment), typeof(DocumentReviewRequest), typeof(DocumentPinRequest),
            typeof(TemplateRenderRequest), typeof(TemplateRenderResponse), typeof(PresentationTemplateUse) })
            Assert.Equal(contract.GetProperties().Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name)).Order(),
                document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(contract.Name).GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(BriefParameters, document.RootElement.GetProperty("paths").GetProperty("/v1/documents/{id}/sections/{section}/brief")
            .GetProperty("get").GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("name").GetString()).Order());
    }

    [Fact]
    public async Task SdkAndBoundClientsPreserveExactPinsSectionJudgmentsReceiptsAndCancellation()
    {
        using var handler = new Handler();
        using var client = new VericairnClient(new HttpClient(handler) { BaseAddress = new Uri("https://fixture.invalid") });
        var bound = new CancellationBoundApi(client, TestContext.Current.CancellationToken);
        var request = new DocumentNewRequest("author", new("example/design", "1.0.0", Handler.Hash), "docs/example.md", "Example");
        var review = new DocumentReviewRequest("reviewer", "current", "Read exact evidence.")
        { Sections = [new("answer", "current", "final", [new("meaning", "passed", "Coherent with the sources.", [Handler.Hash])])] };
        foreach (IEstateApi api in new IEstateApi[] { client, bound })
        {
            Assert.Empty(api.Templates().Templates);
            Assert.Empty((await api.TemplatesAsync(TestContext.Current.CancellationToken)).Templates);
            Assert.Empty(api.DocumentSections("docs/a b.md", "commit/one").Sections);
            Assert.Empty((await api.DocumentSectionsAsync("docs/a b.md", "commit/one", TestContext.Current.CancellationToken)).Sections);
            Assert.Null(api.SectionBrief("docs/a b.md", "answer one", 12000, "commit/one").Brief);
            Assert.Null((await api.SectionBriefAsync("docs/a b.md", "answer one", 12000, "commit/one", TestContext.Current.CancellationToken)).Brief);
            Assert.Equal(Handler.Created, api.DocumentNew(request));
            Assert.Equal(Handler.Created, await api.DocumentNewAsync(request, TestContext.Current.CancellationToken));
            Assert.True(api.DocumentReview("instance", review).Ok);
            Assert.True((await api.DocumentReviewAsync("instance", review, TestContext.Current.CancellationToken)).Ok);
        }
        Assert.Equal(20, handler.Paths.Count);
        for (int i = 0; i < handler.Paths.Count; i += 2) Assert.Equal(handler.Paths[i], handler.Paths[i + 1]);
        Assert.Equal("/v1/documents/docs%2Fa%20b.md/sections?commit=commit%2Fone", handler.Paths[2]);
        Assert.Equal("/v1/documents/docs%2Fa%20b.md/sections/answer%20one/brief?maxBytes=12000&commit=commit%2Fone", handler.Paths[4]);
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        ClientCancelledException read = await Assert.ThrowsAsync<ClientCancelledException>(() => client.SectionBriefAsync("instance", "answer", cancellationToken: canceled.Token));
        ClientCancelledException write = await Assert.ThrowsAsync<ClientCancelledException>(() => client.DocumentNewAsync(request, canceled.Token));
        Assert.False(read.OutcomeUnknown); Assert.False(write.OutcomeUnknown);
        Assert.Equal(20, handler.Paths.Count);
    }

    [Fact]
    public async Task McpReadsCarryCompleteEvidenceAndReviewKeepsItsSectionSelection()
    {
        using TestEstate estate = TemplateFixture.RecordedFixture();
        using EstateService service = EstateService.Open(estate.Root);
        var declaration = service.Session.Load().Current("living-document").Single();
        var registry = new ToolRegistry(service, null);
        foreach (string name in new[] { "document_sections", "section_brief" }) Assert.False(registry.All.Single(t => t.Name == name).Writes);
        Assert.Equal("array", registry.All.Single(t => t.Name == "document_review").InputSchema["properties"]!["sections"]!["type"]!.GetValue<string>());
        int count = service.Session.Load().Records.Count;
        ToolCallResult sections = await registry.CallAsync("document_sections", new() { ["document"] = declaration.Id }, TestContext.Current.CancellationToken);
        Assert.False(sections.IsError, sections.Text);
        Assert.Equal(CanonicalJson.Serialize(JsonSerializer.SerializeToElement(service.DocumentSections(declaration.Id), ProtocolJson.Options)), CanonicalJson.Serialize(JsonDocument.Parse(sections.Text).RootElement));
        ToolCallResult brief = await registry.CallAsync("section_brief", new() { ["document"] = declaration.Id, ["section"] = "answer" }, TestContext.Current.CancellationToken);
        Assert.False(brief.IsError, brief.Text);
        TemplateBriefDto package = JsonSerializer.Deserialize<SectionBriefResponse>(brief.Text, ProtocolJson.Options)!.Brief!;
        Assert.Equal(package.Bytes, CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(package, ProtocolJson.Options)).LongLength);
        Assert.Contains(package.Sources, s => s.Kind == "original-record" && s.Content is not null);
        Assert.True((await registry.CallAsync("section_brief", new() { ["document"] = declaration.Id, ["section"] = "answer", ["maxBytes"] = "1" }, TestContext.Current.CancellationToken)).IsError);
        Assert.True((await registry.CallAsync("section_brief", new() { ["document"] = declaration.Id, ["section"] = "answer", ["maxBytes"] = "0" }, TestContext.Current.CancellationToken)).IsError);
        Assert.Equal(count, service.Session.Load().Records.Count);

        // Invoke the registered write adapter against the service; admission visibility has separate coverage.
        ToolDefinition reviewTool = new ToolRegistry(service, estate.OperatorId).All.Single(t => t.Name == "document_review");
        ToolCallResult reviewed = await reviewTool.InvokeAsync(service, new JsonObject
        {
            ["path"] = "docs/example.md", ["outcome"] = "current", ["summary"] = "Read one exact section.",
            ["sections"] = new JsonArray(new JsonObject { ["id"] = "answer", ["outcome"] = "current", ["fidelity"] = "draft" }),
        }, TestContext.Current.CancellationToken);
        Assert.False(reviewed.IsError, reviewed.Text);
        Assert.Equal("reviewed", Assert.Single(service.DocumentSections(declaration.Id).Sections).State);
        Assert.Empty(service.Session.Load().OfType("acceptance"));
    }

    private sealed class Handler : HttpMessageHandler
    {
        internal const string Hash = "sha256:1111111111111111111111111111111111111111111111111111111111111111";
        internal static readonly DocumentNewResponse Created = new(new("records/living-document/instance.json", "instance", Hash), "docs/example.md", Hash);
        internal List<string> Paths { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.PathAndQuery);
            object response;
            if (request.Method == HttpMethod.Post)
            {
                if (request.RequestUri.AbsolutePath == "/v1/documents/new")
                {
                    DocumentNewRequest body = (await request.Content!.ReadFromJsonAsync<DocumentNewRequest>(ProtocolJson.Options, cancellationToken))!;
                    Assert.Equal(Hash, body.Template.Hash); Assert.Equal("docs/example.md", body.Path); response = Created;
                }
                else
                {
                    Assert.Equal("/v1/documents/instance/reviews", request.RequestUri.AbsolutePath);
                    DocumentReviewRequest body = (await request.Content!.ReadFromJsonAsync<DocumentReviewRequest>(ProtocolJson.Options, cancellationToken))!;
                    DocumentSectionReview section = Assert.Single(body.Sections!); Assert.Equal("answer", section.Id); Assert.Equal(Hash, Assert.Single(Assert.Single(section.Judgments!).Evidence));
                    response = WriteOutcome.Success(new("records/document-review/review.json", "review", Hash));
                }
            }
            else
            {
                Assert.Equal(HttpMethod.Get, request.Method); Assert.Null(request.Content);
                response = request.RequestUri.AbsolutePath switch
                {
                    "/v1/templates" => new TemplatesResponse([]),
                    var path when path.EndsWith("/brief", StringComparison.Ordinal) => new SectionBriefResponse(null, new("unavailable", "No fixture section.", [])),
                    _ => new DocumentSectionsResponse("instance", "docs/example.md", []),
                };
            }
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(response, response.GetType(), options: ProtocolJson.Options) };
        }
    }
}
