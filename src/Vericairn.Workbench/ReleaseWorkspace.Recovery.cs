// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;

namespace Vericairn.Workbench;

public sealed partial class ReleaseWorkspace
{
    private bool canDispatchHere;
    private string recoveryPreview = string.Empty;
    private int previewRevision;

    /// <summary>Whether the selected destination has a recovery decision from the runtime.</summary>
    public bool HasRecovery => Selected?.ExposureStop?.Recovery is not null;

    /// <summary>The current hold, evidence, exact record pins and next action.</summary>
    public string RecoveryDetails => Selected?.ExposureStop?.Detail ?? string.Empty;

    /// <summary>The latest exact preview, cleared when the actor or selection changes.</summary>
    public string RecoveryPreview { get => recoveryPreview; private set => Set(ref recoveryPreview, value); }

    /// <summary>Whether this desktop can open the machine-local recovery preview.</summary>
    public bool CanPreviewRecovery => canDispatchHere && HasRecovery;

    /// <summary>Whether this desktop hands release recovery off to the runtime machine.</summary>
    public bool NeedsRecoveryHandoff => HasRecovery && !canDispatchHere;

    /// <summary>Whether the checked resume route is available on this desktop.</summary>
    public bool CanResumeRelease => canDispatchHere && Selected?.ExposureStop?.Recovery is { Evidence: "verified-non-dispatch", NextAction: "resume" };

    /// <summary>Whether this desktop can reconcile the selected release at its original provider and destination.</summary>
    public bool CanReconcileRelease => canDispatchHere && Selected?.ExposureStop?.Recovery is { NextAction: "reconcile" };

    internal bool CanDispatchHere
    {
        set
        {
            if (!Set(ref canDispatchHere, value)) return;
            Raise(nameof(CanPreviewRecovery));
            Raise(nameof(NeedsRecoveryHandoff));
            Raise(nameof(CanResumeRelease));
            Raise(nameof(CanReconcileRelease));
        }
    }

    internal void ClearRecoveryPreview()
    {
        previewRevision++;
        RecoveryPreview = string.Empty;
    }

    /// <summary>Read the runtime's exact release rendering without recording or dispatching.</summary>
    public async Task PreviewRecoveryAsync(IEstateApi api, string? by, CancellationToken cancellationToken = default)
    {
        ClearRecoveryPreview();
        if (Selected is not { ExposureStop.Recovery: { } recovery } row || string.IsNullOrWhiteSpace(by)) return;
        int revision = previewRevision;
        var request = new ReleaseObserveRequest(row.Version, row.Repository, by, Product: row.Product, Provider: row.Provider) { PreviewRecovery = true };
        ReleaseResponse response = await api.ReleaseObserveAsync(request, cancellationToken).ConfigureAwait(true);
        cancellationToken.ThrowIfCancellationRequested();
        if (revision != previewRevision) return;
        if (response.Recovery is not { } current || current.StopOperation != recovery.StopOperation)
        {
            RecoveryPreview = response.Problem?.Message ?? "The selected stop changed. Refresh its recovery status.";
            return;
        }

        RecoveryPreview = ExposureStopView.DescribeRecovery(current);
        if (current.Rendering is { ValueKind: JsonValueKind.Object } rendering)
            RecoveryPreview += "\n\n" + CutRenderingJson.Serialize(rendering, pretty: true);
        if (current.NextAction == "review" && Ulid.IsValid(current.Request) && ContentHash.IsValid(current.RequestHash) && response.Problem is null)
            RecoveryPreview += $"\n\nApprove on the runtime's machine with vericairn --embedded operator done {current.Request} --expected {current.RequestHash} --by {by}";
        if (response.Problem is { } problem) RecoveryPreview += "\n\n" + problem.Message;
    }

    /// <summary>Ask the local runtime to revalidate and resume the exact approved stop.</summary>
    public Task ResumeReleaseAsync(IEstateApi api, string? by, CancellationToken cancellationToken = default)
    {
        if (!CanResumeRelease || Selected is not { ExposureStop.Recovery: { } recovery } row || string.IsNullOrWhiteSpace(by))
            return Task.CompletedTask;
        ClearRecoveryPreview();
        var request = new ReleaseObserveRequest(row.Version, row.Repository, by, Product: row.Product, Provider: row.Provider) { Resume = recovery.StopOperation };
        return AnswerAsync(() => api.ReleaseObserveAsync(request, cancellationToken), BoundPublicationTarget());
    }

    /// <summary>Reconcile the possible handoff of the selected release and record its candidate when the provider proves the draft.</summary>
    public Task ReconcileReleaseAsync(IEstateApi api, string? by, CancellationToken cancellationToken = default)
    {
        if (!CanReconcileRelease || Selected is not { } row || string.IsNullOrWhiteSpace(by))
            return Task.CompletedTask;

        ClearRecoveryPreview();
        string signingState = string.IsNullOrWhiteSpace(Signing) ? "unsigned developer build" : Signing.Trim();
        var request = new ReleaseObserveRequest(row.Version, row.Repository, by, Lines(Qualified), Lines(Limitations), signingState,
            Product: row.Product, Provider: row.Provider) { Reconcile = true };
        return AnswerAsync(() => api.ReleaseObserveAsync(request, cancellationToken), BoundPublicationTarget());
    }
}
