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

public sealed class RemoteAutomationIdTests(HeadlessFixture fixture)
{
    private static readonly string[] Sections = ["Attention", "Work", "Products", "Nodes", "Handoffs", "Preferences"];

    [Fact]
    public async Task TheDrawerExposesOneIdForEverySection()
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
                Id<TextBlock>(view, "Remote.Home.Heading");
                var menu = Id<Button>(view, "Remote.Menu.Open");
                Assert.IsAssignableFrom<IInvokeProvider>(Peer(menu).GetProvider<IInvokeProvider>()).Invoke();
                Settle(window);
                Id<Button>(view, "Remote.Menu.Close");
                Id<TextBlock>(view, "Remote.Menu.Heading");
                Id<Button>(view, "Remote.Menu.Home");
                foreach (string section in Sections)
                    Id<ListBoxItem>(view, "Remote.Menu." + section);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task EveryConnectionRowHasOneOperableIdAndEachAccountIsDistinct()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            var clock = new InspectionClock();
            await RemoteInspectionSeed.Pair(connections, clock);
            await connections.PairAsync("192.168.1.21:7443", "fixture", "Another account", TestContext.Current.CancellationToken);
            var model = new RemoteViewModel(connections, clock);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                foreach (int area in new[] { RemoteViewModel.HomeArea, 0, 1, 2, 3, 4, 5 })
                {
                    model.SelectedArea = area;
                    Settle(window);
                    var row = Id<ToggleButton>(view, "Remote.Connection.Row");
                    Assert.IsAssignableFrom<IToggleProvider>(Peer(row).GetProvider<IToggleProvider>()).Toggle();
                    Settle(window);
                    Assert.Same(row, Id<ToggleButton>(view, "Remote.Connection.Row"));
                    var picker = Id<RemoteComboBox>(view, "Remote.Connection.EstateSelector");
                    Id<Button>(view, "Remote.Connection.Refresh");
                    picker.BringIntoView();
                    picker.IsDropDownOpen = true;
                    Settle(window);
                    for (int index = 0; index < model.Estates.Count; index++)
                        Assert.Same(picker.ContainerFromIndex(index),
                            Id<ComboBoxItem>(TopLevel.GetTopLevel(picker.ContainerFromIndex(index)!)!,
                                "Remote.Connection.EstateItem-" + model.Estates[index].Connection.Id));
                    picker.IsDropDownOpen = false;
                }
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task NotificationControlsHaveOneIdRegardlessOfTheAccountOptIn()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 5;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                Settle(window);
                Id<TextBlock>(view, "Remote.Preferences.Heading");
                Id<Button>(view, "Remote.Preferences.EnableNotifications");
                Id<TextBlock>(view, "Remote.Preferences.PermissionStatus");
                Id<Button>(view, "Remote.Preferences.SaveNotifications");
                foreach (var category in model.NotificationCategories)
                    Id<RemoteCheckBox>(view, "Remote.Preferences.Category-" + category.Category);
                Id<Button>(view, "Remote.Navigation.Back");
                var optIn = Id<RemoteCheckBox>(view, "Remote.Preferences.AccountOptIn");
                optIn.IsChecked = true;
                Assert.Same(optIn, Id<RemoteCheckBox>(view, "Remote.Preferences.AccountOptIn"));
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task AttentionCardsAndTheirActionsHaveOneIdPerNotice()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RemoteDecisionSeed.Ask(estate);
        RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                Settle(window);
                Id<TextBlock>(view, "Remote.Attention.Heading");
                Id<ListBox>(view, "Remote.Attention.List");
                Assert.Equal(2, model.Attention.Count(item => item.Kind == "decision needed"));
                foreach (var item in model.Attention.Where(item => item.Kind == "decision needed"))
                {
                    string key = item.Notice!.Key;
                    var card = Id<ListBoxItem>(view, "Remote.Attention.DecisionCard-" + key);
                    Id<Button>(card, "Remote.Attention.OpenSubject-" + key);
                    Id<Button>(card, "Remote.Attention.Acknowledge-" + key);
                }
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task TheDecisionIdsSurviveReviewAndSigning()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope result = RemoteDecisionSeed.Result(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, result);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                Settle(window);
                Id<TextBlock>(view, "Remote.Decision.Heading");
                Id<TextBox>(view, "Remote.Decision.Statement");
                Id<RemoteCheckBox>(view, "Remote.Decision.Review");
                var sign = Id<Button>(view, "Remote.Decision.SignAndSubmit");
                Assert.False(sign.IsEffectivelyEnabled);
                RemoteDecisionSeed.Ready(model, "The reviewed outcome is accepted.");
                await model.SubmitDecisionCommand.ExecuteAsync();
                Settle(window);
                Assert.Same(sign, Id<Button>(view, "Remote.Decision.SignAndSubmit"));
                Id<TextBlock>(view, "Remote.Decision.Outcome");
                Id<Button>(view, "Remote.Navigation.Back");
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task WorkRowsAndActionsUseTheRecordIdWhenDisplayKeysCollide()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        string original = estate.Load().Current("work-order").Single().Id;
        RecordEnvelope duplicate = estate.Add("work-order", estate.OperatorId,
            """{"key":"REMOTE-TEST","kind":"ordinary","title":"Another record with the same key","intent":"Exercise duplicate-key display.","scope":["tests"],"exitQuestion":"Shown?","inputs":[],"deliverables":["evidence"]}""");
        Assert.Contains(estate.Load().Findings, finding => finding.Code == "work.duplicate-key");
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 1;
            Assert.Equal(2, model.Work.Count);
            Assert.All(model.Work, row => Assert.Equal("REMOTE-TEST", row.Key));
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                Settle(window);
                var list = Id<ListBox>(view, "Remote.Work.List");
                string[] ids = list.GetVisualDescendants().OfType<Control>()
                    .Where(control => control.IsEffectivelyVisible)
                    .Select(control => AutomationProperties.GetAutomationId(control))
                    .OfType<string>()
                    .Where(id => id.StartsWith("Remote.Work.Item-", StringComparison.Ordinal) ||
                        id.StartsWith("Remote.Work.OpenWork-", StringComparison.Ordinal))
                    .ToArray();
                Assert.Equal(4, ids.Length);
                Assert.Equal(4, ids.Distinct(StringComparer.Ordinal).Count());

                foreach (string recordId in new[] { original, duplicate.Id })
                {
                    var item = Id<ListBoxItem>(list, "Remote.Work.Item-" + recordId);
                    var open = Id<Button>(item, "Remote.Work.OpenWork-" + recordId);
                    Assert.Equal("Open work REMOTE-TEST", Peer(open).GetName());
                }
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task TheRunControlsHaveOneIdBeforeAndAfterTheExactRunIsChosen()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RemoteInspectionSeed.Run(estate, RemoteInspectionSeed.Assign(estate));
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 1;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                Settle(window);
                Id<TextBlock>(view, "Remote.Work.Heading");
                var list = Id<ListBox>(view, "Remote.Work.List");
                var work = Assert.Single(model.Work);
                var item = Id<ListBoxItem>(list, "Remote.Work.Item-" + work.Id);
                Id<Button>(item, "Remote.Work.OpenWork-" + work.Id);
                model.SelectedWork = work;
                await model.OpenWorkCommand.ExecuteAsync();
                Settle(window);
                Id<TextBlock>(view, "Remote.WorkDetail.Heading");
                var disclosure = Id<ToggleButton>(view, "Remote.Work.Intervene");
                Assert.IsAssignableFrom<IToggleProvider>(Peer(disclosure).GetProvider<IToggleProvider>()).Toggle();
                Settle(window);
                var pause = Id<Button>(view, "Remote.Work.ReviewPause");
                var stop = Id<Button>(view, "Remote.Work.ReviewStop");
                Assert.False(pause.IsEffectivelyEnabled);
                Assert.False(stop.IsEffectivelyEnabled);
                var picker = Id<RemoteComboBox>(view, "Remote.Work.RunPicker");
                picker.BringIntoView();
                picker.IsDropDownOpen = true;
                Settle(window);
                Control container = picker.ContainerFromIndex(0)!;
                var target = Assert.Single(model.InterventionTargets);
                Assert.Same(container, Id<ComboBoxItem>(TopLevel.GetTopLevel(container)!, "Remote.Work.RunItem-" + target.Run));
                model.InterventionTarget = target;
                picker.IsDropDownOpen = false;
                Assert.True(pause.IsEffectivelyEnabled);
                Assert.True(stop.IsEffectivelyEnabled);
                Assert.Same(picker, Id<RemoteComboBox>(view, "Remote.Work.RunPicker"));

                await model.ReviewPauseCommand.ExecuteAsync();
                Settle(window);
                Id<TextBlock>(view, "Remote.Intervention.Heading");
                Id<Button>(view, "Remote.Intervention.Request");
                await model.SubmitInterventionCommand.ExecuteAsync();
                Settle(window);
                Id<TextBlock>(view, "Remote.Intervention.Outcome");
                Id<Button>(view, "Remote.Navigation.Back");
                return true;
            }
            finally { window.Close(); }
        });
    }

    private static T Id<T>(Control view, string id) where T : Control
    {
        Control match = Assert.Single(view.GetVisualDescendants().OfType<Control>(),
            control => control.IsEffectivelyVisible && AutomationProperties.GetAutomationId(control) == id);
        Assert.Equal(id, Peer(match).GetAutomationId());
        return Assert.IsAssignableFrom<T>(match);
    }

    private static AutomationPeer Peer(Control control) => ControlAutomationPeer.CreatePeerForElement(control);
}
