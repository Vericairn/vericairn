// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Sdk;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteAccessibilityReviewTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task ReviewHeadingAndConfirmationExposeTheirLevelAndState()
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
                var heading = view.GetControl<TextBlock>("DecisionQuestion");
                Assert.Equal(1, Peer(heading).GetHeadingLevel());
                Assert.Equal(heading.Text + ", heading level 1", Peer(heading).GetName());

                var checkbox = view.GetControl<CheckBox>("DecisionConfirmation");
                Assert.Equal(AutomationControlType.CheckBox, Peer(checkbox).GetAutomationControlType());
                var state = Assert.IsAssignableFrom<IValueProvider>(Peer(checkbox).GetProvider<IValueProvider>());
                Assert.Equal("Checked", state.Value);
                model.MaterialReviewed = false;
                Assert.Equal("Unchecked", state.Value);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task CompactConnectionDisclosureExposesStateAndAnOperableHeader()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            var model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                Settle(window);
                Expander disclosure = Assert.Single(view.GetVisualDescendants().OfType<Expander>(),
                    expander => expander.Name == "ConnectionDisclosure" && expander.IsEffectivelyVisible);
                ToggleButton header = Assert.Single(disclosure.GetVisualDescendants().OfType<ToggleButton>(),
                    toggle => toggle.Name == "PART_HeaderSite");
                Assert.Equal(model.CompactStatus + ", collapsed", Peer(disclosure).GetName());
                Assert.True(Peer(header).IsControlElement());
                Assert.Equal(Peer(disclosure).GetName(), Peer(header).GetName());
                Assert.IsAssignableFrom<IToggleProvider>(Peer(header).GetProvider<IToggleProvider>()).Toggle();
                Assert.True(disclosure.IsExpanded);
                Assert.Equal(model.CompactStatus + ", expanded", Peer(disclosure).GetName());
                Assert.Equal(Peer(disclosure).GetName(), Peer(header).GetName());
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task TheStakePickerUsesTheVisibleLabelAsItsAccessibleName()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            var model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                var scroll = view.GetControl<ScrollViewer>("DecisionScroll");
                TextBlock label = Assert.Single(scroll.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Text == "How much rides on this decision");
                var field = Assert.IsAssignableFrom<StackPanel>(label.Parent);
                ComboBox picker = Assert.Single(field.Children.OfType<ComboBox>());
                Assert.Same(label, AutomationProperties.GetLabeledBy(picker));
                Assert.Equal(label.Text, Peer(picker).GetName());
                return true;
            }
            finally { window.Close(); }
        });
    }
}
