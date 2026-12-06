// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Remote;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteCutReviewRouteTests(HeadlessFixture fixture)
{
    private const string Statement = "Keep the existing limit after reviewing the exact material.";

    [Theory]
    [InlineData("phone Back")]
    [InlineData("header Back")]
    [InlineData("Cancel")]
    [InlineData("drawer")]
    [InlineData("DataContext")]
    [InlineData("detach")]
    public async Task LeavingTheExactReviewCancelsPreparationAndResetsItsScroll(string exit)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true, RenderPreparedCut = RemoteCutReviewSeed.Render };
        int presenceRequests = 0;
        connections.BeforePresenceSignature = () => Interlocked.Increment(ref presenceRequests);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            RemoteDecisionSeed.Ready(model, Statement);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            Control? accessibilityFocus = null;
            Action<Control>? previous = RemoteApp.FocusAccessibilityElement;
            RemoteApp.FocusAccessibilityElement = target => accessibilityFocus = target;
            try
            {
                window.Width = 393;
                window.Height = 480;
                Settle(window);
                var decision = view.GetControl<ScrollViewer>("DecisionScroll");
                var choice = Assert.Single(decision.GetVisualDescendants().OfType<ComboBox>());
                var sign = view.GetControl<Button>("SignDecision");
                Assert.True(choice.Focus());
                sign.BringIntoView();
                Settle(window);
                double decisionOffset = decision.Offset.Y;
                Assert.True(decisionOffset > 0);
                Assert.Same(choice, window.FocusManager!.GetFocusedElement());

                Task finished = WaitForModelChange(model, nameof(model.Busy), () => !model.Busy);
                await OpenThroughSignActionAsync(model, window, sign);
                var cut = view.GetControl<ScrollViewer>("CutReviewScroll");
                Assert.True(cut.IsEffectivelyVisible);
                Assert.False(decision.IsEffectivelyVisible);
                Assert.Equal("Back to Decision review", Peer(view.GetControl<Button>("BackButton")).GetName());
                Assert.Equal("Cancel, back to Decision review", Peer(view.GetControl<Button>("CancelCutReviewAction")).GetName());
                var heading = view.GetControl<TextBlock>("CutReviewHeading");
                Assert.Same(heading, accessibilityFocus);
                Assert.Same(heading, window.FocusManager.GetFocusedElement());
                Assert.Equal(0, cut.Offset.Y);
                cut.Offset = new Vector(0, cut.ScrollBarMaximum.Y);
                Settle(window);
                Assert.True(cut.Offset.Y > 0);

                switch (exit)
                {
                    case "phone Back":
                        var back = new RoutedEventArgs(TopLevel.BackRequestedEvent);
                        window.RaiseEvent(back);
                        Assert.True(back.Handled);
                        break;
                    case "header Back":
                        await RemoteDrawerTests.Tap(window, view.GetControl<Button>("BackButton"));
                        break;
                    case "Cancel":
                        await RemoteDrawerTests.Tap(window, view.GetControl<Button>("CancelCutReviewAction"));
                        break;
                    case "drawer":
                        await RemoteDrawerTests.Tap(window, view.GetControl<Button>("CutReviewMenuButton"));
                        var drawer = view.GetControl<ListBox>("DrawerAreas");
                        var work = Assert.Single(drawer.GetVisualDescendants().OfType<ListBoxItem>(),
                            row => Peer(row).GetName() == "Work");
                        Assert.True(model.HasCutReview);
                        Assert.True(work.IsEffectivelyEnabled);
                        await RemoteDrawerTests.Tap(window, work);
                        break;
                    case "DataContext":
                        var replacement = new RemoteViewModel(connections, new InspectionClock());
                        view.DataContext = replacement;
                        Assert.Same(replacement, view.DataContext);
                        break;
                    case "detach":
                        window.Content = null;
                        break;
                }

                Assert.False(model.HasCutReview);
                await finished.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Settle(window);
                Assert.Empty(model.CutReviewText);
                Assert.False(cut.IsEffectivelyVisible && TopLevel.GetTopLevel(cut) is not null);
                Assert.Equal(default, cut.Offset);
                Assert.False(model.ConfirmCutReviewCommand.CanExecute(null));
                Assert.Equal(0, Volatile.Read(ref presenceRequests));
                Assert.Equal(0, connections.SignedWrites);

                if (exit is "phone Back" or "header Back" or "Cancel")
                {
                    Assert.True(decision.IsEffectivelyVisible);
                    Assert.Equal(ask.Id, model.Decision!.Review.Subject.Id);
                    Assert.Equal(Statement, model.DecisionStatement);
                    Assert.Equal("draft", model.Decision.State);
                    Assert.False(model.MaterialReviewed);
                    const string reset = "The exact approval was closed before confirmation. Review the retained draft and confirm again before signing.";
                    var checkbox = view.GetControl<CheckBox>("DecisionConfirmation");
                    Assert.False(checkbox.IsChecked);
                    var card = Assert.IsType<Border>(checkbox.GetVisualParent());
                    var form = Assert.IsAssignableFrom<Panel>(card.GetVisualParent());
                    var reason = Assert.IsType<TextBlock>(form.Children[form.Children.IndexOf(card) + 1]);
                    Assert.True(reason.IsEffectivelyVisible);
                    Assert.Equal(reset, reason.Text);
                    Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(reason));
                    var signingRow = view.GetControl<Control>("DecisionSigningRow");
                    Assert.Same(sign, accessibilityFocus);
                    Assert.Same(signingRow, window.FocusManager.GetFocusedElement());
                    Assert.InRange(decision.Offset.Y, decisionOffset - 1, decisionOffset + 1);
                    var outcome = view.GetControl<TextBlock>("DecisionOutcome");
                    Assert.True(outcome.IsEffectivelyVisible);
                    Assert.StartsWith("Nothing was signed or sent:", outcome.Text, StringComparison.Ordinal);
                    Assert.Contains(outcome.GetVisualAncestors(), ancestor => ReferenceEquals(ancestor, signingRow));
                }
                else if (exit == "drawer")
                {
                    Assert.True(view.GetControl<ScrollViewer>("WorkScroll").IsEffectivelyVisible);
                    Assert.False(decision.IsEffectivelyVisible);
                }

                return true;
            }
            finally
            {
                RemoteApp.FocusAccessibilityElement = previous;
                model.CancelCutReview();
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData(393, 852, true, null, null)]
    [InlineData(412, 915, false, null, null)]
    [InlineData(393, 852, false, "approval.txt", "approval.txt")]
    [InlineData(393, 852, false, "Résumé.txt", "Re\u0301sume\u0301.txt")]
    public async Task OnlyTheExactReviewActionStartsPresenceAfterTheCompleteView(
        int width, int height, bool dark, string? firstTitle, string? secondTitle)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        JsonElement rendering = default;
        using var connections = new FakeConnections(estate.Root)
        {
            EnableSignedWrites = true,
            RenderPreparedCut = draft => rendering = RemoteCutReviewSeed.Render(draft, ask, firstTitle, secondTitle),
        };
        int presenceRequests = 0;
        connections.BeforePresenceSignature = () => Interlocked.Increment(ref presenceRequests);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            RemoteDecisionSeed.Ready(model, Statement);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 2);
                window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                window.Width = width;
                window.Height = height;
                Settle(window);
                var sign = view.GetControl<Button>("SignDecision");
                sign.BringIntoView();
                Settle(window);
                int signatures = connections.PresenceKeys.Signatures;
                Assert.False(model.ConfirmCutReviewCommand.CanExecute(null));
                Task finished = WaitForModelChange(model, nameof(model.Busy), () => !model.Busy);
                await OpenThroughSignActionAsync(model, window, sign);

                var review = view.GetControl<ScrollViewer>("CutReviewScroll");
                var heading = view.GetControl<TextBlock>("CutReviewHeading");

                var destination = view.GetControl<ItemsControl>("CutReviewDestination");
                var fields = destination.GetVisualDescendants().OfType<StackPanel>()
                    .Where(panel => panel.Children is [TextBlock, SelectableTextBlock])
                    .ToDictionary(panel => ((TextBlock)panel.Children[0]).Text!, panel => ((SelectableTextBlock)panel.Children[1]).Text);
                var selected = model.Selected!;
                var connection = selected.Connection;
                Assert.Equal(selected.Name, fields["Estate"]);
                Assert.Equal(connection.Estate, fields["Estate ID"]);
                Assert.Equal(RuntimeIdentityScheme.Fingerprint(connection.Identity), fields["Runtime fingerprint"]);
                Assert.Equal(connection.PrincipalName ?? connection.Principal, fields["Acting as"]);
                Assert.Equal(connection.Principal, fields["Account ID"]);
                Assert.Equal(connection.Device, fields["Phone device"]);
                Assert.Equal(connection.PresenceDevice, fields["Presence key"]);
                var material = view.GetControl<SelectableTextBlock>("CutReviewMaterial");
                var confirm = view.GetControl<Button>("ConfirmCutReviewAction");
                var cancel = view.GetControl<Button>("CancelCutReviewAction");
                Assert.False(sign.IsEffectivelyVisible);
                Assert.True(review.IsEffectivelyVisible);
                Assert.Equal(1, Peer(heading).GetHeadingLevel());
                Assert.True(material.IsEffectivelyVisible);
                Assert.Equal(CanonicalJson.SerializePretty(rendering).Replace("\u200B", "\\u200b", StringComparison.Ordinal), material.Text);
                Assert.True(material.TextLayout.TextLines.Sum(line => line.Length) >= material.Text!.Length);
                Assert.All(material.TextLayout.TextLines, line => Assert.True(line.Width <= material.Bounds.Width + 1));
                var materials = view.GetControl<ItemsControl>("CutReviewMaterials");
                var sections = materials.GetVisualDescendants().OfType<RemoteHeading>().ToArray();
                string[] evidenceHeadings = firstTitle is not null
                    ? [$"Evidence 1 · {firstTitle}", $"Evidence 2 · {secondTitle}"]
                    : ["Evidence · approval.txt", "Evidence · review-notes.txt"];
                Assert.Equal(["Proposed record", .. evidenceHeadings, "Ask record"], sections.Select(section => section.Text));
                Assert.All(sections, section => Assert.Equal(3, Peer(section).GetHeadingLevel()));
                var evidenceFiles = rendering.GetProperty("files");
                for (int index = 0; index < evidenceFiles.GetArrayLength(); index++)
                {
                    JsonElement file = evidenceFiles[index];
                    var item = Assert.Single(sections, section => section.Text == evidenceHeadings[index]);
                    Assert.Equal(evidenceHeadings[index] + ", heading level 3", Peer(item).GetName());
                    var card = item.GetVisualAncestors().OfType<Border>().First();
                    var content = card.GetVisualDescendants().OfType<SelectableTextBlock>().ToArray();
                    Assert.Contains(content, block => block.Text == file.GetProperty("hash").GetString());
                    string readable = file.GetProperty("text").GetString()!.Replace("\u200B", "\\u200b", StringComparison.Ordinal);
                    var evidence = Assert.Single(content, block => block.Text == readable);
                    Assert.True(evidence.IsEffectivelyVisible);
                    Assert.Contains('\n', evidence.Text!);
                    Assert.All(evidence.TextLayout.TextLines, line => Assert.True(line.Width <= evidence.Bounds.Width + 1));
                }
                var askCard = sections[^1].GetVisualAncestors().OfType<Border>().First();
                Assert.Contains(askCard.GetVisualDescendants().OfType<SelectableTextBlock>(), block => block.Text == ask.ComputedHash);
                var materialCard = material.GetVisualAncestors().OfType<Border>().First(border => border.Background is ISolidColorBrush);
                Color foreground = Assert.IsAssignableFrom<ISolidColorBrush>(material.Foreground).Color;
                Color background = Assert.IsAssignableFrom<ISolidColorBrush>(materialCard.Background).Color;
                Assert.True(Contrast(foreground, background) >= 4.5);
                Assert.InRange(review.Bounds.Height, height / 2, height);
                Assert.Equal(0, review.ScrollBarMaximum.X);
                Assert.Same(review, Assert.Single(view.GetVisualDescendants().OfType<ScrollViewer>(),
                    scroll => scroll.IsEffectivelyVisible));
                AssertTouchTargets(review);
                Assert.Equal(AutomationControlType.Button, Peer(confirm).GetAutomationControlType());
                Assert.Equal(AutomationControlType.Button, Peer(cancel).GetAutomationControlType());
                Assert.StartsWith("Confirm and sign", Peer(confirm).GetName(), StringComparison.OrdinalIgnoreCase);
                Assert.StartsWith("Cancel", Peer(cancel).GetName(), StringComparison.OrdinalIgnoreCase);
                Assert.Equal(0, Volatile.Read(ref presenceRequests));
                Assert.Equal(signatures, connections.PresenceKeys.Signatures);
                Assert.Equal(0, connections.SignedWrites);
                Assert.True(model.ConfirmCutReviewCommand.CanExecute(null));

                confirm.BringIntoView();
                Settle(window);
                AssertInViewport(confirm, review);
                await RemoteDrawerTests.Tap(window, confirm);
                await finished.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);

                Assert.Equal(1, Volatile.Read(ref presenceRequests));
                Assert.Equal(signatures + 1, connections.PresenceKeys.Signatures);
                Assert.Equal(1, connections.SignedWrites);
                Assert.False(model.HasCutReview);
                Assert.Equal("completed", model.Decision!.State);
                return true;
            }
            finally
            {
                model.CancelCutReview();
                window.Close();
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 1);
            }
        });
    }

    private static async Task OpenThroughSignActionAsync(RemoteViewModel model, Window window, Button sign)
    {
        Task entered = WaitForModelChange(model, nameof(model.HasCutReview), () => model.HasCutReview);
        Assert.True(sign.IsEffectivelyEnabled);
        Assert.IsAssignableFrom<IInvokeProvider>(Peer(sign)).Invoke();
        await entered.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        Assert.True(model.HasCutReview, model.DecisionMessage);
        Settle(window);
    }

    private static Task WaitForModelChange(RemoteViewModel model, string property, Func<bool> condition)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.PropertyChanged += Changed;
        return reached.Task;

        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName != property || !condition()) return;
            model.PropertyChanged -= Changed;
            reached.TrySetResult();
        }
    }
}

internal static class RemoteCutReviewSeed
{
    private const string Material = """
        Scope: Compare two clean scratch builds with the same source and inputs. Verify the cache only inside the scratch estate.
        Observation: Both builds passed. The cache path reused the independent outputs. Shared and production builds were outside this check.
        Limits: The build comparison provides no release evidence. Retain the original receipt with the reviewed record.
        Recovery: Turn the cache off and rebuild cleanly from the same inputs before comparing the results again.
        """;

    internal static JsonElement Render(RecordDraft draft) => Render(draft, null);

    internal static JsonElement Render(RecordDraft draft, RecordEnvelope? ask, string? firstTitle = null, string? secondTitle = null)
    {
        const string Notes = "Evidence includes the original scope.\nCheck the formatting here\u200B before signing.";
        return JsonSerializer.SerializeToElement(new
        {
            format = "vericairn.cut-rendering/1",
            cut = new { draft.Type, draft.By, draft.Subject, draft.Supersedes, draft.Body },
            files = new[]
            {
                new { name = firstTitle ?? "approval.txt", hash = ContentHash.Sha256(Encoding.UTF8.GetBytes(Material)), text = Material },
                new { name = secondTitle ?? "review-notes.txt", hash = ContentHash.Sha256(Encoding.UTF8.GetBytes(Notes)), text = Notes },
            },
            records = ask is null ? [] : new[] { new { ask.Type, ask.Id, hash = ask.ComputedHash, ask.Body } },
        }, ProtocolJson.Options);
    }
}
