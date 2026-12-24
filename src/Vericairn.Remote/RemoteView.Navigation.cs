// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vericairn.Presentation;

namespace Vericairn.Remote;

public partial class RemoteView
{
    private enum Page
    {
        None, Pairing, Home, Attention, NoticeAttention, Work, WorkDetail, Product, CompanionCatalog, CompanionCollection, CompanionItem, Nodes, Handoffs, Preferences,
        Policy, Decision, CutReview, Intervention, HandoffForm, ApprovalPreferences, ApprovalNoticeAttention,
    }

    private sealed record FocusOrigin(Control Control, string? RowKey);
    private sealed record Viewport(Vector Offset, FocusOrigin? Origin);

    private TopLevel? navigationHost;
    private Page page;
    private bool ShowingAttention => page is Page.Attention or Page.NoticeAttention or Page.ApprovalNoticeAttention;
    private bool ShowingPreferences => page is Page.Preferences or Page.ApprovalPreferences;
    private readonly List<Page> routes = [];
    private readonly Dictionary<Page, Viewport> suspendedViewports = [];
    private FocusOrigin? viewportOrigin;
    private Viewport? restoringViewport;
    private Viewport? handoffRefreshOrigin;
    private Action? restoreCompanionViewport;
    private int routeChange;
    private int accessibilityTargetId;

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        navigationHost = TopLevel.GetTopLevel(this);
        if (navigationHost is not null) navigationHost.BackRequested += BackRequested;
        UpdatePage();
        // The page is presented again after a detachment revoked every review.
        model?.PresentSigningSurface(page.ToString());
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (navigationHost is not null) navigationHost.BackRequested -= BackRequested;
        navigationHost = null;
        // A detached view presents no review: every review it showed is revoked, signing or not.
        model?.LeaveSigningReview();
        model?.PresentSigningSurface(null);
        base.OnDetachedFromVisualTree(e);
    }

    // Collapsing a batch disclosure hides its preview and confirmation without a page change, which revokes that batch's review.
    private void ConfigureSigningVisibility()
    {
        foreach ((string name, bool act) in new[] { ("AnswersDisclosure", false), ("ReadyDisclosure", true) })
        {
            this.GetControl<RemoteExpander>(name).PropertyChanged += (_, args) =>
            {
                if (args.Property == Expander.IsExpandedProperty && args.GetNewValue<bool>() == false) model?.HideBatchReview(act);
            };
        }
    }

    private static Page CurrentPage(RemoteViewModel? current, Page closing = Page.None) => current switch
    {
        null => Page.None,
        { Pairing: true } when closing != Page.Pairing => Page.Pairing,
        { HasCutReview: true } when closing != Page.CutReview => Page.CutReview,
        { HandoffOpen: true } when closing != Page.HandoffForm => Page.HandoffForm,
        { DecisionOpen: true } when closing != Page.Decision => Page.Decision,
        { PolicyOpen: true } when closing != Page.Policy => Page.Policy,
        { ShowInterventionReview: true } when closing != Page.Intervention => Page.Intervention,
        _ => AreaPage(current, current.SelectedArea, closing),
    };

    private static Page AreaPage(RemoteViewModel current, int area, Page closing) => area switch
    {
        RemoteViewModel.AttentionArea when current.NoticeAttentionOpen => current.HasApprovalPreferencesOrigin
            ? Page.ApprovalNoticeAttention : Page.NoticeAttention,
        RemoteViewModel.AttentionArea => Page.Attention,
        RemoteViewModel.WorkArea when current.HasWorkDetail && closing != Page.WorkDetail => Page.WorkDetail,
        RemoteViewModel.WorkArea => Page.Work,
        RemoteViewModel.ProductsArea when current.CompanionItemOpen => Page.CompanionItem,
        RemoteViewModel.ProductsArea when current.CompanionCollectionOpen => Page.CompanionCollection,
        RemoteViewModel.ProductsArea when current.CompanionsOpen => Page.CompanionCatalog,
        RemoteViewModel.ProductsArea => Page.Product,
        RemoteViewModel.NodesArea => Page.Nodes,
        RemoteViewModel.HandoffsArea => Page.Handoffs,
        RemoteViewModel.PreferencesArea => current.HasApprovalPreferencesOrigin ? Page.ApprovalPreferences : Page.Preferences,
        _ => Page.Home,
    };

    private static bool IsCompanionPage(Page target) => target is Page.CompanionCatalog or Page.CompanionCollection or Page.CompanionItem;

    private ScrollViewer? ViewportFor(Page target) => target == Page.None
        ? null
        : this.FindControl<ScrollViewer>(target switch
        {
            Page.NoticeAttention or Page.ApprovalNoticeAttention => "AttentionScroll",
            Page.ApprovalPreferences => "PreferencesScroll",
            _ when IsCompanionPage(target) => "CompanionScroll",
            _ => target + "Scroll",
        });

    private void ResetCutReviewViewport() => this.GetControl<ScrollViewer>("CutReviewScroll").Offset = default;

    private void ForgetViewports()
    {
        routes.Clear();
        suspendedViewports.Clear();
        viewportOrigin = null;
        restoringViewport = null;
        handoffRefreshOrigin = null;
        restoreCompanionViewport = null;
    }

    private void OpenWorkForSelectedAccount(object? sender, EventArgs args)
    {
        ViewportFor(Page.WorkDetail)?.GetVisualDescendants().OfType<RemoteComboBox>()
            .FirstOrDefault(picker => AutomationProperties.GetAutomationId(picker) == "Remote.Connection.EstateSelector")
            ?.SuppressPickerReturn();

        // An expanded connection from the former account can cover the destination heading at the top.
        foreach (Page destination in new[] { Page.Home, Page.Work, Page.WorkDetail })
        {
            if (ViewportFor(destination)?.GetVisualDescendants().OfType<RemoteExpander>()
                .FirstOrDefault(expander => expander.Name == "ConnectionDisclosure") is { } disclosure)
                disclosure.SetCurrentValue(Expander.IsExpandedProperty, false);
        }
        ForgetViewports();
        page = Page.None;
        UpdatePage();
    }

    private void UpdatePage()
    {
        Page next = CurrentPage(model);
        if (next == page)
        {
            UpdateBackButton();
            if (model?.Busy == false && restoreCompanionViewport is { } restore)
            {
                restoreCompanionViewport = null;
                restore();
            }
            if (model?.Busy == false && handoffRefreshOrigin is { } refreshOrigin)
            {
                handoffRefreshOrigin = null;
                RestoreHandoffRefreshOrigin(refreshOrigin);
            }
            return;
        }

        restoreCompanionViewport = null;
        handoffRefreshOrigin = null;
        // A signature belongs to the review on screen. Any other page revokes the review that started it.
        model?.PresentSigningSurface(next.ToString());

        bool leavingCutReview = page == Page.CutReview;
        bool restoreApprovalOrigin = leavingCutReview || page == Page.ApprovalPreferences && next != Page.ApprovalNoticeAttention;
        if (page == Page.HandoffForm && next == Page.Handoffs)
        {
            ForgetViewports();
        }
        else if (!leavingCutReview && ViewportFor(page) is { } previous)
        {
            // A batch can open its next approval before the originating viewport has been restored.
            suspendedViewports[page] = restoringViewport ?? new(previous.Offset, viewportOrigin);
        }

        Viewport? returning = null;
        int index = routes.IndexOf(next);
        if (index >= 0)
        {
            suspendedViewports.TryGetValue(next, out returning);
            for (int i = index + 1; i < routes.Count; i++)
                suspendedViewports.Remove(routes[i]);
            routes.RemoveRange(index + 1, routes.Count - index - 1);
        }
        else
        {
            routes.Add(next);
        }

        page = next;
        viewportOrigin = null;
        restoringViewport = returning;
        if (leavingCutReview)
        {
            ResetCutReviewViewport();
            if (model?.HasCutReview == true) model.CancelCutReview();
        }
        SetDrawerOpen(false, returnFocus: false);
        UpdateBar();

        int change = ++routeChange;
        // A companion Back rechecks the source and repopulates the list before its action can receive focus.
        if (returning is not null && IsCompanionPage(next) && model?.Busy == true)
            restoreCompanionViewport = RestoreViewport;
        else
            RestoreViewport();

        void RestoreViewport() => Dispatcher.UIThread.Post(() =>
        {
            if (change != routeChange || ViewportFor(next) is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } scroll)
                return;

            Control? origin = FindOrigin(scroll, returning?.Origin, allowDisabled: restoreApprovalOrigin);
            // Keyboard focus needs an enabled control. Screen readers can focus the disabled action in the row.
            Control? target = origin is { IsEffectivelyEnabled: false }
                ? origin.FindAncestorOfType<RemoteFocusGroup>()
                : origin;
            // Entry focuses the new screen's heading, including an ask review whose recommendation precedes it.
            target ??= ViewportHeading(scroll);
            target?.Focus();
            // A batch can open its next approval while the original action is still disabled.
            // Keep that action as the origin when keyboard focus falls back to its row.
            if (origin is { IsEffectivelyEnabled: false }) viewportOrigin = returning?.Origin;
            Vector offset = returning?.Origin is not null && origin is null && IsCompanionPage(next)
                ? default
                : returning?.Offset ?? default;
            scroll.Offset = offset;
            // Accessibility focus needs the updated native tree and the restored row in its original viewport.
            Dispatcher.UIThread.Post(() =>
            {
                if (change != routeChange || !scroll.IsEffectivelyEnabled) return;
                restoringViewport = null;
                if (returning is not null || next == Page.Handoffs) scroll.Offset = offset;
                FocusForAccessibility(origin ?? target, allowDisabled: restoreApprovalOrigin);
            }, DispatcherPriority.Background);
        }, DispatcherPriority.Loaded);
    }

    private static TextBlock? ViewportHeading(ScrollViewer scroll) => scroll.GetVisualDescendants().OfType<TextBlock>()
        .FirstOrDefault(heading => heading.IsEffectivelyVisible && AutomationProperties.GetHeadingLevel(heading) == 1);

    private void FocusCompanionPageHeading()
    {
        int change = routeChange;
        Dispatcher.UIThread.Post(() =>
        {
            if (change != routeChange || ViewportFor(page) is not { IsEffectivelyVisible: true } scroll) return;
            TextBlock? heading = ViewportHeading(scroll);
            heading?.Focus();
            scroll.Offset = default;
            FocusForAccessibility(heading);
        }, DispatcherPriority.Loaded);
    }

    private static Control? FindOrigin(ScrollViewer scroll, FocusOrigin? origin, bool allowDisabled)
    {
        if (origin is { Control: Button source, RowKey: { } key })
        {
            // Re-reading an estate can recreate list rows. Resolve the original record and action in the new tree.
            return scroll.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                Equals(button.Content, source.Content) && RowKey(button) == key);
        }

        return origin?.Control is { IsEffectivelyVisible: true } control &&
            (scroll.IsVisualAncestorOf(control) || control.Name == "MenuButton") &&
            (control.IsEffectivelyEnabled || allowDisabled && control is Button) ? control : null;
    }

    private static string? RowKey(Button button) => button.CommandParameter switch
    {
        AttentionItem item => item.Notice?.Key ?? item.SubjectId,
        WorkOrderRow item => item.Id,
        AssignmentItem item => item.Id,
        _ => null,
    };

    private void FocusForAccessibility(Control? target, bool allowDisabled = false)
    {
        if (target is not { IsEffectivelyVisible: true } || !allowDisabled && !target.IsEffectivelyEnabled ||
            RemoteApp.FocusAccessibilityElement is not { } focus ||
            ControlAutomationPeer.CreatePeerForElement(target) is not { } peer)
            return;
        if (string.IsNullOrEmpty(peer.GetAutomationId()))
            AutomationProperties.SetAutomationId(target, $"RemoteFocus{++accessibilityTargetId}");
        focus(target);
    }

    private void UpdateBar()
    {
        bool areaRoot = page is Page.Attention or Page.Work or Page.Product or Page.Nodes or Page.Handoffs;
        this.GetControl<Button>("MenuButton").IsVisible = areaRoot || page == Page.Home;
        this.GetControl<Button>("CutReviewMenuButton").IsVisible = page == Page.CutReview;
        UpdateBackButton();
        this.GetControl<TextBlock>("PageTitle").Text = page switch
        {
            Page.WorkDetail => "Work",
            Page.CompanionCatalog or Page.CompanionCollection or Page.CompanionItem => "Products",
            Page.Policy => "Policy review",
            Page.Decision => "Decision review",
            Page.CutReview => "Approval",
            Page.Intervention => "Work",
            Page.HandoffForm => "Desktop handoff",
            Page.Preferences or Page.ApprovalPreferences => "Preferences",
            _ => "Remote",
        };
    }

    private void UpdateBackButton()
    {
        var back = this.GetControl<Button>("BackButton");
        bool backOnly = IsCompanionPage(page) || ShowingPreferences || page is Page.NoticeAttention or Page.ApprovalNoticeAttention
            or Page.WorkDetail or Page.Policy or Page.Decision or Page.CutReview or Page.Intervention or Page.HandoffForm;
        back.IsVisible = backOnly || page == Page.Pairing && model?.HasEstates == true;
        if (model is not { } current || !back.IsVisible) return;

        Page destination = page switch
        {
            Page.NoticeAttention or Page.ApprovalNoticeAttention => Page.Preferences,
            Page.ApprovalPreferences when current.PreferencesReturnsToDecision => Page.Decision,
            Page.ApprovalPreferences when current.PreferencesReturnsToNoticeAttention => Page.NoticeAttention,
            Page.WorkDetail or Page.Preferences or Page.ApprovalPreferences => AreaPage(current, current.AreaAfterBack, page),
            _ => CurrentPage(current, page),
        };
        string name = IsCompanionPage(page) ? current.CompanionBackDestination ?? "Products" : destination switch
        {
            Page.NoticeAttention or Page.ApprovalNoticeAttention => "Attention",
            Page.Product => "Products",
            Page.WorkDetail => "Work details",
            Page.CompanionCatalog or Page.CompanionCollection or Page.CompanionItem => current.CompanionHeading,
            Page.Decision => "Decision review",
            Page.Policy => "Policy review",
            Page.Intervention => "Intervention review",
            Page.HandoffForm => "Desktop handoff",
            Page.CutReview => "Exact approval",
            Page.Pairing => "Pairing",
            _ => destination.ToString(),
        };

        AutomationProperties.SetName(back, $"Back to {name}");
        if (page == Page.Pairing)
            AutomationProperties.SetName(this.GetControl<Button>("CancelPairingAction"), $"Cancel, back to {name}");
        else if (page == Page.CutReview)
            AutomationProperties.SetName(this.GetControl<Button>("CancelCutReviewAction"), $"Cancel, back to {name}");
    }

    private void RememberFocus(object? sender, FocusChangedEventArgs args) => RememberOrigin(args.Source as Control);

    private void RememberActivation(object? sender, RoutedEventArgs args)
    {
        // An automation invoke raises Click before running the command and can leave keyboard focus unchanged.
        if (args.Source is Button { Command: not null } button)
        {
            RememberOrigin(button);
            if (button.Command == model?.RefreshHandoffsCommand && ViewportFor(page) is { } scroll)
                handoffRefreshOrigin = new(scroll.Offset, viewportOrigin);
        }
    }

    private void RestoreHandoffRefreshOrigin(Viewport origin)
    {
        int change = routeChange;
        Dispatcher.UIThread.Post(() =>
        {
            if (change != routeChange || ViewportFor(page) is not { IsEffectivelyVisible: true } scroll ||
                FindOrigin(scroll, origin.Origin, allowDisabled: false) is not { } action)
                return;

            action.Focus();
            scroll.Offset = origin.Offset;
            FocusForAccessibility(action);
        }, DispatcherPriority.Background);
    }

    private void RememberOrigin(Control? control)
    {
        if (control is not null && ViewportFor(page)?.IsVisualAncestorOf(control) == true)
            viewportOrigin = new(control, control is Button button ? RowKey(button) : null);
    }

    private void BackRequested(object? sender, RoutedEventArgs args)
    {
        if (args.Handled) return;
        if (DismissKeyboard() || DismissPicker())
        {
            args.Handled = true;
            return;
        }
        if (SetDrawerOpen(false))
        {
            args.Handled = true;
            return;
        }
        args.Handled = model?.NavigateBack() == true;
    }

    private void GoBack(object? sender, RoutedEventArgs args) => BackRequested(sender, args);
    private void OpenMenu(object? sender, RoutedEventArgs args) => SetDrawerOpen(true);
    private void CloseMenu(object? sender, RoutedEventArgs args) => SetDrawerOpen(false);
    private void DismissDrawerBackdrop(object? sender, PointerPressedEventArgs args) => args.Handled = SetDrawerOpen(false);

    private void EscapeDrawer(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape && (SetDrawerOpen(false) || DismissPicker())) args.Handled = true;
    }

    private bool DismissPicker()
    {
        RemoteComboBox? picker = ViewportFor(page)?.GetVisualDescendants().OfType<RemoteComboBox>()
            .FirstOrDefault(control => control.IsEffectivelyVisible && control.IsDropDownOpen);
        if (picker is null) return false;
        picker.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
        return true;
    }

    private bool SetDrawerOpen(bool open, bool returnFocus = true, bool releaseApproval = true)
    {
        Grid drawer = this.GetControl<Grid>("NavigationDrawer");
        if (drawer.IsVisible == open) return false;

        if (open)
            this.GetControl<ListBox>("DrawerAreas").SelectedIndex = model?.SelectedArea ?? -1;
        drawer.IsVisible = open;
        this.GetControl<RemoteModalHost>("Screen").SetOverlay(open ? drawer : null);
        this.GetControl<Grid>("PageShell").IsEnabled = !open;
        // The drawer covers the page and removes it from the accessibility tree: the review under it is hidden and revoked. An exact
        // approval stays beneath the drawer, unable to be confirmed, so a destination chosen from it still leaves it as before.
        if (open) model?.HideSigningReviews(holdApproval: page == Page.CutReview);
        else if (releaseApproval && model is { HasCutReview: true } held)
        {
            held.ReleaseHeldApproval();
            if (!held.HasCutReview) returnFocus = false;
        }
        if (open || returnFocus)
            Dispatcher.UIThread.Post(() =>
            {
                if (drawer.IsVisible != open) return;
                Button target = this.GetControl<Button>(open ? "CloseMenuButton" : page == Page.CutReview ? "CutReviewMenuButton" : "MenuButton");
                target.Focus(NavigationMethod.Tab);
                FocusForAccessibility(target);
            }, DispatcherPriority.Loaded);
        return true;
    }

    private void DrawerSelected(object? sender, SelectionChangedEventArgs args)
    {
        if (sender is ListBox { SelectedItem: RemoteSection section } && this.GetControl<Grid>("NavigationDrawer").IsVisible)
            SelectArea(section.Area, fromDrawer: true);
    }

    private void DrawerCurrentDestinationInvoked(object? sender, EventArgs args)
    {
        if (model is { HasCutReview: true, SelectedArea: var area }) SelectArea(area, fromDrawer: true);
        else SetDrawerOpen(false);
    }

    private void DrawerTapped(object? sender, TappedEventArgs args)
    {
        if (args.Source is not Visual source || source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { } row) return;
        if (model?.HasCutReview == true && row.Content is RemoteSection section) SelectArea(section.Area, fromDrawer: true);
        else SetDrawerOpen(false);
    }

    private void OpenArea(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Content: RemoteSection section } button)
        {
            RememberOrigin(button);
            SelectArea(section.Area);
        }
    }

    private void OpenHome(object? sender, RoutedEventArgs args) => SelectArea(RemoteViewModel.HomeArea, fromDrawer: true);

    private void SelectArea(int area, bool fromDrawer = false)
    {
        if (model is not { } selected || selected.Busy && !selected.HasCutReview) return;
        bool changingArea = selected.HasCutReview || area != selected.SelectedArea;
        SetDrawerOpen(false, returnFocus: !changingArea, releaseApproval: !changingArea);
        if (fromDrawer && changingArea)
        {
            if (area == RemoteViewModel.PreferencesArea)
            {
                if (!selected.HasCutReview)
                    viewportOrigin = new(this.GetControl<Button>("MenuButton"), null);
            }
            else
                ForgetViewports();
        }
        if (selected.HasCutReview) selected.LeaveCutReviewForArea(area);
        else if (changingArea) selected.SelectRootArea(area);
    }

    private void OpenAttentionRow(object? sender, RoutedEventArgs args)
    {
        if (model is not { Busy: false } selected || sender is not Button { CommandParameter: AttentionItem item } button || !selected.Attention.Contains(item)) return;
        selected.SelectedAttention = item;
        // VoiceOver exposes the open button as a focusable element inside the list-item container.
        RememberOrigin(button);
        selected.OpenAttentionCommand.Execute(null);
    }

    private void AcknowledgeAttentionRow(object? sender, RoutedEventArgs args)
    {
        if (model is not { CanAcknowledgeNotices: true } selected || sender is not Button { CommandParameter: AttentionItem item } || !selected.Attention.Contains(item)) return;
        selected.SelectedAttention = item;
        selected.AcknowledgeCommand.Execute(null);
    }

    private void OpenReleaseRecoveryHandoff(object? sender, RoutedEventArgs args)
    {
        if (model is not { Busy: false } selected || sender is not Button { CommandParameter: ExposureStopView stop } button) return;
        RememberOrigin(button);
        selected.ComposeReleaseRecoveryHandoff(stop);
    }

    private void OpenWorkRow(object? sender, RoutedEventArgs args)
    {
        if (model is not { Busy: false } selected || sender is not Button { CommandParameter: WorkOrderRow item } button || !selected.Work.Contains(item)) return;
        selected.SelectedWork = item;
        RememberOrigin(button);
        selected.OpenWorkCommand.Execute(null);
    }

    private void OpenAssignmentRow(object? sender, RoutedEventArgs args)
    {
        if (model is not { Busy: false } selected || sender is not Button { CommandParameter: AssignmentItem item } button || !selected.Assignments.Contains(item)) return;
        selected.SelectedAssignment = item;
        RememberOrigin(button);
        selected.OpenAssignmentCommand.Execute(null);
    }
}
