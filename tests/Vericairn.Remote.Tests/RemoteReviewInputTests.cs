// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteReviewInputTests(HeadlessFixture fixture)
{
    private static readonly string[] Options = ["Change the limit.", "Keep the limit."];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BatchReviewShowsTheProposedTitleAndExplainsWhyAStakeChangeClearsConfirmation(bool readyItems)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        string question = readyItems ? new string('Q', 198) + "🐈 with the rest of the question?" : "Which limit should apply?";
        string title = readyItems ? new string('Q', 198) + "…" : question;
        estate.Add("ask", estate.BuilderId, JsonSerializer.Serialize(new
        {
            to = estate.OperatorId, question, recommendation = "Keep the limit.",
            consequence = "The work waits for this answer.", options = Options, state = "open",
        }), estate.Load().Current("work-order").Single().Reference);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            var read = readyItems ? model.ReadActCommand : model.ReadAnswersCommand;
            var sign = readyItems ? model.SignActCommand : model.SignAnswersCommand;
            await read.ExecuteAsync();
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                model.SelectedArea = 0;
                RemotePhoneLayoutTests.Settle(window);
                string reviewHeading = readyItems ? "Ready items: one reviewed act" : "Answer asks with their recommendations";
                var expander = Assert.Single(view.GetVisualDescendants().OfType<Expander>(), disclosure =>
                    Equals(disclosure.Header, reviewHeading));
                expander.IsExpanded = true;
                RemotePhoneLayoutTests.Settle(window);
                var confirmation = Assert.Single(view.GetVisualDescendants().OfType<CheckBox>(), box =>
                    Equals(box.Content, readyItems ? "I reviewed each item and what its signature records" : "I reviewed each ask and recommendation shown"));
                var review = Assert.IsType<StackPanel>(confirmation.Parent);
                if (readyItems)
                {
                    model.ActReviewed = true;
                    Assert.True(sign.CanExecute(null));
                    model.ActStake = "high";
                    Assert.False(model.ActReviewed);
                }
                else
                {
                    model.AnswersReviewed = true;
                    Assert.True(sign.CanExecute(null));
                    model.AnswerStake = "high";
                    Assert.False(model.AnswersReviewed);
                }
                Assert.False(sign.CanExecute(null));
                Assert.Contains("Proposed title: " + title, readyItems ? model.ActReview : model.AnswerReview, StringComparison.Ordinal);
                RemotePhoneLayoutTests.Settle(window);
                Assert.True(confirmation.IsEffectivelyVisible);
                Assert.False(confirmation.IsChecked);
                var reset = Assert.IsType<TextBlock>(review.Children[review.Children.IndexOf(confirmation) + 1]);
                Assert.True(reset.IsEffectivelyVisible);
                Assert.Contains("Changing the stake changed the proposed record", reset.Text, StringComparison.Ordinal);
                Assert.Equal(0, connections.PreparedCalls);

                if (readyItems) model.ActReviewed = true;
                else model.AnswersReviewed = true;
                Assert.True(sign.CanExecute(null));
                Assert.Empty(readyItems ? model.ActReviewReset : model.AnswerReviewReset);
                RemotePhoneLayoutTests.Settle(window);
                Assert.False(reset.IsEffectivelyVisible);
                await sign.ExecuteAsync();

                RecordEnvelope decision = Assert.Single(estate.Load().Current("decision"));
                Assert.Equal(title, decision.Body.GetProperty("title").GetString());
                Assert.Equal("high", decision.Body.GetProperty("stake").GetString());
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task ChangingTheStakeExplainsWhyTheReviewMustBeConfirmedAgain()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            RemoteDecisionSeed.Ready(model, "Keep the limit.");
            Assert.True(model.SubmitDecisionCommand.CanExecute(null));

            model.DecisionStake = "high";

            Assert.False(model.MaterialReviewed);
            Assert.Contains("Changing the stake changed the proposed record", model.DecisionReviewReset, StringComparison.Ordinal);
            Assert.Contains("confirm", model.DecisionReviewReset, StringComparison.Ordinal);
            Assert.False(model.SubmitDecisionCommand.CanExecute(null));
            Assert.Equal(0, connections.PreparedCalls);
            model.MaterialReviewed = true;
            Assert.True(model.SubmitDecisionCommand.CanExecute(null));
            Assert.Empty(model.DecisionReviewReset);
            return true;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheProposedAndSignedDecisionUseTheQuestionWithinTheTitleLimit(bool longQuestion)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        string question = longQuestion ? new string('Q', 198) + "🐈 with the rest of the question?" : "Which limit should apply?";
        RecordEnvelope ask = estate.Add("ask", estate.BuilderId, JsonSerializer.Serialize(new
        {
            to = estate.OperatorId, question, recommendation = "Keep the limit.",
            consequence = "The work waits for this answer.", options = Options, state = "open",
        }), estate.Load().Current("work-order").Single().Reference);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            RemoteDecisionSeed.Ready(model, "Keep the limit.");
            using JsonDocument preview = JsonDocument.Parse(model.DecisionPreview);
            string title = longQuestion ? new string('Q', 198) + "…" : question;
            Assert.Equal(title, preview.RootElement.GetProperty("title").GetString());

            await model.SubmitDecisionCommand.ExecuteAsync();

            RecordEnvelope answer = Assert.Single(estate.Load().Current("decision"));
            Assert.Equal(title, answer.Body.GetProperty("title").GetString());
            Assert.Equal(ask.Id, answer.Body.GetProperty("answer").GetProperty("ask").GetString());
            Assert.Equal(ask.ComputedHash, answer.Body.GetProperty("answer").GetProperty("hash").GetString());
            return true;
        });
    }
}
