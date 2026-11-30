// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Presentation;

namespace Vericairn.Remote;

public sealed partial class RemoteViewModel
{
    private const int AttentionArea = 0;
    private const int WorkArea = 1;
    private int workDetailReturnArea = WorkArea;

    internal bool NavigateBack()
    {
        if (Busy) return true;

        if (Pairing)
        {
            if (HasEstates) CancelPairingCommand.Execute(null);
            return true;
        }

        AsyncCommand? back = this switch
        {
            { HasHandoffForm: true } => CloseHandoffCommand,
            { HasDecisionReview: true } => CloseDecisionCommand,
            { HasPolicyDetail: true } => ClosePolicyCommand,
            { ShowInterventionReview: true } => CloseInterventionReviewCommand,
            { CompanionsOpen: true } => BackCompanionCommand,
            _ => null,
        };
        if (back is not null)
        {
            back.Execute(null);
            return true;
        }

        if (SelectedArea == WorkArea && HasWorkDetail)
        {
            int origin = workDetailReturnArea;
            BackToWorkCommand.Execute(null);
            SelectedArea = origin;
            return true;
        }

        if (SelectedArea == AttentionArea) return false;
        SelectedArea = AttentionArea;
        return true;
    }

    private void ShowWorkDetailArea()
    {
        if (SelectedArea != WorkArea) workDetailReturnArea = SelectedArea;
        SelectedArea = WorkArea;
    }
}
