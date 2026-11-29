// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public class WorkProgressTests
{
    [Fact]
    public void InterimNotesReplaceLiveStateAndACompletionIsIdempotentAcrossReopen()
    {
        using var estate = new TestEstate(recordFormat: 2);
        string attempt;
        int records;
        using (EstateService service = EstateService.Open(estate.Root))
        {
            attempt = Attempt(estate, service);
            records = service.Session.Load().Records.Count;
            Assert.True(service.WorkProgress(new WorkProgressRequest(attempt, estate.BuilderId, "build", "Compiling.")).Ok);
            WorkProgressResponse latest = service.WorkProgress(new WorkProgressRequest(attempt, estate.BuilderId, "build", "Checking the build."));
            Assert.True(latest.Ok);
            Assert.Null(latest.Written);
            Assert.Equal(records, service.Session.Load().Records.Count);
            Assert.Contains("Checking the build.", service.Progress().Text, StringComparison.Ordinal);
            Assert.DoesNotContain("Compiling.", service.Progress().Text, StringComparison.Ordinal);
            Assert.Equal("Checking the build.", service.Progress().Json.GetProperty("agentClaims")[0].GetProperty("note").GetString());
            Assert.Empty(service.Runs().Runs);
        }

        using EstateService reopened = EstateService.Open(estate.Root);
        Assert.Contains("Checking the build.", reopened.Progress().Text, StringComparison.Ordinal);
        var complete = new WorkProgressRequest(attempt, estate.BuilderId, "build", "Build passed.", Completed: true);
        WorkProgressResponse first = reopened.WorkProgress(complete);
        Assert.True(first.Ok, first.Problem?.Message);
        Assert.Equal(first.Written, reopened.WorkProgress(complete).Written);
        Assert.Equal(records + 1, reopened.Session.Load().Records.Count);
        Assert.False(reopened.WorkProgress(complete with { Note = "Changed claim." }).Ok);
        Assert.False(reopened.WorkProgress(complete with { Completed = false }).Ok);
        Assert.True(reopened.WorkProgress(complete with { Phase = "tests", Completed = false, Note = "Testing." }).Ok);
        Assert.True(reopened.WorkProgress(complete).Ok);
        Assert.Contains("Testing.", reopened.Progress().Text, StringComparison.Ordinal);
        reopened.Session.Live.SetMeta("work-progress:" + attempt, "null");
        Assert.Contains("Build passed.", reopened.Progress().Text, StringComparison.Ordinal);
        Assert.Contains("[work-progress " + first.Written!.Id, reopened.Progress().Text, StringComparison.Ordinal);
        Assert.Equal(0, reopened.Check().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnMcpSessionCanRetryItsOwnCompletedPhase(bool separateRequests)
    {
        using var estate = new RunEstate(recordFormat: 3);
        EstateService service = estate.Service;
        WorkProgressRequest request = Completion(estate);
        string sessionId = Guid.NewGuid().ToString("N");
        using IDisposable? embedded = separateRequests ? null : service.ForMcpRequest(principal: request.By);
        WorkProgressResponse first;
        using (separateRequests ? service.ForMcpRequest(principal: request.By, localSession: sessionId) : null)
            first = service.WorkProgress(request);

        Assert.True(first.Ok, first.Problem?.Message);
        RecordWritten record = Assert.IsType<RecordWritten>(first.Written);
        using (separateRequests ? service.ForMcpRequest(principal: request.By, localSession: sessionId) : null)
        {
            WorkProgressResponse retry = service.WorkProgress(request);
            Assert.True(retry.Ok, retry.Problem?.Message);
            Assert.Equal(record, retry.Written);
            Assert.Equal(first.Claim, retry.Claim);
            Assert.Throws<McpExposureRefusal>(() => service.Record(record.Id));
        }
    }

    [Fact]
    public void AMcpDeviceCanRetryItsOwnSignedCompletion()
    {
        using var estate = new RunEstate(recordFormat: 3);
        EstateService service = estate.Service;
        WorkProgressRequest request = Completion(estate);
        RecordWritten record = SignCompletion(estate, request);
        string publicKey = EstateModel.BodyString(estate.Estate.Load().ById[estate.BuilderDevice], "publicKey")!;

        using (service.ForMcpRequest())
        using (service.ForDeviceRequest(estate.BuilderDevice, publicKey, null, DeviceSigning.Prepare()))
        {
            WorkProgressResponse retry = service.WorkProgress(request);
            Assert.True(retry.Ok, retry.Problem?.Message);
            Assert.Equal(record, retry.Written);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASecondMcpDeviceOfTheSamePrincipalCannotRetryTheSignedCompletion(bool identical)
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        EstateService service = estate.Service;
        WorkProgressRequest request = Completion(estate);
        SignCompletion(estate, request);
        string device = RunEstate.Ok(service.DeviceCreate(new DeviceCreateRequest(request.By, "Second builder device", "file"))).Id;
        RunEstate.Ok(service.DeviceAdmit(new AdmitRequest(device, estate.Estate.OperatorId, "Admit the second fixture signing device.")));
        string publicKey = EstateModel.BodyString(estate.Estate.Load().ById[device], "publicKey")!;

        using (service.ForMcpRequest())
        using (service.ForDeviceRequest(device, publicKey, null, DeviceSigning.Prepare()))
            AssertCompletionWithheld(service.WorkProgress(identical ? request : request with { Note = "A different note." }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOlderProgressRowStaysWithheldOnRetry(bool rawSessionMarker)
    {
        using var estate = new RunEstate(recordFormat: 3);
        EstateService service = estate.Service;
        WorkProgressRequest request = Completion(estate);
        string? sessionId = rawSessionMarker ? Guid.NewGuid().ToString("N") : null;
        using IDisposable session = service.ForMcpRequest(principal: request.By, localSession: sessionId);
        WorkProgressResponse first = service.WorkProgress(request);
        Assert.True(first.Ok, first.Problem?.Message);
        RecordWritten written = Assert.IsType<RecordWritten>(first.Written);

        // Older runtimes stored the local session id or "observed" in this row without a progress-writer marker.
        var record = service.Session.Load().ById[written.Id];
        service.Session.Live.SetMeta(ExposureOrigins.SessionWriteKey(record), sessionId ?? "observed");

        AssertCompletionWithheld(service.WorkProgress(request));
    }

    [Fact]
    public void AnMcpSessionCannotRetryACompletionItDoesNotAuthor()
    {
        using var estate = new RunEstate(recordFormat: 3);
        EstateService service = estate.Service;
        WorkProgressRequest request = Completion(estate);
        string sessionId = Guid.NewGuid().ToString("N");
        using (service.ForMcpRequest(principal: request.By, localSession: sessionId))
        {
            WorkProgressResponse first = service.WorkProgress(request);
            Assert.True(first.Ok, first.Problem?.Message);
        }

        using (service.ForMcpRequest(principal: estate.Estate.OperatorId, localSession: sessionId))
            AssertCompletionWithheld(service.WorkProgress(request));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMcpSessionCannotProbeAnotherSessionsWithheldCompletion(bool identical)
    {
        using var estate = new RunEstate(recordFormat: 3);
        EstateService service = estate.Service;
        WorkProgressRequest request = Completion(estate);
        using (service.ForMcpRequest(principal: request.By, localSession: Guid.NewGuid().ToString("N")))
        {
            WorkProgressResponse first = service.WorkProgress(request);
            Assert.True(first.Ok, first.Problem?.Message);
        }

        using (service.ForMcpRequest(principal: request.By, localSession: Guid.NewGuid().ToString("N")))
            AssertCompletionWithheld(service.WorkProgress(identical ? request : request with { Note = "A different note." }));
    }

    [Fact]
    public void ClaimsRejectAnotherContributorUnportableTextAndClosedAttemptsWithoutWrites()
    {
        using var estate = new TestEstate(recordFormat: 2);
        using EstateService service = EstateService.Open(estate.Root);
        string attempt = Attempt(estate, service);
        int records = service.Session.Load().Records.Count;
        var request = new WorkProgressRequest(attempt, estate.BuilderId, "build", "Building.");
        Assert.False(service.WorkProgress(request with { By = estate.OperatorId }).Ok);
        Assert.False(service.WorkProgress(request with { Phase = " " }).Ok);
        Assert.False(service.WorkProgress(request with { Note = new string('x', 2001) }).Ok);
        Assert.False(service.WorkProgress(request with { Note = "See " + string.Join('/', "", "Users", "example", "work") }).Ok);
        Assert.Equal(records, service.Session.Load().Records.Count);
        Assert.Empty(service.Progress().Json.GetProperty("agentClaims").EnumerateArray());
        RunEstate.Ok(service.Result(new ResultRequest(attempt, estate.BuilderId, RunEstate.Json("""{"outcome":"completed","summary":"Done.","outputs":[],"evidence":[],"checks":[],"limitations":[],"unresolvedEffects":[],"nextStep":"Review it."}"""))));
        Assert.False(service.WorkProgress(request).Ok);
        Assert.Equal(records + 1, service.Session.Load().Records.Count);
    }

    [Theory]
    [InlineData(false, "body.length", @"\.json#body\.note$")]
    [InlineData(true, "portability.absolute-path", @"\.json:[1-9][0-9]*$")]
    public void AnInvalidClaimPreservesTheRejectionAndFinding(bool contentError, string findingCode, string locationPattern)
    {
        using var estate = new TestEstate(recordFormat: 2);
        using EstateService service = EstateService.Open(estate.Root);
        string attempt = Attempt(estate, service);
        string note = contentError ? "See " + string.Join('/', "", "Users", "example", "work") : new string('x', 2001);

        WorkProgressResponse response = service.WorkProgress(new WorkProgressRequest(attempt, estate.BuilderId, "build", note));

        Assert.False(response.Ok);
        Assert.Null(response.Written);
        Problem problem = Assert.IsType<Problem>(response.Problem);
        Assert.Equal("rejected", problem.Code);
        Assert.Equal("The progress claim was not stored.", problem.Message);
        FindingDto finding = Assert.Single(problem.Findings);
        Assert.Equal("error", finding.Severity);
        Assert.Equal(findingCode, finding.Code);
        Assert.StartsWith("records/work-progress/", finding.Location, StringComparison.Ordinal);
        Assert.Matches(locationPattern, finding.Location);
    }

    [Fact]
    public void ACompletedPhaseIsAnAttributableClaimAndCannotBeRecordedTwice()
    {
        using var estate = new TestEstate(recordFormat: 2);
        using EstateService service = EstateService.Open(estate.Root);
        string attempt = Attempt(estate, service);
        const string body = """{"phase":"implementation","note":"The widget builds.","completedAt":"2026-10-16T11:00:00Z"}""";
        RecordWritten written = RunEstate.Ok(service.NewRecord(new NewRecordRequest("work-progress", estate.BuilderId, RunEstate.Json(body), "attempt:" + attempt + ":" + service.Record(attempt)!.Hash)));
        Assert.Equal("work-progress", service.Record(written.Id)!.Type);
        Assert.False(service.NewRecord(new NewRecordRequest("work-progress", estate.BuilderId, RunEstate.Json(body), "attempt:" + attempt + ":" + service.Record(attempt)!.Hash)).Ok);
        Assert.False(service.NewRecord(new NewRecordRequest("work-progress", estate.OperatorId, RunEstate.Json(body.Replace("implementation", "review", StringComparison.Ordinal)), "attempt:" + attempt + ":" + service.Record(attempt)!.Hash)).Ok);
        Assert.Equal(0, service.Check().Errors);
    }

    private static string Attempt(TestEstate estate, EstateService service)
    {
        RunEstate.Ok(service.NewRecord(new NewRecordRequest("work-order", estate.OperatorId, RunEstate.Json("""{"key":"W-1","kind":"ordinary","title":"Widget","intent":"Build it.","scope":["widget"],"exitQuestion":"Built?","inputs":[],"deliverables":["widget"]}"""))));
        string assignment = RunEstate.Ok(service.Assign(new AssignRequest("W-1", estate.BuilderId, estate.OperatorId, RunEstate.Json(RunEstate.Brief)))).Id;
        return RunEstate.Ok(service.Attempt(new AttemptRequest(assignment, estate.BuilderId, "widget repository, work branch", "Build it."))).Id;
    }

    private static WorkProgressRequest Completion(RunEstate estate)
    {
        string by = estate.Estate.BuilderId;
        string attempt = RunEstate.Ok(estate.Service.Attempt(new AttemptRequest(estate.Assignment, by, "Fixture workspace", "Build it."))).Id;
        return new WorkProgressRequest(attempt, by, "build", "The build passed.", Completed: true);
    }

    private static RecordWritten SignCompletion(RunEstate estate, WorkProgressRequest request)
    {
        EstateService service = estate.Service;
        string publicKey = EstateModel.BodyString(estate.Estate.Load().ById[estate.BuilderDevice], "publicKey")!;
        DeviceSigning preparing = DeviceSigning.Prepare();
        using (service.ForMcpRequest())
        using (service.ForDeviceRequest(estate.BuilderDevice, publicKey, null, preparing))
            Assert.Equal("prepared", service.WorkProgress(request).Problem?.Code);

        RecordPrepared plan = Assert.IsType<RecordPrepared>(preparing.Prepared);
        var keys = new FileKeyStore(VericairnHome.Path());
        string signature = Base64Url.EncodeToString(keys.Sign(estate.BuilderDevice, RecordSigning.Digest(plan.Hash)));
        using (service.ForMcpRequest())
        using (service.ForDeviceRequest(estate.BuilderDevice, publicKey, null, DeviceSigning.Sign(plan.Plan, signature)))
        {
            WorkProgressResponse first = service.WorkProgress(request);
            Assert.True(first.Ok, first.Problem?.Message);
            RecordWritten written = Assert.IsType<RecordWritten>(first.Written);
            Assert.Equal((plan.Id, plan.Hash), (written.Id, written.Hash));
            return written;
        }
    }

    private static void AssertCompletionWithheld(WorkProgressResponse retry)
    {
        Assert.Null(retry.Claim);
        Assert.Null(retry.Written);
        Problem refusal = Assert.IsType<Problem>(retry.Problem);
        Assert.Equal("mcp.exposure", refusal.Code);
        Assert.Equal("This phase is already recorded. Use a new phase to report further progress.", refusal.Message);
    }
}
