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
    [Fact]
    public async Task TheGoalsWorkspaceShowsWaitingWorkUnderItsStep()
    {
        using var placed = new PlacedWorkSurfaceFixture();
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
                StepRow step = Assert.Single(page.Steps, s => s.Key == "placed-work");
                Assert.Equal(["ART-2", "SONG-2"], step.WaitingWork.Select(order => order.Key));
                Assert.Equal(Assert.Single(expected.Steps, s => s.Key == step.Key).WaitingWork, step.WaitingWork);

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
        }
        finally
        {
            await fixture.Ui(window.Close);
        }
    }
}
