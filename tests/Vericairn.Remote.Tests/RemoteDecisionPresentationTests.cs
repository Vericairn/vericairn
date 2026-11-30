// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Objects;

namespace Vericairn.Remote.Tests;

public sealed class RemoteDecisionPresentationTests(HeadlessFixture fixture)
{
    private static readonly string[] Options = ["Change the limit.", "Keep the limit."];

    [Fact]
    public async Task TheQuestionAndExactSubjectPrecedeTheDraftAndConfirmationReset()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            RemoteDecisionSeed.Ready(model, "Keep the limit.");
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                ScrollViewer scroll = view.GetControl<ScrollViewer>("DecisionScroll");
                window.UpdateLayout();
                var controls = scroll.GetVisualDescendants().ToList();
                TextBlock question = Assert.Single(controls.OfType<TextBlock>(), block => block.Text == "Which limit should apply?");
                TextBlock subject = Assert.Single(controls.OfType<TextBlock>(), block => block.Text == "Exact subject");
                TextBlock evidence = Assert.Single(controls.OfType<TextBlock>(), block => block.Text == "Complete review material, reviews and evidence");
                Control offeredAnswer = view.GetControl<Control>("DecisionOptions");
                Assert.Equal(1, AutomationProperties.GetHeadingLevel(question));
                Assert.True(controls.IndexOf(question) < controls.IndexOf(subject));
                Assert.True(controls.IndexOf(subject) < controls.IndexOf(evidence));
                Assert.True(controls.IndexOf(evidence) < controls.IndexOf(offeredAnswer));

                AutomationPeer group = RemotePhoneLayoutTests.Peer(offeredAnswer);
                Assert.Equal("Choose an answer’s exact words", group.GetName());
                Assert.Equal(AutomationControlType.Group, group.GetAutomationControlType());
                RadioButton[] choices = offeredAnswer.GetVisualDescendants().OfType<RadioButton>().Where(button => button.IsEffectivelyVisible).ToArray();
                Assert.Equal(["Keep the limit.", "Change the limit."], choices.Select(choice => RemotePhoneLayoutTests.Peer(choice).GetName()));
                Assert.True(choices[0].IsChecked);
                Assert.False(choices[1].IsChecked);
                AutomationPeer choicePeer = RemotePhoneLayoutTests.Peer(choices[1]);
                Assert.Equal(AutomationControlType.RadioButton, choicePeer.GetAutomationControlType());
                Assert.IsAssignableFrom<ISelectionItemProvider>(choicePeer).Select();
                RemotePhoneLayoutTests.Settle(window);
                Assert.Equal("Change the limit.", model.DecisionStatement);
                Assert.False(choices[0].IsChecked);
                Assert.True(choices[1].IsChecked);
                CheckBox confirmation = Assert.Single(scroll.GetVisualDescendants().OfType<CheckBox>());
                Assert.False(confirmation.IsChecked);
                TextBlock reset = Assert.Single(scroll.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.Text?.StartsWith("Changing the statement", StringComparison.Ordinal) == true);
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(reset));
                Assert.False(view.GetControl<Button>("SignDecision").IsEffectivelyEnabled);
                Assert.Equal(0, connections.PreparedCalls);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task EachVerifiedTextItemHasAHeadingItsOwnHashAndCompleteSelectableContents()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        const string first = "Cache check\nThe cold build passed.\nKeep all required files.";
        const string second = "Recovery check\nLeave the previous result intact.";
        var store = new FileObjectStore(Path.Combine(estate.Root, "objects"));
        string firstHash = store.Put(Encoding.UTF8.GetBytes(first));
        string secondHash = store.Put(Encoding.UTF8.GetBytes(second));
        RecordEnvelope result = RemoteDecisionSeed.Result(estate, JsonSerializer.Serialize(new[]
        {
            new { summary = "Cache check", hash = firstHash },
            new { summary = "Recovery check", hash = secondHash },
        }));
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, result);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                window.UpdateLayout();
                ItemsControl material = view.GetControl<ItemsControl>("DecisionMaterial");
                CheckEvidence("Cache check", firstHash, first);
                CheckEvidence("Recovery check", secondHash, second);
                Assert.Contains(material.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    block => block.Text?.Contains("No downstream effect is claimed.", StringComparison.Ordinal) == true);
                return true;

                void CheckEvidence(string title, string hash, string fullText)
                {
                    SelectableTextBlock contents = Assert.Single(material.GetVisualDescendants().OfType<SelectableTextBlock>(), block => block.Text == fullText);
                    var card = Assert.IsType<StackPanel>(contents.GetVisualParent());
                    Assert.Contains(card.Children.OfType<TextBlock>(), block => block.Text == "Evidence" && AutomationProperties.GetHeadingLevel(block) == 3);
                    Assert.Contains(card.Children.OfType<TextBlock>(), block => block.Text?.Contains(title, StringComparison.Ordinal) == true);
                    Assert.Contains(card.Children.OfType<SelectableTextBlock>(), block => block.Text == hash);
                }
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task ALongQuestionKeepsItsFullTextAndOnlyWholeCharactersInTheTitle()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        string prefix = new('Q', 198);
        string question = prefix + "e\u0301 with the rest of the question?";
        RecordEnvelope ask = estate.Add("ask", estate.BuilderId, JsonSerializer.Serialize(new
        {
            to = estate.OperatorId, question, recommendation = "Keep the limit.",
            consequence = "The work waits for this answer.", options = Options, state = "open",
        }), estate.Load().Current("work-order").Single().Reference);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            RemoteDecisionSeed.Ready(model, "Keep the limit.");
            Assert.Contains(question, model.DecisionQuestion, StringComparison.Ordinal);
            using JsonDocument preview = JsonDocument.Parse(model.DecisionPreview);
            Assert.Equal(prefix + "…", preview.RootElement.GetProperty("title").GetString());
            await model.SubmitDecisionCommand.ExecuteAsync();
            RecordEnvelope answer = Assert.Single(estate.Load().Current("decision"));
            Assert.Equal(prefix + "…", answer.Body.GetProperty("title").GetString());
            Assert.Equal(ask.ComputedHash, answer.Body.GetProperty("answer").GetProperty("hash").GetString());
            return true;
        });
    }
}
