// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Protocol;

public sealed partial class CancellationBoundApi
{
    /// <inheritdoc />
    public OperatorActListResponse OperatorActItems(string? principal = null) => inner.OperatorActItemsAsync(principal, cancellationToken).GetAwaiter().GetResult();

    /// <inheritdoc />
    public Task<OperatorActListResponse> OperatorActItemsAsync(string? principal = null, CancellationToken cancellationToken = default) => ForwardAsync(token => inner.OperatorActItemsAsync(principal, token), cancellationToken);

    /// <inheritdoc />
    public OperatorActListResponse OperatorActItems(string? principal, bool heldCommands) =>
        inner.OperatorActItemsAsync(principal, heldCommands, cancellationToken).GetAwaiter().GetResult();

    /// <inheritdoc />
    public Task<OperatorActListResponse> OperatorActItemsAsync(string? principal, bool heldCommands, CancellationToken cancellationToken = default) =>
        ForwardAsync(token => inner.OperatorActItemsAsync(principal, heldCommands, token), cancellationToken);

    /// <inheritdoc />
    public Task<OperatorActListResponse> OperatorHeldReviewAsync(string? principal, string reviewRequest, CancellationToken cancellationToken) =>
        ForwardAsync(token => inner.OperatorHeldReviewAsync(principal, reviewRequest, token), cancellationToken);

    /// <inheritdoc />
    public Task<OperatorActListResponse> OperatorHeldReviewAsync(string? principal, string reviewRequest, bool complete, CancellationToken cancellationToken) =>
        ForwardAsync(token => inner.OperatorHeldReviewAsync(principal, reviewRequest, complete, token), cancellationToken);

    /// <inheritdoc />
    public OperatorActResponse OperatorAct(OperatorActRequest request) => inner.OperatorActAsync(request, cancellationToken).GetAwaiter().GetResult();

    /// <inheritdoc />
    public Task<OperatorActResponse> OperatorActAsync(OperatorActRequest request, CancellationToken cancellationToken = default) => ForwardAsync(token => inner.OperatorActAsync(request, token), cancellationToken);
}
