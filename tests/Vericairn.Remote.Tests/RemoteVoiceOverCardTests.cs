// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Presentation;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteVoiceOverCardTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task VoiceOverCardContainersExposeOneSummaryAndEachAction()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        var ask = RemoteDecisionSeed.Ask(estate);
        RemoteInspectionSeed.Assign(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                Settle(window);
                var attention = Assert.Single(view.GetControl<ListBox>("AttentionList").GetVisualDescendants().OfType<ListBoxItem>(),
                    row => row.DataContext is AttentionItem item && item.SubjectId == ask.Id);
                AssertCard(attention, "Open subject", "Acknowledge");
                var nextAction = Assert.Single(attention.GetVisualDescendants().OfType<RemoteDisclosureHeader>());
                Assert.IsAssignableFrom<IToggleProvider>(Peer(nextAction).GetProvider<IToggleProvider>());

                model.SelectedArea = 1;
                Settle(window);
                var work = Assert.Single(view.GetControl<ListBox>("WorkList").GetVisualDescendants().OfType<ListBoxItem>());
                AssertCard(work, "Open work");
                var assignment = Assert.Single(view.GetControl<ListBox>("AssignmentList").GetVisualDescendants().OfType<ListBoxItem>());
                AssertCard(assignment, "Open assignment");
                return true;
            }
            finally { window.Close(); }
        });
    }

    private static void AssertCard(ListBoxItem row, params string[] actionLabels)
    {
        // Avalonia iOS makes a named selection item a leaf. A card must instead expose its descendants.
        AutomationPeer voiceOver = RemoteListBox.CreateRowBridgePeer(row, voiceOver: true);
        Assert.Equal(AutomationControlType.ListItem, voiceOver.GetAutomationControlType());
        Assert.Null(voiceOver.GetProvider<ISelectionItemProvider>());

        AutomationPeer talkBack = Peer(row);
        Assert.IsAssignableFrom<ISelectionItemProvider>(talkBack.GetProvider<ISelectionItemProvider>());

        IReadOnlyList<AutomationPeer> descendants = Descendants(voiceOver).ToArray();
        var summary = Assert.Single(descendants.OfType<ControlAutomationPeer>(),
            peer => peer.Owner is RemoteCardSummary);
        Assert.False(summary.IsControlElement());
        Assert.NotEmpty(summary.GetChildren());
        AutomationPeer summaryPeer = ((RemoteCardSummary)summary.Owner).CreateBridgePeer(voiceOver: true);
        Assert.Equal(talkBack.GetName(), summaryPeer.GetName());
        Assert.Empty(summaryPeer.GetChildren());
        Assert.True(summaryPeer.IsControlElement());
        Assert.False(summaryPeer.IsOffscreen());
        foreach (string label in actionLabels)
        {
            var action = Assert.Single(descendants.OfType<ControlAutomationPeer>(),
                peer => peer.Owner is RemoteActionButton button && Equals(button.Content, label));
            Assert.True(action.IsControlElement());
            Assert.False(action.IsOffscreen());
            Assert.IsAssignableFrom<IInvokeProvider>(action.GetProvider<IInvokeProvider>());
        }
    }

    private static IEnumerable<AutomationPeer> Descendants(AutomationPeer peer)
    {
        foreach (AutomationPeer child in peer.GetChildren())
        {
            yield return child;
            foreach (AutomationPeer descendant in Descendants(child))
                yield return descendant;
        }
    }
}
