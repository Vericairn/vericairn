// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemotePickerBridgeTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task VoiceOverPickerExposesButtonRoleAndPublishesOpenAndClosedHints()
    {
        await fixture.UiAsync(() =>
        {
            var picker = MakePicker();
            var window = new Window { Content = picker };
            window.Show();
            try
            {
                Settle(window);
                var peer = picker.CreateBridgePeer(voiceOver: true);
                var invoke = Assert.IsAssignableFrom<IInvokeProvider>(peer.GetProvider<IInvokeProvider>());
                var published = new List<(string? OldHint, string? NewHint)>();
                peer.PropertyChanged += (_, change) =>
                {
                    if (change.Property == AutomationElementIdentifiers.HelpTextProperty)
                        published.Add((change.OldValue as string, change.NewValue as string));
                };

                Assert.Equal(AutomationControlType.Button, peer.GetAutomationControlType());
                Assert.Equal("Choose a stake. Picker collapsed.", peer.GetHelpText());
                invoke.Invoke();
                Assert.True(picker.IsDropDownOpen);
                Assert.Equal("Choose a stake. Picker expanded.", peer.GetHelpText());
                invoke.Invoke();
                Assert.False(picker.IsDropDownOpen);
                Assert.Equal("Choose a stake. Picker collapsed.", peer.GetHelpText());
                Assert.Equal(
                    [("Choose a stake. Picker collapsed.", "Choose a stake. Picker expanded."),
                     ("Choose a stake. Picker expanded.", "Choose a stake. Picker collapsed.")],
                    published);
                return Task.FromResult(true);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangingPickerSelectionPublishesItsNewValueOnBothBridges(bool voiceOver)
    {
        await fixture.UiAsync(() =>
        {
            var picker = MakePicker();
            var peer = picker.CreateBridgePeer(voiceOver);
            var value = Assert.IsAssignableFrom<IValueProvider>(peer.GetProvider<IValueProvider>());
            var published = new List<string?>();
            peer.PropertyChanged += (_, change) =>
            {
                if (change.Property == ValuePatternIdentifiers.ValueProperty)
                    published.Add(change.NewValue as string);
            };

            Assert.Equal("Low", value.Value);
            picker.SelectedIndex = 1;
            Assert.Equal("High", value.Value);
            Assert.Equal("High", Assert.Single(published));
            return Task.FromResult(true);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DisabledPickerIgnoresExpandAndCollapseOnBothBridges(bool voiceOver)
    {
        await fixture.UiAsync(() =>
        {
            var picker = MakePicker();
            var provider = Assert.IsAssignableFrom<IExpandCollapseProvider>(
                picker.CreateBridgePeer(voiceOver).GetProvider<IExpandCollapseProvider>());
            picker.IsEnabled = false;
            provider.Expand();
            Assert.False(picker.IsDropDownOpen);
            picker.IsEnabled = true;
            provider.Expand();
            Assert.True(picker.IsDropDownOpen);
            picker.IsEnabled = false;
            provider.Collapse();
            Assert.True(picker.IsDropDownOpen);
            return Task.FromResult(true);
        });
    }

    private static RemoteComboBox MakePicker()
    {
        var picker = new RemoteComboBox { ItemsSource = new[] { "Low", "High" }, SelectedIndex = 0 };
        AutomationProperties.SetHelpText(picker, "Choose a stake");
        return picker;
    }
}
