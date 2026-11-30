// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using System.ComponentModel;

namespace Vericairn.Remote;

/// <summary>Remote's one view; its behaviour is <see cref="RemoteViewModel"/>'s.</summary>
public partial class RemoteView : UserControl
{
    private RemoteViewModel? model;
    private string? reviewedSubject;

    internal DispatcherTimer TicketTimer { get; } = new() { Interval = TimeSpan.FromMinutes(15) };

    /// <summary>Creates the view.</summary>
    public RemoteView()
    {
        AvaloniaXamlLoader.Load(this);
        DataContextChanged += (_, _) =>
        {
            if (model is not null)
            {
                model.CancelCutReview();
                model.PropertyChanged -= DetailChanged;
            }
            model = DataContext as RemoteViewModel;
            if (model is not null) model.PropertyChanged += DetailChanged;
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

    private void DetailChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(RemoteViewModel.SigningStatus) && model?.SigningStatus is { Length: > 0 } status)
            RemoteApp.AnnounceSigningStatus?.Invoke(status);
        if (args.PropertyName == nameof(RemoteViewModel.WorkDetail))
            Dispatcher.UIThread.Post(() => this.FindControl<ScrollViewer>("WorkScroll")!.Offset = default);
        if (args.PropertyName == nameof(RemoteViewModel.CompanionText))
            Dispatcher.UIThread.Post(() => this.FindControl<ScrollViewer>("ProductScroll")!.Offset = default);
        if (args.PropertyName == nameof(RemoteViewModel.HasCutReview) && model?.HasCutReview == true)
            this.FindControl<ScrollViewer>("CutReviewScroll")!.Offset = default;
        if (args.PropertyName == nameof(RemoteViewModel.Decision) && model?.Decision?.Review.Subject.Id is var subject && subject != reviewedSubject)
        {
            reviewedSubject = subject;
            Dispatcher.UIThread.Post(() => this.FindControl<ScrollViewer>("DecisionScroll")!.Offset = default);
        }
    }
}
