// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Sdk;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemotePickerRouteTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData("Estate", "Home", "ConnectionDisclosure", "Paired estate and account", true)]
    [InlineData("Run", "WorkDetail", "Intervene on a run", "Run to review", true)]
    [InlineData("Retained request", "WorkDetail", "Intervention requests", "Original intervention request", true)]
    [InlineData("Ready action", "Attention", "Ready items: one reviewed act", "What to do with this item", true)]
    [InlineData("Decision stake", "Decision", null, "How much rides on this decision", false)]
    [InlineData("Answer stake", "Attention", "Answer asks with their recommendations", "Each decision's stake", false)]
    [InlineData("Ready stake", "Attention", "Ready items: one reviewed act", "Each answer's decision stake", false)]
    [InlineData("Privacy", "Preferences", null, "Notification privacy", false)]
    public async Task ARenderedPickerReturnsToItsTriggerAfterDismissalAndSelection(
        string route, string page, string? disclosure, string question, bool native)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        RecordEnvelope? ask = page is "Decision" or "Attention" ? RemoteDecisionSeed.Ask(estate) : null;
        if (page == "WorkDetail")
        {
            RecordEnvelope assignment = RemoteInspectionSeed.Assign(estate);
            RemoteInspectionSeed.Run(estate, assignment);
            RemoteInspectionSeed.Run(estate, assignment);
        }

        await fixture.UiAsync(async () =>
        {
            var clock = new InspectionClock();
            if (route == "Estate")
                await connections.PairAsync("192.168.1.21:7443", "fixture", "Test phone", TestContext.Current.CancellationToken);
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, clock);
            if (page == "WorkDetail")
            {
                if (route == "Retained request")
                {
                    RuntimeConnection connection = model.Selected!.Connection;
                    var previousRequest = new RemoteIntervention("Pause goal", "Example goal", "Original revision", "Active", "Pause at the next safe point.");
                    connections.SaveIntervention(connection, new(previousRequest, Guid.NewGuid().ToString("N"), "uncertain", "The reply was lost."));
                    connections.SaveIntervention(connection, new(previousRequest with { Target = "Second goal" }, Guid.NewGuid().ToString("N"), "uncertain", "The reply was lost."));
                    model.Selected = null;
                    model.Selected = Assert.Single(model.Estates);
                    await model.RefreshCommand.ExecuteAsync();
                    model.SelectedIntervention = model.Interventions[0];
                }
                model.SelectedWork = Assert.Single(model.Work);
                await model.OpenWorkCommand.ExecuteAsync();
                model.InterventionTarget = model.InterventionTargets[0];
            }
            else if (page == "Decision")
            {
                await RemoteDecisionSeed.Open(model, ask!);
                model.DecisionStake = "low";
                model.MaterialReviewed = true;
            }
            else if (page == "Attention")
            {
                model.SelectedArea = RemoteViewModel.AttentionArea;
                await model.ReadAnswersCommand.ExecuteAsync();
                await model.ReadActCommand.ExecuteAsync();
                model.AnswersReviewed = true;
                model.ActReviewed = true;
            }
            else if (page == "Preferences")
            {
                model.SelectedArea = RemoteViewModel.PreferencesArea;
                model.NotificationPrivacy = "Private";
            }

            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            Action<Control>? previousFocus = RemoteApp.FocusAccessibilityElement;
            Control? accessibilityFocus = null;
            RemoteApp.FocusAccessibilityElement = control => accessibilityFocus = control;
            try
            {
                window.Width = 393;
                window.Height = 240;
                Settle(window);
                var scroll = view.GetControl<ScrollViewer>(page + "Scroll");
                if (disclosure is not null)
                {
                    var section = Assert.Single(scroll.GetVisualDescendants().OfType<RemoteExpander>(),
                        expander => expander.Name == disclosure || Equals(expander.Header, disclosure));
                    section.IsExpanded = true;
                    Settle(window);
                }

                RemoteComboBox picker = Assert.Single(scroll.GetVisualDescendants().OfType<RemoteComboBox>(),
                    control => control.IsEffectivelyVisible && control.CreateBridgePeer(voiceOver: true).GetName() == question);
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetAutomationId(picker)));
                picker.BringIntoView();
                Assert.True(picker.Focus());
                Settle(window);
                Vector offset = scroll.Offset;
                Assert.True(offset.Y > 0, route);
                object? initial = SelectedValue();
                Assert.NotNull(initial);

                RemotePickerPresentation? presentation = Open();
                if (native)
                {
                    Assert.NotNull(presentation);
                    Assert.Equal(question, presentation.Name);
                    Assert.Equal(initial, Assert.Single(presentation.Choices, item => item.Selected).Item);
                    Assert.Null(accessibilityFocus);
                    RemotePickerPresentation.CloseNative(picker);
                }
                else
                {
                    Assert.Null(presentation);
                    var back = new RoutedEventArgs(TopLevel.BackRequestedEvent);
                    window.RaiseEvent(back);
                    Assert.True(back.Handled);
                }
                AssertDismissed(initial);

                presentation = Open();
                object choice;
                if (native)
                {
                    var other = presentation!.Choices.First(item => !item.Selected);
                    choice = other.Item;
                    RemotePickerPresentation.Select(picker, other);
                    RemotePickerPresentation.CloseNative(picker);
                }
                else
                {
                    int index = Enumerable.Range(0, picker.ItemCount).First(index => index != picker.SelectedIndex);
                    choice = picker.Items[index]!;
                    var row = Assert.IsAssignableFrom<ComboBoxItem>(picker.ContainerFromIndex(index));
                    Assert.IsAssignableFrom<ISelectionItemProvider>(Peer(row).GetProvider<ISelectionItemProvider>()).Select();
                }
                AssertDismissed(choice);

                presentation = Open();
                if (native)
                {
                    Assert.Equal(choice, Assert.Single(presentation!.Choices, item => item.Selected).Item);
                    RemotePickerPresentation.CloseNative(picker);
                }
                else
                {
                    Assert.Equal(choice, picker.SelectedItem);
                    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                }
                AssertDismissed(choice);
                if (route == "Decision stake") Assert.False(model.MaterialReviewed);
                if (route == "Answer stake") Assert.False(model.AnswersReviewed);
                if (route == "Ready stake") Assert.False(model.ActReviewed);
                return true;

                RemotePickerPresentation? Open()
                {
                    accessibilityFocus = null;
                    Assert.IsAssignableFrom<IInvokeProvider>(picker.CreateBridgePeer(voiceOver: true).GetProvider<IInvokeProvider>()).Invoke();
                    Assert.True(picker.IsDropDownOpen);
                    RemotePickerPresentation? result = RemotePickerPresentation.OpenNative(picker);
                    Assert.Equal(!native, picker.IsDropDownOpen);
                    Settle(window);
                    return result;
                }

                void AssertDismissed(object? selected)
                {
                    Settle(window);
                    Assert.False(picker.IsDropDownOpen);
                    Assert.True(scroll.IsEffectivelyVisible);
                    Assert.Same(picker, window.FocusManager!.GetFocusedElement());
                    Assert.Same(picker, accessibilityFocus);
                    Assert.Equal(offset, scroll.Offset);
                    Assert.Equal(selected, SelectedValue());
                }

                object? SelectedValue() => route switch
                {
                    "Estate" => model.Selected,
                    "Run" => model.InterventionTarget,
                    "Retained request" => model.SelectedIntervention,
                    "Ready action" => Assert.Single(model.ActChoices).Choice,
                    "Decision stake" => model.DecisionStake,
                    "Answer stake" => model.AnswerStake,
                    "Ready stake" => model.ActStake,
                    _ => model.NotificationPrivacy,
                };
            }
            finally
            {
                RemoteApp.FocusAccessibilityElement = previousFocus;
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACheckedPhoneNoticeDismissesThePickerAndFocusesAttention(bool native)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        CancellationToken token = TestContext.Current.CancellationToken;
        RuntimeConnection connection = await connections.PairAsync("192.168.1.20:7443", "fixture", "Test phone", token);
        connections.SaveNotificationPreferences(connection, new("Private", ["decision-needed"]));
        string key = "sha256:" + new string('a', 64);
        var tap = new RemoteNotificationTap(key, Guid.NewGuid().ToString("N"));
        connections.RememberPhoneNotification(connection, tap, []);
        connections.EventToRetrieve = new(EventVocabulary.Format, key, "cursor", "ask", "raised", "2026-11-23T00:00:00Z",
            new(ask.Type, ask.Id, ask.ComputedHash), [], connection.Principal, "decision-needed");

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, new InspectionClock());
            await model.RefreshCommand.ExecuteAsync();
            model.SelectedArea = RemoteViewModel.AttentionArea;
            await model.ReadActCommand.ExecuteAsync();
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            Action? previousDismiss = RemoteApp.DismissNativePicker;
            Action<Control>? previousFocus = RemoteApp.FocusAccessibilityElement;
            Control? focused = null;
            RemoteApp.FocusAccessibilityElement = target => focused = target;
            try
            {
                var attention = view.GetControl<ScrollViewer>("AttentionScroll");
                var section = Assert.Single(attention.GetVisualDescendants().OfType<RemoteExpander>(),
                    expander => Equals(expander.Header, "Ready items: one reviewed act"));
                section.IsExpanded = true;
                Settle(window);
                var picker = Assert.Single(section.GetVisualDescendants().OfType<RemoteComboBox>(),
                    control => control.CreateBridgePeer(voiceOver: true).GetName() ==
                        (native ? "What to do with this item" : "Each answer's decision stake"));
                picker.BringIntoView();
                Assert.True(picker.Focus());
                Settle(window);
                Assert.IsAssignableFrom<IInvokeProvider>(picker.CreateBridgePeer(voiceOver: true).GetProvider<IInvokeProvider>()).Invoke();
                Assert.True(picker.IsDropDownOpen);
                int platformDismissals = 0;
                if (native)
                {
                    Assert.NotNull(RemotePickerPresentation.OpenNative(picker));
                    RemoteApp.DismissNativePicker = () =>
                    {
                        platformDismissals++;
                        RemotePickerPresentation.CloseNative(picker, restoreOrigin: false);
                    };
                }

                await model.OpenPhoneNotificationAsync(tap with { Id = Guid.NewGuid().ToString("N") });
                Settle(window);
                Assert.Equal(0, platformDismissals);
                Assert.Equal(!native, picker.IsDropDownOpen);

                await model.OpenPhoneNotificationAsync(tap);
                Settle(window);
                Assert.Contains("retrieved under current access", model.NotificationOpenMessage, StringComparison.Ordinal);
                Assert.Equal(native ? 1 : 0, platformDismissals);
                Assert.False(picker.IsDropDownOpen);
                Assert.True(attention.IsEffectivelyVisible);
                Assert.Equal(default, attention.Offset);
                Assert.Same(attention.GetVisualDescendants().OfType<RemoteHeading>().First(heading =>
                    heading.Text == "Attention"), focused);
                Assert.Same(focused, window.FocusManager!.GetFocusedElement());
                return true;
            }
            finally
            {
                RemoteApp.DismissNativePicker = previousDismiss;
                RemoteApp.FocusAccessibilityElement = previousFocus;
                window.Close();
            }
        });
    }
}
