// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteDecisionClockTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAcceptanceCannotBeSentWhenTheRuntimePredatesTheReviewedResult(bool duringPresencePrompt)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope result = RemoteDecisionSeed.Result(estate);
        estate.Add("review", estate.OperatorId, """{"independence":"operator","outcome":"pass","summary":"Read the result and its evidence.","findings":[]}""", result.Reference);
        var runtime = new ControlledSigningClock(estate.Clock.AddSeconds(1));
        var phone = new ControlledSigningClock(runtime.GetUtcNow());
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true, SigningClock = runtime };
        void RollBack()
        {
            TimeSpan correction = result.AtTime.AddSeconds(-1) - runtime.GetUtcNow();
            runtime.AdjustWallClock(correction);
            phone.AdjustWallClock(correction);
        }

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, phone);
            await RemoteDecisionSeed.Open(model, result);
            RemoteDecisionSeed.Ready(model, "I accept the reviewed result.");
            if (duringPresencePrompt)
                connections.BeforePresenceSignature = RollBack;
            else
                RollBack();
            await model.SubmitDecisionCommand.ExecuteAsync();

            Assert.Equal(duringPresencePrompt ? 1 : 0, connections.PreparedCalls);
            Assert.Equal(duringPresencePrompt ? 1 : 0, connections.PresenceSignatures);
            Assert.Equal(0, connections.SignedWrites);
            Assert.Empty(estate.Load().Current("acceptance"));
            Assert.Contains("clock", model.DecisionMessage, StringComparison.OrdinalIgnoreCase);
            return true;
        });
    }

    [Theory]
    [InlineData(false, 1.5)]
    [InlineData(false, 300)]
    [InlineData(false, -300)]
    [InlineData(false, 660)]
    [InlineData(true, 1.5)]
    [InlineData(true, 300)]
    [InlineData(true, -300)]
    [InlineData(true, 660)]
    public async Task AReviewedDecisionOrAcceptanceUsesRuntimeTimeAcrossThePresencePrompt(bool acceptance, double skewSeconds)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        var runtime = new ControlledSigningClock(estate.Clock.AddSeconds(1));
        var phone = new ControlledSigningClock(runtime.GetUtcNow().AddSeconds(skewSeconds));
        using var connections = new FakeConnections(estate.Root)
        {
            EnableSignedWrites = true,
            SigningClock = runtime,
            BeforePresenceSignature = () =>
            {
                runtime.Advance(TimeSpan.FromSeconds(7));
                phone.Advance(TimeSpan.FromSeconds(7));
            },
        };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, phone);
            // Admit the phone before the result, including before the time to which preparation will roll back.
            estate.SetClock(runtime.GetUtcNow().AddSeconds(20));
            RecordEnvelope subject = acceptance ? RemoteDecisionSeed.Result(estate) : RemoteDecisionSeed.Ask(estate);
            if (acceptance)
                estate.Add("review", estate.OperatorId, """{"independence":"operator","outcome":"pass","summary":"Read the result and its evidence.","findings":[]}""", subject.Reference);
            TimeSpan untilReview = estate.Clock.AddSeconds(1) - runtime.GetUtcNow();
            runtime.Advance(untilReview);
            phone.Advance(untilReview);
            await model.RefreshCommand.ExecuteAsync();
            await RemoteDecisionSeed.Open(model, subject);
            runtime.Advance(TimeSpan.FromSeconds(2));
            phone.Advance(TimeSpan.FromSeconds(2));
            RemoteDecisionSeed.Ready(model, acceptance ? "I accept the reviewed result." : "Keep the limit.");
            DateTimeOffset beforePrompt = runtime.GetUtcNow();
            var calls = new ConcurrentQueue<string>();
            connections.BeforeApiCall = calls.Enqueue;
            int preparations = 1;
            if (acceptance && skewSeconds <= 600)
            {
                // Roll back preparation only. Remote has observed the later time, and the rolled-back record is still below its next reading.
                DateTimeOffset rolledBack = subject.AtTime.AddSeconds(-10);
                connections.Service.PreparedClock = new ControlledSigningClock(rolledBack);
                string? preparedAt = null;
                connections.ChangePrepared = prepared =>
                {
                    preparedAt = prepared.At;
                    return prepared;
                };

                await model.SubmitDecisionCommand.ExecuteAsync();

                Assert.Equal(RecordParser.FormatTimestamp(rolledBack), preparedAt);
                Assert.Empty(estate.Load().Current("acceptance"));
                Assert.Equal(1, connections.PreparedCalls);
                Assert.Equal(0, connections.PresenceSignatures);
                Assert.Equal(0, connections.SignedWrites);
                Assert.True(model.Decision is { State: "draft", Attempted: false });
                Assert.Contains("runtime's clock moved", model.DecisionMessage, StringComparison.Ordinal);

                connections.Service.PreparedClock = runtime;
                connections.ChangePrepared = null;
                await model.RefreshDecisionCommand.ExecuteAsync();
                RemoteDecisionSeed.Ready(model, "I accept the reviewed result.");
                preparations++;
            }
            await model.SubmitDecisionCommand.ExecuteAsync();

            string type = acceptance ? "acceptance" : "decision";
            if (skewSeconds > 600)
            {
                Assert.Contains("11", model.DecisionMessage, StringComparison.Ordinal);
                Assert.Contains("ahead", model.DecisionMessage, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(0, connections.PreparedCalls);
                Assert.Equal(0, connections.PresenceSignatures);
                Assert.Equal(0, connections.SignedWrites);
                Assert.Empty(estate.Load().Current(type));
                return true;
            }

            Assert.True(model.Decision is { State: "completed" }, model.DecisionMessage);
            Assert.Contains(nameof(IEstateApi.AttentionGetAsync), calls);
            Assert.Equal(preparations, connections.PreparedCalls);
            Assert.Equal(1, connections.PresenceSignatures);
            Assert.Equal(1, connections.SignedWrites);
            Assert.Equal(beforePrompt.AddSeconds(7), runtime.GetUtcNow());
            RecordEnvelope record = Assert.Single(estate.Load().Current(type));
            Assert.Equal(beforePrompt, record.AtTime);
            Assert.True(record.AtTime >= subject.AtTime);
            Assert.Equal(model.Decision!.Prepared!.Id, record.Id);
            Assert.Equal(model.Decision.Prepared.Hash, record.ComputedHash);
            RecordSignature signature = Assert.Single(record.Signatures);
            Assert.Equal(model.Selected!.Connection.PresenceDevice, signature.Device);
            Assert.True(RecordSigning.Verify(model.Selected.Connection.PresenceDevicePublicKey!, RecordSigning.Digest(record.ComputedHash), signature.Signature));
            if (acceptance)
                Assert.Equal(subject.Reference, record.Subject);
            else
            {
                Assert.Equal(record.At, record.Body.GetProperty("decidedAt").GetString());
                Assert.Equal(record.At, record.Body.GetProperty("answer").GetProperty("at").GetString());
                Assert.Equal(subject.ComputedHash, record.Body.GetProperty("answer").GetProperty("hash").GetString());
            }
            Assert.Equal(0, estate.Load().Findings.Errors);
            return true;
        });
    }
}
