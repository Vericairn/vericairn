// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation;
using Avalonia.Controls;
using Vericairn.Presentation;
using Vericairn.Remote;

namespace Vericairn.Remote.Tests;

public sealed class RemotePlacedWorkTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task RemoteShowsTheSameWaitingWorkAsGoalNext()
    {
        using var placed = new PlacedWorkSurfaceFixture();
        using var connections = new FakeConnections(placed.Run.Estate.Root);
        string goal = placed.Run.Goal.Id;
        GoalPresentation expected = GoalPresentation.From(connections.Service.Goal(goal)!.Json, connections.Service.GoalNext(goal)!.Json);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                ListBox list = Assert.Single(view.GetLogicalDescendantsOfType<ListBox>().Distinct(),
                    control => AutomationProperties.GetName(control) == "Placed work that run steps wait on");
                Assert.True(list.IsEffectivelyVisible);
                Assert.Same(model.WaitingSteps, list.ItemsSource);
                WaitingStepRow step = Assert.Single(model.WaitingSteps);
                Assert.Equal("placed-work", step.Name);
                Assert.Equal(["ART-2", "SONG-2"], step.WaitingWork.Select(order => order.Key));
                Assert.Equal(Assert.Single(expected.Steps, s => s.Key == step.Name).WaitingWork, step.WaitingWork);
                RemoteVoiceOverCardTests.AssertInformationCard(window, list, step.Heading, step.Detail);

                placed.Accept(placed.Second);
                await model.RefreshCommand.ExecuteAsync();
                Assert.Equal("SONG-2", Assert.Single(Assert.Single(model.WaitingSteps).WaitingWork).Key);
                placed.Accept(placed.First);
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
}
