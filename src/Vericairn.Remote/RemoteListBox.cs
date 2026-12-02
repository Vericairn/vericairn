// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Automation.Peers;

namespace Vericairn.Remote;

/// <summary>A list whose rows can be selected safely through mobile accessibility.</summary>
public class RemoteListBox : ListBox
{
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
        protected override AutomationPeer OnCreateAutomationPeer() => new RowPeer(this);

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (ControlAutomationPeer.FromElement(this) is not { } peer) return;
            if (change.Property == AutomationProperties.NameProperty)
                peer.RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, change.OldValue, peer.GetName());
            else if (change.Property == IsSelectedProperty && !OperatingSystem.IsIOS())
                RemoteAndroidAutomation.RefreshState(peer);
        }

        private void InvokeSelected() => list.InvokeSelectedItem();

        private sealed class RowPeer(RemoteListItem owner) : ListItemAutomationPeer(owner), ISelectionItemProvider
        {
            void ISelectionItemProvider.Select()
            {
                // The iOS bridge can select a named row even when its parent list is disabled.
                if (!owner.IsEffectivelyEnabled) return;
                if (owner.IsSelected) owner.InvokeSelected();
                else base.Select();
            }
        }
    }
}
