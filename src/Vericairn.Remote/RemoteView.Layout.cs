// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Vericairn.Remote;

public partial class RemoteView
{
    private IInputPane? overlayKeyboard;

    private void ConfigureKeyboardLayout()
    {
        AddHandler(GotFocusEvent, (_, _) =>
            Dispatcher.UIThread.Post(BringFocusedFieldIntoView, DispatcherPriority.Loaded));
        this.GetControl<Grid>("Screen").SizeChanged += (_, args) =>
        {
            // Focus can arrive before the keyboard has finished resizing the scroll viewport.
            if (args.NewSize.Height < args.PreviousSize.Height)
                Dispatcher.UIThread.Post(BringFocusedFieldIntoView, DispatcherPriority.Loaded);
        };

        AttachedToVisualTree += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not { InputPane: { } keyboard } top) return;
            // iOS overlays the keyboard. Android does so in edge-to-edge windows and resizes older windows itself.
            if (!OperatingSystem.IsIOS() &&
                (!OperatingSystem.IsAndroid() || top.InsetsManager?.DisplaysEdgeToEdge != true)) return;
            overlayKeyboard = keyboard;
            keyboard.StateChanged += KeyboardChanged;
            ResizeForKeyboard(keyboard.State, keyboard.OccludedRect);
        };

        DetachedFromVisualTree += (_, _) =>
        {
            if (overlayKeyboard is not { } keyboard) return;
            keyboard.StateChanged -= KeyboardChanged;
            overlayKeyboard = null;
            SetKeyboardHeight(0);
        };
    }

    private void KeyboardChanged(object? sender, InputPaneStateEventArgs args) =>
        ResizeForKeyboard(args.NewState, args.EndRect);

    private void ResizeForKeyboard(InputPaneState state, Rect occlusion)
    {
        double height = state == InputPaneState.Open ? occlusion.Height : 0;
        // iOS includes the home-indicator inset in the keyboard frame. Android already removes its navigation bar.
        if (OperatingSystem.IsIOS() && TopLevel.GetTopLevel(this) is { } top)
        {
            height = Math.Min(height, top.ClientSize.Height - occlusion.Y);
            height -= top.InsetsManager?.SafeAreaPadding.Bottom ?? 0;
        }
        SetKeyboardHeight(height);
    }

    internal void SetKeyboardHeight(double height) =>
        this.GetControl<Grid>("Screen").Margin = new Thickness(0, 0, 0, Math.Max(0, height));

    // Android normally consumes Back in the IME before routing it to Avalonia.
    private bool DismissKeyboard()
    {
        if (TopLevel.GetTopLevel(this) is not { InputPane.State: InputPaneState.Open, FocusManager: { } focus } ||
            focus.GetFocusedElement() is not TextBox) return false;
        focus.Focus(null);
        return true;
    }

    private void BringFocusedFieldIntoView()
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox field ||
            !this.IsVisualAncestorOf(field)) return;
        var fieldBounds = new Rect(field.Bounds.Size);
        if (AutomationProperties.GetLabeledBy(field) is Control label &&
            label.TranslatePoint(default, field) is { Y: < 0 } origin &&
            field.FindAncestorOfType<ScrollViewer>() is { } scroll &&
            fieldBounds.Height - origin.Y <= scroll.Viewport.Height)
        {
            fieldBounds = new Rect(0, origin.Y, fieldBounds.Width, fieldBounds.Height - origin.Y);
        }
        field.BringIntoView(fieldBounds);
    }
}
