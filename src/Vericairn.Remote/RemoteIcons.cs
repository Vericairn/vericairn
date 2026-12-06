// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Media;

namespace Vericairn.Remote;

// Tabler Icons outlines, licensed under MIT. See TablerIcons.LICENSE.txt.
internal static class RemoteIcons
{
    public static Geometry Menu { get; } = Geometry.Parse("M4 6H20 M4 12H20 M4 18H20");
    public static Geometry Close { get; } = Geometry.Parse("M18 6L6 18 M6 6L18 18");
    public static Geometry Back { get; } = Geometry.Parse("M5 12H19 M5 12L11 18 M5 12L11 6");
    public static Geometry Disclosure { get; } = Geometry.Parse("M6 9L12 15L18 9");
    public static Geometry Chevron { get; } = Geometry.Parse("M9 6L15 12L9 18");

    public static Geometry Attention { get; } = Geometry.Parse("M10 5a2 2 0 0 1 4 0a7 7 0 0 1 4 6v3a4 4 0 0 0 2 4H4a4 4 0 0 0 2 -4v-3a7 7 0 0 1 4 -6M9 18v1a3 3 0 0 0 6 0v-1");

    public static IReadOnlyList<RemoteSection> Sections { get; } =
    [
        new(0, "Attention", "Remote.Menu.Attention", Attention),
        new(1, "Work", "Remote.Menu.Work", Geometry.Parse("M3 7m0 2a2 2 0 0 1 2 -2h14a2 2 0 0 1 2 2v9a2 2 0 0 1 -2 2H5a2 2 0 0 1 -2 -2zM8 7V5a2 2 0 0 1 2 -2h4a2 2 0 0 1 2 2v2M12 12h.01M3 13a20 20 0 0 0 18 0")),
        new(2, "Products", "Remote.Menu.Products", Geometry.Parse("M12 3l8 4.5v9L12 21l-8 -4.5v-9L12 3M12 12l8 -4.5M12 12v9M12 12L4 7.5")),
        new(3, "Nodes", "Remote.Menu.Nodes", Geometry.Parse("M4 8V4h4v4zM16 20v-4h4v4zM16 8V4h4v4zM6 8v7a3 3 0 0 0 3 3h7M8 6h8")),
        new(4, "Handoffs", "Remote.Menu.Handoffs", Geometry.Parse("M17 11v-5h-5M17 6l-7 7M10 6h-4a2 2 0 0 0 -2 2v10a2 2 0 0 0 2 2h10a2 2 0 0 0 2 -2v-4")),
        new(5, "Preferences", "Remote.Menu.Preferences", Geometry.Parse("M10.3 4.3c.4 -1.7 3 -1.7 3.4 0a1.7 1.7 0 0 0 2.5 1c1.5 -.9 3.2 .9 2.3 2.3a1.7 1.7 0 0 0 1 2.5c1.7 .4 1.7 3 0 3.4a1.7 1.7 0 0 0 -1 2.5c.9 1.5 -.9 3.2 -2.3 2.3a1.7 1.7 0 0 0 -2.5 1c-.4 1.7 -3 1.7 -3.4 0a1.7 1.7 0 0 0 -2.5 -1c-1.5 .9 -3.2 -.9 -2.3 -2.3a1.7 1.7 0 0 0 -1 -2.5c-1.7 -.4 -1.7 -3 0 -3.4a1.7 1.7 0 0 0 1 -2.5c-.9 -1.5 .9 -3.2 2.3 -2.3a1.7 1.7 0 0 0 2.5 -1M9 12a3 3 0 1 0 6 0a3 3 0 1 0 -6 0")),
    ];

    public static IReadOnlyList<RemoteSection> HomeSections { get; } = Sections.Take(5).ToArray();
}

internal sealed record RemoteSection(int Area, string Label, string AutomationId, Geometry Icon)
{
    public bool HasNextHomeSection => Area < 4;
}
