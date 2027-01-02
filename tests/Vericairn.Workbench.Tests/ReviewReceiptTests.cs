// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

public sealed partial class ReviewTabTests
{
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
    public Task ReopeningAChangedFormBringsItBackWholeAndSendsIt(string form, int width, int height) =>
        WithReceiptFormAsync(form, width, height, async (estate, shell, window, page) =>
        {
            string receipt = await SendFirstAsync(estate, shell, window, page, form);
            await fixture.Ui(() => EditReceiptForm(estate, window, page, form));
            // The person sent "fail" with two findings and changed only the words after it.
            if (page is ReviewWorkspace review && form == "review") Assert.Equal(("fail", TwoFindings), (review.ReviewOutcome, review.ReviewFindings));
            await AssertEditedFormAsync(estate, shell, window, form, receipt);
        });

    [Theory]
    [MemberData(nameof(ReceiptForms))]
    public Task ReconnectingAndUsingAnotherPathToTheFolderKeepsTheReceiptAndTheChangedForm(string form, int width, int height) =>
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

    private async Task AssertEditedFormAsync(Estate estate, ShellViewModel shell, MainWindow window, string form, string receipt)
    {
        string open = await fixture.Ui(() => Shown(window, form));
        Assert.Contains("New words for this subject.", open, StringComparison.Ordinal);
        Document reopened = await OpenReceiptFormAsync(estate, shell, form);
        Assert.Equal(receipt, ReceiptStatus(reopened));
        Assert.Equal(open, await fixture.Ui(() => Shown(window, form)));
        await fixture.Ui(() => Assert.True(ReceiptButton(window, reopened, form).IsEnabled));
        await SendReceiptFormAsync(shell, window, reopened, form, pointer: false);
        Assert.Equal(2, StoredReceiptCount(estate, form));
        Assert.Equal(open, StoredForm(estate, reopened, form));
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
}
