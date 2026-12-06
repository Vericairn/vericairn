// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using ShapePath = Avalonia.Controls.Shapes.Path;
using Avalonia.VisualTree;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Remote;

namespace Vericairn.Remote.Tests;

public sealed class RemoteAskCardTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task AskCardShowsStatusAndFreshnessBeforeTheCollapsedActionAndOpensTheExactSubject()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            var clock = new InspectionClock();
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, clock);
            var card = Assert.Single(model.Attention, item => item.SubjectId == ask.Id);
            Assert.Equal("Which limit should apply?", card.Subject);
            Assert.Equal("Recommendation: Keep the limit.\nSubject: REMOTE-TEST", card.Why);
            Assert.Equal("decision needed", card.Kind);

            model.SelectedArea = RemoteViewModel.HomeArea;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                RemotePhoneLayoutTests.Settle(window);
                ScrollViewer home = view.GetControl<ScrollViewer>("HomeScroll");
                TextBlock homeStatus = Assert.Single(home.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsEffectivelyVisible && text.Text == card.KindLabel);
                Assert.Contains(homeStatus.GetVisualParent()!.GetVisualDescendants().OfType<ShapePath>(),
                    path => path.IsEffectivelyVisible && path.Data == RemoteIcons.Sections[0].Icon);

                model.SelectedArea = 0;
                RemotePhoneLayoutTests.Settle(window);
                var list = view.FindControl<ListBox>("AttentionList")!;
                var row = Assert.IsAssignableFrom<ListBoxItem>(list.ContainerFromItem(card));
                Visual[] visible = row.GetVisualDescendants().Where(visual => visual.IsEffectivelyVisible).ToArray();
                string?[] cardText = visible.OfType<TextBlock>().Select(text => text.Text).ToArray();
                Assert.Equal(new[] { card.Subject, card.KindLabel, card.Why }, cardText.Take(3));
                Assert.Contains(visible.OfType<ShapePath>(), path => path.Data == RemoteIcons.Sections[0].Icon);
                Assert.Equal(card.AccessibleName, AutomationProperties.GetName(row));
                Assert.DoesNotContain(ask.Id, AutomationProperties.GetName(row), StringComparison.Ordinal);
                Assert.DoesNotContain(cardText, text => text?.Contains(ask.Id, StringComparison.Ordinal) == true);

                Expander disclosure = Assert.Single(visible.OfType<Expander>());
                Assert.Equal("Next action", disclosure.Header);
                Assert.False(disclosure.IsExpanded);
                TextBlock freshness = Assert.Single(visible.OfType<TextBlock>(), text => text.Text == "As of " + card.AsOf);
                Assert.True(Array.IndexOf(visible, freshness) < Array.IndexOf(visible, disclosure));

                disclosure.IsExpanded = true;
                RemotePhoneLayoutTests.Settle(window);
                Assert.Contains(disclosure.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    text => text.IsEffectivelyVisible && text.Text?.Contains(ask.Id, StringComparison.Ordinal) == true);
            }
            finally
            {
                window.Close();
            }

            model.SelectedAttention = card;
            await model.AcknowledgeCommand.ExecuteAsync();
            Assert.Equal("acknowledged", model.SelectedAttention!.AttentionState);
            Assert.Equal(card.Subject, model.SelectedAttention.Subject);
            Assert.Equal(card.Why, model.SelectedAttention.Why);
            var restored = new RemoteViewModel(connections, clock);
            var cached = Assert.Single(restored.Attention, item => item.SubjectId == ask.Id);
            Assert.Equal(card.Subject, cached.Subject);
            Assert.Equal(card.Why, cached.Why);
            Assert.StartsWith("cached ", cached.AsOf, StringComparison.Ordinal);

            await model.OpenAttentionCommand.ExecuteAsync();
            Assert.Contains(ask.Id, model.DecisionIdentity, StringComparison.Ordinal);
            Assert.Contains(ask.ComputedHash, model.DecisionIdentity, StringComparison.Ordinal);
            Assert.Contains(ask.Subject!.Hash!, model.DecisionMaterial, StringComparison.Ordinal);
            return true;
        });
    }

    [Fact]
    public async Task ThreeDeliveredAskCardsShowThatTwoMoreWait()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        for (int i = 0; i < 5; i++)
            RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            var cards = model.Attention.Where(item => item.Notice?.SubjectType == "ask").ToArray();
            Assert.Equal(3, cards.Length);
            Assert.All(cards, card =>
            {
                Assert.Equal("Which limit should apply?", card.Subject);
                Assert.Equal("Recommendation: Keep the limit.\n2 more asks wait in the queue.\nSubject: REMOTE-TEST", card.Why);
            });
            return true;
        });
    }
}
