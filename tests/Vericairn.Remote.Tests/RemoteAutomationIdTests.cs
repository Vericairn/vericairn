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
                    var summary = Id<RemoteCardSummary>(card, "Remote.Attention.Summary-" + key);
                    Assert.Contains("\nunacknowledged\n", summary.CreateBridgePeer(voiceOver: true).GetName(), StringComparison.Ordinal);
                    Id<Button>(card, "Remote.Attention.OpenSubject-" + key);
                    Id<Button>(card, "Remote.Attention.Acknowledge-" + key);
                    var next = Id<ToggleButton>(card, "Remote.Attention.NextAction-" + key);
                    Assert.Equal("Next action, collapsed", Peer(next).GetName());
                    Assert.IsAssignableFrom<IToggleProvider>(Peer(next).GetProvider<IToggleProvider>());
                }
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task PossibleTodoGuideIdsUseRecordIdentityWhenActionNamesMatch()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope work = estate.Load().Current("work-order").Single();
        var first = RemoteOperatorActTests.RequestBody(estate, 1);
        first["optional"] = true;
        var second = RemoteOperatorActTests.RequestBody(estate, 2);
        second["optional"] = true;
        second["action"] = "Perform action 1";
        RecordEnvelope a = estate.Add("operator-request", estate.BuilderId, first.ToJsonString(), work.Reference);
        RecordEnvelope b = estate.Add("operator-request", estate.BuilderId, second.ToJsonString(), work.Reference);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                Settle(window);
                Assert.Equal(2, model.PossibleTodos.Count);
                foreach (var todo in new[] { a, b })
                {
                    Id<RemoteCardSummary>(view, "Remote.Attention.PossibleTodoSummary-" + todo.Id);
                    var guide = Id<ToggleButton>(view, "Remote.Attention.PossibleTodoGuide-" + todo.Id);
                    Assert.Equal("Guide for Perform action 1, collapsed", Peer(guide).GetName());
                    var toggle = Assert.IsAssignableFrom<IToggleProvider>(Peer(guide).GetProvider<IToggleProvider>());
                    toggle.Toggle();
                    Assert.Equal("Guide for Perform action 1, expanded", Peer(guide).GetName());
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

                var names = new List<string>();
                foreach (string recordId in new[] { original, duplicate.Id })
                {
                    var item = Id<ListBoxItem>(list, "Remote.Work.Item-" + recordId);
                    Id<RemoteCardSummary>(item, "Remote.Work.WorkSummary-" + recordId);
                    var open = Id<Button>(item, "Remote.Work.OpenWork-" + recordId);
                    var work = Assert.Single(model.Work, row => row.Id == recordId);
                    string name = Peer(open).GetName();
                    Assert.Equal($"Open work REMOTE-TEST: {work.Title}, {work.StatusLabel}", name);
                    names.Add(name);
                }
                Assert.Equal(2, names.Distinct(StringComparer.Ordinal).Count());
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
                var assignment = Assert.Single(model.Assignments);
                Id<RemoteCardSummary>(view.GetControl<ListBox>("AssignmentList"), "Remote.Work.AssignmentSummary-" + assignment.Id);
                Id<Button>(view, "Remote.Work.OpenAssignment-" + assignment.Id);
                model.SelectedWork = work;
                await model.OpenWorkCommand.ExecuteAsync();
                Settle(window);
                Id<TextBlock>(view, "Remote.WorkDetail.Heading");
                var disclosure = Id<ToggleButton>(view, "Remote.Work.Intervene");
                Assert.IsAssignableFrom<IToggleProvider>(Peer(disclosure).GetProvider<IToggleProvider>()).Toggle();
                Settle(window);
                var pause = Id<Button>(view, "Remote.Work.ReviewPause");
                var stop = Id<Button>(view, "Remote.Work.ReviewStop");
                var contain = Id<Button>(view, "Remote.Work.ReviewContain");
                Assert.False(pause.IsEffectivelyEnabled);
                Assert.False(stop.IsEffectivelyEnabled);
                Assert.False(contain.IsEffectivelyEnabled);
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
                Assert.True(contain.IsEffectivelyEnabled);
                Assert.Equal("Review containment", Peer(contain).GetName());
                Assert.IsAssignableFrom<IInvokeProvider>(Peer(contain).GetProvider<IInvokeProvider>());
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

    [Fact]
    public async Task EveryRemoteControlKeepsItsAccessibleNameWithAndWithoutAnAutomationId()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        RemoteInspectionSeed.Run(estate, RemoteInspectionSeed.Assign(estate));
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            var ordinaryNotice = new AttentionNotice("failed check", "Configuration", "The check found a problem.", "open",
                "2026-11-01T12:00:00Z", "Review the finding.", "finding", "configuration", "revision");
            AttentionResponse attention = connections.Service.AttentionGet();
            connections.NotificationAttention = attention with { Items = [.. attention.Items, ordinaryNotice] };
            await model.RefreshCommand.ExecuteAsync();
            var decisionNotice = Assert.IsType<AttentionNotice>(Assert.Single(model.Attention, row => row.SubjectId == ask.Id).Notice);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            Action<Control>? previousFocus = RemoteApp.FocusAccessibilityElement;
            RemoteApp.FocusAccessibilityElement = _ => { };
            try
            {
                HashSet<string> visibleIds = [];
                Dictionary<Control, AutomationPeer?> spokenPeers = [];
                Settle(window);
                CheckIds(view);
                OpenAndCheckPicker("Remote.Connection.Row", "Remote.Connection.EstateSelector");
                Invoke(Id<Button>(view, "Remote.Menu.Open"));
                Settle(window);
                CheckIds(view);
                Invoke(Id<Button>(view, "Remote.Menu.Close"));

                foreach (int area in Enumerable.Range(0, Sections.Length))
                {
                    model.SelectedArea = area;
                    Settle(window);
                    CheckIds(view);
                }

                model.SelectedArea = 1;
                var work = Assert.Single(model.Work);
                model.SelectedWork = work;
                await model.OpenWorkCommand.ExecuteAsync();
                Settle(window);
                OpenAndCheckPicker("Remote.Work.Intervene", "Remote.Work.RunPicker");
                var run = Assert.Single(model.InterventionTargets);
                model.InterventionTarget = run;
                await model.ReviewPauseCommand.ExecuteAsync();
                Assert.True(model.ShowInterventionReview);
                Settle(window);
                CheckIds(view);
                await model.SubmitInterventionCommand.ExecuteAsync();
                Settle(window);
                CheckIds(view);
                Assert.True(model.NavigateBack());
                Settle(window);
                OpenAndCheckPicker("Remote.Work.InterventionRequests", "Remote.Work.RequestPicker");

                var status = Id<TextBlock>(view, "Remote.Work.InterventionStatus");
                const string statusName = "Most recent intervention observation";
                Assert.Equal(statusName, Peer(status).GetName());
                Assert.Equal($"{statusName}. {model.InterventionMessage}", Peer(status).GetHelpText());
                var observation = Assert.IsType<RemoteObservationText>(status);
                var voiceOver = observation.CreateBridgePeer(voiceOver: true);
                Assert.Equal(statusName, voiceOver.GetName());
                var value = Assert.IsAssignableFrom<IValueProvider>(voiceOver.GetProvider<IValueProvider>());
                Assert.True(value.IsReadOnly);
                Assert.Equal(model.InterventionMessage, value.Value);
                CheckIds(view);

                await RemoteDecisionSeed.Open(model, ask);
                await model.ComposeDecisionHandoffCommand.ExecuteAsync();
                Settle(window);
                CheckIds(view);
                Assert.True(model.NavigateBack());
                RemoteDecisionSeed.Ready(model, "Keep the limit.");
                await model.SubmitDecisionCommand.ExecuteAsync();
                Settle(window);
                CheckIds(view);
                string[] expectedIds =
                [
                    "Remote.Connection.Row", "Remote.Connection.EstateSelector", "Remote.Connection.Refresh",
                    "Remote.Connection.EstateItem-" + model.Selected!.Connection.Id,
                    "Remote.Menu.Open", "Remote.Menu.Close", "Remote.Menu.Heading", "Remote.Menu.Home",
                    .. Sections.Select(section => "Remote.Menu." + section),
                    "Remote.Navigation.Back", "Remote.Home.Heading", "Remote.Home.OpenSubject",
                    "Remote.Attention.Heading", "Remote.Attention.List",
                    "Remote.Attention.DecisionCard-" + decisionNotice.Key, "Remote.Attention.Card-" + ordinaryNotice.Key,
                    "Remote.Attention.OpenSubject-" + decisionNotice.Key, "Remote.Attention.Acknowledge-" + decisionNotice.Key,
                    "Remote.Attention.NextAction-" + decisionNotice.Key, "Remote.Attention.NextAction-" + ordinaryNotice.Key,
                    "Remote.Decision.Heading", "Remote.Decision.Statement", "Remote.Decision.Review",
                    "Remote.Decision.SignAndSubmit", "Remote.Decision.Outcome",
                    "Remote.Work.Heading", "Remote.Work.List", "Remote.WorkDetail.Heading",
                    "Remote.Work.Item-" + work.Id, "Remote.Work.OpenWork-" + work.Id,
                    "Remote.Work.Intervene", "Remote.Work.RunPicker", "Remote.Work.RunItem-" + run.Run,
                    "Remote.Work.ReviewPause", "Remote.Work.ReviewStop", "Remote.Work.ReviewContain", "Remote.Work.InterventionRequests",
                    "Remote.Work.RequestPicker", "Remote.Work.RequestItem-" + Assert.Single(model.Interventions).Id,
                    "Remote.Work.InterventionStatus", "Remote.Intervention.Heading", "Remote.Intervention.Request",
                    "Remote.Intervention.Outcome", "Remote.Products.Heading", "Remote.Nodes.Heading", "Remote.Handoffs.Heading",
                    "Remote.Preferences.Heading", "Remote.Preferences.PermissionStatus", "Remote.Preferences.EnableNotifications",
                    "Remote.Preferences.AccountOptIn", "Remote.Preferences.SaveNotifications",
                    .. model.NotificationCategories.Select(category => "Remote.Preferences.Category-" + category.Category),
                ];
                Assert.All(expectedIds, id => Assert.Contains(id, visibleIds));
                Assert.Contains(visibleIds, id => id.StartsWith("RemoteFocus", StringComparison.Ordinal));
                await model.AddEstateCommand.ExecuteAsync();
                Settle(window);
                CheckIds(view);
                return true;

                void CheckIds(Control root)
                {
                    foreach (Control control in root.GetVisualDescendants().OfType<Control>().Prepend(root))
                    {
                        string? id = AutomationProperties.GetAutomationId(control);
                        if (control.IsEffectivelyVisible && !string.IsNullOrEmpty(id)) visibleIds.Add(id);
                        var peer = Peer(control);
                        if (!spokenPeers.TryGetValue(control, out AutomationPeer? spoken))
                        {
                            spoken = control switch
                            {
                                RemoteAnswerRadioButton radio => radio.CreateBridgePeer(voiceOver: true),
                                RemoteCheckBox checkbox => checkbox.CreateBridgePeer(voiceOver: true),
                                RemoteComboBox picker => picker.CreateBridgePeer(voiceOver: true),
                                RemoteObservationText observation => observation.CreateBridgePeer(voiceOver: true),
                                RemoteTextBox editor => editor.CreateBridgePeer(voiceOver: true),
                                _ => null,
                            };
                            spokenPeers.Add(control, spoken);
                        }
                        string? name = peer.GetName();
                        string? spokenName = spoken?.GetName();
                        string? actualId = peer.GetAutomationId();
                        // An empty ID also bypasses Avalonia's x:Name fallback for named controls.
                        control.SetCurrentValue(AutomationProperties.AutomationIdProperty, string.Empty);
                        try
                        {
                            Assert.Equal(string.Empty, peer.GetAutomationId());
                            AssertNamesUnchanged();
                            if (string.IsNullOrEmpty(actualId))
                            {
                                const string probeId = "Remote.NameStabilityProbe";
                                control.SetCurrentValue(AutomationProperties.AutomationIdProperty, probeId);
                                Assert.Equal(probeId, peer.GetAutomationId());
                                AssertNamesUnchanged();
                            }
                        }
                        finally { control.SetCurrentValue(AutomationProperties.AutomationIdProperty, id); }

                        void AssertNamesUnchanged()
                        {
                            string context = $"{control.GetType().Name} ({actualId ?? "no ID"})";
                            Assert.True(name == peer.GetName(),
                                $"Changing the ID of {context} changed its name from '{name}' to '{peer.GetName()}'.");
                            Assert.True(spokenName == spoken?.GetName(),
                                $"Changing the ID of {context} changed its VoiceOver name from '{spokenName}' to '{spoken?.GetName()}'.");
                        }
                    }
                }

                void OpenAndCheckPicker(string disclosureId, string pickerId)
                {
                    var header = Id<ToggleButton>(view, disclosureId);
                    var toggle = Assert.IsAssignableFrom<IToggleProvider>(Peer(header).GetProvider<IToggleProvider>());
                    if (toggle.ToggleState != ToggleState.On) toggle.Toggle();
                    Settle(window);
                    var picker = Id<RemoteComboBox>(view, pickerId);
                    picker.BringIntoView();
                    picker.IsDropDownOpen = true;
                    Settle(window);
                    var item = Assert.IsAssignableFrom<ComboBoxItem>(picker.ContainerFromIndex(0));
                    CheckIds(TopLevel.GetTopLevel(item)!);
                    picker.IsDropDownOpen = false;
                    Settle(window);
                    CheckIds(view);
                }
            }
            finally
            {
                RemoteApp.FocusAccessibilityElement = previousFocus;
                window.Close();
            }
        });
    }

    private static void Invoke(Button button) =>
        Assert.IsAssignableFrom<IInvokeProvider>(Peer(button).GetProvider<IInvokeProvider>()).Invoke();

    private static T Id<T>(Control view, string id) where T : Control
    {
        Control match = Assert.Single(view.GetVisualDescendants().OfType<Control>(),
            control => control.IsEffectivelyVisible && AutomationProperties.GetAutomationId(control) == id);
        Assert.Equal(id, Peer(match).GetAutomationId());
        return Assert.IsAssignableFrom<T>(match);
    }

    private static AutomationPeer Peer(Control control) => ControlAutomationPeer.CreatePeerForElement(control);
}
