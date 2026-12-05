// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Objects;

namespace Vericairn.Remote.Tests;

public sealed class RemotePhoneLayoutTests(HeadlessFixture fixture)
{
    private static readonly string[] Options = ["Change the limit.", "Keep the limit."];
    [Fact]
    public async Task ALongMultilineEstateNameFitsTheHeaderAndStaysReadableInConnectionDetails()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        string name = new string('W', 55) + "\n" + string.Concat(Enumerable.Repeat("Remote\n", 20)) + "Estate";
        await fixture.UiAsync(async () =>
        {
            var clock = new InspectionClock();
            await RemoteInspectionSeed.Pair(connections, clock);
            connections.Kept[0] = connections.Kept[0] with { EstateName = name };
            var model = new RemoteViewModel(connections, clock);
            await model.RefreshCommand.ExecuteAsync();
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                window.Width = 360;
                window.Height = 640;
                Settle(window);

                var header = view.GetControl<TextBlock>("HeaderEstateName");
                Assert.True(header.TextLayout.TextLines.Count > 1);
                Assert.Equal(name + ", heading level 1", Peer(header).GetName());
                AssertWrapped(header);

                model.SelectedArea = 3;
                Settle(window);
                var details = view.GetControl<TextBlock>("ConnectionEstateName");
                Assert.True(details.IsEffectivelyVisible);
                Assert.Equal(name, details.Text);
                Assert.Contains(details.GetVisualAncestors(), ancestor => ancestor is ScrollViewer);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task WorkHasOneBoundedScrollAndPreferencesContainTheSettings()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                model.SelectedArea = 1;
                window.Width = 360;
                window.Height = 640;
                Settle(window);
                Assert.Empty(view.GetVisualDescendants().OfType<TabControl>());
                var work = view.GetControl<ScrollViewer>("WorkScroll");
                Assert.DoesNotContain(work.GetVisualDescendants().OfType<ScrollViewer>(), scroll => scroll.IsEffectivelyVisible);

                Assert.True(work.Viewport.Height > view.Bounds.Height / 2,
                    $"Work has {work.Viewport.Height} of {view.Bounds.Height} dp.");
                var open = Assert.Single(work.GetVisualDescendants().OfType<Button>(),
                    button => Equals(button.Content, "Open work"));
                open.BringIntoView();
                Settle(window);
                AssertInViewport(open, work);
                Assert.DoesNotContain(view.GetVisualDescendants().OfType<Expander>(),
                    expander => Equals(expander.Header, "Communication") && expander.IsEffectivelyVisible);

                model.SelectedArea = 5;
                Settle(window);
                var preferences = view.GetControl<ScrollViewer>("PreferencesScroll");
                Assert.Contains(preferences.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsEffectivelyVisible && text.Text == "Notifications" && Peer(text).GetHeadingLevel() >= 1);
                string[] headers = ["Communication", "Preferences and access"];
                foreach (string header in headers)
                {
                    var expander = Assert.Single(preferences.GetVisualDescendants().OfType<Expander>(),
                        expander => Equals(expander.Header, header));
                    Assert.True(expander.IsEffectivelyVisible);
                    var toggle = Assert.Single(expander.GetVisualDescendants().OfType<ToggleButton>());
                    Assert.True(toggle.Bounds.Width >= 48 && toggle.Bounds.Height >= 48);
                }

                return true;
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(412, 915, 1, false)]
    [InlineData(412, 915, 2, false)]
    [InlineData(393, 852, 1, false)]
    [InlineData(393, 852, 2, false)]
    [InlineData(412, 915, 1, true)]
    [InlineData(412, 915, 2, true)]
    [InlineData(393, 852, 1, true)]
    [InlineData(393, 852, 2, true)]
    public async Task TheDecisionColumnKeepsFullTextAndMinimumTouchTargets(double width, double height, double scale, bool dark)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        string evidence = "Observed " + new string('W', 140) + "\nRebuild from the original inputs.";
        string digest = new FileObjectStore(Path.Combine(estate.Root, "objects")).Put(Encoding.UTF8.GetBytes(evidence));
        RecordEnvelope result = RemoteDecisionSeed.Result(estate,
            JsonSerializer.Serialize(new[] { new { summary = "Independent check", hash = digest } }));
        RecordEnvelope ask = estate.Add("ask", estate.BuilderId, JsonSerializer.Serialize(new
        {
            to = estate.OperatorId, question = "Which limit should apply?", recommendation = "Keep the limit.",
            consequence = "The work waits for this answer.", options = Options, state = "open",
        }), result.Reference);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            RemoteDecisionSeed.Ready(model, "Keep the limit.");
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                RemoteApp.ApplyTextScale(Application.Current!.Resources, scale);
                window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                window.Width = width;
                window.Height = height;
                Settle(window);

                var scroll = view.GetControl<ScrollViewer>("DecisionScroll");
                Assert.True(scroll.IsEffectivelyVisible);
                Assert.InRange(scroll.Bounds.Height, height / 2, height);
                Assert.Equal(0, scroll.ScrollBarMaximum.X);
                var content = scroll.GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(text.Text)).ToArray();
                Assert.Contains(content, text => text.Text!.Contains(ask.ComputedHash, StringComparison.Ordinal));
                Assert.All(content.Where(text => text.Text!.Contains(ask.ComputedHash, StringComparison.Ordinal)),
                    text => Assert.True(text.TextLayout.TextLines.Count > 1, text.Text));
                var fullEvidence = Assert.Single(content.OfType<SelectableTextBlock>(), text => text.Text == evidence);
                Assert.True(fullEvidence.TextLayout.TextLines.Count > 2);
                var fullHash = Assert.Single(content.OfType<SelectableTextBlock>(), text => text.Text == digest);
                Assert.True(fullHash.TextLayout.TextLines.Count > 1);
                Assert.All(content, AssertWrapped);
                AssertTouchTargets(scroll);
                Assert.All(scroll.GetVisualDescendants().OfType<RadioButton>().Where(button => button.IsEffectivelyVisible),
                    choice => Assert.True(choice.Bounds.Width >= 48 && choice.Bounds.Height >= 48));
                var actions = view.GetControl<Panel>("DecisionActions");
                Assert.Equal(5, actions.Children.Count);
                double cellWidth = scale == 1 ? (actions.Bounds.Width - 8) / 2 : actions.Bounds.Width;
                Assert.All(actions.Children, action => Assert.InRange(action.Bounds.Width, cellWidth - 1, cellWidth + 1));
                Assert.Equal(scale == 1, actions.Children[0].Bounds.Y == actions.Children[1].Bounds.Y);

                var sign = view.GetControl<Button>("SignDecision");
                sign.BringIntoView();
                Settle(window);
                AssertInViewport(sign, scroll);
                Assert.Equal(AutomationControlType.Button, Peer(sign).GetAutomationControlType());
                Assert.Contains("Sign and submit", Peer(sign).GetName(), StringComparison.OrdinalIgnoreCase);
                var review = Assert.Single(scroll.GetVisualDescendants().OfType<CheckBox>(), check => check.IsEffectivelyVisible);
                Assert.Equal(AutomationControlType.CheckBox, Peer(review).GetAutomationControlType());
                Assert.True(review.IsChecked);
                var indicator = review.GetVisualDescendants().OfType<Control>().ToArray();
                var checkGlyph = Assert.Single(indicator.OfType<Avalonia.Controls.Shapes.Path>(), shape => shape.Name == "CheckGlyph");
                var checkBox = Assert.Single(indicator.OfType<Border>(), border => border.Name == "NormalRectangle");
                Color checkmark = Assert.IsAssignableFrom<ISolidColorBrush>(checkGlyph.Fill).Color;
                Color fill = Assert.IsAssignableFrom<ISolidColorBrush>(checkBox.Background).Color;
                double contrast = Contrast(checkmark, fill);
                Assert.True(contrast >= 3, $"The checked indicator contrasts {contrast:F2}:1 with its fill.");
                var selectedAnswer = Assert.Single(scroll.GetVisualDescendants().OfType<RadioButton>(),
                    choice => choice.IsEffectivelyVisible && choice.IsChecked == true);
                var radioParts = selectedAnswer.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Shape>().ToArray();
                var radioGlyph = Assert.Single(radioParts, part => part.Name == "CheckGlyph");
                var radioCircle = Assert.Single(radioParts, part => part.Name == "CheckOuterEllipse");
                Color dot = Assert.IsAssignableFrom<ISolidColorBrush>(radioGlyph.Fill).Color;
                Color circle = Assert.IsAssignableFrom<ISolidColorBrush>(radioCircle.Fill).Color;
                double radioContrast = Contrast(dot, circle);
                Assert.True(radioContrast >= 3, $"The selected answer indicator contrasts {radioContrast:F2}:1 with its fill.");
                return true;
            }
            finally
            {
                window.Close();
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 1);
            }
        });
    }

    [Fact]
    public async Task EveryMultilineEditorKeepsItsLabelAndValueAndGrowsInsideItsPageScroll()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 5;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 2);
                window.Width = 393;
                window.Height = 852;
                string statement = string.Join('\n', Enumerable.Range(1, 20)
                    .Select(line => $"Check {line}: Keep the existing limit for review."));
                HashSet<TextBox> exercised = [];
                List<string> failures = [];
                var access = Assert.Single(view.GetLogicalDescendants().OfType<Expander>(),
                    expander => Equals(expander.Header, "Preferences and access"));
                access.IsExpanded = true;
                CheckEditors("PreferencesScroll");
                Assert.Equal(statement, model.AccessChange);

                await RemoteDecisionSeed.Open(model, ask);
                CheckEditors("DecisionScroll");
                Assert.Equal(statement, model.DecisionStatement);

                await model.ComposeDecisionHandoffCommand.ExecuteAsync();
                Assert.Equal(statement, model.HandoffDraft);
                CheckEditors("HandoffFormScroll");
                Assert.Equal(statement, model.HandoffDraft);
                Assert.All(view.GetLogicalDescendants().OfType<TextBox>().Where(editor => editor.AcceptsReturn),
                    editor => Assert.Contains(editor, exercised));
                Assert.Empty(failures);
                return true;

                void CheckEditors(string pageName)
                {
                    Settle(window);
                    var page = view.GetControl<ScrollViewer>(pageName);
                    Assert.True(page.IsEffectivelyVisible);
                    TextBox[] editors = page.GetVisualDescendants().OfType<TextBox>()
                        .Where(editor => editor.AcceptsReturn && editor.IsEffectivelyVisible).ToArray();
                    Assert.NotEmpty(editors);
                    foreach (TextBox editor in editors)
                    {
                        Assert.True(exercised.Add(editor));
                        editor.Text = "";
                        Settle(window);
                        double initialHeight = editor.Bounds.Height;
                        double initialPageExtent = page.Extent.Height;

                        var talkBack = Peer(editor);
                        var talkBackValue = Assert.IsAssignableFrom<IValueProvider>(talkBack.GetProvider<IValueProvider>());
                        talkBackValue.SetValue(statement);
                        Settle(window);
                        var label = Assert.IsType<TextBlock>(AutomationProperties.GetLabeledBy(editor));
                        Assert.True(label.IsEffectivelyVisible);
                        Assert.Equal(label.Text, talkBack.GetLabeledBy()?.GetName());
                        Assert.Equal("android.widget.EditText", talkBack.GetClassName());
                        Assert.Equal(AutomationControlType.Edit, talkBack.GetAutomationControlType());
                        Assert.Equal(statement, talkBackValue.Value);
                        var inner = Assert.Single(editor.GetVisualDescendants().OfType<ScrollViewer>());
                        double growth = editor.Bounds.Height - initialHeight;
                        if (growth <= 160 || inner.Extent.Height > inner.Viewport.Height + 1 ||
                            inner.ScrollBarMaximum.Y != 0 || page.Extent.Height + 1 < initialPageExtent + growth)
                            failures.Add($"{Peer(editor).GetName()} grew by {growth} dp. Its editor shows " +
                                $"{inner.Viewport.Height} of {inner.Extent.Height} dp with a {inner.ScrollBarMaximum.Y} dp scroll range. " +
                                $"Its page grew by {page.Extent.Height - initialPageExtent} dp.");

                        var voiceOver = Assert.IsType<RemoteTextBox>(editor).CreateBridgePeer(voiceOver: true);
                        Assert.Contains(label.Text!, voiceOver.GetName(), StringComparison.Ordinal);
                        Assert.Equal(AutomationControlType.Edit, voiceOver.GetAutomationControlType());
                        Assert.Equal("Multi-line text field", voiceOver.GetHelpText());
                        var voiceOverValue = Assert.IsAssignableFrom<IValueProvider>(voiceOver.GetProvider<IValueProvider>());
                        Assert.Equal(statement, voiceOverValue.Value);
                        Assert.IsAssignableFrom<IInvokeProvider>(voiceOver.GetProvider<IInvokeProvider>()).Invoke();
                        Assert.True(editor.IsFocused);

                        editor.SetCurrentValue(TextBox.IsEnabledProperty, false);
                        talkBackValue.SetValue("Disabled");
                        voiceOverValue.SetValue("Disabled");
                        Assert.Equal(statement, editor.Text);
                        editor.SetCurrentValue(TextBox.IsEnabledProperty, true);
                        editor.SetCurrentValue(TextBox.IsReadOnlyProperty, true);
                        talkBackValue.SetValue("Read-only");
                        voiceOverValue.SetValue("Read-only");
                        Assert.Equal(statement, editor.Text);
                        editor.SetCurrentValue(TextBox.IsReadOnlyProperty, false);
                    }
                }
            }
            finally
            {
                window.Close();
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 1);
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThePaletteMeetsContrastForTextAndMeaningfulControlIndicators(bool dark)
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(() =>
        {
            ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            (string Foreground, string Background, double Minimum)[] pairs =
            [
                ("BrandText", "BrandSurface", 4.5),
                ("BrandText", "BrandSurfaceRaised", 4.5),
                ("BrandText", "RemoteRaised", 4.5),
                ("BrandTextMuted", "BrandSurface", 4.5),
                ("BrandTextMuted", "BrandSurfaceRaised", 4.5),
                ("BrandTextMuted", "RemoteRaised", 4.5),
                ("BrandText", "RemoteSelection", 4.5),
                ("BrandTextMuted", "RemoteSelection", 4.5),
                ("BrandAccent", "BrandSurface", 4.5),
                ("BrandAccentText", "BrandAccent", 4.5),
                ("BrandAttention", "BrandSurface", 4.5),
                ("BrandAttention", "BrandSurfaceRaised", 4.5),
                ("BrandAttention", "RemoteWarningSurface", 4.5),
                ("BrandAccent", "BrandSurfaceRaised", 3),
                ("BrandAccent", "RemoteRaised", 3),
                ("BrandAccent", "RemoteSelection", 3),
                ("BrandOutline", "BrandSurface", 3),
                ("BrandOutline", "BrandSurfaceRaised", 3),
                ("BrandOutline", "RemoteRaised", 3),
                ("BrandOutline", "RemoteSelection", 3),
                ("RemoteFocus", "BrandSurface", 3),
                ("RemoteFocus", "BrandSurfaceRaised", 3),
                ("RemoteFocus", "RemoteRaised", 3),
                ("RemoteFocus", "RemoteSelection", 3),
            ];
            foreach ((string foreground, string background, double minimum) in pairs)
            {
                double ratio = Contrast(Brush(foreground), Brush(background));
                Assert.True(ratio >= minimum, $"{theme} {foreground} on {background} contrasts {ratio:F2}:1; need {minimum}:1.");
            }

            (Window window, RemoteView view) = RemoteFixtures.Show(new RemoteViewModel(connections));
            try
            {
                window.RequestedThemeVariant = theme;
                Settle(window);
                var address = view.GetControl<TextBox>("AddressBox");
                var placeholderText = Assert.Single(address.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Text == address.PlaceholderText && text.IsEffectivelyVisible);
                Assert.Equal(1, placeholderText.Opacity);
                Color placeholder = Assert.IsAssignableFrom<ISolidColorBrush>(placeholderText.Foreground).Color;
                Color fill = Assert.IsAssignableFrom<ISolidColorBrush>(address.Background).Color;
                double ratio = Contrast(placeholder, fill);
                Assert.True(ratio >= 4.5, $"{theme} address placeholder contrasts {ratio:F2}:1; need 4.5:1.");
                return Task.FromResult(true);
            }
            finally { window.Close(); }

            Color Brush(string key)
            {
                Assert.True(Application.Current!.TryGetResource(key, theme, out object? value), $"{theme} has no {key} brush.");
                return Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
            }
        });
    }

    internal static void AssertTouchTargets(Visual root)
    {
        Control[] targets = root.GetVisualDescendants().OfType<Control>().Where(
            control => control.IsEffectivelyVisible &&
                       control is Button or CheckBox or ComboBox or ListBoxItem or TextBox &&
                       !control.GetVisualAncestors().Any(ancestor => ancestor is ComboBox or TextBox or ScrollBar)).ToArray();
        Assert.NotEmpty(targets);
        Assert.All(targets, control => Assert.True(control.Bounds.Width >= 48 && control.Bounds.Height >= 48,
            $"{control.GetType().Name} {Peer(control).GetName()} has {control.Bounds.Size} dp."));
    }

    internal static AutomationPeer Peer(Control control) =>
        Assert.IsAssignableFrom<AutomationPeer>(ControlAutomationPeer.CreatePeerForElement(control));

    internal static void Settle(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    internal static void AssertInViewport(Control control, ScrollViewer scroll)
    {
        double top = control.TranslatePoint(default, scroll)!.Value.Y;
        Assert.True(top >= -1 && top + control.Bounds.Height <= scroll.Viewport.Height + 1,
            $"{control.GetType().Name} {control.Name} at {top}–{top + control.Bounds.Height} dp in a {scroll.Viewport.Height} dp viewport.");
    }

    private static void AssertWrapped(TextBlock text)
    {
        string value = text.Text!;
        Assert.Equal(TextTrimming.None, text.TextTrimming);
        Assert.Equal(0, text.MaxLines);
        Assert.True(text.TextLayout.TextLines.Sum(line => line.Length) >= value.Length, $"Text was lost from {value}");
        Assert.All(text.TextLayout.TextLines, line => Assert.True(line.Width <= text.Bounds.Width + 1,
            $"Line in {value} is {line.Width} dp in a {text.Bounds.Width} dp column."));
        Assert.True(text.TextLayout.Height <= text.Bounds.Height + 1, $"Wrapped text was clipped in {value}");
    }

    internal static double Contrast(Color foreground, Color background)
    {
        double a = Luminance(foreground);
        double b = Luminance(background);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double Luminance(Color color)
    {
        Assert.Equal(byte.MaxValue, color.A);
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);

        static double Linear(byte channel)
        {
            double value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
    }
}
