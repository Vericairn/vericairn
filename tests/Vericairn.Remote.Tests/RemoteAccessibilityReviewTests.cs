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
                Assert.Equal(AutomationControlType.Header, Peer(heading).GetAutomationControlType());
                Assert.Equal(heading.Text + ", heading level 1", Peer(heading).GetName());

                var checkbox = view.GetControl<RemoteCheckBox>("DecisionConfirmation");
                var confirmation = Peer(checkbox);
                Assert.Equal(AutomationControlType.CheckBox, confirmation.GetAutomationControlType());
                Assert.Equal(AutomationProperties.GetName(checkbox), confirmation.GetName());
                Assert.Null(confirmation.GetProvider<IValueProvider>());
                var toggle = Assert.IsAssignableFrom<IToggleProvider>(confirmation.GetProvider<IToggleProvider>());
                Assert.Equal(ToggleState.On, toggle.ToggleState);

                var voiceOver = checkbox.CreateBridgePeer(voiceOver: true);
                Assert.Equal(confirmation.GetName() + ", checkbox", voiceOver.GetName());
                var state = Assert.IsAssignableFrom<IValueProvider>(voiceOver.GetProvider<IValueProvider>());
                Assert.Equal("Checked", state.Value);
                model.MaterialReviewed = false;
                Assert.Equal(ToggleState.Off, toggle.ToggleState);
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
    public async Task TheStakePickerUsesItsVisibleLabelAndOpensThroughAccessibleActivation()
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
                RemoteComboBox picker = Assert.Single(field.Children.OfType<RemoteComboBox>());
                Assert.Same(label, AutomationProperties.GetLabeledBy(picker));
                Assert.IsAssignableFrom<IInvokeProvider>(Peer(picker).GetProvider<IInvokeProvider>());
                var peer = picker.CreateBridgePeer(voiceOver: true);
                Assert.Equal(label.Text, peer.GetName());
                Assert.IsAssignableFrom<IExpandCollapseProvider>(peer.GetProvider<IExpandCollapseProvider>());
                var activation = Assert.IsAssignableFrom<IInvokeProvider>(peer.GetProvider<IInvokeProvider>());
                activation.Invoke();
                Assert.True(picker.IsDropDownOpen);
                activation.Invoke();
                Assert.False(picker.IsDropDownOpen);
                picker.SetCurrentValue(ComboBox.IsEnabledProperty, false);
                activation.Invoke();
                Assert.False(picker.IsDropDownOpen);
                picker.SetCurrentValue(ComboBox.IsEnabledProperty, true);

                Assert.NotEqual(RemoteViewModel.DecisionStakes[0], model.DecisionStake);
                // Selecting a new option or selecting the current one both close the popup.
                for (int selection = 0; selection < 2; selection++)
                {
                    activation.Invoke();
                    Settle(window);
                    Assert.True(picker.IsDropDownOpen);
                    var option = Assert.IsAssignableFrom<ComboBoxItem>(picker.ContainerFromIndex(0));
                    var optionPeer = Peer(option);
                    var choice = Assert.IsAssignableFrom<ISelectionItemProvider>(optionPeer.GetProvider<ISelectionItemProvider>());
                    int refreshes = 0;
                    optionPeer.PropertyChanged += (_, change) =>
                    {
                        if (change.Property == AutomationElementIdentifiers.NameProperty) refreshes++;
                    };
                    if (selection == 0)
                    {
                        AutomationProperties.SetName(option, "Updated option label");
                        Assert.Equal("Updated option label", optionPeer.GetName());
                        Assert.Equal(1, refreshes);
                        refreshes = 0;
                    }
                    option.IsEnabled = false;
                    choice.Select();
                    Assert.True(picker.IsDropDownOpen);
                    option.IsEnabled = true;
                    choice.Select();
                    Assert.Equal(option.Content, model.DecisionStake);
                    Assert.False(picker.IsDropDownOpen);
                    if (selection == 0) Assert.Equal(1, refreshes);
                }
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task PairingValidationIsALiveRegionAndUsesTheNativeAnnouncement()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root) { PairFailure = new ArgumentException("Enter a new pairing code.") };
        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections)
            {
                Address = "192.168.1.20:7443",
                Code = "fixture",
                DeviceName = "Test phone",
            };
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var announced = new List<string>();
            Action<string>? prior = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = announced.Add;
            try
            {
                await model.PairCommand.ExecuteAsync();
                Assert.Contains("Enter a new pairing code.", model.PairingMessage, StringComparison.Ordinal);
                Assert.Contains(model.PairingMessage, announced);
                var feedback = view.GetControl<TextBlock>("PairingResult");
                Assert.Equal(model.PairingMessage, feedback.Text);
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(feedback));
                return true;
            }
            finally
            {
                RemoteApp.AnnounceSigningStatus = prior;
                window.Close();
            }
        });
    }

    [Fact]
    public async Task PermissionDenialAndFeedFailureUseTheNativeAnnouncementOnce()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "fixture", "Test phone", CancellationToken.None);
        connections.SaveNotificationPreferences(phone, new("Private", ["decision-needed"]));
        await fixture.UiAsync(async () =>
        {
            var presenter = new NotificationPresenter { CanShow = false };
            var model = new RemoteViewModel(connections, presenter: presenter);
            (Window window, _) = RemoteFixtures.Show(model);
            var announced = new List<string>();
            var feed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Action<string>? prior = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = announced.Add;
            const string failure = "This runtime does not serve Remote notifications.";
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(RemoteViewModel.NotificationMessage) && model.NotificationMessage == failure)
                    feed.TrySetResult();
            };
            try
            {
                // A permission refusal can arrive while another section is open.
                presenter.CanShow = true;
                model.NotificationPermissionChanged();
                presenter.CanShow = false;
                model.NotificationPermissionChanged();
                model.NotificationPermissionChanged();
                Assert.Equal(presenter.PermissionBlockedMessage, Assert.Single(announced));

                presenter.CanShow = true;
                model.SetNotificationForeground(true);
                await model.RefreshCommand.ExecuteAsync();
                await feed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Assert.Single(announced, message => message == failure);
                return true;
            }
            finally
            {
                RemoteApp.AnnounceSigningStatus = prior;
                model.Selected = null;
                window.Close();
            }
        });
    }

    [Fact]
    public async Task PolicyRefreshFailureUsesTheNativeAnnouncement()
    {
        using var policy = new PolicyFixture();
        var seed = new RemotePolicySeed(policy);
        using var connections = new FakeConnections(policy.Estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedAttention = Assert.Single(model.Attention, row => row.Notice?.Policy?.Finding.Policy.Id == seed.Missed.Id);
            await model.OpenAttentionCommand.ExecuteAsync();
            (Window window, _) = RemoteFixtures.Show(model);
            var announced = new List<string>();
            Action<string>? prior = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = announced.Add;
            try
            {
                connections.Checks.Enqueue((ConnectionStates.Denied, "Device access changed."));
                await model.RefreshPolicyCommand.ExecuteAsync();
                Assert.Contains("Current access is unavailable", model.PolicyMessage, StringComparison.Ordinal);
                Assert.Equal(model.PolicyMessage, Assert.Single(announced));
                return true;
            }
            finally
            {
                RemoteApp.AnnounceSigningStatus = prior;
                window.Close();
            }
        });
    }

    [Fact]
    public async Task HandoffFailureUsesTheNativeAnnouncement()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root) { LoseDesktopHandoffResponse = true };
        RemoteInspectionSeed.Assign(estate);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedAssignment = Assert.Single(model.Assignments);
            await model.OpenAssignmentCommand.ExecuteAsync();
            await model.ComposeWorkHandoffCommand.ExecuteAsync();
            model.HandoffTask = "Inspect the result";
            model.HandoffReason = "Check the current originals";
            (Window window, _) = RemoteFixtures.Show(model);
            var announced = new List<string>();
            Action<string>? prior = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = announced.Add;
            try
            {
                await model.PrepareHandoffCommand.ExecuteAsync();
                Assert.Contains("uncertain", model.HandoffMessage, StringComparison.Ordinal);
                Assert.Equal(model.HandoffMessage, Assert.Single(announced));
                return true;
            }
            finally
            {
                RemoteApp.AnnounceSigningStatus = prior;
                window.Close();
            }
        });
    }

    private sealed class NotificationPresenter : IRemoteNotificationPresenter
    {
        public bool CanShow { get; set; }
        public string PermissionBlockedMessage => "Phone permission was denied. Notifications are off.";
        public void RequestPermission() { }
        public void Show(RemoteNotificationTap tap) { }
        public void Clear() { }
    }
}
