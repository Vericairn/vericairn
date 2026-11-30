// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.iOS;
using UIKit;

namespace Vericairn.Remote.iOS;

public partial class RemoteIosApplication
{
    private static void FocusAccessibilityElement(Control target)
    {
        if (!UIAccessibility.IsVoiceOverRunning ||
            TopLevel.GetTopLevel(target)?.TryGetPlatformHandle() is not UIViewControlHandle { View: AvaloniaView view } ||
            ControlAutomationPeer.CreatePeerForElement(target) is not { } peer)
            return;

        if (peer.GetAutomationId() is { Length: > 0 } id && FindElement(view, id) is { } element)
            UIAccessibility.PostNotification(UIAccessibilityPostNotification.LayoutChanged, element);
    }

    private static UIAccessibilityElement? FindElement(IUIAccessibilityContainer container, string id)
    {
        nint count = container.AccessibilityElementCount();
        for (nint index = 0; index < count; index++)
        {
            var child = container.GetAccessibilityElementAt(index);
            if (child is UIAccessibilityElement { IsAccessibilityElement: true } element && element.AccessibilityIdentifier == id)
                return element;
            if (child is IUIAccessibilityContainer nested && FindElement(nested, id) is { } descendant)
                return descendant;
        }
        return null;
    }
}
