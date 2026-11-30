// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Android.Content;
using Android.Views;
using Android.Views.Accessibility;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Android;

namespace Vericairn.Remote.Android;

public sealed partial class RemoteActivity
{
    private static void FocusAccessibilityElement(Control target)
    {
        var handle = TopLevel.GetTopLevel(target)?.TryGetPlatformHandle() as AndroidViewControlHandle;
        View? view = handle?.View;
        // Avalonia's platform handle is its surface, a native child of the accessibility host.
        while (view is not null && view is not AvaloniaView) view = view.Parent as View;
        if (view is null || !view.IsAttachedToWindow ||
            view.Context?.GetSystemService(Context.AccessibilityService) is not AccessibilityManager { IsTouchExplorationEnabled: true } ||
            ControlAutomationPeer.CreatePeerForElement(target) is not { } peer)
            return;

        if (OperatingSystem.IsAndroidVersionAtLeast(34) && peer.GetAutomationId() is { Length: > 0 } id && FocusVirtualNode(view, id))
            return;

        // Android 13 and earlier have no public in-process way to address a virtual descendant directly.
        RemoteApp.AnnounceSigningStatus?.Invoke(peer.GetName());
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android34.0")]
    private static bool FocusVirtualNode(View view, string id)
    {
        using AccessibilityNodeInfo? root = view.CreateAccessibilityNodeInfo();
        if (root is null) return false;
        root.SetQueryFromAppProcessEnabled(view, true);
        return FocusById(root, id);
    }

    private static bool FocusById(AccessibilityNodeInfo node, string id)
    {
        if (node.ViewIdResourceName == id)
            return node.PerformAction(global::Android.Views.Accessibility.Action.AccessibilityFocus);
        for (int index = 0; index < node.ChildCount; index++)
        {
            using AccessibilityNodeInfo? child = node.GetChild(index);
            if (child is not null && FocusById(child, id)) return true;
        }
        return false;
    }
}
