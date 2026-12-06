// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteScreenshotLayoutTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(412, 915)]
    [InlineData(393, 852)]
    public async Task PairingChoicesFitAboveTheKeyboardWhenThePhoneNameHasFocus(int width, int height)
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await model.AddEstateCommand.ExecuteAsync();
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                window.Width = width;
                window.Height = height;
                Settle(window);
                var scroll = view.GetControl<ScrollViewer>("PairingScroll");
                var name = view.GetControl<TextBox>("NameBox");
                Expander disclosure = Assert.Single(scroll.GetVisualDescendants().OfType<Expander>(),
                    item => Equals(item.Header, "Shared phone"));
                Assert.True(name.Focus());
                Settle(window);

                view.SetKeyboardHeight(320);
                Settle(window);

                Assert.True(name.IsFocused);
                Assert.False(disclosure.IsExpanded);
                AssertInViewport(view.GetControl<TextBlock>("DeviceNameLabel"), scroll);
                AssertInViewport(name, scroll);
                AssertInViewport(view.GetControl<Button>("PairButton"), scroll);
                AssertInViewport(disclosure, scroll);
                return true;
            }
            finally { window.Close(); }
        });
    }
}
