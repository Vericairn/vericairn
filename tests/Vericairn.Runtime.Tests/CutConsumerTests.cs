// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Mcp;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;
using RequestData = Vericairn.Records.Tests.OperatorRequestTests;

namespace Vericairn.Runtime.Tests;

public sealed class CutConsumerTests
{
    private static readonly string UnverifiedRendering = ContentHash.Sha256("an earlier rendering"u8);

    [Fact]
    public void AnUnobservedRenderedReviewDoesNotSupplyAnAcceptanceBasis()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var signer = new RunExposureJourneyTests.PresenceDevice(fixture, "macos", "macos-secure-enclave");
        SetAfterAdmission(fixture);
        string by = fixture.Estate.OperatorId;
        RecordEnvelope order = fixture.Estate.Load().OfType("work-order").Single();
        RecordEnvelope review = fixture.Estate.Add("review", by, new JsonObject
        {
            ["independence"] = "self", ["outcome"] = "pass", ["summary"] = "Inspect the order.",
            ["findings"] = new JsonArray(), ["renderedHash"] = UnverifiedRendering,
        }.ToJsonString(), order.Reference, signer: signer);

        WriteOutcome outcome = fixture.Service.NewRecord(new("acceptance", by, PolicyFixture.Element(new JsonObject
        {
            ["statement"] = "Accept on the basis of the passing review.", ["self"] = true, ["basis"] = new JsonArray(review.Id),
        }), Subject(order)));

        Assert.False(outcome.Ok);
        Assert.Contains(outcome.Problem!.Findings, finding => finding.Code == "acceptance.cut-basis");
    }

    [Fact]
    public void AnUnobservedRenderedDecisionAnswersTheAskWithoutClearingExposure()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var signer = new RunExposureJourneyTests.PresenceDevice(fixture, "macos", "macos-secure-enclave");
        SetAfterAdmission(fixture);
        string by = fixture.Estate.OperatorId;
        RecordEnvelope ask = fixture.Estate.Add("ask", by, new JsonObject
        {
            ["to"] = by, ["question"] = "Adopt the suggested finding?", ["recommendation"] = "Adopt it.",
            ["consequence"] = "The work waits.", ["state"] = "open",
        }.ToJsonString());
        JsonObject decision = Decision(fixture);
        decision["answers"] = new JsonArray(ask.Id);
        decision["renderedHash"] = UnverifiedRendering;
        RecordEnvelope answer = fixture.Estate.Add("decision", by, decision.ToJsonString(), signer: signer);

        EstateModel model = fixture.Service.Session.Load();
        Assert.DoesNotContain(fixture.Service.OperatorAnswerCandidates(by).Items, item => item.Ask.Id == ask.Id);
        Assert.Equal(answer.Id, Assert.Single(Asks.State(model, ask).Answers).Id);
        Assert.Null(new ExposureOrigins(model, _ => null).Cut(ask));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOutsideAskAnswerReachesMcpOnlyWithALocallyVerifiedCut(bool verifiedCut)
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var signer = new RunExposureJourneyTests.PresenceDevice(fixture, "macos", "macos-secure-enclave");
        SetAfterAdmission(fixture);
        string by = fixture.Estate.OperatorId;
        string builder = fixture.Estate.BuilderId;
        RecordEnvelope ask = fixture.Estate.Add("ask", builder, new JsonObject
        {
            ["to"] = by, ["question"] = "Use the report from the outside source?",
            ["recommendation"] = "Read the report before proceeding.", ["consequence"] = "The work waits.", ["state"] = "open",
        }.ToJsonString());
        JsonObject decision = Decision(fixture);
        decision["answers"] = new JsonArray(ask.Id);
        string id;
        if (verifiedCut)
        {
            id = signer.Write(fixture, new("decision", by, PolicyFixture.Element(decision),
                At: RecordParser.FormatTimestamp(ask.AtTime.AddSeconds(1))));
        }
        else
        {
            decision["renderedHash"] = UnverifiedRendering;
            id = fixture.Estate.Add("decision", by, decision.ToJsonString(), signer: signer).Id;
        }

        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope answer = Assert.Single(Asks.State(model, ask).Answers);
        Assert.Equal(id, answer.Id);
        Assert.NotNull(EstateModel.BodyString(answer, "renderedHash"));
        ExposureOrigins origins = RunAdmissionServiceTests.Admission(fixture, new object()).Origins(model);
        Assert.Contains(origins.Of(ask), origin => origin.Reads);
        Assert.Equal(verifiedCut ? answer.Reference : null, origins.Cut(ask)?.Reference);

        using IDisposable mcp = fixture.Service.ForMcpRequest(principal: builder);
        var registry = new ToolRegistry(fixture.Service, builder);
        ToolCallResult read = await registry.CallAsync("record_get", new() { ["id"] = id }, TestContext.Current.CancellationToken);
        Assert.False(read.Unknown);
        if (verifiedCut)
        {
            Assert.False(read.IsError, read.Text);
            Assert.Contains(answer.ComputedHash, read.Text, StringComparison.Ordinal);
        }
        else
        {
            Assert.True(read.IsError, read.Text);
            Assert.Contains("mcp.exposure", read.Text, StringComparison.Ordinal);
            Assert.Contains(origins.Of(answer), origin => origin.Reads
                && origin.Source.StartsWith(ask.Reference + " via ", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void AnAnswerFromThe094EstateSurvivesUpgradeAndRetainsTheAsksExposure()
    {
        using var fixture = new EstateLineFixture();
        fixture.Follow(version: "0.9.4");
        fixture.Publish("0.9.5");
        TestEstate estate = fixture.Estate;
        string by = estate.OperatorId;
        RecordEnvelope ask = estate.Add("ask", estate.BuilderId, new JsonObject
        {
            ["to"] = by, ["question"] = "Use the report from the outside source?",
            ["recommendation"] = "Read it before proceeding.", ["consequence"] = "The work waits.", ["state"] = "open",
        }.ToJsonString());
        JsonObject decision = Decision(estate);
        decision["answers"] = new JsonArray(ask.Id);
        RecordEnvelope answer = estate.Add("decision", by, decision.ToJsonString());

        EstateModel before = estate.Load();
        Assert.Equal("release 0.9.4", before.Manifest!.Describe());
        Assert.Equal("answered", Asks.State(before, ask).State);
        using EstateService service = EstateService.Open(estate.Root);
        string device = RunEstate.Ok(service.DeviceCreate(new DeviceCreateRequest(by, "Migration fixture device", "file"))).Id;
        RunEstate.Ok(service.DeviceAdmit(new AdmitRequest(device, by, "Sign the fixture upgrade.")));
        (UpgradeResponse? upgraded, Problem? problem) = service.Upgrade(new("0.9.5", by, false) { OneWay = true });
        Assert.Null(problem);
        Assert.True(upgraded!.Applied);

        EstateModel after = service.Session.Load();
        Assert.Equal("release 0.9.5", after.Manifest!.Describe());
        Assert.Equal(answer.Reference, Assert.Single(Asks.State(after, ask).Answers).Reference);
        Assert.Null(EstateModel.BodyString(after.ById[answer.Id], "renderedHash"));
        var origins = new ExposureOrigins(after, _ => null);
        Assert.Contains(origins.Of(ask), origin => origin.Reads);
        Assert.Null(origins.Cut(ask));
        using (service.ForMcpRequest(principal: by))
        {
            Assert.Throws<McpExposureRefusal>(() => service.Record(answer.Id));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void OnlyACountingHistoricalClosurePreventsAPersonFromClosingTheRequest(bool oldCloseCounts, bool exposedRequest)
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string person = RunEstate.Ok(fixture.Service.NewRecord(new("principal", fixture.Estate.OperatorId, PolicyFixture.Element(new JsonObject
        {
            ["kind"] = "human", ["name"] = "Fixture request recipient", ["roles"] = new JsonArray("operator"),
        })))).Id;
        using var signer = new RunExposureJourneyTests.PresenceDevice(fixture, "macos", "macos-secure-enclave", person);
        string builder = fixture.Estate.BuilderId;
        string home = fixture.Service.Session.Home;
        RecordEnvelope order = fixture.Estate.Load().OfType("work-order").Single();
        var builderSigner = new StoreSigner(new FileKeyStore(home), fixture.BuilderDevice);

        SetAfterAdmission(fixture);
        JsonObject body = RequestData.Body(fixture.Estate);
        body["to"] = person;
        RecordEnvelope request = fixture.Estate.Add("operator-request", builder, body.ToJsonString(), order.Reference, signer: builderSigner);
        if (exposedRequest)
        {
            var evidence = new ExposureOrigins.Evidence("unlaunched session of " + builder, Holds: true, Reads: true, Unknown: true);
            ExposureWriteReceipts.Remember(home, fixture.Service.Session.Manifest.Estate, request, new(request.AtTime.UtcTicks, [], [evidence]));
        }

        JsonObject words = RequestData.Words(fixture.Estate);
        words["by"] = person;
        JsonObject oldBody = new() { ["outcome"] = "done", ["operatorWords"] = words };
        if (!oldCloseCounts && !exposedRequest) oldBody["renderedHash"] = UnverifiedRendering;
        RecordEnvelope oldClose = fixture.Estate.Add("operator-request-close", builder, oldBody.ToJsonString(), request.Reference, signer: builderSigner);

        EstateModel before = fixture.Service.Session.Load();
        Assert.True(SignatureChecks.IsAuthentic(before, oldClose));
        Assert.Equal(oldCloseCounts ? 0 : 1, fixture.Service.OperatorRequests(person).Json.GetProperty("waiting").GetInt32());
        var close = new NewRecordRequest("operator-request-close", person,
            PolicyFixture.Element(new JsonObject { ["outcome"] = "done" }), Subject(request))
        {
            At = RecordParser.FormatTimestamp(oldClose.AtTime.AddSeconds(1)),
        };

        WriteOutcome written = signer.Submit(fixture, close);
        if (!oldCloseCounts)
            Assert.True(written.Ok, written.Problem?.Message + " " + string.Join(" ", written.Problem?.Findings ?? []));

        EstateModel after = fixture.Service.Session.Load();
        Assert.Equal(0, fixture.Service.OperatorRequests(person).Json.GetProperty("waiting").GetInt32());
        Assert.Equal(0, fixture.Service.Validate().Errors);
        RecordEnvelope counting = Assert.Single(OperatorRequests.Closures(after, request));
        if (oldCloseCounts)
        {
            Assert.False(written.Ok);
            Assert.Contains(written.Problem!.Findings, finding => finding.Code == "operator-request.closed");
            Assert.Equal(oldClose.Reference, counting.Reference);
        }
        else
        {
            Assert.Equal(written.Written!.Id, counting.Id);
            Assert.Equal(request.Reference, counting.Subject);
            Assert.True(SignatureChecks.IsAuthentic(after, counting));
            Assert.NotNull(EstateModel.BodyString(counting, "renderedHash"));
            Assert.Equal(oldClose.Reference, after.ById[oldClose.Id].Reference);
        }
    }

    [Fact]
    public void AReplacementStillCountsAloneWhenTheFirstClosuresMaterialIsRestored()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string by = fixture.Estate.OperatorId;
        RecordEnvelope order = fixture.Estate.Load().OfType("work-order").Single();
        string hash = fixture.Service.Session.Objects.Put("Read the exact attached material."u8);
        JsonObject body = ExposureStopFixture.Request(fixture.Estate);
        body["content"] = new JsonArray(new JsonObject { ["kind"] = "file", ["hash"] = hash, ["name"] = "review.txt" });
        RecordWritten opened = RunEstate.Ok(fixture.Service.OperatorRequestWrite(new(by, PolicyFixture.Element(body), Subject(order))));
        RecordWritten closed;
        using (var presence = PolicyCutFixture.Desktop(fixture.Estate, fixture.Service))
        {
            fixture.Service.RenderedCutReview = (device, rendering) =>
            {
                Assert.Equal(presence.Device, device);
                Assert.Contains("Read the exact attached material.", rendering, StringComparison.Ordinal);
                return true;
            };
            closed = RunEstate.Ok(fixture.Service.OperatorRequestDone(opened.Id, new(by, opened.Hash)));
        }
        fixture.Service.RenderedCutReview = null;
        EstateModel original = fixture.Service.Session.Load();
        RecordEnvelope request = original.ById[opened.Id];
        RecordEnvelope first = original.ById[closed.Id];
        Assert.NotNull(EstateModel.BodyString(first, "renderedHash"));
        Assert.Equal(first.Reference, Assert.Single(OperatorRequests.Closures(original, request)).Reference);

        Assert.True(fixture.Service.Session.Objects.Remove(hash));
        Assert.Contains(opened.Id, fixture.Service.OperatorRequests(by).Text, StringComparison.Ordinal);

        var close = new NewRecordRequest("operator-request-close", by, PolicyFixture.Element(new JsonObject { ["outcome"] = "done" }),
            Subject(request), At: RecordParser.FormatTimestamp(first.AtTime.AddSeconds(1)));
        RecordWritten replacement = RunEstate.Ok(fixture.Service.NewRecord(close));
        EstateModel beforeRecovery = fixture.Service.Session.Load();
        Assert.Null(EstateModel.BodyString(beforeRecovery.ById[replacement.Id], "renderedHash"));
        Assert.Equal(replacement.Id, Assert.Single(OperatorRequests.Closures(beforeRecovery, request)).Id);
        Assert.Equal(0, fixture.Service.Validate().Errors);

        Assert.Equal(hash, fixture.Service.Session.Objects.Put("Read the exact attached material."u8));
        EstateModel recovered = fixture.Service.Session.Load();
        Assert.True(RunAdmissionServiceTests.Admission(fixture, new object()).Origins(recovered).CanCut(recovered.ById[first.Id]));
        Assert.Equal(replacement.Id, Assert.Single(OperatorRequests.Closures(recovered, request)).Id);
        Assert.Equal(first.Reference, recovered.ById[first.Id].Reference);
        Assert.DoesNotContain(opened.Id, fixture.Service.OperatorRequests(by).Text, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Service.Validate().Errors);
        Assert.Contains(fixture.Service.NewRecord(close).Problem!.Findings, finding => finding.Code == "operator-request.closed");
    }

    [Fact]
    public void PortableAndSessionValidationReportUnavailableCutJudgment()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string by = fixture.Estate.OperatorId;
        RecordEnvelope request = OpenOrdinaryRequest(fixture);
        var signer = new StoreSigner(new FileKeyStore(fixture.Service.Session.Home), fixture.OperatorDevice);
        RecordEnvelope old = fixture.Estate.Add("operator-request-close", by,
            new JsonObject { ["outcome"] = "done", ["renderedHash"] = UnverifiedRendering }.ToJsonString(), request.Reference, signer: signer);

        Assert.Contains(fixture.Estate.Load().Findings, finding => finding.Code == "operator-request.cut-unavailable"
            && finding.Location == old.ExpectedPath && finding.Severity == Severity.Warning);

        RecordWritten written = RunEstate.Ok(fixture.Service.NewRecord(new("operator-request-close", by,
            PolicyFixture.Element(new JsonObject { ["outcome"] = "done" }), Subject(request),
            At: RecordParser.FormatTimestamp(old.AtTime.AddSeconds(1)))));
        Assert.Equal(0, fixture.Service.Validate().Errors);
        Assert.Equal(written.Id, Assert.Single(OperatorRequests.Closures(fixture.Service.Session.Load(), request)).Id);

        using var session = EstateSession.Open(fixture.Estate.Root, readOnly: true, fixture.Service.Session.Home);
        foreach (EstateModel portable in new[] { fixture.Estate.Load(), session.Load() })
        {
            Assert.False(portable.Findings.HasErrors);
            Assert.DoesNotContain(portable.Findings, finding => finding.Code == "operator-request.closed");
            Assert.Contains(portable.Findings, finding => finding.Code == "operator-request.cut-unavailable"
                && finding.Location == old.ExpectedPath && finding.Severity == Severity.Warning);
        }
    }

    [Theory]
    [InlineData("operator-request-close")]
    [InlineData("observation")]
    public void AnAuthenticWrongPinNeitherClosesTheRequestNorPreventsItsExactOutcome(string type)
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string by = fixture.Estate.OperatorId;
        RecordEnvelope request = OpenOrdinaryRequest(fixture);
        string wrongHash = ContentHash.Sha256("different revision"u8);
        var signer = new StoreSigner(new FileKeyStore(fixture.Service.Session.Home), fixture.OperatorDevice);
        JsonObject body = type == "observation" ? RequestData.Observation(fixture.Estate) : new JsonObject { ["outcome"] = "done" };
        RecordEnvelope retained = fixture.Estate.Add(type, by, body.ToJsonString(), request.Reference with { Hash = wrongHash }, signer: signer);
        EstateModel before = fixture.Service.Session.Load();

        Assert.True(SignatureChecks.IsAuthentic(before, before.ById[retained.Id]));
        Assert.Empty(OperatorRequests.Closures(before, request));
        Assert.Contains(request.Id, fixture.Service.OperatorRequests(by).Text, StringComparison.Ordinal);
        Assert.Contains(before.Findings, finding => finding.Code == "record.subject-hash" && finding.Location == retained.ExpectedPath);
        Assert.Contains(before.Findings, finding => finding.Code == "operator-request.target" && finding.Location == retained.ExpectedPath);
        Assert.Contains(fixture.Service.OperatorActItems(by).Items, item => item.Subject.Id == request.Id);

        RecordWritten valid = RunEstate.Ok(fixture.Service.NewRecord(new(type, by, PolicyFixture.Element(body), Subject(request),
            At: RecordParser.FormatTimestamp(retained.AtTime.AddSeconds(1)))));
        EstateModel after = fixture.Service.Session.Load();
        Assert.Equal(retained.Reference, after.ById[retained.Id].Reference);
        Assert.Equal(valid.Id, Assert.Single(OperatorRequests.Closures(after, request)).Id);
        Assert.DoesNotContain(request.Id, fixture.Service.OperatorRequests(by).Text, StringComparison.Ordinal);
        var anotherClose = new NewRecordRequest("operator-request-close", by, PolicyFixture.Element(new JsonObject { ["outcome"] = "done" }),
            Subject(request), At: RecordParser.FormatTimestamp(after.ById[valid.Id].AtTime.AddSeconds(1)));
        Assert.Contains(fixture.Service.NewRecord(anotherClose).Problem!.Findings, finding => finding.Code == "operator-request.closed");
    }

    [Fact]
    public void ACloseDatedAfterItsTargetWasRevisedCannotRefuseTheCurrentClose()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string by = fixture.Estate.OperatorId;
        RecordEnvelope first = OpenOrdinaryRequest(fixture);
        string home = fixture.Service.Session.Home;
        var builder = new StoreSigner(new FileKeyStore(home), fixture.BuilderDevice);
        var signer = new StoreSigner(new FileKeyStore(home), fixture.OperatorDevice);
        JsonObject body = RequestData.Body(fixture.Estate);
        body["why"] = "The request's recommendation was clarified.";
        RecordEnvelope revised = fixture.Estate.Add("operator-request", first.By, body.ToJsonString(), first.Subject,
            supersedes: first.Id, signer: builder);
        RecordEnvelope retained = fixture.Estate.Add("operator-request-close", by, """{"outcome":"done"}""", first.Reference, signer: signer);
        EstateModel before = fixture.Service.Session.Load();
        Assert.True(SignatureChecks.IsAuthentic(before, before.ById[retained.Id]));
        Assert.Equal(revised.Reference, Assert.Single(OperatorRequests.Open(before)).Reference);
        Assert.Contains(before.Findings, finding => finding.Code == "operator-request.target" && finding.Location == retained.ExpectedPath);

        RecordWritten written = RunEstate.Ok(fixture.Service.NewRecord(new("operator-request-close", by,
            PolicyFixture.Element(new JsonObject { ["outcome"] = "done" }), Subject(revised),
            At: RecordParser.FormatTimestamp(retained.AtTime.AddSeconds(1)))));
        EstateModel after = fixture.Service.Session.Load();
        Assert.Equal(written.Id, Assert.Single(OperatorRequests.Closures(after, revised)).Id);
        Assert.Contains(after.Findings, finding => finding.Code == "operator-request.target" && finding.Location == retained.ExpectedPath);
        Assert.Empty(OperatorRequests.Open(after));
    }

    [Fact]
    public void AnInvalidRetainedCloseLeavesItsExactRequestReadyForAnAct()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string by = fixture.Estate.OperatorId;
        RecordEnvelope request = OpenOrdinaryRequest(fixture);
        var signer = new StoreSigner(new FileKeyStore(fixture.Service.Session.Home), fixture.OperatorDevice);
        RecordEnvelope retained = fixture.Estate.Add("operator-request-close", by, """{"outcome":"dismissed","reason":" "}""",
            request.Reference, signer: signer);
        EstateModel before = fixture.Service.Session.Load();
        Assert.True(SignatureChecks.IsAuthentic(before, before.ById[retained.Id]));
        Assert.Contains(before.Findings, finding => finding.Code == "operator-request.reason"
            && finding.Location.StartsWith(retained.ExpectedPath, StringComparison.Ordinal));
        Assert.Equal(request.Reference, Assert.Single(OperatorRequests.Open(before)).Reference);

        OperatorActListResponse ready = fixture.Service.OperatorActItems(by);
        OperatorActItem item = Assert.Single(ready.Items, candidate => candidate.Subject.Id == request.Id);
        Assert.True(ready.Ok, ready.Problem?.Message);
        Assert.Equal(request.ComputedHash, item.Subject.Hash);
        fixture.Service.PresenceHost = new PresenceSessionHost { Clock = new SteppedClock(retained.AtTime.AddSeconds(1)) };
        OperatorActResponse act = fixture.Service.OperatorAct(new(by, [item.Choose("dismiss", "Keep the work private.")]),
            TestContext.Current.CancellationToken);
        Assert.True(act.Ok, act.Problem?.Message + " " + string.Join(" ", act.Problem?.Findings ?? []));
        EstateModel after = fixture.Service.Session.Load();
        Assert.Equal(Assert.Single(act.Written).Record.Id, Assert.Single(OperatorRequests.Closures(after, request)).Id);
        Assert.Contains(after.Findings, finding => finding.Code == "operator-request.reason"
            && finding.Location.StartsWith(retained.ExpectedPath, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACloseAtTheWrongPathNeitherCountsNorReservesTheRequest(bool admission)
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string by = fixture.Estate.OperatorId;
        RecordEnvelope request = OpenOrdinaryRequest(fixture);
        var signer = new StoreSigner(new FileKeyStore(fixture.Service.Session.Home), fixture.OperatorDevice);
        RecordEnvelope retained = fixture.Estate.Add("operator-request-close", by, """{"outcome":"done"}""", request.Reference, signer: signer);
        string misfiled = retained.ExpectedPath.Replace(retained.Id, "copy-" + retained.Id, StringComparison.Ordinal);
        File.Move(Path.Combine(fixture.Estate.Root, retained.ExpectedPath), Path.Combine(fixture.Estate.Root, misfiled));
        EstateModel before = fixture.Service.Session.Load();
        Assert.True(SignatureChecks.IsAuthentic(before, before.ById[retained.Id]));
        Assert.Contains(before.Findings, finding => finding.Code == "record.path" && finding.Location == misfiled);

        if (!admission)
        {
            Assert.Empty(OperatorRequests.Closures(before, request));
            Assert.Equal(request.Reference, Assert.Single(OperatorRequests.Open(before)).Reference);
            Assert.Contains(fixture.Service.OperatorActItems(by).Items, candidate => candidate.Subject.Id == request.Id);
            return;
        }

        var draft = new RecordDraft("operator-request-close", by, PolicyFixture.Element(new JsonObject { ["outcome"] = "done" }),
            request.Reference, At: retained.AtTime.AddSeconds(1), Format: 3);
        AuthoredRecord proposal = RecordAuthor.Create(draft, signer);
        Assert.DoesNotContain(fixture.Service.Session.LoadWithProposed([proposal]).Findings, finding => finding.Code == "operator-request.closed");
        RecordWritten written = RunEstate.Ok(fixture.Service.NewRecord(new("operator-request-close", by, draft.Body,
            Subject(request), At: RecordParser.FormatTimestamp(draft.At!.Value))));
        EstateModel after = fixture.Service.Session.Load();
        Assert.Equal(written.Id, Assert.Single(OperatorRequests.Closures(after, request)).Id);
        Assert.Contains(after.Findings, finding => finding.Code == "record.path" && finding.Location == misfiled);
    }

    [Fact]
    public void AnUnsignedRetainedCloseDoesNotReserveTheRequest()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string by = fixture.Estate.OperatorId;
        RecordEnvelope request = OpenOrdinaryRequest(fixture);
        RecordEnvelope unsigned = fixture.Estate.Add("operator-request-close", by, """{"outcome":"done"}""", request.Reference);
        EstateModel before = fixture.Service.Session.Load();

        Assert.False(SignatureChecks.IsAuthentic(before, before.ById[unsigned.Id]));
        Assert.Contains(before.Findings, finding => finding.Code == "signature.required" && finding.Location == unsigned.ExpectedPath);
        Assert.Contains(request.Id, fixture.Service.OperatorRequests(by).Text, StringComparison.Ordinal);
        RecordWritten written = RunEstate.Ok(fixture.Service.NewRecord(new("operator-request-close", by,
            PolicyFixture.Element(new JsonObject { ["outcome"] = "done" }), Subject(request),
            At: RecordParser.FormatTimestamp(unsigned.AtTime.AddSeconds(1)))));
        Assert.Equal(written.Id, Assert.Single(OperatorRequests.Closures(fixture.Service.Session.Load(), request)).Id);
    }

    [Fact]
    public void SameBatchOutcomesReserveOneRequestAndAnInvalidPinDoesNotReserveIt()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string by = fixture.Estate.OperatorId;
        RecordEnvelope request = OpenOrdinaryRequest(fixture);
        var signer = new StoreSigner(new FileKeyStore(fixture.Service.Session.Home), fixture.OperatorDevice);
        var closeDraft = new RecordDraft("operator-request-close", by, PolicyFixture.Element(new JsonObject { ["outcome"] = "done" }),
            request.Reference, At: fixture.Estate.Clock.AddSeconds(1), Format: 3);
        var observationDraft = new RecordDraft("observation", by, PolicyFixture.Element(RequestData.Observation(fixture.Estate)),
            request.Reference, At: fixture.Estate.Clock.AddSeconds(1), Format: 3);

        AuthoredRecord first = RecordAuthor.Create(closeDraft, signer);
        AuthoredRecord second = RecordAuthor.Create(observationDraft, signer);
        EstateModel duplicates = fixture.Service.Session.LoadWithProposed([first, second]);
        Assert.Equal(new[] { first.RelativePath, second.RelativePath }.Order(StringComparer.Ordinal),
            duplicates.Findings.Where(f => f.Code == "operator-request.closed").Select(f => f.Location).Order(StringComparer.Ordinal));

        AuthoredRecord wrong = RecordAuthor.Create(observationDraft with
        {
            Subject = request.Reference with { Hash = ContentHash.Sha256("different revision"u8) },
        }, signer);
        EstateModel badPin = fixture.Service.Session.LoadWithProposed([first, wrong]);
        Assert.Contains(badPin.Findings, finding => finding.Code == "operator-request.target"
            && finding.Location == wrong.RelativePath && finding.Severity == Severity.Error);
        Assert.DoesNotContain(badPin.Findings, finding => finding.Code == "operator-request.closed");
        EstateModel after = fixture.Service.Session.Load();
        Assert.Empty(OperatorRequests.Closures(after, request));
        Assert.DoesNotContain(first.Envelope.Id, after.ById.Keys);
        Assert.DoesNotContain(second.Envelope.Id, after.ById.Keys);
        Assert.DoesNotContain(wrong.Envelope.Id, after.ById.Keys);
    }

    [Fact]
    public void APortableClosureWithoutRenderingCannotRemoveAnExposureRequest()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string by = fixture.Estate.OperatorId;
        RecordWritten operation = RunEstate.Ok(fixture.Service.NewRecord(new("operation", by, PolicyFixture.Element(ExposureStopFixture.Operation()))));
        RecordWritten opened = RunEstate.Ok(fixture.Service.OperatorRequestWrite(new(by,
            PolicyFixture.Element(ExposureStopFixture.Request(fixture.Estate)), $"operation:{operation.Id}:{operation.Hash}")));
        WriteOutcome refused = fixture.Service.OperatorRequestDone(opened.Id, new(by, opened.Hash));
        Assert.Contains(refused.Problem!.Findings, finding => finding.Code == "operator-request.cut-required");

        RecordEnvelope request = fixture.Estate.Load().ById[opened.Id];
        fixture.Estate.SetClock(request.AtTime);
        fixture.Estate.Add("operator-request-close", by, """{"outcome":"done"}""", request.Reference,
            signer: new StoreSigner(new FileKeyStore(fixture.Service.Session.Home), fixture.OperatorDevice));

        Assert.Contains(opened.Id, fixture.Service.OperatorRequests(by).Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnobservedDecisionCannotApproveAnExactPolicyDefinition(bool claimsRendering)
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var policyFixture = new PolicyFixture();
        using var signer = new RunExposureJourneyTests.PresenceDevice(fixture, "macos", "macos-secure-enclave");
        SetAfterAdmission(fixture);
        string by = fixture.Estate.OperatorId;
        JsonObject definition = policyFixture.PolicyBody("cut-approval", duty: false);
        definition["owner"] = by;
        definition["startsAt"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow.AddMinutes(1));
        JsonObject decision = Decision(fixture);
        decision["policies"] = new JsonArray(new JsonObject
        {
            ["key"] = "definition", ["action"] = "declare", ["policy"] = "cut-approval", ["change"] = "Approve the exact policy.",
            ["definitionHash"] = PolicyRequirements.DefinitionHash(PolicyFixture.Element(definition)),
        });
        if (claimsRendering) decision["renderedHash"] = UnverifiedRendering;
        RecordEnvelope approval = fixture.Estate.Add("decision", by, decision.ToJsonString(), signer: signer);
        fixture.Service.PolicyClock = new SteppedClock(approval.AtTime.AddSeconds(1));
        definition["basis"] = new JsonArray(new JsonObject { ["decision"] = PolicyFixture.Ref(approval), ["requirement"] = "definition" });
        var body = PolicyFixture.Element(definition);

        WriteOutcome outcome = fixture.Service.PolicyDeclare(new(by, body, Policies.PolicyBasis.Hash(body)));

        Assert.False(outcome.Ok);
        Assert.Contains(outcome.Problem!.Findings, finding => finding.Code == "policy.cut-approval");
    }

    // Review 4's fixture gives a close a forbidden link to its work order. The observation rows are this revision's counterexample:
    // the same rule through the observation type, with a link to a record that does not exist.
    [Theory]
    [InlineData("operator-request-close", false, false)]
    [InlineData("operator-request-close", false, true)]
    [InlineData("observation", true, false)]
    [InlineData("observation", true, true)]
    public void ARetainedOutcomeWithASupersessionLinkNeitherCountsNorBlocksTheAddressee(string type, bool missingPredecessor, bool act)
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string by = fixture.Estate.OperatorId;
        RecordEnvelope request = OpenOrdinaryRequest(fixture);
        RecordEnvelope order = fixture.Estate.Load().OfType("work-order").Single();
        var signer = new StoreSigner(new FileKeyStore(fixture.Service.Session.Home), fixture.OperatorDevice);
        JsonObject body = type == "observation" ? RequestData.Observation(fixture.Estate) : new JsonObject { ["outcome"] = "done" };
        string predecessor = missingPredecessor ? "01M00000000000000000000000" : order.Id;
        RecordEnvelope retained = fixture.Estate.Add(type, by, body.ToJsonString(), request.Reference, supersedes: predecessor, signer: signer);
        EstateModel before = fixture.Service.Session.Load();
        Assert.True(SignatureChecks.IsAuthentic(before, before.ById[retained.Id]));
        Assert.Contains(before.Findings, finding => finding.Code == "record.supersedes" && finding.Location == retained.ExpectedPath
            && finding.Severity == Severity.Error);
        Assert.Empty(OperatorRequests.Closures(before, request));
        Assert.Equal(request.Reference, Assert.Single(OperatorRequests.Open(before)).Reference);

        string written = act ? ActOn(fixture, request, retained) : CloseDirectly(fixture, request, retained);
        EstateModel after = fixture.Service.Session.Load();
        Assert.Equal(written, Assert.Single(OperatorRequests.Closures(after, request)).Id);
        Assert.Contains(after.Findings, finding => finding.Code == "record.supersedes" && finding.Location == retained.ExpectedPath);
        Assert.Empty(OperatorRequests.Open(after));
        Assert.Contains(fixture.Service.OperatorRequestDismiss(request.Id, new(by, request.ComputedHash, "Again.")).Problem!.Findings,
            finding => finding.Code == "operator-request.closed" && finding.Location == after.ById[written].ExpectedPath);
    }

    // Review 4's fixture stores a dismissal whose reason names a machine path. The credential-shaped row is this revision's
    // counterexample: a different stored-file scanner, with the same rule.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ARetainedOutcomeThatFailsStoredContentChecksNeitherCountsNorReservesTheRequest(bool credentialShaped, bool act)
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string by = fixture.Estate.OperatorId;
        RecordEnvelope request = OpenOrdinaryRequest(fixture);
        var signer = new StoreSigner(new FileKeyStore(fixture.Service.Session.Home), fixture.OperatorDevice);
        // Both shapes are built at run time, so this file holds neither.
        string flagged = credentialShaped ? "gh" + "p_" + new string('A', 36) : string.Join('/', "", "Users", "example", "notes");
        string code = credentialShaped ? "secrets.pattern" : "portability.absolute-path";
        RecordEnvelope retained = fixture.Estate.Add("operator-request-close", by,
            new JsonObject { ["outcome"] = "dismissed", ["reason"] = "See " + flagged + " for why." }.ToJsonString(), request.Reference, signer: signer);
        EstateModel before = fixture.Service.Session.Load();
        Assert.True(SignatureChecks.IsAuthentic(before, before.ById[retained.Id]));
        Assert.True(File.Exists(Path.Combine(fixture.Estate.Root, retained.ExpectedPath)));
        Assert.Contains(EstateChecks.Run(before), finding => finding.Code == code
            && finding.Location.StartsWith(retained.ExpectedPath, StringComparison.Ordinal));
        Assert.Empty(OperatorRequests.Closures(before, request));
        Assert.Equal(request.Reference, Assert.Single(OperatorRequests.Open(before)).Reference);

        string written = act ? ActOn(fixture, request, retained) : CloseDirectly(fixture, request, retained);
        EstateModel after = fixture.Service.Session.Load();
        Assert.Equal(written, Assert.Single(OperatorRequests.Closures(after, request)).Id);
        Assert.Contains(EstateChecks.Run(after), finding => finding.Code == code
            && finding.Location.StartsWith(retained.ExpectedPath, StringComparison.Ordinal));
        Assert.Contains(fixture.Service.OperatorRequestDismiss(request.Id, new(by, request.ComputedHash, "Again.")).Problem!.Findings,
            finding => finding.Code == "operator-request.closed" && finding.Location == after.ById[written].ExpectedPath);
    }

    // Review 4's fixture: a close of an exposed revision whose cut never verified, followed by a clean successor revision.
    [Fact]
    public void AnUnverifiedCloseOfAnExposedRevisionNeitherClosesNorBlocksItsCleanSuccessor()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string by = fixture.Estate.OperatorId;
        string home = fixture.Service.Session.Home;
        RecordEnvelope original = OpenOrdinaryRequest(fixture);
        var exposure = new ExposureOrigins.Evidence("unlaunched session of " + fixture.Estate.BuilderId, Holds: true, Reads: true, Unknown: true);
        ExposureWriteReceipts.Remember(home, fixture.Service.Session.Manifest.Estate, original, new(original.AtTime.UtcTicks, [], [exposure]));
        var signer = new StoreSigner(new FileKeyStore(home), fixture.OperatorDevice);
        RecordEnvelope retained = fixture.Estate.Add("operator-request-close", by, """{"outcome":"done"}""", original.Reference, signer: signer);
        EstateModel exposed = fixture.Service.Session.Load();
        Assert.True(SignatureChecks.IsAuthentic(exposed, exposed.ById[retained.Id]));
        Assert.Empty(OperatorRequests.Closures(exposed, original));

        JsonObject revised = RequestData.Body(fixture.Estate);
        revised["why"] = "The request's reason was clarified.";
        RecordEnvelope successor = fixture.Estate.Add("operator-request", original.By, revised.ToJsonString(), original.Subject,
            supersedes: original.Id, signer: new StoreSigner(new FileKeyStore(home), fixture.BuilderDevice));
        EstateModel before = fixture.Service.Session.Load();
        Assert.DoesNotContain(before.Findings, finding => finding.Severity == Severity.Error
            && finding.Location.StartsWith(successor.ExpectedPath, StringComparison.Ordinal));
        Assert.Empty(OperatorRequests.Closures(before, successor));
        Assert.Equal(successor.Reference, Assert.Single(OperatorRequests.Open(before)).Reference);
        Assert.Contains(fixture.Service.OperatorActItems(by).Items, item => item.Subject == new OperatorClosePin(successor.Id, successor.ComputedHash));

        string written = CloseDirectly(fixture, successor, successor);
        EstateModel after = fixture.Service.Session.Load();
        Assert.Equal(written, Assert.Single(OperatorRequests.Closures(after, successor)).Id);
        Assert.Empty(OperatorRequests.Closures(after, original));
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecoveredPredecessorEvidenceClosesOnlyItsSignedRevision(bool restoreReceipt)
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        const string material = "Read the exact score before approving rehearsal.";
        string by = fixture.Estate.OperatorId;
        RecordEnvelope order = fixture.Service.Session.Load().OfType("work-order").Single();
        string hash = fixture.Service.Session.Objects.Put(System.Text.Encoding.UTF8.GetBytes(material));
        JsonObject body = RequestData.Body(fixture.Estate);
        body["askedBy"] = by;
        body["content"] = new JsonArray(new JsonObject { ["kind"] = "file", ["hash"] = hash, ["name"] = "score.txt" });
        RecordWritten opened = RunEstate.Ok(fixture.Service.OperatorRequestWrite(new(by, PolicyFixture.Element(body), Subject(order))));
        RecordWritten closed;
        using (var presence = PolicyCutFixture.Desktop(fixture.Estate, fixture.Service))
        {
            fixture.Service.RenderedCutReview = (device, rendering) =>
            {
                Assert.Equal(presence.Device, device);
                Assert.Contains(material, rendering, StringComparison.Ordinal);
                return true;
            };
            closed = RunEstate.Ok(fixture.Service.OperatorRequestDone(opened.Id, new(by, opened.Hash)));
        }
        fixture.Service.RenderedCutReview = null;
        EstateModel original = fixture.Service.Session.Load();
        RecordEnvelope predecessor = original.ById[opened.Id];
        RecordEnvelope oldClose = original.ById[closed.Id];
        Assert.Equal(oldClose.Reference, Assert.Single(OperatorRequests.Closures(original, predecessor)).Reference);

        body["why"] = "The rehearsal requires a new review.";
        body["content"] = RequestData.Body(fixture.Estate)["content"]!.DeepClone();
        var successorDraft = new NewRecordRequest("operator-request", by, PolicyFixture.Element(body), Subject(order),
            predecessor.Id, At: RecordParser.FormatTimestamp(oldClose.AtTime.AddSeconds(1)));
        WriteOutcome blockedRevision = fixture.Service.NewRecord(successorDraft);
        Assert.False(blockedRevision.Ok);
        Assert.Contains(blockedRevision.Problem!.Findings, finding => finding.Code == "operator-request.closed");

        // In the counterexample the material stays readable, but the exact durable write receipt has to be restored.
        string receiptPath = ExposureReceiptFiles.PathFor(fixture.Service.Session.Home, fixture.Service.Session.Manifest.Estate, oldClose)!;
        string recovery = Path.Combine(fixture.Scratch, "withheld-close-receipt");
        if (restoreReceipt) File.Move(receiptPath, recovery);
        else Assert.True(fixture.Service.Session.Objects.Remove(hash));
        Assert.Empty(OperatorRequests.Closures(fixture.Service.Session.Load(), predecessor));

        RecordWritten revision = RunEstate.Ok(fixture.Service.NewRecord(successorDraft));
        EstateModel before = fixture.Service.Session.Load();
        RecordEnvelope successor = before.ById[revision.Id];
        Assert.Equal(successor.Reference, Assert.Single(OperatorRequests.Open(before)).Reference);

        if (restoreReceipt) File.Move(recovery, receiptPath);
        else Assert.Equal(hash, fixture.Service.Session.Objects.Put(System.Text.Encoding.UTF8.GetBytes(material)));
        EstateModel recovered = fixture.Service.Session.Load();
        Assert.Equal(oldClose.Reference, recovered.ById[oldClose.Id].Reference);
        Assert.Equal(oldClose.Reference, Assert.Single(OperatorRequests.Closures(recovered, predecessor)).Reference);
        if (!restoreReceipt) Assert.Empty(OperatorRequests.Closures(recovered, successor));
        Assert.DoesNotContain(recovered.Findings, finding => finding.Code == "operator-request.closed"
            && finding.Location == successor.ExpectedPath && finding.Severity == Severity.Error);

        var signer = new StoreSigner(new FileKeyStore(fixture.Service.Session.Home), fixture.OperatorDevice);
        AuthoredRecord proposal = RecordAuthor.Create(new RecordDraft("operator-request-close", by,
            PolicyFixture.Element(new JsonObject { ["outcome"] = "done" }), successor.Reference,
            At: successor.AtTime.AddSeconds(1), Format: 3), signer);
        EstateModel admission = fixture.Service.Session.LoadWithProposed([proposal]);
        Assert.DoesNotContain(admission.Findings, finding => finding.Code == "operator-request.closed"
            && finding.Location == proposal.RelativePath);
        if (restoreReceipt) Assert.Empty(OperatorRequests.Closures(recovered, successor));
        Assert.Equal(successor.Reference, Assert.Single(OperatorRequests.Open(recovered)).Reference);
        OperatorActListResponse ready = fixture.Service.OperatorActItems(by);
        Assert.True(ready.Ok, ready.Problem?.Message);
        Assert.Contains(ready.Items, item => item.Subject == new OperatorClosePin(successor.Id, successor.ComputedHash));

        string written = restoreReceipt ? ActOn(fixture, successor, successor) : CloseDirectly(fixture, successor, successor);
        EstateModel after = fixture.Service.Session.Load();
        Assert.Equal(written, Assert.Single(OperatorRequests.Closures(after, successor)).Id);
        Assert.Equal(oldClose.Reference, Assert.Single(OperatorRequests.Closures(after, predecessor)).Reference);
        Assert.Contains(fixture.Service.OperatorRequestDismiss(successor.Id, new(by, successor.ComputedHash, "Again.")).Problem!.Findings,
            finding => finding.Code == "operator-request.closed" && finding.Location == after.ById[written].ExpectedPath);
    }

    [Fact]
    public void AStoredRevisionAfterACountingCloseWarnsWithoutBlockingItsOwnClose()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        RecordEnvelope predecessor = OpenOrdinaryRequest(fixture);
        string closed = CloseDirectly(fixture, predecessor, predecessor);
        RecordEnvelope close = fixture.Service.Session.Load().ById[closed];
        JsonObject body = RequestData.Body(fixture.Estate);
        body["why"] = "The rehearsal requires a new review.";
        var signer = new StoreSigner(new FileKeyStore(fixture.Service.Session.Home), fixture.BuilderDevice);
        AuthoredRecord revision = RecordAuthor.Create(new RecordDraft("operator-request", predecessor.By,
            PolicyFixture.Element(body), predecessor.Subject, predecessor.Id, At: close.AtTime.AddSeconds(1), Format: 3), signer);
        EstateModel admission = fixture.Service.Session.LoadWithProposed([revision]);
        Assert.Contains(admission.Findings, finding => finding.Code == "operator-request.closed"
            && finding.Location == revision.RelativePath && finding.Severity == Severity.Error);

        // Model a signed revision that arrived from another copy outside the write gate.
        RecordAuthor.Write(fixture.Estate.Root, revision);
        EstateModel reopened = fixture.Service.Session.Load();
        RecordEnvelope successor = reopened.ById[revision.Envelope.Id];
        Finding diagnostic = Assert.Single(reopened.Findings, finding => finding.Code == "operator-request.closed"
            && finding.Location == revision.RelativePath);
        Assert.Equal(Severity.Warning, diagnostic.Severity);
        Assert.True(SignatureChecks.IsAuthentic(reopened, successor));
        Assert.Equal(successor.Reference, Assert.Single(OperatorRequests.Open(reopened)).Reference);
        Assert.Equal(close.Reference, Assert.Single(OperatorRequests.Closures(reopened, predecessor)).Reference);

        string written = ActOn(fixture, successor, successor);
        EstateModel after = fixture.Service.Session.Load();
        Assert.Equal(written, Assert.Single(OperatorRequests.Closures(after, successor)).Id);
        Assert.Equal(close.Reference, Assert.Single(OperatorRequests.Closures(after, predecessor)).Reference);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void ProposedCloseOfThePredecessorCannotReserveAProposedSuccessor()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        RecordEnvelope predecessor = OpenOrdinaryRequest(fixture);
        string home = fixture.Service.Session.Home;
        AuthoredRecord close = RecordAuthor.Create(new RecordDraft("operator-request-close", fixture.Estate.OperatorId,
            PolicyFixture.Element(new JsonObject { ["outcome"] = "done" }), predecessor.Reference,
            At: predecessor.AtTime.AddSeconds(1), Format: 3), new StoreSigner(new FileKeyStore(home), fixture.OperatorDevice));
        JsonObject body = RequestData.Body(fixture.Estate);
        body["why"] = "The revised request needs its own outcome.";
        AuthoredRecord successor = RecordAuthor.Create(new RecordDraft("operator-request", predecessor.By,
            PolicyFixture.Element(body), predecessor.Subject, predecessor.Id,
            At: predecessor.AtTime.AddSeconds(2), Format: 3), new StoreSigner(new FileKeyStore(home), fixture.BuilderDevice));

        EstateModel proposed = fixture.Service.Session.LoadWithProposed([close, successor]);
        Assert.Contains(proposed.Findings, finding => finding.Code == "operator-request.target" && finding.Location == close.RelativePath);
        Assert.DoesNotContain(proposed.Findings, finding => finding.Code == "operator-request.closed" && finding.Location == successor.RelativePath);
        Assert.Empty(OperatorRequests.Closures(proposed, predecessor));
        Assert.Equal(successor.Envelope.Reference, Assert.Single(OperatorRequests.Open(proposed)).Reference);
    }

    [Theory]
    [InlineData("operator-request-close", false)]
    [InlineData("operator-request-close", true)]
    [InlineData("observation", false)]
    [InlineData("observation", true)]
    public void AnUnreadOutcomeOfThePredecessorNeitherClosesNorBlocksItsSuccessor(string type, bool act)
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        RecordEnvelope request = OpenOrdinaryRequest(fixture);
        RecordEnvelope[] copies = DuplicateOutcome(fixture, request, type);
        RecordEnvelope successor = StoreRequestRevision(fixture, request, copies[0]);
        EstateModel before = fixture.Service.Session.Load();
        Assert.All(copies, copy =>
        {
            Assert.DoesNotContain(copy.Id, before.ById.Keys);
            Assert.Contains(before.Findings, finding => finding.Code == "record.duplicate-id"
                && finding.Location == copy.ExpectedPath && finding.Severity == Severity.Error);
        });
        Assert.Empty(OperatorRequests.Closures(before, request));
        Assert.Equal(successor.Reference, Assert.Single(OperatorRequests.Open(before)).Reference);
        string written = act ? ActOn(fixture, successor, successor) : CloseDirectly(fixture, successor, successor);
        EstateModel after = fixture.Service.Session.Load();
        Assert.Equal(written, Assert.Single(OperatorRequests.Closures(after, successor)).Id);
        Assert.All(copies, copy => Assert.Contains(after.Findings, finding => finding.Code == "record.duplicate-id"
            && finding.Location == copy.ExpectedPath));
        Assert.Contains(fixture.Service.OperatorRequestDismiss(successor.Id, new(fixture.Estate.OperatorId, successor.ComputedHash, "Again."))
            .Problem!.Findings, finding => finding.Code == "operator-request.closed" && finding.Location == after.ById[written].ExpectedPath);
    }

    [Theory]
    [InlineData("operator-request-close", false)]
    [InlineData("operator-request-close", true)]
    [InlineData("observation", false)]
    [InlineData("observation", true)]
    public void AnUnreadOutcomeHoldsOnlyItsExactRequestCloseUntilTheDuplicateIsRemoved(string type, bool act)
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string by = fixture.Estate.OperatorId;
        RecordEnvelope request = OpenOrdinaryRequest(fixture);
        OperatorActItem item = Assert.Single(fixture.Service.OperatorActItems(by).Items, candidate => candidate.Subject.Id == request.Id);
        RecordEnvelope[] copies = DuplicateOutcome(fixture, request, type);
        EstateModel unread = fixture.Service.Session.Load();
        Assert.Empty(OperatorRequests.Closures(unread, request));
        Assert.Equal(request.Reference, Assert.Single(OperatorRequests.Open(unread)).Reference);

        const string reason = "Leave it pending.";
        Problem? problem;
        if (act)
        {
            fixture.Service.PresenceHost = new PresenceSessionHost { Clock = new SteppedClock(copies[0].AtTime.AddSeconds(1)) };
            OperatorActResponse response = fixture.Service.OperatorAct(new(by, [item.Choose("dismiss", reason)]), TestContext.Current.CancellationToken);
            Assert.False(response.Ok);
            Assert.Empty(response.Written);
            problem = response.Problem;
        }
        else
        {
            WriteOutcome response = fixture.Service.NewRecord(new("operator-request-close", by,
                PolicyFixture.Element(new JsonObject { ["outcome"] = "dismissed", ["reason"] = reason }), Subject(request),
                At: RecordParser.FormatTimestamp(copies[0].AtTime.AddSeconds(1))));
            Assert.False(response.Ok);
            Assert.Null(response.Written);
            problem = response.Problem;
        }

        Assert.NotNull(problem);
        Assert.Contains(problem.Findings, finding => finding.Severity == "error"
            && copies.Any(copy => finding.Location == copy.ExpectedPath)
            && finding.Message.Contains(copies[0].Id, StringComparison.Ordinal)
            && finding.Message.Contains("remov", StringComparison.OrdinalIgnoreCase));

        File.Delete(Path.Combine(fixture.Estate.Root, copies[1].ExpectedPath));
        EstateModel repaired = fixture.Service.Session.Load();
        Assert.Equal(copies[0].Reference, Assert.Single(OperatorRequests.Closures(repaired, request)).Reference);
        Assert.Equal(copies[0].Reference, Assert.Single(repaired.Records, record => record.Subject == request.Reference
            && (record.Type is "operator-request-close" or "observation")).Reference);
        WriteOutcome duplicate = fixture.Service.OperatorRequestDismiss(request.Id, new(by, request.ComputedHash, reason));
        Assert.False(duplicate.Ok);
        Assert.Contains(duplicate.Problem!.Findings, finding => finding.Code == "operator-request.closed"
            && finding.Location == copies[0].ExpectedPath);
    }

    [Fact]
    public void AnUnreadOutcomeArrivingAfterSigningRefusesStorageOfTheExactClose()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        RecordEnvelope request = OpenOrdinaryRequest(fixture);
        RecordEnvelope[] copies = [];
        fixture.Service.BeforeValidatingRecords = _ => copies = DuplicateOutcome(fixture, request, "operator-request-close");

        WriteOutcome close = fixture.Service.NewRecord(new("operator-request-close", fixture.Estate.OperatorId,
            PolicyFixture.Element(new JsonObject { ["outcome"] = "dismissed", ["reason"] = "Leave it pending." }), Subject(request),
            At: RecordParser.FormatTimestamp(request.AtTime.AddSeconds(3))));

        Assert.Equal(2, copies.Length);
        Assert.False(close.Ok);
        Assert.Null(close.Written);
        Assert.All(copies, copy => Assert.Contains(close.Problem!.Findings, finding => finding.Code == "record.duplicate-id"
            && finding.Location == copy.ExpectedPath && finding.Message.Contains(copy.Id, StringComparison.Ordinal)));
    }

    [Fact]
    public void UnreadPredecessorOutcomesDoNotBlockTheDeviceFromPreparingASuccessorObservation()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var phone = new RunExposureJourneyTests.PresenceDevice(fixture, "ios", "ios-secure-enclave");
        RecordEnvelope request = OpenOrdinaryRequest(fixture);
        RecordEnvelope[] copies = DuplicateOutcome(fixture, request, "observation");
        RecordEnvelope successor = StoreRequestRevision(fixture, request, copies[0]);
        JsonObject body = RequestData.Observation(fixture.Estate);
        body["asOf"] = successor.At;
        fixture.Service.PreparedClock = new SteppedClock(successor.AtTime.AddSeconds(1));
        WriteOutcome written = phone.Submit(fixture, new("observation", fixture.Estate.OperatorId, PolicyFixture.Element(body), Subject(successor)));
        Assert.True(written.Ok, written.Problem?.Message);
        EstateModel after = fixture.Service.Session.Load();
        RecordEnvelope counted = Assert.Single(OperatorRequests.Closures(after, successor));
        Assert.Equal(written.Written!.Id, counted.Id);
        Assert.Equal(phone.DeviceId, Assert.Single(counted.Signatures).Device);
    }

    [Fact]
    public void AProposedCloseCannotReuseAnUnreadOutcomesIdentity()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        RecordEnvelope request = OpenOrdinaryRequest(fixture);
        RecordEnvelope retained = DuplicateOutcome(fixture, request, "operator-request-close")[0];
        var signer = new StoreSigner(new FileKeyStore(fixture.Service.Session.Home), fixture.OperatorDevice);
        AuthoredRecord proposal = RecordAuthor.Create(new RecordDraft("operator-request-close", fixture.Estate.OperatorId,
            PolicyFixture.Element(new JsonObject { ["outcome"] = "dismissed", ["reason"] = "Leave it pending." }),
            request.Reference, At: retained.AtTime, Id: retained.Id, Format: 3), signer);
        Assert.Equal(retained.ExpectedPath, proposal.RelativePath);

        EstateModel proposed = fixture.Service.Session.LoadWithProposed([proposal]);
        Assert.True(proposed.HasCloseBlockingErrors);
        Assert.Contains(proposed.Findings, finding => finding.Code == "record.duplicate-id"
            && finding.Location == proposal.RelativePath && !proposed.ExcludedClosureFindings.Contains(finding));
    }

    [Fact]
    public void DuplicateOutcomeConnectedToAnotherRecordKeepsTheWholeLinesBlock()
    {
        using var fixture = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        RecordEnvelope request = OpenOrdinaryRequest(fixture);
        RecordEnvelope unrelated = fixture.Estate.Load().ById[fixture.Resource];
        RecordEnvelope[] copies = DuplicateOutcome(fixture, request, "operator-request-close", unrelated.Id);
        EstateModel model = fixture.Service.Session.Load();
        Assert.True(model.IsUnreadable(unrelated.Id));
        Assert.Empty(OperatorRequests.Closures(model, request));
        Assert.Equal(request.Reference, Assert.Single(OperatorRequests.Open(model)).Reference);

        OperatorActListResponse ready = fixture.Service.OperatorActItems(fixture.Estate.OperatorId);
        Assert.False(ready.Ok);
        WriteOutcome close = fixture.Service.OperatorRequestDismiss(request.Id, new(fixture.Estate.OperatorId, request.ComputedHash, "Leave it pending."));
        Assert.False(close.Ok);
        Assert.All(copies, copy =>
        {
            Assert.Contains(ready.Problem!.Findings, finding => finding.Code == "record.duplicate-id" && finding.Location == copy.ExpectedPath);
            Assert.Contains(close.Problem!.Findings, finding => finding.Code == "record.duplicate-id" && finding.Location == copy.ExpectedPath);
        });
    }

    private static RecordEnvelope StoreRequestRevision(RunEstate fixture, RecordEnvelope predecessor, RecordEnvelope after)
    {
        JsonObject body = RequestData.Body(fixture.Estate);
        body["why"] = "The rehearsal requires a new review.";
        fixture.Estate.SetClock(after.AtTime);
        var signer = new StoreSigner(new FileKeyStore(fixture.Service.Session.Home), fixture.BuilderDevice);
        return fixture.Estate.Add("operator-request", predecessor.By, body.ToJsonString(), predecessor.Subject,
            supersedes: predecessor.Id, signer: signer);
    }

    private static RecordEnvelope[] DuplicateOutcome(RunEstate fixture, RecordEnvelope request, string type, string? supersedes = null)
    {
        string by = fixture.Estate.OperatorId;
        var signer = new StoreSigner(new FileKeyStore(fixture.Service.Session.Home), fixture.OperatorDevice);
        JsonObject body = type == "observation" ? RequestData.Observation(fixture.Estate) : new JsonObject { ["outcome"] = "done" };
        RecordEnvelope first = fixture.Estate.Add(type, by, body.ToJsonString(), request.Reference, supersedes: supersedes, signer: signer);
        fixture.Estate.SetClock(first.AtTime.AddMonths(1));
        RecordEnvelope copy = fixture.Estate.Add(type, by, body.ToJsonString(), request.Reference, id: first.Id, signer: signer);
        return [first, copy];
    }

    // A person's close in one act: the request must be ready, and the act must store its dismissal.
    private static string ActOn(RunEstate fixture, RecordEnvelope request, RecordEnvelope after)
    {
        string by = fixture.Estate.OperatorId;
        OperatorActListResponse ready = fixture.Service.OperatorActItems(by);
        Assert.True(ready.Ok, ready.Problem?.Message + " " + string.Join(" ", ready.Problem?.Findings ?? []));
        OperatorActItem item = Assert.Single(ready.Items, candidate => candidate.Subject.Id == request.Id);
        fixture.Service.PresenceHost = new PresenceSessionHost { Clock = new SteppedClock(after.AtTime.AddSeconds(1)) };
        OperatorActResponse response = fixture.Service.OperatorAct(new(by, [item.Choose("dismiss", "Keep the work private.")]),
            TestContext.Current.CancellationToken);
        Assert.True(response.Ok, response.Problem?.Message + " " + string.Join(" ", response.Problem?.Findings ?? []));
        return Assert.Single(response.Written).Record.Id;
    }

    // A person's direct close of the exact request, dated after the given record.
    private static string CloseDirectly(RunEstate fixture, RecordEnvelope request, RecordEnvelope after)
    {
        WriteOutcome outcome = fixture.Service.NewRecord(new("operator-request-close", fixture.Estate.OperatorId,
            PolicyFixture.Element(new JsonObject { ["outcome"] = "done" }), Subject(request),
            At: RecordParser.FormatTimestamp(after.AtTime.AddSeconds(1))));
        Assert.True(outcome.Ok, outcome.Problem?.Message + " " + string.Join(" ", outcome.Problem?.Findings ?? []));
        return outcome.Written!.Id;
    }

    private static JsonObject Decision(RunEstate fixture) => Decision(fixture.Estate);

    private static JsonObject Decision(TestEstate estate) => new()
    {
        ["title"] = "Exact decision", ["statement"] = "Approve the stated change.", ["summary"] = "Scope the approval.",
        ["synthesis"] = "The test decision accepts the stated material.",
        ["effects"] = new JsonArray("Adopt the stated change."), ["affects"] = new JsonArray(),
        ["decidedBy"] = estate.OperatorId, ["decidedAt"] = RecordParser.FormatTimestamp(estate.Clock),
        ["stake"] = "medium", ["notAuthorized"] = new JsonArray("Publication."),
    };

    private static RecordEnvelope OpenOrdinaryRequest(RunEstate fixture)
    {
        SetAfterAdmission(fixture);
        RecordEnvelope order = fixture.Estate.Load().OfType("work-order").Single();
        string by = fixture.Estate.BuilderId;
        var signer = new StoreSigner(new FileKeyStore(fixture.Service.Session.Home), fixture.BuilderDevice);
        return fixture.Estate.Add("operator-request", by, RequestData.Body(fixture.Estate).ToJsonString(), order.Reference, signer: signer);
    }

    private static string Subject(RecordEnvelope record) => $"{record.Type}:{record.Id}:{record.ComputedHash}";

    private static void SetAfterAdmission(RunEstate fixture) =>
        fixture.Estate.SetClock(fixture.Estate.Load().Records.Max(record => record.AtTime));
}
