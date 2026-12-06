// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace Vericairn.Remote;

/// <summary>Keeps the visual backdrop while an open drawer has the only accessible subtree.</summary>
public sealed class RemoteModalHost : Grid
{
    private Control? overlay;

    internal void SetOverlay(Control? active)
    {
        overlay = active;
        if (ControlAutomationPeer.FromElement(this) is ModalPeer peer) peer.OverlayChanged();
    }

    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer() => new ModalPeer(this);

    private sealed class ModalPeer(RemoteModalHost owner) : ControlAutomationPeer(owner)
    {
        internal void OverlayChanged() => InvalidateChildren();

        protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() =>
            owner.overlay is { } overlay && CreatePeerForElement(overlay) is { } peer
                ? [peer]
                : base.GetChildrenCore();
    }
}
