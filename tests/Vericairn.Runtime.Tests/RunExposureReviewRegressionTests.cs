// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class RunExposureReviewRegressionTests(ITestOutputHelper output)
{
    private static RunAdmissionService Admission(RunEstate run) =>
        (RunAdmissionService)typeof(EstateService).GetField("runAdmission", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(run.Service)!;

    private static string WriteRepository(RunEstate run, string title)
    {
        string name = "probe-" + Vericairn.Records.Identity.Ulid.NewUlid().Value.ToLowerInvariant();
        WriteOutcome written = run.Service.NewRecord(new("resource", run.Estate.OperatorId,
            RunEstate.Json($$"""{"kind":"repository","name":"{{name}}","role":"A probe.","location":{"rootCommit":"{{new string('a', 40)}}"},"visibility":"private"}""")));
        Assert.True(written.Ok, $"{title}: {written.Problem?.Message} {string.Join(" | ", written.Problem?.Findings.Select(f => f.Message) ?? [])}");
        return written.Written!.Id;
    }

    private string[] Of(RunEstate run, string id)
    {
        EstateModel model = run.Service.Session.Load();
        RecordEnvelope record = model.ById[id];
        string[] found = Admission(run).Origins(model).Of(record).Select(o => $"{o.Source} holds={o.Holds} reads={o.Reads} unknown={o.Unknown}").ToArray();
        output.WriteLine($"{id} signatures={record.Signatures.Count} origins=[{string.Join("; ", found)}] canCut-blocked={found.Length > 0}");
        return found;
    }

    [Fact]
    public void AWriteAfterALegacySettlementHasNoReadingOrigin()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        // A run recorded before the change: no execution.exposure, settled, and never journaled with a local write time.
        (string intent, _) = ReadingRunListingTheOperator(run, null, legacy: true);
        run.Service.EnableEvents(Path.Combine(run.Scratch, "live"));
        run.Service.DeriveEvents();
        output.WriteLine("legacy run in flight: " + AgentRuns.Find(run.Service.Session.Load(), intent)?.InFlight);
        string after = WriteRepository(run, "after the legacy run settled, journal enabled");
        run.Service.DeriveEvents();
        Assert.Empty(Of(run, after));
    }

    private (string Intent, string Settled) ReadingRunListingTheOperator(RunEstate run, SteppedClock? clock, bool legacy = false)
    {
        string keys = Path.Combine(Vericairn.Records.Signing.VericairnHome.Path(), "keys");
        string key = Directory.EnumerateFiles(keys).Single(f => Path.GetFileName(f).StartsWith(run.OperatorDevice, StringComparison.Ordinal));
        string aside = Path.Combine(run.Scratch, "operator-key-aside");
        File.Move(key, aside);
        RunResponse real = run.Start("generic", "generic", run.Report("real"));
        Assert.True(real.Ok, real.Message);
        run.Settled(real.Run);
        File.Move(aside, key);
        EstateModel model = run.Service.Session.Load();
        AgentRuns.Run found = AgentRuns.Find(model, real.Run)!;
        var intentBody = System.Text.Json.Nodes.JsonNode.Parse(found.Intent.Body.GetRawText())!.AsObject();
        intentBody["identity"] = "agent-run:probe";
        var exposure = intentBody["execution"]!["exposure"]!.AsObject();
        output.WriteLine("real intent exposure: " + exposure.ToJsonString());
        exposure["listedDevices"] = new System.Text.Json.Nodes.JsonArray(run.OperatorDevice);
        exposure["machineDevices"] = new System.Text.Json.Nodes.JsonArray(run.OperatorDevice);
        intentBody["cap"]!["wallMinutes"] = 1;
        if (legacy) intentBody["execution"]!.AsObject().Remove("exposure");
        WriteOutcome intent = run.Service.NewRecord(new("operation", run.Estate.OperatorId, JsonSerializer.SerializeToElement(intentBody), $"assignment:{found.Intent.Subject!.Id}:{found.Intent.Subject.Hash}"));
        output.WriteLine($"intent ok={intent.Ok} {intent.Problem?.Message} {string.Join(" | ", intent.Problem?.Findings.Select(f => f.Message) ?? [])}");
        Assert.True(intent.Ok);
        run.Service.DeriveEvents();
        clock?.Advance(TimeSpan.FromMinutes(1));
        if (!legacy)
        {
            string during = WriteRepository(run, "during the reading run");
            Assert.NotEmpty(Of(run, during));
        }
        clock?.Advance(TimeSpan.FromMinutes(1));
        intentBody["status"] = "canceled";
        intentBody["observed"] = new System.Text.Json.Nodes.JsonObject { ["summary"] = "Cancelled before dispatch.", ["at"] = "2026-11-27T00:00:00Z" };
        WriteOutcome settled = run.Service.NewRecord(new("operation", run.Estate.OperatorId, JsonSerializer.SerializeToElement(intentBody), $"assignment:{found.Intent.Subject!.Id}:{found.Intent.Subject.Hash}", intent.Written!.Id));
        output.WriteLine($"settled ok={settled.Ok} {settled.Problem?.Message} {string.Join(" | ", settled.Problem?.Findings.Select(f => f.Message) ?? [])}");
        Assert.True(settled.Ok);
        run.Service.DeriveEvents();
        clock?.Advance(TimeSpan.FromMinutes(1));
        return (intent.Written.Id, settled.Written!.Id);
    }

    [Fact]
    public void ASettledReadingRunStaysClosedAfterJournalRetention()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        var clock = new SteppedClock(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        run.Service.EnableEvents(Path.Combine(run.Scratch, "live"), clock);
        run.Service.DeriveEvents();
        ReadingRunListingTheOperator(run, clock);
        string soon = WriteRepository(run, "a minute after settlement");
        run.Service.DeriveEvents();
        Assert.Empty(Of(run, soon));

        clock.Advance(TimeSpan.FromDays(8));
        WriteRepository(run, "eight days later, first");
        run.Service.DeriveEvents();
        clock.Advance(TimeSpan.FromMinutes(1));
        string late = WriteRepository(run, "eight days later, second");
        run.Service.DeriveEvents();
        Assert.Empty(Of(run, late));
        Assert.Empty(Of(run, soon));
    }

    [Fact]
    public void AnEmbeddedReadingRunClosesAtSettlement()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        ReadingRunListingTheOperator(run, null);
        string after = WriteRepository(run, "after settlement, no daemon journal");
        Assert.Empty(Of(run, after));
    }

    [Fact]
    public void TheGuardRefusesAnUnrecordedFileKeyPlantedInTheActiveHome()
    {
        using var run = new RunEstate(recordFormat: 3);
        // A key file for a device this estate does not record and the new inventory never saw: another estate's person's key made
        // before the upgrade, or copied or recovered onto the machine. It sits in the same owner-only keys directory.
        string foreign = Vericairn.Records.Identity.Ulid.NewUlid().Value;
        var store = new Vericairn.Records.Signing.FileKeyStore(Vericairn.Records.Signing.VericairnHome.Path());
        store.Create(foreign);
        try
        {
            var request = new RunStartRequest(run.Assignment, "generic", run.Estate.BuilderId, run.Estate.OperatorId, run.Resource,
                Settings: new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = FakeHarness.Setting("generic", run.Report("foreign")) });
            RunResponse? refused = RunAdmissionServiceTests.Admission(run, new object()).Prepare(request, null, out var admitted, out _);
            Assert.NotNull(refused);
            Assert.False(refused.Ok);
            Assert.Contains(foreign, refused.Message, StringComparison.Ordinal);
            Assert.Null(admitted);
        }
        finally { store.Remove(foreign); }
    }

    [Fact]
    public void AWorkOrderReviewCannotCarryARenderedHashYet()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        EstateModel model = run.Service.Session.Load();
        RecordEnvelope order = WorkView.FindOrder(model, "W-1")!;
        WriteOutcome review = run.Service.NewRecord(new("review", run.Estate.OperatorId, JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["independence"] = "self", ["outcome"] = "pass", ["summary"] = "A person read this exact work order.",
            ["findings"] = Array.Empty<string>(), ["renderedHash"] = order.ComputedHash,
        }), $"work-order:{order.Id}:{order.ComputedHash}"));
        output.WriteLine($"review ok={review.Ok} {string.Join(" | ", review.Problem?.Findings.Select(f => f.Code + " " + f.Message) ?? [])}");
        Assert.False(review.Ok);
        Assert.Contains(review.Problem!.Findings, f => f.Code == "review.range");
    }
}
