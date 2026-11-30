// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteReviewInputTests(HeadlessFixture fixture)
{
    private static readonly string[] Options = ["Change the limit.", "Keep the limit."];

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
            Assert.Contains("Changing the stake changed the proposed record", model.DecisionEligibility, StringComparison.Ordinal);
            Assert.Contains("confirm", model.DecisionEligibility, StringComparison.Ordinal);
            Assert.False(model.SubmitDecisionCommand.CanExecute(null));
            Assert.Equal(0, connections.PreparedCalls);
            model.MaterialReviewed = true;
            Assert.True(model.SubmitDecisionCommand.CanExecute(null));
            Assert.DoesNotContain("Changing the stake", model.DecisionEligibility, StringComparison.Ordinal);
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
