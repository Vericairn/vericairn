// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteEstatePickerAccessibilityTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task SameEstateChoicesSpeakTheirActingAccountAndRuntimeAddress()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            var token = TestContext.Current.CancellationToken;
            var first = await connections.PairAsync("192.168.1.20:7443", "fixture", "Test phone", token);
            var second = await connections.PairAsync("192.168.1.21:7443", "fixture", "Test phone", token);
            connections.Kept[1] = second with { Estate = first.Estate, PrincipalName = "Other operator" };
            var model = new RemoteViewModel(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                window.Height = 250;
                var disclosure = Assert.Single(view.GetVisualDescendants().OfType<RemoteExpander>(),
                    expander => expander.Name == "ConnectionDisclosure" && expander.IsEffectivelyVisible);
                disclosure.IsExpanded = true;
                Settle(window);
                var picker = Assert.Single(disclosure.GetVisualDescendants().OfType<RemoteComboBox>());
                var scroll = view.GetControl<ScrollViewer>("HomeScroll");
                picker.BringIntoView();
                Assert.True(picker.Focus());
                Settle(window);
                Vector offset = scroll.Offset;
                Assert.True(offset.Y > 0);
                var initial = model.Selected;
                picker.IsDropDownOpen = true;
                Settle(window);

                Assert.Equal(2, picker.ItemCount);
                var names = Enumerable.Range(0, picker.ItemCount)
                    .Select(index => Peer(Assert.IsAssignableFrom<ComboBoxItem>(picker.ContainerFromIndex(index))).GetName());
                Assert.Collection(names.Order(StringComparer.Ordinal),
                    name => Assert.Equal("Test Estate\nOther operator at 192.168.1.21:7443", name),
                    name => Assert.Equal("Test Estate\nTest Operator at 192.168.1.20:7443", name));

                picker.IsDropDownOpen = false;
                Settle(window);
                Assert.Same(picker, window.FocusManager!.GetFocusedElement());
                Assert.Equal(offset, scroll.Offset);
                Assert.Same(initial, model.Selected);
                var selectedValue = Assert.IsAssignableFrom<IValueProvider>(Peer(picker).GetProvider<IValueProvider>());
                var selected = Assert.IsType<RemoteEstate>(picker.SelectedItem);
                Assert.Equal($"{selected.Name}\n{selected.Detail}", selectedValue.Value);

                RemotePickerPresentation native = Assert.IsType<RemotePickerPresentation>(RemotePickerPresentation.Capture(picker));
                Assert.Equal("Paired estate and account", native.Name);
                RemotePickerChoice current = Assert.Single(native.Choices, choice => choice.Selected);
                Assert.Same(selected, current.Item);
                foreach (RemotePickerChoice choice in native.Choices)
                {
                    var paired = Assert.IsType<RemoteEstate>(choice.Item);
                    Assert.Equal(paired.PickerName, choice.Name);
                    Assert.Equal($"Remote.Connection.EstateItem-{paired.Connection.Id}", choice.AutomationId);
                }

                RemotePickerChoice change = Assert.Single(native.Choices, choice => !choice.Selected);
                picker.IsEnabled = false;
                RemotePickerPresentation.Select(picker, change);
                Assert.Same(selected, model.Selected);
                picker.IsEnabled = true;
                RemotePickerPresentation.Select(picker, change);
                Assert.Same(change.Item, model.Selected);
                native = Assert.IsType<RemotePickerPresentation>(RemotePickerPresentation.Capture(picker));
                Assert.Equal(change.AutomationId, Assert.Single(native.Choices, choice => choice.Selected).AutomationId);
                return true;
            }
            finally { window.Close(); }
        });
    }
}
