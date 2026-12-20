// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Vericairn.Presentation;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Remote;

namespace Vericairn.Remote.Tests;

public sealed class RemotePlacedWorkTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RemoteShowsTheSameWaitingWorkAsGoalNext(bool closeRun, bool reviews)
    {
        using var placed = new PlacedWorkSurfaceFixture(reviews);
        using var connections = new FakeConnections(placed.Run.Estate.Root);
        string goal = placed.Run.Goal.Id;
        var clock = new InspectionClock();
        connections.Service.FlowClock = clock;
        GoalPresentation expected = GoalPresentation.From(connections.Service.Goal(goal)!.Json, connections.Service.GoalNext(goal)!.Json);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, clock);
            model.SelectedArea = 0;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                ListBox list = Assert.Single(view.GetLogicalDescendantsOfType<ListBox>().Distinct(),
                    control => AutomationProperties.GetName(control) == "Placed work that run steps wait on");
                Assert.True(list.IsEffectivelyVisible);
                Assert.Equal($"Last runtime read at {RecordParser.FormatTimestamp(clock.GetUtcNow())}.", AutomationProperties.GetHelpText(list));
                Assert.Same(model.WaitingSteps, list.ItemsSource);
                WaitingStepRow step = Assert.Single(model.WaitingSteps);
                Assert.Equal("placed-work", step.Name);
                Assert.Equal(["ART-2", "SONG-2"], step.WaitingWork.Select(order => order.Key));
                Assert.Equal(reviews ? 2 : 1, expected.Steps.Count(s => s.Key == step.Name));
                Assert.Equal(expected.Steps.Where(s => s.Key == step.Name).SelectMany(s => s.WaitingWork), step.WaitingWork);
                RemoteVoiceOverCardTests.AssertInformationCard(window, list, step.Heading, step.Detail);

                if (closeRun)
                {
                    connections.RewriteStatus = status => new(status.Text, status.Json, status.HasErrors);
                    await model.RefreshCommand.ExecuteAsync();
                    Assert.Single(model.WaitingSteps);
                    Assert.Equal($"Historical as of {RecordParser.FormatTimestamp(placed.Run.Estate.Clock)}, the estate's newest record.",
                        AutomationProperties.GetHelpText(list));
                    connections.RewriteStatus = null;
                    placed.Close();
                }
                else
                {
                    placed.Accept(placed.Second);
                    await model.RefreshCommand.ExecuteAsync();
                    Assert.Equal("SONG-2", Assert.Single(Assert.Single(model.WaitingSteps).WaitingWork).Key);
                    placed.Accept(placed.First);
                }

                await model.RefreshCommand.ExecuteAsync();
                Assert.Empty(model.WaitingSteps);
                Assert.False(list.IsVisible);
            }
            finally
            {
                window.Close();
            }
            return true;
        });
    }

    [Fact]
    public async Task RemoteDropsWaitingWorkWhenTheLiveDeadlineSkipsTheStep()
    {
        using var placed = new PlacedWorkSurfaceFixture(timing: new JsonObject
        {
            ["delay"] = new JsonObject { ["after"] = "PT1M", ["from"] = "activation" },
            ["deadline"] = "PT1H", ["missed"] = "skip",
        });
        placed.Accept(placed.Second);
        AssertValid(placed.Run);
        using var connections = new FakeConnections(placed.Run.Estate.Root);
        var clock = new WaitingClock(placed.Run.Estate.Clock.AddMinutes(10));
        connections.Service.FlowClock = clock;
        string goal = placed.Run.Goal.Id;
        string canonical = connections.Service.Status().Json.GetRawText();
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, clock);
            Assert.Equal("SONG-2", Assert.Single(Assert.Single(model.WaitingSteps).WaitingWork).Key);

            clock.Now = clock.Now.AddHours(2);
            StepRow skipped = GoalStep(connections, goal);
            Assert.Equal("off", skipped.Status);
            Assert.Empty(skipped.WaitingWork);
            Assert.Equal(canonical, connections.Service.Status().Json.GetRawText());
            await model.RefreshCommand.ExecuteAsync();
            Assert.Empty(model.WaitingSteps);
            return true;
        });
    }

    [Fact]
    public async Task RemoteDropsTheSponsorWhenAssignmentAuthorityExpiresBetweenRecords()
    {
        using var placed = new PlacedWorkSurfaceFixture();
        FlowFixture run = placed.Run;
        RecordEnvelope sponsor = run.Add("principal", new JsonObject
        {
            ["kind"] = "human", ["name"] = "Test Sponsor", ["roles"] = new JsonArray("contributor"),
        });
        DateTimeOffset expires = run.Estate.Clock.AddHours(1);
        run.Add("authority", new JsonObject
        {
            ["grantee"] = sponsor.Id, ["scope"] = new JsonArray("spending"), ["reserved"] = new JsonArray(),
            ["conditions"] = new JsonArray(), ["basis"] = run.Policies.Decision.Id,
        });
        run.Add("authority", new JsonObject
        {
            ["grantee"] = sponsor.Id, ["scope"] = new JsonArray("local-engineering"), ["reserved"] = new JsonArray(),
            ["conditions"] = new JsonArray(), ["basis"] = run.Policies.Decision.Id, ["expires"] = RecordParser.FormatTimestamp(expires),
        });
        JsonObject body = run.GoalBody();
        body["sponsor"] = sponsor.Id;
        RecordEnvelope goal = run.Add("goal", body, supersedes: run.Goal.Id);
        run.Estate.Add("goal-status", sponsor.Id, """{"status":"active","note":"The sponsor activated the goal."}""", goal.Reference);
        AssertValid(run);
        using var connections = new FakeConnections(run.Estate.Root);
        var clock = new WaitingClock(run.Estate.Clock.AddMinutes(10));
        connections.Service.FlowClock = clock;
        string canonical = connections.Service.Status().Json.GetRawText();
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, clock);
            Assert.All(Assert.Single(model.WaitingSteps).WaitingWork, row => Assert.Equal(sponsor.Id, row.WaitsOn));

            clock.Now = expires.AddMinutes(1);
            IReadOnlyList<WaitingWorkRow> goalRows = GoalStep(connections, goal.Id).WaitingWork;
            Assert.Equal(2, goalRows.Count);
            Assert.All(goalRows, row => Assert.Null(row.WaitsOn));
            Assert.Equal(canonical, connections.Service.Status().Json.GetRawText());
            await model.RefreshCommand.ExecuteAsync();
            Assert.Equal(goalRows, Assert.Single(model.WaitingSteps).WaitingWork);
            return true;
        });
    }

    private static StepRow GoalStep(FakeConnections connections, string goal) =>
        Assert.Single(GoalPresentation.From(connections.Service.Goal(goal)!.Json, connections.Service.GoalNext(goal)!.Json).Steps,
            step => step.Key == "placed-work");

    private static void AssertValid(FlowFixture run) =>
        Assert.DoesNotContain(run.Estate.Load().Findings, finding => finding.Severity == Severity.Error);

    private sealed class WaitingClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
