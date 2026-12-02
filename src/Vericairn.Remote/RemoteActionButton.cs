// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;

namespace Vericairn.Remote;

/// <summary>A button whose automation action respects its effective enabled state.</summary>
public sealed class RemoteActionButton : Button
{
    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(Button);

    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer() => new ActionPeer(this);

    private sealed class ActionPeer(RemoteActionButton owner) : ButtonAutomationPeer(owner), IInvokeProvider
    {
        protected override string GetClassNameCore() => nameof(Button);

        void IInvokeProvider.Invoke()
        {
            // The iOS bridge can forward activation even when the button is disabled.
            if (owner.IsEffectivelyEnabled)
                Invoke();
        }
    }
}
