// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteContrastTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task TheConnectionHeaderPreservesItsContrastWhenExpandedOrPressed(bool dark, bool expanded)
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                Settle(window);
                var expander = Assert.Single(view.GetVisualDescendants().OfType<Expander>(),
                    disclosure => disclosure.Name == "ConnectionDisclosure" && disclosure.IsEffectivelyVisible);
                var header = Assert.Single(expander.GetVisualDescendants().OfType<RemoteDisclosureHeader>(),
                    disclosure => disclosure.Name == "PART_HeaderSite");
                var status = Assert.Single(header.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Name == "StatusText");
                var details = Assert.Single(header.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Name == "StatusDetails");
                var chevron = Assert.Single(header.GetVisualDescendants().OfType<Shape>(),
                    shape => shape.Classes.Contains("chevron"));
                var dot = Assert.Single(header.GetVisualDescendants().OfType<Ellipse>());
                expander.IsExpanded = expanded;
                Settle(window);
                CheckState("idle");
                Point center = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), window)!.Value;
                window.MouseMove(center);
                Settle(window);
                Assert.True(header.IsPointerOver);
                CheckState("pointer over");
                window.MouseDown(center, MouseButton.Left);
                Settle(window);
                Assert.True(header.IsPressed);
                CheckState("pressed");
                window.MouseUp(default, MouseButton.Left);
                return true;

                void CheckState(string interaction)
                {
                    Check(status.Foreground, status, 4.5, "status");
                    Check(details.Foreground, details, 4.5, "path and age");
                    Check(chevron.Stroke, chevron, 3, "chevron");
                    Check(dot.Fill, dot, 3, "connection indicator");

                    void Check(IBrush? brush, Visual element, double minimum, string name)
                    {
                        Color background = PaintedBackground(element);
                        Color foreground = Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
                        double ratio = Contrast(foreground, background);
                        Assert.True(ratio >= minimum,
                            $"{window.ActualThemeVariant} {name} contrasts {ratio:F2}:1 in the {interaction} state with expansion set to {expander.IsExpanded}.");
                    }
                }
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnExpandedCardDisclosureHasReadableTextAndIndicator(bool dark)
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(() =>
        {
            (Window window, RemoteView view) = RemoteFixtures.Show(new RemoteViewModel(connections));
            try
            {
                window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                var expander = view.GetControl<Expander>("SharedPhoneDisclosure");
                expander.IsExpanded = true;
                Settle(window);
                var label = Assert.Single(expander.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsEffectivelyVisible && text.Text == "Shared phone");
                var marker = Assert.Single(expander.GetVisualDescendants().OfType<Shape>(),
                    shape => shape.Classes.Contains("summary-marker"));
                double textContrast = Contrast(ColorOf(label.Foreground), PaintedBackground(label));
                Assert.True(textContrast >= 4.5, $"{window.ActualThemeVariant} card disclosure text contrasts {textContrast:F2}:1.");
                // The indicator sits beside the presenter rather than inside it.
                double indicatorContrast = Contrast(ColorOf(marker.Fill), PaintedBackground(marker));
                Assert.True(indicatorContrast >= 3, $"{window.ActualThemeVariant} disclosure indicator contrasts {indicatorContrast:F2}:1.");
                return Task.FromResult(true);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSelectedEstatePreservesContrastForItsAccountAndRuntime(bool dark)
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                Settle(window);
                var expander = Assert.Single(view.GetVisualDescendants().OfType<Expander>(),
                    disclosure => disclosure.Name == "ConnectionDisclosure" && disclosure.IsEffectivelyVisible);
                expander.IsExpanded = true;
                Settle(window);
                var picker = Assert.Single(expander.GetVisualDescendants().OfType<ComboBox>(), control => control.IsEffectivelyVisible);
                picker.IsDropDownOpen = true;
                Settle(window);
                var popup = Assert.Single(picker.GetVisualDescendants().OfType<Popup>());
                var row = Assert.Single(popup.Child!.GetVisualDescendants().OfType<ComboBoxItem>(), item => item.IsSelected);
                TextBlock[] label = row.GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(text.Text)).ToArray();
                Assert.Equal(2, label.Length);
                Assert.All(label, text =>
                {
                    double ratio = Contrast(ColorOf(text.Foreground), PaintedBackground(text));
                    Assert.True(ratio >= 4.5, $"{window.ActualThemeVariant} selected estate text contrasts {ratio:F2}:1.");
                });
                var marker = Assert.Single(row.GetVisualDescendants().OfType<ContentPresenter>());
                Assert.Equal(new Thickness(4, 0, 0, 0), marker.BorderThickness);
                Color stroke = ColorOf(marker.BorderBrush);
                Assert.True(Contrast(stroke, PaintedBackground(label[0])) >= 3);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectedInPageRowsKeepTheirDetailsReadable(bool dark)
    {
        await fixture.UiAsync(() =>
        {
            var detail = new TextBlock { Text = "Device identity", Classes = { "muted" } };
            var row = new ListBoxItem { Content = detail };
            var list = new RemoteListBox { Items = { row }, Classes = { "in-page" }, SelectedIndex = 0 };
            var window = new Window { Content = list, RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
            window.Show();
            try
            {
                Settle(window);
                Assert.True(row.IsSelected);
                double ratio = Contrast(ColorOf(detail.Foreground), PaintedBackground(detail));
                Assert.True(ratio >= 4.5, $"{window.ActualThemeVariant} selected row details contrast {ratio:F2}:1.");
                return Task.FromResult(true);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckedIndicatorsKeepTheirContrastDuringAnInteraction(bool dark)
    {
        await fixture.UiAsync(() =>
        {
            var check = new RemoteCheckBox { Content = "Confirm", IsChecked = true };
            var radio = new RemoteAnswerRadioButton { Content = "Answer", IsChecked = true };
            var window = new Window
            {
                Content = new StackPanel { Children = { check, radio } },
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
            };
            window.Show();
            try
            {
                Settle(window);
                var box = Assert.Single(check.GetVisualDescendants().OfType<Border>(), part => part.Name == "NormalRectangle");
                var circle = Assert.Single(radio.GetVisualDescendants().OfType<Shape>(), part => part.Name == "CheckOuterEllipse");
                (ToggleButton Control, Func<IBrush?> Fill)[] parts = [(check, () => box.Background), (radio, () => circle.Fill)];
                Assert.All(parts, part =>
                {
                    var glyph = Assert.Single(part.Control.GetVisualDescendants().OfType<Shape>(), p => p.Name == "CheckGlyph");
                    Point point = part.Control.TranslatePoint(new Point(20, 20), window)!.Value;
                    window.MouseMove(point);
                    Settle(window);
                    Assert.True(part.Control.IsPointerOver);
                    CheckIndicator();
                    window.MouseDown(point, MouseButton.Left);
                    Settle(window);
                    Assert.True(part.Control.IsPressed);
                    CheckIndicator();
                    window.MouseUp(default, MouseButton.Left);

                    void CheckIndicator()
                    {
                        double ratio = Contrast(ColorOf(glyph.Fill), ColorOf(part.Fill()));
                        Assert.True(ratio >= 3,
                            $"{window.ActualThemeVariant} {part.Control.Content} indicator contrasts {ratio:F2}:1.");
                    }
                });
                return Task.FromResult(true);
            }
            finally { window.Close(); }
        });
    }

    private static Color ColorOf(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static Color PaintedBackground(Visual element)
    {
        // A template presenter can paint over its control's own background in an active state.
        ThemeVariant theme = ((Control)element).ActualThemeVariant;
        Assert.True(Application.Current!.TryGetResource("BrandSurface", theme, out object? canvas));
        Color background = ColorOf(Assert.IsAssignableFrom<IBrush>(canvas));
        foreach (Visual ancestor in element.GetVisualAncestors().Reverse())
        {
            IBrush? brush = ancestor switch
            {
                ContentPresenter presenter => presenter.Background,
                Border border => border.Background,
                RemoteView view => view.Background,
                Panel panel => panel.Background,
                _ => null,
            };
            if (brush is ISolidColorBrush solid)
            {
                if (solid.Color.A == byte.MaxValue && solid.Opacity == 1)
                    background = solid.Color;
                else if (background.A == byte.MaxValue && solid.Color.A != 0)
                    background = Blend(solid, background);
            }
        }
        Assert.Equal(byte.MaxValue, background.A);
        return background;

        static Color Blend(ISolidColorBrush brush, Color backdrop)
        {
            Color color = brush.Color;
            double alpha = color.A / 255.0 * brush.Opacity;
            return Color.FromRgb(
                (byte)Math.Round(color.R * alpha + backdrop.R * (1 - alpha)),
                (byte)Math.Round(color.G * alpha + backdrop.G * (1 - alpha)),
                (byte)Math.Round(color.B * alpha + backdrop.B * (1 - alpha)));
        }
    }
}
