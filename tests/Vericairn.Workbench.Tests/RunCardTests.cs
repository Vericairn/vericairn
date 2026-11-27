// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Presentation;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

[Collection("workbench")]
public sealed class RunCardTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task GoalsShowsEachStepsRecordedSourcesAndVerdictWithoutTakingTheStep()
    {
        using var run = new FlowFixture(rolesOf: flow => new JsonArray(FlowFixture.Role("writer", flow.Estate.OperatorId)));
        using var service = EstateService.Open(run.Estate.Root);
        int records = run.Estate.Load().ById.Count;

        JsonElement next = service.GoalNext(run.Goal.Id)!.Json;
        JsonElement card = Assert.Single(next.GetProperty("runCards").EnumerateArray(), c => c.GetProperty("step").GetString() == "draft");
        JsonElement exposure = card.GetProperty("exposure");
        Assert.Equal("pass", exposure.GetProperty("verdict").GetString());
        Assert.Contains(exposure.GetProperty("facts").EnumerateArray(), fact =>
            fact.GetProperty("source").GetString() == run.Work.Reference.ToString());

        var shell = new ShellViewModel(r => new ServiceConnection(r), new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-prefs-run-card")));
        MainWindow window = await fixture.Ui(() => { var w = new MainWindow(shell); w.Show(); return w; });
        try
        {
            IReadOnlyList<RunCardRow> cards = await fixture.UiAsync(async () =>
            {
                await shell.OpenEstateAsync(run.Estate.Root);
                GoalsWorkspace page = Assert.IsType<GoalsWorkspace>(await shell.OpenGoalsAsync(run.Goal.Id));
                Assert.True(page.HasRunCards);
                return page.RunCards.ToArray();
            });
            RunCardRow rendered = Assert.Single(cards, row => row.Heading.StartsWith("draft ·", StringComparison.Ordinal));
            Assert.Contains(run.Work.ComputedHash, rendered.Detail, StringComparison.Ordinal);
            Assert.Contains("Verdict · pass", rendered.Detail, StringComparison.Ordinal);
            Assert.Equal(records, run.Estate.Load().ById.Count);
        }
        finally
        {
            await fixture.Ui(window.Close);
        }
    }

    [Fact]
    public void ASettledRunShowsRecordedAuditSignalsAndLeavesLegacyExposureUnknown()
    {
        using var run = new FlowFixture();
        RecordEnvelope assignment = run.Assign("draft", run.Estate.BuilderId);
        var body = new JsonObject
        {
            ["provider"] = "stand-in", ["action"] = "agent-run", ["identity"] = "run-card", ["intent"] = "Carry the draft.",
            ["target"] = new JsonObject { ["assignment"] = assignment.Id, ["principal"] = run.Estate.BuilderId, ["workspace"] = "song", ["goal"] = run.Goal.Id },
            ["status"] = "not-started", ["evidence"] = new JsonArray(), ["cap"] = new JsonObject { ["wallMinutes"] = 10, ["attemptsPerStep"] = 2 },
        };
        RecordEnvelope intent = run.Add("operation", body);
        body["status"] = "dispatched";
        body["dispatchedAt"] = intent.At;
        RecordEnvelope dispatched = run.Add("operation", body, supersedes: intent.Id);
        body["status"] = "known-failure";
        body["observed"] = new JsonObject { ["at"] = dispatched.At, ["summary"] = "The run stopped." };
        body["usage"] = new JsonObject { ["wallMinutes"] = 1, ["unreported"] = new JsonArray() };
        body["signals"] = new JsonArray(new JsonObject
        {
            ["code"] = "scope-read", ["severity"] = "warning", ["at"] = dispatched.At, ["summary"] = "The worker observed a read outside the workspace.",
        });
        run.Add("operation", body, supersedes: dispatched.Id);

        using var service = EstateService.Open(run.Estate.Root);
        JsonElement cards = service.GoalNext(run.Goal.Id)!.Json.GetProperty("runCards");
        JsonElement card = Assert.Single(cards.EnumerateArray(), c => c.TryGetProperty("run", out JsonElement id) && id.GetString() == intent.Id);
        Assert.Equal("draft", card.GetProperty("step").GetString());
        Assert.Equal("known-failure", card.GetProperty("state").GetString());
        Assert.False(card.TryGetProperty("exposure", out JsonElement recordedExposure) && recordedExposure.ValueKind == JsonValueKind.Object);
        Assert.Equal("scope-read", Assert.Single(card.GetProperty("signals").EnumerateArray()).GetProperty("code").GetString());
    }
}
