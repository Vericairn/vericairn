// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Packs.Software;
using Vericairn.Presentation;
using Vericairn.Records.Authoring;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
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
    public async Task ALaunchedAgentStepRendersItsUnprobedVerdictBeforeRepositorySelection()
    {
        using var run = new FlowFixture();
        JsonObject builder = PolicyFixture.Body(run.Estate.Builder);
        builder["agent"]!["product"] = "Claude Code";
        run.Add("principal", builder, supersedes: run.Estate.BuilderId);
        string id = Ulid.NewUlid().Value;
        var keys = new FileKeyStore(VericairnHome.Path());
        string key = RecordSigning.EncodePublicKey(keys.Create(id));
        try
        {
            RecordEnvelope device = run.Estate.Add("device", run.Estate.BuilderId,
                DeviceRecords.Body(run.Estate.BuilderId, "Fixture worker key", "other", "file-owner-only", key, ["embedded"], 3).ToJsonString(),
                id: id, signer: new StoreSigner(keys, id));
            run.Add("admission", new JsonObject
            {
                ["principal"] = run.Estate.BuilderId, ["status"] = "admitted", ["note"] = "Fixture worker admission.",
            }, subject: device.Reference);

            var shell = new ShellViewModel(root =>
            {
                var connection = new ServiceConnection(root);
                connection.Service!.Providers = new ProviderRegistry();
                connection.Service.Providers.Register(new ClaudeCodeLauncher());
                return connection;
            }, new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-prefs-launched-card")));
            MainWindow window = await fixture.Ui(() => { var w = new MainWindow(shell); w.Show(); return w; });
            try
            {
                RunCardRow rendered = await fixture.UiAsync(async () =>
                {
                    await shell.OpenEstateAsync(run.Estate.Root);
                    GoalsWorkspace page = Assert.IsType<GoalsWorkspace>(await shell.OpenGoalsAsync(run.Goal.Id));
                    return Assert.Single(page.RunCards, card => card.Heading.StartsWith("draft ·", StringComparison.Ordinal));
                });
                Assert.EndsWith("(agent)", rendered.Heading, StringComparison.Ordinal);
                Assert.Contains("Verdict · unprobed", rendered.Detail, StringComparison.Ordinal);
                Assert.Contains("goal step --check", rendered.Detail, StringComparison.Ordinal);
            }
            finally
            {
                await fixture.Ui(window.Close);
            }
        }
        finally
        {
            keys.Remove(id);
        }
    }

    [Fact]
    public async Task ASettledRunRendersAuditSignalsAndKeepsItsReadingIntervalOpen()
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
        JsonElement group = Assert.Single(service.Status().Json.GetProperty("readingRunsByMachine").EnumerateArray());
        Assert.Equal(intent.Id, Assert.Single(group.GetProperty("runs").EnumerateArray()).GetString());

        var shell = new ShellViewModel(r => new ServiceConnection(r), new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-prefs-settled-card")));
        MainWindow window = await fixture.Ui(() => { var w = new MainWindow(shell); w.Show(); return w; });
        try
        {
            GoalsWorkspace page = await fixture.UiAsync(async () =>
            {
                await shell.OpenEstateAsync(run.Estate.Root);
                return Assert.IsType<GoalsWorkspace>(await shell.OpenGoalsAsync(run.Goal.Id));
            });
            await fixture.Ui(() =>
            {
                Assert.Same(page, shell.SelectedDocument);
                window.UpdateLayout();
                Assert.True(page.HasRunCards);
                ListBox list = Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<ListBox>(),
                    control => AutomationProperties.GetName(control) == "Run cards");
                Assert.Same(page.RunCards, list.ItemsSource);
                RunCardRow rendered = Assert.Single(list.Items.OfType<RunCardRow>(),
                    row => row.Heading.Contains(intent.Id, StringComparison.Ordinal));
                Assert.Contains("known-failure", rendered.Heading, StringComparison.Ordinal);
                Assert.Contains("Audit signals", rendered.Detail, StringComparison.Ordinal);
                Assert.Contains("scope-read (warning)", rendered.Detail, StringComparison.Ordinal);
                Assert.Contains("The worker observed a read outside the workspace.", rendered.Detail, StringComparison.Ordinal);
                Assert.Contains("Exposure interval open", rendered.Detail, StringComparison.Ordinal);
            });
        }
        finally
        {
            await fixture.Ui(window.Close);
        }
    }
}
