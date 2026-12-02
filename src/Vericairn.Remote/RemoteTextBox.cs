// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;

namespace Vericairn.Remote;

/// <summary>An editor with a native TalkBack role and an activation action for VoiceOver.</summary>
public sealed class RemoteTextBox : TextBox
{
    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(TextBox);

    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer() => CreateBridgePeer(OperatingSystem.IsIOS());

    internal AutomationPeer CreateBridgePeer(bool voiceOver) =>
        voiceOver ? new SpokenEditorPeer(this) : new AndroidEditorPeer(this);

    private class GuardedEditorPeer(RemoteTextBox owner) : TextBoxAutomationPeer(owner), IValueProvider
    {
        void IValueProvider.SetValue(string? value)
        {
            if (owner.IsEffectivelyEnabled && !owner.IsReadOnly)
                SetValue(value);
        }
    }

    private sealed class AndroidEditorPeer(RemoteTextBox owner) : GuardedEditorPeer(owner)
    {
        protected override string GetClassNameCore() => "android.widget.EditText";
    }

    private sealed class SpokenEditorPeer(RemoteTextBox owner) : GuardedEditorPeer(owner), IInvokeProvider
    {
        protected override string GetClassNameCore() => nameof(TextBox);

        protected override string? GetHelpTextCore() =>
            Owner.AcceptsReturn ? "Multi-line text field" : base.GetHelpTextCore();

        // The iOS bridge does not activate an editor through its value provider.
        void IInvokeProvider.Invoke()
        {
            if (Owner.IsEffectivelyEnabled && !Owner.IsReadOnly)
                Owner.Focus();
        }
    }
}
