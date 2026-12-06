// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.iOS;
using Avalonia.Threading;
using Foundation;
using UIKit;

namespace Vericairn.Remote.iOS;

public partial class RemoteIosApplication
{
    private static IDisposable ObserveNativePickerOpening() =>
        ComboBox.IsDropDownOpenProperty.Changed.AddClassHandler<RemoteComboBox>((picker, change) =>
        {
            if (change.GetNewValue<bool>())
                Dispatcher.UIThread.Post(() => PresentPicker(picker));
        });

    private static void PresentPicker(RemoteComboBox picker)
    {
        if (TopLevel.GetTopLevel(picker)?.TryGetPlatformHandle() is not UIViewControlHandle { View: AvaloniaView view } ||
            view.Window?.RootViewController is not { PresentedViewController: null } presenter ||
            RemotePickerPresentation.OpenNative(picker) is not { } presentation)
            return;

        // Avalonia exposes elements for the overlay popup but UIKit does not reliably hit or focus them.
        // Present real table rows for touch, VoiceOver and XCTest, using the existing selection binding.
        var choices = new PickerController(presentation, choice => RemotePickerPresentation.Select(picker, choice), restoreOrigin =>
        {
            RemoteApp.DismissNativePicker = null;
            RemotePickerPresentation.CloseNative(picker, restoreOrigin);
        });
        var navigation = new UINavigationController(choices) { ModalPresentationStyle = UIModalPresentationStyle.FullScreen };
        RemoteApp.DismissNativePicker = choices.DismissForNavigation;
        presenter.PresentViewController(navigation, true, null);
    }

    private sealed class PickerController(
        RemotePickerPresentation presentation, Action<RemotePickerChoice> choose, Action<bool> onDismissed)
        : UITableViewController(UITableViewStyle.InsetGrouped)
    {
        private bool dismissing;
        private bool restoreOrigin = true;

        public override void ViewDidLoad()
        {
            base.ViewDidLoad();
            Title = presentation.Name;
            NavigationItem.LeftBarButtonItem = new UIBarButtonItem(UIBarButtonSystemItem.Cancel, (_, _) => Close());
            TableView.RowHeight = UITableView.AutomaticDimension;
            TableView.EstimatedRowHeight = 64;
        }

        public override void ViewWillAppear(bool animated)
        {
            base.ViewWillAppear(animated);
            for (int index = 0; index < presentation.Choices.Count; index++)
            {
                if (!presentation.Choices[index].Selected) continue;
                TableView.ScrollToRow(NSIndexPath.FromRowSection(index, 0), UITableViewScrollPosition.Middle, false);
                break;
            }
        }

        public override nint RowsInSection(UITableView tableView, nint section) => presentation.Choices.Count;

        public override UITableViewCell GetCell(UITableView tableView, NSIndexPath indexPath)
        {
            RemotePickerChoice choice = presentation.Choices[indexPath.Row];
            return new PickerCell(choice, () => Close(choice));
        }

        public override void RowSelected(UITableView tableView, NSIndexPath indexPath) =>
            Close(presentation.Choices[indexPath.Row]);

        [Export("accessibilityPerformEscape")]
        public bool CancelFromAccessibility()
        {
            Close();
            return true;
        }

        internal void DismissForNavigation()
        {
            restoreOrigin = false;
            Close(animated: false);
        }

        private void Close(RemotePickerChoice? choice = null, bool animated = true)
        {
            if (dismissing) return;
            dismissing = true;
            DismissViewController(animated, () =>
            {
                // The destination heading can receive VoiceOver focus once the native picker has left.
                if (restoreOrigin && choice is not null) choose(choice);
                onDismissed(restoreOrigin);
            });
        }
    }

    private sealed class PickerCell : UITableViewCell
    {
        private readonly Action choose;

        internal PickerCell(RemotePickerChoice choice, Action choose)
        {
            this.choose = choose;
            UIListContentConfiguration content = DefaultContentConfiguration;
            content.Text = choice.Name;
            content.TextProperties.NumberOfLines = 0;
            ContentConfiguration = content;
            ContentView.HeightAnchor.ConstraintGreaterThanOrEqualTo(48).Active = true;
            Accessory = choice.Selected ? UITableViewCellAccessory.Checkmark : UITableViewCellAccessory.None;
            IsAccessibilityElement = true;
            AccessibilityIdentifier = choice.AutomationId;
            AccessibilityLabel = choice.Name;
            AccessibilityTraits = UIAccessibilityTrait.Button |
                (choice.Selected ? UIAccessibilityTrait.Selected : UIAccessibilityTrait.None);
        }

        [Export("accessibilityActivate")]
        public bool ChooseFromAccessibility()
        {
            choose();
            return true;
        }
    }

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
