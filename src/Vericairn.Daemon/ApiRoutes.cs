// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Vericairn.Protocol;
using Vericairn.Runtime.Service;

namespace Vericairn.Daemon;

/// <summary>The routes of API version 1 for <see cref="IEstateApi"/>. The OpenAPI document in the protocol describes them.</summary>
public static class ApiRoutes
{
    /// <summary>Maps every route onto a service.</summary>
    public static void Map(IEndpointRouteBuilder app, IEstateApi service, Action shutdown) => Map(app, service, shutdown, null);

    internal static void Map(IEndpointRouteBuilder app, IEstateApi service, Action shutdown, Func<RevocationObserver>? observeRevocation)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(shutdown);
        string v = ApiVersion.Prefix;
        CompanionRoutes.Map(app, service);
        PromptRoutes.Map(app, service);
        SignedRecordRoutes.Map(app, service);
        TemplateRoutes.Map(app, service);
        app.MapGet("/v1/resources", (Func<HttpContext, Task<IResult>>)(async context =>
            Results.Json(await service.ResourcesAsync(context.RequestAborted).ConfigureAwait(false), ProtocolJson.Options)));
        app.MapPost("/v1/resources/read", async (ResourceRequest request, HttpContext context) =>
            Results.Json(await service.ResourceReadAsync(request, context.RequestAborted).ConfigureAwait(false), ProtocolJson.Options));
        // From 0.9.3 (FIX-124): the presence notices of operator actions on this machine, a long poll that writes nothing.
        app.MapPost($"{v}/presence/prompts", async (PresencePromptsRequest request, HttpContext context) =>
        {
            PresencePromptsResponse response = await service.PresencePromptsAsync(request, context.RequestAborted).ConfigureAwait(false);
            return Results.Json(response, ProtocolJson.Options, statusCode: response.Problem?.Code == "invalid" ? StatusCodes.Status400BadRequest : StatusCodes.Status200OK);
        });
        // From 0.9.4 (ID-11): presence leases, renewed by agent sessions' transports; runtime state, never a record.
        app.MapPost($"{v}/presence", (PresenceRegisterRequest request) => Results.Json(service.PresenceRegister(request), ProtocolJson.Options));
        app.MapPost($"{v}/presence/{{lease}}/heartbeat", (string lease) => Results.Json(service.PresenceHeartbeat(lease), ProtocolJson.Options));
        app.MapDelete($"{v}/presence/{{lease}}", (string lease) => Results.Json(service.PresenceRelease(lease), ProtocolJson.Options));
        app.MapGet($"{v}/presence", (string? principal) => Results.Json(service.Presence(principal), ProtocolJson.Options));
        app.MapGet($"{v}/estate-policies", () => Results.Json(service.Policies(), ProtocolJson.Options));
        app.MapGet($"{v}/estate-policies/kinds", () => Results.Json(service.PolicyKinds(), ProtocolJson.Options));
        app.MapPost($"{v}/estate-policies/hash", (PolicyHashRequest request) =>
        {
            PolicyHashResponse response = service.PolicyHash(request);
            return Results.Json(response, ProtocolJson.Options, statusCode: response.Problem is null ? 200 : 422);
        });
        app.MapGet($"{v}/estate-policies/evaluate", (string? asOf, string? release) => Results.Json(service.PolicyEvaluate(asOf, release), ProtocolJson.Options));
        app.MapGet($"{v}/estate-policies/{{key}}/view", (string key) => service.Policy(key) is { } policy ? Results.Json(policy, ProtocolJson.Options) : Results.NotFound());
        app.MapGet($"{v}/writing-exceptions", () => Results.Json(service.WritingExceptions(), ProtocolJson.Options));
        app.MapGet($"{v}/writing-exceptions/{{id}}", (string id) => service.WritingException(id) is { } entry ? Results.Json(entry, ProtocolJson.Options) : Results.NotFound());
        app.MapGet($"{v}/estate-policies/access", (string principal) => Results.Json(service.PolicyAccess(principal), ProtocolJson.Options));
        app.MapPost($"{v}/estate-policies", (PolicyChangeRequest request) => Outcome(service.PolicyDeclare(request)));
        app.MapPost($"{v}/estate-policies/{{key}}/revisions", (string key, PolicyChangeRequest request) => Outcome(service.PolicyRevise(key, request)));
        app.MapPost($"{v}/estate-policies/{{key}}/retire", (string key, PolicyChangeRequest request) => Outcome(service.PolicyRetire(key, request)));
        app.MapPost($"{v}/estate-policies/{{key}}/exceptions", (string key, PolicyChangeRequest request) => Outcome(service.PolicyExcept(key, request)));
        app.MapPost($"{v}/estate-policies/{{key}}/exceptions/{{id}}/revoke", (string key, string id, PolicyChangeRequest request) => Outcome(service.PolicyRevokeException(key, id, request)));
        app.MapPost($"{v}/writing-exceptions", (PolicyChangeRequest request) => Outcome(service.WritingExceptionAdd(request)));
        app.MapPost($"{v}/writing-exceptions/{{id}}/remove", (string id, WritingExceptionRemoveRequest request) => Outcome(service.WritingExceptionRemove(id, request)));
        app.MapPost($"{v}/work/{{key}}/placement", (string key, WorkPlaceRequest request) => Outcome(service.WorkPlace(key, request)));
        app.MapGet($"{v}/health", () => Results.Json(service.Health(), ProtocolJson.Options));
        app.MapGet($"{v}/communication", (string? recipient, string? assignment, string? progress, string? status, string? decision, string? result, string? handoff) =>
            Results.Json(service.Communication(recipient, assignment, new CommunicationValues(progress, status, decision, result, handoff)), ProtocolJson.Options));
        app.MapPost($"{v}/communication", (CommunicationSetRequest request) => Outcome(service.CommunicationSet(request)));
        app.MapPost($"{v}/communication/delegations", (CommunicationDelegateRequest request) => Outcome(service.CommunicationDelegate(request)));
        app.MapGet($"{v}/status", (bool? runHistory, HttpContext context) => ViewResponse(service, context, () => service.Status(runHistory == true)));
        app.MapPost($"{v}/status/observations", (EstateObserveRequest request) => Outcome(service.ObserveEstate(request)));
        app.MapGet($"{v}/progress", (Func<HttpContext, Task<IResult>>)(context => ViewResponse(service, context, service.Progress)));
        app.MapGet($"{v}/attention", async Task<IResult> (string? principal, HttpContext context) =>
        {
            try { return await ViewResponse(service, context, () => service.AttentionGet(principal)).ConfigureAwait(false); }
            catch (UnauthorizedAccessException exception)
            { return Results.Json(new Problem("denied", exception.Message, []), ProtocolJson.Options, statusCode: StatusCodes.Status401Unauthorized); }
        });
        app.MapPost($"{v}/attention/acknowledge", (AttentionAcknowledgeRequest request) => Results.Json(service.AttentionAcknowledge(request), ProtocolJson.Options));
        app.MapGet($"{v}/handoff", (long? maxBytes) => Results.Json(service.Handoff(maxBytes), ProtocolJson.Options));
        app.MapGet($"{v}/handoff/desktop", (string principal) => Results.Json(service.DesktopHandoffs(principal), ProtocolJson.Options));
        app.MapPost($"{v}/handoff/desktop", (DesktopHandoffRequest request) => Results.Json(service.PrepareDesktopHandoff(request), ProtocolJson.Options));
        app.MapPost($"{v}/handoff/desktop/open", (DesktopHandoffOpenRequest request) => Results.Json(service.OpenDesktopHandoff(request), ProtocolJson.Options));
        app.MapPost($"{v}/handoff/desktop/remove", (DesktopHandoffRemoveRequest request) => Results.Json(service.RemoveDesktopHandoff(request), ProtocolJson.Options));
        app.MapPost($"{v}/resume", (HandoffPackage package) => Results.Json(service.ResumeHandoff(package), ProtocolJson.Options));
        app.MapGet($"{v}/context/work/{{key}}/brief", (string key, long? maxBytes, string? recipient, string? assignment, string? progress, string? status, string? decision, string? result, string? handoff) => service.BriefContext(key, maxBytes, recipient, assignment, new CommunicationValues(progress, status, decision, result, handoff)) is { } brief ? Results.Json(brief, ProtocolJson.Options) : Results.NotFound());
        app.MapGet($"{v}/context/work/{{key}}", (string key, long? maxBytes) => Results.Json(service.Context(key, maxBytes), ProtocolJson.Options));
        app.MapGet($"{v}/context/original/{{pin}}", (string pin) => Results.Json(service.ContextRead(pin), ProtocolJson.Options));
        // Search and search-selected context carry their queries in a POST body: up to five queries of 1,024 bytes do not fit a request line.
        app.MapPost($"{v}/context/prepare", (ContextRequest request) => Results.Json(service.Context(request), ProtocolJson.Options));
        app.MapPost($"{v}/context/brief", (BriefContextRequest request) => service.BriefContext(request) is { } brief ? Results.Json(brief, ProtocolJson.Options) : Results.NotFound());
        app.MapPost($"{v}/search", (SearchRequest request) => Results.Json(service.Search(request), ProtocolJson.Options));
        app.MapPost($"{v}/search/index", (SearchIndexRequest request) => Results.Json(service.SearchIndex(request), ProtocolJson.Options));
        app.MapPost($"{v}/search/replay", (SearchReplayRequest request) => Results.Json(service.SearchReplay(request), ProtocolJson.Options));
        app.MapGet($"{v}/context/{{manifest}}/sources/{{source}}", (string manifest, string source) => Results.Json(service.ContextRead(manifest, source), ProtocolJson.Options));
        app.MapGet($"{v}/validate", () => Results.Json(service.Validate(), ProtocolJson.Options));
        app.MapGet($"{v}/check", () => Results.Json(service.Check(), ProtocolJson.Options));
        app.MapGet($"{v}/records/{{id}}", (string id) => service.Record(id) is RecordResponse record ? Results.Json(record, ProtocolJson.Options) : Results.NotFound());
        app.MapGet($"{v}/records", (string type) => Results.Json(service.Records(type), ProtocolJson.Options));
        app.MapPost($"{v}/records", (NewRecordRequest request) => Outcome(service.NewRecord(request)));
        app.MapPost($"{v}/decisions/new", (DecisionNewRequest request) =>
        {
            DecisionNewResponse response = service.DecisionFromAsk(request);
            return Results.Json(response, ProtocolJson.Options, statusCode: response.Ok || response.Written is not null || response.Pins.Count > 0 ? 200 : 422);
        });
        app.MapGet($"{v}/decisions", () => Results.Json(service.Decisions(), ProtocolJson.Options));
        // A read of the repository the estate lives in: its head and the design documents changed since a base. Writes nothing.
        app.MapGet($"{v}/decisions/basis", (string? @base) => Results.Json(service.DecisionBasis(@base), ProtocolJson.Options));
        app.MapGet($"{v}/decisions/{{id}}", (string id) => service.Decision(id) is DecisionResponse decision ? Results.Json(decision, ProtocolJson.Options) : Results.NotFound());
        app.MapGet($"{v}/work/{{key}}/brief", (string key, string? recipient, string? assignment, string? progress, string? status, string? decision, string? result, string? handoff) => service.BriefFor(key, recipient, assignment, new CommunicationValues(progress, status, decision, result, handoff)) is BriefResponse brief ? Results.Json(brief, ProtocolJson.Options) : Results.NotFound());
        app.MapGet($"{v}/work/{{key}}", (string key) => service.Observe(key) is ObserveResponse observe ? Results.Json(observe, ProtocolJson.Options) : Results.NotFound());
        app.MapPost($"{v}/work/new", (WorkNewRequest request) => Outcome(service.WorkNew(request)));
        app.MapPost($"{v}/work/assign", (AssignRequest request) => Outcome(service.Assign(request)));
        app.MapPost($"{v}/work/attempt", (AttemptRequest request) => Outcome(service.Attempt(request)));
        app.MapGet($"{v}/progress/{{id}}", (string id) => service.WorkProgressGet(id) is { } progress ? Results.Json(progress, ProtocolJson.Options) : Results.NotFound());
        app.MapPost($"{v}/work/progress", (WorkProgressRequest request) => Results.Json(service.WorkProgress(request), ProtocolJson.Options));
        app.MapPost($"{v}/work/result", (ResultRequest request) => Outcome(service.Result(request)));
        app.MapGet($"{v}/release-bases/{{hash}}", (string hash) => service.ReleaseBasis(hash) is { } basis ? Results.Json(basis, ProtocolJson.Options) : Results.NotFound());
        app.MapPost($"{v}/work/review", (ResultReviewRequest request) => Outcome(service.ReviewResult(request)));
        app.MapPost($"{v}/work/amend", (AmendRequest request) => Outcome(service.Amend(request)));
        app.MapPost($"{v}/standing/outputs", (StandingOutputRequest request) => Outcome(service.StandingOutput(request)));
        app.MapPost($"{v}/work/takeover", (TakeoverRequest request) => Results.Json(service.WorkTakeover(request), ProtocolJson.Options));
        app.MapGet($"{v}/devices", () => Results.Json(service.Devices(), ProtocolJson.Options));
        app.MapGet($"{v}/devices/{{id}}/revocation-reach", (string id) =>
            service.DeviceRevocationReach(id) is { } report ? Results.Json(report, ProtocolJson.Options) : Results.NotFound());
        app.MapPost($"{v}/devices", (DeviceCreateRequest request) => Outcome(service.DeviceCreate(request)));
        app.MapPost($"{v}/devices/admit", (AdmitRequest request) => Outcome(service.DeviceAdmit(request)));
        app.MapPost($"{v}/devices/rename", (DeviceRenameRequest request) => Outcome(service.DeviceRename(request)));
        app.MapPost($"{v}/devices/rotate", (DeviceRotateRequest request) => Outcome(service.DeviceRotate(request)));
        app.MapPost($"{v}/devices/recovery", (DeviceRecoveryRequest request) => Outcome(service.DeviceRecovery(request)));
        app.MapPost($"{v}/devices/revoke", (RevokeRequest request) =>
        {
            WriteOutcome outcome = service.DeviceRevoke(request);
            if (outcome.Written is not null && observeRevocation is not null)
                outcome = outcome with { RevocationReach = [.. outcome.RevocationReach ?? [], observeRevocation()] };
            return Outcome(outcome);
        });
        app.MapGet($"{v}/releases", () => Results.Json(service.Releases(), ProtocolJson.Options));
        app.MapGet($"{v}/documents", () => Results.Json(service.Documents(), ProtocolJson.Options));
        app.MapGet($"{v}/documents/pass/{{version}}", (string version, string? product) => Results.Json(service.DocumentPass(version, product), ProtocolJson.Options));
        app.MapPost($"{v}/documents/pass/{{version}}/assignments", (string version, DocumentPassAssignRequest request) => Results.Json(service.DocumentPassAssign(version, request), ProtocolJson.Options));
        app.MapPost($"{v}/documents/pin", (DocumentPinRequest request) =>
        {
            DocumentPinResponse response = service.DocumentPin(request);
            return Results.Json(response, ProtocolJson.Options, statusCode: response.Written is not null ? 200 : 422);
        });
        app.MapPost($"{v}/documents/{{id}}/reviews", (string id, DocumentReviewRequest request) => Outcome(service.DocumentReview(id, request)));
        app.MapGet($"{v}/asks", (string? to) => Results.Json(service.Asks(string.IsNullOrWhiteSpace(to) ? null : to), ProtocolJson.Options));
        app.MapGet($"{v}/operator/actions", (string? recipient, string? assignment, string? progress, string? status, string? decision, string? result, string? handoff) =>
            Results.Json(service.OperatorActions(recipient, assignment, new CommunicationValues(progress, status, decision, result, handoff)), ProtocolJson.Options));
        app.MapGet($"{v}/operator/requests", (string? to) => Results.Json(service.OperatorRequests(to), ProtocolJson.Options));
        app.MapPost($"{v}/operator/requests", (OperatorRequestWriteRequest request) => Outcome(service.OperatorRequestWrite(request)));
        app.MapPost($"{v}/operator/asks/{{id}}/carry", (string id, OperatorRequestCarryRequest request) => Outcome(service.OperatorRequestCarry(id, request)));
        app.MapPost($"{v}/operator/requests/{{id}}/done", (string id, OperatorRequestCloseRequest request) => Outcome(service.OperatorRequestDone(id, request)));
        app.MapPost($"{v}/operator/requests/{{id}}/dismiss", (string id, OperatorRequestCloseRequest request) => Outcome(service.OperatorRequestDismiss(id, request)));
        app.MapPost($"{v}/operator/record", async (OperatorRecordRequest request, HttpContext context) => Results.Json(await service.OperatorRecordAsync(request, context.RequestAborted).ConfigureAwait(false), ProtocolJson.Options));
        app.MapGet($"{v}/operator/unfinished", () => Results.Json(service.OperatorUnfinished(), ProtocolJson.Options));
        app.MapPost($"{v}/operator/unfinished", async (OperatorFinishRequest request, HttpContext context) => Results.Json(await service.OperatorFinishAsync(request, context.RequestAborted).ConfigureAwait(false), ProtocolJson.Options));
        app.MapPost($"{v}/operator/unfinished/abandon", async (OperatorAbandonRequest request, HttpContext context) => Results.Json(await service.OperatorAbandonAsync(request, context.RequestAborted).ConfigureAwait(false), ProtocolJson.Options));
        // From 0.9.4 (OPS-16): the asks an act may answer with their recommendations, and the act itself.
        app.MapGet($"{v}/operator/answers", (string? to) => Results.Json(service.OperatorAnswerCandidates(to), ProtocolJson.Options));
        app.MapPost($"{v}/operator/answers", async (OperatorAnswerRequest request, HttpContext context) => Results.Json(await service.OperatorAnswerAsync(request, context.RequestAborted).ConfigureAwait(false), ProtocolJson.Options));
        // From 0.9.4 (OPS-24): every ready operator item with what its signature records, and the reviewed act that signs the chosen ones.
        app.MapGet($"{v}/operator/act", async (string? by, string? reviewRequest, bool? heldCommands, bool? completeReview, HttpContext context) =>
            Results.Json(reviewRequest is null ? service.OperatorActItems(by, heldCommands == true)
                : await service.OperatorHeldReviewAsync(by, reviewRequest, completeReview == true, context.RequestAborted).ConfigureAwait(false), ProtocolJson.Options));
        app.MapPost($"{v}/operator/act", async (OperatorActRequest request, HttpContext context) => Results.Json(await service.OperatorActAsync(request, context.RequestAborted).ConfigureAwait(false), ProtocolJson.Options));
        app.MapGet($"{v}/operator/close", () => Results.Json(service.OperatorCloseCandidates(), ProtocolJson.Options));
        app.MapPost($"{v}/operator/close", async (OperatorCloseRequest request, HttpContext context) => Results.Json(await service.OperatorCloseAsync(request, context.RequestAborted).ConfigureAwait(false), ProtocolJson.Options));
        app.MapGet($"{v}/goals", () => Results.Json(service.Goals(), ProtocolJson.Options));
        app.MapPost($"{v}/goals", (GoalProposeRequest request) => Outcome(service.GoalPropose(request)));
        app.MapPost($"{v}/goals/check", (GoalProposeCheckRequest request) => Results.Json(service.GoalProposeCheck(request), ProtocolJson.Options));
        app.MapGet($"{v}/goals/{{id}}", (string id) => service.Goal(id) is GoalResponse goal ? Results.Json(goal, ProtocolJson.Options) : Results.NotFound());
        app.MapGet($"{v}/goals/{{id}}/next", (string id, string? exposureStep, int? exposureOffset) =>
        {
            if (exposureOffset is < 0 || exposureStep is null && exposureOffset is not (null or 0)) return Results.BadRequest();
            return service.GoalNext(id, exposureStep, exposureOffset ?? 0) is NextResponse next
                ? Results.Json(next, ProtocolJson.Options) : Results.NotFound();
        });
        app.MapGet($"{v}/goals/{{id}}/due", (string id, string? asOf) => service.GoalDue(id, string.IsNullOrWhiteSpace(asOf) ? null : asOf) is GoalDueResponse due ? Results.Json(due, ProtocolJson.Options) : Results.NotFound());
        app.MapGet($"{v}/overlaps", (string? repository) => Results.Json(service.WorkOverlap(string.IsNullOrWhiteSpace(repository) ? null : repository), ProtocolJson.Options));
        app.MapPost($"{v}/overlaps/preview", (OverlapPreviewRequest request) => Results.Json(service.WorkOverlapPreview(request), ProtocolJson.Options));
        app.MapPost($"{v}/goals/{{id}}/step", (string id, GoalStepRequest request) => Results.Json(service.GoalStep(id, request), ProtocolJson.Options));
        app.MapPost($"{v}/goals/{{id}}/step/check", (string id, GoalStepRequest request) => Results.Json(service.GoalStep(id, request with { Check = true }), ProtocolJson.Options));
        app.MapPost($"{v}/goals/{{id}}/activate", (string id, GoalActionRequest request) => Outcome(service.GoalActivate(id, request)));
        app.MapPost($"{v}/goals/{{id}}/pause", (string id, GoalActionRequest request) => Outcome(service.GoalPause(id, request)));
        app.MapPost($"{v}/goals/{{id}}/resume", (string id, GoalActionRequest request) => Outcome(service.GoalResume(id, request)));
        app.MapPost($"{v}/goals/{{id}}/stop", (string id, GoalActionRequest request) => Outcome(service.GoalStop(id, request)));
        app.MapPost($"{v}/goals/{{id}}/evaluate", (string id, GoalEvaluateRequest request) => Outcome(service.GoalEvaluate(id, request)));
        app.MapPost($"{v}/goals/{{id}}/accept", (string id, GoalAcceptRequest request) => Outcome(service.GoalAccept(id, request)));
        app.MapPost($"{v}/goals/{{id}}/close", (string id, GoalCloseRequest request) => Outcome(service.GoalClose(id, request)));
        app.MapPost($"{v}/goals/{{id}}/decide", (string id, GoalDecideRequest request) => Outcome(service.GoalDecide(id, request)));
        app.MapGet($"{v}/providers", () => Results.Json(service.Providers(), ProtocolJson.Options));
        app.MapGet($"{v}/launchers", () => Results.Json(service.Launchers(), ProtocolJson.Options));
        app.MapPost($"{v}/harness-qualifications", (HarnessQualifyRequest request) => Outcome(service.QualifyHarness(request)));
        app.MapGet($"{v}/runs", () => Results.Json(service.Runs(), ProtocolJson.Options));
        app.MapPost($"{v}/runs/prepare", (RunStartRequest request) => Results.Json(service.RunPrepare(request), ProtocolJson.Options));
        app.MapPost($"{v}/runs", (RunStartRequest request) => Results.Json(service.RunStart(request), ProtocolJson.Options));
        // From 0.9.4 (OPS-21): the timed stop drill, run by the runtime's own worker on its machine.
        app.MapPost($"{v}/runs/drill", (StopDrillRequest request) => Results.Json(service.StopDrill(request), ProtocolJson.Options));
        app.MapPost($"{v}/runs/{{id}}/stop", (string id, RunStopRequest request) => Results.Json(service.RunStop(id, request), ProtocolJson.Options));
        app.MapPost($"{v}/runs/reconcile", (RunReconcileRequest request) => Results.Json(service.RunReconcile(request), ProtocolJson.Options));
        app.MapPost($"{v}/runs/{{id}}/settle", (string id, RunSettleRequest request) => Results.Json(service.RunSettle(id, request), ProtocolJson.Options));
        app.MapPost($"{v}/work/{{key}}/move-plan", (string key, WorkMovePlanRequest request) => Results.Json(service.WorkMovePlan(key, request), ProtocolJson.Options));
        app.MapPost($"{v}/releases/withdraw", (ReleaseWithdrawRequest request) => Results.Json(service.ReleaseWithdraw(request), ProtocolJson.Options));
        app.MapGet($"{v}/releases/{{version}}/review-brief", (string version, string? product, string? decision) => Results.Json(service.ReleaseReviewBrief(version, product, decision), ProtocolJson.Options));
        app.MapPost($"{v}/releases/{{version}}/review-brief", (string version, ReleaseReviewAssignRequest request) => Results.Json(service.ReleaseReviewAssign(version, request), ProtocolJson.Options));
        app.MapPost($"{v}/releases/check", (ReleaseSubmitRequest request) => Results.Json(service.ReleaseCheck(request), ProtocolJson.Options));
        app.MapPost($"{v}/releases/submit", (ReleaseSubmitRequest request) => Results.Json(service.ReleaseSubmit(request), ProtocolJson.Options));
        app.MapPost($"{v}/releases/observe", (ReleaseObserveRequest request) => ObserveRelease(service, request, recovery: false));
        app.MapPost($"{v}/releases/recover", (ReleaseObserveRequest request) => ObserveRelease(service, request, recovery: true));
        // From 0.9.6 (FIX-204) a checked change the daemon serves stops at its next safe point once its deadline passes, counted from the
        // request's arrival, and answers with what it recorded; a dispatched effect runs to its own bound.
        app.MapPost($"{v}/changes/push", (ChangesPushRequest request) => Results.Json(Deadlined(nameof(IEstateApi.ChangesPush), () => service.ChangesPush(request)), ProtocolJson.Options));
        app.MapPost($"{v}/changes/open", (ChangesOpenRequest request) => Results.Json(Deadlined(nameof(IEstateApi.ChangesOpen), () => service.ChangesOpen(request)), ProtocolJson.Options));
        app.MapPost($"{v}/changes/merge", (ChangesMergeRequest request) => Results.Json(Deadlined(nameof(IEstateApi.ChangesMerge), () => service.ChangesMerge(request)), ProtocolJson.Options));
        app.MapPost($"{v}/changes/scan", (ChangesScanRequest request) => Results.Json(Deadlined(nameof(IEstateApi.ChangesScan), () => service.ChangesScan(request)), ProtocolJson.Options));
        app.MapPost($"{v}/changes/observe", (ChangesObserveRequest request) => Results.Json(Deadlined(nameof(IEstateApi.ChangesObserve), () => service.ChangesObserve(request)), ProtocolJson.Options));
        app.MapPost($"{v}/changes/audit", (ChangesAuditRequest request) => Results.Json(Deadlined(nameof(IEstateApi.ChangesAudit), () => service.ChangesAudit(request)), ProtocolJson.Options));
        app.MapPost($"{v}/packages/observe", async (PackagesObserveRequest request, CancellationToken cancellationToken) => Results.Json(await service.PackagesObserveAsync(request, cancellationToken).ConfigureAwait(false), ProtocolJson.Options));
        app.MapPost($"{v}/packages/unlist", (PackagesUnlistRequest request) => Results.Json(service.PackagesUnlist(request), ProtocolJson.Options));
        app.MapPost($"{v}/packages/deprecate", (PackagesDeprecateRequest request) => Results.Json(service.PackagesDeprecate(request), ProtocolJson.Options));
        app.MapPost($"{v}/security-reports/poll", async (SecurityReportsPollRequest request, CancellationToken cancellationToken) => Results.Json(await service.SecurityReportsPollAsync(request, cancellationToken).ConfigureAwait(false), ProtocolJson.Options));
        app.MapPost($"{v}/security-reports/triage", (SecurityReportTriageRequest request) => Results.Json(service.SecurityReportsTriage(request), ProtocolJson.Options));
        // From 0.9.4 (OPS-20): the automated observers declared on the runtime's machine and their reports.
        app.MapGet($"{v}/observers", () => Results.Json(service.Observers(), ProtocolJson.Options));
        app.MapPost($"{v}/observers/declare", (ObserverDeclareRequest request) => Results.Json(service.ObserverDeclare(request), ProtocolJson.Options));
        app.MapPost($"{v}/observers/report", (ObserverReportRequest request) => Results.Json(service.ObserverReport(request), ProtocolJson.Options));
        app.MapPost($"{v}/observers/withdraw", (ObserverWithdrawRequest request) => Results.Json(service.ObserverWithdraw(request), ProtocolJson.Options));

        app.MapPost($"{v}/estate/upgrade", (UpgradeRequest request) =>
        {
            (UpgradeResponse? plan, Problem? problem) = service.Upgrade(request);
            return plan is not null ? Results.Json(plan, ProtocolJson.Options) : Results.Json(problem, ProtocolJson.Options, statusCode: StatusCodes.Status409Conflict);
        });
        app.MapPost($"{v}/history/checkpoints", (HistoryCheckpointRequest request) =>
        {
            (HistoryCheckpointResponse? checkpoint, Problem? problem) = service.HistoryCheckpoint(request);
            return checkpoint is not null ? Results.Json(checkpoint, ProtocolJson.Options) : Results.Json(problem, ProtocolJson.Options, statusCode: StatusCodes.Status409Conflict);
        });
        // From 0.9.3 (CODE-72): the first-authority candidates and evidence, or the manifest change naming one; machine-local, never device-signed.
        app.MapPost($"{v}/estate/first-authority", (FirstAuthorityRequest request) =>
        {
            (FirstAuthorityResponse? firstAuthority, Problem? problem) = service.FirstAuthority(request);
            return firstAuthority is not null ? Results.Json(firstAuthority, ProtocolJson.Options) : Results.Json(problem, ProtocolJson.Options, statusCode: StatusCodes.Status409Conflict);
        });
        app.MapPost($"{v}/estate/export", (ExportRequest request) =>
        {
            (ExportResponse? export, Problem? problem) = service.Export(request);
            return export is not null ? Results.Json(export, ProtocolJson.Options) : Results.Json(problem, ProtocolJson.Options, statusCode: StatusCodes.Status409Conflict);
        });
        app.MapGet($"{v}/reconcile", () => Results.Json(service.Reconcile(), ProtocolJson.Options));
        app.MapGet($"{v}/recover/inspect", () => Results.Text(service.RecoverInspect(), "text/plain; charset=utf-8"));
        app.MapGet($"{v}/objects", () => Results.Json(service.Objects(), ProtocolJson.Options));
        app.MapPost($"{v}/objects", async (HttpRequest request) =>
        {
            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer).ConfigureAwait(false);
            (ObjectStored? stored, Problem? problem) = service.ObjectPut(buffer.ToArray());
            return stored is not null ? Results.Json(stored, ProtocolJson.Options) : Results.Json(problem, ProtocolJson.Options, statusCode: StatusCodes.Status413PayloadTooLarge);
        });
        app.MapGet($"{v}/objects/verify", () => Results.Json(service.ObjectsVerify(), ProtocolJson.Options));
        app.MapGet($"{v}/objects/{{hash}}", (string hash) => service.ObjectGet(hash) is byte[] bytes ? Results.Bytes(bytes, "application/octet-stream") : Results.NotFound());
        app.MapGet(OpenApiDocument.Path, () => Results.Text(OpenApiDocument.Json, "application/json; charset=utf-8"));
        app.MapPost($"{v}/shutdown", () =>
        {
            shutdown();
            return Results.Accepted();
        });
    }

    private static async Task<IResult> ViewResponse<T>(IEstateApi service, HttpContext context, Func<T> read)
    {
        if (service is not EstateService runtime) return Results.Json(read(), ProtocolJson.Options);

        return await runtime.PublishViewAfterAsync(async () =>
        {
            context.RequestAborted.ThrowIfCancellationRequested();
            T result = read();
            context.RequestAborted.ThrowIfCancellationRequested();
            await Results.Json(result, ProtocolJson.Options).ExecuteAsync(context).ConfigureAwait(false);
            return Results.Empty;
        }, context.RequestAborted).ConfigureAwait(false);
    }

    // From 0.9.6 (FIX-204): runs a checked change asked to stop at its next safe point once its deadline passes.
    private static ChangeResponse Deadlined(string operation, Func<ChangeResponse> change)
    {
        using IDisposable serving = ClientOperationActivity.Serving(ClientOperation.Deadline(operation, mayHaveEffect: true));
        return change();
    }

    private static IResult ObserveRelease(IEstateApi service, ReleaseObserveRequest request, bool recovery)
    {
        if (request.IsRecovery == recovery)
            return Results.Json(service.ReleaseObserve(request), ProtocolJson.Options);

        string message = recovery
            ? "Choose previewRecovery, resume, or reconcile for POST /v1/releases/recover. Use POST /v1/releases/observe for ordinary observation."
            : "Use POST /v1/releases/recover for release recovery.";
        return Results.Json(new ReleaseResponse("release " + request.Version, "unknown", message, false,
            Problem: new("refused", message, [])), ProtocolJson.Options);
    }

    private static IResult Outcome(WriteOutcome outcome) =>
        outcome.Written is not null
            ? Results.Json(outcome, ProtocolJson.Options)
            : Results.Json(outcome, ProtocolJson.Options, statusCode: outcome.Problem?.Code == "not-found" ? StatusCodes.Status404NotFound : outcome.Problem?.Code == "conflict" ? StatusCodes.Status409Conflict : StatusCodes.Status422UnprocessableEntity);
}
