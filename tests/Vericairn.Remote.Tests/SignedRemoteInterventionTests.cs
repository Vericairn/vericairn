// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Workers;

namespace Vericairn.Remote.Tests;

public sealed class SignedRemoteInterventionTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData("Pause goal")]
    [InlineData("Stop run")]
    [InlineData("Contain run")]
    public async Task InterventionReviewShowsItsDestinationWorkAndExactEffect(string heading)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RecordEnvelope goal = RemoteInspectionSeed.Goal(estate);
        estate.Add("goal-status", estate.OperatorId, """{"status":"active","note":"Activated before the review."}""", goal.Reference);
        RemoteInspectionSeed.Run(estate, RemoteInspectionSeed.Assign(estate), goal);

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedAssignment = Assert.Single(model.Assignments);
            await model.OpenAssignmentCommand.ExecuteAsync();
            model.InterventionTarget = Assert.Single(model.InterventionTargets);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                var review = heading switch
                {
                    "Pause goal" => model.ReviewPauseCommand,
                    "Stop run" => model.ReviewCancelCommand,
                    _ => model.ReviewContainCommand,
                };
                await review.ExecuteAsync();
                window.UpdateLayout();

                RemoteIntervention intervention = Assert.IsType<RemoteIntervention>(model.Intervention);
                var text = view.GetControl<ScrollViewer>("InterventionScroll").GetVisualDescendants().Where(control => control.IsEffectivelyVisible)
                    .Select(control => control switch { SelectableTextBlock selectable => selectable.Text, TextBlock block => block.Text, _ => null }).ToArray();
                Assert.Contains(model.Selected!.Name, text);
                Assert.Contains(model.Selected.Connection.PrincipalName + "\n" + model.Selected.Connection.Principal, text);
                Assert.Contains(RuntimeIdentityScheme.Fingerprint(model.Selected.Connection.Identity), text);
                Assert.Contains(model.WorkDetail!.Title, text);
                Assert.Contains(heading, text);
                Assert.Contains(intervention.Revision, text);
                Assert.Contains(intervention.DispatchState, text);
                Assert.Contains(intervention.Effect, text);
                Assert.Contains(model.InterventionUncertainty, text);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("stop")]
    [InlineData("contain")]
    public async Task APhoneWithoutItsPresenceKeyExplainsTheRefusalAndOffersDesktopHandoff(string operation)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        RecordEnvelope goal = RemoteInspectionSeed.Goal(estate);
        estate.Add("goal-status", estate.OperatorId, """{"status":"active","note":"Activated before the review."}""", goal.Reference);
        RecordEnvelope run = RemoteInspectionSeed.Run(estate, RemoteInspectionSeed.Assign(estate), goal);

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            connections.PresenceKeys.Remove(connections.Kept.Single().PresenceDevice!);
            model.SelectedAssignment = Assert.Single(model.Assignments);
            await model.OpenAssignmentCommand.ExecuteAsync();
            model.InterventionTarget = Assert.Single(model.InterventionTargets);
            var review = operation switch
            {
                "pause" => model.ReviewPauseCommand,
                "stop" => model.ReviewCancelCommand,
                _ => model.ReviewContainCommand,
            };

            await review.ExecuteAsync();
            await model.SubmitInterventionCommand.ExecuteAsync();

            Assert.Contains("presence key", model.InterventionMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("inspect", model.InterventionMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("desktop handoff", model.InterventionMessage, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("401", model.InterventionMessage, StringComparison.Ordinal);
            Assert.Equal("rejected", Assert.Single(model.Interventions).State);
            Assert.Single(estate.Load().About(goal.Id, "goal-status"));
            Assert.Null(new RunDirectory(connections.Service.Session.Manifest.Estate, run.Id).ReadStop());
            return true;
        });
    }

    [Fact]
    public async Task StopActionAndOriginalRequestUseStopWordingAndKeepTheRecordedFact()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        RecordEnvelope run = RemoteInspectionSeed.Run(estate, RemoteInspectionSeed.Assign(estate));

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedAssignment = Assert.Single(model.Assignments);
            await model.OpenAssignmentCommand.ExecuteAsync();
            model.InterventionTarget = Assert.Single(model.InterventionTargets);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                var section = Assert.Single(view.GetVisualDescendants().OfType<Expander>(),
                    expander => Equals(expander.Header, "Intervene on a run"));
                section.IsExpanded = true;
                RemotePhoneLayoutTests.Settle(window);
                var button = Assert.Single(section.GetVisualDescendants().OfType<Button>(),
                    control => control.Command == model.ReviewCancelCommand);
                Assert.Equal("Review stop", button.Content);
                Assert.Equal("Review stop", RemotePhoneLayoutTests.Peer(button).GetName());

                await model.ReviewCancelCommand.ExecuteAsync();
                RemotePhoneLayoutTests.Settle(window);
                var heading = view.GetControl<RemoteHeading>("InterventionHeading");
                Assert.Equal("Stop run", heading.Text);
                Assert.Equal("Stop run, heading level 1", RemotePhoneLayoutTests.Peer(heading).GetName());

                await model.SubmitInterventionCommand.ExecuteAsync();
                RemotePhoneLayoutTests.Settle(window);
                RemoteInterventionReceipt receipt = Assert.Single(model.Interventions);
                Assert.Contains(view.GetControl<ScrollViewer>("InterventionScroll").GetVisualDescendants().OfType<SelectableTextBlock>(),
                    block => block.IsEffectivelyVisible && block.Text?.Contains("\nState: requested", StringComparison.Ordinal) == true);

                RecordEnvelope signed = Assert.Single(estate.Load().OfType("run-stop-request"));
                Assert.Equal("cancel", signed.Body.GetProperty("operation").GetString());
                string reason = $"Cancel run requested in Remote ({receipt.Id}).";
                Assert.Equal(reason, signed.Body.GetProperty("reason").GetString());
                string displayReason = $"Stop run requested in Remote ({receipt.Id}).";
                var outcome = view.GetControl<TextBlock>("InterventionOutcome").Text;
                Assert.Contains(displayReason, outcome, StringComparison.Ordinal);
                Assert.DoesNotContain("Cancel run", outcome, StringComparison.Ordinal);

                await model.CloseInterventionReviewCommand.ExecuteAsync();
                RemotePhoneLayoutTests.Settle(window);
                var requests = Assert.Single(view.GetControl<ScrollViewer>("WorkDetailScroll").GetVisualDescendants().OfType<Expander>(),
                    expander => Equals(expander.Header, "Intervention requests"));
                requests.IsExpanded = true;
                RemotePhoneLayoutTests.Settle(window);
                var picker = Assert.Single(requests.GetVisualDescendants().OfType<RemoteComboBox>());
                string requestLabel = $"Stop run — {run.Id} — requested";
                Assert.Equal(requestLabel, Assert.Single(picker.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.IsEffectivelyVisible && !string.IsNullOrEmpty(block.Text)).Text);
                var peer = RemotePhoneLayoutTests.Peer(picker);
                Assert.Equal("Original intervention request", peer.GetName());
                Assert.Equal(requestLabel, Assert.IsAssignableFrom<IValueProvider>(peer.GetProvider<IValueProvider>()).Value);

                await model.ReconcileInterventionCommand.ExecuteAsync();
                RemotePhoneLayoutTests.Settle(window);
                Assert.Contains(displayReason, model.InterventionMessage, StringComparison.Ordinal);
                Assert.DoesNotContain("Cancel run", model.InterventionMessage, StringComparison.Ordinal);
                return true;
            }
            finally { window.Close(); }
        });
    }
}
