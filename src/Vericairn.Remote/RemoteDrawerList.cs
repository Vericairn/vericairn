// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Automation.Peers;

namespace Vericairn.Remote;

/// <summary>The destination list handles an accessible activation of the current selection.</summary>
public sealed class RemoteDrawerList : ListBox
{
    /// <summary>Raised when a screen reader activates the already-selected destination.</summary>
    public event EventHandler? CurrentDestinationInvoked;

    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(ListBox);
    /// <inheritdoc />
    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) => new DestinationItem(this);

    private sealed class DestinationItem(RemoteDrawerList drawer) : ListBoxItem
    {
        protected override Type StyleKeyOverride => typeof(ListBoxItem);
        protected override AutomationPeer OnCreateAutomationPeer() => new DestinationPeer(this);

        private void InvokeCurrentDestination() => drawer.CurrentDestinationInvoked?.Invoke(drawer, EventArgs.Empty);

        private sealed class DestinationPeer(DestinationItem owner) : ListItemAutomationPeer(owner), ISelectionItemProvider
        {
            void ISelectionItemProvider.Select()
            {
                if (!owner.IsEffectivelyEnabled) return;

                // SelectionChanged already handles navigation when the destination changes.
                if (owner.IsSelected) owner.InvokeCurrentDestination();
                else base.Select();
            }
        }
    }
}
