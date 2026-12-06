// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteAttentionRevisionTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task AReplacementNoticeDoesNotShowTheAcknowledgmentOfItsPredecessor()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            var model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            model.SelectedAttention = Assert.Single(model.Attention, item => item.SubjectId == ask.Id);
            var original = Assert.IsType<AttentionNotice>(model.SelectedAttention.Notice);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                await model.AcknowledgeCommand.ExecuteAsync();
                Settle(window);
                Assert.Equal("acknowledged", model.SelectedAttention?.AttentionState);
                Assert.True(ShowsAcknowledgment());

                await model.RefreshCommand.ExecuteAsync();
                Settle(window);
                Assert.True(ShowsAcknowledgment());

                AttentionResponse attention = connections.Service.AttentionGet();
                connections.NotificationAttention = attention with
                {
                    Items = attention.Items.Select(item => item.Key == original.Key
                        ? item with { Revision = "sha256:" + new string('1', 64), AcknowledgedAt = null }
                        : item).ToArray(),
                };
                await model.RefreshCommand.ExecuteAsync();
                Settle(window);

                AttentionItem current = Assert.Single(model.Attention, item => item.Notice?.Key == original.Key);
                Assert.NotEqual(original.Revision, current.Notice?.Revision);
                Assert.Equal("unacknowledged", current.AttentionState);
                Assert.True(current.CanAcknowledge);
                Assert.False(ShowsAcknowledgment());
                return true;

                bool ShowsAcknowledgment() => view.GetControl<ScrollViewer>("AttentionScroll")
                    .GetVisualDescendants().OfType<TextBlock>().Any(text =>
                        text.Name == "AttentionAcknowledgmentOutcome" && text.IsEffectivelyVisible &&
                        text.Text?.StartsWith("Acknowledged.", StringComparison.Ordinal) == true);
            }
            finally { window.Close(); }
        });
    }
}
