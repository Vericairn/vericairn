// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Presenters;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Vericairn.Remote;

public partial class RemoteView
{
    private IInputPane? overlayKeyboard;

    private void ChooseDecisionOption(object? sender, RoutedEventArgs args)
    {
        if (sender is RadioButton { IsChecked: true, DataContext: string option } && model is { CanEditDecision: true } current)
            current.SelectedDecisionOption = option;
    }

    private void ConfigureKeyboardLayout()
    {
        AddHandler(TappedEvent, ClearFocusOutsideTextBox, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(GotFocusEvent, (_, _) =>
            Dispatcher.UIThread.Post(BringFocusedFieldIntoView, DispatcherPriority.Loaded));
        AddHandler(ScrollViewer.ScrollChangedEvent, (_, args) =>
        {
            // Focus can arrive before the keyboard has finished resizing the scroll viewport.
            if (args.ViewportDelta.Y < 0 && args.Source == ViewportFor(page))
                Dispatcher.UIThread.Post(BringFocusedFieldIntoView, DispatcherPriority.Loaded);
        });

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

    private void ClearFocusOutsideTextBox(object? sender, TappedEventArgs args)
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager is not { } focus ||
            focus.GetFocusedElement() is not TextBox field || !this.IsVisualAncestorOf(field) ||
            args.Source is not Visual target || target == field || field.IsVisualAncestorOf(target)) return;

        focus.Focus(null);
    }

    // Android normally consumes Back in the IME before routing it to Avalonia.
    private bool DismissKeyboard()
    {
        bool insetVisible = this.GetControl<Grid>("Screen").Margin.Bottom > 0;
        if (TopLevel.GetTopLevel(this) is not { FocusManager: { } focus } top ||
            (!insetVisible && top.InputPane?.State != InputPaneState.Open) ||
            focus.GetFocusedElement() is not TextBox) return false;
        focus.Focus(null);
        return true;
    }

    private void BringFocusedFieldIntoView()
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox field ||
            !this.IsVisualAncestorOf(field) || field.FindAncestorOfType<ScrollViewer>() is not { } scroll) return;
        // Keep the pairing choices with the last field when all of them fit above the keyboard.
        if (field.Parent is StackPanel { Name: "PairingActions" } actions && actions.Bounds.Height <= scroll.Viewport.Height)
        {
            actions.BringIntoView();
            return;
        }
        var fieldBounds = new Rect(field.Bounds.Size);
        // A long statement can be taller than the viewport. Keep its editing position visible.
        if (fieldBounds.Height > scroll.Viewport.Height &&
            field.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() is { } presenter)
        {
            presenter.BringIntoView(presenter.CursorRectangle);
            return;
        }
        if (AutomationProperties.GetLabeledBy(field) is Control label &&
            label.TranslatePoint(default, field) is { Y: < 0 } origin &&
            fieldBounds.Height - origin.Y <= scroll.Viewport.Height)
        {
            fieldBounds = new Rect(0, origin.Y, fieldBounds.Width, fieldBounds.Height - origin.Y);
        }
        field.BringIntoView(fieldBounds);
    }

    private void BringOutcomeIntoView(string outcomeName, string scrollName)
    {
        BringOutcomeIntoView(this.GetControl<TextBlock>(outcomeName), this.GetControl<ScrollViewer>(scrollName));
    }

    private void BringAttentionAcknowledgmentIntoView()
    {
        if (page != Page.Attention || ViewportFor(page) is not { } scroll) return;
        var outcome = scroll.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text =>
            text.Name == "AttentionAcknowledgmentOutcome" && text.IsEffectivelyVisible);
        if (outcome is not null) BringOutcomeIntoView(outcome, scroll);
    }

    private void BringSubjectOpenOutcomeIntoView()
    {
        if (ViewportFor(page) is not { } scroll) return;
        if (page == Page.WorkDetail)
        {
            BringOutcomeIntoView(this.GetControl<TextBlock>("WorkDetailSubjectOpenOutcome"), scroll);
            return;
        }

        var outcome = scroll.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text =>
            text.Name is "HomeSubjectOpenActionOutcome" or "AttentionSubjectOpenActionOutcome" && text.IsEffectivelyVisible);
        if (outcome?.GetVisualParent()?.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
            Equals(button.Content, "Open subject")) is { } action)
        {
            action.Focus();
            BringActionOutcomeIntoView(action, outcome, scroll);
            FocusForAccessibility(action);
        }
    }

    private static void BringOutcomeIntoView(TextBlock outcome, ScrollViewer scroll)
    {
        if (!outcome.IsEffectivelyVisible)
            return;

        // Start with the first screen of an outcome that needs scrolling at large text sizes.
        double height = Math.Min(outcome.Bounds.Height, scroll.Viewport.Height);
        outcome.BringIntoView(new Rect(0, 0, outcome.Bounds.Width, height));
    }
}

internal static class RemoteAttentionLayout
{
    public static IMultiValueConverter FeedbackForNotice { get; } =
        new FuncMultiValueConverter<object, string?>((IReadOnlyList<object?> values) =>
            values.Count == 2 && values[0] is Vericairn.Protocol.AttentionNotice notice &&
            values[1] is RemoteAttentionFeedback outcome && outcome.Matches(notice) ? outcome.Message : null);
}

internal static class RemoteDecisionLayout
{
    public static IMultiValueConverter IsOfferedAnswerSelected { get; } =
        new FuncMultiValueConverter<string, bool>((IReadOnlyList<string?> values) =>
            values.Count == 2 && string.Equals(values[0], values[1], StringComparison.Ordinal));

    public static IMultiValueConverter DecisionActionWidth { get; } =
        new FuncMultiValueConverter<double, double>((IReadOnlyList<double> values) =>
        {
            if (values.Count != 2 || values[0] <= 0 || values[1] <= 0) return double.NaN;
            double width = values[0];
            double scaledMinimum = 145 * values[1] / 16;
            return width >= 2 * scaledMinimum + 8 ? Math.Floor((width - 8) / 2) : width;
        });
}
