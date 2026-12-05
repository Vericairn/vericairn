// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteBridgeControlTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task NotificationCheckboxesKeepTheirNamesWithNativeRolesAndToggleState()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                model.SelectedArea = 5;
                Settle(window);
                var preferences = view.GetControl<ScrollViewer>("PreferencesScroll");
                RemoteCheckBox[] boxes = preferences.GetVisualDescendants().OfType<RemoteCheckBox>().ToArray();
                Assert.Equal(model.NotificationCategories.Count + 1, boxes.Length);
                Assert.Equal(model.NotificationCategories.Select(category => category.Category)
                    .Prepend("Enable notifications for this account"), boxes.Select(box => Peer(box).GetName()));
                Assert.All(boxes, box =>
                {
                    var peer = Peer(box);
                    Assert.Equal("android.widget.CheckBox", peer.GetClassName());
                    Assert.Equal(AutomationControlType.CheckBox, peer.GetAutomationControlType());
                    Assert.Null(peer.GetProvider<IValueProvider>());
                    var androidToggle = Assert.IsAssignableFrom<IToggleProvider>(peer.GetProvider<IToggleProvider>());
                    var voiceOver = box.CreateBridgePeer(voiceOver: true);
                    Assert.Equal(peer.GetName() + ", checkbox", voiceOver.GetName());
                    var toggle = Assert.IsAssignableFrom<IToggleProvider>(voiceOver.GetProvider<IToggleProvider>());
                    bool? initial = box.IsChecked;
                    bool enabled = box.IsEnabled;
                    int refreshes = 0;
                    peer.PropertyChanged += (_, change) =>
                    {
                        if (change.Property == AutomationElementIdentifiers.NameProperty) refreshes++;
                    };
                    box.SetCurrentValue(CheckBox.IsEnabledProperty, false);
                    androidToggle.Toggle();
                    toggle.Toggle();
                    Assert.Equal(initial, box.IsChecked);
                    box.SetCurrentValue(CheckBox.IsEnabledProperty, enabled);
                    androidToggle.Toggle();
                    Assert.NotEqual(initial, box.IsChecked);
                    Assert.Equal(1, refreshes);
                });
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("ready")]
    [InlineData("sign-out")]
    public async Task TalkBackConfirmationHelpStartsWithTheVisibleLabel(string section)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        _ = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = section == "ready" ? 0 : 5;
            if (section == "ready") await model.ReadActCommand.ExecuteAsync();
            else await model.ReviewSignOutCommand.ExecuteAsync();
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                var (scrollName, heading, label) = section == "ready"
                    ? ("AttentionScroll", "Ready items: one reviewed act", "I reviewed each item and what its signature records")
                    : ("PreferencesScroll", "Preferences and access", "Clear this phone before sharing it");
                var scroll = view.GetControl<ScrollViewer>(scrollName);
                var disclosure = Assert.Single(scroll.GetVisualDescendants().OfType<RemoteExpander>(),
                    expander => Equals(expander.Header, heading));
                disclosure.IsExpanded = true;
                Settle(window);
                CheckConfirmation(disclosure, label);
                return true;
            }
            finally { window.Close(); }
        });

        static void CheckConfirmation(Control scope, string label)
        {
            var box = Assert.Single(scope.GetVisualDescendants().OfType<RemoteCheckBox>(),
                control => Equals(control.Content, label));
            var peer = box.CreateBridgePeer(voiceOver: false);
            Assert.Equal(label, peer.GetName());
            Assert.StartsWith(label + ". ", peer.GetHelpText(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task OrdinaryDisclosureExposesItsStateOnTheOperableFluentHeader()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                model.SelectedArea = 5;
                Settle(window);
                var preferences = view.GetControl<ScrollViewer>("PreferencesScroll");
                var disclosure = Assert.Single(preferences.GetVisualDescendants().OfType<Expander>(),
                    expander => Equals(expander.Header, "Communication"));
                var header = Assert.Single(disclosure.GetVisualDescendants().OfType<ToggleButton>(),
                    toggle => toggle.Name == "ExpanderHeader");
                var peer = Peer(header);
                Assert.True(peer.IsControlElement());
                Assert.Equal(Peer(disclosure).GetName(), peer.GetName());
                Assert.EndsWith(", collapsed", peer.GetName(), StringComparison.Ordinal);
                var toggleProvider = Assert.IsAssignableFrom<IToggleProvider>(peer.GetProvider<IToggleProvider>());
                toggleProvider.Toggle();
                Assert.True(disclosure.IsExpanded);
                Assert.EndsWith(", expanded", peer.GetName(), StringComparison.Ordinal);
                toggleProvider.Toggle();
                Assert.False(disclosure.IsExpanded);
                Assert.EndsWith(", collapsed", peer.GetName(), StringComparison.Ordinal);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task VoiceOverAnswerChoicesExposeTheGroupAndAnActionableSelectedOption()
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
                Settle(window);
                var group = view.GetControl<GroupBox>("DecisionOptions");
                RemoteAnswerRadioButton[] choices = group.GetVisualDescendants().OfType<RemoteAnswerRadioButton>().ToArray();
                Assert.Equal(2, choices.Length);
                var selected = Assert.Single(choices, choice => choice.IsChecked == true);
                var alternative = Assert.Single(choices, choice => choice.IsChecked == false);
                var selectedPeer = selected.CreateBridgePeer(voiceOver: true);
                var alternativePeer = alternative.CreateBridgePeer(voiceOver: true);
                foreach (var choice in choices)
                {
                    var talkBack = choice.CreateBridgePeer(voiceOver: false);
                    Assert.Equal("android.widget.RadioButton", talkBack.GetClassName());
                    Assert.Equal(AutomationControlType.RadioButton, talkBack.GetAutomationControlType());
                    Assert.StartsWith(talkBack.GetName() + ". ", talkBack.GetHelpText(), StringComparison.Ordinal);
                    Assert.Equal(choice.IsChecked == true ? ToggleState.On : ToggleState.Off,
                        Assert.IsAssignableFrom<IToggleProvider>(talkBack.GetProvider<IToggleProvider>()).ToggleState);
                }

                Assert.Equal(AutomationControlType.Button, selectedPeer.GetAutomationControlType());
                Assert.Equal("Choose an answer’s exact words, radio option, Keep the limit.", selectedPeer.GetName());
                Assert.Equal("Choose an answer’s exact words, radio option, Change the limit.", alternativePeer.GetName());
                var selectedItem = Assert.IsAssignableFrom<ISelectionItemProvider>(selectedPeer.GetProvider<ISelectionItemProvider>());
                var alternativeItem = Assert.IsAssignableFrom<ISelectionItemProvider>(alternativePeer.GetProvider<ISelectionItemProvider>());
                Assert.True(selectedItem.IsSelected);
                Assert.False(alternativeItem.IsSelected);

                int refreshes = 0;
                var androidAlternative = Peer(alternative);
                androidAlternative.PropertyChanged += (_, change) =>
                {
                    if (change.Property == AutomationElementIdentifiers.NameProperty) refreshes++;
                };
                alternative.SetCurrentValue(RadioButton.IsEnabledProperty, false);
                alternativeItem.Select();
                Assert.IsAssignableFrom<IToggleProvider>(androidAlternative.GetProvider<IToggleProvider>()).Toggle();
                Assert.False(alternativeItem.IsSelected);
                alternative.SetCurrentValue(RadioButton.IsEnabledProperty, true);
                alternativeItem.Select();
                Settle(window);
                Assert.Equal("Change the limit.", model.DecisionStatement);
                Assert.True(alternativeItem.IsSelected);
                Assert.False(selectedItem.IsSelected);
                Assert.Equal(1, refreshes);
                Assert.False(model.MaterialReviewed);
                return true;
            }
            finally { window.Close(); }
        });
    }
}
