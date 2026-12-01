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
            Assert.Single(model.ActChoices).Choice = "wait";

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
                return true;
            }
            finally { window.Close(); }
        });
    }

    private static void CheckLabel(RemoteComboBox picker, string purpose, string selected)
    {
        var peer = Peer(picker);
        // Avalonia.Android uses the provider value as node text and exports LabeledBy separately.
        Assert.Equal(selected, Assert.IsAssignableFrom<IValueProvider>(peer.GetProvider<IValueProvider>()).Value);
        var label = Assert.Single(Assert.IsType<StackPanel>(picker.Parent).Children.OfType<TextBlock>(), text => text.Text == purpose);
        Assert.True(label.IsEffectivelyVisible);
        Assert.Same(Peer(label), peer.GetLabeledBy());
        Assert.Equal(purpose, peer.GetLabeledBy()!.GetName());
    }
}
