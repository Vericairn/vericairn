// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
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
        this.GetControl<Grid>("Screen").SizeChanged += (_, args) =>
        {
            // Focus can arrive before the keyboard has finished resizing the scroll viewport.
            if (args.NewSize.Height < args.PreviousSize.Height)
                Dispatcher.UIThread.Post(BringFocusedFieldIntoView, DispatcherPriority.Loaded);
        };

        AttachedToVisualTree += (_, _) =>
        {
            // Android's edge-to-edge window keeps its full height when the IME comes up.
            if (!OperatingSystem.IsAndroid() || TopLevel.GetTopLevel(this) is not { } top ||
                top.InsetsManager?.DisplaysEdgeToEdge != true || top.InputPane is not { } keyboard) return;
            overlayKeyboard = keyboard;
            keyboard.StateChanged += KeyboardChanged;
            SetKeyboardHeight(keyboard.State == InputPaneState.Open ? keyboard.OccludedRect.Height : 0);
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
        SetKeyboardHeight(args.NewState == InputPaneState.Open ? args.EndRect.Height : 0);

    private void SetKeyboardHeight(double height)
    {
        // Android's input pane height already excludes the navigation bar. The TopLevel applies the system-bar safe area separately.
        this.GetControl<Grid>("Screen").Margin = new Thickness(0, 0, 0, height);
    }

    private void BringFocusedFieldIntoView()
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox field && this.IsVisualAncestorOf(field))
            field.BringIntoView();
    }
}
