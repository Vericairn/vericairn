// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Input;
using Avalonia.Threading;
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
        AddHandler(GotFocusEvent, RememberFocus);
        AddHandler(Button.ClickEvent, RememberActivation);
        AddHandler(KeyDownEvent, EscapeDrawer, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) =>
        {
            if (model is not null)
            {
                model.PropertyChanged -= DetailChanged;
                model.NotificationFeedFailed -= NotifyFeedFailure;
            }
            model = DataContext as RemoteViewModel;
            routes.Clear();
            suspendedViewports.Clear();
            announced.Clear();
            page = Page.None;
            if (model is not null)
            {
                model.PropertyChanged += DetailChanged;
                model.NotificationFeedFailed += NotifyFeedFailure;
            }
            ResetInterventionEvidence();
            UpdatePage();
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => (DataContext as RemoteViewModel)?.RefreshFreshness();
        TicketTimer.Tick += async (_, _) =>
        {
            if (model is { RelayRefreshDue: true } selected)
                await selected.RefreshCommand.ExecuteAsync().ConfigureAwait(true);
        };
        AttachedToVisualTree += (_, _) => { timer.Start(); TicketTimer.Start(); };
        DetachedFromVisualTree += (_, _) => { timer.Stop(); TicketTimer.Stop(); };
    }

    private void DetailChanged(object? sender, PropertyChangedEventArgs args)
    {
        UpdatePage();
        if (args.PropertyName == nameof(RemoteViewModel.InterventionReviewText))
            ResetInterventionEvidence();
        if (args.PropertyName == nameof(RemoteViewModel.CompanionText))
            Dispatcher.UIThread.Post(() => ViewportFor(Page.Companion)!.Offset = default);

        if (model is null || args.PropertyName is not { } property) return;
        string? message = property switch
        {
            nameof(RemoteViewModel.PairingMessage) when page == Page.Pairing => model.PairingMessage,
            nameof(RemoteViewModel.PolicyMessage) when page == Page.Policy => model.PolicyMessage,
            nameof(RemoteViewModel.HandoffMessage) when page is Page.HandoffForm or Page.Handoffs => model.HandoffMessage,
            nameof(RemoteViewModel.NotificationPermissionMessage) => model.NotificationPermissionMessage,
            nameof(RemoteViewModel.NotificationFeedMessage) when page == Page.Preferences => model.NotificationFeedMessage,
            nameof(RemoteViewModel.DetailMessage) when page is Page.Home or Page.Attention => model.DetailMessage,
            nameof(RemoteViewModel.AttentionAcknowledgment) when page == Page.Attention => model.AttentionAcknowledgment?.Message,
            nameof(RemoteViewModel.SigningStatus) => model.SigningStatus,
            nameof(RemoteViewModel.DecisionReviewReset) when page == Page.Decision => model.DecisionReviewReset,
            nameof(RemoteViewModel.ActStakeReviewMessage) when page == Page.Attention => model.ActStakeReviewMessage,
            nameof(RemoteViewModel.AnswerStakeReviewMessage) when page == Page.Attention => model.AnswerStakeReviewMessage,
            nameof(RemoteViewModel.ActMessage) when page == Page.Attention => model.ActMessage,
            nameof(RemoteViewModel.AnswerMessage) when page == Page.Attention => model.AnswerMessage,
            nameof(RemoteViewModel.DecisionMessage) when page == Page.Decision => model.DecisionMessage,
            nameof(RemoteViewModel.DecisionDeferMessage) when page == Page.Decision => model.DecisionDeferMessage,
            nameof(RemoteViewModel.DecisionRequestChangesMessage) when page == Page.Decision => model.DecisionRequestChangesMessage,
            nameof(RemoteViewModel.PresenceMessage) when page == Page.Decision => model.PresenceMessage,
            nameof(RemoteViewModel.DecisionStorageProblem) when page == Page.Decision => model.DecisionStorageProblem,
            nameof(RemoteViewModel.InterventionMessage) when page == Page.Intervention => model.InterventionMessage,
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
            if (property == nameof(RemoteViewModel.InterventionMessage))
                Dispatcher.UIThread.Post(() => BringOutcomeIntoView("InterventionOutcome", "InterventionScroll"), DispatcherPriority.Loaded);
            else if (property == nameof(RemoteViewModel.DecisionDeferMessage))
                Dispatcher.UIThread.Post(() => BringDecisionOutcomeIntoView("DecisionDeferAction", "DecisionDeferOutcome"), DispatcherPriority.Loaded);
            else if (property == nameof(RemoteViewModel.DecisionRequestChangesMessage))
                Dispatcher.UIThread.Post(() => BringDecisionOutcomeIntoView("DecisionRequestChangesAction", "DecisionRequestChangesOutcome"), DispatcherPriority.Loaded);
            else if (property == nameof(RemoteViewModel.AttentionAcknowledgment))
                Dispatcher.UIThread.Post(BringAttentionAcknowledgmentIntoView, DispatcherPriority.Loaded);
            RemoteApp.AnnounceSigningStatus?.Invoke(message);
        }
    }

    private void BringDecisionOutcomeIntoView(string actionName, string outcomeName)
    {
        var outcome = this.GetControl<TextBlock>(outcomeName);
        var action = this.GetControl<Button>(actionName);
        if (!outcome.IsEffectivelyVisible || action.TranslatePoint(default, outcome) is not { } origin) return;

        // Keep the triggering action and as much of its feedback as fits in one viewport.
        double viewportHeight = this.GetControl<ScrollViewer>("DecisionScroll").Viewport.Height;
        double visibleHeight = Math.Min(outcome.Bounds.Height - origin.Y, viewportHeight);
        outcome.BringIntoView(new Rect(0, origin.Y, outcome.Bounds.Width, visibleHeight));
    }
}
