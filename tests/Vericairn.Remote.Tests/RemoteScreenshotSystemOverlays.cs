// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace Vericairn.Remote.Tests;

// The compositor captures the shared view. These noninteractive previews stand in for the OS-owned surfaces.
internal static class RemoteScreenshotSystemOverlays
{
    internal static Border Permission(Window window, bool ios)
    {
        IBrush surface = Brush(window, "BrandSurfaceRaised");
        IBrush divider = Brush(window, "RemoteDivider");
        IBrush accent = Brush(window, "BrandAccent");
        string title = ios ? "“Remote” Would Like to Send You Notifications" : "Allow Remote to send you notifications?";
        var content = new StackPanel { Spacing = 10 };
        if (!ios)
        {
            content.Children.Add(new Avalonia.Controls.Shapes.Path
            {
                Data = RemoteIcons.Attention, Width = 22, Height = 22, Stretch = Stretch.Uniform,
                Stroke = accent, StrokeThickness = 1.8, HorizontalAlignment = HorizontalAlignment.Center,
            });
        }
        content.Children.Add(Text(title, Brush(window, "BrandText"), 18, FontWeight.Bold));
        if (ios)
            content.Children.Add(Text("Notifications may include alerts, sounds, and icon badges. These can be configured in Settings.",
                Brush(window, "BrandTextMuted"), 14));

        var actions = new UniformGrid { Columns = ios ? 2 : 1, Margin = new Thickness(0, 4, 0, 0) };
        string[] choices = ios ? ["Don’t Allow", "Allow"] : ["Allow", "Don’t allow"];
        foreach (string choice in choices)
        {
            actions.Children.Add(new Border
            {
                Background = surface, BorderBrush = divider, BorderThickness = new Thickness(0.5),
                CornerRadius = ios ? default : new CornerRadius(8), MinHeight = 48,
                Child = Text(choice, accent, 16, FontWeight.SemiBold),
            });
        }
        content.Children.Add(actions);
        return new Border
        {
            IsHitTestVisible = false, Background = Brush(window, "RemoteDrawerScrim"),
            Child = new Border
            {
                Width = ios ? 316 : 344, Padding = new Thickness(18),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Background = Brush(window, "RemoteRaised"), BorderBrush = divider, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(ios ? 17 : 22), Child = content,
            },
        };
    }

    internal static Border Keyboard(Window window, bool ios, double height)
    {
        IBrush ink = Brush(window, "BrandText");
        IBrush muted = Brush(window, "BrandTextMuted");
        IBrush key = Brush(window, "BrandSurfaceRaised");
        var rows = new StackPanel { Spacing = 6, Margin = new Thickness(8) };
        rows.Children.Add(Text(ios ? "I        I’m        The" : "▦        ☺        GIF        ⚙        ···", muted, 15));
        foreach (string letters in new[] { "qwertyuiop", "asdfghjkl", "⇧zxcvbnm⌫" })
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (char letter in letters) row.Children.Add(Key(letter.ToString(), 32));
            rows.Children.Add(row);
        }

        rows.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center,
            Children = { Key("123", 46), Key(ios ? "space" : "English (US)", 194), Key(ios ? "return" : "↵", 58) },
        });
        var keyboard = new DockPanel { Children = { rows } };
        var indicator = new Border
        {
            Background = muted, CornerRadius = new CornerRadius(4), Width = ios ? 128 : 104, Height = 4,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12),
        };
        DockPanel.SetDock(indicator, Dock.Bottom);
        keyboard.Children.Insert(0, indicator);
        return new Border
        {
            IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Bottom, Height = height,
            Background = Brush(window, "RemoteRaised"), BorderBrush = Brush(window, "RemoteDivider"),
            BorderThickness = new Thickness(0, 1, 0, 0), Child = keyboard,
        };

        Border Key(string label, double width) => new()
        {
            Background = key, CornerRadius = new CornerRadius(5), Width = width, Height = 40,
            Child = Text(label, ink, label.Length > 1 ? 14 : 17, FontWeight.SemiBold),
        };
    }

    private static TextBlock Text(string text, IBrush foreground, double size, FontWeight weight = FontWeight.Normal) => new()
    {
        Text = text, FontSize = size, FontWeight = weight, Foreground = foreground, TextAlignment = TextAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, LineHeight = size * 1.28,
    };

    private static IBrush Brush(Window window, string key)
    {
        Assert.True(Application.Current!.TryGetResource(key, window.ActualThemeVariant, out object? value),
            $"{window.ActualThemeVariant} has no {key} brush.");
        return Assert.IsAssignableFrom<IBrush>(value);
    }
}
