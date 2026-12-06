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

    [Theory]
    [InlineData("work-order")]
    [InlineData("result")]
    public async Task TheExactSubjectCardNamesTheWorkKeyAndTitle(string linked)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = linked == "result"
            ? estate.Add("ask", estate.BuilderId, JsonSerializer.Serialize(new
            {
                to = estate.OperatorId, question = "Which limit should apply?", recommendation = "Keep the limit.",
                consequence = "The work waits for this answer.", options = Options, state = "open",
            }), RemoteDecisionSeed.Result(estate).Reference)
            : RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                await RemoteDecisionSeed.Open(model, ask);
                RemotePhoneLayoutTests.Settle(window);
                // The approved card names the work the ask belongs to, even when the ask is about that work's result.
                Assert.Equal(
                    [("Subject", "REMOTE-TEST · Shown on the phone"), ("Ask revision", ask.Id), ("Hash", ask.ComputedHash)],
                    model.DecisionSubjectFields.Take(3).Select(field => (field.Label, field.Value)));
                Assert.Single(view.GetControl<ScrollViewer>("DecisionScroll").GetVisualDescendants().OfType<SelectableTextBlock>(),
                    text => text.IsEffectivelyVisible && text.Text == "REMOTE-TEST · Shown on the phone");
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReviewEntryFocusStartsAtTheReviewHeading(bool isAsk)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope subject = isAsk ? RemoteDecisionSeed.Ask(estate) : RemoteDecisionSeed.Result(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            Action<Control>? prior = RemoteApp.FocusAccessibilityElement;
            Control? focused = null;
            RemoteApp.FocusAccessibilityElement = control => focused = control;
            try
            {
                await RemoteDecisionSeed.Open(model, subject);
                RemotePhoneLayoutTests.Settle(window);
                // Entry focuses the new screen's level-one heading, for an ask too. Its recommendation stays first in reading order.
                var question = view.GetControl<TextBlock>("DecisionQuestion");
                Assert.Equal(1, AutomationProperties.GetHeadingLevel(question));
                Assert.Same(question, focused);
                Assert.Same(question, window.FocusManager!.GetFocusedElement());
                if (isAsk)
                {
                    var recommendation = Assert.Single(view.GetControl<ScrollViewer>("DecisionScroll")
                        .GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Recommendation · Keep the limit.");
                    var peers = RemotePhoneLayoutTests.Peer(Assert.IsType<StackPanel>(question.Parent)).GetChildren()!;
                    Assert.Equal(RemotePhoneLayoutTests.Peer(recommendation), peers[0]);
                    Assert.Equal(RemotePhoneLayoutTests.Peer(question), peers[1]);
                }
                return true;
            }
            finally
            {
                RemoteApp.FocusAccessibilityElement = prior;
                window.Close();
            }
        });
    }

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
        RecordEnvelope review = estate.Add("review", estate.OperatorId,
            """{"independence":"operator","outcome":"findings","summary":"Reviewed the scratch cache check.","findings":[{"severity":"info","summary":"Production runs are outside the check."}]}""",
            result.Reference);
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
                CheckEvidence(material, "Evidence · Cache check", firstHash, first);
                CheckEvidence(material, "Evidence · Recovery check", secondHash, second);
                Assert.Contains(material.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    block => block.Text?.Contains("No downstream effect is claimed.", StringComparison.Ordinal) == true);

                TextBlock reviewHeading = Assert.Single(material.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "Review and finding");
                var reviewCard = Assert.IsType<StackPanel>(reviewHeading.GetVisualParent());
                AssertField(reviewCard, "Outcome", "findings");
                AssertField(reviewCard, "Independence", "operator");
                AssertField(reviewCard, "Summary", "Reviewed the scratch cache check.");
                AssertField(reviewCard, "Finding · info", "Production runs are outside the check.");
                AssertField(reviewCard, "Review revision", review.Id);
                AssertField(reviewCard, "Hash", review.ComputedHash);

                ScrollViewer scroll = view.GetControl<ScrollViewer>("DecisionScroll");
                Expander original = Assert.Single(scroll.GetVisualDescendants().OfType<Expander>(), expander => Equals(expander.Header, "Original draft material"));
                original.IsExpanded = true;
                RemotePhoneLayoutTests.Settle(window);
                ItemsControl originalMaterial = view.GetControl<ItemsControl>("OriginalDecisionMaterial");
                string[] headings = originalMaterial.GetVisualDescendants().OfType<TextBlock>()
                    .Where(block => block.IsEffectivelyVisible && AutomationProperties.GetHeadingLevel(block) == 3)
                    .Select(block => block.Text!).ToArray();
                Assert.Equal("Original result record", headings[0]);
                Assert.All(headings[..^2], heading => Assert.EndsWith(" record", heading, StringComparison.Ordinal));
                Assert.Equal(["Original evidence · Cache check", "Original evidence · Recovery check"], headings[^2..].Order(StringComparer.Ordinal));
                CheckEvidence(originalMaterial, "Original evidence · Cache check", firstHash, first);
                CheckEvidence(originalMaterial, "Original evidence · Recovery check", secondHash, second);
                return true;

                static void CheckEvidence(ItemsControl cards, string title, string hash, string fullText)
                {
                    SelectableTextBlock contents = Assert.Single(cards.GetVisualDescendants().OfType<SelectableTextBlock>(), block => block.Text == fullText);
                    var card = Assert.IsType<StackPanel>(contents.GetVisualParent());
                    TextBlock heading = Assert.Single(card.Children.OfType<TextBlock>(), block => AutomationProperties.GetHeadingLevel(block) == 3);
                    Assert.Equal(title, heading.Text);
                    Assert.Equal(title + ", heading level 3", RemotePhoneLayoutTests.Peer(heading).GetName());
                    AssertField(card, "Hash", hash);
                }

                static void AssertField(StackPanel card, string label, string value)
                {
                    TextBlock fieldLabel = Assert.Single(card.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == label);
                    StackPanel field = Assert.IsType<StackPanel>(fieldLabel.GetVisualParent());
                    Assert.Contains(field.Children.OfType<SelectableTextBlock>(), block => block.Text == value);
                }
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(false, "Evidence")]
    [InlineData(true, "Original evidence")]
    public void UnnamedAndRepeatedEvidenceTitlesHaveDistinctHeadings(bool original, string heading)
    {
        var decision = new RemoteDecisionReview("result", new("", "result", "result", "", true, default), "", [],
            [new("first", "First file") { Title = "Log" }, new("second", "Second file") { Title = "LOG" },
             new("third", "Third file"), new("fourth", "Fourth file")], [], []);

        Assert.Equal([$"{heading} 1 · Log", $"{heading} 2 · LOG", $"{heading} 3", $"{heading} 4"],
            RemoteDecisionReader.MaterialCards(decision, original).Select(card => card.Heading));
    }

    [Theory]
    [InlineData(false, "Evidence")]
    [InlineData(true, "Original evidence")]
    public void CanonicallyEquivalentEvidenceTitlesKeepDistinctHeadingsAndOriginalMaterial(bool original, string heading)
    {
        const string Composed = "Résumé";
        const string Decomposed = "Re\u0301sume\u0301";
        var decision = new RemoteDecisionReview("result", new("", "result", "result", "", true, default), "", [],
            [new("first", "First file") { Title = Composed }, new("second", "Second file") { Title = Decomposed }], [], []);

        Assert.Collection(RemoteDecisionReader.MaterialCards(decision, original),
            card =>
            {
                Assert.Equal($"{heading} 1 · {Composed}", card.Heading);
                Assert.Equal("first", card.Hash);
                Assert.Equal("First file", card.Text);
            },
            card =>
            {
                Assert.Equal($"{heading} 2 · {Decomposed}", card.Heading);
                Assert.Equal("second", card.Hash);
                Assert.Equal("Second file", card.Text);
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
