// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Vericairn.Remote;

public partial class RemoteView
{
    private TopLevel? navigationHost;

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        navigationHost = TopLevel.GetTopLevel(this);
        if (navigationHost is not null) navigationHost.BackRequested += BackRequested;
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (navigationHost is not null) navigationHost.BackRequested -= BackRequested;
        navigationHost = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void BackRequested(object? sender, RoutedEventArgs args)
    {
        if (!args.Handled && model is not null) args.Handled = model.NavigateBack();
    }
}
