// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

public sealed partial class ReviewTabTests
{
    private const string SecondReview = "Read the revised copy.";

    public static TheoryData<string, int, int> ReceiptForms => new()
    {
        { "review", 1200, 800 }, { "review", 720, 480 },
        { "acceptance", 1200, 800 }, { "acceptance", 720, 480 },
        { "assignment", 1200, 800 }, { "assignment", 720, 480 },
    };

    [Theory]
    [MemberData(nameof(ReceiptForms))]
    public Task AReceiptDisablesBothSendRoutesInTheSameTabUntilTheWordsAreEdited(string form, int width, int height) =>
        WithReceiptFormAsync(form, width, height, async (estate, shell, window, page) =>
        {
            string receipt = await SendFirstAsync(estate, shell, window, page, form);
            await AssertUnchangedSendAsync(estate, shell, window, page, form, receipt);
            await fixture.Ui(() =>
            {
                TypeReceiptField(window, form, string.Empty);
                TypeReceiptField(window, form, FirstWords(form));
                Assert.True(ReceiptButton(window, page, form).IsEnabled);
            });
            await SendReceiptFormAsync(shell, window, page, form, pointer: true);
            Assert.Equal(2, StoredReceiptCount(estate, form));
        });

    [Theory]
    [MemberData(nameof(ReceiptForms))]
    public Task ReopeningAFormWithAReceiptShowsAnEmptyFormAndDisablesBothSendRoutes(string form, int width, int height) =>
        WithReceiptFormAsync(form, width, height, async (estate, shell, window, page) =>
        {
            string receipt = await SendFirstAsync(estate, shell, window, page, form);
            Document reopened = await OpenReceiptFormAsync(estate, shell, form);
            await AssertUnchangedSendAsync(estate, shell, window, reopened, form, receipt);
            AssertEmptyReceiptForm(reopened);
        });

    [Theory]
    [MemberData(nameof(ReceiptForms))]
    public Task ReopeningKeepsOnlyUnsentFieldsAndAllowsTheNewWordsToBeSent(string form, int width, int height) =>
        WithReceiptFormAsync(form, width, height, async (estate, shell, window, page) =>
        {
            string receipt = await SendFirstAsync(estate, shell, window, page, form);
            await fixture.Ui(() => EditReceiptForm(estate, window, page, form));
            await AssertEditedFormAsync(estate, shell, window, form, receipt);
        });

    [Theory]
    [MemberData(nameof(ReceiptForms))]
    public Task ReconnectingAndUsingAnotherPathToTheFolderKeepsTheReceiptAndUnsentFields(string form, int width, int height) =>
        WithReceiptFormAsync(form, width, height, async (estate, shell, window, page) =>
        {
            string receipt = await SendFirstAsync(estate, shell, window, page, form);
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
            Document reopened = await OpenReceiptFormAsync(estate, shell, form);
            await AssertUnchangedSendAsync(estate, shell, window, reopened, form, receipt);
            await fixture.Ui(() => EditReceiptForm(estate, window, reopened, form));

            string alias = Path.Combine(Path.GetDirectoryName(estate.Root)!, ".", Path.GetFileName(estate.Root));
            Assert.NotEqual(estate.Root, alias);
            await fixture.UiAsync(() => shell.OpenEstateAsync(alias, Token));
            await AssertEditedFormAsync(estate, shell, window, form, receipt);
        });

    [Theory]
    [MemberData(nameof(ReceiptForms))]
    public Task TwoTabsOfTheSameSubjectInDifferentCheckoutsKeepTheirOwnWordsAndReceipts(string form, int width, int height) =>
        WithReceiptFormAsync(form, width, height, async (estate, shell, window, page) =>
        {
            string secondRoot = Seed.Temp("receipt-other-checkout");
            CopyEstate(estate.Root, secondRoot);
            Estate secondEstate = estate with { Root = secondRoot };
            string receipt = await SendFirstAsync(estate, shell, window, page, form);

            await fixture.UiAsync(() => shell.OpenEstateAsync(secondRoot, Token));
            Document other = await OpenReceiptFormAsync(secondEstate, shell, form);
            Assert.Contains(page, shell.Documents);
            Assert.NotEqual(receipt, ReceiptStatus(other));
            AssertEmptyReceiptForm(other);
            await fixture.Ui(() => TypeReceiptField(window, form, "Draft in the other checkout."));
            Assert.Equal(0, StoredReceiptCount(secondEstate, form));

            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
            Document reopened = await OpenReceiptFormAsync(estate, shell, form);
            await AssertUnchangedSendAsync(estate, shell, window, reopened, form, receipt);
            AssertEmptyReceiptForm(reopened);
            Assert.Contains(other, shell.Documents);
            Assert.Equal("Draft in the other checkout.", ReceiptWords(other, form));
        });

    [Theory]
    [MemberData(nameof(ReceiptForms))]
    public Task AReviewArrivingDuringSendCannotMakeTheSentWordsAnUnsentDraft(string form, int width, int height) =>
        WithReceiptFormAsync(form, width, height, async (estate, shell, window, page) =>
        {
            using var service = EstateService.Open(estate.Root);
            RecordResponse subject = form == "assignment"
                ? Assert.Single(service.Records("work-order"))
                : Assert.IsType<RecordResponse>(service.Record(estate.Result));
            var connection = Assert.IsType<ReviewTestConnection>(page.OpenedConnection);
            bool arrived = false;
            connection.Intercept = (method, _, call) => method == (form == "assignment"
                ? nameof(IEstateApi.AssignAsync) : nameof(IEstateApi.NewRecordAsync))
                ? AddReviewAfterWriteAsync((Task<WriteOutcome>)call()!)
                : call();

            string receipt = await SendFirstAsync(estate, shell, window, page, form);
            Assert.True(arrived);
            if (page is ReviewWorkspace)
                Assert.Contains("Review it and reopen the subject before sending again.", receipt, StringComparison.Ordinal);

            connection.Intercept = null;
            Document reopened = await OpenReceiptFormAsync(estate, shell, form);
            await SendReceiptFormAsync(shell, window, reopened, form, pointer: true);
            await SendReceiptFormAsync(shell, window, reopened, form, pointer: false);
            Assert.Equal(1, StoredReceiptCount(estate, form));
            Assert.StartsWith(receipt.Split('\n')[0], ReceiptStatus(reopened), StringComparison.Ordinal);
            AssertEmptyReceiptForm(reopened);

            async Task<WriteOutcome> AddReviewAfterWriteAsync(Task<WriteOutcome> write)
            {
                WriteOutcome sent = await write;
                WriteOutcome review = service.NewRecord(new("review", estate.Reviewer,
                    Seed.Json("""{"independence":"independent-agent","outcome":"pass","summary":"Read another copy.","findings":[]}"""),
                    $"{subject.Type}:{subject.Id}:{subject.Hash}"));
                Assert.True(review.Ok, review.Problem?.Message);
                arrived = true;
                return sent;
            }
        });

    [Theory]
    [InlineData("review", "acceptance", 1200, 800)]
    [InlineData("review", "acceptance", 720, 480)]
    [InlineData("acceptance", "review", 1200, 800)]
    [InlineData("acceptance", "review", 720, 480)]
    public Task AReceiptLeavesTheUnsentFormOnTheSamePageUsable(string sentForm, string unsentForm, int width, int height) =>
        WithReceiptFormAsync(sentForm, width, height, async (estate, shell, window, page) =>
        {
            await fixture.Ui(() => TypeReceiptField(window, unsentForm, FirstWords(unsentForm)));
            string receipt = await SendFirstAsync(estate, shell, window, page, sentForm);

            Document reopened = await OpenReceiptFormAsync(estate, shell, sentForm);
            await SendReceiptFormAsync(shell, window, reopened, sentForm, pointer: false);
            Assert.Equal(1, StoredReceiptCount(estate, sentForm));
            Assert.Empty(ReceiptWords(reopened, sentForm));
            Assert.Equal(FirstWords(unsentForm), ReceiptWords(reopened, unsentForm));
            Assert.Equal(receipt, ReceiptStatus(reopened));
            await fixture.Ui(() =>
            {
                Assert.False(ReceiptButton(window, reopened, sentForm).IsEnabled);
                Assert.True(ReceiptButton(window, reopened, unsentForm).IsEnabled);
            });

            await SendReceiptFormAsync(shell, window, reopened, unsentForm, pointer: true);
            Assert.Equal(1, StoredReceiptCount(estate, unsentForm));
        });

    [Theory]
    [InlineData("review", "acceptance", 1200, 800)]
    [InlineData("review", "acceptance", 720, 480)]
    [InlineData("acceptance", "review", 1200, 800)]
    [InlineData("acceptance", "review", 720, 480)]
    public Task TwoFormsSentFromOnePageReopenEmptyWithTheMostRecentReceipt(string firstForm, string secondForm, int width, int height) =>
        WithReceiptFormAsync(firstForm, width, height, async (estate, shell, window, page) =>
        {
            string earlierReceipt = await SendFirstAsync(estate, shell, window, page, firstForm);
            await fixture.Ui(() => TypeReceiptField(window, secondForm, FirstWords(secondForm)));
            await SendReceiptFormAsync(shell, window, page, secondForm, pointer: false);
            string latestReceipt = ReceiptStatus(page);
            Assert.StartsWith($"Written: {secondForm}", latestReceipt, StringComparison.Ordinal);
            Assert.NotEqual(earlierReceipt, latestReceipt);
            Assert.Equal(1, StoredReceiptCount(estate, secondForm));

            Document reopened = await OpenReceiptFormAsync(estate, shell, secondForm);
            await SendReceiptFormAsync(shell, window, reopened, firstForm, pointer: true);
            await SendReceiptFormAsync(shell, window, reopened, secondForm, pointer: false);
            Assert.Equal(1, StoredReceiptCount(estate, firstForm));
            Assert.Equal(1, StoredReceiptCount(estate, secondForm));
            AssertEmptyReceiptForm(reopened);
            Assert.Equal(latestReceipt, ReceiptStatus(reopened));
        });

    private async Task WithReceiptFormAsync(string form, int width, int height,
        Func<Estate, ShellViewModel, MainWindow, Document, Task> check)
    {
        Estate estate = SeedEstate(addDevices: true);
        if (form == "acceptance")
        {
            using var service = EstateService.Open(estate.Root);
            RecordResponse subject = Assert.IsType<RecordResponse>(service.Record(estate.Result));
            foreach (string summary in new[] { "Read the first copy.", SecondReview })
            {
                WriteOutcome review = service.NewRecord(new("review", estate.Reviewer,
                    Seed.Json($$"""{"independence":"independent-agent","outcome":"pass","summary":"{{summary}}","findings":[]}"""),
                    $"result:{subject.Id}:{subject.Hash}"));
                Assert.True(review.Ok, review.Problem?.Message);
            }
        }

        using var shell = NewShell(root => new ReviewTestConnection(root), estate.Operator);
        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
        MainWindow window = await ShowTargetWindowAsync(shell, width, height, dark: width < 1000);
        try
        {
            Document page = await OpenReceiptFormAsync(estate, shell, form);
            await check(estate, shell, window, page);
        }
        finally { await fixture.Ui(window.Close); }
    }

    private Task<Document> OpenReceiptFormAsync(Estate estate, ShellViewModel shell, string form) =>
        fixture.UiAsync<Document>(async () => form == "assignment"
            ? Assert.IsType<AssignmentComposer>(await shell.OpenComposerAsync("W-1", Token))
            : Assert.IsType<ReviewWorkspace>(await shell.OpenReviewAsync(estate.Result, Token)));

    private async Task<string> SendFirstAsync(Estate estate, ShellViewModel shell, MainWindow window, Document page, string form)
    {
        await fixture.Ui(() =>
        {
            if (page is AssignmentComposer composer)
            {
                Assert.NotEqual(estate.Contributor, composer.Contributor?.Id);
                FillComposer(composer, estate.Contributor);
            }
            else if (page is ReviewWorkspace review && form == "review")
            {
                review.ReviewOutcome = "fail";
                review.ReviewFindings = ReviewFindings;
            }
            else if (page is ReviewWorkspace acceptance)
            {
                acceptance.Reviews.Single(review => !review.Display.EndsWith(SecondReview, StringComparison.Ordinal)).Selected = true;
            }

            TypeReceiptField(window, form, FirstWords(form));
        });
        await SendReceiptFormAsync(shell, window, page, form, pointer: true);
        string receipt = ReceiptStatus(page);
        Assert.StartsWith($"Written: {form}", receipt, StringComparison.Ordinal);
        Assert.Equal(1, StoredReceiptCount(estate, form));
        using var service = EstateService.Open(estate.Root);
        string? id = page is AssignmentComposer assignment ? assignment.WrittenId : ((ReviewWorkspace)page).WrittenId;
        RecordResponse stored = Assert.IsType<RecordResponse>(service.Record(Assert.IsType<string>(id)));
        Assert.NotEmpty(stored.Envelope.GetProperty("signatures").EnumerateArray());
        return receipt;
    }

    private async Task AssertUnchangedSendAsync(Estate estate, ShellViewModel shell, MainWindow window, Document page,
        string form, string receipt)
    {
        bool buttonEnabled = await fixture.Ui(() => ReceiptButton(window, page, form).IsEnabled);
        await SendReceiptFormAsync(shell, window, page, form, pointer: true);
        await SendReceiptFormAsync(shell, window, page, form, pointer: false);
        Assert.Equal(1, StoredReceiptCount(estate, form));
        Assert.Equal(receipt, ReceiptStatus(page));
        Assert.False(buttonEnabled);
    }

    private async Task AssertEditedFormAsync(Estate estate, ShellViewModel shell, MainWindow window, string form, string receipt)
    {
        Document reopened = await OpenReceiptFormAsync(estate, shell, form);
        Assert.Equal(receipt, ReceiptStatus(reopened));
        Assert.Equal("New words for this subject.", ReceiptWords(reopened, form));
        if (reopened is AssignmentComposer assignment)
        {
            Assert.Empty(assignment.ProhibitedEffects);
            Assert.Empty(assignment.Limits);
            Assert.Empty(assignment.Note);
            Assert.Equal("the revised manuscript", assignment.PermittedChanges);
            Assert.Equal(estate.Reviewer, assignment.Contributor?.Id);
        }
        else if (reopened is ReviewWorkspace review)
        {
            Assert.Empty(review.ReviewFindings);
            Assert.Equal("pass", review.ReviewOutcome);
            if (form == "acceptance")
                Assert.EndsWith(SecondReview, Assert.Single(review.Reviews, row => row.Selected).Display, StringComparison.Ordinal);
        }

        await fixture.Ui(() => Assert.True(ReceiptButton(window, reopened, form).IsEnabled));
        await SendReceiptFormAsync(shell, window, reopened, form, pointer: false);
        Assert.Equal(2, StoredReceiptCount(estate, form));
        Assert.StartsWith($"Written: {form}", ReceiptStatus(reopened), StringComparison.Ordinal);
        Assert.NotEqual(receipt, ReceiptStatus(reopened));
    }

    private static void EditReceiptForm(Estate estate, MainWindow window, Document page, string form)
    {
        if (page is AssignmentComposer assignment)
        {
            assignment.Contributor = assignment.Contributors.Single(contributor => contributor.Id == estate.Reviewer);
            assignment.PermittedChanges = "the revised manuscript";
            assignment.Workspace = "the revised reading copy";
            assignment.ExpectedOutputs = "the revised chapters";
            assignment.ReviewCriteria = "the revisions are complete";
            assignment.Recovery = "Record what still needs revision.";
        }
        else if (page is ReviewWorkspace acceptance && form == "acceptance")
        {
            foreach (ReviewRow review in acceptance.Reviews)
                review.Selected = review.Display.EndsWith(SecondReview, StringComparison.Ordinal);
        }

        TypeReceiptField(window, form, "New words for this subject.");
    }

    private static void AssertEmptyReceiptForm(Document page)
    {
        if (page is AssignmentComposer assignment)
        {
            Assert.Equal((string.Empty, string.Empty, string.Empty, string.Empty, string.Empty),
                (assignment.Outcome, assignment.PermittedChanges, assignment.ProhibitedEffects, assignment.Workspace, assignment.Limits));
            Assert.Equal((string.Empty, string.Empty, string.Empty, string.Empty),
                (assignment.ExpectedOutputs, assignment.ReviewCriteria, assignment.Recovery, assignment.Note));
            Assert.Equal(assignment.Contributors[0], assignment.Contributor);
        }
        else if (page is ReviewWorkspace review)
        {
            Assert.Equal(("pass", string.Empty, string.Empty, string.Empty),
                (review.ReviewOutcome, review.ReviewSummary, review.ReviewFindings, review.AcceptanceStatement));
            Assert.All(review.Reviews, earlier => Assert.False(earlier.Selected));
        }
    }

    private Task SendReceiptFormAsync(ShellViewModel shell, MainWindow window, Document page, string form, bool pointer) =>
        fixture.UiAsync(async () =>
        {
            if (pointer)
            {
                Button button = ReceiptButton(window, page, form);
                button.BringIntoView();
                window.UpdateLayout();
                Point point = Assert.IsType<Point>(button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window));
                Assert.True(new Rect(window.ClientSize).Contains(point));
                window.MouseMove(point, RawInputModifiers.None);
                window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            }
            else
            {
                Keys.Focus(window, ReceiptField(form));
                RawInputModifiers modifiers = RawInputModifiers.Control;
                if (form == "acceptance") modifiers |= RawInputModifiers.Shift;
                window.KeyPress(Key.Enter, modifiers, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, modifiers, PhysicalKey.Enter, null);
            }

            await shell.PendingOperation.WaitAsync(TestTiming.HangTimeout, Token);
        });

    private static int StoredReceiptCount(Estate estate, string form)
    {
        using var service = EstateService.Open(estate.Root);
        return service.Records(form).Count(record => record.Envelope.GetProperty("by").GetString() == estate.Operator)
            - (form == "assignment" ? 1 : 0);
    }

    private static Button ReceiptButton(MainWindow window, Document page, string form)
    {
        window.UpdateLayout();
        return Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<Button>(), button =>
            button.IsEffectivelyVisible && ReferenceEquals(button.DataContext, page) && Equals(button.Content, $"Send the {form}"));
    }

    private static void TypeReceiptField(MainWindow window, string form, string words)
    {
        string field = ReceiptField(form);
        Keys.Focus(window, field);
        TextBox box = Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<TextBox>(), box => box.IsFocused
            && AutomationProperties.GetName(box) == field);
        if (words.Length == 0) box.Text = string.Empty;
        else
        {
            box.SelectAll();
            Keys.Type(window, words, field);
        }
    }

    private static string FirstWords(string form) => form switch
    {
        "review" => ReviewDraft,
        "acceptance" => AcceptanceDraft,
        _ => "Prepare a complete reading copy.",
    };

    private static string ReceiptField(string form) => form switch
    {
        "review" => "Review summary",
        "acceptance" => "Acceptance statement",
        _ => "Outcome",
    };

    private static string ReceiptWords(Document page, string form) => page switch
    {
        AssignmentComposer assignment => assignment.Outcome,
        ReviewWorkspace review when form == "review" => review.ReviewSummary,
        ReviewWorkspace review => review.AcceptanceStatement,
        _ => throw new InvalidOperationException("Expected a form that can be sent."),
    };

    private static string ReceiptStatus(Document page) => page switch
    {
        AssignmentComposer assignment => assignment.Status,
        ReviewWorkspace review => review.Status,
        _ => throw new InvalidOperationException("Expected a form that can be sent."),
    };
}
