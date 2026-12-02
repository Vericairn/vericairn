// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls.Automation.Peers;
using Avalonia.Controls.Primitives;

namespace Vericairn.Remote;

/// <summary>A disclosure header that ignores accessibility activation when disabled.</summary>
public sealed class RemoteDisclosureHeader : ToggleButton
{
    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(ToggleButton);

    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer() => new HeaderPeer(this);

    private sealed class HeaderPeer(RemoteDisclosureHeader owner) : ToggleButtonAutomationPeer(owner), IToggleProvider
    {
        void IToggleProvider.Toggle()
        {
            if (owner.IsEffectivelyEnabled)
                owner.OnClick();
        }
    }
}
