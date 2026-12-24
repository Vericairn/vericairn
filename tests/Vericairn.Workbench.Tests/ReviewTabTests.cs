// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

[Collection("workbench")]
public sealed partial class ReviewTabTests(HeadlessFixture fixture)
{
    private const string Order = """{"key":"W-1","kind":"ordinary","title":"Prepare the reading copy","intent":"Prepare a copy for review.","scope":["manuscript"],"exitQuestion":"Is it ready to read?","inputs":[],"deliverables":["reading copy"]}""";
    private const string Brief = """{"outcome":"A reading copy.","sources":[],"permittedChanges":["the manuscript"],"prohibitedEffects":["no publication"],"workspace":["example repository"],"limits":[],"expectedOutputs":["reading copy"],"reviewCriteria":["the chapters are complete"],"recovery":"Record the missing sections before stopping."}""";
    private const string Complete = """{"outcome":"completed","summary":"The reading copy is ready.","outputs":[],"evidence":[],"checks":[{"name":"completeness","outcome":"passed","summary":"All chapters are present."}],"limitations":[],"unresolvedEffects":[],"nextStep":"none"}""";
    private const string ReviewDraft = "Chapter two is missing its closing paragraph.";
    private const string ReviewFindings = "error: the closing paragraph is missing";
    private const string AcceptanceDraft = "Accepted for the next reading.";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1200, 800, false, false)]
    [InlineData(1200, 800, true, true)]
    [InlineData(720, 480, false, true)]
    [InlineData(720, 480, true, false)]
    public async Task AKeyboardSendAfterChoosingAnotherAuthorRefusesAndFocusesTheExplanation(
        int width, int height, bool dark, bool acceptance)
    {
        Estate estate = SeedEstate(addDevices: true);
        var connection = new ReviewTestConnection(estate.Root);
        using var shell = NewShell(_ => connection, estate.Operator);
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        MainWindow window = await fixture.Ui(() =>
        {
            var view = new MainWindow(shell) { Width = width, Height = height, RequestedThemeVariant = theme };
            view.Show();
            return view;
        });
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
            ReviewWorkspace page = Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));
            int writes = 0;
            connection.Intercept = (name, _, call) =>
            {
                if (name == nameof(IEstateApi.NewRecordAsync)) writes++;
                return call();
            };
            await fixture.UiAsync(async () =>
            {
                window.UpdateLayout();
                Assert.Equal(new Size(width, height), window.ClientSize);
                Assert.Equal(theme, window.ActualThemeVariant);

                Keys.Focus(window, "Review summary");
                Keys.Type(window, ReviewDraft, "Review summary");
                page.ReviewOutcome = "fail";
                page.ReviewFindings = ReviewFindings;
                Keys.Focus(window, "Acceptance statement");
                Keys.Type(window, AcceptanceDraft, "Acceptance statement");
                shell.SelectedActing = shell.ActingCandidates.Single(device => device.Principal == estate.Reviewer);
                await shell.PendingOperation;
                Assert.Equal(estate.Reviewer, shell.ActingPrincipalId);
                Assert.Contains("Reviewer One", shell.ActingPrincipal, StringComparison.Ordinal);
                Assert.Equal(estate.Operator, page.ActingPrincipal);

                string field = acceptance ? "Acceptance statement" : "Review summary";
                Keys.Focus(window, field);
                var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                if (acceptance) modifier |= RawInputModifiers.Shift;
                window.KeyPress(Key.Enter, modifier, PhysicalKey.Enter, null);
                await shell.PendingOperation;

                Assert.Equal(0, writes);
                Assert.Empty(shell.Api!.Records(acceptance ? "acceptance" : "review"));
                Assert.Equal((ReviewDraft, "fail", ReviewFindings, AcceptanceDraft),
                    (page.ReviewSummary, page.ReviewOutcome, page.ReviewFindings, page.AcceptanceStatement));
                Assert.Contains("Operator", page.Status, StringComparison.Ordinal);
                Assert.Contains("Reviewer One", page.Status, StringComparison.Ordinal);
                Assert.Contains("open", page.Status, StringComparison.OrdinalIgnoreCase);
            });
            await fixture.Ui(() =>
            {
                window.UpdateLayout();
                TextBlock status = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsFocused && text.IsEffectivelyVisible && text.Text == page.Status);
                Assert.NotEqual(AutomationLiveSetting.Off, AutomationProperties.GetLiveSetting(status));
                Assert.Equal(page.Status, ControlAutomationPeer.CreatePeerForElement(status)?.GetName());
            });
        }
        finally
        {
            await fixture.Ui(window.Close);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AChangeOfAuthorDuringTheSubjectReadStopsDispatch(bool acceptance)
    {
        Estate estate = SeedEstate(addDevices: true);
        var connection = new ReviewTestConnection(estate.Root);
        using var shell = NewShell(_ => connection, estate.Operator);
        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
        ReviewWorkspace page = Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));
        var entered = TestTiming.Signal();
        var release = TestTiming.Signal();
        int writes = 0;
        connection.Intercept = (name, arguments, call) =>
        {
            if (name == nameof(IEstateApi.NewRecordAsync)) writes++;
            if (name == nameof(IEstateApi.RecordAsync) && Equals(arguments[0], estate.Result) && !entered.Task.IsCompleted)
            {
                return HoldAsync((Task<RecordResponse?>)call()!);
            }

            return call();
        };

        await fixture.UiAsync(async () =>
        {
            FillReview(page);
            Task send = acceptance ? shell.SubmitAcceptanceAsync(page, Token) : shell.SubmitReviewAsync(page, Token);
            try
            {
                await entered.Task.WaitAsync(TestTiming.HangTimeout, Token);
                shell.SelectedActing = shell.ActingCandidates.Single(device => device.Principal == estate.Reviewer);
                Assert.Equal(estate.Reviewer, shell.ActingPrincipalId);
            }
            finally
            {
                release.TrySetResult();
            }

            await send.WaitAsync(TestTiming.HangTimeout, Token);
            await shell.PendingOperation;
            Assert.Equal(0, writes);
            Assert.Equal((ReviewDraft, AcceptanceDraft), (page.ReviewSummary, page.AcceptanceStatement));
            Assert.Contains("Reviewer One", page.Status, StringComparison.Ordinal);
            Assert.Contains("Reviewer One", shell.ActingPrincipal, StringComparison.Ordinal);
        });

        async Task<RecordResponse?> HoldAsync(Task<RecordResponse?> answer)
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(Token);
            return await answer;
        }
    }

    [Fact]
    public async Task TheActingLineCatchesUpAfterACanceledRead()
    {
        Estate estate = SeedEstate(addDevices: true);
        var connection = new ReviewTestConnection(estate.Root);
        using var shell = NewShell(_ => connection, estate.Operator);
        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
        var entered = TestTiming.Signal();
        connection.Intercept = (name, arguments, call) => name == nameof(IEstateApi.StatusAsync)
            ? HoldAsync((CancellationToken)arguments[^1]!)
            : call();

        await fixture.UiAsync(async () =>
        {
            Task refresh = shell.RefreshAsync(Token);
            try
            {
                await entered.Task.WaitAsync(TestTiming.HangTimeout, Token);
                shell.SelectedActing = shell.ActingCandidates.Single(device => device.Principal == estate.Reviewer);
            }
            finally
            {
                shell.CancelCurrentRequest();
            }

            await refresh.WaitAsync(TestTiming.HangTimeout, Token);
            await shell.PendingOperation;
            Assert.Equal(estate.Reviewer, shell.ActingPrincipalId);
            Assert.Contains("Reviewer One", shell.ActingPrincipal, StringComparison.Ordinal);
        });

        async Task<StatusResponse> HoldAsync(CancellationToken cancellationToken)
        {
            entered.TrySetResult();
            await TestTiming.UntilCancelled(cancellationToken);
            throw new InvalidOperationException("The held read must be canceled.");
        }
    }

    [Theory]
    [InlineData(1200, 800, false)]
    [InlineData(1200, 800, true)]
    [InlineData(720, 480, false)]
    [InlineData(720, 480, true)]
    public async Task AFailedDeferredAuthorReadKeepsTheActingLineAndTheNextReviewInAgreement(int width, int height, bool dark)
    {
        Estate estate = SeedEstate(addDevices: true);
        var connection = new ReviewTestConnection(estate.Root);
        using var shell = NewShell(_ => connection, estate.Operator);
        MainWindow window = await ShowTargetWindowAsync(shell, width, height, dark);
        var entered = TestTiming.Signal();
        var release = TestTiming.Signal();
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
            ReviewWorkspace opened = Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));
            int lookupFailures = 0;
            connection.Intercept = (name, arguments, call) =>
            {
                if (name == nameof(IEstateApi.RecordAsync) && Equals(arguments[0], estate.Result) && !entered.Task.IsCompleted)
                    return HoldAsync((Task<RecordResponse?>)call()!);
                if (name == nameof(IEstateApi.RecordsAsync) && Equals(arguments[0], "principal") && lookupFailures++ == 0)
                    throw new ClientTimeoutException(outcomeUnknown: false);
                return call();
            };

            await fixture.UiAsync(async () =>
            {
                SelectableTextBlock acting = window.FindControl<SelectableTextBlock>("ActingText")!;
                Assert.Contains("Operator", acting.Text, StringComparison.Ordinal);
                Task check = shell.CheckPreparedAsync(opened, Token);
                string? duringCheck;
                try
                {
                    await entered.Task.WaitAsync(TestTiming.HangTimeout, Token);
                    var chooser = window.FindControl<ComboBox>("ActingBox")!;
                    chooser.SelectedItem = shell.ActingCandidates.Single(device => device.Principal == estate.Reviewer);
                    duringCheck = acting.Text;
                }
                finally
                {
                    release.TrySetResult();
                }

                await check.WaitAsync(TestTiming.HangTimeout, Token);
                Assert.Contains(shell.Activity, line => line.Contains("Read acting principal:", StringComparison.Ordinal));
                Assert.Equal(estate.Reviewer, shell.ActingPrincipalId);
                Assert.Contains("Reviewer One", duringCheck, StringComparison.Ordinal);
                Assert.Contains("details unavailable", duringCheck, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(duringCheck, acting.Text);
                Assert.True(acting.IsEffectivelyVisible);

                connection.Intercept = null;
                await RefreshFromKeyboardAsync(window, shell);
                ReviewWorkspace reopened = Assert.IsType<ReviewWorkspace>(await shell.OpenReviewAsync(estate.Result, Token));
                Assert.Equal(estate.Reviewer, reopened.ActingPrincipal);
                Assert.Contains("Reviewer One", acting.Text, StringComparison.Ordinal);
                Keys.Focus(window, "Review summary");
                Keys.Type(window, ReviewDraft, "Review summary");
                window.KeyPress(Key.Enter, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control,
                    PhysicalKey.Enter, null);
                await shell.PendingOperation;

                RecordResponse stored = Assert.Single(connection.Service.Records("review"));
                Assert.Equal(estate.Reviewer, stored.Envelope.GetProperty("by").GetString());
                Assert.Contains("Reviewer One", acting.Text, StringComparison.Ordinal);
                Assert.DoesNotContain("details unavailable", acting.Text, StringComparison.OrdinalIgnoreCase);
            });
        }
        finally
        {
            release.TrySetResult();
            await fixture.Ui(window.Close);
        }

        async Task<RecordResponse?> HoldAsync(Task<RecordResponse?> answer)
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(Token);
            return await answer;
        }
    }

    [Theory]
    [InlineData(1200, 800, false, false)]
    [InlineData(1200, 800, true, true)]
    [InlineData(720, 480, false, true)]
    [InlineData(720, 480, true, false)]
    public async Task AKeyboardSendWithNoApiStillNamesTheOpenedRuntimeAndAuthor(
        int width, int height, bool dark, bool acceptance)
    {
        Estate estate = SeedEstate();
        var connection = new ReviewTestConnection(estate.Root);
        using var shell = NewShell(_ => connection, estate.Operator);
        MainWindow window = await ShowTargetWindowAsync(shell, width, height, dark);
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
            ReviewWorkspace page = Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));
            await fixture.UiAsync(async () =>
            {
                string field = acceptance ? "Acceptance statement" : "Review summary";
                string draft = acceptance ? AcceptanceDraft : ReviewDraft;
                Keys.Focus(window, field);
                Keys.Type(window, draft, field);
                connection.IsAvailable = false;
                Assert.Null(shell.Api);
                RawInputModifiers modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                if (acceptance) modifier |= RawInputModifiers.Shift;
                window.KeyPress(Key.Enter, modifier, PhysicalKey.Enter, null);
                await shell.PendingOperation;

                Assert.Empty(connection.Service.Records(acceptance ? "acceptance" : "review"));
                Assert.Equal(draft, acceptance ? page.AcceptanceStatement : page.ReviewSummary);
                Assert.Contains($"This tab was opened over {estate.Root} as Operator.", page.Status, StringComparison.Ordinal);
                Assert.Contains($"The current runtime is {estate.Root} (unavailable)", page.Status, StringComparison.Ordinal);
                Assert.Contains("the acting principal is Operator", page.Status, StringComparison.Ordinal);
            });
            await fixture.Ui(() =>
            {
                SelectableTextBlock notice = Assert.Single(window.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    control => control.IsFocused && control.IsEffectivelyVisible && control.Text == page.Status);
                Assert.True(notice.IsFocused);
                Assert.NotEqual(AutomationLiveSetting.Off, AutomationProperties.GetLiveSetting(notice));
                Assert.Equal(page.Status, ControlAutomationPeer.CreatePeerForElement(notice)?.GetName());
                ReviewNoticeAndLayoutTests.AssertNoticeInView(window, notice);
            });
        }
        finally
        {
            await fixture.Ui(window.Close);
        }
    }

    private Task<MainWindow> ShowTargetWindowAsync(ShellViewModel shell, int width, int height, bool dark) =>
        fixture.Ui(() =>
        {
            ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            var window = new MainWindow(shell) { Width = width, Height = height, RequestedThemeVariant = theme };
            window.Show();
            window.UpdateLayout();
            Assert.Equal(new Size(width, height), window.ClientSize);
            Assert.Equal(theme, window.ActualThemeVariant);
            return window;
        });

    [Theory]
    [InlineData("review", 1200, 800)]
    [InlineData("review", 720, 480)]
    [InlineData("acceptance", 1200, 800)]
    [InlineData("acceptance", 720, 480)]
    [InlineData("assignment", 1200, 800)]
    [InlineData("assignment", 720, 480)]
    public async Task ARefusalAfterReconnectingWithTheSameNamesExplainsWhatChanged(string recordType, int width, int height)
    {
        Estate estate = SeedEstate();
        using var shell = NewShell(root => new ReviewTestConnection(root), estate.Operator);
        MainWindow window = await ShowTargetWindowAsync(shell, width, height, dark: width < 1000);
        try
        {
            await fixture.UiAsync(async () =>
            {
                await shell.OpenEstateAsync(estate.Root, Token);
                Document before = await OpenNoticeDraftAsync(shell, estate, recordType);
                string actor = shell.ActingPrincipal;
                IEstateApi? firstApi = shell.Api;
                await shell.OpenEstateAsync(estate.Root, Token);
                Assert.NotSame(firstApi, shell.Api);
                Assert.Equal(actor, shell.ActingPrincipal);

                var api = Assert.IsAssignableFrom<IEstateApi>(shell.Api);
                int beforeCount = api.Records(recordType).Count;
                shell.SelectedDocument = before;
                await SendNoticeDraftAsync(window, recordType);
                Assert.Equal(beforeCount, api.Records(recordType).Count);
                string refusal = DraftNotice(before);
                Assert.Contains("was started or connected again since this tab was opened", refusal, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("open the subject again", refusal, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("return to the intended runtime", refusal, StringComparison.OrdinalIgnoreCase);
                window.UpdateLayout();
                Assert.Single(window.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    text => ReferenceEquals(text.DataContext, before) && text.IsEffectivelyVisible && text.Text == refusal);
            });
        }
        finally { await fixture.Ui(window.Close); }
    }

    [Theory]
    [InlineData("review", 1200, 800)]
    [InlineData("review", 720, 480)]
    [InlineData("acceptance", 1200, 800)]
    [InlineData("acceptance", 720, 480)]
    [InlineData("assignment", 1200, 800)]
    [InlineData("assignment", 720, 480)]
    public async Task AnUnknownSendExplainsHowToCheckAndStartAgain(string recordType, int width, int height)
    {
        Estate estate = SeedEstate();
        var connection = new ReviewTestConnection(estate.Root);
        using var shell = NewShell(_ => connection, estate.Operator);
        MainWindow window = await ShowTargetWindowAsync(shell, width, height, dark: width < 1000);
        try
        {
            await fixture.UiAsync(async () =>
            {
                await shell.OpenEstateAsync(estate.Root, Token);
                Document page = await OpenNoticeDraftAsync(shell, estate, recordType);
                int beforeCount = connection.Service.Records(recordType).Count;
                connection.Intercept = (method, _, call) => method is nameof(IEstateApi.NewRecordAsync) or nameof(IEstateApi.AssignAsync)
                    ? LoseDraftReplyAsync((Task<WriteOutcome>)call()!)
                    : call();

                await SendNoticeDraftAsync(window, recordType);
                Assert.Equal(beforeCount + 1, connection.Service.Records(recordType).Count);
                Assert.False(page.CanSubmit);
                string notice = DraftNotice(page);
                Assert.Contains("outcome is unknown", notice, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("vericairn work observe", notice, StringComparison.Ordinal);
                Assert.Contains("For any other subject, the Workbench guide (docs/workbench.md) says where to run records_list", notice, StringComparison.Ordinal);
                Assert.Contains("copy", notice, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("unsent", notice, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("restart Workbench", notice, StringComparison.Ordinal);
                Assert.Contains("reopen the subject", notice, StringComparison.OrdinalIgnoreCase);
                window.UpdateLayout();
                Assert.Single(window.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    text => ReferenceEquals(text.DataContext, page) && text.IsEffectivelyVisible && text.Text == notice);
            });
        }
        finally { await fixture.Ui(window.Close); }

        static async Task<WriteOutcome> LoseDraftReplyAsync(Task<WriteOutcome> send)
        {
            WriteOutcome outcome = await send;
            Assert.True(outcome.Ok, outcome.Problem?.Message);
            throw new ClientTimeoutException(outcomeUnknown: true);
        }
    }

    private static async Task<Document> OpenNoticeDraftAsync(ShellViewModel shell, Estate estate, string recordType)
    {
        if (recordType == "assignment")
        {
            AssignmentComposer page = Assert.IsType<AssignmentComposer>(await shell.OpenComposerAsync("W-1", Token));
            FillComposer(page, estate.Contributor);
            return page;
        }

        ReviewWorkspace review = Assert.IsType<ReviewWorkspace>(await shell.OpenReviewAsync(estate.Result, Token));
        FillReview(review);
        return review;
    }

    private static Task SendNoticeDraftAsync(MainWindow window, string recordType)
    {
        string field = recordType switch
        {
            "assignment" => "Outcome",
            "acceptance" => "Acceptance statement",
            _ => "Review summary",
        };
        Keys.Focus(window, field);
        RawInputModifiers modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        if (recordType == "acceptance") modifier |= RawInputModifiers.Shift;
        window.KeyPress(Key.Enter, modifier, PhysicalKey.Enter, null);
        return window.Shell.PendingOperation;
    }

    private static string DraftNotice(Document page) =>
        page is AssignmentComposer composer ? composer.Status : ((ReviewWorkspace)page).Status;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AnOpenDraftCannotWriteToAnotherRuntime(bool secondCheckout, bool assignment)
    {
        Estate estate = SeedEstate();
        string otherRoot = Seed.Temp("wb-review-other");
        if (secondCheckout) CopyEstate(estate.Root, otherRoot);
        else Seed.Init(otherRoot, "Another Estate");
        var connections = new Dictionary<string, ReviewTestConnection>(StringComparer.Ordinal);
        using var shell = NewShell(root => connections[root] = new ReviewTestConnection(root), estate.Operator);
        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
        Document page = assignment
            ? Assert.IsType<AssignmentComposer>(await fixture.UiAsync(() => shell.OpenComposerAsync("W-1", Token)))
            : Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));
        if (page is AssignmentComposer composer) await fixture.Ui(() => FillComposer(composer, estate.Contributor));
        else await fixture.Ui(() => FillReview((ReviewWorkspace)page));

        await fixture.UiAsync(() => shell.OpenEstateAsync(otherRoot, Token));
        Assert.Contains(page, shell.Documents);
        int writes = 0;
        connections[otherRoot].Intercept = (name, _, call) =>
        {
            if (name is nameof(IEstateApi.AssignAsync) or nameof(IEstateApi.NewRecordAsync)) writes++;
            return call();
        };

        if (page is AssignmentComposer draft)
        {
            await fixture.UiAsync(() => shell.SubmitAssignmentAsync(draft, Token));
            Assert.Equal("A complete reading copy.", draft.Outcome);
        }
        else
        {
            var review = (ReviewWorkspace)page;
            await fixture.UiAsync(() => shell.SubmitReviewAsync(review, Token));
            Assert.Equal(ReviewDraft, review.ReviewSummary);
        }

        Assert.Equal(0, writes);
        Assert.Contains(estate.Root, shell.Status, StringComparison.Ordinal);
        Assert.Contains(otherRoot, shell.Status, StringComparison.Ordinal);
        Assert.Contains("return", shell.Status, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertActiveTabInView(MainWindow window, Document page)
    {
        window.UpdateLayout();
        TabItem tab = Assert.Single(window.GetVisualDescendants().OfType<TabItem>(), item =>
            item.IsSelected && item.IsEffectivelyVisible && ReferenceEquals(item.DataContext, page));
        tab.BringIntoView();
        window.UpdateLayout();
        Rect bounds = new Rect(tab.Bounds.Size).TransformToAABB(tab.TransformToVisual(window)!.Value);
        Assert.True(bounds.Width > 0 && bounds.Height > 0);
        Assert.True(new Rect(window.ClientSize).Inflate(0.5).Contains(bounds));
        string? field = page switch
        {
            ReviewWorkspace => "Review summary",
            AssignmentComposer => "Outcome",
            _ => null,
        };
        if (field is null) return;
        Keys.Focus(window, field);
        TextBox box = Assert.Single(window.GetVisualDescendants().OfType<TextBox>(), control =>
            ReferenceEquals(control.DataContext, page) && control.IsFocused && AutomationProperties.GetName(control) == field);
        var viewport = Assert.IsType<ScrollContentPresenter>(box.FindAncestorOfType<ScrollContentPresenter>());
        var start = new Rect(0, 0, box.Bounds.Width, 16);
        box.BringIntoView(start);
        window.UpdateLayout();
        Rect inViewport = start.TransformToAABB(box.TransformToVisual(viewport)!.Value);
        Assert.True(new Rect(viewport.Bounds.Size).Inflate(0.5).Contains(inViewport));
    }

    [Theory]
    [InlineData(1200, 800)]
    [InlineData(720, 480)]
    public async Task DifferentResultsWithTheSameTabTitleRemainOpen(int width, int height)
    {
        Estate estate = SeedEstate();
        var ids = new MonotonicUlidGenerator();
        DateTimeOffset at = DateTimeOffset.UtcNow;
        string firstId = ids.Next(at).Value;
        string secondId = ids.Next(at).Value;
        Assert.Equal(firstId[..12], secondId[..12]);
        using (EstateService api = EstateService.Open(estate.Root))
        {
            AddResult(api, estate.Operator, estate.Contributor, firstId);
            AddResult(api, estate.Operator, estate.Contributor, secondId);
        }

        using var shell = NewShell(root => new ServiceConnection(root), estate.Operator);
        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
        MainWindow window = await ShowTargetWindowAsync(shell, width, height, dark: width < 1000);
        try
        {
            ReviewWorkspace first = Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => shell.OpenReviewAsync(firstId, Token)));
            await fixture.Ui(() => FillReview(first));
            ReviewWorkspace second = Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => shell.OpenReviewAsync(secondId, Token)));

            Assert.Equal(first.Title, second.Title);
            Assert.Equal(new[] { firstId, secondId }, shell.Documents.OfType<ReviewWorkspace>().Select(tab => tab.SubjectId));
            Assert.Equal(ReviewDraft, first.ReviewSummary);
            Assert.Empty(second.ReviewSummary);
            await fixture.Ui(() => AssertActiveTabInView(window, shell.SelectedDocument!));
        }
        finally { await fixture.Ui(window.Close); }
    }

    [Theory]
    [InlineData(1200, 800)]
    [InlineData(720, 480)]
    public async Task APageOfAnotherKindCannotReplaceAReviewWithTheSameTitle(int width, int height)
    {
        Estate estate = SeedEstate();
        using var shell = NewShell(root => new ServiceConnection(root), estate.Operator);
        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
        MainWindow window = await ShowTargetWindowAsync(shell, width, height, dark: width < 1000);
        try
        {
            ReviewWorkspace review = Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));
            var original = new TextDocument(review.Title, "The exact record.", "record");
            await fixture.Ui(() =>
            {
                FillReview(review);
                shell.Open(original);
            });

            Assert.Contains(review, shell.Documents);
            Assert.Same(original, shell.SelectedDocument);
            Assert.Equal(ReviewDraft, review.ReviewSummary);
            await fixture.Ui(() => AssertActiveTabInView(window, shell.SelectedDocument!));
        }
        finally { await fixture.Ui(window.Close); }
    }

    [Theory]
    [InlineData(1200, 800)]
    [InlineData(720, 480)]
    public async Task ReopeningTheReviewKeepsItsDraftAndSelectedBasis(int width, int height)
    {
        Estate estate = SeedEstate();
        using (EstateService api = EstateService.Open(estate.Root))
        {
            RecordResponse record = Assert.IsType<RecordResponse>(api.Record(estate.Result));
            WriteOutcome existing = api.NewRecord(new("review", estate.Operator,
                Seed.Json("""{"independence":"operator","outcome":"pass","summary":"Read the earlier copy.","findings":[]}"""),
                $"result:{record.Id}:{record.Hash}"));
            Assert.True(existing.Ok, existing.Problem?.Message);
        }

        using var shell = NewShell(root => new ServiceConnection(root), estate.Operator);
        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
        MainWindow window = await ShowTargetWindowAsync(shell, width, height, dark: width < 1000);
        try
        {
            ReviewWorkspace page = Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));
            await fixture.Ui(() =>
            {
                FillReview(page);
                Assert.Single(page.Reviews).Selected = true;
            });
            await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token));

            ReviewWorkspace reopened = Assert.Single(shell.Documents.OfType<ReviewWorkspace>());
            Assert.Same(reopened, shell.SelectedDocument);
            Assert.Equal((ReviewDraft, "fail", ReviewFindings, AcceptanceDraft),
                (reopened.ReviewSummary, reopened.ReviewOutcome, reopened.ReviewFindings, reopened.AcceptanceStatement));
            Assert.True(Assert.Single(reopened.Reviews).Selected);
            await fixture.Ui(() => AssertActiveTabInView(window, shell.SelectedDocument!));
        }
        finally { await fixture.Ui(window.Close); }
    }

    [Theory]
    [InlineData(1200, 800)]
    [InlineData(720, 480)]
    public async Task ReopeningTheComposerKeepsItsContributorAndDraft(int width, int height)
    {
        Estate estate = SeedEstate();
        using var shell = NewShell(root => new ServiceConnection(root), estate.Operator);
        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
        MainWindow window = await ShowTargetWindowAsync(shell, width, height, dark: width < 1000);
        try
        {
            AssignmentComposer page = Assert.IsType<AssignmentComposer>(await fixture.UiAsync(() => shell.OpenComposerAsync("W-1", Token)));
            await fixture.Ui(() => FillComposer(page, estate.Contributor));
            await fixture.UiAsync(() => shell.OpenComposerAsync("W-1", Token));

            AssignmentComposer reopened = Assert.Single(shell.Documents.OfType<AssignmentComposer>());
            Assert.Same(reopened, shell.SelectedDocument);
            Assert.Equal(estate.Contributor, reopened.Contributor?.Id);
            Assert.Equal(page.Brief().GetRawText(), reopened.Brief().GetRawText());
            Assert.Equal(page.Note, reopened.Note);
            await fixture.Ui(() => AssertActiveTabInView(window, shell.SelectedDocument!));
        }
        finally { await fixture.Ui(window.Close); }
    }

    [Fact]
    public async Task OpeningTheSameResultInAnotherCheckoutKeepsBothDraftsSeparate()
    {
        Estate estate = SeedEstate();
        string otherRoot = Seed.Temp("wb-review-copy");
        CopyEstate(estate.Root, otherRoot);

        using var shell = NewShell(root => new ServiceConnection(root), estate.Operator);
        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
        ReviewWorkspace first = Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));
        await fixture.Ui(() => FillReview(first));
        await fixture.UiAsync(() => shell.OpenEstateAsync(otherRoot, Token));
        ReviewWorkspace second = Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));
        Assert.Empty(second.ReviewSummary);
        await fixture.Ui(() => second.ReviewSummary = "The second checkout has its own draft.");
        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
        ReviewWorkspace reopened = Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));

        Assert.Equal(ReviewDraft, reopened.ReviewSummary);
        Assert.Contains(second, shell.Documents);
        Assert.Equal("The second checkout has its own draft.", second.ReviewSummary);
        Assert.Same(reopened, Assert.Single(shell.Documents.OfType<ReviewWorkspace>(), tab => !ReferenceEquals(tab, second)));
    }

    private static ShellViewModel NewShell(Func<string, IEstateConnection> connect, string person) =>
        new(connect, new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-review-tab-prefs"))) { ActingOverride = person };

    private sealed record Estate(string Root, string Operator, string Contributor, string Reviewer, string Result);

    private static Estate SeedEstate(bool addDevices = false, string profile = "repository-synced")
    {
        string root = Seed.Temp("wb-review-tab");
        string scratch = Seed.Temp("wb-review-tab-seed");
        string op = Seed.Init(root, profile: profile);
        string contributor = Seed.Admit(root, op, scratch, "Contributor One", "agent", "contributor");
        string reviewer = Seed.Admit(root, op, scratch, "Reviewer One", "agent", "reviewer");
        if (addDevices)
        {
            AddDevice(root, op, op, "Operator device");
            AddDevice(root, op, reviewer, "Reviewer device");
        }

        using EstateService api = EstateService.Open(root);
        WriteOutcome order = api.NewRecord(new("work-order", op, Seed.Json(Order)));
        Assert.True(order.Ok, order.Problem?.Message);
        return new Estate(root, op, contributor, reviewer, AddResult(api, op, contributor));
    }

    private static string AddResult(EstateService api, string op, string contributor, string? id = null)
    {
        WriteOutcome assignment = api.Assign(new("W-1", contributor, op, Seed.Json(Brief)));
        Assert.True(assignment.Ok, assignment.Problem?.Message);
        WriteOutcome attempt = api.Attempt(new(assignment.Written!.Id, contributor, "the reading copy", "Read through the manuscript."));
        Assert.True(attempt.Ok, attempt.Problem?.Message);
        WriteOutcome result = api.NewRecord(new("result", contributor, Seed.Json(Complete),
            $"attempt:{attempt.Written!.Id}:{attempt.Written.Hash}", Id: id));
        Assert.True(result.Ok, result.Problem?.Message);
        return result.Written!.Id;
    }

    private static void AddDevice(string root, string op, string principal, string name)
    {
        string id = Seed.Id(Seed.Cli("--estate", root, "--json", "devices", "create", "--principal", principal, "--name", name, "--custody", "file"));
        Seed.Cli("--estate", root, "--json", "devices", "admit", id, "--by", op, "--note", "A Workbench test device.");
    }

    private static void FillReview(ReviewWorkspace page) =>
        (page.ReviewSummary, page.ReviewOutcome, page.ReviewFindings, page.AcceptanceStatement) =
        (ReviewDraft, "fail", ReviewFindings, AcceptanceDraft);

    private static void FillComposer(AssignmentComposer page, string contributor)
    {
        page.Contributor = page.Contributors.Single(row => row.Id == contributor);
        page.Outcome = "A complete reading copy.";
        page.PermittedChanges = "the manuscript";
        page.ProhibitedEffects = "no publication";
        page.Workspace = "example repository";
        page.Limits = "one reading session";
        page.ExpectedOutputs = "reading copy";
        page.ReviewCriteria = "the chapters are complete";
        page.Recovery = "Record what remains.";
        page.Note = "Start with chapter two.";
    }

    private static void CopyEstate(string source, string destination)
    {
        foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }

        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(destination, Path.GetRelativePath(source, file)));
        }
    }
}
