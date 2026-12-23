// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Protocol;

/// <summary>
/// The operations of one open estate. The runtime implements it; the daemon serves it; the SDK calls it; the CLI uses either.
/// Every operation returns what the runtime observed, never what a client assumed, and authority is evaluated behind it, never in front.
/// </summary>
public partial interface IEstateApi
{
    /// <summary>List admitted policy write actions; exact bounds are checked again on submission.</summary>
    IReadOnlyList<string> PolicyAccess(string principal) => [];

    /// <summary>Submit a prepared, expected-hash change as the acting principal.</summary>
    WriteOutcome PolicyDeclare(PolicyChangeRequest request) => WriteOutcome.Fail(new Problem("unsupported", "This API implementation does not support policy writes.", []));

    /// <summary>Submit a prepared, expected-hash change as the acting principal.</summary>
    WriteOutcome PolicyRevise(string key, PolicyChangeRequest request) => WriteOutcome.Fail(new Problem("unsupported", "This API implementation does not support policy writes.", []));

    /// <summary>Submit a prepared, expected-hash change as the acting principal.</summary>
    WriteOutcome PolicyRetire(string key, PolicyChangeRequest request) => WriteOutcome.Fail(new Problem("unsupported", "This API implementation does not support policy writes.", []));

    /// <summary>Submit a prepared, expected-hash change as the acting principal.</summary>
    WriteOutcome PolicyExcept(string key, PolicyChangeRequest request) => WriteOutcome.Fail(new Problem("unsupported", "This API implementation does not support policy writes.", []));

    /// <summary>Submit a prepared, expected-hash change as the acting principal.</summary>
    WriteOutcome PolicyRevokeException(string key, string id, PolicyChangeRequest request) => WriteOutcome.Fail(new Problem("unsupported", "This API implementation does not support policy writes.", []));

    /// <summary>Submit a prepared, expected-hash change as the acting principal.</summary>
    WriteOutcome WritingExceptionAdd(PolicyChangeRequest request) => WriteOutcome.Fail(new Problem("unsupported", "This API implementation does not support policy writes.", []));

    /// <summary>Submit a prepared, expected-hash change as the acting principal.</summary>
    WriteOutcome WritingExceptionRemove(string id, WritingExceptionRemoveRequest request) => WriteOutcome.Fail(new Problem("unsupported", "This API implementation does not support policy writes.", []));

    /// <summary>Submit a prepared, expected-hash change as the acting principal.</summary>
    WriteOutcome WorkPlace(string key, WorkPlaceRequest request) => WriteOutcome.Fail(new Problem("unsupported", "This API implementation does not support policy writes.", []));

    /// <summary>Read Policies; returns server-derived evidence and creates no record.</summary>
    PolicyResponse Policies() => throw new NotSupportedException("Policy reads are not supported by this API implementation.");

    /// <summary>Read Policy; returns server-derived evidence and creates no record.</summary>
    PolicyResponse? Policy(string key) => null;

    /// <summary>Read PolicyKinds; returns server-derived evidence and creates no record.</summary>
    IReadOnlyList<PolicyKindDto> PolicyKinds() => throw new NotSupportedException("Policy reads are not supported by this API implementation.");

    /// <summary>Hash a prepared policy or duty body with only basis omitted; reads no estate state, writes nothing and requires no write authority.</summary>
    PolicyHashResponse PolicyHash(PolicyHashRequest request) => throw new NotSupportedException("Policy hashing is not supported by this API implementation.");

    /// <summary>Read PolicyEvaluate; returns server-derived evidence and creates no record.</summary>
    PolicyResponse PolicyEvaluate(string? asOf = null, string? release = null) => throw new NotSupportedException("Policy reads are not supported by this API implementation.");

    /// <summary>Read WritingExceptions; returns server-derived evidence and creates no record.</summary>
    WritingExceptionsResponse WritingExceptions() => throw new NotSupportedException("Policy reads are not supported by this API implementation.");

    /// <summary>Read WritingException; returns server-derived evidence and creates no record.</summary>
    WritingExceptionsResponse? WritingException(string id) => null;

    /// <summary>The daemon's or embedded runtime's identity and what it serves.</summary>
    HealthResponse Health();

    /// <summary>The recipient's effective communication values, revisions, conflicts and freshness; a read never authors a record.</summary>
    CommunicationProfile Communication(string? recipient = null, string? assignment = null, CommunicationValues? view = null) =>
        new(recipient, assignment, new Dictionary<string, CommunicationValue>(), [], [], Unavailable: "This API implementation does not support communication settings.");

    /// <summary>Replace or reset one profile with an expected prior hash; only its owner or explicit delegate may change it.</summary>
    WriteOutcome CommunicationSet(CommunicationSetRequest request) =>
        WriteOutcome.Fail(new Problem("unsupported", "This API implementation does not support communication settings.", []));

    /// <summary>Grant or revoke permission to change one's own communication setting.</summary>
    WriteOutcome CommunicationDelegate(CommunicationDelegateRequest request) =>
        WriteOutcome.Fail(new Problem("unsupported", "This API implementation does not support communication delegation.", []));

    /// <summary>
    /// Current status as human text and canonical JSON. Attention is derived from records alone. Run exposure intervals and stops
    /// also use this runtime's local evidence. <see cref="StatusResponse.LiveWaitingWork"/> gives live waiting rows alongside
    /// the record-time snapshot in canonical JSON.
    /// </summary>
    StatusResponse Status();

    /// <summary>Status, optionally including exposure summaries for closed run intervals.</summary>
    StatusResponse Status(bool includeRunHistory) => Status();

    /// <summary>Record that a person explicitly observed this estate's status; ordinary reads never advance this timestamp.</summary>
    WriteOutcome ObserveEstate(EstateObserveRequest request);

    /// <summary>The recorded progress report with the same checks and attention references as status, plus labelled local agent claims and worker observations.</summary>
    ProgressResponse Progress();

    /// <summary>Prepare a complete, portable hand-over from all records. A byte limit refuses overflow; nothing is truncated or authored.</summary>
    HandoffResponse Handoff(long? maxBytes = null);

    /// <summary>Compare a retained hand-over with this copy now, including additions, supersessions, missing records, the pin and observed state. Read-only.</summary>
    ResumeResponse ResumeHandoff(HandoffPackage package);

    /// <summary>Compute the deterministic context package for a work order; writes nothing.</summary>
    ContextResponse Context(string workOrder, long? maxBytes = null);

    /// <summary>Read an original by its self-contained pinned identity, rechecking access and hashes.</summary>
    ContextReadResponse ContextRead(string pin);

    /// <summary>Legacy manifest handles are unavailable; prepare again for a self-contained pin. Checks access first.</summary>
    ContextReadResponse ContextRead(string manifest, string source);

    /// <summary>Validate every record and the manifest.</summary>
    FindingsResponse Validate();

    /// <summary>Validate and run the repository checks.</summary>
    FindingsResponse Check();

    /// <summary>A record by id, or null.</summary>
    RecordResponse? Record(string id);

    /// <summary>The current records of one type, oldest first; empty for a type with none.</summary>
    IReadOnlyList<RecordResponse> Records(string type);

    /// <summary>Author a record; signed with the author's admitted device on the runtime's machine.</summary>
    WriteOutcome NewRecord(NewRecordRequest request);

    /// <summary>The brief of a work order, or null when no work order has that key or id.</summary>
    BriefResponse? Brief(string workOrder);

    /// <summary>A measured agent brief: mandatory originals and named optional sources withheld unless an allocation is given and they fit.</summary>
    BriefResponse? BriefContext(string workOrder, long? maxBytes = null, string? recipient = null, string? assignment = null, CommunicationValues? view = null);

    /// <summary>A personalized brief with complete original obligations and an explicit communication section; its canonical JSON is unchanged.</summary>
    BriefResponse? BriefFor(string workOrder, string? recipient = null, string? assignment = null, CommunicationValues? view = null)
    {
        BriefResponse? brief = Brief(workOrder);
        if (brief is null || brief.Problem is not null)
        {
            return brief;
        }

        (string text, ContextTextMeasurement measurement) = ContextTextMeasurement.Presentation(CommunicationPresentation.Brief(brief.Markdown, Communication(recipient, assignment, view)));
        return brief with { Markdown = text, MarkdownMeasurement = measurement };
    }

    /// <summary>What an observer sees of a work order, or null.</summary>
    ObserveResponse? Observe(string workOrder);

    /// <summary>Create a work order from fields, with the same validation and signing as a new work-order record.</summary>
    WriteOutcome WorkNew(WorkNewRequest request);

    /// <summary>Delegate a work order.</summary>
    WriteOutcome Assign(AssignRequest request);

    /// <summary>Start an attempt.</summary>
    WriteOutcome Attempt(AttemptRequest request);

    /// <summary>Publish the contributor's latest claim, recording only a completed phase.</summary>
    WorkProgressResponse WorkProgress(WorkProgressRequest request);

    /// <summary>Submit a result.</summary>
    WriteOutcome Result(ResultRequest request);

    /// <summary>Review an exact result revision, including the evidence read; this records no acceptance.</summary>
    WriteOutcome ReviewResult(ResultReviewRequest request);

    /// <summary>Request an amendment.</summary>
    WriteOutcome Amend(AmendRequest request);

    /// <summary>Devices known to the estate and whether this machine holds their keys.</summary>
    IReadOnlyList<DeviceRow> Devices();

    /// <summary>Read revocation observations for a device in the answering runtime, or null when the device or operation is unavailable.</summary>
    DeviceRevocationReachReport? DeviceRevocationReach(string device) => null;

    /// <summary>Create a device on the runtime's machine.</summary>
    WriteOutcome DeviceCreate(DeviceCreateRequest request);

    /// <summary>Admit a device.</summary>
    WriteOutcome DeviceAdmit(AdmitRequest request);

    /// <summary>Renames a device, keeping its identity; signed by the device's own key.</summary>
    WriteOutcome DeviceRename(DeviceRenameRequest request);

    /// <summary>Gives a device a new key, keeping its identity; signed by the previous key and the new one.</summary>
    WriteOutcome DeviceRotate(DeviceRotateRequest request);

    /// <summary>Revoke a device's admission.</summary>
    WriteOutcome DeviceRevoke(RevokeRequest request);

    /// <summary>Makes the operator's recovery device, its key written once for offline keeping, and admits it with an admitted device of the operator.</summary>
    WriteOutcome DeviceRecovery(DeviceRecoveryRequest request);

    /// <summary>Current release records.</summary>
    IReadOnlyList<ReleaseRow> Releases();

    /// <summary>The declared living documents, each with its derived state: current, due with its reasons, or unavailable.</summary>
    IReadOnlyList<DocumentRow> Documents();

    /// <summary>Reviews a living document by its declaration: the content, the covered paths' identity, the triggers it answers and the declared checks are the runtime's.</summary>
    WriteOutcome DocumentReview(string declaration, DocumentReviewRequest request);

    /// <summary>Pins the exact bytes of an estate document as its next revision; unchanged, generated, stale and forked pins are refused.</summary>
    DocumentPinResponse DocumentPin(DocumentPinRequest request);

    /// <summary>
    /// What waits on a principal, or on every principal when none is named: the asks still open or notified, at most three in one
    /// delivery to each with the recommendation first, the rest waiting in order. Reading it answers nothing; an ask is answered by a
    /// decision of the principal it is put to.
    /// </summary>
    AsksResponse Asks(string? principal = null);

    /// <summary>Every recorded action waiting on operators, with reasons, exact commands and required input. Presentation never filters the queue; reads sign and record nothing.</summary>
    OperatorActionsResponse OperatorActions(string? recipient = null, string? assignment = null, CommunicationValues? view = null);

    /// <summary>Sign the operator's own record and carry its isolated commit through recorded repository operations; resume identical input safely.</summary>
    OperatorRecordResponse OperatorRecord(OperatorRecordRequest request);

    /// <summary>This clone's unfinished operator action: its record, pull request and stage, and what finishing it needs. Reading changes nothing.</summary>
    OperatorUnfinishedResponse OperatorUnfinished() => new(null, new("unsupported", "This API implementation does not support reading an unfinished operator action.", []));

    /// <summary>Finishes this clone's unfinished operator action once passing target checks and the merge audit are recorded. It can record missing observations and their asks.</summary>
    OperatorRecordResponse OperatorFinish(OperatorFinishRequest request) =>
        new("operator-record", "refused", "This API implementation does not support finishing an operator action.", false, "Use a runtime that supports operator unfinished --finish.");

    /// <summary>Ends the pinned unfinished operator action with a reason recorded in the clone and preserves its effects.</summary>
    OperatorRecordResponse OperatorAbandon(OperatorAbandonRequest request) =>
        new("operator-record", "refused", "This API implementation does not support ending an operator action.", false, "Use a runtime that supports operator unfinished --cancel.");

    /// <summary>Lists every latest completed, reviewed and unaccepted result with the exact evidence to inspect before closing it.</summary>
    OperatorCloseCandidatesResponse OperatorCloseCandidates() => new([], new("unsupported", "This API implementation does not support operator close.", []));

    /// <summary>Signs one acceptance per displayed selection, refusing the entire batch if any evidence changed.</summary>
    OperatorCloseResponse OperatorClose(OperatorCloseRequest request) => new([], new("unsupported", "This API implementation does not support operator close.", []));

    /// <summary>The estate's current goals with their status.</summary>
    IReadOnlyList<GoalRow> Goals();

    /// <summary>A goal by the id of any of its revisions, with each condition's verdict, its evaluation and its steps; null when no goal has that id.</summary>
    GoalResponse? Goal(string id);

    /// <summary>
    /// A goal's steps routed from the runtime's machine, by the id of any of the goal's revisions: each eligible step with the principal
    /// its roster reaches, or why none is available, and whether the goal's budget allows it. In <see cref="NextResponse.Json"/>,
    /// <c>waitingWork</c> gives current placed work that can help meet the done predicates of a live run. Current acceptances
    /// stay out of the list, and an unmet predicate can have an empty list. Returns null when no goal has that id. Read-only.
    /// </summary>
    NextResponse? GoalNext(string goal);

    /// <summary>Read the routed steps and inspect one step or exact run's exposure, paging its complete facts.</summary>
    NextResponse? GoalNext(string goal, string? exposureStep, int exposureOffset = 0) => GoalNext(goal);

    /// <summary>
    /// From 0.9.4: a standing agent's occurrences as of an explicit UTC time, the runtime's clock when none is given, by the id of any of
    /// the goal's revisions; null when no goal has that id. Read-only.
    /// </summary>
    GoalDueResponse? GoalDue(string goal, string? asOf = null) => throw new NotSupportedException("This API implementation does not support standing agents.");

    /// <summary>
    /// From 0.9.4 (GOAL-08): records one output of a standing agent's occurrence, a possibility, an ask or a publication request, by the
    /// contributor of the assignment that carries it, naming what raised it; another principal disposes of it.
    /// </summary>
    WriteOutcome StandingOutput(StandingOutputRequest request) => throw new NotSupportedException("This API implementation does not support standing outputs.");

    /// <summary>
    /// From 0.9.4 (CODE-73): the overlap check's view: the active assignments by repository, every overlap of their effective permitted
    /// paths with its witnesses and resolution, and the concurrent-paths policies that hold it; only one repository's when it is named (a
    /// repository resource's id or estate). Read-only.
    /// </summary>
    OverlapResponse WorkOverlap(string? repository = null) => throw new NotSupportedException("This API implementation does not support the overlap check.");

    /// <summary>From 0.9.4 (CODE-73): a draft brief's overlaps with the active assignments, before it is recorded. Read-only.</summary>
    OverlapResponse WorkOverlapPreview(OverlapPreviewRequest request) => throw new NotSupportedException("This API implementation does not support the overlap check.");

    /// <summary>
    /// Takes a goal's next step, one at a time: its first eligible step whose route acts, routed from the runtime's machine. An agent's
    /// step starts its run through the worker, within the custody precondition; a person's is assigned and asked; one no principal is
    /// available for is asked of the sponsor. It activates, funds, accepts and answers nothing.
    /// </summary>
    GoalStepResponse GoalStep(string goal, GoalStepRequest request);

    /// <summary>Hands a step an agent holds over to a person: a new assignment carrying the agent's brief and naming its assignment, and a stop asked of the agent's runs in flight.</summary>
    TakeoverResponse WorkTakeover(TakeoverRequest request);

    /// <summary>Proposes a goal, or a revision of one; it authorizes and funds nothing. Anyone may propose a goal; a revision is recorded by its sponsor, a person, or an operator when an agent sponsors it. The body's limits.deadline is validated and recorded but not yet enforced; goal next and goal step hold a run of a flow at limits.consecutiveFailures, which is otherwise validated and recorded but not enforced, and a direct worker run is not held by it.</summary>
    WriteOutcome GoalPropose(GoalProposeRequest request);

    /// <summary>Check an unsigned proposal's exposure and the routes its proposed plan reaches. Read-only.</summary>
    GoalProposeCheckResponse GoalProposeCheck(GoalProposeCheckRequest request) => throw new NotSupportedException("This API implementation does not support goal proposal checks.");

    /// <summary>Activates a proposed goal, which grants its budget: its sponsor, a person with the authority to spend, or an operator when an agent sponsors it.</summary>
    WriteOutcome GoalActivate(string goal, GoalActionRequest request);

    /// <summary>Pauses an active goal; its sponsor's, or an operator's for a goal an agent sponsors. Prevents new runs but does not stop runs already in flight; request each run's stop separately.</summary>
    WriteOutcome GoalPause(string goal, GoalActionRequest request);

    /// <summary>Resumes a paused, budget-limited or blocked goal, which grants its budget again; by whoever may activate it.</summary>
    WriteOutcome GoalResume(string goal, GoalActionRequest request);

    /// <summary>Stops a goal: its sponsor, or an operator for a goal an agent sponsors, ends it as abandoned and prevents new runs. Runs already in flight are not stopped; request each run's stop separately.</summary>
    WriteOutcome GoalStop(string goal, GoalActionRequest request);

    /// <summary>Records the evaluation of a goal's current revision, condition by condition, by a principal other than any step's author.</summary>
    WriteOutcome GoalEvaluate(string goal, GoalEvaluateRequest request);

    /// <summary>Accepts a goal's current revision once its current evaluation finds every condition met and every record predicate holds: its sponsor when a person, or the delegate of an ordinary goal; an operator only when an agent sponsors it; never its evaluator or a step's author.</summary>
    WriteOutcome GoalAccept(string goal, GoalAcceptRequest request);

    /// <summary>From 0.9.4: closes a goal's run that will not complete, recording each step it has not settled with its reason, none of them done: by who decides for the goal, a person; never an agent. Neither accepts nor stops the goal.</summary>
    WriteOutcome GoalClose(string goal, GoalCloseRequest request) => WriteOutcome.Fail(new Problem("unsupported", "This API implementation does not support closing a goal's run.", []));

    /// <summary>From 0.9.4: records the decision of a run's decision step by the principal holding its assignment, its path, reasons and evidence by hash; never a reserved act, and a person's where the decision is a person's.</summary>
    WriteOutcome GoalDecide(string goal, GoalDecideRequest request) => WriteOutcome.Fail(new Problem("unsupported", "This API implementation does not support deciding a run's step.", []));

    /// <summary>The provider and adapter implementations available to the runtime on its machine, with their declared settings.</summary>
    IReadOnlyList<ProviderRow> Providers();

    /// <summary>The coding-agent launchers available to the runtime on its machine, providers of vericairn.launcher.agent/1, listed as the release providers are.</summary>
    IReadOnlyList<ProviderRow> Launchers();

    /// <summary>Runs local read-only probes and records an exact native harness qualification by an authorized human.</summary>
    WriteOutcome QualifyHarness(HarnessQualifyRequest request);

    /// <summary>
    /// Start a coding agent's run on an assignment (vericairn.worker/1): the workspace prepared, the intent recorded with the run's cap
    /// from its goal's budget before anything starts, the harness launched; the runtime observes and settles it after this returns.
    /// </summary>
    RunResponse RunStart(RunStartRequest request);

    /// <summary>
    /// Prepare and register a run's workspace with the same refusals as <see cref="RunStart"/>, and stop there: no harness probe, setup
    /// command, record or dispatch. The response's workspace is its location on the runtime's machine; a later run of the same
    /// assignment and branch takes it up after checking what changed there. An implementation without it refuses.
    /// </summary>
    RunResponse RunPrepare(RunStartRequest request) => new($"run of assignment {request?.Assignment}", "not-started", "This API implementation does not support preparing a run's workspace alone.", false,
        Problem: new("unsupported", "Preparing a run's workspace alone is unavailable.", []));

    /// <summary>The agent runs with their caps, usage, charges and stops, and the ledgers of their goals.</summary>
    RunsResponse Runs();

    /// <summary>Ask a run to stop, and report what was observed: requested, transmitted, acknowledged, escalated and contained, each only once observed.</summary>
    RunStopResponse RunStop(string run, RunStopRequest request);

    /// <summary>List or reconcile the exact batch of settled but still-open reading runs.</summary>
    RunReconcileResponse RunReconcile(RunReconcileRequest request) =>
        new(request.By, [], Problem: new("unsupported", "This API does not support batch run reconciliation.", []));

    /// <summary>Settle an exited run from retained local observations, with the same authority as stopping it.</summary>
    RunSettleResponse RunSettle(string run, RunSettleRequest request) => new(run, "none", "This API implementation does not support run settlement recovery.", false,
        Problem: new("unsupported", "Run settlement recovery is unavailable.", []));

    /// <summary>Move the complete expected set of planned work, validating every revision before any is stored.</summary>
    WorkMovePlanResponse WorkMovePlan(string key, WorkMovePlanRequest request) => new([], new("unsupported", "This API implementation does not support planned-work moves.", []));

    /// <summary>Withdraw an exact candidate and record its draft-deletion intent without deleting it.</summary>
    ReleaseResponse ReleaseWithdraw(ReleaseWithdrawRequest request) => new(request.Release, "not-started", "This API implementation does not support release withdrawal.", false, Problem: new("unsupported", "Release withdrawal is unavailable.", []));

    /// <summary>Checks release submission without signing, recording, retaining, presence or dispatch; re-evaluated on actual submission.</summary>
    ReleaseResponse ReleaseCheck(ReleaseSubmitRequest request);

    /// <summary>Submit a release as intent before effect: the operation record is written, then the workflow is dispatched; nothing is published.</summary>
    ReleaseResponse ReleaseSubmit(ReleaseSubmitRequest request);

    /// <summary>Observe a release's run, draft and publication, recording what settled; or cancel an intent that had no effect.</summary>
    ReleaseResponse ReleaseObserve(ReleaseObserveRequest request);

    /// <summary>Push an exact head in the selected repository after its recorded secret scan passes.</summary>
    ChangeResponse ChangesPush(ChangesPushRequest request);

    /// <summary>Open a pull request in the selected repository from a recorded scanned push.</summary>
    ChangeResponse ChangesOpen(ChangesOpenRequest request);

    /// <summary>Merge in the selected repository only with every declared check successful at the pinned head.</summary>
    ChangeResponse ChangesMerge(ChangesMergeRequest request);

    /// <summary>Scan and record the advertised history of the selected repository.</summary>
    ChangeResponse ChangesScan(ChangesScanRequest request) =>
        new("changes", "not-started", "This API implementation does not support repository history scans.", false,
            Problem: new("unsupported", "Repository history scanning is unavailable.", []));

    /// <summary>Record an observation of an original change, including the target run.</summary>
    ChangeResponse ChangesObserve(ChangesObserveRequest request);

    /// <summary>Record an audit of target history in the selected checked repository.</summary>
    ChangeResponse ChangesAudit(ChangesAuditRequest request) => new("", "not-started", "This API implementation does not support target audits.", false,
        Problem: new("unsupported", "Target audit is unavailable.", []));


    /// <summary>Plan or apply an upgrade; a problem when the plan cannot be made.</summary>
    (UpgradeResponse? Plan, Problem? Problem) Upgrade(UpgradeRequest request);

    /// <summary>Write a verified export to a path on the runtime's machine; a problem when it cannot be written.</summary>
    (ExportResponse? Export, Problem? Problem) Export(ExportRequest request);

    /// <summary>Record a supplied operator answer and its complete design document pins.</summary>
    DecisionNewResponse DecisionFromAsk(DecisionNewRequest request) => new(null, [], new Problem("unsupported", "This API implementation does not support guided decisions.", []));

    /// <summary>Current decisions.</summary>
    DecisionsResponse Decisions();

    /// <summary>One decision by the id of any of its revisions, or null.</summary>
    DecisionResponse? Decision(string id);

    /// <summary>Reconcile tasks left by diverged copies.</summary>
    IReadOnlyList<ReconcileTask> Reconcile();

    /// <summary>What this copy holds, for recovery.</summary>
    string RecoverInspect();

    /// <summary>Objects held.</summary>
    IReadOnlyList<ObjectRow> Objects();

    /// <summary>Store bytes as an object.</summary>
    (ObjectStored? Stored, Problem? Problem) ObjectPut(byte[] bytes);

    /// <summary>An object's verified bytes, or null.</summary>
    byte[]? ObjectGet(string hash);

    /// <summary>Verify every object.</summary>
    FindingsResponse ObjectsVerify();
    /// <summary>Read retained release-admission evidence, or its resolution problem. Null means an unknown or unsupported hash. Creates no record and grants no submission authority.</summary>
    ReleaseBasisResponse? ReleaseBasis(string hash);
}
