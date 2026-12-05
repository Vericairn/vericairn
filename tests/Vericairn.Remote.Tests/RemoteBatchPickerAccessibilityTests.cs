// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteBatchPickerAccessibilityTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task BatchPickersExposeVisibleLabelPeersAlongsideTheirSelectedValues()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            await model.ReadAnswersCommand.ExecuteAsync();
            await model.ReadActCommand.ExecuteAsync();
            model.AnswerStake = "low";
            model.ActStake = "high";
            var readyItem = Assert.Single(model.ActChoices);
            readyItem.Choice = "wait";
            readyItem.Reason = "Review has to happen on the desktop.";

            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                var attention = view.GetControl<ScrollViewer>("AttentionScroll");
                var answers = Assert.Single(attention.GetVisualDescendants().OfType<RemoteExpander>(),
                    expander => Equals(expander.Header, "Answer asks with their recommendations"));
                var ready = Assert.Single(attention.GetVisualDescendants().OfType<RemoteExpander>(),
                    expander => Equals(expander.Header, "Ready items: one reviewed act"));
                answers.IsExpanded = ready.IsExpanded = true;
                Settle(window);

                CheckLabel(Assert.Single(answers.GetVisualDescendants().OfType<RemoteComboBox>()), "Each decision's stake", "low");
                RemoteComboBox[] readyPickers = ready.GetVisualDescendants().OfType<RemoteComboBox>().ToArray();
                Assert.Equal(2, readyPickers.Length);
                CheckLabel(readyPickers[0], "What to do with this item", "wait");
                CheckLabel(readyPickers[1], "Each answer's decision stake", "high");
                var dismissal = Assert.Single(ready.GetVisualDescendants().OfType<TextBox>(),
                    field => Peer(field).GetLabeledBy()?.GetName() == "Reason for dismissal");
                var dismissalPeer = Peer(dismissal);
                var voiceOver = Assert.IsType<RemoteTextBox>(dismissal).CreateBridgePeer(voiceOver: true);
                foreach (var peer in new[] { dismissalPeer, voiceOver })
                {
                    Assert.Equal("Reason for dismissal", peer.GetName());
                    Assert.Equal(readyItem.Reason, Assert.IsAssignableFrom<IValueProvider>(peer.GetProvider<IValueProvider>()).Value);
                }
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task InterventionPickersKeepTheirPurposeAfterAnExactItemIsSelected()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RemoteInspectionSeed.Run(estate, RemoteInspectionSeed.Assign(estate));
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedWork = Assert.Single(model.Work);
            await model.OpenWorkCommand.ExecuteAsync();
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                var run = Assert.Single(model.InterventionTargets);
                model.InterventionTarget = run;
                RemoteComboBox runPicker = ExpandPicker("Intervene on a run");
                CheckLabel(runPicker, "Run to review", run.Label);
                Assert.StartsWith($"Run to review. {run.Label}. Select the exact run to review",
                    Peer(runPicker).GetHelpText(), StringComparison.Ordinal);
                Assert.StartsWith("Select the exact run to review", runPicker.CreateBridgePeer(voiceOver: true).GetHelpText(), StringComparison.Ordinal);
                var stop = Assert.Single(view.GetVisualDescendants().OfType<RemoteActionButton>(),
                    button => Equals(button.Content, "Review stop"));
                Assert.StartsWith("Review stop. ", Peer(stop).GetHelpText(), StringComparison.Ordinal);

                await model.ReviewPauseCommand.ExecuteAsync();
                await model.SubmitInterventionCommand.ExecuteAsync();
                Assert.True(model.NavigateBack());
                var receipt = Assert.Single(model.Interventions);
                model.SelectedIntervention = receipt;
                RemoteComboBox requestPicker = ExpandPicker("Intervention requests");
                CheckLabel(requestPicker, "Original intervention request", receipt.Label);
                Assert.StartsWith($"Original intervention request. {receipt.Label}. Select an original intervention request",
                    Peer(requestPicker).GetHelpText(), StringComparison.Ordinal);
                Assert.StartsWith("Select an original intervention request", requestPicker.CreateBridgePeer(voiceOver: true).GetHelpText(), StringComparison.Ordinal);
                return true;

                RemoteComboBox ExpandPicker(string header)
                {
                    Settle(window);
                    var expander = Assert.Single(view.GetVisualDescendants().OfType<RemoteExpander>(),
                        section => section.IsEffectivelyVisible && Equals(section.Header, header));
                    expander.IsExpanded = true;
                    Settle(window);
                    return Assert.Single(expander.GetVisualDescendants().OfType<RemoteComboBox>());
                }
            }
            finally { window.Close(); }
        });
    }

    private static void CheckLabel(RemoteComboBox picker, string purpose, string selected)
    {
        var peer = Peer(picker);
        Assert.Equal("android.widget.Spinner", peer.GetClassName());
        // Avalonia.Android uses the provider value as node text and exports LabeledBy separately.
        Assert.Equal(selected, Assert.IsAssignableFrom<IValueProvider>(peer.GetProvider<IValueProvider>()).Value);
        var label = Assert.Single(Assert.IsType<StackPanel>(picker.Parent).Children.OfType<TextBlock>(), text => text.Text == purpose);
        Assert.True(label.IsEffectivelyVisible);
        Assert.Same(Peer(label), peer.GetLabeledBy());
        Assert.Equal(purpose, peer.GetLabeledBy()!.GetName());
        var voiceOver = picker.CreateBridgePeer(voiceOver: true);
        Assert.Equal(purpose, voiceOver.GetName());
        Assert.Equal(selected, Assert.IsAssignableFrom<IValueProvider>(voiceOver.GetProvider<IValueProvider>()).Value);
    }
}
