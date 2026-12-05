// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Remote;

namespace Vericairn.Remote.Tests;

/// <summary>
/// A decision on the phone is signed only by its presence key, which asks for its owner's presence; the request key, which signs
/// requests unattended, never signs one. A phone without a presence key signs nothing and is told how to add one.
/// </summary>
public sealed class RemotePresenceKeyTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task OnlyThePresenceKeySignsAnAcceptanceAndTheRequestKeyNever()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope result = RemoteDecisionSeed.Result(estate);
        estate.Add("review", estate.OperatorId, """{"independence":"operator","outcome":"pass","summary":"Read the exact result.","findings":[]}""", result.Reference);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            Assert.True(model.HasPresenceKey);
            int before = connections.PresenceKeys.Signatures;
            await RemoteDecisionSeed.Open(model, result);
            Assert.Contains("Presence key " + model.Selected!.Connection.PresenceDevice, model.DecisionTarget, StringComparison.Ordinal);
            Assert.False(model.NeedsPresenceKey);
            RemoteDecisionSeed.Ready(model, "I accept this exact result.");
            await model.SubmitDecisionCommand.ExecuteAsync();

            RecordEnvelope accepted = Assert.Single(estate.Load().Current("acceptance"));
            RecordSignature signature = Assert.Single(accepted.Signatures);
            Assert.Equal(model.Selected.Connection.PresenceDevice, signature.Device);
            Assert.NotEqual(model.Selected.Connection.Device, signature.Device);
            Assert.True(RecordSigning.Verify(model.Selected.Connection.PresenceDevicePublicKey!, RecordSigning.Digest(accepted.ComputedHash), signature.Signature));
            Assert.False(RecordSigning.Verify(model.Selected.Connection.DevicePublicKey, RecordSigning.Digest(accepted.ComputedHash), signature.Signature));
            Assert.Equal(before + 1, connections.PresenceKeys.Signatures);
            Assert.Equal("completed", model.Decision!.State);
            Assert.Contains("presence-key signature", model.DecisionMessage, StringComparison.Ordinal);
            Assert.Equal(0, estate.Load().Findings.Errors);
            return true;
        });
    }

    [Fact]
    public async Task APhoneWithoutAPresenceKeySignsNothingUntilANewCodeAddsOne()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true, WithoutPresenceKey = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            Assert.Null(model.Selected!.Connection.PresenceDevice);
            Assert.False(model.HasPresenceKey);
            await RemoteDecisionSeed.Open(model, ask);
            RemoteDecisionSeed.Ready(model, "Keep the limit.");
            Assert.True(model.NeedsPresenceKey);
            Assert.Contains("no presence key", model.DecisionEligibility, StringComparison.Ordinal);
            Assert.Contains("pairing code", model.DecisionEligibility, StringComparison.Ordinal);
            Assert.Contains("No presence key on this phone", model.DecisionTarget, StringComparison.Ordinal);
            Assert.False(model.SubmitDecisionCommand.CanExecute(null));
            await model.SubmitDecisionCommand.ExecuteAsync();
            Assert.Equal(0, connections.PreparedCalls);
            Assert.Empty(estate.Load().Current("decision"));

            // The route the phone offers: a new code for the same person adds the presence key, which signs nothing by being added.
            Assert.False(model.AddPresenceKeyCommand.CanExecute(null));
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                var confirmation = view.GetControl<CheckBox>("DecisionConfirmation");
                Assert.True(confirmation.IsChecked);
                model.PresenceCode = string.Join('-', "ABCD", "EFGH", "JKMN", "PQRS");
                await model.AddPresenceKeyCommand.ExecuteAsync();
                RemotePhoneLayoutTests.Settle(window);
                Assert.False(view.GetControl<Border>("PresenceKeyPanel").IsEffectivelyVisible);
                Assert.False(confirmation.IsChecked);
                var scroll = view.GetControl<ScrollViewer>("DecisionScroll");
                var reason = Assert.Single(scroll.GetVisualDescendants().OfType<TextBlock>(), text =>
                    text.IsEffectivelyVisible && text.Text?.Contains("changed this review's signing identity", StringComparison.Ordinal) == true);
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(reason));
            }
            finally { window.Close(); }
            Assert.Equal(1, connections.PresenceKeysAdded);
            Assert.True(model.HasPresenceKey);
            Assert.False(model.NeedsPresenceKey);
            Assert.Contains("added and admitted", model.PresenceMessage, StringComparison.Ordinal);
            Assert.Equal("", model.PresenceCode);
            Assert.False(model.MaterialReviewed);
            Assert.Empty(estate.Load().Current("decision"));

            model.MaterialReviewed = true;
            Assert.True(model.SubmitDecisionCommand.CanExecute(null), model.DecisionEligibility);
            await model.SubmitDecisionCommand.ExecuteAsync();
            RecordEnvelope answer = Assert.Single(estate.Load().Current("decision"));
            Assert.Equal(model.Selected!.Connection.PresenceDevice, Assert.Single(answer.Signatures).Device);
            Assert.Equal(0, estate.Load().Findings.Errors);
            return true;
        });
    }

    [Fact]
    public async Task ADeclinedPresencePromptLeavesADraftThatCanBeSignedAfterAnotherReview()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            RemoteDecisionSeed.Ready(model, "Keep the limit.");
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                CheckBox checkbox = view.GetControl<CheckBox>("DecisionConfirmation");
                Assert.True(checkbox.IsChecked);
                connections.PresenceKeys.Decline = true;
                await model.SubmitDecisionCommand.ExecuteAsync();
                RemotePhoneLayoutTests.Settle(window);
                Border card = Assert.IsType<Border>(checkbox.GetVisualParent());
                Panel form = Assert.IsAssignableFrom<Panel>(card.GetVisualParent());
                TextBlock reason = Assert.IsType<TextBlock>(form.Children[form.Children.IndexOf(card) + 1]);
                Assert.False(checkbox.IsChecked);
                Assert.True(reason.IsEffectivelyVisible);
                Assert.Equal("Presence was not confirmed. Review the retained draft and confirm again before signing.", reason.Text);
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(reason));
            }
            finally { window.Close(); }
            Assert.Equal(1, connections.PreparedCalls);
            Assert.Equal(0, connections.SignedWrites);
            Assert.Equal("draft", model.Decision!.State);
            Assert.False(model.Decision.Attempted);
            Assert.Null(model.Decision.Prepared);
            Assert.Contains("Nothing was signed or sent", model.DecisionMessage, StringComparison.Ordinal);
            Assert.False(Assert.Single(connections.LoadDecisions(model.Selected!.Connection)).Attempted);
            Assert.Empty(estate.Load().Current("decision"));
            Assert.False(model.SubmitDecisionCommand.CanExecute(null));

            connections.PresenceKeys.Decline = false;
            await model.RefreshDecisionCommand.ExecuteAsync();
            RemoteDecisionSeed.Ready(model, "Keep the limit.");
            await model.SubmitDecisionCommand.ExecuteAsync();
            Assert.Equal("completed", model.Decision!.State);
            Assert.Equal(model.Selected.Connection.PresenceDevice, Assert.Single(Assert.Single(estate.Load().Current("decision")).Signatures).Device);
            Assert.Equal(1, connections.SignedWrites);
            return true;
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task StoppingBatchApprovalExplainsTheResetBesideItsCheckbox(bool readyItems, bool closeExactApproval)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        _ = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root)
        {
            EnableSignedWrites = true,
            RenderPreparedCut = closeExactApproval ? RemoteCutReviewSeed.Render : null,
        };
        int presenceRequests = 0;
        connections.BeforePresenceSignature = () => Interlocked.Increment(ref presenceRequests);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            string header;
            string confirmation;
            if (readyItems)
            {
                await model.ReadActCommand.ExecuteAsync();
                model.ActReviewed = true;
                header = "Ready items: one reviewed act";
                confirmation = "I reviewed each item and what its signature records";
            }
            else
            {
                await model.ReadAnswersCommand.ExecuteAsync();
                model.AnswersReviewed = true;
                header = "Answer asks with their recommendations";
                confirmation = "I reviewed each ask and recommendation shown";
            }
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                ScrollViewer attention = view.GetControl<ScrollViewer>("AttentionScroll");
                Expander batch = Assert.Single(attention.GetVisualDescendants().OfType<Expander>(), expander => Equals(expander.Header, header));
                batch.IsExpanded = true;
                RemotePhoneLayoutTests.Settle(window);
                CheckBox checkbox = Assert.Single(batch.GetVisualDescendants().OfType<CheckBox>(), check => Equals(check.Content, confirmation));
                Assert.True(checkbox.IsChecked);
                var command = readyItems ? model.SignActCommand : model.SignAnswersCommand;
                Assert.True(command.CanExecute(null));
                if (closeExactApproval)
                {
                    var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    model.PropertyChanged += (_, args) =>
                    {
                        if (args.PropertyName == nameof(model.HasCutReview) && model.HasCutReview) opened.TrySetResult();
                    };
                    Task signing = command.ExecuteAsync();
                    await opened.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                    await model.CancelCutReviewCommand.ExecuteAsync();
                    await signing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                }
                else
                {
                    connections.PresenceKeys.Decline = true;
                    await command.ExecuteAsync();
                }
                RemotePhoneLayoutTests.Settle(window);
                Panel form = Assert.IsAssignableFrom<Panel>(checkbox.GetVisualParent());
                TextBlock reason = Assert.IsType<TextBlock>(form.Children[form.Children.IndexOf(checkbox) + 1]);
                Assert.False(checkbox.IsChecked);
                Assert.True(reason.IsEffectivelyVisible);
                string expected = closeExactApproval ? "The exact approval was closed before confirmation." : "Presence was not confirmed.";
                Assert.Equal(expected + " Review the current choices and confirm again before signing.", reason.Text);
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(reason));
                Assert.Equal(closeExactApproval ? 0 : 1, Volatile.Read(ref presenceRequests));
                Assert.False(command.CanExecute(null));
                Assert.Equal(0, connections.SignedWrites);
                Assert.Empty(estate.Load().Current("decision"));

                if (readyItems)
                {
                    await model.ReadActCommand.ExecuteAsync();
                    model.ActReviewed = true;
                }
                else
                {
                    await model.ReadAnswersCommand.ExecuteAsync();
                    model.AnswersReviewed = true;
                }
                Assert.True(checkbox.IsChecked);
                await model.RefreshCommand.ExecuteAsync();
                RemotePhoneLayoutTests.Settle(window);
                Assert.False(checkbox.IsChecked);
                Assert.True(reason.IsEffectivelyVisible);
                Assert.StartsWith("The connection was refreshed.", reason.Text, StringComparison.Ordinal);
                return true;
            }
            finally { window.Close(); }
        });
    }
}
