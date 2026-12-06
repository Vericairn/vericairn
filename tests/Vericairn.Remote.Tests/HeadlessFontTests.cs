// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

/// <summary>
/// The headless session measures text with the embedded brand faces, never a platform font, so that every geometry assertion in
/// this assembly means the same on macOS, Linux and Windows. Linux CI once stacked a card's actions that macOS kept side by side,
/// because Skia measured Remote's text with each platform's default font.
/// </summary>
public sealed class HeadlessFontTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task EveryShownTextIsShapedWithTheEmbeddedBrandFaces()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(FontFamily.Default), out GlyphTypeface? body));
            Assert.Equal("Inter", body.FamilyName);
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                window.Width = 393;
                var faces = new SortedSet<string>(StringComparer.Ordinal);
                Settle(window);
                faces.UnionWith(Faces(view.GetControl<ScrollViewer>("HomeScroll")));
                model.SelectedArea = 0;
                Settle(window);
                faces.UnionWith(Faces(view.GetControl<ScrollViewer>("AttentionScroll")));
                await RemoteDecisionSeed.Open(model, ask);
                Settle(window);
                faces.UnionWith(Faces(view.GetControl<ScrollViewer>("DecisionScroll")));

                // Inter's static semi-bold face names its own family; every other weight is "Inter".
                Assert.Equal(["Inter", "Inter SemiBold", "JetBrains Mono"], faces);
                return true;
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static IEnumerable<string> Faces(ScrollViewer scroll)
    {
        Assert.True(scroll.IsEffectivelyVisible);
        TextLayout[] layouts = [.. scroll.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible && text.Bounds.Width > 0)
            .Select(text => text.TextLayout)];
        Assert.NotEmpty(layouts);
        return layouts.SelectMany(layout => layout.TextLines).SelectMany(line => line.TextRuns).OfType<ShapedTextRun>()
            .Select(run => run.GlyphRun.GlyphTypeface.FamilyName);
    }
}
