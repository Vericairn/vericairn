// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Daemon;

/// <summary>
/// What a device-signed request may do once the runtime has bound it, from 0.6.0: it acts for its device's own principal only. The
/// check reads the request object the operation will receive, after binding, never the body a second time, so no encoding, spelling
/// or repetition in the body can make the check and the operation read different principals. A request of a type this does not know
/// is refused, so a new operation is held to a principal before it can be reached by a device. A write carries the device's identity
/// and verified key to the service, which rechecks its standing under the estate's write lock. Requests over the local socket carry
/// no device, and the operating system's identity of their caller stands for them as before.
/// </summary>
internal sealed class RequestScope(EstateService service, LocalNetworkLedger ledger, Action<string>? log = null, Action? beforeWrite = null) : IEndpointFilter
{
    /// <summary>
    /// The key under which a request network MCP runs in this process carries its <see cref="DeviceSigning"/> (MCP-03): its records
    /// are its device's to sign, never this machine's. Only the daemon's own MCP handler sets it; no HTTP request can.
    /// </summary>
    internal static readonly object SigningItem = new();

    /// <summary>The profile a loopback device must be permitted for network MCP, rechecked under the write lock as the local network's is.</summary>
    internal const string LoopbackProfile = "loopback";

    internal const string McpApprovalLocalOnly = "MCP approval is issued only over the runtime's local socket.";

    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        string? localSession = null;
        string? localPrincipal = null;
        bool localMcp = false;
        if (DaemonHost.OverLocalSocket(context.HttpContext.Features.Get<Microsoft.AspNetCore.Connections.Features.IConnectionItemsFeature>()?.Items)
            && context.HttpContext.Request.Headers[Vericairn.Sdk.VericairnClient.McpScopeHeader] is { Count: 1 } values
            && values[0] is { } marker)
        {
            localMcp = marker == "session";
            if (marker.StartsWith("session:", StringComparison.Ordinal))
            {
                string[] parts = marker.Split(':', 3);
                if (Guid.TryParseExact(parts[1], "N", out Guid identity))
                {
                    localMcp = true;
                    localSession = identity.ToString("N");
                    if (parts.Length == 3 && global::Vericairn.Records.Identity.Ulid.IsValid(parts[2])) localPrincipal = parts[2];
                }
            }
        }
        bool servingMcp = localMcp || context.HttpContext.Items.ContainsKey(SigningItem);
        // From 0.9.6 (FIX-212): one request is one operation, which reads each exact commit it pins once.
        using IDisposable reads = Vericairn.Runtime.Providers.OperationReads.Begin();
        using IDisposable? mcp = servingMcp ? service.ForMcpRequest(principal: localPrincipal, localSession: localSession) : null;
        try { return await InvokeScopedAsync(context, next).ConfigureAwait(false); }
        catch (McpExposureRefusal refusal)
        {
            return Results.Json(refusal.Problem, ProtocolJson.Options, statusCode: StatusCodes.Status403Forbidden);
        }
    }

    private async ValueTask<object?> InvokeScopedAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (!context.HttpContext.Items.TryGetValue(RequestAuthenticator.DeviceItem, out object? item) || item is not AuthenticatedDevice device)
        {
            if (!context.HttpContext.Request.Headers.TryGetValue(RunMcpBinding.Header, out var tickets))
                return await next(context).ConfigureAwait(false);

            (IDisposable? bound, Problem? refused) = tickets.Count == 1 && tickets[0] is string ticket
                ? service.ForRunMcpOperation(ticket, RequestAuthenticator.Operation(context.HttpContext))
                : (null, new Problem("mcp.binding", "A run MCP request carries exactly one binding.", []));
            using IDisposable? binding = bound;
            return refused is not null ? Results.Json(refused, ProtocolJson.Options, statusCode: StatusCodes.Status403Forbidden)
                : await next(context).ConfigureAwait(false);
        }

        string operation = RequestAuthenticator.Operation(context.HttpContext);
        if (Refusal(operation, device, DaemonHost.IsLocalSocketRequest(context.HttpContext)) is string machine)
        {
            return Denied(context.HttpContext, device, machine);
        }
        if ((operation.Equals("GET /v1/attention", StringComparison.OrdinalIgnoreCase) ||
            operation.Equals("GET /v1/handoff/desktop", StringComparison.OrdinalIgnoreCase)) &&
            context.Arguments.OfType<string>().FirstOrDefault() is string principal && principal != device.Principal)
            return Denied(context.HttpContext, device, operation.Equals("GET /v1/attention", StringComparison.OrdinalIgnoreCase)
                ? "Attention belongs to the requesting device's principal."
                : "Desktop handoffs belong to the requesting device's principal.");

        foreach (object? argument in context.Arguments)
        {
            if (Refusal(argument, device) is string refusal)
            {
                return Denied(context.HttpContext, device, refusal);
            }
        }

        // Network MCP's requests (MCP-03) are signed by their own device only, and on loopback need the loopback profile as well.
        DeviceSigning? signing = context.HttpContext.Items.TryGetValue(SigningItem, out object? rule) ? rule as DeviceSigning : null;
        string? profile = device.Token is not null ? McpOAuth.Profile : device.NetworkProfile ?? (signing is not null ? LoopbackProfile : null);

        // These reads carry their input in a POST body, with no signing key or write ledger needed; nor does a write that only
        // prepares its record for its device's signature, which writes nothing.
        bool write = signing?.Mode != DeviceSigningMode.Prepare && HttpMethods.IsPost(context.HttpContext.Request.Method) &&
            !operation.Equals("POST /v1/resources/read", StringComparison.OrdinalIgnoreCase) &&
            !operation.Equals("POST /v1/events/select", StringComparison.OrdinalIgnoreCase) &&
            // From 0.9.4 (ID-11): a presence lease is runtime state, never a record, and asks no signer on this machine.
            !operation.Equals("POST /v1/presence", StringComparison.OrdinalIgnoreCase) &&
            !operation.Equals("POST /v1/presence/{lease}/heartbeat", StringComparison.OrdinalIgnoreCase) &&
            !operation.Equals("POST /v1/releases/check", StringComparison.OrdinalIgnoreCase) &&
            // Preview reads, and the route refuses a mismatched mode before calling the service.
            !context.Arguments.OfType<ReleaseObserveRequest>().Any(request => request.PreviewRecovery ||
                request.IsRecovery != operation.Equals("POST /v1/releases/recover", StringComparison.OrdinalIgnoreCase)) &&
            !operation.Equals("POST /v1/resume", StringComparison.OrdinalIgnoreCase) &&
            !operation.Equals("POST /v1/templates/render", StringComparison.OrdinalIgnoreCase) &&
            !operation.Equals("POST /v1/estate-policies/hash", StringComparison.OrdinalIgnoreCase) &&
            !operation.Equals("POST /v1/records/prepare", StringComparison.OrdinalIgnoreCase) &&
            !operation.Equals("POST /v1/context/prepare", StringComparison.OrdinalIgnoreCase) &&
            !operation.Equals("POST /v1/context/brief", StringComparison.OrdinalIgnoreCase) &&
            !operation.Equals("POST /v1/overlaps/preview", StringComparison.OrdinalIgnoreCase) &&
            !operation.Equals("POST /v1/goals/{id}/step/check", StringComparison.OrdinalIgnoreCase) &&
            !operation.Equals("POST /v1/goals/check", StringComparison.OrdinalIgnoreCase) &&
            !context.Arguments.OfType<RunReconcileRequest>().Any(request => request.Settlements is null || request.PresenceDevice is not null) &&
            // The index is derived machine-local state, never a record: updating it is part of reading.
            !operation.Equals("POST /v1/search", StringComparison.OrdinalIgnoreCase) &&
            !operation.Equals("POST /v1/search/index", StringComparison.OrdinalIgnoreCase) &&
            !operation.Equals("POST /v1/search/replay", StringComparison.OrdinalIgnoreCase);
        if (!write)
        {
            using EstateService.RequestDeviceScope request = service.ForDeviceRequest(device.Identity, device.PublicKey, profile, signing, device.Token?.Current);
            return await next(context).ConfigureAwait(false);
        }

        // A network MCP write is kept in the ledger on loopback too (MCP-03): every network write names the device that asked.
        if (!device.LocalNetwork && signing is null)
        {
            return await WriteAsync(context, next, device, profile, signing, requireUnattendedSigner: false).ConfigureAwait(false);
        }

        // Direct writes from the local network must leave the person's presence key at this machine untouched. The runtime
        // refuses judgments at the signing boundary with the route's structured response. Other writes retain the preflight.
        bool requireUnattendedSigner = RequiresUnattendedSigner(operation, device, signing);
        if (requireUnattendedSigner && !JudgmentRequest(operation, context.Arguments) &&
            service.PresenceRefusal(device.Principal) is string presence)
        {
            return Denied(context.HttpContext, device, presence);
        }

        // Which paired device asked is kept before anything is written, flushed to disk; when it cannot be, nothing is written.
        string at = Records.Model.RecordParser.FormatTimestamp(DateTimeOffset.UtcNow);
        string id;
        try
        {
            id = ledger.Intend(at, device.Identity, device.Principal, operation);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"refused {operation} for device {device.Identity}: the local-network ledger cannot be written: {exception.Message}");
            return Results.Content(JsonSerializer.Serialize(new Problem("refused", $"The runtime cannot keep which paired device asks for this write, so it writes nothing: {exception.Message}", []), ProtocolJson.Options), "application/json", Encoding.UTF8, StatusCodes.Status503ServiceUnavailable);
        }

        object? result;
        try
        {
            result = await WriteAsync(context, next, device, profile, signing, requireUnattendedSigner).ConfigureAwait(false);
        }
        catch
        {
            Keep(id, at, device, operation, null, failed: true);
            throw;
        }

        Keep(id, at, device, operation, result, failed: false);
        return result;
    }

    /// <summary>Carries the verified device and key to each write, where the service rechecks them under its gate.</summary>
    private async ValueTask<object?> WriteAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next, AuthenticatedDevice device,
        string? profile, DeviceSigning? signing, bool requireUnattendedSigner)
    {
        using EstateService.RequestDeviceScope request = service.ForDeviceRequest(device.Identity, device.PublicKey, profile, signing,
            requireUnattendedSigner, device.Token?.Current);
        beforeWrite?.Invoke();
        object? result = await next(context).ConfigureAwait(false);
        return request.Refusal is Problem denied ? Denied(context.HttpContext, device, denied.Message) : result;
    }

    // Signed records and network MCP writes bring their own signature. Handoff preparation and attention acknowledgment only
    // change presentation state, so none of these operations asks a signing key on this machine.
    private static bool RequiresUnattendedSigner(string operation, AuthenticatedDevice device, DeviceSigning? signing) =>
        device.LocalNetwork && signing is null &&
        !operation.Equals("POST /v1/records/signed", StringComparison.OrdinalIgnoreCase) &&
        !operation.Equals("POST /v1/handoff/desktop", StringComparison.OrdinalIgnoreCase) &&
        !operation.Equals("POST /v1/attention/acknowledge", StringComparison.OrdinalIgnoreCase);

    private static bool JudgmentRequest(string operation, IList<object?> arguments) => arguments.Any(argument => argument switch
    {
        NewRecordRequest request => EstateService.IsPresenceJudgment(new RecordDraft(request.Type, request.By, request.Body)),
        OperatorRecordRequest request => EstateService.IsPresenceJudgment(new RecordDraft(request.Type, request.By, request.Body)),
        ResultRequest request => EstateService.IsPresenceJudgment(new RecordDraft("result", request.By, request.Body)),
        PromptUseRequest request => request.Ask is not null,
        GoalActionRequest request => request.ExpectedActiveStatusHash is not null &&
            operation.Equals("POST /v1/goals/{id}/pause", StringComparison.OrdinalIgnoreCase),
        DecisionNewRequest or OperatorActRequest or OperatorAnswerRequest or OperatorCloseRequest or OperatorRequestCloseRequest or
            ResultReviewRequest or DocumentReviewRequest or GoalAcceptRequest or GoalDecideRequest or GoalEvaluateRequest => true,
        _ => false,
    });

    /// <summary>
    /// Keeps the outcome of a write a paired device asked for, under its intent's id: the record it produced, or for a run's stop the
    /// run's id, or that it failed. An outcome that cannot be kept is logged; the start after closes its intent as interrupted.
    /// </summary>
    private void Keep(string id, string at, AuthenticatedDevice device, string operation, object? result, bool failed)
    {
        int status = result is IStatusCodeHttpResult { StatusCode: int code } ? code : StatusCodes.Status200OK;
        object? value = result is IValueHttpResult { Value: object answered } ? answered : null;
        RecordWritten? written = value switch
        {
            WriteOutcome { Written: RecordWritten record } => record,
            WorkProgressResponse { Ok: true, Written: RecordWritten record } => record,
            RunSettleResponse { Operation: RecordWritten record } => record,
            RunReconcileResponse { Written: RecordWritten record } => record,
            TakeoverResponse { Ok: true, Assignment: RecordWritten assignment } => assignment,
            OperatorRecordResponse { Record: RecordWritten record } => record,
            OperatorCloseResponse close => close.Written.Count == 0 ? null : close.Written[^1],
            // From 0.9.4 (OPS-16, OPS-24): an act names its last stored record, as operator close does.
            OperatorAnswerResponse answers => answers.Written.Count == 0 ? null : answers.Written[^1],
            OperatorActResponse act => act.Written.Count == 0 ? null : act.Written[^1].Record,
            DocumentPassAssignResponse pass => pass.Written.Count == 0 ? null : pass.Written[^1],
            PackagesResponse packages => packages.Operation ?? (packages.Packages.Count > 0 ? packages.Packages[^1].Observation : packages.Intent),
            SecurityReportsResponse reports => reports.Triage,
            WorkMovePlanResponse move => move.Written.Count == 0 ? null : move.Written[^1],
            ReleaseReviewBriefResponse review => review.Assignment,
            ReleaseResponse release when operation == "POST /v1/releases/withdraw" => release.Operation ?? release.Release,
            _ => null,
        };
        string? run = value is RunStopResponse { Ok: true } stop ? stop.Run : null;
        bool done = !failed && status < 300 && value is not WriteOutcome { Ok: false } and not WorkProgressResponse { Ok: false } and not RunStopResponse { Ok: false } and not TakeoverResponse { Ok: false } and not OperatorRecordResponse { Ok: false } and not PackagesResponse { Ok: false } and not SecurityReportsResponse { Ok: false } and not ObserversResponse { Ok: false } and not StopDrillResponse { Ok: false };
        if (value is DesktopHandoffResponse { Problem: not null }) done = false;
        if (value is AttentionAcknowledgeResponse { Ok: false } or WorkMovePlanResponse { Ok: false } or RunSettleResponse { Ok: false } or RunReconcileResponse { Ok: false } or OperatorCloseResponse { Ok: false } or OperatorAnswerResponse { Ok: false } or OperatorActResponse { Ok: false } or PromptUseResponse { Ok: false } or ReleaseReviewBriefResponse { Ok: false } or DocumentPassAssignResponse { Ok: false } || operation == "POST /v1/releases/withdraw" && value is ReleaseResponse { Ok: false }) done = false;
        try
        {
            ledger.Settle(new LocalNetworkWrite(at, device.Identity, device.Principal, operation, written?.Id ?? run, written?.Hash, written?.Path, id, done ? "written" : "failed"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"the outcome of {operation} for device {device.Identity} ({id}) could not be kept in the local-network ledger: {exception.Message}");
        }
    }

    /// <summary>
    /// Each served operation's scope: a bound request rule, or no principal named in its arguments (read views, raw bytes and
    /// bodyless operations). This table is independent of the route registry: a newly added route is refused until its scope is declared.
    /// </summary>
    private static readonly Dictionary<string, Type?> Operations = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GET /v1/companions"] = null,
        ["GET /v1/companions/render"] = typeof(CompanionRequest),
        ["GET /v1/companions/sources"] = typeof(CompanionRequest),
        ["GET /v1/companions/compare"] = typeof(CompanionCompareRequest),
        ["GET /v1/estate-policies"] = null,
        ["GET /v1/estate-policies/kinds"] = null,
        ["POST /v1/estate-policies/hash"] = typeof(PolicyHashRequest),
        ["GET /v1/estate-policies/evaluate"] = null,
        ["GET /v1/estate-policies/{key}/view"] = null,
        ["GET /v1/writing-exceptions"] = null,
        ["GET /v1/writing-exceptions/{id}"] = null,
        ["GET /v1/estate-policies/access"] = null,
        ["POST /v1/estate-policies"] = typeof(PolicyChangeRequest),
        ["POST /v1/estate-policies/{key}/revisions"] = typeof(PolicyChangeRequest),
        ["POST /v1/estate-policies/{key}/retire"] = typeof(PolicyChangeRequest),
        ["POST /v1/estate-policies/{key}/exceptions"] = typeof(PolicyChangeRequest),
        ["POST /v1/estate-policies/{key}/exceptions/{id}/revoke"] = typeof(PolicyChangeRequest),
        ["POST /v1/writing-exceptions"] = typeof(PolicyChangeRequest),
        ["POST /v1/writing-exceptions/{id}/remove"] = typeof(WritingExceptionRemoveRequest),
        ["POST /v1/work/{key}/placement"] = typeof(WorkPlaceRequest),
        ["GET /v1/health"] = null,
        ["GET /v1/communication"] = null,
        ["GET /v1/prompts"] = null,
        ["GET /v1/resources"] = null,
        ["POST /v1/resources/read"] = typeof(ResourceRequest),
        ["POST /v1/prompts"] = typeof(PromptSaveRequest),
        ["POST /v1/prompts/preferences"] = typeof(PromptPreferenceRequest),
        ["POST /v1/prompts/copy"] = typeof(PromptCopyRequest),
        ["POST /v1/prompts/use"] = typeof(PromptUseRequest),
        ["POST /v1/communication"] = typeof(CommunicationSetRequest),
        ["POST /v1/communication/delegations"] = typeof(CommunicationDelegateRequest),
        ["GET /v1/status"] = null,
        ["POST /v1/status/observations"] = typeof(EstateObserveRequest),
        ["GET /v1/progress"] = null,
        ["GET /v1/attention"] = null,
        ["POST /v1/attention/acknowledge"] = typeof(AttentionAcknowledgeRequest),
        ["GET /v1/handoff"] = null,
        ["GET /v1/handoff/desktop"] = null,
        ["POST /v1/handoff/desktop"] = typeof(DesktopHandoffRequest),
        ["POST /v1/handoff/desktop/open"] = typeof(DesktopHandoffOpenRequest),
        ["POST /v1/handoff/desktop/remove"] = typeof(DesktopHandoffRemoveRequest),
        ["POST /v1/resume"] = typeof(HandoffPackage),
        ["GET /v1/context/work/{key}"] = null,
        ["GET /v1/context/work/{key}/brief"] = null,
        ["GET /v1/context/original/{pin}"] = null,
        ["POST /v1/context/prepare"] = typeof(ContextRequest),
        ["POST /v1/context/brief"] = typeof(BriefContextRequest),
        ["POST /v1/search"] = typeof(SearchRequest),
        ["POST /v1/search/index"] = typeof(SearchIndexRequest),
        ["POST /v1/search/replay"] = typeof(SearchReplayRequest),
        ["GET /v1/context/{manifest}/sources/{source}"] = null,
        ["GET /v1/validate"] = null,
        ["GET /v1/check"] = null,
        ["GET /v1/records/{id}"] = null,
        ["GET /v1/records"] = null,
        ["POST /v1/records"] = typeof(NewRecordRequest),
        ["POST /v1/records/prepare"] = typeof(NewRecordRequest),
        ["POST /v1/records/signed"] = typeof(SignedRecordRequest),
        ["POST /v1/decisions/new"] = typeof(DecisionNewRequest),
        ["GET /v1/decisions"] = null,
        ["GET /v1/decisions/basis"] = null,
        ["GET /v1/decisions/{id}"] = null,
        ["GET /v1/work/{key}/brief"] = null,
        ["GET /v1/work/{key}"] = null,
        ["POST /v1/work/new"] = typeof(WorkNewRequest),
        ["POST /v1/work/assign"] = typeof(AssignRequest),
        ["POST /v1/work/attempt"] = typeof(AttemptRequest),
        ["GET /v1/progress/{id}"] = null,
        ["POST /v1/work/progress"] = typeof(WorkProgressRequest),
        ["POST /v1/work/result"] = typeof(ResultRequest),
        ["POST /v1/work/review"] = typeof(ResultReviewRequest),
        ["POST /v1/work/amend"] = typeof(AmendRequest),
        ["POST /v1/standing/outputs"] = typeof(StandingOutputRequest),
        ["POST /v1/work/takeover"] = typeof(TakeoverRequest),
        ["GET /v1/devices"] = null,
        ["GET /v1/devices/{id}/revocation-reach"] = null,
        ["POST /v1/devices"] = typeof(DeviceCreateRequest),
        ["POST /v1/devices/admit"] = typeof(AdmitRequest),
        ["POST /v1/devices/rename"] = typeof(DeviceRenameRequest),
        ["POST /v1/devices/rotate"] = typeof(DeviceRotateRequest),
        ["POST /v1/devices/revoke"] = typeof(RevokeRequest),
        ["POST /v1/devices/recovery"] = typeof(DeviceRecoveryRequest),
        ["GET /v1/releases"] = null,
        ["GET /v1/release-bases/{hash}"] = null,
        ["GET /v1/documents"] = null,
        ["GET /v1/templates"] = null,
        ["POST /v1/templates/render"] = typeof(TemplateRenderRequest),
        ["GET /v1/documents/{id}/sections"] = null,
        ["GET /v1/documents/{id}/sections/{section}/brief"] = null,
        ["POST /v1/documents/new"] = typeof(DocumentNewRequest),
        ["GET /v1/documents/pass/{version}"] = null,
        ["POST /v1/documents/pass/{version}/assignments"] = typeof(DocumentPassAssignRequest),
        ["POST /v1/documents/adopt"] = typeof(DocumentAdoptRequest),
        ["POST /v1/documents/{id}/reviews"] = typeof(DocumentReviewRequest),
        ["POST /v1/documents/pin"] = typeof(DocumentPinRequest),
        ["GET /v1/asks"] = null,
        // The reader is the device's own principal; the route refuses a request naming another, and every delivery is judged again.
        ["GET /v1/events"] = null,
        ["GET /v1/events/{key}"] = null,
        ["POST /v1/events/select"] = typeof(EventSelectRequest),
        ["POST /v1/presence/prompts"] = typeof(PresencePromptsRequest),
        ["POST /v1/presence"] = typeof(PresenceRegisterRequest),
        ["POST /v1/presence/{lease}/heartbeat"] = null,
        ["DELETE /v1/presence/{lease}"] = null,
        ["GET /v1/presence"] = null,
        ["GET /v1/operator/actions"] = null,
        ["GET /v1/operator/requests"] = null,
        ["POST /v1/operator/requests"] = typeof(OperatorRequestWriteRequest),
        ["POST /v1/operator/asks/{id}/carry"] = typeof(OperatorRequestCarryRequest),
        ["POST /v1/operator/requests/{id}/done"] = typeof(OperatorRequestCloseRequest),
        ["POST /v1/operator/requests/{id}/dismiss"] = typeof(OperatorRequestCloseRequest),
        ["POST /v1/operator/record"] = typeof(OperatorRecordRequest),
        ["GET /v1/operator/unfinished"] = null,
        ["POST /v1/operator/unfinished"] = typeof(OperatorFinishRequest),
        ["POST /v1/operator/unfinished/abandon"] = typeof(OperatorAbandonRequest),
        ["GET /v1/operator/answers"] = null,
        ["POST /v1/operator/answers"] = typeof(OperatorAnswerRequest),
        ["GET /v1/operator/act"] = null,
        ["POST /v1/operator/act"] = typeof(OperatorActRequest),
        ["GET /v1/operator/close"] = null,
        ["POST /v1/operator/close"] = typeof(OperatorCloseRequest),
        ["GET /v1/goals"] = null,
        ["POST /v1/goals"] = typeof(GoalProposeRequest),
        ["POST /v1/goals/check"] = typeof(GoalProposeCheckRequest),
        ["GET /v1/goals/{id}"] = null,
        ["GET /v1/goals/{id}/next"] = null,
        ["GET /v1/goals/{id}/due"] = null,
        ["GET /v1/overlaps"] = null,
        ["POST /v1/overlaps/preview"] = typeof(OverlapPreviewRequest),
        ["POST /v1/goals/{id}/step"] = typeof(GoalStepRequest),
        ["POST /v1/goals/{id}/step/check"] = typeof(GoalStepRequest),
        ["POST /v1/goals/{id}/activate"] = typeof(GoalActionRequest),
        ["POST /v1/goals/{id}/pause"] = typeof(GoalActionRequest),
        ["POST /v1/goals/{id}/resume"] = typeof(GoalActionRequest),
        ["POST /v1/goals/{id}/stop"] = typeof(GoalActionRequest),
        ["POST /v1/goals/{id}/evaluate"] = typeof(GoalEvaluateRequest),
        ["POST /v1/goals/{id}/accept"] = typeof(GoalAcceptRequest),
        ["POST /v1/goals/{id}/close"] = typeof(GoalCloseRequest),
        ["POST /v1/goals/{id}/decide"] = typeof(GoalDecideRequest),
        ["GET /v1/providers"] = null,
        ["GET /v1/launchers"] = null,
        ["GET /v1/runs"] = null,
        ["POST /v1/runs"] = typeof(RunStartRequest),
        ["POST /v1/runs/prepare"] = typeof(RunStartRequest),
        ["POST /v1/harness-qualifications"] = typeof(HarnessQualifyRequest),
        ["POST /v1/runs/drill"] = typeof(StopDrillRequest),
        ["POST /v1/runs/{id}/stop"] = typeof(RunStopRequest),
        ["POST /v1/runs/{id}/settle"] = typeof(RunSettleRequest),
        ["POST /v1/runs/reconcile"] = typeof(RunReconcileRequest),
        ["POST /v1/work/{key}/move-plan"] = typeof(WorkMovePlanRequest),
        ["POST /v1/releases/withdraw"] = typeof(ReleaseWithdrawRequest),
        ["GET /v1/releases/{version}/review-brief"] = null,
        ["POST /v1/releases/{version}/review-brief"] = typeof(ReleaseReviewAssignRequest),
        ["POST /v1/releases/check"] = typeof(ReleaseSubmitRequest),
        ["POST /v1/releases/submit"] = typeof(ReleaseSubmitRequest),
        ["POST /v1/releases/observe"] = typeof(ReleaseObserveRequest),
        ["POST /v1/releases/recover"] = typeof(ReleaseObserveRequest),
        ["POST /v1/changes/push"] = typeof(ChangesPushRequest),
        ["POST /v1/changes/open"] = typeof(ChangesOpenRequest),
        ["POST /v1/changes/merge"] = typeof(ChangesMergeRequest),
        ["POST /v1/changes/scan"] = typeof(ChangesScanRequest),
        ["POST /v1/changes/observe"] = typeof(ChangesObserveRequest),
        ["POST /v1/changes/audit"] = typeof(ChangesAuditRequest),
        ["POST /v1/packages/observe"] = typeof(PackagesObserveRequest),
        ["POST /v1/packages/unlist"] = typeof(PackagesUnlistRequest),
        ["POST /v1/packages/deprecate"] = typeof(PackagesDeprecateRequest),
        ["POST /v1/security-reports/poll"] = typeof(SecurityReportsPollRequest),
        ["POST /v1/security-reports/triage"] = typeof(SecurityReportTriageRequest),
        ["GET /v1/observers"] = null,
        ["POST /v1/observers/declare"] = typeof(ObserverDeclareRequest),
        ["POST /v1/observers/report"] = typeof(ObserverReportRequest),
        ["POST /v1/observers/withdraw"] = typeof(ObserverWithdrawRequest),

        ["POST /v1/estate/upgrade"] = typeof(UpgradeRequest),
        ["POST /v1/history/checkpoints"] = typeof(HistoryCheckpointRequest),
        ["POST /v1/estate/first-authority"] = typeof(FirstAuthorityRequest),
        ["POST /v1/estate/export"] = typeof(ExportRequest),
        ["GET /v1/reconcile"] = null,
        ["GET /v1/recover/inspect"] = null,
        ["GET /v1/objects"] = null,
        ["POST /v1/objects"] = null,
        ["GET /v1/objects/verify"] = null,
        ["GET /v1/objects/{hash}"] = null,
        ["POST /v1/shutdown"] = null,
        ["POST /v1/pairings"] = typeof(PairingIssueRequest),
        ["POST /v1/runtime/mcp/authorize"] = typeof(McpAuthorizeRequest), // The route also requires the local socket.
        ["POST /v1/pairing/hello"] = typeof(PairingHello),
        ["POST /v1/pairing/confirm"] = typeof(PairingConfirm),
        ["GET /v1/runtime/identity"] = null,
        ["POST /v1/runtime/certificate"] = typeof(CertificateRotateRequest),
        ["GET " + OpenApiDocument.Path] = null,
    };

    /// <summary>Whether an operation has a scope rule, including the rule of its bound request type.</summary>
    internal static bool Covers(string operation) => Operations.TryGetValue(operation, out Type? type) && (type is null || Covers(type));

    /// <summary>
    /// Stopping the runtime, replacing its certificate or identity, and inspecting revocation reach require an administrator.
    /// The local-network profile also refuses shutdown and certificate or identity changes as operations on the runtime's own machine.
    /// </summary>
    private string? Refusal(string operation, AuthenticatedDevice device, bool localSocket) =>
        !Covers(operation)
            ? $"{operation} has no request scope rule and is refused."
            : !localSocket && operation == "POST /v1/handoff/desktop/open"
            ? "Open the handoff from Workbench on the runtime's machine."
            : !localSocket && operation == "POST /v1/handoff/desktop/remove"
            ? "Remove the handoff from Workbench on the runtime's machine."
            : operation == "GET /v1/devices/{id}/revocation-reach"
            ? Administrator("Reading revocation reach", device)
            : operation is "POST /v1/shutdown" or "POST /v1/runtime/certificate" && !service.Administers(device.Principal)
            ? $"{operation} is an administrator's: device {device.Identity} acts for {device.Principal}, which is neither an operator nor holds the 'administer' scope. On the runtime's machine its operating-system user reaches it over the local socket."
            : null;

    /// <summary>
    /// Each request type an operation binds, with how it names the principal acting. Every request type of the protocol is here: a
    /// test holds the table to the protocol, and a device-signed request of a type that is not is refused.
    /// </summary>
    private static readonly Dictionary<Type, Func<RequestScope, object, AuthenticatedDevice, string?>> Rules = new()
    {
        [typeof(CompanionRequest)] = (_, _, _) => null,
        [typeof(CompanionCompareRequest)] = (_, _, _) => null,
        [typeof(PolicyHashRequest)] = (_, _, _) => null,
        [typeof(TemplateRenderRequest)] = (_, _, _) => null,
        [typeof(PolicyChangeRequest)] = (_, r, d) => Acting(((PolicyChangeRequest)r).By, d),
        [typeof(WritingExceptionRemoveRequest)] = (_, r, d) => Acting(((WritingExceptionRemoveRequest)r).By, d),
        [typeof(WorkPlaceRequest)] = (_, r, d) => Acting(((WorkPlaceRequest)r).By, d),
        [typeof(HandoffPackage)] = (_, _, _) => null,
        [typeof(DesktopHandoffRequest)] = (_, r, d) => Acting(((DesktopHandoffRequest)r).By, d),
        [typeof(DesktopHandoffOpenRequest)] = (_, r, d) => Acting(((DesktopHandoffOpenRequest)r).By, d),
        [typeof(DesktopHandoffRemoveRequest)] = (_, r, d) => Acting(((DesktopHandoffRemoveRequest)r).By, d),
        [typeof(CommunicationSetRequest)] = (_, r, d) => Acting(((CommunicationSetRequest)r).By, d),
        [typeof(AttentionAcknowledgeRequest)] = (_, r, d) => Acting(((AttentionAcknowledgeRequest)r).By, d),
        [typeof(PromptSaveRequest)] = (_, r, d) => Acting(((PromptSaveRequest)r).By, d),
        [typeof(PromptPreferenceRequest)] = (_, r, d) => Acting(((PromptPreferenceRequest)r).By, d),
        [typeof(PromptCopyRequest)] = (_, r, d) => Acting(((PromptCopyRequest)r).By, d),
        [typeof(PromptUseRequest)] = (_, r, d) => Acting(((PromptUseRequest)r).By, d),
        [typeof(PromptQuery)] = (_, _, _) => null,
        [typeof(ResourceRequest)] = (_, _, _) => null,
        // From 0.9.4 (CODE-73): a preview reads a draft brief and records nothing.
        [typeof(OverlapPreviewRequest)] = (_, _, _) => null,
        // A selecting read (MCP-05) reads for the device's own principal; the route refuses another and judges every delivery again.
        [typeof(EventSelectRequest)] = (_, r, d) => Optional(((EventSelectRequest)r).Principal, d),
        // From 0.9.4 (ID-11): a device registers presence for its own principal; its lease answers only that device.
        [typeof(PresenceRegisterRequest)] = (_, r, d) => Optional(((PresenceRegisterRequest)r).Principal, d),
        // From 0.9.3 (FIX-124): presence notices name what the person at the runtime's machine is asked to sign there; no device reads them.
        [typeof(PresencePromptsRequest)] = (_, _, _) => "Presence notices belong to the person at the runtime's machine and are read over its local socket only.",
        // A search, or a package, may be asked for a principal only to narrow what it reads: a device's request names its own or none.
        [typeof(SearchRequest)] = (_, r, d) => Optional(((SearchRequest)r).Principal, d),
        [typeof(ContextRequest)] = (_, r, d) => Optional(((ContextRequest)r).Principal, d),
        [typeof(BriefContextRequest)] = (_, r, d) => Optional(((BriefContextRequest)r).Principal, d),
        [typeof(SearchIndexRequest)] = (_, _, _) => null,
        [typeof(SearchReplayRequest)] = (_, _, _) => null,
        [typeof(CommunicationDelegateRequest)] = (_, r, d) => Acting(((CommunicationDelegateRequest)r).By, d),
        [typeof(EstateObserveRequest)] = (_, r, d) => Acting(((EstateObserveRequest)r).By, d),
        [typeof(NewRecordRequest)] = (_, r, d) => Acting(((NewRecordRequest)r).By, d) ?? DeviceRecord(((NewRecordRequest)r).Type, d),
        // Its plan was prepared for one device, which alone may send it: the service holds the request to that device, and a signing
        // device it names (a phone's presence device) to an admitted device of the same principal that needs its owner's presence.
        [typeof(SignedRecordRequest)] = (scope, r, d) => scope.OwnDevice(((SignedRecordRequest)r).Device, d),
        [typeof(OperatorRecordRequest)] = (_, r, d) => Acting(((OperatorRecordRequest)r).By, d) ?? DeviceRecord(((OperatorRecordRequest)r).Type, d),
        [typeof(OperatorFinishRequest)] = (_, r, d) => Acting(((OperatorFinishRequest)r).By, d),
        [typeof(OperatorAbandonRequest)] = (_, _, _) => "End an unfinished operator action from the local runtime connection.",
        [typeof(OperatorCloseRequest)] = (_, r, d) => Acting(((OperatorCloseRequest)r).By, d),
        [typeof(OperatorAnswerRequest)] = (_, r, d) => Acting(((OperatorAnswerRequest)r).By, d),
        [typeof(OperatorActRequest)] = (_, r, d) => Acting(((OperatorActRequest)r).By, d),
        [typeof(OperatorRequestWriteRequest)] = (_, r, d) => Acting(((OperatorRequestWriteRequest)r).By, d),
        [typeof(OperatorRequestCarryRequest)] = (_, r, d) => Acting(((OperatorRequestCarryRequest)r).By, d),
        [typeof(OperatorRequestCloseRequest)] = (_, r, d) => Acting(((OperatorRequestCloseRequest)r).By, d),
        [typeof(GoalStepRequest)] = (_, r, d) => Acting(((GoalStepRequest)r).By, d),
        [typeof(TakeoverRequest)] = (_, r, d) => Acting(((TakeoverRequest)r).By, d),
        [typeof(WorkNewRequest)] = (_, r, d) => Acting(((WorkNewRequest)r).By, d),
        [typeof(AssignRequest)] = (_, r, d) => Acting(((AssignRequest)r).By, d),
        [typeof(AttemptRequest)] = (_, r, d) => Acting(((AttemptRequest)r).By, d),
        [typeof(WorkProgressRequest)] = (_, r, d) => Acting(((WorkProgressRequest)r).By, d),
        [typeof(ResultRequest)] = (_, r, d) => Acting(((ResultRequest)r).By, d),
        [typeof(ResultReviewRequest)] = (_, r, d) => Acting(((ResultReviewRequest)r).By, d),
        [typeof(AmendRequest)] = (_, r, d) => Acting(((AmendRequest)r).By, d),
        [typeof(StandingOutputRequest)] = (_, r, d) => Acting(((StandingOutputRequest)r).By, d),
        [typeof(DeviceCreateRequest)] = (_, r, d) => Acting(((DeviceCreateRequest)r).Principal, d),
        [typeof(AdmitRequest)] = (_, r, d) => Acting(((AdmitRequest)r).By, d) ?? Recovery(((AdmitRequest)r).Recovery, d),
        [typeof(RevokeRequest)] = (_, r, d) => Acting(((RevokeRequest)r).By, d) ?? Recovery(((RevokeRequest)r).Recovery, d),
        [typeof(DeviceRecoveryRequest)] = (_, r, d) => Acting(((DeviceRecoveryRequest)r).Principal, d),
        [typeof(DeviceRenameRequest)] = (scope, r, d) => scope.OwnDevice(((DeviceRenameRequest)r).Device, d),
        [typeof(DeviceRotateRequest)] = (scope, r, d) => scope.OwnDevice(((DeviceRotateRequest)r).Device, d),
        [typeof(DocumentReviewRequest)] = (_, r, d) => Acting(((DocumentReviewRequest)r).By, d),
        [typeof(DecisionNewRequest)] = (_, r, d) => Acting(((DecisionNewRequest)r).By, d),
        [typeof(DocumentPinRequest)] = (_, r, d) => Acting(((DocumentPinRequest)r).By, d),
        [typeof(DocumentNewRequest)] = (_, r, d) => Acting(((DocumentNewRequest)r).By, d),
        [typeof(DocumentPassAssignRequest)] = (_, r, d) => Acting(((DocumentPassAssignRequest)r).By, d),
        [typeof(DocumentAdoptRequest)] = (_, r, d) => Acting(((DocumentAdoptRequest)r).By, d),
        [typeof(GoalProposeRequest)] = (_, r, d) => Acting(((GoalProposeRequest)r).By, d),
        [typeof(GoalProposeCheckRequest)] = (_, r, d) => Acting(((GoalProposeCheckRequest)r).By, d),
        [typeof(GoalActionRequest)] = (_, r, d) => Acting(((GoalActionRequest)r).By, d),
        [typeof(GoalEvaluateRequest)] = (_, r, d) => Acting(((GoalEvaluateRequest)r).By, d),
        [typeof(GoalAcceptRequest)] = (_, r, d) => Acting(((GoalAcceptRequest)r).By, d),
        [typeof(GoalCloseRequest)] = (_, r, d) => Acting(((GoalCloseRequest)r).By, d),
        [typeof(GoalDecideRequest)] = (_, r, d) => Acting(((GoalDecideRequest)r).By, d),
        [typeof(WorkMovePlanRequest)] = (_, r, d) => Acting(((WorkMovePlanRequest)r).By, d),
        [typeof(ReleaseWithdrawRequest)] = (_, r, d) => Acting(((ReleaseWithdrawRequest)r).By, d),
        [typeof(ReleaseReviewAssignRequest)] = (_, r, d) => Acting(((ReleaseReviewAssignRequest)r).By, d),
        [typeof(ReleaseSubmitRequest)] = (_, r, d) => Acting(((ReleaseSubmitRequest)r).By, d),
        [typeof(ReleaseObserveRequest)] = (_, r, d) => Acting(((ReleaseObserveRequest)r).By, d),
        [typeof(ChangesPushRequest)] = (_, r, d) => Acting(((ChangesPushRequest)r).By, d),
        [typeof(ChangesOpenRequest)] = (_, r, d) => Acting(((ChangesOpenRequest)r).By, d),
        [typeof(ChangesMergeRequest)] = (_, r, d) => Acting(((ChangesMergeRequest)r).By, d),
        [typeof(ChangesScanRequest)] = (_, r, d) => Acting(((ChangesScanRequest)r).By, d),
        [typeof(ChangesObserveRequest)] = (_, r, d) => Acting(((ChangesObserveRequest)r).By, d),
        [typeof(ChangesAuditRequest)] = (_, r, d) => Acting(((ChangesAuditRequest)r).By, d),
        [typeof(PackagesObserveRequest)] = (_, r, d) => Acting(((PackagesObserveRequest)r).By, d),
        [typeof(PackagesUnlistRequest)] = (_, r, d) => Acting(((PackagesUnlistRequest)r).By, d),
        [typeof(PackagesDeprecateRequest)] = (_, r, d) => Acting(((PackagesDeprecateRequest)r).By, d),
        [typeof(SecurityReportsPollRequest)] = (_, r, d) => Acting(((SecurityReportsPollRequest)r).By, d),
        [typeof(SecurityReportTriageRequest)] = (_, r, d) => Acting(((SecurityReportTriageRequest)r).By, d),
        [typeof(ObserverDeclareRequest)] = (_, r, d) => Acting(((ObserverDeclareRequest)r).By, d),
        [typeof(ObserverReportRequest)] = (_, r, d) => Acting(((ObserverReportRequest)r).By, d),
        [typeof(ObserverWithdrawRequest)] = (_, r, d) => Acting(((ObserverWithdrawRequest)r).By, d),

        [typeof(UpgradeRequest)] = (_, r, d) => ((UpgradeRequest)r).Check ? Optional(((UpgradeRequest)r).By, d) : Acting(((UpgradeRequest)r).By, d) ?? Upgrade(d),
        [typeof(HistoryCheckpointRequest)] = (_, r, d) => ((HistoryCheckpointRequest)r).Check ? Optional(((HistoryCheckpointRequest)r).By, d) : Acting(((HistoryCheckpointRequest)r).By, d) ?? Adoption((HistoryCheckpointRequest)r, d),
        // From 0.9.3 (CODE-72): the manifest is no record and nothing signs it, so naming the first authority is the root operator's act at the
        // runtime's local socket, where the operating system's identity of the caller stands for it; no device lists or writes it.
        [typeof(FirstAuthorityRequest)] = (_, _, _) => "Naming the estate's first authority writes its manifest on the runtime's own machine and is the root operator's act over the local socket there; a device-signed request neither lists the candidates nor names one.",
        [typeof(ExportRequest)] = (scope, r, d) => Acting(((ExportRequest)r).By, d) ?? scope.Administrator("An export writes the whole estate to a path on the runtime's machine", d),
        [typeof(RunStartRequest)] = (_, r, d) => Acting(((RunStartRequest)r).By, d),
        [typeof(HarnessQualifyRequest)] = (_, r, d) => Acting(((HarnessQualifyRequest)r).By, d),
        [typeof(RunStopRequest)] = (_, r, d) => Acting(((RunStopRequest)r).By, d),
        // From 0.9.4 (OPS-21): the drill starts a scratch run on the runtime's machine and signs its verification there.
        [typeof(StopDrillRequest)] = (_, _, _) => "The stop drill starts a scratch run on the runtime's machine and signs its verification with a device held there; run it over the local socket on that machine.",
        [typeof(RunSettleRequest)] = (_, r, d) => Acting(((RunSettleRequest)r).By, d),
        [typeof(RunReconcileRequest)] = (_, r, d) => r is RunReconcileRequest { Settlements: not null, PresenceDevice: null }
            ? "Prepare reconciliation for your verified presence device, or sign through the runtime's local socket."
            : Optional(((RunReconcileRequest)r).By, d),
        [typeof(PairingIssueRequest)] = (_, r, d) => Acting(((PairingIssueRequest)r).By, d),
        [typeof(McpAuthorizeRequest)] = (_, r, d) => Acting(((McpAuthorizeRequest)r).By, d) ?? McpApprovalLocalOnly,

        // No principal acts in these: the rotation's authority is the operation's, and the pairing exchange is the code's.
        [typeof(CertificateRotateRequest)] = (_, _, _) => null,
        [typeof(PairingHello)] = (_, _, _) => null,
        [typeof(PairingConfirm)] = (_, _, _) => null,
    };

    /// <summary>Whether a request type is one this holds to a principal; a device-signed request of any other protocol type is refused.</summary>
    internal static bool Covers(Type type) => Rules.ContainsKey(type);

    /// <summary>
    /// Why a bound argument may not proceed for the device, or null. A route's own values (text, numbers) and the request's context
    /// pass; a request object is held by its rule, and one of any type the rules do not name, wherever it is declared, is refused.
    /// </summary>
    private string? Refusal(object? argument, AuthenticatedDevice device)
    {
        if (argument is null or string or HttpContext or HttpRequest or CancellationToken || argument.GetType().IsPrimitive || argument.GetType().IsEnum)
        {
            return null;
        }

        Type type = argument.GetType();
        return Rules.TryGetValue(type, out Func<RequestScope, object, AuthenticatedDevice, string?>? rule)
            ? rule(this, argument, device)
            : $"A device-signed {type.Name} names no principal the runtime can hold it to, so it is refused.";
    }

    /// <summary>The principal a request names as acting must be the device's.</summary>
    private static string? Acting(string? acting, AuthenticatedDevice device) =>
        string.IsNullOrEmpty(acting)
            ? $"This request names no principal acting; a request signed by device {device.Identity} acts for {device.Principal}."
            : Optional(acting, device);

    /// <summary>A principal the request may leave out, but when it names one it is the device's.</summary>
    private static string? Optional(string? acting, AuthenticatedDevice device) =>
        acting is null || string.Equals(acting, device.Principal, StringComparison.Ordinal)
            ? null
            : $"Device {device.Identity} acts for its own principal {device.Principal}; this request names {acting} as acting. A principal's requests are signed by its own device{(device.LocalNetwork ? string.Empty : ", or sent over the local socket by the runtime machine's user")}.";

    /// <summary>What a device-signed request asks only of an administrator: the operator, or a principal holding the 'administer' scope.</summary>
    private string? Administrator(string what, AuthenticatedDevice device) =>
        service.Administers(device.Principal)
            ? null
            : $"{what}, and is an administrator's: device {device.Identity} acts for {device.Principal}, which is neither an operator nor holds the 'administer' scope.";

    /// <summary>A device renames or rotates only devices of its own principal.</summary>
    private string? OwnDevice(string? named, AuthenticatedDevice device)
    {
        if (string.IsNullOrEmpty(named) || service.Standing(named) is not DeviceStanding standing)
        {
            return null;
        }

        return string.Equals(standing.Principal, device.Principal, StringComparison.Ordinal)
            ? null
            : $"Device {standing.Identity} is a device of {standing.Principal}; a request signed by device {device.Identity} reaches only the devices of {device.Principal}.";
    }

    /// <summary>A device record is written on the machine that holds its key; over the local network it is refused, as /v1/devices and its renames are.</summary>
    private static string? DeviceRecord(string? type, AuthenticatedDevice device) =>
        device.LocalNetwork && string.Equals(type, "device", StringComparison.Ordinal)
            ? "A device record is written on the machine that holds its key, and is refused over the local network."
            : null;

    /// <summary>Applying an upgrade rewrites the estate's pin and applies an irreversible migration on the runtime's machine; over the local network only its plan is given.</summary>
    private static string? Upgrade(AuthenticatedDevice device) =>
        device.LocalNetwork
            ? "Applying an upgrade acts on the runtime's own machine and is refused over the local network; its plan (check) is not."
            : null;

    /// <summary>
    /// Adopting history checkpoints anchors the unsigned records that count today and changes what counts for the whole estate; it is the
    /// root operator's signature on the runtime's own machine, so over the local network only its check is given.
    /// </summary>
    private static string? Adoption(HistoryCheckpointRequest request, AuthenticatedDevice device) =>
        device.LocalNetwork && request.Adopt
            ? "Adopting history checkpoints is the root operator's signature on the runtime's own machine and is refused over the local network; its check is not."
            : null;

    /// <summary>A recovery key is a file on the runtime's machine, used there only.</summary>
    private static string? Recovery(string? recovery, AuthenticatedDevice device) =>
        device.LocalNetwork && recovery is not null
            ? "A recovery key is a file on the runtime's own machine and is used there only; it is refused over the local network."
            : null;

    private static IResult Denied(HttpContext context, AuthenticatedDevice device, string message)
    {
        if (device.LocalNetwork)
        {
            context.Response.Headers.Connection = "close";
        }

        return Results.Content(JsonSerializer.Serialize(new Problem("denied", message, []), ProtocolJson.Options), "application/json", Encoding.UTF8, StatusCodes.Status401Unauthorized);
    }
}
