// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

[Collection("workbench")]
public sealed class AssignmentNavigationTests(HeadlessFixture fixture)
{
    private const string Order = """{"key":"W-1","kind":"ordinary","title":"Build the widget","intent":"Exercise the loop.","scope":["widget"],"exitQuestion":"Does it build?","inputs":[],"deliverables":["widget.txt"]}""";
    private const string Brief = """{"outcome":"A widget.","sources":[],"permittedChanges":["the widget sources"],"prohibitedEffects":["no publication"],"workspace":["example repository"],"limits":[],"expectedOutputs":["widget.txt"],"reviewCriteria":["tests pass"],"recovery":"Record a result before stopping."}""";
    private const string Completed = """{"outcome":"completed","summary":"Done.","outputs":[],"evidence":[],"checks":[{"name":"tests","outcome":"passed","summary":"Pass."}],"limitations":[],"unresolvedEffects":[],"nextStep":"none"}""";

    [Theory]
    [InlineData(1200, 800, false)]
    [InlineData(1200, 800, true)]
    [InlineData(720, 480, false)]
    [InlineData(720, 480, true)]
    public async Task TheLatestResultButtonOpensTheLatestResultWithAnOlderAttemptSelected(int width, int height, bool dark)
    {
        AssignmentScenario scenario = SeedAssignment(completeSecondAttempt: true);
        await WithAssignmentAsync(scenario, width, height, dark, async (window, page) =>
        {
            AttemptView older = Assert.Single(page.Attempts, attempt => attempt.ResultId == scenario.FirstResult);
            FindAttempts(window, page).SelectedItem = older;
            Assert.Same(older, page.SelectedAttempt);
            Button button = Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<Button>(), control => control.Content is "Review the latest result");
            button.BringIntoView();
            button.Focus();
            Assert.Same(button, window.FocusManager?.GetFocusedElement());
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            await window.Shell.PendingOperation;

            ReviewWorkspace review = Assert.IsType<ReviewWorkspace>(window.Shell.SelectedDocument);
            Assert.Equal(scenario.SecondResult, review.SubjectId);
        });
    }

    [Theory]
    [InlineData(1200, 800, false)]
    [InlineData(1200, 800, true)]
    [InlineData(720, 480, false)]
    [InlineData(720, 480, true)]
    public async Task EnterAndDoubleTapOpenOnlyTheSelectedAttemptsResult(int width, int height, bool dark)
    {
        AssignmentScenario scenario = SeedAssignment(completeSecondAttempt: false);
        await WithAssignmentAsync(scenario, width, height, dark, async (window, page) =>
        {
            int finished = page.Attempts.ToList().FindIndex(attempt => attempt.ResultId == scenario.FirstResult);
            int unfinished = page.Attempts.ToList().FindIndex(attempt => attempt.ResultId is null);
            Assert.Equal(2, page.Attempts.Count);
            Assert.True(finished >= 0 && unfinished >= 0);

            await OpenFromKeyboardAsync(window, page, unfinished);
            Assert.Same(page, window.Shell.SelectedDocument);

            // Exercise the pointer with the same assignment still open after an unfinished Enter.
            ListBox list = FindAttempts(window, page);
            await DoubleTapAsync(window, list, unfinished);
            Assert.Same(page, window.Shell.SelectedDocument);

            await DoubleTapAsync(window, list, finished);
            Assert.Equal(scenario.FirstResult, Assert.IsType<ReviewWorkspace>(window.Shell.SelectedDocument).SubjectId);
        });

        // Opening a review replaces the assignment tab's visual tree. Start from a newly loaded page for Enter.
        await WithAssignmentAsync(scenario, width, height, dark, async (window, page) =>
        {
            int finished = page.Attempts.ToList().FindIndex(attempt => attempt.ResultId == scenario.FirstResult);
            Assert.True(finished >= 0);
            await OpenFromKeyboardAsync(window, page, finished);
            Assert.Equal(scenario.FirstResult, Assert.IsType<ReviewWorkspace>(window.Shell.SelectedDocument).SubjectId);
        });
    }

    private async Task WithAssignmentAsync(AssignmentScenario scenario, int width, int height, bool dark, Func<MainWindow, AssignmentDocument, Task> check)
    {
        var shell = new ShellViewModel(root => new ServiceConnection(root), new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-prefs-attempts"))) { ActingOverride = scenario.Operator };
        MainWindow window = await fixture.Ui(() =>
        {
            var candidate = new MainWindow(shell) { Width = width, Height = height, RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
            candidate.Show();
            return candidate;
        });
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(scenario.Root, TestContext.Current.CancellationToken));
            await fixture.UiAsync(async () =>
            {
                AssignmentDocument page = Assert.IsType<AssignmentDocument>(await shell.OpenAssignmentAsync(scenario.Assignment, TestContext.Current.CancellationToken));
                window.UpdateLayout();
                await check(window, page);
            });
        }
        finally
        {
            await fixture.Ui(window.Close);
        }
    }

    private static ListBox FindAttempts(MainWindow window, AssignmentDocument page)
    {
        window.UpdateLayout();
        return Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<ListBox>(),
            list => ReferenceEquals(list.DataContext, page) && AutomationProperties.GetName(list) == "Attempts");
    }

    private static Control BringAttemptIntoView(MainWindow window, ListBox list, int index)
    {
        // The attempts are the last section in the page. In the compact window, first expose the list
        // in the page's outer scroll viewport so its virtualizing panel can realize the target row.
        ScrollViewer pageScroll = list.GetVisualAncestors().OfType<ScrollViewer>().First();
        pageScroll.ScrollToEnd();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        list.ScrollIntoView(index);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Control row = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(index));
        row.BringIntoView();
        window.UpdateLayout();

        // The list's inner scroll viewer can handle BringIntoView while the row is clipped by the page.
        Point center = Assert.IsType<Point>(row.TranslatePoint(new Point(0, row.Bounds.Height / 2), pageScroll));
        double middle = pageScroll.Viewport.Height / 2;
        if (center.Y < 0 || center.Y >= pageScroll.Viewport.Height)
        {
            pageScroll.Offset = new Vector(pageScroll.Offset.X, Math.Max(0, pageScroll.Offset.Y + center.Y - middle));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            row = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(index));
        }

        return row;
    }

    private static async Task OpenFromKeyboardAsync(MainWindow window, AssignmentDocument page, int index)
    {
        ListBox list = FindAttempts(window, page);
        list.SelectedIndex = index;
        Control row = BringAttemptIntoView(window, list, index);
        row.Focus();
        Assert.Same(row, window.FocusManager?.GetFocusedElement());
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await window.Shell.PendingOperation;
    }

    private static async Task DoubleTapAsync(MainWindow window, ListBox list, int index)
    {
        Control row = BringAttemptIntoView(window, list, index);
        Point point = Assert.IsType<Point>(row.TranslatePoint(new Point(index == 0 ? 12 : 32, row.Bounds.Height / 2), window));
        window.MouseMove(point, RawInputModifiers.None);
        var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(point));
        Assert.Contains(row, hit.GetSelfAndVisualAncestors());

        int doubleTaps = 0;
        void CountDoubleTap(object? sender, TappedEventArgs args) => doubleTaps++;
        list.AddHandler(InputElement.DoubleTappedEvent, CountDoubleTap, handledEventsToo: true);
        try
        {
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Assert.Equal(index, list.SelectedIndex);

            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Assert.Equal(1, doubleTaps);
        }
        finally
        {
            list.RemoveHandler(InputElement.DoubleTappedEvent, CountDoubleTap);
        }

        await window.Shell.PendingOperation;
    }

    private static AssignmentScenario SeedAssignment(bool completeSecondAttempt)
    {
        string root = Seed.Temp("wb-attempts"), scratch = Seed.Temp("wb-attempts-scratch");
        string op = Seed.Init(root);
        string agent = Seed.Admit(root, op, scratch, "Agent One", "agent", "contributor");
        using EstateService api = EstateService.Open(root);
        Assert.True(api.NewRecord(new("work-order", op, Seed.Json(Order))).Ok);
        WriteOutcome assignment = api.Assign(new("W-1", agent, op, Seed.Json(Brief)));
        Assert.True(assignment.Ok, assignment.Problem?.Message);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        string StartAttempt(string workspace, int secondsAgo)
        {
            string at = now.AddSeconds(-secondsAgo).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            WriteOutcome attempt = api.Attempt(new(assignment.Written!.Id, agent, workspace, "Build it.", At: at));
            Assert.True(attempt.Ok, attempt.Problem?.Message);
            return attempt.Written!.Id;
        }

        string FinishAttempt(string attempt)
        {
            WriteOutcome result = api.Result(new(attempt, agent, Seed.Json(Completed)));
            Assert.True(result.Ok, result.Problem?.Message);
            return result.Written!.Id;
        }

        string first = FinishAttempt(StartAttempt("a first workspace", 30));
        string second = StartAttempt("a second workspace", 1);
        return new(root, op, assignment.Written!.Id, first, completeSecondAttempt ? FinishAttempt(second) : null);
    }

    private sealed record AssignmentScenario(string Root, string Operator, string Assignment, string FirstResult, string? SecondResult);
}
