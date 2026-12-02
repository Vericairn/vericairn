// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Presentation;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed partial class RemoteReviewFeedbackTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadingABatchShowsFeedbackBeforeItsChoices(bool readyItems)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        _ = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            connections.PresenceKeys.Decline = true;
            var read = readyItems ? model.ReadActCommand : model.ReadAnswersCommand;
            var sign = readyItems ? model.SignActCommand : model.SignAnswersCommand;
            await read.ExecuteAsync();
            if (readyItems) model.ActReviewed = true;
            else model.AnswersReviewed = true;
            await sign.ExecuteAsync();
            Assert.StartsWith("The act signed nothing", readyItems ? model.ActMessage : model.AnswerMessage, StringComparison.Ordinal);

            string header = readyItems ? "Ready items: one reviewed act" : "Answer asks with their recommendations";
            await ExerciseFeedbackAsync(model, "AttentionScroll", read,
                readyItems ? "Leave any item waiting" : "Review each ask and its recommendation",
                scroll => Assert.Single(scroll.GetVisualDescendants().OfType<Expander>(),
                    expander => Equals(expander.Header, header)).IsExpanded = true);
            Assert.Empty(readyItems ? model.ActMessage : model.AnswerMessage);
            Assert.Equal(0, connections.SignedWrites);
            return true;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PolicyReadsEachShowFeedbackBesideTheirOwnAction(bool contextPackage)
    {
        using var policy = new PolicyFixture();
        var seed = new RemotePolicySeed(policy);
        using var connections = new FakeConnections(policy.Estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedAttention = Assert.Single(model.Attention, row => row.Notice?.Policy?.Finding.Policy.Id == seed.Due.Id);
            await model.OpenAttentionCommand.ExecuteAsync();
            await ExerciseFeedbackAsync(model, "PolicyScroll", contextPackage ? model.PolicyHandoffCommand : model.RefreshPolicyCommand,
                contextPackage ? "Desktop handoff prepared" : "Policy and authority observed");
            Assert.Equal(0, connections.SignedWrites);
            return true;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshHandoffsShowsFeedbackBelowTheActionOnBothScreens(bool onForm)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        _ = RemoteInspectionSeed.Assign(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            if (onForm)
            {
                model.SelectedAssignment = Assert.Single(model.Assignments);
                await model.OpenAssignmentCommand.ExecuteAsync();
                await model.ComposeWorkHandoffCommand.ExecuteAsync();
            }
            else model.SelectedArea = 4;
            await ExerciseFeedbackAsync(model, onForm ? "HandoffFormScroll" : "HandoffsScroll",
                model.RefreshHandoffsCommand, "No desktop tasks were found.");
            Assert.Empty(model.Handoffs);
            Assert.Equal(0, connections.SignedWrites);
            return true;
        });
    }

    private static async Task ExerciseFeedbackAsync(RemoteViewModel model, string scrollName, AsyncCommand command,
        string prefix, Action<ScrollViewer>? configure = null)
    {
        (Window window, RemoteView view) = RemoteFixtures.Show(model);
        var announcements = new List<string>();
        Action<string>? previous = RemoteApp.AnnounceSigningStatus;
        RemoteApp.AnnounceSigningStatus = announcements.Add;
        try
        {
            Enlarge(window);
            var scroll = view.GetControl<ScrollViewer>(scrollName);
            configure?.Invoke(scroll);
            Settle(window);
            Button action = RevealAction(window, scroll, command);
            await command.ExecuteAsync();
            Settle(window);
            TextBlock outcome = Assert.Single(scroll.GetVisualDescendants().OfType<TextBlock>(), block =>
                block.IsEffectivelyVisible && block.Text?.StartsWith(prefix, StringComparison.Ordinal) == true);
            AssertLocalFeedback(action, outcome, scroll);
            Assert.Equal(outcome.Text, Assert.Single(announcements));
        }
        finally
        {
            RemoteApp.AnnounceSigningStatus = previous;
            RemoteApp.ApplyTextScale(Application.Current!.Resources, 1);
            window.Close();
        }
    }
}
