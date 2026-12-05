// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Presentation;

namespace Vericairn.Remote;

public sealed partial class RemoteViewModel
{
    internal const int HomeArea = -1;
    internal const int AttentionArea = 0;
    internal const int WorkArea = 1;
    internal const int ProductsArea = 2;
    internal const int NodesArea = 3;
    internal const int HandoffsArea = 4;
    internal const int PreferencesArea = 5;
    private int workDetailReturnArea = WorkArea;
    private int preferencesReturnArea = HomeArea;
    private ApprovalPreferencesOrigin? approvalPreferencesOrigin;

    private sealed record ApprovalPreferencesOrigin(RemoteDecisionDraft? Decision, int? NoticePreferencesOrigin);

    // These routes can be open underneath another screen that hides them.
    internal bool HandoffOpen => handoffForm is not null;
    internal bool DecisionOpen => decision is not null;
    internal bool PolicyOpen => policyDetail is not null;

    internal int AreaAfterBack => IsWorkArea ? workDetailReturnArea : preferencesReturnArea;
    internal bool HasApprovalPreferencesOrigin => approvalPreferencesOrigin is not null;
    internal bool PreferencesReturnsToDecision => approvalPreferencesOrigin?.Decision is not null;
    internal bool PreferencesReturnsToNoticeAttention => approvalPreferencesOrigin?.NoticePreferencesOrigin is not null;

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
            int origin = AreaAfterBack;
            workDetailReturnArea = WorkArea;
            // Return directly to the origin so clearing the detail cannot unwind through Work first.
            SelectedArea = origin;
            BackToWorkCommand.Execute(null);
            return true;
        }

        if (SelectedArea == PreferencesArea)
        {
            BackFromPreferences();
            return true;
        }

        if (BackToNoticePreferences()) return true;

        if (SelectedArea == HomeArea) return false;
        SelectedArea = HomeArea;
        return true;
    }

    internal void LeaveCutReviewForArea(int area)
    {
        if (area == PreferencesArea)
        {
            approvalPreferencesOrigin = new(decision, noticePreferencesOrigin);
        }
        else
        {
            DiscardApprovalPreferencesOrigin();
        }

        noticePreferencesOrigin = null;
        SelectRootArea(area);
        if (DecisionOpen) SetDecision(null);
        CancelCutReview();
    }

    internal void SelectRootArea(int area)
    {
        if (area == WorkArea && HasWorkDetail) ClearWorkDetail();
        SelectedArea = area;
    }

    private void DiscardApprovalPreferencesOrigin() => approvalPreferencesOrigin = null;

    private void BackFromPreferences()
    {
        int area = preferencesReturnArea;
        if (approvalPreferencesOrigin is { } origin)
        {
            DiscardApprovalPreferencesOrigin();
            noticePreferencesOrigin = origin.NoticePreferencesOrigin;
            if (origin.Decision is { } draft)
            {
                SetDecision(draft, CutReviewClosedMessage + " Review the retained draft and confirm again before signing.");
                DecisionMessage = "Your words remain a draft. Refresh the decision before signing.";
            }
        }
        SelectedArea = area;
    }

    private void ShowWorkDetailArea()
    {
        if (SelectedArea != WorkArea) workDetailReturnArea = SelectedArea;
        SelectedArea = WorkArea;
    }
}
