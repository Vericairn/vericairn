// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.ComponentModel;

namespace Vericairn.Remote;

/// <summary>Remote's one view; its behaviour is <see cref="RemoteViewModel"/>'s.</summary>
public partial class RemoteView : UserControl
{
    private RemoteViewModel? model;
    private readonly Dictionary<string, string> announced = new(StringComparer.Ordinal);

    internal DispatcherTimer TicketTimer { get; } = new() { Interval = TimeSpan.FromMinutes(15) };

    /// <summary>Creates the view.</summary>
    public RemoteView()
    {
        AvaloniaXamlLoader.Load(this);
        ConfigureKeyboardLayout();
        ConfigureInterventionEvidence();
        ConfigureSigningVisibility();
        AddHandler(GotFocusEvent, RememberFocus);
        AddHandler(Button.ClickEvent, RememberActivation);
        AddHandler(KeyDownEvent, EscapeDrawer, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) =>
        {
            if (model is not null)
            {
                model.PropertyChanged -= DetailChanged;
                model.NotificationFeedFailed -= NotifyFeedFailure;
                model.PhoneNoticeAttentionOpened -= FocusPhoneNoticeAttention;
                model.WorkDetailAccountChanged -= OpenWorkForSelectedAccount;
                model.LeaveSigningReview();
                model.CancelCutReview();
            }
            model = DataContext as RemoteViewModel;
            ForgetViewports();
            announced.Clear();
            routeChange++;
            page = Page.None;
            SetDrawerOpen(false, returnFocus: false);
            ResetCutReviewViewport();
            if (model is not null)
            {
                model.PropertyChanged += DetailChanged;
                model.NotificationFeedFailed += NotifyFeedFailure;
                model.PhoneNoticeAttentionOpened += FocusPhoneNoticeAttention;
                model.WorkDetailAccountChanged += OpenWorkForSelectedAccount;
            }
            ResetInterventionEvidence();
            UpdatePage();
            if (model is null) UpdateBar();
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => (DataContext as RemoteViewModel)?.RefreshFreshness();
        TicketTimer.Tick += async (_, _) =>
        {
            if (model is { RelayRefreshDue: true } selected)
                await selected.RefreshCommand.ExecuteAsync().ConfigureAwait(true);
        };
        AttachedToVisualTree += (_, _) => { timer.Start(); TicketTimer.Start(); };
        DetachedFromVisualTree += (_, _) => { timer.Stop(); TicketTimer.Stop(); model?.CancelCutReview(); };
    }

    private void FocusPhoneNoticeAttention(object? sender, EventArgs args)
    {
        RemoteApp.DismissNativePicker?.Invoke();
        foreach (RemoteComboBox picker in this.GetVisualDescendants().OfType<RemoteComboBox>().Where(picker => picker.IsDropDownOpen))
            picker.DismissPickerForNavigation();
        ForgetViewports();
        page = Page.None;
        UpdatePage();
    }

    private void DetailChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(RemoteViewModel.Selected) && model is { Pairing: true, Selected: not null })
            ForgetViewports();
        UpdatePage();
        if (args.PropertyName == nameof(RemoteViewModel.InterventionReviewText))
            ResetInterventionEvidence();
        if (args.PropertyName == nameof(RemoteViewModel.CompanionPageNumber) && IsCompanionPage(page))
            FocusCompanionPageHeading();

        if (model is null || args.PropertyName is not { } property) return;
        string? message = property switch
        {
            nameof(RemoteViewModel.PairingMessage) when page == Page.Pairing => model.PairingMessage,
            nameof(RemoteViewModel.PolicyOpenMessage) when page == Page.Policy => model.PolicyOpenMessage,
            nameof(RemoteViewModel.PolicyRefreshMessage) when page == Page.Policy => model.PolicyRefreshMessage,
            nameof(RemoteViewModel.PolicyContextMessage) when page == Page.Policy => model.PolicyContextMessage,
            nameof(RemoteViewModel.HandoffPreparationMessage) when page is Page.HandoffForm or Page.Handoffs => model.HandoffPreparationMessage,
            nameof(RemoteViewModel.HandoffRefreshMessage) when page is Page.HandoffForm or Page.Handoffs => model.HandoffRefreshMessage,
            nameof(RemoteViewModel.NotificationPermissionMessage) => model.NotificationPermissionMessage,
            nameof(RemoteViewModel.NotificationFeedMessage) when ShowingPreferences => model.NotificationFeedMessage,
            nameof(RemoteViewModel.NotificationEnableMessage) when ShowingPreferences => model.NotificationEnableMessage,
            nameof(RemoteViewModel.NotificationSaveMessage) when ShowingPreferences => model.NotificationSaveAnnouncement,
            nameof(RemoteViewModel.NotificationOpenMessage) when ShowingPreferences => model.NotificationOpenMessage,
            nameof(RemoteViewModel.NotificationDismissMessage) when ShowingPreferences => model.NotificationDismissMessage,
            nameof(RemoteViewModel.AccessRequestMessage) when ShowingPreferences => model.AccessRequestMessage,
            nameof(RemoteViewModel.AccessMessage) when ShowingPreferences || page == Page.Pairing => model.AccessMessage,
            nameof(RemoteViewModel.SignOutMessage) when ShowingPreferences || page == Page.Pairing => model.SignOutMessage,
            nameof(RemoteViewModel.ConnectionMessage) when page == Page.Nodes || this.GetVisualDescendants().OfType<RemoteExpander>()
                .Any(expander => expander.Name == "ConnectionDisclosure" && expander.IsEffectivelyVisible && expander.IsExpanded) => model.ConnectionMessage,
            nameof(RemoteViewModel.WorkersMessage) when page == Page.Nodes => model.WorkersMessage,
            nameof(RemoteViewModel.DetailMessage) when page == Page.Home || ShowingAttention => model.DetailMessage,
            nameof(RemoteViewModel.AttentionAcknowledgment) when ShowingAttention => model.AttentionAcknowledgment?.Message,
            nameof(RemoteViewModel.AttentionOpenFailure) when page is Page.Home or Page.WorkDetail || ShowingAttention => model.AttentionOpenFailure?.Message,
            nameof(RemoteViewModel.SigningStatus) => model.SigningStatus,
            nameof(RemoteViewModel.DecisionReviewReset) when page == Page.Decision => model.DecisionReviewReset,
            nameof(RemoteViewModel.ActReviewReset) when ShowingAttention => model.ActReviewReset,
            nameof(RemoteViewModel.AnswerReviewReset) when ShowingAttention => model.AnswerReviewReset,
            nameof(RemoteViewModel.ActMessage) when ShowingAttention => model.ActMessage,
            nameof(RemoteViewModel.AnswerMessage) when ShowingAttention => model.AnswerMessage,
            nameof(RemoteViewModel.ReadActMessage) when ShowingAttention => model.ReadActMessage,
            nameof(RemoteViewModel.ReadAnswersMessage) when ShowingAttention => model.ReadAnswersMessage,
            nameof(RemoteViewModel.DecisionMessage) when page == Page.Decision => model.DecisionMessage,
            nameof(RemoteViewModel.DecisionRefreshMessage) when page == Page.Decision => model.DecisionRefreshMessage,
            nameof(RemoteViewModel.DecisionReconcileMessage) when page == Page.Decision => model.DecisionReconcileMessage,
            nameof(RemoteViewModel.DecisionDeferMessage) when page == Page.Decision => model.DecisionDeferMessage,
            nameof(RemoteViewModel.DecisionRequestChangesMessage) when page == Page.Decision => model.DecisionRequestChangesMessage,
            nameof(RemoteViewModel.PresenceMessage) when page == Page.Decision => model.PresenceMessage,
            nameof(RemoteViewModel.DecisionStorageProblem) when page == Page.Decision => model.DecisionStorageProblem,
            nameof(RemoteViewModel.InterventionRequestMessage) when page is Page.Intervention or Page.WorkDetail => model.InterventionRequestMessage,
            nameof(RemoteViewModel.InterventionReconcileMessage) when page is Page.Intervention or Page.WorkDetail => model.InterventionReconcileMessage,
            nameof(RemoteViewModel.InterventionStorageProblem) when page == Page.Intervention => model.InterventionStorageProblem,
            _ => null,
        };
        Announce(property, message);
    }

    private void NotifyFeedFailure(string message) => Announce(nameof(RemoteViewModel.NotificationFeedMessage), message);

    private void Announce(string property, string? message)
    {
        if (string.IsNullOrEmpty(message))
            announced.Remove(property);
        else if (announced.GetValueOrDefault(property) != message)
        {
            announced[property] = message;
            Action? reveal = property switch
            {
                nameof(RemoteViewModel.InterventionRequestMessage) when page == Page.Intervention => () => BringActionOutcomeIntoView("InterventionAction", "InterventionOutcome", "InterventionScroll"),
                nameof(RemoteViewModel.InterventionRequestMessage) when page == Page.WorkDetail => () => BringOutcomeIntoView("WorkInterventionOutcome", "WorkDetailScroll"),
                nameof(RemoteViewModel.InterventionReconcileMessage) when page == Page.Intervention => () => BringActionOutcomeIntoView("InterventionReconcileAction", "InterventionReconcileOutcome", "InterventionScroll"),
                nameof(RemoteViewModel.InterventionReconcileMessage) when page == Page.WorkDetail => () => BringActionOutcomeIntoView("WorkReconcileAction", "WorkReconcileOutcome", "WorkDetailScroll"),
                nameof(RemoteViewModel.DecisionMessage) when page == Page.Decision && model?.DecisionSigningInProgress == true => BringDecisionSigningOutcomeIntoView,
                nameof(RemoteViewModel.DecisionRefreshMessage) => () => BringActionOutcomeIntoView("RefreshDecisionAction", "DecisionRefreshOutcome", "DecisionScroll"),
                nameof(RemoteViewModel.DecisionReconcileMessage) => () => BringActionOutcomeIntoView("ReconcileDecisionAction", "DecisionReconcileOutcome", "DecisionScroll"),
                nameof(RemoteViewModel.DecisionDeferMessage) => () => BringActionOutcomeIntoView("DecisionDeferAction", "DecisionDeferOutcome", "DecisionScroll"),
                nameof(RemoteViewModel.DecisionRequestChangesMessage) => () => BringActionOutcomeIntoView("DecisionRequestChangesAction", "DecisionRequestChangesOutcome", "DecisionScroll"),
                nameof(RemoteViewModel.ReadActMessage) => () => BringActionOutcomeIntoView("ReadActAction", "ReadActOutcome", "AttentionScroll"),
                nameof(RemoteViewModel.ReadAnswersMessage) => () => BringActionOutcomeIntoView("ReadAnswersAction", "ReadAnswersOutcome", "AttentionScroll"),
                nameof(RemoteViewModel.PolicyRefreshMessage) => () => BringActionOutcomeIntoView("RefreshPolicyAction", "PolicyRefreshOutcome", "PolicyScroll"),
                nameof(RemoteViewModel.PolicyContextMessage) => () => BringActionOutcomeIntoView("ReadPolicyContextAction", "PolicyContextOutcome", "PolicyScroll"),
                nameof(RemoteViewModel.HandoffRefreshMessage) when page == Page.HandoffForm => () => BringActionOutcomeIntoView("RefreshHandoffFormAction", "HandoffFormRefreshOutcome", "HandoffFormScroll"),
                nameof(RemoteViewModel.HandoffRefreshMessage) when page == Page.Handoffs => () => BringActionOutcomeIntoView("RefreshHandoffsAction", "HandoffsRefreshOutcome", "HandoffsScroll"),
                nameof(RemoteViewModel.AttentionAcknowledgment) => BringAttentionAcknowledgmentIntoView,
                nameof(RemoteViewModel.AttentionOpenFailure) => BringSubjectOpenOutcomeIntoView,
                _ => null,
            };
            if (reveal is not null) Dispatcher.UIThread.Post(reveal, DispatcherPriority.Loaded);
            RemoteApp.AnnounceSigningStatus?.Invoke(message);
        }
    }

    private void BringDecisionSigningOutcomeIntoView()
    {
        // Exact approval restores its origin before revealing the outcome of the completed signing attempt.
        Dispatcher.UIThread.Post(() => BringActionOutcomeIntoView("SignDecision", "DecisionOutcome", "DecisionScroll"),
            DispatcherPriority.Background);
    }

    private void BringActionOutcomeIntoView(string actionName, string outcomeName, string scrollName)
    {
        BringActionOutcomeIntoView(this.GetControl<Button>(actionName), this.GetControl<TextBlock>(outcomeName),
            this.GetControl<ScrollViewer>(scrollName));
    }

    private static void BringActionOutcomeIntoView(Button action, TextBlock outcome, ScrollViewer scroll)
    {
        if (!action.IsEffectivelyVisible || !outcome.IsEffectivelyVisible || action.TranslatePoint(default, outcome) is not { } origin) return;

        // Keep the triggering action and as much of its feedback as fits in one viewport.
        double visibleHeight = Math.Min(outcome.Bounds.Height - origin.Y, scroll.Viewport.Height);
        outcome.BringIntoView(new Rect(0, origin.Y, outcome.Bounds.Width, visibleHeight));
    }
}
