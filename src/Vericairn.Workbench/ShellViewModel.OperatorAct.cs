// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;
using Vericairn.Sdk;

namespace Vericairn.Workbench;

public sealed partial class ShellViewModel
{
    /// <summary>From 0.9.4 (OPS-24): opens the reviewed list of every ready operator item, as vericairn operator act --ready lists it.</summary>
    public Task<OperatorActDocument?> OpenOperatorActAsync(CancellationToken cancellationToken = default) => RunCommandAsync("Open Operator act", async token =>
    {
        OperatorActDocument page = Documents.OfType<OperatorActDocument>().FirstOrDefault() ?? new OperatorActDocument(
            () => connection?.Api, () => ActingPrincipalId, by => HeldPreviewAccess(by).Restriction,
            () => connection is PairedEstateConnection paired ? paired.Connection.Device : SelectedActing?.Id);
        await page.RefreshAsync(token).ConfigureAwait(true);
        if (HomeSelected) { SelectedRegion = Regions.First(r => r.Name == "Work"); }
        Inspector = "The operator items whose command is ready, each with what its signature records. Unselect any to leave it waiting or dismiss a request with your reason; the rest sign in one act on your own device, under one presence check where presence sessions apply.";
        Open(page);
        return page;
    }, cancellationToken);

    /// <summary>Reads the ready items again; reading signs nothing.</summary>
    public Task RefreshOperatorActAsync(OperatorActDocument? page, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Read ready operator items", token => page!.RefreshAsync(token), false, cancellationToken: cancellationToken);

    /// <summary>Opens the runtime's complete rendering for one held effect without writing or dispatching.</summary>
    public Task<TextDocument?> OpenHeldEffectAsync(OperatorEffectStopRow row, CancellationToken cancellationToken = default) =>
        RunCommandAsync<TextDocument?>("Open exact effect review", async token =>
        {
            if (!row.CanOpen || SelectedDocument is not OperatorActDocument act || !act.EffectStops.Contains(row)
                || act.By is not { } by || connection?.Api is not { } api)
                return null;

            (DeviceRequestSigner? signer, string? restriction) = HeldPreviewAccess(by);
            if (restriction is not null)
            {
                row.SetPreviewRestriction(restriction);
                return null;
            }
            // A client of a launch's private address hands its launch to the signed client, which checks each stream's peer.
            using VericairnClient? signed = api is VericairnClient runtime && signer is not null ? DaemonConnection.Signing(runtime, signer) : null;
            OperatorActListResponse answer = await (signed ?? api).OperatorHeldReviewAsync(by, row.Item.Subject.Id, token).ConfigureAwait(true);
            if (connection?.Api != api || ActingPrincipalId != by || SelectedDocument != act || !row.CanOpen) return null;
            string text = answer is { Ok: true, ExactReview: { } review } && review.Request == row.Item.Subject
                && review.Rendering.ValueKind == JsonValueKind.Object
                && review.Hash == ContentHash.Sha256(CutRenderingJson.SerializeUtf8(review.Rendering))
                ? $"Review snapshot. Refresh Operator act for the current hold and available actions.\n\nRendering {review.Hash}\n\n{CutRenderingJson.Serialize(review.Rendering, pretty: true)}"
                : answer.Problem?.Message ?? "The exact request changed or its complete rendering is unavailable. Refresh the held items.";
            var page = new TextDocument("Exact effect review", text, "effect-review");
            Open(page);
            return page;
        }, cancellationToken);

    private (DeviceRequestSigner? Signer, string? Restriction) HeldPreviewAccess(string? by)
    {
        if (connection is PairedEstateConnection)
            return (null, "On the runtime's desktop, open the exact effect review in Workbench's Operator act.");
        if (by is null || ActingPrincipalId != by)
            return (null, "Select the addressed operator and refresh Operator act to open the exact effect review.");
        if (connection?.Api is not { } api)
            return (null, "Reconnect to the runtime to open the exact effect review.");
        if (api is not VericairnClient) return (null, null);
        if (SelectedActing is { HeldHere: true } device && device.Principal == by
            && device.Admission.StartsWith("admitted", StringComparison.OrdinalIgnoreCase)
            && DeviceRequestSigner.Find(device.Id) is { } signer)
            return (signer, null);

        return (null, "Select the addressed operator's admitted device in Workbench on the runtime's desktop to open the exact effect review.");
    }

    private void RefreshHeldPreviewAccess()
    {
        foreach (OperatorActDocument act in Documents.OfType<OperatorActDocument>()) act.RefreshEffectPreviewAccess();
    }

    /// <summary>Signs the reviewed act, following the runtime's presence notices while it signs.</summary>
    public Task SignOperatorActAsync(OperatorActDocument? page, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Sign the operator act", token => page!.SignAsync(token), cancellationToken: cancellationToken, submission: true);
}
