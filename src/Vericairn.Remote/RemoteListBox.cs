// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Automation.Peers;
using Avalonia.VisualTree;

namespace Vericairn.Remote;

/// <summary>A list whose rows can be selected safely through mobile accessibility.</summary>
public class RemoteListBox : ListBox
{
    /// <summary>On iOS, separates a card's summary and individual actions in the accessibility tree.</summary>
    public bool HasCardActions { get; set; }

    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(ListBox);
    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer() => new ListPeer(this);
    /// <inheritdoc />
    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) => new RemoteListItem(this);

    /// <summary>Handles accessible reactivation of an already selected item.</summary>
    protected virtual void InvokeSelectedItem() { }

    private sealed class ListPeer(RemoteListBox owner) : ListBoxAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => "android.widget.ListView";
    }

    private sealed class RemoteListItem(RemoteListBox list) : ListBoxItem
    {
        protected override Type StyleKeyOverride => typeof(ListBoxItem);
        protected override AutomationPeer OnCreateAutomationPeer() => CreateBridgePeer(OperatingSystem.IsIOS());

        internal AutomationPeer CreateBridgePeer(bool voiceOver) => new RowPeer(this, voiceOver && list.HasCardActions);

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (ControlAutomationPeer.FromElement(this) is not { } peer) return;
            if (change.Property == AutomationProperties.NameProperty)
            {
                peer.RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, change.OldValue, peer.GetName());
                if (OperatingSystem.IsIOS() && list.HasCardActions &&
                    this.FindDescendantOfType<RemoteCardSummary>() is { } summary)
                    ControlAutomationPeer.FromElement(summary)?.RaisePropertyChangedEvent(
                        AutomationElementIdentifiers.NameProperty, change.OldValue, peer.GetName());
            }
            else if (change.Property == IsSelectedProperty && !OperatingSystem.IsIOS())
                RemoteAndroidAutomation.RefreshState(peer);
        }

        private void InvokeSelected() => list.InvokeSelectedItem();

        private sealed class RowPeer(RemoteListItem owner, bool exposeActions) : ListItemAutomationPeer(owner), ISelectionItemProvider
        {
            protected override object? GetProviderCore(Type providerType) =>
                // Avalonia's iOS bridge makes a named selection item a leaf, hiding every action inside it.
                exposeActions && providerType == typeof(ISelectionItemProvider) ? null : base.GetProviderCore(providerType);

            void ISelectionItemProvider.Select()
            {
                // The iOS bridge can select a named row even when its parent list is disabled.
                if (!owner.IsEffectivelyEnabled) return;
                if (owner.IsSelected) owner.InvokeSelected();
                else base.Select();
            }
        }
    }

    internal static AutomationPeer CreateRowBridgePeer(ListBoxItem item, bool voiceOver) =>
        ((RemoteListItem)item).CreateBridgePeer(voiceOver);
}

/// <summary>Groups the visible parts of an action card's summary into one VoiceOver swipe.</summary>
public sealed class RemoteCardSummary : StackPanel
{
    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(StackPanel);

    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer() => CreateBridgePeer(OperatingSystem.IsIOS());

    internal AutomationPeer CreateBridgePeer(bool voiceOver) => new SummaryPeer(this, voiceOver);

    private sealed class SummaryPeer(RemoteCardSummary owner, bool voiceOver) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore()
        {
            if (!voiceOver) return base.GetAutomationControlTypeCore();
            return GetHeadingLevel() > 0 ? AutomationControlType.Header : AutomationControlType.Text;
        }

        protected override string? GetNameCore() => voiceOver && owner.FindAncestorOfType<ListBoxItem>() is { } row
            ? AutomationProperties.GetName(row)
            : base.GetNameCore();

        protected override bool IsControlElementCore() => voiceOver;
        protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() => voiceOver ? null : base.GetChildrenCore();
    }
}
