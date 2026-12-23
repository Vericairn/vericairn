// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;
using static Vericairn.Records.Tests.TemplateFixture;

namespace Vericairn.Runtime.Tests;

public sealed class McpReadViewTests
{
    private const string Outside = "Blue sand is outside-derived.";
    private const string Inside = "The clean work stays visible.";

    [Fact]
    public void OutsideActivityLeavesEstateReportsAndItsOwnWorkBriefReadable()
    {
        using var estate = new RunEstate(recordFormat: 3);
        EstateService service = estate.Service;
        service.EnableEvents(Path.Combine(estate.Scratch, "events"));
        string sessionId = Guid.NewGuid().ToString("N");
        RecordWritten attempt;
        using (service.ForMcpRequest(localSession: sessionId))
            attempt = RunEstate.Ok(service.Attempt(new(estate.Assignment, estate.Estate.BuilderId, "Fixture workspace", Outside)));
        Assert.Contains(Outside, service.Record(attempt.Id)!.Envelope.GetRawText(), StringComparison.Ordinal);

        using (service.ForMcpRequest(localSession: sessionId))
        {
            Assert.Contains(Outside, service.Record(attempt.Id)!.Envelope.GetRawText(), StringComparison.Ordinal);
            Assert.Empty(service.Records("attempt"));
            Assert.Null(service.Context("W-1").Problem);
            BriefResponse brief = Assert.IsType<BriefResponse>(service.BriefContext("W-1"));
            Assert.Null(brief.Problem);
            Assert.Contains("Build the widget", brief.Markdown, StringComparison.Ordinal);
            Assert.DoesNotContain(Outside, brief.Json.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain(Outside, service.Status().Json.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain(Outside, JsonSerializer.Serialize(service.Check(), ProtocolJson.Options), StringComparison.Ordinal);
            Assert.DoesNotContain(Outside, service.Progress().Json.GetRawText(), StringComparison.Ordinal);
            Assert.Null(service.Policies().Problem);
            Assert.Empty(service.Documents());
            EventsResponse events = service.Events(principal: estate.Estate.BuilderId);
            Assert.Null(events.Problem);
            Assert.NotEmpty(events.Cursor);
        }

        using (service.ForMcpRequest(localSession: Guid.NewGuid().ToString("N")))
            Assert.Throws<McpExposureRefusal>(() => service.Record(attempt.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PublishedProgressReadsThroughAWithheldSuccessor(bool withholdAcceptanceReplacement)
    {
        using var estate = new TestEstate(recordFormat: 2);
        RecordEnvelope product = ProgressReportTests.Product(estate);
        (RecordEnvelope order, RecordEnvelope result) = ProgressReportTests.Worked(estate, "W-1", contributor: estate.OperatorId);
        (_, RecordEnvelope other) = ProgressReportTests.Worked(estate, "W-2", contributor: estate.OperatorId);
        const string accept = """{"statement":"Accepted this work.","basis":[],"self":true}""";
        RecordEnvelope acceptance = estate.Add("acceptance", estate.OperatorId, accept, result.Reference);
        RecordEnvelope successor = withholdAcceptanceReplacement
            ? estate.Add("acceptance", estate.OperatorId, accept, other.Reference, supersedes: acceptance.Id)
            : estate.Add("work-order", estate.OperatorId,
                order.Body.GetRawText().Replace("Order W-1", "Revised order", StringComparison.Ordinal), supersedes: order.Id);
        ProgressReportTests.Publish(estate, product, "0.1.0", new string('a', 40));

        EstateModel model = estate.Load();
        Assert.False(model.Findings.HasErrors, string.Join("\n", model.Findings));
        using EstateService service = EstateService.Open(estate.Root);
        Assert.True(service.Record(successor.Id)!.Current);
        service.Session.Live.SetMeta(ExposureOrigins.SessionWriteKey(successor), "fixture");

        using IDisposable mcp = service.ForMcpRequest();
        Assert.Throws<McpExposureRefusal>(() => service.Record(successor.Id));
        Assert.False(service.Record(withholdAcceptanceReplacement ? acceptance.Id : order.Id)!.Current);
        JsonElement progress = service.Progress().Json;
        Assert.NotNull(service.Record(result.Id));
        if (!withholdAcceptanceReplacement)
            Assert.DoesNotContain(order.Id, progress.GetProperty("workOrders").GetRawText(), StringComparison.Ordinal);
        JsonElement published = Assert.Single(progress.GetProperty("releases").GetProperty("published").EnumerateArray());
        Assert.DoesNotContain(successor.Id, published.GetRawText(), StringComparison.Ordinal);
        Assert.Single(published.GetProperty(withholdAcceptanceReplacement ? "notAccepted" : "accepted").EnumerateArray(),
            row => row.GetProperty("result").GetString() == result.Id);
        Assert.DoesNotContain(published.GetProperty(withholdAcceptanceReplacement ? "accepted" : "notAccepted").EnumerateArray(),
            row => row.GetProperty("result").GetString() == result.Id);
    }

    [Fact]
    public void OperatorQueueOmitsTheOutsideRequestAndKeepsTheCleanRequest()
    {
        using var fixture = new OperatorCloseFixture();
        RecordEnvelope outside = OperatorRequestTests.Request(fixture);
        RecordEnvelope work = fixture.Estate.Load().ById[outside.Subject!.Id];
        var body = Vericairn.Records.Tests.OperatorRequestTests.Body(fixture.Estate, 2);
        body["askedBy"] = fixture.Estate.OperatorId;
        body["recommendation"] = Inside;
        RecordWritten inside = RunEstate.Ok(fixture.Api.OperatorRequestWrite(new(fixture.Estate.OperatorId,
            Element(body), OperatorRequestTests.Subject(work))));
        new FileKeyStore(VericairnHome.Path()).Remove(fixture.Device!);
        Assert.Contains(outside.Id, fixture.Api.OperatorRequests().Text, StringComparison.Ordinal);

        using IDisposable mcp = fixture.Api.ForMcpRequest();
        OperatorRequestsResponse queue = fixture.Api.OperatorRequests();
        Assert.Contains(inside.Id, queue.Text, StringComparison.Ordinal);
        Assert.Contains(Inside, queue.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(outside.Id, queue.Json.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Recommended action 1", queue.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleasesAndDevicesOmitSessionWrittenRows()
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        EstateService service = estate.Service;
        string author = estate.Estate.OperatorId;
        RecordEnvelope product = estate.Estate.Add("product", author,
            """
            {"name":"Fixture","slug":"fixture","summary":"Test release visibility.",
             "editions":[{"name":"Fixture","slug":"fixture","summary":"Fixture edition."}],
             "surfaces":[{"name":"Fixture","slug":"fixture","summary":"Fixture surface."}]}
            """);
        string release;
        string device;
        using (service.ForMcpRequest())
        {
            JsonElement body = RunEstate.Json("""
                {"version":"0.1.0","status":"candidate","repository":"Example/widget","commit":"0123456789abcdef0123456789abcdef01234567",
                  "artifacts":[],"recordFormat":{"reads":[3],"writes":3},"evidence":[],"qualified":[],"signing":"Fixture build","limitations":[]}
                """);
            release = RunEstate.Ok(service.NewRecord(new("release", author, body, OperatorRequestTests.Subject(product)))).Id;
            device = RunEstate.Ok(service.DeviceCreate(new(author, Outside, "file"))).Id;
        }
        Assert.Contains(service.Releases(), row => row.Id == release);
        Assert.Contains(service.Devices(), row => row.Id == device);
        using IDisposable reading = service.ForMcpRequest();
        Assert.DoesNotContain(service.Releases(), row => row.Id == release);
        Assert.DoesNotContain(service.Devices(), row => row.Id == device);
        Assert.Contains(service.Devices(), row => row.Id == estate.OperatorDevice);
    }

    [Fact]
    public void TheGoalListAndDetailAgreeWhenTheStatusIsWithheld()
    {
        using var fixture = new FlowFixture();
        using EstateService service = EstateService.Open(fixture.Estate.Root);
        RecordEnvelope status = fixture.Estate.Load().Current("goal-status").Single(record => record.Subject?.Id == fixture.Goal.Id);
        Assert.Equal("active", Assert.Single(service.Goals()).Status);
        service.Session.Live.SetMeta(ExposureOrigins.SessionWriteKey(status), "fixture");

        using IDisposable mcp = service.ForMcpRequest();
        Assert.Throws<McpExposureRefusal>(() => service.Record(status.Id));
        GoalResponse detail = Assert.IsType<GoalResponse>(service.Goal(fixture.Goal.Id));
        Assert.Equal("proposed", detail.Json.GetProperty("status").GetString());
        Assert.Equal("proposed", Assert.Single(service.Goals()).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThePromptListAccountsForAPrivateSourceBeforeOfferingIt(bool alreadyReads)
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        EstateService service = estate.Service;
        string device = RunEstate.Ok(service.DeviceCreate(new(estate.Estate.BuilderId, "Fixture run device", "file") { Purpose = "run" })).Id;
        RunEstate.Ok(service.DeviceAdmit(new(device, estate.Estate.OperatorId, "Admit the fixture run device.")));
        var admitted = RunEstate.WithFixtureKeysOffWorker(
            () => RunAdmissionServiceTests.Prepare(estate, RunAdmissionServiceTests.Admission(estate, new object())), estate.OperatorDevice);
        SetFixtureExposure(estate, admitted.Run, holds: false);
        if (alreadyReads) ObservedMcpWrites.MarkRead(admitted.Directory);

        // Format 3 does not allow a visibility field on saved prompts. Use an in-memory source to exercise the
        // serving boundary for a definition classified private without changing the saved-prompt schema.
        JsonObject definition = PromptRecordsTests.Definition();
        definition["visibility"] = "private";
        AuthoredRecord authored = RecordAuthor.Create(new("saved-prompt", estate.Estate.OperatorId, Element(definition), Format: 3));
        EstateModel judged = service.Session.Load();
        RecordEnvelope[] records = [.. judged.CountingRecords, authored.Envelope];
        var model = new EstateModel(judged.Root, records, records.ToDictionary(record => record.Id, StringComparer.Ordinal),
            judged.SupersededBy, judged.Findings);

        Assert.False(ObservedMcpWrites.HasHeld(admitted.Directory));
        using IDisposable binding = Assert.IsAssignableFrom<IDisposable>(
            service.ForRunMcp(File.ReadAllText(RunMcpBinding.TicketFile(admitted.Directory))));
        PromptsResponse response = service.PromptsLocked(model, new());
        Assert.Null(response.Problem);
        Assert.Equal(!alreadyReads, response.Prompts.Any(prompt => prompt.Version == authored.Envelope.Id));
        Assert.Equal(!alreadyReads, ObservedMcpWrites.HasHeld(admitted.Directory));
    }

    [Fact]
    public void LocalSessionUsesOnlyItsAdmittedHeldOrdinaryDeviceControlMetadata()
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        EstateService service = estate.Service;
        string principal = estate.Estate.BuilderId;
        string operatorId = estate.Estate.OperatorId;
        string ordinary;
        string run;
        string pending;
        using (service.ForMcpRequest())
        {
            ordinary = RunEstate.Ok(service.DeviceCreate(new(principal, Outside, "file"))).Id;
            RunEstate.Ok(service.DeviceAdmit(new(ordinary, operatorId, Outside)));
            run = RunEstate.Ok(service.DeviceCreate(new(principal, Outside, "file") { Purpose = "run" })).Id;
            RunEstate.Ok(service.DeviceAdmit(new(run, operatorId, Outside)));
            pending = RunEstate.Ok(service.DeviceCreate(new(principal, Outside, "file"))).Id;
        }

        using (service.ForMcpRequest(principal: principal))
        {
            IReadOnlyList<DeviceRow> devices = service.Devices();
            DeviceRow control = Assert.Single(devices, device => device.Id == ordinary);
            Assert.Equal(principal, control.Principal);
            Assert.Equal("admitted", control.Admission);
            Assert.True(control.HeldHere);
            Assert.Null(control.Name);
            Assert.Null(control.PrincipalName);
            Assert.Null(control.Platform);
            Assert.Null(control.Custody);
            Assert.Null(control.Profiles);
            Assert.DoesNotContain(devices, device => device.Id == run || device.Id == pending);
            Assert.Throws<McpExposureRefusal>(() => service.Record(ordinary));
        }

        using (service.ForMcpRequest(principal: operatorId))
            Assert.DoesNotContain(service.Devices(), device => device.Id == ordinary);

        new FileKeyStore(service.Session.Home).Remove(ordinary);
        using (service.ForMcpRequest(principal: principal))
            Assert.DoesNotContain(service.Devices(), device => device.Id == ordinary);
    }

    [Fact]
    public void ASectionAndItsBriefWithholdSelectedOutsideRecordText()
    {
        using var estate = new TestEstate(3);
        RecordEnvelope ask = estate.Add("ask", estate.BuilderId, $$"""
            {"to":"{{estate.OperatorId}}","question":"{{Outside}}","recommendation":"Wait.","consequence":"Work waits.","state":"open"}
            """);
        JsonObject section = Section("facts");
        section["sources"] = new JsonArray(new JsonObject
        {
            ["id"] = "questions", ["kind"] = "record", ["record"] = ask.Id, ["field"] = "question",
        });
        var definition = Install(estate, Contract(section));
        using EstateService service = EstateService.Open(estate.Root);
        DocumentNewResponse document = service.DocumentNew(new(estate.OperatorId, new(definition.Id, definition.Version, definition.Hash),
            "design/fixtures.md", Inside));
        Assert.True(document.Ok, document.Problem?.Message);
        string id = document.Declaration!.Id;
        Assert.Contains(Outside, service.DocumentSections(id).Sections.Single().Sources.Single().Content, StringComparison.Ordinal);
        Assert.Contains(service.SectionBrief(id, "facts").Brief!.Sources, source => source.Content == Outside);

        using IDisposable mcp = service.ForMcpRequest();
        DocumentSectionsResponse sections = service.DocumentSections(id);
        Assert.Empty(sections.Sections);
        Assert.Equal("mcp.exposure", sections.Problem?.Code);
        SectionBriefResponse brief = service.SectionBrief(id, "facts");
        Assert.Null(brief.Brief);
        Assert.Equal("mcp.exposure", brief.Problem?.Code);
        Assert.Contains(service.Documents(), row => row.Declaration == id);
    }

    [Fact]
    public void CompanionReadsDoNotOfferOutsideOriginalsOrIncludeThemInCollections()
    {
        using var fixture = new OperatorCloseFixture();
        EstateService service = fixture.Api;
        RecordEnvelope outside = OperatorRequestTests.Request(fixture);
        var item = new CompanionRequest("vericairn.records/items", "item", outside.Id);
        Assert.Equal("success", service.CompanionRender(item).Status);
        Assert.Equal(outside.Id, Assert.Single(service.CompanionSources(item).Sources).Identity);
        RecordWritten declaration;
        using (service.ForMcpRequest())
            declaration = RunEstate.Ok(service.NewRecord(new("living-document", fixture.Estate.OperatorId,
                Element(CompanionReadTests.Declaration()))));
        new FileKeyStore(VericairnHome.Path()).Remove(fixture.Device!);
        string? full = service.Companions().Snapshot;
        Assert.Contains(service.Companions().Destinations, destination => destination.Declaration == declaration.Id);
        Assert.Equal("success", service.CompanionCompare(new(declaration.Id)).Status);

        using IDisposable mcp = service.ForMcpRequest();
        Assert.DoesNotContain(service.Companions().Destinations, destination => destination.Declaration == declaration.Id);
        Assert.NotEqual("success", service.CompanionCompare(new(declaration.Id)).Status);
        string? visible = service.Companions().Snapshot;
        Assert.NotEqual(full, visible);
        Assert.Null(service.CompanionRender(item).Text);
        Assert.Empty(service.CompanionSources(item).Sources);
        var collection = new CompanionRequest("vericairn.records/items", "current", Snapshot: visible);
        CompanionResponse result = service.CompanionRender(collection);
        Assert.Equal("success", result.Status);
        Assert.DoesNotContain(result.Sources, source => source.Identity == outside.Id);
        Assert.DoesNotContain(outside.Id, result.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("serve")]
    [InlineData("outside-refusal")]
    [InlineData("private-refusal")]
    public void ARunAccountsForEachReadBeforeServingTheBytes(string scenario)
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        EstateService service = estate.Service;
        string person = estate.Estate.OperatorId;
        string author = estate.Estate.BuilderId;
        string device = RunEstate.Ok(service.DeviceCreate(new(author, "Fixture run device", "file") { Purpose = "run" })).Id;
        RunEstate.Ok(service.DeviceAdmit(new(device, person, "Admit the fixture run device.")));
        RecordWritten privateWrite = RunEstate.Ok(service.NewRecord(new("resource", person, RunEstate.Json("""
            {"kind":"service","name":"Nimble Yellow Custody","role":"Keeps fixture material.",
             "location":{"url":"https://example.test/custody"},"visibility":"private"}
            """))));
        var admitted = RunEstate.WithFixtureKeysOffWorker(
            () => RunAdmissionServiceTests.Prepare(estate, RunAdmissionServiceTests.Admission(estate, new object())), estate.OperatorDevice);
        RecordWritten attempt = RunEstate.Ok(service.Attempt(new(estate.Assignment, author, "Fixture workspace", Outside)));
        RecordEnvelope record = estate.Estate.Load().ById[attempt.Id];
        byte[] original = File.ReadAllBytes(Path.Combine(estate.Estate.Root, record.ExpectedPath));
        string pin = ContextRetrieval.Pin(ContextAssembly.Record(record, new RecordFile(record.ExpectedPath, original), true, "").Identity, estate.Estate.Estate.Id);

        if (scenario != "serve")
            SetFixtureExposure(estate, admitted.Run, holds: scenario == "outside-refusal");
        if (scenario == "private-refusal")
            ObservedMcpWrites.MarkRead(admitted.Directory);

        using IDisposable binding = Assert.IsAssignableFrom<IDisposable>(
            service.ForRunMcp(File.ReadAllText(RunMcpBinding.TicketFile(admitted.Directory))));
        Assert.DoesNotContain(service.Records("attempt"), row => row.Id == attempt.Id);
        if (scenario == "private-refusal")
        {
            Assert.Throws<McpExposureRefusal>(() => service.Record(privateWrite.Id));
            Assert.DoesNotContain(service.Records("resource"), row => row.Id == privateWrite.Id);
            SearchResponse search = service.Search(new("Nimble Yellow Custody", null, false, null));
            Assert.Null(search.Problem);
            Assert.Empty(search.Candidates);
            Assert.False(ObservedMcpWrites.HasHeld(admitted.Directory));
            return;
        }

        ContextReadResponse read = service.ContextRead(pin);
        if (scenario == "outside-refusal")
        {
            Assert.Equal("mcp.exposure", read.Problem?.Code);
            Assert.Null(read.Content);
            Assert.False(ObservedMcpWrites.HasRead(admitted.Directory));
            return;
        }
        Assert.Null(read.Problem);
        Assert.Equal(original, read.Content);
        Assert.True(ObservedMcpWrites.HasRead(admitted.Directory));
        Assert.False(ObservedMcpWrites.HasHeld(admitted.Directory));
        Assert.Contains(service.Records("resource"), row => row.Id == privateWrite.Id);
        Assert.True(ObservedMcpWrites.HasHeld(admitted.Directory));
    }

    // No sending harness is launched. Keep the exact run/device binding and supply the fixture's admitted facts to the serving boundary.
    private static void SetFixtureExposure(RunEstate estate, string run, bool holds)
    {
        RecordEnvelope intent = estate.Estate.Load().ById[run];
        JsonObject body = JsonNode.Parse(intent.Body.GetRawText())!.AsObject();
        JsonObject exposure = body["execution"]!["exposure"]!.AsObject();
        exposure["facts"] = new JsonArray(
            Fact("holds", holds ? "present" : "absent"),
            Fact("reads", "absent"),
            Fact("sends", "present"));
        exposure["listedDevices"] = new JsonArray();
        Assert.Empty(intent.Signatures);
        AuthoredRecord changed = RecordAuthor.Create(new(intent.Type, intent.By, Element(body), intent.Subject, intent.Supersedes,
            intent.AtTime, intent.Id, 3));
        File.WriteAllBytes(Path.Combine(estate.Estate.Root, intent.ExpectedPath), changed.Bytes);

        static JsonObject Fact(string kind, string state) =>
            new() { ["kind"] = kind, ["name"] = "Fixture " + kind, ["source"] = "Fixture intent", ["state"] = state, ["unprobed"] = false };
    }

}
