// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteDisclosureActivationTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task EveryDisclosureTemplateIgnoresDisabledActivationOnBothBridgePaths()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                Settle(window);
                var connection = Assert.Single(view.GetVisualDescendants().OfType<RemoteExpander>(),
                    control => control.Name == "ConnectionDisclosure" && control.IsEffectivelyVisible);
                CheckDisclosure(connection, "PART_HeaderSite");

                model.SelectedArea = 5;
                Settle(window);
                var preferences = view.GetControl<ScrollViewer>("PreferencesScroll");
                var communication = Assert.Single(preferences.GetVisualDescendants().OfType<RemoteExpander>(),
                    control => Equals(control.Header, "Communication"));
                CheckDisclosure(communication, "ExpanderHeader");

                await model.AddEstateCommand.ExecuteAsync();
                Settle(window);
                CheckDisclosure(view.GetControl<RemoteExpander>("SharedPhoneDisclosure"), "PART_HeaderSite");
                return true;
            }
            finally { window.Close(); }
        });
    }

    private static void CheckDisclosure(RemoteExpander disclosure, string headerName)
    {
        var peer = disclosure.CreateBridgePeer(voiceOver: true);
        var expand = Assert.IsAssignableFrom<IExpandCollapseProvider>(peer.GetProvider<IExpandCollapseProvider>());
        var header = Assert.Single(disclosure.GetVisualDescendants().OfType<ToggleButton>(),
            button => button.Name == headerName);
        var toggle = Assert.IsAssignableFrom<IToggleProvider>(Peer(header).GetProvider<IToggleProvider>());

        disclosure.IsEnabled = false;
        toggle.Toggle();
        Assert.False(disclosure.IsExpanded);
        expand.Expand();
        Assert.False(disclosure.IsExpanded);

        disclosure.IsEnabled = true;
        toggle.Toggle();
        Assert.True(disclosure.IsExpanded);

        disclosure.IsEnabled = false;
        expand.Collapse();
        Assert.True(disclosure.IsExpanded);
        toggle.Toggle();
        Assert.True(disclosure.IsExpanded);

        disclosure.IsEnabled = true;
        expand.Collapse();
        Assert.False(disclosure.IsExpanded);
    }

    [Fact]
    public async Task TheAndroidDisclosureIsAButtonWithAWorkingClickAction()
    {
        await fixture.UiAsync(() =>
        {
            var disclosure = new RemoteExpander { Header = "Help" };
            AutomationProperties.SetHelpText(disclosure, "Review a pause, stop or containment request");
            var peer = Peer(disclosure);
            Assert.Equal("android.widget.Button", peer.GetClassName());
            Assert.StartsWith("Help, collapsed. ", peer.GetHelpText(), StringComparison.Ordinal);
            Assert.Null(peer.GetProvider<IExpandCollapseProvider>());
            var invoke = Assert.IsAssignableFrom<IInvokeProvider>(peer.GetProvider<IInvokeProvider>());
            invoke.Invoke();
            Assert.True(disclosure.IsExpanded);
            Assert.StartsWith("Help, expanded. ", peer.GetHelpText(), StringComparison.Ordinal);
            Assert.Null(peer.GetProvider<IExpandCollapseProvider>());
            disclosure.IsEnabled = false;
            invoke.Invoke();
            Assert.True(disclosure.IsExpanded);
            disclosure.IsEnabled = true;
            invoke.Invoke();
            Assert.False(disclosure.IsExpanded);
            return Task.FromResult(true);
        });
    }
}
