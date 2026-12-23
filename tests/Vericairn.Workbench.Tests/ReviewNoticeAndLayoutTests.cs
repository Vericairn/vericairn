// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Vericairn.Protocol;

namespace Vericairn.Workbench.Tests;

[Collection("workbench")]
public sealed class ReviewNoticeAndLayoutTests(HeadlessFixture fixture)
{
    private const string Order = """{"key":"W-1","kind":"ordinary","title":"Read the manuscript","intent":"Review before publication.","scope":["manuscript"],"exitQuestion":"Is the manuscript ready?","inputs":[],"deliverables":["manuscript"]}""";
    private const string Brief = """{"outcome":"A reading copy.","sources":[],"permittedChanges":["manuscript"],"prohibitedEffects":["no publication"],"workspace":["draft"],"limits":[],"expectedOutputs":["manuscript"],"reviewCriteria":["all chapters present"],"recovery":"Record a result before stopping."}""";
    private const string Completed = """{"outcome":"completed","summary":"The manuscript is ready.","outputs":[],"evidence":[],"checks":[{"name":"chapters","outcome":"passed","summary":"All chapters are present."}],"limitations":[],"unresolvedEffects":[],"nextStep":"none"}""";
    private const string Review = """{"independence":"operator","outcome":"pass","summary":"The manuscript is ready for the second reader and all its chapters are present.","findings":[]}""";
    private static readonly string[] ReviewCommands = ["Check the subject", "Read this exact subject", "Send the review", "Send the acceptance"];
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1200, 800, false)]
    [InlineData(1200, 800, true)]
    [InlineData(720, 480, false)]
    [InlineData(720, 480, true)]
    public async Task AnUnreadableListOnOpenAndReopenFocusesTheLiveExplanation(int width, int height, bool dark)
    {
        await WithWindowAsync(width, height, dark, async (window, connection, assignment, result, _) =>
        {
            ShellViewModel shell = window.Shell;
            AssignmentDocument source = Assert.IsType<AssignmentDocument>(await shell.OpenAssignmentAsync(assignment, Token));
            bool unreadable = true;
            connection.Intercept = (method, arguments, call) => unreadable && method == nameof(IEstateApi.RecordsAsync) && Equals(arguments[0], "review")
                ? Task.FromException<IReadOnlyList<RecordResponse>>(new JsonException("The review listing is unreadable."))
                : call();

            await OpenReviewFromKeyboardAsync(window);
            Assert.Same(source, shell.SelectedDocument);
            Assert.Empty(shell.Documents.OfType<ReviewWorkspace>());
            Assert.Contains("Open the subject again", shell.Status, StringComparison.Ordinal);
            AssertFocusedNotice(window, shell.Status);

            unreadable = false;
            await OpenReviewFromKeyboardAsync(window);
            ReviewWorkspace draft = Assert.IsType<ReviewWorkspace>(shell.SelectedDocument);
            Assert.Equal(result, draft.SubjectId);
            Keys.Focus(window, "Review summary");
            Keys.Type(window, "Read through the first two chapters.", "Review summary");

            unreadable = true;
            shell.SelectedDocument = source;
            await OpenReviewFromKeyboardAsync(window);
            Assert.Same(source, shell.SelectedDocument);
            Assert.Same(draft, Assert.Single(shell.Documents.OfType<ReviewWorkspace>()));
            Assert.Equal("Read through the first two chapters.", draft.ReviewSummary);
            AssertFocusedNotice(window, shell.Status);
        });
    }

    [Theory]
    [InlineData(1200, 800, false, false)]
    [InlineData(1200, 800, true, true)]
    [InlineData(720, 480, false, true)]
    [InlineData(720, 480, true, false)]
    [InlineData(1200, 800, false, true)]
    [InlineData(1200, 800, true, false)]
    [InlineData(720, 480, false, false)]
    [InlineData(720, 480, true, true)]
    public async Task AnAssignmentTargetRefusalFocusesTheLiveExplanation(int width, int height, bool dark, bool runtimeUnavailable)
    {
        await WithWindowAsync(width, height, dark, async (window, connection, _, _, contributor) =>
        {
            ShellViewModel shell = window.Shell;
            AssignmentComposer page = Assert.IsType<AssignmentComposer>(await shell.OpenComposerAsync("W-1", Token));
            Keys.Focus(window, "Outcome");
            Keys.Type(window, "Read the final chapter.", "Outcome");
            if (runtimeUnavailable) connection.IsAvailable = false;
            else
            {
                shell.SelectedActing = Assert.Single(shell.ActingCandidates, device => device.Principal == contributor);
                await shell.PendingOperation;
            }

            int assignments = connection.Service.Records("assignment").Count;
            Keys.Focus(window, "Outcome");
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            await shell.PendingOperation;
            Assert.Same(page, shell.SelectedDocument);
            Assert.Equal(assignments, connection.Service.Records("assignment").Count);
            Assert.Equal("Read the final chapter.", page.Outcome);
            Assert.Contains("draft", page.Status, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(runtimeUnavailable ? "(unavailable)" : "Manuscript contributor", page.Status, StringComparison.Ordinal);
            AssertFocusedNotice(window, page.Status);
        }, withContributorDevice: !runtimeUnavailable);
    }

    [Theory]
    [InlineData(1200, 800, false)]
    [InlineData(1200, 800, true)]
    [InlineData(720, 480, false)]
    [InlineData(720, 480, true)]
    public async Task AFailedProgressPollExplainsWhyBesideTheFocusedReviewTargetRefusal(int width, int height, bool dark)
    {
        await WithWindowAsync(width, height, dark, async (window, connection, _, result, contributor) =>
        {
            ShellViewModel shell = window.Shell;
            shell.ToggleBottom();
            Assert.False(window.FindControl<Border>("BottomPanel")!.IsEffectivelyVisible);
            ReviewWorkspace page = Assert.IsType<ReviewWorkspace>(await shell.OpenReviewAsync(result, Token));
            const string words = "Read through the final chapter.";
            Keys.Focus(window, "Review summary");
            Keys.Type(window, words, "Review summary");
            shell.SelectedActing = Assert.Single(shell.ActingCandidates, device => device.Principal == contributor);
            await shell.PendingOperation;

            Keys.Focus(window, "Review summary");
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            await shell.PendingOperation;
            string refusal = page.Status;
            Assert.Contains("This tab was opened over", refusal, StringComparison.Ordinal);
            Assert.Contains("Manuscript contributor", refusal, StringComparison.Ordinal);
            AssertFocusedNotice(window, refusal);
            TextBlock refusalControl = Assert.IsType<SelectableTextBlock>(window.FocusManager?.GetFocusedElement());

            const string explanation = "The runtime could not read the latest progress report. Refresh when it is available.";
            int polls = 0;
            connection.Intercept = (method, _, call) =>
            {
                if (method == nameof(IEstateApi.ProgressAsync) && ++polls == 1)
                    return Task.FromException<ProgressResponse>(new ClientRefusedException(explanation));
                return call();
            };
            await shell.RefreshProgressAsync();

            Assert.Equal(1, polls);
            Assert.Equal("refused", shell.RequestState);
            AssertFocusedNotice(window, refusal);
            Assert.Same(refusalControl, window.FocusManager?.GetFocusedElement());
            TextBlock failure = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text?.Contains(explanation, StringComparison.Ordinal) == true);
            AssertTextFits(window, refusalControl);
            AssertTextFits(window, failure);
            Rect refusalBounds = new Rect(refusalControl.Bounds.Size).TransformToAABB(refusalControl.TransformToVisual(window)!.Value);
            Rect failureBounds = new Rect(failure.Bounds.Size).TransformToAABB(failure.TransformToVisual(window)!.Value);
            Assert.True(refusalBounds.Bottom <= failureBounds.Top || failureBounds.Bottom <= refusalBounds.Top,
                $"The refusal at {refusalBounds} overlaps the progress explanation at {failureBounds}.");

            await shell.RefreshProgressAsync();

            Assert.Equal(2, polls);
            Assert.Equal("idle", shell.RequestState);
            AssertFocusedNotice(window, refusal);
            Assert.Same(refusalControl, window.FocusManager?.GetFocusedElement());
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text?.Contains(explanation, StringComparison.Ordinal) == true);
            Assert.Same(page, shell.SelectedDocument);
            Assert.Equal(words, page.ReviewSummary);
            Assert.Empty(connection.Service.Records("review"));
        }, withContributorDevice: true);
    }

    [Theory]
    [InlineData(1200, 800, false)]
    [InlineData(1200, 800, true)]
    [InlineData(720, 480, false)]
    [InlineData(720, 480, true)]
    public async Task AnUnreadableProgressReplyShowsItsOwnReasonInPlaceOfAnEarlierPolls(int width, int height, bool dark)
    {
        await WithWindowAsync(width, height, dark, async (window, connection, _, result, contributor) =>
        {
            ShellViewModel shell = window.Shell;
            shell.ToggleBottom();
            Assert.False(window.FindControl<Border>("BottomPanel")!.IsEffectivelyVisible);
            Func<Task<ProgressResponse>>? answer = null;
            bool brokenProfile = false;
            connection.Intercept = (method, _, call) => method switch
            {
                nameof(IEstateApi.ProgressAsync) when answer is not null => answer(),
                nameof(IEstateApi.CommunicationAsync) when brokenProfile => Task.FromResult(new CommunicationProfile(null, null, null!, [], [])),
                _ => call(),
            };
            const string refused = "The runtime could not read the latest progress report. Refresh when it is available.";
            const string unreadable = "The progress report ends in the middle of a value.";
            const string unreadableAgain = "The progress report names no estate.";

            // Without a refusal on screen, an unreadable reply adds no notice of its own.
            answer = () => Task.FromException<ProgressResponse>(new JsonException(unreadable));
            await shell.RefreshProgressAsync();
            Assert.Equal("idle", shell.RequestState);
            Assert.Empty(Showing("Progress refresh stopped."));
            answer = null;

            ReviewWorkspace page = Assert.IsType<ReviewWorkspace>(await shell.OpenReviewAsync(result, Token));
            const string words = "Read through the final chapter.";
            Keys.Focus(window, "Review summary");
            Keys.Type(window, words, "Review summary");
            shell.SelectedActing = Assert.Single(shell.ActingCandidates, device => device.Principal == contributor);
            await shell.PendingOperation;
            Keys.Focus(window, "Review summary");
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            await shell.PendingOperation;
            string refusal = page.Status;
            AssertFocusedNotice(window, refusal);
            TextBlock refusalControl = Assert.IsType<SelectableTextBlock>(window.FocusManager?.GetFocusedElement());

            await PollAsync(() => Task.FromException<ProgressResponse>(new JsonException(unreadable)), "idle", unreadable);
            await PollAsync(() => Task.FromException<ProgressResponse>(new ClientRefusedException(refused)), "refused", refused);
            await PollAsync(() => Task.FromException<ProgressResponse>(new JsonException(unreadable)), "idle", unreadable);
            await PollAsync(() => Task.FromException<ProgressResponse>(new JsonException(unreadableAgain)), "idle", unreadableAgain);
            await PollAsync(null, "idle", null);

            // A broken settings reply ends a later poll with an error that no command expects. It leaves no earlier reason either.
            await PollAsync(() => Task.FromException<ProgressResponse>(new ClientRefusedException(refused)), "refused", refused);
            answer = null;
            brokenProfile = true;
            await Assert.ThrowsAsync<NullReferenceException>(() => shell.RefreshProgressAsync(Token));
            brokenProfile = false;
            AssertFocusedNotice(window, refusal);
            Assert.Same(refusalControl, window.FocusManager?.GetFocusedElement());
            Assert.Empty(Showing("Progress refresh stopped."));
            await PollAsync(null, "idle", null);

            Assert.Same(page, shell.SelectedDocument);
            Assert.Equal(words, page.ReviewSummary);
            Assert.Empty(connection.Service.Records("review"));

            async Task PollAsync(Func<Task<ProgressResponse>>? reply, string state, string? reason)
            {
                answer = reply;
                await shell.RefreshProgressAsync();
                Assert.Equal(state, shell.RequestState);
                AssertFocusedNotice(window, refusal);
                Assert.Same(refusalControl, window.FocusManager?.GetFocusedElement());
                TextBlock[] notices = Showing("Progress refresh stopped.");
                if (reason is null)
                {
                    Assert.Empty(notices);
                    return;
                }

                TextBlock notice = Assert.Single(notices);
                Assert.EndsWith(reason, notice.Text, StringComparison.Ordinal);
                AssertTextFits(window, refusalControl);
                AssertTextFits(window, notice);
            }

            TextBlock[] Showing(string text) =>
                [.. window.GetVisualDescendants().OfType<TextBlock>().Where(block => block.IsEffectivelyVisible && block.Text?.Contains(text, StringComparison.Ordinal) == true)];
        }, withContributorDevice: true);
    }

    [Theory]
    [InlineData(1200, 800, false)]
    [InlineData(1200, 800, true)]
    [InlineData(720, 480, false)]
    [InlineData(720, 480, true)]
    public async Task ReviewControlsAndReviewTextFitThePageViewport(int width, int height, bool dark)
    {
        await WithWindowAsync(width, height, dark, async (window, connection, assignment, result, _) =>
        {
            ShellViewModel shell = window.Shell;
            RecordResponse subject = Assert.IsType<RecordResponse>(connection.Service.Record(result));
            WriteOutcome existing = connection.Service.NewRecord(new("review", shell.ActingPrincipalId!, Seed.Json(Review), $"result:{result}:{subject.Hash}"));
            Assert.True(existing.Ok, existing.Problem?.Message);
            await shell.OpenAssignmentAsync(assignment, Token);
            await OpenReviewFromKeyboardAsync(window);
            ReviewWorkspace page = Assert.IsType<ReviewWorkspace>(shell.SelectedDocument);
            window.UpdateLayout();

            Control area = window.DocumentTabs;
            foreach (string label in ReviewCommands)
            {
                Button command = FindButton(area, label);
                Assert.True(command.Focus(NavigationMethod.Tab));
                Assert.True(command.IsFocused);
                AssertInViewport(window, command);
            }

            ComboBox outcome = Assert.Single(area.GetVisualDescendants().OfType<ComboBox>(),
                control => ReferenceEquals(control.DataContext, page) && AutomationProperties.GetName(control) == "Review outcome");
            Assert.True(outcome.Focus(NavigationMethod.Tab));
            AssertInViewport(window, outcome);

            ReviewRow row = Assert.Single(page.Reviews);
            CheckBox basis = Assert.Single(area.GetVisualDescendants().OfType<CheckBox>(), control => ReferenceEquals(control.DataContext, row));
            Assert.True(basis.Focus(NavigationMethod.Tab));
            AssertHorizontalInViewport(basis);
            AssertWrappedText(area, "Reviews on record (checked ones become the acceptance's basis)");
            AssertWrappedText(basis, row.Display);
        });
    }

    private async Task WithWindowAsync(int width, int height, bool dark,
        Func<MainWindow, ReviewTestConnection, string, string, string, Task> check, bool withContributorDevice = false)
    {
        string root = Seed.Temp("wb-review-notice");
        string actor = Seed.Init(root);
        string contributor = Seed.Admit(root, actor, Seed.Temp("wb-review-notice-seed"), "Manuscript contributor", "agent", "contributor");
        if (withContributorDevice)
        {
            AddDevice(actor, "Operator test device");
            AddDevice(contributor, "Contributor test device");
        }

        var connection = new ReviewTestConnection(root);
        Assert.True(connection.Service.NewRecord(new("work-order", actor, Seed.Json(Order))).Ok);
        WriteOutcome assignment = connection.Service.Assign(new("W-1", contributor, actor, Seed.Json(Brief)));
        Assert.True(assignment.Ok, assignment.Problem?.Message);
        WriteOutcome attempt = connection.Service.Attempt(new(assignment.Written!.Id, contributor, "draft", "Read the manuscript."));
        Assert.True(attempt.Ok, attempt.Problem?.Message);
        WriteOutcome result = connection.Service.Result(new(attempt.Written!.Id, contributor, Seed.Json(Completed)));
        Assert.True(result.Ok, result.Problem?.Message);

        using var shell = new ShellViewModel(_ => connection, new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-review-notice-prefs"))) { ActingOverride = actor };
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        MainWindow window = await fixture.Ui(() =>
        {
            var view = new MainWindow(shell) { Width = width, Height = height, RequestedThemeVariant = theme };
            view.Show();
            return view;
        });
        try
        {
            await fixture.UiAsync(async () =>
            {
                await shell.OpenEstateAsync(root, Token);
                window.UpdateLayout();
                Assert.Equal(new Size(width, height), window.ClientSize);
                Assert.Equal(theme, window.ActualThemeVariant);
                await check(window, connection, assignment.Written.Id, result.Written!.Id, contributor);
            });
        }
        finally { await fixture.Ui(window.Close); }

        void AddDevice(string principal, string name)
        {
            string id = Seed.Id(Seed.Cli("--estate", root, "--json", "devices", "create", "--principal", principal, "--name", name, "--custody", "file"));
            Seed.Cli("--estate", root, "--json", "devices", "admit", id, "--by", actor, "--note", "A Workbench test device.");
        }
    }

    private static async Task OpenReviewFromKeyboardAsync(MainWindow window)
    {
        window.UpdateLayout();
        Button command = FindButton(window.DocumentTabs, "Review the latest result");
        command.BringIntoView();
        Assert.True(command.Focus(NavigationMethod.Tab));
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        await window.Shell.PendingOperation;
    }

    private static Button FindButton(Control area, string label) =>
        Assert.Single(area.GetVisualDescendants().OfType<Button>(), control => control.IsEffectivelyVisible && Equals(control.Content, label));

    private static void AssertFocusedNotice(MainWindow window, string message)
    {
        window.UpdateLayout();
        TextBlock notice = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(),
            text => text.IsFocused && text.IsEffectivelyVisible && text.Text == message);
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(notice));
        Assert.Equal(message, ControlAutomationPeer.CreatePeerForElement(notice)?.GetName());
        AssertNoticeInView(window, notice);
    }

    internal static void AssertNoticeInView(MainWindow window, TextBlock notice)
    {
        window.UpdateLayout();
        Assert.True(notice.IsEffectivelyVisible);
        // A long refusal can extend beyond a compact viewport. Landing on it shows the first line.
        Rect line = notice.TextLayout.HitTestTextPosition(0).Translate(new Vector(notice.Padding.Left, notice.Padding.Top));
        Rect inWindow = line.TransformToAABB(notice.TransformToVisual(window)!.Value);
        Assert.True(new Rect(window.ClientSize).Inflate(0.5).Contains(inWindow), $"The notice starts at {inWindow} in a {window.ClientSize} window.");
        if (notice.FindAncestorOfType<ScrollContentPresenter>() is { } viewport)
        {
            AssertHorizontalInViewport(notice);
            Rect inViewport = line.TransformToAABB(notice.TransformToVisual(viewport)!.Value);
            Assert.True(new Rect(viewport.Bounds.Size).Inflate(0.5).Contains(inViewport),
                $"The notice starts at {inViewport} in a {viewport.Bounds.Size} viewport.");
        }
    }

    private static void AssertWrappedText(Control parent, string value)
    {
        TextBlock text = Assert.Single(parent.GetVisualDescendants().OfType<TextBlock>(), control => control.IsEffectivelyVisible && control.Text == value);
        Assert.Equal(TextWrapping.Wrap, text.TextWrapping);
        AssertHorizontalInViewport(text);
        Assert.True(text.TextLayout.Width <= text.Bounds.Width + 0.5,
            $"The wrapped text uses {text.TextLayout.Width} units in a {text.Bounds.Width}-unit control.");
    }

    private static void AssertHorizontalInViewport(Control control)
    {
        ScrollContentPresenter viewport = Assert.IsType<ScrollContentPresenter>(control.FindAncestorOfType<ScrollContentPresenter>());
        Rect bounds = new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(viewport)!.Value);
        Assert.True(bounds.Width > 0 && bounds.Left >= -0.5 && bounds.Right <= viewport.Bounds.Width + 0.5,
            $"Control is clipped at {bounds} in a {viewport.Bounds.Width}-unit viewport.");
    }

    private static void AssertInViewport(MainWindow window, Control control)
    {
        // A headless keyboard focus uses the same BringIntoView request as the native focus traversal.
        window.UpdateLayout();
        Rect windowBounds = new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(window)!.Value);
        Assert.True(new Rect(window.ClientSize).Inflate(0.5).Contains(windowBounds), $"Control is clipped at {windowBounds} in a {window.ClientSize} window.");
        if (control.FindAncestorOfType<ScrollContentPresenter>() is { } viewport)
        {
            Rect bounds = new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(viewport)!.Value);
            Assert.True(new Rect(viewport.Bounds.Size).Inflate(0.5).Contains(bounds), $"Control is clipped at {bounds} in a {viewport.Bounds.Size} viewport.");
        }
    }

    private static void AssertTextFits(MainWindow window, TextBlock text)
    {
        AssertInViewport(window, text);
        Assert.True(text.TextLayout.Width + text.Padding.Left + text.Padding.Right <= text.Bounds.Width + 0.5);
        Assert.True(text.TextLayout.Height + text.Padding.Top + text.Padding.Bottom <= text.Bounds.Height + 0.5);
    }
}
