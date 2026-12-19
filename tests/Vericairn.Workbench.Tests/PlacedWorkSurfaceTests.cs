// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Presentation;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

[Collection("workbench")]
public sealed class PlacedWorkSurfaceTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task TheGoalsWorkspaceShowsWaitingWorkUnderItsStep(bool closeRun, bool reviews)
    {
        using var placed = new PlacedWorkSurfaceFixture(reviews);
        string root = placed.Run.Estate.Root;
        string goal = placed.Run.Goal.Id;
        using EstateService service = EstateService.Open(root);
        GoalPresentation expected = GoalPresentation.From(service.Goal(goal)!.Json, service.GoalNext(goal)!.Json);

        var shell = new ShellViewModel(r => new ServiceConnection(r), new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-prefs-waiting")));
        MainWindow window = await fixture.Ui(() => { var w = new MainWindow(shell); w.Show(); return w; });
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(root, cancellationToken: TestContext.Current.CancellationToken));
            await fixture.UiAsync(() => shell.OpenGoalsAsync(goal, TestContext.Current.CancellationToken));
            await fixture.Ui(() =>
            {
                GoalsWorkspace page = Assert.IsType<GoalsWorkspace>(shell.SelectedDocument);
                StepRow[] routes = page.Steps.Where(s => s.Key == "placed-work").ToArray();
                Assert.Equal(reviews ? 2 : 1, routes.Length);
                StepRow step = Assert.Single(routes, s => s.WaitingWork.Count > 0);
                Assert.Equal(["ART-2", "SONG-2"], step.WaitingWork.Select(order => order.Key));
                Assert.Equal(expected.Steps.Where(s => s.Key == step.Key).SelectMany(s => s.WaitingWork), step.WaitingWork);

                window.UpdateLayout();
                ListBox steps = Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<ListBox>(), list => AutomationProperties.GetName(list) == "Steps");
                int index = page.Steps.IndexOf(step);
                steps.ScrollIntoView(index);
                window.UpdateLayout();
                Control row = Assert.IsAssignableFrom<Control>(steps.ContainerFromIndex(index));
                ItemsControl waiting = Assert.Single(row.GetVisualDescendants().OfType<ItemsControl>(),
                    items => AutomationProperties.GetName(items) == "Waiting placed work");
                Assert.Same(step.WaitingWork, waiting.ItemsSource);
            });

            if (closeRun)
            {
                placed.Close();
                await fixture.UiAsync(() => shell.OpenGoalsAsync(goal, TestContext.Current.CancellationToken));
                await fixture.Ui(() =>
                {
                    GoalsWorkspace page = Assert.IsType<GoalsWorkspace>(shell.SelectedDocument);
                    StepRow step = Assert.Single(page.Steps, s => s.Key == "placed-work");
                    Assert.Empty(step.WaitingWork);
                });
            }
        }
        finally
        {
            await fixture.Ui(window.Close);
        }
    }
}
