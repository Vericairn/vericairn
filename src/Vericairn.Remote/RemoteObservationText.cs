// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;

namespace Vericairn.Remote;

/// <summary>An observation with a stable accessible name and a separate result.</summary>
public sealed class RemoteObservationText : TextBlock
{
    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(TextBlock);

    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer() => CreateBridgePeer(OperatingSystem.IsIOS());

    internal AutomationPeer CreateBridgePeer(bool voiceOver) =>
        voiceOver ? new SpokenObservationPeer(this) : new ObservationPeer(this);

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty && ControlAutomationPeer.FromElement(this) is { } peer)
        {
            if (peer is SpokenObservationPeer)
                peer.RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, change.OldValue, change.NewValue);
            else
                RemoteAndroidAutomation.RefreshState(peer);
        }
    }

    private class ObservationPeer(RemoteObservationText owner) : ControlAutomationPeer(owner)
    {
        protected string? Observation => ((RemoteObservationText)Owner).Text;
        protected override string GetClassNameCore() => nameof(TextBlock);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;

        // Android would use a value provider's result in place of the node's name.
        protected override string? GetHelpTextCore() => RemoteAndroidAutomation.NameWithHelp(GetName(), Observation);
    }

    private sealed class SpokenObservationPeer(RemoteObservationText owner) : ObservationPeer(owner), IValueProvider
    {
        protected override string? GetHelpTextCore() => null;
        bool IValueProvider.IsReadOnly => true;
        string? IValueProvider.Value => Observation;
        void IValueProvider.SetValue(string? value) => throw new InvalidOperationException("An observation is read-only.");
    }
}
