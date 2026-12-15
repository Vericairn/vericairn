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
        OperatorActDocument page = Documents.OfType<OperatorActDocument>().FirstOrDefault() ?? new OperatorActDocument(() => connection?.Api, () => ActingPrincipalId);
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
                || ActingPrincipalId is not { } by || act.By != by || connection?.Api is not { } api)
                return null;

            using VericairnClient? signed = api is VericairnClient && connection is not PairedEstateConnection ? SignedDesktopClient(api, by) : null;
            OperatorActListResponse answer = signed is not null
                ? await Task.Run(() => signed.OperatorHeldReviewAsync(by, row.Item.Subject.Id, token), token).ConfigureAwait(true)
                : api is VericairnClient
                    ? new(by, [], new("denied", "Select the addressed operator's admitted device in Workbench on the runtime's Mac to open the exact effect review.", []))
                    : await api.OperatorHeldReviewAsync(by, row.Item.Subject.Id, token).ConfigureAwait(true);
            if (connection?.Api != api || ActingPrincipalId != by || SelectedDocument != act) return null;
            string text = answer is { Ok: true, ExactReview: { } review } && review.Request == row.Item.Subject
                && review.Rendering.ValueKind == JsonValueKind.Object
                && review.Hash == ContentHash.Sha256(CutRenderingJson.SerializeUtf8(review.Rendering))
                ? $"Rendering {review.Hash}\n\n{CutRenderingJson.Serialize(review.Rendering, pretty: true)}\n\n{row.Item.Clears}"
                : answer.Problem?.Message ?? "The exact request changed or its complete rendering is unavailable. Refresh the held items.";
            var page = new TextDocument("Exact effect review", text, "effect-review");
            Open(page);
            return page;
        }, cancellationToken);

    /// <summary>Signs the reviewed act, following the runtime's presence notices while it signs.</summary>
    public Task SignOperatorActAsync(OperatorActDocument? page, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Sign the operator act", token => page!.SignAsync(token), cancellationToken: cancellationToken, submission: true);
}
