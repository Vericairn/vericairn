// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Vericairn.Protocol;

namespace Vericairn.Workbench.Tests;

[Collection("workbench")]
public class ReviewSubmissionTests(HeadlessFixture fixture)
{
    private const string Order = """{"key":"W-1","kind":"ordinary","title":"Read the manuscript","intent":"Review the manuscript before publication.","scope":["manuscript"],"exitQuestion":"Is the manuscript ready?","inputs":[],"deliverables":["manuscript"]}""";
    private const string Brief = """{"outcome":"A manuscript ready to read.","sources":[],"permittedChanges":["manuscript"],"prohibitedEffects":["no publication"],"workspace":["draft"],"limits":[],"expectedOutputs":["manuscript"],"reviewCriteria":["all chapters present"],"recovery":"Record a result before stopping."}""";
    private const string Completed = """{"outcome":"completed","summary":"All chapters are ready for review.","outputs":[],"evidence":[],"checks":[{"name":"chapters","outcome":"passed","summary":"All chapters are present."}],"limitations":[],"unresolvedEffects":[],"nextStep":"none"}""";
    private const string Passing = """{"independence":"independent-agent","outcome":"pass","summary":"All chapters are present.","findings":[]}""";
    private const string Failing = """{"independence":"independent-agent","outcome":"fail","summary":"The final chapter is missing.","findings":[{"severity":"error","summary":"The final chapter is missing."}]}""";
    private const string ReviewText = "The ending needs review.";
    private const string Finding = "The ending is incomplete.";
    private const string AcceptanceText = "Accept the version I just read.";
    private const string Subject = "subject", Attempt = "result's attempt", Profile = "communication profile", Principal = "principal", Presence = "presence", Reply = "write reply";
    private static readonly string[] FactReads = ["acceptance", "amendment", "work-status", "verification", "retirement", "attempt", "result"];
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string, bool, int, int> SendWaits
    {
        get
        {
            var cases = new TheoryData<string, bool, int, int>();
            foreach (string wait in new[] { Presence, Subject, "review", Reply }.Concat(FactReads))
            {
                foreach ((int width, int height) in Sizes)
                {
                    cases.Add(wait, false, width, height);
                    cases.Add(wait, true, width, height);
                }
            }

            return cases;
        }
    }

    private static readonly (int Width, int Height)[] Sizes = [(1200, 800), (720, 480)];

    public static TheoryData<string, int, int> OpenReads
    {
        get
        {
            var cases = new TheoryData<string, int, int>();
            foreach (string read in new[] { Subject, Attempt, Principal, Profile, "review" }.Concat(FactReads))
                foreach ((int width, int height) in Sizes) cases.Add(read, width, height);
            return cases;
        }
    }

    public static TheoryData<string, int, int> SendReads
    {
        get
        {
            var cases = new TheoryData<string, int, int>();
            foreach (string read in new[] { Presence, Subject, "review" }.Concat(FactReads))
                foreach ((int width, int height) in Sizes) cases.Add(read, width, height);
            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(SendWaits))]
    public async Task SendCapturesTheFormBeforeEachWaitAndRendersItsOwnReceipt(string wait, bool acceptance, int width, int height)
    {
        using var run = await StartAsync();
        await using var view = await ShowAsync(run, width, height);
        string basis = run.Arrive(Passing);
        ReviewWorkspace page = await OpenAsync(run);
        var gate = new ReplyGate();
        var calls = new ConcurrentQueue<string>();
        run.Connection.Intercept = (method, arguments, call) =>
        {
            string? step = Step(run, method, arguments);
            if (step is not null) calls.Enqueue(step);
            return step == wait ? gate.HoldOnce(call()!) : call();
        };

        await fixture.UiAsync(async () =>
        {
            ReviewRow selected = Assert.Single(page.Reviews);
            selected.Selected = true;
            page.ReviewOutcome = "fail";
            page.ReviewSummary = ReviewText;
            page.ReviewFindings = "error: " + Finding;
            page.AcceptanceStatement = AcceptanceText;
            Task send = SendFromWindow(view.Window, run.Shell, page, acceptance);
            try
            {
                await gate.Entered.WaitAsync(TestTiming.HangTimeout, Token);
                page.ReviewOutcome = "pass";
                TypeIn(view.Window, "Review summary", "Changed after Send.");
                page.ReviewFindings = "info: Typed after Send.";
                TypeIn(view.Window, "Acceptance statement", "The next acceptance.");
                selected.Selected = false;
                Assert.Same(send, SendFromWindow(view.Window, run.Shell, page, acceptance));
            }
            finally { gate.Release(); }
            await send.WaitAsync(TestTiming.HangTimeout, Token);
        });

        string type = acceptance ? "acceptance" : "review";
        RecordResponse stored = Assert.Single(run.Connection.Service.Records(type), record => record.Id != basis);
        Assert.Equal(run.Operator, stored.Envelope.GetProperty("by").GetString());
        Assert.Equal(run.Result.Id, stored.Envelope.GetProperty("subject").GetProperty("id").GetString());
        Assert.Equal(run.Result.Hash, stored.Envelope.GetProperty("subject").GetProperty("hash").GetString());
        Assert.Equal(stored.Id, page.WrittenId);
        JsonElement body = stored.Envelope.GetProperty("body");
        if (acceptance)
        {
            Assert.Equal(AcceptanceText, body.GetProperty("statement").GetString());
            Assert.Equal(basis, Assert.Single(body.GetProperty("basis").EnumerateArray()).GetString());
            Assert.False(body.GetProperty("self").GetBoolean());
        }
        else
        {
            Assert.Equal("fail", body.GetProperty("outcome").GetString());
            Assert.Equal(ReviewText, body.GetProperty("summary").GetString());
            JsonElement finding = Assert.Single(body.GetProperty("findings").EnumerateArray());
            Assert.Equal("error", finding.GetProperty("severity").GetString());
            Assert.Equal(Finding, finding.GetProperty("summary").GetString());
            ReviewRow row = Assert.Single(page.Reviews, review => review.Id == stored.Id);
            Assert.Contains("fail: " + ReviewText, row.Display, StringComparison.Ordinal);
            Assert.Equal("error: " + Finding, row.Findings);
        }

        string[] throughWrite = [.. calls.TakeWhile(step => step != Reply)];
        Assert.Equal("review", throughWrite[^1]);
        Assert.Single(calls, step => step == Reply);
        Assert.Contains("review", calls.Skip(throughWrite.Length + 1));
        await fixture.UiAsync(() => run.Shell.CheckPreparedAsync(page, Token));
        Assert.StartsWith("reusable", page.PreparedState, StringComparison.Ordinal);
        await AssertNoticeAsync(view.Window, page);
    }

    [Theory]
    [MemberData(nameof(OpenReads))]
    public async Task AReviewArrivingAtEachOpenReadIsOnThePage(string at, int width, int height)
    {
        using var run = await StartAsync();
        await using var view = await ShowAsync(run, width, height);
        var gate = new ReplyGate();
        var reads = new ConcurrentQueue<string>();
        string? arrived = null;
        run.Connection.Intercept = (method, arguments, call) =>
        {
            string? step = Step(run, method, arguments);
            if (step is not null) reads.Enqueue(step);
            if (step != at) return call();
            if (at != "review") return gate.HoldOnce(call()!);
            arrived = run.Arrive();
            return call();
        };

        ReviewWorkspace page = await fixture.UiAsync(async () =>
        {
            Task<ReviewWorkspace?> open = run.Shell.OpenReviewAsync(run.Result.Id, Token);
            if (at != "review")
            {
                try
                {
                    await gate.Entered.WaitAsync(TestTiming.HangTimeout, Token);
                    arrived = run.Arrive();
                }
                finally { gate.Release(); }
            }
            return Assert.IsType<ReviewWorkspace>(await open.WaitAsync(TestTiming.HangTimeout, Token));
        });

        ReviewRow row = Assert.Single(page.Reviews);
        Assert.Equal(arrived, row.Id);
        Assert.Contains("fail", row.Display, StringComparison.Ordinal);
        Assert.Equal("review", reads.Last());
        await fixture.Ui(() => AssertReachable(view.Window, ControlIn<CheckBox>(view.Window, row)));
    }

    [Theory]
    [MemberData(nameof(SendReads))]
    public async Task AReviewArrivingAtEachSendReadRefusesTheWriteAndIsShown(string at, int width, int height)
    {
        using var run = await StartAsync();
        await using var view = await ShowAsync(run, width, height);
        ReviewWorkspace page = await OpenAsync(run);
        var gate = new ReplyGate();
        string? arrived = null;
        run.Connection.Intercept = (method, arguments, call) =>
        {
            if (Step(run, method, arguments) != at) return call();
            if (at != "review") return gate.HoldOnce(call()!);
            arrived ??= run.Arrive();
            return call();
        };

        await fixture.UiAsync(async () =>
        {
            TypeIn(view.Window, "Acceptance statement", AcceptanceText);
            Task send = SendFromWindow(view.Window, run.Shell, page, acceptance: true);
            if (at != "review")
            {
                try
                {
                    await gate.Entered.WaitAsync(TestTiming.HangTimeout, Token);
                    arrived = run.Arrive();
                }
                finally { gate.Release(); }
            }
            await send.WaitAsync(TestTiming.HangTimeout, Token);
        });

        Assert.Empty(run.Connection.Service.Records("acceptance"));
        ReviewRow row = Assert.Single(page.Reviews);
        Assert.Equal(arrived, row.Id);
        Assert.Contains("fail", row.Display, StringComparison.Ordinal);
        Assert.Contains("needs review", page.Status, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(AcceptanceText, page.AcceptanceStatement);
        await AssertNoticeAsync(view.Window, page);
    }

    [Theory]
    [InlineData(false, false, 1200, 800)]
    [InlineData(false, false, 720, 480)]
    [InlineData(true, false, 1200, 800)]
    [InlineData(true, false, 720, 480)]
    [InlineData(false, true, 1200, 800)]
    [InlineData(false, true, 720, 480)]
    [InlineData(true, true, 1200, 800)]
    [InlineData(true, true, 720, 480)]
    public async Task AReviewArrivingAfterTheLastSnapshotIsFlaggedBesideTheWrite(bool acceptance, bool whileWriteReplyIsHeld, int width, int height)
    {
        using var run = await StartAsync();
        await using var view = await ShowAsync(run, width, height);
        await fixture.UiAsync(async () =>
        {
            run.Shell.SelectedRegion = run.Shell.Regions.First(region => region.Name == "Work");
            await run.Shell.PendingOperation;
        });
        ReviewWorkspace page = await OpenAsync(run);
        var gate = new ReplyGate();
        string at = whileWriteReplyIsHeld ? Reply : "review";
        run.Connection.Intercept = (method, arguments, call) => Step(run, method, arguments) == at ? gate.HoldOnce(call()!) : call();
        string arrived = await fixture.UiAsync(async () =>
        {
            page.AcceptanceStatement = AcceptanceText;
            page.ReviewSummary = ReviewText;
            Task send = SendFromWindow(view.Window, run.Shell, page, acceptance);
            string id;
            try
            {
                await gate.Entered.WaitAsync(TestTiming.HangTimeout, Token);
                id = run.Arrive();
            }
            finally { gate.Release(); }
            await send.WaitAsync(TestTiming.HangTimeout, Token);
            return id;
        });

        string type = acceptance ? "acceptance" : "review";
        RecordResponse stored = Assert.Single(run.Connection.Service.Records(type), record => record.Id != arrived);
        Assert.Equal(stored.Id, page.WrittenId);
        Assert.Contains("Written: " + type, page.Status, StringComparison.Ordinal);
        Assert.Contains("while the request was on its way", page.Status, StringComparison.OrdinalIgnoreCase);
        Assert.Same(page, run.Shell.SelectedDocument);
        ReviewRow late = Assert.Single(page.Reviews, row => row.Id == arrived);
        Assert.Contains("fail", late.Display, StringComparison.Ordinal);
        Assert.False(late.Selected);
        await AssertNoticeAsync(view.Window, page);

        run.Connection.Intercept = null;
        string receipt = page.Status;
        await fixture.UiAsync(() => SendFromWindow(view.Window, run.Shell, page, acceptance));
        Assert.Single(run.Connection.Service.Records(type), record => record.Id != arrived);
        Assert.Equal(receipt, page.Status);
        Assert.Contains("needs review", page.PreparedState, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("open", 1200, 800)]
    [InlineData("open", 720, 480)]
    [InlineData("send", 1200, 800)]
    [InlineData("send", 720, 480)]
    [InlineData("after write", 1200, 800)]
    [InlineData("after write", 720, 480)]
    public async Task AnUnreadableReviewListIsReportedAtEveryStage(string stage, int width, int height)
    {
        using var run = await StartAsync();
        await using var view = await ShowAsync(run, width, height);
        ReviewWorkspace? page = stage == "open" ? null : await OpenAsync(run);
        run.Arrive();
        if (stage == "after write") page = await OpenAsync(run);
        bool wrote = false;
        bool failedListing = false;
        run.Connection.Intercept = (method, arguments, call) =>
        {
            string? step = Step(run, method, arguments);
            if (step == Reply) wrote = true;
            if (step != "review" || failedListing || (stage == "after write" && !wrote)) return call();
            failedListing = true;
            return Task.FromException<IReadOnlyList<RecordResponse>>(new JsonException("The review listing is unreadable."));
        };

        if (page is null)
        {
            ReviewWorkspace? opened = await fixture.UiAsync(() => run.Shell.OpenReviewAsync(run.Result.Id, Token));
            Assert.Null(opened);
            Assert.Contains("review", run.Shell.Status, StringComparison.OrdinalIgnoreCase);
            await fixture.Ui(() =>
            {
                view.Window.UpdateLayout();
                Control notice = Assert.Single(view.Window.GetVisualDescendants().OfType<Control>(), control =>
                    AutomationProperties.GetAutomationId(control) == "ReviewOpenNotice" && control.IsEffectivelyVisible);
                Rect bounds = new Rect(notice.Bounds.Size).TransformToAABB(notice.TransformToVisual(view.Window)!.Value);
                Assert.True(new Rect(view.Window.ClientSize).Inflate(0.5).Contains(bounds));
            });
            Assert.Empty(run.Connection.Service.Records("acceptance"));
            return;
        }

        await fixture.UiAsync(async () =>
        {
            TypeIn(view.Window, "Acceptance statement", AcceptanceText);
            await SendFromWindow(view.Window, run.Shell, page, acceptance: true);
        });
        Assert.Equal(AcceptanceText, page.AcceptanceStatement);
        if (stage == "after write")
        {
            Assert.Equal(Assert.Single(run.Connection.Service.Records("acceptance")).Id, page.WrittenId);
            Assert.Contains("Written: acceptance", page.Status, StringComparison.Ordinal);
            Assert.Contains("later reviews could not be read", page.Status, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            Assert.Empty(run.Connection.Service.Records("acceptance"));
            Assert.Contains("review", page.Status, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Written:", page.Status, StringComparison.Ordinal);
        }
        await AssertNoticeAsync(view.Window, page);
    }

    [Theory]
    [InlineData(1200, 800)]
    [InlineData(720, 480)]
    public async Task AReviewWithTheSameIdAndADifferentHashMustBeSeenAgain(int width, int height)
    {
        using var run = await StartAsync();
        await using var view = await ShowAsync(run, width, height);
        string arrived = run.Arrive();
        ReviewWorkspace page = await OpenAsync(run);
        run.Connection.Intercept = (method, arguments, call) => Step(run, method, arguments) == "review"
            ? ChangedHashAsync((Task<IReadOnlyList<RecordResponse>>)call()!) : call();

        await fixture.UiAsync(async () =>
        {
            TypeIn(view.Window, "Acceptance statement", AcceptanceText);
            await SendFromWindow(view.Window, run.Shell, page, acceptance: true);
        });
        Assert.Empty(run.Connection.Service.Records("acceptance"));
        Assert.Equal(AcceptanceText, page.AcceptanceStatement);
        Assert.Contains("needs review", page.Status, StringComparison.OrdinalIgnoreCase);

        await AssertNoticeAsync(view.Window, page);

        async Task<IReadOnlyList<RecordResponse>> ChangedHashAsync(Task<IReadOnlyList<RecordResponse>> answer) =>
            [.. (await answer).Select(row => row.Id == arrived ? row with { Hash = "sha256:" + new string('a', 64) } : row)];
    }

    [Theory]
    [InlineData(false, 1200, 800)]
    [InlineData(false, 720, 480)]
    [InlineData(true, 1200, 800)]
    [InlineData(true, 720, 480)]
    public async Task AReceiptClaimsASignatureOnlyIfTheStoredReviewCarriesOne(bool withDevice, int width, int height)
    {
        using var run = await StartAsync(withDevice);
        await using var view = await ShowAsync(run, width, height);
        ReviewWorkspace page = await OpenAsync(run);
        await fixture.UiAsync(async () =>
        {
            TypeIn(view.Window, "Review summary", ReviewText);
            await SendFromWindow(view.Window, run.Shell, page, acceptance: false);
        });

        RecordResponse stored = Assert.Single(run.Connection.Service.Records("review"));
        bool hasSignature = stored.Envelope.TryGetProperty("signatures", out JsonElement signatures) && signatures.GetArrayLength() > 0;
        Assert.Equal(withDevice, hasSignature);
        Assert.StartsWith("Written: review", page.Status, StringComparison.Ordinal);
        Assert.Equal(hasSignature, page.Status.Split([' ', '.', ',', ':', ';'], StringSplitOptions.RemoveEmptyEntries).Contains("signed", StringComparer.OrdinalIgnoreCase));
        await AssertNoticeAsync(view.Window, page);
    }

    [Theory]
    [InlineData(1200, 800, false, false)]
    [InlineData(1200, 800, true, true)]
    [InlineData(720, 480, false, true)]
    [InlineData(720, 480, true, false)]
    public async Task TheUnknownSendKeepsTypedWordsAndBlocksRetryAfterReopen(int width, int height, bool dark, bool acceptance)
    {
        using var run = await StartAsync();
        MainWindow window = await fixture.Ui(() =>
        {
            run.Shell.SelectedRegion = run.Shell.Regions.First(region => region.Name == "Work");
            var view = new MainWindow(run.Shell) { Width = width, Height = height, RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
            view.Show();
            return view;
        });

        try
        {
            ReviewWorkspace page = await OpenAsync(run);
            string field = acceptance ? "Acceptance statement" : "Review summary";
            string draft = acceptance ? AcceptanceText : ReviewText;
            RawInputModifiers shortcut = acceptance ? RawInputModifiers.Control | RawInputModifiers.Shift : RawInputModifiers.Control;
            int writes = 0;
            run.Connection.Intercept = (method, arguments, call) =>
            {
                if (Step(run, method, arguments) != Reply) return call();
                Interlocked.Increment(ref writes);
                return LoseReplyAsync((Task<WriteOutcome>)call()!);
            };

            await fixture.UiAsync(async () =>
            {
                Keys.Focus(window, field);
                Keys.Type(window, draft, field);
                window.KeyPress(Key.Enter, shortcut, PhysicalKey.Enter, null);
                await run.Shell.PendingOperation;
            });

            Assert.Contains("outcome is unknown", page.Status, StringComparison.OrdinalIgnoreCase);
            Assert.False(page.CanSubmit);
            Assert.Contains("outcome is unknown", page.PreparedState, StringComparison.OrdinalIgnoreCase);
            ReviewWorkspace reopened = await OpenAsync(run);
            Assert.Equal(draft, acceptance ? reopened.AcceptanceStatement : reopened.ReviewSummary);
            Assert.Contains("outcome is unknown", reopened.Status, StringComparison.OrdinalIgnoreCase);
            Assert.False(reopened.CanSubmit);
            Assert.Contains("outcome is unknown", reopened.PreparedState, StringComparison.OrdinalIgnoreCase);

            await fixture.UiAsync(async () =>
            {
                Keys.Focus(window, field);
                window.KeyPress(Key.Enter, shortcut, PhysicalKey.Enter, null);
                await run.Shell.PendingOperation;
            });

            Assert.Equal(1, writes);
            Assert.Single(run.Connection.Service.Records(acceptance ? "acceptance" : "review"));
        }
        finally { await fixture.Ui(window.Close); }
    }

    [Theory]
    [InlineData(false, 1200, 800)]
    [InlineData(false, 720, 480)]
    [InlineData(true, 1200, 800)]
    [InlineData(true, 720, 480)]
    public async Task ACheckCannotMakeAnUnresolvedSendReusable(bool acceptance, int width, int height)
    {
        using var run = await StartAsync();
        await using var view = await ShowAsync(run, width, height);
        ReviewWorkspace page = await OpenAsync(run);
        int writes = 0;
        run.Connection.Intercept = (method, arguments, call) =>
        {
            if (Step(run, method, arguments) != Reply) return call();
            Interlocked.Increment(ref writes);
            // The client's wait ends before the runtime has confirmed whether the write arrived.
            return Task.FromException<WriteOutcome>(new ClientTimeoutException(outcomeUnknown: true));
        };

        await fixture.UiAsync(async () =>
        {
            TypeIn(view.Window, acceptance ? "Acceptance statement" : "Review summary", acceptance ? AcceptanceText : ReviewText);
            await SendFromWindow(view.Window, run.Shell, page, acceptance);
            Button check = ControlIn<Button>(view.Window, page, button => Equals(button.Content, "Check the subject"));
            check.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await run.Shell.PendingOperation;
        });

        Assert.Contains("outcome is unknown", page.Status, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("outcome is unknown", page.PreparedState, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("the check found no changes to the preparation", page.PreparedState, StringComparison.OrdinalIgnoreCase);
        Assert.False(page.CanSubmit);
        await AssertNoticeAsync(view.Window, page);
        await fixture.Ui(() => AssertReachable(view.Window,
            ControlIn<TextBlock>(view.Window, page, control => control.Text == page.PreparedState)));
        await fixture.UiAsync(() => SendFromWindow(view.Window, run.Shell, page, acceptance));
        Assert.Equal(1, writes);
    }

    [Theory]
    [InlineData(false, false, 1200, 800)]
    [InlineData(false, false, 720, 480)]
    [InlineData(false, true, 1200, 800)]
    [InlineData(false, true, 720, 480)]
    [InlineData(true, false, 1200, 800)]
    [InlineData(true, false, 720, 480)]
    [InlineData(true, true, 1200, 800)]
    [InlineData(true, true, 720, 480)]
    public async Task ATargetRefusalOnCheckKeepsTheUncertaintyNotice(bool acceptance, bool runtimeUnavailable, int width, int height)
    {
        using var run = await StartAsync();
        await using var view = await ShowAsync(run, width, height);
        ReviewWorkspace page = await OpenAsync(run);
        string field = acceptance ? "Acceptance statement" : "Review summary";
        string words = acceptance ? AcceptanceText : ReviewText;
        string recordType = acceptance ? "acceptance" : "review";
        run.Connection.Intercept = (method, arguments, call) => Step(run, method, arguments) == Reply
            ? LoseReplyAsync((Task<WriteOutcome>)call()!) : call();

        await fixture.UiAsync(async () =>
        {
            MainWindow window = view.Window;
            TypeIn(window, field, words);
            await SendFromWindow(window, run.Shell, page, acceptance);
            Assert.Single(run.Connection.Service.Records(recordType));
            string uncertainty = page.Status;
            Assert.Contains("outcome is unknown", uncertainty, StringComparison.OrdinalIgnoreCase);

            if (runtimeUnavailable) run.Connection.IsAvailable = false;
            else run.Shell.ActingOverride = run.Reviewer;
            Button check = ControlIn<Button>(window, page, button => Equals(button.Content, "Check the subject"));
            check.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await run.Shell.PendingOperation;

            Assert.DoesNotContain("nothing was sent", run.Shell.Status, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("nothing was sent", page.PreparedState, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(runtimeUnavailable ? "(unavailable)" : "the acting principal is", page.PreparedState, StringComparison.Ordinal);
            Assert.Equal(uncertainty, page.Status);
            Assert.False(ControlIn<Button>(window, page, button => Equals(button.Content, "Send the " + recordType)).IsEnabled);
            Assert.Equal(words, acceptance ? page.AcceptanceStatement : page.ReviewSummary);
            Assert.Single(run.Connection.Service.Records(recordType));
        });
        await AssertNoticeAsync(view.Window, page);
    }

    [Theory]
    [InlineData(false, false, 1200, 800)]
    [InlineData(false, false, 720, 480)]
    [InlineData(true, false, 1200, 800)]
    [InlineData(true, false, 720, 480)]
    [InlineData(false, true, 1200, 800)]
    [InlineData(false, true, 720, 480)]
    [InlineData(true, true, 1200, 800)]
    [InlineData(true, true, 720, 480)]
    public async Task AFailedCheckExplainsWhatItFoundWhileTheSendStaysUnknown(bool acceptance, bool withdrawn, int width, int height)
    {
        using var run = await StartAsync();
        await using var view = await ShowAsync(run, width, height);
        ReviewWorkspace page = await OpenAsync(run);
        string field = acceptance ? "Acceptance statement" : "Review summary";
        string words = acceptance ? AcceptanceText : ReviewText;
        string recordType = acceptance ? "acceptance" : "review";
        await fixture.Ui(() => run.Shell.ToggleBottom());
        bool checking = false;
        run.Connection.Intercept = (method, arguments, call) => Step(run, method, arguments) switch
        {
            Reply => LoseReplyAsync((Task<WriteOutcome>)call()!),
            Subject when checking && withdrawn => Task.FromResult<RecordResponse?>(null),
            "review" when checking && !withdrawn => Task.FromException<IReadOnlyList<RecordResponse>>(new IOException("The review list is unavailable.")),
            _ => call(),
        };

        await fixture.UiAsync(async () =>
        {
            MainWindow window = view.Window;
            TypeIn(window, field, words);
            await SendFromWindow(window, run.Shell, page, acceptance);
            Assert.Single(run.Connection.Service.Records(recordType));
            Assert.Contains("outcome is unknown", page.Status, StringComparison.OrdinalIgnoreCase);

            checking = true;
            Button check = ControlIn<Button>(window, page, button => Equals(button.Content, "Check the subject"));
            Assert.True(check.Focus(NavigationMethod.Tab));
            AssertReachable(window, check);
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            await run.Shell.PendingOperation;

            string expected = withdrawn ? "withdrawn" : "reviews could not be read";
            Assert.Contains(expected, page.PreparedState, StringComparison.OrdinalIgnoreCase);
            AssertReachable(window, ControlIn<TextBlock>(window, page, text => text.Text == page.PreparedState));
            Assert.Contains("outcome is unknown", page.Status, StringComparison.OrdinalIgnoreCase);
            Assert.False(page.CanSubmit);
            Assert.False(ControlIn<Button>(window, page, button => Equals(button.Content, "Send the " + recordType)).IsEnabled);
            Assert.Equal(words, acceptance ? page.AcceptanceStatement : page.ReviewSummary);

            checking = false;
            await SendFromWindow(window, run.Shell, page, acceptance);
            Assert.Single(run.Connection.Service.Records(recordType));
        });
    }

    [Fact]
    public async Task ClosingAnUnknownSendDiscardsTheWordsAndKeepsTheRetryHold()
    {
        using var run = await StartAsync();
        ReviewWorkspace page = await OpenAsync(run);
        int writes = 0;
        run.Connection.Intercept = (method, arguments, call) =>
        {
            if (Step(run, method, arguments) != Reply) return call();
            return Interlocked.Increment(ref writes) == 1 ? LoseReplyAsync((Task<WriteOutcome>)call()!) : call();
        };
        await fixture.UiAsync(async () =>
        {
            page.AcceptanceStatement = AcceptanceText;
            await SubmitAsync(run.Shell, page, acceptance: true);
            Assert.Contains("outcome is unknown", page.Status, StringComparison.OrdinalIgnoreCase);
            run.Shell.Close(page);
            Assert.DoesNotContain(page, run.Shell.Documents);
        });

        ReviewWorkspace reopened = await OpenAsync(run);
        Assert.Empty(reopened.AcceptanceStatement);
        await fixture.UiAsync(async () =>
        {
            reopened.AcceptanceStatement = "A second send would duplicate the unknown one.";
            await SubmitAsync(run.Shell, reopened, acceptance: true);
        });
        Assert.Equal(1, writes);
        Assert.Single(run.Connection.Service.Records("acceptance"));
        Assert.Contains("outcome is unknown", reopened.Status, StringComparison.OrdinalIgnoreCase);
        Assert.False(reopened.CanSubmit);
    }

    [Theory]
    [InlineData(1200, 800, false)]
    [InlineData(1200, 800, true)]
    [InlineData(720, 480, false)]
    [InlineData(720, 480, true)]
    public async Task ARefusalAfterKeyboardSendFocusesAndAnnouncesTheExplanation(int width, int height, bool dark)
    {
        using var run = await StartAsync();
        MainWindow window = await fixture.Ui(() =>
        {
            run.Shell.SelectedRegion = run.Shell.Regions.First(region => region.Name == "Work");
            var view = new MainWindow(run.Shell) { Width = width, Height = height, RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
            view.Show();
            return view;
        });

        try
        {
            ReviewWorkspace page = await OpenAsync(run);
            string arrived = run.Arrive();
            await fixture.UiAsync(async () =>
            {
                Keys.Focus(window, "Acceptance statement");
                Keys.Type(window, AcceptanceText, "Acceptance statement");
                window.KeyPress(Key.Enter, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Enter, null);
                await run.Shell.PendingOperation;
            });
            Assert.Contains("needs review", page.Status, StringComparison.OrdinalIgnoreCase);
            await fixture.Ui(() =>
            {
                window.UpdateLayout();
                SelectableTextBlock message = Assert.Single(window.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    control => ReferenceEquals(control.DataContext, page) && control.IsEffectivelyVisible && control.Text == page.Status);
                Assert.True(message.IsFocused);
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(message));
                Assert.Contains("needs review", message.Text, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("draft", message.Text, StringComparison.OrdinalIgnoreCase);
                AssertReachable(window, message);
            });
            Assert.Equal(arrived, Assert.Single(page.Reviews).Id);
            Assert.Equal(AcceptanceText, page.AcceptanceStatement);
            Assert.Empty(run.Connection.Service.Records("acceptance"));
        }
        finally { await fixture.Ui(window.Close); }
    }

    private async Task<ShownWindow> ShowAsync(ReviewRun run, int width, int height) =>
        new(fixture, await fixture.Ui(() =>
        {
            var window = new MainWindow(run.Shell)
            {
                Width = width, Height = height, RequestedThemeVariant = width < 1000 ? ThemeVariant.Dark : ThemeVariant.Light,
            };
            window.Show();
            window.UpdateLayout();
            Assert.Equal(new Size(width, height), window.ClientSize);
            Assert.Equal(window.RequestedThemeVariant, window.ActualThemeVariant);
            return window;
        }));

    private sealed class ShownWindow(HeadlessFixture fixture, MainWindow window) : IAsyncDisposable
    {
        internal MainWindow Window { get; } = window;
        public async ValueTask DisposeAsync() => await fixture.Ui(Window.Close);
    }

    private static T ControlIn<T>(MainWindow window, object context, Func<T, bool>? matches = null) where T : Control
    {
        window.UpdateLayout();
        return Assert.Single(window.GetVisualDescendants().OfType<T>(), control => control.IsEffectivelyVisible
            && ReferenceEquals(control.DataContext, context) && (matches is null || matches(control)));
    }

    private static void AssertReachable(MainWindow window, Control control)
    {
        var viewport = Assert.IsType<ScrollContentPresenter>(control.FindAncestorOfType<ScrollContentPresenter>());
        // A wrapped notice can be taller than the pane. Its start must be reachable with the whole width visible.
        var start = new Rect(0, 0, control.Bounds.Width, Math.Min(control.Bounds.Height, 24));
        Assert.True(start.Width > 0 && start.Height > 0);
        control.BringIntoView(start);
        window.UpdateLayout();
        Rect inViewport = start.TransformToAABB(control.TransformToVisual(viewport)!.Value);
        Assert.True(new Rect(viewport.Bounds.Size).Inflate(0.5).Contains(inViewport),
            $"Control is clipped: {inViewport} in {viewport.Bounds.Size}.");
    }

    private Task AssertNoticeAsync(MainWindow window, ReviewWorkspace page) => fixture.Ui(() =>
        AssertReachable(window, ControlIn<SelectableTextBlock>(window, page,
            text => AutomationProperties.GetAutomationId(text) == "ReviewStatus" && text.Text == page.Status)));

    private static void TypeIn(MainWindow window, string field, string words)
    {
        Keys.Focus(window, field);
        TextBox box = Assert.Single(window.GetVisualDescendants().OfType<TextBox>(), control => control.IsFocused
            && AutomationProperties.GetName(control) == field);
        box.SelectAll();
        Keys.Type(window, words, field);
    }

    private static Task SendFromWindow(MainWindow window, ShellViewModel shell, ReviewWorkspace page, bool acceptance)
    {
        string field = acceptance ? "Acceptance statement" : "Review summary";
        Keys.Focus(window, field);
        TextBox box = ControlIn<TextBox>(window, page, text => AutomationProperties.GetName(text) == field);
        AssertReachable(window, box);
        RawInputModifiers shortcut = acceptance ? RawInputModifiers.Control | RawInputModifiers.Shift : RawInputModifiers.Control;
        window.KeyPress(Key.Enter, shortcut, PhysicalKey.Enter, null);
        return shell.PendingOperation;
    }

    private static Task SubmitAsync(ShellViewModel shell, ReviewWorkspace page, bool acceptance) =>
        acceptance ? shell.SubmitAcceptanceAsync(page, Token) : shell.SubmitReviewAsync(page, Token);

    private static async Task<WriteOutcome> LoseReplyAsync(Task<WriteOutcome> write)
    {
        WriteOutcome result = await write;
        Assert.True(result.Ok, result.Problem?.Message);
        throw new ClientTimeoutException(outcomeUnknown: true);
    }

    private async Task<ReviewWorkspace> OpenAsync(ReviewRun run) =>
        Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => run.Shell.OpenReviewAsync(run.Result.Id, Token)));

    private async Task<ReviewRun> StartAsync(bool withDevice = false)
    {
        string root = Seed.Temp("review-submission");
        string scratch = Seed.Temp("review-submission-seed");
        string person = Seed.Init(root);
        string contributor = Seed.Admit(root, person, scratch, "Writer", "agent", "contributor");
        string reviewer = Seed.Admit(root, person, scratch, "Reviewer", "agent", "reviewer");
        if (withDevice)
        {
            string device = Seed.Id(Seed.Cli("--estate", root, "--json", "devices", "create", "--principal", person, "--name", "Review test device", "--custody", "file"));
            Seed.Cli("--estate", root, "--json", "devices", "admit", device, "--by", person, "--note", "Test device.");
        }

        var connection = new ReviewTestConnection(root);
        var shell = new ShellViewModel(_ => connection, new FakeRuntimeManager(), new Preferences(Seed.Temp("review-submission-prefs"))) { ActingOverride = person };
        try
        {
            WriteOutcome order = connection.Service.NewRecord(new("work-order", person, Seed.Json(Order)));
            Assert.True(order.Ok, order.Problem?.Message);
            WriteOutcome assignment = connection.Service.Assign(new("W-1", contributor, person, Seed.Json(Brief)));
            Assert.True(assignment.Ok, assignment.Problem?.Message);
            string started = DateTimeOffset.UtcNow.AddSeconds(-30).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            WriteOutcome attempt = connection.Service.Attempt(new(assignment.Written!.Id, contributor, "draft", "Write the manuscript.", At: started));
            Assert.True(attempt.Ok, attempt.Problem?.Message);
            WriteOutcome result = connection.Service.Result(new(attempt.Written!.Id, contributor, Seed.Json(Completed)));
            Assert.True(result.Ok, result.Problem?.Message);
            await fixture.UiAsync(() => shell.OpenEstateAsync(root, Token));
            Assert.Equal("idle", shell.RequestState);
            return new(connection, shell, person, reviewer, attempt.Written.Id, Assert.IsType<RecordResponse>(connection.Service.Record(result.Written!.Id)));
        }
        catch
        {
            shell.Dispose();
            connection.Dispose();
            throw;
        }
    }

    private static string? Step(ReviewRun run, string method, object?[] arguments) => method switch
    {
        nameof(IEstateApi.NewRecordAsync) => Reply,
        nameof(IEstateApi.PresencePromptsAsync) when arguments[0] is PresencePromptsRequest { After: null, Wait: 0 } => Presence,
        nameof(IEstateApi.RecordAsync) when Equals(arguments[0], run.Result.Id) => Subject,
        nameof(IEstateApi.RecordAsync) when Equals(arguments[0], run.AttemptId) => Attempt,
        nameof(IEstateApi.RecordsAsync) => (string?)arguments[0],
        nameof(IEstateApi.CommunicationAsync) => Profile,
        _ => null,
    };

    private sealed record ReviewRun(ReviewTestConnection Connection, ShellViewModel Shell, string Operator, string Reviewer, string AttemptId, RecordResponse Result) : IDisposable
    {
        internal string Arrive(string body = Failing)
        {
            WriteOutcome review = Connection.Service.NewRecord(new("review", Reviewer, Seed.Json(body), $"result:{Result.Id}:{Result.Hash}"));
            Assert.True(review.Ok, review.Problem?.Message);
            return review.Written!.Id;
        }

        public void Dispose() => Shell.Dispose();
    }

    private sealed class ReplyGate
    {
        private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int used;

        internal Task Entered => entered.Task;
        internal void Release() => release.TrySetResult();
        internal object HoldOnce(object answer)
        {
            if (Interlocked.Exchange(ref used, 1) != 0) return answer;
            return answer switch
            {
                Task<RecordResponse?> record => HoldAsync(record),
                Task<IReadOnlyList<RecordResponse>> records => HoldAsync(records),
                Task<CommunicationProfile> profile => HoldAsync(profile),
                Task<PresencePromptsResponse> prompts => HoldAsync(prompts),
                Task<WriteOutcome> write => HoldAsync(write),
                _ => throw new InvalidOperationException("The selected call did not return a held reply."),
            };
        }

        private async Task<T> HoldAsync<T>(Task<T> answer)
        {
            T snapshot = await answer;
            entered.SetResult();
            await release.Task;
            return snapshot;
        }
    }
}
