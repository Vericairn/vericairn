// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;

namespace Vericairn.Sdk;

public sealed partial class VericairnClient
{
    private static string ActPath(string? principal) => "/v1/operator/act" + (principal is null ? string.Empty : "?by=" + Uri.EscapeDataString(principal));

    /// <inheritdoc />
    public OperatorActListResponse OperatorActItems(string? principal = null) => Get<OperatorActListResponse>(ActPath(principal))!;

    /// <summary>The cancellable OperatorActItems operation.</summary>
    public Task<OperatorActListResponse> OperatorActItemsAsync(string? principal = null, CancellationToken cancellationToken = default) =>
        ReadActAsync(ActPath(principal), cancellationToken);

    private static string ActListingPath(string? principal, bool heldCommands) =>
        ActPath(principal) + (heldCommands ? (principal is null ? "?" : "&") + "heldCommands=true" : "");

    /// <inheritdoc />
    public OperatorActListResponse OperatorActItems(string? principal, bool heldCommands) =>
        Get<OperatorActListResponse>(ActListingPath(principal, heldCommands))!;

    /// <inheritdoc />
    public Task<OperatorActListResponse> OperatorActItemsAsync(string? principal, bool heldCommands, CancellationToken cancellationToken = default) =>
        ReadActAsync(ActListingPath(principal, heldCommands), cancellationToken);

    /// <inheritdoc />
    public Task<OperatorActListResponse> OperatorHeldReviewAsync(string? principal, string reviewRequest, CancellationToken cancellationToken) =>
        OperatorHeldReviewAsync(principal, reviewRequest, complete: false, cancellationToken);

    /// <inheritdoc />
    public async Task<OperatorActListResponse> OperatorHeldReviewAsync(string? principal, string reviewRequest, bool complete, CancellationToken cancellationToken)
    {
        string path = ActPath(principal) + (principal is null ? "?" : "&") + "reviewRequest=" + Uri.EscapeDataString(reviewRequest);
        OperatorActListResponse response = await ReadActAsync(complete ? path + "&completeReview=true" : path, cancellationToken).ConfigureAwait(false);
        if (complete && response.Ok && !VerifiedHeldReview(response, principal, reviewRequest))
            throw new JsonException("The complete rendering does not verify against its request, operation and rendering hash.");
        return response;
    }

    private static bool VerifiedHeldReview(OperatorActListResponse response, string? principal, string reviewRequest)
    {
        if (response is not { By: { } by, ExactReview: { Request: { } request, Effect: { } operation } review }
            || principal is not null && principal != by || request.Id != reviewRequest
            || !ContentHash.IsValid(request.Hash) || !ContentHash.IsValid(operation.Hash))
            return false;

        JsonElement rendering = review.Rendering;
        JsonElement cut = Property(rendering, "cut");
        JsonElement records = Property(rendering, "records");
        if (Text(rendering, "format") != "vericairn.cut-rendering/1" || records.ValueKind != JsonValueKind.Array
            || Text(cut, "type") != "operator-request-close" || Text(cut, "by") != by
            || !Matches(Property(cut, "subject"), request, "operator-request"))
            return false;

        return records.EnumerateArray().Any(record => Matches(record, request, "operator-request")
                && Matches(Property(record, "subject"), operation, "operation"))
            && records.EnumerateArray().Any(record => Matches(record, operation, "operation"))
            && ContentHash.Sha256(CutRenderingJson.SerializeUtf8(rendering)) == review.Hash;

        static bool Matches(JsonElement item, OperatorClosePin pin, string type) =>
            Text(item, "id") == pin.Id && Text(item, "hash") == pin.Hash && Text(item, "type") == type;

        static JsonElement Property(JsonElement item, string name) =>
            item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out JsonElement value) ? value : default;

        static string? Text(JsonElement item, string name) =>
            Property(item, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    }

    private Task<OperatorActListResponse> ReadActAsync(string path, CancellationToken cancellationToken) =>
        RunOperationAsync<OperatorActListResponse>(nameof(OperatorActItems), async token => (await GetAsync<OperatorActListResponse>(path, cancellationToken: token).ConfigureAwait(false))!, false, OperationTimeout?.Invoke(nameof(OperatorActItems)), cancellationToken);

    /// <inheritdoc />
    public OperatorActResponse OperatorAct(OperatorActRequest request) => ActOutcome(request, Post<OperatorActRequest, OperatorActResponse>("/v1/operator/act", request));

    /// <summary>The cancellable OperatorAct operation.</summary>
    public Task<OperatorActResponse> OperatorActAsync(OperatorActRequest request, CancellationToken cancellationToken = default) =>
        RunOperationAsync<OperatorActResponse>(nameof(OperatorAct), async token => ActOutcome(request, await PostAsync<OperatorActRequest, OperatorActResponse>("/v1/operator/act", request, cancellationToken: token).ConfigureAwait(false)), true, OperationTimeout?.Invoke(nameof(OperatorAct)), cancellationToken);

    // A complete act names itself and returns one distinct receipt for each item chosen to sign or dismiss, each for a chosen item; receipts with
    // any problem but a reconciliation are contradictory.
    private static OperatorActResponse ActOutcome(OperatorActRequest request, OperatorActResponse? response)
    {
        HashSet<string> chosen = request.Choices is null ? [] : [.. request.Choices.Where(c => c is not null && c.Choice != "wait").Select(c => c.Item)];
        if (response?.Written is null || response.Written.Any(r => r?.Record is null || string.IsNullOrWhiteSpace(r.Record.Id) || string.IsNullOrWhiteSpace(r.Record.Hash)
                || string.IsNullOrWhiteSpace(r.Record.Path) || !chosen.Contains(r.Item))
            || response.Written.Select(r => r.Record.Id).Distinct(StringComparer.Ordinal).Count() != response.Written.Count
            || response.Ok && (response.Written.Count != chosen.Count || response.Written.Count > 0 && string.IsNullOrWhiteSpace(response.Act))
            || response.Written.Count > 0 && response.Problem is not null and not { Code: "reconcile-required" })
            throw new JsonException("The runtime returned no definite outcome of the act. Inspect the chosen items' records before signing again.");
        return response;
    }
}
