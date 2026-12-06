// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Remote;

/// <summary>The destination list handles an accessible activation of the current selection.</summary>
public sealed class RemoteDrawerList : RemoteListBox
{
    /// <summary>Raised when a screen reader activates the already-selected destination.</summary>
    public event EventHandler? CurrentDestinationInvoked;

    /// <inheritdoc />
    protected override void InvokeSelectedItem() => CurrentDestinationInvoked?.Invoke(this, EventArgs.Empty);
}
