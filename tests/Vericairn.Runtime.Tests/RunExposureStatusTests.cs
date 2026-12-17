// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class RunExposureStatusTests
{
    [Fact]
    public void AnOpenReadingIntentShowsItsFactsAndMachineOnBothSurfaces()
    {
        using var run = new RunEstate(recordFormat: 3);
        var admitted = RunAdmissionServiceTests.Prepare(run, RunAdmissionServiceTests.Admission(run, new object()));
        JsonElement status = run.Service.Status().Json;
        JsonElement listed = JsonSerializer.SerializeToElement(run.Service.Runs(), ProtocolJson.Options);

        JsonElement recorded = Assert.Single(status.GetProperty("agentRuns").EnumerateArray());
        JsonElement worker = Assert.Single(listed.GetProperty("runs").EnumerateArray());
        string? machine = recorded.GetProperty("machine").GetString();
        Assert.NotNull(machine);
        Assert.Equal(machine, worker.GetProperty("machine").GetString());
        Assert.Equal("pass", recorded.GetProperty("exposure").GetProperty("verdict").GetString());
        Assert.Contains(recorded.GetProperty("exposure").GetProperty("facts").EnumerateArray(),
            fact => fact.GetProperty("kind").GetString() == "reads" && fact.GetProperty("source").GetString() is { Length: > 0 });
        Assert.Equal(worker.GetProperty("execution").GetProperty("exposure").GetProperty("facts").GetArrayLength(),
            recorded.GetProperty("exposure").GetProperty("factCount").GetInt32());
        foreach (JsonElement surface in new[] { status, listed })
        {
            JsonElement group = Assert.Single(surface.GetProperty("readingRunsByMachine").EnumerateArray());
            Assert.Equal(machine, group.GetProperty("machine").GetString());
            Assert.Equal(admitted.Run, Assert.Single(group.GetProperty("runs").EnumerateArray()).GetString());
        }
    }

    [Fact]
    public void ATerminalRevisionWithoutSupervisionKeepsTheReadingRunVisible()
    {
        using var run = new RunEstate(recordFormat: 3);
        var admitted = RunAdmissionServiceTests.Prepare(run, RunAdmissionServiceTests.Admission(run, new object()));
        RecordEnvelope intent = run.Estate.Load().ById[admitted.Intent.Id];
        JsonObject ended = JsonNode.Parse(intent.Body.GetRawText())!.AsObject();
        ended["status"] = "canceled";
        ended["observed"] = new JsonObject { ["summary"] = "Cancellation recorded before supervision was tracked.", ["at"] = intent.At };
        run.Estate.SetClock(intent.AtTime);
        run.Estate.Add("operation", intent.By, ended.ToJsonString(), intent.Subject, intent.Id);

        // The ledger carries the terminal revision. Both exposure surfaces still show the reading interval as open.
        RunsResponse runs = run.Service.Runs();
        Assert.Equal("canceled", Assert.Single(runs.Runs).Status);
        Assert.Equal(admitted.Run, Assert.Single(Assert.Single(runs.ReadingRunsByMachine!).Runs));
        JsonElement status = Assert.Single(run.Service.Status().Json.GetProperty("readingRunsByMachine").EnumerateArray());
        Assert.Equal(admitted.Run, Assert.Single(status.GetProperty("runs").EnumerateArray()).GetString());

        JsonElement card = Assert.Single(run.Service.GoalNext(run.Goal)!.Json.GetProperty("runCards").EnumerateArray(),
            row => row.TryGetProperty("run", out JsonElement id) && id.GetString() == admitted.Run);
        Assert.Equal("canceled", card.GetProperty("state").GetString());
        Assert.True(card.GetProperty("openReading").GetBoolean());
    }

    [Theory]
    [InlineData(true, "operation.exposure")]
    [InlineData(null, "operation.exposure-unknown")]
    public void AnAdmissionRefusalRemainsVisibleAfterReopenWithoutChangingCanonicalStatus(bool? standardToolsSend, string code)
    {
        using var run = new RunEstate(recordFormat: 3);
        string before = run.Service.Status().Json.GetRawText();
        run.Service.Providers.Register(new ReportedLauncher(new GenericLauncher()) { StandardToolsSend = standardToolsSend });
        RunResponse response = run.Start("generic", "generic", run.Report("refused"));

        Assert.Equal(code, response.Problem?.Code);
        Assert.Null(response.Operation);
        run.Reopen();
        StatusResponse status = run.Service.Status();
        Assert.Equal(before, status.Json.GetRawText());
        Assert.Empty(run.Service.Runs().Runs);

        JsonElement listed = JsonSerializer.SerializeToElement(run.Service.Runs(), ProtocolJson.Options);
        JsonElement refused = Assert.Single(listed.GetProperty("exposureRefusals").EnumerateArray());
        Assert.Equal(run.Assignment, refused.GetProperty("assignment").GetString());
        Assert.Equal(code, refused.GetProperty("code").GetString());
        Assert.Contains(code, JsonSerializer.Serialize(status, ProtocolJson.Options), StringComparison.Ordinal);
        Assert.False(File.Exists(run.Report("refused")));
    }

    [Fact]
    public void AnExposureStopNamesItsOpenRequestAndExactOperation()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        (RecordEnvelope operation, RecordEnvelope open) = WriteStop(run);

        StatusResponse status = run.Service.Status();
        JsonElement stop = Assert.Single(status.Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal("operation.exposure", stop.GetProperty("code").GetString());
        Assert.Equal(operation.ComputedHash, stop.GetProperty("operation").GetProperty("hash").GetString());
        Assert.Equal(open.Id, stop.GetProperty("request").GetProperty("id").GetString());
        Assert.Contains(ExposureStopFixture.Reason, status.Text, StringComparison.Ordinal);
        JsonElement worker = JsonSerializer.SerializeToElement(run.Service.Runs(), ProtocolJson.Options);
        Assert.Equal(open.Id, Assert.Single(worker.GetProperty("exposureStops").EnumerateArray()).GetProperty("request").GetProperty("id").GetString());
    }

    [Fact]
    public void StatusShowsClosedIntervalsOnlyWhenHistoryIsRequested()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        var admitted = RunEstate.WithFixtureKeysOffWorker(() =>
            RunAdmissionServiceTests.Prepare(run, RunAdmissionServiceTests.Admission(run, new object())), run.OperatorDevice);
        RecordEnvelope intent = run.Estate.Load().ById[admitted.Intent.Id];
        JsonObject ended = JsonNode.Parse(intent.Body.GetRawText())!.AsObject();
        ended["status"] = "canceled";
        ended["observed"] = new JsonObject { ["summary"] = "Never dispatched.", ["at"] = intent.At };
        ended["reconciliation"] = "I verified this run never dispatched.";
        run.Service.PreparedClock = new SteppedClock(intent.AtTime.AddSeconds(1));
        presence.Write(run, new NewRecordRequest("operation", intent.By, JsonSerializer.SerializeToElement(ended),
            $"{intent.Subject!.Type}:{intent.Subject.Id}:{intent.Subject.Hash}", intent.Id));

        JsonElement status = run.Service.Status().Json;
        Assert.Empty(status.GetProperty("agentRuns").EnumerateArray());
        Assert.Empty(status.GetProperty("readingRunsByMachine").EnumerateArray());
        Assert.Equal(admitted.Run, Assert.Single(run.Service.Status(includeRunHistory: true).Json.GetProperty("agentRuns").EnumerateArray())
            .GetProperty("run").GetString());
    }

    [Fact]
    public void StatusShowsTheCountedUnsignedHoldAndItsExactRequest()
    {
        using var fixture = new StoppedChangeFixture();
        EstateModel model = fixture.Service.Session.Load();
        Assert.False(fixture.Operation.HasSignatures);
        Assert.False(fixture.Request.HasSignatures);
        Assert.True(model.Counts(fixture.Operation));
        Assert.True(model.Counts(fixture.Request));

        JsonElement row = Assert.Single(fixture.Service.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal(fixture.Operation.Id, row.GetProperty("operation").GetProperty("id").GetString());
        Assert.Equal(fixture.Operation.ComputedHash, row.GetProperty("operation").GetProperty("hash").GetString());
        Assert.Equal(fixture.Request.Id, row.GetProperty("request").GetProperty("id").GetString());
        Assert.Contains("0.9.8", row.GetProperty("reason").GetString(), StringComparison.Ordinal);
        ExposureStopRow listed = Assert.Single(fixture.Service.Runs().ExposureStops!);
        Assert.Equal(fixture.Operation.Id, listed.Operation.Id);
        Assert.Equal(fixture.Request.Id, listed.Request?.Id);
        Assert.Equal(0, fixture.Pushes);
    }

    [Fact]
    public void UnknownMachineLineShowsTheCountWithoutPrintingEveryLegacyId()
    {
        var row = new ReadingRunsRow(null, Enumerable.Range(0, 128).Select(n => n.ToString("D26", System.Globalization.CultureInfo.InvariantCulture)).ToArray());
        string text = RunExposurePresentation.ReadingRuns(row);
        Assert.StartsWith("  Machine unknown: ", text, StringComparison.Ordinal);
        Assert.Contains("128", text, StringComparison.Ordinal);
        Assert.True(text.Length < 300);
    }

    [Theory]
    [InlineData("request", false)]
    [InlineData("request", true)]
    [InlineData("operation", false)]
    [InlineData("operation", true)]
    public void AnAgentSupersessionCannotRemoveAnExposureStop(string type, bool hasSignature)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        (RecordEnvelope operation, RecordEnvelope request) = WriteStop(run);
        AssertStop(run, request.Id, operation.Id);

        RecordEnvelope predecessor = type == "request" ? request : operation;
        JsonObject body = PolicyFixture.Body(predecessor);
        if (type == "operation") body["status"] = "canceled";
        run.Estate.SetClock(request.AtTime);
        IRecordSigner? author = hasSignature ? new StoreSigner(new FileKeyStore(run.Service.Session.Home), run.BuilderDevice) : null;
        RecordEnvelope revision = run.Estate.Add(predecessor.Type, run.Estate.BuilderId, body.ToJsonString(),
            supersedes: predecessor.Id, signer: author);
        var model = run.Estate.Load();
        Assert.Equal(revision.Id, model.Latest(predecessor).Id);
        Assert.Equal(hasSignature, model.ById[revision.Id].HasSignatures);
        Assert.Contains(model.Findings, finding => finding.Severity == Severity.Error && finding.Location == revision.ExpectedPath);
        AssertStop(run, request.Id, operation.Id);
    }

    [Theory]
    [InlineData("unsigned-request")]
    [InlineData("signed-request")]
    [InlineData("signed-operation")]
    [InlineData("operator-and-agent-request")]
    public void DivergentRevisionsCannotHideAnExposureStop(string scenario)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        (RecordEnvelope operation, RecordEnvelope request) = WriteStop(run);
        AssertStop(run, request.Id, operation.Id);

        RecordEnvelope original = scenario == "signed-operation" ? operation : request;
        JsonObject body = PolicyFixture.Body(original);
        if (scenario == "signed-operation") body["status"] = "canceled";
        if (scenario == "operator-and-agent-request")
        {
            body["why"] = "Review the exact changes and their destination.";
            RunEstate.Ok(run.Service.NewRecord(new(original.Type, original.By, PolicyFixture.Element(body), Subject(operation), original.Id)));
            AssertValid(run);
        }

        run.Estate.SetClock(request.AtTime);
        IRecordSigner? signer = scenario == "unsigned-request" ? null : new StoreSigner(new FileKeyStore(run.Service.Session.Home), run.BuilderDevice);
        int agentRevisions = scenario == "operator-and-agent-request" ? 1 : 2;
        for (int i = 0; i < agentRevisions; i++)
            run.Estate.Add(original.Type, run.Estate.BuilderId, body.ToJsonString(), original.Subject, original.Id, signer: signer);

        Assert.Contains(run.Estate.Load().Findings, finding => finding.Code == "reconcile.successors" && finding.Location == original.ExpectedPath);
        AssertStop(run, request.Id, operation.Id);
    }

    [Theory]
    [InlineData("request", false)]
    [InlineData("request", true)]
    [InlineData("operation", false)]
    [InlineData("operation", true)]
    public void DuplicateIdentifiersCannotHideAnExposureStop(string type, bool duplicateRevision)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        (RecordEnvelope operation, RecordEnvelope request) = WriteStop(run);
        AssertStop(run, request.Id, operation.Id);

        RecordEnvelope original = type == "request" ? request : operation;
        JsonObject body = PolicyFixture.Body(original);
        if (type == "request") body["why"] = "Fixture request revision.";
        else body["status"] = "canceled";
        RecordEnvelope? revision = null;
        if (duplicateRevision)
        {
            run.Estate.SetClock(request.AtTime);
            revision = run.Estate.Add(original.Type, run.Estate.BuilderId, body.ToJsonString(), original.Subject, original.Id);
        }

        RecordEnvelope copy = WriteDuplicate(run, revision ?? original, body);
        EstateModel model = run.Estate.Load();
        Assert.True(model.IsUnreadable(original.Id));
        Assert.Equal(2, model.Findings.Count(finding => finding.Code == "record.duplicate-id"));
        AssertUnreadableStop(run, operation);

        if (revision is not null) File.Delete(Path.Combine(run.Estate.Root, revision.ExpectedPath));
        File.Delete(Path.Combine(run.Estate.Root, copy.ExpectedPath));
        AssertValid(run);
        AssertStop(run, request.Id, operation.Id);

        run.Service.PreparedClock = new SteppedClock(request.AtTime.AddSeconds(1));
        presence.Write(run, new NewRecordRequest("operator-request-close", request.By,
            RunEstate.Json("""{"outcome":"done"}"""), Subject(request)));
        AssertStop(run, null, operation.Id);
    }

    [Fact]
    public void AClosureCannotClearAnExposureStopWhileItsOperationLineIsUnreadable()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        (RecordEnvelope operation, RecordEnvelope request) = WriteStop(run);
        run.Service.PreparedClock = new SteppedClock(request.AtTime.AddSeconds(1));
        presence.Write(run, new NewRecordRequest("operator-request-close", request.By,
            RunEstate.Json("""{"outcome":"done"}"""), Subject(request)));
        AssertStop(run, null, operation.Id);

        RecordEnvelope copy = WriteDuplicate(run, operation, PolicyFixture.Body(operation));
        AssertUnreadableStop(run, operation);

        File.Delete(Path.Combine(run.Estate.Root, copy.ExpectedPath));
        AssertValid(run);
        AssertStop(run, null, operation.Id);
    }

    private static RecordEnvelope WriteDuplicate(RunEstate run, RecordEnvelope original, JsonObject body)
    {
        run.Estate.SetClock(original.AtTime.AddMonths(1));
        return run.Estate.Add(original.Type, run.Estate.BuilderId, body.ToJsonString(), original.Subject, original.Supersedes, id: original.Id);
    }

    private static void AssertUnreadableStop(RunEstate run, RecordEnvelope operation)
    {
        StatusResponse response = run.Service.Status();
        JsonElement row = Assert.Single(response.Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Contains("duplicate identifiers", response.Text, StringComparison.OrdinalIgnoreCase);
        ExposureStopRow status = Assert.IsType<ExposureStopRow>(row.Deserialize<ExposureStopRow>(ProtocolJson.Options));
        ExposureStopRow listed = Assert.Single(run.Service.Runs().ExposureStops!);
        foreach (ExposureStopRow stop in new[] { status, listed })
        {
            Assert.Equal(new AttentionReference(operation.Type, operation.Id, operation.ComputedHash), stop.Operation);
            Assert.Null(stop.Request);
            Assert.Contains("duplicate identifiers", stop.Reason, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("Outward effect", stop.Action);
            Assert.Equal(JsonValueKind.Null, stop.Exposure.ValueKind);
        }
    }

    [Fact]
    public void ADuplicateOperationIdentityCannotHideAnExposureStop()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        (RecordEnvelope operation, RecordEnvelope request) = WriteStop(run);
        JsonObject duplicate = PolicyFixture.Body(operation);
        duplicate.Remove("exposure");
        run.Estate.SetClock(request.AtTime);
        run.Estate.Add("operation", operation.By, duplicate.ToJsonString(), signer: new StoreSigner(new FileKeyStore(run.Service.Session.Home), run.OperatorDevice));

        Assert.Contains(run.Estate.Load().Findings, finding => finding.Code == "operation.duplicate-identity" && finding.Location == operation.ExpectedPath);
        AssertStop(run, request.Id, operation.Id);
    }

    [Fact]
    public void ARequestCarriedFromAnAskCannotReplaceAnExposureStop()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string by = run.Estate.OperatorId;
        var signer = new StoreSigner(new FileKeyStore(run.Service.Session.Home), run.OperatorDevice);
        RecordEnvelope work = run.Estate.Load().Current("work-order").Single();
        var askBody = new JsonObject
        {
            ["to"] = by, ["question"] = "Review the push?", ["recommendation"] = "Review the exact changes.",
            ["consequence"] = "The push waits.", ["state"] = "open",
        };
        RecordWritten ask = RunEstate.Ok(run.Service.NewRecord(new("ask", by, PolicyFixture.Element(askBody), Subject(work))));
        (RecordEnvelope operation, RecordEnvelope request) = WriteStop(run);
        JsonObject body = PolicyFixture.Body(request);
        body["sourceAsk"] = ask.Id;
        body["sourceAskHash"] = ask.Hash;

        WriteOutcome refused = run.Service.OperatorRequestWrite(new(by, PolicyFixture.Element(body), Subject(operation)));
        Assert.Null(refused.Written);
        Assert.Contains(refused.Problem!.Findings, finding => finding.Code == "operator-request.stop-requester");

        run.Estate.SetClock(request.AtTime.AddSeconds(1));
        RecordEnvelope duplicate = run.Estate.Add("operator-request", by, body.ToJsonString(), operation.Reference, signer: signer);
        Assert.Contains(run.Estate.Load().Findings, finding => finding.Code == "operator-request.duplicate-stop" && finding.Location == duplicate.ExpectedPath);
        AssertStop(run, request.Id, operation.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnIntrinsicallyInvalidStopRootDoesNotAppear(bool invalidRequest)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        var signer = new StoreSigner(new FileKeyStore(run.Service.Session.Home), run.OperatorDevice);
        JsonObject operation = ExposureStopFixture.Operation();
        JsonObject request = ExposureStopFixture.Request(run.Estate);
        if (invalidRequest) request["why"] = "";
        else operation["intent"] = "";
        run.Estate.SetClock(run.Estate.Load().Current("work-order").Single().AtTime);
        RecordEnvelope intent = run.Estate.Add("operation", run.Estate.OperatorId, operation.ToJsonString(), signer: signer);
        RecordEnvelope opened = run.Estate.Add("operator-request", run.Estate.OperatorId, request.ToJsonString(), intent.Reference, signer: signer);

        string path = invalidRequest ? opened.ExpectedPath : intent.ExpectedPath;
        EstateModel model = run.Estate.Load();
        Assert.True(SignatureChecks.IsAuthentic(model, intent));
        Assert.True(SignatureChecks.IsAuthentic(model, opened));
        Assert.Contains(model.Findings, finding => finding.Code == "body.length" && finding.Location.StartsWith(path, StringComparison.Ordinal));
        AssertStop(run, null, intent.Id);

        RecordEnvelope invalid = invalidRequest ? opened : intent;
        WriteDuplicate(run, invalid, invalidRequest ? request : operation);
        Assert.True(run.Estate.Load().IsUnreadable(invalid.Id));
        AssertStop(run, null, intent.Id);
    }

    [Theory]
    [InlineData("file-key", false)]
    [InlineData("presence", true)]
    [InlineData("unobserved-presence", false)]
    [InlineData("invalid-presence", false)]
    [InlineData("unproved-presence", false)]
    public void OnlyAValidAuthorizedCancellationRemovesAnExposureStop(string signing, bool clears)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        (RecordEnvelope operation, RecordEnvelope request) = WriteStop(run);
        if (signing != "unproved-presence")
        {
            using WorkingTreeLock.Hold held = run.Service.Session.HoldWriteLock();
            Assert.True(new EffectDispatchJournal(run.Service.Session).RecordNeverDispatched(operation));
        }
        JsonObject canceled = PolicyFixture.Body(operation);
        canceled["status"] = "canceled";
        if (signing is "file-key" or "presence" or "unproved-presence")
        {
            var change = new NewRecordRequest("operation", operation.By, PolicyFixture.Element(canceled), Supersedes: operation.Id);
            if (signing is "presence" or "unproved-presence")
            {
                run.Service.PreparedClock = new SteppedClock(request.AtTime.AddSeconds(1));
                if (signing == "presence") presence.Write(run, change);
                else
                {
                    WriteOutcome refused = presence.Submit(run, change);
                    Assert.Null(refused.Written);
                    Assert.Contains("exact original attempt and receiver", refused.Problem?.Message, StringComparison.Ordinal);
                }
            }
            else RunEstate.Ok(run.Service.NewRecord(change));
            AssertValid(run);
        }
        else
        {
            if (signing == "invalid-presence") canceled["intent"] = "";
            run.Estate.SetClock(request.AtTime);
            RecordEnvelope revision = run.Estate.Add("operation", operation.By, canceled.ToJsonString(), supersedes: operation.Id, signer: presence);
            if (signing == "invalid-presence")
            {
                ExposureWriteReceipts.Remember(run.Service.Session.Home, run.Service.Session.Manifest.Estate, revision, new(revision.AtTime.UtcTicks, [], []));
                Assert.True(run.Estate.Load().Findings.HasErrors);
            }
            else AssertValid(run);
        }

        AssertStop(run, clears ? null : request.Id, operation.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyAnAuthorizedRequestRevisionBecomesTheDisplayedRequest(bool usesPresence)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        (RecordEnvelope operation, RecordEnvelope request) = WriteStop(run);
        JsonObject body = PolicyFixture.Body(request);
        body["why"] = "Review the exact changes and the destination.";
        var change = new NewRecordRequest("operator-request", request.By, PolicyFixture.Element(body), Subject(operation), request.Id);
        run.Service.PreparedClock = new SteppedClock(request.AtTime.AddSeconds(1));
        string revision = usesPresence ? presence.Write(run, change) : RunEstate.Ok(run.Service.NewRecord(change)).Id;

        AssertValid(run);
        AssertStop(run, usesPresence ? revision : request.Id, operation.Id);
        if (usesPresence)
        {
            RecordEnvelope displayed = run.Estate.Load().ById[revision];
            presence.Write(run, new NewRecordRequest("operator-request-close", request.By, RunEstate.Json("""{"outcome":"done"}"""), Subject(displayed)));
            AssertStop(run, null, operation.Id);
        }
    }

    [Theory]
    [InlineData("unsigned-agent", true)]
    [InlineData("signed-agent", true)]
    [InlineData("file-key", true)]
    [InlineData("presence-dismissal", true)]
    [InlineData("unobserved-presence", true)]
    [InlineData("open-reading-run", true)]
    [InlineData("presence", false)]
    public void OnlyAValidAuthorizedCutClearsTheExposureStop(string closure, bool stillOpen)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        (RecordEnvelope operation, RecordEnvelope open) = WriteStop(run);
        AssertStop(run, open.Id, operation.Id);

        string by = open.By;
        if (closure is "unsigned-agent" or "signed-agent")
        {
            var words = Vericairn.Records.Tests.OperatorRequestTests.Words(run.Estate);
            words["at"] = open.At;
            JsonObject agentBody = new() { ["outcome"] = "done", ["operatorWords"] = words };
            IRecordSigner? author = closure == "signed-agent" ? new StoreSigner(new FileKeyStore(run.Service.Session.Home), run.BuilderDevice) : null;
            run.Estate.SetClock(open.AtTime);
            RecordEnvelope agentClose = run.Estate.Add("operator-request-close", run.Estate.BuilderId, agentBody.ToJsonString(), open.Reference, signer: author);
            if (author is null)
                Assert.Contains(run.Estate.Load().Findings, finding => finding.Code == "signature.required" && finding.Location == agentClose.ExpectedPath);
            else AssertValid(run);
        }
        else
        {
            JsonElement body = RunEstate.Json(closure == "presence-dismissal"
                ? """{"outcome":"dismissed","reason":"The effect never goes out."}""" : """{"outcome":"done"}""");
            var close = new NewRecordRequest("operator-request-close", by, body, Subject(open));
            run.Service.PreparedClock = new SteppedClock(open.AtTime.AddSeconds(1));
            if (closure == "file-key")
                Assert.Contains(run.Service.NewRecord(close).Problem!.Findings, finding => finding.Code == "operator-request.cut-required");
            else if (closure == "unobserved-presence")
            {
                run.Estate.SetClock(open.AtTime);
                run.Estate.Add("operator-request-close", by, body.GetRawText(), open.Reference, signer: presence);
            }
            else
            {
                if (closure == "open-reading-run")
                {
                    OpenLegacyRun(run);
                    Assert.Null(presence.Submit(run, close).Written);
                }
                else presence.Write(run, close);
            }
            AssertValid(run);
        }

        AssertStop(run, stillOpen ? open.Id : null, operation.Id);
    }

    private static void OpenLegacyRun(RunEstate run)
    {
        var body = new JsonObject
        {
            ["action"] = "agent-run", ["provider"] = "fixture", ["identity"] = "agent-run:legacy",
            ["intent"] = "A run from before exposure was recorded.", ["status"] = "not-started", ["evidence"] = new JsonArray(),
            ["cap"] = new JsonObject { ["wallMinutes"] = 1 },
            ["target"] = new JsonObject
            {
                ["assignment"] = run.Assignment, ["principal"] = run.Estate.BuilderId, ["workspace"] = "Fixture workspace",
            },
        };
        RecordEnvelope assignment = run.Estate.Load().ById[run.Assignment];
        RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("operation", run.Estate.OperatorId, PolicyFixture.Element(body), Subject(assignment))));
        Assert.Single(run.Service.Runs().ReadingRunsByMachine!);
    }

    private static (RecordEnvelope Operation, RecordEnvelope Request) WriteStop(RunEstate run)
    {
        string by = run.Estate.OperatorId;
        RecordWritten operation = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("operation", by,
            PolicyFixture.Element(ExposureStopFixture.Operation()))));
        var request = new OperatorRequestWriteRequest(by, PolicyFixture.Element(ExposureStopFixture.Request(run.Estate)),
            $"operation:{operation.Id}:{operation.Hash}");
        RecordWritten opened = RunEstate.Ok(run.Service.OperatorRequestWrite(request));
        var model = run.Estate.Load();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        return (model.ById[operation.Id], model.ById[opened.Id]);
    }

    private static string Subject(RecordEnvelope record) => $"{record.Type}:{record.Id}:{record.ComputedHash}";

    private static void AssertValid(RunEstate run)
    {
        var findings = run.Estate.Load().Findings;
        Assert.False(findings.HasErrors, string.Join('\n', findings));
    }

    private static void AssertStop(RunEstate run, string? request, string operation)
    {
        JsonElement status = run.Service.Status().Json.GetProperty("exposureStops");
        IReadOnlyList<ExposureStopRow> worker = run.Service.Runs().ExposureStops!;
        if (request is null)
        {
            Assert.Empty(status.EnumerateArray());
            Assert.Empty(worker);
            return;
        }

        JsonElement row = Assert.Single(status.EnumerateArray());
        Assert.Equal(request, row.GetProperty("request").GetProperty("id").GetString());
        Assert.Equal(operation, row.GetProperty("operation").GetProperty("id").GetString());
        ExposureStopRow listed = Assert.Single(worker);
        Assert.Equal(request, listed.Request?.Id);
        Assert.Equal(operation, listed.Operation.Id);
    }
}
