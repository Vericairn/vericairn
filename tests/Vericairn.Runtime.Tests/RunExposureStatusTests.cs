// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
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
        using var run = new RunEstate(recordFormat: 3);
        string by = run.Estate.OperatorId;
        var operation = run.Estate.Add("operation", by,
            """{"action":"push","provider":"git","intent":"Push the test changes.","target":{"branch":"main"},"status":"not-started","exposure":{"verdict":"stop","facts":[{"kind":"holds","name":"private paths","source":"fixture repository","state":"present"}]},"evidence":[{"summary":"Test intent."}]}""");
        string request = """{"to":"PERSON","askedBy":"PERSON","action":"Review the push.","why":"The push carries outside text and private material.","recommendation":"Review the exact changes.","consequence":"The push waits.","kind":"action","destination":"fixture repository","content":[{"kind":"file","name":"review.md","hash":"HASH"}]}"""
            .Replace("PERSON", by, StringComparison.Ordinal).Replace("HASH", operation.ComputedHash, StringComparison.Ordinal);
        var open = run.Estate.Add("operator-request", by, request, operation.Reference);
        run.Estate.Add("operator-request", by, request, operation.Reference with { Hash = "sha256:" + new string('0', 64) });

        StatusResponse status = run.Service.Status();
        JsonElement stop = Assert.Single(status.Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal("operation.exposure", stop.GetProperty("code").GetString());
        Assert.Equal(operation.ComputedHash, stop.GetProperty("operation").GetProperty("hash").GetString());
        Assert.Equal(open.Id, stop.GetProperty("request").GetProperty("id").GetString());
        Assert.Contains("The push carries outside text and private material.", status.Text, StringComparison.Ordinal);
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
    public void UnknownMachineLineShowsTheCountWithoutPrintingEveryLegacyId()
    {
        var row = new ReadingRunsRow(null, Enumerable.Range(0, 128).Select(n => n.ToString("D26", System.Globalization.CultureInfo.InvariantCulture)).ToArray());
        string text = RunExposurePresentation.ReadingRuns(row);
        Assert.StartsWith("  Machine unknown: ", text, StringComparison.Ordinal);
        Assert.Contains("128", text, StringComparison.Ordinal);
        Assert.True(text.Length < 300);
    }

    [Theory]
    [InlineData("unsigned-agent", true)]
    [InlineData("signed-agent", true)]
    [InlineData("file-key", true)]
    [InlineData("presence-dismissal", true)]
    [InlineData("presence", false)]
    public void OnlyAValidAuthorizedCutClearsTheExposureStop(string closure, bool stillOpen)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        string by = run.Estate.OperatorId;
        var operation = run.Estate.Add("operation", by,
            """{"action":"push","provider":"git","intent":"Push the test changes.","target":{"branch":"main"},"status":"not-started","exposure":{"verdict":"stop","facts":[{"kind":"holds","name":"private paths","source":"fixture repository","state":"present"}]},"evidence":[{"summary":"Test intent."}]}""");
        string request = """{"to":"PERSON","askedBy":"PERSON","action":"Review the push.","why":"The push carries outside text and private material.","recommendation":"Review the exact changes.","consequence":"The push waits.","kind":"action","destination":"fixture repository","content":[{"kind":"file","name":"review.md","hash":"HASH"}]}"""
            .Replace("PERSON", by, StringComparison.Ordinal).Replace("HASH", operation.ComputedHash, StringComparison.Ordinal);
        RecordEnvelope open = run.Estate.Add("operator-request", by, request, operation.Reference);
        Assert.Single(run.Service.Status().Json.GetProperty("exposureStops").EnumerateArray());

        if (closure is "unsigned-agent" or "signed-agent")
        {
            string words = $$$"""{"outcome":"{{{(closure == "signed-agent" ? "done" : "dismissed")}}}","reason":"Cited the operator.","operatorWords":{"by":"{{{by}}}","statement":"Leave the push here.","source":"Fixture conversation","at":"{{{open.At}}}"}}""";
            var author = closure == "signed-agent" ? new StoreSigner(new FileKeyStore(run.Service.Session.Home), run.BuilderDevice) : null;
            RecordEnvelope agentClose = run.Estate.Add("operator-request-close", run.Estate.BuilderId, words, open.Reference, signer: author);
            if (author is null)
                Assert.Contains(run.Service.Session.Load().Findings, finding => finding.Code == "signature.required" && finding.Location == agentClose.ExpectedPath);
        }
        else
        {
            // The outward-effect producer is a separate work order. Use its proposed stop records to exercise the projection,
            // and stand in for the runtime observing the author's exact signed close.
            IRecordSigner signer = closure == "file-key" ? new StoreSigner(new FileKeyStore(run.Service.Session.Home), run.OperatorDevice) : presence;
            string body = closure == "presence-dismissal" ? """{"outcome":"dismissed","reason":"The effect never goes out."}""" : """{"outcome":"done"}""";
            RecordEnvelope close = run.Estate.Add("operator-request-close", by, body, open.Reference, signer: signer);
            ExposureWriteReceipts.Remember(run.Service.Session.Home, run.Service.Session.Manifest.Estate, close,
                new(close.AtTime.UtcTicks, [], []));
            Assert.DoesNotContain(run.Service.Session.Load().Findings,
                finding => finding.Severity == Severity.Error && finding.Location.StartsWith(close.ExpectedPath, StringComparison.Ordinal));
        }

        Assert.Equal(stillOpen, run.Service.Status().Json.GetProperty("exposureStops").GetArrayLength() == 1);
        Assert.Equal(stillOpen, run.Service.Runs().ExposureStops!.Count == 1);
    }
}
