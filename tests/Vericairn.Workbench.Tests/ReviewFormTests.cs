// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Updates;
using Vericairn.Runtime.Service;
using Vericairn.Sdk;

namespace Vericairn.Workbench.Tests;

/// <summary>A form that was sent, and what a person sees of it on another tab, on a page opened again and at the next press of Send.</summary>
public sealed partial class ReviewTabTests
{
    private const string AnotherOrder = "W-2";
    private const string TwoFindings = "error: the closing paragraph is missing\nwarning: the page numbers restart";
    private static readonly string[] AssignmentFields =
        ["Outcome", "Permitted changes", "Prohibited effects", "Workspace", "Limits", "Expected outputs", "Review criteria", "Recovery", "Note"];

    public static TheoryData<string, string, bool, int, int> SentFormsAndOtherTabs
    {
        get
        {
            var cases = new TheoryData<string, string, bool, int, int>();
            foreach ((string form, string other) in new[]
            {
                ("assignment", "assignment"), ("assignment", "assignment with another list"), ("assignment", "review"), ("assignment", "acceptance"),
                ("review", "assignment"), ("review", "review"), ("acceptance", "assignment"), ("acceptance", "review"),
            })
                foreach (bool click in new[] { true, false })
                {
                    cases.Add(form, other, click, 1200, 800);
                    cases.Add(form, other, click, 720, 480);
                }

            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(SentFormsAndOtherTabs))]
    public Task GoingToAnotherTabAndBackChangesNothingInASentForm(string form, string other, bool click, int width, int height) =>
        WithReceiptFormAsync(form, width, height, async (estate, shell, window, page) =>
        {
            string receipt = await SendFirstAsync(estate, shell, window, page, form);
            string sent = await fixture.Ui(() => Shown(window, form));
            Document second = await OpenOtherTabAsync(estate, shell, window, other);
            string draft = await fixture.Ui(() => Shown(window, FormOf(other)));

            await SwitchTabAsync(window, shell, page, click);
            Assert.Equal(sent, await fixture.Ui(() => Shown(window, form)));
            await AssertUnchangedSendAsync(estate, shell, window, page, form, receipt);

            await SwitchTabAsync(window, shell, second, click);
            Assert.Equal(draft, await fixture.Ui(() => Shown(window, FormOf(other))));
            Assert.True(await fixture.Ui(() => ReceiptButton(window, second, FormOf(other)).IsEnabled));
            await SwitchTabAsync(window, shell, page, click);
            await AssertUnchangedSendAsync(estate, shell, window, page, form, receipt);
        });

    [Theory]
    [MemberData(nameof(SentFormsAndOtherTabs))]
    public Task OpeningASentFormAgainFromAnotherTabShowsItEmptyWithSendOff(string form, string other, bool click, int width, int height) =>
        WithReceiptFormAsync(form, width, height, async (estate, shell, window, page) =>
        {
            string receipt = await SendFirstAsync(estate, shell, window, page, form);
            Document second = await OpenOtherTabAsync(estate, shell, window, other);
            string draft = await fixture.Ui(() => Shown(window, FormOf(other)));
            await fixture.UiAsync(() => RefreshFromKeyboardAsync(window, shell));
            await SwitchTabAsync(window, shell, page, click);
            await SwitchTabAsync(window, shell, second, click);

            Document reopened = await OpenReceiptFormAsync(estate, shell, form);
            Assert.NotSame(page, reopened);
            AssertEmptyReceiptForm(reopened);
            await AssertUnchangedSendAsync(estate, shell, window, reopened, form, receipt);
            AssertEmptyReceiptForm(reopened);

            await SwitchTabAsync(window, shell, second, click);
            Assert.Equal(draft, await fixture.Ui(() => Shown(window, FormOf(other))));
        });

    public static TheoryData<string, string, int, int> ChangedForms
    {
        get
        {
            var cases = new TheoryData<string, string, int, int>();
            foreach (string form in new[] { "review", "acceptance", "assignment" })
                foreach (string between in new[] { "nothing", "a refusal", "a reconnect", "a restart" })
                {
                    cases.Add(form, between, 1200, 800);
                    cases.Add(form, between, 720, 480);
                }

            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(ChangedForms))]
    public Task AFormWithNewWordsAfterASendComesBackWholeAndIsSentAsShown(string form, string between, int width, int height) =>
        WithReceiptFormAsync(form, width, height, async (estate, shell, window, page) =>
        {
            string receipt = await SendFirstAsync(estate, shell, window, page, form);
            string sent = await fixture.Ui(() => Shown(window, form));
            await fixture.Ui(() => TypeReceiptField(window, form, "Still not ready: I read it again."));
            string open = await fixture.Ui(() => Shown(window, form));
            Assert.Equal(sent.Replace(FirstWords(form), "Still not ready: I read it again.", StringComparison.Ordinal), open);

            if (between == "a refusal")
            {
                if (form == "assignment")
                {
                    await fixture.UiAsync(async () =>
                    {
                        shell.SelectedActing = shell.ActingCandidates.Single(device => device.Principal == estate.Reviewer);
                        await shell.PendingOperation;
                    });
                }
                else
                {
                    AddReviewByReviewer(estate, estate.Result);
                }

                await SendReceiptFormAsync(shell, window, page, form, pointer: true);
                Assert.Contains("Your draft is kept", ReceiptStatus(page), StringComparison.Ordinal);
                Assert.Contains("nothing was sent", ReceiptStatus(page), StringComparison.Ordinal);
                Assert.Equal(1, StoredReceiptCount(estate, form));
                Assert.Equal(open, await fixture.Ui(() => Shown(window, form)));
                if (form == "assignment")
                {
                    await fixture.UiAsync(async () =>
                    {
                        shell.SelectedActing = shell.ActingCandidates.Single(device => device.Principal == estate.Operator);
                        await shell.PendingOperation;
                    });
                }
            }
            else if (between is "a reconnect" or "a restart")
            {
                if (between == "a reconnect") await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
                else Assert.IsType<ReviewTestConnection>(page.OpenedConnection).Restart();
                await fixture.Ui(() => shell.SelectedDocument = page);
                await SendReceiptFormAsync(shell, window, page, form, pointer: true);
                Assert.Contains("was started or connected again", ReceiptStatus(page), StringComparison.Ordinal);
                Assert.Equal(1, StoredReceiptCount(estate, form));
            }

            Document reopened = await OpenReceiptFormAsync(estate, shell, form);
            Assert.Equal(receipt, ReceiptStatus(reopened));
            Assert.Equal(open, await fixture.Ui(() => Shown(window, form)));
            await SendReceiptFormAsync(shell, window, reopened, form, pointer: true);
            Assert.Equal(2, StoredReceiptCount(estate, form));
            Assert.Equal(open, StoredForm(estate, reopened, form));
        });

    [Theory]
    [MemberData(nameof(ReceiptForms))]
    public async Task AChangedFormComesBackWholeOverAPairing(string form, int width, int height)
    {
        Estate estate = SeedEstate(addDevices: true);
        if (form == "acceptance") AddReviewByReviewer(estate, estate.Result);
        using var service = new ReviewTestConnection(estate.Root);
        var target = new RuntimeConnection(Ulid.NewUlid().Value, "runtime.invalid:7443", "estate", "Example Estate",
            "pin", Ulid.NewUlid().Value, "key", estate.Operator, "Operator", ["local-network"], "");
        using var shell = new ShellViewModel(_ => throw new InvalidOperationException("Do not open a local runtime."),
            new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-review-form-prefs")),
            new ReleaseUpdates(new RecordedReleaseSource(null)), PairedEstatePathTests.Keep(target),
            entry => new PairedEstateConnection(entry, (value, _) => Task.FromResult(PairedEstatePathTests.Observation(value)), _ => service.Api));
        await fixture.UiAsync(() => shell.OpenPairedEstateAsync(target.Id, Token));
        MainWindow window = await ShowReconnectWindowAsync(shell, width, height, dark: width < 1000);
        try
        {
            Document page = await OpenReceiptFormAsync(estate, shell, form);
            string receipt = await SendFirstAsync(estate, shell, window, page, form);
            await fixture.Ui(() => TypeReceiptField(window, form, "Still not ready: I read it again."));
            string open = await fixture.Ui(() => Shown(window, form));

            await fixture.UiAsync(() => shell.OpenPairedEstateAsync(target.Id, Token));
            Document reopened = await OpenReceiptFormAsync(estate, shell, form);
            Assert.Equal(receipt, ReceiptStatus(reopened));
            Assert.Equal(open, await fixture.Ui(() => Shown(window, form)));
            await SendReceiptFormAsync(shell, window, reopened, form, pointer: true);
            Assert.Equal(2, StoredReceiptCount(estate, form));
            Assert.Equal(open, StoredForm(estate, reopened, form));
        }
        finally { await fixture.Ui(window.Close); }
    }

    [Theory]
    [MemberData(nameof(ReceiptForms))]
    public Task WordsTypedDuringASendAreOnThePageOpenedAgain(string form, int width, int height) =>
        WithReceiptFormAsync(form, width, height, async (estate, shell, window, page) =>
        {
            await SendWhileAsync(estate, shell, window, page, form, () => TypeReceiptField(window, form, "Typed while the send waited."));
            string open = await fixture.Ui(() => Shown(window, form));
            Assert.Contains("Typed while the send waited.", open, StringComparison.Ordinal);
            Assert.True(await fixture.Ui(() => ReceiptButton(window, page, form).IsEnabled));

            Document reopened = await OpenReceiptFormAsync(estate, shell, form);
            Assert.Equal(open, await fixture.Ui(() => Shown(window, form)));
            await SendReceiptFormAsync(shell, window, reopened, form, pointer: false);
            Assert.Equal(2, StoredReceiptCount(estate, form));
            Assert.Equal(open, StoredForm(estate, reopened, form));
        });

    [Theory]
    [MemberData(nameof(ReceiptForms))]
    public Task ALetterTypedAndRemovedDuringASendIsNoEdit(string form, int width, int height) =>
        WithReceiptFormAsync(form, width, height, async (estate, shell, window, page) =>
        {
            string receipt = await SendWhileAsync(estate, shell, window, page, form, () => TypeAndRemoveALetter(window, ReceiptField(form)));
            await AssertUnchangedSendAsync(estate, shell, window, page, form, receipt);

            Document reopened = await OpenReceiptFormAsync(estate, shell, form);
            AssertEmptyReceiptForm(reopened);
            await AssertUnchangedSendAsync(estate, shell, window, reopened, form, receipt);
        });

    /// <summary>A review or an acceptance shows its receipt only after two more reads, and until then the send is still on its way.</summary>
    [Theory]
    [InlineData("review", 1200, 800)]
    [InlineData("review", 720, 480)]
    [InlineData("acceptance", 1200, 800)]
    [InlineData("acceptance", 720, 480)]
    public Task ALetterTypedBeforeTheWriteAnsweredAndRemovedBeforeTheReceiptShowsIsNoEdit(string form, int width, int height) =>
        WithReceiptFormAsync(form, width, height, async (estate, shell, window, page) =>
        {
            var reading = TestTiming.Signal();
            var release = TestTiming.Signal();
            bool written = false;
            string words = FirstWords(form);
            Task? removed = null;
            string receipt = await SendWhileAsync(estate, shell, window, page, form, () =>
            {
                TypeReceiptField(window, form, words + "x");
                ReviewTestConnection connection = Assert.IsType<ReviewTestConnection>(page.OpenedConnection);
                connection.Intercept = (method, arguments, call) =>
                {
                    if (written || method != nameof(IEstateApi.RecordsAsync) || !Equals(arguments[0], "review")) return call();
                    written = true;
                    return HoldAsync((Task<IReadOnlyList<RecordResponse>>)call()!);
                };
                removed = RemoveAsync();
            });
            await removed!;
            Assert.Equal(words, ReceiptWords(page, form));
            await AssertUnchangedSendAsync(estate, shell, window, page, form, receipt);
            AssertEmptyReceiptForm(await OpenReceiptFormAsync(estate, shell, form));

            async Task<IReadOnlyList<RecordResponse>> HoldAsync(Task<IReadOnlyList<RecordResponse>> read)
            {
                IReadOnlyList<RecordResponse> answer = await read;
                reading.TrySetResult();
                await release.Task.WaitAsync(Token);
                return answer;
            }

            async Task RemoveAsync()
            {
                await reading.Task.WaitAsync(TestTiming.HangTimeout, Token);
                Assert.Equal(words + "x", ReceiptWords(page, form));
                TypeReceiptField(window, form, words);
                release.TrySetResult();
            }
        });

    [Theory]
    [InlineData("review", false, 1200, 800)]
    [InlineData("review", false, 720, 480)]
    [InlineData("acceptance", false, 1200, 800)]
    [InlineData("acceptance", false, 720, 480)]
    [InlineData("assignment", false, 1200, 800)]
    [InlineData("assignment", false, 720, 480)]
    [InlineData("review", true, 1200, 800)]
    [InlineData("acceptance", true, 720, 480)]
    [InlineData("assignment", true, 1200, 800)]
    [InlineData("assignment", true, 720, 480)]
    public Task TheFocusOfASendThatTurnsOffGoesToTheReceipt(string form, bool loseReply, int width, int height) =>
        WithReceiptFormAsync(form, width, height, async (estate, shell, window, page) =>
        {
            if (loseReply)
            {
                Assert.IsType<ReviewTestConnection>(page.OpenedConnection).Intercept = (method, _, call) =>
                    method is nameof(IEstateApi.AssignAsync) or nameof(IEstateApi.NewRecordAsync)
                        ? StoreThenLoseReplyAsync((Task<WriteOutcome>)call()!) : call();
            }

            await fixture.Ui(() => FillFirst(estate, window, page, form));
            await fixture.UiAsync(async () =>
            {
                Button send = ReceiptButton(window, page, form);
                send.Focus(NavigationMethod.Tab);
                Assert.True(send.IsFocused);
                window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                await shell.PendingOperation.WaitAsync(TestTiming.HangTimeout, Token);
            });

            await fixture.Ui(() =>
            {
                Assert.False(ReceiptButton(window, page, form).IsEnabled);
                Assert.Contains(loseReply ? "outcome is unknown" : $"Written: {form}", ReceiptStatus(page), StringComparison.Ordinal);
                SelectableTextBlock notice = Assert.Single(window.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.IsFocused);
                Assert.Equal(ReceiptStatus(page), notice.Text);
                Assert.Equal(ReceiptStatus(page), AutomationProperties.GetName(notice));
                Assert.NotEqual(AutomationLiveSetting.Off, AutomationProperties.GetLiveSetting(notice));
                Assert.Same(notice, window.FocusManager?.GetFocusedElement());
            });
        });

    [Theory]
    [MemberData(nameof(ReceiptForms))]
    public Task TheReceiptLeavesTheFocusWhereThePersonTypes(string form, int width, int height) =>
        WithReceiptFormAsync(form, width, height, async (estate, shell, window, page) =>
        {
            await SendWhileAsync(estate, shell, window, page, form, () => TypeReceiptField(window, form, "Typed while the send waited."));
            await fixture.Ui(() => Assert.Equal(ReceiptField(form),
                AutomationProperties.GetName(Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<TextBox>(), box => box.IsFocused))));
        });

    [Theory]
    [InlineData(false, false, 1200, 800)]
    [InlineData(false, false, 720, 480)]
    [InlineData(true, false, 1200, 800)]
    [InlineData(true, false, 720, 480)]
    [InlineData(true, true, 1200, 800)]
    [InlineData(true, true, 720, 480)]
    public Task ACheckedReviewThatIsNoLongerOnRecordIsNamedAndHoldsTheAcceptance(bool sentBefore, bool shownByTheRefusal, int width, int height) =>
        WithReceiptFormAsync("acceptance", width, height, async (estate, shell, window, page) =>
        {
            if (sentBefore) await SendFirstAsync(estate, shell, window, page, "acceptance");
            else await fixture.Ui(() => FillFirst(estate, window, page, "acceptance"));
            await fixture.Ui(() => TypeReceiptField(window, "acceptance", "Accepted after another reading."));
            int before = StoredReceiptCount(estate, "acceptance");
            ReviewRow gone = Assert.Single(((ReviewWorkspace)page).Reviews, review => review.Selected);
            ReviewTestConnection connection = Assert.IsType<ReviewTestConnection>(page.OpenedConnection);
            connection.Intercept = (method, arguments, call) =>
                method == nameof(IEstateApi.RecordsAsync) && Equals(arguments[0], "review")
                    ? WithoutAsync((Task<IReadOnlyList<RecordResponse>>)call()!, gone.Id) : call();

            if (shownByTheRefusal)
            {
                await SendReceiptFormAsync(shell, window, page, "acceptance", pointer: true);
                await AssertHeldAsync(page);
            }

            Document reopened = await OpenReceiptFormAsync(estate, shell, "acceptance");
            await AssertHeldAsync(reopened);
            Assert.True(await fixture.Ui(() => ReceiptButton(window, reopened, "review").IsEnabled) == !sentBefore);

            // The review is on record again, and the person has changed nothing: what they checked is checked.
            connection.Intercept = null;
            reopened = await OpenReceiptFormAsync(estate, shell, "acceptance");
            Assert.Equal(gone.Id, Assert.Single(((ReviewWorkspace)reopened).Reviews, review => review.Selected).Id);
            Assert.True(await fixture.Ui(() => ReceiptButton(window, reopened, "acceptance").IsEnabled));
            Assert.DoesNotContain("No longer on record", ReceiptStatus(reopened), StringComparison.Ordinal);

            // Gone again, and the person looked and changed the acceptance: it is sent as it stands.
            connection.Intercept = (method, arguments, call) =>
                method == nameof(IEstateApi.RecordsAsync) && Equals(arguments[0], "review")
                    ? WithoutAsync((Task<IReadOnlyList<RecordResponse>>)call()!, gone.Id) : call();
            reopened = await OpenReceiptFormAsync(estate, shell, "acceptance");
            await AssertHeldAsync(reopened);
            await fixture.Ui(() => TypeReceiptField(window, "acceptance", "Accepted without the earlier review."));
            string open = await fixture.Ui(() => Shown(window, "acceptance"));
            await SendReceiptFormAsync(shell, window, reopened, "acceptance", pointer: true);
            Assert.Equal(before + 1, StoredReceiptCount(estate, "acceptance"));
            Assert.Equal(open, StoredForm(estate, reopened, "acceptance"));

            async Task AssertHeldAsync(Document held)
            {
                Assert.Contains("No longer on record as you checked it: " + gone.Id[..12], ReceiptStatus(held), StringComparison.Ordinal);
                Assert.Contains("Read the first copy.", ReceiptStatus(held), StringComparison.Ordinal);
                Assert.DoesNotContain(((ReviewWorkspace)held).Reviews, review => review.Selected);
                Assert.False(await fixture.Ui(() => ReceiptButton(window, held, "acceptance").IsEnabled));
                string status = ReceiptStatus(held);
                await SendReceiptFormAsync(shell, window, held, "acceptance", pointer: false);
                Assert.Equal(before, StoredReceiptCount(estate, "acceptance"));
                Assert.Equal(status, ReceiptStatus(held));
            }
        });

    [Theory]
    [InlineData(false, 1200, 800)]
    [InlineData(false, 720, 480)]
    [InlineData(true, 1200, 800)]
    [InlineData(true, 720, 480)]
    public Task AContributorThatIsNotInTheListIsNamedAndHoldsTheAssignment(bool sentBefore, int width, int height) =>
        WithReceiptFormAsync("assignment", width, height, async (estate, shell, window, page) =>
        {
            if (sentBefore) await SendFirstAsync(estate, shell, window, page, "assignment");
            else await fixture.Ui(() => FillFirst(estate, window, page, "assignment"));
            await fixture.Ui(() => TypeReceiptField(window, "assignment", "Prepare the second copy."));
            string open = await fixture.Ui(() => Shown(window, "assignment"));
            int before = StoredReceiptCount(estate, "assignment");
            ReviewTestConnection connection = Assert.IsType<ReviewTestConnection>(page.OpenedConnection);
            connection.Intercept = (method, arguments, call) =>
                method == nameof(IEstateApi.RecordsAsync) && Equals(arguments[0], "principal")
                    ? WithoutAsync((Task<IReadOnlyList<RecordResponse>>)call()!, estate.Contributor) : call();

            Document reopened = await OpenReceiptFormAsync(estate, shell, "assignment");
            Assert.Contains("The contributor on this form, Contributor One (agent), is not in the list now.", ReceiptStatus(reopened), StringComparison.Ordinal);
            Assert.Null(((AssignmentComposer)reopened).Contributor);
            await fixture.Ui(() =>
            {
                TypeReceiptField(window, "assignment", "Prepare the third copy.");
                Assert.False(ReceiptButton(window, reopened, "assignment").IsEnabled);
            });
            await SendReceiptFormAsync(shell, window, reopened, "assignment", pointer: false);
            Assert.Equal(before, StoredReceiptCount(estate, "assignment"));

            // The list holds the contributor again: the person's choice stands.
            connection.Intercept = null;
            reopened = await OpenReceiptFormAsync(estate, shell, "assignment");
            string whole = await fixture.Ui(() => Shown(window, "assignment"));
            Assert.Equal(open.Replace("second", "third", StringComparison.Ordinal), whole);
            Assert.DoesNotContain("not in the list", ReceiptStatus(reopened), StringComparison.Ordinal);
            await SendReceiptFormAsync(shell, window, reopened, "assignment", pointer: true);
            Assert.Equal(before + 1, StoredReceiptCount(estate, "assignment"));
            Assert.Equal(whole, StoredForm(estate, reopened, "assignment"));
        });

    private static async Task<IReadOnlyList<RecordResponse>> WithoutAsync(Task<IReadOnlyList<RecordResponse>> read, string id) =>
        [.. (await read).Where(record => record.Id != id)];

    private static string FormOf(string tab) => tab.Split(' ')[0];

    private static string AddReviewByReviewer(Estate estate, string subject, string summary = "Read the first copy.")
    {
        using var service = EstateService.Open(estate.Root);
        RecordResponse record = Assert.IsType<RecordResponse>(service.Record(subject));
        WriteOutcome review = service.NewRecord(new("review", estate.Reviewer,
            Seed.Json($$"""{"independence":"independent-agent","outcome":"pass","summary":"{{summary}}","findings":[]}"""),
            $"{record.Type}:{record.Id}:{record.Hash}"));
        Assert.True(review.Ok, review.Problem?.Message);
        return review.Written!.Id;
    }

    // A second tab with an unsent draft, chosen so that a control shared with the first tab would have something else to write.
    private async Task<Document> OpenOtherTabAsync(Estate estate, ShellViewModel shell, MainWindow window, string other)
    {
        string chosen = estate.Reviewer;
        string result = estate.Result;
        if (FormOf(other) == "assignment")
        {
            AddOrder(estate, AnotherOrder);
            if (other != "assignment") chosen = Seed.Admit(estate.Root, estate.Operator, Seed.Temp("wb-form-admit"), "Another Writer", "agent", "contributor");
        }
        else
        {
            if (shell.Documents.OfType<ReviewWorkspace>().Any())
            {
                using var service = EstateService.Open(estate.Root);
                result = AddResult(service, estate.Operator, estate.Contributor);
            }

            AddReviewByReviewer(estate, result, "Read the other result.");
        }

        Document page = await fixture.UiAsync<Document>(async () => FormOf(other) == "assignment"
            ? Assert.IsType<AssignmentComposer>(await shell.OpenComposerAsync(AnotherOrder, Token))
            : Assert.IsType<ReviewWorkspace>(await shell.OpenReviewAsync(result, Token)));
        await fixture.Ui(() =>
        {
            if (page is AssignmentComposer composer)
            {
                FillComposer(composer, chosen);
                composer.Outcome = "Prepare something else.";
            }
            else
            {
                FillReview((ReviewWorkspace)page);
                ((ReviewWorkspace)page).ReviewOutcome = "findings";
                ((ReviewWorkspace)page).Reviews[0].Selected = true;
            }
        });
        return page;
    }

    private static void AddOrder(Estate estate, string key)
    {
        using var service = EstateService.Open(estate.Root);
        WriteOutcome order = service.NewRecord(new("work-order", estate.Operator, Seed.Json(Order.Replace("W-1", key, StringComparison.Ordinal))));
        Assert.True(order.Ok, order.Problem?.Message);
    }

    private Task SwitchTabAsync(MainWindow window, ShellViewModel shell, Document page, bool click) =>
        fixture.Ui(() => SwitchTab(window, shell, page, click));

    private static void SwitchTab(MainWindow window, ShellViewModel shell, Document page, bool click)
    {
        window.UpdateLayout();
        TabItem Header(Document of) => Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<TabItem>(), tab => ReferenceEquals(tab.DataContext, of));
        if (click)
        {
            // The strip scrolls to the selected tab after a layout pass. Let it, then scroll to the tab to click.
            Dispatcher.UIThread.RunJobs();
            TabItem tab = Header(page);
            tab.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Point point = Assert.IsType<Point>(tab.TranslatePoint(new Point(12, tab.Bounds.Height / 2), window));
            window.MouseMove(point, RawInputModifiers.None);
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        }
        else
        {
            Header(shell.SelectedDocument!).Focus(NavigationMethod.Tab);
            int steps = shell.Documents.IndexOf(page) - shell.Documents.IndexOf(shell.SelectedDocument!);
            for (int step = 0; step < Math.Abs(steps); step++)
            {
                if (steps < 0) window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
                else window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                window.UpdateLayout();
            }
        }

        window.UpdateLayout();
        Assert.Same(page, shell.SelectedDocument);
    }

    private static void FillFirst(Estate estate, MainWindow window, Document page, string form)
    {
        if (page is AssignmentComposer composer) FillComposer(composer, estate.Contributor);
        else if (page is ReviewWorkspace review && form == "review") (review.ReviewOutcome, review.ReviewFindings) = ("fail", TwoFindings);
        else if (page is ReviewWorkspace acceptance)
            acceptance.Reviews.First(review => !review.Display.EndsWith(SecondReview, StringComparison.Ordinal)).Selected = true;
        TypeReceiptField(window, form, FirstWords(form));
    }

    // Holds the write's reply, lets the person act, releases the reply and waits for the end of the send.
    private async Task<string> SendWhileAsync(Estate estate, ShellViewModel shell, MainWindow window, Document page, string form, Action act)
    {
        ReviewTestConnection connection = Assert.IsType<ReviewTestConnection>(page.OpenedConnection);
        var entered = TestTiming.Signal();
        var release = TestTiming.Signal();
        connection.Intercept = (method, _, call) => method is nameof(IEstateApi.AssignAsync) or nameof(IEstateApi.NewRecordAsync)
            ? HoldAsync((Task<WriteOutcome>)call()!) : call();
        await fixture.Ui(() => FillFirst(estate, window, page, form));
        await fixture.UiAsync(async () =>
        {
            Keys.Focus(window, ReceiptField(form));
            RawInputModifiers modifiers = form == "acceptance" ? RawInputModifiers.Control | RawInputModifiers.Shift : RawInputModifiers.Control;
            window.KeyPress(Key.Enter, modifiers, PhysicalKey.Enter, null);
            Task send = shell.PendingOperation;
            try
            {
                await entered.Task.WaitAsync(TestTiming.HangTimeout, Token);
                act();
            }
            finally { release.TrySetResult(); }
            await send.WaitAsync(TestTiming.HangTimeout, Token);
        });
        connection.Intercept = null;
        Assert.Equal(1, StoredReceiptCount(estate, form));
        Assert.StartsWith($"Written: {form}", ReceiptStatus(page), StringComparison.Ordinal);
        return ReceiptStatus(page);

        async Task<WriteOutcome> HoldAsync(Task<WriteOutcome> write)
        {
            WriteOutcome outcome = await write;
            entered.TrySetResult();
            await release.Task.WaitAsync(Token);
            return outcome;
        }
    }

    private static TextBox FieldBox(MainWindow window, string field)
    {
        window.UpdateLayout();
        return Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<TextBox>(), box =>
            box.IsEffectivelyVisible && AutomationProperties.GetName(box) == field);
    }

    private static void TypeAndRemoveALetter(MainWindow window, string field)
    {
        Keys.Focus(window, field);
        TextBox box = FieldBox(window, field);
        string before = box.Text ?? string.Empty;
        box.CaretIndex = before.Length;
        Keys.Type(window, "x", field);
        Assert.Equal(before + "x", box.Text);
        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        Assert.Equal(before, box.Text ?? string.Empty);
    }

    // What the person sees of one form, read from the controls in the window: a line for each field.
    private static string Shown(MainWindow window, string form)
    {
        window.UpdateLayout();
        Control[] controls = [.. window.DocumentTabs.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible)];
        string Chosen(string name) => Assert.Single(controls.OfType<ComboBox>(), box => AutomationProperties.GetName(box) == name).SelectedItem switch
        {
            ContributorRow row => row.Id,
            object value => value.ToString()!,
            null => "nothing",
        };
        string Words(string name) => Lines(FieldBox(window, name).Text);
        return string.Join('\n', form switch
        {
            "review" => ["outcome: " + Chosen("Review outcome"), "summary: " + Words("Review summary"),
                "findings: " + Words("Findings, one per line, prefixed error:, warning: or info:")],
            "acceptance" => ["statement: " + Words("Acceptance statement"), "basis: " + string.Join(", ", controls.OfType<CheckBox>()
                .Where(box => box.IsChecked == true).Select(box => ((ReviewRow)box.DataContext!).Id).Order(StringComparer.Ordinal))],
            _ => (string[])["contributor: " + Chosen("Contributor"), .. AssignmentFields.Select(field => field + ": " + Words(field))],
        });
    }

    // The same lines, read from the record that the page's receipt names.
    private static string StoredForm(Estate estate, Document page, string form)
    {
        using var service = EstateService.Open(estate.Root);
        string id = Assert.IsType<string>(page is AssignmentComposer composer ? composer.WrittenId : ((ReviewWorkspace)page).WrittenId);
        return StoredForm(Assert.IsType<RecordResponse>(service.Record(id)), form);
    }

    private static string StoredForm(RecordResponse record, string form)
    {
        Assert.Equal(form, record.Type);
        JsonElement body = record.Envelope.GetProperty("body");
        string Text(JsonElement from, string name) => from.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
        string[] All(JsonElement from, string name) => [.. from.GetProperty(name).EnumerateArray().Select(entry => entry.GetString()!)];
        if (form == "review")
            return string.Join('\n', "outcome: " + Text(body, "outcome"), "summary: " + Lines(Text(body, "summary")), "findings: "
                + string.Join(" | ", body.GetProperty("findings").EnumerateArray().Select(finding => Text(finding, "severity") + ": " + Text(finding, "summary"))));
        if (form == "acceptance")
            return string.Join('\n', "statement: " + Lines(Text(body, "statement")), "basis: " + string.Join(", ", All(body, "basis").Order(StringComparer.Ordinal)));
        JsonElement brief = body.GetProperty("brief");
        string[] lines = ["contributor: " + Text(body, "contributor"), .. AssignmentFields.Select(field => field + ": " + field switch
        {
            "Outcome" or "Recovery" => Lines(Text(brief, field.ToLowerInvariant())),
            "Note" => Lines(Text(body, "note")),
            "Permitted changes" => string.Join(" | ", All(brief, "permittedChanges")),
            "Prohibited effects" => string.Join(" | ", All(brief, "prohibitedEffects")),
            "Expected outputs" => string.Join(" | ", All(brief, "expectedOutputs")),
            "Review criteria" => string.Join(" | ", All(brief, "reviewCriteria")),
            _ => string.Join(" | ", All(brief, field.ToLowerInvariant())),
        })];
        return string.Join('\n', lines);
    }

    private static string Lines(string? text) =>
        string.Join(" | ", (text ?? string.Empty).Split('\n').Select(line => line.Trim()).Where(line => line.Length != 0));
}
