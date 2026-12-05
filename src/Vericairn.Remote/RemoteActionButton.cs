// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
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
    protected override AutomationPeer OnCreateAutomationPeer() => new ActionPeer(this, OperatingSystem.IsIOS());

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // Both mobile bridges use this event to update an already exposed button label.
        if (change.Property == AutomationProperties.NameProperty && ControlAutomationPeer.FromElement(this) is { } peer)
            peer.RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, change.OldValue, peer.GetName());
    }

    private sealed class ActionPeer(RemoteActionButton owner, bool voiceOver) : ButtonAutomationPeer(owner), IInvokeProvider
    {
        // Android forwards the native class name to TalkBack.
        protected override string GetClassNameCore() => "android.widget.Button";

        protected override string? GetHelpTextCore()
        {
            string? hint = base.GetHelpTextCore();
            // Android places this in ContentDescription, which TalkBack reads ahead of the name.
            return !voiceOver && !string.IsNullOrWhiteSpace(hint) && GetName() is { Length: > 0 } name
                ? $"{name}. {hint}"
                : hint;
        }

        void IInvokeProvider.Invoke()
        {
            // The iOS bridge can forward activation even when the button is disabled.
            if (owner.IsEffectivelyEnabled)
                Invoke();
        }
    }
}
