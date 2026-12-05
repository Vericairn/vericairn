// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Presentation;

namespace Vericairn.Remote;

public sealed partial class RemoteViewModel
{
    internal const int HomeArea = -1;
    private const int AttentionArea = 0;
    private const int WorkArea = 1;
    private const int ProductsArea = 2;
    private const int NodesArea = 3;
    private const int HandoffsArea = 4;
    private const int PreferencesArea = 5;
    private int workDetailReturnArea = WorkArea;
    private int preferencesReturnArea = HomeArea;

    internal bool NavigateBack()
    {
        if (HasCutReview)
        {
            CancelCutReview();
            return true;
        }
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
            workDetailReturnArea = WorkArea;
            // Return directly to the origin so clearing the detail cannot unwind through Work first.
            SelectedArea = origin;
            BackToWorkCommand.Execute(null);
            return true;
        }

        if (SelectedArea == PreferencesArea)
        {
            SelectedArea = preferencesReturnArea;
            return true;
        }

        if (SelectedArea == HomeArea) return false;
        SelectedArea = HomeArea;
        return true;
    }

    internal void LeaveCutReviewForArea(int area)
    {
        SelectedArea = area;
        if (HasDecisionReview) SetDecision(null);
        CancelCutReview();
    }

    private void ShowWorkDetailArea()
    {
        if (SelectedArea != WorkArea) workDetailReturnArea = SelectedArea;
        SelectedArea = WorkArea;
    }
}
