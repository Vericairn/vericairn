// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Sdk;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed partial class RemoteReviewFeedbackTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshAndReconcileEachShowAndAnnounceFeedbackBesideTheirOwnAction(bool reconcile)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true, LoseSignedResponse = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            const string words = "Keep the limit.";
            RemoteDecisionSeed.Ready(model, words);
            if (reconcile)
            {
                await model.SubmitDecisionCommand.ExecuteAsync();
                Assert.Equal("uncertain", model.Decision?.State);
            }
            else
            {
                estate.Add("ask", estate.BuilderId, ask.Body.GetRawText().Replace("\"open\"", "\"notified\"", StringComparison.Ordinal),
                    ask.Subject, ask.Id);
            }

            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var announcements = new List<string>();
            Action<string>? previous = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = announcements.Add;
            try
            {
                Enlarge(window);
                var scroll = view.GetControl<ScrollViewer>("DecisionScroll");
                var command = reconcile ? model.ReconcileDecisionCommand : model.RefreshDecisionCommand;
                Button action = RevealAction(window, scroll, command);
                string? original = model.Decision?.Prepared?.Id;
                await command.ExecuteAsync();
                Settle(window);

                string prefix = reconcile ? "Completed: the exact record" : "The subject or its review material changed.";
                TextBlock outcome = Assert.Single(scroll.GetVisualDescendants().OfType<TextBlock>(), block =>
                    block.IsEffectivelyVisible && block.Text?.StartsWith(prefix, StringComparison.Ordinal) == true);
                AssertLocalFeedback(action, outcome, scroll);
                Assert.False(view.GetControl<TextBlock>("DecisionOutcome").IsEffectivelyVisible);
                Assert.Single(announcements, message => message == outcome.Text);
                Assert.Equal(words, model.DecisionStatement);
                Assert.Equal(original, model.Decision?.Prepared?.Id);
                Assert.Equal(reconcile ? 1 : 0, connections.SignedWrites);
                return true;
            }
            finally
            {
                RemoteApp.AnnounceSigningStatus = previous;
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 1);
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ReconcileInterventionShowsFeedbackBesideItsActionOnReviewAndWork(bool onWork, bool failedRead)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope goal = RemoteInspectionSeed.Goal(estate);
        estate.Add("goal-status", estate.OperatorId, """{"status":"active","note":"Started for the phone check."}""", goal.Reference);
        _ = RemoteInspectionSeed.Run(estate, RemoteInspectionSeed.Assign(estate), goal);
        using var connections = new FakeConnections(estate.Root)
        {
            EnableSignedWrites = true,
            DispatchSignedIntervention = send =>
            {
                Assert.True(send().Ok);
                throw new HttpRequestException("Response lost after write.");
            },
        };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 1;
            model.SelectedAssignment = Assert.Single(model.Assignments);
            await model.OpenAssignmentCommand.ExecuteAsync();
            model.InterventionTarget = Assert.Single(model.InterventionTargets);
            await model.ReviewPauseCommand.ExecuteAsync();
            await model.SubmitInterventionCommand.ExecuteAsync();
            RemoteInterventionReceipt original = Assert.Single(model.Interventions);
            Assert.Equal("uncertain", original.State);
            int sent = connections.SignedWrites;
            if (onWork) await model.CloseInterventionReviewCommand.ExecuteAsync();

            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var announcements = new List<string>();
            Action<string>? previous = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = announcements.Add;
            try
            {
                Enlarge(window);
                var scroll = view.GetControl<ScrollViewer>(onWork ? "WorkDetailScroll" : "InterventionScroll");
                if (onWork)
                {
                    var requests = Assert.Single(scroll.GetVisualDescendants().OfType<Expander>(),
                        expander => Equals(expander.Header, "Intervention requests"));
                    requests.IsExpanded = true;
                    Settle(window);
                }
                var command = model.ReconcileInterventionCommand;
                Button action = RevealAction(window, scroll, command);
                if (failedRead)
                {
                    connections.BeforeApiCall = operation =>
                    {
                        if (operation is nameof(IEstateApi.RecordAsync) or nameof(IEstateApi.RecordsAsync))
                            throw new HttpRequestException("Lost the reconciliation response.");
                    };
                }
                await command.ExecuteAsync();
                Settle(window);

                string prefix = failedRead ? "The runtime did not answer this reconciliation." : "The runtime recorded a paused goal";
                TextBlock outcome = Assert.Single(scroll.GetVisualDescendants().OfType<TextBlock>(), block =>
                    block.IsEffectivelyVisible && block.Text?.StartsWith(prefix, StringComparison.Ordinal) == true);
                AssertLocalFeedback(action, outcome, scroll);
                Assert.Equal(outcome.Text, Assert.Single(announcements));
                Assert.Equal(original.Id, model.SelectedIntervention?.Id);
                Assert.Equal(failedRead ? "uncertain" : "completed", model.SelectedIntervention?.State);
                if (failedRead)
                    Assert.Contains(scroll.GetVisualDescendants().OfType<TextBlock>(), block =>
                        block.IsEffectivelyVisible && block.Text == "Last observation: " + original.Observation);
                Assert.Equal(sent, connections.SignedWrites);
                return true;
            }
            finally
            {
                RemoteApp.AnnounceSigningStatus = previous;
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 1);
                window.Close();
            }
        });
    }

    private static void Enlarge(Window window)
    {
        RemoteApp.ApplyTextScale(Application.Current!.Resources, 2);
        window.Width = 393;
        window.Height = 310;
        Settle(window);
    }

    private static Button RevealAction(Window window, ScrollViewer scroll, object command)
    {
        Button action = Assert.Single(scroll.GetVisualDescendants().OfType<Button>(), button =>
            button.IsEffectivelyVisible && ReferenceEquals(button.Command, command));
        Assert.True(action.IsEffectivelyEnabled);
        action.BringIntoView();
        Settle(window);
        AssertInViewport(action, scroll);
        return action;
    }

    private static void AssertLocalFeedback(Button action, TextBlock outcome, ScrollViewer scroll)
    {
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(outcome));
        double gap = outcome.TranslatePoint(default, action)!.Value.Y - action.Bounds.Height;
        Assert.InRange(gap, 0, 9);
        AssertInViewport(action, scroll);
        double top = outcome.TranslatePoint(default, scroll)!.Value.Y;
        Assert.InRange(top, 0, scroll.Viewport.Height - 1);
        if (action.Bounds.Height + gap + outcome.Bounds.Height <= scroll.Viewport.Height)
            AssertInViewport(outcome, scroll);
    }
}
