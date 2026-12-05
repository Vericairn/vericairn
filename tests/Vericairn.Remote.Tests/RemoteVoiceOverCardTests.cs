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
                AssertCard(attention, 2, "Open subject", "Acknowledge");
                var nextAction = Assert.Single(attention.GetVisualDescendants().OfType<RemoteDisclosureHeader>());
                Assert.IsAssignableFrom<IToggleProvider>(Peer(nextAction).GetProvider<IToggleProvider>());

                model.SelectedArea = 1;
                Settle(window);
                var work = Assert.Single(view.GetControl<ListBox>("WorkList").GetVisualDescendants().OfType<ListBoxItem>());
                AssertCard(work, 0, "Open work");
                var assignment = Assert.Single(view.GetControl<ListBox>("AssignmentList").GetVisualDescendants().OfType<ListBoxItem>());
                AssertCard(assignment, 0, "Open assignment");
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("AttentionList")]
    [InlineData("WorkList")]
    [InlineData("AssignmentList")]
    public async Task BothBridgesExposeChangesToCardSelection(string listName)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        var ask = RemoteDecisionSeed.Ask(estate);
        RemoteInspectionSeed.Assign(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = listName == "AttentionList" ? 0 : 1;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                Settle(window);
                var list = view.GetControl<ListBox>(listName);
                var row = Assert.Single(list.GetVisualDescendants().OfType<ListBoxItem>(),
                    row => row.DataContext is not AttentionItem notice || notice.SubjectId == ask.Id);
                var summary = Assert.Single(row.GetVisualDescendants().OfType<RemoteCardSummary>()).CreateBridgePeer(voiceOver: true);
                var talkBack = Assert.IsAssignableFrom<ISelectionItemProvider>(Peer(row).GetProvider<ISelectionItemProvider>());

                Assert.False(talkBack.IsSelected);
                string? unselectedName = summary.GetName();
                Assert.False(string.IsNullOrWhiteSpace(unselectedName));
                talkBack.Select();
                Assert.Same(row.DataContext, list.SelectedItem);
                Assert.True(talkBack.IsSelected);
                Assert.Equal($"{unselectedName}, selected", summary.GetName());

                list.SelectedItem = null;
                Assert.False(talkBack.IsSelected);
                Assert.Equal(unselectedName, summary.GetName());
                return true;
            }
            finally { window.Close(); }
        });
    }

    internal static IReadOnlyList<AutomationPeer> AssertInformationCard(Window window, ListBox list, string heading, string detail)
    {
        Settle(window);
        var row = Assert.Single(list.GetVisualDescendants().OfType<ListBoxItem>());
        IReadOnlyList<AutomationPeer> descendants = AssertCard(row, 0);
        Assert.Equal(heading, Peer(row).GetName());
        Assert.Contains(descendants.OfType<ControlAutomationPeer>(),
            peer => peer.Owner is SelectableTextBlock text && text.Text == detail &&
                peer.IsControlElement() && !peer.IsOffscreen());
        return descendants;
    }

    private static IReadOnlyList<AutomationPeer> AssertCard(ListBoxItem row, int headingLevel, params string[] actionLabels)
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
        Assert.Equal(headingLevel, summaryPeer.GetHeadingLevel());
        Assert.Equal(headingLevel > 0 ? AutomationControlType.Header : AutomationControlType.Text,
            summaryPeer.GetAutomationControlType());
        Assert.Equal(headingLevel > 0 ? $"{talkBack.GetName()}, heading level {headingLevel}" : talkBack.GetName(),
            summaryPeer.GetName());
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
        return descendants;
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
