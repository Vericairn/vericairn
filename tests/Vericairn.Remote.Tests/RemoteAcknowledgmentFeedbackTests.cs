// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteAcknowledgmentFeedbackTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AcknowledgmentOutcomeIsVisibleAndAnnouncedOnTheActionScreen(bool defer, bool refused)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        if (refused)
        {
            AttentionResponse attention = connections.Service.AttentionGet();
            connections.NotificationAttention = attention with
            {
                Items = attention.Items.Select(item => item.SubjectId == ask.Id
                    ? item with { Revision = "sha256:" + new string('0', 64) } : item).ToArray(),
            };
        }

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            model.SelectedAttention = model.Attention.Single(item => item.SubjectId == ask.Id);
            if (defer) await RemoteDecisionSeed.Open(model, ask);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var announcements = new List<string>();
            Action<string>? prior = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = announcements.Add;
            try
            {
                var action = defer ? model.DeferDecisionCommand : model.AcknowledgeCommand;
                var scroll = view.GetControl<ScrollViewer>(defer ? "DecisionScroll" : "AttentionScroll");
                var back = view.GetControl<Button>("BackButton");
                if (defer)
                {
                    RemoteApp.ApplyTextScale(Application.Current!.Resources, 2);
                    window.Width = 393;
                    window.Height = 420;
                    Settle(window);
                    var button = Assert.Single(view.GetControl<Panel>("DecisionActions").Children.OfType<Button>(),
                        button => ReferenceEquals(action, button.Command));
                    double top = button.TranslatePoint(default, scroll)!.Value.Y;
                    scroll.Offset += new Vector(0, top);
                    Settle(window);
                    AssertInViewport(button, scroll);
                    Assert.True(scroll.Offset.Y > 0);
                    Assert.True(back.Focus());
                }
                string reviewStatus = model.DecisionMessage;
                Assert.True(action.CanExecute(null));
                await action.ExecuteAsync();
                Settle(window);

                string expected = refused
                    ? "This notice changed or is no longer present. Refresh attention before acknowledging it."
                    : "Acknowledged. This notice remains visible; its work has not changed.";
                var outcome = Assert.Single(scroll.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == expected);
                Assert.True(outcome.IsEffectivelyVisible);
                Assert.Equal(expected, Assert.Single(announcements));
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(outcome));
                Assert.Equal(refused ? "unacknowledged" : "acknowledged", model.SelectedAttention?.AttentionState);
                if (defer)
                {
                    AssertInViewport(outcome, scroll);
                    Assert.Same(back, window.FocusManager!.GetFocusedElement());
                    Assert.Equal(reviewStatus, view.GetControl<TextBlock>("DecisionOutcome").Text);
                }

                if (refused)
                {
                    await action.ExecuteAsync();
                    Assert.Equal([expected, expected], announcements);
                }
                return true;
            }
            finally
            {
                RemoteApp.AnnounceSigningStatus = prior;
                if (defer) RemoteApp.ApplyTextScale(Application.Current!.Resources, 1);
                window.Close();
            }
        });
    }
}
