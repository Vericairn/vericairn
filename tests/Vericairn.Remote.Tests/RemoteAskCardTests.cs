// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Remote;

namespace Vericairn.Remote.Tests;

public sealed class RemoteAskCardTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task AskCardStartsWithTheQuestionAndRecommendationAndOpensTheExactSubject()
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
            Assert.Equal("Recommendation: Keep the limit.", card.Why);
            Assert.Equal("decision needed", card.Kind);

            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                window.UpdateLayout();
                var list = view.FindControl<ListBox>("AttentionList")!;
                var row = Assert.IsType<ListBoxItem>(list.ContainerFromItem(card));
                string?[] leadingText = row.GetVisualDescendants().OfType<TextBlock>().Take(2).Select(text => text.Text).ToArray();
                Assert.Equal(new[] { card.Subject, card.Why }, leadingText);
                Assert.Equal($"{card.Subject} {card.Why}", AutomationProperties.GetName(row));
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
}
