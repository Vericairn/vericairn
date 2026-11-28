// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteActTimeTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(1500)]
    [InlineData(300000)]
    [InlineData(-300000)]
    [InlineData(660000)]
    public Task TheReviewedActUsesRuntimeTimeThroughEveryPresencePrompt(int skewMilliseconds) =>
        CheckTimesAsync(skewMilliseconds, operatorAct: true);

    [Theory]
    [InlineData(1500)]
    [InlineData(300000)]
    [InlineData(-300000)]
    [InlineData(660000)]
    public Task TakingRecommendationsUsesRuntimeTimeThroughEveryPresencePrompt(int skewMilliseconds) =>
        CheckTimesAsync(skewMilliseconds, operatorAct: false);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnActReportsARuntimeClockRollbackWhileSigningAndKeepsItsEarlierReceipt(bool operatorAct)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope first = AddAsk(estate, "First question?", "Take the first recommendation.");
        AddAsk(estate, "Second question?", "Take the second recommendation.");
        var runtime = new ControlledSigningClock(estate.Clock.AddSeconds(10));
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true, SigningClock = runtime };
        connections.BeforePresenceSignature = () =>
        {
            if (connections.SignedWrites == 1) runtime.AdjustWallClock(TimeSpan.FromSeconds(-1));
        };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, runtime);
            string message;
            if (operatorAct)
            {
                await model.ReadActCommand.ExecuteAsync();
                model.ActReviewed = true;
                await model.SignActCommand.ExecuteAsync();
                message = model.ActMessage;
                Assert.Single(model.ActReceipts);
            }
            else
            {
                await model.ReadAnswersCommand.ExecuteAsync();
                model.AnswersReviewed = true;
                await model.SignAnswersCommand.ExecuteAsync();
                message = model.AnswerMessage;
                Assert.Single(model.AnswerReceipts);
            }

            Assert.Equal(2, connections.PreparedCalls);
            Assert.Equal(2, connections.PresenceSignatures);
            Assert.Equal(1, connections.SignedWrites);
            Assert.Equal(first.Id, OperatorAnswers.Of(Assert.Single(estate.Load().Current("decision")))?.Ask);
            Assert.Contains("stopped after 1 of 2", message, StringComparison.Ordinal);
            Assert.Contains("runtime's clock moved behind the prepared record during signing", message, StringComparison.Ordinal);
            return true;
        });
    }

    [Fact]
    public async Task AnActReportsARuntimeClockRollbackBeforeItCanSignAnAcceptance()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        var runtime = new ControlledSigningClock(estate.Clock.AddSeconds(1));
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true, SigningClock = runtime };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, runtime);
            estate.SetClock(runtime.GetUtcNow().AddSeconds(20));
            RecordEnvelope result = RemoteDecisionSeed.Result(estate);
            estate.Add("review", estate.OperatorId, """{"independence":"operator","outcome":"pass","summary":"Read the result and its evidence.","findings":[]}""", result.Reference);
            runtime.Advance(estate.Clock.AddSeconds(1) - runtime.GetUtcNow());
            await model.ReadActCommand.ExecuteAsync();
            RemoteActChoice choice = Assert.Single(model.ActChoices, choice => choice.Item.Subject.Id == result.Id);
            choice.Choice = "sign";
            model.ActReviewed = true;
            connections.Service.PreparedClock = new ControlledSigningClock(result.AtTime.AddSeconds(-10));

            await model.SignActCommand.ExecuteAsync();

            Assert.Equal(1, connections.PreparedCalls);
            Assert.Equal(0, connections.PresenceSignatures);
            Assert.Equal(0, connections.SignedWrites);
            Assert.Empty(estate.Load().Current("acceptance"));
            Assert.Contains("runtime's clock moved behind its observed time while preparing the record", model.ActMessage, StringComparison.Ordinal);
            return true;
        });
    }

    private async Task CheckTimesAsync(int skewMilliseconds, bool operatorAct)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope[] asks =
        [
            AddAsk(estate, "First question?", "Take the first recommendation."),
            AddAsk(estate, "Second question?", "Take the second recommendation."),
        ];
        var runtime = new ControlledSigningClock(estate.Clock.AddSeconds(1));
        var phone = new ControlledSigningClock(runtime.GetUtcNow().AddMilliseconds(skewMilliseconds));
        DateTimeOffset? firstPromptAt = null;
        using var connections = new FakeConnections(estate.Root)
        {
            EnableSignedWrites = true,
            SigningClock = runtime,
            BeforePresenceSignature = () =>
            {
                firstPromptAt ??= runtime.GetUtcNow();
                runtime.Advance(TimeSpan.FromSeconds(8));
                phone.Advance(TimeSpan.FromSeconds(8));
            },
        };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, phone);
            runtime.Advance(TimeSpan.FromSeconds(2));
            phone.Advance(TimeSpan.FromSeconds(2));

            string message;
            if (operatorAct)
            {
                await model.ReadActCommand.ExecuteAsync();
                Assert.Equal(asks.Select(ask => ask.Id), model.ActChoices.Select(choice => choice.Item.Subject.Id));
                model.ActReviewed = true;
                Assert.True(model.SignActCommand.CanExecute(null), model.ActMessage);
                await model.SignActCommand.ExecuteAsync();
                message = model.ActMessage;
            }
            else
            {
                await model.ReadAnswersCommand.ExecuteAsync();
                Assert.Equal(asks.Select(ask => ask.Id), model.AnswerChoices.Select(choice => choice.Item.Ask.Id));
                model.AnswersReviewed = true;
                Assert.True(model.SignAnswersCommand.CanExecute(null), model.AnswerMessage);
                await model.SignAnswersCommand.ExecuteAsync();
                message = model.AnswerMessage;
            }

            EstateModel after = estate.Load();
            if (skewMilliseconds == 660000)
            {
                Assert.Equal(0, connections.PresenceSignatures);
                Assert.Equal(0, connections.SignedWrites);
                Assert.Empty(after.Current("decision"));
                Assert.Contains("11 minutes", message, StringComparison.Ordinal);
                Assert.Contains("ahead", message, StringComparison.Ordinal);
                return true;
            }

            Assert.True(connections.SignedWrites == asks.Length, message);
            Assert.Equal(asks.Length, connections.PresenceSignatures);
            Assert.Equal(0, after.Findings.Errors);
            RecordEnvelope[] decisions = [.. after.Current("decision")];
            Assert.Equal(asks.Length, decisions.Length);
            string act = Assert.Single(decisions.Select(decision => OperatorAnswers.Of(decision)!.Id).Distinct());
            DateTimeOffset actTime = Assert.IsType<DateTimeOffset>(firstPromptAt);
            Assert.Equal(actTime, Ulid.Parse(act).Timestamp);
            foreach (RecordEnvelope ask in asks)
            {
                RecordEnvelope decision = Assert.Single(decisions, decision => OperatorAnswers.Of(decision)?.Ask == ask.Id);
                Assert.Equal(ask.ComputedHash, OperatorAnswers.Of(decision)!.Hash);
                Assert.Equal(model.Selected!.Connection.PresenceDevice, Assert.Single(decision.Signatures).Device);
                Assert.Equal(RecordParser.FormatTimestamp(actTime), decision.Body.GetProperty("decidedAt").GetString());
                Assert.InRange(actTime, ask.AtTime, decision.AtTime);
            }
            Assert.Equal(actTime, decisions.Min(decision => decision.AtTime));
            Assert.Equal(actTime + TimeSpan.FromSeconds(8), decisions.Max(decision => decision.AtTime));
            return true;
        });
    }

    private static RecordEnvelope AddAsk(TestEstate estate, string question, string recommendation) =>
        estate.Add("ask", estate.BuilderId, JsonSerializer.Serialize(new
        {
            to = estate.OperatorId,
            question,
            recommendation,
            consequence = "The work waits.",
            state = "open",
        }));
}
