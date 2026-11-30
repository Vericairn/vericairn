// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;

namespace Vericairn.Remote;

public partial class RemoteView
{
    private readonly List<(double Top, double Bottom)> visibleEvidence = [];
    private Size evidenceSize;

    private void ConfigureInterventionEvidence()
    {
        LayoutUpdated += (_, _) => UpdateInterventionEvidence();
        DetachedFromVisualTree += (_, _) => ResetInterventionEvidence();
    }

    private void ResetInterventionEvidence()
    {
        visibleEvidence.Clear();
        evidenceSize = default;
        this.GetControl<Button>("InterventionAction").IsEnabled = false;
        this.GetControl<Panel>("InterventionEvidenceHint").IsVisible = true;
        if (model?.Intervention is not null)
            this.GetControl<ScrollViewer>("InterventionScroll").Offset = default;
    }

    private void UpdateInterventionEvidence()
    {
        var request = this.GetControl<Button>("InterventionAction");
        if (request.IsEnabled || model?.Intervention is not { } review)
            return;

        var evidence = this.GetControl<StackPanel>("InterventionEvidence");
        if (!evidence.IsEffectivelyVisible || this.GetControl<TextBlock>("InterventionEffect").Text != review.Effect ||
            evidence.FindAncestorOfType<ScrollContentPresenter>() is not { } presenter ||
            evidence.TranslatePoint(default, presenter) is not { } origin)
            return;

        // Half a device-independent pixel allows for layout rounding at the viewport edges.
        const double rounding = 0.5;
        Size size = evidence.Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0 || origin.X < -rounding ||
            origin.X + size.Width > presenter.Bounds.Width + rounding)
            return;

        // Reflow moves the evidence. Measure the new layout afresh until the entire review has been seen.
        if (evidenceSize != size)
        {
            evidenceSize = size;
            visibleEvidence.Clear();
        }

        double top = Math.Max(0, -origin.Y);
        double bottom = Math.Min(size.Height, presenter.Bounds.Height - origin.Y);
        if (bottom <= top)
            return;

        // Accumulate the portions actually in the viewport, even when the text is taller than the screen.
        int gap = 0;
        while (gap < visibleEvidence.Count && visibleEvidence[gap].Bottom < top - rounding)
            gap++;
        while (gap < visibleEvidence.Count && visibleEvidence[gap].Top <= bottom + rounding)
        {
            top = Math.Min(top, visibleEvidence[gap].Top);
            bottom = Math.Max(bottom, visibleEvidence[gap].Bottom);
            visibleEvidence.RemoveAt(gap);
        }
        visibleEvidence.Insert(gap, (top, bottom));

        if (top <= rounding && bottom >= size.Height - rounding)
        {
            request.IsEnabled = true;
            this.GetControl<Panel>("InterventionEvidenceHint").IsVisible = false;
        }
    }

    private void BringInterventionOutcomeIntoView()
    {
        var outcome = this.GetControl<TextBlock>("InterventionOutcome");
        if (!outcome.IsEffectivelyVisible)
            return;

        var scroll = this.GetControl<ScrollViewer>("InterventionScroll");
        // At large text sizes, start with the first screen of an outcome that needs scrolling.
        double height = Math.Min(outcome.Bounds.Height, scroll.Viewport.Height);
        outcome.BringIntoView(new Rect(0, 0, outcome.Bounds.Width, height));
    }
}
